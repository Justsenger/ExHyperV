using System.Diagnostics.CodeAnalysis;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Api;

public sealed class ApiOperation
{
    public Guid Id { get; } = Guid.NewGuid();
    public CancellationTokenSource Cancellation { get; } = new();
    internal HashSet<Guid> Held { get; } = [];
    public required ApiFeed Feed { get; init; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; internal set; }
    public string? FinalState { get; internal set; }
    public string? ApiId { get; init; }
    public bool Started { get; internal set; }
    public bool RetainResult { get; init; }
    public Task<CallToolResult> Task { get; set; } = null!;
    internal ConcurrentDictionary<Guid, ApiCallback> Decisions { get; } = new();
}

internal sealed record ApiCallback(Type ReturnType, TaskCompletionSource<object?> Completion, string Name, object?[] Arguments);

public sealed class ApiFeed(ApiCodec codec) : IDisposable
{
    private sealed record Packet(long Sequence, DateTimeOffset Time, string Name, object?[] Arguments, Guid? RequestId);
    private readonly object gate = new();
    private readonly Queue<Packet> packets = [];
    private long sequence, dropped;
    private bool disposed;
    public void Publish(string name, object?[] args, Guid? requestId = null)
    {
        lock (gate)
        {
            if (disposed) return;
            // A video event keeps only the latest lease. Pixel pools must remain available to Core.
            bool frame = args.Any(item => item is ConsoleFrame);
            while (packets.Count >= (frame ? 1 : 128)) { DisposePacket(packets.Dequeue()); dropped++; }
            var retained = new List<object?>();
            try
            {
                foreach (var item in args) retained.Add(item is ConsoleFrame image ? image.Retain() : codec.Snapshot(item));
            }
            catch { foreach (var image in retained.OfType<ConsoleFrame>()) image.Dispose(); throw; }
            packets.Enqueue(new(++sequence, DateTimeOffset.UtcNow, name, retained.ToArray(), requestId));
        }
    }

    public object Read(int limit)
    {
        if (limit is < 1 or > 128) throw new ArgumentException(L.Get("Exec_EventLimitRange"));
        lock (gate)
        {
            List<object> result = [];
            bool limited = false;
            while (packets.Count > 0 && result.Count < limit)
            {
                var packet = packets.Peek();
                if (!codec.TryTransferPacket(packet.Arguments, out var arguments)) { limited = true; break; }
                // Ownership of each retained frame now moves atomically to the handle table.
                result.Add(new { packet.Sequence, packet.Time, packet.Name, packet.RequestId, arguments });
                packets.Dequeue();
            }
            return new { events = result, dropped, remaining = packets.Count, resourceLimitReached = limited || !codec.CanRetain };
        }
    }

    private static void DisposePacket(Packet packet) { foreach (var frame in packet.Arguments.OfType<ConsoleFrame>()) frame.Dispose(); }
    public void Dispose() { lock (gate) { disposed = true; while (packets.TryDequeue(out var packet)) DisposePacket(packet); } }
}

public sealed class ApiExecution(ApiCatalog catalog, ApiObjects objects, ApiCodec codec, ILogger<ApiExecution> logger, McpLaunchOptions? launch = null, VmScopeGuard? guard = null) : IHostedService
{
    private const int MaxOperations = 256;
    private const int MaxRetainedCompletedOperations = 128;
    private static readonly TimeSpan CompletedOperationTtl = TimeSpan.FromMinutes(10);
    private sealed record ByRefResult(object? Value, Dictionary<string, object?> RefArguments);
    private readonly ConcurrentDictionary<Guid, ApiOperation> operations = new();
    private readonly ConcurrentDictionary<Guid, Subscription> subscriptions = new();
    private readonly object lifecycle = new();
    private readonly SemaphoreSlim concurrency = new(8);
    private readonly SemaphoreSlim guestConcurrency = new(16);
    private readonly SemaphoreSlim stopGate = new(1, 1);
    private bool stopping;
    private bool stopCompleted;
    private sealed record Subscription(EventInfo Event, ApiObjects.Lease? Lease, Delegate Handler, ApiFeed Feed);
    internal IReadOnlyList<string>? AllowedIsoPaths => launch?.AllowedIsoPaths;

