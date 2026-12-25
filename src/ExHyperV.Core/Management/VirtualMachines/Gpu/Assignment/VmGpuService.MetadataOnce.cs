using ExHyperV.Tools;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace ExHyperV.Services
{
    public partial class VmGpuService
    {
        private const int CscCompileTimeoutMs = 60_000;
        private static readonly object VgpuMetaOnceBinaryLock = new();
        private static byte[]? _vgpuMetaOnceServiceBinary;

        private static byte[] GetOrCompileVgpuMetaOnceServiceBinary()
        {
            byte[]? cached = Volatile.Read(ref _vgpuMetaOnceServiceBinary);
            if (cached != null)
                return cached;

            lock (VgpuMetaOnceBinaryLock)
            {
                if (_vgpuMetaOnceServiceBinary != null)
                    return _vgpuMetaOnceServiceBinary;

                byte[] compiled = CompileVgpuMetaOnceServiceBinary();
                Volatile.Write(ref _vgpuMetaOnceServiceBinary, compiled);
                return compiled;
            }
        }

        internal const string NvidiaNativePresentDirective = "@NVDRS_PRESENT_NATIVE";

        internal static void ScheduleVgpuMetadataOnce(
            GuestVolumeFiles volume,
            RegistryKey systemRoot,
            string mountKeyName,
            IReadOnlyList<GpuVgpuDriverMetadataSpec> metadata,
            int updatedSlots,
            Func<byte[]>? binaryProvider = null,
            bool ensureNvidiaNativePresent = false,
            int? guestBuildNumber = null)
        {
            string activeControlSet = ResolveVerifiedActiveOfflineControlSet(systemRoot, mountKeyName);
            string metaOnceDir = Path.Combine(volume.Root, "Windows", "Temp", "ExHyperV");
            string exePath = Path.Combine(metaOnceDir, ".exhyperv-vgpu-meta-once.exe");
            string dataPath = Path.Combine(metaOnceDir, ".exhyperv-vgpu-meta-once.dat");
            string legacyHostDriverStoreDir = Path.Combine(volume.Root, "Windows", "System32", "HostDriverStore");
            string[] legacyFilePaths =
            {
                Path.Combine(legacyHostDriverStoreDir, ".exhyperv-vgpu-meta-once.exe"),
                Path.Combine(legacyHostDriverStoreDir, ".exhyperv-vgpu-meta-once.dat"),
                Path.Combine(legacyHostDriverStoreDir, ".exhyperv-vgpu-meta-once.ps1")
            };
            string servicePath = $@"{activeControlSet}\Services\ExHyperVVgpuMetaOnce";

            // 仅保留携带有效 VMBus PartitionChannelGuid 的条目，避免无通道 GUID 时白编译并注册空转服务。
            var validMetadata = metadata
                .Where(item => Guid.TryParse(item.PartitionChannelGuid?.Trim(), out Guid g) && g != Guid.Empty)
                .ToArray();

            bool needMetadataSync = validMetadata.Length > 0 && updatedSlots < validMetadata.Length;
            if (!needMetadataSync && !ensureNvidiaNativePresent)
            {
                CleanupScheduledVgpuMetadataOnce(volume, systemRoot, mountKeyName, exePath, dataPath, legacyFilePaths);
                return;
            }

            DeleteGuestFilesBestEffort(volume, legacyFilePaths);

            byte[] serviceBinary = (binaryProvider ?? GetOrCompileVgpuMetaOnceServiceBinary)();
            bool includeLegacyDeviceName = GpuWindowsPlanMergerAndExecutor.RequiresLegacyGpuDeviceNameSync(guestBuildNumber);
            string serialized = SerializeVgpuMetadataDataLines(
                needMetadataSync ? validMetadata : Array.Empty<GpuVgpuDriverMetadataSpec>(),
                ensureNvidiaNativePresent,
                includeLegacyDeviceName);
            byte[] dataBytes = new UTF8Encoding(false).GetBytes(serialized);
            try
            {
                using (volume.PinDirectory(metaOnceDir, create: true))
                {
                }
                volume.WriteAllBytes(exePath, serviceBinary, readOnly: false);
                volume.WriteAllBytes(dataPath, dataBytes, readOnly: false);
                RemoveStalePendingFileDeleteEntries(systemRoot, mountKeyName);

                using RegistryKey service = SafeOfflineRegistry.CreateVerifiedSubKey(systemRoot, mountKeyName, servicePath);
                service.SetValue("Type", 0x10, RegistryValueKind.DWord);
                service.SetValue("Start", 2, RegistryValueKind.DWord);
                service.SetValue("ErrorControl", 0, RegistryValueKind.DWord);
                service.SetValue("ObjectName", "LocalSystem", RegistryValueKind.String);
                service.SetValue(
                    "ImagePath",
                    "\"%SystemRoot%\\Temp\\ExHyperV\\.exhyperv-vgpu-meta-once.exe\"",
                    RegistryValueKind.ExpandString);
            }
            catch
            {
                CleanupScheduledVgpuMetadataOnce(volume, systemRoot, mountKeyName, exePath, dataPath, legacyFilePaths);
                throw;
            }
        }

        private static string ResolveVerifiedActiveOfflineControlSet(RegistryKey systemRoot, string mountKeyName)
        {
            try
            {
                string candidate = GpuWindowsPlanMergerAndExecutor.GetOfflineCurrentControlSetName(systemRoot, mountKeyName);
                using RegistryKey? check = SafeOfflineRegistry.OpenVerifiedSubKey(systemRoot, mountKeyName, candidate, writable: false);
                if (check != null) return candidate;
            }
            catch (Exception ex) { CoreDiagnostics.Report("GpuMetadataControlSetProbeFailed", TraceEventType.Verbose, error: ex); }
            return "ControlSet001";
        }

        private static readonly string[] VgpuMetaOncePendingDeleteSuffixes =
        {
            @"\Windows\Temp\ExHyperV\.exhyperv-vgpu-meta-once.exe",
            @"\Windows\Temp\ExHyperV\.exhyperv-vgpu-meta-once.dat",
            @"\Windows\Temp\ExHyperV\.exhyperv-vgpu-meta-once.ps1",
            @"\Windows\System32\HostDriverStore\.exhyperv-vgpu-meta-once.exe",
            @"\Windows\System32\HostDriverStore\.exhyperv-vgpu-meta-once.dat",
            @"\Windows\System32\HostDriverStore\.exhyperv-vgpu-meta-once.ps1"
        };

        /// <summary>
        /// 清理上次执行 <c>ExHyperVVgpuMetaOnce</c> 自删时通过 <c>MoveFileExW(..., MOVEFILE_DELAY_UNTIL_REBOOT)</c>
        /// 留在离线 SYSTEM Hive <c>PendingFileRenameOperations</c> 中的延迟删除项。
        /// 否则若来宾在首次运行后未再次重启就直接关机并执行驱动同步/重部署，
        /// 下次开机时 <c>smss.exe</c> 会在 <c>wininit.exe</c>/<c>services.exe</c> 启动前把刚写入的新
        /// <c>.exhyperv-vgpu-meta-once.exe</c> 直接删掉，导致一次性服务静默失效。
        /// </summary>
        private static void RemoveStalePendingFileDeleteEntries(RegistryKey systemRoot, string mountKeyName)
        {
            string[] valueNames = { "PendingFileRenameOperations", "PendingFileRenameOperations2" };
            foreach (string cs in systemRoot.GetSubKeyNames().Where(n => n.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    using RegistryKey? smKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                        systemRoot,
                        mountKeyName,
                        $@"{cs}\Control\Session Manager",
                        writable: true);
                    if (smKey == null) continue;

                    foreach (string valueName in valueNames)
                    {
                        if (smKey.GetValue(valueName) is not string[] entries ||
                            smKey.GetValueKind(valueName) != RegistryValueKind.MultiString)
                        {
                            continue;
                        }

                        var kept = new List<string>(entries.Length);
                        bool removedAny = false;
                        for (int i = 0; i < entries.Length;)
                        {
                            string src = entries[i] ?? string.Empty;
                            if (i + 1 < entries.Length)
                            {
                                string dst = entries[i + 1] ?? string.Empty;
                                if (string.IsNullOrEmpty(dst) && IsVgpuMetaOncePendingPath(src))
                                {
                                    removedAny = true;
                                    i += 2;
                                    continue;
                                }
                                kept.Add(src);
                                kept.Add(dst);
                                i += 2;
                            }
                            else
                            {
                                kept.Add(src);
                                i++;
                            }
                        }

                        if (!removedAny) continue;
                        if (kept.Count == 0)
                            smKey.DeleteValue(valueName, throwOnMissingValue: false);
                        else
                            smKey.SetValue(valueName, kept.ToArray(), RegistryValueKind.MultiString);
                    }
                }
                catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex)) { }
            }
        }

        private static bool IsVgpuMetaOncePendingPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return false;
            string trimmed = rawPath.Trim();
            foreach (string suffix in VgpuMetaOncePendingDeleteSuffixes)
            {
                if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void CleanupScheduledVgpuMetadataOnce(
            GuestVolumeFiles volume,
            RegistryKey systemRoot,
            string mountKeyName,
            string exePath,
            string dataPath,
            IReadOnlyList<string> legacyFilePaths)
        {
            foreach (string sub in systemRoot.GetSubKeyNames().Where(n => n.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    using RegistryKey? csServices = SafeOfflineRegistry.OpenVerifiedSubKey(systemRoot, mountKeyName, $@"{sub}\Services", writable: true);
                    csServices?.DeleteSubKeyTree("ExHyperVVgpuMetaOnce", throwOnMissingSubKey: false);
                }
                catch { }
            }
            DeleteGuestFilesBestEffort(volume, new[] { exePath, dataPath });
            DeleteGuestFilesBestEffort(volume, legacyFilePaths);
        }

        private static void DeleteGuestFilesBestEffort(GuestVolumeFiles volume, IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                try
                {
                    volume.DeleteFileIfExists(path);
                }
                catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                {
                }
            }
        }

        private static string SerializeVgpuMetadataDataLines(
            IReadOnlyList<GpuVgpuDriverMetadataSpec> metadata,
            bool ensureNvidiaNativePresent = false,
            bool includeLegacyDeviceName = false)
        {
            var sb = new StringBuilder();
            foreach (GpuVgpuDriverMetadataSpec item in metadata)
            {
                string channelGuid = SanitizeSingleLineField(item.PartitionChannelGuid);
                string driverDate = SanitizeSingleLineField(item.DriverDate);
                string driverDateDataB64 = Convert.ToBase64String(item.DriverDateData);
                string driverVersion = SanitizeSingleLineField(item.DriverVersion);
                sb.Append(channelGuid).Append('\t')
                  .Append(driverDate).Append('\t')
                  .Append(driverDateDataB64).Append('\t')
                  .Append(driverVersion);
                if (includeLegacyDeviceName)
                {
                    string? deviceDesc = GpuWindowsHostCollector.TryNormalizeHostDeviceDescription(item.DeviceDescription);
                    if (deviceDesc != null)
                        sb.Append('\t').Append(SanitizeSingleLineField(deviceDesc));
                }
                sb.Append("\r\n");
            }
            if (ensureNvidiaNativePresent)
                sb.Append(NvidiaNativePresentDirective).Append("\r\n");
            return sb.ToString();
        }

        private static string SanitizeSingleLineField(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            return value.Replace('\t', ' ').Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        }

        internal static byte[] CompileVgpuMetaOnceServiceBinary()
        {
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string[] candidates =
            {
                Path.Combine(winDir, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
                Path.Combine(winDir, @"Microsoft.NET\FrameworkArm64\v4.0.30319\csc.exe"),
                Path.Combine(winDir, @"Microsoft.NET\Framework\v4.0.30319\csc.exe")
            };
            string? cscPath = candidates.FirstOrDefault(File.Exists);
            if (cscPath == null)
                throw new FileNotFoundException("Inbox .NET Framework csc.exe was not found under Windows\\Microsoft.NET.");

            string fxDir = Path.GetDirectoryName(cscPath)!;
            string mscorlibRef = Path.Combine(fxDir, "mscorlib.dll");
            string systemRef = Path.Combine(fxDir, "System.dll");
            string serviceProcessRef = Path.Combine(fxDir, "System.ServiceProcess.dll");
            foreach (string requiredRef in new[] { mscorlibRef, systemRef, serviceProcessRef })
            {
                if (!File.Exists(requiredRef))
                    throw new FileNotFoundException($"Inbox .NET Framework reference assembly was not found: {Path.GetFileName(requiredRef)}", requiredRef);
            }

            string tempDir = ExHyperV.Tools.ProtectedStagingDirectory.Create("exhv-vgpu-once");
            try
            {
                string srcFile = Path.Combine(tempDir, "VgpuMetaOnceService.cs");
                string outExe = Path.Combine(tempDir, ".exhyperv-vgpu-meta-once.exe");
                File.WriteAllText(srcFile, VgpuMetaOnceServiceSource, new UTF8Encoding(false));

                var psi = new ProcessStartInfo
                {
                    FileName = cscPath,
                    WorkingDirectory = tempDir,
                    Arguments = $"/nologo /noconfig /nostdlib+ /optimize+ /target:exe /platform:anycpu /r:\"{mscorlibRef}\" /r:\"{systemRef}\" /r:\"{serviceProcessRef}\" /out:\"{outExe}\" \"{srcFile}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start csc.exe.");
                Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(CscCompileTimeoutMs))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException($"Compiling ExHyperVVgpuMetaOnce service timed out after {CscCompileTimeoutMs / 1000}s.");
                }
                string stdout = stdoutTask.Wait(5000) ? stdoutTask.Result : string.Empty;
                string stderr = stderrTask.Wait(5000) ? stderrTask.Result : string.Empty;
                if (proc.ExitCode != 0 || !File.Exists(outExe))
                    throw new InvalidOperationException($"Failed to compile ExHyperVVgpuMetaOnce service (exit={proc.ExitCode}): {stdout} {stderr}".Trim());

                return ReadFileBytesWithRetry(outExe);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static byte[] ReadFileBytesWithRetry(string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    var bytes = new byte[stream.Length];
                    stream.ReadExactly(bytes);
                    return bytes;
                }
                catch (Exception ex) when (attempt < 5 && (ex is IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }

        private const string VgpuMetaOnceServiceSource = @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal sealed class SpecEntry
{
    public Guid ChannelGuid;
    public uint ExpectedSerial;
    public string DriverDate;
    public byte[] DateBytes;
    public string DriverVersion;
    public string DeviceDescription;
}

internal sealed class ResolvedTarget
{
    public SpecEntry Spec;
    public string DriverRelPath;
    public string InstanceKeyPath;
    public string DeviceInstanceId;
    public string PropertiesBaseKey;
}

internal sealed class ExHyperVVgpuMetaOnceService : ServiceBase
{
    private static readonly IntPtr HKEY_LOCAL_MACHINE = new IntPtr(unchecked((int)0x80000002));
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020u;
    private const uint TOKEN_QUERY = 0x0008u;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002u;
    private const uint REG_OPTION_BACKUP_RESTORE = 0x00000004u;
    private const uint KEY_READ_64 = 0x20119u;
    private const uint KEY_WRITE_64 = 0x2011Fu;
    private const uint REG_SZ = 1u;
    private const uint DEVPROP_TYPE_FILETIME = 0xFFFF0010u;
    private const uint DEVPROP_TYPE_STRING = 0xFFFF0012u;
    private const int NATIVE_GPU_NAME_MIN_BUILD = 19041;
    private const uint DIF_PROPERTYCHANGE = 0x00000012u;
    private const uint DICS_PROPCHANGE = 0x00000003u;
    private const uint DICS_FLAG_GLOBAL = 0x00000001u;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_CLASSINSTALL_HEADER
    {
        public uint cbSize;
        public uint InstallFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_PROPCHANGE_PARAMS
    {
        public SP_CLASSINSTALL_HEADER ClassInstallHeader;
        public uint StateChange;
        public uint Scope;
        public uint HwProfile;
    }

    [DllImport(""setupapi.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

    [DllImport(""setupapi.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiOpenDeviceInfoW(IntPtr deviceInfoSet, string deviceInstanceId, IntPtr hwndParent, uint openFlags, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport(""setupapi.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParamsW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, ref SP_PROPCHANGE_PARAMS classInstallParams, uint classInstallParamsSize);

    [DllImport(""setupapi.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(uint installFunction, IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport(""setupapi.dll"", ExactSpelling = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
    private const uint SC_MANAGER_CONNECT = 0x0001u;
    private const uint SERVICE_DELETE_ACCESS = 0x00010000u;
    private const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004u;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct LUID_AND_ATTRIBUTES { public long Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID_AND_ATTRIBUTES Privilege; }

    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800u;
    private const uint NVDRS_OGL_DX_PRESENT_ID = 0x20D690F8u;
    private const uint NVDRS_PRESENT_PREFER_NATIVE = 1u;
    private const int NVAPI_SETTING_NOT_FOUND = -160;

    [DllImport(""kernel32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport(""kernel32.dll"", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport(""kernel32.dll"", ExactSpelling = true)]
    private static extern bool FreeLibrary(IntPtr hModule);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr D_NvApiQueryInterface(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsCreateSession(out IntPtr hSession);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsDestroySession(IntPtr hSession);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsLoadSettings(IntPtr hSession);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsSaveSettings(IntPtr hSession);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsGetBaseProfile(IntPtr hSession, out IntPtr hProfile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsGetSetting(IntPtr hSession, IntPtr hProfile, uint settingId, ref NVDRS_SETTING setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int D_NvApiDrsSetSetting(IntPtr hSession, IntPtr hProfile, ref NVDRS_SETTING setting);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NVDRS_SETTING
    {
        public uint version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string settingName;
        public uint settingId;
        public uint settingType;
        public uint settingLocation;
        public uint isCurrentPredefined;
        public uint isPredefinedValid;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4100)]
        public byte[] predefinedUnion;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4100)]
        public byte[] currentUnion;
    }

    [DllImport(""kernel32.dll"", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport(""kernel32.dll"", ExactSpelling = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport(""kernel32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string existingFileName, string newFileName, uint flags);

    [DllImport(""advapi32.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string sys, string name, out long luid);

    [DllImport(""advapi32.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tok, bool disableAll, ref TOKEN_PRIVILEGES newState, uint len, IntPtr prev, IntPtr retLen);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string subKey, uint opts, uint sam, out IntPtr result);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegCreateKeyExW(IntPtr hKey, string subKey, int res, string cls, uint opts, uint sam, IntPtr sa, out IntPtr result, out uint disp);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(IntPtr hKey, string name, int res, out uint type, IntPtr data, ref uint cb);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegSetValueExW(IntPtr hKey, string name, int res, uint type, byte[] data, uint cb);

    [DllImport(""advapi32.dll"", ExactSpelling = true)]
    private static extern int RegCloseKey(IntPtr hKey);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string machineName, string databaseName, uint desiredAccess);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string serviceName, uint desiredAccess);

    [DllImport(""advapi32.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport(""advapi32.dll"", ExactSpelling = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
    private volatile bool _stopping;

    public ExHyperVVgpuMetaOnceService()
    {
        ServiceName = ""ExHyperVVgpuMetaOnce"";
        CanStop = true;
        CanShutdown = true;
        AutoLog = false;
    }

    public static void Main()
    {
        ServiceBase.Run(new ExHyperVVgpuMetaOnceService());
    }

    protected override void OnStart(string[] args)
    {
        Thread worker = new Thread(RunWorker);
        worker.IsBackground = false;
        worker.Start();
    }

    protected override void OnStop()
    {
        _stopping = true;
        _stopEvent.Set();
    }

    protected override void OnShutdown()
    {
        _stopping = true;
        _stopEvent.Set();
    }

    private void RunWorker()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string dataPath = Path.Combine(baseDir, "".exhyperv-vgpu-meta-once.dat"");
        string exePath = Path.Combine(baseDir, "".exhyperv-vgpu-meta-once.exe"");
        bool shouldCleanup = false;
        try
        {
            EnablePrivileges();
            bool applyNvidiaNativePresent;
            List<SpecEntry> specs = ReadSpecs(dataPath, out applyNvidiaNativePresent);
            if (specs.Count == 0 && !applyNvidiaNativePresent)
            {
                shouldCleanup = true;
            }
            else
            {
                bool interruptedByStop = false;
                bool metaDone = specs.Count == 0;
                if (!metaDone)
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(120);
                    List<ResolvedTarget> resolved = new List<ResolvedTarget>();
                    bool allReady = false;
                    while (DateTime.UtcNow < deadline)
                    {
                        resolved.Clear();
                        allReady = true;
                        for (int i = 0; i < specs.Count; i++)
                        {
                            ResolvedTarget r = TryResolveTarget(specs[i]);
                            if (r == null) allReady = false;
                            else resolved.Add(r);
                        }
                        if (allReady && resolved.Count == specs.Count)
                            break;
                        if (_stopEvent.WaitOne(250))
                        {
                            interruptedByStop = true;
                            break;
                        }
                    }

                    if (resolved.Count > 0)
                    {
                        bool applyLegacyDeviceName = IsLegacyGpuNameGuest();
                        Dictionary<string, bool> devicesToRestart = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                        ApplyResolvedTargets(resolved, applyLegacyDeviceName, devicesToRestart);
                        if (!_stopEvent.WaitOne(300))
                            ApplyResolvedTargets(resolved, applyLegacyDeviceName, devicesToRestart);
                        if (applyLegacyDeviceName && devicesToRestart.Count > 0 && !_stopping)
                        {
                            foreach (string instanceId in devicesToRestart.Keys)
                            {
                                if (_stopping) break;
                                TryRestartDeviceInstance(instanceId);
                            }
                        }
                    }
                    metaDone = allReady && resolved.Count == specs.Count;
                }

                bool drsDone = !applyNvidiaNativePresent;
                if (!drsDone && !interruptedByStop)
                {
                    DateTime drsDeadline = DateTime.UtcNow.AddSeconds(60);
                    int drsWriteFailures = 0;
                    while (DateTime.UtcNow < drsDeadline)
                    {
                        if (TryApplyNvidiaNativePresent(ref drsWriteFailures))
                        {
                            drsDone = true;
                            break;
                        }
                        if (_stopEvent.WaitOne(500))
                        {
                            interruptedByStop = true;
                            break;
                        }
                    }
                }

                // 仅当全部任务已完成或已等满超时后才自删；若在 PnP 完成前因提前关机/重启被中断，保留服务以便下次启动继续执行。
                if ((metaDone && drsDone) || !interruptedByStop)
                    shouldCleanup = true;
            }
        }
        catch
        {
            if (!_stopping)
                shouldCleanup = true;
        }
        finally
        {
            if (shouldCleanup)
                CleanupSelf(dataPath, exePath);
            if (!_stopping)
            {
                try { Stop(); } catch { }
            }
        }
    }

    private static List<SpecEntry> ReadSpecs(string dataPath, out bool applyNvidiaNativePresent)
    {
        applyNvidiaNativePresent = false;
        List<SpecEntry> list = new List<SpecEntry>();
        if (!File.Exists(dataPath)) return list;
        string[] lines = File.ReadAllLines(dataPath, Encoding.UTF8);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Trim().Equals(""@NVDRS_PRESENT_NATIVE"", StringComparison.OrdinalIgnoreCase))
            {
                applyNvidiaNativePresent = true;
                continue;
            }
            string[] parts = line.Split('\t');
            if (parts.Length < 4) continue;
            Guid guid;
            if (!Guid.TryParse(parts[0].Trim(), out guid)) continue;
            byte[] dateBytes;
            try { dateBytes = Convert.FromBase64String(parts[2].Trim()); }
            catch { continue; }
            if (dateBytes == null || dateBytes.Length != 8) continue;
            string drvDate = parts[1].Trim();
            string drvVer = parts[3].Trim();
            if (drvDate.Length == 0 || drvVer.Length == 0) continue;
            SpecEntry entry = new SpecEntry();
            entry.ChannelGuid = guid;
            entry.ExpectedSerial = BitConverter.ToUInt32(guid.ToByteArray(), 0);
            entry.DriverDate = drvDate;
            entry.DateBytes = dateBytes;
            entry.DriverVersion = drvVer;
            entry.DeviceDescription = parts.Length >= 5 ? parts[4].Trim() : string.Empty;
            list.Add(entry);
        }
        return list;
    }

    private static T GetNvApiFn<T>(D_NvApiQueryInterface qi, uint id) where T : class
    {
        IntPtr p = qi(id);
        if (p == IntPtr.Zero) return null;
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }

    /// <summary>
    /// 通过 NVIDIA 官方 nvapi64.dll 将全局基础配置中的 Vulkan/OpenGL present method (0x20D690F8)
    /// 设为 1 (Prefer native)，规避 GPU-PV 下默认 Auto (DXGI Layered Swapchain) 导致的帧截断黑影与卡顿。
    /// 若用户已显式自定义该项 (rc == 0 且 isCurrentPredefined == 0)，则完全保留用户配置。
    /// 返回 true 表示已完成或无需重试，返回 false 表示驱动尚未就绪需稍后重试。
    /// </summary>
    private static bool TryApplyNvidiaNativePresent(ref int writeFailures)
    {
        if (IntPtr.Size != 8) return true;
        IntPtr hMod = LoadLibraryExW(""nvapi64.dll"", IntPtr.Zero, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (hMod == IntPtr.Zero) return false;
        try
        {
            IntPtr pQi = GetProcAddress(hMod, ""nvapi_QueryInterface"");
            if (pQi == IntPtr.Zero) return true;
            D_NvApiQueryInterface qi = Marshal.GetDelegateForFunctionPointer(pQi, typeof(D_NvApiQueryInterface)) as D_NvApiQueryInterface;
            if (qi == null) return true;

            D_NvApiInit init = GetNvApiFn<D_NvApiInit>(qi, 0x0150E828u);
            D_NvApiDrsCreateSession create = GetNvApiFn<D_NvApiDrsCreateSession>(qi, 0x0694D52Eu);
            D_NvApiDrsDestroySession destroy = GetNvApiFn<D_NvApiDrsDestroySession>(qi, 0xDAD9CFF8u);
            D_NvApiDrsLoadSettings load = GetNvApiFn<D_NvApiDrsLoadSettings>(qi, 0x375DBD6Bu);
            D_NvApiDrsSaveSettings save = GetNvApiFn<D_NvApiDrsSaveSettings>(qi, 0xFCBC7E14u);
            D_NvApiDrsGetBaseProfile getBase = GetNvApiFn<D_NvApiDrsGetBaseProfile>(qi, 0xDA8466A0u);
            D_NvApiDrsGetSetting getSet = GetNvApiFn<D_NvApiDrsGetSetting>(qi, 0x73BF8338u);
            D_NvApiDrsSetSetting setSet = GetNvApiFn<D_NvApiDrsSetSetting>(qi, 0x577DD202u);
            if (init == null || create == null || destroy == null || load == null ||
                save == null || getBase == null || getSet == null || setSet == null)
            {
                return true;
            }

            if (init() != 0) return false;
            IntPtr hSession;
            if (create(out hSession) != 0 || hSession == IntPtr.Zero) return false;
            try
            {
                if (load(hSession) != 0) return false;
                IntPtr hBase;
                if (getBase(hSession, out hBase) != 0 || hBase == IntPtr.Zero) return true;

                uint ver = (uint)Marshal.SizeOf(typeof(NVDRS_SETTING)) | (1u << 16);
                NVDRS_SETTING existing = new NVDRS_SETTING();
                existing.version = ver;
                existing.predefinedUnion = new byte[4100];
                existing.currentUnion = new byte[4100];
                int gs = getSet(hSession, hBase, NVDRS_OGL_DX_PRESENT_ID, ref existing);
                if (gs == 0 && existing.isCurrentPredefined == 0)
                {
                    // 已有用户显式配置，不覆盖，但仍确保 Drs 目录与文件对非提权进程可读可锁。
                    EnsureDrsDirectoryPermissions();
                    return true;
                }
                if (gs != NVAPI_SETTING_NOT_FOUND && gs != 0)
                {
                    return true;
                }

                NVDRS_SETTING updated = new NVDRS_SETTING();
                updated.version = ver;
                updated.settingId = NVDRS_OGL_DX_PRESENT_ID;
                updated.settingType = 0u; // NVDRS_DWORD_TYPE
                updated.predefinedUnion = new byte[4100];
                updated.currentUnion = new byte[4100];
                Array.Copy(BitConverter.GetBytes(NVDRS_PRESENT_PREFER_NATIVE), updated.currentUnion, 4);
                if (setSet(hSession, hBase, ref updated) == 0 && save(hSession) == 0)
                {
                    EnsureDrsDirectoryPermissions();
                    return true;
                }
                writeFailures++;
                return writeFailures >= 6;
            }
            finally
            {
                destroy(hSession);
            }
        }
        catch
        {
            return true;
        }
        finally
        {
            FreeLibrary(hMod);
        }
    }

    private static void EnsureDrsDirectoryPermissions()
    {
        try
        {
            string basePath = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrEmpty(basePath))
                basePath = @""C:\ProgramData"";
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey drsKey = hklm.OpenSubKey(@""SOFTWARE\NVIDIA Corporation\Global\DrsPath"", false))
                {
                    string configured = drsKey != null ? drsKey.GetValue(""NVDRS_PATH"") as string : null;
                    if (!string.IsNullOrWhiteSpace(configured))
                        basePath = configured.Trim();
                }
            }
            catch { }

            string drsDir = Path.Combine(basePath, @""NVIDIA Corporation\Drs"");
            if (!Directory.Exists(drsDir))
                return;
            if ((File.GetAttributes(drsDir) & FileAttributes.ReparsePoint) != 0)
                return;

            SecurityIdentifier[] sids = new SecurityIdentifier[]
            {
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                new SecurityIdentifier(""S-1-15-2-1"")
            };

            DirectoryInfo dirInfo = new DirectoryInfo(drsDir);
            DirectorySecurity dirAcl = dirInfo.GetAccessControl(AccessControlSections.Access);
            for (int i = 0; i < sids.Length; i++)
            {
                dirAcl.AddAccessRule(new FileSystemAccessRule(
                    sids[i],
                    FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
            }
            dirInfo.SetAccessControl(dirAcl);

            string[] files = Directory.GetFiles(drsDir);
            for (int f = 0; f < files.Length; f++)
            {
                try
                {
                    if ((File.GetAttributes(files[f]) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    FileInfo fi = new FileInfo(files[f]);
                    FileSecurity fileAcl = fi.GetAccessControl(AccessControlSections.Access);
                    for (int i = 0; i < sids.Length; i++)
                    {
                        fileAcl.AddAccessRule(new FileSystemAccessRule(
                            sids[i],
                            FileSystemRights.Modify,
                            AccessControlType.Allow));
                    }
                    fi.SetAccessControl(fileAcl);
                }
                catch { }
            }
        }
        catch { }
    }

    private static ResolvedTarget TryResolveTarget(SpecEntry spec)
    {
        using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            using (RegistryKey vmbusRoot = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Enum\VMBUS\{44c4f61d-4444-4400-9d52-802e27ede19f}"", false))
            {
                if (vmbusRoot == null) return null;
                string braced = spec.ChannelGuid.ToString(""B"");
                string bare = spec.ChannelGuid.ToString(""D"");
                string matchedVmbusChild = null;
                string[] vNames = vmbusRoot.GetSubKeyNames();
                for (int i = 0; i < vNames.Length; i++)
                {
                    string n = vNames[i];
                    if (n.Equals(braced, StringComparison.OrdinalIgnoreCase) ||
                        n.Equals(bare, StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(""&"" + braced, StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(""&"" + bare, StringComparison.OrdinalIgnoreCase))
                    {
                        if (matchedVmbusChild != null) return null;
                        matchedVmbusChild = n;
                    }
                }
                if (matchedVmbusChild == null) return null;

                string prefix;
                using (RegistryKey vNode = vmbusRoot.OpenSubKey(matchedVmbusChild, false))
                {
                    if (vNode == null) return null;
                    prefix = vNode.GetValue(""ParentIdPrefix"") as string;
                }
                if (string.IsNullOrWhiteSpace(prefix)) return null;
                prefix = prefix.Trim();

                using (RegistryKey pciRoot = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Enum\PCI"", false))
                {
                    if (pciRoot == null) return null;
                    string matchedDev = null;
                    string matchedInst = null;
                    string matchedDrv = null;
                    string[] devNames = pciRoot.GetSubKeyNames();
                    for (int d = 0; d < devNames.Length; d++)
                    {
                        string devName = devNames[d];
                        if (!devName.StartsWith(""VEN_1414&DEV_008E"", StringComparison.OrdinalIgnoreCase))
                            continue;
                        using (RegistryKey devKey = pciRoot.OpenSubKey(devName, false))
                        {
                            if (devKey == null) continue;
                            string[] instNames = devKey.GetSubKeyNames();
                            for (int k = 0; k < instNames.Length; k++)
                            {
                                string instName = instNames[k];
                                if (!instName.Equals(prefix + ""&0"", StringComparison.OrdinalIgnoreCase) &&
                                    !instName.StartsWith(prefix + ""&"", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                using (RegistryKey instKey = devKey.OpenSubKey(instName, false))
                                {
                                    if (instKey == null) continue;
                                    string loc = instKey.GetValue(""LocationInformation"") as string;
                                    uint serial;
                                    if (TryParseVpciSerial(loc, out serial) && serial != spec.ExpectedSerial)
                                        continue;
                                    if (matchedInst != null) return null;
                                    matchedDev = devName;
                                    matchedInst = instName;
                                    matchedDrv = instKey.GetValue(""Driver"") as string;
                                }
                            }
                        }
                    }

                    if (matchedDev == null || matchedInst == null || string.IsNullOrWhiteSpace(matchedDrv))
                        return null;
                    matchedDrv = matchedDrv.Trim();
                    if (!IsValidDisplayDriverRelPath(matchedDrv))
                        return null;

                    using (RegistryKey clsKey = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Control\Class\"" + matchedDrv, false))
                    {
                        if (clsKey == null) return null;
                        string infPath = clsKey.GetValue(""InfPath"") as string;
                        if (infPath == null || !infPath.Equals(""vrd.inf"", StringComparison.OrdinalIgnoreCase))
                            return null;
                        if (clsKey.GetValue(""DriverVersion"") == null)
                            return null;
                    }

                    string instanceId = @""PCI\"" + matchedDev + ""\\"" + matchedInst;
                    string instanceKey = @""SYSTEM\CurrentControlSet\Enum\"" + instanceId;
                    string propBase = instanceKey + @""\Properties\{a8b865dd-2e3d-4094-ad97-e593a70c75d6}"";
                    if (!HasRawValue(propBase + ""\\0002"", string.Empty) ||
                        !HasRawValue(propBase + ""\\0003"", string.Empty))
                        return null;

                    ResolvedTarget target = new ResolvedTarget();
                    target.Spec = spec;
                    target.DriverRelPath = matchedDrv;
                    target.InstanceKeyPath = instanceKey;
                    target.DeviceInstanceId = instanceId;
                    target.PropertiesBaseKey = propBase;
                    return target;
                }
            }
        }
    }

    private static bool TryParseVpciSerial(string locationInfo, out uint serial)
    {
        serial = 0;
        if (string.IsNullOrWhiteSpace(locationInfo)) return false;
        const string marker = ""Serial "";
        int idx = locationInfo.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        int start = idx + marker.Length;
        while (start < locationInfo.Length && locationInfo[start] == ' ') start++;
        int end = start;
        while (end < locationInfo.Length && char.IsDigit(locationInfo[end])) end++;
        if (end <= start) return false;
        return uint.TryParse(locationInfo.Substring(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out serial);
    }

    private static bool IsValidDisplayDriverRelPath(string drv)
    {
        const string prefix = ""{4d36e968-e325-11ce-bfc1-08002be10318}\\"";
        if (drv.Length != prefix.Length + 4 || !drv.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        for (int i = prefix.Length; i < drv.Length; i++)
        {
            if (!char.IsDigit(drv[i])) return false;
        }
        return true;
    }

    private static bool IsLegacyGpuNameGuest()
    {
        try
        {
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey cv = hklm.OpenSubKey(@""SOFTWARE\Microsoft\Windows NT\CurrentVersion"", false))
            {
                string raw = cv != null ? cv.GetValue(""CurrentBuildNumber"") as string : null;
                int build;
                return !string.IsNullOrWhiteSpace(raw) &&
                    int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out build) &&
                    build > 0 && build < NATIVE_GPU_NAME_MIN_BUILD;
            }
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyResolvedTargets(List<ResolvedTarget> resolved, bool applyLegacyDeviceName, Dictionary<string, bool> devicesToRestart)
    {
        Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < resolved.Count; i++)
        {
            string k = resolved[i].DriverRelPath;
            int c;
            counts[k] = counts.TryGetValue(k, out c) ? c + 1 : 1;
        }

        using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            for (int i = 0; i < resolved.Count; i++)
            {
                ResolvedTarget item = resolved[i];
                if (counts[item.DriverRelPath] != 1) continue;
                using (RegistryKey clsKey = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Control\Class\"" + item.DriverRelPath, true))
                {
                    if (clsKey == null) continue;
                    clsKey.SetValue(""DriverDate"", item.Spec.DriverDate, RegistryValueKind.String);
                    clsKey.SetValue(""DriverDateData"", item.Spec.DateBytes, RegistryValueKind.Binary);
                    clsKey.SetValue(""DriverVersion"", item.Spec.DriverVersion, RegistryValueKind.String);
                }
                WriteRawValue(item.PropertiesBaseKey + ""\\0002"", string.Empty, DEVPROP_TYPE_FILETIME, item.Spec.DateBytes);
                byte[] verBytes = Encoding.Unicode.GetBytes(item.Spec.DriverVersion + ""\0"");
                WriteRawValue(item.PropertiesBaseKey + ""\\0003"", string.Empty, DEVPROP_TYPE_STRING, verBytes);

                if (applyLegacyDeviceName && !string.IsNullOrEmpty(item.Spec.DeviceDescription) && !string.IsNullOrEmpty(item.InstanceKeyPath))
                {
                    string existingDesc = null;
                    using (RegistryKey instRead = hklm.OpenSubKey(item.InstanceKeyPath, false))
                    {
                        if (instRead != null)
                            existingDesc = instRead.GetValue(""DeviceDesc"") as string;
                    }
                    byte[] descBytes = Encoding.Unicode.GetBytes(item.Spec.DeviceDescription + ""\0"");
                    int descRc = WriteRawValue(item.InstanceKeyPath, ""DeviceDesc"", REG_SZ, descBytes);
                    WriteRawValue(item.InstanceKeyPath, ""FriendlyName"", REG_SZ, descBytes);
                    if (descRc == 0 && !string.Equals(existingDesc, item.Spec.DeviceDescription, StringComparison.Ordinal))
                        devicesToRestart[item.DeviceInstanceId] = true;
                }
            }
        }
    }

    private static void TryRestartDeviceInstance(string deviceInstanceId)
    {
        if (string.IsNullOrEmpty(deviceInstanceId)) return;
        IntPtr hDevInfo = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1)) return;
        try
        {
            SP_DEVINFO_DATA devData = new SP_DEVINFO_DATA();
            devData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
            if (!SetupDiOpenDeviceInfoW(hDevInfo, deviceInstanceId, IntPtr.Zero, 0u, ref devData))
                return;

            SP_PROPCHANGE_PARAMS propChange = new SP_PROPCHANGE_PARAMS();
            propChange.ClassInstallHeader.cbSize = (uint)Marshal.SizeOf(typeof(SP_CLASSINSTALL_HEADER));
            propChange.ClassInstallHeader.InstallFunction = DIF_PROPERTYCHANGE;
            propChange.StateChange = DICS_PROPCHANGE;
            propChange.Scope = DICS_FLAG_GLOBAL;
            propChange.HwProfile = 0u;

            if (SetupDiSetClassInstallParamsW(hDevInfo, ref devData, ref propChange, (uint)Marshal.SizeOf(typeof(SP_PROPCHANGE_PARAMS))))
                SetupDiCallClassInstaller(DIF_PROPERTYCHANGE, hDevInfo, ref devData);
        }
        catch { }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDevInfo);
        }
    }

    private static void EnablePrivileges()
    {
        IntPtr tok;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out tok))
            return;
        try
        {
            string[] names = new string[] { ""SeBackupPrivilege"", ""SeRestorePrivilege"" };
            for (int i = 0; i < names.Length; i++)
            {
                long luid;
                if (LookupPrivilegeValueW(null, names[i], out luid))
                {
                    TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                    tp.PrivilegeCount = 1;
                    tp.Privilege = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                    AdjustTokenPrivileges(tok, false, ref tp, 0u, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
        finally { CloseHandle(tok); }
    }

    private static bool HasRawValue(string subKey, string valueName)
    {
        IntPtr key;
        int err = RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, REG_OPTION_BACKUP_RESTORE, KEY_READ_64, out key);
        if (err != 0) err = RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0u, KEY_READ_64, out key);
        if (err != 0) return false;
        try
        {
            uint t;
            uint cb = 0;
            int q = RegQueryValueExW(key, valueName, 0, out t, IntPtr.Zero, ref cb);
            return q == 0 || q == 234;
        }
        finally { RegCloseKey(key); }
    }

    private static int WriteRawValue(string subKey, string valueName, uint valueType, byte[] data)
    {
        IntPtr key;
        uint disp;
        int err = RegCreateKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, null, REG_OPTION_BACKUP_RESTORE, KEY_WRITE_64, IntPtr.Zero, out key, out disp);
        if (err != 0) err = RegCreateKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, null, 0u, KEY_WRITE_64, IntPtr.Zero, out key, out disp);
        if (err != 0) return err;
        try { return RegSetValueExW(key, valueName, 0, valueType, data, (uint)data.Length); }
        finally { RegCloseKey(key); }
    }

    private static void CleanupSelf(string dataPath, string exePath)
    {
        try { if (File.Exists(dataPath)) File.Delete(dataPath); } catch { }
        try
        {
            string legacyPs1 = Path.Combine(Path.GetDirectoryName(exePath) ?? string.Empty, "".exhyperv-vgpu-meta-once.ps1"");
            if (File.Exists(legacyPs1)) File.Delete(legacyPs1);
        }
        catch { }
        try
        {
            string legacyDir = Path.Combine(Environment.SystemDirectory, ""HostDriverStore"");
            string[] legacyNames = new string[]
            {
                "".exhyperv-vgpu-meta-once.exe"",
                "".exhyperv-vgpu-meta-once.dat"",
                "".exhyperv-vgpu-meta-once.ps1""
            };
            for (int i = 0; i < legacyNames.Length; i++)
            {
                string legacyPath = Path.Combine(legacyDir, legacyNames[i]);
                if (!legacyPath.Equals(exePath, StringComparison.OrdinalIgnoreCase) && File.Exists(legacyPath))
                    File.Delete(legacyPath);
            }
        }
        catch { }

        bool deletedViaScm = false;
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm != IntPtr.Zero)
        {
            try
            {
                IntPtr svc = OpenServiceW(scm, ""ExHyperVVgpuMetaOnce"", SERVICE_DELETE_ACCESS);
                if (svc != IntPtr.Zero)
                {
                    try { deletedViaScm = DeleteService(svc); }
                    finally { CloseServiceHandle(svc); }
                }
            }
            finally { CloseServiceHandle(scm); }
        }

        if (!deletedViaScm)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (RegistryKey services = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Services"", true))
                    {
                        if (services != null) services.DeleteSubKeyTree(""ExHyperVVgpuMetaOnce"", false);
                    }
                }
            }
            catch { }
        }

        try { MoveFileExW(exePath, null, MOVEFILE_DELAY_UNTIL_REBOOT); } catch { }
        try
        {
            string cmdExe = Path.Combine(Environment.SystemDirectory, ""cmd.exe"");
            string exeDir = (Path.GetDirectoryName(exePath) ?? string.Empty).TrimEnd('\\');
            bool isTempExHyperVDir = exeDir.EndsWith(@""\Temp\ExHyperV"", StringComparison.OrdinalIgnoreCase);
            string cmdArgs = ""/d /c ping -n 2 127.0.0.1 >nul & del /f /q \"""" + exePath + ""\"" >nul 2>&1"";
            if (isTempExHyperVDir)
                cmdArgs += "" & rd \"""" + exeDir + ""\"" >nul 2>&1"";
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = cmdExe;
            psi.Arguments = cmdArgs;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }
        catch { }
    }
}
";
    }
}
