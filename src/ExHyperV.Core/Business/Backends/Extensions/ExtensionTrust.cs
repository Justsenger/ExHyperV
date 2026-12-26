using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Extensions;

internal static unsafe partial class ExtensionTrust
{
    internal readonly record struct SignatureIdentity(uint Pid, long ProcessCreated, string ImagePath, string FinalPath,
        uint VolumeSerialNumber, uint FileIndexHigh, uint FileIndexLow, long FileLastWriteTime, long FileSize,
        string SidValue, string Thumbprint, bool ProtectedPath, ulong JournalId, long FileUsn)
    {
        internal bool Matches(SignatureIdentity other) =>
            JournalId == other.JournalId && FileUsn == other.FileUsn && Pid == other.Pid && ProcessCreated == other.ProcessCreated &&
            VolumeSerialNumber == other.VolumeSerialNumber && FileIndexHigh == other.FileIndexHigh &&
            FileIndexLow == other.FileIndexLow && FileLastWriteTime == other.FileLastWriteTime && FileSize == other.FileSize &&
            ProtectedPath == other.ProtectedPath && SidValue == other.SidValue &&
            StringComparer.OrdinalIgnoreCase.Equals(ImagePath, other.ImagePath) &&
            StringComparer.OrdinalIgnoreCase.Equals(FinalPath, other.FinalPath) &&
            StringComparer.OrdinalIgnoreCase.Equals(Thumbprint, other.Thumbprint);
    }

    internal sealed class SignatureCache
    {
        private readonly Lock gate = new();
        private readonly Queue<SignatureIdentity> verified = new(16);

        internal bool Contains(SignatureIdentity identity)
        {
            lock (gate) return verified.Any(identity.Matches);
        }

        internal void AddVerified(SignatureIdentity identity)
        {
            lock (gate)
            {
                if (verified.Any(identity.Matches)) return;
                if (verified.Count == 16) verified.Dequeue();
                verified.Enqueue(identity);
            }
        }
    }

    private static readonly SignatureCache signatures = new();

