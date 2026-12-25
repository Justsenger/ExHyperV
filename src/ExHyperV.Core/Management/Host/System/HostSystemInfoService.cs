using System.Diagnostics;
using ExHyperV.Tools;
using System.Runtime.InteropServices;
using System.Management;

namespace ExHyperV.Services
{
    /// <summary>读取用于显示的宿主系统概况，并在进程内缓存首次查询任务。</summary>
    public static class HostSystemInfoService
    {
        private static readonly Lazy<Task<SystemInfo>> CachedSystemInfo =
            new(() => Task.Run(GetSystemInfo));

        /// <summary>宿主基本信息汇总，包含系统名称与构建号、系统位数、处理器型号说明和内存容量文本。</summary>
        /// <param name="Caption">操作系统名称及构建号，例如 Windows 11 Pro (Build 26100)。</param>
        /// <param name="OSArchitecture">操作系统的位数文本，例如 64 位。处理器指令集见 HostProcessorPlatformService.GetArchitecture。</param>
        /// <param name="CpuModel">处理器型号的显示文本；可能附带频率，多处理器时还附带数量。</param>
        /// <param name="MemCap">已安装物理内存的容量文本，按 1,073,741,824 字节换算，标签为 GB。</param>
        public record SystemInfo(
            string Caption,
            string OSArchitecture,
            string CpuModel,
            string MemCap);

        private static readonly Lazy<Task<string>> CachedProcessorDisplayName =
            new(() => Task.Run(GetProcessorDisplayName));

        private static readonly Lazy<Task<string>> CachedMemoryDisplaySpec =
            new(() => Task.Run(GetMemoryDisplaySpec));

        /// <summary>一次读取系统名称与构建号、系统位数、处理器型号说明和已安装物理内存容量。</summary>
        /// <returns>包含四项显示文本的基本信息汇总，对应 Caption、OSArchitecture、CpuModel 和 MemCap。</returns>
        /// <remarks>首次调用执行实际查询，后续调用复用进程内缓存。各项不可用时返回 N/A 等回退文本，首次回退结果也会被缓存。</remarks>
        public static Task<SystemInfo> GetSystemInfoAsync() => CachedSystemInfo.Value;

        /// <summary>一次读取并格式化宿主物理处理器型号，合并同型号数量并在异构多路时分行展示。</summary>
        /// <returns>格式化后的宿主物理处理器型号显示文本；不可用时返回回退文本。</returns>
        public static Task<string> GetProcessorDisplayNameAsync() => CachedProcessorDisplayName.Value;

        /// <summary>读取并汇总宿主物理内存池的统一硬件规格（代际与实际运行频率），避免混插场景展示杂乱料号。</summary>
        /// <returns>格式化后的内存规格文本（如 LPDDR5 8448 MT/s 或 DDR5 5600 MT/s）；不可用时返回空字符串。</returns>
        public static Task<string> GetMemoryDisplaySpecAsync() => CachedMemoryDisplaySpec.Value;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MemoryStatusEx
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

        /// <summary>单个物理 NUMA 节点的实时可用与总物理内存容量（MiB）。</summary>
        /// <param name="NodeIndex">NUMA 节点编号，从 0 开始。</param>
        /// <param name="AvailableMiB">该节点当前可用物理内存（MiB）。</param>
        /// <param name="TotalMiB">该节点物理内存总容量（MiB）。</param>
        public sealed record HostMemoryNodeUsage(int NodeIndex, long AvailableMiB, long TotalMiB);

        /// <summary>运行中虚拟机的首选 NUMA 节点与远端跨节点分配页快照。</summary>
        /// <param name="PreferredNodeIndex">虚拟机首选本地物理 NUMA 节点编号。</param>
        /// <param name="PhysicalPagesAllocated">虚拟机当前已分配物理内存页数（每页通常为 4 KiB）。</param>
        /// <param name="RemotePhysicalPages">分配在非首选 NUMA 节点上的跨节点物理内存页数。</param>
        public sealed record VmMemoryNodePlacement(int PreferredNodeIndex, long PhysicalPagesAllocated, long RemotePhysicalPages);

