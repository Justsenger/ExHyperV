import test from 'node:test';
import assert from 'node:assert/strict';
import { createExtensions } from '../scripts/app/extensions.js';
import {
  formatMemoryTooltipText,
  formatGpuQuotaListSummary,
  getSavedGpuQuota,
  hasActiveGpuQuota,
  inspectGpuQuotaExtension,
  resolveGpuQuotaCodecSupport,
  resolveGpuQuotaMemoryBounds,
  setSavedGpuQuota,
  stepGpuSessionLimit
} from '../scripts/devices/gpu-quota.js';
import { renderGpuWorkbench } from '../scripts/devices/gpu.js';

function createDomStub() {
  const previous = {
    document: globalThis.document,
    requestAnimationFrame: globalThis.requestAnimationFrame
  };
  Object.assign(globalThis, {
    document: { getElementById: () => null },
    requestAnimationFrame: (fn) => fn(0)
  });
  return () => Object.assign(globalThis, previous);
}

function createHostStub() {
  return {
    innerHTML: '',
    querySelector: () => null,
    querySelectorAll: () => []
  };
}

test('gpu-quota extension entry visibility strictly follows section 2.2 order', () => {
  const state = { extensionModules: null, extensionEntries: {}, extensionError: false };
  const ext = createExtensions({ state });

  // 1. Directory loading -> visible but not usable, never reported as absent
  let slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'loading');
  assert.equal(slot.visible, true);
  assert.equal(slot.usable, false);

  // 2. Directory error -> visible but not usable, never reported as absent
  state.extensionError = true;
  slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'error');
  assert.equal(slot.visible, true);
  assert.equal(slot.usable, false);

  // 3. Directory loaded, gpu-quota absent -> greyed entry with install hint
  state.extensionError = false;
  state.extensionModules = [];
  slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'absent');
  assert.equal(slot.visible, true);
  assert.equal(slot.usable, false);
  assert.match(slot.reason, /需要安装扩展/);

  // 4. Installed with default-off switch -> completely hidden
  const mod = {
    slotId: 'gpu-quota',
    name: 'GPU 配额',
    description: '为虚拟机的 GPU 分区配置显存与性能限制',
    version: '1.0.0',
    service: 'ready',
    onDemand: true,
    authorization: 'granted',
    capabilities: ['gpu.memory-quota', 'gpu.compute-quota'],
    restricted: []
  };
  state.extensionModules = [mod];
  slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'hidden');
  assert.equal(slot.visible, false);
  assert.equal(slot.usable, false);

  // 5. Switch ON + granted -> usable
  state.extensionEntries['gpu-quota'] = true;
  slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'ready');
  assert.equal(slot.visible, true);
  assert.equal(slot.usable, true);
  assert.equal(slot.canUse('gpu.memory-quota'), true);
  assert.equal(slot.canUse('gpu.compute-quota'), true);

  // 6. Switch ON + unknown authorization -> never usable
  state.extensionModules = [{ ...mod, authorization: 'unknown' }];
  slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'unavailable');
  assert.equal(slot.visible, true);
  assert.equal(slot.usable, false);
  assert.match(slot.reason, /未确认/);

  // 7. Switch ON + partial restriction -> only non-restricted capability usable
  state.extensionModules = [{ ...mod, authorization: 'partial', restricted: ['gpu.compute-quota'] }];
  slot = inspectGpuQuotaExtension(ext);
  assert.equal(slot.status, 'ready');
  assert.equal(slot.canUse('gpu.memory-quota'), true);
  assert.equal(slot.canUse('gpu.compute-quota'), false);
});

