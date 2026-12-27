using ExHyperV.App.Localization;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal static class VmSidebarSyncRules
{
    public static bool MatchesSearch(string name, Guid id, string filter)
    {
        // Preserve the editable text so spaces inside a name can still be typed.
        string query = filter.Trim();
        return query.Length == 0 || name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    public static void ReconcileOrderedCollection<T>(IList<T> target, IReadOnlyList<T> desired, Action<int, int> moveAction)
    {
        for (int index = 0; index < desired.Count; index++)
        {
            var entry = desired[index];
            if (index < target.Count && ReferenceEquals(target[index], entry)) continue;

            int currentIndex = -1;
            for (int search = index + 1; search < target.Count; search++)
            {
                if (ReferenceEquals(target[search], entry))
                {
                    currentIndex = search;
                    break;
                }
            }
            if (currentIndex < 0)
            {
                for (int search = 0; search < Math.Min(index, target.Count); search++)
                {
                    if (ReferenceEquals(target[search], entry))
                    {
                        currentIndex = search;
                        break;
                    }
                }
            }

            if (currentIndex >= 0) moveAction(currentIndex, index);
            else target.Insert(index, entry);
        }

        while (target.Count > desired.Count)
            target.RemoveAt(target.Count - 1);
    }

    public static Guid? ResolveSelectedId(IReadOnlyList<Guid> orderedIds, Guid? currentSelectedId, int preferredFallbackIndex = -1)
    {
        if (orderedIds.Count == 0) return null;
        if (currentSelectedId.HasValue)
        {
            for (int i = 0; i < orderedIds.Count; i++)
            {
                if (orderedIds[i] == currentSelectedId.Value)
                    return orderedIds[i];
            }
        }

        if (preferredFallbackIndex >= 0)
            return orderedIds[Math.Clamp(preferredFallbackIndex, 0, orderedIds.Count - 1)];

        return orderedIds[0];
    }

    public static bool ComputeIsEmptyHost(bool hasLoadedOnce, bool lastLoadSucceeded, int totalVmCount)
        => hasLoadedOnce && lastLoadSucceeded && totalVmCount == 0;

    internal static string? HostIssue(HyperVEnvironmentStatus status)
    {
        if (status.IsReady) return null;
        return L10n.Get(status.FirstIssue switch
        {
            { Stage: HyperVCheckStage.Hypervisor, State: HyperVCheckState.NotReady } => "Host_Env_HvInfo_Inactive",
            { Stage: HyperVCheckStage.Vmms, DiagnosticKind: HyperVDiagnosticKind.NotFound } => "Host_Env_HvInfo_VmmsMissing",
            { Stage: HyperVCheckStage.Vmms, DiagnosticKind: HyperVDiagnosticKind.NotRunning } => "Host_Env_HvInfo_VmmsStopped",
            { Stage: HyperVCheckStage.Vmms, DiagnosticKind: HyperVDiagnosticKind.ServiceDisabled } => "Host_Env_HvInfo_VmmsDisabled",
            { Stage: HyperVCheckStage.Vmms, DiagnosticKind: HyperVDiagnosticKind.ExecutableMissing } => "Host_Env_HvInfo_VmmsExeMissing",
            { Stage: HyperVCheckStage.Wmi, DiagnosticKind: HyperVDiagnosticKind.InvalidNamespace } => "Host_Env_HvInfo_Inactive",
            { Stage: HyperVCheckStage.Wmi } => "Host_Env_HvInfo_WmiError",
            _ => "Host_Env_HvInfo_Unknown"
        });
    }
}
