using ExHyperV.Tools;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

// A second NTFS name proves the source and installed alias are the same file.
internal static partial class GpuInstalledFileLinks
{
    private sealed class SearchHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SearchHandle() : base(true) { }
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SearchHandle FindFirstFileNameW(string path, uint flags, ref uint length, Span<char> name);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileNameW(SearchHandle handle, ref uint length, Span<char> name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(IntPtr handle);

    internal static IEnumerable<GpuFilePromotionRule> Discover(string repository, IEnumerable<string> packages, string windows)
    {
        string[] destinations = ["System32", "SysWOW64", "SyChpe32", "SysArm32", @"System32\lxss\lib"];
        var targets = destinations.ToDictionary(dir => Path.Combine(windows, dir), StringComparer.OrdinalIgnoreCase);
        string amdDir = Path.Combine(windows, @"System32\AMD");
        string amdDirPrefix = amdDir + Path.DirectorySeparatorChar;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var name = new char[32768];
        foreach (string package in packages)
        {
            string root = Path.Combine(repository, package);
            if (!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (string source in Directory.EnumerateFiles(root, "*", options))
            {
                foreach (string path in Names(source, name))
                {
                    string? parentDir = Path.GetDirectoryName(path);
                    if (parentDir == null) continue;
                    string? destination = null;
                    if (!targets.TryGetValue(parentDir, out destination))
                    {
                        if (parentDir.Equals(amdDir, StringComparison.OrdinalIgnoreCase) ||
                            parentDir.StartsWith(amdDirPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            destination = Path.GetRelativePath(windows, parentDir);
                        }
                    }
                    if (destination != null)
                        yield return new(Path.GetRelativePath(root, source), Path.GetFileName(path), destination,
                            GpuFilePromotionMode.WhenNewer, [package], RequirePreferredPackage: true);
                }
            }
        }
    }

    internal static IEnumerable<string> Names(string source, char[]? buffer = null)
    {
        var name = buffer ?? new char[32768];
        string volume = Path.GetPathRoot(source)!;
        uint length = (uint)name.Length;
        using var search = FindFirstFileNameW(source, 0, ref length, name);
        if (search.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 38 or 2 or 3) yield break;
            throw new Win32Exception(error, source);
        }
        while (true)
        {
            yield return Path.Combine(volume, new string(NativeText.UntilNull(name)).TrimStart('\\'));
            length = (uint)name.Length;
            if (FindNextFileNameW(search, ref length, name)) continue;
            int error = Marshal.GetLastWin32Error();
            if (error == 38) yield break;
            throw new Win32Exception(error, source);
        }
    }
}
