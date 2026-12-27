using ExHyperV.Models;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed record WireEndpointState(bool IsConnected, Guid? SwitchId, string? SwitchName);

internal sealed record WireChangeItem(
    Guid VmId,
    string VmName,
    Guid DeviceId,
    string PortName,
    WireEndpointState Before,
    WireEndpointState After);

internal sealed record WireHistoryStep(IReadOnlyList<WireChangeItem> Items);

internal enum WireSkipKind
{
    None,
    MissingVmOrAdapter,
    MissingSwitch,
    AlreadyInTargetState
}

internal sealed record WireReplayItem(
    Guid VmId,
    string VmName,
    Guid DeviceId,
    string PortName,
    WireEndpointState Current,
    WireEndpointState Target);

internal sealed record WireSkippedItem(
    WireSkipKind Kind,
    string VmName,
    string PortName,
    string? TargetSwitchName);

internal sealed record WireReplayPlan(
    bool FoundStep,
    IReadOnlyList<WireReplayItem> Executable,
    IReadOnlyList<WireSkippedItem> Skipped);

internal sealed class HostNetworkWireHistory
{
    internal const int MaxSteps = 16;

    private readonly List<WireHistoryStep> undoStack = [];
    private readonly List<WireHistoryStep> redoStack = [];

    internal int UndoCount => undoStack.Count;
    internal int RedoCount => redoStack.Count;

    internal void Clear()
    {
        undoStack.Clear();
        redoStack.Clear();
    }

    internal static WireEndpointState CaptureLiveEndpointState(HostNetworkInventory? net, Guid vmId, Guid deviceId)
    {
        if (net == null ||
            !net.Vms.TryGetValue(vmId, out var vm) ||
            !vm.Adapters.TryGetValue(deviceId, out var adapter))
            return new WireEndpointState(false, null, null);

        if (adapter.IsConnected == true && adapter.SwitchId is Guid swId)
        {
            var liveSwitch = FindSwitch(net, swId);
            if (liveSwitch != null)
                return new WireEndpointState(true, swId, liveSwitch.SwitchName);
        }
        return new WireEndpointState(false, null, null);
    }

    internal void RecordUserAction(IReadOnlyList<WireChangeItem> items)
    {
        if (items.Count == 0) return;
        PushBounded(undoStack, new WireHistoryStep(items.ToArray()));
        redoStack.Clear();
    }

    internal void PushOppositeStep(bool executedRedo, IReadOnlyList<WireChangeItem> appliedItems)
    {
        if (appliedItems.Count == 0) return;
        PushBounded(executedRedo ? undoStack : redoStack, new WireHistoryStep(appliedItems.ToArray()));
    }

    internal WireReplayPlan PopNextPlan(bool isRedo, HostNetworkInventory net)
    {
        var stack = isRedo ? redoStack : undoStack;
        while (stack.Count > 0)
        {
            var step = stack[^1];
            stack.RemoveAt(stack.Count - 1);

            var executable = new List<WireReplayItem>(step.Items.Count);
            var skipped = new List<WireSkippedItem>();

            foreach (var item in step.Items)
            {
                var target = isRedo ? item.After : item.Before;
                if (!net.Vms.TryGetValue(item.VmId, out var liveVm) ||
                    !liveVm.Adapters.TryGetValue(item.DeviceId, out var liveAdapter))
                {
                    skipped.Add(new WireSkippedItem(WireSkipKind.MissingVmOrAdapter, item.VmName, item.PortName, target.SwitchName));
                    continue;
                }

                string liveVmName = string.IsNullOrWhiteSpace(liveVm.Name) ? item.VmName : liveVm.Name;
                string livePortName = string.IsNullOrWhiteSpace(liveAdapter.Name) ? item.PortName : liveAdapter.Name;
                var liveCurrent = CaptureLiveEndpointState(net, item.VmId, item.DeviceId);

                if (target.IsConnected)
                {
                    if (target.SwitchId is not Guid targetSwId || FindSwitch(net, targetSwId) is not { } liveSwitch)
                    {
                        skipped.Add(new WireSkippedItem(WireSkipKind.MissingSwitch, liveVmName, livePortName, target.SwitchName));
                        continue;
                    }
                    if (liveCurrent.IsConnected && liveCurrent.SwitchId == targetSwId)
                    {
                        skipped.Add(new WireSkippedItem(WireSkipKind.AlreadyInTargetState, liveVmName, livePortName, liveSwitch.SwitchName));
                        continue;
                    }
                    var resolvedTarget = new WireEndpointState(true, targetSwId, liveSwitch.SwitchName);
                    executable.Add(new WireReplayItem(item.VmId, liveVmName, item.DeviceId, livePortName, liveCurrent, resolvedTarget));
                }
                else
                {
                    if (!liveCurrent.IsConnected)
                    {
                        skipped.Add(new WireSkippedItem(WireSkipKind.AlreadyInTargetState, liveVmName, livePortName, null));
                        continue;
                    }
                    executable.Add(new WireReplayItem(item.VmId, liveVmName, item.DeviceId, livePortName, liveCurrent, new WireEndpointState(false, null, null)));
                }
            }

            // If every item in this step was already satisfied externally, silently skip stale no-op and try the next step.
            if (executable.Count == 0 &&
                skipped.Count > 0 &&
                skipped.All(s => s.Kind == WireSkipKind.AlreadyInTargetState) &&
                stack.Count > 0)
            {
                continue;
            }

            return new WireReplayPlan(FoundStep: true, executable, skipped);
        }

        return new WireReplayPlan(FoundStep: false, Array.Empty<WireReplayItem>(), Array.Empty<WireSkippedItem>());
    }

    private static SwitchInfo? FindSwitch(HostNetworkInventory net, Guid switchId) =>
        net.Switches.FirstOrDefault(s => Guid.TryParse(s.Id, out var g) && g == switchId);

    private static void PushBounded(List<WireHistoryStep> stack, WireHistoryStep step)
    {
        stack.Add(step);
        while (stack.Count > MaxSteps)
            stack.RemoveAt(0);
    }
}
