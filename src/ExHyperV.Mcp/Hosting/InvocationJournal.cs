using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Mcp.Localization;
using ExHyperV.Tools;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Hosting;

// Persist identifiers and outcomes, never request arguments, passwords or full result payloads.
public sealed class InvocationJournal : IHostedService, IDisposable
{
    public sealed record Receipt(string Id, string Fingerprint, string Tool, string State, DateTimeOffset StartedAt,
        DateTimeOffset? EndedAt = null, Guid? OperationId = null, string? ApiId = null, IReadOnlyDictionary<string, string>? ResourceIds = null,
        string? OwnerProcess = null, string? ResizeField = null, string? ScriptSha256 = null, Vm.DiskOwnership? Disk = null);

    // A process-local key supports duplicate detection without storing a reusable password verifier.
    private static readonly byte[] CredentialKey = RandomNumberGenerator.GetBytes(32);
    private readonly AsyncLocal<Action<Guid, string>?> resizeBinding = new();

    private static readonly StoreJsonContext Json = new(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    private static readonly TimeSpan DiskGateTimeout = TimeSpan.FromSeconds(15);

    private readonly string directory;
    private readonly object gate = new();
    private readonly object disposeSync = new();
    private readonly Mutex diskGate;
    private readonly Dictionary<string, (string Fingerprint, Task<CallToolResult> Result)> running = [];
    private readonly Dictionary<string, Task> operations = [];
    private int activeDiskGateUsers;
    private int disposeRequested;
    private bool draining;
    private bool disposing;

    internal static string StateDirectory => Environment.GetEnvironmentVariable("EXHYPERV_MCP_STATE_DIRECTORY")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "Mcp");
    public InvocationJournal() : this(Path.Combine(StateDirectory, "requests")) { }
    public InvocationJournal(string directory)
    {
        this.directory = Path.GetFullPath(directory);
        string key = Path.TrimEndingDirectorySeparator(this.directory).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        diskGate = MutexAcl.Create(false, @"Local\ExHyperV.Mcp.Journal." + hash, out _, CreateMutexSecurity());
    }

