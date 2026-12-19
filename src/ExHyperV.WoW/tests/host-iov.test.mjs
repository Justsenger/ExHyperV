import test from 'node:test';
import assert from 'node:assert/strict';
import { createHostOps } from '../scripts/adapter/host-ops.js';
import { hostState as state, hostRuntime, toggleIov } from '../scripts/host/state.js';
import { renderBodyByActiveTab as render } from '../scripts/host/tabs.js';

function configure(iovState, enabled, error = null) {
  Object.assign(state, { iovState, iovError: error, iovPending: false, activeTab: 'policy', policySub: 'compat' });
  state.draft.iovEnabled = enabled;
}

function checkRow(icon) {
  state.activeTab = 'overview';
  const row = render().split('host-env-card').find(part => part.includes('(IOV)'));
  assert.ok(row?.includes('is-' + icon));
}

for (const [mode, on, locked, icon] of [
  ['NativeServer', true, true, 'ok'],
  ['Unsupported', false, true, 'fail'],
  ['Disabled', false, false, 'fail'],
  ['EnabledViaRegistry', true, false, 'ok'],
  ['EnabledViaBcd', true, false, 'ok'],
  [null, false, true, 'muted']
]) {
  test('IOV switch and overview ' + mode, () => {
    configure(mode, on, mode ? null : 'read failure');
    const card = render().split('data-host-draft-switch="iovEnabled"')[1];
    assert.ok(card.includes('aria-checked="' + on + '" aria-disabled="' + locked + '"'));
    checkRow(icon);
    if (locked) {
      toggleIov();
      assert.equal(state.iovState, mode);
    } else if (on) {
      state.iovPending = true;
      checkRow('warn');
    }
  });
}

test('IOV can be reversed before restarting', () => {
  configure('Disabled', false);
  toggleIov();
  checkRow('warn');
  toggleIov();
  assert.equal(state.draft.iovEnabled, false);
  checkRow('fail');
});

test('IOV rejected write leaves the switch unchanged and suppresses duplicate requests', async () => {
  configure('Disabled', false);
  let calls = 0;
  hostRuntime.hostActionHandler = async () => { calls++; throw new Error('write failed'); };
  try {
    toggleIov();
    toggleIov();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(calls, 1);
    assert.equal(state.policyBusy, false);
    assert.equal(state.draft.iovEnabled, false);
    assert.equal(state.iovPending, false);
    assert.equal(state.notice.severity, 'error');
  } finally {
    hostRuntime.hostActionHandler = null;
  }
});

test('host adapter reads IOV, writes only the requested flag and refreshes both sources', async () => {
  const calls = [];
  let value = 'Disabled';
  const context = {
    client: {
      isConnected: true,
      async call(id, args) {
        if (!id.includes('HostProductTypeService')) return null;
        calls.push([id.split('HostProductTypeService.')[1], args]);
        if (id.endsWith('.GetIovState')) {
          if (value === null) throw new Error('read failure');
          return value;
        }
        value = args.enabled ? 'EnabledViaRegistry' : 'Disabled';
      }
    },
    adapterState: { mode: 'live', liveVms: [] },
    connection: { hasToolset: () => true },
    runtime: { networkPollGeneration: 0 },
    storageMappers: { updateVmDiskOwnership() {} },
    networkMappers: { formatDashedMac: () => '', mapNetworkInventory: () => ({}) },
    handleStore: { replaceScopeHandles() {} },
    hooks: { onHostUpdated: snapshot => {
      assert.equal(snapshot.policy.iovState, value);
      assert.equal(snapshot.saved.iovEnabled, value === null ? null : value !== 'Disabled');
    } }
  };
  const ops = createHostOps(/** @type {import('../types/adapter.js').AdapterContext} */ (/** @type {unknown} */ (context)));
  await ops.refreshHostSnapshot();
  for (const enabled of [true, false]) await ops.executeHostAction('iovEnabled', { enabled });
  assert.deepEqual(calls, [
    ['GetIovState', {}],
    ['SetIovEnabled(System.Boolean)', { enabled: true }], ['GetIovState', {}],
    ['SetIovEnabled(System.Boolean)', { enabled: false }], ['GetIovState', {}]
  ]);
  value = null;
  assert.equal((await ops.refreshHostSnapshot()).policy.iovError, 'read failure');
});
