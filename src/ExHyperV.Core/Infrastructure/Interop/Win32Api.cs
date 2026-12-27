using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ExHyperV.Tools;

/// <summary>封装设备枚举、PnP 状态和离线注册表等 Windows 原生管理操作。</summary>
/// <remarks>修改设备或 HKLM hive 通常需要相应管理员权限。此层提供原生能力，调用方仍负责业务校验、目标身份、资源所有权和失败恢复。</remarks>
internal static class Win32Api
{
    internal static (bool Success, IReadOnlyList<string> ExtensionPackages, IReadOnlyList<string> SoftwareComponentPackages) ProbeGpuDriverDependencies(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return (false, Array.Empty<string>(), Array.Empty<string>());
        string normalized = instanceId.Trim();
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal)) normalized = normalized[4..];
        int braceIndex = normalized.IndexOf('{');
        if (braceIndex >= 0) normalized = normalized[..braceIndex];
        normalized = normalized.Replace('#', '\\').TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(normalized)) return (false, Array.Empty<string>(), Array.Empty<string>());

        try
        {
            return ProbeGpuDependencyGraph(normalized,
                id => NativeMethods.CM_Locate_DevNode(out uint node, id, NativeMethods.CM_LOCATE_DEVNODE_NORMAL)
                    == NativeMethods.CR_SUCCESS ? node : null,
                (node, id, key, pid) => pid == 5
                    ? [GetDevNodeStringProperty(node, id, key, pid)]
                    : GetDevNodeStringListProperty(node, id, key, pid),
                GetInfDriverStoreLocation);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("GpuDriverDependencyProbeFailed", TraceEventType.Verbose, error: ex);
            return (false, Array.Empty<string>(), Array.Empty<string>());
        }
    }

    internal static (bool Success, IReadOnlyList<string> ExtensionPackages, IReadOnlyList<string> SoftwareComponentPackages)
        ProbeGpuDependencyGraph(string rootId, Func<string, uint?> locate,
            Func<uint, string, Guid, uint, IReadOnlyList<string>> readProperty, Func<string, string> resolveInf)
    {
        if (locate(rootId) is not uint root) return (false, [], []);

        Guid driverKeyGuid = new("A8B865DD-2E3D-4094-AD97-E593A70C75D6");
        Guid extendedConfigGuid = new("540B947E-8B40-45BC-A8A2-6A0B894CBDA2");
        Guid relationsGuid = new("4340A6C5-93FA-4706-972C-7B648008A5A7");
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var software = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();

        void Collect(uint node, string id, ISet<string> packages, bool isSoftware)
        {
            void AddPackages(Guid key, uint pid)
            {
                foreach (string entry in readProperty(node, id, key, pid))
                    TryAddPackageFromPublishedInf(entry, packages, resolveInf);
            }

            if (isSoftware) AddPackages(driverKeyGuid, 5);
            AddPackages(extendedConfigGuid, 15);
            AddPackages(driverKeyGuid, 16);
            AddPackages(driverKeyGuid, 20);
            foreach (string child in readProperty(node, id, relationsGuid, 9))
            {
                if (string.IsNullOrWhiteSpace(child) || !visited.Add(child)) continue;
                if (child.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase))
                    pending.Enqueue(child);
                else
                    CoreDiagnostics.Report("ProbeGpuNonSwdChildSkipped", details: child);
            }
        }

        if (rootId.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)) visited.Add(rootId);
        Collect(root, rootId, extensions, isSoftware: false);
        while (pending.TryDequeue(out string? child))
        {
            try
            {
                if (locate(child) is uint childNode)
                    Collect(childNode, child, software, isSoftware: true);
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("ProbeGpuSwdNodeSkipped", error: ex);
            }
        }

        return (true, extensions.ToArray(), software.ToArray());
    }

    internal static bool TryAddPackageFromPublishedInf(
        string? published,
        ISet<string> destination,
        Func<string, string>? resolveDriverStoreLocation = null)
    {
        if (string.IsNullOrWhiteSpace(published))
            return false;

        try
        {
            string head = published.Split(':')[0].Trim().Trim('"');
            string name = Path.GetFileName(head);
            if (!name.StartsWith("oem", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string path = (resolveDriverStoreLocation ?? GetInfDriverStoreLocation)(name);
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string? directory = Directory.GetParent(path)?.Name;
            if (string.IsNullOrWhiteSpace(directory))
                return false;

            destination.Add(directory);
            return true;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("ProbeGpuDriverInfResolveSkipped", error: ex);
            return false;
        }
    }
    /// <summary>根据系统发布的 INF 名称查询 DriverStore 中实际原始 INF 路径。</summary>
    /// <returns>原始 INF 完整路径；空输入抛出 ArgumentException，SetupAPI 失败抛出 Win32Exception。</returns>
    /// <param name="publishedInfName">系统发布的 INF 名称，例如 oem35.inf。</param>
    public static string GetInfDriverStoreLocation(string publishedInfName)
    {
        if (string.IsNullOrWhiteSpace(publishedInfName))
            throw new ArgumentException("Published INF name is required.", nameof(publishedInfName));

        uint requiredSize = 0;
        bool firstCall = NativeMethods.SetupGetInfDriverStoreLocation(
            publishedInfName,
            nint.Zero,
            nint.Zero,
            default,
            0,
            out requiredSize);
        int firstError = Marshal.GetLastWin32Error();
        const int ErrorInsufficientBuffer = 122;
        if (firstCall || firstError != ErrorInsufficientBuffer || requiredSize == 0)
            throw new System.ComponentModel.Win32Exception(
                firstError,
                $"Unable to resolve the DriverStore location for {publishedInfName}.");

        var buffer = new char[checked((int)requiredSize)];
        if (!NativeMethods.SetupGetInfDriverStoreLocation(
                publishedInfName,
                nint.Zero,
                nint.Zero,
                buffer,
                (uint)buffer.Length,
                out requiredSize))
        {
            throw new System.ComponentModel.Win32Exception(
                Marshal.GetLastWin32Error(),
                $"Unable to resolve the DriverStore location for {publishedInfName}.");
        }

        return new string(NativeText.UntilNull(buffer));
    }

    // ── PnP 设备控制 ──────────────────────────────────────────────

    /// <summary>请求 Windows 启用指定 PnP 设备节点。</summary>
    /// <returns>原生配置管理器响应；Code 为对应配置管理器结果码。</returns>
    /// <param name="instanceId">完整 PnP 设备实例 ID。</param>
    public static ApiResponse EnablePnpDevice(string instanceId)
        => SetPnpDeviceState(instanceId, enable: true);

    /// <summary>请求 Windows 禁用指定 PnP 设备节点，影响宿主对设备的访问。</summary>
    /// <remarks>需要设备管理权限；重新启用设备须调用 EnablePnpDevice。</remarks>
    /// <returns>原生配置管理器响应；设备不可禁用时返回失败。</returns>
    /// <param name="instanceId">完整 PnP 设备实例 ID。</param>
    public static ApiResponse DisablePnpDevice(string instanceId)
        => SetPnpDeviceState(instanceId, enable: false);

    private static ApiResponse SetPnpDeviceState(string instanceId, bool enable)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return ApiResponse.Fail("InstanceId cannot be empty");

        uint locateFlag = enable
            ? NativeMethods.CM_LOCATE_DEVNODE_PHANTOM
            : NativeMethods.CM_LOCATE_DEVNODE_NORMAL;

        int cr = NativeMethods.CM_Locate_DevNode(out uint devInst, instanceId, locateFlag);
        if (cr != NativeMethods.CR_SUCCESS)
            return ApiResponse.Fail(
                $"CM_Locate_DevNode failed for '{instanceId}'",
                MapConfigRetToWin32(cr), ApiErrorSource.Win32);

        cr = enable
            ? NativeMethods.CM_Enable_DevNode(devInst, 0)
            : NativeMethods.CM_Disable_DevNode(devInst, NativeMethods.CM_DISABLE_UI_NOT_OK);

        if (cr == NativeMethods.CR_SUCCESS)
        {
            if (!enable
                && NativeMethods.CM_Get_DevNode_Status(out uint postStatus, out _, devInst, 0) == NativeMethods.CR_SUCCESS
                && (postStatus & NativeMethods.DN_NEED_RESTART) != 0)
            {
                return ApiResponse.Fail(
                    $"CM_Disable_DevNode requires restart for '{instanceId}'",
                    MapConfigRetToWin32(NativeMethods.CR_NEED_RESTART), ApiErrorSource.Win32, kind: ApiErrorKind.Conflict);
            }
            return ApiResponse.Ok();
        }

        // 设备本身不可禁用（USB4 主机路由器、板载老式 PCI 设备等）→ 无法从主机分离直通。
        // 给出「不支持」提示，而非裸 CM_Disable_DevNode 失败名。
        if (!enable && cr == NativeMethods.CR_NOT_DISABLEABLE)
            return ApiResponse.Fail(SR.Error_DeviceNotAssignable, MapConfigRetToWin32(cr), ApiErrorSource.Win32);

        if (!enable && cr is NativeMethods.CR_REMOVE_VETOED or NativeMethods.CR_NEED_RESTART)
            return ApiResponse.Fail(
                $"CM_Disable_DevNode busy for '{instanceId}'",
                MapConfigRetToWin32(cr), ApiErrorSource.Win32, kind: ApiErrorKind.Conflict);

        return ApiResponse.Fail(
            $"{(enable ? "CM_Enable_DevNode" : "CM_Disable_DevNode")} failed for '{instanceId}'",
            MapConfigRetToWin32(cr), ApiErrorSource.Win32);
    }

    internal static int MapConfigRetToWin32(int cr)
    {
        const uint ERROR_GEN_FAILURE = 31; // winerror.h
        return unchecked((int)NativeMethods.CM_MapCrToWin32Err(cr, ERROR_GEN_FAILURE));
    }

    internal static bool MatchesPcipHardwareSegment(string id, string hardwareSegment)
    {
        var idParts = id.Split('\\');
        return idParts.Length == 3 && idParts[0].Equals("PCIP", StringComparison.OrdinalIgnoreCase)
            && idParts[1].Equals(hardwareSegment, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>清理已断开连接（非在位）的残留 PCIP 虚拟化设备节点。</summary>
    /// <param name="targetInstanceId">可选的目标 PCI/PCIP 实例 ID，用于优先匹配同硬件 ID 段的残留节点。</param>
    /// <returns>成功清理的残留节点数量。</returns>
    public static int CleanupDisconnectedPcipNodes(string? targetInstanceId = null)
    {
        string? hardwareSegment = null;
        if (!string.IsNullOrWhiteSpace(targetInstanceId))
        {
            var parts = targetInstanceId.Split('\\');
            if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]))
                hardwareSegment = parts[1];
            else return 0;
        }

        var allPcipIds = GetDeviceIdList(NativeMethods.CM_GETIDLIST_FILTER_ENUMERATOR, "PCIP");
        if (allPcipIds.Count == 0) return 0;

        int removed = 0;
        foreach (string id in allPcipIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            // 仅清理非在位幽灵节点，绝不动任何正在运行的 PCIP 设备。
            if (NativeMethods.CM_Locate_DevNode(out _, id, NativeMethods.CM_LOCATE_DEVNODE_NORMAL) != NativeMethods.CR_NO_SUCH_DEVNODE)
                continue;
            if (!string.IsNullOrEmpty(hardwareSegment)
                && !MatchesPcipHardwareSegment(id, hardwareSegment))
                continue;
            if (NativeMethods.CM_Locate_DevNode(out uint phantomInst, id, NativeMethods.CM_LOCATE_DEVNODE_PHANTOM) != NativeMethods.CR_SUCCESS)
                continue;
            if (NativeMethods.CM_Uninstall_DevNode(phantomInst, 0) == NativeMethods.CR_SUCCESS)
                removed++;
        }
        return removed;
    }

    /// <summary>读取 PnP 设备的父设备实例 ID。</summary>
    /// <returns>父实例 ID；空输入、未找到或无法读取时返回空字符串。</returns>
    /// <param name="instanceId">完整 PnP 设备实例 ID。</param>
    public static string GetDeviceParent(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return string.Empty;
        if (NativeMethods.CM_Locate_DevNode(out uint devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_PHANTOM) != NativeMethods.CR_SUCCESS)
            return string.Empty;
        return GetDevNodeStringProperty(devInst, instanceId, new Guid("4340A6C5-93FA-4706-972C-7B648008A5A7"), 8); // DEVPKEY_Device_Parent
    }

    // ── PnP 设备枚举 ─────────────────────────────────────────────

    /// <summary>枚举 PnP 设备身份、状态和位置路径，包含可识别的历史节点。</summary>
    /// <returns>设备信息列表，调用方需根据 IsPresent、设备类别等筛选。</returns>
    public static List<PciDeviceInfo> GetAllDevices()
    {
        var sw = Stopwatch.StartNew();

        // Win32_PnPEntity：拿在线设备的 Name/PNPClass/Service/Manufacturer
        var pnpEntityMap = new Dictionary<string, (string Name, string PnpClass, string Service, string Manufacturer)>(
            StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\cimv2",
                "SELECT DeviceID, Name, PNPClass, Service, Manufacturer FROM Win32_PnPEntity");
            using var collection = searcher.Get();
            foreach (System.Management.ManagementObject obj in collection)
            {
                using (obj)
                {
                    string devId = obj["DeviceID"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(devId)) continue;
                    pnpEntityMap[devId] = (
                        obj["Name"]?.ToString() ?? "",
                        obj["PNPClass"]?.ToString() ?? "",
                        obj["Service"]?.ToString() ?? "",
                        obj["Manufacturer"]?.ToString() ?? "");
                }
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("PnpEntityQueryFailed", error: ex);
        }
        CoreDiagnostics.Report("PnpEntitiesRead", TraceEventType.Verbose, details: $"count={pnpEntityMap.Count} elapsedMs={sw.ElapsedMilliseconds}");

        // CM_Get_Device_ID_List：FILTER_NONE 枚举所有设备（含分配给VM的Unknown设备）
        var allIds = GetDeviceIdList(NativeMethods.CM_GETIDLIST_FILTER_NONE);
        CoreDiagnostics.Report("DeviceNodesEnumerated", TraceEventType.Verbose, details: $"count={allIds.Count} elapsedMs={sw.ElapsedMilliseconds}");

        // 并行查每个设备属性
        var results = allIds.AsParallel().Select(instanceId =>
        {
            // NORMAL 只定位当前在位节点；失败后再用 PHANTOM 读取离线节点的元数据。
            // Status=Unknown 不能代替“是否在位”：驱动异常的在位设备会是 Error，部分 phantom
            // 节点也可能仍能读取状态。DDA 枚举必须保留这两个维度。
            int lcr = NativeMethods.CM_Locate_DevNode(
                out uint devInst,
                instanceId,
                NativeMethods.CM_LOCATE_DEVNODE_NORMAL);
            bool isPresent = lcr == NativeMethods.CR_SUCCESS;
            if (!isPresent)
            {
                lcr = NativeMethods.CM_Locate_DevNode(
                    out devInst,
                    instanceId,
                    NativeMethods.CM_LOCATE_DEVNODE_PHANTOM);
            }
            if (lcr != NativeMethods.CR_SUCCESS)
            {
                CoreDiagnostics.Report("LocateDeviceNodeFailed", details: $"configRet={lcr}");
                return null;
            }

            // Status
            string status;
            bool? isDisableable = null;
            uint? rawDnStatus = null;
            uint? rawProblemNumber = null;
            uint? rawProblemStatus = null;
            lcr = NativeMethods.CM_Get_DevNode_Status(out uint dnStatus, out uint problemNum, devInst, 0);
            if (lcr != NativeMethods.CR_SUCCESS)
                status = "Unknown";
            else
            {
                rawDnStatus = dnStatus;
                rawProblemNumber = problemNum;
                isDisableable = (dnStatus & NativeMethods.DN_DISABLEABLE) != 0;
                status = (dnStatus & NativeMethods.DN_HAS_PROBLEM) != 0 ? "Error" : "OK";
            }
            if ((rawDnStatus.HasValue && (rawDnStatus.Value & NativeMethods.DN_HAS_PROBLEM) != 0) || rawProblemNumber is > 0)
            {
                var probKey = new NativeMethods.DEVPROPKEY { fmtid = new("4340a6c5-93fa-4706-972c-7b648008a5a7"), pid = 12 };
                var probBuf = new byte[4];
                uint probLen = 4;
                if (NativeMethods.CM_Get_DevNode_Property(devInst, ref probKey, out uint probType, probBuf, ref probLen, 0) == NativeMethods.CR_SUCCESS
                    && probType == 0x18 && probLen == 4)
                {
                    rawProblemStatus = BitConverter.ToUInt32(probBuf);
                }
            }

            // Name/Class/Service：优先 cfgmgr32 DEVPKEY（支持 Unknown 状态设备）
            // Win32_PnPEntity 仅作为 fallback，Unknown 状态时该条目不存在
            string systemName = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10); // DEVPKEY_NAME
            string friendlyName = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14); // DEVPKEY_Device_FriendlyName
            if (string.IsNullOrEmpty(friendlyName))
                friendlyName = GetDevNodeStringProperty(devInst, instanceId,
                    new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);  // DEVPKEY_Device_DeviceDesc
            string busReportedDescription = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), 4); // DEVPKEY_Device_BusReportedDeviceDesc
            string pnpClass = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 9);  // DEVPKEY_Device_Class
            string service = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 6);  // DEVPKEY_Device_Service
            string manufacturer = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 13); // DEVPKEY_Device_Manufacturer
            string parentInstanceId = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("4340A6C5-93FA-4706-972C-7B648008A5A7"), 8);  // DEVPKEY_Device_Parent
            // cfgmgr32 拿不到时 fallback Win32_PnPEntity
            if (pnpEntityMap.TryGetValue(instanceId, out var entityInfo))
            {
                friendlyName = string.IsNullOrEmpty(friendlyName) ? entityInfo.Name : friendlyName;
                pnpClass = string.IsNullOrEmpty(pnpClass) ? entityInfo.PnpClass : pnpClass;
                service = string.IsNullOrEmpty(service) ? entityInfo.Service : service;
                manufacturer = string.IsNullOrEmpty(manufacturer) ? entityInfo.Manufacturer : manufacturer;
            }

            // LocationPaths
            var locationPaths = GetDevNodeStringListProperty(devInst, instanceId,
                new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 37);

            // DEVPKEY_PciRootBus_NativePciExpressControl（仅挂在 PCI 根总线 ACPI 节点上）
            bool? nativePciExpressControl = null;
            if (instanceId.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase)
                && TryGetDevNodeBooleanProperty(devInst,
                    new Guid("D817FC28-793E-4B9E-9970-469D8BE63073"), 17, out bool nativeControl))
            {
                nativePciExpressControl = nativeControl;
            }

            // DEVPKEY_PciDevice_*（RMRR / DeviceType / BaseClass / InterruptSupport / AcsCompatibleUpHierarchy / OnPostPath，挂在 PCI/PCIP 设备节点自身）
            bool? requiresReservedMemoryRegion = null;
            uint? pciDeviceType = null;
            uint? pciBaseClass = null;
            uint? pciInterruptSupport = null;
            uint? acsCompatibleUpHierarchy = null;
            bool? onPostPath = null;
            string driverVersion = string.Empty;
            if (instanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)
                || instanceId.StartsWith(@"PCIP\", StringComparison.OrdinalIgnoreCase))
            {
                var pciDeviceGuid = new Guid("3AB22E31-8264-4B4E-9AF5-A8D2D8E33E62");
                if (TryGetDevNodeBooleanProperty(devInst, pciDeviceGuid, 34, out bool rmrr))
                    requiresReservedMemoryRegion = rmrr;
                if (TryGetDevNodeUInt32Property(devInst, pciDeviceGuid, 1, out uint devType))
                    pciDeviceType = devType;
                if (TryGetDevNodeUInt32Property(devInst, pciDeviceGuid, 3, out uint baseClass))
                    pciBaseClass = baseClass;
                if (TryGetDevNodeUInt32Property(devInst, pciDeviceGuid, 14, out uint interruptSupport))
                    pciInterruptSupport = interruptSupport;
                if (TryGetDevNodeUInt32Property(devInst, pciDeviceGuid, 31, out uint acsUp))
                    acsCompatibleUpHierarchy = acsUp;
                if (TryGetDevNodeBooleanProperty(devInst, pciDeviceGuid, 37, out bool postPath))
                    onPostPath = postPath;
                driverVersion = GetDevNodeStringProperty(devInst, instanceId,
                    new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"), 3);
            }

            return new PciDeviceInfo
            {
                InstanceId = instanceId,
                SystemName = systemName,
                FriendlyName = friendlyName,
                Class = pnpClass,
                Service = service,
                Manufacturer = manufacturer,
                ParentInstanceId = parentInstanceId,
                Status = status,
                IsPresent = isPresent,
                LocationPaths = locationPaths,
                CompatibleIds = GetDevNodeStringListProperty(devInst, instanceId,
                    new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 4),
                BusReportedDescription = busReportedDescription,
                NativePciExpressControl = nativePciExpressControl,
                RequiresReservedMemoryRegion = requiresReservedMemoryRegion,
                PciDeviceType = pciDeviceType,
                PciBaseClass = pciBaseClass,
                PciInterruptSupport = pciInterruptSupport,
                AcsCompatibleUpHierarchy = acsCompatibleUpHierarchy,
                IsDisableable = isDisableable,
                DnStatus = rawDnStatus,
                ProblemNumber = rawProblemNumber,
                ProblemStatus = rawProblemStatus,
                DriverVersion = driverVersion,
                OnPostPath = onPostPath
            };
        }).Where(x => x != null).Cast<PciDeviceInfo>().ToList();

        CoreDiagnostics.Report("DevicesMapped", TraceEventType.Verbose, details: $"count={results.Count} elapsedMs={sw.ElapsedMilliseconds}");
        return results;
    }

    /// <summary>枚举当前在位的显示类设备及驱动信息。</summary>
    /// <returns>设备实例 ID、名称、厂商和驱动版本元组列表。</returns>
    public static List<(string InstanceId, string Name, string Manufacturer, string DriverVersion)> GetPresentDisplayAdapters()
        => GetPresentDisplayAndComputeAdapters()
            .Where(item => !item.IsComputeAccelerator)
            .Select(item => (item.InstanceId, item.Name, item.Manufacturer, item.DriverVersion))
            .ToList();

    /// <summary>枚举当前在位的显示类（Display）与计算加速器类（ComputeAccelerator，如 NPU）设备及驱动信息。</summary>
    internal static List<(string InstanceId, string Name, string Manufacturer, string DriverVersion, bool IsComputeAccelerator)> GetPresentDisplayAndComputeAdapters()
    {
        var result = new List<(string, string, string, string, bool)>();
        var ids = GetDeviceIdList(NativeMethods.CM_GETIDLIST_FILTER_PRESENT);

        var common = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"); // DEVPKEY_Device_* 公共 fmtid
        foreach (var instanceId in ids)
        {
            string u = instanceId.ToUpperInvariant();
            if (!u.StartsWith("PCI\\") && !u.Contains("ACPI")) continue;
            if (NativeMethods.CM_Locate_DevNode(out uint devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_NORMAL) != NativeMethods.CR_SUCCESS) continue;
            string pnpClass = GetDevNodeStringProperty(devInst, instanceId, common, 9); // Class
            bool isDisplay = string.Equals(pnpClass, "Display", StringComparison.OrdinalIgnoreCase);
            bool isCompute = !isDisplay && string.Equals(pnpClass, "ComputeAccelerator", StringComparison.OrdinalIgnoreCase);
            if (!isDisplay && !isCompute) continue;
            string name = GetDevNodeStringProperty(devInst, instanceId, common, 14);                       // FriendlyName
            if (string.IsNullOrEmpty(name)) name = GetDevNodeStringProperty(devInst, instanceId, common, 2); // DeviceDesc
            string manu = GetDevNodeStringProperty(devInst, instanceId, common, 13);                       // Manufacturer
            string driverVersion = GetDevNodeStringProperty(devInst, instanceId,
                new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"), 3);                                      // DEVPKEY_Device_DriverVersion
            result.Add((instanceId, name, manu, driverVersion, isCompute));
        }
        return result;
    }

    /// <summary>读取指定设备当前子设备的实例 ID 列表。</summary>
    internal static IReadOnlyList<string> GetDeviceChildren(string instanceId)
        => TryGetDeviceChildren(instanceId, out var children) ? children : [];

    /// <summary>严格读取指定设备的子设备实例 ID 列表，区分“无子设备”与“查询失败/不可验证”。</summary>
    internal static bool TryGetDeviceChildren(string instanceId, out IReadOnlyList<string> children)
    {
        children = [];
        if (string.IsNullOrWhiteSpace(instanceId)) return false;

        int locateCr = NativeMethods.CM_Locate_DevNode(out uint devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_NORMAL);
        if (locateCr == NativeMethods.CR_NO_SUCH_DEVNODE)
        {
            // 已卸除/不在位的历史节点没有当前活动的宿主子设备。
            if (NativeMethods.CM_Locate_DevNode(out _, instanceId, NativeMethods.CM_LOCATE_DEVNODE_PHANTOM) == NativeMethods.CR_SUCCESS)
                return true;
            return false;
        }
        if (locateCr != NativeMethods.CR_SUCCESS)
            return false;

        return TryGetDevNodeStringListProperty(
            devInst,
            new Guid("4340A6C5-93FA-4706-972C-7B648008A5A7"),
            9, // DEVPKEY_Device_Children
            out children);
    }

    /// <summary>读取 PnP 设备的类别名称（如 SCSIAdapter、HDC、Display）。</summary>
    internal static string GetDeviceClass(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return string.Empty;
        int cr = NativeMethods.CM_Locate_DevNode(out uint devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_NORMAL);
        if (cr != NativeMethods.CR_SUCCESS)
            cr = NativeMethods.CM_Locate_DevNode(out devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_PHANTOM);
        if (cr != NativeMethods.CR_SUCCESS)
            return string.Empty;
        return GetDevNodeStringProperty(devInst, instanceId, new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 9); // DEVPKEY_Device_Class
    }

    /// <summary>当在位设备属于 SoftwareComponent 类时返回其驱动 INF 名称，否则返回空字符串。</summary>
    internal static string GetPresentSoftwareComponentInfPath(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return string.Empty;
        if (NativeMethods.CM_Locate_DevNode(out uint devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_NORMAL) != NativeMethods.CR_SUCCESS)
            return string.Empty;
        string pnpClass = GetDevNodeStringProperty(devInst, instanceId, new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 9); // DEVPKEY_Device_Class
        if (!string.Equals(pnpClass, "SoftwareComponent", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return GetDevNodeStringProperty(devInst, instanceId, new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"), 5); // DEVPKEY_Device_DriverInfPath
    }

    // CM_Get_Device_ID_List 两步式枚举在"取大小"与"取列表"之间存在竞态：空隙中设备树膨胀会返回
    // CR_BUFFER_SMALL——本应用的 DDA 操作本身就触发设备重枚举，故按微软推荐循环重试而非放弃返回空。
    private static List<string> GetDeviceIdList(uint filterFlags, string? filter = null)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int cr = NativeMethods.CM_Get_Device_ID_List_Size(out uint bufferLen, filter, filterFlags);
            if (cr != NativeMethods.CR_SUCCESS || bufferLen == 0) return new List<string>();
            char[] buf = new char[bufferLen];
            cr = NativeMethods.CM_Get_Device_ID_List(filter, buf, bufferLen, filterFlags);
            if (cr == NativeMethods.CR_SUCCESS) return ParseMultiString(buf);
            if (cr != NativeMethods.CR_BUFFER_SMALL) return new List<string>();
        }
        return new List<string>();
    }

    // ── cfgmgr32 属性查询 ─────────────────────────────────────────

    private static bool TryGetDevNodeBooleanProperty(uint devInst, Guid fmtid, uint pid, out bool value)
    {
        value = false;
        var key = new NativeMethods.DEVPROPKEY { fmtid = fmtid, pid = pid };
        uint propType = 0, bufSize = 1;
        byte[] buf = new byte[1];
        int cr = NativeMethods.CM_Get_DevNode_Property(devInst, ref key, out propType, buf, ref bufSize, 0);
        if (cr != NativeMethods.CR_SUCCESS || propType != 0x11 || bufSize < 1) return false;
        value = buf[0] == 0xFF;
        return true;
    }

    private static bool TryGetDevNodeUInt32Property(uint devInst, Guid fmtid, uint pid, out uint value)
    {
        value = 0;
        var key = new NativeMethods.DEVPROPKEY { fmtid = fmtid, pid = pid };
        uint propType = 0, bufSize = 4;
        byte[] buf = new byte[4];
        int cr = NativeMethods.CM_Get_DevNode_Property(devInst, ref key, out propType, buf, ref bufSize, 0);
        if (cr != NativeMethods.CR_SUCCESS || propType != 0x07 || bufSize < 4) return false;
        value = BitConverter.ToUInt32(buf, 0);
        return true;
    }

    private static string GetDevNodeStringProperty(uint devInst, string instanceId, Guid fmtid, uint pid)
    {
        var key = new NativeMethods.DEVPROPKEY { fmtid = fmtid, pid = pid };
        uint propType = 0, bufSize = 0;
        int cr = NativeMethods.CM_Get_DevNode_Property(devInst, ref key, out propType, null, ref bufSize, 0);
        if (cr != NativeMethods.CR_BUFFER_SMALL && cr != NativeMethods.CR_SUCCESS) return "";
        if (bufSize == 0) return "";
        byte[] buf = new byte[bufSize];
        cr = NativeMethods.CM_Get_DevNode_Property(devInst, ref key, out propType, buf, ref bufSize, 0);
        if (cr != NativeMethods.CR_SUCCESS) return "";
        return Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }

    private static List<string> GetDevNodeStringListProperty(uint devInst, string instanceId, Guid fmtid, uint pid)
    {
        return TryGetDevNodeStringListProperty(devInst, fmtid, pid, out var list)
            ? new List<string>(list)
            : new List<string>();
    }

    private static bool TryGetDevNodeStringListProperty(uint devInst, Guid fmtid, uint pid, out IReadOnlyList<string> result)
    {
        result = [];
        var key = new NativeMethods.DEVPROPKEY { fmtid = fmtid, pid = pid };
        uint propType = 0, bufSize = 0;
        int cr = NativeMethods.CM_Get_DevNode_Property(devInst, ref key, out propType, null, ref bufSize, 0);
        if (cr == NativeMethods.CR_NO_SUCH_VALUE) return true;
        if (cr != NativeMethods.CR_BUFFER_SMALL && cr != NativeMethods.CR_SUCCESS) return false;
        if (bufSize == 0) return true;
        byte[] buf = new byte[bufSize];
        cr = NativeMethods.CM_Get_DevNode_Property(devInst, ref key, out propType, buf, ref bufSize, 0);
        if (cr == NativeMethods.CR_NO_SUCH_VALUE) return true;
        if (cr != NativeMethods.CR_SUCCESS) return false;
        result = ParseMultiString(Encoding.Unicode.GetString(buf).ToCharArray());
        return true;
    }

    private static List<string> ParseMultiString(char[] buffer)
    {
        var result = new List<string>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] == '\0')
            {
                if (i > start) result.Add(new string(buffer, start, i - start));
                else break;
                start = i + 1;
            }
        }
        return result;
    }

    // ── 离线注册表操作 ────────────────────────────────────────────

    /// <summary>将离线注册表 hive 文件加载到 HKLM 下的指定子键。</summary>
    /// <remarks>需要相应备份/还原特权；成功加载后由调用方配对 UnloadHive。</remarks>
    /// <returns>RegLoadKey 操作响应。</returns>
    /// <param name="subKeyName">相对于 HKEY_LOCAL_MACHINE 的子键路径。</param>
    /// <param name="hivePath">离线 hive 文件完整路径。</param>
    public static ApiResponse LoadHive(string subKeyName, string hivePath)
    {
        int ret = NativeMethods.RegLoadKey(NativeMethods.HKEY_LOCAL_MACHINE, subKeyName, hivePath);
        return ret == 0 ? ApiResponse.Ok() : ApiResponse.Fail($"RegLoadKey failed: {subKeyName}", ret, ApiErrorSource.Win32);
    }

    /// <summary>卸载先前加载到 HKLM 指定子键的离线 hive。</summary>
    /// <remarks>调用前应关闭该 hive 的活动键句柄。</remarks>
    /// <returns>RegUnLoadKey 操作响应。</returns>
    /// <param name="subKeyName">相对于 HKEY_LOCAL_MACHINE 的子键路径。</param>
    public static ApiResponse UnloadHive(string subKeyName)
    {
        int ret = NativeMethods.RegUnLoadKey(NativeMethods.HKEY_LOCAL_MACHINE, subKeyName);
        return ret == 0 ? ApiResponse.Ok() : ApiResponse.Fail($"RegUnLoadKey failed: {subKeyName}", ret, ApiErrorSource.Win32);
    }

    /// <summary>把 HKLM 指定子键保存为 hive 文件。</summary>
    /// <remarks>需要相应备份特权；失败可能发生在旧目标文件已经删除之后。</remarks>
    /// <returns>打开键或保存操作的响应。</returns>
    /// <param name="subKeyName">相对于 HKEY_LOCAL_MACHINE 的子键路径。</param>
    /// <param name="filePath">保存目标完整路径；若已有文件会先尝试删除。</param>
    public static ApiResponse SaveHive(string subKeyName, string filePath)
    {
        try { if (File.Exists(filePath)) File.Delete(filePath); } catch (Exception diagnosticError) { CoreDiagnostics.Report("PreviousHiveRemovalFailed", error: diagnosticError); }
        int openRet = NativeMethods.RegOpenKeyEx(NativeMethods.HKEY_LOCAL_MACHINE, subKeyName, 0, (int)NativeMethods.KEY_READ, out nint hKey);
        if (openRet != 0) return ApiResponse.Fail($"RegOpenKeyEx failed: {subKeyName}", openRet, ApiErrorSource.Win32);
        try
        {
            int saveRet = NativeMethods.RegSaveKey(hKey, filePath, nint.Zero);
            return saveRet == 0 ? ApiResponse.Ok() : ApiResponse.Fail("RegSaveKey failed", saveRet, ApiErrorSource.Win32);
        }
        finally { NativeMethods.RegCloseKey(hKey); }
    }

    /// <summary>提交 HKLM 子键对应 hive 的替换并指定备份路径。</summary>
    /// <remarks>需要相应还原权限；不会自动重启，也不把错误码 5 一概解释成某一种业务状态。</remarks>
    /// <returns>RegReplaceKey 原生响应；是否生效及是否需重启由系统处理。</returns>
    /// <param name="subKeyName">相对于 HKEY_LOCAL_MACHINE 的子键路径。</param>
    /// <param name="newHivePath">准备好的新 hive 完整路径。</param>
    /// <param name="backupPath">旧 hive 的备份输出路径。</param>
    public static ApiResponse ReplaceHive(string subKeyName, string newHivePath, string backupPath)
    {
        int ret = NativeMethods.RegReplaceKey(NativeMethods.HKEY_LOCAL_MACHINE, subKeyName, newHivePath, backupPath);
        return ret == 0 ? ApiResponse.Ok() : ApiResponse.Fail("RegReplaceKey failed", ret, ApiErrorSource.Win32);
    }

    /// <summary>在 HKLM 子键中写入并刷新字符串值。</summary>
    /// <returns>打开键、写入和刷新操作的响应；刷新失败时值可能已经写入，响应会明确说明。</returns>
    /// <param name="subKeyName">相对于 HKEY_LOCAL_MACHINE 的子键路径。</param>
    /// <param name="valueName">注册表值名称。</param>
    /// <param name="value">写入的 Unicode 文本；以 UTF-16 编码及结尾空字符传给原生接口。</param>
    public static ApiResponse SetHiveStringValue(string subKeyName, string valueName, string value)
    {
        int openRet = NativeMethods.RegOpenKeyEx(NativeMethods.HKEY_LOCAL_MACHINE, subKeyName, 0, (int)NativeMethods.KEY_SET_VALUE, out nint hKey);
        if (openRet != 0) return ApiResponse.Fail($"RegOpenKeyEx failed: {subKeyName}", openRet, ApiErrorSource.Win32);
        try
        {
            byte[] data = Encoding.Unicode.GetBytes(value + "\0");
            int setRet = NativeMethods.RegSetValueEx(hKey, valueName, 0, NativeMethods.REG_SZ, data, data.Length);
            if (setRet != 0) return ApiResponse.Fail($"RegSetValueEx failed: {valueName}", setRet, ApiErrorSource.Win32);
            int flushRet = NativeMethods.RegFlushKey(hKey);
            return flushRet == 0 ? ApiResponse.Ok()
                : ApiResponse.Fail(SR.Infra_RegistryFlushFailed(valueName), flushRet,
                    ApiErrorSource.Win32, kind: ApiErrorKind.OperationFailed);
        }
        finally { NativeMethods.RegCloseKey(hKey); }
    }

    /// <summary>读取 HKLM 子键中的 DWORD 数值。</summary>
    /// <returns>数值响应；打开或读取失败时返回错误码。</returns>
    /// <param name="subKeyName">相对于 HKEY_LOCAL_MACHINE 的子键路径。</param>
    /// <param name="valueName">注册表值名称。</param>
    public static ApiResponse<int> GetHiveDwordValue(string subKeyName, string valueName)
    {
        int openRet = NativeMethods.RegOpenKeyEx(NativeMethods.HKEY_LOCAL_MACHINE, subKeyName, 0, (int)NativeMethods.KEY_READ, out nint hKey);
        if (openRet != 0) return ApiResponse<int>.Fail($"RegOpenKeyEx failed: {subKeyName}", openRet, ApiErrorSource.Win32);
        try
        {
            int type = 0, data = 0, size = 4;
            int queryRet = NativeMethods.RegQueryValueEx(hKey, valueName, nint.Zero, ref type, ref data, ref size);
            if (queryRet != 0)
                return ApiResponse<int>.Fail($"RegQueryValueEx failed: {valueName}", queryRet, ApiErrorSource.Win32);
            if (type != 4 || size != sizeof(int)) // REG_DWORD
                return ApiResponse<int>.Fail(SR.Infra_RegistryValueNotDword(valueName), kind: ApiErrorKind.InvalidState);
            return ApiResponse<int>.Ok(data);
        }
        finally { NativeMethods.RegCloseKey(hKey); }
    }

    /// <summary>关闭调用方交给本方法的 Windows 内核句柄。</summary>
    /// <remarks>成功后不得继续使用或重复关闭该句柄。</remarks>
    /// <returns>CloseHandle 原生结果。</returns>
    /// <param name="handle">由调用方拥有、适合 CloseHandle 释放的句柄；不得用于套接字或借用句柄。</param>
    public static bool CloseHandle(nint handle) => NativeMethods.CloseHandle(handle);

    internal const int MinValidDisplayRefreshRateHz = 48;
    internal const int MaxValidDisplayRefreshRateHz = 1000;

    /// <summary>
    /// 查询宿主机当前已连接桌面显示器中的最高刷新率（Hz），兼容 Windows 11 动态刷新率（DRR，如 60–120 Hz）。
    /// 探测优先级：
    /// 1. <c>QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS | QDC_VIRTUAL_REFRESH_RATE_AWARE)</c> 读取各活动路径的真实物理目标刷新率
    ///    （取 <c>targetVideoSignalInfo.vSyncFreq</c> 与 <c>path.targetInfo.refreshRate</c> 的较大值并四舍五入），避免被 DRR 静止态 60 Hz 误导；
    /// 2. 回退 <c>EnumDisplayDevicesW</c> + <c>EnumDisplaySettingsExW</c>，在活动显示器当前分辨率与色深下扫描支持的最高刷新率；
    /// 3. 在 Session 0 / 无交互桌面环境中回退查询 WMI <c>Win32_VideoController</c>（综合参考 <c>CurrentRefreshRate</c> 与 <c>MaxRefreshRate</c>）。
    /// 全链路仅采信 48–1000 Hz 有效刷新率（过滤远程桌面虚拟适配器常见的 32 Hz 占位值），无法识别时返回 <see langword="null"/>。
    /// </summary>
    internal static int? TryGetHostMaxDisplayRefreshRateHz()
    {
        int? ccdHz = TryGetMaxRefreshRateFromQueryDisplayConfig();
        if (ccdHz.HasValue)
            return ccdHz;

        int? gdiHz = TryGetMaxRefreshRateFromEnumDisplaySettings();
        if (gdiHz.HasValue)
            return gdiHz;

        return TryGetMaxRefreshRateFromWmi();
    }

    internal static bool TryRoundValidRefreshRateHz(uint numerator, uint denominator, out int hz)
    {
        hz = 0;
        if (numerator == 0 || denominator == 0)
            return false;

        double raw = (double)numerator / denominator;
        if (!double.IsFinite(raw))
            return false;

        int rounded = (int)Math.Round(raw, MidpointRounding.AwayFromZero);
        if (rounded is < MinValidDisplayRefreshRateHz or > MaxValidDisplayRefreshRateHz)
            return false;

        hz = rounded;
        return true;
    }

    /// <summary>
    /// 从未启用 <c>QDC_VIRTUAL_MODE_AWARE</c> 的 CCD 路径与模式数组中提取所有活动显示路径的最高物理刷新率（Hz）。
    /// </summary>
    internal static int? ComputeMaxRefreshRateFromDisplayConfig(
        ReadOnlySpan<NativeMethods.DISPLAYCONFIG_PATH_INFO> paths,
        ReadOnlySpan<NativeMethods.DISPLAYCONFIG_MODE_INFO> modes)
    {
        const uint DisplayConfigPathActive = 0x00000001u;
        const uint DisplayConfigModeInfoTypeTarget = 2u;
        const uint DisplayConfigPathModeIdxInvalid = 0xFFFFFFFFu;

        int maxHz = 0;
        for (int i = 0; i < paths.Length; i++)
        {
            ref readonly var path = ref paths[i];
            if ((path.flags & DisplayConfigPathActive) == 0)
                continue;

            if (TryRoundValidRefreshRateHz(path.targetInfo.refreshRate.Numerator, path.targetInfo.refreshRate.Denominator, out int pathHz) &&
                pathHz > maxHz)
            {
                maxHz = pathHz;
            }

            uint targetModeIdx = path.targetInfo.modeInfoIdx;
            if (targetModeIdx != DisplayConfigPathModeIdxInvalid && targetModeIdx < (uint)modes.Length)
            {
                ref readonly var mode = ref modes[(int)targetModeIdx];
                if (mode.infoType == DisplayConfigModeInfoTypeTarget &&
                    TryRoundValidRefreshRateHz(
                        mode.targetMode.targetVideoSignalInfo.vSyncFreq.Numerator,
                        mode.targetMode.targetVideoSignalInfo.vSyncFreq.Denominator,
                        out int targetVSyncHz) &&
                    targetVSyncHz > maxHz)
                {
                    maxHz = targetVSyncHz;
                }
            }
        }

        return maxHz > 0 ? maxHz : null;
    }

    internal static int? SelectMaxRefreshRateFromWmiSamples(IEnumerable<(ulong? CurrentRefreshRate, ulong? MaxRefreshRate)> samples)
    {
        int activeMaxHz = 0;
        int fallbackMaxOnlyHz = 0;
        foreach (var (cur, max) in samples)
        {
            if (cur.HasValue)
            {
                // 明确存在 CurrentRefreshRate 但低于 48 Hz（如 RDP 虚拟显示适配器 32 Hz）或超出上限时跳过整个适配器，防止污染峰值。
                if (cur.Value is < (ulong)MinValidDisplayRefreshRateHz or > (ulong)MaxValidDisplayRefreshRateHz)
                    continue;

                int candidate = (int)cur.Value;
                if (max.HasValue &&
                    max.Value is >= (ulong)MinValidDisplayRefreshRateHz and <= (ulong)MaxValidDisplayRefreshRateHz &&
                    (int)max.Value > candidate)
                {
                    candidate = (int)max.Value;
                }

                if (candidate > activeMaxHz)
                    activeMaxHz = candidate;
            }
            else if (max.HasValue &&
                     max.Value is >= (ulong)MinValidDisplayRefreshRateHz and <= (ulong)MaxValidDisplayRefreshRateHz &&
                     (int)max.Value > fallbackMaxOnlyHz)
            {
                fallbackMaxOnlyHz = (int)max.Value;
            }
        }

        if (activeMaxHz > 0)
            return activeMaxHz;
        return fallbackMaxOnlyHz > 0 ? fallbackMaxOnlyHz : null;
    }

    private static int? TryGetMaxRefreshRateFromQueryDisplayConfig()
    {
        const uint QdcOnlyActivePaths = 0x00000002u;
        const uint QdcVirtualRefreshRateAware = 0x00000040u;
        const int ErrorSuccess = 0;
        const int ErrorInvalidParameter = 87;
        const int ErrorInsufficientBuffer = 122;

        // 优先启用 QDC_VIRTUAL_REFRESH_RATE_AWARE（0x42），但绝不混用 QDC_VIRTUAL_MODE_AWARE（0x10），
        // 以保持 targetInfo.modeInfoIdx 为普通 32 位索引并能读到 DRR 真实物理峰值 vSyncFreq；
        // 若旧版 Windows 不支持 0x40 返回 ERROR_INVALID_PARAMETER，再自动回退纯 QDC_ONLY_ACTIVE_PATHS（0x02）。
        uint[] flagCandidates = { QdcOnlyActivePaths | QdcVirtualRefreshRateAware, QdcOnlyActivePaths };
        foreach (uint flags in flagCandidates)
        {
            try
            {
                bool unsupportedFlags = false;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    int sizeRc = NativeMethods.GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
                    if (sizeRc == ErrorInvalidParameter)
                    {
                        unsupportedFlags = true;
                        break;
                    }
                    if (sizeRc != ErrorSuccess || pathCount == 0)
                        break;

                    var paths = new NativeMethods.DISPLAYCONFIG_PATH_INFO[pathCount];
                    var modes = new NativeMethods.DISPLAYCONFIG_MODE_INFO[Math.Max(modeCount, 1u)];
                    uint actualPathCount = pathCount;
                    uint actualModeCount = modeCount;
                    int queryRc = NativeMethods.QueryDisplayConfig(
                        flags,
                        ref actualPathCount,
                        paths,
                        ref actualModeCount,
                        modes,
                        nint.Zero);

                    if (queryRc == ErrorInsufficientBuffer)
                        continue;
                    if (queryRc == ErrorInvalidParameter)
                    {
                        unsupportedFlags = true;
                        break;
                    }
                    if (queryRc != ErrorSuccess)
                        break;

                    int validPaths = (int)Math.Min(actualPathCount, (uint)paths.Length);
                    int validModes = (int)Math.Min(actualModeCount, (uint)modes.Length);
                    return ComputeMaxRefreshRateFromDisplayConfig(
                        paths.AsSpan(0, validPaths),
                        modes.AsSpan(0, validModes));
                }

                if (!unsupportedFlags)
                    return null;
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("DisplayConfigRefreshRateProbeFailed", TraceEventType.Verbose, error: ex);
                return null;
            }
        }

        return null;
    }

    private static unsafe int? TryGetMaxRefreshRateFromEnumDisplaySettings()
    {
        const uint DisplayDeviceAttachedToDesktop = 0x00000001u;
        const uint DisplayDeviceMirroringDriver = 0x00000008u;
        const int EnumCurrentSettings = -1;
        const int MaxDisplayModesToScan = 4096;

        int maxHz = 0;
        try
        {
            uint ddSize = (uint)Marshal.SizeOf<NativeMethods.DISPLAY_DEVICEW>();
            short dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODEW>();
            var dd = new NativeMethods.DISPLAY_DEVICEW { cb = ddSize };
            for (uint devIndex = 0; NativeMethods.EnumDisplayDevicesW(null, devIndex, ref dd, 0); devIndex++)
            {
                string deviceName = new(NativeText.UntilNull(new ReadOnlySpan<char>(dd.DeviceName, 32)));
                if ((dd.StateFlags & DisplayDeviceAttachedToDesktop) != 0 &&
                    (dd.StateFlags & DisplayDeviceMirroringDriver) == 0 &&
                    !string.IsNullOrWhiteSpace(deviceName))
                {
                    var currentDm = new NativeMethods.DEVMODEW { dmSize = dmSize };
                    if (NativeMethods.EnumDisplaySettingsExW(deviceName, EnumCurrentSettings, ref currentDm, 0) &&
                        currentDm.dmDisplayFrequency is >= MinValidDisplayRefreshRateHz and <= MaxValidDisplayRefreshRateHz)
                    {
                        if (currentDm.dmDisplayFrequency > maxHz)
                            maxHz = currentDm.dmDisplayFrequency;

                        // 在当前活动分辨率与色深下枚举该显示器支持的全部有效刷新率模式，避免 DRR 静止态只暴露 60 Hz。
                        if (currentDm.dmPelsWidth > 0 && currentDm.dmPelsHeight > 0)
                        {
                            for (int modeIndex = 0; modeIndex < MaxDisplayModesToScan; modeIndex++)
                            {
                                var modeDm = new NativeMethods.DEVMODEW { dmSize = dmSize };
                                if (!NativeMethods.EnumDisplaySettingsExW(deviceName, modeIndex, ref modeDm, 0))
                                    break;

                                if (modeDm.dmPelsWidth == currentDm.dmPelsWidth &&
                                    modeDm.dmPelsHeight == currentDm.dmPelsHeight &&
                                    (currentDm.dmBitsPerPel == 0 || modeDm.dmBitsPerPel == currentDm.dmBitsPerPel) &&
                                    modeDm.dmDisplayFrequency is >= MinValidDisplayRefreshRateHz and <= MaxValidDisplayRefreshRateHz &&
                                    modeDm.dmDisplayFrequency > maxHz)
                                {
                                    maxHz = modeDm.dmDisplayFrequency;
                                }
                            }
                        }
                    }
                }
                dd = new NativeMethods.DISPLAY_DEVICEW { cb = ddSize };
            }
        }
        catch (Exception ex) { CoreDiagnostics.Report("DisplayModeRefreshRateProbeFailed", TraceEventType.Verbose, error: ex); }

        return maxHz > 0 ? maxHz : null;
    }

    private static int? TryGetMaxRefreshRateFromWmi()
    {
        try
        {
            var samples = new List<(ulong? CurrentRefreshRate, ulong? MaxRefreshRate)>();
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\cimv2",
                "SELECT CurrentRefreshRate, MaxRefreshRate FROM Win32_VideoController WHERE CurrentRefreshRate IS NOT NULL OR MaxRefreshRate IS NOT NULL");
            using var collection = searcher.Get();
            foreach (System.Management.ManagementObject obj in collection)
            {
                using (obj)
                {
                    ulong? cur = TryReadWmiUInt64(obj, "CurrentRefreshRate");
                    ulong? max = TryReadWmiUInt64(obj, "MaxRefreshRate");
                    if (cur.HasValue || max.HasValue)
                        samples.Add((cur, max));
                }
            }
            return SelectMaxRefreshRateFromWmiSamples(samples);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("DisplayWmiRefreshRateProbeFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }

    private static ulong? TryReadWmiUInt64(System.Management.ManagementObject obj, string propertyName)
    {
        try
        {
            object? raw = obj[propertyName];
            if (raw == null) return null;
            return Convert.ToUInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("DisplayRefreshRatePropertyReadFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }
}

/// <summary>Windows PnP 枚举得到的设备信息，除 PCI 设备外也可能包含其他设备节点。</summary>
internal class PciDeviceInfo
{
    /// <summary>完整 PnP 设备实例 ID，用于设备身份匹配。</summary>
    public string InstanceId { get; set; } = "";
    /// <summary>系统提供的设备名称。</summary>
    public string SystemName { get; set; } = "";
    /// <summary>友好显示名称，可能为空。</summary>
    public string FriendlyName { get; set; } = "";
    /// <summary>PnP 设备类别名称。</summary>
    public string Class { get; set; } = "";
    /// <summary>设备绑定的驱动服务名称。</summary>
    public string Service { get; set; } = "";
    /// <summary>Windows 提供的制造商说明。</summary>
    public string Manufacturer { get; set; } = "";
    /// <summary>父 PnP 节点实例 ID。</summary>
    public string ParentInstanceId { get; set; } = "";
    /// <summary>设备状态的显示文本。</summary>
    public string Status { get; set; } = "";
    /// <summary>节点当前是否在位；与驱动状态独立。</summary>
    public bool IsPresent { get; set; }
    /// <summary>设备位置路径集合，用于拓扑或 DDA 操作。</summary>
    public List<string> LocationPaths { get; set; } = new();
    /// <summary>设备兼容 ID 集合。</summary>
    public List<string> CompatibleIds { get; set; } = new();
    /// <summary>总线驱动上报的设备说明。</summary>
    public string BusReportedDescription { get; set; } = string.Empty;
    /// <summary>PCI 根总线是否获得 ACPI 原生 PCIe 控制权；非根总线节点为 null。</summary>
    public bool? NativePciExpressControl { get; set; }
    /// <summary>设备是否依赖固件保留内存（RMRR）；未声明时为 null。</summary>
    public bool? RequiresReservedMemoryRegion { get; set; }
    /// <summary>DEVPKEY_PciDevice_DeviceType（pciprop.h：0..5 为终端设备，6..14 为桥/端口）；未声明时为 null。</summary>
    public uint? PciDeviceType { get; set; }
    /// <summary>DEVPKEY_PciDevice_BaseClass（0x03 为显示控制器）；未声明时为 null。</summary>
    public uint? PciBaseClass { get; set; }
    /// <summary>DEVPKEY_PciDevice_InterruptSupport 位掩码（1=INTx，2=MSI，4=MSI-X）；未声明时为 null。</summary>
    public uint? PciInterruptSupport { get; set; }
    /// <summary>DEVPKEY_PciDevice_AcsCompatibleUpHierarchy（PID 31）；未声明时为 null。</summary>
    public uint? AcsCompatibleUpHierarchy { get; set; }
    /// <summary>PnP 节点是否允许停用（DN_DISABLEABLE）；非在位或无法读取时为 null。</summary>
    public bool? IsDisableable { get; set; }
    /// <summary>CM_Get_DevNode_Status 返回的原始 DN_* 状态掩码；无法读取时为 null。</summary>
    public uint? DnStatus { get; set; }
    /// <summary>CM_Get_DevNode_Status 返回的 ConfigManager 问题编号；无法读取时为 null。</summary>
    public uint? ProblemNumber { get; set; }
    /// <summary>DEVPKEY_Device_ProblemStatus 原始 NTSTATUS；无故障或未声明时为 null。</summary>
    public uint? ProblemStatus { get; set; }
    /// <summary>DEVPKEY_Device_DriverVersion；未绑定驱动或无法读取时为空。</summary>
    public string DriverVersion { get; set; } = string.Empty;
    /// <summary>DEVPKEY_PciDevice_OnPostPath，标识显示设备是否位于宿主机主显示输出引导路径；未声明时为 null。</summary>
    public bool? OnPostPath { get; set; }

    /// <summary>位置路径集合中的首项，没有路径时为 null。</summary>
    public string? FirstLocationPath =>
        LocationPaths.FirstOrDefault(p =>
            p.StartsWith("PCIROOT", StringComparison.OrdinalIgnoreCase))
        ?? LocationPaths.FirstOrDefault();
}

internal static partial class NativeMethods
{
    public static readonly nint INVALID_HANDLE_VALUE = new(-1);
    public static readonly nint HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));

    #region setupapi
    public const uint DIGCF_PRESENT = 0x00000002;
    public const uint DIGCF_ALLCLASSES = 0x00000004;
    public const int DIF_PROPERTYCHANGE = 0x12;
    public const uint DICS_ENABLE = 1;
    public const uint DICS_DISABLE = 2;
    public const uint DICS_FLAG_GLOBAL = 1;

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint SetupDiGetClassDevs(nint classGuid, string? enumerator, nint hwndParent, uint flags);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiEnumDeviceInfo(nint deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiSetClassInstallParamsA", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiSetClassInstallParams(nint deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, ref SP_PROPCHANGE_PARAMS classInstallParams, uint classInstallParamsSize);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiCallClassInstaller(int installFunction, nint deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupGetInfDriverStoreLocationW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupGetInfDriverStoreLocation(
        [MarshalAs(UnmanagedType.LPWStr)] string fileName,
        nint alternatePlatformInfo,
        nint localeName,
        Span<char> returnBuffer,
        uint returnBufferSize,
        out uint requiredSize);

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public nint Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    public struct SP_CLASSINSTALL_HEADER { public uint cbSize; public int InstallFunction; }
    [StructLayout(LayoutKind.Sequential)]
    public struct SP_PROPCHANGE_PARAMS { public SP_CLASSINSTALL_HEADER ClassInstallHeader; public uint StateChange; public uint Scope; public uint HwProfile; }
    #endregion

    #region cfgmgr32
    public const int CR_SUCCESS = 0x00000000;
    public const int CR_NO_SUCH_DEVNODE = 0x0000000D;
    public const int CR_REMOVE_VETOED = 0x00000017;
    public const int CR_BUFFER_SMALL = 0x0000001A;
    public const int CR_NO_SUCH_VALUE = 0x00000025;
    public const int CR_NOT_DISABLEABLE = 0x00000028; // 设备不可禁用
    public const int CR_NEED_RESTART = 0x00000022; // cfgmgr32.h:4731, 0x38 is CR_INVALID_REFERENCE_STRING
    public const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    public const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;
    public const uint CM_DISABLE_UI_NOT_OK = 0x00000004;
    public const uint CM_GETIDLIST_FILTER_NONE = 0x00000000;
    public const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    public const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001; // Windows Kits\10\Include\10.0.26100.0\um\cfgmgr32.h:965, 0x2 is CM_GETIDLIST_FILTER_SERVICE
    public const uint DN_NEED_RESTART = 0x00000100;
    public const uint DN_HAS_PROBLEM = 0x00000400;
    public const uint DN_DISABLEABLE = 0x00002000;

    [LibraryImport("cfgmgr32.dll")] // cfgmgr32.h:4682
    public static partial uint CM_MapCrToWin32Err(int CmReturnCode, uint DefaultErr);
    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CM_Locate_DevNode(out uint pdnDevInst, string pDeviceID, uint ulFlags);
    [LibraryImport("cfgmgr32.dll")]
    public static partial int CM_Enable_DevNode(uint dnDevInst, uint ulFlags);
    [LibraryImport("cfgmgr32.dll")]
    public static partial int CM_Disable_DevNode(uint dnDevInst, uint ulFlags);
    [LibraryImport("cfgmgr32.dll")]
    public static partial int CM_Uninstall_DevNode(uint dnDevInst, uint ulFlags);
    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CM_Get_Device_ID_List_Size(out uint pulLen, string? pszFilter, uint ulFlags);
    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CM_Get_Device_ID_List(string? pszFilter, Span<char> Buffer, uint BufferLen, uint ulFlags);
    [LibraryImport("cfgmgr32.dll")]
    public static partial int CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);
    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    public static partial int CM_Get_DevNode_Property(uint dnDevInst, ref DEVPROPKEY PropertyKey, out uint PropertyType, Span<byte> PropertyBuffer, ref uint PropertyBufferSize, uint ulFlags);

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY { public Guid fmtid; public uint pid; }
    #endregion

    #region advapi32
    public const uint KEY_READ = 0x20019;
    public const uint KEY_SET_VALUE = 0x0002;
    public const int REG_SZ = 1;

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegOpenKeyEx(nint hKey, string lpSubKey, uint ulOptions, int samDesired, out nint phkResult);
    [LibraryImport("advapi32.dll", EntryPoint = "RegSaveKeyW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegSaveKey(nint hKey, string lpFile, nint lpSecurityAttributes);
    [LibraryImport("advapi32.dll", EntryPoint = "RegReplaceKeyW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegReplaceKey(nint hKey, string lpSubKey, string lpNewFile, string lpOldFile);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int RegCloseKey(nint hKey);
    [LibraryImport("advapi32.dll", EntryPoint = "RegLoadKeyW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegLoadKey(nint hKey, string lpSubKey, string lpFile);
    [LibraryImport("advapi32.dll", EntryPoint = "RegUnLoadKeyW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegUnLoadKey(nint hKey, string lpSubKey);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int RegFlushKey(nint hKey);
    [LibraryImport("advapi32.dll", EntryPoint = "RegSetValueExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegSetValueEx(nint hKey, string lpValueName, int reserved, int dwType, byte[] lpData, int cbData);
    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int RegQueryValueEx(nint hKey, string lpValueName, nint lpReserved, ref int lpType, ref int lpData, ref int lpcbData);

    #endregion

    #region kernel32
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GetCurrentProcess();
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint hObject);
    #endregion

    #region user32
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public unsafe struct DISPLAY_DEVICEW
    {
        public uint cb;
        public fixed char DeviceName[32];
        public fixed char DeviceString[128];
        public uint StateFlags;
        public fixed char DeviceID[128];
        public fixed char DeviceKey[128];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public unsafe struct DEVMODEW
    {
        public fixed char dmDeviceName[32];
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        public fixed char dmFormName[32];
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_2DREGION
    {
        public uint cx;
        public uint cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_VIDEO_SIGNAL_INFO
    {
        public ulong pixelRate;
        public DISPLAYCONFIG_RATIONAL hSyncFreq;
        public DISPLAYCONFIG_RATIONAL vSyncFreq;
        public DISPLAYCONFIG_2DREGION activeSize;
        public DISPLAYCONFIG_2DREGION totalSize;
        public uint videoStandard;
        public uint scanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_TARGET_MODE
    {
        public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public DISPLAYCONFIG_TARGET_MODE targetMode;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetDisplayConfigBufferSizes")]
    public static partial int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [LibraryImport("user32.dll", EntryPoint = "QueryDisplayConfig")]
    public static partial int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        nint currentTopologyId);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplaySettingsExW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode, uint dwFlags);
    #endregion
}
