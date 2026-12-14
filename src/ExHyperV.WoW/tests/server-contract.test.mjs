
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { externalSessionReason } from '../scripts/adapter/console-ops.js';
import { t } from '../scripts/i18n.js';
import { applyNetworkReading, createServerAdapter, mapHostInterface, requestConsoleConnection, resolveDiskNumberForPath } from '../scripts/server-adapter.js';
import { createServerClient, pickField } from '../scripts/server-client.js';
import workspaceFixtures from '../data/workspace-fixtures.js';
import uiSchema from '../data/ui-schema.js';

const core = new URL('../../ExHyperV.Core/Contracts/', import.meta.url);
const server = new URL('../../ExHyperV.Server/', import.meta.url);
const readJson = url => JSON.parse(readFileSync(url, 'utf8'));
const api = readJson(new URL('API.json', core));
const vmId = '11111111-1111-1111-1111-111111111111';

test('session menu checks the VM and Watch grant independently of host registration', () => {
  const ready = { rawCode: 6 };
  const extension = { host: ready, authorization: ready, guest: ready, transport: ready };
  const reason = (stages, rights = ['Watch']) => externalSessionReason({ backendId: 'External', modes: [], extension: { ...extension, ...stages }, rights });
  assert.equal(reason({}), '');
  assert.equal(reason({ host: { rawCode: 4 } }), t('需要先安装扩展'));
  assert.equal(reason({ host: { rawCode: 2 } }), t('极致会话暂时不可用'));
  assert.equal(reason({ guest: { rawCode: 1 } }), t('虚拟机未就绪或不支持'));
  assert.equal(reason({ transport: { rawCode: 1 } }), t('虚拟机未就绪或不支持'));
  assert.equal(reason({}, []), t('当前账户没有观看此虚拟机的权限'));
});
const nicId = '22222222-2222-2222-2222-222222222222';
const deviceId = '33333333-3333-3333-3333-333333333333';
const switchId = '44444444-4444-4444-4444-444444444444';
const requestId = '55555555-5555-5555-5555-555555555555';
const operationId = '66666666-6666-6666-6666-666666666666';
const origin = 'http://127.0.0.1:5191';
const observedAtUtc = '2026-12-10T00:00:01Z';
const diskPath = 'D:\\VMs\\vm.vhdx';
const gpuId = 'PCI\\VEN_10DE&DEV_1234';
const gib = 1024 ** 3;

/** @type {import('../types/contracts.js').ServerHealth} */
const health = { status: 'ok', version: '2.0.0', authRequired: false };
/** @type {import('../types/contracts.js').ServerInfo} */
const info = {
  version: '2.0.0', isAdministrator: true, authenticationMode: 'loopback', readOnly: false,
  toolsets: ['host', 'vm', 'devices', 'console'], url: origin, contractFingerprint: 'abcd',
  contractReviewed: true, osArchitecture: 'Arm64', processId: 123,
  consoleProtocolVersions: [1, 2], consoleBackends: ['RdpBasic', 'RdpEnhanced'],
  consoleCapabilities: {
    scopedTickets: true, viewOnly: true, dirtyRegions: true, moveRegions: true, independentCursor: true, displayModes: true
  },
  supportedConsoleEncodings: ['raw', 'regions'], h264VideoProcessorStatus: 'Unsupported',
  h264VideoProcessorAvailable: false, h264HardwareAvailable: false
};
/** @type {import('../types/contracts.js').HostFsResult} */
const hostFs = {
  currentPath: 'D:\\VMs', parentPath: 'D:\\', truncated: false,
  entries: [{ name: 'vm.vhdx', fullPath: diskPath, kind: 'file', isDirectory: false,
    sizeBytes: gib, freeBytes: null, lastWriteTimeUtc: observedAtUtc }]
};
/** @type {import('../types/contracts.js').ConsoleBackendDirectory} */
const directory = {
  vmId,
  backends: [
    { backendId: 'RdpBasic', rights: ['Watch', 'Control'], extension: null, modes: [] },
    { backendId: 'RdpEnhanced', rights: ['Watch', 'Control', 'Clipboard'], extension: null, modes: [] },
    { backendId: 'External', rights: ['Watch'], extension: { version: 1 }, modes: [{ id: 'fhd', width: 1920, height: 1080, refreshNumerator: 60, refreshDenominator: 1 }] }
  ]
};

