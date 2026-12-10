import { normalizeDifferencingChain, normalizeDiskInspection, normalizeResizeSafety } from './storage-mappers.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createStorageOps(context) {
  const { adapterState, client } = context;

  // ── Storage Operations ──────────────────────────────────────────────────
  async function reloadVmStorage(vmId) {
    await context.vmQuery.refreshVmList();
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  function findLatestStorageAttachment(vmId, storageItem) {
    const list =
      adapterState.vmDetailsByVm[vmId]?.storageItems ||
      adapterState.liveVms.find((v) => v.id === vmId)?.storageItems ||
      [];
    if (!storageItem) return storageItem;
    const oldHandle = pickField(storageItem?._raw || storageItem, '$handle');
    if (oldHandle) {
      const byHandle = list.find((x) => pickField(x?._raw || x, '$handle') === oldHandle);
      if (byHandle) return byHandle;
    }
    const matched = list.find((x) =>
      (storageItem.id && x.id === storageItem.id) ||
      (storageItem.controllerType &&
        x.controllerType === storageItem.controllerType &&
        Number(x.controllerNumber) === Number(storageItem.controllerNumber) &&
        Number(x.controllerLocation) === Number(storageItem.controllerLocation))
    );
    return matched || storageItem;
  }

  async function callWithStorageAttachment(vmId, storageItem, invokeFn) {
    let current = findLatestStorageAttachment(vmId, storageItem);
    let driveArg = context.handleStore.rawArg(current);
    let unpin = context.handleStore.pinHandlesFrom(driveArg);
    try {
      return await invokeFn(driveArg);
    } catch (err) {
      if (!context.handleStore.isStaleHandleError(err)) throw err;
      unpin();
      unpin = null;
      await context.vmQuery.loadVmDetails(vmId, true);
      current = findLatestStorageAttachment(vmId, storageItem);
      driveArg = context.handleStore.rawArg(current);
      unpin = context.handleStore.pinHandlesFrom(driveArg);
      return await invokeFn(driveArg);
    } finally {
      unpin?.();
    }
  }

  async function addStorageDrive(vmId, request) {
    const payloadReq = { ...request };
    if (payloadReq.physicalDisk) payloadReq.physicalDisk = context.handleStore.rawArg(payloadReq.physicalDisk);
    const unpin = context.handleStore.pinHandlesFrom(payloadReq);
    let slot;
    try {
      slot = await client.call(
        'M:ExHyperV.Services.VmStorageService.AddDriveAsync(System.Guid,ExHyperV.Services.VmStorageAddRequest)',
        { vmId, request: payloadReq }
      );
    } finally {
      unpin();
    }
    await context.hostOps.refreshHostSnapshot();
    await reloadVmStorage(vmId);
    return slot;
  }

  async function removeStorageDrive(vmId, storageItem) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.RemoveDriveAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    await context.hostOps.refreshHostSnapshot();
    await reloadVmStorage(vmId);
  }

  async function modifyDvdMedia(vmId, storageItem, newIsoPath) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ModifyDvdDrivePathAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String)',
        { vmId, drive, newIsoPath: newIsoPath ?? '' }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function modifyHardDrivePath(vmId, storageItem, newPath) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ModifyHardDrivePathAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String)',
        { vmId, drive, newPath }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function modifyDriveSlot(vmId, storageItem, targetControllerType, targetControllerNumber, targetControllerLocation) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ModifyDriveSlotAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.Int32,System.Int32)',
        {
          vmId,
          drive,
          targetControllerType,
          targetControllerNumber: Number(targetControllerNumber),
          targetControllerLocation: Number(targetControllerLocation)
        }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function inspectDisk(vmId, storageItem) {
    const res = await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.InspectDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    return normalizeDiskInspection(res);
  }

  async function inspectResizeSafety(vmId, storageItem) {
    const res = await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.InspectResizeSafetyAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    return normalizeResizeSafety(res);
  }

  async function resizeVirtualDisk(vmId, storageItem, newSizeGiB) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ResizeVirtualDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.Int64)',
        { vmId, drive, newSizeGiB: Number(newSizeGiB) }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function convertVirtualDiskType(vmId, storageItem, targetVhdType) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ConvertVirtualDiskTypeAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String)',
        { vmId, drive, targetVhdType }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function compactDisk(vmId, storageItem) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.CompactDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive },
        { background: true, timeoutMs: 300000 }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function upgradeVhdToVhdx(vmId, storageItem, onProgress) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.UpgradeVhdToVhdxAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.IProgress{System.Int32})',
        { vmId, drive, progress: { $callback: true } },
        { background: true, onProgress, timeoutMs: 300000 }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function inspectDifferencingChain(diskPath, overrideParentPath = null, ignoreParentIdMismatch = false) {
    const res = await client.call(
      'M:ExHyperV.Services.VmStorageService.InspectDifferencingChainAsync(System.String,System.String,System.Boolean)',
      { diskPath, overrideParentPath, ignoreParentIdMismatch: Boolean(ignoreParentIdMismatch) }
    );
    return normalizeDifferencingChain(res);
  }

  async function getStoragePassthroughCandidates(vmId) {
    return context.hostOps.safeCall(
      'M:ExHyperV.Services.VmStorageService.GetPassthroughCandidatesAsync(System.Guid)',
      { vmId },
      []
    );
  }

  async function reconnectParentDisk(vmId, storageItem, newParentPath, ignoreIdMismatch = false) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ReconnectParentDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.Boolean)',
        { vmId, drive, newParentPath, ignoreIdMismatch: Boolean(ignoreIdMismatch) }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function exportDifferencingDisk(vmId, storageItem, destinationPath, onProgress) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ExportDifferencingDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.IProgress{System.ValueTuple{System.Int32,System.Int32,System.String}})',
        { vmId, drive, destinationPath, progress: { $callback: true } },
        { background: true, onProgress, timeoutMs: 300000 }
      )
    );
  }

  async function mergeDifferencingDisk(vmId, storageItem, targetAncestorPath, onProgress) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.MergeDifferencingDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.IProgress{System.ValueTuple{System.Int32,System.Int32,System.String}})',
        { vmId, drive, targetAncestorPath, progress: { $callback: true } },
        { background: true, onProgress, timeoutMs: 300000 }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function deleteAttachedMediaFile(vmId, storageItem) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.DeleteAttachedMediaFileAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function findStalePassthroughDisks(vmId) {
    return client.call('M:ExHyperV.Services.VmStorageService.FindStalePassthroughDisksAsync(System.Guid)', { vmId });
  }

  async function buildUdfIso(sourceDirectory, targetIsoPath, volumeLabel) {
    await client.call(
      'M:ExHyperV.Services.IsoBuilderService.BuildUdfIso(System.String,System.String,System.String)',
      { sourceDirectory, targetIsoPath, volumeLabel: volumeLabel || 'CDROM' }
    );
  }

  async function dismountVhdx(imagePath) {
    await client.call('M:ExHyperV.Services.HostDiskService.DismountVhdxAsync(System.String)', { imagePath });
    await context.hostOps.refreshHostSnapshot();
  }

  async function setHostDiskOffline(diskNumberOrDisk, isOffline) {
    const diskNum = typeof diskNumberOrDisk === 'number' ? diskNumberOrDisk : Number(diskNumberOrDisk?.number ?? 0);
    const ref = await client.call('M:ExHyperV.Services.HostDiskService.GetDiskReferenceAsync(System.Int32)', { diskNumber: diskNum });
    await client.call(
      'M:ExHyperV.Services.HostDiskService.SetDiskOfflineStatusAsync(ExHyperV.Models.HostDiskReference,System.Boolean)',
      { disk: ref, isOffline: Boolean(isOffline) }
    );
    await context.hostOps.refreshHostSnapshot();
  }

  return {
    addStorageDrive, removeStorageDrive, modifyDvdMedia, modifyHardDrivePath, modifyDriveSlot,
    inspectDisk, inspectResizeSafety, resizeVirtualDisk, convertVirtualDiskType, compactDisk,
    upgradeVhdToVhdx, inspectDifferencingChain, getStoragePassthroughCandidates, reconnectParentDisk,
    exportDifferencingDisk, mergeDifferencingDisk, deleteAttachedMediaFile, findStalePassthroughDisks,
    buildUdfIso, dismountVhdx, setHostDiskOffline
  };
}
