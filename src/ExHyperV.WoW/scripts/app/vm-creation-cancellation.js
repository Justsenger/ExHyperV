// A click can arrive before the server assigns its operation ID. Keep waiting for
// the final result so a failed rollback or a late success remains visible.
export function createVmCreationCancellation(appCtx, cancelVmAddCreation) {
  let creationOperationId = '';

  function closeCancelledCreation() {
    cancelVmAddCreation(1);
    appCtx.state.vmAddCreate.pendingSnap = null;
    appCtx.state.vmAddOpen = false;
    appCtx.syncVmAddVisibility();
  }

  async function sendCreationCancel(runToken) {
    if (!creationOperationId) return;
    try {
      await appCtx.serverAdapter.client.cancelOperation(creationOperationId);
    } catch (error) {
      const c = appCtx.state.vmAddCreate;
      if (c.runToken !== runToken || c.status !== 'creating' || c.committed) return;
      c.cancelRequested = false;
      appCtx.renderVmAddView();
      appCtx.showNotice(error.message, 'warning');
    }
  }

  function requestVmCreationCancel() {
    const c = appCtx.state.vmAddCreate;
    if (c.status !== 'creating' || c.committed || c.cancelRequested) return;
    if (!appCtx.serverAdapter.isLive) {
      closeCancelledCreation();
      return;
    }
    c.cancelRequested = true;
    appCtx.renderVmAddView();
    void sendCreationCancel(c.runToken);
  }

  function begin(c) {
    creationOperationId = '';
    c.cancelRequested = c.committed = false;
  }

  function started(runToken, id) {
    const c = appCtx.state.vmAddCreate;
    if (c.runToken !== runToken || c.status !== 'creating') return;
    creationOperationId = id;
    if (c.cancelRequested) void sendCreationCancel(runToken);
  }

  return { begin, started, requestVmCreationCancel, closeCancelledCreation, get submitted() { return Boolean(creationOperationId); } };
}
