import test from 'node:test';
import assert from 'node:assert/strict';
import { createDisplayScale } from '../scripts/console/display-scale.js';
import { createVmQuery } from '../scripts/adapter/vm-query.js';
import { memoryPair, memoryPercent } from '../scripts/memory-display.js';

test('memory rounds only at display time and reserves endpoints for empty and full', () => {
  assert.deepEqual([0, 0.2, 12.5, 99.99, 100].map(memoryPercent), [0, 1, 13, 99, 100]);
  assert.equal(memoryPair(4095.9, 4096), '3.9 / 4.0 GB');
  assert.equal(memoryPair(4096, 4096, false), '4.0/4.0 GB');
  assert.equal(memoryPair(0.5, 512), '512 KB / 512 MB');
  assert.equal(memoryPair(511.9, 512), '511 / 512 MB');
  assert.equal(memoryPair(5, 4096), '5 MB / 4.0 GB');
  assert.equal(memoryPair(1048575, 1048576), '0.9 / 1.0 TB');
});

test('negotiated local scaling waits for control, avoids compounding, and restores guest scaling', () => {
  const sent = [];
  const context = {
    elements: { viewport: { clientWidth: 1920, clientHeight: 1080 } },
    socketStream: { sendSocketJson: (_, msg) => !!sent.push(msg) }
  };
  const display = createDisplayScale(/** @type {import('../types/console.js').ConsoleContext} */ (/** @type {unknown} */ (context)));
  const session = {
    mode: 'enhanced', connState: 'connected', liveStreamActive: true, protocol: 2,
    capabilities: { supportsResize: true, requiresLocalDesktopScale: true },
    resolution: '2560x1440', desktopScale: 200
  };
  display.syncScaleMode(session);
  assert.equal(sent.length, 0);
  session.control = { hasControl: true };
  display.syncScaleMode(session);
  display.syncScaleMode(session);
  assert.deepEqual(sent, [{ type: 'resize', width: 1280, height: 720, desktopScale: 100 }]);
  assert.equal(display.cursorGuestScale(session), 100);
  display.syncScaleMode(session, true);
  assert.equal(sent.length, 2);
  Object.assign(session, { frameWidth: 1280, frameHeight: 720 });
  display.syncScaleMode(session, true);
  assert.equal(sent.length, 2);
  session.desktopScale = 125;
  display.sendGuestResize(session);
  assert.deepEqual(sent.at(-1), { type: 'resize', width: 2048, height: 1152, desktopScale: 100 });
  session.resolution = 'auto';
  display.sendGuestResize(session);
  assert.deepEqual(sent.at(-1), { type: 'resize', width: 1536, height: 864, desktopScale: 100 });
  session.capabilities.requiresLocalDesktopScale = false;
  display.syncScaleMode(session);
  assert.deepEqual(sent.at(-1), { type: 'resize', width: 1920, height: 1080, desktopScale: 125 });
  assert.equal(display.cursorGuestScale(session), 125);
});

function delayedDetails() {
  let resolveBoot;
  const boot = new Promise(resolve => { resolveBoot = resolve; });
  const calls = [];
  const events = [];
  const vm = { id: 'one', cores: 4, memoryGb: 4, _raw: {}, disks: [], adapters: [], gpus: [] };
  const state = { mode: 'live', liveVms: [vm], vmDetailsByVm: {}, checkpointPendingWritesByVm: {}, lastError: '' };
  const context = {
    adapterState: state, connection: { hasToolset: () => true, emitStateChange() {} },
    client: { isConnected: true }, hooks: {
      onVmOverviewUpdated: () => events.push('overview'),
      onVmDetailsUpdated: () => events.push('details')
    },
    hostOps: { async safeCall(name, args, fallback) {
      calls.push(name);
      if (name.includes('GetBootOrderAsync')) return boot;
      if (name.includes('GetVmStorageItemsAsync')) return ['disk'];
      if (name.includes('GetNetworkAdaptersAsync')) return ['network'];
      return fallback;
    } },
    handleStore: { async readVmQueryFieldValues() { return {}; }, async callWithVmGpuHandle() { return ['gpu']; }, replaceScopeHandles() {} },
    vmSettingsOps: { unwrapMmioReply: x => x, normalizeMmioSettings: x => x },
    storageMappers: { mapStorageAttachmentPair: key => ({ diskView: { key }, storageItem: { key } }), updateVmDiskOwnership() {} },
    networkMappers: { mapVmAdapters: x => x, updateSwitchEndpoints() {} },
    vmMappers: { mapVmGpuAssignments: x => x, updateHostGpuAssignments() {}, mapCheckpointNodes: x => x }
  };
  const query = createVmQuery(/** @type {import('../types/adapter.js').AdapterContext} */ (/** @type {unknown} */ (context)));
  return { state, vm, calls, events, boot: { resolve: resolveBoot }, query };
}

test('slow boot settings do not block overview devices or populate an incomplete cache', async () => {
  const { state, vm, calls, events, boot, query } = delayedDetails();
  const pending = query.loadVmDetails(vm.id);
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(events, ['overview']);
  assert.deepEqual([vm.disks[0].key, vm.adapters[0], vm.gpus[0]], ['disk', 'network', 'gpu']);
  assert.equal(state.vmDetailsByVm.one, undefined);
  boot.resolve([]);
  const full = await pending;
  assert.ok(full, state.lastError);
  assert.equal(state.vmDetailsByVm.one, full);
  assert.deepEqual(events, ['overview', 'details']);
  assert.equal(await query.loadVmDetails(vm.id), full);
  assert.equal(calls.filter(x => x.includes('GetVmStorageItemsAsync')).length, 1);
});

test('a previous server connection cannot publish a late preview or full snapshot', async () => {
  const { state, vm, events, boot, query } = delayedDetails();
  const pending = query.loadVmDetails(vm.id);
  state.vmDetailsByVm = {};
  query.inflightVmDetails.clear();
  boot.resolve([]);
  assert.equal(await pending, null);
  assert.deepEqual(events, []);
  assert.deepEqual(state.vmDetailsByVm, {});
});