function dto(type, fields) {
  const definition = api.types.find(entry => entry.shortName === type);
  assert.ok(definition, 'Missing Core DTO ' + type);
  const properties = new Set(definition.members.filter(member => member.uid.startsWith('P:')).map(member => member.name));
  for (const name of Object.keys(fields)) assert.ok(properties.has(name), type + ' does not declare ' + name);
  return fields;
}

const nic = dto('SwitchUpstreamAdapter', {
  ConnectionId: nicId, DeviceId: 'pci-nic', Name: 'Ethernet', Description: 'Management',
  MediaKind: 'Wired', LinkSpeed: 1_000_000_000, LinkUp: true, CanBridge: true,
  Ipv4Addresses: ['169.254.2.3', '192.168.1.12'], Ipv6Addresses: ['fe80::1'],
  InterfaceIndex: 9, InterfaceMetric: 20, EffectiveRouteMetric: 30, HasDefaultRoute: true,
  IsPrimaryExit: true, InternetAccessKnown: true, HasInternetAccess: false
});
const disk = dto('HostDiskInfo', {
  Number: 4, FriendlyName: 'Data', SizeBytes: 128 * gib, SizeGiB: 128, UsedBytes: 32 * gib,
  IsOffline: false, CanPassthrough: true, Status: 'Online', VolumePaths: ['D:\\'], UniqueId: 'disk-test', SerialNumber: '123'
});
const gpu = dto('HostGpuInfo', {
  InstanceId: gpuId, DeviceKind: 'Gpu', IsPartitionable: true, DriverVersion: '32.0.1',
  Manu: 'NVIDIA', Vendor: 'NVIDIA', Name: 'Test GPU', MemoryBytes: 8 * gib, SharedSystemMemoryBytes: 16 * gib
});
const pcie = dto('PcieDeviceInfo', {
  InstanceId: 'PCI\\VEN_8086&DEV_0100', Path: 'PCIROOT(0)#PCI(0000)', Vendor: 'Intel',
  FriendlyName: 'Controller', ClassType: 'Storage', DisplayClassType: 'Storage',
  IncludedDevices: [], Assignment: dto('PcieAssignmentTarget', { Kind: 'VirtualMachine', VirtualMachineId: vmId, VirtualMachineName: 'Test VM' })
});
const storage = dto('VmStorageAttachment', {
  DriveType: 'HardDisk', DiskType: 'Virtual', ControllerType: 'SCSI', ControllerNumber: 0, ControllerLocation: 1,
  PathOrDiskNumber: diskPath, DiskNumber: 0, DiskModel: '', DiskSizeGiB: 64, VirtualCapacityGiB: 64, VirtualCapacityBytes: 64 * gib,
  FileSizeBytes: 4 * gib, VhdFormat: 'VHDX', VhdType: 'Dynamic', DeviceToken: 'device-token',
  SelectionToken: 'storage-selection', HasIsoMedia: false, IsPassthroughStale: false
});
const network = dto('VmNetworkAdapter', {
  DeviceId: deviceId, Name: 'Adapter', SwitchId: switchId, SwitchName: 'Test Switch', IsConnected: true,
  IsStaticMac: true, MacAddress: '00155D001234', IpAddresses: ['192.168.1.20', 'fe80::20'],
  VlanMode: 'Access', AccessVlanId: 22, BandwidthLimitBitsPerSecond: 4_000_000, DhcpGuardEnabled: true
});
const processor = dto('VmProcessorSettings', { Count: 4, Limit: 100000, RelativeWeight: 100, Reservation: 0, SupportedCapabilities: [] });
const memory = dto('VmMemorySettings', { Startup: 4096, Minimum: 2048, Maximum: 8192, DynamicMemoryEnabled: true, Buffer: 20, Weight: 50 });
const checkpoint = dto('CheckpointNode', {
  Id: 'checkpoint-1', ParentId: null, Name: 'Baseline', CreatedDate: '2026-12-10T00:00:00',
  NodeType: 'Snapshot', VhdPath: 'D:\\VMs\\baseline.avhdx', IsCurrent: true, IsHistoricalDiskMounted: false, IsLogicalNode: false
});
const vm = dto('VmInstance', {
  Id: vmId, Name: 'Test VM', State: 'Running', IsRunning: true, Generation: 2, Version: '12.0',
  CpuCount: 4, MemoryGiB: 4, AssignedMemoryGiB: 4, DemandMemoryGiB: 3, OsType: 'Windows',
  RawUptime: '1.01:02:03', StorageItems: [storage], NetworkAdapters: [network],
  AssignedGpus: [], Disks: [], Processor: processor, MemorySettings: memory
});
const vmList = dto('VmInventorySnapshot', { VirtualMachines: [vm], Issues: [], IsComplete: true });
const queryRow = dto('VmQueryRow', {
  Key: vmId, Values: { 'Identity.ConfigurationFilePath': { State: 'Available', HasValue: true, UntypedValue: 'D:\\VMs\\vm.vmcx' } },
  Collections: {}
});
const queryResult = dto('VmQueryResult', {
  VirtualMachines: [queryRow], MissingVmIds: [], StartedAtUtc: observedAtUtc, CompletedAtUtc: observedAtUtc, Timings: []
});
const installStatus = dto('WindowsInstallStatus', {
  VmId: vmId, Phase: 1, ColdBootStarted: true, PowerOnConfirmed: true, SystemDvd: 'D:\\win.iso',
  AnswerDvd: '', AnswerIsoDeleted: false, IsServerCore: true, Error: null
});
const pcieState = dto('PcieAssignmentState', {
  Step: 'ConfirmMmio', Error: 'None', Title: 'MMIO', Message: 'Confirm change', RequestId: requestId,
  RequiresDecision: true, IsFinished: false, RefreshRequired: false, OutcomeUnknown: false, Steps: [], Failure: null
});
const gpuState = dto('GpuDeploymentSnapshot', {
  SessionId: operationId, Revision: 7, State: 'WaitingForDecision', Steps: [],
  PendingDecision: dto('GpuDecisionRequest', {
    Id: requestId, Kind: 'Confirmation', Title: 'GPU', Message: 'Confirm deployment', Partitions: [], CanGoBack: false
  }),
  AllowedActions: ['BackToPartitions'], HasAddedAdapter: false, HasPendingCleanup: false, StepProgressPercent: 50,
  GuestSetupCommand: 'setup', LinuxIsoPath: null, BundleError: null, OutcomeUnknown: true
});

