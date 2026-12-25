using System.Diagnostics;
using ExHyperV.Tools;
using System.Collections.Immutable;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExHyperV.Mcp.Localization;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Hosting;

// Protocol task state is durable; Windows/Core execution remains in the creating process.
// A restarted process reports interrupted work for reconciliation instead of replaying writes.
public sealed class PersistentTaskStore : IMcpTaskStore, IDisposable
{
    private static readonly StoreJsonContext Json = new(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private readonly string directory;
    private readonly string instance = Guid.NewGuid().ToString("N");
    private readonly object gate = new();
    private readonly object disposeSync = new();
    private readonly Dictionary<string, McpTaskInfo> tasks = [];
    private readonly FileStream ownerLock;
    private readonly Mutex diskGate;
    internal const int MaxDiskTasks = 1024;
    internal const int MaxPersistedInlineMediaChars = 65536;
    private static readonly TimeSpan DiskGateTimeout = TimeSpan.FromSeconds(15);
    private int activeDiskGateUsers;
    private bool disposing;
    public event Action<InputResponseReceivedEventArgs>? InputResponseReceived;

    public PersistentTaskStore() : this(Path.Combine(InvocationJournal.StateDirectory, "tasks")) { }
    public PersistentTaskStore(string directory)
    {
        this.directory = Path.GetFullPath(directory);
        LocalFilePaths.EnsurePrivateDirectory(this.directory);
        string key = Path.TrimEndingDirectorySeparator(this.directory).ToUpperInvariant();
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        diskGate = MutexAcl.Create(false, @"Local\ExHyperV.Mcp.Tasks." + hash, out _, CreateMutexSecurity());
        try
        {
            ownerLock = new FileStream(Path.Combine(this.directory, instance + ".lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch
        {
            diskGate.Dispose();
            throw;
        }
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

    private readonly struct DiskGateScope(PersistentTaskStore owner) : IDisposable
    {
        public void Dispose() => owner.ReleaseDiskGateScope();
    }

    private DiskGateScope AcquireDiskGateScope(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (disposeSync)
        {
            ObjectDisposedException.ThrowIf(disposing, this);
            activeDiskGateUsers++;
        }

        bool acquired = false;
        try
        {
            AcquireDiskGateCore(cancellationToken);
            acquired = true;
            return new DiskGateScope(this);
        }
        finally
        {
            if (!acquired)
                DecrementDiskGateUsers();
        }
    }

    private void AcquireDiskGateCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (cancellationToken.CanBeCanceled)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny([diskGate, cancellationToken.WaitHandle], DiskGateTimeout);
            }
            catch (AbandonedMutexException)
            {
                signaled = 0;
            }
            if (signaled == 1) cancellationToken.ThrowIfCancellationRequested();
            if (signaled == WaitHandle.WaitTimeout) throw new TimeoutException(L.Get("Task_LockTimeout"));
            return;
        }

        bool acquired;
        try
        {
            acquired = diskGate.WaitOne(DiskGateTimeout);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
        if (!acquired) throw new TimeoutException(L.Get("Task_LockTimeout"));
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

    public Task<McpTaskInfo> CreateTaskAsync(CancellationToken cancellationToken = default)
    {
        using var diskLock = AcquireDiskGateScope(cancellationToken);
        lock (gate)
        {
            SweepForCreation();
            if (tasks.Count >= 256) throw new InvalidOperationException(L.Get("Task_MaxTasks"));
            var now = DateTimeOffset.UtcNow;
            var info = new McpTaskInfo(instance + "-" + Guid.NewGuid().ToString("N"), McpTaskStatus.Working, now, now, TimeToLive: TimeSpan.FromHours(24), PollIntervalMs: 1000);
            Save(info);
            tasks.Add(info.TaskId, info);
            return Task.FromResult(info);
        }
    }

    public Task<McpTaskInfo?> GetTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ValidateId(taskId);
        lock (gate)
        {
            if (tasks.TryGetValue(taskId, out var memInfo)) return Task.FromResult<McpTaskInfo?>(memInfo);
        }

        using var diskLock = AcquireDiskGateScope(cancellationToken);
        lock (gate)
        {
            if (tasks.TryGetValue(taskId, out var memInfo)) return Task.FromResult<McpTaskInfo?>(memInfo);
            string file = FileName(taskId);
            if (!File.Exists(file)) return Task.FromResult<McpTaskInfo?>(null);
            // Another live server owns its execution and input waiters.
            if (OwnerAlive(taskId[..32])) throw new InvalidOperationException(L.Get("Task_OwnedByAnotherProcess"));

            McpTaskInfo? info;
            try
            {
                info = JsonSerializer.Deserialize(File.ReadAllText(file), Json.McpTaskInfo);
            }
            catch (JsonException)
            {
                info = null;
            }

            if (info is null)
            {
                var fileTime = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                return Task.FromResult<McpTaskInfo?>(new McpTaskInfo(
                    taskId,
                    McpTaskStatus.Failed,
                    fileTime,
                    fileTime,
                    Error: JsonSerializer.SerializeToElement(new JsonObject { ["code"] = -32603, ["message"] = L.Get("Task_OwnerExited") }, Json.JsonObject)));
            }

            if (!Terminal(info.Status)) info = info with
            {
                Status = McpTaskStatus.Failed, InputRequests = null,
                Error = JsonSerializer.SerializeToElement(new JsonObject { ["code"] = -32603, ["message"] = L.Get("Task_OwnerExited") }, Json.JsonObject)
            };
            return Task.FromResult<McpTaskInfo?>(info);
        }
    }

    public Task SetCompletedAsync(string taskId, JsonElement result, CancellationToken cancellationToken = default)
    { Update(taskId, info => info with { Status = McpTaskStatus.Completed, Result = result.Clone(), InputRequests = null }); return Task.CompletedTask; }
    public Task SetFailedAsync(string taskId, JsonElement error, CancellationToken cancellationToken = default)
    { Update(taskId, info => info with { Status = McpTaskStatus.Failed, Error = error.Clone(), InputRequests = null }); return Task.CompletedTask; }
    public Task<bool> SetCancelledAsync(string taskId, CancellationToken cancellationToken = default)
    {
        // SDK cancellation terminates the protocol request. Core operation IDs remain queryable.
        return Task.FromResult(Update(taskId, info => info with { Status = McpTaskStatus.Cancelled, InputRequests = null,
            StatusMessage = L.Get("Task_CancelledStatus") }));
    }

    public Task SetInputRequestsAsync(string taskId, IDictionary<string, InputRequest> inputRequests, CancellationToken cancellationToken = default)
    {
        Update(taskId, info => info with { Status = McpTaskStatus.InputRequired,
            InputRequests = (info.InputRequests ?? ImmutableDictionary<string, InputRequest>.Empty).ToImmutableDictionary().SetItems(inputRequests) });
        return Task.CompletedTask;
    }

    public Task ResolveInputRequestsAsync(string taskId, IDictionary<string, InputResponse> inputResponses, CancellationToken cancellationToken = default)
    {
        List<KeyValuePair<string, InputResponse>> accepted = [];
        Update(taskId, info =>
        {
            var pending = (info.InputRequests ?? ImmutableDictionary<string, InputRequest>.Empty).ToImmutableDictionary();
            foreach (var pair in inputResponses)
                if (pending.ContainsKey(pair.Key)) { pending = pending.Remove(pair.Key); accepted.Add(pair); }
            return info with { InputRequests = pending, Status = pending.Count == 0 ? McpTaskStatus.Working : McpTaskStatus.InputRequired };
        });
        foreach (var pair in accepted) InputResponseReceived?.Invoke(new() { TaskId = taskId, RequestId = pair.Key, Response = pair.Value });
        return Task.CompletedTask;
    }

    public void Release(string taskId, bool verified = false, bool readOnlyMode = false)
    {
        ValidateId(taskId);
        using var diskLock = AcquireDiskGateScope(CancellationToken.None);
        lock (gate)
        {
            if (tasks.TryGetValue(taskId, out var info))
            {
                if (!Terminal(info.Status)) throw new InvalidOperationException(L.Get("Task_StillActive"));
                string ownedFile = FileName(taskId);
                if (File.Exists(ownedFile)) File.Delete(ownedFile);
                tasks.Remove(taskId);
                return;
            }
            if (readOnlyMode && !taskId.StartsWith(instance + "-", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException(L.Get("Task_ReadOnlyCrossProcessReleaseBlocked"));
            string file = FileName(taskId);
            if (!File.Exists(file)) return;
            if (OwnerAlive(taskId[..32])) throw new InvalidOperationException(L.Get("Task_ReleaseOwnerProcess"));
            McpTaskInfo? diskInfo;
            bool corrupted = false;
            try
            {
                diskInfo = JsonSerializer.Deserialize(File.ReadAllText(file), Json.McpTaskInfo);
                if (diskInfo is null) corrupted = true;
            }
            catch (JsonException)
            {
                diskInfo = null;
                corrupted = true;
            }

            if (corrupted)
            {
                if (!verified) throw new InvalidOperationException(L.Get("Task_InterruptedKeepReceipt"));
            }
            else if (!Terminal(diskInfo!.Status) && !verified)
            {
                throw new InvalidOperationException(L.Get("Task_InterruptedKeepReceipt"));
            }
            File.Delete(file);
        }
    }

    private bool Update(string id, Func<McpTaskInfo, McpTaskInfo> update)
    {
        ValidateId(id);
        using var diskLock = AcquireDiskGateScope(CancellationToken.None);
        lock (gate)
        {
            if (!tasks.TryGetValue(id, out var current) || Terminal(current.Status)) return false;
            var next = update(current) with { LastUpdatedAt = DateTimeOffset.UtcNow };
            Save(next); tasks[id] = next; return true;
        }
    }

    private void Save(McpTaskInfo info)
    {
        McpTaskInfo diskCopy = SanitizeForDisk(info);
        string file = FileName(info.TaskId);
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, diskCopy, Json.McpTaskInfo); stream.Flush(flushToDisk: true); }
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("McpTaskSaveFailed", TraceEventType.Warning, error: ex);
            throw;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    private static McpTaskInfo SanitizeForDisk(McpTaskInfo info)
    {
        if (info.Result is not { ValueKind: JsonValueKind.Object } resultObj
            || !resultObj.TryGetProperty("content", out var contentArr)
            || contentArr.ValueKind != JsonValueKind.Array)
        {
            return info;
        }

        bool needsTrim = false;
        foreach (var item in contentArr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("type", out var typeProp)
                && typeProp.GetString() is "image" or "audio"
                && item.TryGetProperty("data", out var dataProp)
                && dataProp.ValueKind == JsonValueKind.String
                && dataProp.GetString()!.Length > MaxPersistedInlineMediaChars)
            {
                needsTrim = true;
                break;
            }
        }

        if (!needsTrim) return info;

        var cloned = JsonNode.Parse(resultObj.GetRawText())!.AsObject();
        if (cloned["content"] is JsonArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JsonObject block
                    && block["type"]?.GetValue<string>() is "image" or "audio"
                    && block["data"]?.GetValue<string>() is { Length: > MaxPersistedInlineMediaChars } rawData)
                {
                    string mediaKind = block["type"]!.GetValue<string>();
                    arr[i] = new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = L.Format("Task_OmittedInlineMedia", mediaKind, rawData.Length)
                    };
                }
            }
        }

        return info with { Result = JsonSerializer.SerializeToElement(cloned, Json.JsonObject) };
    }

