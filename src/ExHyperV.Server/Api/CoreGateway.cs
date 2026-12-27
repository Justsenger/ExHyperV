using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using ExHyperV.Infrastructure.Interop;
using ExHyperV.Models;
using ExHyperV.Server.Localization;
using ExHyperV.Services;
using Microsoft.AspNetCore.Http;

namespace ExHyperV.Server.Api;

internal sealed record CallRequest(string ApiId, Guid? TargetObjectId, JsonElement Arguments, bool Background = false,
    bool RetainResult = false, string[]? TypeArguments = null, string[]? MethodArguments = null);
internal sealed record AccessRequest(string ApiId, Guid? TargetObjectId, JsonElement Arguments, JsonElement Value, string[]? TypeArguments);
internal sealed record SubscribeRequest(string ApiId, Guid? TargetObjectId);
internal sealed record ReplyRequest(Guid RequestId, JsonElement Value);

internal sealed record CallOperationReply(
    Guid OperationId,
    bool Success,
    object? Result,
    string? ErrorKind,
    string? Error,
    string? ErrorDetail,
    string? DiagnosticCode,
    IReadOnlyList<string>? DiagnosticArgs,
    int? Code,
    string? ErrorSource);

internal sealed record CoreFailureReply(
    bool Success,
    string? ErrorKind,
    string Error,
    string ErrorDetail,
    string DiagnosticCode,
    IReadOnlyList<string>? DiagnosticArgs,
    int? Code,
    string ErrorSource);

internal sealed class CoreGateway(ApiCatalog catalog, ApiPolicy policy, ApiObjects objects, ApiCodec codec, ApiExecution execution)
{
    private sealed record Entry(string Group, string Kind, bool Auxiliary, bool ReadOnly, string Search, JsonElement Summary);
    private readonly ConcurrentDictionary<string, Entry[]> entriesByLang = new(StringComparer.Ordinal);
    private Entry[] GetEntries() => entriesByLang.GetOrAdd(L.CurrentLanguageCode, _ => catalog.Members.Values.Where(policy.Visible).Select(member =>
    {
        var summary = ServerJson.SerializeToElement(catalog.Describe(member, detail: false));
        string text = string.Join("\n", new[] { "apiId", "category", "description" }.Select(key => summary.GetProperty(key).GetString()));
        return new Entry(catalog.Group(member), member is Type ? "Type" : member.MemberType.ToString(),
            ApiValuePolicy.IsHelper(member), catalog.IsReadOnly(member), text, summary);
    }).ToArray());

