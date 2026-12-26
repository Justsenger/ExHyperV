using System.Management;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmPowerService
{
    private static readonly string[] CppcFields =
    [
        "PerfCpuFreqMinMhz", "PerfCpuFreqDesiredMhz", "PerfCpuEnergyPerformancePreference",
        "PerfCpuAutonomousActivityWindow", "PerfCpuIgnoreHostMaxFrequency"
    ];

    internal static bool ShouldRefreshCppc(Func<string, bool> hasProperty, Func<string, uint?> read, bool ignoreMaximum)
        => CppcFields.All(hasProperty) &&
           (ignoreMaximum || read("PerfCpuFreqMinMhz") is > 0 and < uint.MaxValue ||
            // A desired frequency of zero selects autonomous mode.
            read("PerfCpuFreqDesiredMhz") is < uint.MaxValue ||
            read("PerfCpuEnergyPerformancePreference") is < uint.MaxValue ||
            read("PerfCpuAutonomousActivityWindow") is < uint.MaxValue);

    private static async Task ApplyStartupCppcFrequencyHintsAsync(Guid vmId)
    {
        try
        {
            int build = VmFeatureDiagnostics.GetCurrentHostBuild();
            if (build < 28000 || !VmPerfControlSupportInfo.Read(build).SupportsHints) return;
            // Match the settings writer's lock order and do not replay a stale snapshot.
            var result = await HostAzureFeatureSetService.RunTemporarilyEnabledAsync(() =>
                VmSettingsWriteLock.RunAsync(vmId, () => RefreshCppcAsync(vmId))).ConfigureAwait(false);
            if (!result.Success)
                CoreDiagnostics.Report("StartupCppcRestoreFailed", error: result.Exception, vmId: vmId, metrics: new((int)result.ErrorKind));
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("StartupCppcRestoreFailed", error: ex, vmId: vmId);
        }
    }

    private static async Task<ApiResponse> RefreshCppcAsync(Guid vmId)
    {
        var query = await WmiApi.QueryFirstAsync(
            $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
            setting =>
            {
                using var processors = setting.GetRelated("Msvm_ProcessorSettingData",
                    "Msvm_VirtualSystemSettingDataComponent", null, null, null, null, false, null);
                using var processor = processors.Cast<ManagementObject>().FirstOrDefault();
                if (processor == null || !ShouldRefreshCppc(processor.HasProperty,
                    name => processor.TryGet<uint>(name), processor.TryGet<bool>("PerfCpuIgnoreHostMaxFrequency") == true))
                    return null;
                return processor.GetText(TextFormat.CimDtd20);
            }).ConfigureAwait(false);
        if (!query.Success) return ApiResponse.FromFailure(query);
        if (string.IsNullOrEmpty(query.Data)) return ApiResponse.Ok();
        return await WmiApi.InvokeAsync("SELECT * FROM Msvm_VirtualSystemManagementService",
            "ModifyResourceSettings", input => input["ResourceSettings"] = new[] { query.Data }).ConfigureAwait(false);
    }
}