    internal static void Verify(SafePipeHandle pipe, ExtensionEndpoint endpoint, long openedAfter)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe, out uint pid)) throw Denied();
            using var process = OpenProcess(0x1000, false, pid);
            if (process.IsInvalid || !GetProcessTimes(process, out long created, out long exited, out _, out _)
                || exited != 0 || created > openedAfter || !OpenProcessToken(process, 8, out var token)) throw Denied();
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            {
                // WindowsIdentity queries TokenUser and the enabled, non deny-only TokenGroups.
                if (identity.User != endpoint.Sid && identity.Groups?.Contains(endpoint.Sid) != true) throw Denied();
            }

            char* buffer = stackalloc char[32768];
            uint length = 32768;
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref length)) throw Denied();
            string image = new(buffer, 0, (int)length);
            using var file = File.OpenHandle(image, FileMode.Open, FileAccess.Read, FileShare.Read);
            string finalPath = VerifyPath(file, image, endpoint.ProtectedPath);
            if (!GetFileInformationByHandle(file, out var info)) throw Denied();
            bool cacheable = TryReadFileRevision(file, out ulong journalId, out long fileUsn);
            var signature = new SignatureIdentity(pid, created, image, finalPath, info.VolumeSerialNumber,
                info.FileIndexHigh, info.FileIndexLow, Combine(info.LastWriteHigh, info.LastWriteLow),
                Combine(info.SizeHigh, info.SizeLow), endpoint.Sid.Value, endpoint.Thumbprint, endpoint.ProtectedPath, journalId, fileUsn);
            bool cached = cacheable && signatures.Contains(signature);
            if (!cached && !VerifySignature(file, image, endpoint.Thumbprint)) throw Denied();
            if (!GetNamedPipeServerProcessId(pipe, out uint again) || again != pid
                || !GetProcessTimes(process, out long same, out exited, out _, out _) || same != created || exited != 0)
                throw Denied();
            if (cacheable && !cached) signatures.AddVerified(signature);
        }
        catch (Exception) { throw Denied(); }
    }

    internal static void VerifyImage(string image, ExtensionEndpoint endpoint)
    {
        using var file = File.OpenHandle(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = VerifyPath(file, image, endpoint.ProtectedPath);
        if (!VerifySignature(file, image, endpoint.Thumbprint)) throw Denied();
    }

    internal static void VerifyDirectoryImage(ExtensionDirectoryFile entry)
    {
        using var image = File.OpenHandle(entry.Image, FileMode.Open, FileAccess.Read, FileShare.Read);
        string final = VerifyPath(image, entry.Image, true);
        if (!GetFileInformationByHandle(image, out var info)) throw Denied();
        bool cacheable = TryReadFileRevision(image, out ulong journal, out long usn);
        var identity = new SignatureIdentity(0, 0, entry.Image, final, info.VolumeSerialNumber,
            info.FileIndexHigh, info.FileIndexLow, Combine(info.LastWriteHigh, info.LastWriteLow),
            Combine(info.SizeHigh, info.SizeLow), "", entry.Thumbprint, true, journal, usn);
        if (!cacheable || !signatures.Contains(identity))
        {
            if (!VerifySignature(image, entry.Image, entry.Thumbprint)) throw Denied();
            if (cacheable) signatures.AddVerified(identity);
        }
    }

    // Read a bounded, public directory snapshot. No process is launched by discovery.
    internal static byte[] ReadDirectory(ExtensionDirectoryFile entry)
    {
        VerifyDirectoryImage(entry);
        string path = entry.Image + ".directory";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        _ = VerifyPath(stream.SafeFileHandle, path, true);
        if (stream.Length is <= 0 or > 196608) throw new InvalidDataException();
        byte[] data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private static string VerifyPath(SafeFileHandle file, string image, bool protectedPath)
    {
        char* buffer = stackalloc char[32768];
        uint length = GetFinalPathNameByHandleW(file, buffer, 32768, 0);
        if (length is 0 or >= 32768) throw Denied();
        string resolved = new(buffer, 0, (int)length);
        if (!resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            !image.Equals(resolved[4..], StringComparison.OrdinalIgnoreCase) ||
            protectedPath && !IsProtected(image)) throw Denied();
        return resolved;
    }

    // File IDs survive in-place edits and last-write time can be restored. Require a file
    // revision from the current volume journal before reusing a signature across opens.
    internal static bool TryReadFileRevision(SafeFileHandle file, out ulong journalId, out long fileUsn)
    {
        journalId = 0;
        fileUsn = 0;
        const uint readFileUsnData = 0x900eb, queryUsnJournal = 0x900f4;
        uint versionRange = 0x00020002; // READ_FILE_USN_DATA requesting USN_RECORD_V2.
        byte* record = stackalloc byte[1024];
        if (!DeviceIoControl(file, readFileUsnData, &versionRange, sizeof(uint), record, 1024, out uint bytes, 0) ||
            bytes < 60 || *(ushort*)(record + 4) != 2) return false;
        fileUsn = *(long*)(record + 24);
        if (fileUsn <= 0) return false;

        long* journal = stackalloc long[16];
        if (!DeviceIoControl(file, queryUsnJournal, null, 0, journal, 128, out bytes, 0) ||
            bytes < 56) return false;
        journalId = (ulong)journal[0];
        // USN_JOURNAL_DATA_V0: NextUsn and LowestValidUsn bound the current journal generation.
        return journalId != 0 && fileUsn >= journal[3] && fileUsn < journal[2];
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle file, uint code, void* input, uint inputSize,
        void* output, uint outputSize, out uint returned, nint overlapped);

    private static long Combine(uint high, uint low) => ((long)high << 32) | low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, LastWriteLow, LastWriteHigh;
        internal uint VolumeSerialNumber, SizeHigh, SizeLow, Links, FileIndexHigh, FileIndexLow;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    private static readonly Lazy<string[]> Roots = new(() =>
    {
        // The native Program Files known folder also covers ProgramW6432 under emulation.
        Guid nativePrograms = new("6D809377-6AF0-444B-8957-A3773F02200E");
        int result = SHGetKnownFolderPath(in nativePrograms, 0, 0, out nint path);
        try
        {
            return [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.SystemDirectory,
                result >= 0 ? Marshal.PtrToStringUni(path) ?? "" : ""];
        }
        finally { Marshal.FreeCoTaskMem(path); }
    });

    internal static bool IsProtected(string image)
    {
        string full = Path.GetFullPath(image);
        return Roots.Value.Any(root => root.Length > 0 && full.StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly Lazy<string> GuestToolsProtectedRoot = new(() =>
        Path.TrimEndingDirectorySeparator(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ExHyperV", "Extensions")) + "\\");

    internal static bool IsProtectedGuestIsoPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length is <= 4 or > 1024) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        if (path.AsSpan(2).Contains(':') || path.Any(char.IsControl) || path.Contains('/')) return false;
        if (!path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) return false;
        string full = Path.GetFullPath(path);
        if (!full.Equals(path, StringComparison.OrdinalIgnoreCase)) return false;
        return full.StartsWith(GuestToolsProtectedRoot.Value, StringComparison.OrdinalIgnoreCase) || IsProtected(full);
    }

    internal static bool VerifyProtectedFileFinalPath(SafeFileHandle handle, string expectedPath)
    {
        char* buffer = stackalloc char[32768];
        uint length = GetFinalPathNameByHandleW(handle, buffer, 32768, 0);
        if (length is 0 or >= 32768) return false;
        string resolved = new(buffer, 0, (int)length);
        return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) &&
               expectedPath.Equals(resolved[4..], StringComparison.OrdinalIgnoreCase);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll")] private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);

    private static UnauthorizedAccessException Denied() => new("EXT-TRUST-02");

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile { internal uint Size; internal char* Path; internal nint Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal nint Policy, Sip;
        internal uint UI, Revocation, Choice;
        internal TrustFile* File;
        internal uint Action;
        internal nint State, Url;
        internal uint Flags, Context;
        internal nint Settings;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCert { internal uint Size; internal nint Certificate; }

    private static bool VerifySignature(SafeFileHandle file, string image, string thumbprint)
    {
        Guid action = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* path = image)
        {
            var info = new TrustFile { Size = (uint)sizeof(TrustFile), Path = path, Handle = file.DangerousGetHandle() };
            var trust = new TrustData { Size = (uint)sizeof(TrustData), UI = 2, Revocation = 1, Choice = 1, File = &info,
                Action = 1, Flags = 0x1080 };
            try
            {
                if (WinVerifyTrust(-1, &action, &trust) != 0) return false;
                nint data = WTHelperProvDataFromStateData(trust.State);
                nint signer = data == 0 ? 0 : WTHelperGetProvSignerFromChain(data, 0, false, 0);
                var leaf = signer == 0 ? null : WTHelperGetProvCertFromChain(signer, 0);
                byte* hash = stackalloc byte[32];
                uint size = 32;
                return leaf != null && leaf->Size >= sizeof(ProviderCert) && leaf->Certificate != 0 &&
                    CertGetCertificateContextProperty(leaf->Certificate, 107, hash, &size) && size == 32 &&
                    Convert.ToHexString(new ReadOnlySpan<byte>(hash, 32)).Equals(thumbprint, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                trust.Action = 2;
                WinVerifyTrust(-1, &action, &trust);
                GC.KeepAlive(file);
            }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* buffer, ref uint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial uint GetFinalPathNameByHandleW(SafeFileHandle file, char* buffer, uint length, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial int WinVerifyTrust(nint window, Guid* action, TrustData* data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial nint WTHelperProvDataFromStateData(nint state);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial nint WTHelperGetProvSignerFromChain(nint data, uint index, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterIndex);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial ProviderCert* WTHelperGetProvCertFromChain(nint signer, uint index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CertGetCertificateContextProperty(nint context, uint id, byte* bytes, uint* size);
}
