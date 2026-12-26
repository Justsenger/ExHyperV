using System.Collections.Concurrent;
using System.Threading.Channels;
using ExHyperV.ConsoleIpc;
using ExHyperV.Extensions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class ExtensionCatalogTests
{
    private static readonly string PinA = new('a', 64);
    private static readonly string PinB = new('b', 64);
    private static readonly string DeviceId = new('1', 64);

    private static ExtensionRawRegistration Registration(string id, string pipe) =>
        new(id, pipe, null, "S-1-5-18", PinA, true);

    private static ExtensionRawRegistration FileRegistration(byte[] bytes) =>
        new(ExtensionFeatures.GpuQuotaSlot, null, null, null, PinA, true,
            DirectoryImage: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TestExtension", "Directory.exe"),
            DirectorySha256: Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));

    private sealed class PublishedDirectory(byte[] data) : ExtensionSlotDiscovery
    {
        internal byte[] Data = data;
        internal bool Installed = true;
        internal int Opens;
        internal override IReadOnlyList<ExtensionSlotRegistration> Discover() =>
            Installed ? Resolve([FileRegistration(Data)]) : [];
        internal override byte[] ReadDirectory(ExtensionDirectoryFile file) => Data;
        internal override Stream Open(ExtensionEndpoint endpoint) { Opens++; throw new InvalidOperationException(); }
    }

    private static byte[] PublishedData(int authorization, long until = 0, string? slot = null)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(0x52445845u);
        writer.Write(1u);
        writer.Text(slot ?? ExtensionFeatures.GpuQuotaSlot);
        writer.Write(until);
        byte[] icon = CountingDevicePeer.Png;
        foreach (var label in new[] { "配额管理", "Quota manager" })
        {
            writer.Text(label);
            writer.Text("GPU");
            writer.Text("1.0");
            writer.Text(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(icon)));
            writer.Write(2);
            writer.Text(ExtensionFeatures.ComputeQuota);
            writer.Text(ExtensionFeatures.MemoryQuota);
        }
        writer.Write(6);
        writer.Write(authorization);
        writer.Write(0);
        writer.Text(null);
        writer.Write(icon.Length);
        writer.Write(icon);
        return bytes.ToArray();
    }

    [TestMethod]
    public async Task OnDemandDiscoveryReadsPublishedStateWithoutStartingAProcessOrOpeningAPipe()
    {
        var discovery = new PublishedDirectory(PublishedData(2));
        using var directory = new ExtensionDirectory(1, discovery);
        var initial = (await directory.InspectAsync("desktop", "zh-CN", default)).Modules.Single();
        Assert.IsTrue(initial.OnDemand);
        Assert.AreEqual("配额管理", initial.Name);
        Assert.AreEqual("denied", initial.Authorization);
        discovery.Data = PublishedData(1, DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds());
        var activated = (await directory.InspectAsync("desktop", "en", default)).Modules.Single();
        Assert.AreEqual("Quota manager", activated.Name);
        Assert.AreEqual("granted", activated.Authorization);
        Assert.IsFalse(activated.Allows(ExtensionFeatures.ComputeQuota));
        var image = await directory.IconAsync(activated.SlotId, activated.IconHash!, default);
        CollectionAssert.AreEqual(CountingDevicePeer.Png, image);
        discovery.Data = PublishedData(1, 1);
        var stale = (await directory.InspectAsync("desktop", "en", default)).Modules.Single();
        Assert.AreEqual("unknown", stale.Authorization);
        discovery.Installed = false;
        Assert.IsEmpty((await directory.InspectAsync("desktop", "en", default)).Modules);
        Assert.AreEqual(0, discovery.Opens);
    }

    [TestMethod]
    public void PublishedDirectoryRejectsAmbiguousRegistrationsAndUntrustedData()
    {
        var bytes = PublishedData(1);
        var raw = FileRegistration(bytes);
        var valid = ExtensionSlotDiscovery.Resolve([raw]).Single();
        Assert.AreEqual(ExtensionSlotStatus.Valid, valid.Status);
        foreach (var invalid in new[] { raw with { PipeName = "other" }, raw with { SlotId = "console" },
            raw with { DirectoryImage = @"\\invalid\share\file.exe" }, raw with { ProtectedPath = false },
            raw with { DirectorySha256 = null }, raw with { DirectoryImage = @"C:\temp\file.exe" } })
            Assert.AreEqual(ExtensionSlotStatus.Invalid, ExtensionSlotDiscovery.Resolve([invalid]).Single().Status);
        bytes[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => ExtensionDirectory.ParseDirectory(valid, bytes, "en", DateTimeOffset.UtcNow, out _));
        var other = PublishedData(1, slot: "different");
        var wrong = ExtensionSlotDiscovery.Resolve([FileRegistration(other)]).Single();
        Assert.Throws<InvalidDataException>(() => ExtensionDirectory.ParseDirectory(wrong, other, "en", DateTimeOffset.UtcNow, out _));
    }

    private sealed class Catalog(CountingDevicePeer peer, params ExtensionRawRegistration[] slots) : ExtensionSlotDiscovery
    {
        internal override IReadOnlyList<ExtensionSlotRegistration> Discover() => Resolve(slots);
        internal override Stream Open(ExtensionEndpoint endpoint) => peer.Open();
    }

    [TestMethod]
    public void UniqueOwnerAndEndpointConflictsAreIndependentOfEnumerationOrder()
    {
        using var peer = new CountingDevicePeer();
        var catalog = new Catalog(peer, Registration("Other", "shared"), Registration("dup", "shared"),
            Registration("bad", "invalid..pipe"), Registration("Console", "ok"));
        var slots = catalog.Discover();
        Assert.AreEqual(2, slots.Count(s => s.Status == ExtensionSlotStatus.Conflict));
        Assert.AreEqual(ExtensionSlotStatus.Invalid, slots.Single(s => s.SlotId == "bad").Status);
        Assert.AreEqual(@"\\.\pipe\ok", new ConsoleIpcDiscovery(catalog).Find()!.Pipe);
        Assert.IsNull(new ConsoleIpcDiscovery(new Catalog(peer, Registration("External", "old"))).Find());
        Assert.AreEqual("console", ExtensionFeatures.Owner("device.usb"));
        Assert.IsNull(ExtensionFeatures.Owner("unknown.function"));
    }

    [TestMethod]
    public async Task MetadataIsReusedButAuthorizationIsScopedAndBadSlotsAreIsolated()
    {
        using var peer = new CountingDevicePeer();
        using var directory = new ExtensionDirectory(2, new Catalog(peer, Registration("console", "test"), Registration("bad", "..")));
        var first = await directory.InspectAsync("owner", "en", default);
        Assert.HasCount(2, first.Modules);
        Assert.AreEqual("invalid", first.Modules[0].Service);
        Assert.AreEqual("Console", first.Console!.Name);
        Assert.IsTrue(first.Console.Allows(ExtensionFeatures.Session));
        var second = await directory.InspectAsync("viewer", "en", default);
        Assert.AreEqual("denied", second.Console!.Authorization);
        Assert.IsFalse(second.Console.Allows(ExtensionFeatures.Session));
        Assert.AreEqual(1, peer.OpenCount);
        Assert.AreEqual(1, peer.Descriptions);
    }

    [TestMethod]
    public async Task DuplicateClaimsOnlyBlockOneCapabilityAndRegistrationChangesEvictTheChannel()
    {
        using var peer = new CountingDevicePeer { EchoSlot = true };
        var slots = new[] { Registration("console", "first"), Registration("storage", "second") };
        using var directory = new ExtensionDirectory(1, new Catalog(peer, slots));
        var both = await directory.InspectAsync("owner", "en", default);
        Assert.HasCount(2, both.Modules);
        Assert.IsFalse(both.Console!.Allows("console.session"));
        Assert.IsTrue(both.Console.Allows("device.usb"));
        Assert.AreEqual("EXT-CAP-01", both.Console.DiagnosticId);
        slots[1] = Registration("storage", "changed");
        await directory.InspectAsync("owner", "en", default);
        Assert.AreEqual(3, peer.OpenCount);
    }

    [TestMethod]
    public async Task DirectoryCanBeCancelledAndIconsRequireTheAdvertisedDigest()
    {
        using var peer = new CountingDevicePeer();
        using var directory = new ExtensionDirectory(1, new Catalog(peer, Registration("console", "test")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => directory.InspectAsync("viewer", "en", cancelled.Token));
        var result = await directory.InspectAsync("owner", "en", default);
        string hash = result.Console!.IconHash!;
        Assert.IsNull(await directory.IconAsync("console", PinA, default));
        var icon = await directory.IconAsync("console", hash, default);
        CollectionAssert.AreEqual(CountingDevicePeer.Png, icon);
        Assert.IsFalse(ExtensionDirectory.ValidIcon(icon!, PinA));
        var large = icon!.ToArray();
        large[18] = 2;
        Assert.IsFalse(ExtensionDirectory.ValidIcon(large, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(large))));
    }

    [TestMethod]
    public async Task OldEnvelopeIsRejectedAndUnknownSlotsCannotImpersonateConsole()
    {
        byte[] frame = ConsoleIpcWire.Encode(IpcMessage.Hello, 1, 0, null);
        frame[3] = 0x43;
        await Assert.ThrowsExactlyAsync<IpcFailure>(async () => await ConsoleIpcWire.Read(new MemoryStream(frame), default));
        using var peer = new CountingDevicePeer();
        using var directory = new ExtensionDirectory(1, new Catalog(peer, Registration("other", "test")));
        var result = await directory.InspectAsync("owner", "en", default);
        Assert.AreEqual("incompatible", result.Modules.Single().Service);
    }

    [TestMethod]
    public async Task ConsoleDeviceClientReusesChannelPerRoleAndEvictsOnEndpointChangeOrDrop()
    {
        using var peer = new CountingDevicePeer();
        var vm = Guid.NewGuid();

        var first = await ConsoleDeviceClient.Call(vm, "viewer", 1, IpcMessage.CameraSources, null, CancellationToken.None, discovery: peer);
        var second = await ConsoleDeviceClient.Call(vm, "viewer", 1, IpcMessage.CameraSources, null, CancellationToken.None, discovery: peer);
        Assert.HasCount(1, first.Items);
        Assert.HasCount(1, second.Items);
        Assert.AreEqual(1, peer.OpenCount, "Consecutive queries with the same role and features must reuse the verified pipe.");

        // Server role must never reuse the Desktop role channel.
        _ = await ConsoleDeviceClient.Call(vm, "viewer", 2, IpcMessage.CameraSources, null, CancellationToken.None, discovery: peer);
        Assert.AreEqual(2, peer.OpenCount);

        // Changing endpoint registration must evict the pooled channel and re-verify on a fresh pipe.
        peer.EndpointThumbprint = PinB;
        _ = await ConsoleDeviceClient.Call(vm, "viewer", 1, IpcMessage.CameraSources, null, CancellationToken.None, discovery: peer);
        Assert.AreEqual(3, peer.OpenCount);

        // Dropping the pooled channel mid-call on an idempotent read query retries once transparently.
        peer.DropNextRequest = true;
        var retried = await ConsoleDeviceClient.Call(vm, "viewer", 1, IpcMessage.CameraSources, null, CancellationToken.None, discovery: peer);
        Assert.HasCount(1, retried.Items);
        Assert.AreEqual(4, peer.OpenCount);

        // Mutating operation must NOT auto-retry on drop; it evicts and reports unconfirmed.
        peer.DropNextRequest = true;
        int opensBeforeMutation = peer.OpenCount;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            ConsoleDeviceClient.Call(vm, "viewer", 1, IpcMessage.CameraStart, DeviceId, CancellationToken.None, discovery: peer));
        Assert.AreEqual(opensBeforeMutation, peer.OpenCount, "Mutating device requests must never replay automatically after a mid-flight drop.");

        ConsoleDeviceClient.ResetPool(peer);
    }

    [TestMethod]
    public void GuestToolsIsoRegistrationValidatesProtectedRootAndDigestIntegrity()
    {
        string protectedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ExHyperV", "Extensions", "console");
        string validPath = Path.Combine(protectedDir, "guest-tools.iso");
        var validRaw = Registration("console", "ok") with
        {
            GuestToolsIsoPath = validPath,
            GuestToolsIsoSha256 = PinA
        };
        var resolved = ExtensionSlotDiscovery.Resolve([validRaw]).Single();
        Assert.AreEqual(ExtensionSlotStatus.Valid, resolved.Status);
        Assert.IsNotNull(resolved.GuestToolsIso);
        Assert.AreEqual(validPath, resolved.GuestToolsIso.Path);
        Assert.AreEqual(PinA.ToUpperInvariant(), resolved.GuestToolsIso.Sha256);

        // Untrusted path, non-.iso extension, traversal, or malformed SHA must not produce a mountable GuestToolsIso.
        foreach (var bad in new[]
        {
            validRaw with { GuestToolsIsoPath = @"C:\Temp\guest-tools.iso" },
            validRaw with { GuestToolsIsoPath = @"\\server\share\guest-tools.iso" },
            validRaw with { GuestToolsIsoPath = Path.Combine(protectedDir, "..", "evil.iso") },
            validRaw with { GuestToolsIsoPath = Path.Combine(protectedDir, "guest-tools.exe") },
            validRaw with { GuestToolsIsoSha256 = "not-a-sha256" },
            validRaw with { GuestToolsIsoSha256 = null }
        })
        {
            var slot = ExtensionSlotDiscovery.Resolve([bad]).Single();
            Assert.AreEqual(ExtensionSlotStatus.Valid, slot.Status);
            Assert.IsNull(slot.GuestToolsIso);
        }

        // On-disk SHA-256 verification accepts exact bytes and rejects tampered files.
        string tempIso = Path.Combine(Path.GetTempPath(), $"exhyperv-guest-iso-{Guid.NewGuid():N}.iso");
        try
        {
            byte[] content = System.Text.Encoding.ASCII.GetBytes("CD001-GUEST-TOOLS-TEST-IMAGE");
            File.WriteAllBytes(tempIso, content);
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
            Assert.IsTrue(ExHyperV.Services.ExtensionGuestToolsService.VerifyIsoOnDisk(new(tempIso, sha), allowUnprotectedPathForTests: true));
            Assert.IsFalse(ExHyperV.Services.ExtensionGuestToolsService.VerifyIsoOnDisk(new(tempIso, PinB), allowUnprotectedPathForTests: true));
            Assert.IsFalse(ExHyperV.Services.ExtensionGuestToolsService.VerifyIsoOnDisk(new(tempIso, sha), allowUnprotectedPathForTests: false));
        }
        finally
        {
            if (File.Exists(tempIso)) File.Delete(tempIso);
        }
    }

    private sealed class CountingDevicePeer : ConsoleIpcDiscovery, IDisposable
    {
        private readonly Guid instance = Guid.NewGuid();
        private readonly CancellationTokenSource stop = new(TimeSpan.FromMinutes(1));
        private readonly ConcurrentBag<Task> loops = [];
        private int openCount;

        internal static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        internal bool EchoSlot;
        internal int Descriptions;
        internal int OpenCount => Volatile.Read(ref openCount);
        internal string EndpointThumbprint { get; set; } = PinA;
        internal bool DropNextRequest { get; set; }

        internal override ConsoleIpcEndpoint? Find() =>
            Validate("ExHyperV.DevicePoolTest", null, "S-1-5-18", EndpointThumbprint, true);

        internal override Stream Open()
        {
            Interlocked.Increment(ref openCount);
            var req = Channel.CreateUnbounded<byte[]>();
            var rep = Channel.CreateUnbounded<byte[]>();
            var client = new DuplexStream(rep.Reader, req.Writer);
            var server = new DuplexStream(req.Reader, rep.Writer);
            loops.Add(Task.Run(() => ServeAsync(server)));
            return client;
        }

        private async Task ServeAsync(DuplexStream stream)
        {
            string slot = "console";
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var packet = await ConsoleIpcWire.Read(stream, stop.Token).ConfigureAwait(false);
                    if (packet.Type == IpcMessage.Hello)
                    {
                        ulong offered;
                        using (var r = new IpcReader(packet.Body))
                        {
                            _ = r.ReadInt32();
                            _ = r.Flag();
                            offered = r.ReadUInt64();
                            string requested = r.String();
                            if (EchoSlot) slot = requested;
                        }
                        byte[] reply = ConsoleIpcWire.Encode(ConsoleIpcWire.Reply(packet.Type), packet.Request, packet.Session, w =>
                        {
                            w.Write(instance.ToByteArray());
                            w.Write(offered);
                            w.Text(slot);
                        });
                        await stream.WriteAsync(reply, stop.Token).ConfigureAwait(false);
                        continue;
                    }

                    if (packet.Type is IpcMessage.Describe or IpcMessage.InspectHost or IpcMessage.ReadIcon)
                    {
                        using var reader = new IpcReader(packet.Body);
                        var response = ConsoleIpcWire.Encode(ConsoleIpcWire.Reply(packet.Type), packet.Request, 0, w =>
                        {
                            if (packet.Type == IpcMessage.Describe)
                            {
                                Interlocked.Increment(ref Descriptions);
                                w.Text("Console"); w.Text("Display"); w.Text("1.0");
                                w.Text(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Png)));
                                w.Write(slot == "console" ? 2 : 1); w.Text("console.session");
                                if (slot == "console") w.Text("device.usb");
                            }
                            else if (packet.Type == IpcMessage.ReadIcon)
                            {
                                w.Write(Png.Length); w.Write(Png);
                            }
                            else
                            {
                                w.Write(6); w.Write(reader.String() == "owner" ? 1 : 2); w.Write(0); w.Text(null);
                            }
                        });
                        await stream.WriteAsync(response, stop.Token);
                        continue;
                    }
                    if (DropNextRequest)
                    {
                        DropNextRequest = false;
                        stream.Dispose();
                        return;
                    }

                    byte[] body = ConsoleIpcWire.Encode(ConsoleIpcWire.Reply(packet.Type), packet.Request, packet.Session, w =>
                    {
                        w.Write(true);
                        w.Write(1);
                        w.Text(DeviceId);
                        w.Text("Sample Device");
                        w.Write(true);
                    });
                    await stream.WriteAsync(body, stop.Token).ConfigureAwait(false);
                }
            }
            catch { }
            finally { stream.Dispose(); }
        }

        public void Dispose() => stop.Cancel();
    }

    private sealed class DuplexStream(ChannelReader<byte[]> reader, ChannelWriter<byte[]> writer) : Stream
    {
        private byte[]? current;
        private int offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (current == null || offset >= current.Length)
            {
                if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return 0;
                if (!reader.TryRead(out current)) continue;
                offset = 0;
            }
            int take = Math.Min(buffer.Length, current.Length - offset);
            current.AsSpan(offset, take).CopyTo(buffer.Span);
            offset += take;
            return take;
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!writer.TryWrite(buffer.ToArray())) throw new IOException();
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            writer.TryComplete();
            base.Dispose(disposing);
        }
    }
}