function camelCase(value) {
  if (Array.isArray(value)) return value.map(camelCase);
  if (value === null || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value).map(([key, item]) => {
    const field = key.includes('.') ? key : key[0].toLowerCase() + key.slice(1);
    return [field, camelCase(item)];
  }));
}

function json(value, status = 200) {
  return Response.json(value, { status });
}

const serviceResults = new Map([
  ['VmQueryService.GetVmListAsync', vmList],
  ['VmQueryService.QueryAsync', queryResult],
  ['HostGpuService.GetHostGpusAsync', [gpu]],
  ['HostDiskService.GetHostDisksAsync', [disk]],
  ['HostPcieService.GetPCIeInfoAsync', { Devices: [pcie] }],
  ['HyperVSwitchService.GetNetworkInfoAsync', { Item1: [], Item2: [nic] }],
  ['HostSystemInfoService.TryReadHostMemoryMiB', { Item1: 8192, Item2: 16384 }],
  ['VmStorageService.GetVmStorageItemsAsync', [storage]],
  ['VmNetworkService.GetNetworkAdaptersAsync', [network]],
  ['VmCheckpointService.GetCheckpointNodesAsync', [checkpoint]],
  ['VmProcessorService.GetVmProcessorAsync', { Values: processor, States: { Count: 'Available' } }],
  ['VmMemoryService.GetVmMemorySettingsAsync', { Values: memory, States: { Startup: 'Available' } }],
  ['WindowsUnattendedInstallService.GetStatus', installStatus],
  ['GpuDeploymentSession.GetStatus', gpuState],
  ['VmQueryFields.Find', { $handle: 'query-field' }]
]);

