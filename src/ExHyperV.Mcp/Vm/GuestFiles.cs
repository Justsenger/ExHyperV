using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Vm;

internal sealed class GuestFileException() : Exception(L.Get("Guest_File"));

internal sealed class GuestFiles(GuestSessions sessions, IReadOnlyList<string>? roots)
{
    internal const long MaxBytes = 4L << 30;
    private const int Block = 512 * 1024;
    internal sealed record Entry(string Name, bool Directory, long Size);
    private readonly List<object> files = [];
    private readonly IReadOnlyList<string> allowed = roots ?? [Path.Combine(InvocationJournal.StateDirectory, "file-share")];

    internal static Entry[] Validate(IEnumerable<Entry> source)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var entries = new List<Entry>();
        foreach (var item in source)
        {
            if (item.Size < 0 || item.Size > MaxBytes - total || !names.Add(item.Name) || names.Count > 10000 ||
                item.Name.Length > 0 && item.Name.Split('\\').Any(part => part is "" or "." or ".."
                    || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new GuestFileException();
            total += item.Size;
            entries.Add(item);
        }
        if (entries.Count == 0 || entries[0].Name.Length != 0 || !entries[0].Directory && entries.Count > 1)
            throw new GuestFileException();
        return entries.ToArray();
    }

    private IEnumerable<Entry> LocalTree(string root, string path, bool recursive)
    {
        LocalFilePaths.ValidateIsoSource(path, allowed);
        string name = path == root ? "" : Path.GetRelativePath(root, path);
        if (!Directory.Exists(path)) { yield return new(name, false, new FileInfo(path).Length); yield break; }
        if (!recursive) throw new GuestFileException();
        yield return new(name, true, 0);
        foreach (string child in Directory.EnumerateFileSystemEntries(path))
            foreach (var entry in LocalTree(root, child, true)) yield return entry;
    }

    internal async Task<CallToolResult> CopyAsync(GuestTarget target, bool push, string hostPath, string guestPath,
        bool recursive, bool overwrite, CancellationToken token)
    {
        string host = LocalFilePaths.ValidateIsoSource(hostPath, allowed);
        string guest = LocalFilePaths.Normalize(guestPath);
        try
        {
            await sessions.InvokeAsync(target, GuestCommands.Files, new { transfer = true }, token, async (process, ct) =>
            {
                async Task<JsonElement> Send(object request)
                {
                    string line = Convert.ToBase64String(Encoding.UTF8.GetBytes(McpJson.Serialize(request)));
                    await process.StandardInput.WriteLineAsync(line.AsMemory(), ct);
                    string response = await process.StandardOutput.ReadLineAsync(ct) ?? throw new GuestFileException();
                    using var json = JsonDocument.Parse(Convert.FromBase64String(response));
                    return json.RootElement.Clone();
                }

                var entries = push ? Validate(LocalTree(host, host, recursive)) :
                    Validate((await Send(new { op = "list", path = guest, recursive })).GetProperty("entries").EnumerateArray()
                        .Select(e => new Entry(e.GetProperty("name").GetString()!, e.GetProperty("directory").GetBoolean(),
                            e.GetProperty("size").GetInt64())));
                foreach (var item in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string local = LocalFilePaths.ValidateIsoSource(Path.Combine(host, item.Name), allowed);
                    string path = Path.Combine(guest, item.Name);
                    if (item.Directory)
                    {
                        if (push) await Send(new { op = "mkdir", path });
                        else Directory.CreateDirectory(local);
                        continue;
                    }
                    var hashes = push ? await PushAsync(Send, local, path, item.Size, overwrite, ct) :
                        await PullAsync(Send, local, path, item.Size, overwrite, ct);
                    files.Add(new { hostPath = local, guestPath = path, size = item.Size, sha256 = hashes.Host,
                        hostSha256 = hashes.Host, guestSha256 = hashes.Guest, verified = true });
                }
                await process.StandardInput.WriteLineAsync("done");
            });
            return ToolReply.Result(new { files });
        }
        catch (CredentialUnavailableException) { throw; }
        catch (Exception ex)
        {
            bool timedOut = ex is OperationCanceledException;
            return ToolReply.Result(new { files, timedOut, errorKind = timedOut ? "Timeout" : "TransferFailed",
                error = L.Get(timedOut ? "Guest_Timeout" : "Guest_File") }, true);
        }
    }

    private async Task<(string Host, string Guest)> PushAsync(Func<object, Task<JsonElement>> send, string local,
        string path, long size, bool overwrite, CancellationToken token)
    {
        using var source = LocalFilePaths.OpenIsoSource(local, allowed);
        using var stream = source.OpenRead();
        if (stream.Length != size) throw new GuestFileException();
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        await send(new { op = "begin", path, temp, overwrite });
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[Block];
            for (long offset = 0; offset < size;)
            {
                int n = await stream.ReadAsync(buffer, token);
                if (n == 0) throw new GuestFileException();
                hash.AppendData(buffer, 0, n);
                await send(new { op = "append", path = temp, offset, data = Convert.ToBase64String(buffer, 0, n) });
                offset += n;
            }
            string hostHash = Convert.ToHexString(hash.GetHashAndReset());
            string guestHash = (await send(new { op = "hash", path = temp })).GetProperty("hash").GetString()!;
            if (hostHash != guestHash) throw new GuestFileException();
            await send(new { op = "commit", path, temp, overwrite });
            return (hostHash, guestHash);
        }
        catch
        {
            if (!token.IsCancellationRequested)
                try { await send(new { op = "discard", path = temp }); } catch { }
            throw;
        }
    }

    private async Task<(string Host, string Guest)> PullAsync(Func<object, Task<JsonElement>> send, string local,
        string path, long size, bool overwrite, CancellationToken token)
    {
        if (!overwrite && File.Exists(local)) throw new GuestFileException();
        string folder = Path.GetDirectoryName(local)!;
        Directory.CreateDirectory(folder);
        using var parent = LocalFilePaths.OpenIsoSource(folder, allowed, destinationDirectory: true);
        string temp = Path.Combine(parent.Path, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                for (long offset = 0; offset < size;)
                {
                    int length = (int)Math.Min(size - offset, Block);
                    var reply = await send(new { op = "read", path, offset, length });
                    var data = reply.GetProperty("data").GetBytesFromBase64();
                    if (data.Length == 0 || data.Length > length) throw new GuestFileException();
                    hash.AppendData(data);
                    await output.WriteAsync(data, token);
                    offset += data.Length;
                }
            }
            string hostHash = Convert.ToHexString(hash.GetHashAndReset());
            string guestHash = (await send(new { op = "hash", path })).GetProperty("hash").GetString()!;
            if (hostHash != guestHash) throw new GuestFileException();
            File.Move(temp, local, overwrite);
            return (hostHash, guestHash);
        }
        finally { File.Delete(temp); }
    }
}
