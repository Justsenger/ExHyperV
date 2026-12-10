import { sanitizeDiagnosticText } from './host-mappers.js';
import { t } from '../i18n.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createCheckpointOps(context) {
  const { adapterState, client } = context;

  function clearCheckpointPendingWrite(vmId) {
    if (!vmId) return;
    delete adapterState.checkpointPendingWritesByVm[vmId];
    const cached = adapterState.vmDetailsByVm[vmId];
    if (cached) {
      cached.pendingWrite = null;
      cached.hasPendingWrites = false;
    }
  }

  function checkCheckpointWriteResponse(vmId, action, rawResp, node = null) {
    if (!rawResp || typeof rawResp !== 'object') return rawResp;
    if (pickField(rawResp, 'Success', 'success') === false) {
      const errorKind = String(pickField(rawResp, 'ErrorKind', 'errorKind') || 'OperationFailed');
      const errorText = sanitizeDiagnosticText(pickField(rawResp, 'Error', 'error')) || t('快照操作失败');
      const steps = Array.isArray(pickField(rawResp, 'Steps', 'steps')) ? pickField(rawResp, 'Steps', 'steps') : [];
      const outcomeUnknown = errorKind === 'OutcomeUnknown';
      const cleanupRequired = errorKind === 'CleanupRequired';
      let pendingWrite = null;
      if (outcomeUnknown || cleanupRequired) {
        pendingWrite = {
          vmId,
          action,
          errorKind,
          outcomeUnknown,
          cleanupRequired,
          error: errorText,
          steps,
          node: node || null,
          recordedAt: new Date().toISOString()
        };
        adapterState.checkpointPendingWritesByVm[vmId] = pendingWrite;
        const cached = adapterState.vmDetailsByVm[vmId];
        if (cached) {
          cached.pendingWrite = pendingWrite;
          cached.hasPendingWrites = true;
        }
      }
      /** @type {Error & { errorKind?: string, outcomeUnknown?: boolean, cleanupRequired?: boolean, pendingWrite?: boolean, steps?: object[] }} */
      const err = new Error(errorText);
      err.errorKind = errorKind;
      err.outcomeUnknown = outcomeUnknown;
      err.cleanupRequired = cleanupRequired;
      err.pendingWrite = pendingWrite;
      err.steps = steps;
      throw err;
    }
    return rawResp;
  }

  async function executeCheckpointAction(vmId, action, payload = {}) {
    let rawResp = null;
    if (action === 'create') {
      rawResp = await client.call('M:ExHyperV.Services.VmCheckpointService.CreateSnapshotAsync(System.Guid)', { vmId }, { raw: true });
      checkCheckpointWriteResponse(vmId, action, rawResp);
      const settleMs = payload.settleMs !== undefined ? Number(payload.settleMs) : 1000;
      if (Number.isFinite(settleMs) && settleMs > 0) {
        await new Promise((resolve) => setTimeout(resolve, settleMs));
      }
    } else if (action === 'setEnabled') {
      rawResp = await client.call(
        'M:ExHyperV.Services.VmCheckpointService.SetCheckpointsEnabledAsync(System.Guid,System.Boolean)',
        { vmId, enabled: Boolean(payload.enabled) },
        { raw: true }
      );
      checkCheckpointWriteResponse(vmId, action, rawResp);
    } else if (action === 'restore' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = context.handleStore.rawArg(payload.node);
      // Pass all real Core CheckpointNode instances (including Core's Current node if present), omitting only client-only placeholders without raw backing.
      const nodes = (adapterState.vmDetailsByVm[vmId]?.checkpointNodes || [])
        .filter((n) => n && (n._raw || n.$handle))
        .map((n) => context.handleStore.rawArg(n))
        .filter(Boolean);
      rawResp = await context.handleStore.withPinnedHandles({ node: nodeArg, nodes }, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.ApplySnapshotAsync(ExHyperV.Models.CheckpointNode,System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Models.CheckpointNode})',
          { node: nodeArg, vmId, nodes },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'rename' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = context.handleStore.rawArg(payload.node);
      rawResp = await context.handleStore.withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.RenameSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode,System.String)',
          { vmId, node: nodeArg, newName: payload.newName || '' },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'delete' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = context.handleStore.rawArg(payload.node);
      rawResp = await context.handleStore.withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.DeleteSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'merge' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = context.handleStore.rawArg(payload.node);
      rawResp = await context.handleStore.withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.MergeSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'mountDisk' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = context.handleStore.rawArg(payload.node);
      rawResp = await context.handleStore.withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.MountHistoricalDiskAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, targetNode: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'dismountDisk' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = context.handleStore.rawArg(payload.node);
      rawResp = await context.handleStore.withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.DismountHistoricalDiskAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
      clearCheckpointPendingWrite(vmId);
    }
    await Promise.all([context.vmQuery.refreshVmList(), context.vmQuery.loadVmDetails(vmId, true)]);
    return rawResp;
  }

  return { executeCheckpointAction, clearCheckpointPendingWrite };
}
