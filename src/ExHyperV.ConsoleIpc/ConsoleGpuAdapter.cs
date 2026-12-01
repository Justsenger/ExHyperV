using System.Runtime.InteropServices;

namespace ExHyperV.ConsoleIpc;

internal static unsafe class ConsoleGpuAdapter
{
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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(Guid* iid, nint* factory);
}
