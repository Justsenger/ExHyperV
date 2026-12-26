using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Tools;

internal static class HostBaseline
{
    private static readonly string[] Files =
    [
        "ntoskrnl.exe", "hal.dll", "hvix64.exe", "hvax64.exe", "hvaa64.exe", "vmms.exe", "vmwp.exe", "vmcompute.exe",
        "vmfirmware.dll", "vmmscore.dll", "vmchipset.dll", "vid.dll", "vmcompute.dll", "computecore.dll", "winhvplatform.dll",
        "rdpcorets.dll", "d3d11.dll", "d3d12.dll", "dxgi.dll", "dxcore.dll", "dwmcore.dll",
        "vid.sys", "winhvr.sys", "vmswitch.sys", "vmbus.sys", "vmbusr.sys", "vmbuspipe.dll", "vhdmp.sys",
        "vpcivsp.sys", "vpci.sys", "pcip.sys", "pci.sys", "storvsp.sys", "storport.sys", "stornvme.sys",
        "dxgkrnl.sys", "dxgmms2.sys", "watchdog.sys", "BasicDisplay.sys", "rdpbus.sys", "nvlddmkm.sys",
        "amdkmdag.sys", "amdkmdap.sys", "amdwddmg.sys", "igdkmd64.sys", "igdkmdn64.sys", "qcdxkm.sys", "qcdxkm64.sys"
    ];

    private static readonly string[] ServiceNames = ["vmms", "vmcompute", "hvhost", "pcip", "vpcivsp", "vid"];

    private static readonly string[] PartitionableFields =
    [
        "PartitionCount", "TotalVRAM", "AvailableVRAM", "MinPartitionVRAM", "MaxPartitionVRAM", "OptimalPartitionVRAM",
        "TotalEncode", "AvailableEncode", "MinPartitionEncode", "MaxPartitionEncode", "OptimalPartitionEncode",
        "TotalDecode", "AvailableDecode", "MinPartitionDecode", "MaxPartitionDecode", "OptimalPartitionDecode",
        "TotalCompute", "AvailableCompute", "MinPartitionCompute", "MaxPartitionCompute", "OptimalPartitionCompute"
    ];

