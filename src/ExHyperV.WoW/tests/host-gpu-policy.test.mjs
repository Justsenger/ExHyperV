import test from 'node:test';
import assert from 'node:assert/strict';
import { createHostOps } from '../scripts/adapter/host-ops.js';
import { hostState as state } from '../scripts/host/state.js';
import { renderBodyByActiveTab as render } from '../scripts/host/tabs.js';

function withCompatState(overrides, fn) {
  const snapshot = {
    activeTab: state.activeTab,
    policySub: state.policySub,
    hardwareGpuSchedulingSupported: state.hardwareGpuSchedulingSupported,
    multiPlaneOverlay: state.draft.multiPlaneOverlay,
    hardwareGpuScheduling: state.draft.hardwareGpuScheduling
  };
  try {
    state.activeTab = 'policy';
    state.policySub = 'compat';
    if ('hardwareGpuSchedulingSupported' in overrides) {
      state.hardwareGpuSchedulingSupported = overrides.hardwareGpuSchedulingSupported;
    }
    if ('multiPlaneOverlay' in overrides) {
      state.draft.multiPlaneOverlay = overrides.multiPlaneOverlay;
    }
    if ('hardwareGpuScheduling' in overrides) {
      state.draft.hardwareGpuScheduling = overrides.hardwareGpuScheduling;
    }
    fn();
  } finally {
    state.activeTab = snapshot.activeTab;
    state.policySub = snapshot.policySub;
    state.hardwareGpuSchedulingSupported = snapshot.hardwareGpuSchedulingSupported;
    state.draft.multiPlaneOverlay = snapshot.multiPlaneOverlay;
    state.draft.hardwareGpuScheduling = snapshot.hardwareGpuScheduling;
  }
}

test('Host advanced settings renders MPO and HAGS switches with reverse disable polarity', () => {
  withCompatState(
    { hardwareGpuSchedulingSupported: true, multiPlaneOverlay: false, hardwareGpuScheduling: true },
    () => {
      const html = render();
      const mpoCard = html.split('data-host-draft-switch="multiPlaneOverlay"')[1];
      const hagsCard = html.split('data-host-draft-switch="hardwareGpuScheduling"')[1];
      assert.ok(html.includes('禁用多平面叠加（MPO）'));
      assert.ok(html.includes('禁用硬件加速 GPU 计划（HAGS）'));
      assert.ok(mpoCard?.includes('aria-checked="true" aria-disabled="false"'));
      assert.ok(hagsCard?.includes('aria-checked="false" aria-disabled="false"'));
    }
  );
});

test('Host advanced settings disables HAGS switch with Build 19041 reason when unsupported', () => {
  withCompatState(
    { hardwareGpuSchedulingSupported: false, multiPlaneOverlay: true, hardwareGpuScheduling: null },
    () => {
      const html = render();
      const hagsPart = html.split('禁用硬件加速 GPU 计划（HAGS）')[1];
      assert.ok(hagsPart?.includes('仅支持 Windows Build 19041 及以上系统'));
      const hagsSwitch = html.split('data-host-draft-switch="hardwareGpuScheduling"')[1];
      assert.ok(hagsSwitch?.includes('aria-checked="false" aria-disabled="true"'));
    }
  );
});

test('Host adapter reads and writes MPO and HAGS policies through HostGpuService', async () => {
  const calls = [];
  let mpo = true;
  let hagsSupported = true;
  let hags = true;
  let latestSnapshot = null;

  const context = {
    client: {
      isConnected: true,
      async call(id, args) {
        if (!id.includes('HostGpuService.')) return null;
        const member = id.split('HostGpuService.')[1];
        if (member === 'GetHostGpusAsync') return [];
        if (member === 'IsGpuPartitioningVersionSupported(System.Nullable{System.Int32})') return true;
        if (member === 'GetAssignmentRestrictionsRelaxed') return false;
        calls.push([member, args]);
        if (member === 'IsMultiPlaneOverlayEnabled') return mpo;
        if (member === 'SetMultiPlaneOverlayEnabled(System.Boolean)') {
          mpo = Boolean(args.enabled);
          return null;
        }
        if (member === 'IsHardwareGpuSchedulingSupported(System.Nullable{System.Int32})') return hagsSupported;
        if (member === 'IsHardwareGpuSchedulingEnabled') return hags;
        if (member === 'SetHardwareGpuSchedulingEnabled(System.Boolean)') {
          hags = Boolean(args.enabled);
          return null;
        }
        return null;
      }
    },
    adapterState: { mode: 'live', liveVms: [] },
    connection: { hasToolset: () => true },
    runtime: { networkPollGeneration: 0 },
    storageMappers: { updateVmDiskOwnership() {} },
    networkMappers: { formatDashedMac: () => '', mapNetworkInventory: () => ({}) },
    handleStore: { replaceScopeHandles() {} },
    hooks: {
      onHostUpdated: (snapshot) => {
        latestSnapshot = snapshot;
      }
    }
  };

  const ops = createHostOps(/** @type {import('../types/adapter.js').AdapterContext} */ (/** @type {unknown} */ (context)));
  await ops.refreshHostSnapshot();
  assert.equal(latestSnapshot.policy.multiPlaneOverlay, true);
  assert.equal(latestSnapshot.policy.hardwareGpuSchedulingSupported, true);
  assert.equal(latestSnapshot.policy.hardwareGpuScheduling, true);

  await ops.executeHostAction('multiPlaneOverlay', { enabled: false });
  assert.equal(latestSnapshot.policy.multiPlaneOverlay, false);

  await ops.executeHostAction('hardwareGpuScheduling', { enabled: false });
  assert.equal(latestSnapshot.policy.hardwareGpuScheduling, false);

  assert.deepEqual(
    calls.filter(([name]) => name.startsWith('Set')),
    [
      ['SetMultiPlaneOverlayEnabled(System.Boolean)', { enabled: false }],
      ['SetHardwareGpuSchedulingEnabled(System.Boolean)', { enabled: false }]
    ]
  );

  hagsSupported = false;
  await ops.refreshHostSnapshot();
  assert.equal(latestSnapshot.policy.hardwareGpuSchedulingSupported, false);
  assert.equal(latestSnapshot.policy.hardwareGpuScheduling, null);
});
