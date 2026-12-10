namespace ExHyperV.Tools;

internal static class ReparsePointSafety
{
    internal static IOException ReparseRejected(string path)
    {
        var error = new IOException(SR.Vm_ConfigCleanupReparsePointSkipped(path));
        error.Data["ExHyperV.ReparseRejected"] = true;
        return error;
    }

    internal static bool IsReparseRejection(Exception error) =>
        error is IOException && error.Data["ExHyperV.ReparseRejected"] is true;

    internal static void EnsureNoReparse(string path)
    {
        string full = Path.GetFullPath(path);
        for (string? part = full; part != null; part = Path.GetDirectoryName(part))
        {
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw ReparseRejected(part);
        }
    }

    internal static void EnsureNoReparseAncestors(string path)
    {
        string full = Path.GetFullPath(path);
        for (string? part = full; part != null; part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw ReparseRejected(part);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