    private static object? RegistryNumber(string path, string name)
    {
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(path);
            var number = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return number is int or long ? number : null;
        }
        catch (Exception) { return null; }
    }

    private static string? ReadProductTypeEnum()
    {
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            if (key?.GetValue("ProductType", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw
                || string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim() switch
            {
                var s when s.Equals("WinNT", StringComparison.OrdinalIgnoreCase) => "WinNT",
                var s when s.Equals("ServerNT", StringComparison.OrdinalIgnoreCase) => "ServerNT",
                var s when s.Equals("LanmanNT", StringComparison.OrdinalIgnoreCase) => "LanmanNT",
                _ => "Other"
            };
        }
        catch (Exception) { return null; }
    }

    private static string NormalizeServiceState(string? raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "RUNNING" => "Running",
        "STOPPED" => "Stopped",
        "START PENDING" => "StartPending",
        "STOP PENDING" => "StopPending",
        "CONTINUE PENDING" => "ContinuePending",
        "PAUSE PENDING" => "PausePending",
        "PAUSED" => "Paused",
        null or "" => "Unknown",
        _ => "Unknown"
    };

    private static string NormalizeStartMode(string? raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "BOOT" => "Boot",
        "SYSTEM" => "System",
        "AUTO" or "AUTOMATIC" => "Auto",
        "MANUAL" or "DEMAND" => "Manual",
        "DISABLED" => "Disabled",
        null or "" => "Unknown",
        _ => "Unknown"
    };

    internal static void Collect(Utf8JsonWriter json, PackageIds? ids = null)
    {
        ids ??= new PackageIds();
        json.WriteNumber("build", Environment.OSVersion.Version.Build);
        HostQuery.Scalars(json, key => RegistryNumber(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", key), "UBR");
        json.WriteString("architecture", RuntimeInformation.OSArchitecture.ToString());
        json.WriteString("processArchitecture", RuntimeInformation.ProcessArchitecture.ToString());
        json.WriteString("coreVersion", typeof(CoreDiagnostics).Assembly.GetName().Version?.ToString());
        json.WriteString("hostVersion", System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString());
        json.WriteString("productType", ReadProductTypeEnum());
        var iovRoute = HostProductTypeService.GetIovState();
        if (iovRoute.HasData) json.WriteString("iovState", iovRoute.Data.ToString());
        else json.WriteNull("iovState");
        WriteHostIovSupport(json);
        WriteBcdSummary(json);
        var bootObs = HyperVSchedulerService.ReadEventLogSinceLatestBoot();
        json.WriteBoolean("bootLaunchFailed", bootObs.HasLaunchFailure);
        if (bootObs.SchedulerValue is ushort bootSched) json.WriteNumber("bootSchedulerEventValue", bootSched);
        else json.WriteNull("bootSchedulerEventValue");
        json.WriteNumber("logicalProcessors", Environment.ProcessorCount);
        WriteCpuTopology(json);
        if (HypervisorAddressWidthInfo.ReadPhysicalAddressWidth() is uint width) json.WriteNumber("paw", width);
        else json.WriteNull("paw");
        var scheduler = HypervisorSchedulerInfo.Read();
        if (scheduler.Succeeded)
        {
            json.WriteBoolean("hypervisor", scheduler.Present);
            json.WriteNumber("scheduler", scheduler.Scheduler);
        }
        else json.WriteNull("scheduler");
        try { json.WriteNumber("vmms", HyperVHostService.GetVmmsStatus()); }
        catch (Exception e) { json.WriteNumber("vmmsHResult", e.HResult); }

        if (X86Base.IsSupported)
        {
            var leaf = X86Base.CpuId(1, 0);
            json.WriteNumber("cpuSignature", unchecked((uint)leaf.Eax));
            json.WriteBoolean("vmx", (leaf.Ecx & 1 << 5) != 0);
            json.WriteBoolean("svm", (X86Base.CpuId(unchecked((int)0x80000001), 0).Ecx & 4) != 0);
            json.WriteNumber("model", ((leaf.Eax >> 12) & 240) | ((leaf.Eax >> 4) & 15));
            json.WriteNumber("stepping", leaf.Eax & 15);
        }
        else HostQuery.Scalars(json, key => RegistryNumber(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", key), "CP 4000");
        json.WriteStartArray("cpus");
        int? cpuError = null;
        try
        {
            HostQuery.Each(WmiScope.CimV2, "SELECT Manufacturer, Family, Revision, Architecture, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, VirtualizationFirmwareEnabled, SecondLevelAddressTranslationExtensions, VMMonitorModeExtensions FROM Win32_Processor", row =>
            {
                json.WriteStartObject();
                json.WriteString("vendor", HostQuery.Field(row, "Manufacturer") switch
                {
                    "GenuineIntel" => "Intel", "AuthenticAMD" => "AMD", "Qualcomm" or "Qualcomm Technologies Inc." => "Qualcomm",
                    "ARM" or "ARM Limited" => "Arm", _ => "Other"
                });
                HostQuery.Scalars(json, key => HostQuery.Field(row, key), "Family", "Revision", "Architecture",
                    "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed", "VirtualizationFirmwareEnabled",
                    "SecondLevelAddressTranslationExtensions", "VMMonitorModeExtensions");
                json.WriteEndObject();
            });
        }
        catch (Exception e) { cpuError = e.HResult; }
        json.WriteEndArray();
        if (cpuError.HasValue) json.WriteNumber("cpuHResult", cpuError.Value);
        try
        {
            HostQuery.Each(WmiScope.CimV2, "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem", row =>
                HostQuery.Scalars(json, key => HostQuery.Field(row, key), "TotalPhysicalMemory"));
            HostQuery.Each(WmiScope.DeviceGuard, "SELECT VirtualizationBasedSecurityStatus, CodeIntegrityPolicyEnforcementStatus, AvailableSecurityProperties, SecurityServicesRunning FROM Win32_DeviceGuard", row =>
            {
                HostQuery.Scalars(json, key => HostQuery.Field(row, key), "VirtualizationBasedSecurityStatus",
                    "CodeIntegrityPolicyEnforcementStatus");
                if (HostQuery.Field(row, "AvailableSecurityProperties") is Array caps)
                    json.WriteBoolean("iommuDmaProtectionAvailable", caps.Cast<object>().Any(c => WindowsEvents.TryCode(c, out var n) && n == 3));
                json.WriteStartArray("securityServicesRunning");
                if (HostQuery.Field(row, "SecurityServicesRunning") is Array running)
                    foreach (object item in running) if (WindowsEvents.TryCode(item, out ulong code)) json.WriteNumberValue(code);
                json.WriteEndArray();
            });
        }
        catch (Exception e) { json.WriteNumber("securityHResult", e.HResult); }
        WriteServices(json);
        WriteHostSettings(json);
        WritePartitionableGpus(json, ids);
        WriteCpuGroups(json, ids, scheduler.Succeeded && scheduler.Present && scheduler.Scheduler is 1 or 2 or 3);
        WriteExtensions(json);
        json.WriteStartObject("policy");
        const string control = @"SYSTEM\CurrentControlSet\Control\";
        HostQuery.Scalars(json, key => RegistryNumber(control + "GraphicsDrivers", key),
            "DisableVaBackedVm", "HwSchMode", "TdrLevel", "TdrDelay", "TdrDdiDelay", "TdrLimitCount", "TdrLimitTime");
        HostQuery.Scalars(json, key => RegistryNumber(control + "DeviceGuard", key),
            "EnableVirtualizationBasedSecurity", "RequirePlatformSecurityFeatures");
        HostQuery.Scalars(json, key => RegistryNumber(control + @"DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", key), "Enabled");
        HostQuery.Scalars(json, key => RegistryNumber(control + "Hypervisor", key), "EnableIov");
        HostQuery.Scalars(json, key => RegistryNumber(control + @"Session Manager\Memory Management", key),
            "FeatureSettings", "FeatureSettingsOverride", "FeatureSettingsOverrideMask");
        HostQuery.Scalars(json, key => RegistryNumber(@"SOFTWARE\Policies\Microsoft\Windows\HyperV", key),
            "RequireSecureDeviceAssignment", "RequireSupportedDeviceAssignment");
        HostQuery.Scalars(json, key => RegistryNumber(@"SOFTWARE\Microsoft\Windows\Dwm", key), "OverlayTestMode");
        HostQuery.Scalars(json, key => RegistryNumber(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization", key),
            "AzureFeatureSet", "AllowFirmwareLoadFromFile");
        json.WriteEndObject();
    }

    private static void WriteHostIovSupport(Utf8JsonWriter json)
    {
        bool? supported = null;
        int? hresult = null;
        try
        {
            var query = HostQuery.Select("Msvm_VirtualEthernetSwitchManagementCapabilities", ["IovSupport"]);
            HostQuery.Each(WmiScope.HyperV, query, row =>
            {
                if (HostQuery.Field(row, "IovSupport") is bool flag)
                    supported = (supported ?? false) || flag;
            });
        }
        catch (Exception e) { hresult = e.HResult; }
        if (supported.HasValue) json.WriteBoolean("iovSupport", supported.Value);
        else json.WriteNull("iovSupport");
        if (hresult.HasValue) json.WriteNumber("iovSupportHResult", hresult.Value);
    }

    private static void WriteBcdSummary(Utf8JsonWriter json)
    {
        json.WriteStartObject("bcd");
        var launch = BcdStoreClient.Read(BcdSetting.HypervisorLaunchType);
        var sched = BcdStoreClient.Read(BcdSetting.HypervisorSchedulerType);
        var prod = BcdStoreClient.ReadString();
        if (launch.HasData) json.WriteNumber("hypervisorLaunchType", launch.Data);
        else json.WriteNull("hypervisorLaunchType");
        if (sched.HasData) json.WriteNumber("hypervisorSchedulerType", sched.Data);
        else json.WriteNull("hypervisorSchedulerType");
        if (prod.HasData && !string.IsNullOrWhiteSpace(prod.Data))
            json.WriteString("productTypeOverride", string.Equals(prod.Data, "ServerNT", StringComparison.OrdinalIgnoreCase) ? "ServerNT" : "Other");
        else
            json.WriteNull("productTypeOverride");
        var failed = !launch.Success ? launch : !sched.Success ? sched : null;
        if (failed != null) json.WriteNumber("errorCode", failed.Code);
        else if (!prod.Success) json.WriteNumber("errorCode", prod.Code);
        json.WriteEndObject();
    }

    private static void WriteCpuTopology(Utf8JsonWriter json)
    {
        var lp = HostCpuEtwNative.ReadProcessorTopology();
        int groupCount = lp.Select(x => x.ProcessorGroup).Distinct().Count();
        json.WriteNumber("processorGroups", Math.Max(1, groupCount));
        json.WriteStartArray("physicalCores");
        foreach (var (threads, efficiency) in HostCpuEtwNative.ReadPhysicalCores())
        {
            json.WriteStartObject();
            json.WriteNumber("threads", threads);
            json.WriteNumber("efficiencyClass", efficiency);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteStartArray("numaNodes");
        foreach (var group in lp.GroupBy(x => x.NumaNode).OrderBy(g => g.Key))
        {
            json.WriteStartObject();
            json.WriteNumber("node", Math.Max(0, group.Key));
            json.WriteNumber("logicalProcessors", group.Count());
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    private static void WriteServices(Utf8JsonWriter json)
    {
        var found = new Dictionary<string, (string State, string StartMode, ulong? Exit, ulong? SpecificExit)>(StringComparer.OrdinalIgnoreCase);
        int? hresult = null;
        try
        {
            HostQuery.Each(WmiScope.CimV2,
                "SELECT Name, State, StartMode, ExitCode, ServiceSpecificExitCode FROM Win32_Service WHERE Name='vmms' OR Name='vmcompute' OR Name='hvhost'",
                row =>
                {
                    if (HostQuery.Field(row, "Name") is not string name) return;
                    found[name] = (
                        NormalizeServiceState(HostQuery.Field(row, "State") as string),
                        NormalizeStartMode(HostQuery.Field(row, "StartMode") as string),
                        WindowsEvents.TryCode(HostQuery.Field(row, "ExitCode"), out var ex) ? ex : null,
                        WindowsEvents.TryCode(HostQuery.Field(row, "ServiceSpecificExitCode"), out var sp) ? sp : null);
                });
            HostQuery.Each(WmiScope.CimV2,
                "SELECT Name, State, StartMode, ExitCode, ServiceSpecificExitCode FROM Win32_SystemDriver WHERE Name='pcip' OR Name='vpcivsp' OR Name='vid'",
                row =>
                {
                    if (HostQuery.Field(row, "Name") is not string name) return;
                    found[name] = (
                        NormalizeServiceState(HostQuery.Field(row, "State") as string),
                        NormalizeStartMode(HostQuery.Field(row, "StartMode") as string),
                        WindowsEvents.TryCode(HostQuery.Field(row, "ExitCode"), out var ex) ? ex : null,
                        WindowsEvents.TryCode(HostQuery.Field(row, "ServiceSpecificExitCode"), out var sp) ? sp : null);
                });
        }
        catch (Exception e) { hresult = e.HResult; }
        json.WriteStartArray("services");
        foreach (string svc in ServiceNames)
        {
            json.WriteStartObject();
            json.WriteString("name", svc);
            if (found.TryGetValue(svc, out var info))
            {
                json.WriteString("state", info.State);
                json.WriteString("startMode", info.StartMode);
                if (info.Exit.HasValue) json.WriteNumber("exitCode", info.Exit.Value);
                else json.WriteNull("exitCode");
                if (info.SpecificExit.HasValue) json.WriteNumber("serviceSpecificExitCode", info.SpecificExit.Value);
                else json.WriteNull("serviceSpecificExitCode");
            }
            else
            {
                json.WriteString("state", "Missing");
                json.WriteString("startMode", "Missing");
                json.WriteNull("exitCode");
                json.WriteNull("serviceSpecificExitCode");
            }
            json.WriteEndObject();
        }
        json.WriteEndArray();
        if (hresult.HasValue) json.WriteNumber("serviceHResult", hresult.Value);
    }

    private static void WriteHostSettings(Utf8JsonWriter json)
    {
        bool? enhanced = null, numa = null;
        int? hresult = null;
        try
        {
            var query = HostQuery.Select("Msvm_VirtualSystemManagementServiceSettingData", ["EnhancedSessionModeEnabled", "NumaSpanningEnabled"]);
            bool first = true;
            HostQuery.Each(WmiScope.HyperV, query, row =>
            {
                if (!first) return;
                first = false;
                if (HostQuery.Field(row, "EnhancedSessionModeEnabled") is bool e) enhanced = e;
                if (HostQuery.Field(row, "NumaSpanningEnabled") is bool n) numa = n;
            });
        }
        catch (Exception e) { hresult = e.HResult; }
        json.WriteStartObject("hostSettings");
        if (enhanced.HasValue) json.WriteBoolean("enhancedSessionModeEnabled", enhanced.Value);
        else json.WriteNull("enhancedSessionModeEnabled");
        if (numa.HasValue) json.WriteBoolean("numaSpanningEnabled", numa.Value);
        else json.WriteNull("numaSpanningEnabled");
        if (hresult.HasValue) json.WriteNumber("hresult", hresult.Value);
        json.WriteEndObject();
    }

    private static void WritePartitionableGpus(Utf8JsonWriter json, PackageIds ids)
    {
        json.WriteStartArray("partitionableGpus");
        int? hresult = null;
        try
        {
            var query = HostQuery.Select("Msvm_PartitionableGpu", ["Name", "ValidPartitionCounts", .. PartitionableFields]);
            HostQuery.Each(WmiScope.HyperV, query, row =>
            {
                string? name = HostQuery.Field(row, "Name") as string;
                json.WriteStartObject();
                json.WriteString("deviceId", ids.Device(name));
                json.WriteString("interfaceKind", name?.Contains(@"\GPUPARAV", StringComparison.OrdinalIgnoreCase) == true
                    ? "GpuParav" : "SrIovOrOther");
                json.WriteStartArray("validPartitionCounts");
                if (HostQuery.Field(row, "ValidPartitionCounts") is Array counts)
                    foreach (object item in counts) if (WindowsEvents.TryCode(item, out ulong n)) json.WriteNumberValue(n);
                json.WriteEndArray();
                HostQuery.Scalars(json, key => HostQuery.Field(row, key), PartitionableFields);
                json.WriteEndObject();
            });
        }
        catch (Exception e) { hresult = e.HResult; }
        json.WriteEndArray();
        if (hresult.HasValue) json.WriteNumber("partitionableGpuHResult", hresult.Value);
    }

    private static void WriteCpuGroups(Utf8JsonWriter json, PackageIds ids, bool queryActive)
    {
        json.WriteStartArray("cpuGroups");
        int? errorCode = null;
        if (queryActive)
        {
            try
            {
                var resp = HcsApi.GetAllCpuGroupsAsync().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                if (resp.HasData)
                {
                    static ulong? Prop(HcsCpuGroupDetail detail, uint code) =>
                        detail.GroupProperties?.FirstOrDefault(p => p.PropertyCode == code)?.PropertyValue;

                    foreach (var group in resp.Data!)
                    {
                        json.WriteStartObject();
                        json.WriteString("groupId", ids.Map("CpuGroup", group.GroupId.ToString("D")));
                        ulong lpCount = (ulong)(group.Affinity?.LogicalProcessors?.Length
                            ?? (int?)group.Affinity?.LogicalProcessorCount ?? 0);
                        json.WriteNumber("logicalProcessorCount", lpCount);
                        foreach (var (field, code) in new[]
                        {
                            ("cpuCap", 0x00010000u), ("priority", 0x00020000u),
                            ("idleReserve", 0x00030000u), ("relativeWeight", 0x00040000u)
                        })
                        {
                            if (Prop(group, code) is ulong val) json.WriteNumber(field, val);
                            else json.WriteNull(field);
                        }
                        json.WriteEndObject();
                    }
                }
                else if (!resp.Success)
                {
                    errorCode = resp.Code;
                }
            }
            catch (Exception e) { errorCode = e.HResult; }
        }
        json.WriteEndArray();
        if (errorCode.HasValue) json.WriteNumber("cpuGroupErrorCode", errorCode.Value);
    }

    private static void WriteExtensions(Utf8JsonWriter json)
    {
        json.WriteStartArray("extensions");
        int? hresult = null;
        try
        {
            var slots = new ExHyperV.Extensions.ExtensionSlotDiscovery().Discover();
            foreach (var slot in slots)
            {
                json.WriteStartObject();
                json.WriteString("slot", slot.SlotId switch
                {
                    "console" => "console",
                    "gpu-quota" => "gpu-quota",
                    "gpu-counters" => "gpu-counters",
                    _ => "other"
                });
                json.WriteString("kind", slot.DirectoryFile != null ? "DirectorySnapshot"
                    : slot.Endpoint != null ? "PipeService" : "Unknown");
                json.WriteString("status", slot.Status.ToString());
                json.WriteBoolean("hasGuestToolsIso", slot.GuestToolsIso != null);
                if (slot.DiagnosticId is "EXT-TRUST-01" or "EXT-TRUST-02" or "EXT-TRUST-03")
                    json.WriteString("diagnosticId", slot.DiagnosticId);
                else
                    json.WriteNull("diagnosticId");
                json.WriteEndObject();
            }
        }
        catch (Exception e) { hresult = e.HResult; }
        json.WriteEndArray();
        if (hresult.HasValue) json.WriteNumber("extensionHResult", hresult.Value);
    }

    internal static void Binaries(Utf8JsonWriter json)
    {
        var drivers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int? failure = null;
        try
        {
            HostQuery.Each(WmiScope.CimV2, "SELECT PathName FROM Win32_SystemDriver WHERE State='Running'", row =>
            {
                if (HostQuery.Field(row, "PathName") is not string path) return;
                path = path.Trim('"');
                if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path[12..]);
                if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
                if (!Path.IsPathFullyQualified(path)) return;
                path = Path.GetFullPath(path);
                if (path.StartsWith(Environment.SystemDirectory + @"\", StringComparison.OrdinalIgnoreCase)
                    && Files.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) drivers[Path.GetFileName(path)] = path;
            });
        }
        catch (Exception e) { failure = e.HResult; }
        if (failure.HasValue) json.WriteNumber("driverHResult", failure.Value);
        json.WriteStartArray("files");
        foreach (string name in Files)
        {
            json.WriteStartObject();
            json.WriteString("name", name);
            try
            {
                string path = drivers.GetValueOrDefault(name) ?? Path.Combine(Environment.SystemDirectory, name.EndsWith(".sys") ? "drivers" : "", name);
                var file = new FileInfo(path);
                var info = FileVersionInfo.GetVersionInfo(path);
                json.WriteString("fileVersion", FormattableString.Invariant($"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}"));
                json.WriteNumber("bytes", file.Length);
                json.WriteString("lastWriteUtc", file.LastWriteTimeUtc);
                json.WriteBoolean("runningDriver", drivers.ContainsKey(name));
            }
            catch (Exception e) { json.WriteNumber("hresult", e.HResult); }
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}

internal static class PnpInventory
{
    private static string MapClass(string? pnpClass) => pnpClass?.Trim().ToUpperInvariant() switch
    {
        "DISPLAY" => "Display",
        "NET" => "Network",
        "COMPUTEACCELERATOR" => "Compute",
        "SYSTEM" => "System",
        "SCSIADAPTER" or "HDC" or "DISKDRIVE" or "STORAGE" => "Storage",
        "MEDIA" or "SOUND" => "Media",
        "USB" => "Usb",
        _ => "Other"
    };

    internal static void Collect(Utf8JsonWriter json, PackageIds ids)
    {
        var allDevices = Win32Api.GetAllDevices();
        var devicesById = allDevices
            .Where(d => !string.IsNullOrWhiteSpace(d.InstanceId))
            .GroupBy(d => d.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.IsPresent).First(), StringComparer.OrdinalIgnoreCase);

        bool hostIovUnsupported = false;
        try { hostIovUnsupported = HostPcieService.IsHostIovUnsupportedAsync().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult(); }
        catch (Exception) { }
        bool pcipDriverMissing = HostPcieService.IsPcipDriverMissing();

        var assignedVmByDeviceHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var ddaQuery = HostQuery.Select("Msvm_PciExpressSettingData", ["InstanceID", "HostResource"]);
            HostQuery.Each(WmiScope.HyperV, ddaQuery, row =>
            {
                if (VmTopology.Owner(HostQuery.Field(row, "InstanceID") as string) is not Guid ownerVm) return;
                string? resource = (HostQuery.Field(row, "HostResource") as string[])?.FirstOrDefault();
                if (ids.Device(resource) is string devHash)
                    assignedVmByDeviceHash[devHash] = DiagnosticIdentity.Vm(ownerVm);
            });
        }
        catch (Exception) { }

        var partitionableDeviceHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var gpuQuery = HostQuery.Select("Msvm_PartitionableGpu", ["Name"]);
            HostQuery.Each(WmiScope.HyperV, gpuQuery, row =>
            {
                if (ids.Device(HostQuery.Field(row, "Name") as string) is string devHash)
                    partitionableDeviceHashes.Add(devHash);
            });
        }
        catch (Exception) { }

        var criticalDiskByController = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var storageCandidates = allDevices
                .Where(d => d.IsPresent
                    && d.InstanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)
                    && !HostPcieService.IsPciBridgeOrPort(d)
                    && HostPcieService.IsStorageOrUnknownControllerClass(d.Class))
                .ToArray();
            if (storageCandidates.Length > 0)
            {
                var candidateIds = storageCandidates
                    .Select(d => d.InstanceId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var disksByCtrl = HostPcieService.ReadControllerDisksAsync(candidateIds)
                    .WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                foreach (var d in storageCandidates)
                {
                    if (!disksByCtrl.TryGetValue(d.InstanceId, out var resp) || !resp.HasData) continue;
                    var disks = resp.Data!;
                    if (disks.Count > 0 || MapClass(d.Class) == "Storage" || d.PciBaseClass == 1)
                        criticalDiskByController[d.InstanceId] = disks.Any(x => x.IsSystem || x.IsBoot || x.HasSpecialFiles);
                }
            }
        }
        catch (Exception) { }

        IReadOnlyDictionary<string, DxgiAdapterMemoryInfo>? gpuMemory = null;
        try
        {
            var knownAdapters = allDevices
                .Where(d => d.IsPresent && (d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase)
                    || d.Class.Equals("ComputeAccelerator", StringComparison.OrdinalIgnoreCase)))
                .Select(d => (d.InstanceId, d.FriendlyName, d.Class.Equals("ComputeAccelerator", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            gpuMemory = DxgiGpuMemory.ReadAdapterMemoryInfo(knownAdapters);
        }
        catch (Exception) { }

        json.WriteStartArray("devices");
        foreach (var d in allDevices)
        {
            string id = d.InstanceId;
            if (string.IsNullOrWhiteSpace(id)) continue;
            bool isPci = id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase);
            bool isPcip = id.StartsWith(@"PCIP\", StringComparison.OrdinalIgnoreCase);
            bool hasProblem = (d.ProblemNumber ?? 0) != 0 || ((d.DnStatus ?? 0) & NativeMethods.DN_HAS_PROBLEM) != 0;
            string? devHash = ids.Device(id);
            string? assignedVm = devHash != null && (isPci || isPcip) && assignedVmByDeviceHash.TryGetValue(devHash, out var vmAlias)
                ? vmAlias : null;

            if (isPci || isPcip)
            {
                if (!d.IsPresent && !isPcip && assignedVm == null && !hasProblem) continue;
            }
            else if (!d.IsPresent || !hasProblem)
            {
                continue;
            }

            bool? hostsCritical = criticalDiskByController.TryGetValue(id, out bool crit) ? crit : null;
            DxgiAdapterMemoryInfo? memInfo = gpuMemory != null && gpuMemory.TryGetValue(id, out var m) ? m : null;
            bool isPart = devHash != null && partitionableDeviceHashes.Contains(devHash);

            ProjectDevice(json, ids, d, devicesById, hostIovUnsupported, pcipDriverMissing,
                assignedVm, hostsCritical, isPart, memInfo, writer =>
                {
                    if (!d.IsPresent || (!isPci && !isPcip)) return;
                    try
                    {
                        int cr = NativeMethods.CM_Locate_DevNode(out uint node, id, 0);
                        if (cr == 0) PciResources.Write(writer, node);
                        else writer.WriteNumber("configRet", cr);
                    }
                    catch (Exception e) { writer.WriteNumber("hresult", e.HResult); }
                });
        }
        json.WriteEndArray();
    }

    internal static void ProjectDevice(
        Utf8JsonWriter json,
        PackageIds ids,
        PciDeviceInfo d,
        IReadOnlyDictionary<string, PciDeviceInfo> devicesById,
        bool hostIovUnsupported,
        bool pcipDriverMissing,
        string? assignedVmAlias,
        bool? hostsCriticalDisk,
        bool isPartitionable,
        DxgiAdapterMemoryInfo? gpuMem,
        Action<Utf8JsonWriter>? writeBars = null)
    {
        string id = d.InstanceId;
        bool isPci = id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase);
        bool isPcip = id.StartsWith(@"PCIP\", StringComparison.OrdinalIgnoreCase);
        string mappedClass = MapClass(d.Class);

        json.WriteStartObject();
        json.WriteString("deviceId", ids.Device(id));
        json.WriteString("enumerator", isPci ? "PCI" : isPcip ? "PCIP" : "Other");
        json.WriteBoolean("isPresent", d.IsPresent);
        json.WriteString("class", mappedClass);
        if (d.ProblemNumber.HasValue) json.WriteNumber("configManagerErrorCode", d.ProblemNumber.Value);
        if (d.DnStatus.HasValue) json.WriteNumber("dnStatus", d.DnStatus.Value);
        if (d.ProblemStatus.HasValue) json.WriteNumber("problemStatus", d.ProblemStatus.Value);
        else json.WriteNull("problemStatus");

        if (isPci || isPcip)
        {
            PciIdentity(json, id);
            bool isBridge = HostPcieService.IsPciBridgeOrPort(d);
            json.WriteBoolean("isBridgeOrPort", isBridge);
            if (d.PciDeviceType.HasValue) json.WriteNumber("pciDeviceType", d.PciDeviceType.Value);
            else json.WriteNull("pciDeviceType");
            if (d.PciBaseClass.HasValue) json.WriteNumber("pciBaseClass", d.PciBaseClass.Value);
            else json.WriteNull("pciBaseClass");
            if (d.PciInterruptSupport.HasValue) json.WriteNumber("pciInterruptSupport", d.PciInterruptSupport.Value);
            else json.WriteNull("pciInterruptSupport");
            if (d.RequiresReservedMemoryRegion.HasValue) json.WriteBoolean("requiresReservedMemoryRegion", d.RequiresReservedMemoryRegion.Value);
            else json.WriteNull("requiresReservedMemoryRegion");

            if (string.IsNullOrWhiteSpace(d.ParentInstanceId))
                json.WriteNull("nativePciExpressControl");
            else
                json.WriteBoolean("nativePciExpressControl", !HostPcieService.IsMissingNativePciExpressControl(d, devicesById));

            if (d.AcsCompatibleUpHierarchy.HasValue) json.WriteNumber("acsCompatibleUpHierarchy", d.AcsCompatibleUpHierarchy.Value);
            else json.WriteNull("acsCompatibleUpHierarchy");
            if (d.IsDisableable.HasValue) json.WriteBoolean("isDisableable", d.IsDisableable.Value);
            else json.WriteNull("isDisableable");
            if (d.OnPostPath.HasValue) json.WriteBoolean("onPostPath", d.OnPostPath.Value);
            else json.WriteNull("onPostPath");

            string? pciRootPath = d.LocationPaths.FirstOrDefault(p => p.StartsWith("PCIROOT", StringComparison.OrdinalIgnoreCase));
            json.WriteBoolean("hasLocationPath", !string.IsNullOrWhiteSpace(pciRootPath));
            if (!string.IsNullOrWhiteSpace(pciRootPath))
                json.WriteString("cardGroupId", ids.Map("PciCard", HostPcieService.CardKey(pciRootPath)));
            else
                json.WriteNull("cardGroupId");

            if (Version.TryParse(d.DriverVersion, out var drvVer))
                json.WriteString("driverVersion", drvVer.ToString());
            else
                json.WriteNull("driverVersion");

            string assignment = assignedVmAlias != null ? "VirtualMachine"
                : isPcip && d.IsPresent ? "Dismounted"
                : isPci && d.IsPresent ? "Host" : "Phantom";
            json.WriteString("assignment", assignment);
            if (assignedVmAlias != null) json.WriteString("assignedVmId", assignedVmAlias);

            if (!isBridge)
            {
                json.WriteString("resetQuirk", PcieResetQuirks.Resolve(id).ToString());
                var restrictions = HostPcieService.ResolveHardwareRestrictions(
                    id, devicesById,
                    isOnHost: assignment == "Host",
                    hostIovUnsupported: hostIovUnsupported,
                    pcipDriverMissing: pcipDriverMissing);
                json.WriteStartArray("restrictions");
                foreach (var r in restrictions) json.WriteStringValue(r.ToString());
                json.WriteEndArray();

                if (hostsCriticalDisk.HasValue) json.WriteBoolean("hostsCriticalDisk", hostsCriticalDisk.Value);
                if (mappedClass is "Display" or "Compute")
                {
                    json.WriteBoolean("isPartitionable", isPartitionable);
                    if (gpuMem?.DedicatedVideoMemory is ulong ded) json.WriteNumber("dedicatedVramBytes", ded);
                    else json.WriteNull("dedicatedVramBytes");
                    if (gpuMem?.SharedSystemMemory is ulong sh) json.WriteNumber("sharedSystemMemoryBytes", sh);
                    else json.WriteNull("sharedSystemMemoryBytes");
                }
            }
            writeBars?.Invoke(json);
        }
        json.WriteEndObject();
    }

    internal static void PciIdentity(Utf8JsonWriter json, string instance)
    {
        string[] parts = instance.Split('\\');
        if (parts.Length < 2) return;
        foreach (var field in new[] { "VEN", "DEV", "SUBSYS", "REV" })
        {
            var token = parts[1].Split('&').FirstOrDefault(s => s.StartsWith(field + "_", StringComparison.OrdinalIgnoreCase));
            int len = field == "SUBSYS" ? 8 : field == "REV" ? 2 : 4;
            if (token?.Length == field.Length + 1 + len &&
                uint.TryParse(token.AsSpan(field.Length + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint id))
                json.WriteNumber(field, id);
        }
    }
}
