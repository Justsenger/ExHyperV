using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Localization;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Hosting;

// Persist identifiers and outcomes, never request arguments, passwords or full result payloads.
public sealed class InvocationJournal
{
    public sealed record Receipt(string Id, string Fingerprint, string Tool, string State, DateTimeOffset StartedAt,
        DateTimeOffset? EndedAt = null, Guid? OperationId = null, string? ApiId = null, IReadOnlyDictionary<string, string>? ResourceIds = null);
    private readonly string directory;
    private readonly object gate = new();
    private readonly Dictionary<string, (string Fingerprint, Lazy<Task<CallToolResult>> Result)> running = [];
    private readonly Dictionary<string, Task> operations = [];

    internal static string StateDirectory => Environment.GetEnvironmentVariable("EXHYPERV_MCP_STATE_DIRECTORY")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "Mcp");
    public InvocationJournal() : this(Path.Combine(StateDirectory, "requests")) { }
    public InvocationJournal(string directory) { this.directory = Path.GetFullPath(directory); }

    public Task<CallToolResult> RunAsync(string? key, string tool, JsonElement arguments, Func<Task<CallToolResult>> action,
        Func<Guid, Task<CallToolResult>>? operationResult = null)
    {
        if (key?.Length > 128) throw new ArgumentException(L.Get("Journal_KeyTooLong"));
        string id = key == null ? Guid.NewGuid().ToString("N") : Hash(key);
        string fingerprint = Hash(tool + "\n" + Canonical(arguments));
        lock (gate)
        {
            if (running.TryGetValue(id, out var previous))
            {
                if (previous.Fingerprint != fingerprint) throw new ArgumentException(L.Get("Journal_KeyParamMismatch"));
                return previous.Result.Value;
            }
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
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            { JsonSerializer.Serialize(stream, receipt); stream.Flush(flushToDisk: true); }
            bool isAnonymous = key is null;
            var task = new Lazy<Task<CallToolResult>>(() => Execute(receipt, file, isAnonymous, action, operationResult), LazyThreadSafetyMode.ExecutionAndPublication);
            running.Add(id, (fingerprint, task));
            return task.Value;
        }
    }

    private async Task<CallToolResult> Execute(Receipt receipt, string file, bool isAnonymous, Func<Task<CallToolResult>> action, Func<Guid, Task<CallToolResult>>? operationResult)
    {
        try
        {
            var result = await action();
            var data = result.StructuredContent;
            Guid? operation = data is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("operationId", out var id) && id.TryGetGuid(out var parsed) ? parsed : null;
            bool accepted = operation.HasValue && data is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("accepted", out var flag) && flag.ValueKind == JsonValueKind.True;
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
            lock (gate)
            {
                Write(file, receipt with { State = state, EndedAt = DateTimeOffset.UtcNow, OperationId = operation });
                if (isAnonymous && !(accepted && operation.HasValue && operationResult != null))
                    running.Remove(receipt.Id);
            }
            if (accepted && operation.HasValue && operationResult != null)
            {
                var pending = operationResult(operation.Value);
                lock (gate) operations[receipt.Id] = pending;
                _ = TrackOperation(receipt, file, isAnonymous, operation.Value, pending);
            }
            return result;
        }
        catch
        {
            lock (gate)
            {
                Write(file, receipt with { State = "RequiresVerification", EndedAt = DateTimeOffset.UtcNow });
                if (isAnonymous) running.Remove(receipt.Id);
            }
            throw;
        }
    }

    private async Task TrackOperation(Receipt receipt, string file, bool isAnonymous, Guid id, Task<CallToolResult> pending)
    {
        try
        {
            var result = await pending;
            lock (gate)
                if (File.Exists(file)) Write(file, receipt with { State = result.IsError == true ? "RequiresVerification" : "Completed",
                    EndedAt = DateTimeOffset.UtcNow, OperationId = id });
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
        lock (gate)
        {
            var records = ReadAll().OrderByDescending(record => record.StartedAt).ToArray();
            return new { total = records.Length, offset, entries = records.Skip(offset).Take(limit)
                .Select(record => new { record.Id, record.Tool, record.ApiId, record.ResourceIds, record.State, record.StartedAt, record.EndedAt, record.OperationId,
                    sameProcess = running.ContainsKey(record.Id), needsVerification = record.State is "Running" or "Accepted" or "RequiresVerification" }) };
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
        lock (gate)
        {
            if (running.TryGetValue(id, out var entry) && !entry.Result.Value.IsCompleted) throw new InvalidOperationException(L.Get("Journal_StillRunning"));
            if (operations.TryGetValue(id, out var pending) && !pending.IsCompleted) throw new InvalidOperationException(L.Get("Journal_CoreOpStillRunning"));
            string file = Path.Combine(directory, id + ".json");
            var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(file))!;
            if (!verified && receipt.State is "Running" or "Accepted" or "RequiresVerification") throw new InvalidOperationException(L.Get("Journal_VerifyBeforeForget"));
            File.Delete(file); running.Remove(id); operations.Remove(id);
        }
    }

    private IEnumerable<Receipt> ReadAll()
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            Receipt? parsed = null;
            try { parsed = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(file)); }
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
        // Evict oldest finished anonymous records (including anonymous RequiresVerification) while keeping explicit 64-char requestKey receipts.
        var oldest = ReadAll()
            .Where(r => r.Id.Length == 32
                && r.State is "Completed" or "Failed" or "RequiresVerification"
                && (!running.TryGetValue(r.Id, out var run) || run.Result.Value.IsCompleted)
                && (!operations.TryGetValue(r.Id, out var op) || op.IsCompleted))
            .OrderBy(r => r.EndedAt ?? r.StartedAt)
            .Take(count)
            .ToList();
        foreach (var receipt in oldest)
        {
            try { File.Delete(Path.Combine(directory, receipt.Id + ".json")); } catch { }
            running.Remove(receipt.Id);
            operations.Remove(receipt.Id);
        }
    }
    private static void Write(string file, Receipt receipt)
    {
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, receipt); stream.Flush(flushToDisk: true); }
            File.Move(temporary, file, overwrite: true);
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
            JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal).Select(property => JsonSerializer.Serialize(property.Name) + ":" + Canonical(property.Value, depth + 1))) + "}",
            JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(item => Canonical(item, depth + 1))) + "]",
            JsonValueKind.Undefined => "null", _ => value.GetRawText()
        };
    }
}
