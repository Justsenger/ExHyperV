using System.IO;

namespace ExHyperV.Vmcx;

internal sealed partial class VmcxStore
{
    internal static VmcxStore CreateNewForTesting(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        var st = new VmcxStore(fullPath);
        bool ok = false;
        try
        {
            EnsureInit();
            IntPtr hp = MakeHStr(st._path);
            try { Hr(D<DCreate>(s_create)(s_statics, hp, 1u, out st._store), "CreateInstance(" + path + ", create)"); }
            finally { WindowsDeleteString(hp); }
            Guid k = IID_KVS;
            Hr(D<DQI>(Slot(st._store, 0))(st._store, ref k, out st._ikv), "QI IKeyValueStore");
            ok = true;
            return st;
        }
        finally
        {
            if (!ok) st.Dispose();
        }
    }
}
