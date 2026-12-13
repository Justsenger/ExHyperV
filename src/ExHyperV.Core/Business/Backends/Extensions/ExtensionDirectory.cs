using System.Buffers.Binary;
using System.Security.Cryptography;
using ExHyperV.ConsoleIpc;

namespace ExHyperV.Extensions;

internal sealed record ExtensionModule(
    string SlotId, string Name, string Description, string Version, string Service,
    string Authorization, string[] Capabilities, string[] Restricted, string? DiagnosticId, string? IconHash)
{
    // A published summary may be displayed but must never authorize an operation.
    public bool OnDemand { get; init; }
    internal bool Allows(string capability) => !OnDemand && Service == "ready" && Authorization is "granted" or "target" or "partial"
        && ExtensionFeatures.Owner(capability) == SlotId && Capabilities.Contains(capability) && !Restricted.Contains(capability);
}

internal sealed record ExtensionSnapshot(long Revision, ExtensionModule[] Modules)
{
    internal ExtensionModule? Console => Modules.FirstOrDefault(m => m.SlotId == ExtensionFeatures.ConsoleSlot);
}

// A channel is shared by role and endpoint. Authorization is queried for each caller and never cached here.
internal sealed class ExtensionDirectory(int role, ExtensionSlotDiscovery discovery) : IDisposable
{
    private sealed class Connection(ExtensionSlotRegistration registration) : IDisposable
    {
        internal readonly ExtensionSlotRegistration Registration = registration;
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly CancellationTokenSource Lifetime = new();
        internal ConsoleIpcChannel? Channel;
        internal ExtensionModule? Metadata;
        internal string? Language;
        internal byte[]? Icon;
        internal long Changes;
        internal long DescribedAt;
        public void Dispose()
        {
            Lifetime.Cancel();
            Interlocked.Exchange(ref Channel, null)?.Dispose();
        }
    }

    private readonly object sync = new();
    private readonly Dictionary<string, Connection> connections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim scan = new(1, 1);
    private long revision;
    private bool disposed;
    internal event Action? Changed;

