using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Principal;
using System.Text;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.ConsoleIpc;
using ExHyperV.ConsoleIpc.Tests;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed partial class ConsoleFileClipboardTests
{
    [TestMethod]
    public void UnelevatedCallerCapturesDirectlyRegardlessOfShell()
    {
        foreach (bool elevated in new[] { false, true })
        foreach (bool system in new[] { false, true })
        foreach (int type in new[] { 0, 1, 2, 3, 99 })
            Assert.AreEqual(CaptureTokenPolicy.Direct, ConsoleFileDropHost.ResolveCapturePolicy(false, elevated, type, system));
    }

    [TestMethod]
    [DataRow(false, 3, false, true)]
    [DataRow(false, 1, false, true)]
    [DataRow(true, 1, false, true)]
    [DataRow(true, 2, false, false)]
    [DataRow(true, 0, false, false)]
    [DataRow(true, 3, false, false)]
    [DataRow(true, 99, false, false)]
    [DataRow(false, 3, true, false)]
    [DataRow(true, 1, true, false)]
    public void ElevatedCallerUsesOnlyPermittedShellTokens(bool elevated, int type, bool system, bool allow)
    {
        var expected = allow ? CaptureTokenPolicy.ImpersonateShell : CaptureTokenPolicy.Deny;
        Assert.AreEqual(expected, ConsoleFileDropHost.ResolveCapturePolicy(true, elevated, type, system));
    }

    [TestMethod]
    public void UnsplitElevatedTokenCapturesLocalFile()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        Assert.AreNotEqual(0, GetTokenInformation(identity.AccessToken, 20, out int elevated, sizeof(int), out _));
        Assert.AreNotEqual(0, GetTokenInformation(identity.AccessToken, 18, out int type, sizeof(int), out _));
        if (identity.IsSystem || elevated != 1 || type != 1)
            Assert.Inconclusive("Requires an unsplit elevated user token.");

        using var root = new TestFolder();
        string path = Path.Combine(root.Path, "selection.bin");
        byte[] payload = [1, 2, 3, 4];
        File.WriteAllBytes(path, payload);
        using var files = ConsoleFileDropHost.CaptureWithShellToken(identity.AccessToken, [path], default);
        CollectionAssert.AreEqual(payload, files.Read(0, 2, 0, (uint)payload.Length));
    }

    [LibraryImport("advapi32.dll")]
    private static partial int GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int size, out int required);

    [TestMethod]
    public void DescriptorsMatchShellLayoutAndPreserveMetadata()
    {
        ConsoleFileDescriptor[] entries = [new("folder", true, null, 123), new(@"folder\猫.txt", false, 0x123456789, 456)];
        var group = ConsoleFileDescriptor.Encode(entries);
        Assert.AreEqual(1188, group.Length);
        Assert.AreEqual(ConsoleFileDescriptor.FlagAttributes | ConsoleFileDescriptor.FlagWriteTime | ConsoleFileDescriptor.FlagProgressUi,
            BinaryPrimitives.ReadUInt32LittleEndian(group.AsSpan(4)));
        Assert.AreEqual(ConsoleFileDescriptor.FlagAttributes | ConsoleFileDescriptor.FlagWriteTime | ConsoleFileDescriptor.FlagFileSize | ConsoleFileDescriptor.FlagProgressUi,
            BinaryPrimitives.ReadUInt32LittleEndian(group.AsSpan(4 + 592)));
        Assert.AreEqual(0x10u, BinaryPrimitives.ReadUInt32LittleEndian(group.AsSpan(40)));
        Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(group.AsSpan(660)));
        Assert.AreEqual(0x23456789u, BinaryPrimitives.ReadUInt32LittleEndian(group.AsSpan(664)));
        CollectionAssert.AreEqual(entries, ConsoleFileDescriptor.Decode(group));
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDescriptor.Decode(group.AsSpan(0, group.Length - 1)));
        Array.Fill(group, (byte)0x61, 76, 520);
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDescriptor.Decode(group));
    }

    [TestMethod]
    [DataRow(@"..\escape")]
    [DataRow(@"dir\..\escape")]
    [DataRow(@"C:\file")]
    [DataRow(@"C:file")]
    [DataRow(@"\\server\share")]
    [DataRow(@"\file")]
    [DataRow("dir/file")]
    [DataRow("file:stream")]
    [DataRow("dir\\NUL.txt")]
    [DataRow("COM¹")]
    [DataRow("con .txt")]
    [DataRow("dir\\file.")]
    [DataRow("x|y")]
    [DataRow("dir\\\\file")]
    public void UnsafeNamesAreRejectedInBothDirections(string name)
    {
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDescriptor.Encode([new(name, false, 0, null)]));
        byte[] group = new byte[596];
        group[0] = 1;
        Encoding.Unicode.GetBytes(name, group.AsSpan(76));
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDescriptor.Decode(group));
    }

    [TestMethod]
    public void RejectsAliasedOrConflictingEntries()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDescriptor.Encode([new("Foo", false, 1, null), new("foo", true, null, null)]));
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDescriptor.Encode([new(@"dir\x", false, 0, null), new("DIR", false, 0, null)]));
    }

    [TestMethod]
    public void LocalSelectionExpandsFoldersPinsFilesAndBoundsReads()
    {
        using var root = new TestFolder();
        string sub = Directory.CreateDirectory(Path.Combine(root.Path, "nested")).FullName;
        Directory.CreateDirectory(Path.Combine(sub, "empty"));
        byte[] payload = new byte[ConsoleFileDescriptor.MaxChunk + 37];
        new Random(17).NextBytes(payload);
        string file = Path.Combine(sub, "bytes.bin");
        File.WriteAllBytes(file, payload);
        using var files = ConsoleLocalFiles.Capture([root.Path], default);
        var descriptors = ConsoleFileDescriptor.Decode(files.Descriptor);
        Assert.AreEqual(4, descriptors.Length);
        Assert.IsTrue(descriptors.Any(d => d.Directory && d.Name.EndsWith(@"nested\empty", StringComparison.Ordinal)));
        uint index = (uint)Array.FindIndex(descriptors, d => !d.Directory);
        Assert.AreEqual(payload.Length, BinaryPrimitives.ReadInt64LittleEndian(files.Read(index, 1, 0, 8)));
        CollectionAssert.AreEqual(payload[..ConsoleFileDescriptor.MaxChunk], files.Read(index, 2, 0, ConsoleFileDescriptor.MaxChunk));
        CollectionAssert.AreEqual(payload[^37..], files.Read(index, 2, ConsoleFileDescriptor.MaxChunk, 400));
        Assert.IsEmpty(files.Read(index, 2, payload.Length, 8));
        Assert.ThrowsExactly<InvalidDataException>(() => files.Read(index, 2, 0, ConsoleFileDescriptor.MaxChunk + 1));
        Assert.ThrowsExactly<InvalidDataException>(() => files.Read(uint.MaxValue, 2, 0, 1));
        Assert.ThrowsExactly<InvalidDataException>(() => ConsoleLocalFiles.Capture([Path.Combine(sub, "..", "nested", "bytes.bin")], default));
        Assert.ThrowsExactly<IOException>(() => File.OpenWrite(file));
    }

    [TestMethod]
    public void LocalSelectionAllowsDeleteAndRenameWhilePinnedAndStillBlocksWriters()
    {
        using var root = new TestFolder();
        byte[] payload = [10, 20, 30, 40, 50, 60];
        string original = Path.Combine(root.Path, "USBProxy.exe");
        string renamed = Path.Combine(root.Path, "USBProxy_moved.exe");
        File.WriteAllBytes(original, payload);

        using var files = ConsoleLocalFiles.Capture([original], default);
        Assert.ThrowsExactly<IOException>(() => File.OpenWrite(original));

        File.Move(original, renamed);
        Assert.IsFalse(File.Exists(original));
        Assert.IsTrue(File.Exists(renamed));
        CollectionAssert.AreEqual(payload, files.Read(0, 2, 0, (uint)payload.Length));

        File.Delete(renamed);
        Assert.IsFalse(File.Exists(renamed));
        CollectionAssert.AreEqual(payload, files.Read(0, 2, 0, (uint)payload.Length));
    }

    [TestMethod]
    public async Task HostResponsesRequireTheAdvertisedRevisionAndMatchingAck()
    {
        using var root = new TestFolder();
        string path = Path.Combine(root.Path, "bytes.bin");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = await Open(backend);
        IConsoleFileClipboard channel = connection;
        var snapshot = ConsoleLocalFiles.Capture([path], default);
        var accepted = channel.AnnounceAsync(snapshot, default);
        await NextPacket(backend, 11);
        backend.Emit(15, [], 0, 1);
        Assert.IsFalse(accepted.IsCompleted);
        Assert.IsFalse(await channel.PasteIfCurrentAsync(snapshot, default));
        backend.Emit(15, [], 1, 1);
        Assert.IsTrue(await accepted);
        Assert.IsTrue(await channel.PasteIfCurrentAsync(snapshot, default));
        Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(await NextPacket(backend, 14)));
        var request = new byte[28];
        request[0] = 18;
        request[8] = 2;
        request[12] = 1;
        request[20] = 2;
        backend.Emit(12, request, 1);
        byte[] reply = await NextPacket(backend, 12);
        Assert.AreEqual(1, reply[8]);
        CollectionAssert.AreEqual(new byte[] { 2, 3 }, reply[12..]);
        backend.Emit(16, [], 1, 2);
        backend.Emit(12, request, 1);
        reply = await NextPacket(backend, 12);
        Assert.AreEqual(0, reply[8]);
        Assert.AreEqual(12, reply.Length);
        Assert.IsFalse(channel.IsCurrent(snapshot));
        Assert.IsFalse(await channel.PasteIfCurrentAsync(snapshot, default));
    }

    [TestMethod]
    public void DropFilesReadsBoundedUnicodeAndAnsiLists()
    {
        foreach (bool wide in new[] { true, false })
        {
            var names = new[] { @"C:\folder\a.txt", @"C:\folder\b.txt" };
            byte[] data = (wide ? Encoding.Unicode : Encoding.ASCII).GetBytes(string.Join('\0', names) + "\0\0");
            byte[] block = new byte[20 + data.Length];
            block[0] = 20;
            block[16] = wide ? (byte)1 : (byte)0;
            data.CopyTo(block, 20);
            nint memory = Marshal.AllocHGlobal(block.Length);
            try
            {
                Marshal.Copy(block, 0, memory, block.Length);
                CollectionAssert.AreEqual(names, ConsoleFileDropHost.ReadPaths(memory));
                Marshal.WriteInt32(memory, int.MaxValue);
                Assert.ThrowsExactly<InvalidDataException>(() => ConsoleFileDropHost.ReadPaths(memory));
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
    }

    [TestMethod]
    public async Task LateRemoteRepliesCannotCompleteNewReadsAndDisconnectCancels()
    {
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = await Open(backend);
        var first = Receive(connection, backend, 1);
        Task<byte[]> old = first.RequestAsync(0, 2, 0, 4, default);
        uint id = StreamId(await NextPacket(backend, 13));
        var current = Receive(connection, backend, 2);
        await Assert.ThrowsAsync<OperationCanceledException>(() => old);
        Assert.IsFalse(first.IsCurrent);
        using var cancel = new CancellationTokenSource();
        var abandoned = current.RequestAsync(0, 2, 0, 4, cancel.Token);
        uint abandonedId = StreamId(await NextPacket(backend, 13));
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);
        var read = current.RequestAsync(0, 1, 0, 8, default);
        uint currentId = StreamId(await NextPacket(backend, 13));
        backend.Emit(14, [99], id, 1);
        backend.Emit(14, [42], abandonedId, 1);
        Assert.IsFalse(read.IsCompleted);
        backend.Emit(14, BitConverter.GetBytes(123L), currentId, 1);
        Assert.AreEqual(123L, BitConverter.ToInt64(await read));
        var pending = current.RequestAsync(0, 2, 0, 4, default);
        await connection.DisconnectAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.IsFalse(current.IsCurrent);
    }

    [TestMethod]
    public async Task ShellDataObjectRendersIndexedStreamsOnDemand()
    {
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = await Open(backend);
        var remote = Receive(connection, backend, 1);
        var transfer = Task.Run(() => ReadFromDataObject(remote));
        byte[] size = await NextPacket(backend, 13);
        Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(size.AsSpan(12)));
        backend.Emit(14, BitConverter.GetBytes(4L), StreamId(size), 1);
        byte[] range = await NextPacket(backend, 13);
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32LittleEndian(range.AsSpan(12)));
        Assert.AreEqual(2L, BinaryPrimitives.ReadInt64LittleEndian(range.AsSpan(16)));
        backend.Emit(14, [13, 42], StreamId(range), 1);
        CollectionAssert.AreEqual(new byte[] { 13, 42 }, await transfer);
    }

    [TestMethod]
    public async Task ShellStreamCopyToReturnsSuccessAtEofWithoutEmptyWrites()
    {
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = await Open(backend);
        var remote = Receive(connection, backend, 1);
        var transfer = Task.Run(() => CopyToMemoryViaDataObject(remote));
        byte[] size = await NextPacket(backend, 13);
        Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(size.AsSpan(12)));
        backend.Emit(14, BitConverter.GetBytes(3L), StreamId(size), 1);
        byte[] range = await NextPacket(backend, 13);
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32LittleEndian(range.AsSpan(12)));
        backend.Emit(14, [7, 8, 9], StreamId(range), 1);
        var (hr, read, written, bytes) = await transfer;
        Assert.AreEqual(0, hr);
        Assert.AreEqual(3ul, read);
        Assert.AreEqual(3ul, written);
        CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, bytes);
    }

    private static unsafe (int Hr, ulong Read, ulong Written, byte[] Bytes) CopyToMemoryViaDataObject(ConsoleRemoteFiles remote)
    {
        var source = new ConsoleFileStream(remote, 0);
        Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(0, 1, out nint dest));
        try
        {
            ulong read, written;
            int hr = source.CopyTo(dest, ulong.MaxValue, &read, &written);
            var managedDest = ComInterfaceMarshaller<IShellStream>.ConvertToManaged((void*)dest)!;
            Assert.AreEqual(0, managedDest.Seek(0, 0, null));
            byte[] buffer = new byte[written];
            uint got = 0;
            fixed (byte* p = buffer)
                _ = managedDest.Read(p, (uint)buffer.Length, &got);
            return (hr, read, written, buffer[..(int)got]);
        }
        finally { Marshal.Release(dest); }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CreateStreamOnHGlobal(nint hGlobal, int deleteOnRelease, out nint stream);

    [TestMethod]
    public async Task ConsoleIpcExtendedClipboardStreams64BitEpochFilesAndRejectsSliceGaps()
    {
        using var peer = new ConsoleIpcTestPeer(false) { DirectFeatures = ConsoleIpcWire.ExtendedClipboard };
        using var client = new ConsoleIpcClient(peer, 1);
        Guid vm = Guid.NewGuid();
        var access = client.Inspect(vm, "viewer", wait: true);
        await using var session = (ConsoleIpcSession)client.Session(new() { VmId = vm, RedirectClipboard = true }, access);

        var remoteReady = new TaskCompletionSource<ConsoleRemoteFiles>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.FilesReceived += f => remoteReady.TrySetResult(f);
        session.Start();
        await peer.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await peer.Push(IpcMessage.ClipboardAvailability, w =>
        {
            w.Text("console-guest"); w.Write(vm.ToByteArray()); w.Text("guest");
            w.Write(true); w.Write(true); w.Write(true);
        });
        Assert.IsFalse(session.IsFileClipboardReady);

        var capSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ClipboardAvailabilityChanged += _ => { if (session.IsFileClipboardReady) capSeen.TrySetResult(); };
        await peer.Push(IpcMessage.ClipboardCapabilityChanged, w => w.Write(true));
        await capSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(session.IsFileClipboardReady);

        // Emit 64-bit Guest epoch (> uint.MaxValue) file announce and read via ConsoleFileDataObject!
        const ulong wideGuestEpoch = 0x0000010000000042UL;
        byte[] group = ConsoleFileDescriptor.Encode([new("wide.bin", false, null, 777)]);
        await peer.Push(IpcMessage.ClipboardFileAnnounce, w =>
        {
            w.Write(peer.Control.Generation);
            w.Write(wideGuestEpoch);
            w.Write(1);
            w.Write(group.Length);
            w.Write(0);
            w.Write(group.Length);
            w.Write(group);
        });

        var remote = await remoteReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(wideGuestEpoch, remote.Epoch);
        remote.ReportPublishResult(true);

        using (var ackReader = await peer.Receive(IpcMessage.ClipboardFileAck))
        {
            Assert.AreEqual(peer.Control.Generation, ackReader.ReadUInt64());
            Assert.AreEqual(wideGuestEpoch, ackReader.ReadUInt64());
            Assert.IsTrue(ackReader.Flag());
        }

        var readTask = Task.Run(() => ReadFromDataObject(remote));
        using (var sizeReq = await peer.Receive(IpcMessage.ClipboardFileRequest))
        {
            _ = sizeReq.ReadUInt64();
            Assert.AreEqual(wideGuestEpoch, sizeReq.ReadUInt64());
            ulong reqId = sizeReq.ReadUInt64();
            Assert.AreEqual(0, sizeReq.ReadInt32());
            Assert.AreEqual(1u, sizeReq.ReadUInt32());
            await peer.Push(IpcMessage.ClipboardFileResponse, w =>
            {
                w.Write(peer.Control.Generation);
                w.Write(wideGuestEpoch);
                w.Write(reqId);
                w.Write(0u);
                w.Write(8);
                w.Write(4L);
            });
        }
        using (var rangeReq = await peer.Receive(IpcMessage.ClipboardFileRequest))
        {
            _ = rangeReq.ReadUInt64();
            Assert.AreEqual(wideGuestEpoch, rangeReq.ReadUInt64());
            ulong reqId = rangeReq.ReadUInt64();
            Assert.AreEqual(0, rangeReq.ReadInt32());
            Assert.AreEqual(2u, rangeReq.ReadUInt32());
            Assert.AreEqual(2L, rangeReq.ReadInt64());
            await peer.Push(IpcMessage.ClipboardFileResponse, w =>
            {
                w.Write(peer.Control.Generation);
                w.Write(wideGuestEpoch);
                w.Write(reqId);
                w.Write(0u);
                w.Write(2);
                w.Write([0x77, 0x88]);
            });
        }
        CollectionAssert.AreEqual(new byte[] { 0x77, 0x88 }, await readTask);

        // Slice gap in multi-slice announce must fail-close the session with EXT-IPC!
        var disconnected = new TaskCompletionSource<ConsoleDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += info => disconnected.TrySetResult(info);
        byte[] twoGroup = ConsoleFileDescriptor.Encode([new("a.bin", false, 1, null), new("b.bin", false, 2, null)]);
        await peer.Push(IpcMessage.ClipboardFileAnnounce, w =>
        {
            w.Write(peer.Control.Generation); w.Write(wideGuestEpoch + 1);
            w.Write(2); w.Write(twoGroup.Length); w.Write(0); w.Write(100); w.Write(twoGroup, 0, 100);
        });
        await peer.Push(IpcMessage.ClipboardFileAnnounce, w =>
        {
            w.Write(peer.Control.Generation); w.Write(wideGuestEpoch + 1);
            w.Write(2); w.Write(twoGroup.Length); w.Write(104); w.Write(100); w.Write(twoGroup, 104, 100);
        });
        var disc = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(IpcFailure.Incompatible, disc.ErrorCode);
    }

    [TestMethod]
    public async Task ConsoleIpcMultiSliceAnnounceSupersedeReturnsFalseWithoutThrowing()
    {
        using var folder = new TestFolder();
        string fileA = Path.Combine(folder.Path, "alpha.bin");
        string fileB = Path.Combine(folder.Path, "beta.bin");
        File.WriteAllBytes(fileA, [1, 2, 3, 4]);
        File.WriteAllBytes(fileB, [5, 6, 7, 8]);

        using var peer = new ConsoleIpcTestPeer(false) { DirectFeatures = ConsoleIpcWire.ExtendedClipboard };
        using var client = new ConsoleIpcClient(peer, 1);
        Guid vm = Guid.NewGuid();
        var access = client.Inspect(vm, "viewer", wait: true);
        await using var session = (ConsoleIpcSession)client.Session(new() { VmId = vm, RedirectClipboard = true }, access);

        var capSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ClipboardAvailabilityChanged += _ => { if (session.IsFileClipboardReady) capSeen.TrySetResult(); };
        session.Start();
        await peer.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await peer.Push(IpcMessage.ClipboardAvailability, w =>
        {
            w.Text("console-guest"); w.Write(vm.ToByteArray()); w.Text("guest");
            w.Write(true); w.Write(true); w.Write(true);
        });
        await peer.Push(IpcMessage.ClipboardCapabilityChanged, w => w.Write(true));
        await capSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

        IConsoleFileClipboard files = session;

        // Fire 20 rapid back-to-back AnnounceAsync calls interleaved with SetClipboard/RevokeFiles
        // without waiting for peer ACKs; superseded AnnounceAsync calls MUST return false cleanly (never throw!).
        var tasks = new List<Task<bool>>(20);
        var stormSelections = new List<ConsoleLocalFiles>(20);
        for (int i = 0; i < 20; i++)
        {
            var sel = ConsoleLocalFiles.Capture([fileA], CancellationToken.None);
            stormSelections.Add(sel);
            tasks.Add(files.AnnounceAsync(sel, CancellationToken.None));
            if ((i & 1) == 0)
                Assert.IsTrue(session.SetClipboard(new([new(13u, null, Encoding.Unicode.GetBytes($"sup-{i}\0"))])));
            else
                files.RevokeFiles();
        }

        bool[] outcomes = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
        foreach (bool ok in outcomes)
            Assert.IsFalse(ok);
        foreach (var s in stormSelections)
            s.Dispose();

        // Drain storm frames until the 2-file post-storm AnnounceAsync arrives, then ACK it and verify success!
        using var finalSel = ConsoleLocalFiles.Capture([fileA, fileB], CancellationToken.None);
        Task<bool> finalAnnounce = files.AnnounceAsync(finalSel, CancellationToken.None);
        ulong finalEpoch = 0;
        while (finalEpoch == 0)
        {
            using var msg = await peer.Receive(IpcMessage.ClipboardFileAnnounce).WaitAsync(TimeSpan.FromSeconds(5));
            _ = msg.ReadUInt64(); // gen
            ulong ep = msg.ReadUInt64();
            int count = msg.ReadInt32();
            if (count == 2)
                finalEpoch = ep;
        }
        await peer.Push(IpcMessage.ClipboardFileAck, w =>
        {
            w.Write(peer.Control.Generation);
            w.Write(finalEpoch);
            w.Write(true);
        });
        Assert.IsTrue(await finalAnnounce.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static unsafe byte[] ReadFromDataObject(ConsoleRemoteFiles remote)
    {
        var obj = new ConsoleFileDataObject(remote);
        nint enumerator, clone;
        Assert.AreEqual(0, obj.EnumFormatEtc(1, &enumerator));
        try
        {
            var formats = ComInterfaceMarshaller<IShellEnumFormats>.ConvertToManaged((void*)enumerator)!;
            ShellFormat* f = stackalloc ShellFormat[2];
            uint count;
            Assert.AreEqual(0, formats.Next(2, f, &count));
            Assert.AreEqual(2u, count);
            Assert.AreEqual(0, formats.Clone(&clone));
            ComInterfaceMarshaller<IShellEnumFormats>.Free((void*)clone);
            ShellMedium medium;
            Assert.AreEqual(0, obj.GetData(f, &medium));
            Assert.AreEqual(1u, medium.Type);
            ReleaseStgMedium(&medium);
            f[1].Index = 1;
            Assert.IsTrue(obj.GetData(f + 1, &medium) < 0);
            f[1].Index = 0;
            Assert.AreEqual(0, obj.GetData(f + 1, &medium));
            try
            {
                var stream = ComInterfaceMarshaller<IShellStream>.ConvertToManaged((void*)medium.Value)!;
                Assert.AreEqual(0, stream.Seek(2, 0, null));
                byte* bytes = stackalloc byte[4];
                Assert.AreEqual(1, stream.Read(bytes, 4, &count));
                Assert.AreEqual(2u, count);
                return new ReadOnlySpan<byte>(bytes, 2).ToArray();
            }
            finally { ReleaseStgMedium(&medium); }
        }
        finally { ComInterfaceMarshaller<IShellEnumFormats>.Free((void*)enumerator); }
    }

    [TestMethod]
    public void FinalPathAndReparsePolicyAllowTsclientAndCloudPlaceholdersWhileBlockingLinks()
    {
        Assert.IsTrue(ConsoleLocalFiles.IsMatchingFinalPath(@"C:\Users\demo\a.bin", @"\\?\C:\Users\demo\a.bin", 0));
        Assert.IsFalse(ConsoleLocalFiles.IsMatchingFinalPath(@"C:\Users\demo\a.bin", @"\\?\C:\Windows\System32\a.bin", 0));
        Assert.IsFalse(ConsoleLocalFiles.IsMatchingFinalPath(@"C:\Users\demo\a.bin", default, 1));
        Assert.IsTrue(ConsoleLocalFiles.IsMatchingFinalPath(@"\\tsclient\C\Users\demo\a.bin", @"\\?\UNC\;C:0000000000001234\tsclient\C\Users\demo\a.bin", 0));
        Assert.IsTrue(ConsoleLocalFiles.IsMatchingFinalPath(@"\\tsclient\C\Users\demo\a.bin", default, 1));
        Assert.IsTrue(ConsoleLocalFiles.IsMatchingFinalPath(@"\\tsclient\C\Users\demo\a.bin", default, 50));
        Assert.IsFalse(ConsoleLocalFiles.IsMatchingFinalPath(@"\\tsclient\C\Users\demo\a.bin", @"\\?\UNC\other\share\a.bin", 0));

        Assert.IsTrue(ConsoleLocalFiles.IsCloudReparseTag(0x9000001Au));
        Assert.IsTrue(ConsoleLocalFiles.IsCloudReparseTag(0x9000301Au));
        Assert.IsFalse(ConsoleLocalFiles.IsCloudReparseTag(0xA000000Cu)); // IO_REPARSE_TAG_SYMLINK
        Assert.IsFalse(ConsoleLocalFiles.IsCloudReparseTag(0xA0000003u)); // IO_REPARSE_TAG_MOUNT_POINT
    }

    [TestMethod]
    public async Task VirtualClipboardSourceStreamsNestedDataObjectWithProgressFlag()
    {
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = await Open(backend);
        var outerRemote = Receive(connection, backend, 1);

        using var captured = await ConsoleVirtualFileSource.CaptureAsync(() =>
            unsafeAcquire(outerRemote), default);
        Assert.IsNotNull(captured);
        var entries = ConsoleFileDescriptor.Decode(captured.Descriptor);
        Assert.AreEqual(1, entries.Length);
        Assert.AreEqual("data.bin", entries[0].Name);
        Assert.AreNotEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(captured.Descriptor.AsSpan(4)) & ConsoleFileDescriptor.FlagProgressUi);

        var sizeTask = Task.Run(() => captured.Read(0, 1, 0, 8));
        byte[] sizeReq = await NextPacket(backend, 13);
        Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(sizeReq.AsSpan(12)));
        backend.Emit(14, BitConverter.GetBytes(6L), StreamId(sizeReq), 1);
        Assert.AreEqual(6L, BinaryPrimitives.ReadInt64LittleEndian(await sizeTask));

        var rangeTask = Task.Run(() => captured.Read(0, 2, 2, 3));
        byte[] rangeReq = await NextPacket(backend, 13);
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32LittleEndian(rangeReq.AsSpan(12)));
        Assert.AreEqual(2L, BinaryPrimitives.ReadInt64LittleEndian(rangeReq.AsSpan(16)));
        Assert.AreEqual(3, BinaryPrimitives.ReadInt32LittleEndian(rangeReq.AsSpan(24)));
        backend.Emit(14, [0x11, 0x22, 0x33], StreamId(rangeReq), 1);
        CollectionAssert.AreEqual(new byte[] { 0x11, 0x22, 0x33 }, await rangeTask);

        captured.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => captured.Read(0, 2, 0, 1));

        static unsafe nint unsafeAcquire(ConsoleRemoteFiles files) =>
            (nint)ComInterfaceMarshaller<IShellDataObject>.ConvertToUnmanaged(new ConsoleFileDataObject(files));
    }

    [TestMethod]
    public async Task FilesReceivedRunsOutsideConnectionGate()
    {
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = await Open(backend);
        bool crossThreadReadOk = false;
        connection.FilesReceived += files =>
        {
            var probe = Task.Run(() => connection.IsFileClipboardReady && connection.IsCurrent(files));
            crossThreadReadOk = probe.Wait(TimeSpan.FromSeconds(2)) && probe.Result;
        };
        backend.Emit(16, [], 0, 1);
        backend.Emit(13, ConsoleFileDescriptor.Encode([new("probe.txt", false, 4, null)]), 0, 1);
        Assert.IsTrue(crossThreadReadOk, "FilesReceived must run outside connection gate to avoid AB-BA deadlocks.");
    }

    [LibraryImport("ole32.dll")] private static unsafe partial void ReleaseStgMedium(ShellMedium* medium);
    private static uint StreamId(byte[] packet) => BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4));
    private static ConsoleRemoteFiles Receive(FreeRdpConsoleConnection connection, ConsoleConnectionChecks.FakeBackend backend, uint epoch)
    {
        ConsoleRemoteFiles? received = null;
        void Capture(ConsoleRemoteFiles f) => received = f;
        connection.FilesReceived += Capture;
        backend.Emit(16, [], 0, epoch);
        backend.Emit(13, ConsoleFileDescriptor.Encode([new("data.bin", false, null, null)]), 0, epoch);
        connection.FilesReceived -= Capture;
        return received!;
    }
    private static async Task<FreeRdpConsoleConnection> Open(ConsoleConnectionChecks.FakeBackend backend)
    {
        var connection = new FreeRdpConsoleConnection(new() { VmId = Guid.NewGuid() }, true, backend);
        connection.Start();
        await backend.Native.RunEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        backend.Emit(5, [], 1);
        return connection;
    }

    private static async Task<byte[]> NextPacket(ConsoleConnectionChecks.FakeBackend backend, uint kind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (backend.Native.Sent.TryDequeue(out var item) && item.Kind == kind) return item.Bytes;
            await Task.Delay(5, timeout.Token);
        }
    }

    private sealed class TestFolder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("exhv-clip-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
