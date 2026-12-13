using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.App.Backend;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal readonly record struct AppShortcutLaunchRequest(Guid VmId, string AppId, string? DisplayName = null);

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
    internal const string LaunchAppArg = "--launch-app";
    private const string VmArg = "--vm";
    private const string AppArg = "--app";
    private const string NameArg = "--name";

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IidPersistFile = new("0000010B-0000-0000-C000-000000000046");
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid FmtIdAppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    private static readonly PropertyKey PkeyAppUserModelId = new(FmtIdAppUserModel, 5);
    private static readonly PropertyKey PkeyAppUserModelRelaunchCommand = new(FmtIdAppUserModel, 2);
    private static readonly PropertyKey PkeyAppUserModelRelaunchIconResource = new(FmtIdAppUserModel, 3);
    private static readonly PropertyKey PkeyAppUserModelRelaunchDisplayName = new(FmtIdAppUserModel, 4);

    private const ushort VtEmpty = 0;
    private const ushort VtLpwstr = 31;
    private const uint ClsCtxInprocServer = 1;

    internal static string BuildAppUserModelId(Guid vmId, string appId)
    {
        string hash = ComputeAppHash(vmId, appId);
        return $"ExHyperV.Guest.{vmId:N}".Substring(0, 27) + "." + hash;
    }

    internal static string BuildFallbackAppUserModelId(Guid vmId, uint windowId) =>
        $"ExHyperV.Guest.{vmId:N}".Substring(0, 27) + $".W{windowId:X8}";

    internal static string BuildLaunchArguments(Guid vmId, string appId, string? displayName = null)
    {
        var sb = new StringBuilder();
        sb.Append(LaunchAppArg).Append(' ').Append(VmArg).Append(' ').Append(vmId.ToString("D"));
        sb.Append(' ').Append(AppArg).Append(" \"").Append(appId).Append('"');
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            string cleanName = displayName.Replace("\"", "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (cleanName.Length > 0)
                sb.Append(' ').Append(NameArg).Append(" \"").Append(cleanName).Append('"');
        }
        return sb.ToString();
    }

    internal static string? BuildRelaunchCommand(Guid vmId, string appId, string? displayName = null)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return null;
        return $"\"{exe}\" {BuildLaunchArguments(vmId, appId, displayName)}";
    }

    internal static bool TryParseLaunchCommandLine(string commandLine, out AppShortcutLaunchRequest request)
    {
        request = default;
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        var args = SplitCommandLine(commandLine);
        return TryParseLaunchArguments(args, out request);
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

    internal static bool TryParseLaunchArguments(IReadOnlyList<string> args, out AppShortcutLaunchRequest request)
    {
        request = default;
        if (args.Count == 0) return false;
        bool hasFlag = false;
        Guid vmId = Guid.Empty;
        string? appId = null;
        string? name = null;
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, LaunchAppArg, StringComparison.OrdinalIgnoreCase))
                hasFlag = true;
            else if (string.Equals(arg, VmArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                Guid.TryParse(args[++i], out vmId);
            else if (string.Equals(arg, AppArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                appId = args[++i];
            else if (string.Equals(arg, NameArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                name = args[++i];
        }
        if (!hasFlag || vmId == Guid.Empty || string.IsNullOrWhiteSpace(appId)) return false;
        if (!IsValidGuestAppId(appId)) return false;
        request = new AppShortcutLaunchRequest(vmId, appId, string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        return true;
    }

    internal static bool IsValidGuestAppId(string id) =>
        id.Length is > 0 and <= 512 &&
        !id.StartsWith('\\') &&
        !id.Contains("..", StringComparison.Ordinal) &&
        !id.Any(c => !char.IsLetterOrDigit(c) && !" .-_!{}()\\+".Contains(c));

    internal static RailAppIdentity BuildIdentity(Guid vmId, ConsoleGuestApp app) =>
        new(
            BuildAppUserModelId(vmId, app.Id),
            BuildRelaunchCommand(vmId, app.Id, app.Name),
            app.Name,
            EnsureIconFile(vmId, app));

    internal static RailAppIdentity BuildIdentity(Guid vmId, string appId, string? displayName) =>
        new(
            BuildAppUserModelId(vmId, appId),
            BuildRelaunchCommand(vmId, appId, displayName),
            displayName,
            ResolveExistingOrFallbackIconFile(vmId, appId));

    internal static string EnsureIconFile(Guid vmId, ConsoleGuestApp app, string? iconRootDirectory = null)
    {
        if (app.Icon is { Length: >= 33 } png && TryBuildIcoFromPng(png, out byte[] icoBytes))
        {
            try
            {
                string path = GetCachedIconPath(vmId, app.Id, iconRootDirectory);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                bool write = !File.Exists(path);
                if (!write)
                {
                    var info = new FileInfo(path);
                    write = info.Length != icoBytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(icoBytes);
                }
                if (write) File.WriteAllBytes(path, icoBytes);
                return path;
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
        string cached = GetCachedIconPath(vmId, appId, iconRootDirectory);
        if (File.Exists(cached)) return cached;
        string appIcon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        return File.Exists(appIcon) ? appIcon : (Environment.ProcessPath ?? "");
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
        string? exe = Environment.ProcessPath;
        string appIcon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        string? iconPath = File.Exists(appIcon) ? appIcon : exe;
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

    internal static string CreateDesktopShortcut(Guid vmId, string vmName, ConsoleGuestApp app)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string path = Path.Combine(desktop, BuildDefaultShortcutName(app.Name, vmName) + ".lnk");
        return CreateShortcut(path, vmId, vmName, app);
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
        string targetExe = targetExePath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot resolve executable path.");
        string iconPath = EnsureIconFile(vmId, app, iconRootDirectory);
        string arguments = BuildLaunchArguments(vmId, app.Id, app.Name);
        string aumid = BuildAppUserModelId(vmId, app.Id);
        string description = string.IsNullOrWhiteSpace(vmName) ? app.Name : $"{app.Name} ({vmName})";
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

    internal static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string cleaned = sb.ToString().Trim(' ', '.');
        return cleaned.Length == 0 ? "App" : cleaned;
    }

    private static string GetCachedIconPath(Guid vmId, string appId, string? iconRootDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(iconRootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "AppIcons")
            : iconRootDirectory;
        return Path.Combine(root, vmId.ToString("N"), ComputeAppHash(vmId, appId) + ".ico");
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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid rclsid, nint pUnkOuter, uint dwClsContext, ref Guid riid, out nint ppv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("comdlg32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(ref OpenFileNameW ofn);
}