    internal object Catalog(string? search, string? group, string? kind, bool includeAuxiliary, bool readOnlyOnly, int offset, int limit)
    {
        if (offset < 0 || limit is < 1 or > 100) throw new ArgumentException(L.Get("Gateway_CatalogPaging"));
        if (group != null && !Hosting.LaunchOptions.Groups.Contains(group)) throw new ArgumentException(L.Get("Gateway_InvalidToolset"));
        string[] kinds = ["All", "Type", "Constructor", "Method", "Field", "Property", "Event"];
        if (kind != null && !kinds.Contains(kind, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException(L.Get("Api_InvalidMemberKind"));
        var matches = GetEntries().Where(e => (group == null || e.Group == group) && (includeAuxiliary || !e.Auxiliary)
            && (kind == null || kind.Equals("All", StringComparison.OrdinalIgnoreCase) || kind.Equals(e.Kind, StringComparison.OrdinalIgnoreCase))
            && (!readOnlyOnly || catalog.ContractReviewed && e.ReadOnly)
            && (string.IsNullOrWhiteSpace(search) || e.Search.Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        return new { total = matches.Length, offset, limit, entries = matches.Skip(offset).Take(limit).Select(e => e.Summary) };
    }

    internal object Describe(string apiId)
    {
        var member = catalog.Find(apiId);
        if (!policy.Visible(member)) throw new UnauthorizedAccessException(L.Get("Gateway_ToolsetDisabled"));
        return catalog.Describe(member);
    }

    internal async Task<IResult> Call(CallRequest request, CancellationToken abort)
    {
        var member = catalog.Find(request.ApiId);
        policy.Demand(member);
        if (member is not MethodBase) throw new ArgumentException(L.Get("Gateway_CallableRequired"));
        if (request.Arguments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
            throw new ArgumentException(L.Get("Gateway_ArgumentsMustBeObject"));
        var operation = execution.Start(current => execution.InvokeAsync(request.ApiId, request.Arguments, request.TargetObjectId,
            request.TypeArguments, request.MethodArguments, current), request.RetainResult || member is ConstructorInfo, request.ApiId, transient: !request.Background);
        if (request.Background) return Results.Accepted($"/api/v1/operations/{operation.Id}", new { operationId = operation.Id });
        return await CompleteCallAsync(operation, abort);
    }

    internal async Task<IResult> CompleteCallAsync(ApiOperation operation, CancellationToken abort)
    {
        using var registration = abort.Register(() => execution.CancelIfRunning(operation.Id));
        OperationResult result;
        try { result = await operation.Task; }
        finally
        {
            if (operation.FinalState != "RequiresVerification") execution.ReleaseCompleted(operation);
        }
        bool retained = operation.Transient && operation.RetainResult;
        if (retained && abort.IsCancellationRequested)
        {
            await execution.DiscardResultAsync(operation);
            abort.ThrowIfCancellationRequested();
        }
        var reply = ServerJson.JsonResult(new CallOperationReply(
                operation.Id,
                result.Success,
                result.Result,
                result.ErrorKind,
                result.Error,
                result.ErrorDetail,
                result.DiagnosticCode,
                result.DiagnosticArgs,
                result.Code,
                result.ErrorSource),
            statusCode: result.ErrorKind switch { "InvalidArgument" => 400, "AccessDenied" => 403, "NotFound" => 404,
                "InvalidState" or "Conflict" => 409, _ => 200 });
        return retained ? new RetainedReply(reply, execution, operation, abort) : reply;
    }

    private sealed class RetainedReply(IResult reply, ApiExecution execution, ApiOperation operation, CancellationToken abort) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            try
            {
                abort.ThrowIfCancellationRequested();
                context.RequestAborted.ThrowIfCancellationRequested();
                await reply.ExecuteAsync(context);
                // JSON writers can complete normally after a client disconnect.
                abort.ThrowIfCancellationRequested();
                context.RequestAborted.ThrowIfCancellationRequested();
            }
            catch
            {
                await execution.DiscardResultAsync(operation);
                throw;
            }
        }
    }

    internal async Task<object> Access(AccessRequest request, bool write, CancellationToken cancellation)
    {
        var definition = catalog.Find(request.ApiId);
        policy.Demand(definition, write);
        objects.RequireCapacity();
        using var lease = request.TargetObjectId is Guid id ? objects.Use(id) : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lease?.ScopeToken ?? default);
        cancellation = stop.Token;
        object? target = lease?.Value;
        var member = catalog.Close(definition, request.TypeArguments, null, target);
        var gate = request.TargetObjectId is Guid targetId ? objects.Calls(targetId) : null;
        if (gate != null) await gate.WaitAsync(cancellation);
        var held = new HashSet<Guid>();
        try
        {
            object?[] Indices(PropertyInfo property) => property.GetIndexParameters().Select(p =>
                request.Arguments.ValueKind == JsonValueKind.Object && request.Arguments.TryGetProperty(p.Name!, out var input)
                    ? codec.Decode(input, p.ParameterType, held) : throw new ArgumentException(L.Format("Gateway_MissingIndexerArg", p.Name))).ToArray();
            if (write)
            {
                if (request.Value.ValueKind == JsonValueKind.Undefined) throw new ArgumentException(L.Get("Gateway_ValueRequired"));
                switch (member)
                {
                    case PropertyInfo p when ApiCatalog.Writable(p): p.SetValue(target, codec.Decode(request.Value, p.PropertyType, held), Indices(p)); break;
                    case FieldInfo { IsInitOnly: false, IsLiteral: false } f: f.SetValue(target, codec.Decode(request.Value, f.FieldType, held)); break;
                    default: throw new ArgumentException(L.Get("Gateway_MemberNotWritable"));
                }
                return new { success = true };
            }
            if (member is PropertyInfo property)
            {
                if (property.DeclaringType == typeof(ConsoleFrame) && property.Name == nameof(ConsoleFrame.Pixels) && target is ConsoleFrame frame)
                    return new { value = CopyBinary(frame.ByteLength, frame.CopyPixels) };
                if (property.DeclaringType == typeof(ConsoleAudioPacket) && property.Name == nameof(ConsoleAudioPacket.Samples) && target is ConsoleAudioPacket audio)
                    return new { value = CopyBinary(audio.Samples.Length, audio.CopySamples) };
            }
            object? value = member switch
            {
                PropertyInfo { GetMethod.IsPublic: true } p => ApiCodec.IsSecretMemberName(p.Name) ? ApiCodec.Redacted : p.GetValue(target, Indices(p)),
                FieldInfo f => ApiCodec.IsSecretMemberName(f.Name) ? ApiCodec.Redacted : f.GetValue(target),
                _ => throw new ArgumentException(L.Get("Gateway_MemberNotReadable"))
            };
            return new { value = codec.Pack(value, owned: false, parent: request.TargetObjectId) };
        }
        finally { objects.Return(held); gate?.Release(); }

        object CopyBinary(int length, Func<byte[]> copy)
        {
            using var reservation = objects.ReserveBinary(length);
            cancellation.ThrowIfCancellationRequested();
            byte[] bytes = copy();
            cancellation.ThrowIfCancellationRequested();
            return codec.PackBinary(bytes, owned: false, request.TargetObjectId, reservation: reservation, token: cancellation);
        }
    }

    internal object Subscribe(SubscribeRequest request)
    {
        if (catalog.Find(request.ApiId) is not EventInfo evt) throw new ArgumentException(L.Get("Gateway_EventRequired"));
        policy.Demand(evt);
        return new { subscriptionId = execution.Subscribe(evt, request.TargetObjectId) };
    }

    internal async Task SendBinary(Guid id, HttpContext context)
    {
        using var lease = objects.Use(id);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lease.ScopeToken);
        try { await WriteBinary(lease, objects.Calls(id), context, stop.Token); }
        catch (OperationCanceledException) when (lease.ScopeToken.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
        {
            if (context.Response.HasStarted) context.Abort();
            else
            {
                context.Response.ContentLength = null;
                context.Response.ContentType = null;
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
    }

    private static async Task WriteBinary(ApiObjects.Lease lease, SemaphoreSlim gate, HttpContext context, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            lease.ScopeToken.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            if (lease.Value is Stream { CanRead: true, CanSeek: true } stream)
            {
                long previous = stream.Position;
                try
                {
                    stream.Position = 0;
                    context.Response.ContentType = "application/octet-stream";
                    context.Response.ContentLength = stream.Length;
                    lease.ScopeToken.ThrowIfCancellationRequested();
                    await stream.CopyToAsync(context.Response.Body, token);
                }
                finally { stream.Position = previous; }
                return;
            }
            (byte[] bytes, string mediaType) = lease.Value switch
            {
                ConsoleFrame frame => (WindowsImageCodec.PngFromBgra32(frame.CopyPixels(), frame.Width, frame.Height, frame.Stride), "image/png"),
                VmScreenshotImage screenshot => (screenshot.EncodeJpeg(), "image/jpeg"),
                byte[] data => (data, "application/octet-stream"),
                _ => throw new ArgumentException(L.Get("Gateway_InvalidBinaryHandle"))
            };
            context.Response.ContentType = mediaType;
            context.Response.ContentLength = bytes.LongLength;
            lease.ScopeToken.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            await context.Response.Body.WriteAsync(bytes, token);
        }
        finally { gate.Release(); }
    }
}