    internal async Task<ExtensionSnapshot> InspectAsync(string subject, string language, CancellationToken token)
    {
        List<Connection> current;
        await scan.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var slots = await Task.Run(discovery.Discover, token).WaitAsync(token).ConfigureAwait(false);
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                foreach (var pair in connections.ToArray())
                {
                    if (slots.Contains(pair.Value.Registration)) continue;
                    connections.Remove(pair.Key);
                    pair.Value.Dispose();
                }
                current = new(slots.Count);
                foreach (var slot in slots)
                {
                    if (!connections.TryGetValue(slot.SlotId, out var connection))
                        connections.Add(slot.SlotId, connection = new(slot));
                    current.Add(connection);
                }
            }
        }
        finally { scan.Release(); }

        var modules = await Task.WhenAll(current.Select(c => InspectSlot(c, subject, language, token))).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var conflicts = modules.SelectMany(m => m.Capabilities).GroupBy(c => c)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < modules.Length; i++)
        {
            var m = modules[i];
            var bad = m.Capabilities.Where(c => conflicts.Contains(c)
                || ExtensionFeatures.Owner(c) is { } owner && owner != m.SlotId).ToArray();
            if (bad.Length != 0)
                modules[i] = m with
                {
                    Restricted = m.Restricted.Union(bad).ToArray(), DiagnosticId = "EXT-CAP-01",
                    Authorization = m.Authorization is "granted" or "target" ? "partial" : m.Authorization
                };
        }
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current.Count != connections.Count || current.Any(c => c.Lifetime.IsCancellationRequested))
                throw new IOException("EXT-001");
            return new(Interlocked.Increment(ref revision), modules);
        }
    }

    private static ExtensionModule Failure(ExtensionSlotRegistration slot, string state, string? code) =>
        new(ExtensionSlotDiscovery.IsValidSlotId(slot.SlotId) ? slot.SlotId : "invalid-" +
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(slot.SlotId)))[..12],
            "", "", "", state, "unknown", [], [], code, null);

    private async Task<ExtensionModule> InspectSlot(Connection entry, string subject, string language, CancellationToken token)
    {
        var slot = entry.Registration;
        if (slot.Status != ExtensionSlotStatus.Valid)
            return Failure(slot, slot.Status == ExtensionSlotStatus.Conflict ? "conflict" : "invalid", slot.DiagnosticId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, entry.Lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var ct = deadline.Token;
        bool entered = false;
        try
        {
            await entry.Gate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            if (slot.DirectoryFile is { } file)
            {
                entry.Metadata = null;
                entry.Icon = null;
                var data = await Task.Run(() => discovery.ReadDirectory(file), ct).WaitAsync(ct).ConfigureAwait(false);
                var result = ParseDirectory(slot, data, language, DateTimeOffset.UtcNow, out var icon);
                ct.ThrowIfCancellationRequested();
                entry.Icon = icon;
                entry.Metadata = result;
                return result;
            }
            for (int attempt = 0; ; attempt++)
            {
                bool reused = entry.Channel is { Closed: false };
                try
                {
                    if (!reused)
                    {
                        var peer = new RegisteredPeer(discovery, slot);
                        var channel = await ConsoleIpcChannel.Open(peer, role, false, packet =>
                        {
                            if (packet.Session != 0 || packet.Type is not (IpcMessage.SnapshotChanged or IpcMessage.Revoked))
                                throw new IpcFailure(IpcFailure.Incompatible);
                            Interlocked.Increment(ref entry.Changes);
                            Changed?.Invoke();
                        }, ct, 0).ConfigureAwait(false);
                        entry.Channel = channel;
                        if (entry.Lifetime.IsCancellationRequested) { channel.Dispose(); ct.ThrowIfCancellationRequested(); }
                        entry.Language = null;
                    }
                    var pipe = entry.Channel!;
                    long start = Interlocked.Read(ref entry.Changes);
                    if (entry.Language != language || entry.Metadata == null || entry.DescribedAt != start)
                    {
                        using var r = await pipe.Call(IpcMessage.Describe, 0, w => w.Text(language), ct).ConfigureAwait(false);
                        var metadata = ReadMetadata(slot, r);
                        if (metadata.IconHash != entry.Metadata?.IconHash) entry.Icon = null;
                        entry.Metadata = metadata;
                        entry.Language = language;
                        entry.DescribedAt = start;
                    }
                    using var status = await pipe.Call(IpcMessage.InspectHost, 0, w => w.Text(subject), ct).ConfigureAwait(false);
                    var result = ReadStatus(entry.Metadata, status);
                    ct.ThrowIfCancellationRequested();
                    if (start != Interlocked.Read(ref entry.Changes) || pipe.Closed)
                    {
                        entry.Language = null;
                        if (attempt == 0) continue;
                        return Failure(slot, "offline", "EXT-001");
                    }
                    return result;
                }
                catch (IOException ex) when (reused && attempt == 0 && ex is not IpcFailure { Code: not IpcFailure.Unavailable })
                {
                    Interlocked.Exchange(ref entry.Channel, null)?.Dispose();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IpcFailure { Code: IpcFailure.Denied })
        {
            if (entered) { entry.Metadata = null; entry.Icon = null; }
            return Failure(slot, "denied", ex is UnauthorizedAccessException ? "EXT-TRUST-02" : "EXT-403");
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IpcFailure { Code: IpcFailure.Incompatible })
        {
            if (entered) Interlocked.Exchange(ref entry.Channel, null)?.Dispose();
            return Failure(slot, "incompatible", "EXT-002");
        }
        catch (Exception)
        {
            return entered && entry.Metadata is { } previous && !entry.Lifetime.IsCancellationRequested
                ? previous with { Service = "offline", DiagnosticId = "EXT-001", Capabilities = [] }
                : Failure(slot, "offline", "EXT-001");
        }
        finally { if (entered) entry.Gate.Release(); }
    }

    // Bind the already validated endpoint to this specific catalog generation.
    private sealed class RegisteredPeer(ExtensionSlotDiscovery source, ExtensionSlotRegistration slot)
        : ConsoleIpcDiscovery(slotId: slot.SlotId)
    {
        internal override Stream Open() => source.Open(slot.Endpoint!);
    }

    internal static ExtensionModule ParseDirectory(ExtensionSlotRegistration slot, byte[] data, string language,
        DateTimeOffset now, out byte[]? icon)
    {
        icon = null;
        if (data.Length is <= 0 or > 196608 || slot.DirectoryFile is not { } file ||
            Convert.ToHexString(SHA256.HashData(data)) != file.Digest) throw new InvalidDataException();
        using var r = new IpcReader(data);
        if (r.ReadUInt32() != 0x52445845 || r.ReadUInt32() != 1 || r.String() != slot.SlotId)
            throw new InvalidDataException();
        long validUntil = r.ReadInt64();
        var zh = ReadMetadata(slot, r);
        var en = ReadMetadata(slot, r);
        if (zh.Version != en.Version || zh.IconHash != en.IconHash || !zh.Capabilities.SequenceEqual(en.Capabilities))
            throw new InvalidDataException();
        var module = ReadStatus(language == "en" ? en : zh, r) with { OnDemand = true };
        var png = r.Bytes(r.Count(128 * 1024));
        if (r.BaseStream.Position != r.BaseStream.Length || validUntil < 0) throw new InvalidDataException();
        if (module.IconHash is { } hash && ValidIcon(png, hash)) icon = png;
        else module = module with { IconHash = null };
        if (validUntil != 0 && validUntil <= now.ToUnixTimeSeconds())
            return module with { Authorization = "unknown", Restricted = [], DiagnosticId = null };
        return module;
    }

    private static ExtensionModule ReadMetadata(ExtensionSlotRegistration slot, IpcReader r)
    {
        string Field(int limit, bool required = true)
        {
            string value = r.SafeReason() ?? "";
            if (required && value.Length == 0 || value.Length > limit || value.IndexOfAny(['<', '>', '\\']) >= 0 || value.Contains("://", StringComparison.Ordinal))
                throw new InvalidDataException();
            return value;
        }
        string name = Field(96), description = Field(320, false), version = Field(48);
        string? hash = r.Text();
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit)) hash = null;
        string[] capabilities = new string[r.Count(ExtensionSlotDiscovery.MaxCapabilitiesPerSlot)];
        for (int i = 0; i < capabilities.Length; i++)
        {
            string capability = r.String();
            if (!ExtensionSlotDiscovery.IsValidCapability(capability) || capabilities.Contains(capability))
                throw new InvalidDataException();
            capabilities[i] = capability;
        }
        return new(slot.SlotId, name, description, version, "offline", "unknown", capabilities, [], null, hash?.ToUpperInvariant());
    }

    private static ExtensionModule ReadStatus(ExtensionModule module, IpcReader r)
    {
        string service = r.ReadInt32() switch { 6 => "ready", 5 => "incompatible", 3 => "denied", _ => "offline" };
        string grant = r.ReadInt32() switch
        {
            1 => "granted", 2 => "denied", 3 => "expired", 4 => "target", 5 => "partial", _ => "unknown"
        };
        var restricted = new string[r.Count(module.Capabilities.Length)];
        for (int i = 0; i < restricted.Length; i++)
        {
            restricted[i] = r.String();
            if (!module.Capabilities.Contains(restricted[i])) throw new InvalidDataException();
        }
        if (grant == "partial" && restricted.Length == 0) throw new InvalidDataException();
        return module with { Service = service, Authorization = grant, Restricted = restricted, DiagnosticId = r.Diagnostic() };
    }

    internal async Task<byte[]?> IconAsync(string slot, string hash, CancellationToken token)
    {
        Connection? entry;
        lock (sync) connections.TryGetValue(slot, out entry);
        if (entry == null) return null;
        await entry.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (entry.Lifetime.IsCancellationRequested || hash != entry.Metadata?.IconHash) return null;
            if (entry.Icon != null) return entry.Icon;
            if (entry.Channel is not { Closed: false } channel) return null;
            using var r = await channel.Call(IpcMessage.ReadIcon, 0, w => w.Text(hash), token).ConfigureAwait(false);
            var bytes = r.Bytes(r.Count(128 * 1024));
            if (!ValidIcon(bytes, hash) || entry.Lifetime.IsCancellationRequested) return null;
            return entry.Icon = bytes;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
        finally { entry.Gate.Release(); }
    }

    internal static bool ValidIcon(byte[] bytes, string hash) =>
        bytes.Length >= 33 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        && bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)
        && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)) is > 0 and <= 256
        && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)) is > 0 and <= 256
        && Convert.ToHexString(SHA256.HashData(bytes)) == hash;

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            foreach (var item in connections.Values) item.Dispose();
            connections.Clear();
        }
    }
}
