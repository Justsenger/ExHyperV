using System.Runtime.InteropServices;
using System.Security.Principal;
using ExHyperV.Server.Api;
using ExHyperV.Extensions;
using ExHyperV.Server.Localization;
using ExHyperV.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ExHyperV.Server.Hosting;

internal sealed record PasswordRequest(string Password, string? CurrentPassword = null, string? Token = null);
internal sealed record HealthReply(string Status, string Version, bool AuthRequired);
internal sealed record SessionsReply(SessionInfo[] Sessions);
internal sealed record ConsoleBackendEntry(string BackendId, string[] Rights, ConsoleExtensionSnapshot? Extension, IReadOnlyList<ConsoleDisplayMode> Modes);
internal sealed record ConsoleBackendsReply(Guid VmId, ConsoleBackendEntry[] Backends);
internal sealed record ConsoleCapabilitiesReply(bool ScopedTickets, bool ViewOnly, bool DirtyRegions, bool MoveRegions, bool IndependentCursor, bool DisplayModes);
internal sealed record ServerInfoReply(
    string Version,
    bool IsAdministrator,
    string AuthenticationMode,
    bool ReadOnly,
    IReadOnlySet<string> Toolsets,
    string Url,
    string ContractFingerprint,
    bool ContractReviewed,
    string OsArchitecture,
    int ProcessId,
    int[] ConsoleProtocolVersions,
    string[] ConsoleBackends,
    ConsoleCapabilitiesReply ConsoleCapabilities,
    string[] SupportedConsoleEncodings,
    string H264VideoProcessorStatus,
    bool H264VideoProcessorAvailable,
    bool H264HardwareAvailable);
internal sealed record ObjectsReply(object Objects);
internal sealed record OperationsReply(object Operations);
internal sealed record CancelOperationReply(Guid OperationId, bool CancellationRequested);

