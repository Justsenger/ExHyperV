using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed class ConsoleMappedView : SafeHandleZeroOrMinusOneIsInvalid
{
    public ConsoleMappedView() : base(true) { }

    protected override bool ReleaseHandle() => UnmapViewOfFile(handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool UnmapViewOfFile(nint address);
}

internal static unsafe class ConsoleIpcMemory
{
    private const uint MemCommit = 0x1000;
    private const uint MemMapped = 0x40000;
    private const uint PageReadOnly = 0x02;
    private const uint PageReadWrite = 0x04;
    private const int ErrorFileInvalid = 1006;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        internal nint BaseAddress, AllocationBase;
        internal uint AllocationProtect;
        internal ushort PartitionId;
        internal nuint RegionSize;
        internal uint State, Protect, Type;
    }

    internal static ConsoleMappedView MapVerifiedSection(
        SafeFileHandle section,
        uint access,
        nuint requiredBytes,
        bool writable)
    {
        if (section is null || section.IsInvalid || requiredBytes == 0)
            throw new IpcFailure(IpcFailure.Incompatible);

        var view = MapViewOfFile(section, access, 0, 0, requiredBytes);
        if (view.IsInvalid || !VerifyMappedRange(view, requiredBytes, writable))
        {
            view.Dispose();
            throw new IpcFailure(IpcFailure.Incompatible);
        }
        return view;
    }

    private static bool VerifyMappedRange(ConsoleMappedView view, nuint requiredBytes, bool writable)
    {
        bool retained = false;
        try
        {
            view.DangerousAddRef(ref retained);
            nint baseAddress = view.DangerousGetHandle();
            nuint start = (nuint)baseAddress;
            if (start == 0 || nuint.MaxValue - start < requiredBytes)
                return false;

            // Require an anonymous pagefile-backed section (not a sparse/network regular file).
            char* name = stackalloc char[4];
            if (K32GetMappedFileNameW((nint)(-1), baseAddress, name, 4) != 0 ||
                Marshal.GetLastWin32Error() != ErrorFileInvalid)
            {
                return false;
            }

            nuint end = start + requiredBytes;
            nuint cursor = start;
            while (cursor < end)
            {
                if (VirtualQuery((nint)cursor, out var info, (nuint)sizeof(MemoryBasicInformation)) == 0)
                    return false;
                if (info.AllocationBase != baseAddress || info.State != MemCommit || info.Type != MemMapped)
                    return false;

                bool protectOk = writable
                    ? info.Protect == PageReadWrite
                    : info.Protect is PageReadOnly or PageReadWrite;
                if (!protectOk)
                    return false;

                nuint regionBase = (nuint)info.BaseAddress;
                if (regionBase > cursor || info.RegionSize == 0 || nuint.MaxValue - regionBase < info.RegionSize)
                    return false;
                nuint regionEnd = regionBase + info.RegionSize;
                if (regionEnd <= cursor)
                    return false;
                cursor = regionEnd;
            }

            return true;
        }
        finally
        {
            if (retained) view.DangerousRelease();
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ConsoleMappedView MapViewOfFile(SafeFileHandle section, uint access, uint high, uint low, nuint bytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nuint VirtualQuery(nint address, out MemoryBasicInformation buffer, nuint length);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint K32GetMappedFileNameW(nint process, nint address, char* filename, uint size);
}
