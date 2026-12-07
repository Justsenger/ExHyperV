using System.Collections.Frozen;
using System.IO;
using System.Text.RegularExpressions;


namespace ExHyperV.Tools
{
    /// <summary>从 Core 内嵌 pci.ids 数据读取 PCI 厂商名称；解析结果在进程内静态缓存并线程安全复用。</summary>
    internal class PciIds
    {

        private const string ResourceName = "ExHyperV.Assets.pci.ids";
        private static readonly Regex VendorRegex = new Regex(@"^([0-9a-f]{4})\s+(.+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex VenIdRegex = new Regex(@"VEN_([0-9A-F]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SubsysVendorRegex = new Regex(@"SUBSYS_[0-9A-F]{4}([0-9A-F]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly SemaphoreSlim SharedInitLock = new(1, 1);
        private static FrozenDictionary<string, string>? _sharedVendorDatabase;
        // 字段处初始化：未调用 EnsureInitializedAsync 前若尚无共享缓存，查询仅回退 Windows 厂商或 Unknown，不抛 NRE。
        private IReadOnlyDictionary<string, string> _vendorDatabase = FrozenDictionary<string, string>.Empty;
        private bool _isInitialized;

        /// <summary>创建 PCI 厂商解析器；若进程内共享数据库已就绪则直接复用。</summary>
        public PciIds()
        {
            var cached = Volatile.Read(ref _sharedVendorDatabase);
            if (cached != null)
            {
                _vendorDatabase = cached;
                _isInitialized = true;
            }
        }

        /// <summary>按需加载内嵌 PCI 厂商数据库，完成后在进程内静态缓存复用。</summary>
        /// <remarks>资源缺失抛出 FileNotFoundException；支持并发初始化，不缓存失败结果。</remarks>
        public async Task EnsureInitializedAsync()
        {
            if (_isInitialized) return;

            var cached = Volatile.Read(ref _sharedVendorDatabase);
            if (cached != null)
            {
                _vendorDatabase = cached;
                _isInitialized = true;
                return;
            }

            await SharedInitLock.WaitAsync().ConfigureAwait(false);
            try
            {
                cached = Volatile.Read(ref _sharedVendorDatabase);
                if (cached == null)
                {
                    var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var resourceInfo = typeof(PciIds).Assembly.GetManifestResourceStream(ResourceName)
                        ?? throw new FileNotFoundException(Properties.Resources.Error_EmbeddedWpfResourceNotFound, ResourceName);

                    using (var stream = resourceInfo)
                    using (var reader = new StreamReader(stream))
                    {
                        string? line;
                        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#') || line.StartsWith('\t')) continue;
                            Match match = VendorRegex.Match(line);
                            if (match.Success)
                            {
                                string vendorId = match.Groups[1].Value.ToLowerInvariant();
                                string vendorName = match.Groups[2].Value.Trim();
                                int commentIndex = vendorName.IndexOf(" (", StringComparison.Ordinal);
                                if (commentIndex > 0)
                                    vendorName = vendorName.Substring(0, commentIndex);
                                parsed.TryAdd(vendorId, vendorName);
                            }
                        }
                    }

                    cached = parsed.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
                    Volatile.Write(ref _sharedVendorDatabase, cached);
                }

                _vendorDatabase = cached;
                _isInitialized = true;
            }
            finally
            {
                SharedInitLock.Release();
            }
        }
        /// <summary>对 PCI 设备优先匹配子系统厂商，其次匹配 VEN；其他总线使用 Windows 厂商说明。</summary>
        /// <remarks>查询不会自行加载数据库，应先 await EnsureInitializedAsync。</remarks>
        /// <returns>识别的厂商名称，或 Windows 厂商回退；都不可用时为 Unknown。</returns>
        /// <param name="instanceId">完整 PnP 设备实例 ID。</param>
        /// <param name="windowsManufacturer">Windows 已提供的制造商说明，可为 null。</param>
        public string GetVendorFromInstanceId(string instanceId, string? windowsManufacturer = null)
        {
            if (string.IsNullOrWhiteSpace(instanceId) || !instanceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(windowsManufacturer) ? "Unknown" : windowsManufacturer.Trim();

            var venMatch = VenIdRegex.Match(instanceId);
            string? vid = venMatch.Success ? venMatch.Groups[1].Value.ToLowerInvariant() : null;

            var subsysMatch = SubsysVendorRegex.Match(instanceId);
            if (subsysMatch.Success)
            {
                string svid = subsysMatch.Groups[1].Value.ToLowerInvariant();
                if (svid != "0000" && svid != "ffff"
                    && _vendorDatabase.TryGetValue(svid, out var subsysVendor))
                    return subsysVendor;
            }

            if (vid != null && _vendorDatabase.TryGetValue(vid, out var vendorName))
                return vendorName;

            return string.IsNullOrWhiteSpace(windowsManufacturer) ? "Unknown" : windowsManufacturer.Trim();
        }

        /// <summary>对 PCI 设备直接匹配主芯片 VEN 厂商，不采用子系统板卡厂商。</summary>
        internal string GetChipVendorFromInstanceId(string instanceId, string? windowsManufacturer = null)
        {
            if (!string.IsNullOrWhiteSpace(instanceId) &&
                instanceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
            {
                var venMatch = VenIdRegex.Match(instanceId);
                if (venMatch.Success)
                {
                    string vid = venMatch.Groups[1].Value.ToLowerInvariant();
                    if (_vendorDatabase.TryGetValue(vid, out var chipVendor))
                        return chipVendor;
                }
            }

            if (!string.IsNullOrWhiteSpace(windowsManufacturer))
                return windowsManufacturer.Trim();

            if (!string.IsNullOrWhiteSpace(instanceId) &&
                (instanceId.Contains("QCOM", StringComparison.OrdinalIgnoreCase) ||
                 instanceId.Contains("4D4F4351", StringComparison.OrdinalIgnoreCase)))
            {
                return "Qualcomm";
            }

            return "Unknown";
        }
    }
}
