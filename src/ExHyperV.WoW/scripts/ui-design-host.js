/*
 * Host workbench modules (State / Storage / Memory & GPU / Switches / Network Topology / Tabs / Page / Events).
 * Re-exported from modular slices under ./host/ to preserve the public entrypoint.
 */
export { buildHostNetworkTopology, computeHostTopoFocusSets } from './host/network-topology.js';
export {
  isHostNetworkTopologyActive,
  getHostOverviewCandidate,
  setHostOverviewCandidate,
  renderHostPage,
  getHostDefaultVmPath,
  setHostActionHandler,
  setHostFsPicker,
  applyLiveHostSnapshot,
  applyLiveHostTelemetry,
  resetHostToDemo
} from './host/page.js';
export { initHostPage } from './host/events.js';
