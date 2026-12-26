using ExHyperV.Tools;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

// Rename/delete the handle whose identity was verified, without reopening its pathname.
internal static partial class OwnedFileOperations
{
    internal static SafeFileHandle PinImage(string path, string expected)
    {
        VmPurgeFileSafety.EnsureNoReparse(path);
        var handle = CreateFileW(path, 0x80 /* READ_ATTRIBUTES */, 3 /* share read/write only */, 0, 3, 0x00200000, 0);
        try
        {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
            RequireSingleLink(handle);
            if (HostDiskResource.Image(handle) != expected) throw new IOException("Disk file identity changed: " + path);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static void MoveOrDelete(string source, string identity, string? destination, bool replaceExisting = false,
        bool allowOpenReaders = false)
    {
        VmPurgeFileSafety.EnsureNoReparse(source);
        using var file = CreateFileW(source, 0x10080 /* DELETE | FILE_READ_ATTRIBUTES */, 0,
            0, 3, 0x00200000 /* OPEN_REPARSE_POINT */, 0);
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), source);
        RequireSingleLink(file);
        if (HostDiskResource.Image(file) != identity) throw new IOException("File identity changed: " + source);
        if (destination == null)
        {
            if (!SetFileInformationByHandle(file, 4 /* FileDispositionInfo */, [1], 1))
                throw new Win32Exception(Marshal.GetLastWin32Error(), source);
            return;
        }
        Rename(file, source, destination, replaceExisting, allowOpenReaders);
    }

    internal static void MoveDirectory(string source, string identity, string destination)
    {
        using var directory = HostDiskResource.PinDirectory(source);
        if (HostDiskResource.Image(directory) != identity)
            throw new IOException("Directory identity changed: " + source);
        VmPurgeFileSafety.EnsureNoReparseAncestors(destination);
        Rename(directory, source, destination, replaceExisting: false, allowOpenReaders: false);
    }

    private static void Rename(SafeFileHandle file, string source, string destination, bool replaceExisting, bool allowOpenReaders)
    {
        VmPurgeFileSafety.EnsureNoReparse(Path.GetDirectoryName(destination)!);
        int informationClass = allowOpenReaders ? 22 : 3; // FileRenameInfoEx or FileRenameInfo
        byte[] name = Encoding.Unicode.GetBytes(Path.GetFullPath(destination));
        int lengthOffset = IntPtr.Size * 2;
        byte[] info = new byte[lengthOffset + 4 + name.Length + 2];
        info[0] = (byte)((replaceExisting ? 1 : 0) | (allowOpenReaders ? 2 : 0));
        BitConverter.GetBytes(name.Length).CopyTo(info, lengthOffset);
        name.CopyTo(info, lengthOffset + 4);
        if (!SetFileInformationByHandle(file, informationClass, info, (uint)info.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error(), source);
    }

    internal static void DeleteEmptyDirectory(SafeFileHandle directory)
    {
        if (!SetFileInformationByHandle(directory, 4, [1], 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static void RequireSingleLink(SafeFileHandle file)
    {
        if (!GetFileInformationByHandleEx(file, 1 /* FileStandardInfo */, out var info, 24))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (info.Links != 1 || info.DeletePending != 0 || info.Directory != 0)
            throw new IOException("A unique, regular file is required.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        internal long AllocationSize, EndOfFile;
        internal uint Links;
        internal byte DeletePending, Directory;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out StandardInfo info, uint length);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] data, uint length);
}
