using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal static class VmStorageDefaults
{
    internal const string AppRoot = @"C:\Hyper-V";

    // Keep the host inventory unchanged. The ExHyperV picker writes both paths,
    // so equal roots also preserve an explicit choice of the Windows VM folder.
    internal static string Resolve(string? vmPath, string? diskPath)
    {
        static string Comparable(string? path) => (path ?? "").Trim().Replace('/', '\\').TrimEnd('\\');
        string root = Comparable(vmPath);
        if (root.Length == 0 || (root.Equals(VmCreateService.DefaultVmDirectory, StringComparison.OrdinalIgnoreCase)
            && !root.Equals(Comparable(diskPath), StringComparison.OrdinalIgnoreCase)))
            return AppRoot;
        return vmPath!.Trim();
    }
}