test('discrete GPU shows physical VRAM ratio while UMA iGPU shows capacity only', () => {
  const discreteGpu = {
    name: 'NVIDIA GeForce RTX 4090',
    memoryText: '24 GB',
    instanceId: 'PCI\\VEN_10DE&DEV_2684\\0'
  };
  const discreteBounds = resolveGpuQuotaMemoryBounds(discreteGpu, [discreteGpu]);
  assert.equal(discreteBounds.isDiscrete, true);
  assert.equal(discreteBounds.totalMiB, 24576);
  assert.match(formatMemoryTooltipText(8192, discreteBounds), /占物理显存 33%/);
  assert.equal(formatMemoryTooltipText(null, discreteBounds), '不限');
  assert.equal(discreteBounds.stops[0], 512);
  assert.equal(discreteBounds.stops[discreteBounds.stops.length - 1], null);

  const igpu = {
    name: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
    memoryText: '128 MB',
    sharedMemoryText: '7.8 GB',
    instanceId: 'ACPI\\VEN_QCOM&DEV_0C36\\0'
  };
  const igpuBounds = resolveGpuQuotaMemoryBounds(igpu, [igpu]);
  assert.equal(igpuBounds.isDiscrete, false);
  assert.equal(igpuBounds.isUma, true);
  assert.doesNotMatch(formatMemoryTooltipText(2048, igpuBounds), /物理显存/);
  assert.match(formatMemoryTooltipText(2048, igpuBounds), /2 GB/);
  // Stepper transitions: null -> +1 => 1 -> +1 => 2; 1 -> -1 => null (unlimited)
  assert.equal(stepGpuSessionLimit(null, 1), 1);
  assert.equal(stepGpuSessionLimit(1, 1), 2);
  assert.equal(stepGpuSessionLimit(2, -1), 1);
  assert.equal(stepGpuSessionLimit(1, -1), null);
  // Codec capability defaults: three supported vendors; explicit backend capability always wins
  assert.deepEqual(resolveGpuQuotaCodecSupport(discreteGpu), {
    encodeSupported: true,
    encodeReason: '',
    decodeSupported: true,
    decodeReason: ''
  });
  const amdSupport = resolveGpuQuotaCodecSupport({
    name: 'AMD Radeon RX 7600M XT',
    manu: 'AMD',
    instanceId: 'PCI\\VEN_1002&DEV_7480\\0'
  });
  assert.equal(amdSupport.encodeSupported, true);
  assert.equal(amdSupport.encodeReason, '');
  assert.equal(resolveGpuQuotaCodecSupport({ vendor: 'Intel' }).encodeSupported, true);
  assert.equal(resolveGpuQuotaCodecSupport({ vendor: 'Qualcomm' }).decodeSupported, false);
  assert.equal(resolveGpuQuotaCodecSupport({ vendor: 'AMD', quotaCapabilities: { decode: false } }).decodeSupported, false);
  assert.equal(amdSupport.decodeSupported, true);
  assert.equal(
    resolveGpuQuotaCodecSupport({
      name: 'NVIDIA A100',
      instanceId: 'PCI\\VEN_10DE&DEV_20B0\\0',
      quotaCapabilities: { encode: false, decode: true }
    }).encodeSupported,
    false
  );
  assert.equal(
    resolveGpuQuotaCodecSupport({
      name: 'Intel Arc A380',
      instanceId: 'PCI\\VEN_8086&DEV_56A5\\0',
      quotaCapabilities: { encode: true, decode: true }
    }).encodeSupported,
    true
  );
});

