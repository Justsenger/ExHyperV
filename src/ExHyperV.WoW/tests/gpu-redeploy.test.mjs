import test from 'node:test';
import assert from 'node:assert/strict';
import { renderGpuWorkbench } from '../scripts/devices/gpu.js';

test('current drivers offer redeployment for the selected adapter without adding a second device', () => {
  const previous = { document: globalThis.document, requestAnimationFrame: globalThis.requestAnimationFrame };
  try {
    Object.assign(globalThis, {
      document: { getElementById: () => null },
      requestAnimationFrame: fn => fn(0)
    });
    let request;
    let click;
    const host = {
      innerHTML: '',
      querySelector: () => null,
      querySelectorAll: sel => sel === '[data-gpu-update]' ? [{
        getAttribute: () => '0',
        addEventListener: (_, handler) => { click = handler; }
      }] : []
    };
    const gpu = { name: 'GPU', instanceId: 'PCI-A', driverVersion: '12' };
    const assigned = { ...gpu, guestDriverVersion: '12', hasDriverUpdate: false };
    const ctx = {
      isLive: true,
      vm: { id: 'vm', name: 'test', gpus: [assigned] },
      state: { gpuAssignmentsByVm: {} },
      HOST_GPUS: [{ ...gpu, instanceId: 'PCI-B' }, gpu],
      renderTitleFirstKvItemHtml: () => '',
      serverAdapter: {
        startGpuDeploymentSession: data => { request = data; return new Promise(() => {}); }
      }
    };
    renderGpuWorkbench(host, ctx);
    assert.match(host.innerHTML, /data-gpu-update="0"/);
    assert.match(host.innerHTML, /&#xE72C;/);
    assert.doesNotMatch(host.innerHTML, /round-icon-dot/);
    assigned.guestDriverVersion = '11';
    renderGpuWorkbench(host, ctx);
    assert.match(host.innerHTML, /round-icon-dot/);
    assert.doesNotMatch(host.innerHTML, /&#xE72C;/);
    assigned.guestDriverVersion = '12';
    gpu.driverVersion = '';
    renderGpuWorkbench(host, ctx);
    assert.match(host.innerHTML, /&#xE72C;/);
    assert.doesNotMatch(host.innerHTML, /round-icon-dot/);
    gpu.driverVersion = '--';
    assigned.guestDriverVersion = '';
    assigned.hasDriverUpdate = true;
    renderGpuWorkbench(host, ctx);
    assert.match(host.innerHTML, /&#xE72C;/);
    assert.doesNotMatch(host.innerHTML, /round-icon-dot/);
    assigned.instanceId = '';
    renderGpuWorkbench(host, ctx);
    assert.doesNotMatch(host.innerHTML, /data-gpu-update/);
    assigned.instanceId = gpu.instanceId;
    assigned.hasDriverUpdate = false;
    assigned.guestDriverVersion = gpu.driverVersion = '12';
    renderGpuWorkbench(host, ctx);
    click();
    assert.equal(request.mode, 'UpdateDrivers');
    assert.equal(request.vmId, 'vm');
    assert.deepEqual(request.gpus, [gpu]);
  } finally {
    Object.assign(globalThis, previous);
  }
});
