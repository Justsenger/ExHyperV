using System.Diagnostics;
using ExHyperV.Tools;
using System.IO.MemoryMappedFiles;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Threading.Channels;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.ConsoleIpc;
using ExHyperV.ConsoleIpc.Tests;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class DesktopConsoleIpcTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);

    [TestMethod]
    public async Task ColdConsoleWaitsForSnapshotAndCancellingOneWindowKeepsTheQueryAlive()
    {
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var peer = new ConsoleIpcTestPeer(false) { SnapshotReply = reply.Task };
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        Assert.AreEqual(ConsoleExtensionStateCode.Unreachable, client.Inspect(vm, "viewer").Snapshot.Host.Code);
        var opening = client.InspectForConnectionAsync(vm, "viewer", CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        var abandoned = client.InspectForConnectionAsync(vm, "viewer", cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await abandoned);
        Assert.IsFalse(opening.IsCompleted);
        reply.SetResult();
        Assert.AreEqual(ConsoleExtensionStateCode.Ready, (await opening.WaitAsync(Timeout)).Snapshot.Host.Code);
    }

    [TestMethod]
    public async Task FaultingConsoleCallbacksReportOnlyMetadataAndKeepDispatching()
    {
        using var peer = new ConsoleIpcTestPeer(false);
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, Inspect(client, vm));
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var faults = new System.Collections.Concurrent.ConcurrentQueue<CoreDiagnosticEvent>();
        void Observe(CoreDiagnosticEvent item)
        {
            if (item.EventName == "ConsoleIpcCallbackFault") faults.Enqueue(item);
        }

        const string untrusted = "private-callback-message";
        session.Connected += () => throw new InvalidOperationException(untrusted);
        session.Connected += () => connected.TrySetResult();
        session.Disconnected += _ => throw new InvalidOperationException(untrusted);
        session.Disconnected += _ => disconnected.TrySetResult();
        CoreDiagnostics.Reported += Observe;
        try
        {
            session.Start();
            await connected.Task.WaitAsync(Timeout);
            await session.DisconnectAsync().WaitAsync(Timeout);
            await disconnected.Task.WaitAsync(Timeout);
        }
        finally { CoreDiagnostics.Reported -= Observe; }

        Assert.HasCount(2, faults);
        foreach (var fault in faults)
        {
            Assert.AreEqual(TraceEventType.Warning, fault.Level);
            Assert.AreEqual(typeof(InvalidOperationException).FullName, fault.ExceptionType);
            Assert.IsNull(fault.Details);
            Assert.IsFalse(fault.Stack?.Contains(untrusted, StringComparison.Ordinal) == true);
        }
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task QuickDesktopDisconnectRefreshesTheSnapshotWithoutFlashingOffline(bool asyncInspection)
    {
        using var peer = new ConsoleIpcTestPeer(false);
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        var access = Inspect(client, vm);
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, access);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Connected += () => connected.TrySetResult();
        session.Disconnected += _ => disconnected.TrySetResult();
        session.Start();
        await connected.Task.WaitAsync(Timeout);

        long beforeRefresh = Environment.TickCount64;
        access = client.Inspect(vm, "viewer", wait: true, fresh: true);
        await session.DisconnectAsync().WaitAsync(Timeout);
        await disconnected.Task.WaitAsync(Timeout);
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.SnapshotReply = reply.Task;
        peer.SnapshotVersion = access.Snapshot.Version + 1;
        var cached = client.Inspect(vm, "viewer", wait: false);
        Assert.IsTrue(Environment.TickCount64 - beforeRefresh < 1000, "Inspection must precede the original cache expiry.");
        Assert.AreEqual(ConsoleExtensionStateCode.Ready, cached.Snapshot.Host.Code);
        Assert.AreEqual(access.Snapshot.Version, cached.Snapshot.Version);
        reply.SetResult();
        var refreshed = asyncInspection
            ? await client.InspectForConnectionAsync(vm, "viewer", CancellationToken.None)
            : client.Inspect(vm, "viewer", wait: true, fresh: false);
        Assert.AreEqual(peer.SnapshotVersion, refreshed.Snapshot.Version);
    }

    [TestMethod]
    public async Task SilentExtensionEndsConnectionInspection()
    {
        using var peer = new ConsoleIpcTestPeer(false) { SnapshotReply = new TaskCompletionSource().Task };
        using var client = new ConsoleIpcClient(peer, 1);
        var access = await client.InspectForConnectionAsync(Guid.NewGuid(), "viewer", CancellationToken.None).WaitAsync(Timeout);
        Assert.AreEqual(ConsoleExtensionStateCode.Unreachable, access.Snapshot.Host.Code);
        Assert.IsFalse(access.Snapshot.Control.CanView);
    }

    [TestMethod, DataRow(1), DataRow(2)]
    public void UnchangedSnapshotKeepsGrantUntilControlChanges(int role)
    {
        using var peer = new ConsoleIpcTestPeer(true);
        using var client = new ConsoleIpcClient(peer, role);
        Guid vm = Guid.NewGuid();
        var original = Inspect(client, vm);
        var refreshed = client.Inspect(vm, "viewer", wait: true, fresh: true);
        Assert.AreEqual(original.Revoked, refreshed.Revoked);
        Assert.IsFalse(original.Revoked.IsCancellationRequested);

        peer.Control = new(true, true, original.Snapshot.Control.Generation + 1);
        var changed = client.Inspect(vm, "viewer", wait: true, fresh: true);
        Assert.AreEqual(peer.Control.Generation, changed.Snapshot.Control.Generation);
        Assert.IsTrue(original.Revoked.IsCancellationRequested);
        Assert.IsFalse(changed.Revoked.IsCancellationRequested);
    }

    [TestMethod]
    public void InvalidRegistrationsDenyBeforeOpeningAndPathsUseDirectoryBoundaries()
    {
        string pin = new('a', 64);
        foreach (var (name, sid, hash) in new (string?, string?, string?)[]
        {
            ("local", null, pin), ("local", "S-1-5-18", null), ("local", "S-1-5-18", pin[..63]),
            (@"\\host\pipe\x", "S-1-5-18", pin), (@"\\.\pipe\..\x", "S-1-5-18", pin),
            (@"foo\bar", "S-1-5-18", pin), ("x", "bogus", pin), (new string('x', 241), "S-1-5-18", pin)
        })
        {
            var error = Assert.ThrowsExactly<UnauthorizedAccessException>(() => ConsoleIpcDiscovery.Validate(name, null, sid, hash, true));
            Assert.AreEqual("EXT-TRUST-01", error.Message);
        }
        Assert.AreEqual(@"\\.\pipe\test", ConsoleIpcDiscovery.Validate(@"\\.\pipe\test", null, "S-1-5-18", pin, true).Pipe);
        Assert.IsFalse(ConsoleIpcTrust.IsProtected(Path.Combine(Path.GetTempPath(), "service.exe")));
        Assert.IsFalse(ConsoleIpcTrust.IsProtected(Environment.SystemDirectory + "-extra\\service.exe"));
        Assert.IsTrue(ConsoleIpcTrust.IsProtected(Path.Combine(Environment.SystemDirectory, "service.exe")));
        string image = typeof(DesktopConsoleIpcTests).Assembly.Location;
        var endpoint = ConsoleIpcDiscovery.Validate("test", null, "S-1-5-18", pin, true);
        Assert.AreEqual("EXT-TRUST-02", Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            ConsoleIpcTrust.VerifyImage(image, endpoint)).Message);
        Assert.AreEqual("EXT-TRUST-02", Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            ConsoleIpcTrust.VerifyImage(image, endpoint with { ProtectedPath = false })).Message);
    }

    [TestMethod]
    public void VerifiedSignatureRequiresTheSameProcessFileAndPolicy()
    {
        var cache = new ConsoleIpcTrust.SignatureCache();
        var key = new ConsoleIpcTrust.SignatureIdentity(1, 2, "Image", "Final", 3, 4, 5, 6, 7, "Sid", "AB", true, 8, 9);
        Assert.IsFalse(cache.Contains(key));
        cache.AddVerified(key);
        Assert.IsTrue(cache.Contains(key));
        Assert.IsTrue(cache.Contains(key with { ImagePath = "IMAGE", FinalPath = "final", Thumbprint = "ab" }));
        foreach (var changed in new[]
        {
            key with { Pid = 2 }, key with { ProcessCreated = 3 }, key with { ImagePath = "Other" },
            key with { FinalPath = "Other" }, key with { VolumeSerialNumber = 4 }, key with { FileIndexHigh = 5 },
            key with { FileIndexLow = 6 }, key with { FileLastWriteTime = 7 }, key with { FileSize = 8 },
            key with { SidValue = "sid" }, key with { Thumbprint = "CD" }, key with { ProtectedPath = false },
            key with { JournalId = 9 }, key with { FileUsn = 10 }
        })
            Assert.IsFalse(cache.Contains(changed), changed.ToString());

        for (uint pid = 2; pid <= 16; pid++) cache.AddVerified(key with { Pid = pid });
        cache.AddVerified(key);
        Assert.IsTrue(cache.Contains(key));
        cache.AddVerified(key with { Pid = 17 });
        Assert.IsFalse(cache.Contains(key));
        for (uint pid = 2; pid <= 17; pid++) Assert.IsTrue(cache.Contains(key with { Pid = pid }));
    }

    // Read the test image's embedded signer independently of the WinTrust code under test.
    private static string SignerThumbprint(string image)
    {
        using var pe = new PEReader(File.OpenRead(image));
        var directory = pe.PEHeaders.PEHeader!.CertificateTableDirectory;
        // The certificate directory uses a file offset, followed by a WIN_CERTIFICATE header.
        var reader = pe.GetEntireImage().GetReader(directory.RelativeVirtualAddress, directory.Size);
        int length = reader.ReadInt32();
        Assert.AreEqual(0x0200, reader.ReadUInt16()); // WIN_CERT_REVISION_2_0
        Assert.AreEqual(0x0002, reader.ReadUInt16()); // WIN_CERT_TYPE_PKCS_SIGNED_DATA
        var signature = new SignedCms();
        signature.Decode(reader.ReadBytes(length - reader.Offset));
        using var signer = signature.SignerInfos[0].Certificate;
        Assert.IsNotNull(signer);
        return signer.GetCertHashString(HashAlgorithmName.SHA256);
    }

    [TestMethod]
    public void VerifyImageRechecksSignatureAfterSameSizeEdit()
    {
        string signed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        var endpoint = ConsoleIpcDiscovery.Validate("test", null, "S-1-5-18", SignerThumbprint(signed), false);
        string copy = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".exe");
        try
        {
            File.Copy(signed, copy);
            ConsoleIpcTrust.VerifyImage(copy, endpoint);
            bool hasRevision;
            ulong journal;
            long revision;
            using (var file = File.OpenHandle(copy))
                hasRevision = ConsoleIpcTrust.TryReadFileRevision(file, out journal, out revision);
            var modified = File.GetLastWriteTimeUtc(copy);
            using (var stream = File.Open(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                stream.Position = 2; // A hashed DOS header byte outside the PE signature and section offsets.
                int original = stream.ReadByte();
                stream.Position = 2;
                stream.WriteByte((byte)(original ^ 1));
            }
            File.SetLastWriteTimeUtc(copy, modified);
            using (var file = File.OpenHandle(copy))
            {
                if (hasRevision && ConsoleIpcTrust.TryReadFileRevision(file, out var newJournal, out var newRevision))
                    Assert.IsTrue(newJournal != journal || newRevision != revision);
            }
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => ConsoleIpcTrust.VerifyImage(copy, endpoint));
        }
        finally { File.Delete(copy); }
    }

    private sealed class Registration(bool missing) : ConsoleIpcDiscovery
    {
        internal int Attempts;
        internal override ConsoleIpcEndpoint? Find() => missing ? null : Validate("test", null, "S-1-5-18", null, true);
        internal override void Verify(SafePipeHandle pipe, ConsoleIpcEndpoint endpoint, long openedAfter) => Attempts++;
    }

    [TestMethod]
    public void AuthenticodeRequiresTheLeafFromTheVerifiedSignature()
    {
        string image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        string pin = SignerThumbprint(image);
        var endpoint = ConsoleIpcDiscovery.Validate("test", null, "S-1-5-18", pin.ToLowerInvariant(), true);
        ConsoleIpcTrust.VerifyImage(image, endpoint);
        string other = (pin[0] == 'A' ? "B" : "A") + pin[1..];
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => ConsoleIpcTrust.VerifyImage(image, endpoint with { Thumbprint = other }));
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public void DiscoveryFailuresPreservePublicStates(bool missing)
    {
        var registry = new Registration(missing);
        using var client = new ConsoleIpcClient(registry, 2);
        var status = client.Inspect(Guid.NewGuid(), "viewer", true).Snapshot;
        Assert.AreEqual(missing ? ConsoleExtensionStateCode.Missing : ConsoleExtensionStateCode.AccessDenied, status.Host.Code);
        Assert.AreEqual(ConsoleExtensionStateCode.Unverified, status.Authorization.Code);
        Assert.AreEqual(missing ? "EXT-001" : "EXT-TRUST-01", status.DiagnosticId);
        Assert.AreEqual(0, registry.Attempts);
    }

    [TestMethod]
    public async Task EnvelopeOffsetsAndMandatoryFeaturesAreInteroperable()
    {
        const ulong request = 0x0807060504030201, session = 0x100f0e0d0c0b0a09;
        byte[] golden = Convert.FromHexString("455848450100000020001000290000000102030405060708090A0B0C0D0E0F10000000000000000055");
        CollectionAssert.AreEqual(golden, ConsoleIpcWire.Encode(IpcMessage.OpenSession, request, session, w => w.Write((byte)0x55)));
        foreach (int offset in new[] { 4, 8, 32, 12 })
        {
            var bad = (byte[])golden.Clone();
            bad[offset] = offset == 12 ? (byte)39 : (byte)2;
            var failure = await Assert.ThrowsExactlyAsync<IpcFailure>(() => ConsoleIpcWire.Read(new MemoryStream(bad), default));
            Assert.AreEqual(0xec000002u, failure.Code);
        }
        golden[36] = 1;
        var packet = await ConsoleIpcWire.Read(new MemoryStream(golden), default);
        Assert.AreEqual(session, packet.Session);
        CollectionAssert.AreEqual(new byte[] { 0x55 }, packet.Body);
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task DynamicDisplayRequiresNegotiationAndControl(bool negotiated, bool owner)
    {
        using var peer = new ConsoleIpcTestPeer(false)
        {
            DirectFeatures = negotiated ? 1UL << 16 : 0,
            Control = new(true, owner, 5)
        };
        using var client = new ConsoleIpcClient(peer, 1);
        Guid vm = Guid.NewGuid();
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, Inspect(client, vm));
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Connected += () => connected.TrySetResult();
        session.Start();
        await connected.Task.WaitAsync(Timeout);
        Assert.AreEqual(negotiated, session.CanDynamicDisplay);
        Assert.IsFalse(session.SupportsResize);
        foreach (var (w, h, scale) in new[] { (0, 0, 0u), (0, 480, 150u), (641, 480, 100u),
                     (640, 480, 99u), (640, 480, 501u), (4096, 4096, 0u) })
            Assert.IsFalse((await session.ResizeDisplayAsync(w, h, scale)).Accepted);

        foreach (var (w, h, scale, dynamic) in new[] { (2560, 1424, 0u, false), (0, 0, 150u, true) })
        {
            var result = await session.ResizeDisplayAsync(w, h, scale, dynamic);
            Assert.AreEqual(negotiated && owner, result.Accepted);
            if (!result.Accepted) continue;
            Assert.IsNotNull(result.ActiveMode);
            using var request = await peer.Receive((IpcMessage)111).WaitAsync(Timeout);
            Assert.AreEqual(5UL, request.ReadUInt64());
            Assert.AreEqual(w, request.ReadInt32());
            Assert.AreEqual(h, request.ReadInt32());
            Assert.AreEqual(scale, request.ReadUInt32());
            Assert.AreEqual(dynamic ? 1u : 0u, request.ReadUInt32());
            Assert.AreEqual(request.BaseStream.Length, request.BaseStream.Position);
        }
        Assert.AreEqual(0, Volatile.Read(ref peer.TakeControlRequests));
    }

    private sealed class Restartable(ConsoleIpcTestPeer initial) : ConsoleIpcDiscovery
    {
        internal ConsoleIpcTestPeer Service = initial;
        internal override Stream Open() => Volatile.Read(ref Service).Open();
    }

    [TestMethod]
    public async Task CpuSessionCanOpenDeliveryAfterGpuNotification()
    {
        using var peer = new ConsoleIpcTestPeer(false) { DirectFeatures = (1UL << 13) | (1UL << 17) };
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        var access = Inspect(client, vm);
        Assert.AreEqual(ConsoleTransportKind.CpuShared, access.Snapshot.TransportKind);
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, access);
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.GpuDeliveryAvailable += () => available.TrySetResult();
        session.Start();
        await peer.Started.Task.WaitAsync(Timeout);
        Assert.AreEqual("EXT-GPU", Assert.ThrowsExactly<InvalidOperationException>(() => session.OpenDelivery()).Message);
        Assert.IsFalse(session.HasGpuUpgrade);
        await peer.NotifyGpuAvailable();
        await available.Task.WaitAsync(Timeout);
        Assert.IsTrue(session.HasGpuUpgrade);
        using var delivery = session.OpenDelivery();
        Assert.AreEqual(1UL, await peer.Delivery.Task.WaitAsync(Timeout));
    }

    [TestMethod]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, true)]
    public async Task InvalidGpuNotificationDisconnectsSession(bool lease, bool upgrade, bool extraByte)
    {
        using var peer = new ConsoleIpcTestPeer(false)
        {
            DirectFeatures = (lease ? 1UL << 13 : 0) | (upgrade ? 1UL << 17 : 0)
        };
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, Inspect(client, vm));
        var ended = new TaskCompletionSource<ConsoleDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += result => ended.TrySetResult(result);
        session.Start();
        await peer.Started.Task.WaitAsync(Timeout);
        await peer.NotifyGpuAvailable(extraByte);
        Assert.AreEqual(IpcFailure.Incompatible, (await ended.Task.WaitAsync(Timeout)).ErrorCode);
    }

    [TestMethod]
    public async Task DesktopControlPipeLossStopsInputAndReportsUnavailable()
    {
        using var peer = new ConsoleIpcTestPeer(false);
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        var access = Inspect(client, vm);
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, access);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<ConsoleDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Connected += () => connected.TrySetResult();
        session.Disconnected += result => ended.TrySetResult(result);
        session.Start();
        await connected.Task.WaitAsync(Timeout);
        peer.DropControl();
        Assert.AreEqual(IpcFailure.Unavailable, (await ended.Task.WaitAsync(Timeout)).ErrorCode);
        Assert.IsFalse(session.SendKey(42, false, true));
    }

    [TestMethod]
    public async Task RestartInvalidatesOldGrantsAndAuthenticatesTheNewInstance()
    {
        using var first = new ConsoleIpcTestPeer(false);
        using var second = new ConsoleIpcTestPeer(false);
        var endpoint = new Restartable(first);
        using var client = new ConsoleIpcClient(endpoint, 2);
        Guid vm = Guid.NewGuid();
        var initial = Inspect(client, vm);
        var offline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.SnapshotChanged += id => { if (id == Guid.Empty) offline.TrySetResult(); };
        Volatile.Write(ref endpoint.Service, second);
        first.DropControl();
        await offline.Task.WaitAsync(Timeout);
        Assert.IsTrue(initial.Revoked.IsCancellationRequested);
        var fresh = Inspect(client, vm);
        Assert.AreNotEqual(initial.Instance, fresh.Instance);
        Assert.IsFalse(fresh.Revoked.IsCancellationRequested);
        Assert.AreEqual(1, second.Verified);
    }

    [TestMethod]
    public void RingReusesOnlyReleasedBuffersOfTheActiveLength()
    {
        const int size = 4096;
        using var mapping = MemoryMappedFile.CreateNew(null, size);
        using var view = mapping.CreateViewAccessor();
        using var borrowed = new SafeFileHandle(mapping.SafeMemoryMappedFileHandle.DangerousGetHandle(), false);
        using var ring = new ConsoleIpcCpuRing(borrowed, 4, size, 1, size);
        ConsoleFrame Publish(int width, int sequence)
        {
            ConsoleIpcTestPeer.FullFrame(view, 4, width, 4, sequence, (byte)sequence);
            return ring.Read(4, 0, sequence) ?? throw new AssertFailedException("Expected a committed frame");
        }

        using var first = Publish(8, 1);
        using var retained = first.Retain();
        first.Dispose();
        using var second = Publish(8, 2);
        Assert.IsFalse(retained.Pixels.Overlaps(second.Pixels));
        var released = second.Pixels;
        second.Dispose();
        using var third = Publish(8, 3);
        Assert.IsTrue(released.Overlaps(third.Pixels));
        third.Dispose();
        using var resized = Publish(4, 4);
        Assert.AreEqual(64, resized.Pixels.Length);
        using var restored = Publish(8, 5);
        Assert.AreEqual(128, restored.Pixels.Length);
        Assert.IsFalse(released.Overlaps(restored.Pixels));
        ring.Dispose();
        CollectionAssert.AreEqual(Enumerable.Repeat((byte)1, 128).ToArray(), retained.CopyPixels());
    }

    [TestMethod]
    public async Task RingRejectsTornWritesAndRetainedPixelsOutliveConcurrentSlotReuse()
    {
        const int size = 4096;
        using var mapping = MemoryMappedFile.CreateNew(null, size);
        using var view = mapping.CreateViewAccessor();
        using var borrowed = new SafeFileHandle(mapping.SafeMemoryMappedFileHandle.DangerousGetHandle(), false);
        using var ring = new ConsoleIpcCpuRing(borrowed, 4, size, 1, size);
        ConsoleIpcTestPeer.FullFrame(view, 4, 8, 4, 1, 17);
        using var frame = ring.Read(4, 0, 1);
        Assert.IsNotNull(frame);
        using var retained = frame.Retain();
        frame.Dispose();
        byte[] original = Enumerable.Repeat((byte)17, 128).ToArray();
        view.Write(0, 3L);
        Assert.IsNull(ring.Read(4, 0, 1));
        view.Write(0, 4L); view.Write(48, int.MaxValue);
        Assert.IsNull(ring.Read(4, 0, 1));
        ConsoleIpcTestPeer.FullFrame(view, 4, 8, 4, 2, 2);
        view.Write(0, 5L); view.Write(32, 1); view.Write(24, 1L);
        view.Write(56, 2); view.Write(60, 2); view.Write(64, 256); view.Write(68, 288);
        int[] rectangles = [0,0,1,1, 3,1,2,2, 1,1,0,1,1,1, 5,2,4,0,2,1];
        view.WriteArray(256, rectangles, 0, rectangles.Length);
        Thread.MemoryBarrier(); view.Write(0, 6L);
        using var delta = ring.Read(4, 0, 2);
        Assert.IsNotNull(delta);
        CollectionAssert.AreEqual(new ConsoleFrameRegion[] { new(0,0,1,1), new(3,1,2,2) }, delta.DirtyRegions.ToArray());
        CollectionAssert.AreEqual(new ConsoleFrameMove[] { new(1,1,new(0,1,1,1)), new(5,2,new(4,0,2,1)) }, delta.MoveRegions.ToArray());
        view.Write(288, int.MaxValue);
        Assert.IsNull(ring.Read(4, 0, 2));
        var writer = Task.Run(() =>
        {
            for (int i = 4; i < 4096; i++) ConsoleIpcTestPeer.FullFrame(view, 4, 8, 4, i, (byte)i);
        });
        do
        {
            long seq = view.ReadInt64(16);
            using var copy = ring.Read(4, 0, seq);
            if (copy != null) Assert.IsTrue(copy.CopyPixels().All(b => b == (byte)seq));
        } while (!writer.IsCompleted);
        await writer;
        ring.Dispose(); mapping.Dispose(); view.Dispose();
        CollectionAssert.AreEqual(original, retained.CopyPixels());
    }

    private static IpcAccess Inspect(ConsoleIpcClient client, Guid vm)
    {
        var access = client.Inspect(vm, "viewer", true);
        Assert.AreEqual(ConsoleExtensionStateCode.Ready, access.Snapshot.Host.Code, access.Snapshot.DiagnosticId);
        return access;
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task ConnectionReadsModesOnceWhetherInlineOrSeparate(bool inline)
    {
        using var peer = new ConsoleIpcTestPeer(false) { ListModesInSnapshot = inline };
        using var client = new ConsoleIpcClient(peer, 1);
        var access = await client.InspectForConnectionAsync(Guid.NewGuid(), "viewer", CancellationToken.None);
        Assert.HasCount(1, access.Modes);
        Assert.AreEqual(inline ? 0 : 1, Volatile.Read(ref peer.ModeQueries));
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task LocalPipesShareControlAndIsolateSessionInputModesAndCursor(bool namedPipe)
    {
        using var peer = new ConsoleIpcTestPeer(namedPipe) { ReasonText = "尚未激活；请前往扩展程序完成授权·重试" };
        using var client = new ConsoleIpcClient(peer, 1);
        Guid vm = Guid.NewGuid();
        var access = Inspect(client, vm);
        Assert.AreEqual("尚未激活，请前往扩展程序完成授权/重试", access.Snapshot.Reason);
        Assert.AreEqual(63ul, access.SupportedMask);
        Assert.AreEqual(63ul, access.GrantedMask);
        Assert.IsTrue(await client.AllowsFallbackAsync(vm, "RdpEnhanced", "viewer"));
        await using var session = client.Session(new() { VmId = vm, ViewerContextId = "context" }, access);
        var loggedIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<ConsoleDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cursor = Channel.CreateUnbounded<ConsoleCursorState>();
        var shape = new TaskCompletionSource<ConsoleCursor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.LoginCompleted += () => loggedIn.TrySetResult();
        session.CursorStateChanged += value => cursor.Writer.TryWrite(value);
        session.CursorChanged += value => shape.TrySetResult(value);
        session.Disconnected += value => disconnected.TrySetResult(value);
        session.Start();
        await loggedIn.Task.WaitAsync(Timeout);
        Assert.AreEqual(2, peer.Verified);
        Assert.AreEqual(access.Revoked, client.Inspect(vm, "viewer", wait: true, fresh: true).Revoked);
        Assert.IsTrue(session.AllowsDesktopInput(ConsoleCapabilities.AudioInput, 5));
        Assert.IsFalse(session.AllowsDesktopInput(ConsoleCapabilities.Input, 4));
        await CheckClipboardAndAudio(peer, session, vm);
        Assert.IsTrue(session.SetMode("desktop-1").Accepted);
        Assert.IsTrue(session.SendKey(42, false, true));
        using (var input = await peer.Receive(IpcMessage.InputKey))
        { Assert.AreEqual(5UL, input.ReadUInt64()); Assert.AreEqual(1UL, input.ReadUInt64()); }
        async Task Cursor(bool baked)
        {
            await peer.Push(IpcMessage.CursorState, w =>
            { w.Write(4); w.Write(5); w.Write(true); w.Write(baked); w.Write(1); w.Write(3UL); });
            var state = await cursor.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
            Assert.AreEqual(baked, state.Composited);
        }
        await peer.Push(IpcMessage.ControlChanged, w => { w.Write(true); w.Write(false); w.Write(6UL); });
        await Cursor(true);
        Assert.IsFalse(session.AllowsDesktopInput(ConsoleCapabilities.AudioInput, 6));
        Assert.IsFalse(session.SendPause());
        var refreshedControl = client.Inspect(vm, "viewer", wait: true, fresh: true);
        Assert.AreEqual(access.Revoked, refreshedControl.Revoked);
        Assert.IsFalse(refreshedControl.Revoked.IsCancellationRequested);
        Assert.IsFalse(refreshedControl.Snapshot.Control.HasControl);
        Assert.AreEqual(6UL, refreshedControl.Snapshot.Control.Generation);
        await peer.Push(IpcMessage.ControlChanged, w => { w.Write(true); w.Write(true); w.Write(7UL); });
        await peer.Push(IpcMessage.CursorShape, w => { w.Write(true); w.Write(1); w.Write(1); w.Write(0); w.Write(0); w.Write(0xffffffffu); });
        Assert.AreEqual(4, (await shape.Task.WaitAsync(Timeout))!.Pixels.Length);
        await Cursor(false);
        Assert.IsFalse(session.AllowsDesktopInput(ConsoleCapabilities.Input, 5));
        Assert.IsTrue(session.AllowsDesktopInput(ConsoleCapabilities.Input, 7));
        Assert.IsTrue(session.SendPause());
        using (var input = await peer.Receive(IpcMessage.InputPause))
        { Assert.AreEqual(7UL, input.ReadUInt64()); Assert.AreEqual(2UL, input.ReadUInt64()); }
        await peer.Push(IpcMessage.SessionDisconnected, w => { w.Write(IpcFailure.Incompatible); w.Text("EXT-IPC-02"); });
        var end = await disconnected.Task.WaitAsync(Timeout);
        Assert.AreEqual(ConsoleBackendFailure.ProtocolIncompatible, ConsoleSessionState.Classify("External", end.ErrorCode));
        var changed = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.SnapshotChanged += id => changed.TrySetResult(id);
        await peer.Changed(vm);
        Assert.AreEqual(vm, await changed.Task.WaitAsync(Timeout));
        Assert.IsTrue(access.Revoked.IsCancellationRequested);
    }

    private static async Task CheckClipboardAndAudio(ConsoleIpcTestPeer peer, ConsoleIpcSession session, Guid vm)
    {
        byte[] content = [7, 9, 1, 4];
        var clipboard = new TaskCompletionSource<ConsoleClipboardData>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ClipboardReceived += value => clipboard.TrySetResult(value);
        await peer.Push(IpcMessage.ClipboardAvailability, w =>
        {
            w.Text("test-provider"); w.Write(vm.ToByteArray()); w.Text("guest"); w.Write(true); w.Write(true); w.Write(true);
        });
        await peer.Push(IpcMessage.ClipboardData, w =>
        { w.Write(1); w.Write(13u); w.Text(null); w.Write(content.Length); w.Write(content); });
        var data = await clipboard.Task.WaitAsync(Timeout);
        Assert.AreEqual(new ConsoleClipboardProviderInfo("test-provider", vm, "guest", true, true, true), session.ProviderInfo);
        Assert.IsFalse(session.SendPointer(1, 1, ConsolePointerButton.XButton2, true, 0));
        Assert.IsFalse(session.SendPointer(1, 1, ConsolePointerButton.None, false, 0, horizontalWheel: 120));
        var rtf = new ConsoleClipboardFormat(0xc001, "Rich Text Format", content);
        var v5 = new ConsoleClipboardFormat(17, null, content);
        Assert.IsFalse(session.SetClipboard(new([rtf, v5])));
        Assert.IsTrue(session.SetClipboard(new([rtf, .. data.Formats, v5])));
        using (var r = await peer.Receive(IpcMessage.SetClipboard))
        {
            Assert.AreEqual(5UL, r.ReadUInt64()); Assert.AreEqual(1, r.ReadInt32()); Assert.AreEqual(13u, r.ReadUInt32());
            Assert.IsNull(r.Text()); CollectionAssert.AreEqual(content, r.Bytes(r.ReadInt32()));
        }
        var audio = new TaskCompletionSource<ConsoleAudioPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.AudioReceived += value => audio.TrySetResult(value);
        static void Pcm(BinaryWriter w) { w.Write(48000); w.Write(2); w.Write(0); }
        await peer.Push(IpcMessage.AudioAvailability, w => { w.Write(true); w.Write(true); Pcm(w); });
        await peer.Push(IpcMessage.AudioAvailability, w => { w.Write(false); w.Write(true); });
        await peer.Push(IpcMessage.AudioOutput, w =>
        { Pcm(w); w.Write(1L); w.Write(150L); w.Write(content.Length); w.Write(content); });
        var packet = await audio.Task.WaitAsync(Timeout);
        Assert.AreEqual(150L, packet.Timestamp.Ticks);
        CollectionAssert.AreEqual(content, packet.CopySamples());
        Assert.IsTrue(session.SendAudio(packet.Format, content));
        using var input = await peer.Receive(IpcMessage.AudioInput);
        Assert.AreEqual(5UL, input.ReadUInt64()); Assert.AreEqual(48000, input.ReadInt32()); Assert.AreEqual(2, input.ReadInt32());
        Assert.AreEqual(0, input.ReadInt32()); CollectionAssert.AreEqual(content, input.Bytes(input.ReadInt32()));
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task PipeTexturePresentsAndSwitchesToNewCpuEpoch(bool namedPipe)
    {
        using var peer = new ConsoleIpcTestPeer(namedPipe) { Gpu = true };
        using var client = new ConsoleIpcClient(peer, 1);
        Guid vm = Guid.NewGuid();
        await using var session = client.Session(new() { VmId = vm }, Inspect(client, vm));
        using var delivery = session.OpenDelivery();
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        delivery.Available += () => available.TrySetResult();
        session.Start();
        ulong id = await peer.Delivery.Task.WaitAsync(Timeout);
        using var texture = new ConsoleIpcTestTexture(64, 64);
        await peer.AttachGpu(texture.Shared, id, texture.Adapter, 64, 64);
        await peer.ReadyGpu(id, 1);
        await available.Task.WaitAsync(Timeout);
        using var frame = delivery.TakeLatest();
        Assert.IsNotNull(frame);
        using var renderer = new ConsoleSwapChainRenderer(_ => 0, () => (1, 1), (_, _) => { });
        Assert.AreEqual(ConsoleGpuPresentResult.Presented, renderer.TryPresent(frame, 64, 64));
        CollectionAssert.AreEqual(texture.Pixels, DesktopConsoleGraphicsTests.Readback(renderer));
        ulong[] epochs = await Task.WhenAll(Task.Run(delivery.RequestCpu), Task.Run(delivery.RequestCpu)).WaitAsync(Timeout);
        CollectionAssert.AreEqual(new ulong[] { 8, 8 }, epochs);
        Assert.AreEqual(1, peer.CpuSwitches);
        using var mapping = MemoryMappedFile.CreateNew(null, 4096);
        using var view = mapping.CreateViewAccessor();
        ConsoleIpcTestPeer.FullFrame(view, 8, 4, 4, 2, 17);
        var pixels = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.FrameReceived += f => pixels.TrySetResult(f.CopyPixels());
        await peer.AttachRing(mapping, 4096, 8);
        await peer.ReadyCpu(8, 2);
        CollectionAssert.AreEqual(Enumerable.Repeat((byte)17, 64).ToArray(), await pixels.Task.WaitAsync(Timeout));
        await session.DisconnectAsync().WaitAsync(Timeout);
    }
}
