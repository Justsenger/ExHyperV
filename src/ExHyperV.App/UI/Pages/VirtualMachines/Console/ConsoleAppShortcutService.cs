using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ExHyperV.App.Backend;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal readonly record struct AppShortcutLaunchRequest(Guid VmId, string AppId, string? DisplayName = null);

internal readonly record struct ConsoleShortcutLaunchRequest(Guid VmId, string? DisplayName = null);

internal readonly record struct RailAppIdentity(
    string AppUserModelId,
    string? RelaunchCommand,
    string? DisplayName,
    string? IconPath);

/// <summary>
/// Manages per-window Windows Taskbar identity (SHGetPropertyStoreForWindow),
/// lossless PNG-in-ICO export, native ShellLink (.lnk) creation, and --launch-app CLI parsing.
/// </summary>
internal static unsafe class ConsoleAppShortcutService
{
    internal const string HostAppUserModelId = "ExHyperV.Desktop";
    internal const string PortableLauncherEnvVar = "EXHYPERV_PORTABLE_LAUNCHER";
    internal const string LaunchAppArg = "--launch-app";
    internal const string LaunchAppRefArg = "--app-ref";
    internal const string LaunchConsoleArg = "--launch-console";
    private const string VmArg = "--vm";
    private const string AppArg = "--app";
    private const string NameArg = "--name";
    private const int MaxRelaunchCommandChars = 250;
    private const int MaxAppLaunchRefFileBytes = 4096;

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IidPersistFile = new("0000010B-0000-0000-C000-000000000046");
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid ClsidTaskbarList = new("56FDF344-FD6D-11D0-958A-006097C9A090");
    private static readonly Guid IidTaskbarList = new("56FDF342-FD6D-11D0-958A-006097C9A090");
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

    internal static string BuildAppUserModelId(Guid vmId, string appId)
    {
        string hash = ComputeAppHash(vmId, appId);
        return $"ExHyperV.Guest.{vmId:N}".Substring(0, 27) + "." + hash;
    }

    internal static string BuildConsoleAppUserModelId(Guid vmId) =>
        $"ExHyperV.Console.{vmId:N}";

    internal static string BuildFallbackAppUserModelId(Guid vmId, uint windowId) =>
        $"ExHyperV.Guest.{vmId:N}".Substring(0, 27) + $".W{windowId:X8}";

    internal static string BuildLaunchArguments(Guid vmId, string appId, string? displayName = null)
    {
        var sb = new StringBuilder();
        sb.Append(LaunchAppArg).Append(' ').Append(VmArg).Append(' ').Append(vmId.ToString("D"));
        sb.Append(' ').Append(AppArg).Append(" \"").Append(appId).Append('"');
        AppendNameArgument(sb, displayName);
        return sb.ToString();
    }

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

    internal static string? BuildRelaunchCommand(
        Guid vmId,
        string appId,
        string? displayName = null,
        string? targetExePath = null,
        string? iconRootDirectory = null)
    {
        string? exe = ResolveLaunchExecutablePath(targetExePath);
        if (string.IsNullOrWhiteSpace(exe)) return null;
        string full = $"\"{exe}\" {BuildLaunchArguments(vmId, appId, displayName)}";
        if (full.Length <= MaxRelaunchCommandChars)
            return full;
        // Explorer's PKEY_AppUserModel_RelaunchCommand silently fails to create ImplicitAppShortcuts
        // at or above MAX_PATH (260), causing Jump List icons to fall back to ExHyperV.exe and breaking pinning.
        if (TryWriteAppLaunchRef(vmId, appId, displayName, iconRootDirectory, out string refToken))
            return $"\"{exe}\" {LaunchAppRefArg} {refToken}";
        string compact = $"\"{exe}\" {BuildLaunchArguments(vmId, appId, displayName: null)}";
        return compact.Length <= MaxRelaunchCommandChars ? compact : full;
    }