for (const convert of [value => value, camelCase]) {
  const casing = convert === camelCase ? 'camelCase' : 'PascalCase';
  test('live adapter maps ' + casing + ' Core inventory and session DTOs', async t => {
    const wire = convert;
    t.mock.method(globalThis, 'fetch', async (input, init) => {
      const url = new URL(input);
      if (url.pathname === '/api/v1/health') return json(health);
      if (url.pathname === '/api/v1/server/info') return json(info);
      if (url.pathname === '/api/v1/core/get') {
        const { apiId } = JSON.parse(init.body);
        return json({ value: wire(apiId.endsWith('.State') ? pcieState : { Kind: 'Host' }) });
      }
      if (url.pathname === '/api/v1/core/call') {
        const { apiId } = JSON.parse(init.body);
        const member = apiId.slice(apiId.indexOf(':') + 1).split('(')[0].split('.').slice(-2).join('.');
        if (member.endsWith('.#ctor')) return json({ success: true, result: { $handle: member } });
        const result = serviceResults.get(member) ?? null;
        return json({ success: true, result: result === null || member === 'VmQueryFields.Find' ? result : wire({ Success: true, HasData: true, Data: result }) });
      }
      return new Response(null, { status: 204 });
    });

    const adapter = createServerAdapter();
    t.after(() => adapter.switchToDemoMode());
    assert.deepEqual(await adapter.probeServer(origin), { ok: true, version: health.version, authRequired: false });
    await adapter.connectToServer({ url: origin });
    const live = adapter.state.liveVms[0];
    const host = adapter.state.liveHostSnapshot;
    assert.ok(live && host, adapter.state.lastError);
    assert.equal(live.state, 'Running');
    assert.equal(live.uptime, '25:02:03');
    assert.equal(live.cores, 4);
    assert.equal(live.memoryGb, 4);
    assert.equal(live.disks[0].key, 'storage-selection');
    assert.equal(live.disks[0].controllerLocation, 1);
    assert.equal(live.disks[0].virtualCapacityBytes, 64 * gib);
    assert.equal(live.adapters[0].ipv4[0], '192.168.1.20');
    assert.equal(live.adapters[0].accessVlanId, 22);
    assert.equal(live.adapters[0].bandwidthLimitMbps, 4);
    assert.equal(live.adapters[0].dhcpGuard, true);
    assert.equal(host.sys.memoryGb, 16);
    assert.equal(host.disks[0].number, 4);
    assert.equal(host.disks[0].sizeBytes, 128 * gib);
    assert.equal(resolveDiskNumberForPath(diskPath, host.disks), 4);
    assert.equal(host.gpus[0].vramBytes, 8 * gib);
    assert.equal(host.gpus[0].driverVersion, '32.0.1');
    assert.equal(host.pcieDevices[0].ownerVmId, vmId);
    assert.equal(host.nics[0].ipv4, '192.168.1.12');
    assert.equal(host.nics[0].hasInternetAccess, false);

    const details = await adapter.loadVmDetails(vmId);
    assert.ok(details);
    assert.equal(details.configurationFilePath, 'D:\\VMs\\vm.vmcx');
    assert.equal(pickField(details.procRaw, 'Count'), 4);
    assert.equal(pickField(details.memRaw, 'Startup'), 4096);
    assert.deepEqual(details.checkpointNodes.map(node => [node.id, node.parentId]), [
      ['checkpoint-1', null], ['CURRENT_STATE', 'checkpoint-1']
    ]);

    const installed = await adapter.getUnattendedInstallStatus(vmId);
    assert.equal(installed.phase, 'WaitingForGuest');
    assert.equal(installed.isServerCore, true);
    assert.equal(installed.powerOnConfirmed, true);
    const pcieSession = await adapter.createPcieAssignmentSession({ device: host.pcieDevices[0], targetKind: 'host' });
    const assignment = await pcieSession.getState();
    assert.equal(assignment.decisionKind, 'ConfirmMmio');
    assert.equal(assignment.messageCard.requestId, requestId);
    assert.equal(assignment.isFinished, false);
    await pcieSession.release();
    const gpuSession = await adapter.startGpuDeploymentSession({ vmId, vmName: live.name, gpus: host.gpus });
    const deployment = await gpuSession.getStatus();
    assert.equal(deployment.pendingDecision.id, requestId);
    assert.equal(deployment.canGoBack, true);
    assert.equal(deployment.stepProgressPercent, 50);
    assert.equal(deployment.outcomeUnknown, true);
    await gpuSession.release();
  });
}

