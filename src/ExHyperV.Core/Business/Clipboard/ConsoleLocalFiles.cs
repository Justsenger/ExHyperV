using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

// Keep the selected files open for this clipboard generation. Later reads never resolve a guest-supplied path.
internal sealed partial class ConsoleLocalFiles : IDisposable
{
    private readonly List<ConsoleFileDescriptor> entries = [];
    private readonly List<SafeFileHandle?> handles = [];
    internal byte[] Descriptor { get; private set; } = [];

    internal static ConsoleLocalFiles Capture(IReadOnlyList<string> paths, CancellationToken token)
    {
        var files = new ConsoleLocalFiles();
        try
        {
            foreach (string path in paths)
            {
                string root = Path.GetPathRoot(path) ?? "";
                if (!Path.IsPathFullyQualified(path) || root.Length == 0 ||
                    path.StartsWith(@"\\?", StringComparison.Ordinal) || path.StartsWith(@"\\.", StringComparison.Ordinal) ||
                    path.Contains('/') || path.Length == root.Length)
                    throw new InvalidDataException("Expected a fully qualified shell file path.");
                string full = Path.TrimEndingDirectorySeparator(path);
                string relative = full[root.Length..];
                if (!root.EndsWith('\\') && relative.StartsWith('\\')) relative = relative[1..];
                foreach (string part in relative.Split('\\')) ConsoleFileDescriptor.ValidateName(part);
                files.Add(full, Path.GetFileName(full), token);
            }
            files.Descriptor = ConsoleFileDescriptor.Encode(files.entries);
            return files;
        }
        catch { files.Dispose(); throw; }
    }

    private unsafe void Add(string path, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ConsoleFileDescriptor.ValidateName(name);
        if (entries.Count >= ConsoleFileDescriptor.MaxFiles) throw new InvalidDataException("Too many clipboard files.");
        // OPEN_REPARSE_POINT prevents following the last component. Check the final handle path
        // too, since an ancestor might otherwise redirect enumeration to another tree.
        // Share READ|DELETE (5) so Explorer delete, recycle, rename, and move on the host are never
        // blocked by a pinned clipboard handle while still preventing concurrent writers from
        // mutating the captured file length mid-transfer.
        var handle = CreateFileW(path, 0x80000000, 5, 0, 3, 0x02200000, 0);
        try
        {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (GetFileType(handle) != 1) throw new InvalidDataException("Expected a disk file.");
            var attributes = File.GetAttributes(handle);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Linked clipboard files are unsupported.");
            string expected = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
            var final = new char[expected.Length + 1];
            fixed (char* p = final)
            {
                uint length = GetFinalPathNameByHandleW(handle, p, (uint)final.Length, 0);
                if (length != expected.Length || !final.AsSpan(0, (int)length).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The selected file path changed.");
            }
            bool directory = (attributes & FileAttributes.Directory) != 0;
            entries.Add(new(name, directory, directory ? null : RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle).ToFileTimeUtc()));
            handles.Add(directory ? null : handle);
            if (!directory) { handle = null; return; }
            foreach (string child in Directory.EnumerateFileSystemEntries(path))
                Add(child, name + "\\" + Path.GetFileName(child), token);
        }
        finally { handle?.Dispose(); }
    }

    internal byte[] Read(uint index, uint flags, long offset, uint length)
    {
        if (index >= entries.Count || handles[(int)index] is not { } handle || offset < 0)
            throw new InvalidDataException("Invalid clipboard file index or offset.");
        long size = entries[(int)index].Size!.Value;
        if (flags == 1 && offset == 0 && length == 8)
        {
            byte[] result = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(result, size);
            return result;
        }
        if (flags != 2 || offset > size || length > ConsoleFileDescriptor.MaxChunk)
            throw new InvalidDataException("Invalid clipboard file range.");
        byte[] bytes = new byte[(int)Math.Min(length, size - offset)];
        int read = 0;
        while (read < bytes.Length)
        {
            int n = RandomAccess.Read(handle, bytes.AsSpan(read), offset + read);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return bytes;
    }

    public void Dispose()
    {
        foreach (var handle in handles) handle?.Dispose();
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(SafeFileHandle handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, char* path, uint length, uint flags);
}
