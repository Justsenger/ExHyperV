using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal readonly record struct ConsoleShortcutLaunchRequest(Guid VmId, string? DisplayName = null);

internal readonly record struct ConsoleTaskbarIdentity(
    string AppUserModelId,
    string? RelaunchCommand,
    string? DisplayName,
    string? IconPath);

/// <summary>
/// Manages per-window Windows Taskbar identity (SHGetPropertyStoreForWindow),
/// lossless PNG-in-ICO export, native ShellLink (.lnk) creation, and --launch-console CLI parsing.
/// </summary>
internal static unsafe partial class ConsoleAppShortcutService
{
    internal const string HostAppUserModelId = "ExHyperV.Desktop";
    internal const string PortableLauncherEnvVar = "EXHYPERV_PORTABLE_LAUNCHER";
    internal const string LaunchConsoleArg = "--launch-console";
    private const int MaxRelaunchCommandChars = 250;
    private const string VmArg = "--vm";
    private const string NameArg = "--name";

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IidPersistFile = new("0000010B-0000-0000-C000-000000000046");
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidD2D1DeviceContext5 = new("7836D248-68CC-4DF6-B9E8-DE991BF62EB7");
    private static readonly Guid FmtIdAppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    private static readonly PropertyKey PkeyAppUserModelId = new(FmtIdAppUserModel, 5);
    private static readonly PropertyKey PkeyAppUserModelRelaunchCommand = new(FmtIdAppUserModel, 2);
    private static readonly PropertyKey PkeyAppUserModelRelaunchIconResource = new(FmtIdAppUserModel, 3);
    private static readonly PropertyKey PkeyAppUserModelRelaunchDisplayName = new(FmtIdAppUserModel, 4);