test('host network readings preserve zero, handle unavailable values and deduplicate samples', () => {
  for (const wire of [value => value, camelCase]) {
    const target = mapHostInterface(wire(nic));
    const sample = { State: 'Valid', ObservedAtUtc: observedAtUtc };
    const throughput = { BytesSentPerSec: 0, BytesReceivedPerSec: 125_000 };
    const reading = wire({ Sample: sample, Throughput: throughput });
    applyNetworkReading(target, reading, observedAtUtc);
    applyNetworkReading(target, reading, observedAtUtc);
    assert.deepEqual(target.sendPts, [0]);
    assert.deepEqual(target.recvPts, [1]);
    const sameLink = mapHostInterface(wire(nic), target);
    assert.deepEqual(sameLink.recvPts, [1]);
    const down = mapHostInterface(wire({ ...nic, LinkUp: false }), target);
    assert.deepEqual(down.recvPts, []);
    applyNetworkReading(target, undefined, '2026-12-10T00:00:02Z');
    assert.deepEqual(target.sendPts, [0, null]);
    assert.equal(target.recvRate, '--');
  }
});

test('Server HTTP transport follows routes and scoped console and operation shapes', async t => {
  const requests = [];
  const scopeRequests = [];
  const passwordInfo = { ...info, authenticationMode: 'password' };
  const initialEvent = { sequence: 1, time: observedAtUtc, name: 'progress', requestId: null, arguments: ['working'] };
  t.mock.method(globalThis, 'fetch', async (input, init) => {
    const url = new URL(input);
    requests.push({ method: init.method, route: url.pathname });
    if (url.pathname === '/api/v1/health') return json({ ...health, authRequired: true });
    if (url.pathname === '/api/v1/auth/login') {
      return json({ token: 'server-token', sessionId: requestId, expiresAt: '2099-01-01T00:00:00Z', clientName: 'ExHyperV.WoW' });
    }
    if (url.pathname === '/api/v1/server/info') return json(passwordInfo);
    if (url.pathname === '/api/v1/vms/' + vmId + '/console/backends') return json(directory);
    if (url.pathname === '/api/v1/auth/ws-ticket') {
      scopeRequests.push(JSON.parse(init.body));
      return json({ ticket: 'console-ticket', expiresAt: observedAtUtc });
    }
    if (url.pathname === '/api/v1/host/fs') {
      assert.deepEqual(Object.fromEntries(url.searchParams), { path: 'D:\\VMs', kind: 'file', ext: '.vhdx' });
      return json(hostFs);
    }
    if (url.pathname === '/api/v1/core/call') return json({ operationId }, 202);
    if (url.pathname === '/api/v1/operations/' + operationId && init.method === 'GET') {
      assert.equal(url.searchParams.get('eventLimit'), '50');
      return json({
        operationId, state: 'Completed', createdAt: observedAtUtc, completedAt: observedAtUtc, cancellationRequested: false,
        events: { events: [initialEvent], dropped: 0, remaining: 0, resourceLimitReached: false },
        pendingCallbacks: [], result: { success: true, result: { success: true, hasData: true, data: { completed: true } } }
      });
    }
    return new Response(null, { status: 204 });
  });
  const client = createServerClient();
  t.after(() => client.disconnect());
  assert.deepEqual((await client.connect({ url: origin, password: 'test-password' })).info, passwordInfo);
  assert.deepEqual(await client.hostFs({ path: 'D:\\VMs', kind: 'file', ext: '.vhdx' }, undefined), hostFs);
  assert.deepEqual(await requestConsoleConnection(client, vmId, 'enhanced', false, ['Watch', 'Clipboard']), {
    mode: 'live', serverUrl: origin, ticket: 'console-ticket', backendId: 'RdpEnhanced',
    protocol: 2, rights: ['Watch', 'Clipboard'], extension: null, supportedEncodings: ['raw', 'regions']
  });
  assert.equal((await requestConsoleConnection(client, vmId, 'external', true)).backendId, 'External');
  assert.deepEqual(scopeRequests, [
    { vmId, backendId: 'RdpEnhanced', channel: 'console', requestedRights: ['Watch', 'Clipboard'] },
    { vmId, backendId: 'External', channel: 'console', requestedRights: ['Watch'] }
  ]);
  await assert.rejects(requestConsoleConnection(client, vmId, 'enhanced', false, ['Control']));
  const progress = [];
  const result = await client.call('M:ExHyperV.Services.VmQueryService.GetVmListAsync', {}, {
    background: true, onProgress: events => progress.push(...events)
  });
  assert.deepEqual(result, { completed: true });
  assert.deepEqual(progress, [initialEvent]);
  assert.ok(requests.some(request => request.method === 'DELETE' && request.route === '/api/v1/operations/' + operationId));
});

