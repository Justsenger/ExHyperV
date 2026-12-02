using ExHyperV.Mcp.Localization;

namespace ExHyperV.Mcp.Hosting;

internal static class LocalFilePaths
{
    internal static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
            || path[2] is not ('\\' or '/') || path.IndexOf(':', 2) >= 0)
            throw new UnauthorizedAccessException(L.Format("Local_DriveRequired", path));
        return Path.GetFullPath(path);
    }

    internal static string ValidateIsoSource(string path, IReadOnlyList<string>? roots)
    {
        string full = Normalize(path);
        if (roots is { Count: > 0 } && !roots.Any(root =>
        {
            string relative = Path.GetRelativePath(root, full);
            return !Path.IsPathRooted(relative) && relative != ".."
                && !relative.StartsWith(@"..\", StringComparison.Ordinal);
        }))
            throw new UnauthorizedAccessException(L.Format("Iso_PathNotAllowed", path));

        // Inspect ancestors before the leaf so checking attributes never follows a rejected junction.
        CheckComponents(full);
        return full;
    }

    private static void CheckComponents(string path)
    {
        int start = Path.GetPathRoot(path)!.Length;
        while (start < path.Length)
        {
            int end = path.IndexOf(Path.DirectorySeparatorChar, start);
            string component = end < 0 ? path : path[..end];
            if (component.EndsWith('.') || component.EndsWith(' '))
                throw new UnauthorizedAccessException(L.Format("Iso_PathNotAllowed", component));
            try
            {
                if ((File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException(L.Format("Iso_PathNotAllowed", component));
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if (end < 0) break;
            start = end + 1;
        }
    }
}
