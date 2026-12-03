using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed partial class ConsoleFileClipboardTests
{
    [TestMethod]
    public void DescriptorsMatchShellLayoutAndPreserveMetadata()
    {
        ConsoleFileDescriptor[] entries = [new("folder", true, null, 123), new(@"folder\猫.txt", false, 0x123456789, 456)];
        var group = ConsoleFileDescriptor.Encode(entries);
        Assert.AreEqual(1188, group.Length);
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
        Assert.IsFalse(channel.PasteIfCurrent(snapshot));
        backend.Emit(15, [], 1, 1);
        Assert.IsTrue(await accepted);
        Assert.IsTrue(channel.PasteIfCurrent(snapshot));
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
        Assert.IsFalse(channel.PasteIfCurrent(snapshot));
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