class TelemetrySocket extends EventTarget {
  readyState = 1;
  sent = [];
  constructor(url) {
    super();
    this.url = new URL(url);
  }
  send(message) {
    this.sent.push(JSON.parse(message));
  }
  close() {
    this.readyState = 3;
  }
  publish(data) {
    this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(data) }));
  }
}

test('Server telemetry packets update the active VM and host snapshots', async t => {
  const browserSocket = globalThis.WebSocket;
  const created = [];
  Object.defineProperty(globalThis, 'WebSocket', { value: class extends TelemetrySocket {
    constructor(url) {
      super(url);
      created.push(this);
    }
  }, configurable: true, writable: true });
  t.after(() => Object.defineProperty(globalThis, 'WebSocket', { value: browserSocket, configurable: true, writable: true }));
  t.mock.method(globalThis, 'fetch', async (input, init) => {
    const url = new URL(input);
    if (url.pathname === '/api/v1/health') return json(health);
    if (url.pathname === '/api/v1/server/info') return json(info);
    if (url.pathname === '/api/v1/core/call') {
      const { apiId } = JSON.parse(init.body);
      const member = apiId.slice(apiId.indexOf(':') + 1).split('(')[0].split('.').slice(-2).join('.');
      const result = member.endsWith('.#ctor') ? { $handle: 'query' } : camelCase(serviceResults.get(member) ?? null);
      return json({ success: true, result });
    }
    return new Response(null, { status: 204 });
  });
  const adapter = createServerAdapter();
  t.after(() => adapter.switchToDemoMode());
  await adapter.connectToServer({ url: origin });
  await adapter.syncTelemetrySubscription({ host: true, vmIds: [vmId] });
  assert.equal(created.length, 1);
  const socket = created[0];
  assert.equal(socket.url.pathname, '/ws/v1/telemetry');
  socket.dispatchEvent(new Event('open'));
  assert.deepEqual(socket.sent[0], {
    type: 'subscribe', host: true, vmIds: [vmId], metrics: ['cpu', 'memory', 'disk', 'network', 'gpu', 'hostThreads'], intervalMs: 1000
  });
  const sample = { state: 'Valid', observedAtUtc };
  const row = values => ({ key: vmId, values, collections: {}, observedIPv4: null, arpIssue: null });
  socket.publish({
    type: 'telemetry', timestamp: observedAtUtc,
    host: {
      cpu: [{ coreId: 0, usage: 22, sample }], memory: { availableMiB: 4096, totalMiB: 16384 },
      disk: { 4: { activePercent: 10, readBytesPerSec: 1048576, writeBytesPerSec: 0 } },
      network: { [nicId]: { connectionId: nicId, name: 'Ethernet', description: 'Management',
        reading: { sample, throughput: { bytesSentPerSec: 125000, bytesReceivedPerSec: 0 } } }, switches: {} }
    },
    vms: {
      [vmId]: {
        cpu: row({ 'Processor.UsagePercent': { state: 'Available', observedAtUtc, value: 33.5, issue: null } }),
        memory: row({ 'Memory.AssignedMiB': { state: 'Available', observedAtUtc, value: 5120, issue: null } }),
        gpu: { state: 'Unavailable', issue: 'No sample' }
      }
    }
  });
  const host = adapter.state.liveHostSnapshot;
  const live = adapter.state.liveVms[0];
  assert.equal(host.sys.cpuPct, 22);
  assert.equal(host.sys.memPct, 75);
  assert.equal(host.disks[0].readBytesPerSec, 1048576);
  assert.deepEqual(host.nics[0].sendPts, [1]);
  assert.equal(live.telemetry.cpuPct, 33.5);
  assert.equal(live.assignedMemoryMiB, 5120);
  await adapter.syncTelemetrySubscription();
  assert.equal(socket.readyState, 3);
  socket.publish({ type: 'telemetry', timestamp: observedAtUtc, host: { cpu: [{ coreId: 0, usage: 99, sample }] }, vms: {} });
  assert.equal(host.sys.cpuPct, 22);
});

