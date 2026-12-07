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

        internal static void ScheduleVgpuMetadataOnce(
            GuestVolumeFiles volume,
            RegistryKey systemRoot,
            string mountKeyName,
            IReadOnlyList<GpuVgpuDriverMetadataSpec> metadata,
            int updatedSlots,
            Func<byte[]>? binaryProvider = null)
        {
            string activeControlSet = ResolveVerifiedActiveOfflineControlSet(systemRoot, mountKeyName);
            string hostDriverStoreDir = Path.Combine(volume.Root, "Windows", "System32", "HostDriverStore");
            string exePath = Path.Combine(hostDriverStoreDir, ".exhyperv-vgpu-meta-once.exe");
            string dataPath = Path.Combine(hostDriverStoreDir, ".exhyperv-vgpu-meta-once.dat");
            string legacyScriptPath = Path.Combine(hostDriverStoreDir, ".exhyperv-vgpu-meta-once.ps1");
            string servicePath = $@"{activeControlSet}\Services\ExHyperVVgpuMetaOnce";

            // 仅保留携带有效 VMBus PartitionChannelGuid 的条目，避免无通道 GUID 时白编译并注册空转服务。
            var validMetadata = metadata
                .Where(item => Guid.TryParse(item.PartitionChannelGuid?.Trim(), out Guid g) && g != Guid.Empty)
                .ToArray();

            if (validMetadata.Length == 0 || updatedSlots >= validMetadata.Length)
            {
                CleanupScheduledVgpuMetadataOnce(volume, systemRoot, mountKeyName, exePath, dataPath, legacyScriptPath);
                return;
            }

            try { volume.DeleteFileIfExists(legacyScriptPath); } catch { }

            byte[] serviceBinary = (binaryProvider ?? GetOrCompileVgpuMetaOnceServiceBinary)();
            byte[] dataBytes = new UTF8Encoding(false).GetBytes(SerializeVgpuMetadataDataLines(validMetadata));
            try
            {
                volume.WriteAllBytes(exePath, serviceBinary, readOnly: false);
                volume.WriteAllBytes(dataPath, dataBytes, readOnly: false);

                using RegistryKey service = SafeOfflineRegistry.CreateVerifiedSubKey(systemRoot, mountKeyName, servicePath);
                service.SetValue("Type", 0x10, RegistryValueKind.DWord);
                service.SetValue("Start", 2, RegistryValueKind.DWord);
                service.SetValue("ErrorControl", 0, RegistryValueKind.DWord);
                service.SetValue("ObjectName", "LocalSystem", RegistryValueKind.String);
                service.SetValue(
                    "ImagePath",
                    "\"%SystemRoot%\\System32\\HostDriverStore\\.exhyperv-vgpu-meta-once.exe\"",
                    RegistryValueKind.ExpandString);
            }
            catch
            {
                CleanupScheduledVgpuMetadataOnce(volume, systemRoot, mountKeyName, exePath, dataPath, legacyScriptPath);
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
            catch { }
            return "ControlSet001";
        }

        private static void CleanupScheduledVgpuMetadataOnce(
            GuestVolumeFiles volume,
            RegistryKey systemRoot,
            string mountKeyName,
            string exePath,
            string dataPath,
            string legacyScriptPath)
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
            try { volume.DeleteFileIfExists(exePath); } catch { }
            try { volume.DeleteFileIfExists(dataPath); } catch { }
            try { volume.DeleteFileIfExists(legacyScriptPath); } catch { }
        }

        private static string SerializeVgpuMetadataDataLines(IReadOnlyList<GpuVgpuDriverMetadataSpec> metadata)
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
                  .Append(driverVersion).Append("\r\n");
            }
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

            string tempDir = Path.Combine(Path.GetTempPath(), $"exhv-vgpu-once-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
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
}

internal sealed class ResolvedTarget
{
    public SpecEntry Spec;
    public string DriverRelPath;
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
    private const uint DEVPROP_TYPE_FILETIME = 0xFFFF0010u;
    private const uint DEVPROP_TYPE_STRING = 0xFFFF0012u;
    private const uint SC_MANAGER_CONNECT = 0x0001u;
    private const uint SERVICE_DELETE_ACCESS = 0x00010000u;
    private const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004u;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct LUID_AND_ATTRIBUTES { public long Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID_AND_ATTRIBUTES Privilege; }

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
            List<SpecEntry> specs = ReadSpecs(dataPath);
            if (specs.Count == 0)
            {
                shouldCleanup = true;
            }
            else
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(120);
                List<ResolvedTarget> resolved = new List<ResolvedTarget>();
                bool allReady = false;
                bool interruptedByStop = false;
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
                    ApplyResolvedTargets(resolved);
                    if (!_stopEvent.WaitOne(300))
                        ApplyResolvedTargets(resolved);
                }

                // 仅当全部通道已同步完成或已等满 120 秒超时后才自删；若在 PnP 完成前因提前关机/重启被中断，保留服务以便下次启动继续同步。
                if ((allReady && resolved.Count == specs.Count) || !interruptedByStop)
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

    private static List<SpecEntry> ReadSpecs(string dataPath)
    {
        List<SpecEntry> list = new List<SpecEntry>();
        if (!File.Exists(dataPath)) return list;
        string[] lines = File.ReadAllLines(dataPath, Encoding.UTF8);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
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
            list.Add(entry);
        }
        return list;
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

                    string propBase = @""SYSTEM\CurrentControlSet\Enum\PCI\"" + matchedDev + ""\\"" + matchedInst + @""\Properties\{a8b865dd-2e3d-4094-ad97-e593a70c75d6}"";
                    if (!HasRawValue(propBase + ""\\0002"", string.Empty) ||
                        !HasRawValue(propBase + ""\\0003"", string.Empty))
                        return null;

                    ResolvedTarget target = new ResolvedTarget();
                    target.Spec = spec;
                    target.DriverRelPath = matchedDrv;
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

    private static void ApplyResolvedTargets(List<ResolvedTarget> resolved)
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
            }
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
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = cmdExe;
            psi.Arguments = ""/d /c ping -n 2 127.0.0.1 >nul & del /f /q \"""" + exePath + ""\"" >nul 2>&1"";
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
