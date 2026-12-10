using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

// Keep the selected files open for this clipboard generation. Later reads never resolve a guest-supplied path.
internal sealed partial class ConsoleLocalFiles : IDisposable
{
    private const uint IoReparseTagCloud = 0x9000001Au, IoReparseTagCloudMask = 0x0000F000u;
    private readonly List<ConsoleFileDescriptor> entries = [];
    private readonly List<SafeFileHandle?> handles = [];
    private readonly Func<uint, uint, long, uint, byte[]>? virtualRead;
    private IDisposable? virtualOwner;
    private int disposed;
    internal byte[] Descriptor { get; private set; } = [];

    private ConsoleLocalFiles() { }

    private ConsoleLocalFiles(
        IReadOnlyList<ConsoleFileDescriptor> virtualEntries,
        Func<uint, uint, long, uint, byte[]> read,
        IDisposable? owner)
    {
        Descriptor = ConsoleFileDescriptor.Encode(virtualEntries);
        entries.AddRange(virtualEntries);
        virtualRead = read;
        virtualOwner = owner;
    }

    internal static ConsoleLocalFiles FromVirtual(
        IReadOnlyList<ConsoleFileDescriptor> entries,
        Func<uint, uint, long, uint, byte[]> read,
        IDisposable? owner)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(read);
        try { return new ConsoleLocalFiles(entries, read, owner); }
        catch { owner?.Dispose(); throw; }
    }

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
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (!TryReadReparseTag(handle, out uint reparseTag) || !IsCloudReparseTag(reparseTag))
                    throw new InvalidDataException("Linked clipboard files are unsupported.");
            }
            VerifyFinalPath(handle, path);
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
        if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(ConsoleLocalFiles));
        if (index >= entries.Count || offset < 0)
            throw new InvalidDataException("Invalid clipboard file index or offset.");
        if (virtualRead != null)
        {
            var entry = entries[(int)index];
            if (entry.Directory)
                throw new InvalidDataException("Invalid clipboard file index or offset.");
            if (flags == 1)
            {
                if (offset != 0 || length != 8) throw new InvalidDataException("Invalid clipboard file size request.");
                if (entry.Size is long knownSize)
                {
                    byte[] sizeBytes = new byte[8];
                    BinaryPrimitives.WriteInt64LittleEndian(sizeBytes, knownSize);
                    return sizeBytes;
                }
                byte[] queried = virtualRead(index, 1, 0, 8);
                if (queried.Length != 8) throw new InvalidDataException("Invalid virtual clipboard size reply.");
                return queried;
            }
            if (flags != 2 || length > ConsoleFileDescriptor.MaxChunk || (entry.Size is long max && offset > max))
                throw new InvalidDataException("Invalid clipboard file range.");
            byte[] chunk = virtualRead(index, 2, offset, length);
            if (chunk.Length > length) throw new InvalidDataException("Invalid virtual clipboard range reply.");
            return chunk;
        }
        if (handles[(int)index] is not { } handle)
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
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        foreach (var handle in handles) handle?.Dispose();
        Interlocked.Exchange(ref virtualOwner, null)?.Dispose();
    }

    internal static bool IsCloudReparseTag(uint tag) => (tag & ~IoReparseTagCloudMask) == IoReparseTagCloud;

    internal static bool IsMatchingFinalPath(string path, ReadOnlySpan<char> finalPath, int lastError)
    {
        string expected = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        if (finalPath.Length == expected.Length && finalPath.Equals(expected, StringComparison.OrdinalIgnoreCase))
            return true;
        // RDP drive redirection (\\tsclient\...) runs over rdpdr, where GetFinalPathNameByHandleW
        // either returns an internal redirector prefix (\\?\UNC\;C:0000...\tsclient\...) or fails
        // with ERROR_INVALID_FUNCTION / ERROR_NOT_SUPPORTED / ERROR_BAD_NETPATH.
        if (path.StartsWith(@"\\tsclient\", StringComparison.OrdinalIgnoreCase))
        {
            if (finalPath.IsEmpty) return lastError is 1 or 3 or 50 or 53 or 87;
            if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) &&
                finalPath.EndsWith(path.AsSpan(1), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static unsafe void VerifyFinalPath(SafeFileHandle handle, string path)
    {
        string expected = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        int bufferLength = Math.Max(expected.Length + 1, path.StartsWith(@"\\tsclient\", StringComparison.OrdinalIgnoreCase) ? expected.Length + 64 : expected.Length + 1);
        var final = new char[bufferLength];
        uint length;
        int lastError = 0;
        fixed (char* p = final)
        {
            length = GetFinalPathNameByHandleW(handle, p, (uint)final.Length, 0);
            if (length == 0) lastError = Marshal.GetLastPInvokeError();
        }
        ReadOnlySpan<char> resolved = length > 0 && length < final.Length ? final.AsSpan(0, (int)length) : default;
        if (!IsMatchingFinalPath(path, resolved, lastError))
            throw new InvalidDataException("The selected file path changed.");
    }

    private static unsafe bool TryReadReparseTag(SafeFileHandle handle, out uint tag)
    {
        FileAttributeTagInfo info = default;
        if (GetFileInformationByHandleEx(handle, 9, &info, sizeof(FileAttributeTagInfo)) == 0)
        {
            tag = 0;
            return false;
        }
        tag = info.ReparseTag;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo { internal uint FileAttributes, ReparseTag; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(SafeFileHandle handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, char* path, uint length, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, void* buffer, int bufferSize);
}
