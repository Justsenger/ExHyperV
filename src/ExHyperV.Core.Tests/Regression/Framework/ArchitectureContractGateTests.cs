using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.App.UI.Shared;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class ArchitectureContractGateTests
{
    private static readonly string[] WriteMethodPrefixes =
    [
        "Set", "Add", "Remove", "Modify", "Update", "Attach", "Detach",
        "Compact", "Convert", "Resize", "Upgrade", "Merge", "Reconnect",
        "Delete", "Apply", "Assign", "Reissue", "Restore", "Grant", "Revoke",
        "Mount", "Dismount",
    ];

    private static readonly IReadOnlyDictionary<string, string> GuardedWriteMethodMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VmBootService.SetBootNumLockAsync"] = "VmBootService.GetNumLockModificationCondition",
            ["VmBootService.SetBootOrderAsync"] = "VmBootService.GetBootOrderModificationCondition",
            ["VmBootService.SetIsoFirstAsync"] = "VmBootService.GetBootOrderModificationCondition",
            ["VmCheckpointService.SetCheckpointsEnabledAsync"] = "VmCheckpointService.GetCheckpointsEnabledModificationCondition",
            ["VmConsoleSupportService.SetConsoleSupportAsync"] = "VmConsoleSupportService.GetModificationCondition",
            ["VmConsoleSupportService.SetLockOnDisconnectAsync"] = "VmConsoleSupportService.GetLockOnDisconnectModificationCondition",
            ["VmDisplaySettingsService.SetResolutionAsync"] = "VmDisplaySettingsService.GetModificationCondition",
            ["VmMemoryService.SetVmMemorySettingsAsync"] = "VmMemoryService.GetModificationCondition",
            ["VmMmioService.SetSettingAsync"] = "VmMmioService.GetModificationCondition",
            ["VmMmioService.UpdateMmioSpaceAsync"] = "VmMmioService.GetModificationCondition",
            ["VmNetworkService.AddNetworkAdapterAsync"] = "VmNetworkService.GetAddAdapterModificationCondition",
            ["VmNetworkService.ApplyBandwidthSettingsAsync"] = "VmNetworkService.GetFeatureModificationCondition",
            ["VmNetworkService.ApplyOffloadSettingsAsync"] = "VmNetworkService.GetFeatureModificationCondition",
            ["VmNetworkService.ApplySecurityAndOffloadSettingsAsync"] = "VmNetworkService.GetFeatureModificationCondition",
            ["VmNetworkService.ApplySecurityAndOffloadSettingsWithResultAsync"] = "VmNetworkService.GetFeatureModificationCondition",
            ["VmNetworkService.ApplySecuritySettingsAsync"] = "VmNetworkService.GetFeatureModificationCondition",
            ["VmNetworkService.ApplyVlanSettingsAsync"] = "VmNetworkService.GetFeatureModificationCondition",
            ["VmNetworkService.RemoveNetworkAdapterAsync"] = "VmNetworkService.GetRemoveAdapterModificationCondition",
            ["VmNetworkService.SetMacAddressAsync"] = "VmNetworkService.GetMacModificationCondition",
            ["VmPcieService.SetBootPciExpressAsync"] = "VmPcieService.GetModificationCondition",
            ["VmPcieService.SetDeviceModeAsync"] = "VmPcieService.GetDeviceModeModificationCondition",
            ["VmPcieService.SetSystemSettingsAsync"] = "VmPcieService.GetModificationCondition",
            ["VmPowerService.SetBatteryEnabledAsync"] = "VmPowerService.GetBatteryModificationCondition",
            ["VmPowerService.SetHibernationEnabledAsync"] = "VmPowerService.GetHibernationModificationCondition",
            ["VmPowerService.SetTurnOffOnGuestRestartAsync"] = "VmPowerService.GetTurnOffOnGuestRestartModificationCondition",
            ["VmProcessorService.SetVmProcessorAsync"] = "VmProcessorService.GetModificationCondition",
            ["VmSecurityService.GrantHostAccessAsync"] = "VmSecurityService.GetKeyChangeCondition",
            ["VmSecurityService.ReissueLocalKeyProtectorAsync"] = "VmSecurityService.GetKeyChangeCondition",
            ["VmSecurityService.RestorePreviousKeyProtectorAsync"] = "VmSecurityService.GetKeyChangeCondition",
            ["VmSecurityService.RevokeHostAccessAsync"] = "VmSecurityService.GetKeyChangeCondition",
            ["VmSecurityService.SetEncryptionAsync"] = "VmSecurityService.GetModificationCondition",
            ["VmSecurityService.SetSecureBootAsync"] = "VmSecurityService.GetModificationCondition",
            ["VmSecurityService.SetSecureBootTemplateAsync"] = "VmSecurityService.GetModificationCondition",
            ["VmSecurityService.SetShieldingAsync"] = "VmSecurityService.GetModificationCondition",
            ["VmSecurityService.SetTpmAsync"] = "VmSecurityService.GetModificationCondition",
            ["VmSecurityService.SetVtpmPolicyAsync"] = "VmSecurityService.GetVtpmPolicyModificationCondition",
            ["VmSerialPortService.SetDebuggerModeAsync"] = "VmSerialPortService.GetModificationCondition",
            ["VmSerialPortService.SetPipePathAsync"] = "VmSerialPortService.GetModificationCondition",
            ["VmSerialPortService.SetPortSettingsAsync"] = "VmSerialPortService.GetModificationCondition",
            ["VmStorageService.CompactDiskAsync"] = "VmStorageService.GetCompactionCondition",
            ["VmStorageService.ConvertVirtualDiskTypeAsync"] = "VmStorageService.InspectDiskAsync",
            ["VmStorageService.MergeDifferencingDiskAsync"] = "VmStorageService.InspectDifferencingChainAsync",
            ["VmStorageService.ModifyDvdDrivePathAsync"] = "VmStorageService.GetMediaModificationCondition",
            ["VmStorageService.ModifyHardDrivePathAsync"] = "VmStorageService.GetMediaModificationCondition",
            ["VmStorageService.ReconnectParentDiskAsync"] = "VmStorageService.InspectDifferencingChainAsync",
            ["VmStorageService.RemoveDriveAsync"] = "VmStorageService.GetRemovalCondition",
            ["VmStorageService.ResizeVirtualDiskAsync"] = "VmStorageService.InspectResizeSafetyAsync",
            ["VmStorageService.SetFullScsiCommandSetEnabledAsync"] = "VmStorageService.GetFullScsiModificationCondition",
            ["VmStorageService.UpgradeVhdToVhdxAsync"] = "VmStorageService.InspectDiskAsync",
        };

    private static readonly IReadOnlyDictionary<string, string> AuditedWriteMethodExemptions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Host-global settings and hardware/network management
            ["HostConsoleService.SetEnhancedSessionModeEnabledAsync"] = "Host-global Hyper-V Enhanced Session Mode policy, not a per-VM state setting.",
            ["HostCpuGroupService.SetCpuCapAsync"] = "Host HCS CPU group policy shared across host workloads.",
            ["HostCpuGroupService.SetIdleProcessorReserveAsync"] = "Host HCS CPU group policy shared across host workloads.",
            ["HostCpuGroupService.SetPriorityAsync"] = "Host HCS CPU group policy shared across host workloads.",
            ["HostCpuGroupService.SetRelativeWeightAsync"] = "Host HCS CPU group policy shared across host workloads.",
            ["HostDiskService.AssignPartitionDriveLetterAsync"] = "Host physical disk partition management operation.",
            ["HostDiskService.DismountVhdxAsync"] = "Host virtual hard disk mount lifecycle operation.",
            ["HostDiskService.MountDiskImageAsync"] = "Host disk image mount lifecycle operation.",
            ["HostDiskService.MountVhdxAsync"] = "Host virtual hard disk mount lifecycle operation.",
            ["HostDiskService.RemovePartitionAccessPathAsync"] = "Host physical disk partition management operation.",
            ["HostDiskService.SetDefaultVirtualHardDiskPathAsync"] = "Host-global Hyper-V default virtual hard disk path.",
            ["HostDiskService.SetDiskOfflineStatusAsync"] = "Host physical disk offline status toggle.",
            ["HostDiskService.SetDiskReadOnlyAsync"] = "Host physical disk read-only status toggle.",
            ["HostNetworkService.SetDynamicMacAddressRangeAsync"] = "Host-global Hyper-V dynamic MAC address pool range.",
            ["HostVolumeAutoMountService.SetEnabledAsync"] = "Host-global Windows volume auto-mount setting.",
            ["HyperVHostService.SetHyperVEnabledAsync"] = "Host Windows optional Hyper-V role toggle.",
            ["HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync"] = "Host-global Hyper-V default VM storage path.",
            ["HyperVNumaService.SetNumaSpanningEnabledAsync"] = "Host-global NUMA spanning setting.",
            ["HyperVSchedulerService.SetSchedulerTypeAsync"] = "Host-global hypervisor scheduler type setting.",
            ["HyperVSwitchService.DeleteSwitchAsync"] = "Host virtual switch deletion lifecycle operation.",
            ["HyperVSwitchService.UpdateSwitchConfigurationAsync"] = "Host virtual switch configuration operation.",

            // VM and host group instance lifecycle
            ["VmDeleteService.DeleteVmAsync"] = "VM deletion lifecycle operation guarded by preview and ownership verification.",
            ["VmGroupService.DeleteAsync"] = "Host VM collection group deletion lifecycle operation.",

            // HostOnlyItems KVP metadata and post-start process affinity restoration
            ["CpuAffinityService.ApplySavedAffinityAfterStartAsync"] = "Post-start worker process affinity restore routine.",
            ["VmConsoleSupportService.SetEnhancedFeaturesAsync"] = "Writes client console redirection preferences into VMCX HostOnlyItems metadata.",
            ["VmMetadataService.RemoveAsync"] = "Removes custom key-value entry from VMCX HostOnlyItems metadata.",
            ["VmMetadataService.SetAsync"] = "Writes custom key-value entry into VMCX HostOnlyItems metadata.",
            ["VmMetadataService.SetOperatingSystemTypeAsync"] = "Writes ExHyperV.OSType tag into VMCX HostOnlyItems metadata.",

            // Checkpoint tree workflow operations guarded by topology predicates
            ["VmCheckpointService.ApplySnapshotAsync"] = "Checkpoint tree operation guarded by CanMutateHistoricalNode and RunCheckpointOperationAsync.",
            ["VmCheckpointService.DeleteSnapshotAsync"] = "Checkpoint tree operation guarded by CanMutateHistoricalNode and RunCheckpointOperationAsync.",
            ["VmCheckpointService.DismountHistoricalDiskAsync"] = "Historical snapshot disk unmount workflow guarded by PrepareHistoricalDiskDismount.",
            ["VmCheckpointService.MergeSnapshotAsync"] = "Checkpoint tree operation guarded by CanMergeHistoricalNode and RunCheckpointOperationAsync.",
            ["VmCheckpointService.MountHistoricalDiskAsync"] = "Historical snapshot disk mount workflow guarded by CanMutateHistoricalNode.",

            // Multi-step storage/network/install operations validated by dedicated planners
            ["VmNetworkService.UpdateConnectionAsync"] = "Adapter virtual switch connection toggle supporting online and offline transitions with ownership verification.",
            ["VmStorageService.AddDriveAsync"] = "Storage attachment creation validated by VmStorageService.PrepareAddRequest and generation/slot planner.",
            ["VmStorageService.DeleteAttachedMediaFileAsync"] = "Media file cleanup following explicit user confirmation and device ownership checks.",
            ["VmStorageService.DetachPhysicalDiskAsync"] = "Physical passthrough disk detach workflow executed under storage lock.",
            ["VmStorageService.ModifyDriveSlotAsync"] = "Storage controller slot move validated by slot planner and VM power state checks.",
            ["WindowsUnattendedInstallService.AttachOrRecoverAsync"] = "Unattended OS install ISO attach and recovery orchestration workflow.",
        };

    private static readonly Regex HtmlEntityPattern = new(
        @"&(?:#\d+|#x[0-9A-Fa-f]+|[A-Za-z][A-Za-z0-9]+);",
        RegexOptions.Compiled);

    private static readonly Regex FileFilterPattern = new(
        @"\*\.[A-Za-z0-9_*]+(?:;\*\.[A-Za-z0-9_*]+)+",
        RegexOptions.Compiled);

    private static readonly Regex AcceptLanguagePattern = new(
        @"^[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8})*(?:,[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8})*;q=0?\.\d+)+$",
        RegexOptions.Compiled);

    private static readonly Regex JsStringLiteralPattern = new(
        @"(['""])((?:\\.|(?!\1).)*)\1",
        RegexOptions.Compiled);

    private static readonly Regex SetSwitchTrueLinePattern = new(
        @"SetSwitch\s*\([^;\r\n]*,\s*true\s*,",
        RegexOptions.Compiled);

    private static readonly Regex Hex16Pattern = new(
        @"^[0-9a-f]{16}$",
        RegexOptions.Compiled);

    [TestMethod]
    public void G1_AllSupportedVmQueryFieldsHaveWorkspaceConditionCoverage()
    {
        var xmlPath = ResolveCoreXmlPath();
        var doc = XDocument.Load(xmlPath);
        var coreAssembly = typeof(VmWorkspaceService).Assembly;

        var supportedXmlMembers = doc
            .Descendants("member")
            .Where(member =>
            {
                string? name = member.Attribute("name")?.Value;
                if (name is null || !name.StartsWith("F:", StringComparison.Ordinal))
                    return false;
                return member
                    .Descendants("modification")
                    .Any(mod => string.Equals(mod.Attribute("kind")?.Value, "supported", StringComparison.Ordinal));
            })
            .Select(member => member.Attribute("name")!.Value[2..])
            .ToHashSet(StringComparer.Ordinal);

        var supportedQueryFields = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in coreAssembly.GetExportedTypes())
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!typeof(VmQueryField).IsAssignableFrom(field.FieldType))
                    continue;
                string xmlKey = $"{type.FullName}.{field.Name}";
                if (supportedXmlMembers.Contains(xmlKey))
                    supportedQueryFields.Add($"{type.Name}.{field.Name}");
            }
        }

        Assert.IsTrue(
            supportedQueryFields.Count > 100,
            $"Expected > 100 supported VmQueryField entries in {xmlPath}, found {supportedQueryFields.Count}.");

        var conditionKeyMap = VmWorkspaceService.QueryFieldConditionKeyMap;
        var defaultSnapshot = VmWorkspaceService.EvaluateConditions(new VmWorkspaceConditionInput());

        var unmappedFields = supportedQueryFields
            .Where(fieldKey => !conditionKeyMap.ContainsKey(fieldKey))
            .ToList();
        Assert.AreEqual(
            0,
            unmappedFields.Count,
            $"Unmapped supported VmQueryField entries: {string.Join(", ", unmappedFields)}");

        var missingSnapshotKeys = conditionKeyMap
            .Where(pair => !defaultSnapshot.Fields.ContainsKey(pair.Value))
            .Select(pair => $"{pair.Key} -> {pair.Value}")
            .ToList();
        Assert.AreEqual(
            0,
            missingSnapshotKeys.Count,
            $"Condition keys absent from VmWorkspaceService.EvaluateConditions: {string.Join(", ", missingSnapshotKeys)}");

        var staleMapEntries = conditionKeyMap.Keys
            .Where(fieldKey => !supportedQueryFields.Contains(fieldKey))
            .ToList();
        Assert.AreEqual(
            0,
            staleMapEntries.Count,
            $"Stale QueryFieldConditionKeyMap entries: {string.Join(", ", staleMapEntries)}");
    }

    [TestMethod]
    public void G1_AllPublicStaticServiceWriteMethodsHaveConditionGuardOrAuditedExemption()
    {
        var coreAssembly = typeof(VmWorkspaceService).Assembly;
        var serviceTypes = coreAssembly
            .GetExportedTypes()
            .Where(type => string.Equals(type.Namespace, "ExHyperV.Services", StringComparison.Ordinal))
            .ToDictionary(type => type.Name, StringComparer.Ordinal);

        var discoveredWrites = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in serviceTypes.Values)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.IsSpecialName)
                    continue;
                if (!method.Name.EndsWith("Async", StringComparison.Ordinal))
                    continue;
                if (WriteMethodPrefixes.Any(prefix => method.Name.StartsWith(prefix, StringComparison.Ordinal)))
                    discoveredWrites.Add($"{type.Name}.{method.Name}");
            }
        }

        Assert.IsTrue(discoveredWrites.Count >= 50, $"Expected >= 50 static service write methods, found {discoveredWrites.Count}.");

        var overlaps = GuardedWriteMethodMap.Keys
            .Intersect(AuditedWriteMethodExemptions.Keys, StringComparer.Ordinal)
            .ToList();
        Assert.AreEqual(0, overlaps.Count, $"Methods listed in both guarded and exempt maps: {string.Join(", ", overlaps)}");

        var unmapped = discoveredWrites
            .Where(key => !GuardedWriteMethodMap.ContainsKey(key) && !AuditedWriteMethodExemptions.ContainsKey(key))
            .ToList();
        Assert.AreEqual(0, unmapped.Count, $"Unmapped public static write methods: {string.Join(", ", unmapped)}");

        var staleGuarded = GuardedWriteMethodMap.Keys
            .Where(key => !discoveredWrites.Contains(key))
            .ToList();
        Assert.AreEqual(0, staleGuarded.Count, $"Stale GuardedWriteMethodMap entries: {string.Join(", ", staleGuarded)}");

        var staleExempt = AuditedWriteMethodExemptions.Keys
            .Where(key => !discoveredWrites.Contains(key))
            .ToList();
        Assert.AreEqual(0, staleExempt.Count, $"Stale AuditedWriteMethodExemptions entries: {string.Join(", ", staleExempt)}");

        var invalidGuards = new List<string>();
        foreach (var (writeKey, guardKey) in GuardedWriteMethodMap)
        {
            string[] parts = guardKey.Split('.');
            if (parts.Length != 2
                || !serviceTypes.TryGetValue(parts[0], out var guardType)
                || !(parts[1].StartsWith("Get", StringComparison.Ordinal) && parts[1].Contains("Condition", StringComparison.Ordinal)
                     || parts[1].StartsWith("Inspect", StringComparison.Ordinal))
                || guardType.GetMethods(BindingFlags.Public | BindingFlags.Static).All(m => m.Name != parts[1]))
            {
                invalidGuards.Add($"{writeKey} -> {guardKey}");
            }
        }
        Assert.AreEqual(0, invalidGuards.Count, $"Missing or invalid guard methods: {string.Join(", ", invalidGuards)}");

        var emptyJustifications = AuditedWriteMethodExemptions
            .Where(pair => string.IsNullOrWhiteSpace(pair.Value) || ContainsForbiddenPunctuation(pair.Value))
            .Select(pair => pair.Key)
            .ToList();
        Assert.AreEqual(0, emptyJustifications.Count, $"Invalid exemption justifications: {string.Join(", ", emptyJustifications)}");
    }

    [TestMethod]
    public void G2_WinUiViewsContainNoHardcodedSetSwitchTrueOrRawErrorInvalidOperation()
    {
        string repoRoot = LocateRepoRoot();
        string uiRoot = Path.Combine(repoRoot, "src", "ExHyperV.App", "UI");
        Assert.IsTrue(Directory.Exists(uiRoot), $"WinUI UI directory not found: {uiRoot}");

        var csFiles = Directory
            .EnumerateFiles(uiRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifactPath(path))
            .ToList();
        Assert.IsTrue(csFiles.Count > 20, $"Expected > 20 UI .cs files, found {csFiles.Count}.");

        var violations = new List<string>();

        foreach (string file in csFiles)
        {
            string relative = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            string source = File.ReadAllText(file);
            string[] lines = source.Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                if (SetSwitchTrueLinePattern.IsMatch(lines[i]))
                    violations.Add($"{relative}:{i + 1} hardcoded SetSwitch(..., true, ...)");
            }

            var tree = CSharpSyntaxTree.ParseText(source);
            var root = tree.GetRoot();

            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                string? methodName = invocation.Expression switch
                {
                    IdentifierNameSyntax id => id.Identifier.ValueText,
                    MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
                    _ => null,
                };
                if (!string.Equals(methodName, "SetSwitch", StringComparison.Ordinal))
                    continue;

                var args = invocation.ArgumentList.Arguments;
                for (int i = 0; i < args.Count; i++)
                {
                    var arg = args[i];
                    bool isEditableSlot = (arg.NameColon is null && i == 2)
                        || string.Equals(arg.NameColon?.Name.Identifier.ValueText, "editable", StringComparison.Ordinal);
                    if (isEditableSlot && arg.Expression.IsKind(SyntaxKind.TrueLiteralExpression))
                    {
                        int lineNum = tree.GetLineSpan(arg.Span).StartLinePosition.Line + 1;
                        violations.Add($"{relative}:{lineNum} hardcoded SetSwitch editable: true");
                    }
                }
            }

            foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                string typeText = creation.Type.ToString();
                if (!string.Equals(typeText, "InvalidOperationException", StringComparison.Ordinal)
                    && !string.Equals(typeText, "System.InvalidOperationException", StringComparison.Ordinal))
                {
                    continue;
                }

                if (creation.ArgumentList is null)
                    continue;

                foreach (var access in creation.ArgumentList.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
                {
                    if (!string.Equals(access.Name.Identifier.ValueText, "Error", StringComparison.Ordinal))
                        continue;
                    if (IsSanitizedOrNullCheckErrorUsage(access))
                        continue;

                    int lineNum = tree.GetLineSpan(access.Span).StartLinePosition.Line + 1;
                    violations.Add($"{relative}:{lineNum} raw .Error passed to InvalidOperationException: {access}");
                }
            }
        }

        Assert.AreEqual(0, violations.Count, $"G2 WinUI view violations:\n{string.Join("\n", violations)}");
    }

    [TestMethod]
    public void G2_UserFacingLocalizationAndDesignDocsContainZeroForbiddenPunctuation()
    {
        string repoRoot = LocateRepoRoot();
        var violations = new List<string>();

        string[] resxDirectories =
        [
            Path.Combine(repoRoot, "src", "ExHyperV.App", "Localization"),
            Path.Combine(repoRoot, "src", "ExHyperV.Core", "Properties"),
            Path.Combine(repoRoot, "src", "ExHyperV.Server", "Localization"),
            Path.Combine(repoRoot, "src", "ExHyperV.Mcp", "Localization"),
        ];

        int resxFileCount = 0;
        foreach (string dir in resxDirectories)
        {
            Assert.IsTrue(Directory.Exists(dir), $"Expected localization directory missing: {dir}");
            foreach (string resx in Directory.EnumerateFiles(dir, "*.resx", SearchOption.TopDirectoryOnly))
            {
                resxFileCount++;
                string relative = Path.GetRelativePath(repoRoot, resx).Replace('\\', '/');
                var doc = XDocument.Load(resx);
                foreach (var data in doc.Root?.Elements("data") ?? [])
                {
                    string key = data.Attribute("name")?.Value ?? "";
                    string value = data.Element("value")?.Value ?? "";
                    string scrubbed = StripEntitiesAndFileFilters(value);
                    if (ContainsForbiddenPunctuation(scrubbed))
                        violations.Add($"{relative} [{key}] contains forbidden punctuation: {value}");
                }
            }
        }
        Assert.IsTrue(resxFileCount >= 8, $"Expected >= 8 .resx files, found {resxFileCount}.");

        string wowScriptsDir = Path.Combine(repoRoot, "src", "ExHyperV.WoW", "scripts");
        var i18nFiles = Directory.EnumerateFiles(wowScriptsDir, "i18n*.js", SearchOption.TopDirectoryOnly).ToList();
        Assert.IsTrue(i18nFiles.Count >= 2, $"Expected >= 2 WoW i18n*.js files, found {i18nFiles.Count}.");

        foreach (string jsFile in i18nFiles)
        {
            string relative = Path.GetRelativePath(repoRoot, jsFile).Replace('\\', '/');
            string[] lines = File.ReadAllLines(jsFile);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (Match match in JsStringLiteralPattern.Matches(lines[i]))
                {
                    string value = match.Groups[2].Value;
                    if (AcceptLanguagePattern.IsMatch(value))
                        continue;
                    string scrubbed = StripEntitiesAndFileFilters(value);
                    if (ContainsForbiddenPunctuation(scrubbed))
                        violations.Add($"{relative}:{i + 1} contains forbidden punctuation: {value}");
                }
            }
        }

        string designDir = Path.GetFullPath(Path.Combine(repoRoot, "..", "Dev", "ExHyperV", "design"));
        if (Directory.Exists(designDir))
        {
            foreach (string mdFile in Directory.EnumerateFiles(designDir, "*.md", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(mdFile);
                string[] lines = File.ReadAllLines(mdFile);
                for (int i = 0; i < lines.Length; i++)
                {
                    string scrubbed = HtmlEntityPattern.Replace(lines[i], string.Empty);
                    if (ContainsForbiddenPunctuation(scrubbed))
                        violations.Add($"../Dev/ExHyperV/design/{fileName}:{i + 1} contains forbidden punctuation");
                }
            }
        }

        Assert.AreEqual(0, violations.Count, $"G2 forbidden punctuation violations:\n{string.Join("\n", violations)}");
    }

    [TestMethod]
    public void G3_SharedDualUiVectors_VmStatesAndFieldConditionsMatchCore()
    {
        using var doc = LoadDualUiVectors();
        var root = doc.RootElement;

        var allEnumStates = Enum.GetValues<VmState>();
        Assert.AreEqual(23, allEnumStates.Length);

        var vectorStates = new HashSet<VmState>();
        foreach (var entry in root.GetProperty("vmStates").EnumerateArray())
        {
            string stateName = entry.GetProperty("state").GetString()!;
            Assert.IsTrue(Enum.TryParse<VmState>(stateName, ignoreCase: false, out var state), $"Unknown VmState: {stateName}");
            Assert.IsTrue(vectorStates.Add(state), $"Duplicate VmState in vectors: {stateName}");
            Assert.AreEqual(state == VmState.PoweredOff, entry.GetProperty("isPoweredOff").GetBoolean(), $"{stateName}.isPoweredOff");
            Assert.AreEqual(state is VmState.PoweredOff or VmState.Running, entry.GetProperty("isPoweredOffOrRunning").GetBoolean(), $"{stateName}.isPoweredOffOrRunning");
            Assert.AreEqual(state == VmState.Running, entry.GetProperty("isRunning").GetBoolean(), $"{stateName}.isRunning");
        }
        Assert.AreEqual(allEnumStates.Length, vectorStates.Count, "vmStates must cover all 23 VmState values.");

        foreach (var matrixCase in root.GetProperty("stateMatrixFields").EnumerateArray())
        {
            string id = matrixCase.GetProperty("id").GetString()!;
            string fieldKey = matrixCase.GetProperty("fieldKey").GetString()!;
            var allowed = matrixCase.GetProperty("allowedStates")
                .EnumerateArray()
                .Select(item => Enum.Parse<VmState>(item.GetString()!, ignoreCase: false))
                .ToHashSet();
            var context = matrixCase.GetProperty("context");

            foreach (var state in allEnumStates)
            {
                var input = BuildConditionInput(context, state);
                var snapshot = VmWorkspaceService.EvaluateConditions(input);
                Assert.IsTrue(snapshot.Fields.TryGetValue(fieldKey, out var field), $"{id}: missing field {fieldKey}");
                bool expected = allowed.Contains(state);
                Assert.AreEqual(expected, field.CanModify, $"{id} [{fieldKey}] in state {state}");
                if (field.CanModify)
                {
                    Assert.IsNull(field.Reason, $"{id} [{fieldKey}] in state {state} should have null Reason");
                }
                else
                {
                    Assert.IsFalse(string.IsNullOrWhiteSpace(field.Reason), $"{id} [{fieldKey}] in state {state} missing Reason");
                    Assert.IsFalse(ContainsForbiddenPunctuation(field.Reason!), $"{id} [{fieldKey}] Reason contains forbidden punctuation: {field.Reason}");
                }
            }
        }

        foreach (var scenario in root.GetProperty("scenarioFieldConditions").EnumerateArray())
        {
            string id = scenario.GetProperty("id").GetString()!;
            string fieldKey = scenario.GetProperty("fieldKey").GetString()!;
            var state = Enum.Parse<VmState>(scenario.GetProperty("state").GetString()!, ignoreCase: false);
            bool expectedCanModify = scenario.GetProperty("expectedCanModify").GetBoolean();
            var input = BuildConditionInput(scenario.GetProperty("context"), state);

            var snapshot = VmWorkspaceService.EvaluateConditions(input);
            Assert.IsTrue(snapshot.Fields.TryGetValue(fieldKey, out var field), $"{id}: missing field {fieldKey}");
            Assert.AreEqual(expectedCanModify, field.CanModify, $"{id} [{fieldKey}] in state {state}");
            if (!field.CanModify)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(field.Reason), $"{id} missing Reason");
                Assert.IsFalse(ContainsForbiddenPunctuation(field.Reason!), $"{id} Reason contains forbidden punctuation: {field.Reason}");
            }
        }

        // VmRevision determinism and sensitivity checks
        var vmId = Guid.Parse("3B92533F-BB6A-42A1-ABB2-52ED18FD7974");
        var revInputA = new VmWorkspaceConditionInput
        {
            VmId = vmId,
            State = VmState.PoweredOff,
            Generation = 2,
            ConfigurationVersion = "12.0",
            IsIntelHost = true,
            IsArm64Host = false,
            ProcessorSettings = new VmProcessorSettings { Count = 4, SupportedProps = ["Limit", "VirtualQuantity"] },
            MemorySettings = new VmMemorySettings { Startup = 4096, SupportedProps = ["Weight", "VirtualQuantity"] },
        };
        var revInputB = new VmWorkspaceConditionInput
        {
            VmId = vmId,
            State = VmState.PoweredOff,
            Generation = 2,
            ConfigurationVersion = "12.0",
            IsIntelHost = true,
            IsArm64Host = false,
            ProcessorSettings = new VmProcessorSettings { Count = 4, SupportedProps = ["VirtualQuantity", "Limit"] },
            MemorySettings = new VmMemorySettings { Startup = 4096, SupportedProps = ["VirtualQuantity", "Weight"] },
        };
        string revA = VmWorkspaceService.EvaluateConditions(revInputA).VmRevision;
        string revB = VmWorkspaceService.EvaluateConditions(revInputB).VmRevision;
        StringAssert.Matches(revA, Hex16Pattern);
        Assert.AreEqual(revA, revB, "Equivalent inputs with differently ordered SupportedProps must yield identical VmRevision.");

        revInputB.State = VmState.Running;
        Assert.AreNotEqual(revA, VmWorkspaceService.EvaluateConditions(revInputB).VmRevision, "Changing State must change VmRevision.");
        revInputB.State = VmState.PoweredOff;

        revInputB.Generation = 1;
        Assert.AreNotEqual(revA, VmWorkspaceService.EvaluateConditions(revInputB).VmRevision, "Changing Generation must change VmRevision.");
        revInputB.Generation = 2;

        revInputB.ConfigurationVersion = "11.0";
        Assert.AreNotEqual(revA, VmWorkspaceService.EvaluateConditions(revInputB).VmRevision, "Changing ConfigurationVersion must change VmRevision.");
    }

    [TestMethod]
    public void G3_SharedDualUiVectors_ErrorCleaningMatchesCoreErrorPresenter()
    {
        using var doc = LoadDualUiVectors();
        foreach (var entry in doc.RootElement.GetProperty("errorCleaning").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            var culture = CultureInfo.GetCultureInfo(entry.GetProperty("culture").GetString()!);
            string raw = entry.GetProperty("raw").GetString()!;
            string expectedSummary = entry.GetProperty("expectedSummary").GetString()!;

            PresentedError presented = raw.Contains("%%", StringComparison.Ordinal)
                ? CoreErrorPresenter.Present(
                    ApiResponse.Fail(raw, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
                        .WithDiagnostic(CoreErrorCode.MethodFailed, raw),
                    culture)
                : CoreErrorPresenter.PresentRaw(raw, ApiErrorKind.OperationFailed, culture: culture);

            Assert.AreEqual(expectedSummary, presented.Summary, $"{id}: Summary mismatch");

            if (entry.TryGetProperty("expectedDetail", out var expectedDetailProp))
                Assert.AreEqual(expectedDetailProp.GetString(), presented.Detail, $"{id}: Detail mismatch");

            if (entry.TryGetProperty("detailMustContain", out var mustContainProp))
            {
                foreach (var snippet in mustContainProp.EnumerateArray())
                    StringAssert.Contains(presented.Detail, snippet.GetString()!, $"{id}: Detail missing snippet");
            }

            if (entry.TryGetProperty("mustNotContain", out var mustNotContainProp))
            {
                foreach (var forbidden in mustNotContainProp.EnumerateArray())
                {
                    string token = forbidden.GetString()!;
                    Assert.IsFalse(presented.Summary.Contains(token, StringComparison.Ordinal), $"{id}: Summary contains forbidden token '{token}'");
                    Assert.IsFalse(presented.Detail.Contains(token, StringComparison.Ordinal), $"{id}: Detail contains forbidden token '{token}'");
                }
            }
        }
    }

    [TestMethod]
    public void G3_SharedDualUiVectors_BinaryStorageUnitsAndUmaThresholdMatch()
    {
        using var doc = LoadDualUiVectors();
        var root = doc.RootElement;
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var units = root.GetProperty("binaryStorageUnits");
            foreach (var item in units.GetProperty("fromBytes").EnumerateArray())
            {
                long bytes = item.GetProperty("bytes").GetInt64();
                int maxDecimals = item.GetProperty("maxDecimals").GetInt32();
                string expected = item.GetProperty("expected").GetString()!;
                string actual = ByteSizeFormatter.FormatBytes(bytes, binary: true, maxDecimals: maxDecimals);
                Assert.AreEqual(expected, actual, $"fromBytes({bytes}, maxDecimals={maxDecimals})");
            }

            foreach (var item in units.GetProperty("fromGiB").EnumerateArray())
            {
                double gib = item.GetProperty("gib").GetDouble();
                int decimals = item.GetProperty("decimals").GetInt32();
                string expected = item.GetProperty("expected").GetString()!;
                string actual = ByteSizeFormatter.FormatFromGiB(gib, binary: true, decimals: decimals);
                Assert.AreEqual(expected, actual, $"fromGiB({gib}, decimals={decimals})");
            }

            var uma = root.GetProperty("umaVram");
            long thresholdBytes = uma.GetProperty("thresholdBytes").GetInt64();
            double thresholdGiB = uma.GetProperty("thresholdGiB").GetDouble();
            Assert.AreEqual(512L * 1024L * 1024L, thresholdBytes);
            Assert.AreEqual(0.5d, thresholdGiB);

            foreach (var item in uma.GetProperty("cases").EnumerateArray())
            {
                bool expectedShared = item.GetProperty("expectedSharedVram").GetBoolean();
                if (item.TryGetProperty("dedicatedBytes", out var bytesProp))
                {
                    long dedicatedBytes = bytesProp.GetInt64();
                    Assert.AreEqual(expectedShared, dedicatedBytes <= thresholdBytes, $"dedicatedBytes={dedicatedBytes}");
                }
                else if (item.TryGetProperty("dedicatedGiB", out var gibProp))
                {
                    double dedicatedGiB = gibProp.GetDouble();
                    Assert.AreEqual(expectedShared, dedicatedGiB <= thresholdGiB, $"dedicatedGiB={dedicatedGiB}");
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [TestMethod]
    public void M3_FixturesMatchDeterministicCoreCatalogByteForByte()
    {
        string repoRoot = LocateRepoRoot();
        string fixturesDir = Path.Combine(repoRoot, "src", "ExHyperV.Core", "Contracts", "Fixtures");
        Assert.IsTrue(Directory.Exists(fixturesDir), $"Fixtures directory not found: {fixturesDir}");

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var expectedFiles = VmWorkspaceFixtureCatalog.BuildFiles();
        Assert.AreEqual(6, expectedFiles.Count, "Expected exactly 6 deterministic fixture files.");

        var actualFileNames = Directory
            .EnumerateFiles(fixturesDir, "*.json", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !string.Equals(name, "extensions.json", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var expectedFileNames = expectedFiles.Keys
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        CollectionAssert.AreEqual(expectedFileNames, actualFileNames, "Unexpected or missing fixture files in Contracts/Fixtures.");

        var byteDrift = new List<string>();
        foreach (var (fileName, expectedText) in expectedFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string fullPath = Path.Combine(fixturesDir, fileName);
            byte[] expectedBytes = utf8NoBom.GetBytes(expectedText);
            byte[] actualBytes = File.ReadAllBytes(fullPath);
            if (actualBytes.Length >= 3 && actualBytes[0] == 0xEF && actualBytes[1] == 0xBB && actualBytes[2] == 0xBF)
                byteDrift.Add($"{fileName}: unexpected UTF-8 BOM");
            if (!actualBytes.AsSpan().SequenceEqual(expectedBytes))
                byteDrift.Add($"{fileName}: byte drift (expected {expectedBytes.Length} B, actual {actualBytes.Length} B)");
        }
        Assert.AreEqual(0, byteDrift.Count, $"Fixture byte drift detected:\n{string.Join("\n", byteDrift)}");

        var baselineFieldKeys = VmWorkspaceService
            .EvaluateConditions(new VmWorkspaceConditionInput())
            .Fields
            .Keys
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        using var bundleDoc = JsonDocument.Parse(expectedFiles[VmWorkspaceFixtureCatalog.BundleFileName]);
        var root = bundleDoc.RootElement;
        Assert.AreEqual(1, root.GetProperty("schemaVersion").GetInt32());

        var presetIds = new List<string>();
        foreach (var presetProp in root.GetProperty("presets").EnumerateObject())
        {
            var preset = presetProp.Value;
            string presetId = preset.GetProperty("id").GetString()!;
            Assert.AreEqual(presetProp.Name, presetId, $"Preset key '{presetProp.Name}' mismatches id '{presetId}'.");
            presetIds.Add(presetId);
            var vms = preset.GetProperty("vms").EnumerateArray().ToList();
            Assert.IsTrue(vms.Count > 0, $"Preset {presetId} must contain at least one VM.");
            foreach (var vm in vms)
            {
                string vmId = vm.GetProperty("id").GetString()!;
                var fields = vm.GetProperty("conditions").GetProperty("fields");
                var actualKeys = fields.EnumerateObject().Select(p => p.Name).OrderBy(k => k, StringComparer.Ordinal).ToList();
                CollectionAssert.AreEqual(baselineFieldKeys, actualKeys, $"Preset {presetId}/{vmId} condition keys mismatch.");
            }
        }
        CollectionAssert.AreEquivalent(
            new[] { "default", "saved-shielded", "suspended-gen2", "off-gen1-x64" },
            presetIds,
            "Bundle preset IDs mismatch.");

        var errorIds = new List<string>();
        foreach (var sampleProp in root.GetProperty("errorSamples").EnumerateObject())
        {
            string sampleId = sampleProp.Value.GetProperty("id").GetString()!;
            Assert.AreEqual(sampleProp.Name, sampleId, $"Error sample key '{sampleProp.Name}' mismatches id '{sampleId}'.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(sampleProp.Value.GetProperty("summary").GetString()), $"{sampleId}.summary");
            Assert.IsFalse(string.IsNullOrWhiteSpace(sampleProp.Value.GetProperty("summaryEn").GetString()), $"{sampleId}.summaryEn");
            errorIds.Add(sampleId);
        }
        CollectionAssert.AreEquivalent(
            new[] { "wmi-battery-running", "access-denied", "outcome-unknown" },
            errorIds,
            "Bundle errorSamples IDs mismatch.");

        var punctViolations = new List<string>();
        CollectJsonPunctuationViolations(root, "$", punctViolations);
        Assert.AreEqual(0, punctViolations.Count, $"Forbidden punctuation in workspace-fixtures.json:\n{string.Join("\n", punctViolations)}");
    }

    [TestMethod]
    public void M3_DesignTokensMatchStylesXamlAndWowCssZeroDrift()
    {
        string repoRoot = LocateRepoRoot();
        string tokensPath = Path.Combine(repoRoot, "src", "ExHyperV.Core", "Contracts", "Tokens.json");
        string stylesPath = Path.Combine(repoRoot, "src", "ExHyperV.App", "Assets", "Styles.xaml");
        string cssPath = Path.Combine(repoRoot, "src", "ExHyperV.WoW", "styles", "ui-design", "01-tokens-shell.css");

        Assert.IsTrue(File.Exists(tokensPath), $"Tokens.json not found: {tokensPath}");
        Assert.IsTrue(File.Exists(stylesPath), $"Styles.xaml not found: {stylesPath}");
        Assert.IsTrue(File.Exists(cssPath), $"01-tokens-shell.css not found: {cssPath}");

        using var tokensDoc = JsonDocument.Parse(File.ReadAllText(tokensPath));
        var root = tokensDoc.RootElement;

        var skipPrefixes = root.GetProperty("dynamicAccentBrushes")
            .GetProperty("skipPrefixes")
            .EnumerateArray()
            .Select(item => item.GetString()!)
            .ToArray();

        var xamlDark = ParseStylesXamlThemeBrushes(stylesPath, "Default");
        var xamlLight = ParseStylesXamlThemeBrushes(stylesPath, "Light");
        var (cssDark, cssLight) = ParseWowCssThemeTokens(cssPath);

        var diffs = new List<string>();
        VerifyThemeTokens("dark", root, xamlDark, cssDark, skipPrefixes, diffs);
        VerifyThemeTokens("light", root, xamlLight, cssLight, skipPrefixes, diffs);
        Assert.AreEqual(0, diffs.Count, $"Design token drift detected:\n{string.Join("\n", diffs)}");

        Assert.IsTrue(root.GetProperty("radii").EnumerateObject().Count() >= 5, "Expected >= 5 radii tokens.");
        Assert.IsTrue(root.GetProperty("fontSizes").EnumerateObject().Count() >= 6, "Expected >= 6 fontSizes tokens.");
        Assert.IsTrue(root.GetProperty("spacing").EnumerateObject().Count() >= 6, "Expected >= 6 spacing tokens.");

        var validFonts = root.GetProperty("fonts")
            .EnumerateObject()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.IsTrue(validFonts.Contains("SegoeFluent"));
        Assert.IsTrue(validFonts.Contains("FluentSystem"));

        var glyphs = root.GetProperty("glyphs");
        var glyphMap = new Dictionary<string, (string Codepoint, string Font)>(StringComparer.Ordinal);
        var glyphErrors = new List<string>();
        foreach (var entry in glyphs.EnumerateObject())
        {
            string codepoint = entry.Value.GetProperty("codepoint").GetString() ?? string.Empty;
            string glyphChar = entry.Value.GetProperty("char").GetString() ?? string.Empty;
            string font = entry.Value.GetProperty("font").GetString() ?? string.Empty;
            string usage = entry.Value.GetProperty("usage").GetString() ?? string.Empty;

            if (!Regex.IsMatch(codepoint, @"^\\u[0-9A-Fa-f]{4}$"))
            {
                glyphErrors.Add($"{entry.Name}: invalid codepoint '{codepoint}'");
                continue;
            }
            int cpValue = int.Parse(codepoint[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (glyphChar.Length != 1 || glyphChar[0] != cpValue)
                glyphErrors.Add($"{entry.Name}: char mismatch for {codepoint}");
            if (!validFonts.Contains(font))
                glyphErrors.Add($"{entry.Name}: unknown font '{font}'");
            if (string.IsNullOrWhiteSpace(usage) || ContainsForbiddenPunctuation(usage))
                glyphErrors.Add($"{entry.Name}: invalid usage text '{usage}'");

            glyphMap[entry.Name] = (codepoint.ToUpperInvariant(), font);
        }
        Assert.AreEqual(0, glyphErrors.Count, $"Glyph metadata errors:\n{string.Join("\n", glyphErrors)}");
        Assert.IsTrue(glyphMap.Count >= 30, $"Expected >= 30 verified glyphs, found {glyphMap.Count}.");

        Assert.AreEqual(("\\UE7B3", "SegoeFluent"), glyphMap["RedEye"]);
        Assert.AreEqual(("\\UED1A", "SegoeFluent"), glyphMap["Hide"]);
        Assert.AreEqual(("\\UE7E8", "SegoeFluent"), glyphMap["PowerButton"]);
        Assert.AreEqual(("\\UE713", "SegoeFluent"), glyphMap["Settings"]);
        Assert.AreEqual(("\\UE70D", "SegoeFluent"), glyphMap["ChevronDown"]);
        Assert.AreEqual(("\\UEAD1", "FluentSystem"), glyphMap["SecurityChip"]);
    }

    [TestMethod]
    public void M3_BilingualResxKeySetsAreSymmetricAndNonEmpty()
    {
        string repoRoot = LocateRepoRoot();
        (string Label, string EnRel, string ZhRel)[] pairs =
        [
            ("App", "src/ExHyperV.App/Localization/Strings.resx", "src/ExHyperV.App/Localization/Strings.zh-CN.resx"),
            ("Core.Resources", "src/ExHyperV.Core/Properties/Resources.resx", "src/ExHyperV.Core/Properties/Resources.zh-CN.resx"),
            ("Core.RuntimeStrings", "src/ExHyperV.Core/Properties/RuntimeStrings.resx", "src/ExHyperV.Core/Properties/RuntimeStrings.zh-CN.resx"),
            ("Server", "src/ExHyperV.Server/Localization/Strings.resx", "src/ExHyperV.Server/Localization/Strings.zh-CN.resx"),
            ("Mcp", "src/ExHyperV.Mcp/Localization/Strings.resx", "src/ExHyperV.Mcp/Localization/Strings.zh-CN.resx"),
        ];

        var issues = new List<string>();
        foreach (var (label, enRel, zhRel) in pairs)
        {
            string enPath = Path.Combine(repoRoot, enRel.Replace('/', Path.DirectorySeparatorChar));
            string zhPath = Path.Combine(repoRoot, zhRel.Replace('/', Path.DirectorySeparatorChar));
            Assert.IsTrue(File.Exists(enPath), $"Missing EN resx: {enPath}");
            Assert.IsTrue(File.Exists(zhPath), $"Missing zh-CN resx: {zhPath}");

            var enMap = ReadResxEntries(enPath, $"{label}(en)", issues);
            var zhMap = ReadResxEntries(zhPath, $"{label}(zh-CN)", issues);
            Assert.IsTrue(enMap.Count > 100, $"{label}: expected > 100 keys, found {enMap.Count}.");

            foreach (string key in enMap.Keys.Except(zhMap.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                issues.Add($"{label}: key missing in zh-CN: {key}");
            foreach (string key in zhMap.Keys.Except(enMap.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                issues.Add($"{label}: key missing in en: {key}");
        }

        Assert.AreEqual(0, issues.Count, $"Bilingual .resx symmetry issues:\n{string.Join("\n", issues)}");
    }

    [TestMethod]
    public void M4_UiSchemaMatchesGeneratedCatalogAndWowCopyWithValidReferences()
    {
        string repoRoot = LocateRepoRoot();
        string sourcePath = Path.Combine(repoRoot, "src", "ExHyperV.Core", "Contracts", "UiSchema.json");
        string wowCopyPath = Path.Combine(repoRoot, "src", "ExHyperV.WoW", "scripts", "ui-schema.json");
        string generatedCsPath = Path.Combine(repoRoot, "src", "ExHyperV.App", "UI", "Schema", "UiSchemaCatalog.g.cs");
        string tokensPath = Path.Combine(repoRoot, "src", "ExHyperV.Core", "Contracts", "Tokens.json");
        string enResxPath = Path.Combine(repoRoot, "src", "ExHyperV.App", "Localization", "Strings.resx");
        string zhResxPath = Path.Combine(repoRoot, "src", "ExHyperV.App", "Localization", "Strings.zh-CN.resx");
        string i18nEnPath = Path.Combine(repoRoot, "src", "ExHyperV.WoW", "scripts", "i18n-en.js");

        Assert.IsTrue(File.Exists(sourcePath), $"Missing UiSchema.json: {sourcePath}");
        Assert.IsTrue(File.Exists(wowCopyPath), $"Missing synced WoW copy ui-schema.json: {wowCopyPath}");
        Assert.IsTrue(File.Exists(generatedCsPath), $"Missing generated UiSchemaCatalog.g.cs: {generatedCsPath}");

        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        byte[] wowCopyBytes = File.ReadAllBytes(wowCopyPath);
        Assert.IsFalse(sourceBytes.Length >= 3 && sourceBytes[0] == 0xEF && sourceBytes[1] == 0xBB && sourceBytes[2] == 0xBF, "UiSchema.json must not have UTF-8 BOM.");
        Assert.IsFalse(wowCopyBytes.Length >= 3 && wowCopyBytes[0] == 0xEF && wowCopyBytes[1] == 0xBB && wowCopyBytes[2] == 0xBF, "ui-schema.json must not have UTF-8 BOM.");
        Assert.IsTrue(
            sourceBytes.AsSpan().SequenceEqual(wowCopyBytes),
            $"WoW synced ui-schema.json drifted from Contracts/UiSchema.json ({wowCopyBytes.Length} B vs {sourceBytes.Length} B). Run `node website/scripts/sync-ui-schema.mjs --write`.");

        string normalizedJson = File.ReadAllText(sourcePath, Encoding.UTF8).Replace("\r\n", "\n");
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        string expectedSha = Convert.ToHexString(SHA256.HashData(utf8NoBom.GetBytes(normalizedJson))).ToLowerInvariant();

        string generatedCs = File.ReadAllText(generatedCsPath, Encoding.UTF8);
        StringAssert.Contains(generatedCs, "namespace ExHyperV.App.UI.Schema;");
        StringAssert.Contains(generatedCs, $"SourceSha256 = \"{expectedSha}\"");
        Assert.IsFalse(generatedCs.Contains("System.Reflection", StringComparison.Ordinal), "UiSchemaCatalog.g.cs must stay zero-reflection for NativeAOT.");
        Assert.IsFalse(generatedCs.Contains("JsonDocument", StringComparison.Ordinal) || generatedCs.Contains("JsonSerializer", StringComparison.Ordinal), "UiSchemaCatalog.g.cs must not use runtime JSON parsing.");
        Assert.IsFalse(generatedCs.Any(ch => ch is >= '\u3400' and <= '\u9FFF'), "UiSchemaCatalog.g.cs must contain zero CJK characters.");

        using var schemaDoc = JsonDocument.Parse(normalizedJson);
        var root = schemaDoc.RootElement;
        Assert.AreEqual(1, root.GetProperty("schemaVersion").GetInt32());

        var punctViolations = new List<string>();
        CollectJsonPunctuationViolations(root, "$", punctViolations);
        Assert.AreEqual(0, punctViolations.Count, $"Forbidden punctuation in UiSchema.json:\n{string.Join("\n", punctViolations)}");

        using var tokensDoc = JsonDocument.Parse(File.ReadAllText(tokensPath, Encoding.UTF8));
        var glyphKeys = tokensDoc.RootElement.GetProperty("glyphs").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        var resxIssues = new List<string>();
        var enResx = ReadResxEntries(enResxPath, "App(en)", resxIssues);
        var zhResx = ReadResxEntries(zhResxPath, "App(zh-CN)", resxIssues);
        Assert.AreEqual(0, resxIssues.Count, string.Join("\n", resxIssues));

        var enDictKeys = ParseWowEnDictKeys(i18nEnPath, "WOW_ONLY_EN_DICT");
        enDictKeys.UnionWith(ParseWowEnDictKeys(Path.Combine(Path.GetDirectoryName(i18nEnPath)!, "i18n-core.g.js"), "CORE_EN_DICT"));
        var conditionKeys = VmWorkspaceService.EvaluateConditions(new VmWorkspaceConditionInput()).Fields.Keys.ToHashSet(StringComparer.Ordinal);

        var coreAssembly = typeof(VmWorkspaceService).Assembly;
        var publicQueryFields = new HashSet<string>(StringComparer.Ordinal);
        var publicMethods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in coreAssembly.GetExportedTypes())
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (typeof(VmQueryField).IsAssignableFrom(field.FieldType))
                    publicQueryFields.Add($"{type.Name}.{field.Name}");
            }
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!method.IsSpecialName)
                    publicMethods.Add($"{type.Name}.{method.Name}");
            }
        }

        var errors = new List<string>();
        var sections = root.GetProperty("sections").EnumerateArray().ToList();
        Assert.IsTrue(sections.Count >= 12, $"Expected >= 12 UiSchema sections, found {sections.Count}.");

        var schemaRenderedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in sections)
        {
            string secId = section.GetProperty("id").GetString()!;
            string renderMode = section.GetProperty("renderMode").GetString()!;
            string secTitleKey = section.GetProperty("titleResxKey").GetString()!;
            if (!enResx.ContainsKey(secTitleKey) || !zhResx.ContainsKey(secTitleKey))
                errors.Add($"section {secId}: missing titleResxKey '{secTitleKey}'");
            if (string.Equals(renderMode, "schema", StringComparison.Ordinal))
                schemaRenderedIds.Add(secId);

            foreach (var item in section.GetProperty("items").EnumerateArray())
            {
                string itemId = item.GetProperty("id").GetString()!;
                string label = $"{secId}.{itemId}";
                string condKey = item.GetProperty("conditionKey").GetString()!;
                if (!conditionKeys.Contains(condKey))
                    errors.Add($"{label}: unknown conditionKey '{condKey}'");

                string? queryField = TryGetString(item, "queryField");
                if (queryField is not null && !publicQueryFields.Contains(queryField))
                    errors.Add($"{label}: unknown queryField '{queryField}'");

                string titleKey = item.GetProperty("titleResxKey").GetString()!;
                if (!enResx.ContainsKey(titleKey) || !zhResx.ContainsKey(titleKey))
                    errors.Add($"{label}: missing titleResxKey '{titleKey}'");

                string? helpKey = TryGetString(item, "helpResxKey");
                if (helpKey is not null && (!enResx.ContainsKey(helpKey) || !zhResx.ContainsKey(helpKey)))
                    errors.Add($"{label}: missing helpResxKey '{helpKey}'");

                string? glyphKey = TryGetString(item, "glyphKey");
                if (glyphKey is not null && !glyphKeys.Contains(glyphKey))
                    errors.Add($"{label}: unknown glyphKey '{glyphKey}'");

                string? writeApi = TryGetString(item, "writeApi");
                if (writeApi is not null && !publicMethods.Contains(writeApi))
                    errors.Add($"{label}: unknown writeApi '{writeApi}'");

                if (string.Equals(renderMode, "schema", StringComparison.Ordinal))
                {
                    string zhTitle = item.GetProperty("zhTitle").GetString()!;
                    string? zhHelp = TryGetString(item, "zhHelp");
                    if (!enDictKeys.Contains(zhTitle))
                        errors.Add($"{label}: zhTitle missing in WoW EN_DICT: '{zhTitle}'");
                    if (!string.IsNullOrEmpty(zhHelp) && !enDictKeys.Contains(zhHelp))
                        errors.Add($"{label}: zhHelp missing in WoW EN_DICT: '{zhHelp}'");
                }
            }
        }

        CollectionAssert.IsSubsetOf(
            new[] { "vm.advanced.power", "vm.advanced.other", "vm.vtpm.policies" },
            schemaRenderedIds.ToArray(),
            "Required first-batch schema-rendered sections missing.");

        var nav = root.GetProperty("navigation");
        foreach (var navGroup in nav.EnumerateObject())
        {
            foreach (var entry in navGroup.Value.EnumerateArray())
            {
                string entryId = entry.GetProperty("id").GetString()!;
                string? titleKey = TryGetString(entry, "titleResxKey");
                if (titleKey is not null && (!enResx.ContainsKey(titleKey) || !zhResx.ContainsKey(titleKey)))
                    errors.Add($"navigation.{navGroup.Name}.{entryId}: missing titleResxKey '{titleKey}'");
                string? glyphKey = TryGetString(entry, "glyphKey");
                if (glyphKey is not null && !glyphKeys.Contains(glyphKey))
                    errors.Add($"navigation.{navGroup.Name}.{entryId}: unknown glyphKey '{glyphKey}'");
            }
        }

        Assert.AreEqual(0, errors.Count, $"UiSchema reference violations:\n{string.Join("\n", errors)}");
    }

    [TestMethod]
    public void M4_ConsoleToolbarAndFullscreenCapsuleMatchUiSchemaWithZeroLegacyIds()
    {
        string repoRoot = LocateRepoRoot();
        string schemaPath = Path.Combine(repoRoot, "src", "ExHyperV.Core", "Contracts", "UiSchema.json");
        string xamlPath = Path.Combine(repoRoot, "src", "ExHyperV.App", "UI", "Pages", "VirtualMachines", "Console", "ConsoleWindow.xaml");
        string astroPath = Path.Combine(repoRoot, "src", "ExHyperV.WoW", "components", "VmConsoleView.astro");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath, Encoding.UTF8));
        var toolbar = schemaDoc.RootElement.GetProperty("consoleToolbar");
        Assert.AreEqual(10, toolbar.GetProperty("titlebarSlotCount").GetInt32());
        Assert.AreEqual(12, toolbar.GetProperty("titlebarButtonCount").GetInt32());
        Assert.AreEqual(5, toolbar.GetProperty("defaultVisibleCount").GetInt32());

        string expectedXamlSwitcher = toolbar.GetProperty("switcher").GetProperty("xamlName").GetString()!;
        string expectedWowSwitcher = toolbar.GetProperty("switcher").GetProperty("wowId").GetString()!;

        var slots = toolbar.GetProperty("titlebarSlots").EnumerateArray().ToList();
        Assert.AreEqual(10, slots.Count, "Expected exactly 10 console titlebar action slots.");

        var expectedXamlActionBtns = slots.SelectMany(s => s.GetProperty("xamlNames").EnumerateArray().Select(e => e.GetString()!)).ToList();
        var expectedWowActionBtns = slots.SelectMany(s => s.GetProperty("wowIds").EnumerateArray().Select(e => e.GetString()!)).ToList();
        Assert.AreEqual(12, expectedXamlActionBtns.Count + 1, "Expected 12 total WinUI console titlebar button IDs including Switcher.");
        Assert.AreEqual(12, expectedWowActionBtns.Count + 1, "Expected 12 total WoW console titlebar button IDs including consoleSwitcherBtn.");

        var capsuleSlots = toolbar.GetProperty("fullscreenCapsuleSlots").EnumerateArray().ToList();
        var expectedXamlCapsule = capsuleSlots.Select(s => s.GetProperty("xamlName").GetString()!).ToList();
        var expectedWowCapsule = capsuleSlots.Select(s => s.GetProperty("wowId").GetString()!).ToList();
        var expectedXamlCapsuleVisible = capsuleSlots.Where(s => s.GetProperty("defaultVisible").GetBoolean()).Select(s => s.GetProperty("xamlName").GetString()!).ToList();
        var expectedWowCapsuleVisible = capsuleSlots.Where(s => s.GetProperty("defaultVisible").GetBoolean()).Select(s => s.GetProperty("wowId").GetString()!).ToList();
        Assert.AreEqual(5, expectedXamlCapsuleVisible.Count, "Expected exactly 5 default-visible fullscreen capsule slots.");

        // Parse ConsoleWindow.xaml
        XNamespace xamlNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var xamlDoc = XDocument.Load(xamlPath);
        var titleStrip = xamlDoc.Descendants().First(el => el.Attribute(xNs + "Name")?.Value == "TitleStrip");
        Assert.IsTrue(titleStrip.Descendants(xamlNs + "Button").Any(b => b.Attribute(xNs + "Name")?.Value == expectedXamlSwitcher), $"Missing XAML switcher {expectedXamlSwitcher}");

        var actionsPanel = xamlDoc.Descendants().First(el => el.Attribute(xNs + "Name")?.Value == "Actions");
        var actualXamlActionBtns = actionsPanel.Descendants(xamlNs + "Button")
            .Select(b => b.Attribute(xNs + "Name")?.Value ?? string.Empty)
            .ToList();
        CollectionAssert.AreEqual(expectedXamlActionBtns, actualXamlActionBtns, "ConsoleWindow.xaml Actions button order drifted from UiSchema.json.");

        var capsuleBorder = xamlDoc.Descendants().First(el => el.Attribute(xNs + "Name")?.Value == "Capsule");
        var capsuleButtons = capsuleBorder.Descendants(xamlNs + "Button").ToList();
        var actualXamlCapsule = capsuleButtons.Select(b => b.Attribute(xNs + "Name")?.Value ?? string.Empty).ToList();
        var actualXamlCapsuleVisible = capsuleButtons
            .Where(b => !string.Equals(b.Attribute("Visibility")?.Value, "Collapsed", StringComparison.Ordinal))
            .Select(b => b.Attribute(xNs + "Name")?.Value ?? string.Empty)
            .ToList();
        CollectionAssert.AreEqual(expectedXamlCapsule, actualXamlCapsule, "ConsoleWindow.xaml Capsule button order drifted from UiSchema.json.");
        CollectionAssert.AreEqual(expectedXamlCapsuleVisible, actualXamlCapsuleVisible, "ConsoleWindow.xaml Capsule default-visible slots drifted from UiSchema.json.");

        // Parse VmConsoleView.astro
        string astro = File.ReadAllText(astroPath, Encoding.UTF8);
        StringAssert.Contains(astro, $"id=\"{expectedWowSwitcher}\"");

        string actionsSection = ExtractHtmlBlockByMarker(astro, "<div class=\"console-actions-bar is-left\">", "<div class=\"console-drag-spacer\"");
        var actualWowActionBtns = Regex.Matches(actionsSection, @"<button\b[^>]*\bid=""([^""]+)""[^>]*>")
            .Select(m => m.Groups[1].Value)
            .ToList();
        CollectionAssert.AreEqual(expectedWowActionBtns, actualWowActionBtns, "VmConsoleView.astro action bar button order drifted from UiSchema.json.");

        string fsSection = ExtractHtmlBlockByMarker(astro, "id=\"consoleFsBar\"", "id=\"consoleFsCustomizeMenu\"");
        var fsButtonMatches = Regex.Matches(fsSection, @"<button\b([^>]*)>");
        var actualWowCapsule = new List<string>();
        var actualWowCapsuleVisible = new List<string>();
        foreach (Match m in fsButtonMatches)
        {
            string attrs = m.Groups[1].Value;
            var idMatch = Regex.Match(attrs, @"\bid=""([^""]+)""");
            if (!idMatch.Success) continue;
            string id = idMatch.Groups[1].Value;
            actualWowCapsule.Add(id);
            if (!Regex.IsMatch(attrs, @"(?:^|\s)hidden(?:\s|$|=)"))
                actualWowCapsuleVisible.Add(id);
        }
        CollectionAssert.AreEqual(expectedWowCapsule, actualWowCapsule, "VmConsoleView.astro #consoleFsBar button order drifted from UiSchema.json.");
        CollectionAssert.AreEqual(expectedWowCapsuleVisible, actualWowCapsuleVisible, "VmConsoleView.astro #consoleFsBar default-visible slots drifted from UiSchema.json.");

        // Scan App UI and WoW for zero forbiddenLegacyIds
        var legacyIds = toolbar.GetProperty("forbiddenLegacyIds").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.AreEqual(8, legacyIds.Count, "Expected 8 forbiddenLegacyIds in UiSchema.json.");

        string wowRoot = Path.Combine(repoRoot, "src", "ExHyperV.WoW");
        string wowSchemaModule = Path.Combine(wowRoot, "data", "ui-schema.js");
        var scanRoots = new[]
        {
            Path.Combine(repoRoot, "src", "ExHyperV.App", "UI"),
            wowRoot,
        };
        var allowedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".cs", ".xaml", ".js", ".astro", ".ts", ".css" };
        var legacyHits = new List<string>();
        foreach (string scanRoot in scanRoots)
        {
            foreach (string file in Directory.EnumerateFiles(scanRoot, "*.*", SearchOption.AllDirectories))
            {
                if (IsBuildArtifactPath(file)) continue;
                if (!allowedExts.Contains(Path.GetExtension(file))) continue;
                if (file.EndsWith("UiSchemaCatalog.g.cs", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(file, wowSchemaModule, StringComparison.OrdinalIgnoreCase)) continue;
                string content = File.ReadAllText(file, Encoding.UTF8);
                foreach (string legacyId in legacyIds)
                {
                    if (content.Contains(legacyId, StringComparison.Ordinal))
                        legacyHits.Add($"{Path.GetRelativePath(repoRoot, file).Replace('\\', '/')} contains '{legacyId}'");
                }
            }
        }
        Assert.AreEqual(0, legacyHits.Count, $"Forbidden legacy console IDs found:\n{string.Join("\n", legacyHits)}");
    }

    [TestMethod]
    public void M4_BespokeCanvasCoreSessionsExistAndExposePublicContracts()
    {
        string repoRoot = LocateRepoRoot();
        string schemaPath = Path.Combine(repoRoot, "src", "ExHyperV.Core", "Contracts", "UiSchema.json");
        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath, Encoding.UTF8));

        var canvases = schemaDoc.RootElement.GetProperty("bespokeCanvases").EnumerateArray().ToList();
        var canvasIds = canvases.Select(c => c.GetProperty("id").GetString()!).ToList();
        CollectionAssert.AreEquivalent(
            new[]
            {
                "overview-charts",
                "host-network-topology",
                "vm-console-stream",
                "checkpoints-tree",
                "gpu-deployment-wizard",
                "pcie-assignment-wizard",
            },
            canvasIds,
            "bespokeCanvases IDs drifted from charter specification.");

        var coreAssembly = typeof(VmWorkspaceService).Assembly;
        var exportedByFullName = coreAssembly
            .GetExportedTypes()
            .Where(t => t.FullName is not null)
            .ToDictionary(t => t.FullName!, StringComparer.Ordinal);

        var declaredSessions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var canvas in canvases)
        {
            string canvasId = canvas.GetProperty("id").GetString()!;
            foreach (var sessionEl in canvas.GetProperty("coreSessions").EnumerateArray())
            {
                string fullName = sessionEl.GetString()!;
                declaredSessions.Add(fullName);
                Assert.IsTrue(
                    exportedByFullName.TryGetValue(fullName, out var sessionType),
                    $"Canvas '{canvasId}' references missing or non-public Core session type '{fullName}'.");
                int publicMemberCount = sessionType.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Length;
                Assert.IsTrue(publicMemberCount > 0, $"Core session type '{fullName}' exposes zero public declared members.");
            }
        }

        CollectionAssert.IsSubsetOf(
            new[]
            {
                "ExHyperV.Services.VmPowerOperationSession",
                "ExHyperV.Services.GpuDeploymentSession",
                "ExHyperV.Services.PcieAssignmentSession",
                "ExHyperV.Services.VmPcieChangeSession",
            },
            declaredSessions.ToArray(),
            "Required Core session state machine types missing from bespokeCanvases.");
    }

    [TestMethod]
    public void M4_WowArtifactsMatchGeneratorAndSharedTranslationsStayExclusive()
    {
        string coreRoot = Path.Combine(LocateRepoRoot(), "src", "ExHyperV.Core");
        WowSyncExport.Sync(coreRoot, write: false);
    }

    private static HashSet<string> ParseWowEnDictKeys(string i18nEnPath, string exportName)
    {
        string raw = File.ReadAllText(i18nEnPath, Encoding.UTF8);
        var match = Regex.Match(raw, $@"(?ms)^export const {exportName} = Object\.freeze\((\{{.*?^\}})\);");
        Assert.IsTrue(match.Success, $"Missing {exportName} declaration in {i18nEnPath}.");
        string jsonObject = match.Groups[1].Value;
        using var doc = JsonDocument.Parse(jsonObject, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                keys.Add(prop.Name);
        }
        return keys;
    }

    private static string ExtractHtmlBlockByMarker(string html, string startMarker, string endMarker)
    {
        int start = html.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing HTML start marker: {startMarker}");
        int end = html.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing HTML end marker: {endMarker}");
        return html[start..end];
    }

    private static void CollectJsonPunctuationViolations(JsonElement element, string path, List<string> violations)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                    CollectJsonPunctuationViolations(prop.Value, $"{path}.{prop.Name}", violations);
                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    CollectJsonPunctuationViolations(item, $"{path}[{index}]", violations);
                    index++;
                }
                break;
            case JsonValueKind.String:
                string value = element.GetString() ?? string.Empty;
                string scrubbed = StripEntitiesAndFileFilters(value);
                if (ContainsForbiddenPunctuation(scrubbed))
                    violations.Add($"{path}: {value}");
                break;
        }
    }

    private static void VerifyThemeTokens(
        string theme,
        JsonElement root,
        IReadOnlyDictionary<string, string> xamlBrushes,
        IReadOnlyDictionary<string, string> cssTokens,
        string[] skipPrefixes,
        List<string> diffs)
    {
        var sharedBrushes = root.GetProperty("brushes").GetProperty(theme);
        var xamlOnlyBrushes = root.GetProperty("xamlOnlyBrushes").GetProperty(theme);
        var wowSurfaceTokens = root.GetProperty("wowSurfaceTokens").GetProperty(theme);

        var knownXamlKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in sharedBrushes.EnumerateObject())
        {
            string expected = NormalizeColorToArgbHex(entry.Value.GetString()!) ?? entry.Value.GetString()!;
            knownXamlKeys.Add(entry.Name);

            if (!cssTokens.TryGetValue(entry.Name, out string? actualCss))
                diffs.Add($"[{theme}] CSS missing --{entry.Name} (expected {expected})");
            else if (!string.Equals(expected, actualCss, StringComparison.Ordinal))
                diffs.Add($"[{theme}] CSS --{entry.Name}: expected {expected}, actual {actualCss}");

            if (xamlBrushes.TryGetValue(entry.Name, out string? actualXaml)
                && !string.Equals(expected, actualXaml, StringComparison.Ordinal))
            {
                diffs.Add($"[{theme}] Styles.xaml {entry.Name}: expected {expected}, actual {actualXaml}");
            }
        }

        foreach (var entry in xamlOnlyBrushes.EnumerateObject())
        {
            string expected = NormalizeColorToArgbHex(entry.Value.GetString()!) ?? entry.Value.GetString()!;
            knownXamlKeys.Add(entry.Name);

            if (!xamlBrushes.TryGetValue(entry.Name, out string? actualXaml))
                diffs.Add($"[{theme}] Styles.xaml missing xamlOnlyBrush {entry.Name} (expected {expected})");
            else if (!string.Equals(expected, actualXaml, StringComparison.Ordinal))
                diffs.Add($"[{theme}] Styles.xaml {entry.Name}: expected {expected}, actual {actualXaml}");
        }

        foreach (var (xamlKey, xamlColor) in xamlBrushes)
        {
            if (skipPrefixes.Any(prefix => xamlKey.StartsWith(prefix, StringComparison.Ordinal))
                || xamlKey.StartsWith("Accent", StringComparison.Ordinal))
            {
                continue;
            }
            if (!knownXamlKeys.Contains(xamlKey))
                diffs.Add($"[{theme}] Tokens.json missing Styles.xaml brush {xamlKey} ({xamlColor})");
        }

        foreach (var entry in wowSurfaceTokens.EnumerateObject())
        {
            string expected = NormalizeColorToArgbHex(entry.Value.GetString()!) ?? entry.Value.GetString()!;
            if (!cssTokens.TryGetValue(entry.Name, out string? actualCss))
                diffs.Add($"[{theme}] CSS missing surface token --{entry.Name} (expected {expected})");
            else if (!string.Equals(expected, actualCss, StringComparison.Ordinal))
                diffs.Add($"[{theme}] CSS --{entry.Name}: expected {expected}, actual {actualCss}");
        }
    }

    private static Dictionary<string, string> ParseStylesXamlThemeBrushes(string stylesPath, string dictionaryKey)
    {
        XNamespace xamlNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(stylesPath);
        var dict = doc
            .Descendants(xamlNs + "ResourceDictionary")
            .FirstOrDefault(el => string.Equals(el.Attribute(xNs + "Key")?.Value, dictionaryKey, StringComparison.Ordinal));
        Assert.IsNotNull(dict, $"Theme dictionary '{dictionaryKey}' not found in {stylesPath}.");

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var brush in dict.Elements(xamlNs + "SolidColorBrush"))
        {
            string? key = brush.Attribute(xNs + "Key")?.Value;
            string? color = brush.Attribute("Color")?.Value;
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(color))
                continue;
            string? normalized = NormalizeColorToArgbHex(color);
            if (normalized is not null)
                result[key] = normalized;
        }
        return result;
    }

    private static (Dictionary<string, string> Dark, Dictionary<string, string> Light) ParseWowCssThemeTokens(string cssPath)
    {
        string raw = File.ReadAllText(cssPath);
        string noComments = Regex.Replace(raw, @"/\*[\s\S]*?\*/", string.Empty);
        var dark = new Dictionary<string, string>(StringComparer.Ordinal);
        var light = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (Match block in Regex.Matches(noComments, @"([^{}]+)\{([^{}]*)\}"))
        {
            string selectorText = block.Groups[1].Value;
            var selectors = selectorText
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Dictionary<string, string>? target = null;
            if (selectors.Any(sel => string.Equals(sel, ".winui-window[data-theme=\"light\"]", StringComparison.Ordinal)))
                target = light;
            else if (selectors.Any(sel => string.Equals(sel, ".winui-window", StringComparison.Ordinal)))
                target = dark;

            if (target is null)
                continue;

            foreach (Match decl in Regex.Matches(block.Groups[2].Value, @"--([A-Za-z0-9_-]+)\s*:\s*([^;]+);"))
            {
                string name = decl.Groups[1].Value.Trim();
                string value = decl.Groups[2].Value.Trim();
                string? normalized = NormalizeColorToArgbHex(value);
                if (normalized is not null)
                    target[name] = normalized;
            }
        }

        Assert.IsTrue(dark.Count >= 33, $"Expected >= 33 dark CSS color tokens, found {dark.Count}.");
        Assert.IsTrue(light.Count >= 33, $"Expected >= 33 light CSS color tokens, found {light.Count}.");
        return (dark, light);
    }

    private static string? NormalizeColorToArgbHex(string input)
    {
        string s = input.Trim();
        if (s.StartsWith('#'))
        {
            string hex = s[1..];
            if (hex.Length == 3 && Regex.IsMatch(hex, "^[0-9A-Fa-f]{3}$"))
            {
                return $"#FF{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}".ToUpperInvariant();
            }
            if (hex.Length == 6 && Regex.IsMatch(hex, "^[0-9A-Fa-f]{6}$"))
            {
                return $"#FF{hex}".ToUpperInvariant();
            }
            if (hex.Length == 8 && Regex.IsMatch(hex, "^[0-9A-Fa-f]{8}$"))
            {
                return $"#{hex}".ToUpperInvariant();
            }
            return null;
        }

        var rgba = Regex.Match(
            s,
            @"^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*[,/]\s*([\d.]+))?\s*\)$",
            RegexOptions.IgnoreCase);
        if (!rgba.Success)
            return null;

        int r = ClampByte((int)Math.Round(double.Parse(rgba.Groups[1].Value, CultureInfo.InvariantCulture), MidpointRounding.AwayFromZero));
        int g = ClampByte((int)Math.Round(double.Parse(rgba.Groups[2].Value, CultureInfo.InvariantCulture), MidpointRounding.AwayFromZero));
        int b = ClampByte((int)Math.Round(double.Parse(rgba.Groups[3].Value, CultureInfo.InvariantCulture), MidpointRounding.AwayFromZero));
        double alpha = rgba.Groups[4].Success
            ? Math.Clamp(double.Parse(rgba.Groups[4].Value, CultureInfo.InvariantCulture), 0.0, 1.0)
            : 1.0;
        int a = ClampByte((int)Math.Round(alpha * 255.0, MidpointRounding.AwayFromZero));
        return $"#{a:X2}{r:X2}{g:X2}{b:X2}";
    }

    private static int ClampByte(int value) => Math.Clamp(value, 0, 255);

    private static Dictionary<string, string> ReadResxEntries(string path, string label, List<string> issues)
    {
        var doc = XDocument.Load(path);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root?.Elements("data") ?? [])
        {
            string key = data.Attribute("name")?.Value ?? string.Empty;
            string value = data.Element("value")?.Value ?? string.Empty;
            if (string.IsNullOrWhiteSpace(key))
            {
                issues.Add($"{label}: empty data key name");
                continue;
            }
            if (!map.TryAdd(key, value))
                issues.Add($"{label}: duplicate key {key}");
            if (string.IsNullOrWhiteSpace(value))
                issues.Add($"{label}: empty value for key {key}");
            string scrubbed = StripEntitiesAndFileFilters(value);
            if (ContainsForbiddenPunctuation(scrubbed))
                issues.Add($"{label}: forbidden punctuation in key {key}: {value}");
        }
        return map;
    }

    private static VmWorkspaceConditionInput BuildConditionInput(JsonElement context, VmState state)
    {
        var input = new VmWorkspaceConditionInput
        {
            State = state,
            Generation = TryGetInt(context, "generation") ?? 2,
            ConfigurationVersion = TryGetString(context, "vmVersion"),
            IsIntelHost = TryGetNullableBool(context, "isIntelHost"),
            IsArm64Host = TryGetNullableBool(context, "isArm64Host"),
            HardwareIsolationSupported = TryGetNullableBool(context, "hardwareIsolationSupported"),
            BatteryAvailable = TryGetBool(context, "batteryAvailable"),
            HibernationAvailable = TryGetBool(context, "hibernationAvailable"),
            TurnOffOnGuestRestartAvailable = TryGetBool(context, "turnOffOnGuestRestartAvailable"),
            FullScsiAvailable = TryGetBool(context, "fullScsiAvailable"),
            FullScsiEnabled = TryGetBool(context, "fullScsiEnabled"),
            Shielded = TryGetNullableBool(context, "shielded"),
            VbsOptOut = TryGetNullableBool(context, "vbsOptOut"),
            TpmEnabled = TryGetNullableBool(context, "tpmEnabled"),
        };

        if (context.TryGetProperty("processorSupportedProps", out var procProps) && procProps.ValueKind == JsonValueKind.Array)
        {
            var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in procProps.EnumerateArray())
                supported.Add(item.GetString()!);
            input.ProcessorSettings = new VmProcessorSettings { SupportedProps = supported };
        }

        if (context.TryGetProperty("memorySupportedProps", out var memProps) && memProps.ValueKind == JsonValueKind.Array)
        {
            var supported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in memProps.EnumerateArray())
                supported.Add(item.GetString()!);
            input.MemorySettings = new VmMemorySettings
            {
                SupportedProps = supported,
                DynamicMemoryEnabled = TryGetBool(context, "dynamicMemoryEnabled"),
                SgxEnabled = TryGetNullableBool(context, "sgxEnabled"),
            };
        }

        return input;
    }

    private static bool IsSanitizedOrNullCheckErrorUsage(MemberAccessExpressionSyntax access)
    {
        if (access.Parent is ArgumentSyntax arg
            && arg.Parent is ArgumentListSyntax argList
            && argList.Parent is InvocationExpressionSyntax invocation)
        {
            string target = invocation.Expression.ToString();
            return target is "string.IsNullOrWhiteSpace"
                or "string.IsNullOrEmpty"
                or "String.IsNullOrWhiteSpace"
                or "String.IsNullOrEmpty"
                or "CoreMessageResolver.PresentRaw"
                or "CoreErrorPresenter.PresentRaw"
                or "CoreErrorPresenter.FormatWmiText";
        }
        return false;
    }

    private static string StripEntitiesAndFileFilters(string text)
    {
        string noFilters = FileFilterPattern.Replace(text, string.Empty);
        return HtmlEntityPattern.Replace(noFilters, string.Empty);
    }

    private static bool ContainsForbiddenPunctuation(string text) =>
        text.IndexOfAny([';', '\uFF1B', '\u00B7']) >= 0;

    private static bool IsBuildArtifactPath(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
        || path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static int? TryGetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number ? prop.GetInt32() : null;

    private static string? TryGetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static bool TryGetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static bool? TryGetNullableBool(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var prop))
            return null;
        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static JsonDocument LoadDualUiVectors()
    {
        string path = Path.Combine(
            LocateRepoRoot(),
            "src",
            "ExHyperV.Core",
            "Contracts",
            "TestVectors",
            "dual-ui-vectors.json");
        Assert.IsTrue(File.Exists(path), $"Shared G3 test vectors not found: {path}");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static string ResolveCoreXmlPath()
    {
        string outputCandidate = Path.Combine(AppContext.BaseDirectory, "ExHyperV.Core.xml");
        if (File.Exists(outputCandidate))
            return outputCandidate;

        string repoRoot = LocateRepoRoot();
        string[] fallbacks =
        [
            Path.Combine(repoRoot, "src", "ExHyperV.Core", "bin", "Debug", "net11.0-windows", "ExHyperV.Core.xml"),
            Path.Combine(repoRoot, "src", "ExHyperV.Core", "bin", "Release", "net11.0-windows", "ExHyperV.Core.xml"),
        ];
        foreach (string candidate in fallbacks)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        Assert.Fail($"Unable to locate ExHyperV.Core.xml (checked {outputCandidate} and repo bin paths).");
        return string.Empty;
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "ExHyperV.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        Assert.Fail($"Unable to locate repo root containing src/ExHyperV.sln from {AppContext.BaseDirectory}.");
        return string.Empty;
    }
}
