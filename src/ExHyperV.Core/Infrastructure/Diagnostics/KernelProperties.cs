using System.Buffers.Binary;
using System.Runtime.InteropServices;
using static ExHyperV.Services.HostCpuEtwNative;

namespace ExHyperV.Tools;

internal static unsafe partial class KernelProperties
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor { internal ulong Name; internal uint Index, Reserved; }

    [LibraryImport("tdh.dll")]
    private static partial uint TdhGetEventInformation(EVENT_RECORD* record, uint count, nint context, byte* info, ref uint bytes);

    [LibraryImport("tdh.dll")]
    private static partial uint TdhGetProperty(EVENT_RECORD* record, uint count, nint context, uint descriptors,
        Descriptor* property, uint size, byte* value);

    [LibraryImport("tdh.dll")]
    private static partial uint TdhGetPropertySize(EVENT_RECORD* record, uint count, nint context, uint descriptors,
        Descriptor* property, out uint size);

    // VMMS and Worker frequently encode the VM GUID as a terminated UTF-16 field.
    // Only accept the exact wire lengths and shapes. No managed string is materialized.
    internal static Guid? VmGuid(ushort type, ReadOnlySpan<byte> data)
    {
        if (type == 15 && data.Length == 16) return new Guid(data);
        if (type != 1 || data.Length is not (74 or 78)) return null;
        var chars = MemoryMarshal.Cast<byte, char>(data);
        if (chars[^1] != '\0') return null;
        return Guid.TryParseExact(chars[..^1], data.Length == 74 ? "D" : "B", out var id) ? id : null;
    }

    internal static int CodeIndex(ReadOnlySpan<char> key)
    {
        for (int i = 0; i < WindowsEvents.Codes.Length; i++)
            if (key.Equals(WindowsEvents.Codes[i], StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static bool IsScalarCodeType(ushort type) => type is (>= 3 and <= 10) or 20 or 21;

    // TDH_INTYPE scalar numbers, or strict NUL-terminated numeric code literals (e.g. VMMS/Worker "0x80070057\0" or "%%2147942487\0").
    // Arbitrary text or binary blobs are never reinterpreted as numbers.
    internal static NativeCode? Decode(ReadOnlySpan<char> key, ushort type, ReadOnlySpan<byte> bytes)
    {
        int index = CodeIndex(key);
        if (index < 0) return null;
        if (type == 1)
        {
            if (bytes.Length is < 4 or > 46 || (bytes.Length & 1) != 0) return null;
            var chars = MemoryMarshal.Cast<byte, char>(bytes);
            if (chars[^1] != '\0') return null;
            return WindowsEvents.TryCodeSpan(chars[..^1], out ulong code) ? new(index, code) : null;
        }
        return type switch
        {
            3 or 4 when bytes.Length >= 1 => new(index, bytes[0]),
            5 or 6 when bytes.Length >= 2 => new(index, BinaryPrimitives.ReadUInt16LittleEndian(bytes)),
            7 or 8 or 20 when bytes.Length >= 4 => new(index, BinaryPrimitives.ReadUInt32LittleEndian(bytes)),
            9 or 10 or 21 when bytes.Length >= 8 => new(index, BinaryPrimitives.ReadUInt64LittleEndian(bytes)),
            _ => null
        };
    }

    internal static NativeCode[] Read(EVENT_RECORD* record, out Guid? vm)
    {
        vm = null;
        if (record->UserDataLength == 0) return [];
        // tdh.h TRACE_EVENT_INFO and EVENT_PROPERTY_INFO have no architecture-sized pointers.
        const int header = 112, stride = 24, capacity = 16384;
        byte* info = stackalloc byte[capacity];
        uint size = capacity;
        if (TdhGetEventInformation(record, 0, 0, info, ref size) != 0 || size is < header or > capacity) return [];
        uint properties = *(uint*)(info + 104);
        if (properties > 128 || header + properties * stride > size) return [];
        List<NativeCode>? codes = null;
        byte* value = stackalloc byte[78];
        for (int i = 0; i < properties; i++)
        {
            byte* field = info + header + i * stride;
            if ((*(uint*)field & 0x87) != 0 || *(ushort*)(field + 16) != 1) continue;
            uint offset = *(uint*)(field + 4);
            ushort type = *(ushort*)(field + 8);
            if (offset >= size || (offset & 1) != 0) continue;
            var name = new ReadOnlySpan<char>(info + offset, (int)(size - offset) / 2);
            int end = name.IndexOf('\0');
            if (end is <= 0 or > 48) continue;
            name = name[..end];
            bool isVm = type is 1 or 15 && (name.Equals("VmId", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("VmGuid", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("VirtualMachineId", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SystemId", StringComparison.OrdinalIgnoreCase));
            bool isCode = !isVm && CodeIndex(name) >= 0 && (type == 1 || IsScalarCodeType(type));
            if (!isVm && !isCode) continue;
            var descriptor = new Descriptor { Name = (ulong)(info + offset), Index = uint.MaxValue };
            uint length = 16;
            if (type == 1)
            {
                if (TdhGetPropertySize(record, 0, 0, 1, &descriptor, out length) != 0) continue;
                if (isVm && length is not (74 or 78)) continue;
                if (isCode && (length is < 4 or > 46 || (length & 1) != 0)) continue;
            }
            var data = new Span<byte>(value, (int)length);
            data.Clear();
            if (TdhGetProperty(record, 0, 0, 1, &descriptor, length, value) != 0) continue;
            if (isVm) vm ??= VmGuid(type, data);
            else if (Decode(name, type, data) is { } code) (codes ??= []).Add(code);
            data.Clear();
        }
        return codes?.ToArray() ?? [];
    }
}
