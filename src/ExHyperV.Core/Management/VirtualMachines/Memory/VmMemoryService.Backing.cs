using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmMemoryService
{
    private static bool NeedsPageVersion(bool hasMapping)
        => hasMapping || VmFeatureDiagnostics.GetCurrentHostBuild() >= 29683;

    // A null target is the control-level check. It must leave other selectable sizes available.
    private static VmModificationCondition EvaluatePageSize(HashSet<string>? columns, string? vmVersion, byte? target)
    {
        bool direct = columns?.Contains("BackingPageSize") != false;
        bool legacy = columns?.Contains("HugePagesEnabled") == true;
        if (!direct && !legacy)
            return VmFeatureDiagnostics.EvaluateMissingProperty("HugePagesEnabled", true, vmVersion);
        if (!direct && target == 0)
            return VmModificationCondition.Denied(SR.Memory_HugePagesOnlyBackingUnsupported, ApiErrorKind.Unsupported);

        bool gated = columns != null && direct && NeedsPageVersion(columns.Contains("MappingPageSize"));
        if (gated && (target == 0 || !legacy) && BelowPageVersion(vmVersion))
            return VmModificationCondition.VmConfigVersionTooLow("12.5", vmVersion!.Trim());
        if (target == 2 || !direct || gated)
            return VmFeatureDiagnostics.EvaluateVmVersionRequirement("HugePagesEnabled", true, vmVersion);
        return VmModificationCondition.Allowed;
    }

    private static bool BelowPageVersion(string? version)
        => VmFeatureDiagnostics.TryParseVmVersion(version, out var parsed) && parsed < new Version(12, 5);

    private static void WritePageSize(SettingsValues values, byte pageSize, string? vmVersion)
    {
        bool gated = NeedsPageVersion(values.HasProperty("MappingPageSize"));
        if (values.HasProperty("BackingPageSize") && !(gated && BelowPageVersion(vmVersion)))
        {
            values["BackingPageSize"] = pageSize;
            values.TrySet("MappingPageSize", pageSize);
        }
        else if (pageSize is 1 or 2)
        {
            values.TrySet("HugePagesEnabled", pageSize == 2);
        }
    }

    internal static async Task<ApiResponse> EnsureVirtualNumaAsync(
        Guid vmId, List<OperationStepResult> steps,
        Func<Guid, Task<ApiResponse<bool?>>>? readVirtualNuma = null,
        Func<Guid, bool, Task<ApiResponse>>? setVirtualNuma = null)
    {
        ApiResponse result;
        string step = "ReadVirtualNuma";
        try
        {
            var numa = readVirtualNuma != null
                ? await readVirtualNuma(vmId).ConfigureAwait(false)
                : await WmiApi.QueryFirstAsync(
                    $"SELECT VirtualNumaEnabled FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => obj.TryGet<bool>("VirtualNumaEnabled")).ConfigureAwait(false);
            if (!numa.Success) result = ApiResponse.FromFailure(numa);
            else if (!numa.HasData || numa.Data is null)
                result = ApiResponse.Fail(SR.Memory_VirtualNumaVerifyFailed, kind: ApiErrorKind.Unsupported);
            else if (numa.Data.Value) return ApiResponse.Ok().WithSteps(steps);
            else
            {
                step = "EnableVirtualNuma";
                result = await (setVirtualNuma ?? SetVirtualNumaEnabledAsync)(vmId, true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            result = ex is CoreOperationException op ? op.Result : WmiJobWaiter.FromException(ex, submitted: step == "EnableVirtualNuma");
        }
        steps.Add(OperationStepResult.From(step, result));
        return (result.Success ? result : result.WithDiagnostic(CoreErrorCode.PartialVnumaRestoreFailed, result.Error))
            .WithSteps(steps);
    }
}