internal static class Endpoints
{
    internal sealed class LoginEndpoint;
    internal static void Map(WebApplication app, LaunchOptions options, Authentication auth)
    {
        var api = app.MapGroup("/api/v1");
        ConsoleDeviceEndpoints.Map(api, options);
        HostBrowseEndpoints.Map(api, options);
        GpuQuotaEndpoints.Map(api, options);
        GpuCountersEndpoints.Map(api, options);
        api.MapGet("/health", () => new HealthReply("ok", Program.Version, auth.Required)).AllowAnonymous();
        api.MapPost("/auth/login", (LoginRequest body, HttpContext context) =>
            auth.Login(body, context.Connection.RemoteIpAddress!.ToString())).WithMetadata(new LoginEndpoint()).AllowAnonymous();
        bool CanManageSession(HttpContext context, Guid sessionId)
        {
            var caller = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            return caller.SessionId == sessionId || (!options.ReadOnly && caller.Subject == "root");
        }
        api.MapGet("/auth/sessions", (HttpContext context) =>
            new SessionsReply(auth.List().Where(s => CanManageSession(context, s.SessionId)).ToArray()));
        api.MapDelete("/auth/sessions/{sessionId:guid}", async (Guid sessionId, HttpContext context) =>
        {
            if (!CanManageSession(context, sessionId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await auth.RevokeAsync(sessionId) ? Results.NoContent() : Results.NotFound();
        });
        api.MapPost("/auth/logout", async (HttpContext context) =>
        {
            if (context.Items[HttpAccess.SessionKey] is SocketAuthorization { SessionId: Guid id }) await auth.RevokeAsync(id);
            return Results.NoContent();
        });
        api.MapPost("/auth/password", async (PasswordRequest body, HttpContext context) =>
        {
            if (options.ReadOnly) throw new UnauthorizedAccessException(L.Get("Endpoints_ReadOnlyPasswordChange"));
            var caller = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            string remote = context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "local";
            await auth.ChangePasswordAsync(caller, body, remote);
            return Results.NoContent();
        });
        api.MapPost("/auth/ws-ticket", async (HttpContext context, TicketScope? scope, ConsoleDirectory directory) =>
        {
            var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            if (scope == null || scope.Empty) return auth.IssueGrant(grant);
            if (grant.Subject == "loopback" || !options.Toolsets.Contains("console")) throw new UnauthorizedAccessException(L.Get("Endpoints_ScopedConsoleRequiresLogin"));
            var requested = scope.Validate();
            var target = await directory.InspectVm(scope.VmId!.Value, context.RequestAborted);
            var allowed = directory.Allowed(scope.BackendId!, scope.VmId!.Value, grant, options, target, HttpAccess.SecureConsole(context), out var access);
            if ((requested & allowed) != requested) throw new UnauthorizedAccessException(L.Get("Endpoints_ConsoleRightsDenied"));
            return auth.IssueGrant(grant with { VmId = scope.VmId, Channel = scope.Channel, BackendId = scope.BackendId,
                Rights = requested, ViewerContextId = scope.ViewerContextId, ExtensionVersion = access?.Snapshot.Version });
        });
        api.MapGet("/vms/{vmId:guid}/console/backends", async (Guid vmId, HttpContext context, ConsoleDirectory directory) =>
        {
            if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Endpoints_ValidVmIdRequired"));
            if (!options.Toolsets.Contains("console")) throw new UnauthorizedAccessException(L.Get("Endpoints_ConsoleToolsetDisabled"));
            var viewer = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            if (viewer.Subject == "loopback") throw new UnauthorizedAccessException(L.Get("Endpoints_LoginRequiredForConsole"));
            var target = await directory.InspectVm(vmId, context.RequestAborted);
            return new ConsoleBackendsReply(vmId, directory.Backends.Select(backendId =>
            {
                var rights = directory.Allowed(backendId, vmId, viewer, options, target, HttpAccess.SecureConsole(context), out var access);
                return new ConsoleBackendEntry(
                    backendId,
                    Enum.GetValues<ConsoleRights>().Where(r => r is not (ConsoleRights.None or ConsoleRights.All) && rights.HasFlag(r)).Select(r => r.ToString()).ToArray(),
                    access?.Snapshot,
                    access?.Modes ?? []);
            }).ToArray());
        });
        string ExtensionSubject(HttpContext context)
        {
            var viewer = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            if (viewer.Subject == "loopback" || !options.Toolsets.Contains("console"))
                throw new UnauthorizedAccessException(L.Get("Endpoints_LoginRequiredForConsole"));
            context.Response.Headers.CacheControl = "private, no-store";
            return viewer.Subject;
        }
        api.MapGet("/extensions", (HttpContext context, ExtensionDirectory extensions, string? language) =>
            extensions.InspectAsync(ExtensionSubject(context), language == "en" ? "en" : "zh-CN", context.RequestAborted));
        api.MapGet("/extensions/{slot}/icon/{hash}", async (HttpContext context, ExtensionDirectory extensions, string slot, string hash) =>
        {
            var subject = ExtensionSubject(context);
            if (!ExtensionSlotDiscovery.IsValidSlotId(slot) || hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
                return Results.NotFound();
            var snapshot = await extensions.InspectAsync(subject, "en", context.RequestAborted);
            if (!snapshot.Modules.Any(m => m.SlotId == slot && m.IconHash == hash)) return Results.NotFound();
            var icon = await extensions.IconAsync(slot, hash, context.RequestAborted);
            return icon == null ? Results.NotFound() : Results.Bytes(icon, "image/png");
        });
        api.MapGet("/server/info", (ApiCatalog catalog, ConsoleDirectory directory) =>
        {
            using var identity = WindowsIdentity.GetCurrent();
            var h264 = ConsoleH264Encoder.Probe;
            return new ServerInfoReply(
                Program.Version,
                new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
                auth.Mode,
                options.ReadOnly,
                options.Toolsets,
                options.Url.GetLeftPart(UriPartial.Authority),
                catalog.ContractFingerprint,
                catalog.ContractReviewed,
                RuntimeInformation.OSArchitecture.ToString(),
                Environment.ProcessId,
                [1, 2],
                directory.Backends,
                new ConsoleCapabilitiesReply(true, true, true, true, true, true),
                h264.SupportedEncodings,
                h264.VideoProcessorStatus,
                h264.VideoProcessorAvailable,
                h264.HardwareAvailable);
        });
        api.MapGet("/openapi.json", () => OpenApiDocument.GetDocument());
        api.MapGet("/meta/field-help", () => Resource("Core.FieldHelp.json", "application/json"));
        api.MapGet("/meta/guide", () => Resource("Core.API.md", "text/markdown"));
        api.MapGet("/core/catalog", (CoreGateway core, string? search, string? group, string? kind, bool? includeAuxiliary, bool? readOnlyOnly, int? limit, int? offset)
            => core.Catalog(search, group, kind, includeAuxiliary ?? false, readOnlyOnly ?? false, offset ?? 0, limit ?? 30));
        api.MapGet("/core/describe", (string apiId, CoreGateway core) => core.Describe(apiId));
        api.MapPost("/core/call", (CallRequest body, CoreGateway core, CancellationToken token) => core.Call(body, token));
        api.MapPost("/core/get", (AccessRequest body, CoreGateway core, CancellationToken token) => core.Access(body, false, token));
        api.MapPost("/core/set", (AccessRequest body, CoreGateway core, CancellationToken token) => core.Access(body, true, token));
        api.MapGet("/objects", (ApiObjects objects) => new ObjectsReply(objects.List()));
        api.MapDelete("/objects/{objectId:guid}", (Guid objectId, ApiObjects objects) => objects.ReleaseAsync(objectId));
        api.MapGet("/operations", (ApiExecution execution) => new OperationsReply(execution.List()));
        api.MapGet("/operations/{operationId:guid}", (Guid operationId, int? eventLimit, ApiExecution execution) => execution.Status(operationId, eventLimit ?? 30));
        api.MapPost("/operations/{operationId:guid}/cancel", (Guid operationId, ApiExecution execution) =>
        {
            execution.Cancel(operationId);
            return new CancelOperationReply(operationId, true);
        });
        api.MapPost("/operations/{operationId:guid}/reply", (Guid operationId, ReplyRequest body, ApiExecution execution) =>
        {
            if (body.Value.ValueKind == System.Text.Json.JsonValueKind.Undefined) throw new ArgumentException(L.Get("Endpoints_CallbackValueRequired"));
            execution.Reply(operationId, body.RequestId, body.Value);
            return Results.NoContent();
        });
        api.MapDelete("/operations/{operationId:guid}", (Guid operationId, ApiExecution execution) => { execution.Forget(operationId); return Results.NoContent(); });
        api.MapPost("/events/subscribe", (SubscribeRequest body, CoreGateway core) => core.Subscribe(body));
        api.MapGet("/events/{subscriptionId:guid}", (Guid subscriptionId, int? limit, ApiExecution execution) => execution.Events(subscriptionId, limit ?? 30));
        api.MapDelete("/events/{subscriptionId:guid}", (Guid subscriptionId, ApiExecution execution) => { execution.Unsubscribe(subscriptionId); return Results.NoContent(); });
        api.MapGet("/binaries/{objectId:guid}", (Guid objectId, HttpContext context, CoreGateway core) => core.SendBinary(objectId, context));
    }

    private static IResult Resource(string name, string mediaType) =>
        Results.Stream(ApiCatalog.OpenResource(name), mediaType);
}