test('quotas are stored independently per adapter and hidden on NPU tab', () => {
  const restore = createDomStub();
  try {
    const state = {
      gpuMode: 'list',
      gpuAssignmentsByVm: {},
      extensionModules: [{
        slotId: 'gpu-quota',
        name: 'GPU 配额',
        description: '为虚拟机的 GPU 分区配置显存与性能限制',
        version: '1.0.0',
        service: 'ready',
        onDemand: true,
        authorization: 'granted',
        capabilities: ['gpu.memory-quota', 'gpu.compute-quota'],
        restricted: []
      }],
      extensionEntries: { 'gpu-quota': true },
      extensionError: false
    };
    const ext = createExtensions({ state });
    const gpuA = { id: 'g1', deviceKind: 'gpu', name: 'GPU A', memoryText: '24 GB', instanceId: 'PCI\\VEN_10DE&DEV_2684\\1' };
    const gpuB = { id: 'g2', deviceKind: 'gpu', name: 'GPU B', memoryText: '24 GB', instanceId: 'PCI\\VEN_10DE&DEV_2684\\2' };
    const npu = { id: 'n1', deviceKind: 'npu', name: 'NPU', memoryText: '--', sharedMemoryText: '7.8 GB', instanceId: 'ACPI\\NPU\\0' };

    setSavedGpuQuota(state, 'vm-1', gpuA, { memoryMiB: 4096, performancePercent: 50, maxEncodeSessions: 2, maxDecodeSessions: null, status: 'applied' });
    assert.equal(getSavedGpuQuota(state, 'vm-1', gpuA).memoryMiB, 4096);
    assert.equal(getSavedGpuQuota(state, 'vm-1', gpuB).memoryMiB, null);
    assert.equal(getSavedGpuQuota(state, 'vm-1', gpuB).performancePercent, 100);
    assert.equal(getSavedGpuQuota(state, 'vm-1', gpuB).maxEncodeSessions, null);
    assert.equal(getSavedGpuQuota(state, 'vm-1', gpuB).maxDecodeSessions, null);
    assert.equal(hasActiveGpuQuota({ maxEncodeSessions: 0 }), false);
    assert.equal(hasActiveGpuQuota({ maxEncodeSessions: 2 }), true);

    // GPU tab renders per-card quota button & summary
    const gpuHost = createHostStub();
    state.gpuAssignmentsByVm['vm-1'] = [gpuA, gpuB, npu];
    renderGpuWorkbench(gpuHost, {
      isLive: false,
      deviceKind: 'gpu',
      vm: { id: 'vm-1', name: 'test', gpus: [gpuA, gpuB, npu] },
      state,
      HOST_GPUS: [gpuA, gpuB, npu],
      INITIAL_GPU_PARTITIONS: [],
      INITIAL_GPU_ASSIGNMENTS: [],
      extensions: ext,
      renderTitleFirstKvItemHtml: () => '',
      renderSettingLabelHtml: (t) => t
    });
    assert.match(gpuHost.innerHTML, /data-gpu-quota="0"/);
    assert.match(gpuHost.innerHTML, /data-gpu-quota="1"/);
    assert.match(gpuHost.innerHTML, /显存 4096 MiB \/ 性能 50% \/ 编码 2 路/);
    // Expanded KV grid stays pure hardware specs (no redundant GPU quota KV box)
    assert.doesNotMatch(gpuHost.innerHTML, /dt-kv-title">GPU 配额/);

    // NPU tab renders zero quota UI
    const npuHost = createHostStub();
    renderGpuWorkbench(npuHost, {
      isLive: false,
      deviceKind: 'npu',
      vm: { id: 'vm-1', name: 'test', gpus: [gpuA, gpuB, npu] },
      state,
      HOST_GPUS: [gpuA, gpuB, npu],
      INITIAL_GPU_PARTITIONS: [],
      INITIAL_GPU_ASSIGNMENTS: [],
      extensions: ext,
      renderTitleFirstKvItemHtml: () => '',
      renderSettingLabelHtml: (t) => t
    });
    assert.doesNotMatch(npuHost.innerHTML, /data-gpu-quota|GPU 配额/);

    // Switch OFF hides all quota entries on GPU tab too
    state.extensionEntries['gpu-quota'] = false;
    const hiddenHost = createHostStub();
    renderGpuWorkbench(hiddenHost, {
      isLive: false,
      deviceKind: 'gpu',
      vm: { id: 'vm-1', name: 'test', gpus: [gpuA] },
      state,
      HOST_GPUS: [gpuA],
      INITIAL_GPU_PARTITIONS: [],
      INITIAL_GPU_ASSIGNMENTS: [],
      extensions: ext,
      renderTitleFirstKvItemHtml: () => '',
      renderSettingLabelHtml: (t) => t
    });
    assert.doesNotMatch(hiddenHost.innerHTML, /data-gpu-quota|GPU 配额/);
  } finally {
    restore();
  }
});

test('driver-update warning summary and unconfirmed states never claim quota is applied', () => {
  const skippedWithPrev = formatGpuQuotaListSummary(
    { memoryMiB: 2048, performancePercent: 50, status: 'skipped', previousQuotaDetected: true },
    { usable: false, status: 'unavailable', authorization: 'denied', reason: '扩展未授权' }
  );
  assert.equal(skippedWithPrev.text, '原配额未延续');
  assert.equal(skippedWithPrev.caution, true);

  const unconfirmed = formatGpuQuotaListSummary(
    { memoryMiB: 2048, performancePercent: 50, status: 'unconfirmed', previousQuotaDetected: false },
    { usable: false, status: 'unavailable', authorization: 'unknown', reason: '授权状态未确认，暂不可用' }
  );
  assert.equal(unconfirmed.text, '授权未确认');
  assert.equal(unconfirmed.caution, true);
});

test('quota subpage uses flat 2x2 cards with clean header and picker button omits text label', () => {
  const restore = createDomStub();
  try {
    const gpuA = {
      id: 'g1',
      deviceKind: 'gpu',
      name: 'NVIDIA GeForce RTX 4090',
      manu: 'NVIDIA',
      vendor: 'NVIDIA',
      memoryText: '24 GB',
      driverVersion: '32.0.15.6636',
      partitionable: true,
      instanceId: 'PCI\\VEN_10DE&DEV_2684\\1'
    };
    const state = {
      gpuMode: 'quota',
      gpuQuotaTargetKey: 'PCI\\VEN_10DE&DEV_2684\\1',
      gpuAssignmentsByVm: { 'vm-1': [gpuA] },
      selectedHostGpuIds: ['g1'],
      extensionModules: [{
        slotId: 'gpu-quota',
        name: 'GPU 配额',
        description: '为虚拟机的 GPU 分区配置显存与性能限制',
        version: '1.0.0',
        service: 'ready',
        onDemand: true,
        authorization: 'granted',
        capabilities: ['gpu.memory-quota', 'gpu.compute-quota'],
        restricted: []
      }],
      extensionEntries: { 'gpu-quota': true },
      extensionError: false
    };
    const ext = createExtensions({ state });

    const subHost = createHostStub();
    renderGpuWorkbench(subHost, {
      isLive: false,
      deviceKind: 'gpu',
      vm: { id: 'vm-1', name: 'test', gpus: [gpuA] },
      state,
      HOST_GPUS: [gpuA],
      INITIAL_GPU_PARTITIONS: [],
      INITIAL_GPU_ASSIGNMENTS: [],
      extensions: ext,
      renderTitleFirstKvItemHtml: () => '',
      renderSettingLabelHtml: (title) => title
    });
    assert.doesNotMatch(subHost.innerHTML, /dev-b-sub/);
    assert.doesNotMatch(subHost.innerHTML, /gpu-quota-status-pill/);
    assert.doesNotMatch(subHost.innerHTML, /energy-equiv-text/);
    assert.doesNotMatch(subHost.innerHTML, /高级选项/);
    assert.match(subHost.innerHTML, /data-gpu-quota-card="memory"/);
    assert.match(subHost.innerHTML, /data-gpu-quota-card="performance"/);
    assert.match(subHost.innerHTML, /data-gpu-quota-card="encode"/);
    assert.match(subHost.innerHTML, /data-gpu-quota-card="decode"/);
    // Top row: 2 sliders default to right-full unlimited; bottom row: 2 stepper cards default to unlimited
    assert.equal((subHost.innerHTML.match(/--energy-ratio:1\.0000/g) || []).length, 2);
    assert.equal((subHost.innerHTML.match(/gpu-quota-stepper/g) || []).length, 2);
    assert.equal((subHost.innerHTML.match(/placeholder="不限"/g) || []).length, 4);

    // Add GPU picker row button renders icon + chevron without static "配额" text
    state.gpuMode = 'select';
    state.gpuAssignmentsByVm['vm-1'] = [];
    const pickHost = createHostStub();
    renderGpuWorkbench(pickHost, {
      isLive: false,
      deviceKind: 'gpu',
      vm: { id: 'vm-1', name: 'test', gpus: [] },
      state,
      HOST_GPUS: [gpuA],
      INITIAL_GPU_PARTITIONS: [],
      INITIAL_GPU_ASSIGNMENTS: [],
      extensions: ext,
      renderTitleFirstKvItemHtml: () => '',
      renderSettingLabelHtml: (title) => title
    });
    assert.match(pickHost.innerHTML, /data-gpu-picker-quota-toggle=/);
    assert.doesNotMatch(pickHost.innerHTML, />配额</);
  } finally {
    restore();
  }
});

test('live gpu quota session scans partitions, posts apply/remove REST payload, and enforces auth confirmation', async () => {
  const { createGpuPcieOps } = await import('../scripts/adapter/gpu-pcie-ops.js');
  const calls = [];
  const client = {
    call: async (apiId, args) => {
      calls.push({ kind: 'core', apiId, args });
      if (apiId.includes('VmConfigurationState.ReadAsync')) {
        return { IsPoweredOff: true, State: 'Off' };
      }
      if (apiId.includes('ScanVmPartitionsAsync')) {
        return {
          Success: true,
          OutcomeUnknown: false,
          CleanupRequired: false,
          Errors: [],
          CleanupErrors: [],
          Partitions: [
            {
              PartitionGuid: '11111111-1111-1111-1111-111111111111',
              PartitionNumber: 2,
              SizeInBytes: 128 * 1024 ** 3,
              OsType: 'Windows',
              TypeDescription: 'Windows 11 Pro',
              DiskPath: 'C:\\VMs\\test.vhdx',
              DiskDisplayName: 'test.vhdx',
              IsBitLocker: false
            }
          ]
        };
      }
      throw new Error(`Unexpected core call: ${apiId}`);
    },
    applyGpuQuota: async (vmId, body) => {
      calls.push({ kind: 'apply', vmId, body });
      return {
        success: true,
        result: {
          outcome: 'Completed',
          authorization: 'granted',
          previousQuotaDetected: false,
          deployedCount: 1,
          restoredCount: 0,
          verifiedSha256: true
        }
      };
    },
    removeGpuQuota: async (vmId, body) => {
      calls.push({ kind: 'remove', vmId, body });
      return {
        success: true,
        result: {
          outcome: 'Completed',
          authorization: 'denied',
          previousQuotaDetected: true,
          deployedCount: 0,
          restoredCount: 1,
          verifiedSha256: true
        }
      };
    }
  };

  const ops = createGpuPcieOps(/** @type {any} */ ({
    client,
    adapterState: {},
    handleStore: {
      callWithVmGpuHandle: (apiId, args) => client.call(apiId, args)
    },
    vmQuery: {
      refreshVmList: async () => {},
      loadVmDetails: async () => {}
    },
    vmLifecycleOps: {
      executeVmPower: async () => {}
    },
    hostOps: {
      refreshHostSnapshot: async () => {}
    }
  }));

  const vmId = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
  const gpu = {
    name: 'NVIDIA GeForce RTX 4090',
    manu: 'NVIDIA',
    instanceId: 'PCI\\VEN_10DE&DEV_2684\\0'
  };
  const applySession = await ops.startGpuQuotaSession({
    vmId,
    gpus: [gpu],
    action: 'apply',
    quotasByKey: {
      'PCI\\VEN_10DE&DEV_2684\\0': {
        memoryMiB: 4096,
        performancePercent: 60,
        maxEncodeSessions: 2,
        maxDecodeSessions: 4
      }
    }
  });
  const applyFinal = await applySession.start();
  assert.equal(applyFinal.state, 'Completed');
  assert.equal(applyFinal.quotaResult.outcome, 'Completed');
  const applyCall = calls.find((c) => c.kind === 'apply');
  assert.ok(applyCall);
  assert.equal(applyCall.body.partitionId, '11111111-1111-1111-1111-111111111111');
  assert.deepEqual(applyCall.body.quotas, [
    {
      deviceRef: 'PCI\\VEN_10DE&DEV_2684\\0',
      vendor: 'nvidia',
      computePercent: 60,
      memoryMiB: 4096,
      maxEncodeSessions: 2,
      maxDecodeSessions: 4
    }
  ]);

  const removeSession = await ops.startGpuQuotaSession({
    vmId,
    gpus: [gpu],
    action: 'remove',
    quotasByKey: {}
  });
  const removeFinal = await removeSession.start();
  assert.equal(removeFinal.state, 'Completed');
  const removeCall = calls.find((c) => c.kind === 'remove');
  assert.ok(removeCall);
  assert.equal(removeCall.body.partitionId, '11111111-1111-1111-1111-111111111111');
});

test('DiskPartitionInfo public contract exports PartitionGuid and all fields consumed by WoW quota scan', async () => {
  const { readFile } = await import('node:fs/promises');
  const apiUrl = new URL('../../ExHyperV.Core/Contracts/API.json', import.meta.url);
  const apiDoc = JSON.parse(await readFile(apiUrl, 'utf8'));
  const diskPartitionType = apiDoc.types.find((t) => t.uid === 'T:ExHyperV.Models.DiskPartitionInfo');
  assert.ok(diskPartitionType, 'DiskPartitionInfo must exist in Core public API.json');
  const exportedProps = new Set(
    (diskPartitionType.members || [])
      .filter((m) => String(m.uid || '').startsWith('P:'))
      .map((m) => m.name)
  );
  for (const required of [
    'PartitionGuid',
    'PartitionNumber',
    'SizeInBytes',
    'OsType',
    'TypeDescription',
    'DiskPath',
    'DiskDisplayName',
    'IsBitLocker'
  ]) {
    assert.ok(exportedProps.has(required), `DiskPartitionInfo must publicly export ${required} for Server ApiCodec serialization`);
  }
});