    private const ushort VtEmpty = 0;
    private const ushort VtLpwstr = 31;
    private const uint ClsCtxInprocServer = 1;
    private const int OsIconRasterSize = 256;
    private const string ConsoleOsIconStyleTag = "console-monitor-badge-v1";
    private const string ConsoleMonitorBadgeSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256">
          <defs>
            <linearGradient id="exhyperv_badge_bg" x1="0" y1="0" x2="1" y2="1">
              <stop offset="0%" stop-color="#253042"/>
              <stop offset="100%" stop-color="#111722"/>
            </linearGradient>
          </defs>
          <circle cx="190" cy="190" r="62" fill="#090D14" fill-opacity="0.65"/>
          <circle cx="190" cy="190" r="57" fill="url(#exhyperv_badge_bg)" stroke="#E2E8F0" stroke-opacity="0.85" stroke-width="5"/>
          <rect x="157" y="164" width="66" height="42" rx="7" fill="none" stroke="#FFFFFF" stroke-width="8"/>
          <line x1="190" y1="208" x2="190" y2="219" stroke="#FFFFFF" stroke-width="8" stroke-linecap="round"/>
          <line x1="173" y1="221" x2="207" y2="221" stroke="#FFFFFF" stroke-width="8" stroke-linecap="round"/>
        </svg>
        """;

    private static readonly object SvgRasterLock = new();
    private static readonly byte[] ConsoleOsIconStyleMarker = Encoding.ASCII.GetBytes("ExHyperVStyle\0" + ConsoleOsIconStyleTag);
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private static readonly Regex SvgOpenTagRegex = new(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex SvgWidthAttrRegex = new(@"\bwidth\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SvgHeightAttrRegex = new(@"\bheight\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SvgViewBoxAttrRegex = new(@"\bviewBox\s*=\s*""[^""]*""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SvgPreserveAspectAttrRegex = new(@"\bpreserveAspectRatio\s*=\s*""[^""]*""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string BuildConsoleAppUserModelId(Guid vmId) =>
        $"ExHyperV.Console.{vmId:N}";

    internal static string BuildConsoleLaunchArguments(Guid vmId, string? displayName = null)
    {
        var sb = new StringBuilder();
        sb.Append(LaunchConsoleArg).Append(' ').Append(VmArg).Append(' ').Append(vmId.ToString("D"));
        AppendNameArgument(sb, displayName);
        return sb.ToString();
    }

    private static void AppendNameArgument(StringBuilder sb, string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return;
        string cleanName = displayName.Replace("\"", "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (cleanName.Length > 0)
            sb.Append(' ').Append(NameArg).Append(" \"").Append(cleanName).Append('"');
    }

    internal static string? ResolveLaunchExecutablePath(string? targetExePath = null) =>
        ResolveLaunchExecutablePath(targetExePath, Environment.GetEnvironmentVariable(PortableLauncherEnvVar), Environment.ProcessPath);

    internal static string? ResolveLaunchExecutablePath(string? targetExePath, string? portableLauncherPath, string? processPath)
    {
        if (!string.IsNullOrWhiteSpace(targetExePath))
            return targetExePath;
        if (IsValidPortableLauncherPath(portableLauncherPath))
            return portableLauncherPath;
        return processPath;
    }

    private static bool IsValidPortableLauncherPath(string? candidate) =>
        !string.IsNullOrWhiteSpace(candidate) &&
        Path.IsPathFullyQualified(candidate) &&
        candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(candidate);

    internal static string? BuildConsoleRelaunchCommand(Guid vmId, string? displayName = null, string? targetExePath = null)
    {
        string? exe = ResolveLaunchExecutablePath(targetExePath);
        if (string.IsNullOrWhiteSpace(exe)) return null;
        string full = $"\"{exe}\" {BuildConsoleLaunchArguments(vmId, displayName)}";
        if (full.Length <= MaxRelaunchCommandChars)
            return full;
        return $"\"{exe}\" {BuildConsoleLaunchArguments(vmId, displayName: null)}";
    }

    internal static bool TryParseConsoleLaunchCommandLine(string commandLine, out ConsoleShortcutLaunchRequest request)
    {
        request = default;
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        var args = SplitCommandLine(commandLine);
        return TryParseConsoleLaunchArguments(args, out request);
    }

    internal static List<string> SplitCommandLine(string commandLine)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }

    internal static bool TryParseConsoleLaunchArguments(IReadOnlyList<string> args, out ConsoleShortcutLaunchRequest request)
    {
        request = default;
        if (args.Count == 0) return false;
        bool hasFlag = false;
        Guid vmId = Guid.Empty;
        string? name = null;
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, LaunchConsoleArg, StringComparison.OrdinalIgnoreCase))
                hasFlag = true;
            else if (string.Equals(arg, VmArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                Guid.TryParse(args[++i], out vmId);
            else if (string.Equals(arg, NameArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                name = args[++i];
        }
        if (!hasFlag || vmId == Guid.Empty) return false;
        request = new ConsoleShortcutLaunchRequest(vmId, string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        return true;
    }

    internal static ConsoleTaskbarIdentity BuildConsoleIdentity(
        Guid vmId,
        string? vmName,
        string? osIconName,
        string? iconRootDirectory = null,
        string? assetsRootDirectory = null) =>
        new(
            BuildConsoleAppUserModelId(vmId),
            BuildConsoleRelaunchCommand(vmId, vmName),
            string.IsNullOrWhiteSpace(vmName) ? null : vmName.Trim(),
            EnsureOsIconFile(osIconName, iconRootDirectory, assetsRootDirectory));

    internal static string EnsureOsIconFile(
        string? osIconName,
        string? iconRootDirectory = null,
        string? assetsRootDirectory = null)
    {
        string normalized = NormalizeOsIconName(osIconName);
        string baseDir = string.IsNullOrWhiteSpace(assetsRootDirectory) ? AppContext.BaseDirectory : assetsRootDirectory;
        string osDir = Path.Combine(baseDir, "Assets", "OperatingSystems");
        string svgPath = Path.Combine(osDir, normalized + ".svg");
        if (!File.Exists(svgPath))
        {
            normalized = "Windows";
            svgPath = Path.Combine(osDir, "Windows.svg");
        }
        if (!File.Exists(svgPath))
            return ResolveFallbackAppIconFile(baseDir);

        string iconDir = ResolveOsIconRootDirectory(iconRootDirectory);
        string legacyCachePath = Path.Combine(iconDir, normalized + ".ico");
        try
        {
            var svgInfo = new FileInfo(svgPath);
            if (TryFindCurrentCachedOsIcon(iconDir, normalized, svgInfo.LastWriteTimeUtc, out string existingPath))
                return existingPath;

            if (TryRasterizeConsoleOsIconToPng(svgPath, OsIconRasterSize, out byte[] pngBytes) &&
                TryBuildIcoFromPng(pngBytes, out byte[] icoBytes))
            {
                Directory.CreateDirectory(iconDir);
                string contentHash = ComputeShortContentHash(icoBytes);
                string versionedPath = Path.Combine(iconDir, $"{normalized}.{contentHash}.ico");
                WriteFileAtomicIfChanged(versionedPath, icoBytes);
                CleanupStaleVersionedIcons(iconDir, normalized + ".*.ico", versionedPath);
                if (File.Exists(legacyCachePath))
                {
                    try { WriteFileAtomicIfChanged(legacyCachePath, icoBytes); }
                    catch (Exception ex) { AppDiagnostics.Failure("Shortcuts", "LegacyIconWriteFailed", ex, TraceEventType.Warning); }
                }
                return versionedPath;
            }
        }
        catch (Exception ex)
        {
            AppDiagnostics.Failure("Shortcuts", "IconCacheUpdateFailed", ex, TraceEventType.Warning);
            if (TryFindAnyVersionedIcon(iconDir, normalized + ".*.ico", out string fallbackVersioned))
                return fallbackVersioned;
            if (File.Exists(legacyCachePath)) return legacyCachePath;
        }
        return ResolveFallbackAppIconFile(baseDir);
    }

    internal static string ResolveFallbackAppIconFile(string? assetsRootDirectory = null) =>
        ResolveFallbackAppIconFile(assetsRootDirectory, Environment.GetEnvironmentVariable(PortableLauncherEnvVar), Environment.ProcessPath);

    internal static string ResolveFallbackAppIconFile(string? assetsRootDirectory, string? portableLauncherPath, string? processPath)
    {
        // Portable runs unpack into a transient admin-only directory under Program Files that
        // Explorer cannot read and that is deleted on exit. Use the persistent portable launcher
        // executable itself (which embeds AppIcon.ico at icon index 0) as the fallback icon.
        if (string.IsNullOrWhiteSpace(assetsRootDirectory) && IsValidPortableLauncherPath(portableLauncherPath))
            return portableLauncherPath!;
        string baseDir = string.IsNullOrWhiteSpace(assetsRootDirectory) ? AppContext.BaseDirectory : assetsRootDirectory;
        string appIcon = Path.Combine(baseDir, "Assets", "AppIcon.ico");
        if (File.Exists(appIcon)) return appIcon;
        return IsValidPortableLauncherPath(portableLauncherPath) ? portableLauncherPath! : (processPath ?? "");
    }

    internal static bool TryBuildIcoFromPng(byte[] png, out byte[] ico)
    {
        ico = [];
        if (png.Length < 33 ||
            BinaryPrimitives.ReadUInt64BigEndian(png) != 0x89504E470D0A1A0A ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return false;
        uint w = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        uint h = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (w is 0 or > 256 || h is 0 or > 256) return false;

        ico = new byte[22 + png.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2, 2), 1); // ICON
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4, 2), 1); // 1 image
        ico[6] = w >= 256 ? (byte)0 : (byte)w;
        ico[7] = h >= 256 ? (byte)0 : (byte)h;
        ico[8] = 0;
        ico[9] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(10, 2), 1);  // planes
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(12, 2), 32); // bpp
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(14, 4), png.Length);
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(18, 4), 22);
        Buffer.BlockCopy(png, 0, ico, 22, png.Length);
        return true;
    }

    internal static Task ShowShortcutErrorAsync(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return Task.CompletedTask;
        return Task.Run(() => MessageBoxW(0, message, "ExHyperV", 0x00000030u | 0x00010000u)); // MB_ICONWARNING | MB_SETFOREGROUND
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hwnd, string text, string caption, uint type);

    internal static void InitializeHostProcessAppUserModelId()
    {
        try { _ = SetCurrentProcessExplicitAppUserModelID(HostAppUserModelId); }
        catch (Exception ex) { AppDiagnostics.Failure("Shortcuts", "HostAppIdFailed", ex, TraceEventType.Warning); }
    }

    internal static void ApplyHostWindowTaskbarIdentity(nint hwnd)
    {
        if (hwnd == 0) return;
        string? exe = ResolveLaunchExecutablePath();
        string fallbackIcon = ResolveFallbackAppIconFile();
        string? iconPath = !string.IsNullOrWhiteSpace(fallbackIcon) ? fallbackIcon : exe;
        ApplyWindowTaskbarIdentity(hwnd, new ConsoleTaskbarIdentity(
            HostAppUserModelId,
            string.IsNullOrWhiteSpace(exe) ? null : $"\"{exe}\"",
            "ExHyperV",
            iconPath));
    }

    internal static void ApplyWindowTaskbarIdentity(nint hwnd, ConsoleTaskbarIdentity identity)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(identity.AppUserModelId)) return;
        Guid iid = IidPropertyStore;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out nint store) != 0 || store == 0) return;
        try
        {
            SetStoreString(store, PkeyAppUserModelId, identity.AppUserModelId);
            if (!string.IsNullOrWhiteSpace(identity.RelaunchCommand))
                SetStoreString(store, PkeyAppUserModelRelaunchCommand, identity.RelaunchCommand);
            if (!string.IsNullOrWhiteSpace(identity.DisplayName))
                SetStoreString(store, PkeyAppUserModelRelaunchDisplayName, identity.DisplayName);
            if (!string.IsNullOrWhiteSpace(identity.IconPath))
            {
                string iconResource = identity.IconPath.Contains(',') ? identity.IconPath : $"{identity.IconPath},0";
                SetStoreString(store, PkeyAppUserModelRelaunchIconResource, iconResource);
            }
            CommitStore(store);
        }
        finally
        {
            Marshal.Release(store);
        }
    }

    internal static void ClearWindowTaskbarIdentity(nint hwnd)
    {
        if (hwnd == 0) return;
        Guid iid = IidPropertyStore;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out nint store) != 0 || store == 0) return;
        try
        {
            ClearStoreValue(store, PkeyAppUserModelId);
            ClearStoreValue(store, PkeyAppUserModelRelaunchCommand);
            ClearStoreValue(store, PkeyAppUserModelRelaunchDisplayName);
            ClearStoreValue(store, PkeyAppUserModelRelaunchIconResource);
            CommitStore(store);
        }
        finally
        {
            Marshal.Release(store);
        }
    }

    internal static string BuildDefaultConsoleShortcutName(string vmName) =>
        SanitizeFileName(vmName, fallback: "VM");

    internal static string CreateConsoleDesktopShortcut(Guid vmId, string vmName, string? osIconName)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop)) throw new DirectoryNotFoundException();
        string name = BuildDefaultConsoleShortcutName(vmName);
        string target = ResolveLaunchExecutablePath() ?? throw new InvalidOperationException();
        // IPersistFile.Save overwrites its destination. Save separately, then publish without
        // replacement unless the existing file belongs to this executable and VM.
        string staged = Path.Combine(desktop, $".{Guid.NewGuid():N}.lnk");
        using (File.Open(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            CreateConsoleShortcut(staged, vmId, vmName, osIconName, targetExePath: target);
            for (int index = 1; ; index++)
            {
                string suffix = index == 1 ? ".lnk" : $" ({index}).lnk";
                int length = Math.Min(name.Length, 255 - suffix.Length);
                if (length > 0 && char.IsHighSurrogate(name[length - 1])) length--;
                string path = Path.Combine(desktop, name[..length] + suffix);
                if (Directory.Exists(path)) continue;
                bool exists = File.Exists(path);
                if (exists && !IsSameConsoleShortcut(path, target, vmId)) continue;
                try
                {
                    File.Move(staged, path, overwrite: exists);
                    return path;
                }
                catch (IOException) when (!exists && Path.Exists(path))
                {
                    // A concurrent writer claimed this name.
                }
            }
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
        }
    }

    private static bool IsSameConsoleShortcut(string path, string targetExe, Guid vmId)
    {
        if ((new FileInfo(path).Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0) return false;
        Guid clsid = ClsidShellLink, iidLink = IidShellLinkW, iidPersist = IidPersistFile;
        if (CoCreateInstance(ref clsid, 0, ClsCtxInprocServer, ref iidLink, out nint link) < 0 || link == 0)
            return false;
        nint persist = 0;
        try
        {
            nint* vtbl = *(nint**)link;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0])(link, &iidPersist, &persist) != 0 || persist == 0)
                return false;
            // ObjIdl.h IPersistFile.Load, ComL2Api.h STGM_READ
            nint* persistVtbl = *(nint**)persist;
            fixed (char* file = path)
                if (((delegate* unmanaged[Stdcall]<nint, char*, uint, int>)persistVtbl[5])(persist, file, 0) != 0)
                    return false;

            // ShObjIdl_core.h IShellLinkW.GetPath (SLGP_RAWPATH) and GetArguments. Never resolve or launch the link.
            const int capacity = 32768;
            fixed (char* buffer = new char[capacity + 1])
            {
                if (((delegate* unmanaged[Stdcall]<nint, char*, int, nint, uint, int>)vtbl[3])(link, buffer, capacity, 0, 0x4) != 0 ||
                    !string.Equals(new string(buffer), targetExe, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (((delegate* unmanaged[Stdcall]<nint, char*, int, int>)vtbl[10])(link, buffer, capacity) != 0)
                    return false;
                return TryParseConsoleLaunchCommandLine(new string(buffer), out var request) && request.VmId == vmId;
            }
        }
        finally
        {
            if (persist != 0) Marshal.Release(persist);
            Marshal.Release(link);
        }
    }

    internal static Task<string?> PickShortcutSavePathAsync(nint ownerHwnd, string defaultAppName, string filterLabel)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                string initialDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string fileName = SanitizeFileName(defaultAppName) + ".lnk";
                char[] buf = new char[1024];
                fileName.AsSpan(0, Math.Min(fileName.Length, buf.Length - 1)).CopyTo(buf);
                fixed (char* file = buf)
                fixed (char* filter = $"{filterLabel} (*.lnk)\0*.lnk\0\0")
                fixed (char* directory = initialDir)
                fixed (char* extension = "lnk")
                {
                    var ofn = new OpenFileNameW
                    {
                        StructSize = sizeof(OpenFileNameW),
                        HwndOwner = ownerHwnd,
                        Filter = filter,
                        File = file,
                        MaxFile = buf.Length,
                        InitialDir = directory,
                        DefExt = extension,
                        Flags = 0x00000002u | 0x00000800u | 0x00000008u // OVERWRITEPROMPT | PATHMUSTEXIST | NOCHANGEDIR
                    };
                    int end = GetSaveFileNameW(ref ofn) ? Array.IndexOf(buf, '\0') : -1;
                    tcs.TrySetResult(end >= 0 ? new string(buf, 0, end) : null);
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "ExHyperV.ShortcutSaveDialog"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    internal static string CreateConsoleShortcut(
        string shortcutPath,
        Guid vmId,
        string vmName,
        string? osIconName,
        string? iconRootDirectory = null,
        string? assetsRootDirectory = null,
        string? targetExePath = null)
    {
        string targetExe = ResolveLaunchExecutablePath(targetExePath)
            ?? throw new InvalidOperationException("Cannot resolve executable path.");
        string iconPath = EnsureOsIconFile(osIconName, iconRootDirectory, assetsRootDirectory);
        string arguments = BuildConsoleLaunchArguments(vmId, vmName);
        string aumid = BuildConsoleAppUserModelId(vmId);
        string description = string.IsNullOrWhiteSpace(vmName) ? vmId.ToString("D") : vmName.Trim();
        return WriteShellLink(shortcutPath, targetExe, arguments, description, iconPath, aumid);
    }

    private static string WriteShellLink(
        string shortcutPath,
        string targetExe,
        string arguments,
        string description,
        string iconPath,
        string aumid)
    {
        string? dir = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        Guid clsid = ClsidShellLink;
        Guid iidLink = IidShellLinkW;
        int hr = CoCreateInstance(ref clsid, 0, ClsCtxInprocServer, ref iidLink, out nint linkPtr);
        if (hr < 0 || linkPtr == 0) Marshal.ThrowExceptionForHR(hr);
        nint persistPtr = 0;
        nint storePtr = 0;
        try
        {
            nint* vtbl = *(nint**)linkPtr;
            fixed (char* pTarget = targetExe)
            fixed (char* pArgs = arguments)
            fixed (char* pDesc = description)
            fixed (char* pWorkDir = Path.GetDirectoryName(targetExe) ?? "")
            fixed (char* pIcon = iconPath)
            {
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[20])(linkPtr, pTarget));
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[11])(linkPtr, pArgs));
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[7])(linkPtr, pDesc));
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[9])(linkPtr, pWorkDir));
                if (!string.IsNullOrWhiteSpace(iconPath))
                    CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int, int>)vtbl[17])(linkPtr, pIcon, 0));
            }

            Guid iidStore = IidPropertyStore;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0])(linkPtr, &iidStore, &storePtr) == 0 && storePtr != 0)
            {
                SetStoreString(storePtr, PkeyAppUserModelId, aumid);
                CommitStore(storePtr);
            }

            Guid iidPersist = IidPersistFile;
            CheckHr(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0])(linkPtr, &iidPersist, &persistPtr));
            nint* persistVtbl = *(nint**)persistPtr;
            fixed (char* pPath = shortcutPath)
                CheckHr(((delegate* unmanaged[Stdcall]<nint, char*, int, int>)persistVtbl[6])(persistPtr, pPath, 1));
            return shortcutPath;
        }
        finally
        {
            if (storePtr != 0) Marshal.Release(storePtr);
            if (persistPtr != 0) Marshal.Release(persistPtr);
            Marshal.Release(linkPtr);
        }
    }

    internal static string SanitizeFileName(string name, string fallback = "App")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string cleaned = sb.ToString().Trim(' ', '.');
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static string NormalizeOsIconName(string? osIconName)
    {
        if (string.IsNullOrWhiteSpace(osIconName)) return "Windows";
        string cleaned = SanitizeFileName(osIconName, fallback: "Windows");
        return cleaned.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? cleaned[..^4] : cleaned;
    }

    private static string ResolveOsIconRootDirectory(string? iconRootDirectory = null) =>
        string.IsNullOrWhiteSpace(iconRootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "OsIcons")
            : iconRootDirectory;

    private static string ComputeShortContentHash(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data).AsSpan(0, 4));

    private static void WriteFileAtomicIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            if (info.Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                return;
        }
        string tempPath = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private static void CleanupStaleVersionedIcons(string dir, string searchPattern, string keepPath)
    {
        try
        {
            foreach (string candidate in Directory.GetFiles(dir, searchPattern))
            {
                if (string.Equals(candidate, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(candidate); } catch { }
            }
        }
        catch { }
    }

    private static bool TryFindCurrentCachedOsIcon(string dir, string normalizedOs, DateTime svgLastWriteUtc, out string path)
    {
        path = "";
        if (!Directory.Exists(dir)) return false;
        try
        {
            foreach (string candidate in Directory.GetFiles(dir, normalizedOs + ".*.ico"))
            {
                var info = new FileInfo(candidate);
                if (info.Length > 22 &&
                    info.LastWriteTimeUtc >= svgLastWriteUtc &&
                    HasCurrentConsoleIconStyle(candidate))
                {
                    path = candidate;
                    return true;
                }
            }
        }
        catch (Exception ex) { AppDiagnostics.Failure("Shortcuts", "IconLookupFailed", ex, TraceEventType.Warning); }
        return false;
    }

    private static bool TryFindAnyVersionedIcon(string dir, string searchPattern, out string path)
    {
        path = "";
        if (!Directory.Exists(dir)) return false;
        try
        {
            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string candidate in Directory.GetFiles(dir, searchPattern))
            {
                var info = new FileInfo(candidate);
                if (info.Length <= 22) continue;
                if (info.LastWriteTimeUtc >= bestTime)
                {
                    best = candidate;
                    bestTime = info.LastWriteTimeUtc;
                }
            }
            path = best ?? "";
            return path.Length > 0;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Failure("Shortcuts", "VersionedIconLookupFailed", ex, TraceEventType.Warning);
            return false;
        }
    }

    private static bool HasCurrentConsoleIconStyle(string icoPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(icoPath);
            return bytes.AsSpan().IndexOf(ConsoleOsIconStyleMarker) >= 0;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Failure("Shortcuts", "IconMarkerReadFailed", ex, TraceEventType.Warning);
            return false;
        }
    }

    internal static bool TryRasterizeSvgToPng(string svgPath, int size, out byte[] png) =>
        TryRasterizeSvgCore(svgPath, size, includeConsoleMonitorBadge: false, out png);

    internal static bool TryRasterizeConsoleOsIconToPng(string svgPath, int size, out byte[] png) =>
        TryRasterizeSvgCore(svgPath, size, includeConsoleMonitorBadge: true, out png);

    private static bool TryRasterizeSvgCore(string svgPath, int size, bool includeConsoleMonitorBadge, out byte[] png)
    {
        png = [];
        if (size is <= 0 or > 256 || !File.Exists(svgPath)) return false;

        string svgText = File.ReadAllText(svgPath, Encoding.UTF8);
        int mainSize = includeConsoleMonitorBadge ? Math.Max(1, (int)Math.Round(size * 202.0 / 256.0)) : size;
        float mainOffset = includeConsoleMonitorBadge ? (float)(size * 10.0 / 256.0) : 0f;
        string normalizedSvg = NormalizeSvgViewport(svgText, mainSize);
        byte[] svgBytes = Encoding.UTF8.GetBytes(normalizedSvg);
        if (svgBytes.Length == 0) return false;

        byte[]? badgeSvgBytes = null;
        if (includeConsoleMonitorBadge)
        {
            string normalizedBadge = NormalizeSvgViewport(ConsoleMonitorBadgeSvg, size);
            badgeSvgBytes = Encoding.UTF8.GetBytes(normalizedBadge);
        }

        lock (SvgRasterLock)
        {
            nint d3dDevice = 0;
            nint d3dContext = 0;
            nint dxgiDevice = 0;
            nint d2dDevice = 0;
            nint d2dContext = 0;
            nint dc5 = 0;
            nint targetBitmap = 0;
            nint stagingBitmap = 0;
            nint stream = 0;
            nint svgDoc = 0;
            nint badgeStream = 0;
            nint badgeSvgDoc = 0;
            try
            {
                const uint D3dDriverTypeWarp = 5;
                const uint D3d11CreateDeviceBgraSupport = 0x20;
                const uint D3d11SdkVersion = 7;
                int hr = D3D11CreateDevice(
                    0, D3dDriverTypeWarp, 0, D3d11CreateDeviceBgraSupport,
                    0, 0, D3d11SdkVersion, out d3dDevice, out _, out d3dContext);
                if (hr < 0 || d3dDevice == 0) return false;

                Guid iidDxgi = IidDxgiDevice;
                nint* d3dVtbl = *(nint**)d3dDevice;
                hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)d3dVtbl[0])(d3dDevice, &iidDxgi, &dxgiDevice);
                if (hr < 0 || dxgiDevice == 0) return false;

                var creationProps = new D2D1CreationProperties
                {
                    ThreadingMode = 0, // D2D1_THREADING_MODE_SINGLE_THREADED
                    DebugLevel = 0,    // D2D1_DEBUG_LEVEL_NONE
                    Options = 0        // D2D1_DEVICE_CONTEXT_OPTIONS_NONE
                };
                hr = D2D1CreateDevice(dxgiDevice, ref creationProps, out d2dDevice);
                if (hr < 0 || d2dDevice == 0) return false;

                nint* devVtbl = *(nint**)d2dDevice;
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)devVtbl[4])(d2dDevice, 0, &d2dContext);
                if (hr < 0 || d2dContext == 0) return false;

                Guid iidDc5 = IidD2D1DeviceContext5;
                nint* ctxVtbl = *(nint**)d2dContext;
                hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)ctxVtbl[0])(d2dContext, &iidDc5, &dc5);
                if (hr < 0 || dc5 == 0) return false;

                var pixelFormat = new D2D1PixelFormat
                {
                    Format = 87,    // DXGI_FORMAT_B8G8R8A8_UNORM
                    AlphaMode = 1   // D2D1_ALPHA_MODE_PREMULTIPLIED
                };
                var targetProps = new D2D1BitmapProperties1
                {
                    PixelFormat = pixelFormat,
                    DpiX = 96f,
                    DpiY = 96f,
                    BitmapOptions = 0x00000001u, // D2D1_BITMAP_OPTIONS_TARGET
                    ColorContext = 0
                };
                var stagingProps = new D2D1BitmapProperties1
                {
                    PixelFormat = pixelFormat,
                    DpiX = 96f,
                    DpiY = 96f,
                    BitmapOptions = 0x00000002u | 0x00000004u, // CANNOT_DRAW | CPU_READ
                    ColorContext = 0
                };

                nint* dc5Vtbl = *(nint**)dc5;
                var bitmapSize = new D2D1SizeU { Width = (uint)size, Height = (uint)size };
                hr = ((delegate* unmanaged[Stdcall]<nint, D2D1SizeU, nint, uint, D2D1BitmapProperties1*, nint*, int>)dc5Vtbl[57])(
                    dc5, bitmapSize, 0, 0, &targetProps, &targetBitmap);
                if (hr < 0 || targetBitmap == 0) return false;

                hr = ((delegate* unmanaged[Stdcall]<nint, D2D1SizeU, nint, uint, D2D1BitmapProperties1*, nint*, int>)dc5Vtbl[57])(
                    dc5, bitmapSize, 0, 0, &stagingProps, &stagingBitmap);
                if (hr < 0 || stagingBitmap == 0) return false;

                fixed (byte* pSvg = svgBytes)
                    stream = SHCreateMemStream(pSvg, (uint)svgBytes.Length);
                if (stream == 0) return false;

                var mainViewport = new D2D1SizeF { Width = mainSize, Height = mainSize };
                hr = ((delegate* unmanaged[Stdcall]<nint, nint, D2D1SizeF, nint*, int>)dc5Vtbl[115])(
                    dc5, stream, mainViewport, &svgDoc);
                if (hr < 0 || svgDoc == 0) return false;

                if (badgeSvgBytes is { Length: > 0 })
                {
                    fixed (byte* pBadge = badgeSvgBytes)
                        badgeStream = SHCreateMemStream(pBadge, (uint)badgeSvgBytes.Length);
                    if (badgeStream == 0) return false;

                    var fullViewport = new D2D1SizeF { Width = size, Height = size };
                    hr = ((delegate* unmanaged[Stdcall]<nint, nint, D2D1SizeF, nint*, int>)dc5Vtbl[115])(
                        dc5, badgeStream, fullViewport, &badgeSvgDoc);
                    if (hr < 0 || badgeSvgDoc == 0) return false;
                }

                ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[74])(dc5, targetBitmap); // SetTarget
                ((delegate* unmanaged[Stdcall]<nint, void>)dc5Vtbl[48])(dc5); // BeginDraw
                var clearColor = new D2D1ColorF();
                ((delegate* unmanaged[Stdcall]<nint, D2D1ColorF*, void>)dc5Vtbl[47])(dc5, &clearColor); // Clear

                var mainTransform = new D2D1Matrix3x2F { M11 = 1f, M22 = 1f, Dx = mainOffset, Dy = mainOffset };
                ((delegate* unmanaged[Stdcall]<nint, D2D1Matrix3x2F*, void>)dc5Vtbl[30])(dc5, &mainTransform); // SetTransform
                ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[116])(dc5, svgDoc); // DrawSvgDocument

                if (badgeSvgDoc != 0)
                {
                    var identityTransform = new D2D1Matrix3x2F { M11 = 1f, M22 = 1f };
                    ((delegate* unmanaged[Stdcall]<nint, D2D1Matrix3x2F*, void>)dc5Vtbl[30])(dc5, &identityTransform); // SetTransform
                    ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[116])(dc5, badgeSvgDoc); // DrawSvgDocument
                }

                ulong tag1 = 0, tag2 = 0;
                hr = ((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)dc5Vtbl[49])(dc5, &tag1, &tag2); // EndDraw
                ((delegate* unmanaged[Stdcall]<nint, nint, void>)dc5Vtbl[74])(dc5, 0); // Clear target
                if (hr < 0) return false;

                nint* stagingVtbl = *(nint**)stagingBitmap;
                hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)stagingVtbl[8])(stagingBitmap, 0, targetBitmap, 0); // CopyFromBitmap
                if (hr < 0) return false;

                D2D1MappedRect mapped = default;
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, D2D1MappedRect*, int>)stagingVtbl[14])(stagingBitmap, 1u, &mapped); // Map(READ)
                if (hr < 0 || mapped.Bits == 0) return false;

                byte[] rgba = new byte[size * size * 4];
                try
                {
                    for (int y = 0; y < size; y++)
                    {
                        byte* srcRow = (byte*)mapped.Bits + (nuint)(y * mapped.Pitch);
                        int dstRow = y * size * 4;
                        for (int x = 0; x < size; x++)
                        {
                            byte b = srcRow[x * 4 + 0];
                            byte g = srcRow[x * 4 + 1];
                            byte r = srcRow[x * 4 + 2];
                            byte a = srcRow[x * 4 + 3];
                            int dst = dstRow + x * 4;
                            if (a == 0)
                            {
                                rgba[dst + 0] = 0;
                                rgba[dst + 1] = 0;
                                rgba[dst + 2] = 0;
                                rgba[dst + 3] = 0;
                            }
                            else if (a == 255)
                            {
                                rgba[dst + 0] = r;
                                rgba[dst + 1] = g;
                                rgba[dst + 2] = b;
                                rgba[dst + 3] = 255;
                            }
                            else
                            {
                                rgba[dst + 0] = (byte)Math.Min(255, (r * 255 + a / 2) / a);
                                rgba[dst + 1] = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                                rgba[dst + 2] = (byte)Math.Min(255, (b * 255 + a / 2) / a);
                                rgba[dst + 3] = a;
                            }
                        }
                    }
                }
                finally
                {
                    _ = ((delegate* unmanaged[Stdcall]<nint, int>)stagingVtbl[15])(stagingBitmap); // Unmap
                }

                png = EncodeRgbaPng(rgba, size, size, includeConsoleMonitorBadge ? ConsoleOsIconStyleTag : null);
                return png.Length >= 33;
            }
            finally
            {
                if (badgeSvgDoc != 0) Marshal.Release(badgeSvgDoc);
                if (badgeStream != 0) Marshal.Release(badgeStream);
                if (svgDoc != 0) Marshal.Release(svgDoc);
                if (stream != 0) Marshal.Release(stream);
                if (stagingBitmap != 0) Marshal.Release(stagingBitmap);
                if (targetBitmap != 0) Marshal.Release(targetBitmap);
                if (dc5 != 0) Marshal.Release(dc5);
                if (d2dContext != 0) Marshal.Release(d2dContext);
                if (d2dDevice != 0) Marshal.Release(d2dDevice);
                if (dxgiDevice != 0) Marshal.Release(dxgiDevice);
                if (d3dContext != 0) Marshal.Release(d3dContext);
                if (d3dDevice != 0) Marshal.Release(d3dDevice);
            }
        }
    }

    private static string NormalizeSvgViewport(string svgText, int size)
    {
        return SvgOpenTagRegex.Replace(svgText, match =>
        {
            string tag = match.Value;
            string? widthVal = SvgWidthAttrRegex.Match(tag) is { Success: true } wm ? wm.Groups[1].Value : null;
            string? heightVal = SvgHeightAttrRegex.Match(tag) is { Success: true } hm ? hm.Groups[1].Value : null;

            bool hasViewBox = SvgViewBoxAttrRegex.IsMatch(tag);
            string sizeStr = size.ToString(System.Globalization.CultureInfo.InvariantCulture);

            if (SvgWidthAttrRegex.IsMatch(tag))
                tag = SvgWidthAttrRegex.Replace(tag, $"width=\"{sizeStr}\"", 1);
            else
                tag = tag.Insert(tag.Length - 1, $" width=\"{sizeStr}\"");

            if (SvgHeightAttrRegex.IsMatch(tag))
                tag = SvgHeightAttrRegex.Replace(tag, $"height=\"{sizeStr}\"", 1);
            else
                tag = tag.Insert(tag.Length - 1, $" height=\"{sizeStr}\"");

            if (!hasViewBox && !string.IsNullOrWhiteSpace(widthVal) && !string.IsNullOrWhiteSpace(heightVal))
                tag = tag.Insert(tag.Length - 1, $" viewBox=\"0 0 {widthVal} {heightVal}\"");

            if (!SvgPreserveAspectAttrRegex.IsMatch(tag))
                tag = tag.Insert(tag.Length - 1, " preserveAspectRatio=\"xMidYMid meet\"");

            return tag;
        }, 1);
    }

    private static byte[] EncodeRgbaPng(byte[] rgba, int width, int height, string? styleTag = null)
    {
        using var output = new MemoryStream(width * height);
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0; // deflate
        ihdr[11] = 0; // adaptive filtering
        ihdr[12] = 0; // non-interlaced
        WritePngChunk(output, "IHDR"u8, ihdr);

        if (!string.IsNullOrEmpty(styleTag))
        {
            byte[] marker = Encoding.ASCII.GetBytes("ExHyperVStyle\0" + styleTag);
            WritePngChunk(output, "tEXt"u8, marker);
        }

        byte[] idat;
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                int rowBytes = width * 4;
                for (int y = 0; y < height; y++)
                {
                    zlib.WriteByte(0); // filter type None
                    zlib.Write(rgba, y * rowBytes, rowBytes);
                }
            }
            idat = compressed.ToArray();
        }
        WritePngChunk(output, "IDAT"u8, idat);
        WritePngChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        stream.Write(lenBuf);
        stream.Write(type);
        if (!data.IsEmpty) stream.Write(data);

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, type);
        crc = UpdateCrc32(crc, data);
        crc ^= 0xFFFFFFFFu;
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        stream.Write(crcBuf);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static void SetStoreString(nint store, PropertyKey key, string value)
    {
        var pv = new PropVariant { Vt = VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(value) };
        try
        {
            nint* vtbl = *(nint**)store;
            _ = ((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)vtbl[6])(store, &key, &pv);
        }
        finally
        {
            _ = PropVariantClear(ref pv);
        }
    }

    private static void ClearStoreValue(nint store, PropertyKey key)
    {
        var pv = new PropVariant { Vt = VtEmpty };
        nint* vtbl = *(nint**)store;
        _ = ((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)vtbl[6])(store, &key, &pv);
    }

    private static void CommitStore(nint store)
    {
        nint* vtbl = *(nint**)store;
        _ = ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[7])(store);
    }

    private static void CheckHr(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Vt, Reserved1, Reserved2, Reserved3;
        public nint Pointer;
        public nint Pad;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct OpenFileNameW
    {
        public int StructSize;
        public nint HwndOwner, Instance;
        public char* Filter;
        public nint CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public char* File;
        public int MaxFile;
        public nint FileTitle;
        public int MaxFileTitle;
        public char* InitialDir, Title;
        public uint Flags;
        public ushort FileOffset, FileExtension;
        public char* DefExt;
        public nint CustData, Hook;
        public char* TemplateName;
        public nint PvReserved;
        public int DwReserved;
        public uint FlagsEx;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1CreationProperties
    {
        public uint ThreadingMode;
        public uint DebugLevel;
        public uint Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1PixelFormat
    {
        public uint Format;
        public uint AlphaMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1BitmapProperties1
    {
        public D2D1PixelFormat PixelFormat;
        public float DpiX;
        public float DpiY;
        public uint BitmapOptions;
        public nint ColorContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1SizeU
    {
        public uint Width;
        public uint Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1SizeF
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1ColorF
    {
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1Matrix3x2F
    {
        public float M11, M12, M21, M22, Dx, Dy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1MappedRect
    {
        public uint Pitch;
        public nint Bits;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("shell32.dll")]
    private static partial int SHGetPropertyStoreForWindow(nint hwnd, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(ref Guid rclsid, nint pUnkOuter, uint dwClsContext, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(ref PropVariant pvar);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("comdlg32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSaveFileNameW(ref OpenFileNameW ofn);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(
        nint pAdapter,
        uint driverType,
        nint software,
        uint flags,
        nint pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("d2d1.dll")]
    private static partial int D2D1CreateDevice(
        nint dxgiDevice,
        ref D2D1CreationProperties creationProperties,
        out nint d2dDevice);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("shlwapi.dll")]
    private static partial nint SHCreateMemStream(byte* pInit, uint cbInit);
}
