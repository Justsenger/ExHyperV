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
        if (launch.ReadOnly) throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyBlocked"));
    }

    public void Demand(MemberInfo member, bool write = false)
    {
        string group = catalog.Group(member);
        if (IsBlockedByIsoSandbox(member))
            throw new UnauthorizedAccessException(L.Get("Policy_IsoSandboxReflectionBlocked"));
        if (launch.HasVmAllowlist && IsBlockedByVmScope(member, group, write))
            throw new UnauthorizedAccessException(L.Get("Policy_VmScopeReflectionBlocked"));
        if (!Visible(member)) throw new UnauthorizedAccessException(L.Format("Policy_GroupDisabled", group));
        if (launch.ReadOnly && (write || !catalog.ContractReviewed || !catalog.IsReadOnly(member)))
            throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyBlocked"));
    }

    // Decoding a model can invoke constructors. Apply the same policy before that invocation.
    public void DemandConstruction(ConstructorInfo constructor)
    {
        if (!Visible(constructor)) throw new UnauthorizedAccessException(L.Get("Policy_ModelGroupDisabled"));
        if (launch.ReadOnly && ApiValuePolicy.HasIdentity(constructor.DeclaringType!))
            throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyIdentityBlocked"));
    }

    private bool IsBlockedByIsoSandbox(MemberInfo member)
    {
        if (launch.AllowedIsoPaths is not { Count: > 0 }) return false;
        Type? owner = member as Type ?? member.DeclaringType;
        return owner == typeof(IsoBuilderService)
            || owner == typeof(ExHyperV.Vmcx.VmcxDocument)
            || owner == typeof(ExHyperV.Vmcx.VmcxEditSession)
            || owner == typeof(VmImportService)
            || owner == typeof(VmExportService)
            || owner == typeof(VmExportPackagingService)
            || owner == typeof(VmSecurityService) && member.Name is nameof(VmSecurityService.ExportLocalGuardianAsync)
                or nameof(VmSecurityService.GrantHostAccessAsync)
            || owner == typeof(VmStorageService) && (member.Name is nameof(VmStorageService.ModifyDvdDrivePathAsync)
                or nameof(VmStorageService.ModifyHardDrivePathAsync)
                or nameof(VmStorageService.AddDriveAsync)
                or nameof(VmStorageService.PrepareAddRequest)
                or nameof(VmStorageService.ReconnectParentDiskAsync)
                or nameof(VmStorageService.InspectDifferencingChainAsync)
                or nameof(VmStorageService.ExportDifferencingDiskAsync)
                or nameof(VmStorageService.MergeDifferencingDiskAsync)
                or nameof(VmStorageService.GetVirtualDiskSizesAsync)
                or nameof(VmStorageService.GetMediaPathError)
                || member.Name == nameof(VmStorageService.CompactDiskAsync)
                    && member is MethodBase compactMethod
                    && compactMethod.GetParameters().FirstOrDefault()?.ParameterType == typeof(string))
            || owner == typeof(HostDiskService) && member.Name is nameof(HostDiskService.MountDiskImageAsync)
                or nameof(HostDiskService.MountVhdxAsync)
                or nameof(HostDiskService.DismountVhdxAsync)
                or nameof(HostDiskService.SetDefaultVirtualHardDiskPathAsync)
            || owner == typeof(HyperVHostSettingsService) && member.Name == nameof(HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync)
            || owner == typeof(WindowsInstallationMedia) && member.Name == nameof(WindowsInstallationMedia.ProbeAsync);
    }

    private bool IsBlockedByVmScope(MemberInfo member, string group, bool write = false)
    {
        Type? owner = member as Type ?? member.DeclaringType;
        if (owner == typeof(VmGroupService)
            || owner == typeof(HostSystemInfoService) && member.Name == nameof(HostSystemInfoService.TryReadVmMemoryNodePlacements)
            || owner == typeof(HyperVSwitchService) && member.Name is nameof(HyperVSwitchService.GetNetworkInfoAsync)
                or nameof(HyperVSwitchService.GetFullSwitchNetworkStateAsync))
            return true;
        if (group is "vm" or "devices" or "console" or "utilities") return true;
        if (group == "host" && (write || !catalog.ContractReviewed || !catalog.IsReadOnly(member)))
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

    internal static bool HasIdentity(Type type) => Identities.GetOrAdd(type, static candidate =>
        typeof(IDisposable).IsAssignableFrom(candidate) || typeof(IAsyncDisposable).IsAssignableFrom(candidate)
        || typeof(Delegate).IsAssignableFrom(candidate) || candidate == typeof(VmImportPreview)
        || candidate == typeof(VmScreenshotImage)
        || candidate.Name.EndsWith("Session", StringComparison.Ordinal) || candidate.Name.EndsWith("Service", StringComparison.Ordinal)
        || candidate.GetInterfaces().Any(contract => contract.Assembly == ApiCatalog.Core
            && contract.GetMethods().Any(method => !method.IsSpecialName)));
}
