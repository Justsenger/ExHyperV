/*
 * Device workbench modules (GPU / Storage / Network / Serial / vTPM / PCIe).
 * Re-exported from modular slices under ./devices/ to preserve the public entrypoint.
 */
export { escapeDeviceHtml } from './devices/shared.js';
export { renderGpuWorkbench } from './devices/gpu.js';
export { syncVmDisksFromStorageState } from './devices/storage-helpers.js';
export { renderStorageWorkbench } from './devices/storage.js';
export { resetNetworkAdaptersForScenario, syncVmAdaptersFromNetworkState, ensureNetworkState, renderNetworkWorkbench } from './devices/network.js';
export { renderSerialWorkbench } from './devices/serial.js';
export { ensureVtpmHostKeyForVm, renderVtpmWorkbench } from './devices/vtpm.js';
export { renderPcieWorkbench } from './devices/pcie.js';
