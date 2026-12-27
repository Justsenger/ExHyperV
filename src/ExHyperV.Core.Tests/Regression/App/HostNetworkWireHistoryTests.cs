using ExHyperV.App.UI.Pages.Host;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostNetworkWireHistoryTests
{
    private static SwitchInfo MakeSwitch(Guid id, string name) => new()
    {
        Id = id.ToString("D"),
        SwitchName = name,
        SwitchKind = HyperVSwitchKind.Internal,
        SwitchType = SwitchMode.Isolated,
        NatEngine = SwitchNatEngine.None,
        HostPorts = [],
        Uplinks = [],
        NatHostPortIds = []
    };

    private static VmNetworkAdapterUsage MakePort(Guid deviceId, string name, SwitchInfo? sw, bool connected) => new(
        deviceId,
        name,
        sw != null ? Guid.Parse(sw.Id) : null,
        sw?.SwitchName,
        connected,
        false,
        null,
        null,
        null,
        [],
        null,
        null,
        [],
        null,
        null,
        null);

    private static HostNetworkInventory MakeInventory(SwitchInfo[] switches, params (Guid VmId, string Name, VmNetworkAdapterUsage[] Ports)[] vms) => new(
        switches,
        [],
        vms.ToDictionary(v => v.VmId, v => new VmNetworkUsageEntry(v.VmId, v.Name, VmState.Running, v.Ports.ToDictionary(p => p.DeviceId), null)),
        null,
        null);

    [TestMethod]
    public void HistoryCapsAtSixteenStepsAndClearsRedoOnNewAction()
    {
        var history = new HostNetworkWireHistory();
        var vmId = Guid.NewGuid();
        var devId = Guid.NewGuid();
        var swA = MakeSwitch(Guid.NewGuid(), "Switch A");
        var swB = MakeSwitch(Guid.NewGuid(), "Switch B");
        var stateA = new WireEndpointState(true, Guid.Parse(swA.Id), swA.SwitchName);
        var stateB = new WireEndpointState(true, Guid.Parse(swB.Id), swB.SwitchName);

        for (int i = 0; i < 20; i++)
        {
            bool even = i % 2 == 0;
            history.RecordUserAction([new WireChangeItem(vmId, "VM1", devId, "NIC1", even ? stateA : stateB, even ? stateB : stateA)]);
        }

        Assert.AreEqual(HostNetworkWireHistory.MaxSteps, history.UndoCount);
        Assert.AreEqual(0, history.RedoCount);

        var net = MakeInventory([swA, swB], (vmId, "VM1", [MakePort(devId, "NIC1", swA, true)]));
        var undoPlan = history.PopNextPlan(isRedo: false, net);
        Assert.IsTrue(undoPlan.FoundStep);
        Assert.AreEqual(1, undoPlan.Executable.Count);
        Assert.AreEqual(Guid.Parse(swB.Id), undoPlan.Executable[0].Target.SwitchId);
        history.PushOppositeStep(executedRedo: false, [new WireChangeItem(vmId, "VM1", devId, "NIC1", undoPlan.Executable[0].Target, undoPlan.Executable[0].Current)]);
        Assert.AreEqual(1, history.RedoCount);

        // Recording a new user action must clear redo.
        history.RecordUserAction([new WireChangeItem(vmId, "VM1", devId, "NIC1", stateB, new WireEndpointState(false, null, null))]);
        Assert.AreEqual(0, history.RedoCount);
        Assert.AreEqual(HostNetworkWireHistory.MaxSteps, history.UndoCount);
    }

    [TestMethod]
    public void UndoAndRedoRoundTripValidatesLiveTargetsAndHandlesMissingSwitchOrAdapter()
    {
        var history = new HostNetworkWireHistory();
        var vmId = Guid.NewGuid();
        var dev1 = Guid.NewGuid();
        var dev2 = Guid.NewGuid();
        var swA = MakeSwitch(Guid.NewGuid(), "Lab-A");
        var swB = MakeSwitch(Guid.NewGuid(), "Lab-B");
        var stateA = new WireEndpointState(true, Guid.Parse(swA.Id), swA.SwitchName);
        var stateB = new WireEndpointState(true, Guid.Parse(swB.Id), swB.SwitchName);
        var off = new WireEndpointState(false, null, null);

        // Step 1: batch scissors cut of 2 wires (dev1 from swA, dev2 from swB)
        history.RecordUserAction([
            new WireChangeItem(vmId, "VM1", dev1, "NIC1", stateA, off),
            new WireChangeItem(vmId, "VM1", dev2, "NIC2", stateB, off)
        ]);

        // Later swB is deleted; undo should still restore dev1 -> swA and report dev2 missing switch.
        var netWithoutB = MakeInventory([swA], (vmId, "VM1", [MakePort(dev1, "NIC1", null, false), MakePort(dev2, "NIC2", null, false)]));
        var plan = history.PopNextPlan(isRedo: false, netWithoutB);
        Assert.IsTrue(plan.FoundStep);
        Assert.AreEqual(1, plan.Executable.Count);
        Assert.AreEqual(dev1, plan.Executable[0].DeviceId);
        Assert.AreEqual(Guid.Parse(swA.Id), plan.Executable[0].Target.SwitchId);
        Assert.AreEqual(1, plan.Skipped.Count);
        Assert.AreEqual(WireSkipKind.MissingSwitch, plan.Skipped[0].Kind);
        Assert.AreEqual("Lab-B", plan.Skipped[0].TargetSwitchName);

        // Record applied undo onto redo stack and verify redo disconnects dev1 again.
        history.PushOppositeStep(executedRedo: false, [
            new WireChangeItem(vmId, "VM1", dev1, "NIC1", Before: plan.Executable[0].Target, After: plan.Executable[0].Current)
        ]);
        var netAfterUndo = MakeInventory([swA], (vmId, "VM1", [MakePort(dev1, "NIC1", swA, true), MakePort(dev2, "NIC2", null, false)]));
        var redoPlan = history.PopNextPlan(isRedo: true, netAfterUndo);
        Assert.IsTrue(redoPlan.FoundStep);
        Assert.AreEqual(1, redoPlan.Executable.Count);
        Assert.IsFalse(redoPlan.Executable[0].Target.IsConnected);

        // Missing VM/adapter is skipped cleanly without throwing.
        history.RecordUserAction([new WireChangeItem(vmId, "VM1", dev1, "NIC1", off, stateA)]);
        var netVmRemoved = MakeInventory([swA]);
        var missingPlan = history.PopNextPlan(isRedo: false, netVmRemoved);
        Assert.IsTrue(missingPlan.FoundStep);
        Assert.AreEqual(0, missingPlan.Executable.Count);
        Assert.AreEqual(1, missingPlan.Skipped.Count);
        Assert.AreEqual(WireSkipKind.MissingVmOrAdapter, missingPlan.Skipped[0].Kind);
    }

    [TestMethod]
    public void StaleAlreadySatisfiedStepSkipsThroughToNextValidStep()
    {
        var history = new HostNetworkWireHistory();
        var vmId = Guid.NewGuid();
        var devId = Guid.NewGuid();
        var swA = MakeSwitch(Guid.NewGuid(), "Lab-A");
        var swB = MakeSwitch(Guid.NewGuid(), "Lab-B");
        var off = new WireEndpointState(false, null, null);
        var stateA = new WireEndpointState(true, Guid.Parse(swA.Id), swA.SwitchName);
        var stateB = new WireEndpointState(true, Guid.Parse(swB.Id), swB.SwitchName);

        // Step 1: off -> swA; Step 2: swA -> swB
        history.RecordUserAction([new WireChangeItem(vmId, "VM1", devId, "NIC1", off, stateA)]);
        history.RecordUserAction([new WireChangeItem(vmId, "VM1", devId, "NIC1", stateA, stateB)]);

        // Externally switched back to swA already, so Step 2 (target swA) is stale and should advance to Step 1 (target off).
        var liveNet = MakeInventory([swA, swB], (vmId, "VM1", [MakePort(devId, "NIC1", swA, true)]));
        var plan = history.PopNextPlan(isRedo: false, liveNet);
        Assert.IsTrue(plan.FoundStep);
        Assert.AreEqual(1, plan.Executable.Count);
        Assert.IsFalse(plan.Executable[0].Target.IsConnected);
        Assert.AreEqual(0, history.UndoCount);
    }
}
