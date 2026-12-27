using System.Runtime.InteropServices;

namespace ExHyperV.ConsoleIpc;

internal static unsafe partial class ConsoleGpuAdapter
{
    private const uint MonitorDefaultToNearest = 2;
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);

    // The caller owns the returned IDXGIAdapter1 reference.
    internal static nint Open(long luid)
    {
        Guid factoryId = new("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
        Guid adapterId = new("29038f61-3839-4626-91fd-086879011a05");
        nint factory = 0, adapter = 0;
        if (CreateDXGIFactory1(&factoryId, &factory) < 0) return 0;
        try
        {
            var find = (delegate* unmanaged[Stdcall]<nint, long, Guid*, nint*, int>)(*(nint**)factory)[26];
            return find(factory, luid, &adapterId, &adapter) >= 0 ? adapter : 0;
        }
        finally { ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)factory)[2])(factory); }
    }

    // Resolves the hardware DXGI adapter LUID driving the monitor that hosts the given HWND.
    // Returns 0 if no hardware output matches (e.g. headless/RDP/software), allowing default selection.
    internal static long TryGetAdapterLuidForWindow(nint hwnd)
    {
        if (hwnd == 0) return 0;
        nint hMonitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (hMonitor == 0) return 0;

        Guid factory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");
        nint factory = 0;
        if (CreateDXGIFactory1(&factory1Id, &factory) < 0 || factory == 0) return 0;
        try
        {
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)factory)[12];
            for (uint i = 0; ; i++)
            {
                nint adapter = 0;
                int hr = enumAdapters1(factory, i, &adapter);
                if (hr == DxgiErrorNotFound || hr < 0 || adapter == 0) break;
                try
                {
                    DxgiAdapterDesc1 desc1;
                    if (((delegate* unmanaged[Stdcall]<nint, DxgiAdapterDesc1*, int>)(*(nint**)adapter)[10])(adapter, &desc1) < 0)
                        continue;
                    // Skip remote (1) and software/WARP (2) adapters.
                    if ((desc1.Flags & 3u) != 0)
                        continue;

                    var enumOutputs = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)adapter)[7];
                    for (uint j = 0; ; j++)
                    {
                        nint output = 0;
                        int ohr = enumOutputs(adapter, j, &output);
                        if (ohr == DxgiErrorNotFound || ohr < 0 || output == 0) break;
                        try
                        {
                            DxgiOutputDesc outDesc;
                            if (((delegate* unmanaged[Stdcall]<nint, DxgiOutputDesc*, int>)(*(nint**)output)[7])(output, &outDesc) >= 0
                                && outDesc.Monitor == hMonitor)
                            {
                                return ((long)desc1.LuidHigh << 32) | desc1.LuidLow;
                            }
                        }
                        finally { ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)output)[2])(output); }
                    }
                }
                finally { ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)adapter)[2])(adapter); }
            }
            return 0;
        }
        finally { ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)factory)[2])(factory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiAdapterDesc1
    {
        public fixed ushort Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiOutputDesc
    {
        public fixed ushort DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* iid, nint* factory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);
}