        /// <summary>读取宿主可用和总物理内存（MiB），采样失败时返回 null。</summary>
        /// <returns>可用及总物理内存（MiB），读取失败时为 null。</returns>
        public static (long AvailableMiB, long TotalMiB)? TryReadHostMemoryMiB()
        {
            try
            {
                var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
                    return null;

                const ulong mib = 1024UL * 1024UL;
                return ((long)(status.ullAvailPhys / mib), (long)(status.ullTotalPhys / mib));
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("HostMemoryProbeFailed", TraceEventType.Verbose, error: ex);
                return null;
            }
        }

        /// <summary>按 NUMA 节点读取宿主可用及总物理内存（MiB）；单节点或缺少节点计数器时回退为单节点全体物理内存。</summary>
        /// <returns>按节点编号升序排列的 NUMA 内存列表；无法采集宿主内存时返回空列表。</returns>
        public static IReadOnlyList<HostMemoryNodeUsage> TryReadHostMemoryNodes()
        {
            try
            {
                if (System.Diagnostics.PerformanceCounterCategory.Exists("NUMA Node Memory"))
                {
                    var cat = new System.Diagnostics.PerformanceCounterCategory("NUMA Node Memory");
                    var data = cat.ReadCategory();
                    if (data["Total MBytes"] is System.Diagnostics.InstanceDataCollection totals
                        && data["Available MBytes"] is System.Diagnostics.InstanceDataCollection avails)
                    {
                        var nodes = new List<HostMemoryNodeUsage>();
                        foreach (System.Collections.DictionaryEntry entry in totals)
                        {
                            if (entry.Key is not string name || !int.TryParse(name, out int nodeIdx) || nodeIdx < 0)
                                continue;
                            if (entry.Value is not System.Diagnostics.InstanceData totalData || totalData.RawValue <= 0)
                                continue;
                            long avail = avails[name]?.RawValue ?? 0L;
                            nodes.Add(new HostMemoryNodeUsage(nodeIdx, Math.Clamp(avail, 0, totalData.RawValue), totalData.RawValue));
                        }
                        if (nodes.Count > 0)
                        {
                            nodes.Sort((a, b) => a.NodeIndex.CompareTo(b.NodeIndex));
                            return Array.AsReadOnly(nodes.ToArray());
                        }
                    }
                }
            }
            catch (Exception diagnosticError)
            {
                CoreDiagnostics.Report("HostNumaMemoryReadFailed", error: diagnosticError);
            }

            if (TryReadHostMemoryMiB() is { TotalMiB: > 0 } single)
                return [new HostMemoryNodeUsage(0, Math.Clamp(single.AvailableMiB, 0, single.TotalMiB), single.TotalMiB)];
            return [];
        }

        /// <summary>从 Hyper-V VM Vid Partition 计数器读取运行中虚拟机的首选 NUMA 节点与远端页数。</summary>
        /// <returns>以虚拟机名称（区分大小写不敏感）为键的节点分布字典；跳过重名或计数器不可用项。</returns>
        public static IReadOnlyDictionary<string, VmMemoryNodePlacement> TryReadVmMemoryNodePlacements()
        {
            var result = new Dictionary<string, VmMemoryNodePlacement>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!System.Diagnostics.PerformanceCounterCategory.Exists("Hyper-V VM Vid Partition"))
                    return result;
                var cat = new System.Diagnostics.PerformanceCounterCategory("Hyper-V VM Vid Partition");
                var data = cat.ReadCategory();
                if (data["Preferred NUMA Node Index"] is not System.Diagnostics.InstanceDataCollection prefCol)
                    return result;
                var allocCol = data["Physical Pages Allocated"] as System.Diagnostics.InstanceDataCollection;
                var remoteCol = data["Remote Physical Pages"] as System.Diagnostics.InstanceDataCollection;

                var names = new List<string>();
                foreach (System.Collections.DictionaryEntry entry in prefCol)
                {
                    if (entry.Key is string inst && !inst.Equals("_Total", StringComparison.OrdinalIgnoreCase))
                        names.Add(inst);
                }

