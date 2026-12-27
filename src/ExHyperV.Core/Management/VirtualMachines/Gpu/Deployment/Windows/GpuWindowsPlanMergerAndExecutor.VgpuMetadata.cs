using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal static partial class GpuWindowsPlanMergerAndExecutor
{
    internal const int NativeGpuNamePassthroughMinBuild = 19041;
    private const string VmbusVpciBusGuid = "{44c4f61d-4444-4400-9d52-802e27ede19f}";

    internal static bool RequiresLegacyGpuDeviceNameSync(int? guestBuildNumber) =>
        guestBuildNumber is > 0 and < NativeGpuNamePassthroughMinBuild;
    private const string DeviceDriverPropSetGuid = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6}";
    private const uint RegSzType = 1u;
    private const uint RegBinaryType = 3u;
    private const uint DevPropTypeFileTime = 0xFFFF0010u;
    private const uint DevPropTypeString = 0xFFFF0012u;
    private static readonly Regex DriverSlotRegex = new(
        $"^\\{{{Regex.Escape(GpuDriverPromotionBuilder.DisplayClassGuid.Trim('{', '}'))}\\}}\\\\(?<slot>[0-9]{{4}})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex VpciSerialRegex = new(
        @"\bSerial\s+(?<serial>[0-9]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly record struct SavedRawRegistryValue(
        string ParentPath,
        string? ChildKeyName,
        string ValueName,
        bool ExistedBefore,
        bool ChildKeyExistedBefore,
        uint OriginalType,
        byte[] OriginalData);

    private static void ApplyVgpuDriverMetadata(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        IReadOnlyCollection<string> controlSets,
        string currentControlSet,
        IReadOnlyList<GpuVgpuDriverMetadataSpec>? metadataSpecs,
        Action<string>? onWarning,
        ref int updatedCurrentControlSetSlots,
        int? guestBuildNumber = null)
    {
        if (metadataSpecs is not { Count: > 0 })
            return;

        bool syncLegacyDeviceName = RequiresLegacyGpuDeviceNameSync(guestBuildNumber);

        foreach (string cs in controlSets)
        {
            bool isCurrentCs = cs.Equals(currentControlSet, StringComparison.OrdinalIgnoreCase);
            var claimedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var claimedInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resolvedTargets = new List<(GpuVgpuDriverMetadataSpec Spec, string InstancePath, string ClassPath, string PropertiesPath, string Slot)>();

            bool anyChannelGuided = metadataSpecs.Any(s => !string.IsNullOrWhiteSpace(s.PartitionChannelGuid));
            if (anyChannelGuided)
            {
                foreach (GpuVgpuDriverMetadataSpec spec in metadataSpecs)
                {
                    if (string.IsNullOrWhiteSpace(spec.PartitionChannelGuid) ||
                        !Guid.TryParse(spec.PartitionChannelGuid.Trim(), out Guid channelGuid))
                    {
                        onWarning?.Invoke(SR.Gpu_PartitionChannelGuidMissingWarning(spec.PrimaryPackageName));
                        continue;
                    }

                    if (!TryResolveVgpuTargetByChannelGuid(
                            mountedSystemRoot,
                            mountKeyName,
                            cs,
                            channelGuid,
                            onWarning,
                            out string instancePath,
                            out string classPath,
                            out string propertiesPath,
                            out string slot))
                    {
                        continue;
                    }

                    if (!claimedInstances.Add(instancePath) || !claimedSlots.Add(slot))
                    {
                        onWarning?.Invoke(SR.Gpu_GuestDisplaySlotConflictWarning(cs,slot));
                        resolvedTargets.RemoveAll(t => t.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase));
                        continue;
                    }

                    resolvedTargets.Add((spec, instancePath, classPath, propertiesPath, slot));
                }
            }
            else if (metadataSpecs.Count == 1)
            {
                // Single-GPU offline unit/synthetic path without VMBus channel context: only apply if there is uniquely ONE vrd.inf VEN_1414&DEV_008E instance.
                if (TryResolveUniqueChannelLessVgpuTarget(
                        mountedSystemRoot,
                        mountKeyName,
                        cs,
                        onWarning,
                        out string instancePath,
                        out string classPath,
                        out string propertiesPath,
                        out string slot))
                {
                    resolvedTargets.Add((metadataSpecs[0], instancePath, classPath, propertiesPath, slot));
                }
            }
            else
            {
                onWarning?.Invoke(SR.Gpu_MultiGpuVmbusGuidMissingWarning(cs));
                continue;
            }

            foreach (var target in resolvedTargets)
            {
                if (TryApplyVgpuValuesAtomically(
                        mountedSystemRoot,
                        mountKeyName,
                        target.ClassPath,
                        target.PropertiesPath,
                        target.InstancePath,
                        target.Spec,
                        syncLegacyDeviceName,
                        onWarning) && isCurrentCs)
                {
                    updatedCurrentControlSetSlots++;
                }
            }
        }
    }

    private static bool TryResolveVgpuTargetByChannelGuid(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string cs,
        Guid channelGuid,
        Action<string>? onWarning,
        out string instancePath,
        out string classPath,
        out string propertiesPath,
        out string slot)
    {
        instancePath = string.Empty;
        classPath = string.Empty;
        propertiesPath = string.Empty;
        slot = string.Empty;

        if (!TryResolveVpciInstance(mountedSystemRoot, mountKeyName, cs, channelGuid,
                "VEN_1414&DEV_008E", onWarning, out string pciPath))
            return false;

        return TryValidateVrdInstanceAndProperties(
            mountedSystemRoot,
            mountKeyName,
            cs,
            pciPath,
            onWarning,
            out instancePath,
            out classPath,
            out propertiesPath,
            out slot);
    }

    private static bool TryResolveVpciInstance(RegistryKey mountedSystemRoot, string mountKeyName,
        string cs, Guid channelGuid, string device, Action<string>? onWarning, out string pciPath)
    {
        pciPath = string.Empty;
        if (channelGuid == Guid.Empty) return false;
        string vmbusBusPath = $@"{cs}\Enum\VMBUS\{VmbusVpciBusGuid}";
        using RegistryKey? vmbusBusKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, vmbusBusPath, writable: false);
        if (vmbusBusKey == null)
            return false; // Pending guest first-boot enumeration.

        string bracedGuid = channelGuid.ToString("B");
        string bareGuid = channelGuid.ToString("D");
        string[] matchingVmbusNodes = vmbusBusKey.GetSubKeyNames()
            .Where(name =>
                name.Equals(bracedGuid, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(bareGuid, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("&" + bracedGuid, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("&" + bareGuid, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matchingVmbusNodes.Length == 0)
            return false; // Pending enumeration for this channel.
        if (matchingVmbusNodes.Length > 1)
        {
            onWarning?.Invoke(SR.Gpu_VmbusChannelDuplicateNodesWarning(bracedGuid,cs));
            return false;
        }

        using RegistryKey? vmbusInst = SafeOfflineRegistry.OpenVerifiedSubKey(
            mountedSystemRoot, mountKeyName, $@"{vmbusBusPath}\{matchingVmbusNodes[0]}", writable: false);
        string parentIdPrefix = (vmbusInst?.GetValue("ParentIdPrefix", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(parentIdPrefix))
            return false;

        using RegistryKey? pciRoot = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI", writable: false);
        if (pciRoot == null)
            return false;

        uint expectedSerial = BitConverter.ToUInt32(channelGuid.ToByteArray(), 0);
        var matchedPciPaths = new List<string>();
        foreach (string devName in pciRoot.GetSubKeyNames().Where(n => n.Equals(device, StringComparison.OrdinalIgnoreCase) ||
                     n.StartsWith(device + "&", StringComparison.OrdinalIgnoreCase)))
        {
            using RegistryKey? devKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI\{devName}", writable: false);
            if (devKey == null) continue;
            foreach (string instName in devKey.GetSubKeyNames())
            {
                if (!instName.Equals($"{parentIdPrefix}&0", StringComparison.OrdinalIgnoreCase) &&
                    !instName.StartsWith($"{parentIdPrefix}&", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string candPath = $@"{cs}\Enum\PCI\{devName}\{instName}";
                using RegistryKey? candInst = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candPath, writable: false);
                if (candInst == null) continue;

                // Optional cross-check on Virtual PCI Bus Slot Serial when LocationInformation is present.
                string locInfo = candInst.GetValue("LocationInformation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
                Match serialMatch = VpciSerialRegex.Match(locInfo);
                if (serialMatch.Success && uint.TryParse(serialMatch.Groups["serial"].Value, out uint parsedSerial) && parsedSerial != expectedSerial)
                {
                    onWarning?.Invoke(SR.Gpu_VpciSlotChannelMismatchWarning(parsedSerial, bracedGuid, expectedSerial, candPath));
                    continue;
                }

                matchedPciPaths.Add(candPath);
            }
        }

        if (matchedPciPaths.Count == 0)
            return false;
        if (matchedPciPaths.Count > 1)
        {
            onWarning?.Invoke(SR.Gpu_VgpuParentIdPrefixAmbiguousWarning(parentIdPrefix,cs));
            return false;
        }

        pciPath = matchedPciPaths[0];
        return true;
    }

    private static bool TryResolveUniqueChannelLessVgpuTarget(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string cs,
        Action<string>? onWarning,
        out string instancePath,
        out string classPath,
        out string propertiesPath,
        out string slot)
    {
        instancePath = string.Empty;
        classPath = string.Empty;
        propertiesPath = string.Empty;
        slot = string.Empty;

        using RegistryKey? pciRoot = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI", writable: false);
        if (pciRoot == null)
            return false;

        var candidates = new List<(string InstancePath, string ClassPath, string PropertiesPath, string Slot)>();
        foreach (string devName in pciRoot.GetSubKeyNames().Where(n => n.StartsWith("VEN_1414&DEV_008E", StringComparison.OrdinalIgnoreCase)))
        {
            using RegistryKey? devKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI\{devName}", writable: false);
            if (devKey == null) continue;
            foreach (string instName in devKey.GetSubKeyNames())
            {
                string candPath = $@"{cs}\Enum\PCI\{devName}\{instName}";
                if (TryValidateVrdInstanceAndProperties(
                        mountedSystemRoot,
                        mountKeyName,
                        cs,
                        candPath,
                        onWarning: null,
                        out string vInst,
                        out string vClass,
                        out string vProps,
                        out string vSlot))
                {
                    candidates.Add((vInst, vClass, vProps, vSlot));
                }
            }
        }

        if (candidates.Count == 0)
            return false;
        if (candidates.Count > 1)
        {
            onWarning?.Invoke(SR.Gpu_MultipleVgpuMissingVmbusGuidWarning(cs));
            return false;
        }

        (instancePath, classPath, propertiesPath, slot) = candidates[0];
        return true;
    }

    private static bool TryValidateVrdInstanceAndProperties(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string cs,
        string candidateInstancePath,
        Action<string>? onWarning,
        out string instancePath,
        out string classPath,
        out string propertiesPath,
        out string slot)
    {
        instancePath = string.Empty;
        classPath = string.Empty;
        propertiesPath = string.Empty;
        slot = string.Empty;

        using RegistryKey? instKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candidateInstancePath, writable: false);
        if (instKey == null)
            return false;

        string driver = (instKey.GetValue("Driver", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? string.Empty;
        Match driverMatch = DriverSlotRegex.Match(driver);
        if (!driverMatch.Success)
            return false;

        string candidateSlot = driverMatch.Groups["slot"].Value;
        string candidateClassPath = $@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\{candidateSlot}";
        using RegistryKey? classKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candidateClassPath, writable: false);
        if (classKey == null)
        {
            onWarning?.Invoke(SR.Gpu_VgpuDisplaySlotNotFoundWarning(candidateClassPath));
            return false;
        }

        string infPath = (classKey.GetValue("InfPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? string.Empty;
        if (!infPath.Equals("vrd.inf", StringComparison.OrdinalIgnoreCase))
        {
            onWarning?.Invoke(SR.Gpu_DisplaySlotInfPathMismatchWarning(candidateClassPath,infPath));
            return false;
        }

        string candidatePropsPath = $@"{candidateInstancePath}\Properties\{DeviceDriverPropSetGuid}";
        using RegistryKey? existingProps = SafeOfflineRegistry.OpenProtectedVerifiedSubKey(mountedSystemRoot, mountKeyName, candidatePropsPath, writable: false);
        if (existingProps == null)
        {
            // Device has not finished PnP property population yet; defer to first boot rather than fabricating Properties keys.
            return false;
        }

        instancePath = candidateInstancePath;
        classPath = candidateClassPath;
        propertiesPath = candidatePropsPath;
        slot = candidateSlot;
        return true;
    }

    private static bool TryApplyVgpuValuesAtomically(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string classPath,
        string propertiesPath,
        string instancePath,
        GpuVgpuDriverMetadataSpec spec,
        bool syncLegacyDeviceName,
        Action<string>? onWarning)
    {
        if (spec.DriverDateData is not { Length: 8 })
            return false;

        byte[] expectedDateSz = Encoding.Unicode.GetBytes(spec.DriverDate + "\0");
        byte[] expectedDateBin = spec.DriverDateData.ToArray();
        byte[] expectedVerSz = Encoding.Unicode.GetBytes(spec.DriverVersion + "\0");

        var operations = new List<(string ParentPath, string? ChildKey, string ValueName, uint ExpectedType, byte[] ExpectedBytes)>(7)
        {
            (classPath, null, "DriverDate", RegSzType, expectedDateSz),
            (classPath, null, "DriverDateData", RegBinaryType, expectedDateBin),
            (classPath, null, "DriverVersion", RegSzType, expectedVerSz),
            (propertiesPath, "0002", string.Empty, DevPropTypeFileTime, expectedDateBin),
            (propertiesPath, "0003", string.Empty, DevPropTypeString, expectedVerSz)
        };

        // Windows 10 < 2004 (Build < 19041, e.g. 1903/1909) uses VMBus GETINTERNALADAPTERINFO v0x10 (24B without GPU name)
        // and lacks dxgkrnl!DpiSetDriverVersion; sync PnP DeviceDesc/FriendlyName so Device Manager, dxdiag, and DXGI show the real GPU name.
        if (syncLegacyDeviceName)
        {
            string? deviceDesc = GpuWindowsHostCollector.TryNormalizeHostDeviceDescription(spec.DeviceDescription);
            if (deviceDesc != null)
            {
                byte[] expectedDescSz = Encoding.Unicode.GetBytes(deviceDesc + "\0");
                operations.Add((instancePath, null, "DeviceDesc", RegSzType, expectedDescSz));
                operations.Add((instancePath, null, "FriendlyName", RegSzType, expectedDescSz));
            }
        }

        var undoLog = new List<SavedRawRegistryValue>(operations.Count);
        try
        {
            var pendingWrites = new List<(string ParentPath, string? ChildKey, string ValueName, uint ExpectedType, byte[] ExpectedBytes, SavedRawRegistryValue Snapshot)>(operations.Count);
            foreach (var op in operations)
            {
                string fullKeyPath = op.ChildKey == null ? op.ParentPath : $@"{op.ParentPath}\{op.ChildKey}";
                bool childKeyExisted = true;
                if (op.ChildKey != null)
                {
                    using RegistryKey? existingChild = SafeOfflineRegistry.OpenProtectedVerifiedSubKey(mountedSystemRoot, mountKeyName, fullKeyPath, writable: false);
                    childKeyExisted = existingChild != null;
                }

                uint origType = 0;
                byte[] origBytes = Array.Empty<byte>();
                bool existed = childKeyExisted &&
                               SafeOfflineRegistry.TryQueryRawValue(mountedSystemRoot, mountKeyName, fullKeyPath, op.ValueName, out origType, out origBytes);
                if (!existed)
                {
                    origType = 0;
                    origBytes = Array.Empty<byte>();
                }

                if (existed && origType == op.ExpectedType && origBytes.AsSpan().SequenceEqual(op.ExpectedBytes))
                    continue; // alreadyCurrent — zero write!

                var snapshot = new SavedRawRegistryValue(op.ParentPath, op.ChildKey, op.ValueName, existed, childKeyExisted, origType, origBytes);
                pendingWrites.Add((op.ParentPath, op.ChildKey, op.ValueName, op.ExpectedType, op.ExpectedBytes, snapshot));
            }

            if (pendingWrites.Count == 0)
                return true;

            foreach (var write in pendingWrites)
            {
                if (write.ChildKey == null)
                {
                    int lastSep = write.ParentPath.LastIndexOf('\\');
                    string pPath = lastSep > 0 ? write.ParentPath[..lastSep] : string.Empty;
                    string cKey = lastSep > 0 ? write.ParentPath[(lastSep + 1)..] : write.ParentPath;
                    SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, pPath, cKey, write.ValueName, write.ExpectedType, write.ExpectedBytes);
                }
                else
                {
                    SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, write.ParentPath, write.ChildKey, write.ValueName, write.ExpectedType, write.ExpectedBytes);
                }
                undoLog.Add(write.Snapshot);
            }

            // Read-back verification of all 5 values.
            foreach (var op in operations)
            {
                string fullKeyPath = op.ChildKey == null ? op.ParentPath : $@"{op.ParentPath}\{op.ChildKey}";
                if (!SafeOfflineRegistry.TryQueryRawValue(mountedSystemRoot, mountKeyName, fullKeyPath, op.ValueName, out uint readType, out byte[] readBytes) ||
                    readType != op.ExpectedType ||
                    !readBytes.AsSpan().SequenceEqual(op.ExpectedBytes))
                {
                    throw new IOException(SR.Gpu_RegistryReadBackMismatch(fullKeyPath,op.ValueName));
                }
            }

            return true;
        }
        catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
        {
            for (int i = undoLog.Count - 1; i >= 0; i--)
            {
                SavedRawRegistryValue saved = undoLog[i];
                try
                {
                    if (saved.ExistedBefore)
                    {
                        if (saved.ChildKeyName == null)
                        {
                            int lastSep = saved.ParentPath.LastIndexOf('\\');
                            string pPath = lastSep > 0 ? saved.ParentPath[..lastSep] : string.Empty;
                            string cKey = lastSep > 0 ? saved.ParentPath[(lastSep + 1)..] : saved.ParentPath;
                            SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, pPath, cKey, saved.ValueName, saved.OriginalType, saved.OriginalData);
                        }
                        else
                        {
                            SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, saved.ParentPath, saved.ChildKeyName, saved.ValueName, saved.OriginalType, saved.OriginalData);
                        }
                    }
                    else
                    {
                        SafeOfflineRegistry.DeleteRawValueOrEmptyChildKey(
                            mountedSystemRoot,
                            mountKeyName,
                            saved.ParentPath,
                            saved.ChildKeyName,
                            saved.ValueName,
                            deleteChildKeyIfCreated: !saved.ChildKeyExistedBefore);
                    }
                }
                catch (Exception rollbackEx)
                {
                    onWarning?.Invoke(SR.Gpu_VgpuMetadataRollbackFailedWarning(instancePath,rollbackEx.Message));
                }
            }

            onWarning?.Invoke(SR.Gpu_VgpuMetadataWriteRolledBackWarning(instancePath,ex.Message));
            return false;
        }
    }

    private static bool IsIntelUserModeDriverEntryValueName(string valueName) =>
        valueName.Equals("UserModeDriverName", StringComparison.OrdinalIgnoreCase) ||
        valueName.Equals("UserModeDriverNameWow", StringComparison.OrdinalIgnoreCase) ||
        valueName.Equals("UserModeDriverCompiler", StringComparison.OrdinalIgnoreCase) ||
        valueName.Equals("UserModeDriverCompilerWow", StringComparison.OrdinalIgnoreCase);

    private static bool IsSyntheticNonRenderDisplaySlot(RegistryKey runtimeKey)
    {
        string driverDesc = runtimeKey.GetValue("DriverDesc")?.ToString() ?? string.Empty;
        string providerName = runtimeKey.GetValue("ProviderName")?.ToString() ?? string.Empty;
        string infPath = runtimeKey.GetValue("InfPath")?.ToString() ?? string.Empty;
        string matchingDeviceId = runtimeKey.GetValue("MatchingDeviceId")?.ToString() ?? string.Empty;
        return IsHyperVVideoClassKey(driverDesc, providerName, infPath) ||
               matchingDeviceId.Equals("RdpIdd_IndirectDisplay", StringComparison.OrdinalIgnoreCase) ||
               matchingDeviceId.StartsWith(@"Root\", StringComparison.OrdinalIgnoreCase);
    }
}