    private void SweepForCreation()
    {
        foreach (var info in tasks.Values.Where(info => Terminal(info.Status) && DateTimeOffset.UtcNow - info.LastUpdatedAt > TimeSpan.FromHours(24)).ToArray())
        { File.Delete(FileName(info.TaskId)); tasks.Remove(info.TaskId); }
        var receipts = new DirectoryInfo(directory).GetFiles("*.json");
        int count = receipts.Length;
        var expiry = DateTime.UtcNow.AddDays(-7);
        foreach (var receipt in receipts.Where(receipt => receipt.LastWriteTimeUtc < expiry))
        {
            try
            {
                string file = receipt.FullName;
                string fileId = Path.GetFileNameWithoutExtension(receipt.Name);
                McpTaskInfo? info = null;
                bool corrupted = false;
                try
                {
                    info = JsonSerializer.Deserialize(File.ReadAllText(file), Json.McpTaskInfo);
                    if (info is null) corrupted = true;
                }
                catch (JsonException)
                {
                    corrupted = true;
                }

                if (corrupted)
                {
                    string? ownerId = fileId.Length >= 32 && Guid.TryParseExact(fileId[..32], "N", out _) ? fileId[..32] : null;
                    if (ownerId is null || !OwnerAlive(ownerId))
                    {
                        File.Delete(file);
                        count--;
                    }
                    continue;
                }

                if (info!.TaskId.Length < 32 || !OwnerAlive(info.TaskId[..32]))
                {
                    File.Delete(file);
                    count--;
                }
            }
            catch { }
        }

        if (count < MaxDiskTasks) return;
        foreach (var receipt in receipts.OrderBy(receipt => receipt.LastWriteTimeUtc))
        {
            if (!File.Exists(receipt.FullName)) continue;
            string id = Path.GetFileNameWithoutExtension(receipt.Name);
            if (id.Length != 65 || (!tasks.ContainsKey(id) && OwnerAlive(id[..32]))) continue;
            McpTaskInfo? info;
            try { info = JsonSerializer.Deserialize(File.ReadAllText(receipt.FullName), Json.McpTaskInfo); }
            catch (JsonException) { continue; }
            if (info?.TaskId != id || !Terminal(info.Status)) continue;
            File.Delete(receipt.FullName);
            tasks.Remove(id);
            if (--count < MaxDiskTasks) return;
        }
        throw new InvalidOperationException(L.Get("Task_DiskLimit"));
    }

    private bool OwnerAlive(string id)
    {
        string file = Path.Combine(directory, id + ".lock");
        if (!File.Exists(file)) return false;
        try
        {
            using (var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }
            try { File.Delete(file); } catch { }
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static bool Terminal(McpTaskStatus status) => status is McpTaskStatus.Completed or McpTaskStatus.Failed or McpTaskStatus.Cancelled;
    private string FileName(string id) => Path.Combine(directory, id + ".json");
    private static void ValidateId(string id)
    {
        if (id.Length != 65 || id[32] != '-' || !Guid.TryParseExact(id[..32], "N", out _) || !Guid.TryParseExact(id[33..], "N", out _))
            throw new ArgumentException(L.Get("Task_InvalidId"));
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
        ownerLock.Dispose();
        try { File.Delete(Path.Combine(directory, instance + ".lock")); } catch { }
    }
}
