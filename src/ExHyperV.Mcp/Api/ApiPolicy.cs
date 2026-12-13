using System.Diagnostics.CodeAnalysis;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Api;

public sealed class ApiPolicy(ApiCatalog catalog, McpLaunchOptions launch)
{
    internal bool ReadOnly => launch.ReadOnly || (launch.IncludeQueries &&
        !launch.Tools!.Overlaps(["core_api_call", "core_api_set", "core_event_subscribe"]));
    private readonly Lazy<HashSet<string>> registered = new(() =>
        launch.Definitions.Select(t => t.Name).ToHashSet(StringComparer.Ordinal));
    internal bool HasTool(string name) => registered.Value.Contains(name);

    // Build the index only from registered tools, so a disabled shortcut can never be advertised.
    private readonly Lazy<ILookup<(Type, string), (CoreBindingAttribute Binding, string Tool)>> shortcuts = new(() =>
        launch.Definitions.SelectMany(t => t.Method.GetCustomAttributes<CoreBindingAttribute>()
            .Select(b => (Binding: b, Tool: t.Name))).ToLookup(pair => pair.Binding.Key));

    internal string? PreferredTool(MemberInfo member) =>
        member is MethodInfo { DeclaringType: { } type } method
            ? shortcuts.Value[(type, method.Name)].Where(b => b.Binding.Matches(method))
                .Select(b => b.Tool).SingleOrDefault()
            : null;

    public bool Visible(MemberInfo member)
    {
        if (!catalog.IsClassified(member)) return false;
        string group = catalog.Group(member);
        if (!launch.Toolsets.Contains(group)) return false;
        if (IsBlockedByIsoSandbox(member)) return false;
        if (launch.HasVmAllowlist && IsBlockedByVmScope(member, group)) return false;
        return true;
    }

    public void DemandSecretEnvironment()
    {
        if (ReadOnly) throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyBlocked"));
    }

    public void Demand(MemberInfo member, bool write = false)
    {
        string group = catalog.Group(member);
        if (IsBlockedByIsoSandbox(member))
            throw new UnauthorizedAccessException(L.Get("Policy_IsoSandboxReflectionBlocked"));
        if (launch.HasVmAllowlist && IsBlockedByVmScope(member, group, write))
            throw new UnauthorizedAccessException(L.Get("Policy_VmScopeReflectionBlocked"));
        if (!Visible(member)) throw new UnauthorizedAccessException(L.Format("Policy_GroupDisabled", group));
        if (ReadOnly && (write || !catalog.ContractReviewed || !catalog.IsReadOnly(member)))
            throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyBlocked"));
    }

    // Decoding a model can invoke constructors. Apply the same policy before that invocation.
    public void DemandConstruction(ConstructorInfo constructor)
    {
        if (!Visible(constructor)) throw new UnauthorizedAccessException(L.Get("Policy_ModelGroupDisabled"));
        if (ReadOnly && ApiValuePolicy.HasIdentity(constructor.DeclaringType!))
            throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyIdentityBlocked"));
    }

    private bool IsBlockedByIsoSandbox(MemberInfo member)
        => launch.AllowedIsoPaths is { Count: > 0 } && LocalFilePaths.IsBlockedByIsoSandbox(member);

    private bool IsBlockedByVmScope(MemberInfo member, string group, bool write = false)
    {
        Type? owner = member as Type ?? member.DeclaringType;
        if (owner == typeof(VmGroupService)
            || owner == typeof(HostCpuGroupService)
            || owner == typeof(ExHyperV.Tools.CoreDiagnostics)
            || owner == typeof(SharedBackgroundServices)
            || owner == typeof(HostSystemInfoService) && member.Name == nameof(HostSystemInfoService.TryReadVmMemoryNodePlacements)
            || owner == typeof(HyperVSwitchService) && member.Name is nameof(HyperVSwitchService.GetNetworkInfoAsync)
                or nameof(HyperVSwitchService.GetFullSwitchNetworkStateAsync)
            || owner == typeof(HostCpuGroupService)
            || owner == typeof(HostCpuThreadMonitorService)
            || owner == typeof(HyperVCpuMonitorService) && member.Name != nameof(HyperVCpuMonitorService.GetCoreType)
            || owner == typeof(HostDiskService) && member.Name == nameof(HostDiskService.GetHostDisksAsync))
            return true;
        if (group is "vm" or "devices" or "console" or "utilities") return true;
        if (group is "host" or "core" && (write || !catalog.ContractReviewed || !catalog.IsReadOnly(member)))
            return true;
        return false;
    }
}

// Value snapshots travel as JSON. Objects with behavior or a Core-owned identity keep handles.
internal static class ApiValuePolicy
{
    private static readonly ConcurrentDictionary<Type, bool> Identities = new();

    internal static bool IsHelper(MemberInfo member) => member is MethodInfo method &&
        (method.IsDefined(typeof(CompilerGeneratedAttribute), false) || method.Name is "<Clone>$") &&
        method.Name is "Equals" or "GetHashCode" or "ToString" or "Deconstruct" or "<Clone>$" or "op_Equality" or "op_Inequality";

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only methods of interfaces in the rooted Core assembly are inspected.")]
    internal static bool HasIdentity(Type type) => Identities.GetOrAdd(type, static candidate =>
        typeof(IDisposable).IsAssignableFrom(candidate) || typeof(IAsyncDisposable).IsAssignableFrom(candidate)
        || typeof(Delegate).IsAssignableFrom(candidate)
        || candidate == typeof(BootOrderItem)
        || candidate == typeof(CheckpointNode)
        || candidate == typeof(DiskPartitionInfo)
        || candidate == typeof(HostDiskInfo)
        || candidate == typeof(HostGpuInfo)
        || candidate == typeof(PcieAssignmentTarget)
        || candidate == typeof(PcieDeviceInfo)
        || candidate == typeof(SwitchUpstreamAdapter)
        || candidate == typeof(VmGpuAssignment)
        || candidate == typeof(VmGpuRepairService.StaleGpuPartition)
        || candidate == typeof(VmImportPreview)
        || candidate == typeof(VmNetworkAdapter)
        || candidate == typeof(VmPcieDeviceSetting)
        || typeof(VmQueryField).IsAssignableFrom(candidate)
        || candidate == typeof(VmScreenshotImage)
        || candidate == typeof(VmStorageAttachment)
        || candidate.Name.EndsWith("Session", StringComparison.Ordinal) || candidate.Name.EndsWith("Service", StringComparison.Ordinal)
        || candidate.GetInterfaces().Any(contract => contract.Assembly == ApiCatalog.Core
            && contract.GetMethods().Any(method => !method.IsSpecialName)));
}
