import assert from 'node:assert/strict';
import test from 'node:test';
import {
  MAX_TOPO_WIRE_HISTORY,
  captureMockVmPortState,
  connectVmPortToSwitch,
  executeTopoWireHistory,
  recordTopoWireUserAction
} from '../scripts/host/network-overview.js';
import { ensureMockVmAdapters } from '../scripts/host/network-topology.js';
import { renderHostMemoryOverview } from '../scripts/host/memory-gpu.js';
import { hostState } from '../scripts/host/state.js';

test('network topology wire undo and redo enforce 16-step cap and validate live switches', () => {
  const prevIsLive = hostState.isLive;
  const prevMockNetVms = hostState.mockNetVms;
  const prevSwitches = hostState.switches;
  const prevAdapters = hostState.mockVmAdapters;
  const prevUndo = hostState.topoWireUndoStack;
  const prevRedo = hostState.topoWireRedoStack;
  try {
    hostState.isLive = false;
    hostState.mockNetVms = null;
    hostState.switches = /** @type {any} */ ([
      { id: 'sw-a', name: 'Switch A', mode: 'Isolated', switchKind: 'Private', endpoints: [] },
      { id: 'sw-b', name: 'Switch B', mode: 'Isolated', switchKind: 'Private', endpoints: [] }
    ]);
    hostState.mockVmAdapters = [
      { id: 'a1', portId: 'port:vm1:1', vmName: 'vm1', name: 'NIC 1', switchId: 'sw-a', ip: '10.0.0.2', tx: '0 Kbps', rx: '0 Kbps' },
      { id: 'a2', portId: 'port:vm1:2', vmName: 'vm1', name: 'NIC 2', switchId: 'sw-b', ip: '10.0.0.3', tx: '0 Kbps', rx: '0 Kbps' }
    ];
    hostState.topoWireUndoStack = [];
    hostState.topoWireRedoStack = [];

    for (let i = 0; i < 20; i++) {
      const targetSw = i % 2 === 0 ? 'sw-b' : 'sw-a';
      const before = captureMockVmPortState('port:vm1:1');
      assert.equal(connectVmPortToSwitch('port:vm1:1', targetSw), true);
      const after = captureMockVmPortState('port:vm1:1');
      recordTopoWireUserAction([{
        portId: before.portId,
        vmName: before.vmName,
        portName: before.portName,
        before: { isConnected: before.isConnected, switchId: before.switchId, switchName: before.switchName },
        after: { isConnected: after.isConnected, switchId: after.switchId, switchName: after.switchName }
      }]);
    }
    assert.equal(hostState.topoWireUndoStack.length, MAX_TOPO_WIRE_HISTORY);
    assert.equal(hostState.topoWireRedoStack.length, 0);

    // Undo switches NIC 1 back from sw-a to sw-b, then redo restores sw-a.
    assert.equal(executeTopoWireHistory(false), true);
    assert.equal(ensureMockVmAdapters().find(a => a.portId === 'port:vm1:1').switchId, 'sw-b');
    assert.equal(hostState.topoWireRedoStack.length, 1);

    assert.equal(executeTopoWireHistory(true), true);
    assert.equal(ensureMockVmAdapters().find(a => a.portId === 'port:vm1:1').switchId, 'sw-a');

    // Batch disconnect both ports, delete sw-b, then undo restores only NIC 1 and warns about skipped NIC 2.
    hostState.topoWireUndoStack = [];
    hostState.topoWireRedoStack = [];
    const b1 = captureMockVmPortState('port:vm1:1');
    const b2 = captureMockVmPortState('port:vm1:2');
    connectVmPortToSwitch('port:vm1:1', null);
    connectVmPortToSwitch('port:vm1:2', null);
    recordTopoWireUserAction([
      { portId: b1.portId, vmName: b1.vmName, portName: b1.portName, before: { isConnected: true, switchId: 'sw-a', switchName: 'Switch A' }, after: { isConnected: false, switchId: null, switchName: null } },
      { portId: b2.portId, vmName: b2.vmName, portName: b2.portName, before: { isConnected: true, switchId: 'sw-b', switchName: 'Switch B' }, after: { isConnected: false, switchId: null, switchName: null } }
    ]);
    hostState.switches = hostState.switches.filter(s => s.id !== 'sw-b');

    assert.equal(executeTopoWireHistory(false), true);
    assert.equal(ensureMockVmAdapters().find(a => a.portId === 'port:vm1:1').switchId, 'sw-a');
    assert.equal(ensureMockVmAdapters().find(a => a.portId === 'port:vm1:2').switchId, null);
    assert.equal(hostState.notice.severity, 'warning');
  } finally {
    hostState.isLive = prevIsLive;
    hostState.mockNetVms = prevMockNetVms;
    hostState.switches = prevSwitches;
    hostState.mockVmAdapters = prevAdapters;
    hostState.topoWireUndoStack = prevUndo;
    hostState.topoWireRedoStack = prevRedo;
  }
});

test('memory overview renders empty instead of a dash placeholder before nodes load', () => {
  const html = renderHostMemoryOverview(
    { nodes: [], vms: [], hostItem: { key: '__host__', name: 'Host', gb: 0, color: '#4cc2ff', kind: 'host' } },
    [],
    null,
    ''
  );
  assert.equal(html, '');
});
