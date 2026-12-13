import { t } from '../i18n.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createNetworkOps(context) {
  const { adapterState, client } = context;

  // ── Network Adapter Operations ──────────────────────────────────────────
  async function reloadVmNetwork(vmId) {
    await context.vmQuery.refreshVmList();
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  function findLatestNetworkAdapter(vmId, adapter) {
    const list =
      adapterState.vmDetailsByVm[vmId]?.networkAdapters ||
      adapterState.liveVms.find((v) => v.id === vmId)?.adapters ||
      [];
    if (!adapter) return adapter;
    const oldHandle = pickField(adapter?._raw || adapter, '$handle');
    if (oldHandle) {
      const byHandle = list.find((a) => pickField(a?._raw || a, '$handle') === oldHandle);
      if (byHandle) return byHandle;
    }
    const matched = list.find((a) =>
      (adapter.id && a.id === adapter.id) ||
      (adapter.macAddress && a.macAddress === adapter.macAddress && a.name === adapter.name)
    );
    return matched || adapter;
  }

  async function callWithNetworkAdapter(vmId, adapter, invokeFn) {
    let current = findLatestNetworkAdapter(vmId, adapter);
    let adapterArg = context.handleStore.rawArg(current);
    let unpin = context.handleStore.pinHandlesFrom(adapterArg);
    try {
      return await invokeFn(adapterArg, current);
    } catch (err) {
      if (!context.handleStore.isStaleHandleError(err)) throw err;
      unpin();
      unpin = null;
      await context.vmQuery.loadVmDetails(vmId, true);
      current = findLatestNetworkAdapter(vmId, adapter);
      adapterArg = context.handleStore.rawArg(current);
      unpin = context.handleStore.pinHandlesFrom(adapterArg);
      return await invokeFn(adapterArg, current);
    } finally {
      unpin?.();
    }
  }

  async function addNetworkAdapter(vmId, { switchId = null, isConnected = true, staticMacAddress = null, isLegacy = false } = {}) {
    const res = await client.call(
      'M:ExHyperV.Services.VmNetworkService.AddNetworkAdapterAsync(System.Guid,System.Nullable{System.Guid},System.Boolean,System.String,System.Boolean)',
      {
        vmId,
        switchId: isConnected && switchId ? switchId : null,
        isConnected: Boolean(isConnected),
        staticMacAddress: staticMacAddress || null,
        isLegacy: Boolean(isLegacy)
      }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || t('添加虚拟网卡失败'));
    }
    await reloadVmNetwork(vmId);
    return res;
  }

  async function removeNetworkAdapter(vmId, adapter) {
    await callWithNetworkAdapter(vmId, adapter, (adapterArg) =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.RemoveNetworkAdapterAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter)',
        { vmId, adapter: adapterArg }
      )
    );
    await reloadVmNetwork(vmId);
  }

  async function updateNetworkConnection(vmId, adapter, switchId) {
    const nextConnected = Boolean(switchId);
    await callWithNetworkAdapter(vmId, adapter, async (adapterArg) => {
      const targetHandle = pickField(adapterArg, '$handle');
      if (targetHandle) {
        await client.setProp('P:ExHyperV.Models.VmNetworkAdapter.IsConnected', nextConnected, targetHandle);
      } else if (adapterArg && typeof adapterArg === 'object') {
        adapterArg.IsConnected = nextConnected;
      }
      const res = await client.call(
        'M:ExHyperV.Services.VmNetworkService.UpdateConnectionAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Nullable{System.Guid})',
        { vmId, adapter: adapterArg, switchId: switchId || null }
      );
      if (pickField(res, 'Success', 'success') === false) {
        throw new Error(pickField(res, 'Error', 'error') || t('修改虚拟交换机连接失败'));
      }
      return res;
    });
    await reloadVmNetwork(vmId);
  }

  async function setAdapterMacAddress(vmId, adapter, newMac) {
    await callWithNetworkAdapter(vmId, adapter, (adapterArg) =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.SetMacAddressAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.String)',
        { vmId, adapter: adapterArg, newMac: newMac || '' }
      )
    );
    await reloadVmNetwork(vmId);
  }

  const ADAPTER_PROP_API = {
    BandwidthLimitBitsPerSecond: 'P:ExHyperV.Models.VmNetworkAdapter.BandwidthLimitBitsPerSecond',
    VlanMode: 'P:ExHyperV.Models.VmNetworkAdapter.VlanMode',
    AccessVlanId: 'P:ExHyperV.Models.VmNetworkAdapter.AccessVlanId',
    NativeVlanId: 'P:ExHyperV.Models.VmNetworkAdapter.NativeVlanId',
    TrunkAllowedVlanIds: 'P:ExHyperV.Models.VmNetworkAdapter.TrunkAllowedVlanIds',
    PvlanMode: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanMode',
    PvlanPrimaryId: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanPrimaryId',
    PvlanSecondaryId: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanSecondaryId',
    PvlanSecondaryIds: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanSecondaryIds',
    MacSpoofingAllowed: 'P:ExHyperV.Models.VmNetworkAdapter.MacSpoofingAllowed',
    TeamingAllowed: 'P:ExHyperV.Models.VmNetworkAdapter.TeamingAllowed',
    DhcpGuardEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.DhcpGuardEnabled',
    RouterGuardEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.RouterGuardEnabled',
    MonitorMode: 'P:ExHyperV.Models.VmNetworkAdapter.MonitorMode',
    StormLimit: 'P:ExHyperV.Models.VmNetworkAdapter.StormLimit',
    SriovEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.SriovEnabled'
  };

  async function applyAdapterPolicy(vmId, adapter, propertyValues = {}, { vlanProps = [], bandwidthProps = [], securityProps = [] } = {}) {
    await callWithNetworkAdapter(vmId, adapter, async (argAdapter) => {
      const targetHandle = pickField(argAdapter, '$handle');
      if (!targetHandle) throw new Error(t('虚拟网卡对象句柄无效，请刷新后重试'));
      for (const [propName, val] of Object.entries(propertyValues)) {
        const apiId = ADAPTER_PROP_API[propName];
        if (apiId) await client.setProp(apiId, val, targetHandle);
      }
      if (vlanProps.length > 0) {
        await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplyVlanSettingsAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: vlanProps }
        );
      }
      if (bandwidthProps.length > 0) {
        await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplyBandwidthSettingsAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: bandwidthProps }
        );
      }
      if (securityProps.length > 0) {
        const res = await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplySecurityAndOffloadSettingsWithResultAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: securityProps }
        );
        if (pickField(res, 'Success', 'success') === false) {
          throw new Error(pickField(res, 'Message', 'message') || t('安全策略应用失败'));
        }
      }
    });
    await reloadVmNetwork(vmId);
  }

  async function refreshAdapterIps(vmId) {
    const adapters = adapterState.vmDetailsByVm[vmId]?.networkAdapters || [];
    if (adapters.length === 0) return;
    const rawAdapters = adapters.map((a) => context.handleStore.rawArg(a));
    await context.handleStore.withPinnedHandles(rawAdapters, () =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.FillDynamicIpsAsync(System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Models.VmNetworkAdapter})',
        { vmId, adapters: rawAdapters }
      )
    );
    await reloadVmNetwork(vmId);
  }

  async function getSwitchIovCapacities() {
    return context.hostOps.safeCall('M:ExHyperV.Services.VmNetworkService.GetSwitchIovCapacitiesAsync', {}, {});
  }

  return {
    addNetworkAdapter, removeNetworkAdapter, updateNetworkConnection, setAdapterMacAddress,
    applyAdapterPolicy, refreshAdapterIps, getSwitchIovCapacities
  };
}
