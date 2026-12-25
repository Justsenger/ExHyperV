using ExHyperV.Tools;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace ExHyperV.Services
{
    public partial class VmGpuService
    {
        private static readonly Lazy<byte[]> VgpuMetaOnceServiceBinary = new(ReadVgpuMetaOnceServiceBinary);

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

            byte[] serviceBinary = binaryProvider?.Invoke() ?? VgpuMetaOnceServiceBinary.Value;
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

        internal static byte[] ReadVgpuMetaOnceServiceBinary()
        {
            using Stream service = typeof(VmGpuService).Assembly.GetManifestResourceStream("ExHyperV.VgpuMetaOnceService.exe")
                ?? throw new InvalidOperationException("Missing embedded GPU metadata service.");
            var binary = new byte[checked((int)service.Length)];
            service.ReadExactly(binary);
            return binary;
        }
    }
}