                // 排除因同名前缀导致的 #k 歧义实例，不猜测跨重名 VM 的 NUMA 归属。
                var ambiguous = names.Where(n => n.Contains('#')).Select(n => n[..n.IndexOf('#')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string name in names)
                {
                    if (name.Contains('#') || ambiguous.Contains(name)) continue;
                    int preferred = prefCol[name] is { } p ? (int)Math.Max(0L, p.RawValue) : 0;
                    long allocPages = allocCol?[name] is { } a ? Math.Max(0L, a.RawValue) : 0L;
                    long remotePages = remoteCol?[name] is { } r ? Math.Max(0L, r.RawValue) : 0L;
                    result[name] = new VmMemoryNodePlacement(preferred, allocPages, remotePages);
                }
            }
            catch (Exception diagnosticError)
            {
                CoreDiagnostics.Report("VmNumaPlacementReadFailed", error: diagnosticError);
            }
            return result;
        }

        private static SystemInfo GetSystemInfo()
        {
            string osCaption = "N/A";
            string osArch = "N/A";
            string cpuInfo = "N/A";
            string memoryInfo = "N/A GB";

            // OS 信息
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Caption, OSArchitecture, Version FROM Win32_OperatingSystem");
                foreach (ManagementObject obj in searcher.Get())
                {
                    osCaption = obj["Caption"]?.ToString()?.Replace("Microsoft ", "") ?? "N/A";
                    osArch = obj["OSArchitecture"]?.ToString() ?? "N/A";
                    string version = obj["Version"]?.ToString() ?? "";
                    string build = version.Split('.').LastOrDefault() ?? "";
                    if (!string.IsNullOrEmpty(build))
                        osCaption = $"{osCaption} (Build {build})";
                    break;
                }
            }
            catch (Exception diagnosticError) { CoreDiagnostics.Report("OsInfoReadFailed", error: diagnosticError); }

            // CPU 信息
            string registryCpu = ReadRegistryProcessorDisplayName();
            try
            {
                var cpus = new List<(string Name, double SpeedGHz)>();
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, MaxClockSpeed FROM Win32_Processor");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(name)) name = registryCpu;
                    double speedGHz = 0;
                    if (obj["MaxClockSpeed"] != null &&
                        double.TryParse(obj["MaxClockSpeed"]?.ToString(),
                            System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out double mhz))
                        speedGHz = Math.Round(mhz / 1000, 2);
                    if (!string.IsNullOrEmpty(name))
                        cpus.Add((name, speedGHz));
                }

