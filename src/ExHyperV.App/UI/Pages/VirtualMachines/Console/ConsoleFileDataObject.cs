using ExHyperV.App.Backend;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

[StructLayout(LayoutKind.Sequential)]
internal struct ShellFormat
{
    internal ushort Format;
    internal nint TargetDevice;
    internal uint Aspect;
    internal int Index;
    internal uint Medium;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ShellMedium
{
    internal uint Type;
    internal nint Value, ReleaseOwner;
}

[GeneratedComInterface, Guid("0000010e-0000-0000-c000-000000000046")]
internal unsafe partial interface IShellDataObject
{
    [PreserveSig] int GetData(ShellFormat* format, ShellMedium* medium);
    [PreserveSig] int GetDataHere(ShellFormat* format, ShellMedium* medium);
    [PreserveSig] int QueryGetData(ShellFormat* format);
    [PreserveSig] int GetCanonicalFormatEtc(ShellFormat* format, ShellFormat* canonical);
    [PreserveSig] int SetData(ShellFormat* format, ShellMedium* medium, int release);
    [PreserveSig] int EnumFormatEtc(uint direction, nint* result);
    [PreserveSig] int DAdvise(ShellFormat* format, uint flags, nint sink, uint* cookie);
    [PreserveSig] int DUnadvise(uint cookie);
    [PreserveSig] int EnumDAdvise(nint* result);
}

[GeneratedComInterface, Guid("00000103-0000-0000-c000-000000000046")]
internal unsafe partial interface IShellEnumFormats
{
    [PreserveSig] int Next(uint count, ShellFormat* formats, uint* fetched);
    [PreserveSig] int Skip(uint count);
    [PreserveSig] int Reset();
    [PreserveSig] int Clone(nint* result);
}

[GeneratedComClass]
internal sealed unsafe partial class ConsoleFileDataObject(ConsoleRemoteFiles files) : IShellDataObject
{
    internal const int PointerError = unchecked((int)0x80004003), Unsupported = unchecked((int)0x80004001);
    private const int BadFormat = unchecked((int)0x80040064), BadIndex = unchecked((int)0x80040068);
    private const int NoAdvise = unchecked((int)0x80040003);
    private static readonly ushort Descriptor = (ushort)RegisterClipboardFormatW("FileGroupDescriptorW");
    private static readonly ushort Contents = (ushort)RegisterClipboardFormatW("FileContents");
    private readonly byte[] descriptorBytes = AppBackend.Current.Console.EncodeFileDescriptors(files.Entries);
    private static readonly ShellFormat[] Formats = [
        new() { Format = Descriptor, Aspect = 1, Index = -1, Medium = 1 },
        new() { Format = Contents, Aspect = 1, Index = -1, Medium = 4 }];

    public int QueryGetData(ShellFormat* f)
    {
        if (f == null) return PointerError;
        if (!files.IsCurrent || f->TargetDevice != 0 || f->Aspect != 1) return BadFormat;
        if (f->Format == Descriptor && (f->Medium & 1) != 0) return f->Index == -1 ? 0 : BadIndex;
        if (f->Format != Contents || (f->Medium & 4) == 0) return BadFormat;
        return f->Index == -1 || (uint)f->Index < files.Entries.Count && !files.Entries[f->Index].Directory ? 0 : BadIndex;
    }

    public int GetData(ShellFormat* f, ShellMedium* medium)
    {
        if (medium == null) return PointerError;
        *medium = default;
        int hr = QueryGetData(f);
        if (hr != 0) return hr;
        if (f->Format == Contents)
        {
            if (f->Index < 0) return BadIndex;
            medium->Value = (nint)ComInterfaceMarshaller<IShellStream>.ConvertToUnmanaged(new ConsoleFileStream(files, f->Index));
            medium->Type = 4;
            return 0;
        }
        nint block = GlobalAlloc(0x42, (nuint)descriptorBytes.Length);
        nint data = GlobalLock(block);
        if (data == 0) { if (block != 0) GlobalFree(block); return unchecked((int)0x8007000e); }
        try { descriptorBytes.CopyTo(new Span<byte>((void*)data, descriptorBytes.Length)); }
        finally { GlobalUnlock(block); }
        medium->Type = 1;
        medium->Value = block;
        return 0;
    }

    public int EnumFormatEtc(uint direction, nint* result)
    {
        if (result == null) return PointerError;
        *result = direction == 1 ? (nint)ComInterfaceMarshaller<IShellEnumFormats>.ConvertToUnmanaged(new FormatEnumerator(0)) : 0;
        return direction == 1 ? 0 : Unsupported;
    }

    [GeneratedComClass]
    private sealed partial class FormatEnumerator(int position) : IShellEnumFormats
    {
        public int Next(uint count, ShellFormat* formats, uint* fetched)
        {
            if (formats == null || fetched == null && count != 1) return PointerError;
            uint got = 0;
            while (got < count && position < Formats.Length) formats[got++] = Formats[position++];
            if (fetched != null) *fetched = got;
            return count == got ? 0 : 1;
        }
        public int Skip(uint count)
        {
            int take = (int)Math.Min(count, Formats.Length - position);
            position += take;
            return count == take ? 0 : 1;
        }
        public int Reset() { position = 0; return 0; }
        public int Clone(nint* result)
        {
            if (result == null) return PointerError;
            *result = (nint)ComInterfaceMarshaller<IShellEnumFormats>.ConvertToUnmanaged(new FormatEnumerator(position));
            return 0;
        }
    }

    public int GetDataHere(ShellFormat* f, ShellMedium* medium) => Unsupported;
    public int GetCanonicalFormatEtc(ShellFormat* f, ShellFormat* canonical)
    {
        if (canonical == null) return PointerError;
        *canonical = default;
        return Unsupported;
    }
    public int SetData(ShellFormat* f, ShellMedium* medium, int release) => Unsupported;
    public int DAdvise(ShellFormat* f, uint flags, nint sink, uint* cookie) => NoAdvise;
    public int DUnadvise(uint cookie) => NoAdvise;
    public int EnumDAdvise(nint* result) => NoAdvise;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormatW(string name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint handle);
}
