namespace ExHyperV.Services;

internal static class VmConfigurationPaths
{
    internal static string Resolve(string file, string? root)
    {
        if (string.IsNullOrWhiteSpace(file) || Path.GetFileName(file) is "" or "." or "..")
            throw new InvalidDataException(SR.Identity_ProviderFilePathInvalid);

        if (Path.IsPathFullyQualified(file)) return Path.GetFullPath(file);
        // Never resolve provider paths against the caller's working directory.
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || Path.IsPathRooted(file))
            throw new InvalidDataException(SR.Common_ProviderPathUnresolvable);

        return Path.GetFullPath(file, root);
    }
}