                if (cpus.Any())
                {
                    var (name, speed) = cpus.First();
                    string speedSuffix = (name.IndexOf("GHz", StringComparison.OrdinalIgnoreCase) == -1 && speed > 0)
                        ? $" @ {speed.ToString(System.Globalization.CultureInfo.InvariantCulture)} GHz"
                        : "";
                    cpuInfo = cpus.Count > 1
                        ? $"{name}{speedSuffix} x{cpus.Count}"
                        : $"{name}{speedSuffix}";
                }
                else if (!string.IsNullOrEmpty(registryCpu))
                {
                    cpuInfo = registryCpu;
                }
            }
            catch (Exception diagnosticError)
            {
                CoreDiagnostics.Report("ProcessorInfoReadFailed", error: diagnosticError);
                if (!string.IsNullOrEmpty(registryCpu))
                    cpuInfo = registryCpu;
            }

            // 内存信息
            try
            {
                double totalGb = 0;
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Capacity FROM Win32_PhysicalMemory");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["Capacity"] != null &&
                        double.TryParse(obj["Capacity"]?.ToString(),
                            System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out double cap))
                        totalGb += cap / (1024 * 1024 * 1024);
                }
                if (totalGb > 0)
                    memoryInfo = $"{Math.Round(totalGb, 2).ToString(System.Globalization.CultureInfo.InvariantCulture)} GB";
            }
            catch (Exception diagnosticError) { CoreDiagnostics.Report("MemoryInfoReadFailed", error: diagnosticError); }

            return new SystemInfo(osCaption, osArch, cpuInfo, memoryInfo);
        }

        private static string GetProcessorDisplayName()
        {
            try
            {
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                var order = new List<string>();
                using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(name)) continue;
                    if (counts.TryGetValue(name, out int existing)) counts[name] = existing + 1;
                    else { counts[name] = 1; order.Add(name); }
                }
                if (order.Count == 0) return ReadRegistryProcessorDisplayName();
                if (order.Count == 1)
                {
                    string single = order[0];
                    int count = counts[single];
                    return count > 1 ? $"{single} × {count}" : single;
                }
                return string.Join(Environment.NewLine, order.Select(name => $"{name} × {counts[name]}"));
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("ProcessorNameQueryFailed", TraceEventType.Verbose, error: ex);
                return ReadRegistryProcessorDisplayName();
            }
        }

        private static string ReadRegistryProcessorDisplayName()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"HARDWARE\Description\System\CentralProcessor\0");
                return key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? string.Empty;
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("ProcessorNameRegistryReadFailed", TraceEventType.Verbose, error: ex);
                return string.Empty;
            }
        }

        private static string GetMemoryDisplaySpec()
        {
            try
            {
                var modules = new List<(uint? SmbiosType, uint? LegacyType, uint? ConfiguredSpeed, uint? RatedSpeed)>();
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Capacity, SMBIOSMemoryType, MemoryType, ConfiguredClockSpeed, Speed FROM Win32_PhysicalMemory");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["Capacity"] == null ||
                        !ulong.TryParse(obj["Capacity"]?.ToString(),
                            System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out ulong cap) ||
                        cap == 0)
                        continue;

                    modules.Add((
                        TryReadUInt(obj["SMBIOSMemoryType"]),
                        TryReadUInt(obj["MemoryType"]),
                        TryReadUInt(obj["ConfiguredClockSpeed"]),
                        TryReadUInt(obj["Speed"])));
                }
                return FormatMemoryDisplaySpec(modules);
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("MemoryModuleProbeFailed", TraceEventType.Verbose, error: ex);
                return string.Empty;
            }
        }

        internal static string FormatMemoryDisplaySpec(
            IEnumerable<(uint? SmbiosType, uint? LegacyType, uint? ConfiguredSpeed, uint? RatedSpeed)> modules)
        {
            var list = modules as IReadOnlyCollection<(uint? SmbiosType, uint? LegacyType, uint? ConfiguredSpeed, uint? RatedSpeed)>
                ?? modules.ToArray();
            if (list.Count == 0) return string.Empty;

            var gens = list
                .Select(m => ResolveMemoryGeneration(m.SmbiosType is > 0 ? m.SmbiosType.Value : (m.LegacyType ?? 0)))
                .Where(g => !string.IsNullOrEmpty(g))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            string? genText = gens.Length == 1 ? gens[0] : null;

            var configuredSpeeds = list.Where(m => m.ConfiguredSpeed is > 0).Select(m => m.ConfiguredSpeed!.Value).ToArray();
            var activeSpeeds = configuredSpeeds.Length > 0
                ? configuredSpeeds
                : list.Where(m => m.RatedSpeed is > 0).Select(m => m.RatedSpeed!.Value).ToArray();
            string? speedText = activeSpeeds.Length > 0 ? $"{activeSpeeds.Min()} MT/s" : null;

            return (genText, speedText) switch
            {
                ({ } g, { } s) => $"{g} {s}",
                ({ } g, null) => g,
                (null, { } s) => s,
                _ => string.Empty
            };
        }

        private static string? ResolveMemoryGeneration(uint code) => code switch
        {
            20 => "DDR",
            21 => "DDR2",
            22 => "DDR2 FB-DIMM",
            24 => "DDR3",
            26 => "DDR4",
            27 => "LPDDR",
            28 => "LPDDR2",
            29 => "LPDDR3",
            30 => "LPDDR4",
            34 => "DDR5",
            35 => "LPDDR5",
            _ => null
        };

        private static uint? TryReadUInt(object? raw)
        {
            if (raw == null) return null;
            return uint.TryParse(
                Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out uint val) ? val : null;
        }
    }
}