    internal static string? BuildConsoleRelaunchCommand(Guid vmId, string? displayName = null, string? targetExePath = null)
    {
        string? exe = ResolveLaunchExecutablePath(targetExePath);
        if (string.IsNullOrWhiteSpace(exe)) return null;
        string full = $"\"{exe}\" {BuildConsoleLaunchArguments(vmId, displayName)}";
        if (full.Length <= MaxRelaunchCommandChars)
            return full;
        return $"\"{exe}\" {BuildConsoleLaunchArguments(vmId, displayName: null)}";
    }

    internal static bool TryParseLaunchCommandLine(string commandLine, out AppShortcutLaunchRequest request, string? iconRootDirectory = null)
    {
        request = default;
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        var args = SplitCommandLine(commandLine);
        return TryParseLaunchArguments(args, out request, iconRootDirectory);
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

    internal static bool TryParseLaunchArguments(
        IReadOnlyList<string> args,
        out AppShortcutLaunchRequest request,
        string? iconRootDirectory = null)
    {
        request = default;
        if (args.Count == 0) return false;
        bool hasFlag = false;
        string? refToken = null;
        Guid vmId = Guid.Empty;
        string? appId = null;
        string? name = null;
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, LaunchAppArg, StringComparison.OrdinalIgnoreCase))
                hasFlag = true;
            else if (string.Equals(arg, LaunchAppRefArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                refToken = args[++i];
            else if (string.Equals(arg, VmArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                Guid.TryParse(args[++i], out vmId);
            else if (string.Equals(arg, AppArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                appId = args[++i];
            else if (string.Equals(arg, NameArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                name = args[++i];
        }
        if (!string.IsNullOrWhiteSpace(refToken))
            return TryResolveAppLaunchRef(refToken, iconRootDirectory, out request);
        if (!hasFlag || vmId == Guid.Empty || string.IsNullOrWhiteSpace(appId)) return false;
        if (!IsValidGuestAppId(appId)) return false;
        request = new AppShortcutLaunchRequest(vmId, appId, string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        return true;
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
            else if (string.Equals(arg, LaunchAppArg, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, LaunchAppRefArg, StringComparison.OrdinalIgnoreCase))
                return false;
            else if (string.Equals(arg, VmArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                Guid.TryParse(args[++i], out vmId);
            else if (string.Equals(arg, NameArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                name = args[++i];
        }
        if (!hasFlag || vmId == Guid.Empty) return false;
        request = new ConsoleShortcutLaunchRequest(vmId, string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        return true;
    }

    internal static bool IsValidGuestAppId(string id) =>
        id.Length is > 0 and <= 512 &&
        !id.StartsWith('\\') &&
        !id.Contains("..", StringComparison.Ordinal) &&
        !id.Any(c => !char.IsLetterOrDigit(c) && !" .-_!{}()\\+".Contains(c));

    internal static RailAppIdentity BuildIdentity(Guid vmId, ConsoleGuestApp app, string? iconRootDirectory = null)
    {
        string iconPath = EnsureIconFile(vmId, app, iconRootDirectory);
        return new(
            BuildAppUserModelId(vmId, app.Id),
            BuildRelaunchCommand(vmId, app.Id, app.Name, iconRootDirectory: iconRootDirectory),
            app.Name,
            IsAppSpecificIconPath(iconPath) ? iconPath : null);
    }

    internal static RailAppIdentity BuildIdentity(Guid vmId, string appId, string? displayName, string? iconRootDirectory = null)
    {
        string iconPath = ResolveExistingOrFallbackIconFile(vmId, appId, iconRootDirectory);
        return new(
            BuildAppUserModelId(vmId, appId),
            BuildRelaunchCommand(vmId, appId, displayName, iconRootDirectory: iconRootDirectory),
            displayName,
            IsAppSpecificIconPath(iconPath) ? iconPath : null);
    }

    private static bool TryWriteAppLaunchRef(
        Guid vmId,
        string appId,
        string? displayName,
        string? iconRootDirectory,
        out string refToken)
    {
        refToken = "";
        if (vmId == Guid.Empty || !IsValidGuestAppId(appId)) return false;
        string appHash = ComputeAppHash(vmId, appId);
        string vmDir = ResolveAppIconVmDirectory(vmId, iconRootDirectory);
        string refPath = Path.Combine(vmDir, appHash + ".ref");
        string cleanName = string.IsNullOrWhiteSpace(displayName)
            ? ""
            : displayName.Replace("\"", "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        byte[] payload = Encoding.UTF8.GetBytes($"v1\n{vmId:D}\n{appId.Trim()}\n{cleanName}\n");
        try
        {
            Directory.CreateDirectory(vmDir);
            WriteFileAtomicIfChanged(refPath, payload);
            refToken = $"{vmId:N}.{appHash}";
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryResolveAppLaunchRef(string token, string? iconRootDirectory, out AppShortcutLaunchRequest request)
    {
        request = default;
        string trimmed = token.Trim();
        int dot = trimmed.IndexOf('.');
        if (dot != 32 || trimmed.Length != 49) return false;
        if (!Guid.TryParseExact(trimmed.AsSpan(0, 32), "N", out Guid vmId) || vmId == Guid.Empty)
            return false;
        ReadOnlySpan<char> hashSpan = trimmed.AsSpan(33, 16);
        foreach (char c in hashSpan)
            if (!Uri.IsHexDigit(c)) return false;

        string appHash = hashSpan.ToString().ToUpperInvariant();
        string refPath = Path.Combine(ResolveAppIconVmDirectory(vmId, iconRootDirectory), appHash + ".ref");
        try
        {
            var info = new FileInfo(refPath);
            if (!info.Exists || info.Length is <= 0 or > MaxAppLaunchRefFileBytes) return false;
            string[] lines = File.ReadAllText(refPath, Encoding.UTF8).Split('\n');
            if (lines.Length < 3 || !string.Equals(lines[0].Trim(), "v1", StringComparison.Ordinal))
                return false;
            if (!Guid.TryParse(lines[1].Trim(), out Guid fileVmId) || fileVmId != vmId)
                return false;
            string appId = lines[2].Trim();
            if (!IsValidGuestAppId(appId)) return false;
            if (!string.Equals(ComputeAppHash(vmId, appId), appHash, StringComparison.OrdinalIgnoreCase))
                return false;
            string? displayName = lines.Length >= 4 && !string.IsNullOrWhiteSpace(lines[3]) ? lines[3].Trim() : null;
            request = new AppShortcutLaunchRequest(vmId, appId, displayName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static RailAppIdentity BuildConsoleIdentity(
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
                    try { WriteFileAtomicIfChanged(legacyCachePath, icoBytes); } catch { }
                }
                return versionedPath;
            }
        }
        catch
        {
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

    internal static string EnsureIconFile(Guid vmId, ConsoleGuestApp app, string? iconRootDirectory = null)
    {
        if (app.Icon is { Length: >= 33 } rawPng && TryBuildIcoFromPng(rawPng, out byte[] icoBytes))
        {
            string vmDir = ResolveAppIconVmDirectory(vmId, iconRootDirectory);
            string appHash = ComputeAppHash(vmId, app.Id);
            try
            {
                Directory.CreateDirectory(vmDir);
                string contentHash = ComputeShortContentHash(icoBytes);
                // Content-hashed filename busts Windows 11 Explorer/Taskbar's per-path Shell icon cache
                // whenever the guest app icon changes.
                string versionedPath = Path.Combine(vmDir, $"{appHash}.{contentHash}.ico");
                WriteFileAtomicIfChanged(versionedPath, icoBytes);
                CleanupStaleVersionedIcons(vmDir, appHash + ".*.ico", versionedPath);

                string legacyPath = Path.Combine(vmDir, appHash + ".ico");
                if (File.Exists(legacyPath))
                {
                    try { WriteFileAtomicIfChanged(legacyPath, icoBytes); } catch { }
                }
                return versionedPath;
            }
            catch
            {
                // Fall back to ExHyperV's built-in icon if LocalAppData cannot be written.
            }
        }
        return ResolveExistingOrFallbackIconFile(vmId, app.Id, iconRootDirectory);
    }

    internal static string ResolveExistingOrFallbackIconFile(Guid vmId, string appId, string? iconRootDirectory = null)
    {
        string vmDir = ResolveAppIconVmDirectory(vmId, iconRootDirectory);
        string appHash = ComputeAppHash(vmId, appId);
        if (TryFindAnyVersionedIcon(vmDir, appHash + ".*.ico", out string versioned))
            return versioned;
        string legacy = Path.Combine(vmDir, appHash + ".ico");
        if (File.Exists(legacy)) return legacy;
        return ResolveFallbackAppIconFile();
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

    internal static void InitializeHostProcessAppUserModelId()
    {
        try { _ = SetCurrentProcessExplicitAppUserModelID(HostAppUserModelId); }
        catch { }
    }

    internal static void ApplyHostWindowTaskbarIdentity(nint hwnd)
    {
        if (hwnd == 0) return;
        string? exe = ResolveLaunchExecutablePath();
        string fallbackIcon = ResolveFallbackAppIconFile();
        string? iconPath = !string.IsNullOrWhiteSpace(fallbackIcon) ? fallbackIcon : exe;
        ApplyWindowTaskbarIdentity(hwnd, new RailAppIdentity(
            HostAppUserModelId,
            string.IsNullOrWhiteSpace(exe) ? null : $"\"{exe}\"",
            "ExHyperV",
            iconPath));
    }

    internal static void ApplyWindowTaskbarIdentity(nint hwnd, RailAppIdentity identity)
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

    internal static bool IsAppSpecificIconPath(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            return false;
        string fallback = ResolveFallbackAppIconFile();
        if (!string.IsNullOrWhiteSpace(fallback) &&
            string.Equals(iconPath, fallback, StringComparison.OrdinalIgnoreCase))
            return false;
        string bundledAppIcon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (string.Equals(iconPath, bundledAppIcon, StringComparison.OrdinalIgnoreCase))
            return false;
        string? launchExe = ResolveLaunchExecutablePath();
        if (!string.IsNullOrWhiteSpace(launchExe) &&
            string.Equals(iconPath, launchExe, StringComparison.OrdinalIgnoreCase))
            return false;
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            string.Equals(iconPath, processPath, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    internal static (nint BigIcon, nint SmallIcon) LoadWindowIcons(string? iconPath)
    {
        if (!IsAppSpecificIconPath(iconPath))
            return (0, 0);
        const uint imageIcon = 1;
        const uint lrLoadFromFile = 0x0010;
        nint big = LoadImageW(0, iconPath!, imageIcon, 48, 48, lrLoadFromFile);
        nint small = LoadImageW(0, iconPath!, imageIcon, 16, 16, lrLoadFromFile);
        return (big, small);
    }

    internal static void RefreshWindowTaskbarButtonAsync(nint hwnd, bool activate)
    {
        if (hwnd == 0) return;
        var thread = new Thread(() => RefreshWindowTaskbarButton(hwnd, activate))
        {
            IsBackground = true,
            Name = "ExHyperV.TaskbarRefresh"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal static void RefreshWindowTaskbarButton(nint hwnd, bool activate)
    {
        if (hwnd == 0) return;
        try
        {
            Guid clsid = ClsidTaskbarList;
            Guid iid = IidTaskbarList;
            if (CoCreateInstance(ref clsid, 0, ClsCtxInprocServer, ref iid, out nint taskbar) != 0 || taskbar == 0)
                return;
            try
            {
                nint* vtbl = *(nint**)taskbar;
                var hrInit = (delegate* unmanaged[Stdcall]<nint, int>)vtbl[3];
                var addTab = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[4];
                var deleteTab = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[5];
                var activateTab = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[6];
                if (hrInit(taskbar) != 0) return;
                deleteTab(taskbar, hwnd);
                addTab(taskbar, hwnd);
                if (activate) activateTab(taskbar, hwnd);
            }
            finally
            {
                Marshal.Release(taskbar);
            }
        }
        catch { }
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

    internal static string BuildDefaultShortcutName(string appName, string? vmName)
    {
        string safeApp = SanitizeFileName(appName);
        if (string.IsNullOrWhiteSpace(vmName)) return safeApp;
        string safeVm = SanitizeFileName(vmName);
        return $"{safeApp} ({safeVm})";
    }

    internal static string BuildDefaultConsoleShortcutName(string vmName) =>
        SanitizeFileName(vmName, fallback: "VM");

    internal static string CreateDesktopShortcut(Guid vmId, string vmName, ConsoleGuestApp app)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string path = Path.Combine(desktop, BuildDefaultShortcutName(app.Name, vmName) + ".lnk");
        return CreateShortcut(path, vmId, vmName, app);
    }

    internal static string CreateConsoleDesktopShortcut(Guid vmId, string vmName, string? osIconName)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string path = Path.Combine(desktop, BuildDefaultConsoleShortcutName(vmName) + ".lnk");
        return CreateConsoleShortcut(path, vmId, vmName, osIconName);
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
                nint fileBuf = Marshal.AllocHGlobal(buf.Length * sizeof(char));
                try
                {
                    Marshal.Copy(buf, 0, fileBuf, buf.Length);
                    var ofn = new OpenFileNameW
                    {
                        StructSize = Marshal.SizeOf<OpenFileNameW>(),
                        HwndOwner = ownerHwnd,
                        Filter = $"{filterLabel} (*.lnk)\0*.lnk\0\0",
                        File = fileBuf,
                        MaxFile = buf.Length,
                        InitialDir = initialDir,
                        DefExt = "lnk",
                        Flags = 0x00000002u | 0x00000800u | 0x00000008u // OVERWRITEPROMPT | PATHMUSTEXIST | NOCHANGEDIR
                    };
                    bool ok = GetSaveFileNameW(ref ofn);
                    tcs.TrySetResult(ok ? Marshal.PtrToStringUni(fileBuf) : null);
                }
                finally
                {
                    Marshal.FreeHGlobal(fileBuf);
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

    internal static string CreateShortcut(string shortcutPath, Guid vmId, string vmName, ConsoleGuestApp app,
        string? iconRootDirectory = null, string? targetExePath = null)
    {
        string targetExe = ResolveLaunchExecutablePath(targetExePath)
            ?? throw new InvalidOperationException("Cannot resolve executable path.");
        string iconPath = EnsureIconFile(vmId, app, iconRootDirectory);
        string arguments = BuildLaunchArguments(vmId, app.Id, app.Name);
        string aumid = BuildAppUserModelId(vmId, app.Id);
        string description = string.IsNullOrWhiteSpace(vmName) ? app.Name : $"{app.Name} ({vmName})";
        return WriteShellLink(shortcutPath, targetExe, arguments, description, iconPath, aumid);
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

    private static string ResolveAppIconVmDirectory(Guid vmId, string? iconRootDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(iconRootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "AppIcons")
            : iconRootDirectory;
        return Path.Combine(root, vmId.ToString("N"));
    }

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
        catch { }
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
        catch
        {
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
        catch
        {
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

    private static string ComputeAppHash(Guid vmId, string appId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{vmId:D}\0{appId.Trim().ToLowerInvariant()}"));
        return Convert.ToHexString(hash.AsSpan(0, 8));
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
    private struct OpenFileNameW
    {
        public int StructSize;
        public nint HwndOwner, Instance;
        public string? Filter;
        public nint CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public nint File;
        public int MaxFile;
        public nint FileTitle;
        public int MaxFileTitle;
        public string? InitialDir, Title;
        public uint Flags;
        public ushort FileOffset, FileExtension;
        public string? DefExt;
        public nint CustData, Hook;
        public string? TemplateName;
        public nint PvReserved;
        public int DwReserved;
        public uint FlagsEx;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid rclsid, nint pUnkOuter, uint dwClsContext, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("comdlg32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(ref OpenFileNameW ofn);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("d2d1.dll", ExactSpelling = true)]
    private static extern int D2D1CreateDevice(
        nint dxgiDevice,
        ref D2D1CreationProperties creationProperties,
        out nint d2dDevice);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadImageW(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern nint SHCreateMemStream(byte* pInit, uint cbInit);
}
