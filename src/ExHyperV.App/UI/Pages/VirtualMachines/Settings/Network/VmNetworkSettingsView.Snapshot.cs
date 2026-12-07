#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;

#if DEBUG
public sealed partial class VmNetworkSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 40 && IsBusy; i++)
            await Task.Delay(40);

        Guid swDefault = new("c08cb7b8-9b3c-408e-8e30-5e16a3aeb444");
        Guid swExternal = new("45e8a112-61b4-4d02-a312-90f1224a77b1");
        Guid dev1Id = new("11223344-5566-7788-99aa-bbccddeeff01");
        Guid dev2Id = new("11223344-5566-7788-99aa-bbccddeeff02");

        switches = new Dictionary<Guid, string>
        {
            [swDefault] = "Default Switch",
            [swExternal] = L10n.Sample("外网桥接 2.5GbE", "External Bridge 2.5GbE")
        };
        iovCapacities = new Dictionary<Guid, uint>
        {
            [swDefault] = 0,
            [swExternal] = 8
        };
        switchModes.Clear();
        switchModes[swDefault] = (SwitchMode.NAT, "NAT");
        switchModes[swExternal] = (SwitchMode.Bridge, L10n.Get("Net_Bridged"));

        var nic1 = new VmNetworkAdapter
        {
            Name = L10n.Sample("网络适配器", "Network adapter"),
            IsConnected = true,
            SwitchName = "Default Switch",
            MacAddress = "00:15:5D:01:2A:01",
            IsStaticMac = false,
            IpAddresses = ["172.24.118.42", "fe80::215:5dff:fe01:2a01"],
            VmqEnabled = true,
            SriovEnabled = true,
            BandwidthLimitBitsPerSecond = 1_000_000_000UL,
            VlanMode = VlanOperationMode.Access,
            AccessVlanId = 20,
            DhcpGuardEnabled = true
        };
        var nic2 = new VmNetworkAdapter
        {
            Name = L10n.Sample("管理网卡", "Management adapter"),
            IsConnected = false,
            SwitchName = "",
            MacAddress = "00:15:5D:01:2A:02",
            IsStaticMac = true,
            IpAddresses = []
        };

        // Ensure deterministic DeviceId via reflection on internal Id property if present, or fallback cleanly
        var idProp = typeof(VmNetworkAdapter).GetProperty("Id", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        idProp?.SetValue(nic1, $"Microsoft:{VmId:D}\\{dev1Id:D}");
        idProp?.SetValue(nic2, $"Microsoft:{VmId:D}\\{dev2Id:D}");
        var swProp = typeof(VmNetworkAdapter).GetProperty("SwitchId");
        swProp?.SetValue(nic1, (Guid?)swDefault);

        adapters = (VmNetworkAdapter[])[nic1, nic2];
        generation = 2;
        power = VmState.PoweredOff;
        running = false;
        loading = false;
        loadedSnapshot = true;
        ipRead = IpReadState.Finished;
        adding = false;
        policy = null;

        string key = stage.ToLowerInvariant();
        switch (key)
        {
            case "vm-net-expanded":
                CardExpansion.ExpandNew(VmId, nic1.DeviceId);
                RenderList();
                break;

            case "vm-net-add":
                OpenAdd();
                break;

            case "vm-net-policy-conn":
                OpenPolicy(nic1);
                break;

            case "vm-net-policy-vlan":
                OpenPolicy(nic1);
                SelectTab(PolicyTab.Vlan);
                break;

            case "vm-net-policy-sec":
                OpenPolicy(nic1);
                SelectTab(PolicyTab.Security);
                break;

            default:
                RenderList();
                break;
        }
    }
}
#endif
