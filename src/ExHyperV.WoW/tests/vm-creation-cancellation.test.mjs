import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createVmCreationCancellation } from '../scripts/app/vm-creation-cancellation.js';

function setup(isLive = true) {
  const state = { vmAddOpen: true, vmAddCreate: { status: 'creating', runToken: 1 } };
  const calls = [];
  const ctx = {
    state,
    serverAdapter: { isLive, client: { cancelOperation: async id => calls.push(id) } },
    renderVmAddView() {},
    syncVmAddVisibility() {}
  };
  const control = createVmCreationCancellation(ctx, () => { state.vmAddCreate.status = 'idle'; });
  control.begin(state.vmAddCreate);
  return { state, calls, control, ctx };
}

test('cancel before receiving the operation ID waits for Core and targets only this run', () => {
  const { control, calls, state } = setup();
  control.requestVmCreationCancel();
  control.started(0, 'old');
  assert.deepEqual(calls, []);
  control.started(1, 'current');
  control.requestVmCreationCancel();
  assert.deepEqual(calls, ['current']);
  assert.equal(state.vmAddOpen, true);
  control.closeCancelledCreation();
  assert.equal(state.vmAddOpen, false);
});

test('a committed VM cannot be cancelled by a late click', () => {
  const { control, calls, state } = setup();
  control.started(1, 'current');
  state.vmAddCreate.committed = true;
  control.requestVmCreationCancel();
  assert.deepEqual(calls, []);
  assert.equal(state.vmAddOpen, true);
});

test('a failed request allows another attempt, while demo cancellation closes directly', async () => {
  const { control, state, ctx } = setup();
  ctx.showNotice = () => {};
  ctx.serverAdapter.client.cancelOperation = async () => { throw new Error('offline'); };
  control.started(1, 'current');
  control.requestVmCreationCancel();
  await Promise.resolve();
  assert.equal(state.vmAddCreate.cancelRequested, false);
  assert.equal(state.vmAddOpen, true);
  const demo = setup(false);
  demo.control.requestVmCreationCancel();
  assert.equal(demo.state.vmAddOpen, false);
});
