using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

// One producer, one consumer, one business grant. The session serializes writes.
internal sealed unsafe class ConsoleDirectUpload : IDisposable
{
    private const int HeaderBytes = 64, SlotHeader = 16;
    private sealed class View : SafeHandleZeroOrMinusOneIsInvalid
    {
        public View() : base(true) { }
        protected override bool ReleaseHandle() => UnmapViewOfFile(handle);
    }

    private readonly View view;
    private readonly SafeWaitHandle ready;
    private readonly int slots, stride;
    private long written;
    internal ulong Generation { get; }

    internal ConsoleDirectUpload(SafeFileHandle section, SafeWaitHandle signal, ulong generation,
        int bytes, int slotCount, int slotBytes)
    {
        if (generation == 0 || slotCount is < 1 or > 256 || slotBytes is < 256 or > (1 << 20) ||
            slotBytes % 8 != 0 || bytes != HeaderBytes + (long)slotCount * slotBytes || bytes > (16 << 20))
            throw new IpcFailure(IpcFailure.Incompatible);
        view = MapViewOfFile(section, 2, 0, 0, (nuint)bytes);
        if (view.IsInvalid) { view.Dispose(); throw new IpcFailure(IpcFailure.Incompatible); }
        slots = slotCount;
        stride = slotBytes;
        Generation = generation;
        ready = signal;
    }

    private byte* Address => (byte*)view.DangerousGetHandle();
    private bool HasRoom(int count)
    {
        long consumed = Volatile.Read(ref *(long*)Address);
        if (consumed < 0 || consumed > written || written - consumed > slots)
            throw new IpcFailure(IpcFailure.Incompatible);
        return count <= slots - (written - consumed);
    }

    private void Append(IpcMessage kind, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> data)
    {
        byte* slot = Address + HeaderBytes + (written % slots) * stride;
        var header = new Span<byte>(slot, SlotHeader);
        BinaryPrimitives.WriteInt64LittleEndian(header, checked(written + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)kind);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], prefix.Length + data.Length);
        var payload = new Span<byte>(slot + SlotHeader, stride - SlotHeader);
        prefix.CopyTo(payload);
        data.CopyTo(payload[prefix.Length..]);
        written++;
    }

    private bool Publish()
    {
        Volatile.Write(ref *(long*)(Address + 8), written);
        if (!SetEvent(ready)) throw new IOException("EXT-DIRECT");
        return true;
    }

    internal bool Input(IpcMessage type, ReadOnlySpan<byte> body)
    {
        if (body.Length > stride - SlotHeader || !HasRoom(1)) return false;
        Append(type, [], body);
        return Publish();
    }

    internal bool Microphone(ConsoleAudioFormat format, ReadOnlySpan<byte> samples)
    {
        Span<byte> prefix = stackalloc byte[24];
        int block = format.Channels * (format.SampleFormat == ConsoleAudioSampleFormat.Signed16LittleEndian ? 2 : 4);
        int chunk = (stride - SlotHeader - prefix.Length) / block * block;
        if (chunk == 0 || !HasRoom((samples.Length + chunk - 1) / chunk)) return false;
        BinaryPrimitives.WriteUInt64LittleEndian(prefix, Generation);
        BinaryPrimitives.WriteInt32LittleEndian(prefix[8..], format.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(prefix[12..], format.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(prefix[16..], (int)format.SampleFormat);
        while (!samples.IsEmpty)
        {
            int length = Math.Min(chunk, samples.Length);
            BinaryPrimitives.WriteInt32LittleEndian(prefix[20..], length);
            Append(IpcMessage.AudioInput, prefix, samples[..length]);
            samples = samples[length..];
        }
        return Publish();
    }

    public void Dispose() { ready.Dispose(); view.Dispose(); }

    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern View MapViewOfFile(SafeFileHandle section, uint access, uint high, uint low, nuint bytes);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool UnmapViewOfFile(nint address);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetEvent(SafeWaitHandle handle);
}
