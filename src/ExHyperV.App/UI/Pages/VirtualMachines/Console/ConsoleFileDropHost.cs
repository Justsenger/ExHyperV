using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using System.ComponentModel;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal enum CaptureTokenPolicy { Direct, ImpersonateShell, Deny }

internal sealed unsafe partial class ConsoleFileDropHost : IDisposable
{
    private const int TokenElevationType = 18, TokenElevation = 20, TokenElevationTypeDefault = 1;
    private const uint DropFiles = 0x0233, CopyData = 0x004a, CopyGlobalData = 0x0049;
    private readonly Action<string[]> dropped;
    private readonly List<uint> filters = [];
    private GCHandle self;
    private nint hwnd;

    internal ConsoleFileDropHost(nint window, Action<string[]> dropped)
    {
        this.dropped = dropped;
        self = GCHandle.Alloc(this);
        if (SetWindowSubclass(window, &WindowProc, 0x4644, GCHandle.ToIntPtr(self)) == 0) { self.Free(); return; }
        hwnd = window;
        foreach (var message in new[] { DropFiles, CopyData, CopyGlobalData })
        {
            FilterStatus status = new() { Size = 8 };
            if (ChangeWindowMessageFilterEx(hwnd, message, 1, &status) != 0 && status.Previous != 1)
                filters.Add(message);
        }
        DragAcceptFiles(hwnd, 1);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProc(nint hwnd, uint msg, nuint wp, nint lp, nuint id, nint reference)
    {
        var host = (ConsoleFileDropHost)GCHandle.FromIntPtr(reference).Target!;
        if (msg == DropFiles)
        {
            try { host.dropped(ReadPaths((nint)wp)); }
            catch (Exception ex)
            {
                AppDiagnostics.Failure("Clipboard", "FileDropFailed", ex, TraceEventType.Warning);
            }
            finally { DragFinish((nint)wp); }
            return 0;
        }
        if (msg == 0x0082) host.Dispose(); // WM_NCDESTROY
        return DefSubclassProc(hwnd, msg, wp, lp);
    }

    internal static string[] ReadPaths(nint drop)
    {
        // Bound every string by the actual DROPFILES allocation, even for messages from
        // a lower-integrity window. Both shell drops and CF_HDROP use the same structure.
        nuint size = GlobalSize(drop);
        if (size is < 22 or > 4 * 1024 * 1024) throw new InvalidDataException();
        nint address = GlobalLock(drop);
        if (address == 0) throw new InvalidDataException();
        try
        {
            var bytes = new ReadOnlySpan<byte>((void*)address, (int)size);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            bool wide = BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]) != 0;
            if (offset < 20 || offset >= bytes.Length || wide && (offset & 1) != 0) throw new InvalidDataException();
            var paths = new List<string>();
            while (offset < bytes.Length)
            {
                int length = wide ? MemoryMarshal.Cast<byte, char>(bytes[offset..]).IndexOf('\0') : bytes[offset..].IndexOf((byte)0);
                if (length == 0 && paths.Count != 0) return paths.ToArray();
                if (length is <= 0 or > 32767 || paths.Count == ConsoleFileDescriptor.MaxFiles) throw new InvalidDataException();
                paths.Add(wide ? new string((char*)(address + offset), 0, length) : Marshal.PtrToStringAnsi(address + offset, length));
                offset += (length + 1) * (wide ? 2 : 1);
            }
            throw new InvalidDataException();
        }
        finally { GlobalUnlock(drop); }
    }

    // HDROP/CF_HDROP paths can come from a lower-integrity process. Open all source handles
    // with the interactive shell's access rights, including when the console runs as administrator.
    internal static ConsoleLocalFiles Capture(string[] paths, CancellationToken token)
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        if (ReadTokenValue(identity.AccessToken, TokenElevation) == 0)
            return AppBackend.Current.Console.CaptureLocalFiles(paths, token);

        nint shell = GetShellWindow();
        if (shell == 0 || GetWindowThreadProcessId(shell, out var pid) == 0) throw new IOException();
        using var process = OpenProcess(0x1000, 0, pid);
        if (process.IsInvalid || OpenProcessToken(process, 0x000a, out var access) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        using (access)
            return CaptureWithShellToken(access, paths, token);
    }

    internal static CaptureTokenPolicy ResolveCapturePolicy(bool callerElevated, bool shellElevated, int shellElevationType, bool shellIsSystem)
    {
        if (!callerElevated) return CaptureTokenPolicy.Direct;
        if (shellIsSystem) return CaptureTokenPolicy.Deny;
        // An elevated default token is the interactive user's unsplit token.
        if (!shellElevated || shellElevationType == TokenElevationTypeDefault)
            return CaptureTokenPolicy.ImpersonateShell;
        return CaptureTokenPolicy.Deny;
    }

    internal static ConsoleLocalFiles CaptureWithShellToken(SafeAccessTokenHandle access, string[] paths, CancellationToken token)
    {
        bool referenced = false;
        bool shellIsSystem;
        try
        {
            access.DangerousAddRef(ref referenced);
            using var shellIdentity = new WindowsIdentity(access.DangerousGetHandle());
            shellIsSystem = shellIdentity.IsSystem;
        }
        finally
        {
            if (referenced) access.DangerousRelease();
        }

        var policy = ResolveCapturePolicy(true, ReadTokenValue(access, TokenElevation) != 0,
            ReadTokenValue(access, TokenElevationType), shellIsSystem);
        if (policy != CaptureTokenPolicy.ImpersonateShell) throw new UnauthorizedAccessException();
        return WindowsIdentity.RunImpersonated(access, () => AppBackend.Current.Console.CaptureLocalFiles(paths, token));
    }

    private static int ReadTokenValue(SafeAccessTokenHandle token, int kind)
    {
        int value;
        if (GetTokenInformation(token, kind, &value, sizeof(int), out _) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return value;
    }

    public void Dispose()
    {
        if (hwnd == 0) return;
        DragAcceptFiles(hwnd, 0);
        foreach (uint msg in filters) ChangeWindowMessageFilterEx(hwnd, msg, 0, null);
        RemoveWindowSubclass(hwnd, &WindowProc, 0x4644);
        hwnd = 0;
        self.Free();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterStatus { internal uint Size, Previous; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial nint GetShellWindow();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial SafeProcessHandle OpenProcess(uint access, int inherit, uint pid);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)] private static partial int OpenProcessToken(SafeProcessHandle handle, uint access, out SafeAccessTokenHandle token);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)] private static partial int GetTokenInformation(SafeAccessTokenHandle token, int kind, void* value, int size, out int required);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int ChangeWindowMessageFilterEx(nint hwnd, uint msg, uint action, FilterStatus* status);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll")] private static partial void DragAcceptFiles(nint hwnd, int accept);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll")] private static partial void DragFinish(nint drop);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")] private static partial int SetWindowSubclass(nint hwnd, delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nint, nint> proc, nuint id, nint reference);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")] private static partial int RemoveWindowSubclass(nint hwnd, delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nint, nint> proc, nuint id);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint hwnd, uint msg, nuint wp, nint lp);
}
