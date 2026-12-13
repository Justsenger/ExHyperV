import { formatBitRate } from './formatters.js';
import { t, tk } from '../i18n.js';
import { pickField } from '../server-client.js';

const networkId = (value) => String(value ?? '').trim().replace(/^\{|\}$/g, '').toLowerCase();
const ipList = (value) => Array.isArray(value) ? value.filter(Boolean) : value ? [String(value)] : [];
const appendNetworkPoint = (series, point) => [...(series || []).slice(-59), point];

function formatVlanList(values) {
  const ids = [...new Set(values)].sort((a, b) => a - b);
  const ranges = [];
  for (let i = 0; i < ids.length; i++) {
    const first = ids[i];
    while (i + 1 < ids.length && ids[i + 1] === ids[i] + 1) i++;
    ranges.push(first === ids[i] ? String(first) : `${first}-${ids[i]}`);
  }
  return ranges.join(',');
}

function previousNetworkSample(previous) {
  return {
    sample: previous?.sample ?? null,
    sendPts: previous?.sendPts ?? [], recvPts: previous?.recvPts ?? [],
    sendRate: previous?.sendRate ?? '--', recvRate: previous?.recvRate ?? '--'
  };
}

/**
 * @param {import('../../types/contracts.js').FieldCase<Partial<import('../../types/contracts.js').HostInterfaceDto>>} raw
 * @param {import('../../types/contracts.js').NetworkSeries & {linkUp: boolean}} [previous]
 */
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

