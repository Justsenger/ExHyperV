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

    private sealed class Catalog(ExtensionRawRegistration? legacy, params ExtensionRawRegistration[] slots)
        : ExtensionSlotDiscovery
    {
        internal override IReadOnlyList<ExtensionSlotRegistration> Discover() => Resolve(legacy, slots);
    }

    [TestMethod]
    public void ConsoleLookupUsesResolvedExternalSlotAndHonorsConflicts()
    {
        var registration = new ExtensionRawRegistration("External", "exhyperv.console", null, "S-1-5-18",
            PinA, true, ExtensionSlotDiscovery.LegacyProtocolFamily, ["console.session"]);
        var legacy = new ConsoleIpcDiscovery(new Catalog(registration)).Find();
        Assert.IsNotNull(legacy);
        Assert.AreEqual(legacy, new ConsoleIpcDiscovery(new Catalog(null, registration)).Find());
        var v2 = registration with { ProtocolFamily = ExtensionSlotDiscovery.DefaultProtocolFamily };
        Assert.AreEqual(legacy, new ConsoleIpcDiscovery(new Catalog(registration, v2)).Find());
        Assert.IsNull(new ConsoleIpcDiscovery(new Catalog(null, v2)).Find());
        Assert.IsNull(new ConsoleIpcDiscovery(new Catalog(null, registration with { Capabilities = ["storage.audit"] })).Find());

        var conflict = new ConsoleIpcDiscovery(new Catalog(registration, registration with { ProtectedPath = false }));
        var error = Assert.ThrowsExactly<UnauthorizedAccessException>(() => conflict.Find());
        Assert.AreEqual(ExtensionSlotDiscovery.ConflictDiagnostic, error.Message);
    }

    [TestMethod]
    public void LegacyOnlyRegistrationMapsToExternalWithDefaultCapabilities()
    {
        var legacy = new ExtensionRawRegistration(
            ExtensionSlotDiscovery.LegacyExternalSlotId,
            "exhyperv.legacy.pipe",
            null,
            "S-1-5-18",
            PinA,
            true,
            ExtensionSlotDiscovery.LegacyProtocolFamily,
            ExtensionSlotDiscovery.LegacyDefaultCapabilities);

        var slots = ExtensionSlotDiscovery.Resolve(legacy, []);
        Assert.HasCount(1, slots);
        var slot = slots[0];
        Assert.AreEqual(ExtensionSlotDiscovery.LegacyExternalSlotId, slot.SlotId);
        Assert.AreEqual(ExtensionSlotStatus.Valid, slot.Status);
        Assert.AreEqual(ExtensionSlotSource.LegacyExternal, slot.Source);
        Assert.AreEqual(ExtensionSlotDiscovery.LegacyProtocolFamily, slot.ProtocolFamily);
        Assert.AreEqual(@"\\.\pipe\exhyperv.legacy.pipe", slot.Endpoint?.Pipe);
        CollectionAssert.AreEquivalent(
            new[] { "console.session", "device.usb", "device.camera" },
            slot.Capabilities.ToArray());
    }

    [TestMethod]
    public void LegacyAndIdenticalMultiSlotExternalMergeCleanly()
    {
        var legacy = new ExtensionRawRegistration(
            "External", "exhyperv.shared", null, "S-1-5-18", PinA, true,
            ExtensionSlotDiscovery.LegacyProtocolFamily, ExtensionSlotDiscovery.LegacyDefaultCapabilities);
        var multi = new ExtensionRawRegistration(
            "External", @"\\.\pipe\exhyperv.shared", null, "S-1-5-18", PinA.ToUpperInvariant(), true,
            "console.ipc.v1", ["console.session", "device.usb"]);

        var slots = ExtensionSlotDiscovery.Resolve(legacy, [multi]);
        Assert.HasCount(1, slots);
        Assert.AreEqual(ExtensionSlotStatus.Valid, slots[0].Status);
        Assert.AreEqual(ExtensionSlotSource.Merged, slots[0].Source);
        Assert.IsTrue(slots[0].Capabilities.Contains("device.camera"));
    }

    [TestMethod]
    public void ConflictingLegacyAndMultiSlotExternalNeverFallsBackToWeakerPolicy()
    {
        var legacy = new ExtensionRawRegistration(
            "External", "exhyperv.shared", null, "S-1-5-18", PinA, true,
            ExtensionSlotDiscovery.LegacyProtocolFamily, ExtensionSlotDiscovery.LegacyDefaultCapabilities);
        var weakenedMulti = new ExtensionRawRegistration(
            "External", "exhyperv.shared", null, "S-1-5-18", PinA, false,
            "console.ipc.v1", ["console.session"]);
        var healthyOther = new ExtensionRawRegistration(
            "slot-two", "exhyperv.slot.two", null, "S-1-5-19", PinB, true,
            "extension.ipc.v2", ["storage.audit"]);

        var slots = ExtensionSlotDiscovery.Resolve(legacy, [weakenedMulti, healthyOther]);
        var external = slots.Single(s => s.SlotId == "External");
        var other = slots.Single(s => s.SlotId == "slot-two");

        Assert.AreEqual(ExtensionSlotStatus.Conflict, external.Status);
        Assert.AreEqual(ExtensionSlotDiscovery.ConflictDiagnostic, external.DiagnosticId);
        Assert.IsNull(external.Endpoint);

        Assert.AreEqual(ExtensionSlotStatus.Valid, other.Status);
        Assert.AreEqual(@"\\.\pipe\exhyperv.slot.two", other.Endpoint?.Pipe);
    }

    [TestMethod]
    public void InvalidOrDuplicatePipeSlotsAreIsolatedWithoutBreakingHealthySlots()
    {
        var dupA = new ExtensionRawRegistration("slot-a", "shared.pipe", null, "S-1-5-18", PinA, true, "extension.ipc.v2", ["domain.alpha"]);
        var dupB = new ExtensionRawRegistration("slot-b", "shared.pipe", null, "S-1-5-19", PinB, true, "extension.ipc.v2", ["domain.beta"]);
        var invalid = new ExtensionRawRegistration("slot-bad", @"..\escape", null, "S-1-5-18", PinA, true, "extension.ipc.v2", ["domain.gamma"]);
        var healthy = new ExtensionRawRegistration("slot-ok", "healthy.pipe", null, "S-1-5-20", PinA, true, "extension.ipc.v2", ["domain.ok"]);

        var slots = ExtensionSlotDiscovery.Resolve(null, [dupA, dupB, invalid, healthy]);
        Assert.AreEqual(ExtensionSlotStatus.Conflict, slots.Single(s => s.SlotId == "slot-a").Status);
        Assert.AreEqual(ExtensionSlotStatus.Conflict, slots.Single(s => s.SlotId == "slot-b").Status);
        Assert.AreEqual(ExtensionSlotStatus.Invalid, slots.Single(s => s.SlotId == "slot-bad").Status);
        Assert.AreEqual(ExtensionSlotDiscovery.InvalidDiagnostic, slots.Single(s => s.SlotId == "slot-bad").DiagnosticId);
        Assert.AreEqual(ExtensionSlotStatus.Valid, slots.Single(s => s.SlotId == "slot-ok").Status);
    }

    [TestMethod]
    public void CapabilityRoutingRejectsAmbiguousMultiProviderUnlessExplicitlyBound()
    {
        var first = new ExtensionRawRegistration("slot-a", "pipe.a", null, "S-1-5-18", PinA, true, "extension.ipc.v2", ["device.audit"]);
        var second = new ExtensionRawRegistration("slot-b", "pipe.b", null, "S-1-5-19", PinB, true, "extension.ipc.v2", ["device.audit"]);
        var slots = ExtensionSlotDiscovery.Resolve(null, [first, second]);

        var ambiguous = ExtensionSlotDiscovery.FindByCapability(slots, "device.audit");
        Assert.AreEqual(ExtensionCapabilityLookupStatus.Ambiguous, ambiguous.Status);
        Assert.IsNull(ambiguous.Slot);
        Assert.HasCount(2, ambiguous.Candidates);

        var explicitHit = ExtensionSlotDiscovery.FindByCapability(slots, "device.audit", explicitSlotId: "slot-b");
        Assert.AreEqual(ExtensionCapabilityLookupStatus.Resolved, explicitHit.Status);
        Assert.AreEqual("slot-b", explicitHit.Slot?.SlotId);

        var missing = ExtensionSlotDiscovery.FindByCapability(slots, "nonexistent.domain");
        Assert.AreEqual(ExtensionCapabilityLookupStatus.NotFound, missing.Status);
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

    private sealed class CountingDevicePeer : ConsoleIpcDiscovery, IDisposable
    {
        private readonly Guid instance = Guid.NewGuid();
        private readonly CancellationTokenSource stop = new(TimeSpan.FromMinutes(1));
        private readonly ConcurrentBag<Task> loops = [];
        private int openCount;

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
                        }
                        byte[] reply = ConsoleIpcWire.Encode(ConsoleIpcWire.Reply(packet.Type), packet.Request, packet.Session, w =>
                        {
                            w.Write(instance.ToByteArray());
                            w.Write(offered);
                        });
                        await stream.WriteAsync(reply, stop.Token).ConfigureAwait(false);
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
