using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

[StructLayout(LayoutKind.Sequential)]
internal struct ShellStreamStat
{
    internal nint Name;
    internal uint Type;
    internal long Size, Modified, Created, Accessed;
    internal uint Mode, Locks;
    internal Guid ClassId;
    internal uint State, Reserved;
}

[GeneratedComInterface, Guid("0c733a30-2a1c-11ce-ade5-00aa0044773d")]
internal unsafe partial interface IShellSequentialStream
{
    [PreserveSig] int Read(byte* buffer, uint count, uint* read);
    [PreserveSig] int Write(byte* buffer, uint count, uint* written);
}

[GeneratedComInterface, Guid("0000000c-0000-0000-c000-000000000046")]
internal unsafe partial interface IShellStream : IShellSequentialStream
{
    [PreserveSig] int Seek(long offset, uint origin, ulong* newPosition);
    [PreserveSig] int SetSize(ulong size);
    [PreserveSig] int CopyTo(nint destination, ulong count, ulong* read, ulong* written);
    [PreserveSig] int Commit(uint flags);
    [PreserveSig] int Revert();
    [PreserveSig] int LockRegion(ulong offset, ulong count, uint type);
    [PreserveSig] int UnlockRegion(ulong offset, ulong count, uint type);
    [PreserveSig] int Stat(ShellStreamStat* stat, uint flags);
    [PreserveSig] int Clone(nint* result);
}

[GeneratedComClass]
internal sealed unsafe partial class ConsoleFileStream(ConsoleRemoteFiles files, int index) : IShellStream
{
    private const int ReadFault = unchecked((int)0x8003001e), InvalidFunction = unchecked((int)0x80030001);
    private readonly object gate = new();
    private long position;
    private long? size = files.Entries[index].Size;
    private long Length
    {
        get
        {
            if (!files.IsCurrent) throw new IOException();
            if (size is long known) return known;
            var data = files.RequestAsync(index, 1, 0, 8, default).GetAwaiter().GetResult();
            long length = BinaryPrimitives.ReadInt64LittleEndian(data);
            if (length < 0) throw new InvalidDataException();
            size = length;
            return length;
        }
    }

    public int Read(byte* buffer, uint count, uint* read)
    {
        if (read != null) *read = 0;
        if (count != 0 && buffer == null) return ConsoleFileDataObject.PointerError;
        uint total = 0;
        lock (gate)
        {
            try
            {
                long length = Length;
                while (total < count && position < length)
                {
                    int take = (int)Math.Min(Math.Min(count - total, ConsoleFileDescriptor.MaxChunk), length - position);
                    var part = files.RequestAsync(index, 2, position, take, default).GetAwaiter().GetResult();
                    if (part.Length == 0) return ReadFault;
                    part.CopyTo(new Span<byte>(buffer + total, part.Length));
                    total += (uint)part.Length;
                    position += part.Length;
                    if (read != null) *read = total;
                }
                return total == count ? 0 : 1;
            }
            catch (Exception) { return ReadFault; }
        }
    }

    public int Seek(long offset, uint origin, ulong* newPosition)
    {
        lock (gate)
        {
            try
            {
                long start = origin switch { 0 => 0, 1 => position, 2 => Length, _ => throw new ArgumentException() };
                long target = checked(start + offset);
                if (target < 0) return InvalidFunction;
                position = target;
                if (newPosition != null) *newPosition = (ulong)target;
                return 0;
            }
            catch (Exception) { return InvalidFunction; }
        }
    }

    public int CopyTo(nint destination, ulong count, ulong* read, ulong* written)
    {
        if (read != null) *read = 0;
        if (written != null) *written = 0;
        if (destination == 0) return ConsoleFileDataObject.PointerError;
        var write = (delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)(*(nint**)destination)[4];
        var buffer = new byte[(int)Math.Min(count, 65536ul)];
        fixed (byte* p = buffer)
        {
            while (count > 0)
            {
                uint got, sent = 0;
                int hr = Read(p, (uint)Math.Min(count, (ulong)buffer.Length), &got);
                if (read != null) *read += got;
                if (hr < 0) return hr;
                if (got > 0)
                {
                    int writeHr = write(destination, p, got, &sent);
                    if (written != null) *written += sent;
                    if (writeHr < 0) return writeHr;
                    if (sent != got) return unchecked((int)0x8003001d);
                }
                if (hr == 1) return 0;
                count -= got;
            }
        }
        return 0;
    }

    public int Stat(ShellStreamStat* stat, uint flags)
    {
        if (stat == null) return ConsoleFileDataObject.PointerError;
        *stat = default;
        lock (gate)
        {
            try
            {
                stat->Size = Length;
                stat->Type = 2;
                stat->Modified = files.Entries[index].WriteTime ?? 0;
                if ((flags & 1) == 0) stat->Name = Marshal.StringToCoTaskMemUni(files.Entries[index].Name);
                return 0;
            }
            catch (Exception) { return ReadFault; }
        }
    }

    public int Clone(nint* result)
    {
        if (result == null) return ConsoleFileDataObject.PointerError;
        lock (gate)
            *result = (nint)ComInterfaceMarshaller<IShellStream>.ConvertToUnmanaged(new ConsoleFileStream(files, index) { position = position, size = size });
        return 0;
    }
    public int Write(byte* buffer, uint count, uint* written) { if (written != null) *written = 0; return unchecked((int)0x80030005); }
    public int SetSize(ulong value) => unchecked((int)0x80030005);
    public int Commit(uint flags) => 0;
    public int Revert() => InvalidFunction;
    public int LockRegion(ulong offset, ulong count, uint type) => InvalidFunction;
    public int UnlockRegion(ulong offset, ulong count, uint type) => InvalidFunction;
}