    internal async Task<CallToolResult> RunToolAsync(string name, bool background, int seconds, CancellationToken token,
        Func<CancellationToken, Task<CallToolResult>> work)
    {
        if (seconds is < 1 or > 3600) return ToolReply.Error(L.Get("Access_InvalidArgs"));
        var op = Start(async current =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(current.Cancellation.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
            try
            {
                var result = await work(deadline.Token);
                if (result.IsError == true) current.Cancellation.Token.ThrowIfCancellationRequested();
                return result;
            }
            catch (Vm.CredentialUnavailableException) { return Vm.GuestCredentials.Unavailable(); }
            catch (OperationCanceledException) when (!current.Cancellation.IsCancellationRequested)
            {
                return ToolReply.Result(new { timedOut = true, errorKind = "Timeout", error = L.Get("Guest_Timeout") }, true);
            }
        }, apiId: name, guest: true);
        if (background) return ToolReply.Result(new { accepted = true, operationId = op.Id, nextTool = "core_operation_status" });
        using var registration = token.Register(() => CancelIfRunning(op.Id));
        return await op.Task;
    }

    public ApiOperation Start(Func<ApiOperation, Task<object?>> action, bool retainResult = false, string? apiId = null, bool guest = false)
    {
        lock (lifecycle)
        {
            if (stopping) throw new InvalidOperationException(L.Get("Exec_Stopping"));
            objects.RequireCapacity();
            PruneCompletedOperationsLocked();
            if (operations.Count >= MaxOperations) throw new InvalidOperationException(L.Get("Exec_MaxOperations"));
            var operation = new ApiOperation { Feed = new(codec), RetainResult = retainResult, ApiId = apiId };
            operations[operation.Id] = operation;
            operation.Task = Task.Run(async () =>
            {
                using var diagnostics = guest ? null : ExHyperV.Tools.GatewayDiagnostics.Operation("Mcp");
                var response = await ToolReply.Run(async () =>
                {
                    bool entered = false;
                    try
                    {
                        await (guest ? guestConcurrency : concurrency).WaitAsync(operation.Cancellation.Token);
                        entered = true;
                        operation.Started = true;
                        operation.Cancellation.Token.ThrowIfCancellationRequested();
                        object? rawResult = await action(operation);
                        if (rawResult is CallToolResult direct) return direct;
                        var byRef = rawResult as ByRefResult;
                        object? value = byRef is null ? rawResult : byRef.Value;
                        bool failed = ApiCodec.Failed(value);
                        operation.FinalState = failed ? "Failed" : "Completed";
                        object? prepared = ToolReply.PrepareCoreValue(value, out var presented);
                        object? packedValue = codec.Pack(prepared, retain: operation.RetainResult);
                        Dictionary<string, object?>? refArguments = byRef?.RefArguments
                            .ToDictionary(pair => pair.Key, pair => codec.Pack(pair.Value));

                        if (failed)
                        {
                            if (value is GpuDeploymentSnapshot gpu)
                            {
                                string gpuKind = gpu.OutcomeUnknown
                                    ? nameof(ApiErrorKind.OutcomeUnknown)
                                    : gpu.State == GpuDeploymentState.CleanupRequired
                                        ? nameof(ApiErrorKind.CleanupRequired)
                                        : nameof(ApiErrorKind.OperationFailed);
                                if (gpu.OutcomeUnknown)
                                    operation.FinalState = "RequiresVerification";
                                string rawMessage = !string.IsNullOrWhiteSpace(gpu.Error)
                                    ? gpu.Error
                                    : !string.IsNullOrWhiteSpace(gpu.CleanupError)
                                        ? gpu.CleanupError
                                        : L.Get("Reply_DefaultFailure");
                                string cleaned = CoreErrorPresenter.CleanDisplayText(rawMessage);
                                return refArguments is null
                                    ? ToolReply.Result(new
                                    {
                                        result = packedValue,
                                        errorKind = gpuKind,
                                        error = cleaned,
                                        errorDetail = cleaned,
                                        diagnosticCode = nameof(CoreErrorCode.None)
                                    }, failed: true)
                                    : ToolReply.Result(new
                                    {
                                        result = packedValue,
                                        refArguments,
                                        errorKind = gpuKind,
                                        error = cleaned,
                                        errorDetail = cleaned,
                                        diagnosticCode = nameof(CoreErrorCode.None)
                                    }, failed: true);
                            }
                            if (presented != null)
                            {
                                return refArguments is null
                                    ? ToolReply.Result(new
                                    {
                                        result = packedValue,
                                        errorKind = presented.ErrorKind,
                                        error = presented.Summary,
                                        errorDetail = presented.Detail,
                                        diagnosticCode = presented.DiagnosticCode.ToString()
                                    }, failed: true)
                                    : ToolReply.Result(new
                                    {
                                        result = packedValue,
                                        refArguments,
                                        errorKind = presented.ErrorKind,
                                        error = presented.Summary,
                                        errorDetail = presented.Detail,
                                        diagnosticCode = presented.DiagnosticCode.ToString()
                                    }, failed: true);
                            }
                            return refArguments is null
                                ? ToolReply.Result(new { result = packedValue }, failed: true)
                                : ToolReply.Result(new { result = packedValue, refArguments }, failed: true);
                        }
                        return refArguments is null
                            ? ToolReply.Result(new { result = packedValue }, failed: false)
                            : ToolReply.Result(new { result = packedValue, refArguments }, failed: false);
                    }
                    catch (Exception error) when (error is OperationCanceledException || error is TargetInvocationException { InnerException: OperationCanceledException })
                    {
                        operation.FinalState = "Cancelled";
                        return ToolReply.Error(L.Get("Exec_CancelledMessage"), ExHyperV.Tools.ApiErrorKind.Cancelled);
                    }
                    catch (TargetInvocationException error) when (error.InnerException != null)
                    { ExHyperV.Tools.GatewayDiagnostics.Error(error.InnerException); System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
                    finally
                    {
                        lock (operation) objects.Return(operation.Held);
                        if (entered) (guest ? guestConcurrency : concurrency).Release();
                        operation.CompletedAt = DateTimeOffset.UtcNow;
                    }
                    });
                if (!guest && response.IsError == true) ExHyperV.Tools.CoreDiagnostics.Report("ExecutionFailed", System.Diagnostics.TraceEventType.Error);
                if (response.StructuredContent is { } body)
                {
                    string? kind = ToolReply.FailureField(body, "errorKind");
                    operation.FinalState = kind == "OutcomeUnknown" ? "RequiresVerification" : kind == "Cancelled" ? "Cancelled"
                        : response.IsError == true ? "Failed" : "Completed";
                }
                return response;
            });
            return operation;
        }
    }

    public ApiOperation Get(Guid id) => operations.TryGetValue(id, out var operation) ? operation : throw new ArgumentException(L.Get("Exec_InvalidOperationId"));

    public async Task<object?> InvokeAsync(string apiId, JsonElement arguments, Guid? targetId, string[]? typeArguments, string[]? methodArguments, ApiOperation operation)
    {
        var definition = catalog.Find(apiId);
        if (targetId is Guid handle && definition is MethodInfo { IsStatic: false, Name: "Dispose" or "DisposeAsync" } cleanup
            && cleanup.GetParameters().Length == 0 && cleanup.DeclaringType!.IsInstanceOfType(objects.Get(handle)))
            return await objects.ReleaseAsync(handle);
        object? target = targetId.HasValue ? Hold(targetId.Value, operation) : null;
        using var cancellation = target is GpuDeploymentSession gpu ? operation.Cancellation.Token.Register(gpu.RequestCancellation) : default;
        var member = catalog.Close(definition, typeArguments, methodArguments, target);
        if (member is not MethodBase callable) throw new ArgumentException(L.Get("Exec_NotCallableMember"));
        if (callable is MethodInfo { IsStatic: false } && target == null) throw new ArgumentException(L.Get("Exec_InstanceRequiresTarget"));
        var inputs = arguments.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
            : arguments.EnumerateObject().ToDictionary(item => item.Name, item => item.Value, StringComparer.OrdinalIgnoreCase);
        var parameters = callable.GetParameters();
        foreach (string name in inputs.Keys)
            if (!parameters.Any(parameter => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException(L.Format("Exec_InvalidParamName", name));
        object?[] values = parameters.Select(parameter => Argument(parameter, inputs, operation)).ToArray();
        int vmIndex = ExHyperV.Tools.DiagnosticScope.Current == null ? -1 : Array.FindIndex(parameters, static p => p.Name == "vmId" && p.ParameterType == typeof(Guid));
        using var invocation = ExHyperV.Tools.GatewayDiagnostics.Invocation(definition.DeclaringType?.Name, definition.Name,
            vmIndex >= 0 && values[vmIndex] is Guid vm ? vm : null, ExHyperV.Tools.DiagnosticScope.Current != null && catalog.IsReadOnly(definition));

        Guid[] lockIds;
        lock (operation)
            lockIds = operation.Held.OrderBy(id => id).ToArray();
        var acquiredGates = new List<SemaphoreSlim>(lockIds.Length);
        try
        {
            foreach (Guid lockId in lockIds)
            {
                var gate = objects.Calls(lockId);
                await gate.WaitAsync(operation.Cancellation.Token);
                acquiredGates.Add(gate);
            }
            // Re-validate mutable handle arguments after acquiring all handle call gates to eliminate TOCTOU races with core_api_set.
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!parameters[i].IsOut && parameters[i].ParameterType != typeof(CancellationToken) && !ApiCatalog.IsCallback(parameters[i].ParameterType))
                    values[i] = LocalFilePaths.NormalizeArgument(parameters[i], values[i], launch?.AllowedIsoPaths);
            }
            if (launch?.HasVmWriteAllowlist == true)
                await new ApiPolicy(catalog, launch, guard).DemandCallAsync(definition, arguments, operation.Cancellation.Token);
            using var gpuProgress = target is GpuDeploymentSession gpuSession &&
                callable.Name is nameof(GpuDeploymentSession.SubmitDecisionAsync)
                    or nameof(GpuDeploymentSession.CancelAsync)
                    or nameof(GpuDeploymentSession.RetryCleanupAsync)
                    or nameof(GpuDeploymentSession.ReconcileAsync)
                ? gpuSession.AttachTransientObserver(snap => operation.Feed.Publish("progress", [snap]))
                : null;
            if (targetId.HasValue && callable.Name is "Dispose" or "DisposeAsync") objects.RequireSoleUse(targetId.Value);
            object? result = await AwaitResult(InvokeMember(callable, target, values));
            var outputs = parameters.Select((parameter, index) => (parameter, index)).Where(item => item.parameter.ParameterType.IsByRef)
                .ToDictionary(item => item.parameter.Name!, item => values[item.index]);
            return outputs.Count == 0 ? result : new ByRefResult(result, outputs);
        }
        finally
        {
            for (int i = acquiredGates.Count - 1; i >= 0; i--)
                acquiredGates[i].Release();
        }
    }

    private static readonly Dictionary<MethodBase, Func<object?, object?[], object?>> SpanCalls = new()
    {
        [typeof(ExHyperV.Vmcx.VmcxValue).GetMethod(nameof(ExHyperV.Vmcx.VmcxValue.Raw), [typeof(ReadOnlySpan<byte>)])!] =
            (_, args) => ExHyperV.Vmcx.VmcxValue.Raw((byte[])args[0]!),
        [typeof(ConsoleAudioPacket).GetConstructor([typeof(ConsoleAudioFormat), typeof(ReadOnlySpan<byte>), typeof(long), typeof(TimeSpan)])!] =
            (_, args) => new ConsoleAudioPacket((ConsoleAudioFormat)args[0]!, (byte[])args[1]!, (long)args[2]!, (TimeSpan)args[3]!),
        [typeof(IConsoleAudioInput).GetMethod(nameof(IConsoleAudioInput.SendAudio), [typeof(ConsoleAudioFormat), typeof(ReadOnlySpan<byte>)])!] =
            (target, args) => ((IConsoleAudioInput)target!).SendAudio((ConsoleAudioFormat)args[0]!, (byte[])args[1]!)
    };

    internal static bool SupportsSpanCall(MethodBase member) => SpanCalls.ContainsKey(member);

    internal static object? InvokeMember(MethodBase member, object? target, object?[] values)
    {
        if (SpanCalls.TryGetValue(member, out var call)) return call(target, values);
        return member is ConstructorInfo ctor ? ctor.Invoke(values) : ((MethodInfo)member).Invoke(target, values);
    }

    private object Hold(Guid id, ApiOperation operation)
    {
        lock (operation)
        {
            objects.Acquire(id, operation.Held);
            return objects.Get(id);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Core signatures retain their parameter and delegate types. Out value types are default-initialized.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Core signatures retain their parameter and delegate types. Out value types are default-initialized.")]
    private object? Argument(ParameterInfo parameter, Dictionary<string, JsonElement> inputs, ApiOperation operation)
    {
        Type type = parameter.ParameterType;
        if (type == typeof(CancellationToken)) return operation.Cancellation.Token;
        if (parameter.IsOut) return type.GetElementType()!.IsValueType ? Activator.CreateInstance(type.GetElementType()!) : null;
        if (ApiCatalog.IsCallback(type))
        {
            if (inputs.TryGetValue(parameter.Name!, out var callback))
            {
                if (callback.ValueKind == JsonValueKind.Null) return null;
                if (callback.ValueKind != JsonValueKind.Object || callback.GetPropertyCount() != 1)
                    throw new ArgumentException(L.Get("Codec_InvalidCallbackArg"));
                if (callback.TryGetProperty("$handle", out _))
                    return codec.Decode(callback, type, operation, memberName: parameter.Name);
                if (!callback.TryGetProperty("$callback", out var enabled) || enabled.ValueKind != JsonValueKind.True)
                    throw new ArgumentException(L.Get("Codec_InvalidCallbackArg"));
            }
            else if (parameter.HasDefaultValue && typeof(Delegate).IsAssignableFrom(type)
                && type.GetMethod("Invoke")!.ReturnType != typeof(void)) return parameter.DefaultValue;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IProgress<>))
                return Activator.CreateInstance(typeof(ProgressSink<>).MakeGenericType(type.GetGenericArguments()), operation.Feed, parameter.Name!);
            return DelegateFor(type, args => Callback(operation, parameter.Name!, type.GetMethod("Invoke")!.ReturnType, args));
        }
        if (inputs.TryGetValue(parameter.Name!, out var value))
        {
            var decoded = codec.Decode(value, type == typeof(ReadOnlySpan<byte>) ? typeof(byte[]) : type, operation, memberName: parameter.Name);
            return LocalFilePaths.NormalizeArgument(parameter, decoded, launch?.AllowedIsoPaths);
        }
        if (parameter.HasDefaultValue) return parameter.DefaultValue;
        throw new ArgumentException(L.Format("Exec_MissingParam", parameter.Name));
    }

    private sealed class ProgressSink<T>(ApiFeed feed, string name) : IProgress<T>
    { public void Report(T value) => feed.Publish(name, [value]); }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The delegate signature is a dependency of the preserved Core event or callback.")]
    internal static Delegate DelegateFor(Type type, Func<object?[], object?> callback)
    {
        var invoke = type.GetMethod("Invoke")!;
        var parameters = invoke.GetParameters().Select(parameter => Expression.Parameter(parameter.ParameterType, parameter.Name)).ToArray();
        var call = Expression.Invoke(Expression.Constant(callback), Expression.NewArrayInit(typeof(object), parameters.Select(parameter => Expression.Convert(parameter, typeof(object)))));
        Expression body = invoke.ReturnType == typeof(void) ? Expression.Block(call, Expression.Empty()) : Expression.Convert(call, invoke.ReturnType);
        return Expression.Lambda(type, body, parameters).Compile();
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Only the explicitly preserved ValueTask<T>(Task<T>) constructor is selected.")]
    private object? Callback(ApiOperation operation, string name, Type returnType, object?[] arguments)
    {
        if (returnType == typeof(void)) { operation.Feed.Publish(name, arguments); return null; }
        Type resultType = returnType.IsGenericType && (returnType.GetGenericTypeDefinition() == typeof(Task<>) || returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
            ? returnType.GetGenericArguments()[0] : returnType == typeof(Task) || returnType == typeof(ValueTask) ? typeof(object) : returnType;
        Guid id = Guid.NewGuid();
        var decision = new ApiCallback(resultType, new(TaskCreationOptions.RunContinuationsAsynchronously), name, arguments.Select(value => codec.Snapshot(value)).ToArray());
        lock (operation)
        {
            if (operation.Decisions.Count >= 64) throw new InvalidOperationException(L.Get("Exec_MaxCallbacks"));
            operation.Decisions[id] = decision;
            try { operation.Feed.Publish(name, arguments, id); }
            catch { operation.Decisions.TryRemove(id, out _); throw; }
        }
        async Task<object?> Wait()
        {
            try { return await decision.Completion.Task.WaitAsync(operation.Cancellation.Token); }
            finally { operation.Decisions.TryRemove(id, out _); }
        }
        Task<object?> waiting = Wait();
        if (returnType == typeof(Task)) return (Task)waiting;
        if (returnType == typeof(ValueTask)) return new ValueTask(waiting);
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() is var generic && (generic == typeof(Task<>) || generic == typeof(ValueTask<>)))
        {
            object typed = typeof(ApiExecution).GetMethod(nameof(TypedCallback), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(resultType).Invoke(null, [waiting])!;
            return generic == typeof(Task<>) ? typed : Activator.CreateInstance(returnType, [typed]);
        }
        return waiting.GetAwaiter().GetResult();
    }

    private static async Task<T> TypedCallback<T>(Task<object?> task) => (T)(await task)!;
    public void Reply(Guid operationId, Guid requestId, JsonElement value)
    {
        var operation = Get(operationId);
        lock (operation)
        {
            if (operation.Task.IsCompleted || operation.Cancellation.IsCancellationRequested || !operation.Decisions.TryGetValue(requestId, out var decision))
                throw new ArgumentException(L.Get("Exec_CallbackExpired"));
            if (decision.Completion.Task.IsCompleted) throw new InvalidOperationException(L.Get("Exec_CallbackAlreadySubmitted"));
            var previous = operation.Held.ToHashSet();
            try
            {
                object? response = LocalFilePaths.NormalizeModel(
                    codec.Decode(value, decision.ReturnType, operation, memberName: string.Empty),
                    launch?.AllowedIsoPaths);
                decision.Completion.SetResult(response);
            }
            catch
            {
                var acquired = operation.Held.Except(previous).ToHashSet();
                operation.Held.ExceptWith(acquired);
                objects.Return(acquired);
                throw;
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "ValueTask<T>.AsTask and the inherited Task<T>.Result are explicitly preserved.")]
    public static async Task<object?> AwaitResult(object? value)
    {
        if (value is ValueTask nonGeneric) { await nonGeneric; return null; }
        if (value != null && value.GetType().IsGenericType && value.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>))
            value = value.GetType().GetMethod("AsTask")!.Invoke(value, null);
        if (value is not Task task) return value;
        await task;
        var property = task.GetType().GetProperty("Result");
        return property?.PropertyType.FullName == "System.Threading.Tasks.VoidTaskResult" ? null : property?.GetValue(task);
    }

    public object Status(Guid id, int eventLimit)
    {
        var operation = Get(id);
        bool completed = operation.Task.IsCompleted;
        return new
        {
            completed,
            nextTool = completed ? null : "core_operation_status",
            operationId = id, state = completed ? operation.FinalState ?? "Failed"
                : !operation.Started ? "Queued" : operation.Decisions.IsEmpty ? "Running" : "AwaitingInput",
            createdAt = operation.CreatedAt, completedAt = operation.CompletedAt,
            cancellationRequested = operation.Cancellation.IsCancellationRequested,
            result = completed && operation.Task.IsCompletedSuccessfully ? operation.Task.Result.StructuredContent : null,
            events = operation.Feed.Read(eventLimit),
            pendingCallbacks = operation.Decisions.Select(pair => new { requestId = pair.Key, pair.Value.Name, pair.Value.Arguments, returnType = ApiCatalog.TypeName(pair.Value.ReturnType) }).ToArray()
        };
    }

    public object List() => operations.Values.OrderBy(operation => operation.CreatedAt).Select(operation => new
    {
        operationId = operation.Id, apiId = operation.ApiId, createdAt = operation.CreatedAt,
        completedAt = operation.CompletedAt, cancellationRequested = operation.Cancellation.IsCancellationRequested,
        state = operation.Task.IsCompleted ? operation.FinalState ?? "Failed" : !operation.Started ? "Queued" : operation.Decisions.IsEmpty ? "Running" : "AwaitingInput"
    }).ToArray();

    public void Cancel(Guid id)
    {
        lock (lifecycle)
        {
            var operation = Get(id);
            if (!stopCompleted)
            {
                try { operation.Cancellation.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    internal void CancelIfRunning(Guid id)
    {
        lock (lifecycle)
        {
            if (!stopCompleted && operations.TryGetValue(id, out var operation) && !operation.Task.IsCompleted)
            {
                try { operation.Cancellation.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private void PruneCompletedOperationsLocked()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - CompletedOperationTtl;
        var completed = operations.Values
            .Where(op => op.Task is { IsCompleted: true })
            .OrderBy(op => op.CompletedAt ?? op.CreatedAt)
            .ToList();
        if (completed.Count == 0) return;

        int excessRetained = Math.Max(0, completed.Count - MaxRetainedCompletedOperations);
        int excessTotal = Math.Max(0, operations.Count - (MaxOperations - 1));
        int mustEvict = Math.Max(excessRetained, excessTotal);
        int evicted = 0;
        foreach (var op in completed)
        {
            DateTimeOffset finishedAt = op.CompletedAt ?? op.CreatedAt;
            if (evicted < mustEvict || finishedAt <= cutoff)
            {
                if (operations.TryRemove(op.Id, out _))
                {
                    op.Feed.Dispose();
                    op.Cancellation.Dispose();
                    evicted++;
                }
            }
        }
    }

    public void Forget(Guid id)
    {
        var operation = Get(id);
        if (!operation.Task.IsCompleted) throw new InvalidOperationException(L.Get("Exec_WaitOperationComplete"));
        lock (lifecycle)
        {
            if (operations.TryRemove(id, out _)) { operation.Feed.Dispose(); operation.Cancellation.Dispose(); }
        }
    }

    public Guid Subscribe(EventInfo evt, Guid? target)
    {
        lock (lifecycle)
        {
            if (stopping) throw new InvalidOperationException(L.Get("Exec_Stopping"));
            if (subscriptions.Count >= 64) throw new InvalidOperationException(L.Get("Exec_MaxSubscriptions"));
            ApiObjects.Lease? lease = target.HasValue ? objects.Use(target.Value) : null;
            var feed = new ApiFeed(codec);
            Delegate handler = DelegateFor(evt.EventHandlerType!, args => { feed.Publish(evt.Name, args); return null; });
            try { evt.AddEventHandler(lease?.Value, handler); }
            catch { lease?.Dispose(); feed.Dispose(); throw; }
            Guid id = Guid.NewGuid(); subscriptions[id] = new(evt, lease, handler, feed); return id;
        }
    }
    public object Events(Guid id, int limit) => subscriptions.TryGetValue(id, out var subscription) ? subscription.Feed.Read(limit) : throw new ArgumentException(L.Get("Exec_InvalidSubscriptionId"));
    public void Unsubscribe(Guid id)
    {
        lock (lifecycle)
        {
            if (!subscriptions.TryGetValue(id, out var subscription)) throw new ArgumentException(L.Get("Exec_InvalidSubscriptionId"));
            try { subscription.Event.RemoveEventHandler(subscription.Lease?.Value, subscription.Handler); }
            finally { subscriptions.TryRemove(id, out _); subscription.Feed.Dispose(); subscription.Lease?.Dispose(); }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    internal void BeginStop()
    {
        lock (lifecycle)
        {
            if (stopping) return;
            stopping = true;
        }
        foreach (Guid id in operations.Keys.ToArray())
            try { CancelIfRunning(id); } catch (Exception error) { logger.LogError(error, "Operation {OperationId} cancellation callback failed", id); }
        try { objects.RequestStop(); }
        catch (Exception error) { logger.LogError(error, "Core resource cancellation failed during shutdown"); }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        BeginStop();
        try { await stopGate.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        try
        {
            if (stopCompleted) return;
            try { await Task.WhenAll(operations.Values.Select(item => item.Task)).WaitAsync(cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Shutdown timeout reached, active operations remain until process exit: {Operations}",
                    operations.Values.Where(item => !item.Task.IsCompleted).Select(item => item.Id).ToArray());
                return;
            }
            foreach (Guid id in subscriptions.Keys) try { Unsubscribe(id); } catch (Exception error) { logger.LogError(error, "Event subscription cleanup failed"); }
            try { await objects.WaitForIdleAsync(cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { logger.LogWarning("Shutdown timeout reached, Core handles still in use remain active for state reconciliation"); return; }
            bool timedOut = false;
            foreach (Guid id in objects.ReverseOrder())
            {
                if (cancellationToken.IsCancellationRequested) { timedOut = true; break; }
                try { await Task.Run(() => objects.ReleaseAsync(id)).WaitAsync(cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { logger.LogWarning("Shutdown cleanup of handle {Handle} is still running", id); timedOut = true; break; }
                catch (Exception error) { logger.LogError(error, "Failed to release Core object {Handle}", id); }
            }
            if (timedOut) return;
            lock (lifecycle)
            {
                foreach (Guid id in operations.Keys.ToArray())
                {
                    if (operations.TryRemove(id, out var operation))
                    {
                        operation.Feed.Dispose();
                        operation.Cancellation.Dispose();
                    }
                }
                stopCompleted = true;
            }
        }
        finally { stopGate.Release(); }
    }
}