test('DTO fixture fields match the Server endpoint declarations and Core enum', () => {
  const endpoints = readFileSync(new URL('Hosting/Endpoints.cs', server), 'utf8');
  const browse = readFileSync(new URL('Hosting/HostBrowseEndpoints.cs', server), 'utf8');
  const sockets = readFileSync(new URL('Hosting/SocketRoutes.cs', server), 'utf8');
  const telemetry = readFileSync(new URL('Hosting/TelemetrySocket.cs', server), 'utf8');
  const openApi = readFileSync(new URL('Hosting/OpenApiDocument.cs', server), 'utf8');
  assert.match(endpoints, /MapGroup\("\/api\/v1"\)/);
  for (const route of ['/health', '/server/info', '/vms/{vmId:guid}/console/backends', '/operations/{operationId:guid}']) {
    assert.ok(endpoints.includes('MapGet("' + route + '"'));
  }
  assert.ok(browse.includes('MapGet("/host/fs"'));
  assert.ok(sockets.includes('MapGet("/ws/v1/telemetry"'));
  assert.match(telemetry, /new \{ type = "telemetry", timestamp = DateTimeOffset\.UtcNow, host, vms \}/);
  const serverInfoRecord = endpoints.match(/record ServerInfoReply\([^)]*\);/s)?.[0] ?? '';
  const serverInfo = serverInfoRecord + '\n' + endpoints.slice(endpoints.indexOf('MapGet("/server/info"'), endpoints.indexOf('MapGet("/openapi.json"'));
  for (const field of Object.keys(info)) assert.match(serverInfo, new RegExp('\\b' + field + '\\b', 'i'));
  for (const field of [...Object.keys(health), ...Object.keys(directory), ...Object.keys(hostFs), 'pendingCallbacks', 'result']) {
    assert.ok(openApi.includes('("' + field + '",'), 'Missing Server OpenAPI field ' + field);
  }
  const state = api.types.find(entry => entry.shortName === 'GpuDeploymentState');
  assert.ok(state.members.some(member => member.uid.endsWith('.' + gpuState.State)));
});

test('browser data modules match their authoritative Core JSON', () => {
  assert.deepEqual(workspaceFixtures, readJson(new URL('Fixtures/workspace-fixtures.json', core)));
  assert.deepEqual(uiSchema, readJson(new URL('UiSchema.json', core)));
});
