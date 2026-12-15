import { memoryPercent } from '../memory-display.js';
import {
  BYTES_PER_GIB,
  formatBytesBinary,
  formatBytesCompact,
  formatRateBytes,
  pushSeries,
  toNullableNumber,
  toNullablePercent
} from './formatters.js';
import { normalizeGpuDeviceId } from './host-mappers.js';
import { appendNetworkPoint, applyNetworkReading, ipList, networkId } from './network-mappers.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createTelemetryStream(context) {
  const { adapterState, hooks, client } = context;
  const { runtime } = context;

  let livePollTimer = null;
  let inflightSlowHostPoll = null;
  let lastVisibilityResumeAt = 0;
  let telemetryGeneration = 0;
  let opening = false;
  let retryDelay = 1000;

  function retryTelemetry(gen) {
    if (gen !== telemetryGeneration || !runtime.desiredTelemetryArgs || adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) {
      runtime.telemetryPausedByVisibility = true;
      return;
    }
    adapterState.telemetryRetryTimer = setTimeout(() => {
      if (gen !== telemetryGeneration) return;
      adapterState.telemetryRetryTimer = null;
      if (runtime.desiredTelemetryArgs) void syncTelemetrySubscription(runtime.desiredTelemetryArgs);
    }, retryDelay);
    retryDelay = Math.min(30000, retryDelay * 2);
  }
  let visibilityHandler = null;
  const FAST_POLL_MS = 4000;
  const SLOW_POLL_MS = 16000;
  const VISIBILITY_RESUME_COOLDOWN_MS = 2500;

  function closeTelemetrySocket() {
    telemetryGeneration++;
    opening = false;
    retryDelay = 1000;
    if (adapterState.telemetryRetryTimer) {
      clearTimeout(adapterState.telemetryRetryTimer);
      adapterState.telemetryRetryTimer = null;
    }
    adapterState.telemetryKey = '';
    const sock = adapterState.telemetrySocket;
    adapterState.telemetrySocket = null;
    if (sock) {
      try {
        if (sock.readyState === 1) sock.send(JSON.stringify({ type: 'unsubscribe' }));
      } catch {}
      try {
        sock.close();
      } catch {}
    }
  }

  /** @param {import('../../types/contracts.js').TelemetryPacket} msg */
  function applyTelemetryPacket(msg) {
    if (!msg || msg.type !== 'telemetry' || adapterState.mode !== 'live') return;

    if (msg.host && adapterState.liveHostSnapshot) {
      const h = msg.host;
      const snap = adapterState.liveHostSnapshot;
      const sys = snap.sys;

      if (Array.isArray(h.cpu) && h.cpu.length > 0) {
        let sum = 0;
        let validCount = 0;
        const nextCores = Array.isArray(sys.coreHistories) ? [...sys.coreHistories] : [];
        h.cpu.forEach((c, idx) => {
          const coreIdx = typeof c.coreId === 'number' ? c.coreId : idx;
          const usage = typeof c.usage === 'number' ? c.usage : null;
          if (usage !== null) {
            sum += usage;
            validCount++;
            nextCores[coreIdx] = pushSeries(nextCores[coreIdx], Math.round(usage));
          }
        });
        if (validCount > 0) {
          const avg = Math.round(sum / validCount);
          sys.cpuPct = avg;
          sys.cpuHistory = pushSeries(sys.cpuHistory, avg);
          sys.coreHistories = nextCores;
          sys.threads = Math.max(sys.threads || 1, h.cpu.length);
        }
      }

      if (h.memory && typeof h.memory.totalMiB === 'number' && h.memory.totalMiB > 0) {
        const totalGb = h.memory.totalMiB / 1024;
        const usedGb = Math.max(0, (h.memory.totalMiB - (h.memory.availableMiB || 0)) / 1024);
        const pct = Math.round((usedGb / totalGb) * 100);
        sys.memoryGb = Number(totalGb.toFixed(1));
        sys.usedMemoryGb = Number(usedGb.toFixed(1));
        sys.memPct = pct;
        sys.memHistory = pushSeries(sys.memHistory, pct);
      }

      if (h.gpu && typeof h.gpu === 'object' && !h.gpu.issue) {
        const gpuEntries = Object.entries(h.gpu);
        snap.gpus.forEach((gpu) => {
          const normGpuId = normalizeGpuDeviceId(gpu.instanceId || gpu.id);
          const reading =
            h.gpu[gpu.id] ||
            gpuEntries.find(([k]) => k.toLowerCase() === String(gpu.id || '').toLowerCase())?.[1] ||
            (normGpuId ? gpuEntries.find(([k]) => normalizeGpuDeviceId(k) === normGpuId)?.[1] : null);
          if (reading && typeof reading === 'object' && !reading.issue) {
            const isNpu = gpu.deviceKind === 'npu';
            const pCompute = toNullablePercent(pickField(reading, 'pctCompute', 'PctCompute'));
            const p3d = isNpu ? pCompute : toNullablePercent(pickField(reading, 'pct3D', 'Pct3D'));
            const pCopy = isNpu ? null : toNullablePercent(pickField(reading, 'pctCopy', 'PctCopy'));
            const pEnc = isNpu ? null : toNullablePercent(pickField(reading, 'pctEnc', 'PctEnc'));
            const pDec = isNpu ? null : toNullablePercent(pickField(reading, 'pctDec', 'PctDec'));
            gpu.engines = {
              d3: p3d,
              copy: pCopy,
              enc: pEnc,
              dec: pDec,
              compute: pCompute
            };
            const validPcts = (isNpu ? [pCompute] : [p3d, pCopy, pEnc, pDec]).filter((v) => v !== null);
            gpu.pct = validPcts.length > 0 ? Math.max(...validPcts) : null;
            if (p3d !== null) gpu.pts3d = pushSeries(gpu.pts3d, p3d);
            if (pCopy !== null) gpu.ptsCopy = pushSeries(gpu.ptsCopy, pCopy);
            if (pEnc !== null) gpu.ptsEnc = pushSeries(gpu.ptsEnc, pEnc);
            if (pDec !== null) gpu.ptsDec = pushSeries(gpu.ptsDec, pDec);
            if (pCompute !== null) gpu.ptsCompute = pushSeries(gpu.ptsCompute, pCompute);

            const dedUsedRaw = toNullableNumber(pickField(reading, 'dedicatedMemoryUsedBytes', 'DedicatedMemoryUsedBytes'));
            const localUsedRaw = toNullableNumber(pickField(reading, 'localMemoryUsedBytes', 'LocalMemoryUsedBytes'));
            const sharedUsedRaw = toNullableNumber(pickField(reading, 'sharedMemoryUsedBytes', 'SharedMemoryUsedBytes'));
            const committedRaw = toNullableNumber(pickField(reading, 'committedMemoryBytes', 'CommittedMemoryBytes'));
            const dedUsedBytes = dedUsedRaw != null && dedUsedRaw >= 0 ? dedUsedRaw : null;
            const localUsedBytes = localUsedRaw != null && localUsedRaw >= 0 ? localUsedRaw : null;
            const sharedUsedBytes = sharedUsedRaw != null && sharedUsedRaw >= 0 ? sharedUsedRaw : null;
            const committedBytes = committedRaw != null && committedRaw >= 0 ? committedRaw : null;
            const effectiveDedBytes = isNpu ? null : (dedUsedBytes ?? localUsedBytes);
            const effectiveSharedBytes = sharedUsedBytes ?? committedBytes;

            gpu.dedicatedMemoryUsedBytes = dedUsedBytes;
            gpu.localMemoryUsedBytes = localUsedBytes;
            gpu.sharedMemoryUsedBytes = sharedUsedBytes;
            gpu.committedMemoryBytes = committedBytes;
            gpu.dedicatedUsedGb = effectiveDedBytes != null ? effectiveDedBytes / BYTES_PER_GIB : null;
            gpu.sharedUsedGb = effectiveSharedBytes != null ? effectiveSharedBytes / BYTES_PER_GIB : null;
            gpu.sharedVramUsedGb = gpu.sharedUsedGb;
            gpu.vramUsedGb = gpu.isUma || isNpu ? gpu.sharedUsedGb : gpu.dedicatedUsedGb;
            gpu.vramGb = gpu.vramUsedGb;
          }
        });
      }

      if (h.disk && typeof h.disk === 'object' && !h.disk.issue) {
        snap.disks.forEach((disk) => {
          const reading = h.disk[String(disk.number)] ?? h.disk[disk.number];
          if (reading && !reading.issue) {
            const activeRaw = toNullableNumber(pickField(reading, 'activePercent', 'ActivePercent'));
            const readRaw = toNullableNumber(pickField(reading, 'readBytesPerSec', 'ReadBytesPerSec'));
            const writeRaw = toNullableNumber(pickField(reading, 'writeBytesPerSec', 'WriteBytesPerSec'));
            const pct = activeRaw != null ? Math.min(100, Math.max(0, Math.round(activeRaw))) : null;
            const readBps = readRaw != null && readRaw >= 0 ? readRaw : null;
            const writeBps = writeRaw != null && writeRaw >= 0 ? writeRaw : null;
            disk.hasIoSample = pct !== null || readBps !== null || writeBps !== null;
            disk.pct = pct;
            disk.readBytesPerSec = readBps;
            disk.writeBytesPerSec = writeBps;
            disk.readRate = readBps != null ? formatRateBytes(readBps) : '--';
            disk.writeRate = writeBps != null ? formatRateBytes(writeBps) : '--';
            if (pct !== null || readBps !== null) {
              disk.readPts = pushSeries(disk.readPts, Math.min(100, Math.round(pct ?? (readBps / (1024 * 1024)))));
            }
            if (writeBps !== null) {
              disk.writePts = pushSeries(disk.writePts, Math.min(100, Math.round(writeBps / (1024 * 1024))));
            }
          }
        });
      }

      if ('network' in h) {
        const entries = h.network || {};
        const byId = new Map(Object.entries(entries).map(([key, entry]) => [networkId(entry?.connectionId || key), entry]));
        const bySwitch = new Map(Object.entries(entries.switches || {}).map(([id, entry]) => [networkId(id), entry]));
        for (const nic of [...snap.nics, ...snap.switches.flatMap(sw => sw.hostPorts)]) {
          applyNetworkReading(nic, pickField(byId.get(nic.id), 'reading'), msg.timestamp);
        }
        for (const sw of snap.switches) applyNetworkReading(sw, bySwitch.get(sw.id)?.reading, msg.timestamp);
      }

      if (h.hostThreads && Array.isArray(h.hostThreads.threads)) {
        snap.liveHostThreadReport = h.hostThreads;
      }

      sys.runningVmCount = adapterState.liveVms.filter((v) => v.running).length;
      sys.totalVmCount = adapterState.liveVms.length;
      hooks.onHostTelemetryTick?.(snap);
    }

    if (msg.vms && typeof msg.vms === 'object') {
      let changed = false;
      const isValidSample = (entry) =>
        entry &&
        typeof entry.value === 'number' &&
        Number.isFinite(entry.value) &&
        (entry.state === 'Available' || entry.state === 'Valid' || entry.state === 1 || entry.state == null);
      for (const [vmId, vmMetrics] of Object.entries(msg.vms)) {
        const vm = adapterState.liveVms.find((v) => v.id.toLowerCase() === vmId.toLowerCase());
        if (!vm || !vmMetrics || typeof vmMetrics !== 'object') continue;
        changed = true;
        const cpuVals = vmMetrics.cpu?.values || {};
        const cpuUsageObj = Object.values(cpuVals).find((x) => isValidSample(x));
        if (cpuUsageObj) {
          const pct = Number(Math.max(0, Math.min(100, Number(cpuUsageObj.value))).toFixed(1));
          vm.telemetry.cpuPct = pct;
          vm.telemetry.cpuHistory = pushSeries(vm.telemetry.cpuHistory, pct);
        }
        const coreRows = vmMetrics.cpu?.collections?.Processors?.rows;
        if (Array.isArray(coreRows)) {
          vm.telemetry.perCorePct ||= {};
          vm.telemetry.perCoreHistories ||= {};
          coreRows.forEach((row, idx) => {
            const keyIdx = Number(String(row.key || '').split(':').pop());
            const coreIdx = Number.isFinite(keyIdx) ? keyIdx : idx;
            const cVal = Object.values(row.values || {}).find((x) => isValidSample(x));
            if (cVal) {
              const corePct = Number(Math.max(0, Math.min(100, Number(cVal.value))).toFixed(1));
              vm.telemetry.perCorePct[coreIdx] = corePct;
              vm.telemetry.perCoreHistories[coreIdx] = pushSeries(
                vm.telemetry.perCoreHistories[coreIdx],
                corePct
              );
            }
          });
        }
        const memVals = vmMetrics.memory?.values || {};
        if (vmMetrics.memory && typeof vmMetrics.memory === 'object') {
          const assignedEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('assigned'));
          const demandEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('demand'));
          const availPctEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('availablepercent'));
          const guestAvailEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('guestavailable'));
          const pressureEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('pressure'));
          const smartPagingEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('smartpaging'));
          const assignedMiB = isValidSample(assignedEntry?.[1]) ? Number(assignedEntry[1].value) : null;
          const demandMiB = isValidSample(demandEntry?.[1]) ? Number(demandEntry[1].value) : null;
          const availPct = isValidSample(availPctEntry?.[1]) ? Number(availPctEntry[1].value) : null;
          const guestAvailMiB = isValidSample(guestAvailEntry?.[1]) ? Number(guestAvailEntry[1].value) : null;
          const pressurePct = isValidSample(pressureEntry?.[1]) ? Number(pressureEntry[1].value) : null;
          const smartPagingMiB = isValidSample(smartPagingEntry?.[1]) ? Number(smartPagingEntry[1].value) : null;

          if (assignedMiB !== null && assignedMiB > 0) {
            vm.assignedMemoryMiB = assignedMiB;
            vm.memoryGb = assignedMiB / 1024;
          }
          if (demandMiB !== null && demandMiB >= 0) {
            vm.demandMemoryMiB = demandMiB;
            vm.demandMemoryGb = Number((demandMiB / 1024).toFixed(2));
            vm.hasDemandSample = true;
          }
          vm.guestAvailableMiB = guestAvailMiB;
          vm.availableMemoryPercent = availPct;
          // Preserve null when pressure telemetry is absent.
          vm.pressurePct = pressurePct !== null && Number.isFinite(pressurePct) ? Math.round(pressurePct) : null;
          vm.smartPagingMiB = smartPagingMiB !== null && Number.isFinite(smartPagingMiB)
            ? Math.max(0, Math.round(smartPagingMiB))
            : null;

          let nextMemPct = null;
          if (availPct !== null && vm.memoryGb > 0) {
            const usedPct = Math.min(100, Math.max(0, 100 - availPct));
            nextMemPct = memoryPercent(usedPct);
            vm.usedMemoryGb = vm.memoryGb * usedPct / 100;
          } else if (guestAvailMiB !== null && vm.memoryGb > 0) {
            const usedGiB = Math.max(0, Math.min(vm.memoryGb, vm.memoryGb - guestAvailMiB / 1024));
            vm.usedMemoryGb = usedGiB;
            nextMemPct = memoryPercent((usedGiB / vm.memoryGb) * 100);
          } else if (demandMiB !== null && vm.memoryGb > 0) {
            const clampedGiB = Math.max(0, Math.min(vm.memoryGb, demandMiB / 1024));
            vm.usedMemoryGb = clampedGiB;
            nextMemPct = memoryPercent((clampedGiB / vm.memoryGb) * 100);
          }
          if (nextMemPct !== null) {
            vm.hasMemorySample = true;
            vm.telemetry.memPct = nextMemPct;
            vm.telemetry.memHistory = pushSeries(vm.telemetry.memHistory, nextMemPct);
          }
        }

        const diskRows = vmMetrics.disk?.collections?.Storage?.rows;
        if (Array.isArray(diskRows) && Array.isArray(vm.disks) && vm.disks.length > 0) {
          diskRows.forEach((row, idx) => {
            const rVals = row.values || {};
            const readEntry = Object.entries(rVals).find(([k]) => k.toLowerCase().includes('readbytes'))?.[1];
            const writeEntry = Object.entries(rVals).find(([k]) => k.toLowerCase().includes('writebytes'))?.[1];
            const fileSizeEntry = Object.entries(rVals).find(([k]) => k.toLowerCase().includes('filesizebytes'))?.[1];
            const keyParts = String(row.key || '').split('\\');
            const locCandidate = keyParts.length >= 4 ? Number(keyParts[keyParts.length - 2]) : NaN;
            const targetDisk =
              vm.disks.find((d) => Number.isFinite(locCandidate) && d.controllerLocation === locCandidate) || vm.disks[idx];
            if (targetDisk) {
              if (isValidSample(fileSizeEntry) && fileSizeEntry.value != null) {
                const nextBytes = Number(fileSizeEntry.value);
                if (Number.isFinite(nextBytes) && nextBytes >= 0) {
                  const formatted = formatBytesCompact(nextBytes);
                  const formattedBinary = formatBytesBinary(nextBytes);
                  targetDisk.fileSizeBytes = nextBytes;
                  targetDisk.currentSizeBytes = nextBytes;
                  targetDisk.fileSizeText = formatted;
                  targetDisk.sizeText = formatted;
                  targetDisk.sizeTextBinary = formattedBinary;
                  if (targetDisk.capacityBytes != null && targetDisk.capacityBytes > 0) {
                    targetDisk.ratio = Math.max(0, Math.min(1, nextBytes / targetDisk.capacityBytes));
                  }
                  const matchedStorageItem = (vm.storageItems || []).find((si) => si.id === targetDisk.key);
                  if (matchedStorageItem) {
                    matchedStorageItem.fileSizeBytes = nextBytes;
                    matchedStorageItem.currentSizeBytes = nextBytes;
                    matchedStorageItem.sizeText = formatted;
                    matchedStorageItem.sizeTextBinary = formattedBinary;
                  }
                }
              }
              const hasRead = isValidSample(readEntry) && Number(readEntry.value) >= 0;
              const hasWrite = isValidSample(writeEntry) && Number(writeEntry.value) >= 0;
              if (hasRead) {
                const readBps = Number(readEntry.value);
                targetDisk.hasIoSample = true;
                targetDisk.readBytesPerSec = readBps;
                targetDisk.readRate = formatRateBytes(readBps);
                targetDisk.readPts = pushSeries(targetDisk.readPts, Math.min(100, Number((readBps / (512 * 1024)).toFixed(1))));
                if (targetDisk.physicalInfo) {
                  targetDisk.physicalInfo.hasIoSample = true;
                  targetDisk.physicalInfo.readBytesPerSec = readBps;
                  targetDisk.physicalInfo.readRate = targetDisk.readRate;
                }
              }
              if (hasWrite) {
                const writeBps = Number(writeEntry.value);
                targetDisk.hasIoSample = true;
                targetDisk.writeBytesPerSec = writeBps;
                targetDisk.writeRate = formatRateBytes(writeBps);
                targetDisk.writePts = pushSeries(targetDisk.writePts, Math.min(100, Number((writeBps / (512 * 1024)).toFixed(1))));
                if (targetDisk.physicalInfo) {
                  targetDisk.physicalInfo.hasIoSample = true;
                  targetDisk.physicalInfo.writeBytesPerSec = writeBps;
                  targetDisk.physicalInfo.writeRate = targetDisk.writeRate;
                }
              }
            }
          });
        }

        const netRows = vmMetrics.network?.collections?.NetworkAdapters?.rows;
        if (Array.isArray(netRows) && Array.isArray(vm.adapters)) {
          netRows.forEach((row) => {
            const nVals = row.values || {};
            const sendEntry = Object.entries(nVals).find(([k]) => k.toLowerCase().includes('sendbytes'))?.[1];
            const recvEntry = Object.entries(nVals).find(([k]) => k.toLowerCase().includes('receivebytes'))?.[1];
            const macVal = String(Object.entries(nVals).find(([k]) => k.toLowerCase().includes('macaddress'))?.[1]?.value || '');
            const reportedId = Object.entries(nVals).find(([k]) => k.toLowerCase().endsWith('deviceid'))?.[1]?.value;
            const deviceId = networkId(reportedId || row.key);
            const matchingMac = vm.adapters.filter(a => macVal && a.mac.replace(/[^a-f0-9]/gi, '').toLowerCase() === macVal.replace(/[^a-f0-9]/gi, '').toLowerCase());
            const adapter = vm.adapters.find(a => a.deviceId === deviceId) || (!reportedId && matchingMac.length === 1 ? matchingMac[0] : null);
            if (adapter) {
              const sendVal = isValidSample(sendEntry) && Number(sendEntry.value) >= 0 ? Number(sendEntry.value) : null;
              const recvVal = isValidSample(recvEntry) && Number(recvEntry.value) >= 0 ? Number(recvEntry.value) : null;
              adapter.sendBytesPerSecond = sendVal;
              adapter.receiveBytesPerSecond = recvVal;
              adapter.hasNetworkSpeedSample = sendVal !== null || recvVal !== null;
              adapter.sendRate = adapter.txRate = sendVal == null ? '--' : formatRateBytes(sendVal);
              adapter.recvRate = adapter.rxRate = recvVal == null ? '--' : formatRateBytes(recvVal);
              adapter.sendPts = appendNetworkPoint(adapter.sendPts, sendVal == null ? null : sendVal / 1048576);
              adapter.recvPts = appendNetworkPoint(adapter.recvPts, recvVal == null ? null : recvVal / 1048576);
              adapter.sendBytesPts = appendNetworkPoint(adapter.sendBytesPts, sendVal);
              adapter.recvBytesPts = appendNetworkPoint(adapter.recvBytesPts, recvVal);
              if (typeof row.observedIPv4 === 'string' && row.observedIPv4) {
                adapter.ipv4 = [...new Set([row.observedIPv4, ...ipList(adapter.ipv4)])];
                if (!adapter.ips.includes(row.observedIPv4)) adapter.ips = [row.observedIPv4, ...adapter.ips];
                vm.ipWhenRunning = row.observedIPv4;
              }
            }
          });
        }

        const netIp = vmMetrics.network?.observedIPv4;
        if (typeof netIp === 'string' && netIp) {
          vm.ipWhenRunning = netIp;
        }
        const isValidBoolSample = (entry) =>
          entry &&
          typeof entry.value === 'boolean' &&
          (entry.state === 'Available' || entry.state === 'Valid' || entry.state === 1 || entry.state == null);
        const applyGpuCardMemory = (card, dedB, sharedB, localB, committedB) => {
          const isNpu = card.deviceKind === 'npu';
          card.dedicatedMemoryUsedBytes = isNpu ? null : dedB;
          card.sharedMemoryUsedBytes = sharedB;
          card.localMemoryUsedBytes = isNpu ? null : localB;
          card.committedMemoryBytes = committedB;
          const effectiveUsed = isNpu || card.isUma
            ? (sharedB ?? committedB)
            : (dedB ?? localB);
          card.memoryUsedBytes = effectiveUsed;
          card.vramUsedGb = effectiveUsed != null ? effectiveUsed / BYTES_PER_GIB : null;
          card.memoryUsedText = effectiveUsed != null ? formatBytesCompact(effectiveUsed) : '';
        };
        const gpuVals = vmMetrics.gpu?.values || {};
        const findVal = (vals, needle) =>
          Object.entries(vals).find(([k]) => k.toLowerCase() === `gpuperformance.${needle}`)?.[1] ||
          Object.entries(vals).find(([k]) => k.toLowerCase().endsWith(`.${needle}`))?.[1] ||
          Object.entries(vals).find(([k]) => k.toLowerCase().endsWith(needle))?.[1] ||
          Object.entries(vals).find(([k]) => k.toLowerCase().includes(needle))?.[1];
        const g3dEntry = findVal(gpuVals, 'gpu3d');
        const gCopyEntry = findVal(gpuVals, 'gpucopy');
        const gEncEntry = findVal(gpuVals, 'gpuencode');
        const gDecEntry = findVal(gpuVals, 'gpudecode');
        const gCompEntry = findVal(gpuVals, 'gpucompute');
        const gBoundEntry = findVal(gpuVals, 'hasgpuengineinstance');
        const gDedEntry = findVal(gpuVals, 'dedicatedmemoryusedbytes');
        const gSharedEntry = findVal(gpuVals, 'sharedmemoryusedbytes');
        const gLocalEntry = findVal(gpuVals, 'localmemoryusedbytes');
        const gCommittedEntry = findVal(gpuVals, 'committedmemorybytes');
        const gDedMemEntry = gDedEntry;
        const gSharedMemEntry = gSharedEntry;

        if (isValidBoolSample(gBoundEntry)) vm.telemetry.gpuHasEngineInstance = gBoundEntry.value;
        if (isValidSample(gDedEntry)) vm.telemetry.gpuDedicatedMemoryUsedBytes = Math.max(0, Number(gDedEntry.value));
        if (isValidSample(gSharedEntry)) vm.telemetry.gpuSharedMemoryUsedBytes = Math.max(0, Number(gSharedEntry.value));
        if (isValidSample(gLocalEntry)) vm.telemetry.gpuLocalMemoryUsedBytes = Math.max(0, Number(gLocalEntry.value));
        if (isValidSample(gCommittedEntry)) vm.telemetry.gpuCommittedMemoryBytes = Math.max(0, Number(gCommittedEntry.value));
        if (isValidSample(g3dEntry) || isValidSample(gCopyEntry) || isValidSample(gEncEntry) || isValidSample(gDecEntry) || isValidSample(gCompEntry)) {
          const readPct = (entry) => (isValidSample(entry) ? Number(Math.max(0, Math.min(100, entry.value)).toFixed(1)) : null);
          const g3d = readPct(g3dEntry);
          const gCopy = readPct(gCopyEntry);
          const gEnc = readPct(gEncEntry);
          const gDec = readPct(gDecEntry);
          const gComp = readPct(gCompEntry);
          if (g3d !== null) {
            vm.telemetry.gpu3dPct = g3d;
            vm.telemetry.gpu3dHistory = pushSeries(vm.telemetry.gpu3dHistory, g3d);
            vm.telemetry.gpuHistory = vm.telemetry.gpu3dHistory;
          }
          if (gCopy !== null) {
            vm.telemetry.gpuCopyPct = gCopy;
            vm.telemetry.gpuCopyHistory = pushSeries(vm.telemetry.gpuCopyHistory, gCopy);
          }
          if (gEnc !== null) {
            vm.telemetry.gpuEncPct = gEnc;
            vm.telemetry.gpuEncHistory = pushSeries(vm.telemetry.gpuEncHistory, gEnc);
          }
          if (gDec !== null) {
            vm.telemetry.gpuDecPct = gDec;
            vm.telemetry.gpuDecHistory = pushSeries(vm.telemetry.gpuDecHistory, gDec);
          }
          if (gComp !== null) {
            vm.telemetry.gpuComputePct = gComp;
            vm.telemetry.gpuComputeHistory = pushSeries(vm.telemetry.gpuComputeHistory, gComp);
          }
        }

        const gpuAssignRows = vmMetrics.gpu?.collections?.GpuAssignments?.rows;
        if (Array.isArray(gpuAssignRows) && Array.isArray(vm.gpus) && vm.gpus.length > 0) {
          gpuAssignRows.forEach((row) => {
            const rv = row.values || {};
            const rowKey = String(row.key || '').trim();
            const normKey = normalizeGpuDeviceId(rowKey);
            const card = vm.gpus.find((g) =>
              (g.key && rowKey && g.key.toLowerCase() === rowKey.toLowerCase()) ||
              (g.id && rowKey && g.id.toLowerCase() === rowKey.toLowerCase()) ||
              (normKey && normalizeGpuDeviceId(g.instanceId) === normKey)
            );
            if (!card) return;
            const isNpu = card.deviceKind === 'npu';
            const r3d = findVal(rv, 'adaptergpu3d');
            const rCopy = findVal(rv, 'adaptergpucopy');
            const rEnc = findVal(rv, 'adaptergpuencode');
            const rDec = findVal(rv, 'adaptergpudecode');
            const rComp = findVal(rv, 'adaptergpucompute');
            const rBound = findVal(rv, 'adapterhasengineinstance');
            const rDed = findVal(rv, 'adapterdedicatedmemoryusedbytes');
            const rShared = findVal(rv, 'adaptersharedmemoryusedbytes');
            const rLocal = findVal(rv, 'adapterlocalmemoryusedbytes');
            const rComm = findVal(rv, 'adaptercommittedmemorybytes');
            if (isValidBoolSample(rBound)) card.engineBound = rBound.value;
            const clamp1 = (entry) => (isValidSample(entry) ? Number(Math.max(0, Math.min(100, entry.value)).toFixed(1)) : null);
            const pComp = clamp1(rComp);
            const p3d = isNpu ? pComp : clamp1(r3d);
            const pCopy = isNpu ? null : clamp1(rCopy);
            const pEnc = isNpu ? null : clamp1(rEnc);
            const pDec = isNpu ? null : clamp1(rDec);
            if (p3d !== null) { card.pct3d = p3d; card.pts3d = pushSeries(card.pts3d, p3d); }
            if (pCopy !== null) { card.pctCopy = pCopy; card.ptsCopy = pushSeries(card.ptsCopy, pCopy); }
            if (pEnc !== null) { card.pctEnc = pEnc; card.ptsEnc = pushSeries(card.ptsEnc, pEnc); }
            if (pDec !== null) { card.pctDec = pDec; card.ptsDec = pushSeries(card.ptsDec, pDec); }
            if (pComp !== null) { card.pctCompute = pComp; card.ptsCompute = pushSeries(card.ptsCompute, pComp); }
            const vals = (isNpu ? [card.pctCompute] : [card.pct3d, card.pctCopy, card.pctEnc, card.pctDec]).filter((v) => v !== null);
            card.pct = vals.length > 0 ? Math.max(...vals) : null;
            const dedB = isValidSample(rDed) ? Math.max(0, Number(rDed.value)) : card.dedicatedMemoryUsedBytes;
            const sharedB = isValidSample(rShared) ? Math.max(0, Number(rShared.value)) : card.sharedMemoryUsedBytes;
            const localB = isValidSample(rLocal) ? Math.max(0, Number(rLocal.value)) : card.localMemoryUsedBytes;
            const commB = isValidSample(rComm) ? Math.max(0, Number(rComm.value)) : card.committedMemoryBytes;
            if (isValidSample(rDed) || isValidSample(rShared) || isValidSample(rLocal) || isValidSample(rComm)) {
              applyGpuCardMemory(card, dedB, sharedB, localB, commB);
            }
          });
        } else if (Array.isArray(vm.gpus) && vm.gpus.length === 1) {
          // Single-card fallback when Server telemetry only sends VM-level aggregate counters.
          const card = vm.gpus[0];
          const isNpu = card.deviceKind === 'npu';
          if (vm.telemetry.gpuHasEngineInstance !== null) card.engineBound = vm.telemetry.gpuHasEngineInstance;
          if (isNpu && vm.telemetry.gpuComputePct !== null) {
            card.pctCompute = vm.telemetry.gpuComputePct;
            card.pct3d = vm.telemetry.gpuComputePct;
            card.ptsCompute = vm.telemetry.gpuComputeHistory;
            card.pts3d = vm.telemetry.gpuComputeHistory;
            card.pct = vm.telemetry.gpuComputePct;
          } else if (!isNpu) {
            card.pct3d = vm.telemetry.gpu3dPct;
            card.pctCopy = vm.telemetry.gpuCopyPct;
            card.pctEnc = vm.telemetry.gpuEncPct;
            card.pctDec = vm.telemetry.gpuDecPct;
            card.pctCompute = vm.telemetry.gpuComputePct;
            card.pts3d = vm.telemetry.gpu3dHistory;
            card.ptsCopy = vm.telemetry.gpuCopyHistory;
            card.ptsEnc = vm.telemetry.gpuEncHistory;
            card.ptsDec = vm.telemetry.gpuDecHistory;
            card.ptsCompute = vm.telemetry.gpuComputeHistory;
            const vals = [card.pct3d, card.pctCopy, card.pctEnc, card.pctDec].filter((v) => v !== null);
            card.pct = vals.length > 0 ? Math.max(...vals) : null;
          }
          if (
            vm.telemetry.gpuDedicatedMemoryUsedBytes !== null ||
            vm.telemetry.gpuSharedMemoryUsedBytes !== null ||
            vm.telemetry.gpuLocalMemoryUsedBytes !== null ||
            vm.telemetry.gpuCommittedMemoryBytes !== null
          ) {
            applyGpuCardMemory(
              card,
              vm.telemetry.gpuDedicatedMemoryUsedBytes,
              vm.telemetry.gpuSharedMemoryUsedBytes,
              vm.telemetry.gpuLocalMemoryUsedBytes,
              vm.telemetry.gpuCommittedMemoryBytes
            );
          }
        }
        if (isValidSample(gDedMemEntry)) {
          vm.telemetry.gpuDedicatedUsedGb = Number((Math.max(0, Number(gDedMemEntry.value)) / 1073741824).toFixed(2));
        }
        if (isValidSample(gSharedMemEntry)) {
          vm.telemetry.gpuSharedUsedGb = Number((Math.max(0, Number(gSharedMemEntry.value)) / 1073741824).toFixed(2));
        }
        const gpuAdapterRows =
          vmMetrics.gpu?.collections?.GpuAssignments?.rows ||
          vmMetrics.gpu?.collections?.gpuAssignments?.rows ||
          null;
        if (Array.isArray(gpuAdapterRows)) {
          const byDevice = {};
          const normKey = (raw) => {
            let s = String(raw || '').trim().toUpperCase();
            if (s.startsWith('\\\\?\\')) s = s.slice(4);
            const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
            if (brace >= 0) s = s.slice(0, brace);
            return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
          };
          for (const row of gpuAdapterRows) {
            const rv = row?.values || {};
            const hostDevEntry = rv['Gpu.HostDeviceInstanceId'] || Object.entries(rv).find(([k]) => k.toLowerCase().endsWith('hostdeviceinstanceid'))?.[1];
            const devKey = normKey(hostDevEntry?.value);
            if (!devKey) continue;
            const r3d = rv['GpuPerformance.AdapterGpu3d'];
            const rCopy = rv['GpuPerformance.AdapterGpuCopy'];
            const rEnc = rv['GpuPerformance.AdapterGpuEncode'];
            const rDec = rv['GpuPerformance.AdapterGpuDecode'];
            const rComp = rv['GpuPerformance.AdapterGpuCompute'];
            const rDed = rv['GpuPerformance.AdapterDedicatedMemoryUsedBytes'];
            const rShared = rv['GpuPerformance.AdapterSharedMemoryUsedBytes'];
            const prev = byDevice[devKey] || { d3: 0, copy: 0, enc: 0, dec: 0, compute: 0, dedicatedGb: null, sharedGb: null };
            if (isValidSample(r3d)) prev.d3 = Math.min(100, prev.d3 + Math.round(Math.max(0, Number(r3d.value))));
            if (isValidSample(rCopy)) prev.copy = Math.min(100, prev.copy + Math.round(Math.max(0, Number(rCopy.value))));
            if (isValidSample(rEnc)) prev.enc = Math.min(100, prev.enc + Math.round(Math.max(0, Number(rEnc.value))));
            if (isValidSample(rDec)) prev.dec = Math.min(100, prev.dec + Math.round(Math.max(0, Number(rDec.value))));
            if (isValidSample(rComp)) prev.compute = Math.min(100, prev.compute + Math.round(Math.max(0, Number(rComp.value))));
            if (isValidSample(rDed)) prev.dedicatedGb = Number(((prev.dedicatedGb || 0) + Math.max(0, Number(rDed.value)) / 1073741824).toFixed(2));
            if (isValidSample(rShared)) prev.sharedGb = Number(((prev.sharedGb || 0) + Math.max(0, Number(rShared.value)) / 1073741824).toFixed(2));
            byDevice[devKey] = prev;
          }
          vm.telemetry.gpuByDevice = byDevice;
        }
      }
      if (changed) hooks.onVmTelemetryTick?.(adapterState.liveVms);
    }
  }

  async function syncTelemetrySubscription({ host = false, vmIds = [] } = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) {
      runtime.desiredTelemetryArgs = null;
      runtime.telemetryPausedByVisibility = false;
      closeTelemetrySocket();
      return;
    }

    const wantHost = Boolean(host) && context.connection.hasToolset('host');
    const cleanVmIds = context.connection.hasToolset('vm')
      ? Array.from(new Set(vmIds.map((x) => String(x || '').trim()).filter((x) => /^[0-9a-f-]{36}$/i.test(x)))).slice(0, 256)
      : [];

    if (!wantHost && cleanVmIds.length === 0) {
      runtime.desiredTelemetryArgs = null;
      runtime.telemetryPausedByVisibility = false;
      closeTelemetrySocket();
      return;
    }

    runtime.desiredTelemetryArgs = { host: wantHost, vmIds: cleanVmIds };
    if (typeof document !== 'undefined' && document.hidden) {
      runtime.telemetryPausedByVisibility = true;
      closeTelemetrySocket();
      return;
    }
    runtime.telemetryPausedByVisibility = false;

    const metrics = wantHost
      ? ['cpu', 'memory', 'disk', 'network', 'gpu', 'hostThreads']
      : ['cpu', 'memory', 'disk', 'network', 'gpu'];
    const subMsg = { type: 'subscribe', host: wantHost, vmIds: cleanVmIds, metrics, intervalMs: 1000 };
    const nextKey = JSON.stringify(subMsg);

    if (adapterState.telemetrySocket && adapterState.telemetrySocket.readyState === 1) {
      if (adapterState.telemetryKey === nextKey) return;
      const socket = adapterState.telemetrySocket;
      try {
        socket.send(nextKey);
        adapterState.telemetryKey = nextKey;
      } catch {
        adapterState.telemetrySocket = null;
        adapterState.telemetryKey = '';
        try { socket.close(); } catch {}
        retryTelemetry(telemetryGeneration);
      }
      return;
    }

    if (opening || adapterState.telemetrySocket?.readyState === 0 || adapterState.telemetryRetryTimer) return;
    opening = true;
    const gen = ++telemetryGeneration;
    try {
      const sock = await client.openWebSocket('telemetry');
      if (gen !== telemetryGeneration || adapterState.mode !== 'live' || !client.isConnected) {
        try { sock.close(); } catch {}
        return;
      }
      adapterState.telemetrySocket = sock;
      adapterState.telemetryKey = '';
      const onOpen = () => {
        if (adapterState.telemetrySocket === sock && runtime.desiredTelemetryArgs) {
          void syncTelemetrySubscription(runtime.desiredTelemetryArgs);
        }
      };
      if (sock.readyState === 1) onOpen();
      else sock.addEventListener('open', onOpen);
      sock.addEventListener('message', (ev) => {
        if (adapterState.telemetrySocket !== sock || typeof ev.data !== 'string') return;
        try {
          applyTelemetryPacket(JSON.parse(ev.data));
          retryDelay = 1000;
        } catch {}
      });
      sock.addEventListener('close', () => {
        if (adapterState.telemetrySocket === sock) {
          adapterState.telemetrySocket = null;
          adapterState.telemetryKey = '';
          retryTelemetry(gen);
        }
      });
    } catch {
      retryTelemetry(gen);
    } finally {
      if (gen === telemetryGeneration) opening = false;
    }
  }

  function stopLivePolling() {
    inflightSlowHostPoll = null;
    if (livePollTimer) {
      clearInterval(livePollTimer);
      livePollTimer = null;
    }
  }

  function runPollTick({ forceSlow = false } = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) {
      stopLivePolling();
      return;
    }
    const ctx = hooks.getSyncContext?.() || {};
    void context.vmQuery.refreshVmList();
    const isHostNetView =
      !ctx.navTarget ||
      (ctx.navTarget === 'host' &&
        (!ctx.hostActiveTab || (ctx.hostActiveTab === 'overview' && (!ctx.hostOverviewResource || ctx.hostOverviewResource === 'net'))));
    if (isHostNetView) {
      context.hostOps.pollNetworkInventory();
    }
    const now = Date.now();
    if (forceSlow || runtime.lastSlowPollAt === 0 || now - runtime.lastSlowPollAt >= SLOW_POLL_MS) {
      runtime.lastSlowPollAt = now;
      if (context.connection.hasToolset('host') && !inflightSlowHostPoll) {
        const currentTask = context.hostOps.refreshHostSnapshot()
          .catch(() => null)
          .finally(() => {
            if (inflightSlowHostPoll === currentTask) inflightSlowHostPoll = null;
          });
        inflightSlowHostPoll = currentTask;
      }
      if (ctx.navTarget === 'vm' && ctx.selectedVmId && !ctx.skipDetailPoll) {
        void context.vmQuery.loadVmDetails(ctx.selectedVmId, true).catch(() => {});
      }
    }
  }

  function startLivePolling() {
    stopLivePolling();
    if (adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) return;
    livePollTimer = setInterval(() => {
      runPollTick({ forceSlow: false });
    }, FAST_POLL_MS);
  }

  function ensureVisibilitySyncBound() {
    if (visibilityHandler || typeof document === 'undefined' || typeof document.addEventListener !== 'function') return;
    visibilityHandler = () => {
      if (adapterState.mode !== 'live' || !client.isConnected) return;
      if (document.hidden) {
        stopLivePolling();
        if (adapterState.telemetrySocket || adapterState.telemetryRetryTimer || runtime.desiredTelemetryArgs) {
          runtime.telemetryPausedByVisibility = true;
          closeTelemetrySocket();
        }
        return;
      }
      if (runtime.telemetryPausedByVisibility && runtime.desiredTelemetryArgs) {
        runtime.telemetryPausedByVisibility = false;
        syncTelemetrySubscription(runtime.desiredTelemetryArgs).catch(() => {});
      }
      startLivePolling();
      const now = Date.now();
      if (lastVisibilityResumeAt === 0 || now - lastVisibilityResumeAt >= VISIBILITY_RESUME_COOLDOWN_MS) {
        lastVisibilityResumeAt = now;
        runPollTick({ forceSlow: true });
      }
    };
    document.addEventListener('visibilitychange', visibilityHandler);
  }

  function syncActiveContext({ forceSlow = false } = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) return;
    if (forceSlow) {
      runtime.lastSlowPollAt = 0;
    }
    runPollTick({ forceSlow });
  }

  return {
    closeTelemetrySocket, ensureVisibilitySyncBound, startLivePolling, stopLivePolling,
    syncTelemetrySubscription, syncActiveContext
  };
}
