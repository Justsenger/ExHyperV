import test from 'node:test';
import assert from 'node:assert/strict';
import { EN_DICT } from '../scripts/i18n-en.js';
import { createHostOps } from '../scripts/adapter/host-ops.js';
import { hostState as state, hostRuntime, toggleIov } from '../scripts/host/state.js';
import { renderBodyByActiveTab as render } from '../scripts/host/tabs.js';

const iovDescription = '为桌面版 Windows 启用 Hyper-V 底层 IOV 支持以开放 PCIe 设备直通，修改后需重启宿主机生效';

test('IOV title and explanation use the shared English translations', () => {
  assert.equal(EN_DICT['系统直通策略'], 'System passthrough policy');
  assert.equal(EN_DICT[iovDescription], 'Enables Hyper-V IOV support on client editions of Windows for PCIe device passthrough, takes effect after restarting the host');
});

function configure(iovState, enabled, error = null) {
  Object.assign(state, { iovState, iovError: error, iovPending: false, activeTab: 'policy', policySub: 'compat' });
  state.draft.iovEnabled = enabled;
}

function checkRow(icon) {
  state.activeTab = 'overview';
  const row = render().split('host-env-card').find(part => part.includes('系统直通策略'));
  assert.ok(row?.includes('is-' + icon));
}

for (const [mode, on, locked, icon] of [
  ['NativeServer', true, true, 'ok'],
  ['Unsupported', false, true, 'fail'],
  ['Disabled', false, false, 'fail'],
  ['EnabledViaRegistry', true, false, 'ok'],
  ['EnabledViaBcd', true, false, 'ok'],
  [null, false, true, 'fail']
]) {
  test('IOV switch and overview ' + mode, () => {
    configure(mode, on, mode ? null : 'read failure');
    const html = render();
    const card = html.split('class="isa-card ').find(part => part.includes('data-host-draft-switch="iovEnabled"'));
    assert.ok(card?.includes('>系统直通策略</span>'));
    assert.ok(card.includes('class="setting-info-btn" data-info-desc="' + iovDescription + '"'));
    if (mode === 'NativeServer') {
      assert.ok(card.includes('data-info-reason="当前已是 Windows Server，原生支持" data-info-tone="idle"'));
    } else if (locked) {
      assert.ok(card.includes('data-info-tone="hard"'));
    }
    assert.ok(card.includes('aria-checked="' + on + '" aria-disabled="' + locked + '"'));
    checkRow(icon);
    if (locked) {
      toggleIov();
      assert.equal(state.iovState, mode);
    } else if (on) {
      state.iovPending = 'enable';
      checkRow('warn');
    }
  });
}

test('IOV can be reversed before restarting in both directions', () => {
  configure('Disabled', false);
  toggleIov();
  checkRow('warn');
  toggleIov();
  assert.equal(state.draft.iovEnabled, false);
  checkRow('fail');

  configure('EnabledViaRegistry', true);
  toggleIov();
  assert.equal(state.draft.iovEnabled, false);
  assert.equal(state.iovPending, 'disable');
  checkRow('warn');
  toggleIov();
  assert.equal(state.draft.iovEnabled, true);
  assert.equal(state.iovPending, false);
  checkRow('ok');
});

test('Hyper-V environment row unifies Enable/Disable buttons and uses red fail icon for unknown states', () => {
  const prevState = state.hyperVServiceState;
  const prevDiag = state.hyperVDiagnostics;
  try {
    state.activeTab = 'overview';
    state.overviewResource = 'env';
    state.hyperVDiagnostics = null;
    for (const [hvState, expectedIcon, expectedLabel, expectedDisabled] of /** @type {Array<[string, string, string, boolean]>} */ ([
      ['ready', 'is-ok', '禁用', false],
      ['pending-enable', 'is-warn', '启用', true],
      ['pending-disable', 'is-warn', '禁用', true],
      ['inactive', 'is-fail', '启用', false],
      ['vmms-stopped', 'is-fail', '启用', false],
      ['vmms-disabled', 'is-fail', '启用', true],
      ['vmms-exe-missing', 'is-fail', '启用', true],
      ['vmms-missing', 'is-fail', '启用', false],
      ['wmi-error', 'is-fail', '启用', true],
      ['unsupported', 'is-fail', '启用', true],
      ['unknown', 'is-fail', '启用', true]
    ])) {
      state.hyperVServiceState = hvState;
      const html = render();
      assert.ok(!html.includes('is-muted'), hvState + ' should not use muted icon');
      const row = html.split('host-env-card').find(part => part.includes('Hyper-V 服务'));
      assert.ok(row?.includes(expectedIcon), hvState + ' icon');
      assert.ok(row?.includes('>' + expectedLabel + '</button>'), hvState + ' button label');
      assert.equal(row.includes(' disabled'), expectedDisabled, hvState + ' button disabled');
    }
  } finally {
    state.hyperVServiceState = prevState;
    state.hyperVDiagnostics = prevDiag;
  }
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