/**
 * @param {import('../../types/contracts.js').NetworkSeries} target
 * @param {import('../../types/contracts.js').FieldCase<import('../../types/contracts.js').NetworkReading> | undefined} reading
 * @param {string} packetTime
 */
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

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createNetworkMappers(context) {
  const { adapterState } = context;

  function formatDashedMac(raw = '') {
    const clean = String(raw || '').replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (clean.length === 12) return clean.match(/.{1,2}/g).join('-');
    return String(raw || '');
  }

  function mapSwitchTypeLabel(modeVal = '') {
    const m = String(modeVal || '').trim().toLowerCase();
    if (m === 'bridge' || m === 'external') return t('外部桥接');
    if (m === 'nat') return 'NAT';
    if (m === 'internal') return t('内部网络');
    if (m === 'isolated' || m === 'private') return t('仅内网');
    if (!m || m === 'unknown') return '--';
    return modeVal;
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
      const nicName = String(pickField(n, 'Name', 'name') || prevNet?.name || t('网络适配器'));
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
      const secondary = hasFullPolicy ? pickField(n, 'PvlanSecondaryIds', 'pvlanSecondaryIds') : null;
      const limitBps = hasFullPolicy
        ? Number(pickField(n, 'BandwidthLimitBitsPerSecond', 'bandwidthLimitBitsPerSecond') || 0)
        : Number(prevNet?.bandwidthLimitBitsPerSecond ?? (Number(prevNet?.bandwidthLimitMbps || 0) * 1_000_000));
      const bandwidthLimitMbps = hasFullPolicy
        ? (limitBps > 0 ? Number((limitBps / 1_000_000).toFixed(3)) : 0)
        : Number(prevNet?.bandwidthLimitMbps || 0);
      const resolvedSwitchMode = connectedReal ? (swObj?.mode || 'Unknown') : '';

      return {
        key,
        id: key, deviceId: key, switchId,
        name: nicName,
        title: nicName,
        isConnected: connectedReal,
        switchName: switchId ? switchNameRaw : '',
        switchMode: resolvedSwitchMode,
        switchType: connectedReal ? mapSwitchTypeLabel(resolvedSwitchMode) : '--',
        subtitle: connectedReal ? switchNameRaw : t('未连接'),
        mac: rawMac,
        macAddress: rawMac,
        isStaticMac: hasFullPolicy ? Boolean(pickField(n, 'IsStaticMac', 'isStaticMac')) : Boolean(prevNet?.isStaticMac),
        isLegacy: hasFullPolicy ? Boolean(pickField(n, 'IsLegacy', 'isLegacy')) : Boolean(prevNet?.isLegacy),
        vlanMode,
        accessVlanId,
        nativeVlanId: hasFullPolicy ? Number(pickField(n, 'NativeVlanId', 'nativeVlanId') ?? 0) : Number(prevNet?.nativeVlanId ?? 0),
        trunkAllowedVlans: hasFullPolicy ? (Array.isArray(trunkArr) ? formatVlanList(trunkArr) : '') : (prevNet?.trunkAllowedVlans || ''),
        pvlanMode: hasFullPolicy ? String(pickField(n, 'PvlanMode', 'pvlanMode') || 'Isolated') : (prevNet?.pvlanMode || 'Isolated'),
        pvlanPrimaryId: hasFullPolicy ? Number(pickField(n, 'PvlanPrimaryId', 'pvlanPrimaryId') ?? 0) : Number(prevNet?.pvlanPrimaryId ?? 0),
        pvlanSecondaryId: hasFullPolicy ? Number(pickField(n, 'PvlanSecondaryId', 'pvlanSecondaryId') ?? 0) : Number(prevNet?.pvlanSecondaryId ?? 0),
        pvlanSecondaryVlans: hasFullPolicy ? (Array.isArray(secondary) ? formatVlanList(secondary) : '') : (prevNet?.pvlanSecondaryVlans || ''),
        vlanText: vlanMode === 'Access' && accessVlanId > 0
          ? `VLAN ${accessVlanId}`
          : vlanMode === 'Trunk'
            ? 'VLAN Trunk'
            : vlanMode === 'Private'
              ? 'PVLAN'
              : vlanMode === 'Unknown'
                ? t('未知')
                : t('未启用'),
        bandwidthLimitBitsPerSecond: limitBps > 0 ? limitBps : 0,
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
        sendBytesPerSecond: prevNet?.sendBytesPerSecond ?? null,
        receiveBytesPerSecond: prevNet?.receiveBytesPerSecond ?? null,
        hasNetworkSpeedSample: Boolean(prevNet?.hasNetworkSpeedSample),
        sendRate: prevNet?.sendRate || '--',
        recvRate: prevNet?.recvRate || '--',
        txRate: prevNet?.txRate || '--',
        rxRate: prevNet?.rxRate || '--',
        sendPts: prevNet?.sendPts || [],
        recvPts: prevNet?.recvPts || [],
        sendBytesPts: prevNet?.sendBytesPts || [],
        recvBytesPts: prevNet?.recvBytesPts || [],
        expanded: Boolean(prevNet?.expanded),
        _raw: hasFullPolicy ? n : (prevNet?._raw || n)
      };
    });
  }

  function updateSwitchEndpoints(switches, vms) {
    for (const sw of switches || []) {
      sw.endpoints = vms.filter(vm => vm.adapters.some(a => a.isConnected && a.switchId === sw.id)).map(vm => vm.name);
    }
  }

  /** @param {{value: unknown, issue?: string}} inventory */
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
      const hostPorts = (field('HostPorts') || []).map(n => ({ ...mapNic(n), boundSwitch: field('SwitchName'), mediaNote: t('宿主管理接口') }));
      const uplinks = (field('Uplinks') || []).map(mapNic);
      const upstream = field('Upstream');
      const upstreamName = uplinks.map(n => n.name).join(t('，')) || pickField(upstream, 'Name') || '';
      return {
        id, name: field('SwitchName'), mode, switchKind: kind, stateError,
        natEngine: field('NatEngine') || 'None', subnetPrefix: field('SubnetPrefix') || null,
        desc: mapSwitchTypeLabel(mode), allowManagementOs: field('AllowManagementOS') === true,
        upstream: upstreamName || '--', upstreamName, upstreamId: networkId(pickField(upstream, 'ConnectionId')),
        natHostPortIds: (field('NatHostPortIds') || []).map(networkId),
        uplinks, hostPorts, hostIpv4: hostPorts.flatMap(n => n.ipv4Addresses).join(t('，')),
        expanded: old?.expanded ?? false, endpoints: [], ...previousNetworkSample(old)
      };
    });
    updateSwitchEndpoints(mappedSwitches, adapterState.liveVms);
    const mappedNics = upstreamsRaw.map(mapNic);
    for (const nic of mappedNics) {
      const bound = mappedSwitches.filter(sw => sw.uplinks.some(n => n.id === nic.id));
      nic.boundSwitch = bound.map(s => s.name).join(t('，')) || tk('空闲');
      nic.isBound = bound.length > 0;
    }

    return { nics: mappedNics, switches: mappedSwitches, networkIssue: issue || (netInfoTuple ? '' : t('宿主网络清单读取失败')) };
  }

  return { mapVmAdapters, updateSwitchEndpoints, mapNetworkInventory, formatDashedMac, mapSwitchTypeLabel };
}

export { networkId, appendNetworkPoint, ipList };
