using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Mcp.Localization;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Hosting;

// Persist identifiers and outcomes, never request arguments, passwords or full result payloads.
public sealed class InvocationJournal : IDisposable
{
    public sealed record Receipt(string Id, string Fingerprint, string Tool, string State, DateTimeOffset StartedAt,
        DateTimeOffset? EndedAt = null, Guid? OperationId = null, string? ApiId = null, IReadOnlyDictionary<string, string>? ResourceIds = null);

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly TimeSpan DiskGateTimeout = TimeSpan.FromSeconds(15);

    private readonly string directory;
    private readonly object gate = new();
    private readonly object disposeSync = new();
    private readonly Mutex diskGate;
    private readonly Dictionary<string, (string Fingerprint, Lazy<Task<CallToolResult>> Result)> running = [];
    private readonly Dictionary<string, Task> operations = [];
    private int activeDiskGateUsers;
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

    private DiskGateScope AcquireDiskGateScope()
    {
        lock (disposeSync)
        {
            ObjectDisposedException.ThrowIf(disposing, this);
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
        string fingerprint = Hash(tool + "\n" + Canonical(arguments));

        Lazy<Task<CallToolResult>>? existing = null;
        lock (gate)
        {
            if (running.TryGetValue(id, out var previous))
            {
                if (previous.Fingerprint != fingerprint) throw new ArgumentException(L.Get("Journal_KeyParamMismatch"));
                existing = previous.Result;
            }
        }
        if (existing is not null)
            return existing.Value;

        Lazy<Task<CallToolResult>> taskToRun;
        using (AcquireDiskGateScope())
        {
            lock (gate)
            {
                if (running.TryGetValue(id, out var previous))
                {
                    if (previous.Fingerprint != fingerprint) throw new ArgumentException(L.Get("Journal_KeyParamMismatch"));
                    taskToRun = previous.Result;
                }
                else
                {
                    LocalFilePaths.EnsurePrivateDirectory(directory);
                    string file = Path.Combine(directory, id + ".json");
                    if (File.Exists(file))
                        throw new InvalidOperationException(L.Get("Journal_KeyAlreadyExecuted"));
                    Prune();
                    if (Directory.EnumerateFiles(directory, "*.json").Take(1024).Count() >= 1024)
                    {
                        EvictFinishedAnonymousReceipts(64);
                        if (Directory.EnumerateFiles(directory, "*.json").Take(1024).Count() >= 1024)
                            throw new InvalidOperationException(L.Get("Journal_MaxReceipts"));
                    }
                    string? apiId = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("apiId", out var api) ? api.GetString() : null;
                    var receipt = new Receipt(id, fingerprint, tool, "Running", DateTimeOffset.UtcNow, ApiId: apiId, ResourceIds: ResourceIds(arguments));
                    Write(file, receipt, overwrite: false);
                    bool isAnonymous = key is null;
                    taskToRun = new Lazy<Task<CallToolResult>>(() => Execute(receipt, file, isAnonymous, action, operationResult), LazyThreadSafetyMode.ExecutionAndPublication);
                    running.Add(id, (fingerprint, taskToRun));
                }
            }
        }

        // Trigger the Lazy outside gate and diskGate so synchronous prefixes of action never run under global locks.
        return taskToRun.Value;
    }

    private async Task<CallToolResult> Execute(Receipt receipt, string file, bool isAnonymous, Func<Task<CallToolResult>> action, Func<Guid, Task<CallToolResult>>? operationResult)
    {
        CallToolResult result;
        Guid? operation;
        bool accepted;
        try
        {
            result = await action();
            var data = result.StructuredContent;
            operation = data is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("operationId", out var id) && id.TryGetGuid(out var parsed) ? parsed : null;
            accepted = operation.HasValue && data is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("accepted", out var flag) && flag.ValueKind == JsonValueKind.True;
            string state;
            if (accepted)
            {
                state = "Accepted";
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

            using (AcquireDiskGateScope())
            {
                lock (gate)
                {
                    Write(file, receipt with { State = state, EndedAt = DateTimeOffset.UtcNow, OperationId = operation }, overwrite: true);
                    if (isAnonymous && !(accepted && operation.HasValue && operationResult != null))
                        running.Remove(receipt.Id);
                }
            }
        }
        catch
        {
            try
            {
                using (AcquireDiskGateScope())
                {
                    lock (gate)
                    {
                        Write(file, receipt with { State = "RequiresVerification", EndedAt = DateTimeOffset.UtcNow }, overwrite: true);
                        running.Remove(receipt.Id);
                    }
                }
            }
            catch
            {
                lock (gate) running.Remove(receipt.Id);
            }
            throw;
        }

        if (accepted && operation.HasValue && operationResult != null)
        {
            Task<CallToolResult>? pending = null;
            try
            {
                pending = operationResult(operation.Value);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
            {
                // Operation already finished and was released; preserve the durable Accepted receipt without overwriting it.
                if (isAnonymous)
                {
                    lock (gate) running.Remove(receipt.Id);
                }
            }
            catch
            {
                if (isAnonymous)
                {
                    lock (gate) running.Remove(receipt.Id);
                }
            }

            if (pending is not null)
            {
                lock (gate) operations[receipt.Id] = pending;
                _ = TrackOperation(receipt, file, isAnonymous, operation.Value, pending);
            }
        }

        return result;
    }

    private async Task TrackOperation(Receipt receipt, string file, bool isAnonymous, Guid id, Task<CallToolResult> pending)
    {
        try
        {
            var result = await pending;
            using (AcquireDiskGateScope())
            {
                lock (gate)
                {
                    if (File.Exists(file))
                        Write(file, receipt with { State = result.IsError == true ? "RequiresVerification" : "Completed",
                            EndedAt = DateTimeOffset.UtcNow, OperationId = id }, overwrite: true);
                }
            }
        }
        catch { /* The durable Accepted receipt remains available for reconciliation. */ }
        finally
        {
            if (isAnonymous)
            {
                lock (gate)
                {
                    running.Remove(receipt.Id);
                    operations.Remove(receipt.Id);
                }
            }
        }
    }

    public object List(int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 100) throw new ArgumentException(L.Get("Api_OffsetLimit100"));
        using (AcquireDiskGateScope())
        {
            lock (gate)
            {
                var records = ReadAll().OrderByDescending(record => record.StartedAt).ToArray();
                return new { total = records.Length, offset, entries = records.Skip(offset).Take(limit)
                    .Select(record => new { record.Id, record.Tool, record.ApiId, record.ResourceIds, record.State, record.StartedAt, record.EndedAt, record.OperationId,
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
                if (!new[] { "vmId", "sessionId", "handle", "target", "diskId", "gpuInstanceId", "operationId", "subscriptionId" }.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) continue;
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
        using (AcquireDiskGateScope())
        {
            lock (gate)
            {
                if (running.TryGetValue(id, out var entry) && (!entry.Result.IsValueCreated || !entry.Result.Value.IsCompleted))
                    throw new InvalidOperationException(L.Get("Journal_StillRunning"));
                if (operations.TryGetValue(id, out var pending) && !pending.IsCompleted)
                    throw new InvalidOperationException(L.Get("Journal_CoreOpStillRunning"));
                string file = Path.Combine(directory, id + ".json");
                Receipt? receipt = null;
                bool corrupted = false;
                try
                {
                    receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(file), Json);
                    if (receipt is null) corrupted = true;
                }
                catch (JsonException)
                {
                    corrupted = true;
                }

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

    private IEnumerable<Receipt> ReadAll()
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            Receipt? parsed = null;
            try { parsed = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(file), Json); }
            catch { continue; }
            if (parsed is not null) yield return parsed;
        }
    }

    private void Prune()
    {
        foreach (var receipt in ReadAll().Where(record => record.State is "Completed" or "Failed" && DateTimeOffset.UtcNow - record.EndedAt > TimeSpan.FromDays(7)).ToList())
        {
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
            if (running.TryGetValue(fileId, out var run) && (!run.Result.IsValueCreated || !run.Result.Value.IsCompleted)) continue;
            if (operations.TryGetValue(fileId, out var op) && !op.IsCompleted) continue;

            Receipt? parsed = null;
            bool corrupted = false;
            try
            {
                parsed = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(file), Json);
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
                JsonSerializer.Serialize(stream, receipt, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string Canonical(JsonElement value, int depth = 0)
    {
        if (depth > 64)
            throw new ArgumentException(L.Format("Codec_MaxDepthExceeded", 64));
        return value.ValueKind switch
        {
            JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal).Select(property => JsonSerializer.Serialize(property.Name, Json) + ":" + Canonical(property.Value, depth + 1))) + "}",
            JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(item => Canonical(item, depth + 1))) + "]",
            JsonValueKind.Undefined => "null", _ => value.GetRawText()
        };
    }

    public void Dispose()
    {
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