    private static MutexSecurity CreateMutexSecurity()
    {
        var security = new MutexSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        var principals = new HashSet<SecurityIdentifier>
        {
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
            new(WellKnownSidType.LocalSystemSid, null)
        };
        if (identity.User is not null)
            principals.Add(identity.User);
        foreach (var sid in principals)
            security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private readonly struct DiskGateScope(InvocationJournal owner) : IDisposable
    {
        public void Dispose() => owner.ReleaseDiskGateScope();
    }

    private DiskGateScope AcquireDiskGateScope(bool finishing = false)
    {
        lock (disposeSync)
        {
            ObjectDisposedException.ThrowIf(disposing || !finishing && Volatile.Read(ref disposeRequested) != 0, this);
            activeDiskGateUsers++;
        }

        bool acquired = false;
        try
        {
            try
            {
                acquired = diskGate.WaitOne(DiskGateTimeout);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (!acquired) throw new TimeoutException(L.Get("Task_LockTimeout"));
            return new DiskGateScope(this);
        }
        finally
        {
            if (!acquired)
                DecrementDiskGateUsers();
        }
    }

    private void ReleaseDiskGateScope()
    {
        try
        {
            diskGate.ReleaseMutex();
        }
        finally
        {
            DecrementDiskGateUsers();
        }
    }

    private void DecrementDiskGateUsers()
    {
        lock (disposeSync)
        {
            activeDiskGateUsers--;
            if (disposing && activeDiskGateUsers == 0)
                Monitor.PulseAll(disposeSync);
        }
    }

    public Task<CallToolResult> RunAsync(string? key, string tool, JsonElement arguments, Func<Task<CallToolResult>> action,
        Func<Guid, Task<CallToolResult>>? operationResult = null)
    {
        if (key?.Length > 128) throw new ArgumentException(L.Get("Journal_KeyTooLong"));
        string id = key == null ? Guid.NewGuid().ToString("N") : Hash(key);
        string fingerprint = tool == "guest_credential_set"
            ? Convert.ToHexString(HMACSHA256.HashData(CredentialKey, Encoding.UTF8.GetBytes(Canonical(arguments))))
            : Hash(tool + "\n" + Canonical(arguments));

        lock (gate)
        {
            if (draining) throw new InvalidOperationException(L.Get("Exec_Stopping"));
            if (running.TryGetValue(id, out var previous))
            {
                if (previous.Fingerprint != fingerprint) throw new ArgumentException(L.Get("Journal_KeyParamMismatch"));
                return previous.Result;
            }
        }

        var completion = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        string file = Path.Combine(directory, id + ".json");
        Receipt receipt;
        using (AcquireDiskGateScope())
        {
            lock (gate)
            {
                if (draining) throw new InvalidOperationException(L.Get("Exec_Stopping"));
                if (running.TryGetValue(id, out var previous))
                {
                    if (previous.Fingerprint != fingerprint) throw new ArgumentException(L.Get("Journal_KeyParamMismatch"));
                    return previous.Result;
                }
                LocalFilePaths.EnsurePrivateDirectory(directory);
                if (File.Exists(file))
                    throw new InvalidOperationException(L.Get("Journal_KeyAlreadyExecuted"));
                Prune();
                if (Directory.EnumerateFiles(directory, "*.json").Take(1024).Count() >= 1024)
                {
                    EvictFinishedAnonymousReceipts(64);
                    if (Directory.EnumerateFiles(directory, "*.json").Take(1024).Count() >= 1024)
                        throw new InvalidOperationException(L.Get("Journal_MaxReceipts"));
                }
                string? apiId = ToolRegistry.Group(tool) != "guest" && arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("apiId", out var api) ? api.GetString() : null;
                receipt = new Receipt(id, fingerprint, tool, "Running", DateTimeOffset.UtcNow, ApiId: apiId,
                    ScriptSha256: tool == "vm_guest_exec" && arguments.TryGetProperty("script", out var script)
                        && script.ValueKind == JsonValueKind.String ? Hash(script.GetString()!) : null,
                    ResourceIds: IsNamedWrite(tool) || tool.StartsWith("guest_credential_", StringComparison.Ordinal) ? null : ResourceIds(arguments), OwnerProcess: ProcessSignature.Current);
                Write(file, receipt, overwrite: false);
                running.Add(id, (fingerprint, completion.Task));
            }
        }

        _ = Execute(receipt, file, key is null, action, operationResult, completion);
        return completion.Task;
    }

    private async Task Execute(Receipt receipt, string file, bool isAnonymous, Func<Task<CallToolResult>> action,
        Func<Guid, Task<CallToolResult>>? operationResult, TaskCompletionSource<CallToolResult> completion)
    {
        try
        {
            if (IsNamedWrite(receipt.Tool))
            {
                // Resolve the name once, then persist the scoped identity before dispatching the setter.
                resizeBinding.Value = (vmId, field) =>
                {
                    var bound = receipt with
                    {
                        ResourceIds = new Dictionary<string, string> { ["vmId"] = vmId.ToString() },
                        ResizeField = field
                    };
                    using (AcquireDiskGateScope())
                    {
                        if (receipt.ResizeField != null || !TryUpdate(file, receipt, bound))
                            throw new InvalidOperationException(L.Get("Journal_KeyAlreadyExecuted"));
                        receipt = bound;
                    }
                };
            }
            CallToolResult result;
            try { result = await action(); }
            finally { resizeBinding.Value = null; }
            var data = result.StructuredContent;
            Guid? operation = data is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("operationId", out var id) && id.TryGetGuid(out var parsed) ? parsed : null;
            bool accepted = operation.HasValue && data is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("accepted", out var flag) && flag.ValueKind == JsonValueKind.True;
            string state;
            if (accepted)
            {
                state = "Accepted";
            }
            else if (data is { ValueKind: JsonValueKind.Object } settings &&
                settings.TryGetProperty("verified", out var verified) && verified.ValueKind == JsonValueKind.False &&
                settings.TryGetProperty("writeApplied", out var applied) && applied.ValueKind == JsonValueKind.True)
            {
                state = "RequiresVerification";
            }
            else if (result.IsError == true)
            {
                string? kind = data is { } elem ? ToolReply.FailureField(elem, "errorKind") : null;
                state = kind is "InvalidArgument" or "Unsupported" or "NotFound" ? "Failed" : "RequiresVerification";
            }
            else
            {
                state = "Completed";
            }

            Task<CallToolResult>? pending = null;
            if (accepted && operation is Guid operationId && operationResult != null)
            {
                try { pending = operationResult(operationId); }
                catch (Exception ex)
                {
                    if (ex is not OperationCanceledException) CoreDiagnostics.Report("McpJournalOperationLookupFailed", TraceEventType.Verbose, error: ex);
                }
            }
            var identifiers = new Dictionary<string, string>(receipt.ResourceIds ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            if (data is { ValueKind: JsonValueKind.Object } payload)
            {
                foreach (var field in new[] { "checkpointId", "vmId" })
                    if (payload.TryGetProperty(field, out var resource) && resource.ValueKind == JsonValueKind.String
                        && resource.GetString() is { Length: > 0 and <= 512 } identifier)
                        identifiers.TryAdd(field, identifier);
            }
            var updated = receipt with
            {
                ResourceIds = identifiers, Disk = Ownership(receipt, result),
                State = state, EndedAt = DateTimeOffset.UtcNow, OperationId = operation,
                OwnerProcess = accepted && pending is null ? null : receipt.OwnerProcess
            };
            TaskCompletionSource? tracked = pending is null ? null : new(TaskCreationOptions.RunContinuationsAsynchronously);
            using (AcquireDiskGateScope(finishing: true))
            {
                lock (gate)
                {
                    if (!TryUpdate(file, receipt, updated))
                        throw new InvalidOperationException(L.Get("Journal_KeyAlreadyExecuted"));
                    if (tracked != null) operations.Add(receipt.Id, tracked.Task);
                    else if (isAnonymous) running.Remove(receipt.Id);
                    completion.SetResult(result);
                }
            }
            if (tracked != null) _ = TrackOperation(updated, file, isAnonymous, pending!, tracked);
        }
        catch (Exception error)
        {
            try
            {
                using (AcquireDiskGateScope(finishing: true))
                    TryUpdate(file, receipt, receipt with { State = "RequiresVerification", EndedAt = DateTimeOffset.UtcNow });
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("McpJournalFailureSaveFailed", TraceEventType.Warning, error: ex);
            }
            lock (gate)
            {
                running.Remove(receipt.Id);
                if (error is OperationCanceledException cancelled) completion.TrySetCanceled(cancelled.CancellationToken);
                else completion.TrySetException(error);
            }
        }
    }

    private async Task TrackOperation(Receipt receipt, string file, bool isAnonymous, Task<CallToolResult> pending, TaskCompletionSource tracked)
    {
        try
        {
            string state;
            Vm.DiskOwnership? disk = null;
            try
            {
                var result = await pending;
                state = result.IsError == true ? "RequiresVerification" : "Completed";
                disk = Ownership(receipt, result);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) CoreDiagnostics.Report("McpJournalOperationFault", TraceEventType.Verbose, error: ex);
                state = "RequiresVerification";
            }
            using (AcquireDiskGateScope(finishing: true))
            {
                lock (gate)
                {
                    TryUpdate(file, receipt, receipt with { State = state, Disk = disk, EndedAt = DateTimeOffset.UtcNow });
                    FinishTracking();
                }
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("McpJournalCompletionSaveFailed", TraceEventType.Warning, error: ex);
        }
        finally
        {
            lock (gate) FinishTracking();
        }

        void FinishTracking()
        {
            if (!tracked.TrySetResult()) return;
            if (isAnonymous) running.Remove(receipt.Id);
            operations.Remove(receipt.Id);
        }
    }

    private static Vm.DiskOwnership? Ownership(Receipt receipt, CallToolResult result)
    {
        if (receipt.Tool != "vhd_create_differencing" || result.IsError == true ||
            result.StructuredContent is not { } body || !body.TryGetProperty("ownership", out var disk)) return null;
        return new(disk.GetProperty("path").GetString()!, disk.GetProperty("identity").GetString()!,
            disk.GetProperty("parent").GetString()!, disk.GetProperty("parentIdentity").GetString()!);
    }

    internal Vm.DiskOwnership[] DiskReceipts()
    {
        using (AcquireDiskGateScope())
            return ReadAll().Where(r => r is { Tool: "vhd_create_differencing", State: "Completed", Disk: not null })
                .Select(r => r.Disk!).ToArray();
    }

    private static bool IsNamedWrite(string tool) => IsResize(tool) || tool is "vm_start" or "vm_create_checkpoint";

    private static bool IsResize(string tool) => tool is "vm_resize" or "vm_set_cpu" or "vm_set_memory";

    internal void BindTarget(Guid vmId, string field) =>
        (resizeBinding.Value ?? throw new InvalidOperationException(L.Get("Resize_NoJournal")))(vmId, field);

    // Keep the durable state unchanged. A lost owner cannot finish updating its receipt.
    private static Receipt Reconcile(Receipt receipt) =>
        receipt.State is "Running" or "Accepted" &&
        (receipt.OwnerProcess is not { } owner || !ProcessSignature.IsAlive(owner))
            ? receipt with { State = "RequiresVerification" } : receipt;

    internal Receipt? LatestResize(Guid vmId)
    {
        using (AcquireDiskGateScope())
        {
            var latest = ReadAll().Where(r => IsResize(r.Tool) && r.ResizeField is ("cpuCount" or "startupMiB") &&
                    r.ResourceIds != null && r.ResourceIds.TryGetValue("vmId", out var value) &&
                    Guid.TryParse(value, out var id) && id == vmId)
                .MaxBy(r => r.StartedAt);
            return latest == null ? null : Reconcile(latest);
        }
    }

    public object List(int offset = 0, int limit = 50, string? lookupKey = null)
    {
        if (offset < 0 || limit is < 1 or > 100) throw new ArgumentException(L.Get("Api_OffsetLimit100"));
        if (lookupKey?.Length > 128) throw new ArgumentException(L.Get("Journal_KeyTooLong"));
        using (AcquireDiskGateScope())
        {
            lock (gate)
            {
                var records = ReadAll(lookupKey is null ? "*.json" : Hash(lookupKey) + ".json")
                    .OrderByDescending(record => record.StartedAt).ToArray();
                return new { total = records.Length, offset, entries = records.Skip(offset).Take(limit).Select(Reconcile)
                    .Select(record => new { record.Id, record.Tool, record.ApiId, record.ResizeField, record.ScriptSha256, record.ResourceIds, record.State, record.StartedAt, record.EndedAt, record.OperationId,
                        retryAllowed = false,
                        nextAction = record.State switch
                        {
                            "Running" or "Accepted" => "waitAndCheckReceipt",
                            "Completed" or "Failed" => "none",
                            _ => "verifyBeforeAnyNewRequest"
                        },
                        sameProcess = running.ContainsKey(record.Id), needsVerification = record.State is "Running" or "Accepted" or "RequiresVerification" }) };
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ResourceIds(JsonElement arguments)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Read(JsonElement input, int depth)
        {
            if (depth > 8 || input.ValueKind != JsonValueKind.Object) return;
            foreach (var property in input.EnumerateObject())
            {
                if (property.Name.Equals("arguments", StringComparison.OrdinalIgnoreCase)) { Read(property.Value, depth + 1); continue; }
                if (!new[] { "vmId", "checkpointId", "sessionId", "handle", "target", "diskId", "gpuInstanceId", "operationId", "subscriptionId" }.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if (property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) continue;
                string value = property.Value.ToString();
                if (value.Length <= 512) result[property.Name] = value;
            }
        }
        Read(arguments, 0);
        return result;
    }

    public void Forget(string id, bool verified = false)
    {
        if (id.Length is not (32 or 64) || !id.All(char.IsAsciiHexDigit)) throw new ArgumentException(L.Get("Journal_InvalidReceiptId"));
        id = id.ToLowerInvariant();
        using (AcquireDiskGateScope())
        {
            lock (gate)
            {
                if (running.TryGetValue(id, out var entry) && !entry.Result.IsCompleted)
                    throw new InvalidOperationException(L.Get("Journal_StillRunning"));
                if (operations.TryGetValue(id, out var pending) && !pending.IsCompleted)
                    throw new InvalidOperationException(L.Get("Journal_CoreOpStillRunning"));
                string file = Path.Combine(directory, id + ".json");
                if (Directory.Exists(directory)) LocalFilePaths.EnsurePrivateDirectory(directory);
                Receipt? receipt = null;
                bool corrupted = false;
                try
                {
                    receipt = ReadReceipt(file);
                    if (receipt is null) corrupted = true;
                }
                catch (JsonException)
                {
                    corrupted = true;
                }

                if (receipt is { State: "Running" or "Accepted", OwnerProcess: { } owner } && ProcessSignature.IsAlive(owner))
                    throw new InvalidOperationException(L.Get("Journal_StillRunning"));
                if (corrupted)
                {
                    if (!verified)
                        throw new InvalidOperationException(L.Get("Journal_VerifyBeforeForget"));
                }
                else if (!verified && receipt!.State is "Running" or "Accepted" or "RequiresVerification")
                {
                    throw new InvalidOperationException(L.Get("Journal_VerifyBeforeForget"));
                }

                File.Delete(file);
                running.Remove(id);
                operations.Remove(id);
            }
        }
    }

    private static Receipt? ReadReceipt(string file)
    {
        var receipt = JsonSerializer.Deserialize(File.ReadAllText(file), Json.Receipt);
        return receipt != null && receipt.Id == Path.GetFileNameWithoutExtension(file) &&
            !string.IsNullOrWhiteSpace(receipt.Tool) && !string.IsNullOrWhiteSpace(receipt.Fingerprint) &&
            receipt.StartedAt != default && receipt.State is "Running" or "Accepted" or "Completed" or "Failed" or "RequiresVerification"
            ? receipt : null;
    }

    private IEnumerable<Receipt> ReadAll(string pattern = "*.json")
    {
        if (!Directory.Exists(directory)) yield break;
        LocalFilePaths.EnsurePrivateDirectory(directory);
        foreach (string file in Directory.EnumerateFiles(directory, pattern))
        {
            Receipt? parsed = null;
            try { parsed = ReadReceipt(file); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            if (parsed is not null) yield return parsed;
            else if (pattern != "*.json")
                throw new CoreOperationException(ApiResponse.Fail(L.Get("Journal_Unreadable"), kind: ApiErrorKind.OutcomeUnknown));
        }
    }

    // Keep the proof of creation while the managed disk still exists.
    private static bool KeepsDisk(Receipt receipt) => receipt.Disk is { } disk && File.Exists(disk.Path);

    private void Prune()
    {
        foreach (var receipt in ReadAll().Where(record => record.State is "Completed" or "Failed" && DateTimeOffset.UtcNow - record.EndedAt > TimeSpan.FromDays(7)).ToList())
        {
            if (KeepsDisk(receipt)) continue;
            try { File.Delete(Path.Combine(directory, receipt.Id + ".json")); } catch { }
            running.Remove(receipt.Id);
            operations.Remove(receipt.Id);
        }
    }

    private void EvictFinishedAnonymousReceipts(int count)
    {
        // Anonymous receipts (key == null -> 32-char GUID id) have no client-supplied idempotency key.
        // Evict oldest finished anonymous records (including anonymous RequiresVerification and expired corrupted anonymous files)
        // while keeping explicit 64-char requestKey receipts.
        if (!Directory.Exists(directory)) return;
        var candidates = new List<(string Id, string File, DateTimeOffset Timestamp)>();
        var corruptedExpiry = DateTime.UtcNow.AddDays(-7);

        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            string fileId = Path.GetFileNameWithoutExtension(file);
            if (fileId.Length != 32 || !fileId.All(char.IsAsciiHexDigit)) continue;
            if (running.TryGetValue(fileId, out var run) && !run.Result.IsCompleted) continue;
            if (operations.TryGetValue(fileId, out var op) && !op.IsCompleted) continue;

            Receipt? parsed = null;
            bool corrupted = false;
            try
            {
                parsed = ReadReceipt(file);
                if (parsed is null) corrupted = true;
            }
            catch (JsonException)
            {
                corrupted = true;
            }
            catch
            {
                continue;
            }

            if (corrupted)
            {
                DateTime lastWriteUtc = File.GetLastWriteTimeUtc(file);
                if (lastWriteUtc < corruptedExpiry)
                    candidates.Add((fileId, file, new DateTimeOffset(lastWriteUtc, TimeSpan.Zero)));
                continue;
            }

            if (KeepsDisk(parsed!)) continue;
            if (parsed!.Id.Length == 32 && parsed.State is "Completed" or "Failed" or "RequiresVerification")
                candidates.Add((parsed.Id, file, parsed.EndedAt ?? parsed.StartedAt));
        }

        foreach (var item in candidates.OrderBy(c => c.Timestamp).Take(count))
        {
            try { File.Delete(item.File); } catch { }
            running.Remove(item.Id);
            operations.Remove(item.Id);
        }
    }

    private static void Write(string file, Receipt receipt, bool overwrite = true)
    {
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, receipt, Json.Receipt);
                stream.Flush(flushToDisk: true);
            }
            // Windows can briefly deny replacement while a reader still holds the old file.
            // Retry only the atomic rename, while the journal mutex still protects this receipt.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, file, overwrite);
                    break;
                }
                catch (Exception error) when (overwrite && attempt < 4 &&
                    (error is UnauthorizedAccessException || error is IOException { HResult: unchecked((int)0x80070020) }))
                {
                    Thread.Sleep(25 << attempt);
                }
            }
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    // The caller holds diskGate through the comparison and replacement.
    private static bool TryUpdate(string file, Receipt expected, Receipt next)
    {
        if (!File.Exists(file)) return false;
        var current = JsonSerializer.Deserialize(File.ReadAllText(file), Json.Receipt);
        if (current is null || current.Id != expected.Id || current.Fingerprint != expected.Fingerprint ||
            current.StartedAt != expected.StartedAt || current.OwnerProcess != expected.OwnerProcess ||
            current.State != expected.State || current.OperationId != expected.OperationId)
            return false;
        Write(file, next);
        return true;
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string Canonical(JsonElement value, int depth = 0)
    {
        if (depth > 64)
            throw new ArgumentException(L.Format("Codec_MaxDepthExceeded", 64));
        return value.ValueKind switch
        {
            JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal).Select(property => JsonSerializer.Serialize(property.Name, Json.String) + ":" + Canonical(property.Value, depth + 1))) + "}",
            JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(item => Canonical(item, depth + 1))) + "]",
            JsonValueKind.Undefined => "null", _ => value.GetRawText()
        };
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => DrainAsync(cancellationToken);

    internal async Task DrainAsync(CancellationToken cancellationToken)
    {
        lock (gate) draining = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            Task[] pending;
            lock (gate)
                pending = running.Values.Select(entry => (Task)entry.Result).Concat(operations.Values)
                    .Where(task => !task.IsCompleted).ToArray();
            if (pending.Length == 0) return;
            // A running invocation can register an accepted Core operation before it completes.
            try
            {
                await Task.WhenAll(pending.Select(ObserveCompletion)).WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        }
    }

    private static async Task ObserveCompletion(Task task) =>
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeRequested, 1) != 0) return;
        _ = DisposeAfterDrainAsync();
    }

    private async Task DisposeAfterDrainAsync()
    {
        // A host deadline bounds StopAsync. Admitted work still owns its receipt until it finishes.
        await DrainAsync(CancellationToken.None);
        lock (disposeSync)
        {
            if (disposing) return;
            disposing = true;
            while (activeDiskGateUsers > 0)
                Monitor.Wait(disposeSync);
        }
        diskGate.Dispose();
    }
}
