/**
 * Mode switcher + Live Server state/operations adapter for ExHyperV.WoW.
 * Default mode is 'demo' (offline static demo data, zero network probes).
 * Switching to 'live' connects to ExHyperV.Server and maps Core APIs & telemetry into the UI.
 */

import { OS_TYPES } from './ui-design-data.js';
import { createServerClient, pickField } from './server-client.js';

const STORAGE_PROFILES_KEY = 'exhyperv.wow.remoteProfiles';
const STORAGE_PREFS_KEY = 'exhyperv.wow.remotePrefs';

const RUNNING_STATES = new Set(['Running', 'Starting', 'WaitingToStart', 'Resuming', 'Saving', 'Stopping', 'ShuttingDown', 'Suspending', 'ForceShuttingDown', 'ForceRestarting']);

function mapVmStateText(state) {
  const map = {
    Running: '运行中',
    PoweredOff: '已关机',
    Saved: '已保存',
    FastSaved: '已保存',
    Hibernated: '已休眠',
    Suspended: '已暂停',
    Paused: '已暂停',
    Starting: '正在启动',
    WaitingToStart: '等待启动',
    ShuttingDown: '正在关机',
    Stopping: '正在停止',
    Saving: '正在保存',
    FastSaving: '正在保存',
    Suspending: '正在暂停',
    Resuming: '正在恢复',
    MergingDisks: '正在合并磁盘',
    ForceShuttingDown: '正在强制关机',
    ForceRestarting: '正在重启',
    Processing: '正在处理',
    Unknown: '未知状态',
    Other: '其他状态'
  };
  return map[state] || state || '已关机';
}

export function resolveOsDisplay(osType) {
  const raw = String(osType || '').trim();
  if (!raw) return { osText: 'Windows', osIcon: 'Windows.svg', osImage: '/ui-design/os/Windows.svg' };
  const exact = OS_TYPES.find((item) => item.toLowerCase() === raw.toLowerCase());
  const matched = exact || OS_TYPES.find((item) => raw.toLowerCase().includes(item.toLowerCase()));
  const iconName = matched ? `${matched}.svg` : 'Windows.svg';
  return {
    osText: matched || raw,
    osIcon: iconName,
    osImage: `/ui-design/os/${iconName}`
  };
}

export function formatTimespanText(raw) {
  if (!raw) return '00:00:00';
  if (typeof raw === 'string') {
    const match = raw.trim().match(/^(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})/);
    if (match) {
      const days = Number(match[1] || 0);
      const hours = days * 24 + Number(match[2] || 0);
      return `${String(hours).padStart(2, '0')}:${match[3]}:${match[4]}`;
    }
    return raw.split('.')[0] || '00:00:00';
  }
  return '00:00:00';
}

export function formatBytesCompact(bytes) {
  const val = Number(bytes || 0);
  if (!Number.isFinite(val) || val <= 0) return '0 B';
  if (val >= 1024 ** 4) return `${(val / 1024 ** 4).toFixed(1)} TB`;
  if (val >= 1024 ** 3) return `${(val / 1024 ** 3).toFixed(val >= 10 * 1024 ** 3 ? 0 : 1)} GB`;
  if (val >= 1024 ** 2) return `${(val / 1024 ** 2).toFixed(val >= 10 * 1024 ** 2 ? 0 : 1).replace(/\.0$/, '')} MB`;
  if (val >= 1024) return `${Math.round(val / 1024)} KB`;
  return `${Math.max(1, Math.round(val))} B`;
}

export function formatRateBytes(bytesPerSec) {
  const val = Number(bytesPerSec || 0);
  if (!Number.isFinite(val) || val <= 0) return '0 B/s';
  if (val >= 1024 ** 3) return `${(val / 1024 ** 3).toFixed(2)} GB/s`;
  if (val >= 1024 ** 2) return `${(val / 1024 ** 2).toFixed(1)} MB/s`;
  if (val >= 1024) return `${Math.round(val / 1024)} KB/s`;
  return `${Math.max(1, Math.round(val))} B/s`;
}

export function formatBitRate(bytesPerSec) {
  const bits = Number(bytesPerSec || 0) * 8;
  if (!Number.isFinite(bits) || bits <= 0) return '0 Kbps';
  if (bits >= 1e9) return `${(bits / 1e9).toFixed(2)} Gbps`;
  if (bits >= 1e6) return `${(bits / 1e6).toFixed(1)} Mbps`;
  if (bits >= 1e3) return `${Math.round(bits / 1e3)} Kbps`;
  return `${Math.max(1, Math.round(bits))} bps`;
}

const networkId = (value) => String(value ?? '').trim().replace(/^\{|\}$/g, '').toLowerCase();
const ipList = (value) => Array.isArray(value) ? value.filter(Boolean) : value ? [String(value)] : [];
const appendNetworkPoint = (series, point) => [...(series || []).slice(-59), point];

function previousNetworkSample(previous) {
  return {
    sample: previous?.sample ?? null,
    sendPts: previous?.sendPts ?? [], recvPts: previous?.recvPts ?? [],
    sendRate: previous?.sendRate ?? '--', recvRate: previous?.recvRate ?? '--'
  };
}

export function mapHostInterface(raw, previous) {
  const field = (key) => pickField(raw, key);
  const id = networkId(field('ConnectionId'));
  const ipv4Addresses = ipList(field('Ipv4Addresses'));
  const ipv6Addresses = ipList(field('Ipv6Addresses'));
  const linkSpeedBps = field('LinkSpeed') ?? null;
  return {
    id, connectionId: id, deviceId: field('DeviceId'), name: field('Name') || id, description: field('Description') || '',
    media: String(field('MediaKind') || 'Other').toLowerCase(), mediaNote: field('MediaKind'),
    linkUp: field('LinkUp') === true, canBridge: field('CanBridge') === true, linkSpeedBps,
    speed: linkSpeedBps > 0 ? formatBitRate(linkSpeedBps / 8) : '--',
    interfaceIndex: field('InterfaceIndex'), metric: field('InterfaceMetric') ?? null,
    interfaceMetric: field('InterfaceMetric') ?? null, hasDefaultRoute: field('HasDefaultRoute') ?? null,
    effectiveRouteMetric: field('EffectiveRouteMetric') ?? null, defaultRouteNextHop: field('DefaultRouteNextHop'),
    isPrimaryExit: field('IsPrimaryExit') === true, isManagementPort: field('IsManagementPort') === true,
    hasApipa: field('HasApipa') === true, ipv4Addresses, ipv6Addresses,
    ipv4: ipv4Addresses.find(ip => !ip.startsWith('169.254.')) || '', ipv6: ipv6Addresses[0] || '',
    mac: field('MacAddress') || '--', connectionProfileName: field('ConnectionProfileName'),
    hasInternetAccess: field('InternetAccessKnown') ? field('HasInternetAccess') : null,
    _raw: raw,
    ...previousNetworkSample(previous?.linkUp === (field('LinkUp') === true) ? previous : null)
  };
}

export function applyNetworkReading(target, reading, packetTime) {
  const sample = pickField(reading, 'sample') || { state: 'Unavailable', observedAtUtc: packetTime };
  const state = pickField(sample, 'state');
  const observedAtUtc = pickField(sample, 'observedAtUtc');
  if (observedAtUtc && target.sample?.observedAtUtc === observedAtUtc && target.sample?.state === state) return;
  target.sample = { state, observedAtUtc };
  const throughput = pickField(reading, 'throughput');
  const valid = state === 'Valid' || state === 1;
  for (const [direction, property] of [['send', 'bytesSentPerSec'], ['recv', 'bytesReceivedPerSec']]) {
    const rate = pickField(throughput, property);
    const measured = valid && Number.isFinite(rate) && rate >= 0;
    target[direction + 'Rate'] = measured ? formatBitRate(rate) : '--';
    target[direction + 'Pts'] = appendNetworkPoint(target[direction + 'Pts'], measured ? rate * 8 / 1e6 : null);
  }
}

function pushSeries(arr, val, maxLen = 20) {
  const list = Array.isArray(arr) ? arr.slice(-(maxLen - 1)) : [];
  const n = Number(val);
  list.push(Number.isFinite(n) ? Math.max(0, Math.min(100, n)) : 0);
  while (list.length < 7) list.unshift(list[0] ?? 0);
  return list;
}

function readLocalJson(key, fallback) {
  try {
    if (typeof localStorage === 'undefined') return fallback;
    const raw = localStorage.getItem(key);
    return raw ? JSON.parse(raw) : fallback;
  } catch {
    return fallback;
  }
}

function writeLocalJson(key, value) {
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(key, JSON.stringify(value));
    }
  } catch {}
}

export async function requestConsoleConnection(client, vmId, mode, watchOnly = false, ceiling = null) {
  const info = client.serverInfo;
  const backendId = mode === 'enhanced' ? 'RdpEnhanced' : mode === 'external' ? info.extensionBackends?.[0] || 'External' : 'RdpBasic';
  const scoped = Boolean(vmId && info.consoleProtocolVersions?.includes(2) && info.authenticationMode !== 'loopback');
  if (!scoped && (watchOnly || ceiling || info.readOnly || mode === 'external')) {
    throw new Error(mode === 'external' ? '宿主扩展不可达（EXT-001），请在宿主桌面端查看扩展状态' : '此连接无法授权仅观看会话');
  }
  let scope = {}, extension = null;
  if (scoped) {
    const directory = await client.consoleBackends(vmId);
    const entry = directory.backends.find((item) => item.backendId === backendId);
    if (!entry?.rights?.includes('Watch')) {
      const id = entry?.extension?.diagnosticId;
      const reason = entry?.extension?.reason || '扩展不可用';
      throw new Error(mode === 'external' ? reason + '，请在宿主桌面端查看' + (/^[a-z0-9-]{1,32}$/i.test(id || '') ? '（' + id + '）' : '') : '观看权限未获准');
    }
    extension = entry.extension;
    const allowed = Array.isArray(ceiling) ? entry.rights.filter(right => ceiling.includes(right)) : entry.rights;
    if (!allowed.includes('Watch')) throw new Error('观看权限未获准');
    scope = { vmId, backendId, channel: 'console', requestedRights: watchOnly ? ['Watch'] : allowed };
  }
  const { ticket, serverUrl } = await client.issueWsTicket(scope);
  return { mode: 'live', serverUrl, ticket, backendId, protocol: scoped ? 2 : 1, rights: scope.requestedRights, extension, supportedEncodings: info.supportedConsoleEncodings };
}

export function createServerAdapter(hooks = {}) {
  const client = createServerClient({
    onUnauthorized: (err) => handleUnauthorizedSession(err)
  });

  const savedPrefs = readLocalJson(STORAGE_PREFS_KEY, {});
  const savedProfiles = readLocalJson(STORAGE_PROFILES_KEY, []);

  const adapterState = {
    mode: 'demo', // 'demo' | 'live'
    status: 'demo', // 'demo' | 'connecting' | 'connected' | 'error'
    serverUrl: typeof savedPrefs.lastUrl === 'string' && savedPrefs.lastUrl ? savedPrefs.lastUrl : 'http://127.0.0.1:5191',
    rememberSession: Boolean(savedPrefs.rememberSession),
    profiles: Array.isArray(savedProfiles) ? savedProfiles : [],
    serverInfo: null,
    lastError: '',
    lastProbeResult: null,
    lastConnectedAt: '',
    vmQueryHandle: null,
    vmGpuHandle: null,
    telemetrySocket: null,
    telemetryKey: '',
    telemetryRetryTimer: null,
    liveHostSnapshot: null,
    liveVms: [],
    vmDetailsByVm: {},
    secureBootTemplates: null
  };
  const inflightVmDetails = new Map();
  const scopeHandles = new Map();
  const activeHandlePins = new Map();
  const deferredReleaseHandles = new Set();
  let vmQueryFieldHandlesPromise = null;
  let livePollTimer = null;
  let inflightVmPoll = null;

  function collectTreeHandles(node, out = new Set()) {
    if (!node || typeof node !== 'object') return out;
    if (Array.isArray(node)) {
      for (const item of node) collectTreeHandles(item, out);
      return out;
    }
    const h = pickField(node, '$handle');
    if (typeof h === 'string' && h) out.add(h);
    for (const [k, v] of Object.entries(node)) {
      if (k !== '$handle' && v && typeof v === 'object') collectTreeHandles(v, out);
    }
    return out;
  }

  function pinHandlesFrom(value) {
    const handles = Array.from(collectTreeHandles(value));
    for (const h of handles) {
      activeHandlePins.set(h, (activeHandlePins.get(h) || 0) + 1);
      deferredReleaseHandles.delete(h);
    }
    return () => {
      for (const h of handles) {
        const nextCount = (activeHandlePins.get(h) || 0) - 1;
        if (nextCount > 0) {
          activeHandlePins.set(h, nextCount);
        } else {
          activeHandlePins.delete(h);
          if (deferredReleaseHandles.delete(h) && client.isConnected) {
            void client.releaseObject(h);
          }
        }
      }
    };
  }

  async function withPinnedHandles(values, fn) {
    const unpin = pinHandlesFrom(values);
    try {
      return await fn();
    } finally {
      unpin?.();
    }
  }

  function releaseUnusedHandles(candidates) {
    if (!candidates || candidates.size === 0 || !client.isConnected) return;
    const pinned = new Set();
    if (adapterState.vmQueryHandle) pinned.add(adapterState.vmQueryHandle);
    if (adapterState.vmGpuHandle) pinned.add(adapterState.vmGpuHandle);
    for (const set of scopeHandles.values()) {
      for (const h of set) pinned.add(h);
    }
    for (const h of candidates) {
      if (!pinned.has(h)) {
        if ((activeHandlePins.get(h) || 0) > 0) {
          deferredReleaseHandles.add(h);
        } else {
          void client.releaseObject(h);
        }
      }
    }
  }

  function replaceScopeHandles(scopeKey, payload) {
    const prev = scopeHandles.get(scopeKey);
    const next = collectTreeHandles(payload);
    if (next.size > 0) scopeHandles.set(scopeKey, next);
    else scopeHandles.delete(scopeKey);
    if (prev && prev.size > 0) {
      const obsolete = new Set();
      for (const h of prev) {
        if (!next.has(h)) obsolete.add(h);
      }
      releaseUnusedHandles(obsolete);
    }
  }

  function clearAllScopeHandles() {
    scopeHandles.clear();
    deferredReleaseHandles.clear();
    activeHandlePins.clear();
    vmQueryFieldHandlesPromise = null;
  }

  function rawArg(item) {
    if (!item || typeof item !== 'object') return item;
    const raw = item._raw || item;
    const h = pickField(raw, '$handle');
    if (typeof h === 'string' && h) return { $handle: h };
    return raw;
  }

  function formatDashedMac(raw = '') {
    const clean = String(raw || '').replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (clean.length === 12) return clean.match(/.{1,2}/g).join('-');
    return String(raw || '');
  }

  function mapSwitchTypeLabel(modeVal = '') {
    const m = String(modeVal || '').toLowerCase();
    if (m === 'bridge' || m === 'external') return '外部桥接';
    if (m === 'nat' || m === 'internal') return 'NAT';
    if (m === 'isolated' || m === 'private') return '仅内网';
    return modeVal || '虚拟交换机';
  }

  function emitStateChange(extra = {}) {
    hooks.onStatusChange?.({
      mode: adapterState.mode,
      status: adapterState.status,
      serverUrl: adapterState.serverUrl,
      serverInfo: adapterState.serverInfo,
      lastError: adapterState.lastError,
      lastProbeResult: adapterState.lastProbeResult,
      lastConnectedAt: adapterState.lastConnectedAt,
      rememberSession: adapterState.rememberSession,
      profiles: adapterState.profiles,
      ...extra
    });
  }

  function rememberProfile(url) {
    const clean = String(url || '').trim().replace(/\/+$/, '');
    if (!clean) return;
    const list = [clean, ...adapterState.profiles.filter((u) => u !== clean)].slice(0, 8);
    adapterState.profiles = list;
    adapterState.serverUrl = clean;
    writeLocalJson(STORAGE_PROFILES_KEY, list);
    writeLocalJson(STORAGE_PREFS_KEY, {
      lastUrl: clean,
      rememberSession: adapterState.rememberSession
    });
  }

  function hasToolset(name) {
    const list = adapterState.serverInfo?.toolsets;
    return Array.isArray(list) ? list.includes(name) : true;
  }

  function isStaleHandleError(err) {
    if (!err) return false;
    const msg = String(err.message || '');
    const errKind = String(pickField(err.payload, 'errorKind', 'ErrorKind') || '');
    return (
      msg.includes('对象编号已失效') ||
      msg.includes('对象句柄') ||
      (err.status === 404 && /objects|handle|对象/i.test(msg)) ||
      (errKind === 'NotFound' && /handle|对象/i.test(msg)) ||
      /object\s*(?:id|handle).*(?:invalid|expired|not\s*found)/i.test(msg)
    );
  }

  function invalidateCachedHandles() {
    if (adapterState.vmQueryHandle) {
      client.forgetHandle?.(adapterState.vmQueryHandle);
      adapterState.vmQueryHandle = null;
    }
    if (adapterState.vmGpuHandle) {
      client.forgetHandle?.(adapterState.vmGpuHandle);
      adapterState.vmGpuHandle = null;
    }
    clearAllScopeHandles();
  }

  const VM_DETAIL_QUERY_KEYS = [
    'StorageGlobal.AllowFullScsiCommandSet',
    'PowerBattery.EnableHibernation',
    'PowerBattery.TurnOffOnGuestRestart',
    'Console.LockOnDisconnect',
    'Identity.ConfigurationFilePath',
    'Identity.GuestStateFilePath',
    'Identity.RuntimeStateFilePath'
  ];

  async function ensureVmQueryFields() {
    if (vmQueryFieldHandlesPromise) return vmQueryFieldHandlesPromise;
    vmQueryFieldHandlesPromise = (async () => {
      const entries = await Promise.all(
        VM_DETAIL_QUERY_KEYS.map(async (key) => {
          try {
            const raw = await client.call('M:ExHyperV.Services.VmQueryFields.Find(System.String)', { id: key }, { retainResult: true, raw: true });
            const h = pickField(raw, '$handle');
            return h ? [key, h] : null;
          } catch {
            return null;
          }
        })
      );
      const map = {};
      for (const item of entries) {
        if (item) map[item[0]] = item[1];
      }
      return map;
    })().catch(() => ({}));
    return vmQueryFieldHandlesPromise;
  }

  async function readVmQueryFieldValues(vmId) {
    const fieldMap = await ensureVmQueryFields();
    const fieldHandles = Object.values(fieldMap).map((h) => ({ $handle: h }));
    if (fieldHandles.length === 0) return {};
    let reqHandle = null;
    try {
      const reqRaw = await client.call(
        'M:ExHyperV.Services.VmQueryRequest.#ctor(System.Collections.Generic.IEnumerable{ExHyperV.Services.VmQueryField},System.Collections.Generic.IEnumerable{System.Guid})',
        { fields: fieldHandles, vmIds: [vmId] },
        { retainResult: true, raw: true }
      );
      reqHandle = pickField(reqRaw, '$handle');
      if (!reqHandle) return {};
      const res = await callWithVmQueryHandle(
        'M:ExHyperV.Services.VmQueryService.QueryAsync(ExHyperV.Services.VmQueryRequest,System.Threading.CancellationToken)',
        { request: { $handle: reqHandle } }
      );
      const rows = Array.isArray(pickField(res, 'VirtualMachines', 'virtualMachines'))
        ? pickField(res, 'VirtualMachines', 'virtualMachines')
        : [];
      const row = rows[0];
      const vals = pickField(row, 'Values', 'values') || {};
      const out = {};
      for (const [k, entry] of Object.entries(vals)) {
        const hasVal = pickField(entry, 'HasValue', 'hasValue');
        const state = pickField(entry, 'State', 'state');
        if (hasVal === true || state === 'Available' || state === 0) {
          out[k] = pickField(entry, 'UntypedValue', 'untypedValue', 'Value', 'value');
        }
      }
      return out;
    } catch {
      return {};
    } finally {
      if (reqHandle) void client.releaseObject(reqHandle);
    }
  }

  async function ensureVmQueryHandle() {
    if (adapterState.vmQueryHandle) return adapterState.vmQueryHandle;
    adapterState.vmQueryHandle = await client.retainService('M:ExHyperV.Services.VmQueryService.#ctor');
    return adapterState.vmQueryHandle;
  }

  async function callWithVmQueryHandle(apiId, args = {}, opts = {}) {
    let handle = await ensureVmQueryHandle();
    try {
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      handle = await ensureVmQueryHandle();
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    }
  }

  async function ensureVmGpuHandle() {
    if (adapterState.vmGpuHandle) return adapterState.vmGpuHandle;
    try {
      const vmQueryHandle = await ensureVmQueryHandle();
      adapterState.vmGpuHandle = await client.retainService(
        'M:ExHyperV.Services.VmGpuService.#ctor(ExHyperV.Services.VmQueryService)',
        { queryService: { $handle: vmQueryHandle } }
      );
      return adapterState.vmGpuHandle;
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      const vmQueryHandle = await ensureVmQueryHandle();
      adapterState.vmGpuHandle = await client.retainService(
        'M:ExHyperV.Services.VmGpuService.#ctor(ExHyperV.Services.VmQueryService)',
        { queryService: { $handle: vmQueryHandle } }
      );
      return adapterState.vmGpuHandle;
    }
  }

  async function callWithVmGpuHandle(apiId, args = {}, opts = {}) {
    let handle = await ensureVmGpuHandle();
    try {
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      handle = await ensureVmGpuHandle();
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    }
  }

  function closeTelemetrySocket() {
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

  function mapDiskTypeLabel(rawType, isDvd) {
    if (isDvd) return '光盘映像';
    const low = String(rawType || '').toLowerCase();
    if (low.includes('fixed') || low.includes('固定')) return '固定大小';
    if (low.includes('diff') || low.includes('差')) return '差异';
    if (low.includes('phys')) return '物理磁盘';
    return '动态扩展';
  }

  function mapStorageAttachmentPair(st, idx, rawDiskStats = [], prevDisk = null) {
    const driveType = String(pickField(st, 'DriveType', 'driveType') || 'HardDisk');
    const diskType = String(pickField(st, 'DiskType', 'diskType') || 'Virtual');
    const isDvd = driveType === 'DvdDrive';
    const isPhysical = diskType === 'Physical';
    const pathVal = String(pickField(st, 'PathOrDiskNumber', 'pathOrDiskNumber') || '');
    const diskNum = pickField(st, 'DiskNumber', 'diskNumber');
    const diskModel = String(pickField(st, 'DiskModel', 'diskModel') || '');
    const capBytesRaw = pickField(st, 'VirtualCapacityBytes', 'virtualCapacityBytes');
    const capGbRaw = pickField(st, 'VirtualCapacityGiB', 'virtualCapacityGiB') ?? pickField(st, 'DiskSizeGiB', 'diskSizeGiB');
    const fileBytesRaw = pickField(st, 'FileSizeBytes', 'fileSizeBytes');
    const stat = rawDiskStats.find((d) => {
      const dp = String(pickField(d, 'Path', 'path') || '');
      return dp && pathVal && dp.toLowerCase() === pathVal.toLowerCase();
    });
    const capBytes = capBytesRaw ?? pickField(stat, 'MaxSize', 'maxSize') ?? (capGbRaw ? capGbRaw * 1024 ** 3 : null);
    const fileBytes = fileBytesRaw ?? pickField(stat, 'CurrentSize', 'currentSize');
    const parentPath = String(pickField(st, 'ParentPath', 'parentPath') || '');
    const basePath = String(pickField(st, 'BasePath', 'basePath') || '');
    const isCheckpointAvhd = !isDvd && !isPhysical && /\.(avhdx|avhd)$/i.test(pathVal);
    const rawVhdType = String(pickField(st, 'VhdType', 'vhdType') || pickField(stat, 'DiskType', 'diskType') || (isDvd ? 'ISO' : 'Dynamic'));
    const vhdType = !isDvd && !isPhysical && (isCheckpointAvhd || Boolean(parentPath)) && !rawVhdType.toLowerCase().includes('fixed')
      ? 'Differencing'
      : rawVhdType;
    const rawDiffDepth = pickField(st, 'DiffDepth', 'diffDepth', 'ChainDepth', 'chainDepth');
    const diffDepth = !isDvd && !isPhysical
      ? rawDiffDepth != null && Number.isFinite(Number(rawDiffDepth))
        ? Math.max(0, Number(rawDiffDepth))
        : vhdType === 'Differencing' || Boolean(parentPath) || isCheckpointAvhd
          ? 1
          : 0
      : 0;
    const vhdFormat = String(
      pickField(st, 'VhdFormat', 'vhdFormat') || (pathVal.toLowerCase().endsWith('.vhd') ? 'VHD' : 'VHDX')
    )
      .replace(/^\./, '')
      .toUpperCase();
    const vhdLabel = mapDiskTypeLabel(vhdType, isDvd);
    const hasIsoMedia = isDvd ? Boolean(pickField(st, 'HasIsoMedia', 'hasIsoMedia') || pathVal) : false;
    const ctrlType = String(pickField(st, 'ControllerType', 'controllerType') || 'SCSI');
    const ctrlNum = Number(pickField(st, 'ControllerNumber', 'controllerNumber') ?? 0);
    const ctrlLoc = Number(pickField(st, 'ControllerLocation', 'controllerLocation') ?? idx);
    const fileName = isPhysical
      ? (diskModel || `PhysicalDrive${diskNum ?? idx}`)
      : pathVal
        ? pathVal.split(/[\\/]/).pop()
        : isDvd
          ? '空光驱'
          : `磁盘 ${idx + 1}`;
    const capText = capGbRaw != null && Number(capGbRaw) > 0
      ? formatBytesCompact(Number(capGbRaw) * 1024 ** 3)
      : capBytes
        ? formatBytesCompact(capBytes)
        : '--';
    const fileSizeText = fileBytes != null ? formatBytesCompact(fileBytes) : isPhysical ? capText : '--';
    const readRate = prevDisk?.readRate || (stat ? formatRateBytes(pickField(stat, 'ReadBytesPerSecond')) : '0 B/s');
    const writeRate = prevDisk?.writeRate || (stat ? formatRateBytes(pickField(stat, 'WriteBytesPerSecond')) : '0 B/s');
    const key = String(pickField(st, 'SelectionToken', 'selectionToken') || prevDisk?.key || `disk-${ctrlType}-${ctrlNum}-${ctrlLoc}`);
    const serialNumber = String(pickField(st, 'SerialNumber', 'serialNumber') || '');
    const isStale = Boolean(pickField(st, 'IsPassthroughStale', 'isPassthroughStale'));

    const diskView = {
      key,
      title: fileName || '虚拟磁盘',
      subtitle: vhdLabel,
      controllerLoc: `${ctrlType} ${ctrlNum}:${ctrlLoc}`,
      controllerType: ctrlType,
      controllerNumber: ctrlNum,
      controllerLocation: ctrlLoc,
      driveType,
      diskType,
      vhdType,
      vhdFormat: vhdLabel,
      glyph: isDvd ? '\uE958' : isPhysical ? '\uEDA2' : '\uEC59',
      fileSizeText,
      capacityText: capText,
      ratio: capBytes && fileBytes ? Math.max(0, Math.min(1, fileBytes / capBytes)) : 0,
      readRate,
      writeRate,
      readPts: prevDisk?.readPts || [0, 0, 0, 0, 0, 0, 0],
      writePts: prevDisk?.writePts || [0, 0, 0, 0, 0, 0, 0],
      readIops: stat ? Number(pickField(stat, 'ReadOperationsPerSecond') || 0) : 0,
      writeIops: stat ? Number(pickField(stat, 'WriteOperationsPerSecond') || 0) : 0,
      queueLength: stat ? Number(pickField(stat, 'QueueLength') || 0) : 0,
      parentPath,
      basePath,
      diffDepth,
      hasIsoMedia,
      isPassthroughStale: isStale,
      physicalInfo: isPhysical
        ? {
            model: diskModel || fileName,
            diskNumber: diskNum ?? 0,
            serialNumber: serialNumber || '--',
            capacityText: capText,
            readRate,
            writeRate,
            readIops: stat ? Number(pickField(stat, 'ReadOperationsPerSecond') || 0) : 0,
            writeIops: stat ? Number(pickField(stat, 'WriteOperationsPerSecond') || 0) : 0
          }
        : undefined,
      path: pathVal,
      _raw: st
    };

    const storageItem = {
      id: key,
      driveType,
      diskType,
      vhdType,
      vhdFormat: `${vhdFormat} ${vhdLabel}`.trim(),
      displayName: fileName,
      sizeText: fileSizeText,
      capacityText: capText,
      parentPath,
      basePath,
      diffDepth,
      controllerType: ctrlType,
      controllerNumber: ctrlNum,
      controllerLocation: ctrlLoc,
      path: isPhysical && diskNum != null && !pathVal ? `PhysicalDrive${diskNum}` : pathVal,
      hasIsoMedia,
      isPassthroughStale: isStale,
      diskNumber: diskNum,
      diskModel,
      serialNumber,
      expanded: false,
      _raw: st
    };

    return { diskView, storageItem };
  }

  function mapFallbackDiskPair(stat, idx, prevDisk = null) {
    const rawDiskType = String(pickField(stat, 'DiskType', 'diskType') || 'Dynamic');
    const rawPath = String(pickField(stat, 'Path', 'path') || '');
    const rawName = String(pickField(stat, 'Name', 'name') || '');
    const isIso = rawDiskType.toUpperCase() === 'ISO' || rawPath.toLowerCase().endsWith('.iso');
    const isPhysical = rawDiskType.toLowerCase().includes('physical');
    const driveType = isIso ? 'DvdDrive' : 'HardDisk';
    const diskType = isPhysical ? 'Physical' : 'Virtual';
    const maxSize = Number(pickField(stat, 'MaxSize', 'maxSize') || 0);
    const curSize = Number(pickField(stat, 'CurrentSize', 'currentSize') || 0);
    const isCheckpointAvhd = !isIso && !isPhysical && /\.(avhdx|avhd)$/i.test(rawPath);
    const vhdType = rawDiskType.toLowerCase().includes('fixed')
      ? 'Fixed'
      : rawDiskType.toLowerCase().includes('diff') || isCheckpointAvhd
        ? 'Differencing'
        : isIso
          ? 'ISO'
          : 'Dynamic';
    const vhdLabel = mapDiskTypeLabel(vhdType === 'Differencing' ? 'Differencing' : rawDiskType, isIso);
    const diffDepth = vhdType === 'Differencing' ? 1 : 0;
    const vhdFormat = rawPath.toLowerCase().endsWith('.vhd') ? 'VHD' : 'VHDX';
    const capText = maxSize > 0 ? formatBytesCompact(maxSize) : '--';
    const fileSizeText = curSize > 0 ? formatBytesCompact(curSize) : isIso ? capText : '--';
    const numMatch = rawPath.match(/PhysicalDrive(\d+)/i);
    const diskNumber = numMatch ? Number(numMatch[1]) : idx;
    const readRate = prevDisk?.readRate || formatRateBytes(pickField(stat, 'ReadBytesPerSecond') || 0);
    const writeRate = prevDisk?.writeRate || formatRateBytes(pickField(stat, 'WriteBytesPerSecond') || 0);
    const key = prevDisk?.key || `disk-stat-${idx}`;
    const fileName = rawName || (rawPath ? rawPath.split(/[\\/]/).pop() : `磁盘 ${idx + 1}`);

    const diskView = {
      key,
      title: fileName,
      subtitle: vhdLabel,
      controllerLoc: `SCSI 0:${idx}`,
      controllerType: 'SCSI',
      controllerNumber: 0,
      controllerLocation: idx,
      driveType,
      diskType,
      vhdType,
      vhdFormat: vhdLabel,
      glyph: isIso ? '\uE958' : isPhysical ? '\uEDA2' : '\uEC59',
      fileSizeText,
      capacityText: capText,
      ratio: maxSize > 0 ? Math.max(0, Math.min(1, curSize / maxSize)) : 0,
      readRate,
      writeRate,
      readPts: prevDisk?.readPts || [0, 0, 0, 0, 0, 0, 0],
      writePts: prevDisk?.writePts || [0, 0, 0, 0, 0, 0, 0],
      readIops: Number(pickField(stat, 'ReadOperationsPerSecond') || 0),
      writeIops: Number(pickField(stat, 'WriteOperationsPerSecond') || 0),
      queueLength: Number(pickField(stat, 'QueueLength') || 0),
      parentPath: '',
      basePath: '',
      diffDepth,
      hasIsoMedia: isIso && Boolean(rawPath),
      isPassthroughStale: false,
      physicalInfo: isPhysical
        ? {
            model: rawName || `PhysicalDrive${diskNumber}`,
            diskNumber,
            serialNumber: String(pickField(stat, 'PnpDeviceId', 'pnpDeviceId') || '--'),
            capacityText: capText,
            readRate,
            writeRate,
            readIops: Number(pickField(stat, 'ReadOperationsPerSecond') || 0),
            writeIops: Number(pickField(stat, 'WriteOperationsPerSecond') || 0)
          }
        : undefined,
      path: rawPath,
      _raw: stat
    };

    const storageItem = {
      id: key,
      driveType,
      diskType,
      vhdType,
      vhdFormat: `${vhdFormat} ${vhdLabel}`.trim(),
      displayName: fileName,
      sizeText: fileSizeText,
      capacityText: capText,
      parentPath: '',
      basePath: '',
      diffDepth,
      controllerType: 'SCSI',
      controllerNumber: 0,
      controllerLocation: idx,
      path: rawPath,
      hasIsoMedia: isIso && Boolean(rawPath),
      isPassthroughStale: false,
      diskNumber,
      diskModel: isPhysical ? rawName : '',
      serialNumber: '',
      expanded: false,
      _raw: stat
    };

    return { diskView, storageItem };
  }

  function mapVmAdapters(raw, prevAdapters) {
    const hostSwitches = Array.isArray(adapterState.liveHostSnapshot?.switches)
      ? adapterState.liveHostSnapshot.switches
      : [];
    if (!Array.isArray(raw)) return prevAdapters;
    return raw.map(n => {
      const key = networkId(pickField(n, 'DeviceId'));
      const prevNet = prevAdapters.find((a) => (a.deviceId || a.key || a.id) === key);
      const hasFullPolicy = pickField(n, 'VlanMode', 'vlanMode') !== undefined;
      const isConnRaw = pickField(n, 'IsConnected', 'isConnected');
      const isConn = isConnRaw !== undefined ? Boolean(isConnRaw) : Boolean(prevNet?.isConnected);
      const switchNameRaw = String(pickField(n, 'SwitchName', 'switchName') || prevNet?.switchName || '');
      const rawSwitchId = pickField(n, 'SwitchId');
      const switchId = rawSwitchId !== undefined ? networkId(rawSwitchId) : (prevNet?.switchId || '');
      const connectedReal = isConn && Boolean(switchId);
      const swObj = connectedReal ? hostSwitches.find((s) => s.id === switchId) : null;
      const rawMac = String(pickField(n, 'MacAddress', 'macAddress') || prevNet?.macAddress || '');
      const nicName = String(pickField(n, 'Name', 'name') || prevNet?.name || '网络适配器');
      const ips = Array.isArray(pickField(n, 'IpAddresses', 'ipAddresses'))
        ? pickField(n, 'IpAddresses', 'ipAddresses')
        : prevNet?.ips || [];

      const vlanRaw = hasFullPolicy ? String(pickField(n, 'VlanMode', 'vlanMode') || 'Unknown') : null;
      const vlanMode = hasFullPolicy
        ? (vlanRaw === 'Untagged' ? 'Off' : vlanRaw)
        : (prevNet?.vlanMode || 'Off');
      const accessVlanId = hasFullPolicy
        ? Number(pickField(n, 'AccessVlanId', 'accessVlanId') || 0)
        : Number(prevNet?.accessVlanId || 0);
      const trunkArr = hasFullPolicy ? pickField(n, 'TrunkAllowedVlanIds', 'trunkAllowedVlanIds') : null;
      const limitBps = hasFullPolicy
        ? Number(pickField(n, 'BandwidthLimitBitsPerSecond', 'bandwidthLimitBitsPerSecond') || 0)
        : Number(prevNet?.bandwidthLimitMbps || 0) * 1_000_000;
      const bandwidthLimitMbps = hasFullPolicy
        ? (limitBps > 0 ? Math.round(limitBps / 1_000_000) : 0)
        : Number(prevNet?.bandwidthLimitMbps || 0);

      return {
        key,
        id: key, deviceId: key, switchId,
        name: nicName,
        title: nicName,
        isConnected: connectedReal,
        switchName: switchId ? switchNameRaw : '',
        switchType: connectedReal ? mapSwitchTypeLabel(swObj?.mode || 'Unknown') : '--',
        subtitle: connectedReal ? switchNameRaw : '未连接',
        mac: rawMac,
        macAddress: rawMac,
        isStaticMac: hasFullPolicy ? Boolean(pickField(n, 'IsStaticMac', 'isStaticMac')) : Boolean(prevNet?.isStaticMac),
        isLegacy: hasFullPolicy ? Boolean(pickField(n, 'IsLegacy', 'isLegacy')) : Boolean(prevNet?.isLegacy),
        vlanMode,
        accessVlanId,
        nativeVlanId: hasFullPolicy ? Number(pickField(n, 'NativeVlanId', 'nativeVlanId') ?? 0) : Number(prevNet?.nativeVlanId ?? 0),
        trunkAllowedVlans: hasFullPolicy ? (Array.isArray(trunkArr) ? trunkArr.join(',') : '') : (prevNet?.trunkAllowedVlans || ''),
        pvlanMode: hasFullPolicy ? String(pickField(n, 'PvlanMode', 'pvlanMode') || 'Isolated') : (prevNet?.pvlanMode || 'Isolated'),
        pvlanPrimaryId: hasFullPolicy ? Number(pickField(n, 'PvlanPrimaryId', 'pvlanPrimaryId') ?? 0) : Number(prevNet?.pvlanPrimaryId ?? 0),
        pvlanSecondaryId: hasFullPolicy ? Number(pickField(n, 'PvlanSecondaryId', 'pvlanSecondaryId') ?? 0) : Number(prevNet?.pvlanSecondaryId ?? 0),
        vlanText: vlanMode === 'Access' && accessVlanId > 0 ? `VLAN ${accessVlanId}` : vlanMode === 'Trunk' ? 'VLAN Trunk' : vlanMode === 'Private' ? 'PVLAN' : '未启用',
        bandwidthLimitMbps,
        macSpoofing: hasFullPolicy ? Boolean(pickField(n, 'MacSpoofingAllowed', 'macSpoofingAllowed')) : Boolean(prevNet?.macSpoofing),
        teamingAllowed: hasFullPolicy ? Boolean(pickField(n, 'TeamingAllowed', 'teamingAllowed')) : Boolean(prevNet?.teamingAllowed),
        dhcpGuard: hasFullPolicy ? Boolean(pickField(n, 'DhcpGuardEnabled', 'dhcpGuardEnabled')) : Boolean(prevNet?.dhcpGuard),
        routerGuard: hasFullPolicy ? Boolean(pickField(n, 'RouterGuardEnabled', 'routerGuardEnabled')) : Boolean(prevNet?.routerGuard),
        monitorMode: hasFullPolicy ? String(pickField(n, 'MonitorMode', 'monitorMode') || 'None') : (prevNet?.monitorMode || 'None'),
        stormLimit: hasFullPolicy ? Number(pickField(n, 'StormLimit', 'stormLimit') || 0) : Number(prevNet?.stormLimit || 0),
        sriovEnabled: hasFullPolicy ? Boolean(pickField(n, 'SriovEnabled', 'sriovEnabled')) : Boolean(prevNet?.sriovEnabled),
        vmqEnabled: hasFullPolicy ? Boolean(pickField(n, 'VmqEnabled', 'vmqEnabled')) : Boolean(prevNet?.vmqEnabled),
        ipsecOffloadEnabled: hasFullPolicy ? Boolean(pickField(n, 'IpsecOffloadEnabled', 'ipsecOffloadEnabled')) : Boolean(prevNet?.ipsecOffloadEnabled),
        ips,
        ipv4: ips.filter((x) => x && !x.includes(':')),
        ipv6: ips.filter((x) => x && x.includes(':')),
        sendRate: prevNet?.sendRate || '--',
        recvRate: prevNet?.recvRate || '--',
        txRate: prevNet?.txRate || '--',
        rxRate: prevNet?.rxRate || '--',
        sendPts: prevNet?.sendPts || [],
        recvPts: prevNet?.recvPts || [],
        expanded: Boolean(prevNet?.expanded),
        _raw: hasFullPolicy ? n : (prevNet?._raw || n)
      };
    });
  }

  function mapVmInstance(rawVm, existingVm) {
    const id = String(pickField(rawVm, 'Id', 'id') || '');
    const name = String(pickField(rawVm, 'Name', 'name') || id);
    const stateStr = String(pickField(rawVm, 'State', 'state') || 'PoweredOff');
    const isRunning = Boolean(pickField(rawVm, 'IsRunning', 'isRunning')) || RUNNING_STATES.has(stateStr);
    const generation = Number(pickField(rawVm, 'Generation', 'generation') || 2);
    const version = String(pickField(rawVm, 'Version', 'version') || '');
    const osType = String(pickField(rawVm, 'OsType', 'osType') || 'Windows');
    const osMeta = resolveOsDisplay(osType);
    const cores = Math.max(1, Number(pickField(rawVm, 'CpuCount', 'cpuCount') || 1));
    const memGb = Number(pickField(rawVm, 'MemoryGiB', 'memoryGiB') || 0);
    const assignedGb = Number(pickField(rawVm, 'AssignedMemoryGiB', 'assignedMemoryGiB') || memGb);
    const demandGb = Number(pickField(rawVm, 'DemandMemoryGiB', 'demandMemoryGiB') || 0);
    const rawUptime = pickField(rawVm, 'RawUptime', 'rawUptime');
    const ip = String(pickField(rawVm, 'IpAddress', 'ipAddress') || '');
    const mac = String(pickField(rawVm, 'MacAddress', 'macAddress') || '');

    const rawStorage = Array.isArray(pickField(rawVm, 'StorageItems', 'storageItems'))
      ? pickField(rawVm, 'StorageItems', 'storageItems')
      : [];
    const rawDiskStats = Array.isArray(pickField(rawVm, 'Disks', 'disks'))
      ? pickField(rawVm, 'Disks', 'disks')
      : [];
    const cachedDetail = adapterState.vmDetailsByVm[id];
    const effectiveStorage =
      rawStorage.length > 0
        ? rawStorage
        : Array.isArray(cachedDetail?.storageRaw) && cachedDetail.storageRaw.length > 0
          ? cachedDetail.storageRaw
          : [];

    const prevDisks = Array.isArray(existingVm?.disks) ? existingVm.disks : [];
    const pairs =
      effectiveStorage.length > 0
        ? effectiveStorage.map((st, idx) => mapStorageAttachmentPair(st, idx, rawDiskStats, prevDisks[idx]))
        : rawDiskStats.map((stat, idx) => mapFallbackDiskPair(stat, idx, prevDisks[idx]));
    const disks = pairs.map((p) => p.diskView);
    const storageItems = pairs.map((p) => p.storageItem);

    const rawNets = pickField(rawVm, 'NetworkAdapters');
    const adapters = mapVmAdapters(rawNets, existingVm?.adapters || cachedDetail?.networkAdapters || []);

    const rawGpus = Array.isArray(pickField(rawVm, 'AssignedGpus', 'assignedGpus'))
      ? pickField(rawVm, 'AssignedGpus', 'assignedGpus')
      : [];
    const gpus = rawGpus.length > 0
      ? mapVmGpuAssignments(rawGpus)
      : Array.isArray(cachedDetail?.gpus)
        ? cachedDetail.gpus
        : Array.isArray(existingVm?.gpus)
          ? existingVm.gpus
          : [];

    const diskSpecs = disks.slice(0, 3).map((d) => d.capacityText).filter((t) => t && t !== '--');
    const memLabel = memGb > 0 && memGb < 1 ? formatBytesCompact(memGb * 1024 ** 3) : `${memGb.toFixed(memGb % 1 === 0 ? 0 : 1)} GB`;
    const configParts = [`${cores} 核`, memLabel];
    if (diskSpecs.length > 0) configParts.push(diskSpecs.join(' + '));

    const prev = existingVm && existingVm.id === id ? existingVm : null;
    const cpuHist = prev?.telemetry?.cpuHistory || [0, 0, 0, 0, 0, 0, 0];
    const memHist = prev?.telemetry?.memHistory || [0, 0, 0, 0, 0, 0, 0];

    return {
      id,
      guid: id.toUpperCase(),
      name,
      gen: generation,
      generation,
      versionText: version ? `版本 ${version}` : '',
      osImage: osMeta.osImage,
      osIcon: osMeta.osIcon,
      osText: osMeta.osText,
      running: isRunning,
      stateRaw: stateStr,
      stateText: mapVmStateText(stateStr),
      uptime: isRunning ? formatTimespanText(rawUptime) : '00:00:00',
      liveUptime: isRunning ? formatTimespanText(rawUptime) : '00:00:00',
      cores,
      memoryGb: assignedGb || memGb,
      usedMemoryGb: prev?.usedMemoryGb ?? (demandGb || 0),
      demandMemoryGb: prev?.demandMemoryGb ?? (demandGb || 0),
      configText: configParts.join(' / '),
      generationText: '',
      gpuText: String(pickField(rawVm, 'GpuName', 'gpuName') || gpus[0]?.title || ''),
      ipWhenRunning: ip || adapters.flatMap((a) => a.ips).find((x) => x && !x.includes(':')) || '--',
      ipv6WhenRunning: adapters.flatMap((a) => a.ips).find((x) => x && x.includes(':')) || '',
      macAddress: mac,
      gpus,
      disks,
      storageItems,
      adapters,
      processorRaw: pickField(rawVm, 'Processor', 'processor') || cachedDetail?.procRaw || null,
      memoryRaw: pickField(rawVm, 'MemorySettings', 'memorySettings') || cachedDetail?.memRaw || null,
      mmioRaw: pickField(rawVm, 'MmioSettings', 'mmioSettings') || null,
      telemetry: {
        cpuPct: prev?.telemetry?.cpuPct || 0,
        cpuHistory: cpuHist,
        perCoreHistories: prev?.telemetry?.perCoreHistories || {},
        memHistory: memHist,
        gpu3dPct: prev?.telemetry?.gpu3dPct || 0,
        gpuCopyPct: prev?.telemetry?.gpuCopyPct || 0,
        gpuEncPct: prev?.telemetry?.gpuEncPct || 0,
        gpuDecPct: prev?.telemetry?.gpuDecPct || 0,
        gpuComputePct: prev?.telemetry?.gpuComputePct || 0,
        gpu3dHistory: prev?.telemetry?.gpu3dHistory || [0, 0, 0, 0, 0, 0, 0],
        gpuCopyHistory: prev?.telemetry?.gpuCopyHistory || [0, 0, 0, 0, 0, 0, 0],
        gpuEncHistory: prev?.telemetry?.gpuEncHistory || [0, 0, 0, 0, 0, 0, 0],
        gpuDecHistory: prev?.telemetry?.gpuDecHistory || [0, 0, 0, 0, 0, 0, 0],
        gpuComputeHistory: prev?.telemetry?.gpuComputeHistory || [0, 0, 0, 0, 0, 0, 0],
        gpuHistory: prev?.telemetry?.gpuHistory || [0, 0, 0, 0, 0, 0, 0]
      },
      _raw: rawVm
    };
  }

  function mapVmGpuAssignments(rawList) {
    const arr = Array.isArray(rawList) ? rawList : [];
    const normalizeDeviceKind = (rawKind) => {
      if (rawKind === 1 || String(rawKind || '').toLowerCase() === 'npu') return 'npu';
      return 'gpu';
    };
    const cleanVendor = (raw) => {
      const s = String(raw ?? '').trim();
      return !s || s.toLowerCase() === 'default' || s.toLowerCase() === 'unknown' ? '' : s;
    };
    return arr.map((gpu, idx) => {
      const memBytes = pickField(gpu, 'MemoryBytes', 'memoryBytes');
      const sharedBytes = pickField(gpu, 'SharedSystemMemoryBytes', 'sharedSystemMemoryBytes');
      const kind = normalizeDeviceKind(pickField(gpu, 'DeviceKind', 'deviceKind'));
      const rawName = String(pickField(gpu, 'Name', 'name') || '').trim();
      const name = rawName && rawName.toLowerCase() !== 'unknown device'
        ? rawName
        : kind === 'npu' ? 'NPU' : 'GPU';
      const manu = cleanVendor(pickField(gpu, 'Manu', 'manu')) || cleanVendor(pickField(gpu, 'Vendor', 'vendor'));
      const vendor = cleanVendor(pickField(gpu, 'Vendor', 'vendor'));
      const guestDriver = String(pickField(gpu, 'GuestDriverVersion', 'guestDriverVersion') || '').trim();
      const hostDriver = String(pickField(gpu, 'DriverVersion', 'driverVersion') || '').trim();
      const adapterId = String(pickField(gpu, 'AdapterId', 'adapterId') || `${kind}-${idx}`);
      return {
        id: adapterId,
        key: adapterId,
        deviceKind: kind,
        name,
        title: name,
        manu,
        vendor,
        memoryBytes: memBytes != null ? Number(memBytes) : null,
        sharedSystemMemoryBytes: sharedBytes != null ? Number(sharedBytes) : null,
        memoryText: memBytes != null ? formatBytesCompact(memBytes) : '--',
        sharedMemoryText: sharedBytes != null ? formatBytesCompact(sharedBytes) : '',
        guestDriverVersion: guestDriver,
        hostDriverVersion: hostDriver,
        driverVersion: guestDriver || hostDriver || '--',
        hasDriverUpdate: Boolean(pickField(gpu, 'HasDriverUpdate', 'hasDriverUpdate')),
        instanceId: String(pickField(gpu, 'HostDeviceInstanceId', 'hostDeviceInstanceId') || ''),
        partitionPath: String(pickField(gpu, 'PartitionableGpuPath', 'partitionableGpuPath') || ''),
        _raw: gpu
      };
    });
  }

  function updateHostGpuAssignments(hostGpus, vms) {
    for (const hg of hostGpus || []) {
      const inst = String(hg.instanceId || '').toLowerCase();
      if (!inst) continue;
      hg.assignedVms = (vms || [])
        .filter((vm) => (vm.gpus || []).some((vg) => String(vg.instanceId || '').toLowerCase() === inst))
        .map((vm) => vm.name);
    }
  }

  function updateSwitchEndpoints(switches, vms) {
    for (const sw of switches || []) {
      sw.endpoints = vms.filter(vm => vm.adapters.some(a => a.isConnected && a.switchId === sw.id)).map(vm => vm.name);
    }
  }

  async function refreshVmList() {
    if (adapterState.mode !== 'live' || !client.isConnected) return [];
    if (!hasToolset('vm')) return [];
    if (inflightVmPoll) return inflightVmPoll;
    inflightVmPoll = (async () => {
      try {
        const rawResult = await callWithVmQueryHandle('M:ExHyperV.Services.VmQueryService.GetVmListAsync', {});
        if (adapterState.mode !== 'live' || !client.isConnected) return [];
        const list = Array.isArray(rawResult)
          ? rawResult
          : pickField(rawResult, 'VirtualMachines', 'virtualMachines');
        replaceScopeHandles('vmList', list);
        const prevById = new Map(adapterState.liveVms.map((v) => [v.id, v]));
        const next = Array.isArray(list) ? list.map((raw) => mapVmInstance(raw, prevById.get(String(pickField(raw, 'Id', 'id') || '')))) : [];
        adapterState.liveVms = next;
        if (adapterState.liveHostSnapshot?.sys) {
          const snap = adapterState.liveHostSnapshot;
          snap.liveVms = next;
          updateSwitchEndpoints(snap.switches, next);
          snap.sys.runningVmCount = next.filter((v) => v.running).length;
          snap.sys.totalVmCount = next.length;
          snap.sys.vmAllocatedRamGb = Number(next.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1));
          snap.sys.vmAllocatedVcpu = next.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0);
        }
        hooks.onVmsUpdated?.(next);
        return next;
      } catch (err) {
        if (err?.status === 401) {
          handleUnauthorizedSession(err);
          return [];
        }
        if (adapterState.mode === 'live') {
          adapterState.lastError = err?.message || '刷新虚拟机列表失败';
          emitStateChange();
        }
        return adapterState.liveVms;
      }
    })().finally(() => {
      inflightVmPoll = null;
    });
    return inflightVmPoll;
  }

  async function safeCall(apiId, args = {}, fallback = null, opts = {}) {
    try {
      return await client.call(apiId, args, opts);
    } catch {
      return fallback;
    }
  }

  async function readNetworkInventory() {
    try {
      const value = await client.call('M:ExHyperV.Services.HyperVSwitchService.GetNetworkInfoAsync');
      return { value };
    } catch (error) {
      return { value: null, issue: error?.message || '宿主网络清单读取失败' };
    }
  }

  function mapNetworkInventory({ value: netInfoTuple, issue }) {
    const switchesRaw = Array.isArray(pickField(netInfoTuple, 'Item1', 'item1')) ? pickField(netInfoTuple, 'Item1', 'item1') : [];
    const upstreamsRaw = Array.isArray(pickField(netInfoTuple, 'Item2', 'item2')) ? pickField(netInfoTuple, 'Item2', 'item2') : [];

    const previous = adapterState.liveHostSnapshot;
    const oldInterfaces = new Map([...(previous?.nics || []), ...(previous?.switches || []).flatMap(s => s.hostPorts || [])]
      .map(n => [n.id, n]));
    const mapNic = raw => mapHostInterface(raw, oldInterfaces.get(networkId(pickField(raw, 'ConnectionId'))));
    const mappedSwitches = switchesRaw.map((raw) => {
      const field = key => pickField(raw, key);
      const id = networkId(field('Id'));
      const old = previous?.switches?.find(s => s.id === id);
      const stateError = field('StateError') || '';
      const kind = field('SwitchKind') || 'Unknown';
      const reportedMode = field('SwitchType');
      const mode = stateError && (kind === 'Unknown' || reportedMode === 'Bridge' && !field('Uplinks')?.length)
        ? 'Unknown' : reportedMode || 'Unknown';
      const hostPorts = (field('HostPorts') || []).map(n => ({ ...mapNic(n), boundSwitch: field('SwitchName'), mediaNote: '宿主管理接口' }));
      const uplinks = (field('Uplinks') || []).map(mapNic);
      const upstream = field('Upstream');
      const upstreamName = uplinks.map(n => n.name).join('，') || pickField(upstream, 'Name') || '';
      return {
        id, name: field('SwitchName'), mode, switchKind: kind, stateError,
        natEngine: field('NatEngine') || 'None', subnetPrefix: field('SubnetPrefix') || null,
        desc: mapSwitchTypeLabel(mode), allowManagementOs: field('AllowManagementOS') === true,
        upstream: upstreamName || '--', upstreamName, upstreamId: networkId(pickField(upstream, 'ConnectionId')),
        natHostPortIds: (field('NatHostPortIds') || []).map(networkId),
        uplinks, hostPorts, hostIpv4: hostPorts.flatMap(n => n.ipv4Addresses).join('，'),
        expanded: old?.expanded ?? false, endpoints: [], ...previousNetworkSample(old)
      };
    });
    updateSwitchEndpoints(mappedSwitches, adapterState.liveVms);
    const mappedNics = upstreamsRaw.map(mapNic);
    for (const nic of mappedNics) {
      const bound = mappedSwitches.filter(sw => sw.uplinks.some(n => n.id === nic.id));
      nic.boundSwitch = bound.map(s => s.name).join('，') || '空闲';
      nic.isBound = bound.length > 0;
    }

    return { nics: mappedNics, switches: mappedSwitches, networkIssue: issue || (netInfoTuple ? '' : '宿主网络清单读取失败') };
  }

  let networkPoll;
  let networkPollGeneration = 0;
  function pollNetworkInventory() {
    const snapshot = adapterState.liveHostSnapshot;
    if (!snapshot || networkPoll || !hasToolset('host')) return;
    const gen = networkPollGeneration;
    networkPoll = readNetworkInventory().then(raw => {
      if (gen !== networkPollGeneration || adapterState.mode !== 'live' || snapshot !== adapterState.liveHostSnapshot) return;
      replaceScopeHandles('hostNetwork', raw?.value);
      Object.assign(snapshot, mapNetworkInventory(raw));
      hooks.onHostTelemetryTick?.(snapshot);
    }).catch(() => {}).finally(() => { networkPoll = null; });
  }

  async function refreshHostSnapshot() {
    if (adapterState.mode !== 'live' || !client.isConnected) return null;
    if (!hasToolset('host')) return null;

    const [
      sysInfo,
      memTuple,
      hvDiag,
      virtEnabled,
      iommuEnabled,
      schedRunning,
      hostSettings,
      numaSpanning,
      autoMount,
      gpusRaw,
      disksRaw,
      opticalDrivesRaw,
      netInfoTuple,
      cpuGroupsRaw,
      affinityProcs,
      pcieInfoRes,
      vmGroupsRes,
      serverProduct,
      nativeNvme,
      openHcl,
      memSpec
    ] = await Promise.all([
      safeCall('M:ExHyperV.Services.HostSystemInfoService.GetSystemInfoAsync'),
      safeCall('M:ExHyperV.Services.HostSystemInfoService.TryReadHostMemoryMiB'),
      safeCall('M:ExHyperV.Services.HyperVHostService.GetHyperVDiagnosticsAsync'),
      safeCall('M:ExHyperV.Services.HyperVHostService.IsVirtualizationEnabled', {}, true),
      safeCall('M:ExHyperV.Services.HyperVHostService.IsIommuEnabled', {}, false),
      safeCall('M:ExHyperV.Services.HyperVSchedulerService.GetSchedulerType', {}, 'Core'),
      safeCall('M:ExHyperV.Services.HyperVHostSettingsService.GetAsync'),
      safeCall('M:ExHyperV.Services.HyperVNumaService.GetNumaSpanningEnabledAsync', {}, true),
      safeCall('M:ExHyperV.Services.HostVolumeAutoMountService.GetState', {}, true),
      safeCall('M:ExHyperV.Services.HostGpuService.GetHostGpusAsync', {}, []),
      safeCall('M:ExHyperV.Services.HostDiskService.GetHostDisksAsync', {}, []),
      safeCall('M:ExHyperV.Services.HostDiskService.GetHostOpticalDrivesAsync', {}, []),
      readNetworkInventory(),
      safeCall('M:ExHyperV.Services.HostCpuGroupService.GetAllAsync(System.Threading.CancellationToken)', {}, []),
      safeCall('M:ExHyperV.Services.HostProcessorService.GetAffinityProcessorsAsync', {}, []),
      safeCall('M:ExHyperV.Services.HostPcieService.GetPCIeInfoAsync', {}, null),
      safeCall('M:ExHyperV.Services.VmGroupService.ReadAsync', {}, null),
      safeCall('M:ExHyperV.Services.HostProductTypeService.IsServerSystem', {}, false),
      safeCall('M:ExHyperV.Services.HostNvmeService.IsNativeNvmeEnabled', {}, false),
      safeCall('M:ExHyperV.Services.HostOpenHclService.IsFirmwareLoadFromFileEnabled', {}, false),
      safeCall('M:ExHyperV.Services.HostSystemInfoService.GetMemoryDisplaySpecAsync', {}, '')
    ]);

    const totalMiB = pickField(memTuple, 'Item2', 'TotalMiB', 'item2') ?? 0;
    const availMiB = pickField(memTuple, 'Item1', 'AvailableMiB', 'item1') ?? 0;
    const totalGb = totalMiB > 0 ? totalMiB / 1024 : 16;
    const usedGb = totalMiB > 0 ? Math.max(0, (totalMiB - availMiB) / 1024) : 0;
    const memPct = totalGb > 0 ? Math.round((usedGb / totalGb) * 100) : 0;
    const lpCount = Array.isArray(affinityProcs) && affinityProcs.length > 0 ? affinityProcs.length : 12;
    const physicalCores = Array.isArray(affinityProcs) && affinityProcs.length > 0
      ? new Set(affinityProcs.map((p) => pickField(p, 'CoreId', 'coreId')).filter((x) => x !== null && x !== undefined)).size || lpCount
      : lpCount;

    const hvReady = Boolean(pickField(hvDiag, 'IsReady', 'isReady'));
    const hvInstalled = pickField(hvDiag, 'IsInstalled', 'isInstalled');
    const vmmsState = String(pickField(pickField(hvDiag, 'VmmsService', 'vmmsService'), 'State', 'state') || '');
    let hvServiceState = 'ready';
    if (hvInstalled === false) hvServiceState = 'not-installed';
    else if (!hvReady && vmmsState && vmmsState !== 'Running') hvServiceState = 'vmms-stopped';
    else if (!hvReady) hvServiceState = 'unknown';

    const mappedGpus = (Array.isArray(gpusRaw) ? gpusRaw : []).map((g, idx) => {
      const memBytes = pickField(g, 'MemoryBytes', 'memoryBytes');
      const sharedBytes = pickField(g, 'SharedSystemMemoryBytes', 'sharedSystemMemoryBytes');
      const rawKind = pickField(g, 'DeviceKind', 'deviceKind');
      const deviceKind = rawKind === 1 || String(rawKind || '').toLowerCase() === 'npu' ? 'npu' : 'gpu';
      const instanceId = String(pickField(g, 'InstanceId', 'instanceId') || `${deviceKind}-${idx}`);
      const assignedVms = adapterState.liveVms
        .filter((vm) =>
          (vm.gpus || []).some((vg) => (vg.instanceId || '').toLowerCase() === instanceId.toLowerCase())
        )
        .map((vm) => vm.name);
      const cleanHostVendor = (raw) => {
        const s = String(raw ?? '').trim();
        return !s || s.toLowerCase() === 'default' || s.toLowerCase() === 'unknown' ? '' : s;
      };
      const rawHostGpuName = String(pickField(g, 'Name', 'name') || '').trim();
      return {
        id: instanceId,
        deviceKind,
        name: rawHostGpuName && rawHostGpuName.toLowerCase() !== 'unknown device'
          ? rawHostGpuName
          : (deviceKind === 'npu' ? 'NPU' : 'GPU'),
        manu: cleanHostVendor(pickField(g, 'Manu', 'manu')) || cleanHostVendor(pickField(g, 'Vendor', 'vendor')),
        vendor: cleanHostVendor(pickField(g, 'Vendor', 'vendor')) || cleanHostVendor(pickField(g, 'Manu', 'manu')),
        vram: memBytes != null ? formatBytesCompact(memBytes) : (deviceKind === 'npu' ? '0 MB' : '--'),
        vramBytes: memBytes != null ? Number(memBytes) : null,
        sharedVramBytes: sharedBytes != null ? Number(sharedBytes) : null,
        memoryText: memBytes != null ? formatBytesCompact(memBytes) : '--',
        sharedMemoryText: sharedBytes != null ? formatBytesCompact(sharedBytes) : '',
        driver: String(pickField(g, 'DriverVersion', 'driverVersion') || '--'),
        driverVersion: String(pickField(g, 'DriverVersion', 'driverVersion') || '--'),
        instanceId,
        partitionPath: String(pickField(g, 'PartitionableGpuPath', 'partitionableGpuPath') || ''),
        partitionable: Boolean(pickField(g, 'IsPartitionable', 'isPartitionable')),
        assignedVms,
        pct: 0,
        pts3d: [0, 0, 0, 0, 0, 0, 0],
        ptsCopy: [0, 0, 0, 0, 0, 0, 0],
        ptsEnc: [0, 0, 0, 0, 0, 0, 0],
        ptsDec: [0, 0, 0, 0, 0, 0, 0],
        _raw: g
      };
    });

    const mappedDisks = (Array.isArray(disksRaw) ? disksRaw : []).map((d, idx) => {
      const num = pickField(d, 'Number', 'number') ?? idx;
      const sizeGiB = Number(pickField(d, 'SizeGiB', 'sizeGiB') || 0);
      const sizeText = sizeGiB > 0 ? formatBytesCompact(sizeGiB * 1024 ** 3) : '0 B';
      const isOffline = Boolean(pickField(d, 'IsOffline', 'isOffline'));
      const canPassthrough = Boolean(pickField(d, 'CanPassthrough', 'canPassthrough'));
      const friendlyName = String(pickField(d, 'FriendlyName', 'friendlyName') || `物理磁盘 ${num}`);
      const serial = String(pickField(d, 'SerialNumber', 'serialNumber') || '--');
      const busType = String(pickField(d, 'BusType', 'busType') || 'Disk');
      const statusText = String(pickField(d, 'Status', 'status') || (isOffline ? 'Offline' : 'Online'));
      return {
        id: `disk-${num}`,
        number: num,
        name: friendlyName,
        friendlyName,
        model: friendlyName,
        busType,
        sizeText,
        serial,
        serialNumber: serial,
        path: `\\\\.\\PhysicalDrive${num}`,
        status: statusText,
        offline: isOffline,
        readOnly: false,
        canPassthrough,
        unavailabilityReason: canPassthrough ? '' : String(pickField(d, 'UnavailabilityReason', 'unavailabilityReason') || '包含系统引导卷或当前不可直通'),
        pct: 0,
        readRate: '0 B/s',
        writeRate: '0 B/s',
        readPts: [0, 0, 0, 0, 0, 0, 0],
        writePts: [0, 0, 0, 0, 0, 0, 0],
        _raw: d
      };
    });

    const mappedOpticalDrives = (Array.isArray(opticalDrivesRaw) ? opticalDrivesRaw : []).map((o, idx) => ({
      id: `opt-${idx}`,
      number: idx,
      drive: String(pickField(o, 'Drive', 'drive') || ''),
      model: String(pickField(o, 'Model', 'model') || `物理光驱 ${idx}`),
      busType: 'CDROM',
      mediaStatus: '在位',
      pnpDeviceId: String(pickField(o, 'PnpDeviceId', 'pnpDeviceId') || ''),
      canPassthrough: true,
      unavailabilityReason: ''
    }));

    const mapPcieGlyph = (cls) => {
      const c = String(cls || '').toLowerCase();
      if (c.includes('display')) return '\uF211';
      if (c.includes('net')) return '\uE839';
      if (c.includes('scsi') || c.includes('disk')) return '\uEC59';
      if (c.includes('usb')) return '\uECF0';
      return '\uE964';
    };

    const mapIncludedPcieDevices = (raw) => {
      const list = pickField(raw, 'IncludedDevices', 'includedDevices');
      if (!Array.isArray(list)) return [];
      return list
        .map((item) => ({
          name: String(pickField(item, 'Name', 'name') || '').trim(),
          classType: String(pickField(item, 'ClassType', 'classType') || '').trim()
        }))
        .filter((item) => item.name.length > 0);
    };

    const pcieRawDevs = Array.isArray(pickField(pcieInfoRes, 'Devices', 'devices'))
      ? pickField(pcieInfoRes, 'Devices', 'devices')
      : [];
    const mappedPcieDevices = pcieRawDevs.map((pd, idx) => {
      const assign = pickField(pd, 'Assignment', 'assignment') || {};
      const assignKind = String(pickField(assign, 'Kind', 'kind') || 'Host');
      const ownerVmId = String(pickField(assign, 'VirtualMachineId', 'virtualMachineId') || '');
      const ownerVmName = String(pickField(assign, 'VirtualMachineName', 'virtualMachineName') || '');
      const ownerKind = assignKind === 'VirtualMachine' ? 'vm' : assignKind === 'Host' ? 'host' : 'unassigned';
      const instId = String(pickField(pd, 'InstanceId', 'instanceId') || `host-pcie-${idx}`);
      const cls = String(pickField(pd, 'ClassType', 'classType') || '');
      return {
        id: instId,
        name: String(pickField(pd, 'FriendlyName', 'friendlyName') || 'PCIe 设备'),
        classType: cls,
        displayClassType: String(pickField(pd, 'DisplayClassType', 'displayClassType') || cls),
        includedDevices: mapIncludedPcieDevices(pd),
        glyph: mapPcieGlyph(cls),
        vendor: String(pickField(pd, 'Vendor', 'vendor') || ''),
        instanceId: instId,
        path: String(pickField(pd, 'Path', 'path') || ''),
        ownerKind,
        ownerVmId,
        ownerVmName,
        ownerName: ownerKind === 'vm' ? ownerVmName : ownerKind === 'host' ? '宿主' : '已从宿主卸下（待分配）',
        canPassthrough: Boolean(pickField(pd, 'CanPassthrough', 'canPassthrough') ?? true),
        unavailabilityReason: '',
        expanded: false,
        _raw: pd
      };
    });

    const vmGroupRaw = Array.isArray(pickField(vmGroupsRes, 'Groups', 'groups'))
      ? pickField(vmGroupsRes, 'Groups', 'groups')
      : [];
    const mappedVmGroups = vmGroupRaw.map((g, idx) => ({
      id: String(pickField(g, 'Id', 'id') || `vg-${idx}`),
      name: String(pickField(g, 'Name', 'name') || '分组'),
      kind: String(pickField(g, 'Kind', 'kind') || 'VirtualMachines'),
      children: pickField(g, 'Children', 'children') || [],
      vms: pickField(g, 'VmIds', 'vmIds') || []
    }));

    const mappedAffinityProcs = (Array.isArray(affinityProcs) ? affinityProcs : []).map((p, idx) => ({
      index: Number(pickField(p, 'Index', 'index') ?? idx),
      packageId: Number(pickField(p, 'PackageId', 'packageId') ?? 0),
      coreId: Number(pickField(p, 'CoreId', 'coreId') ?? idx),
      numaNode: Number(pickField(p, 'NumaNode', 'numaNode') ?? 0),
      coreType: String(pickField(p, 'CoreType', 'coreType') || 'Performance')
    }));

    const mappedCpuGroups = (Array.isArray(cpuGroupsRaw) ? cpuGroupsRaw : []).map((grp) => ({
      groupId: String(pickField(grp, 'GroupId', 'groupId') || ''),
      revision: String(pickField(grp, 'Revision', 'revision') || ''),
      logicalProcessors: pickField(grp, 'LogicalProcessors', 'logicalProcessors') || [],
      cpuCap: pickField(grp, 'CpuCap', 'cpuCap'),
      priority: pickField(grp, 'Priority', 'priority'),
      idleProcessorReserve: pickField(grp, 'IdleProcessorReserve', 'idleProcessorReserve'),
      relativeWeight: pickField(grp, 'RelativeWeight', 'relativeWeight'),
      members: pickField(grp, 'Members', 'members') || []
    }));

    const infoUrlHost = (() => {
      try {
        return new URL(adapterState.serverUrl).host;
      } catch {
        return 'HYPERV-HOST';
      }
    })();

    const cleanSysField = (raw) => {
      const s = String(raw ?? '').trim();
      return s && s.toUpperCase() !== 'N/A' ? s : '';
    };
    const resolvedCpuModel = cleanSysField(pickField(sysInfo, 'CpuModel', 'cpuModel'));

    const hostSys = {
      os: cleanSysField(pickField(sysInfo, 'Caption', 'caption')) || '--',
      arch: cleanSysField(pickField(sysInfo, 'OSArchitecture', 'osArchitecture')) || adapterState.serverInfo?.osArchitecture || 'x64',
      hostName: infoUrlHost,
      uptime: '--',
      cpu: resolvedCpuModel || 'CPU',
      cpuShort: (resolvedCpuModel || 'CPU').slice(0, 28),
      cores: physicalCores,
      threads: lpCount,
      baseClock: '--',
      curClock: '--',
      numaNodes: 1,
      memoryGb: Number(totalGb.toFixed(1)),
      usedMemoryGb: Number(usedGb.toFixed(1)),
      cpuPct: adapterState.liveHostSnapshot?.sys?.cpuPct || 0,
      cpuHistory: adapterState.liveHostSnapshot?.sys?.cpuHistory || [0, 0, 0, 0, 0, 0, 0],
      coreHistories: adapterState.liveHostSnapshot?.sys?.coreHistories || Array.from({ length: lpCount }, () => [0, 0, 0, 0, 0, 0, 0]),
      memHistory: adapterState.liveHostSnapshot?.sys?.memHistory || [memPct, memPct, memPct, memPct, memPct, memPct, memPct],
      memPct,
      memNote: pickField(sysInfo, 'MemCap', 'memCap') || `物理内存 ${totalGb.toFixed(1)} GB`,
      memSpec: String(memSpec || '').trim(),
      runningVmCount: adapterState.liveVms.filter((v) => v.running).length,
      totalVmCount: adapterState.liveVms.length,
      vmAllocatedRamGb: Number(adapterState.liveVms.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1)),
      vmAllocatedVcpu: adapterState.liveVms.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0)
    };

    const pciePolicyRelaxed = await safeCall('M:ExHyperV.Services.HostGpuService.GetAssignmentRestrictionsRelaxed', {}, false);

    const snapshot = {
      sys: hostSys,
      hyperVServiceState: hvServiceState,
      hyperVEnabled: hvReady || hvInstalled === true,
      cpuVirtOk: Boolean(virtEnabled),
      gpuPvOk: mappedGpus.some((g) => g.partitionable),
      iommuOk: Boolean(iommuEnabled),
      isWindowsServer: Boolean(serverProduct),
      saved: {
        scheduler: String(schedRunning || 'Core'),
        numaSpanning: Boolean(numaSpanning),
        defaultVmPath: String(pickField(hostSettings, 'DefaultVirtualMachinePath', 'defaultVirtualMachinePath') || ''),
        defaultVhdPath: String(pickField(hostSettings, 'DefaultVirtualHardDiskPath', 'defaultVirtualHardDiskPath') || ''),
        enhancedSession: Boolean(pickField(hostSettings, 'EnhancedSessionModeEnabled', 'enhancedSessionModeEnabled')),
        volumeAutoMount: Boolean(autoMount),
        macMin: formatDashedMac(pickField(hostSettings, 'MinimumMacAddress', 'minimumMacAddress')) || '--',
        macMax: formatDashedMac(pickField(hostSettings, 'MaximumMacAddress', 'maximumMacAddress')) || '--',
        pciePolicyUnlocked: Boolean(pciePolicyRelaxed),
        serverProductTypeSpoof: Boolean(serverProduct),
        nativeNvme: Boolean(nativeNvme),
        openHclFirmware: Boolean(openHcl)
      },
      ...mapNetworkInventory(netInfoTuple),
      gpus: mappedGpus,
      disks: mappedDisks,
      opticalDrives: mappedOpticalDrives,
      pcieDevices: mappedPcieDevices,
      vmGroups: mappedVmGroups,
      affinityProcs: mappedAffinityProcs,
      cpuGroups: mappedCpuGroups,
      liveVms: adapterState.liveVms
    };

    adapterState.liveVms.forEach((vm) => {
      (vm.adapters || []).forEach((a) => {
        if (a.isConnected && a.switchId) {
          const sw = snapshot.switches.find((s) => s.id === a.switchId);
          if (sw) a.switchType = mapSwitchTypeLabel(sw.mode);
        }
      });
    });

    networkPollGeneration++;
    replaceScopeHandles('hostSnapshot', { gpusRaw, disksRaw, netValue: netInfoTuple?.value, pcieInfoRes });
    replaceScopeHandles('hostNetwork', null);
    adapterState.liveHostSnapshot = snapshot;
    hooks.onHostUpdated?.(snapshot);
    return snapshot;
  }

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

      const normalizeGpuKey = (raw) => {
        let s = String(raw || '').trim().toUpperCase();
        if (s.startsWith('\\\\?\\')) s = s.slice(4);
        const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
        if (brace >= 0) s = s.slice(0, brace);
        return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
      };

      if (h.gpu && typeof h.gpu === 'object' && !h.gpu.issue) {
        const hostGpuEntries = Object.entries(h.gpu).map(([k, v]) => [normalizeGpuKey(k), v]);
        snap.gpus.forEach((gpu) => {
          const targetKey = normalizeGpuKey(gpu.instanceId || gpu.id);
          const reading =
            h.gpu[gpu.id] ||
            hostGpuEntries.find(([k]) => k && k === targetKey)?.[1];
          if (reading && !reading.issue) {
            const pCompute = Math.round(Number(reading.pctCompute ?? reading.PctCompute ?? 0));
            const p3d = gpu.deviceKind === 'npu' ? pCompute : Math.round(Number(reading.pct3D ?? reading.Pct3D ?? 0));
            const pCopy = Math.round(Number(reading.pctCopy ?? reading.PctCopy ?? 0));
            const pEnc = Math.round(Number(reading.pctEnc ?? reading.PctEnc ?? 0));
            const pDec = Math.round(Number(reading.pctDec ?? reading.PctDec ?? 0));
            const peak = gpu.deviceKind === 'npu' ? pCompute : Math.max(p3d, pCopy, pEnc, pDec);
            gpu.pct = peak;
            gpu.pts3d = pushSeries(gpu.pts3d, p3d);
            gpu.ptsCopy = pushSeries(gpu.ptsCopy, pCopy);
            gpu.ptsEnc = pushSeries(gpu.ptsEnc, pEnc);
            gpu.ptsDec = pushSeries(gpu.ptsDec, pDec);
            const dedBytes = reading.dedicatedMemoryUsedBytes ?? reading.DedicatedMemoryUsedBytes;
            const sharedBytes = reading.sharedMemoryUsedBytes ?? reading.SharedMemoryUsedBytes;
            if (dedBytes != null && Number.isFinite(Number(dedBytes))) {
              gpu.vramUsedGb = Number((Math.max(0, Number(dedBytes)) / 1073741824).toFixed(2));
            }
            if (sharedBytes != null && Number.isFinite(Number(sharedBytes))) {
              gpu.sharedVramUsedGb = Number((Math.max(0, Number(sharedBytes)) / 1073741824).toFixed(2));
            }
          }
        });
      }

      if (h.disk && typeof h.disk === 'object' && !h.disk.issue) {
        snap.disks.forEach((disk) => {
          const reading = h.disk[String(disk.number)] ?? h.disk[disk.number];
          if (reading && !reading.issue) {
            const pct = Math.round(Number(reading.activePercent || 0));
            const readBps = Number(reading.readBytesPerSec || 0);
            const writeBps = Number(reading.writeBytesPerSec || 0);
            disk.pct = pct;
            disk.readRate = formatRateBytes(readBps);
            disk.writeRate = formatRateBytes(writeBps);
            disk.readPts = pushSeries(disk.readPts, Math.min(100, Math.round(pct || readBps / (1024 * 1024))));
            disk.writePts = pushSeries(disk.writePts, Math.min(100, Math.round(writeBps / (1024 * 1024))));
          }
        });
      }

      if ('network' in h) {
        const entries = h.network || {};
        const byId = new Map(Object.entries(entries).map(([key, entry]) => [networkId(entry?.connectionId || key), entry]));
        const bySwitch = new Map(Object.entries(entries.switches || {}).map(([id, entry]) => [networkId(id), entry]));
        for (const nic of [...snap.nics, ...snap.switches.flatMap(sw => sw.hostPorts)]) {
          applyNetworkReading(nic, byId.get(nic.id)?.reading, msg.timestamp);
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
          const pct = Number(Math.max(0, Math.min(100, cpuUsageObj.value)).toFixed(1));
          vm.telemetry.cpuPct = pct;
          vm.telemetry.cpuHistory = pushSeries(vm.telemetry.cpuHistory, Math.round(pct));
        }
        const coreRows = vmMetrics.cpu?.collections?.Processors?.rows;
        if (Array.isArray(coreRows)) {
          vm.telemetry.perCoreHistories ||= {};
          coreRows.forEach((row, idx) => {
            const keyIdx = Number(String(row.key || '').split(':').pop());
            const coreIdx = Number.isFinite(keyIdx) ? keyIdx : idx;
            const cVal = Object.values(row.values || {}).find((x) => isValidSample(x));
            if (cVal) {
              vm.telemetry.perCoreHistories[coreIdx] = pushSeries(
                vm.telemetry.perCoreHistories[coreIdx],
                Math.round(Math.max(0, Math.min(100, cVal.value)))
              );
            }
          });
        }
        const memVals = vmMetrics.memory?.values || {};
        const assignedEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('assigned'));
        const demandEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('demand'));
        const guestAvailEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('guestavailable'));
        const pressureEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('pressure'));
        const smartPagingEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('smartpaging'));
        const assignedMiB = isValidSample(assignedEntry?.[1]) ? assignedEntry[1].value : null;
        const demandMiB = isValidSample(demandEntry?.[1]) ? demandEntry[1].value : null;
        const guestAvailMiB = isValidSample(guestAvailEntry?.[1]) ? guestAvailEntry[1].value : null;
        const pressurePct = isValidSample(pressureEntry?.[1]) ? Number(pressureEntry[1].value) : null;
        const smartPagingMiB = isValidSample(smartPagingEntry?.[1]) ? Number(smartPagingEntry[1].value) : null;
        if (assignedMiB !== null && assignedMiB > 0) {
          vm.memoryGb = Number((assignedMiB / 1024).toFixed(2));
        }
        if (demandMiB !== null) {
          vm.demandMemoryGb = Number((demandMiB / 1024).toFixed(2));
        }
        if (pressurePct !== null && Number.isFinite(pressurePct)) {
          vm.pressurePct = Math.round(pressurePct);
        }
        if (smartPagingMiB !== null && Number.isFinite(smartPagingMiB)) {
          vm.smartPagingMiB = Math.max(0, Math.round(smartPagingMiB));
        }
        if (guestAvailMiB !== null && vm.memoryGb > 0) {
          const usedGiB = Math.max(0, Math.min(vm.memoryGb, vm.memoryGb - guestAvailMiB / 1024));
          vm.usedMemoryGb = Number(usedGiB.toFixed(2));
        } else if (demandMiB !== null && vm.memoryGb > 0) {
          const clampedGiB = Math.max(0, Math.min(vm.memoryGb, demandMiB / 1024));
          vm.usedMemoryGb = Number(clampedGiB.toFixed(2));
        }
        if (vm.memoryGb > 0 && (guestAvailMiB !== null || demandMiB !== null)) {
          const mp = Math.min(100, Math.max(0, Math.round((vm.usedMemoryGb / vm.memoryGb) * 100)));
          vm.telemetry.memHistory = pushSeries(vm.telemetry.memHistory, mp);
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
                if (Number.isFinite(nextBytes) && nextBytes >= 0 && nextBytes !== targetDisk.fileSizeBytes) {
                  const formatted = formatBytesCompact(nextBytes);
                  targetDisk.fileSizeBytes = nextBytes;
                  targetDisk.fileSizeText = formatted;
                  targetDisk.sizeText = formatted;
                }
              }
              if (isValidSample(readEntry)) {
                const readBps = Number(readEntry.value || 0);
                targetDisk.readRate = formatRateBytes(readBps);
                targetDisk.readPts = pushSeries(targetDisk.readPts, Math.min(100, Math.round(readBps / (512 * 1024))));
              }
              if (isValidSample(writeEntry)) {
                const writeBps = Number(writeEntry.value || 0);
                targetDisk.writeRate = formatRateBytes(writeBps);
                targetDisk.writePts = pushSeries(targetDisk.writePts, Math.min(100, Math.round(writeBps / (512 * 1024))));
              }
            }
          });
        }

        const netRows = vmMetrics.network?.collections?.NetworkAdapters?.rows;
        if (Array.isArray(netRows) && Array.isArray(vm.adapters)) {
          netRows.forEach((row, idx) => {
            const nVals = row.values || {};
            const sendEntry = Object.entries(nVals).find(([k]) => k.toLowerCase().includes('sendbytes'))?.[1];
            const recvEntry = Object.entries(nVals).find(([k]) => k.toLowerCase().includes('receivebytes'))?.[1];
            const macVal = String(Object.entries(nVals).find(([k]) => k.toLowerCase().includes('macaddress'))?.[1]?.value || '');
            const reportedId = Object.entries(nVals).find(([k]) => k.toLowerCase().endsWith('deviceid'))?.[1]?.value;
            const deviceId = networkId(reportedId || row.key);
            const matchingMac = vm.adapters.filter(a => macVal && a.mac.replace(/[^a-f0-9]/gi, '').toLowerCase() === macVal.replace(/[^a-f0-9]/gi, '').toLowerCase());
            const adapter = vm.adapters.find(a => a.deviceId === deviceId) || (!reportedId && matchingMac.length === 1 ? matchingMac[0] : null);
            if (adapter) {
              for (const [direction, alias, entry] of [['send', 'tx', sendEntry], ['recv', 'rx', recvEntry]]) {
                const value = isValidSample(entry) ? entry.value : null;
                adapter[direction + 'Rate'] = adapter[alias + 'Rate'] = value == null ? '--' : formatBitRate(value);
                adapter[direction + 'Pts'] = appendNetworkPoint(adapter[direction + 'Pts'], value == null ? null : value * 8 / 1e6);
              }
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
        const gpuVals = vmMetrics.gpu?.values || {};
        const pickGpuVal = (keySuffix) =>
          Object.entries(gpuVals).find(([k]) => k.toLowerCase() === `gpuperformance.${keySuffix}`)?.[1] ||
          Object.entries(gpuVals).find(([k]) => k.toLowerCase().endsWith(keySuffix))?.[1];
        const g3dEntry = pickGpuVal('gpu3d');
        const gCopyEntry = pickGpuVal('gpucopy');
        const gEncEntry = pickGpuVal('gpuencode');
        const gDecEntry = pickGpuVal('gpudecode');
        const gCompEntry = pickGpuVal('gpucompute');
        const gDedMemEntry = pickGpuVal('dedicatedmemoryusedbytes');
        const gSharedMemEntry = pickGpuVal('sharedmemoryusedbytes');
        if (isValidSample(g3dEntry) || isValidSample(gCopyEntry) || isValidSample(gEncEntry) || isValidSample(gDecEntry) || isValidSample(gCompEntry)) {
          const g3d = isValidSample(g3dEntry) ? Math.round(Math.max(0, Math.min(100, g3dEntry.value))) : vm.telemetry.gpu3dPct;
          const gCopy = isValidSample(gCopyEntry) ? Math.round(Math.max(0, Math.min(100, gCopyEntry.value))) : vm.telemetry.gpuCopyPct;
          const gEnc = isValidSample(gEncEntry) ? Math.round(Math.max(0, Math.min(100, gEncEntry.value))) : vm.telemetry.gpuEncPct;
          const gDec = isValidSample(gDecEntry) ? Math.round(Math.max(0, Math.min(100, gDecEntry.value))) : vm.telemetry.gpuDecPct;
          const gComp = isValidSample(gCompEntry) ? Math.round(Math.max(0, Math.min(100, gCompEntry.value))) : (vm.telemetry.gpuComputePct || 0);
          vm.telemetry.gpu3dPct = g3d;
          vm.telemetry.gpuCopyPct = gCopy;
          vm.telemetry.gpuEncPct = gEnc;
          vm.telemetry.gpuDecPct = gDec;
          vm.telemetry.gpuComputePct = gComp;
          vm.telemetry.gpu3dHistory = pushSeries(vm.telemetry.gpu3dHistory, g3d);
          vm.telemetry.gpuCopyHistory = pushSeries(vm.telemetry.gpuCopyHistory, gCopy);
          vm.telemetry.gpuEncHistory = pushSeries(vm.telemetry.gpuEncHistory, gEnc);
          vm.telemetry.gpuDecHistory = pushSeries(vm.telemetry.gpuDecHistory, gDec);
          vm.telemetry.gpuComputeHistory = pushSeries(vm.telemetry.gpuComputeHistory || [0, 0, 0, 0, 0, 0, 0], gComp);
          vm.telemetry.gpuHistory = vm.telemetry.gpu3dHistory;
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
      closeTelemetrySocket();
      return;
    }

    const wantHost = Boolean(host) && hasToolset('host');
    const cleanVmIds = hasToolset('vm')
      ? Array.from(new Set(vmIds.map((x) => String(x || '').trim()).filter((x) => /^[0-9a-f-]{36}$/i.test(x)))).slice(0, 256)
      : [];

    if (!wantHost && cleanVmIds.length === 0) {
      closeTelemetrySocket();
      return;
    }

    const metrics = wantHost
      ? ['cpu', 'memory', 'disk', 'network', 'gpu', 'hostThreads']
      : ['cpu', 'memory', 'disk', 'network', 'gpu'];
    const subMsg = { type: 'subscribe', host: wantHost, vmIds: cleanVmIds, metrics, intervalMs: 1000 };
    const nextKey = JSON.stringify(subMsg);

    if (adapterState.telemetrySocket && adapterState.telemetrySocket.readyState === 1) {
      if (adapterState.telemetryKey === nextKey) return;
      adapterState.telemetryKey = nextKey;
      adapterState.telemetrySocket.send(nextKey);
      return;
    }

    closeTelemetrySocket();
    try {
      const sock = await client.openWebSocket('telemetry');
      if (adapterState.mode !== 'live') {
        sock.close();
        return;
      }
      adapterState.telemetrySocket = sock;
      adapterState.telemetryKey = nextKey;
      sock.addEventListener('open', () => {
        if (adapterState.mode === 'live' && sock.readyState === 1) {
          sock.send(nextKey);
        }
      });
      sock.addEventListener('message', (ev) => {
        if (typeof ev.data !== 'string') return;
        try {
          applyTelemetryPacket(JSON.parse(ev.data));
        } catch {}
      });
      sock.addEventListener('close', () => {
        if (adapterState.telemetrySocket === sock) {
          adapterState.telemetrySocket = null;
          adapterState.telemetryKey = '';
          if (adapterState.mode === 'live' && client.isConnected) {
            adapterState.telemetryRetryTimer = setTimeout(() => {
              syncTelemetrySubscription({ host: wantHost, vmIds: cleanVmIds }).catch(() => {});
            }, 3000);
          }
        }
      });
    } catch {}
  }

  async function probeServer(url) {
    adapterState.serverUrl = String(url || '').trim();
    adapterState.lastError = '';
    adapterState.lastProbeResult = null;
    try {
      const health = await client.probeHealth(adapterState.serverUrl);
      adapterState.lastProbeResult = {
        ok: true,
        version: pickField(health, 'version') || '未知版本',
        authRequired: Boolean(pickField(health, 'authRequired'))
      };
      emitStateChange();
      return adapterState.lastProbeResult;
    } catch (err) {
      adapterState.lastProbeResult = { ok: false, error: err.message };
      adapterState.lastError = err.message;
      emitStateChange();
      throw err;
    }
  }

  async function connectToServer({ url, password = '', rootToken = '', rememberSession = false, useStoredSession = true } = {}) {
    closeTelemetrySocket();
    adapterState.serverUrl = String(url || adapterState.serverUrl || '').trim();
    adapterState.rememberSession = Boolean(rememberSession);
    adapterState.status = 'connecting';
    adapterState.lastError = '';
    emitStateChange();

    try {
      const session = await client.connect({
        url: adapterState.serverUrl,
        password,
        rootToken,
        rememberSession,
        useStoredSession
      });
      rememberProfile(session.url);
      adapterState.mode = 'live';
      adapterState.status = 'connected';
      adapterState.serverInfo = session.info;
      adapterState.lastConnectedAt = new Date().toLocaleTimeString('zh-CN', { hour12: false });
      adapterState.lastProbeResult = {
        ok: true,
        version: session.health?.version || session.info?.version || '',
        authRequired: Boolean(session.health?.authRequired)
      };

      await refreshVmList();
      await refreshHostSnapshot();
      if (livePollTimer) {
        clearInterval(livePollTimer);
        livePollTimer = null;
      }
      livePollTimer = setInterval(() => {
        if (adapterState.mode === 'live' && client.isConnected) {
          void refreshVmList();
          pollNetworkInventory();
        }
      }, 4000);
      emitStateChange();
      hooks.onModeSwitched?.('live');
      return session;
    } catch (err) {
      if (livePollTimer) {
        clearInterval(livePollTimer);
        livePollTimer = null;
      }
      adapterState.mode = 'demo';
      adapterState.status = 'error';
      adapterState.serverInfo = null;
      adapterState.lastError = err.message || '连接 ExHyperV.Server 失败';
      emitStateChange();
      throw err;
    }
  }

  function handleUnauthorizedSession(err) {
    if (adapterState.mode !== 'live' && adapterState.status !== 'connected') return;
    if (livePollTimer) {
      clearInterval(livePollTimer);
      livePollTimer = null;
    }
    networkPollGeneration++;
    closeTelemetrySocket();
    adapterState.vmQueryHandle = null;
    adapterState.vmGpuHandle = null;
    clearAllScopeHandles();
    if (adapterState.serverUrl) {
      client.clearStoredSession(adapterState.serverUrl);
    }
    adapterState.mode = 'demo';
    adapterState.status = 'error';
    adapterState.serverInfo = null;
    adapterState.lastError = err?.message || '访问口令或令牌无效，或会话已过期';
    adapterState.liveHostSnapshot = null;
    adapterState.liveVms = [];
    adapterState.vmDetailsByVm = {};
    adapterState.secureBootTemplates = null;
    inflightVmDetails.clear();
    emitStateChange({ authExpired: true });
    hooks.onModeSwitched?.('demo', { reason: 'unauthorized', error: adapterState.lastError });
  }

  async function switchToDemoMode() {
    adapterState.mode = 'demo';
    adapterState.status = 'demo';
    networkPollGeneration++;
    if (livePollTimer) {
      clearInterval(livePollTimer);
      livePollTimer = null;
    }
    closeTelemetrySocket();
    const pendingInflight = [inflightVmPoll, networkPoll, ...inflightVmDetails.values()].filter(Boolean);
    if (pendingInflight.length > 0) {
      await Promise.race([
        Promise.allSettled(pendingInflight),
        new Promise((resolve) => setTimeout(resolve, 1500))
      ]);
    }
    adapterState.vmQueryHandle = null;
    adapterState.vmGpuHandle = null;
    clearAllScopeHandles();
    await client.disconnect();
    adapterState.serverInfo = null;
    adapterState.lastError = '';
    adapterState.liveHostSnapshot = null;
    adapterState.liveVms = [];
    adapterState.vmDetailsByVm = {};
    adapterState.secureBootTemplates = null;
    inflightVmDetails.clear();
    emitStateChange();
    hooks.onModeSwitched?.('demo');
  }

  async function executeVmPower(vmId, actionName) {
    const mapAction = {
      start: 'Start',
      stop: 'Stop',
      shutdown: 'Stop',
      turnoff: 'TurnOff',
      restart: 'Restart',
      save: 'Save',
      pause: 'Suspend',
      suspend: 'Suspend'
    };
    const action = mapAction[String(actionName || '').toLowerCase()] || actionName;
    await client.call(
      'M:ExHyperV.Services.VmPowerService.ExecuteControlActionAsync(System.Guid,ExHyperV.Models.VmPowerAction)',
      { vmId, action }
    );
    await refreshVmList();
  }

  async function setVmOsType(vmId, osType) {
    await client.call(
      'M:ExHyperV.Services.VmMetadataService.SetOperatingSystemTypeAsync(System.Guid,System.String)',
      { vmId, osType }
    );
    await refreshVmList();
  }

  async function executeHostAction(action, payload = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) return false;
    switch (action) {
      case 'scheduler':
        await client.call('M:ExHyperV.Services.HyperVSchedulerService.SetSchedulerTypeAsync(ExHyperV.Services.HyperVSchedulerType)', {
          type: payload.type
        });
        break;
      case 'defaultUnifiedVmPath':
        await client.call('M:ExHyperV.Services.HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync(System.String)', {
          path: payload.path
        });
        await client.call('M:ExHyperV.Services.HostDiskService.SetDefaultVirtualHardDiskPathAsync(System.String)', {
          path: payload.path
        });
        break;
      case 'defaultVmPath':
        await client.call('M:ExHyperV.Services.HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync(System.String)', {
          path: payload.path
        });
        break;
      case 'defaultVhdPath':
        await client.call('M:ExHyperV.Services.HostDiskService.SetDefaultVirtualHardDiskPathAsync(System.String)', {
          path: payload.path
        });
        break;
      case 'enhancedSession':
        await client.call('M:ExHyperV.Services.HostConsoleService.SetEnhancedSessionModeEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'numaSpanning':
        await client.call('M:ExHyperV.Services.HyperVNumaService.SetNumaSpanningEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'volumeAutoMount':
        await client.call('M:ExHyperV.Services.HostVolumeAutoMountService.SetEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'pciePolicyUnlocked':
        await client.call('M:ExHyperV.Services.HostGpuService.SetAssignmentRestrictionsRelaxed(System.Boolean)', {
          relaxed: Boolean(payload.enabled)
        });
        break;
      case 'nativeNvme':
        await client.call('M:ExHyperV.Services.HostNvmeService.SetNativeNvmeEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'serverProductTypeSpoof':
        await client.call('M:ExHyperV.Services.HostProductTypeService.ApplySwitch(System.Boolean)', {
          toServer: Boolean(payload.enabled)
        });
        break;
      case 'openHclFirmware': {
        const res = await client.call('M:ExHyperV.Services.HostOpenHclService.SetFirmwareLoadFromFileEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        if (res && typeof res === 'object' && pickField(res, 'Item1', 'item1') === false) {
          throw new Error(pickField(res, 'Item2', 'item2') || '设置 OpenHCL 固件加载策略失败');
        }
        break;
      }
      case 'refreshNetwork':
        break;
      case 'macRange':
        await client.call('M:ExHyperV.Services.HostNetworkService.SetDynamicMacAddressRangeAsync(System.String,System.String)', {
          minimum: payload.minMac,
          maximum: payload.maxMac
        });
        break;
      case 'createSwitch': {
        const modeMap = { Bridge: 'Bridge', External: 'Bridge', NAT: 'NAT', Internal: 'NAT', Isolated: 'Isolated', Private: 'Isolated' };
        const nicObj = payload.upstream || adapterState.liveHostSnapshot?.nics?.find((n) => n.id === payload.upstreamId);
        const upstreamArg = rawArg(nicObj) || null;
        await withPinnedHandles(upstreamArg, () =>
          client.call(
            'M:ExHyperV.Services.HyperVSwitchService.CreateSwitchAsync(System.String,ExHyperV.Models.SwitchMode,ExHyperV.Models.SwitchUpstreamAdapter)',
            { name: payload.name, mode: modeMap[payload.mode] || payload.mode || 'Isolated', upstream: upstreamArg }
          )
        );
        break;
      }
      case 'updateSwitch': {
        if (payload.nameChanged && payload.name) {
          await client.call(
            'M:ExHyperV.Services.HyperVSwitchService.RenameSwitchAsync(System.Guid,System.String)',
            { switchId: payload.id, newName: payload.name }
          );
        }
        if (payload.configChanged) {
          const modeMap = { Bridge: 'Bridge', External: 'Bridge', NAT: 'NAT', Internal: 'NAT', Isolated: 'Isolated', Private: 'Isolated' };
          const nicObj = payload.upstream || adapterState.liveHostSnapshot?.nics?.find((n) => n.id === payload.upstreamId);
          const upstreamArg = rawArg(nicObj) || null;
          await withPinnedHandles(upstreamArg, () =>
            client.call(
              'M:ExHyperV.Services.HyperVSwitchService.UpdateSwitchConfigurationAsync(System.Guid,ExHyperV.Models.SwitchMode,ExHyperV.Models.SwitchUpstreamAdapter,System.Boolean)',
              {
                switchId: payload.id,
                mode: modeMap[payload.mode] || payload.mode || 'Isolated',
                upstream: upstreamArg,
                allowManagementOS: Boolean(payload.allowManagementOs)
              }
            )
          );
        }
        break;
      }
      case 'deleteSwitch':
        await client.call(
          'M:ExHyperV.Services.HyperVSwitchService.DeleteSwitchAsync(System.Guid)',
          { switchId: payload.id }
        );
        break;
      case 'cpuGroupCap':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetCpuCapAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, cpuCap: Number(payload.value || 0), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'cpuGroupWeight':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetRelativeWeightAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, weight: Number(payload.value || 100), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'cpuGroupPriority':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetPriorityAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, priority: Number(payload.value || 0), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'cpuGroupIdleReserve':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetIdleProcessorReserveAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, count: Number(payload.value || 0), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'toggleHyperV':
        await client.call('M:ExHyperV.Services.HyperVHostService.SetHyperVEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      default:
        return false;
    }
    networkPollGeneration++;
    await refreshHostSnapshot();
    return true;
  }

  const READONLY_SETTINGS_META_KEYS = new Set([
    '$type',
    '$handle',
    'SupportedCapabilities',
    'supportedCapabilities',
    'SupportsBackingPageSize',
    'supportsBackingPageSize'
  ]);

  function sanitizeSettingsPayload(base, overrides = {}) {
    const out = {};
    for (const [k, v] of Object.entries(base || {})) {
      if (!READONLY_SETTINGS_META_KEYS.has(k) && v !== undefined) {
        out[k] = v;
      }
    }
    for (const [k, v] of Object.entries(overrides || {})) {
      if (!READONLY_SETTINGS_META_KEYS.has(k) && v !== undefined) {
        out[k] = v;
      }
    }
    return out;
  }

  async function saveProcessorSettings(vmId, values = {}, changedProperties = []) {
    if (!changedProperties || changedProperties.length === 0) return;
    const base = adapterState.vmDetailsByVm[vmId]?.procRaw || {};
    const overrides = {};
    for (const k of changedProperties) {
      if (k === 'Reservation' || k === 'Limit') {
        overrides[k] = Math.round(Number(values[k] ?? 0) * 1000);
      } else {
        overrides[k] = values[k];
      }
    }
    const payload = sanitizeSettingsPayload(base, overrides);
    await client.call(
      'M:ExHyperV.Services.VmProcessorService.SetVmProcessorAsync(System.Guid,ExHyperV.Models.VmProcessorSettings,System.Collections.Generic.IReadOnlyCollection{System.String})',
      { vmId, newSettings: payload, changedProperties }
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  async function saveProcessorCount(vmId, rawSettings, nextCount) {
    await saveProcessorSettings(vmId, { Count: Number(nextCount) }, ['Count']);
  }

  async function saveCpuAffinity(vmId, coreIndices = []) {
    const res = await client.call(
      'M:ExHyperV.Services.CpuAffinityService.SaveAsync(System.Guid,System.Collections.Generic.List{System.Int32})',
      { vmId, coreIndices: (coreIndices || []).map((n) => Number(n)) }
    );
    const status = pickField(res, 'Status', 'status');
    if (status === 'Failed' || status === 2) {
      throw new Error(pickField(res, 'Error', 'error', 'CleanupError', 'cleanupError') || '保存核心绑定失败');
    }
    await loadVmDetails(vmId, true);
    return res;
  }

  async function saveMemorySettings(vmId, values = {}, changedProperties = []) {
    if (!changedProperties || changedProperties.length === 0) return;
    const base = adapterState.vmDetailsByVm[vmId]?.memRaw || {};
    const payload = sanitizeSettingsPayload(base, values);
    await client.call(
      'M:ExHyperV.Services.VmMemoryService.SetVmMemorySettingsAsync(System.Guid,ExHyperV.Models.VmMemorySettings,System.Collections.Generic.IReadOnlyCollection{System.String})',
      { vmId, newSettings: payload, changedProperties }
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  const KNOWN_SB_TEMPLATE_GUIDS = {
    'Microsoft Windows': '1734c6e8-3154-4dda-ba5f-a874cc483422',
    'Microsoft UEFI 证书颁发机构': '272e7447-90a4-4563-a4b9-8e4ab00526ce',
    '受防护的开源 VM': '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3'
  };

  async function saveSecuritySetting(vmId, key, value) {
    if (key === 'secureBoot') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetSecureBootAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'secureBootTemplate') {
      const templates = adapterState.secureBootTemplates || [];
      let templateId = KNOWN_SB_TEMPLATE_GUIDS[value] || '';
      if (!templateId) {
        const hit = templates.find((t) => String(t.Name ?? t.name ?? '') === value);
        templateId = hit ? String(hit.Id ?? hit.id ?? '') : '';
      }
      if (!templateId) throw new Error('未能解析安全启动模板 GUID');
      await client.call('M:ExHyperV.Services.VmSecurityService.SetSecureBootTemplateAsync(System.Guid,System.Guid)', {
        vmId,
        templateId
      });
    } else if (key === 'encryptState') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetEncryptionAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'shielding') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetShieldingAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'tpmEnabled') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetTpmAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    }
    await loadVmDetails(vmId, true);
  }

  async function savePowerSetting(vmId, key, enabled) {
    if (key === 'hibernation') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetHibernationEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'turnOffOnRestart') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetTurnOffOnGuestRestartAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'batteryPassthrough') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetBatteryEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    }
    await loadVmDetails(vmId, true);
  }

  async function saveConsoleSetting(vmId, key, val) {
    if (key === 'consoleSupport') {
      await client.call('M:ExHyperV.Services.VmConsoleSupportService.SetConsoleSupportAsync(System.Guid,System.Boolean)', {
        vmId,
        enable: Boolean(val)
      });
    } else if (key === 'lockOnDisconnect') {
      await client.call('M:ExHyperV.Services.VmConsoleSupportService.SetLockOnDisconnectAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(val)
      });
    } else if (key === 'enhancedFeatures') {
      await client.call(
        'M:ExHyperV.Services.VmConsoleSupportService.SetEnhancedFeaturesAsync(System.Guid,System.Boolean,System.Boolean,System.Boolean)',
        {
          vmId,
          clipboard: val?.clipboard !== false,
          audioOutput: val?.audioOutput !== false,
          audioInput: val?.audioInput !== false
        }
      );
    } else if (key === 'resolution') {
      const m = String(val || '').match(/^(\d+)\s*[xX×]\s*(\d+)$/);
      if (m) {
        await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
          vmId,
          resolutionType: 3,
          width: Number(m[1]),
          height: Number(m[2])
        });
      } else {
        await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
          vmId,
          resolutionType: 4,
          width: 0,
          height: 0
        });
      }
    }
    await loadVmDetails(vmId, true);
  }

  async function saveCompatSetting(vmId, key, enabled) {
    if (key === 'fullScsi') {
      await client.call('M:ExHyperV.Services.VmStorageService.SetFullScsiCommandSetEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'bootVpci') {
      await client.call('M:ExHyperV.Services.VmPcieService.SetBootPciExpressAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'numLock') {
      await client.call('M:ExHyperV.Services.VmBootService.SetBootNumLockAsync(System.Guid,System.Boolean)', {
        vmId,
        enable: Boolean(enabled)
      });
    }
    await loadVmDetails(vmId, true);
  }

  async function saveSerialPort(vmId, portNumber, pipePath, debuggerMode) {
    await client.call(
      'M:ExHyperV.Services.VmSerialPortService.SetPortSettingsAsync(System.Guid,System.Int32,System.String,System.Nullable{System.Boolean})',
      { vmId, portNumber: Number(portNumber), pipePath: pipePath || '', debuggerMode }
    );
    await loadVmDetails(vmId, true);
  }

  async function executeCheckpointAction(vmId, action, payload = {}) {
    if (action === 'create') {
      await client.call('M:ExHyperV.Services.VmCheckpointService.CreateSnapshotAsync(System.Guid)', { vmId });
    } else if (action === 'setEnabled') {
      await client.call('M:ExHyperV.Services.VmCheckpointService.SetCheckpointsEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(payload.enabled)
      });
    } else if (action === 'restore' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      const nodes = (adapterState.vmDetailsByVm[vmId]?.checkpointNodes || [])
        .filter((n) => n && n.id !== 'CURRENT_STATE')
        .map((n) => rawArg(n))
        .filter(Boolean);
      await withPinnedHandles({ node: nodeArg, nodes }, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.ApplySnapshotAsync(ExHyperV.Models.CheckpointNode,System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Models.CheckpointNode})',
          { node: nodeArg, vmId, nodes }
        )
      );
    } else if (action === 'rename' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.RenameSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode,System.String)',
          { vmId, node: nodeArg, newName: payload.newName || '' }
        )
      );
    } else if (action === 'delete' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.DeleteSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg }
        )
      );
    } else if (action === 'merge' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.MergeSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg }
        )
      );
    } else if (action === 'mountDisk' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.MountHistoricalDiskAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, targetNode: nodeArg }
        )
      );
    } else if (action === 'dismountDisk' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.DismountHistoricalDiskAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg }
        )
      );
    }
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  async function removeVmGpu(vmId, gpuAssignmentRaw) {
    const assignmentArg = rawArg(gpuAssignmentRaw);
    await withPinnedHandles(assignmentArg, () =>
      callWithVmGpuHandle(
        'M:ExHyperV.Services.VmGpuService.RemoveGpuPartitionAsync(System.Guid,ExHyperV.Models.VmGpuAssignment)',
        { vmId, assignment: assignmentArg }
      )
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true), refreshHostSnapshot()]);
  }

  function mapBootKindGlyph(kind) {
    const k = String(kind ?? '').toLowerCase();
    if (k === 'opticaldrive' || k === '2') return '\uE958';
    if (k === 'harddisk' || k === 'floppy' || k === '3' || k === '1') return '\uEDA2';
    if (k === 'network' || k === '4') return '\uE774';
    return '\uE74C';
  }

  function mapCheckpointNodes(rawList) {
    const arr = Array.isArray(rawList) ? rawList : [];
    const mapped = arr.map((n, idx) => {
      const rawType = String(pickField(n, 'NodeType', 'nodeType') || 'Snapshot');
      const isCurrent = Boolean(pickField(n, 'IsCurrent', 'isCurrent'));
      const rawDate = String(pickField(n, 'CreatedDate', 'createdDate') || '');
      const dateMatch = rawDate.match(/^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2}:\d{2})/);
      const dateStr = dateMatch ? `${dateMatch[1]} ${dateMatch[2]}` : rawDate.slice(0, 19).replace('T', ' ');
      const vhdPath = String(pickField(n, 'VhdPath', 'vhdPath') || '');
      return {
        id: String(pickField(n, 'Id', 'id') || `cp-${idx}`),
        parentId: pickField(n, 'ParentId', 'parentId') || null,
        name: String(pickField(n, 'Name', 'name') || '快照'),
        date: dateStr,
        type: rawType === 'Origin' ? 'Origin' : rawType === 'Current' ? 'Current' : 'Snapshot',
        isCurrent,
        historicalDisk: Boolean(pickField(n, 'IsHistoricalDiskMounted', 'isHistoricalDiskMounted')),
        diskName: vhdPath ? vhdPath.split(/[\\/]/).pop() : '',
        vhdPath,
        note: vhdPath || '',
        _raw: n
      };
    });
    if (mapped.length > 0 && !mapped.some((m) => m.type === 'Current')) {
      const activeLeaf = mapped.find((m) => m.isCurrent) || mapped[mapped.length - 1];
      mapped.push({
        id: 'CURRENT_STATE',
        parentId: activeLeaf?.id || null,
        name: '当前运行状态',
        date: '现在',
        type: 'Current',
        isCurrent: true,
        historicalDisk: false,
        note: ''
      });
    }
    return mapped;
  }

  async function loadVmDetails(vmId, force = false) {
    if (!vmId || adapterState.mode !== 'live' || !client.isConnected || !hasToolset('vm')) return null;
    if (!force && adapterState.vmDetailsByVm[vmId]) {
      return adapterState.vmDetailsByVm[vmId];
    }
    if (!force && inflightVmDetails.has(vmId)) {
      return inflightVmDetails.get(vmId);
    }
    while (inflightVmDetails.has(vmId)) {
      await inflightVmDetails.get(vmId).catch(() => {});
    }

    const reqPromise = (async () => {
      const args = { vmId };
      const [
        storageRes,
        bootRes,
        numLockRes,
        cpRes,
        cpEnabledRes,
        procRes,
        memRes,
        affinityRes,
        netAdaptersRes,
        secRes,
        vtpmRes,
        serialRes,
        consoleRes,
        consoleSupportRes,
        consoleFeaturesRes,
        displayRes,
        batteryRes,
        pcieRes,
        gpuAssignsRes,
        sbTemplates,
        queryFieldVals
      ] = await Promise.all([
        safeCall('M:ExHyperV.Services.VmStorageService.GetVmStorageItemsAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmBootService.GetBootOrderAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmBootService.GetBootNumLockAsync(System.Guid)', args, false),
        safeCall('M:ExHyperV.Services.VmCheckpointService.GetCheckpointNodesAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmCheckpointService.GetCheckpointsEnabledAsync(System.Guid)', args, true),
        safeCall('M:ExHyperV.Services.VmProcessorService.GetVmProcessorAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmMemoryService.GetVmMemorySettingsAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.CpuAffinityService.ReadStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmNetworkService.GetNetworkAdaptersAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmSecurityService.GetSecuritySettingsAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmSecurityService.GetVtpmStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmSerialPortService.GetSerialPortsAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmConsoleSupportService.GetConsoleStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmConsoleSupportService.IsConsoleSupportEnabledAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmConsoleSupportService.GetEnhancedFeaturesAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmDisplaySettingsService.GetResolutionAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmPowerService.GetBatteryStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmPcieService.GetSettingsAsync(System.Guid)', args, null),
        hasToolset('devices')
          ? callWithVmGpuHandle(
              'M:ExHyperV.Services.VmGpuService.GetVmGpuAssignmentsAsync(System.Guid)',
              args
            ).catch(() => null)
          : Promise.resolve(null),
        adapterState.secureBootTemplates
          ? Promise.resolve(adapterState.secureBootTemplates)
          : safeCall('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, []),
        readVmQueryFieldValues(vmId)
      ]);
      if (adapterState.mode !== 'live' || !client.isConnected) return null;
      replaceScopeHandles(`vmDetail:${vmId}`, { storageRes, bootRes, cpRes, netAdaptersRes, pcieRes, gpuAssignsRes });
      if (!adapterState.secureBootTemplates && Array.isArray(sbTemplates) && sbTemplates.length > 0) {
        adapterState.secureBootTemplates = sbTemplates;
      }

      const storageRaw = Array.isArray(storageRes) ? storageRes : [];
      const vm = adapterState.liveVms.find((v) => v.id === vmId);
      const rawDiskStats = Array.isArray(pickField(vm?._raw, 'Disks', 'disks')) ? pickField(vm._raw, 'Disks', 'disks') : [];
      const prevDisks = Array.isArray(vm?.disks) ? vm.disks : [];
      const pairs =
        storageRaw.length > 0
          ? storageRaw.map((st, idx) => mapStorageAttachmentPair(st, idx, rawDiskStats, prevDisks[idx]))
          : rawDiskStats.map((stat, idx) => mapFallbackDiskPair(stat, idx, prevDisks[idx]));

      const disks = pairs.map((p) => p.diskView);
      const storageItems = pairs.map((p) => p.storageItem);

      const bootRaw = Array.isArray(bootRes) ? bootRes : [];
      const seenBootKeys = new Map();
      const bootEntries = bootRaw.map((b, idx) => {
        const kind = String(pickField(b, 'Kind', 'kind') || 'FirmwareFile');
        const name = String(pickField(b, 'Name', 'name') || `引导项 ${idx + 1}`);
        const description = String(pickField(b, 'Description', 'description') || '');
        const key = `${kind}|${name}|${description}`;
        const occ = seenBootKeys.get(key) || 0;
        seenBootKeys.set(key, occ + 1);
        return {
          id: `boot-${vmId}-${encodeURIComponent(key)}-${occ}`,
          name,
          description,
          kind,
          glyph: mapBootKindGlyph(kind),
          _raw: b
        };
      });

      const checkpointNodes = mapCheckpointNodes(cpRes);
      const procValues = pickField(procRes, 'Values', 'values') || procRes || null;
      const memValues = pickField(memRes, 'Values', 'values') || memRes || null;
      const procStates = pickField(procRes, 'States', 'states') || null;
      const memStates = pickField(memRes, 'States', 'states') || null;
      const networkAdapters = mapVmAdapters(netAdaptersRes, vm?.adapters || []);

      const serialPorts = (Array.isArray(serialRes) ? serialRes : []).map((p, idx) => ({
        portNumber: Number(pickField(p, 'PortNumber', 'portNumber') || idx + 1),
        name: String(pickField(p, 'Name', 'name') || `COM ${idx + 1}`),
        pipePath: String(pickField(p, 'PipePath', 'pipePath') || ''),
        debuggerMode: Boolean(pickField(p, 'DebuggerMode', 'debuggerMode')),
        debuggerModeAvailable: Boolean(pickField(p, 'DebuggerModeAvailable', 'debuggerModeAvailable')),
        isConnected: Boolean(pickField(p, 'IsConnected', 'isConnected')),
        _raw: p
      }));

      const pcieDevs = (Array.isArray(pickField(pcieRes, 'Devices', 'devices')) ? pickField(pcieRes, 'Devices', 'devices') : []).map((d, idx) => ({
        id: String(pickField(d, 'DeviceInstanceId', 'deviceInstanceId') || `pcie-${idx}`),
        name: String(pickField(d, 'Name', 'name') || 'PCIe 设备'),
        classType: String(pickField(d, 'ClassType', 'classType') || ''),
        vendor: String(pickField(d, 'Vendor', 'vendor') || ''),
        includedDevices: (Array.isArray(pickField(d, 'IncludedDevices', 'includedDevices')) ? pickField(d, 'IncludedDevices', 'includedDevices') : [])
          .map((item) => ({
            name: String(pickField(item, 'Name', 'name') || '').trim(),
            classType: String(pickField(item, 'ClassType', 'classType') || '').trim()
          }))
          .filter((item) => item.name.length > 0),
        instanceId: String(pickField(d, 'DeviceInstanceId', 'deviceInstanceId') || ''),
        path: String(pickField(d, 'Path', 'path') || ''),
        guestMode: String(pickField(d, 'GuestMode', 'guestMode') ?? '0'),
        expanded: false,
        _raw: d
      }));

      const prevDetailGpus = adapterState.vmDetailsByVm[vmId]?.gpus;
      const gpus = Array.isArray(gpuAssignsRes)
        ? mapVmGpuAssignments(gpuAssignsRes)
        : Array.isArray(prevDetailGpus)
          ? prevDetailGpus
          : Array.isArray(vm?.gpus)
            ? vm.gpus
            : [];

      const detail = {
        vmId,
        gpus,
        storageRaw,
        disks,
        storageItems,
        bootEntries,
        numLock: Boolean(numLockRes),
        checkpointNodes,
        checkpointsEnabled: cpEnabledRes !== false,
        procRaw: procValues,
        procStates,
        memRaw: memValues,
        memStates,
        affinityState: affinityRes || null,
        networkAdapters,
        sec: secRes || null,
        vtpm: vtpmRes || null,
        serialPorts,
        consoleState: consoleRes || null,
        consoleSupportEnabled: consoleSupportRes,
        consoleFeatures: consoleFeaturesRes || { clipboard: true, audioOutput: true, audioInput: true },
        displayResolution: displayRes || null,
        battery: batteryRes || null,
        pcie: pcieRes || null,
        pcieDevices: pcieDevs,
        secureBootTemplates: adapterState.secureBootTemplates || sbTemplates || [],
        allowFullScsiCommandSet: queryFieldVals['StorageGlobal.AllowFullScsiCommandSet'],
        enableHibernation: queryFieldVals['PowerBattery.EnableHibernation'],
        turnOffOnGuestRestart: queryFieldVals['PowerBattery.TurnOffOnGuestRestart'],
        lockOnDisconnect: queryFieldVals['Console.LockOnDisconnect'],
        configurationFilePath: String(queryFieldVals['Identity.ConfigurationFilePath'] || ''),
        guestStateFilePath: String(queryFieldVals['Identity.GuestStateFilePath'] || ''),
        runtimeStateFilePath: String(queryFieldVals['Identity.RuntimeStateFilePath'] || '')
      };

      adapterState.vmDetailsByVm[vmId] = detail;
      if (vm) {
        if (detail.configurationFilePath) vm.configPath = detail.configurationFilePath;
        if (detail.guestStateFilePath) vm.guestStatePath = detail.guestStateFilePath;
        if (detail.runtimeStateFilePath) vm.runtimeStatePath = detail.runtimeStateFilePath;
        vm.disks = disks;
        vm.storageItems = storageItems;
        if (Array.isArray(gpuAssignsRes)) {
          vm.gpus = gpus;
          vm.gpuText = gpus[0]?.title || '';
          updateHostGpuAssignments(adapterState.liveHostSnapshot?.gpus, adapterState.liveVms);
        }
        if (Array.isArray(netAdaptersRes)) {
          vm.adapters = networkAdapters;
          updateSwitchEndpoints(adapterState.liveHostSnapshot?.switches, adapterState.liveVms);
        }
        if (procValues) vm.processorRaw = procValues;
        if (memValues) vm.memoryRaw = memValues;
        const diskSpecs = disks.slice(0, 3).map((d) => d.capacityText).filter((t) => t && t !== '--');
        const memLabel = vm.memoryGb > 0 && vm.memoryGb < 1 ? formatBytesCompact(vm.memoryGb * 1024 ** 3) : `${vm.memoryGb.toFixed(vm.memoryGb % 1 === 0 ? 0 : 1)} GB`;
  const parts = [`${vm.cores} 核`, memLabel];
        if (diskSpecs.length > 0) parts.push(diskSpecs.join(' + '));
        vm.configText = parts.join(' / ');
      }
      hooks.onVmDetailsUpdated?.(vmId, detail);
      return detail;
    })()
      .catch((err) => {
        if (err?.status === 401) {
          handleUnauthorizedSession(err);
          return null;
        }
        if (adapterState.mode === 'live') {
          adapterState.lastError = err?.message || '读取虚拟机详情失败';
          emitStateChange();
        }
        return adapterState.vmDetailsByVm[vmId] || null;
      })
      .finally(() => {
        if (inflightVmDetails.get(vmId) === reqPromise) {
          inflightVmDetails.delete(vmId);
        }
      });

    inflightVmDetails.set(vmId, reqPromise);
    return reqPromise;
  }

  async function saveVmBootOrder(vmId, bootEntries) {
    const rawItems = (bootEntries || []).map((b) => rawArg(b)).filter(Boolean);
    await withPinnedHandles(rawItems, () =>
      client.call(
        'M:ExHyperV.Services.VmBootService.SetBootOrderAsync(System.Guid,System.Collections.Generic.List{ExHyperV.Models.BootOrderItem})',
        { vmId, items: rawItems }
      )
    );
    await loadVmDetails(vmId, true);
  }

  async function setVmBootNumLock(vmId, enabled) {
    await client.call('M:ExHyperV.Services.VmBootService.SetBootNumLockAsync(System.Guid,System.Boolean)', {
      vmId,
      enable: Boolean(enabled)
    });
    await loadVmDetails(vmId, true);
  }

  async function issueConsoleTicket(vmId, mode, watchOnly = false, ceiling = null) {
    if (adapterState.mode !== 'live' || !client.isConnected) return null;
    return requestConsoleConnection(client, vmId, mode, watchOnly, ceiling);
  }

  // ── Screenshot ──────────────────────────────────────────────────────────
  async function captureVmScreenshot(vmId, desiredWidth = 960, desiredHeight = 540) {
    if (!vmId || adapterState.mode !== 'live' || !client.isConnected) return null;
    const imgRaw = await client.call(
      'M:ExHyperV.Services.VmScreenshotSource.CaptureAsync(System.Guid,System.Int32,System.Int32)',
      { vmId, desiredWidth: Number(desiredWidth || 960), desiredHeight: Number(desiredHeight || 540) },
      { retainResult: true, raw: true }
    );
    const handle = pickField(imgRaw, '$handle');
    if (!handle) return null;
    try {
      const blob = await client.getBinaryBlob(handle);
      return {
        blob,
        width: Number(pickField(imgRaw, 'Width', 'width') || desiredWidth),
        height: Number(pickField(imgRaw, 'Height', 'height') || desiredHeight)
      };
    } finally {
      await client.releaseObject(handle);
    }
  }

  // ── VM Lifecycle, Wizard, Unattended & Groups ───────────────────────────
  async function renameVm(vmId, newName) {
    await client.call('M:ExHyperV.Services.VmEditService.RenameVmAsync(System.Guid,System.String)', {
      vmId,
      newName: String(newName || '').trim()
    });
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  async function previewVmPurge(vmId) {
    return client.call('M:ExHyperV.Services.VmDeleteService.PreviewPurgeAsync(System.Guid)', { vmId });
  }

  async function deleteVm(vmId, vmName, purge = false) {
    const res = await client.call(
      purge
        ? 'M:ExHyperV.Services.VmDeleteService.PurgeVmAsync(System.String,System.Guid)'
        : 'M:ExHyperV.Services.VmDeleteService.DeleteVmAsync(System.String,System.Guid)',
      { vmName, vmId }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || pickField(res, 'CleanupError', 'cleanupError') || '删除虚拟机失败');
    }
    delete adapterState.vmDetailsByVm[vmId];
    replaceScopeHandles(`vmDetail:${vmId}`, null);
    await Promise.all([refreshVmList(), refreshHostSnapshot()]);
    return res;
  }

  async function getVmCreationOptions() {
    const opts = await safeCall('M:ExHyperV.Services.VmCreateService.GetCreationOptionsAsync', {}, null);
    if (opts) return opts;
    const [paths, versions, iso] = await Promise.all([
      safeCall('M:ExHyperV.Services.VmCreateService.GetHostDefaultPathsAsync', {}, null),
      safeCall('M:ExHyperV.Services.VmCreateService.GetSupportedVersionsAsync', {}, []),
      safeCall('M:ExHyperV.Services.VmCreateService.GetIsolationSupportAsync', {}, null)
    ]);
    return {
      defaultVmPath: pickField(paths, 'DefaultVmPath', 'defaultVmPath') || adapterState.liveHostSnapshot?.saved?.defaultVmPath || '',
      defaultVhdPath: pickField(paths, 'DefaultVhdPath', 'defaultVhdPath') || adapterState.liveHostSnapshot?.saved?.defaultVhdPath || '',
      versions: Array.isArray(versions) ? versions : [],
      isolationSupported: Boolean(pickField(iso, 'Supported', 'supported')),
      isolationTypes: pickField(iso, 'Types', 'types') || ['Disabled'],
      switches: {}
    };
  }

  async function validateVmCreation(parameters) {
    return client.call('M:ExHyperV.Services.VmCreateService.GetCreationError(ExHyperV.Models.VmCreationParameters)', {
      p: parameters
    });
  }

  async function createVm(parameters, onProgress) {
    const res = await client.call(
      'M:ExHyperV.Services.VmCreateService.CreateVirtualMachineAsync(ExHyperV.Models.VmCreationParameters,System.IProgress{ExHyperV.Models.VmCreationProgress})',
      { p: parameters, progress: { $callback: true } },
      { background: true, retainResult: true, raw: true, onProgress, timeoutMs: 300000 }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || '创建虚拟机失败');
    }
    await Promise.all([refreshVmList(), refreshHostSnapshot()]);
    return res;
  }

  async function probeInstallMedia(isoPath, generation = 2) {
    return client.call(
      'M:ExHyperV.Services.WindowsInstallationMedia.ProbeAsync(System.String,System.Int32,System.Threading.CancellationToken)',
      { isoPath, generation: Number(generation || 2) }
    );
  }

  async function startUnattendedInstall(args) {
    const res = await client.call(
      'M:ExHyperV.Services.WindowsUnattendedInstallService.StartInstallAsync(ExHyperV.Services.VmCreationResult,System.String,System.Int32,System.Int32,System.String,System.String,System.String,System.String,System.Boolean,System.Boolean,System.Boolean,System.Threading.CancellationToken)',
      {
        creation: rawArg(args.creation),
        isoPath: args.isoPath,
        generation: Number(args.generation || 2),
        imageIndex: Number(args.imageIndex || 1),
        language: args.language || 'zh-CN',
        computerName: args.computerName || 'WIN-VM',
        administrator: args.administrator || 'Administrator',
        password: args.password || null,
        autoLogon: Boolean(args.autoLogon),
        labConfig: Boolean(args.labConfig),
        bypassNro: Boolean(args.bypassNro)
      }
    );
    await refreshVmList();
    return res;
  }

  async function getUnattendedInstallStatus(vmId) {
    return client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.GetStatus(System.Guid)', { vmId });
  }

  async function attachUnattendedInstall(vmId) {
    return client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.AttachOrRecoverAsync(System.Guid)', { vmId });
  }

  async function exitUnattendedInstall(vmId) {
    const res = await client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.ExitInstallAsync(System.Guid)', { vmId });
    await refreshVmList();
    return res;
  }

  async function retryUnattendedCleanup(vmId) {
    return client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.RetryCleanupAsync(System.Guid)', { vmId });
  }

  async function createVmGroup(name, kind = 'VirtualMachines', parentId = null) {
    const id = await client.call(
      'M:ExHyperV.Services.VmGroupService.CreateAsync(System.String,ExHyperV.Models.VmGroupKind,System.Nullable{System.Guid})',
      { name, kind, parentId }
    );
    await refreshHostSnapshot();
    return id;
  }

  async function renameVmGroup(id, name) {
    await client.call('M:ExHyperV.Services.VmGroupService.RenameAsync(System.Guid,System.String)', { id, name });
    await refreshHostSnapshot();
  }

  async function deleteVmGroup(id) {
    await client.call('M:ExHyperV.Services.VmGroupService.DeleteAsync(System.Guid)', { id });
    await refreshHostSnapshot();
  }

  async function moveVmGroup(moves, targetId = null) {
    const res = await client.call(
      'M:ExHyperV.Services.VmGroupService.MoveAsync(System.Collections.Generic.IReadOnlyList{ExHyperV.Models.VmGroupMove},System.Nullable{System.Guid})',
      { moves, targetId }
    );
    await refreshHostSnapshot();
    return res;
  }

  // ── Storage Operations ──────────────────────────────────────────────────
  async function reloadVmStorage(vmId) {
    await refreshVmList();
    await loadVmDetails(vmId, true);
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
    let driveArg = rawArg(current);
    let unpin = pinHandlesFrom(driveArg);
    try {
      return await invokeFn(driveArg);
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      unpin();
      unpin = null;
      await loadVmDetails(vmId, true);
      current = findLatestStorageAttachment(vmId, storageItem);
      driveArg = rawArg(current);
      unpin = pinHandlesFrom(driveArg);
      return await invokeFn(driveArg);
    } finally {
      unpin?.();
    }
  }

  async function addStorageDrive(vmId, request) {
    const payloadReq = { ...request };
    if (payloadReq.physicalDisk) payloadReq.physicalDisk = rawArg(payloadReq.physicalDisk);
    const unpin = pinHandlesFrom(payloadReq);
    let slot;
    try {
      slot = await client.call(
        'M:ExHyperV.Services.VmStorageService.AddDriveAsync(System.Guid,ExHyperV.Services.VmStorageAddRequest)',
        { vmId, request: payloadReq }
      );
    } finally {
      unpin();
    }
    await refreshHostSnapshot();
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
    await refreshHostSnapshot();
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

  async function inspectResizeSafety(vmId, storageItem) {
    return callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.InspectResizeSafetyAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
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
    return client.call(
      'M:ExHyperV.Services.VmStorageService.InspectDifferencingChainAsync(System.String,System.String,System.Boolean)',
      { diskPath, overrideParentPath, ignoreParentIdMismatch: Boolean(ignoreParentIdMismatch) }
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
    await refreshHostSnapshot();
  }

  async function setHostDiskOffline(diskNumberOrDisk, isOffline) {
    const diskNum = typeof diskNumberOrDisk === 'number' ? diskNumberOrDisk : Number(diskNumberOrDisk?.number ?? 0);
    const ref = await client.call('M:ExHyperV.Services.HostDiskService.GetDiskReferenceAsync(System.Int32)', { diskNumber: diskNum });
    await client.call(
      'M:ExHyperV.Services.HostDiskService.SetDiskOfflineStatusAsync(ExHyperV.Services.HostDiskReference,System.Boolean)',
      { disk: ref, isOffline: Boolean(isOffline) }
    );
    await refreshHostSnapshot();
  }

  // ── Network Adapter Operations ──────────────────────────────────────────
  async function reloadVmNetwork(vmId) {
    await refreshVmList();
    await loadVmDetails(vmId, true);
  }

  function findLatestNetworkAdapter(vmId, adapter) {
    const list =
      adapterState.vmDetailsByVm[vmId]?.networkAdapters ||
      adapterState.liveVms.find((v) => v.id === vmId)?.adapters ||
      [];
    if (!adapter) return adapter;
    const oldHandle = pickField(adapter?._raw || adapter, '$handle');
    if (oldHandle) {
      const byHandle = list.find((a) => pickField(a?._raw || a, '$handle') === oldHandle);
      if (byHandle) return byHandle;
    }
    const matched = list.find((a) =>
      (adapter.id && a.id === adapter.id) ||
      (adapter.macAddress && a.macAddress === adapter.macAddress && a.name === adapter.name)
    );
    return matched || adapter;
  }

  async function callWithNetworkAdapter(vmId, adapter, invokeFn) {
    let current = findLatestNetworkAdapter(vmId, adapter);
    let adapterArg = rawArg(current);
    let unpin = pinHandlesFrom(adapterArg);
    try {
      return await invokeFn(adapterArg, current);
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      unpin();
      unpin = null;
      await loadVmDetails(vmId, true);
      current = findLatestNetworkAdapter(vmId, adapter);
      adapterArg = rawArg(current);
      unpin = pinHandlesFrom(adapterArg);
      return await invokeFn(adapterArg, current);
    } finally {
      unpin?.();
    }
  }

  async function addNetworkAdapter(vmId, { switchId = null, isConnected = true, staticMacAddress = null, isLegacy = false } = {}) {
    const res = await client.call(
      'M:ExHyperV.Services.VmNetworkService.AddNetworkAdapterAsync(System.Guid,System.Nullable{System.Guid},System.Boolean,System.String,System.Boolean)',
      {
        vmId,
        switchId: isConnected && switchId ? switchId : null,
        isConnected: Boolean(isConnected),
        staticMacAddress: staticMacAddress || null,
        isLegacy: Boolean(isLegacy)
      }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || '添加虚拟网卡失败');
    }
    await reloadVmNetwork(vmId);
    return res;
  }

  async function removeNetworkAdapter(vmId, adapter) {
    await callWithNetworkAdapter(vmId, adapter, (adapterArg) =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.RemoveNetworkAdapterAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter)',
        { vmId, adapter: adapterArg }
      )
    );
    await reloadVmNetwork(vmId);
  }

  async function updateNetworkConnection(vmId, adapter, switchId) {
    const nextConnected = Boolean(switchId);
    await callWithNetworkAdapter(vmId, adapter, async (adapterArg) => {
      const targetHandle = pickField(adapterArg, '$handle');
      if (targetHandle) {
        await client.setProp('P:ExHyperV.Models.VmNetworkAdapter.IsConnected', nextConnected, targetHandle);
      } else if (adapterArg && typeof adapterArg === 'object') {
        adapterArg.IsConnected = nextConnected;
      }
      const res = await client.call(
        'M:ExHyperV.Services.VmNetworkService.UpdateConnectionAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Nullable{System.Guid})',
        { vmId, adapter: adapterArg, switchId: switchId || null }
      );
      if (pickField(res, 'Success', 'success') === false) {
        throw new Error(pickField(res, 'Error', 'error') || '修改虚拟交换机连接失败');
      }
      return res;
    });
    await reloadVmNetwork(vmId);
  }

  async function setAdapterMacAddress(vmId, adapter, newMac) {
    await callWithNetworkAdapter(vmId, adapter, (adapterArg) =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.SetMacAddressAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.String)',
        { vmId, adapter: adapterArg, newMac: newMac || '' }
      )
    );
    await reloadVmNetwork(vmId);
  }

  const ADAPTER_PROP_API = {
    BandwidthLimitBitsPerSecond: 'P:ExHyperV.Models.VmNetworkAdapter.BandwidthLimitBitsPerSecond',
    VlanMode: 'P:ExHyperV.Models.VmNetworkAdapter.VlanMode',
    AccessVlanId: 'P:ExHyperV.Models.VmNetworkAdapter.AccessVlanId',
    NativeVlanId: 'P:ExHyperV.Models.VmNetworkAdapter.NativeVlanId',
    TrunkAllowedVlanIds: 'P:ExHyperV.Models.VmNetworkAdapter.TrunkAllowedVlanIds',
    PvlanMode: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanMode',
    PvlanPrimaryId: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanPrimaryId',
    PvlanSecondaryId: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanSecondaryId',
    MacSpoofingAllowed: 'P:ExHyperV.Models.VmNetworkAdapter.MacSpoofingAllowed',
    TeamingAllowed: 'P:ExHyperV.Models.VmNetworkAdapter.TeamingAllowed',
    DhcpGuardEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.DhcpGuardEnabled',
    RouterGuardEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.RouterGuardEnabled',
    MonitorMode: 'P:ExHyperV.Models.VmNetworkAdapter.MonitorMode',
    StormLimit: 'P:ExHyperV.Models.VmNetworkAdapter.StormLimit',
    SriovEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.SriovEnabled'
  };

  async function applyAdapterPolicy(vmId, adapter, propertyValues = {}, { vlanProps = [], bandwidthProps = [], securityProps = [] } = {}) {
    await callWithNetworkAdapter(vmId, adapter, async (argAdapter) => {
      const targetHandle = pickField(argAdapter, '$handle');
      if (!targetHandle) throw new Error('虚拟网卡对象句柄无效，请刷新后重试');
      for (const [propName, val] of Object.entries(propertyValues)) {
        const apiId = ADAPTER_PROP_API[propName];
        if (apiId) await client.setProp(apiId, val, targetHandle);
      }
      if (vlanProps.length > 0) {
        await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplyVlanSettingsAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: vlanProps }
        );
      }
      if (bandwidthProps.length > 0) {
        await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplyBandwidthSettingsAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: bandwidthProps }
        );
      }
      if (securityProps.length > 0) {
        const res = await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplySecurityAndOffloadSettingsWithResultAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: securityProps }
        );
        if (pickField(res, 'Success', 'success') === false) {
          throw new Error(pickField(res, 'Message', 'message') || '安全策略应用失败');
        }
      }
    });
    await reloadVmNetwork(vmId);
  }

  async function refreshAdapterIps(vmId) {
    const adapters = adapterState.vmDetailsByVm[vmId]?.networkAdapters || [];
    if (adapters.length === 0) return;
    const rawAdapters = adapters.map((a) => rawArg(a));
    await withPinnedHandles(rawAdapters, () =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.FillDynamicIpsAsync(System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Models.VmNetworkAdapter})',
        { vmId, adapters: rawAdapters }
      )
    );
    await reloadVmNetwork(vmId);
  }

  async function getSwitchIovCapacities() {
    return safeCall('M:ExHyperV.Services.VmNetworkService.GetSwitchIovCapacitiesAsync', {}, {});
  }

  // ── GPU / NPU Deployment & Repair ───────────────────────────────────────
  async function startGpuDeploymentSession({ vmId, vmName, gpus = [], mode = 'AddWithDrivers', onSnapshot } = {}) {
    const qHandle = await ensureVmQueryHandle();
    const gHandle = await ensureVmGpuHandle();
    const rawGpus = (Array.isArray(gpus) ? gpus : [gpus]).filter(Boolean).map((g) => rawArg(g));
    if (rawGpus.length === 0) throw new Error('请选择需要部署的显卡或加速器设备');
    const sessionRaw = await withPinnedHandles(rawGpus, () =>
      rawGpus.length === 1
        ? client.call(
            'M:ExHyperV.Services.GpuDeploymentSession.#ctor(System.Guid,System.String,ExHyperV.Models.HostGpuInfo,ExHyperV.Services.VmGpuService,ExHyperV.Services.VmQueryService,ExHyperV.Models.GpuDeploymentMode)',
            { vmId, vmName, gpu: rawGpus[0], gpuService: { $handle: gHandle }, queryService: { $handle: qHandle }, mode },
            { retainResult: true, raw: true }
          )
        : client.call(
            'M:ExHyperV.Services.GpuDeploymentSession.#ctor(System.Guid,System.String,System.Collections.Generic.IReadOnlyList{ExHyperV.Models.HostGpuInfo},ExHyperV.Services.VmGpuService,ExHyperV.Services.VmQueryService,ExHyperV.Models.GpuDeploymentMode)',
            { vmId, vmName, gpus: rawGpus, gpuService: { $handle: gHandle }, queryService: { $handle: qHandle }, mode },
            { retainResult: true, raw: true }
          )
    );
    const sessionHandle = pickField(sessionRaw, '$handle');
    if (!sessionHandle) throw new Error('未能创建 GPU 部署会话');
    const notifySnap = (snap) => {
      if (snap && typeof snap === 'object' && onSnapshot) onSnapshot(snap);
    };
    const buildDecisionModel = (requestId, kind, payload = {}) => {
      if (kind === 'confirmation') return { $type: 'ExHyperV.Models.GpuConfirmation', requestId, accepted: Boolean(payload.accepted) };
      if (kind === 'partition') return { $type: 'ExHyperV.Models.GpuPartitionSelection', requestId, partitionId: String(payload.partitionId || '') };
      if (kind === 'fallback') return { $type: 'ExHyperV.Models.GpuDriverFallbackSelection', requestId, action: payload.action };
      if (kind === 'linuxBundle') {
        return {
          $type: 'ExHyperV.Models.GpuLinuxBundleSelection',
          requestId,
          source: payload.source || 'LocalFile',
          localBundlePath: payload.localBundlePath || null
        };
      }
      if (kind === 'backToPartitions') return { $type: 'ExHyperV.Models.GpuBackToPartitions', requestId };
      throw new Error('未知的 GPU 部署决策类型');
    };
    const refreshAfter = async () => {
      await Promise.all([refreshVmList(), vmId ? loadVmDetails(vmId, true) : Promise.resolve(), refreshHostSnapshot()]);
    };
    const handleProgressEvents = (events) => {
      for (const ev of events || []) {
        const arg = ev?.arguments?.[0];
        if (arg && typeof arg === 'object') notifySnap(arg);
      }
    };
    let activeOperationId = null;
    const runTrackedSessionCall = async (apiId, args) => {
      try {
        return await client.call(apiId, args, {
          targetObjectId: sessionHandle,
          background: true,
          timeoutMs: 600000,
          onOperationStart: (opId) => { activeOperationId = opId; },
          onProgress: handleProgressEvents
        });
      } finally {
        activeOperationId = null;
      }
    };
    return {
      sessionHandle,
      start: async () => {
        const snap = await runTrackedSessionCall(
          'M:ExHyperV.Services.GpuDeploymentSession.StartAsync(System.Action{ExHyperV.Models.GpuDeploymentSnapshot})',
          { progress: { $callback: true } }
        );
        notifySnap(snap);
        await refreshAfter();
        return snap;
      },
      submitDecision: async (requestId, kind, payload) => {
        const snap = await runTrackedSessionCall(
          'M:ExHyperV.Services.GpuDeploymentSession.SubmitDecisionAsync(ExHyperV.Models.GpuDeploymentDecision)',
          { decision: buildDecisionModel(requestId, kind, payload) }
        );
        notifySnap(snap);
        await refreshAfter();
        return snap;
      },
      cancel: async () => {
        const runningOp = activeOperationId;
        if (runningOp && typeof client.cancelOperation === 'function') {
          // 通过操作取消端点直接触发 CancellationToken -> RequestCancellation，绕开实例 callGate 串行锁阻塞。
          await client.cancelOperation(runningOp).catch(() => {});
        } else {
          await client.call('M:ExHyperV.Services.GpuDeploymentSession.RequestCancellation', {}, { targetObjectId: sessionHandle }).catch(() => {});
        }
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.CancelAsync', {});
        notifySnap(snap);
        await refreshAfter();
        return snap;
      },
      retryCleanup: async () => {
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.RetryCleanupAsync', {});
        notifySnap(snap);
        await refreshAfter();
        return snap;
      },
      reconcile: async () => {
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.ReconcileAsync', {});
        notifySnap(snap);
        await refreshAfter();
        return snap;
      },
      getStatus: async () => client.call('M:ExHyperV.Services.GpuDeploymentSession.GetStatus', {}, { targetObjectId: sessionHandle }),
      release: async (opts) => client.releaseObject(sessionHandle, opts)
    };
  }

  async function inspectLinuxGpuPvBundle(bundlePath) {
    return client.call(
      'M:ExHyperV.Services.VmGpuService.InspectLinuxGpuPvBundleAsync(System.String,System.Threading.CancellationToken)',
      { bundlePath }
    );
  }

  async function findStaleGpuPartitions(vmId) {
    return client.call('M:ExHyperV.Services.VmGpuRepairService.FindStaleGpuPartitionsAsync(System.Guid)', { vmId });
  }

  async function repairStaleGpuPartitions(vmId, targets) {
    const rawTargets = (targets || []).map((t) => rawArg(t));
    const res = await withPinnedHandles(rawTargets, () =>
      client.call(
        'M:ExHyperV.Services.VmGpuRepairService.RepairAsync(System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Services.VmGpuRepairService.StaleGpuPartition})',
        { vmId, targets: rawTargets }
      )
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true), refreshHostSnapshot()]);
    return res;
  }

  // ── PCIe Passthrough Session & VM PCIe Settings ─────────────────────────
  async function createPcieAssignmentSession({ device, allDevices = [], targetKind = 'vm', targetVmId = null, targetVmName = null } = {}) {
    let targetObj = null;
    if (targetKind === 'host') {
      targetObj = await client.getProp('P:ExHyperV.Services.PcieAssignmentTarget.Host');
    } else if (targetKind === 'vm' && targetVmId) {
      targetObj = await client.call(
        'M:ExHyperV.Services.PcieAssignmentTarget.ForVirtualMachine(System.Guid,System.String)',
        { virtualMachineId: targetVmId, displayName: targetVmName || targetVmId },
        { raw: true }
      );
    }
    if (!targetObj) throw new Error('无效的 PCIe 分配目标');
    const targetHandle = pickField(targetObj, '$handle');
    const rawDevice = rawArg(device);
    const rawDevices = (allDevices || []).map((d) => rawArg(d));
    const sessionRaw = await withPinnedHandles({ device: rawDevice, devices: rawDevices }, () =>
      client.call(
        'M:ExHyperV.Services.PcieAssignmentSession.#ctor(ExHyperV.Models.PcieDeviceInfo,System.Collections.Generic.IEnumerable{ExHyperV.Models.PcieDeviceInfo},ExHyperV.Services.PcieAssignmentTarget)',
        {
          device: rawDevice,
          devices: rawDevices,
          target: targetHandle ? { $handle: targetHandle } : targetObj
        },
        { retainResult: true, raw: true }
      )
    );
    const sessionHandle = pickField(sessionRaw, '$handle');
    if (!sessionHandle) throw new Error('未能创建 PCIe 直通调度会话');
    return {
      sessionHandle,
      advance: async (decision = null) => {
        const res = await client.call(
          'M:ExHyperV.Services.PcieAssignmentSession.AdvanceAsync(ExHyperV.Services.PcieAssignmentDecision)',
          { decision },
          { targetObjectId: sessionHandle, background: true, timeoutMs: 300000 }
        );
        const step = pickField(res, 'Step', 'step');
        if (step === 'Completed' || step === 4 || step === 'Failed' || step === 6 || step === 'Cancelled' || step === 5 || pickField(res, 'RefreshRequired', 'refreshRequired')) {
          await Promise.all([refreshHostSnapshot(), refreshVmList(), targetVmId ? loadVmDetails(targetVmId, true) : Promise.resolve()]);
        }
        return res;
      },
      release: async () => {
        await client.releaseObject(sessionHandle);
        if (targetHandle) await client.releaseObject(targetHandle);
      }
    };
  }

  async function setVmPcieDeviceMode(vmId, deviceSetting, mode) {
    const rawDevice = rawArg(deviceSetting);
    await withPinnedHandles(rawDevice, () =>
      client.call(
        'M:ExHyperV.Services.VmPcieService.SetDeviceModeAsync(System.Guid,ExHyperV.Models.VmPcieDeviceSetting,ExHyperV.Models.VmPcieGuestMode)',
        { vmId, device: rawDevice, mode }
      )
    );
    await loadVmDetails(vmId, true);
  }

  async function setVmPcieSystemSettings(vmId, enableEmulation, topology) {
    await client.call(
      'M:ExHyperV.Services.VmPcieService.SetSystemSettingsAsync(System.Guid,System.Boolean,System.UInt16)',
      { vmId, enableEmulation: Boolean(enableEmulation), topology: Number(topology || 0) }
    );
    await loadVmDetails(vmId, true);
  }

  async function getHostPcieControllerDisks(controllerInstanceId) {
    return client.call('M:ExHyperV.Services.HostPcieService.GetControllerDisksAsync(System.String)', { controllerInstanceId });
  }

  // ── vTPM Key Protector & Guardian Operations ────────────────────────────
  async function reissueVtpmKey(vmId) {
    await client.call('M:ExHyperV.Services.VmSecurityService.ReissueLocalKeyProtectorAsync(System.Guid)', { vmId });
    await loadVmDetails(vmId, true);
  }

  async function restoreVtpmKey(vmId) {
    await client.call('M:ExHyperV.Services.VmSecurityService.RestorePreviousKeyProtectorAsync(System.Guid)', { vmId });
    await loadVmDetails(vmId, true);
  }

  async function setVtpmPolicy(vmId, policy, enabled) {
    await client.call(
      'M:ExHyperV.Services.VmSecurityService.SetVtpmPolicyAsync(System.Guid,ExHyperV.Services.VtpmPolicy,System.Boolean)',
      { vmId, policy, enabled: Boolean(enabled) }
    );
    await loadVmDetails(vmId, true);
  }

  async function exportVtpmGuardianCert(vmId) {
    return client.exportVtpmGuardianCert(vmId);
  }

  async function grantVtpmHost(vmId, payload) {
    await client.grantVtpmHost(vmId, payload);
    await loadVmDetails(vmId, true);
  }

  async function revokeVtpmHost(vmId, signingThumbprint, encryptionThumbprint) {
    await client.call(
      'M:ExHyperV.Services.VmSecurityService.RevokeHostAccessAsync(System.Guid,System.String,System.String)',
      { vmId, signingThumbprint, encryptionThumbprint }
    );
    await loadVmDetails(vmId, true);
  }

  return {
    client,
    get state() {
      return adapterState;
    },
    get isLive() {
      return adapterState.mode === 'live' && client.isConnected;
    },
    probeServer,
    connectToServer,
    switchToDemoMode,
    refreshVmList,
    refreshHostSnapshot,
    syncTelemetrySubscription,
    executeVmPower,
    setVmOsType,
    executeHostAction,
    saveProcessorSettings,
    saveProcessorCount,
    saveCpuAffinity,
    saveMemorySettings,
    saveSecuritySetting,
    savePowerSetting,
    saveConsoleSetting,
    saveCompatSetting,
    saveSerialPort,
    executeCheckpointAction,
    removeVmGpu,
    loadVmDetails,
    saveVmBootOrder,
    setVmBootNumLock,
    issueConsoleTicket,
    captureVmScreenshot,
    renameVm,
    previewVmPurge,
    deleteVm,
    getVmCreationOptions,
    validateVmCreation,
    createVm,
    probeInstallMedia,
    startUnattendedInstall,
    getUnattendedInstallStatus,
    attachUnattendedInstall,
    exitUnattendedInstall,
    retryUnattendedCleanup,
    createVmGroup,
    renameVmGroup,
    deleteVmGroup,
    moveVmGroup,
    addStorageDrive,
    removeStorageDrive,
    modifyDvdMedia,
    modifyHardDrivePath,
    modifyDriveSlot,
    inspectResizeSafety,
    resizeVirtualDisk,
    convertVirtualDiskType,
    compactDisk,
    upgradeVhdToVhdx,
    inspectDifferencingChain,
    reconnectParentDisk,
    exportDifferencingDisk,
    mergeDifferencingDisk,
    deleteAttachedMediaFile,
    findStalePassthroughDisks,
    buildUdfIso,
    dismountVhdx,
    setHostDiskOffline,
    addNetworkAdapter,
    removeNetworkAdapter,
    updateNetworkConnection,
    setAdapterMacAddress,
    applyAdapterPolicy,
    refreshAdapterIps,
    getSwitchIovCapacities,
    startGpuDeploymentSession,
    inspectLinuxGpuPvBundle,
    findStaleGpuPartitions,
    repairStaleGpuPartitions,
    createPcieAssignmentSession,
    setVmPcieDeviceMode,
    setVmPcieSystemSettings,
    getHostPcieControllerDisks,
    reissueVtpmKey,
    restoreVtpmKey,
    setVtpmPolicy,
    exportVtpmGuardianCert,
    grantVtpmHost,
    revokeVtpmHost,
    uploadCameraFile: (vmId, file) => client.uploadCameraFile(vmId, file),
    startCameraHostPath: (vmId, path) => client.changeConsoleDevice(vmId, 'camera', 'startFile', { path }),
    recoverUsbDevice: (vmId, id) => client.changeConsoleDevice(vmId, 'usb', 'recover', id),
    setRememberSession: (val) => {
      adapterState.rememberSession = Boolean(val);
      writeLocalJson(STORAGE_PREFS_KEY, {
        lastUrl: adapterState.serverUrl,
        rememberSession: adapterState.rememberSession
      });
    },
    hasToolset,
    releaseHandle: (handle) => client.releaseObject(handle)
  };
}
