import { t, tf } from '../i18n.js';
import { esc, formatCompactRate, hostState } from './state.js';
import {
  getAvailableUpstreamNics,
  getSwitchDraftFor,
  getSwitchEngineBadge,
  isHcnSwitch,
  isSwitchDraftDirty,
  renderUpstreamComboHtml,
  validateSwitchConfig
} from './switch-helpers.js';
import { buildHostNetworkTopology, computeHostTopoFocusSets, ensureMockVmAdapters, syncSwitchEndpointsFromAdapters } from './network-topology.js';

function getHostTopoFocusId() {
  const hoverId =
    hostState.hoveredTopoNode && hostState.hoveredTopoNode !== hostState.suppressedHoverTopoNode
      ? hostState.hoveredTopoNode
      : null;
  return hostState.selectedTopoNode || hoverId;
}

export function applyHostTopoFocusDom(page) {
  const stage = page?.querySelector?.('#hostTopoStage');
  if (!stage) return;
  const focusId = getHostTopoFocusId();
  const topo = buildHostNetworkTopology();
  const focusSets = computeHostTopoFocusSets(topo, focusId);
  const isHostContextFocus = focusId === 'host-os';

  stage.querySelectorAll('[data-topo-node]').forEach((el) => {
    const id = el.getAttribute('data-topo-node');
    const isSelected = hostState.selectedTopoNode === id;
    const isOrigin = Boolean(focusId) && focusId === id;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    el.setAttribute('aria-pressed', String(isSelected));
    el.classList.toggle('is-selected', isSelected);
    el.classList.toggle('is-focus-origin', isOrigin);
    el.classList.toggle('is-focused', isFocused);
    el.classList.toggle('is-secondary-focused', isSecondary);
    el.classList.toggle('is-dimmed', isDimmed);
    if (!el.classList.contains('host-topo-port-card')) {
      el.classList.toggle(
        'has-active-port',
        Boolean(focusSets?.isPortFocus) && focusSets.focusedPortOwner === id
      );
    }
  });

  stage.querySelectorAll('[data-topo-edge]').forEach((el) => {
    const id = el.getAttribute('data-topo-edge');
    const isFocused = Boolean(focusSets) && focusSets.activeEdges.has(id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryEdges?.has(id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    el.classList.toggle('is-focused', isFocused);
    el.classList.toggle('is-secondary-focused', isSecondary);
    el.classList.toggle('is-host-context', isFocused && isHostContextFocus && el.classList.contains('is-host-direct'));
    el.classList.toggle('is-dimmed', isDimmed);
    if (isFocused && el.parentNode) {
      el.parentNode.appendChild(el);
    }
  });

  stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
    const sid = el.getAttribute('data-topo-socket') || '';
    const ownerNodeId = sid.startsWith('sock:sw-out:')
      ? `sw:${sid.slice('sock:sw-out:'.length)}`
      : sid.startsWith('sock:vm-in:')
        ? sid.slice('sock:vm-in:'.length)
        : '';
    const isDimmed = Boolean(focusSets) && Boolean(ownerNodeId) && !focusSets.activeNodes.has(ownerNodeId) && !focusSets.secondaryNodes?.has(ownerNodeId);
    el.classList.toggle('is-dimmed', isDimmed);
  });

  page.querySelectorAll('[data-topo-legend]').forEach((el) => {
    const id = el.getAttribute('data-topo-legend');
    const isSelected = hostState.selectedTopoNode === id;
    const isHovered = !isSelected && hostState.hoveredTopoNode === id && hostState.hoveredTopoNode !== hostState.suppressedHoverTopoNode;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    el.classList.toggle('is-selected', isSelected);
    el.classList.toggle('is-hovered', isHovered || (Boolean(focusSets) && isFocused && !isSelected));
    el.classList.toggle('is-secondary-focused', isSecondary);
    el.classList.toggle('is-dimmed', isDimmed);
  });
}

export function syncHostTopoViewport(page, forceAutoFit = false) {
  const stage = page?.querySelector?.('#hostTopoStage');
  const panLayer = page?.querySelector?.('#hostTopoPanLayer');
  const zoomBtn = page?.querySelector?.('#hostTopoZoomResetBtn');
  if (!stage || !panLayer) return;

  const canvasW = Number(panLayer.getAttribute('data-topo-w')) || 1136;
  const canvasH = Number(panLayer.getAttribute('data-topo-h')) || 440;
  const minX = Number(panLayer.getAttribute('data-topo-minx') ?? 24);
  const maxX = Number(panLayer.getAttribute('data-topo-maxx') ?? canvasW - 24);
  const minY = Number(panLayer.getAttribute('data-topo-miny') ?? 20);
  const maxY = Number(panLayer.getAttribute('data-topo-maxy') ?? Math.max(20, canvasH - 20));
  const sw = stage.clientWidth || 0;
  const sh = stage.clientHeight || 0;

  if ((hostState.topoAutoFit || forceAutoFit) && sw > 60 && sh > 60) {
    const rightInset = Math.max(0, Math.min(Math.round(sw * 0.42), Number(hostState.topoRightInset) || 0));
    const availW = Math.max(220, sw - rightInset);
    const boundsW = Math.max(1, maxX - minX);
    const boundsH = Math.max(1, maxY - minY);
    const topMargin = 22;
    const bottomMargin = 58;
    const availH = Math.max(120, sh - topMargin - bottomMargin);
    const fitZoom = Math.min((availW - 40) / boundsW, availH / boundsH);
    const nextZoom = boundsW <= availW - 40 && boundsH <= availH
      ? 1
      : Math.floor(Math.min(1, Math.max(0.18, fitZoom)) * 100) / 100;
    const centerX = (minX + maxX) / 2;
    const centerY = (minY + maxY) / 2;
    hostState.topoZoom = nextZoom;
    hostState.topoPanX = Math.round(availW / 2 - centerX * nextZoom);
    hostState.topoPanY = Math.round((topMargin + (sh - bottomMargin)) / 2 - centerY * nextZoom);
    hostState.topoStageW = sw;
    hostState.topoStageH = sh;
  } else if (!hostState.topoAutoFit && sw > 0 && sh > 0) {
    if (hostState.topoStageW > 0 && hostState.topoStageH > 0) {
      hostState.topoPanX = (Number(hostState.topoPanX) || 0) + (sw - hostState.topoStageW) / 2;
      hostState.topoPanY = (Number(hostState.topoPanY) || 0) + (sh - hostState.topoStageH) / 2;
    }
    hostState.topoStageW = sw;
    hostState.topoStageH = sh;
  }

  const z = Number(hostState.topoZoom) || 1;
  const x = Number(hostState.topoPanX) || 0;
  const y = Number(hostState.topoPanY) || 0;
  panLayer.style.transform = `translate3d(${x}px, ${y}px, 0) scale(${z})`;
  if (zoomBtn) zoomBtn.textContent = `${Math.round(z * 100)}%`;
}

function renderHostNetworkLegendSidebar(topo, focusSets) {
  const hostNode = topo.hostNode || topo.rightNodes.find((r) => r.kind === 'host');
  const vmNodes = topo.rightNodes.filter((r) => r.kind === 'vm');
  const parseRateKbps = (str) => {
    const m = String(str || '0 Kbps').trim().match(/^([\d.]+)\s*(Kbps|Mbps|Gbps)$/i);
    if (!m) return 0;
    const val = parseFloat(m[1]) || 0;
    const unit = m[2].toUpperCase();
    if (unit === 'GBPS') return val * 1_000_000;
    if (unit === 'MBPS') return val * 1_000;
    return val;
  };
  const fmtTotalKbps = (txKbps, rxKbps) => {
    const sum = txKbps + rxKbps;
    if (sum <= 0) return '0 Kbps';
    if (sum >= 1_000_000) return `${(sum / 1_000_000).toFixed(1)} Gbps`;
    if (sum >= 1_000) return `${(sum / 1_000).toFixed(1)} Mbps`;
    if (sum >= 1) return `${sum >= 10 ? Math.round(sum) : sum.toFixed(1)} Kbps`;
    return `${Math.max(1, Math.round(sum * 1000))} bps`;
  };
  const makeChip = (node, readoutText, extraCls = '') => {
    const isSelected = hostState.selectedTopoNode === node.nodeId;
    const isHovered = !isSelected && hostState.hoveredTopoNode === node.nodeId && hostState.hoveredTopoNode !== hostState.suppressedHoverTopoNode;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(node.nodeId);
    const isDimmed = Boolean(focusSets) && !isFocused;
    const cls = [
      'host-led-chip',
      'host-mem-side-chip',
      extraCls,
      isSelected ? 'is-selected' : '',
      isHovered || (Boolean(focusSets) && isFocused && !isSelected) ? 'is-hovered' : '',
      isDimmed ? 'is-dimmed' : ''
    ].filter(Boolean).join(' ');
    const tipTitle = `${node.name} (${readoutText})`;
    return `
      <button type="button"
        class="${cls}"
        data-topo-legend="${esc(node.nodeId)}"
        title="${esc(tipTitle)}"
        style="--led-color:${node.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(node.name)}</span>
        <span class="host-mem-chip-gb">${esc(readoutText)}</span>
      </button>
    `;
  };

  const hostChipHtml = hostNode ? makeChip(hostNode, tf('{0} 端口', hostNode.ports.length)) : '';
  const vmChipsHtml = vmNodes.length
    ? vmNodes
        .map((r) => {
          const readout = !r.running
            ? t('已关机')
            : fmtTotalKbps(
                r.ports.reduce((s, p) => s + parseRateKbps(p.tx), 0),
                r.ports.reduce((s, p) => s + parseRateKbps(p.rx), 0)
              );
          return makeChip(r, readout, r.running ? '' : 'is-off');
        })
        .join('')
    : `<div class="host-gpu-empty-note">${t('当前无虚拟机网络端口')}</div>`;

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host">
        ${hostChipHtml}
      </div>
      <div class="host-led-legend host-led-vm-scroll">
        ${vmChipsHtml}
      </div>
    </div>
  `;
}

export let latestHostTopo = null;

export function isCuttableTopoEdge(edge) {
  if (!edge || hostState.isLive || hostState.mockNetVms) return false;
  return edge.kind === 'vm-live' || edge.kind === 'vm-off';
}

export function sampleTopoEdgePoints(e) {
  const pts = [];
  const evalCubic = (x0, y0, cx1, cy1, cx2, cy2, x3, y3, steps = 14) => {
    for (let i = 0; i <= steps; i++) {
      const t = i / steps;
      const mt = 1 - t;
      pts.push({
        x: mt ** 3 * x0 + 3 * mt ** 2 * t * cx1 + 3 * mt * t ** 2 * cx2 + t ** 3 * x3,
        y: mt ** 3 * y0 + 3 * mt ** 2 * t * cy1 + 3 * mt * t ** 2 * cy2 + t ** 3 * y3
      });
    }
  };
  const span = Math.abs(e.x2 - e.x1);
  const dx = e.kind === 'switch-to-host'
    ? Math.min(Math.max(40, span * 0.78), Math.max(40, span * (0.48 + (e.tapIdx || 0) * 0.08)))
    : Math.max(40, span * 0.48);
  const dir = e.x2 >= e.x1 ? 1 : -1;
  evalCubic(e.x1, e.y1, e.x1 + dir * dx, e.y1, e.x2 - dir * dx, e.y2, e.x2, e.y2, 16);
  return pts;
}

function topoSegmentsIntersect(p1, p2, p3, p4) {
  const ccw = (a, b, c) => (c.y - a.y) * (b.x - a.x) - (b.y - a.y) * (c.x - a.x);
  const d1 = ccw(p3, p4, p1);
  const d2 = ccw(p3, p4, p2);
  const d3 = ccw(p1, p2, p3);
  const d4 = ccw(p1, p2, p4);
  if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) {
    return true;
  }
  return false;
}

export function topoPolylineCrossesEdge(knifePts, edge) {
  if (!Array.isArray(knifePts) || knifePts.length < 2) return false;
  const edgePts = edge._samplePts || (edge._samplePts = sampleTopoEdgePoints(edge));
  for (let i = 0; i < knifePts.length - 1; i++) {
    const k1 = knifePts[i];
    const k2 = knifePts[i + 1];
    const kMinX = Math.min(k1.x, k2.x);
    const kMaxX = Math.max(k1.x, k2.x);
    const kMinY = Math.min(k1.y, k2.y);
    const kMaxY = Math.max(k1.y, k2.y);
    for (let j = 0; j < edgePts.length - 1; j++) {
      const e1 = edgePts[j];
      const e2 = edgePts[j + 1];
      if (Math.max(e1.x, e2.x) < kMinX || Math.min(e1.x, e2.x) > kMaxX || Math.max(e1.y, e2.y) < kMinY || Math.min(e1.y, e2.y) > kMaxY) {
        continue;
      }
      if (topoSegmentsIntersect(k1, k2, e1, e2)) return true;
    }
  }
  return false;
}

export const MAX_TOPO_WIRE_HISTORY = 16;

export function captureMockVmPortState(portId) {
  const adapter = ensureMockVmAdapters().find((a) => a.portId === portId);
  if (!adapter) return null;
  const sw = adapter.switchId ? (hostState.switches || []).find((s) => s.id === adapter.switchId) : null;
  return {
    portId: adapter.portId,
    vmName: adapter.vmName,
    portName: adapter.name,
    isConnected: Boolean(sw),
    switchId: sw ? sw.id : null,
    switchName: sw ? sw.name : null
  };
}

function pushBoundedWireHistory(stack, step) {
  stack.push(step);
  while (stack.length > MAX_TOPO_WIRE_HISTORY) stack.shift();
}

export function recordTopoWireUserAction(items) {
  if (!Array.isArray(items) || items.length === 0) return;
  if (!Array.isArray(hostState.topoWireUndoStack)) hostState.topoWireUndoStack = [];
  if (!Array.isArray(hostState.topoWireRedoStack)) hostState.topoWireRedoStack = [];
  pushBoundedWireHistory(hostState.topoWireUndoStack, { items: items.slice() });
  hostState.topoWireRedoStack.length = 0;
}

export function executeTopoWireHistory(isRedo) {
  if (hostState.isLive || hostState.mockNetVms) return false;
  if (!Array.isArray(hostState.topoWireUndoStack)) hostState.topoWireUndoStack = [];
  if (!Array.isArray(hostState.topoWireRedoStack)) hostState.topoWireRedoStack = [];
  const stack = isRedo ? hostState.topoWireRedoStack : hostState.topoWireUndoStack;
  const opposite = isRedo ? hostState.topoWireUndoStack : hostState.topoWireRedoStack;
  if (stack.length === 0) return false;

  while (stack.length > 0) {
    const step = stack.pop();
    const executable = [];
    const skipped = [];

    for (const item of step.items || []) {
      const target = isRedo ? item.after : item.before;
      const live = captureMockVmPortState(item.portId);
      if (!live) {
        skipped.push({ kind: 'missing-adapter', vmName: item.vmName, portName: item.portName, switchName: target?.switchName || null });
        continue;
      }
      if (target?.isConnected) {
        const liveSw = (hostState.switches || []).find((s) => s.id === target.switchId);
        if (!liveSw) {
          skipped.push({ kind: 'missing-switch', vmName: live.vmName, portName: live.portName, switchName: target.switchName || null });
          continue;
        }
        if (live.isConnected && live.switchId === liveSw.id) {
          skipped.push({ kind: 'already-target', vmName: live.vmName, portName: live.portName, switchName: liveSw.name });
          continue;
        }
        executable.push({
          portId: live.portId,
          vmName: live.vmName,
          portName: live.portName,
          current: { isConnected: live.isConnected, switchId: live.switchId, switchName: live.switchName },
          target: { isConnected: true, switchId: liveSw.id, switchName: liveSw.name }
        });
      } else {
        if (!live.isConnected) {
          skipped.push({ kind: 'already-target', vmName: live.vmName, portName: live.portName, switchName: null });
          continue;
        }
        executable.push({
          portId: live.portId,
          vmName: live.vmName,
          portName: live.portName,
          current: { isConnected: live.isConnected, switchId: live.switchId, switchName: live.switchName },
          target: { isConnected: false, switchId: null, switchName: null }
        });
      }
    }

    if (executable.length === 0 && skipped.length > 0 && skipped.every((s) => s.kind === 'already-target') && stack.length > 0) {
      continue;
    }

    if (executable.length === 0) {
      const missingSw = skipped.find((s) => s.kind === 'missing-switch');
      const missingAdapter = skipped.find((s) => s.kind === 'missing-adapter');
      if (missingSw) {
        hostState.notice = {
          severity: 'warning',
          text: tf(isRedo ? '目标交换机“{0}”已不存在，无法重做' : '原交换机“{0}”已不存在，无法撤回', missingSw.switchName || t('未知'))
        };
      } else if (missingAdapter) {
        hostState.notice = {
          severity: 'warning',
          text: t(isRedo ? '对应虚拟机网卡已不存在，无法重做' : '对应虚拟机网卡已不存在，无法撤回')
        };
      }
      return true;
    }

    const applied = [];
    for (const op of executable) {
      if (connectVmPortToSwitch(op.portId, op.target.isConnected ? op.target.switchId : null)) {
        applied.push(
          isRedo
            ? { portId: op.portId, vmName: op.vmName, portName: op.portName, before: op.current, after: op.target }
            : { portId: op.portId, vmName: op.vmName, portName: op.portName, before: op.target, after: op.current }
        );
      }
    }

    if (applied.length > 0) {
      pushBoundedWireHistory(opposite, { items: applied });
      const invalidSkips = skipped.filter((s) => s.kind === 'missing-switch' || s.kind === 'missing-adapter').length;
      if (invalidSkips > 0) {
        hostState.notice = {
          severity: 'warning',
          text: tf(isRedo ? '已重做 {0} 条连线，跳过 {1} 条失效项' : '已撤回 {0} 条连线，跳过 {1} 条失效项', applied.length, invalidSkips)
        };
      } else if (applied.length === 1) {
        const only = executable[0];
        hostState.notice = {
          severity: 'success',
          text: only.target.isConnected
            ? tf(isRedo ? '已重做，已将“{0}”的“{1}”连接到“{2}”' : '已撤回，已将“{0}”的“{1}”连接到“{2}”', only.vmName, only.portName, only.target.switchName || t('未知'))
            : tf(isRedo ? '已重做，已断开“{0}”的“{1}”连接' : '已撤回，已断开“{0}”的“{1}”连接', only.vmName, only.portName)
        };
      } else {
        hostState.notice = {
          severity: 'success',
          text: tf(isRedo ? '已重做 {0} 条连线' : '已撤回 {0} 条连线', applied.length)
        };
      }
    }
    return true;
  }

  return false;
}

export function connectVmPortToSwitch(portId, nextSwitchId) {
  const adapter = ensureMockVmAdapters().find((a) => a.portId === portId);
  if (!adapter) return false;
  const nextSw = nextSwitchId ? (hostState.switches || []).find((s) => s.id === nextSwitchId) : null;
  if ((adapter.switchId || null) === (nextSw?.id || null)) return false;
  adapter.switchId = nextSw ? nextSw.id : null;
  if (!nextSw) {
    adapter.ip = '--';
    adapter.tx = '0 Kbps';
    adapter.rx = '0 Kbps';
  } else {
    const seed = adapter.id.charCodeAt(adapter.id.length - 1) % 30;
    if (nextSw.subnetPrefix) {
      adapter.ip = nextSw.subnetPrefix.replace(/0\/\d+$/, String(12 + seed));
    } else if (nextSw.mode === 'Bridge') {
      adapter.ip = `192.168.1.${115 + seed}`;
    } else {
      adapter.ip = `10.20.0.${11 + seed}`;
    }
    if (adapter.tx === '0 Kbps') adapter.tx = '180 Kbps';
    if (adapter.rx === '0 Kbps') adapter.rx = '640 Kbps';
  }
  syncSwitchEndpointsFromAdapters();
  return true;
}

export function bindWmiSwitchToNic(switchId, nicId) {
  const sw = (hostState.switches || []).find((s) => s.id === switchId);
  const nic = (hostState.nics || []).find((n) => n.id === nicId);
  if (!sw || isHcnSwitch(sw) || !nic || !nic.canBridge) return { ok: false, reason: t('该网卡不支持桥接') };
  const occupiedBy = (hostState.switches || []).find(
    (other) => other.id !== sw.id && other.mode === 'Bridge' && other.upstream === nic.description
  );
  if (occupiedBy) {
    return { ok: false, reason: tf('物理网卡“{0}”已被“{1}”占用', nic.name, occupiedBy.name) };
  }
  sw.mode = 'Bridge';
  sw.switchKind = 'External';
  sw.natEngine = 'None';
  sw.subnetPrefix = null;
  sw.upstream = nic.description;
  delete hostState.switchEditDrafts[sw.id];
  return { ok: true, sw, nic };
}

export function attachWmiSwitchToHost(switchId) {
  const sw = (hostState.switches || []).find((s) => s.id === switchId);
  if (!sw || isHcnSwitch(sw)) return { ok: false, reason: t('系统托管交换机不支持修改宿主接入') };
  if (sw.mode === 'NAT' || sw.allowManagementOs) return { ok: false, reason: '' };
  sw.allowManagementOs = true;
  if (sw.mode === 'Isolated') {
    sw.switchKind = 'Internal';
    sw.upstream = t('宿主与虚拟机二层互通');
  }
  if (!sw.hostIpv4) {
    sw.hostIpv4 = sw.mode === 'Bridge' ? '192.168.1.120' : '10.20.0.1';
  }
  delete hostState.switchEditDrafts[sw.id];
  return { ok: true, sw };
}

export function applyTopoEdgeCut(edge) {
  if (!isCuttableTopoEdge(edge)) return false;
  if (edge.kind === 'vm-live' || edge.kind === 'vm-off') {
    return connectVmPortToSwitch(edge.toPortId, null);
  }
  if (edge.kind === 'bridge' && String(edge.toId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.toId.slice(3));
    if (!sw || isHcnSwitch(sw)) return false;
    sw.mode = 'Isolated';
    sw.switchKind = sw.allowManagementOs ? 'Internal' : 'Private';
    sw.natEngine = 'None';
    sw.subnetPrefix = null;
    sw.upstream = sw.allowManagementOs ? t('宿主与虚拟机二层互通') : t('仅虚拟机之间二层互通');
    delete hostState.switchEditDrafts[sw.id];
    return true;
  }
  if (edge.kind === 'switch-to-host' && String(edge.fromId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.fromId.slice(3));
    if (!sw || isHcnSwitch(sw)) return false;
    sw.allowManagementOs = false;
    sw.hostIpv4 = '';
    delete hostState.switchEditDrafts[sw.id];
    return true;
  }
  if ((edge.kind === 'host-internal' || edge.kind === 'host-nat-out') && String(edge.toId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.toId.slice(3));
    if (!sw || isHcnSwitch(sw)) return false;
    sw.mode = 'Isolated';
    sw.switchKind = 'Private';
    sw.natEngine = 'None';
    sw.subnetPrefix = null;
    sw.allowManagementOs = false;
    sw.hostIpv4 = '';
    sw.upstream = t('仅虚拟机之间二层互通');
    delete hostState.switchEditDrafts[sw.id];
    return true;
  }
  return false;
}

function compensateHostTopoViewportAnchor(prevTopo, nextTopo) {
  if (!prevTopo || !nextTopo || hostState.topoAutoFit) return;
  const z = Number(hostState.topoZoom) || 1;
  const prevSw = prevTopo.switchNodes || [];
  const nextSwById = new Map((nextTopo.switchNodes || []).map((n) => [n.nodeId, n]));
  const nextVmById = new Map((nextTopo.rightNodes || []).map((n) => [n.nodeId, n]));
  const selectedId = hostState.selectedTopoNode;

  const tryAnchor = (oldNode, newNode) => {
    if (!oldNode || !newNode) return false;
    const dx = (oldNode.x - newNode.x) * z;
    const dy = (oldNode.y - newNode.y) * z;
    if (Math.abs(dx) > 0.01 || Math.abs(dy) > 0.01) {
      hostState.topoPanX = (Number(hostState.topoPanX) || 0) + dx;
      hostState.topoPanY = (Number(hostState.topoPanY) || 0) + dy;
    }
    return true;
  };

  const sameSwitchZone = (a, b) => (a?.sw?.mode === 'Bridge') === (b?.sw?.mode === 'Bridge');

  if (selectedId) {
    const oldSelSw = prevSw.find((n) => n.nodeId === selectedId);
    const newSelSw = oldSelSw ? nextSwById.get(selectedId) : null;
    if (oldSelSw && newSelSw && sameSwitchZone(oldSelSw, newSelSw)) {
      tryAnchor(oldSelSw, newSelSw);
      return;
    }
    const oldSelVm = (prevTopo.rightNodes || []).find((n) => n.nodeId === selectedId);
    const newSelVm = oldSelVm ? nextVmById.get(selectedId) : null;
    if (tryAnchor(oldSelVm, newSelVm)) return;
  }

  for (const oldNode of prevSw.filter((n) => n.sw?.mode !== 'Bridge')) {
    const nextNode = nextSwById.get(oldNode.nodeId);
    if (nextNode && sameSwitchZone(oldNode, nextNode) && tryAnchor(oldNode, nextNode)) return;
  }
  for (const oldNode of prevTopo.rightNodes || []) {
    if (tryAnchor(oldNode, nextVmById.get(oldNode.nodeId))) return;
  }
  for (const oldNode of prevSw) {
    const nextNode = nextSwById.get(oldNode.nodeId);
    if (nextNode && sameSwitchZone(oldNode, nextNode) && tryAnchor(oldNode, nextNode)) return;
  }
  if (prevTopo.hostNode && nextTopo.hostNode) {
    tryAnchor(prevTopo.hostNode, nextTopo.hostNode);
  }
}

export function renderHostNetworkOverview() {
  const prevTopo = latestHostTopo;
  const topo = buildHostNetworkTopology();
  compensateHostTopoViewportAnchor(prevTopo, topo);
  latestHostTopo = topo;
  const cardStyle = topo.cardStyle || 'fluent-unified';
  const styleCls = topo.isFluent ? 'is-style-fluent-unified' : `is-style-${cardStyle}`;
  const chromeCls = topo.chromeMode === 'borderless-cols'
    ? 'is-chrome-borderless'
    : topo.chromeMode === 'subtle-frame'
      ? 'is-chrome-subtle'
      : 'is-chrome-legacy';
  const focusId = getHostTopoFocusId();
  const focusSets = computeHostTopoFocusSets(topo, focusId);
  const isHostContextFocus = focusId === 'host-os';
  const isFullscreen = Boolean(hostState.topoFullscreen);

  const orderedEdges = [...topo.edges].sort((a, b) => {
    const af = Boolean(focusSets) && focusSets.activeEdges.has(a.id) ? 1 : 0;
    const bf = Boolean(focusSets) && focusSets.activeEdges.has(b.id) ? 1 : 0;
    return af - bf;
  });

  const buildEdgePath = (e) => {
    const span = Math.abs(e.x2 - e.x1);
    const dx = e.kind === 'switch-to-host'
      ? Math.min(Math.max(40, span * 0.78), Math.max(40, span * (0.48 + (e.tapIdx || 0) * 0.08)))
      : Math.max(40, span * 0.48);
    const dir = e.x2 >= e.x1 ? 1 : -1;
    return `M ${e.x1} ${e.y1} C ${e.x1 + dir * dx} ${e.y1}, ${e.x2 - dir * dx} ${e.y2}, ${e.x2} ${e.y2}`;
  };

  const renderEdgeMarkup = (e) => {
    const d = buildEdgePath(e);
    const isFocused = Boolean(focusSets) && focusSets.activeEdges.has(e.id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryEdges?.has(e.id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    const cls = [
      'host-topo-edge',
      `is-${e.kind}`,
      !e.active ? 'is-vm-off' : '',
      isFocused ? 'is-focused' : '',
      isSecondary ? 'is-secondary-focused' : '',
      isDimmed ? 'is-dimmed' : ''
    ]
      .filter(Boolean)
      .join(' ');
    return `
      <g class="${cls}" data-topo-edge="${esc(e.id)}">
        <path class="host-topo-path" d="${d}" stroke="${e.color}" />
        <circle class="host-topo-dot" cx="${e.x1}" cy="${e.y1}" r="3" fill="${e.color}" />
        <circle class="host-topo-dot" cx="${e.x2}" cy="${e.y2}" r="3" fill="${e.color}" />
      </g>
    `;
  };

  const fgWiresSvg = orderedEdges.map(renderEdgeMarkup).join('');

  const evalCubicPt = (e, t) => {
    const dx = Math.max(40, Math.abs(e.x2 - e.x1) * 0.48);
    const c1x = e.x1 + dx;
    const c2x = e.x2 - dx;
    const mt = 1 - t;
    return {
      x: Math.round(mt ** 3 * e.x1 + 3 * mt ** 2 * t * c1x + 3 * mt * t ** 2 * c2x + t ** 3 * e.x2),
      y: Math.round(mt ** 3 * e.y1 + 3 * mt ** 2 * t * e.y1 + 3 * mt * t ** 2 * e.y2 + t ** 3 * e.y2)
    };
  };

  const pillItems = orderedEdges
    .filter((e) => e.label && (e.kind === 'switch-to-host' || e.kind === 'host-nat-out' || e.kind === 'host'))
    .map((e) => ({
      e,
      pillW: Math.min(114, Math.max(66, Math.round(e.label.length * 6.4 + 16))),
      pillH: 19
    }));

  const placedPillBoxes = [];
  const hasBoxConflict = (cx, cy, w, h) => {
    const padX = 4;
    const padY = 3;
    const l1 = cx - w / 2 - padX;
    const r1 = cx + w / 2 + padX;
    const t1 = cy - h / 2 - padY;
    const b1 = cy + h / 2 + padY;
    return placedPillBoxes.some((b) => l1 < b.r && r1 > b.l && t1 < b.b && b1 > b.t);
  };

  const bridgeEdges = orderedEdges.filter((ed) => ed.kind === 'bridge');
  const evalBridgeWireYAtX = (be, targetX) => {
    let bestY = (be.y1 + be.y2) / 2;
    let bestDx = Infinity;
    for (let step = 0.05; step <= 0.95; step += 0.05) {
      const pt = evalCubicPt(be, step);
      const dx = Math.abs(pt.x - targetX);
      if (dx < bestDx) {
        bestDx = dx;
        bestY = pt.y;
      }
    }
    return bestY;
  };
  const hasBridgeWireConflict = (cx, cy, h) => {
    const halfClear = h / 2 + 10;
    return bridgeEdges.some((be) => {
      if (cx < Math.min(be.x1, be.x2) || cx > Math.max(be.x1, be.x2)) return false;
      return Math.abs(cy - evalBridgeWireYAtX(be, cx)) < halfClear;
    });
  };

  const pillsSvg = pillItems
    .map(({ e, pillW, pillH }) => {
      let mx;
      let my;
      if (e.kind === 'switch-to-host') {
        if (Number.isFinite(e.laneX)) {
          mx = Math.round(e.laneX);
          const frac = e.tapCount > 1 ? 0.24 + (e.tapIdx / (e.tapCount - 1)) * 0.46 : 0.45;
          my = Math.round(e.y1 + (e.y2 - e.y1) * frac);
          if (hasBoxConflict(mx, my, pillW, pillH) || hasBridgeWireConflict(mx, my, pillH)) {
            const steps = [0.22, 0.34, 0.48, 0.62, 0.74, 0.84, 0.14, 0.9];
            let placedClean = false;
            for (const step of steps) {
              const candY = Math.round(e.y1 + (e.y2 - e.y1) * step);
              if (!hasBoxConflict(mx, candY, pillW, pillH) && !hasBridgeWireConflict(mx, candY, pillH)) {
                my = candY;
                placedClean = true;
                break;
              }
            }
            if (!placedClean) {
              for (const step of steps) {
                const candY = Math.round(e.y1 + (e.y2 - e.y1) * step);
                if (!hasBoxConflict(mx, candY, pillW, pillH)) {
                  my = candY;
                  break;
                }
              }
            }
          }
        } else {
          mx = Math.round(e.x1);
          my = Math.round((e.y1 + e.y2) / 2) - 4;
        }
      } else {
        const baseT = Number.isFinite(e.pillT) ? e.pillT : 0.5;
        const candidates = [baseT, 0.2, 0.8, 0.34, 0.66, 0.42, 0.58, 0.27, 0.73];
        const calcConflictArea = (cx, cy, w, h) => {
          const l1 = cx - w / 2 - 4;
          const r1 = cx + w / 2 + 4;
          const t1 = cy - h / 2 - 3;
          const b1 = cy + h / 2 + 3;
          return placedPillBoxes.reduce((sum, b) => {
            const ox = Math.min(r1, b.r) - Math.max(l1, b.l);
            const oy = Math.min(b1, b.b) - Math.max(t1, b.t);
            return sum + (ox > 0 && oy > 0 ? ox * oy : 0);
          }, 0);
        };
        let picked = evalCubicPt(e, baseT);
        let minArea = calcConflictArea(picked.x, picked.y, pillW, pillH);
        if (minArea > 0) {
          for (const t of candidates) {
            const pt = evalCubicPt(e, t);
            const area = calcConflictArea(pt.x, pt.y, pillW, pillH);
            if (area === 0) {
              picked = pt;
              break;
            }
            if (area < minArea) {
              minArea = area;
              picked = pt;
            }
          }
        }
        mx = picked.x;
        my = picked.y;
      }
      placedPillBoxes.push({ l: mx - pillW / 2, r: mx + pillW / 2, t: my - pillH / 2, b: my + pillH / 2 });
      const isFocused = Boolean(focusSets) && focusSets.activeEdges.has(e.id);
      const isSecondary = !isFocused && Boolean(focusSets?.secondaryEdges?.has(e.id));
      const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
      const cls = ['host-topo-edge-pill', topo.isFluent ? 'is-flat' : '', `is-${e.kind}`, isFocused ? 'is-focused' : '', isSecondary ? 'is-secondary-focused' : '', isDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      const pillX = (-pillW / 2).toFixed(1);
      const pillRx = topo.isFluent ? 4 : 10;
      return `
        <g class="${cls}" data-topo-edge="${esc(e.id)}" transform="translate(${mx}, ${my})">
          <rect x="${pillX}" y="-9.5" width="${pillW}" height="19" rx="${pillRx}" />
          <text x="0" y="3.5" text-anchor="middle">${esc(e.label)}</text>
        </g>
      `;
    })
    .join('');

  const pathsSvg = `
    <g class="host-topo-wires-layer">${fgWiresSvg}</g>
  `;

  const colHeadersHtml = topo.showColHeaders
    ? (topo.cols || [])
        .map(
          (col) => `
      <div class="host-topo-col-title" style="left:${col.x}px;top:${topo.colHeadY}px;width:${col.w}px;">
        <span>${esc(col.title)}</span>
        <span class="host-topo-col-count">${col.count}</span>
      </div>`
        )
        .join('')
    : '';

  const renderTopoAdapterBodyHtml = ({ icon, isSwitchIcon, title, badge, headActionHtml = '', subText = '', subRightHtml = '', footLeft = '', footLeftHtml = '', footRight = '', footLeftError = false, compactTwoRow = false }) => `
    <div class="host-topo-node-head">
      <span class="host-topo-node-icon${isSwitchIcon ? ' is-switch' : ''}"><span class="fi">${icon}</span></span>
      <span class="host-topo-node-title" title="${esc(t(title))}">${esc(t(title))}</span>
      ${badge ? `<span class="vm-badge is-mini"><span class="vm-badge-text">${esc(t(badge))}</span></span>` : ''}
      ${headActionHtml}
    </div>
    ${compactTwoRow ? '' : `
    <div class="host-topo-node-sub-row">
      <span class="host-topo-node-sub" title="${esc(subText)}">${esc(subText)}</span>
      ${subRightHtml}
    </div>`}
    <div class="host-topo-node-foot">
      ${
        footLeftHtml
          ? `<span class="host-topo-meta host-topo-meta-tags" title="${esc(footLeft)}">${footLeftHtml}</span>`
          : `<span class="host-topo-meta${footLeftError ? ' is-error' : ''}" title="${esc(footLeft)}">${esc(footLeft)}</span>`
      }
      <span class="host-topo-rate">${esc(footRight)}</span>
    </div>
  `;

  const nicsHtml = topo.nicNodes
    .map((n) => {
      const { nic } = n;
      const isSelected = hostState.selectedTopoNode === n.nodeId;
      const isOrigin = Boolean(focusId) && focusId === n.nodeId;
      const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(n.nodeId);
      const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(n.nodeId));
      const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
      const cls = ['host-topo-node', styleCls, 'is-nic', isSelected ? 'is-selected' : '', isOrigin ? 'is-focus-origin' : '', isFocused ? 'is-focused' : '', isSecondary ? 'is-secondary-focused' : '', isDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      const rateStr = formatCompactRate(nic.sendRate, nic.recvRate, 'arrow-compact');
      return `
        <div class="${cls}" tabindex="0" role="button" aria-pressed="${isSelected}" data-topo-node="${esc(n.nodeId)}" style="left:${n.x}px;top:${n.y}px;width:${n.w}px;height:${n.h}px;--topo-accent:${n.mediaColor};">
          ${renderTopoAdapterBodyHtml({
            icon: n.icon,
            isSwitchIcon: false,
            title: nic.name,
            badge: nic.linkUp ? n.mediaLabel : t('已断开'),
            subText: nic.description,
            footLeft: '',
            footRight: rateStr
          })}
        </div>
      `;
    })
    .join('');

  const switchesHtml = topo.switchNodes
    .map((s) => {
      const { sw } = s;
      const isSelected = hostState.selectedTopoNode === s.nodeId;
      const isOrigin = Boolean(focusId) && focusId === s.nodeId;
      const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(s.nodeId);
      const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(s.nodeId));
      const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
      const cls = ['host-topo-node', styleCls, 'is-switch', isSelected ? 'is-selected' : '', isOrigin ? 'is-focus-origin' : '', isFocused ? 'is-focused' : '', isSecondary ? 'is-secondary-focused' : '', isDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      const footLeft = sw.stateError ? t('读取异常') : (s.footLeft || '');
      const footLeftHtml = !sw.stateError && Array.isArray(s.footTags) && s.footTags.length
        ? s.footTags.map((tag) => `<span class="host-topo-mini-tag">${esc(tag)}</span>`).join('')
        : '';
      const rateStr = formatCompactRate(sw.sendRate, sw.recvRate, 'arrow-compact');
      const isEditingSw = hostState.topoInspector?.kind === 'switch' && hostState.topoInspector.switchId === sw.id;
      const headActionHtml = !isHcnSwitch(sw)
        ? `<button type="button" class="host-topo-sw-gear${isEditingSw ? ' is-active' : ''}" data-topo-edit="${esc(sw.id)}" title="${esc(t('设置'))}" aria-label="${esc(t('设置'))}"><span class="fi">&#xE713;</span></button>`
        : '';
      return `
        <div class="${cls}" tabindex="0" role="button" aria-pressed="${isSelected}" data-topo-node="${esc(s.nodeId)}" style="left:${s.x}px;top:${s.y}px;width:${s.w}px;height:${s.h}px;--topo-accent:${s.modeColor};">
          ${renderTopoAdapterBodyHtml({
            icon: '&#xE774;',
            isSwitchIcon: true,
            title: sw.name,
            badge: s.modeLabel,
            headActionHtml,
            footLeft,
            footLeftHtml,
            footLeftError: Boolean(sw.stateError),
            footRight: rateStr,
            compactTwoRow: true
          })}
        </div>
      `;
    })
    .join('');

  const renderHostOrVmNodeHtml = (r) => {
    const isSelected = hostState.selectedTopoNode === r.nodeId;
    const isOrigin = Boolean(focusId) && focusId === r.nodeId;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(r.nodeId);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(r.nodeId));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    const hasActivePort = Boolean(focusSets?.isPortFocus) && focusSets.focusedPortOwner === r.nodeId;
    const cls = [
      'host-topo-node',
      'is-container',
      styleCls,
      r.kind === 'host' ? 'is-host' : 'is-vm',
      r.hasRouteBus ? 'has-route-bus' : '',
      !r.running ? 'is-off' : '',
      isSelected ? 'is-selected' : '',
      isOrigin ? 'is-focus-origin' : '',
      isFocused ? 'is-focused' : '',
      isSecondary ? 'is-secondary-focused' : '',
      hasActivePort ? 'has-active-port' : '',
      isDimmed ? 'is-dimmed' : ''
    ]
      .filter(Boolean)
      .join(' ');
    const internalRoutesSvg = r.kind === 'host' && Array.isArray(r.internalRoutes) && r.internalRoutes.length
      ? `
        <svg class="host-topo-internal-svg" width="${r.w}" height="${r.h}">
          ${r.internalRoutes
            .map((ir) => {
              const irFocused = Boolean(focusSets) && focusSets.activeEdges.has(ir.id);
              const irSecondary = !irFocused && Boolean(focusSets?.secondaryEdges?.has(ir.id));
              const irDimmed = Boolean(focusSets) && !irFocused && !irSecondary;
              const irCls = [
                'host-topo-edge',
                'host-topo-internal-edge',
                ir.isPrimary ? 'is-primary' : 'is-backup',
                irFocused ? 'is-focused' : '',
                irSecondary ? 'is-secondary-focused' : '',
                irDimmed ? 'is-dimmed' : ''
              ]
                .filter(Boolean)
                .join(' ');
              const dots = (ir.sourceDots || [])
                .map((dt) => `<circle class="host-topo-dot" cx="${dt.x}" cy="${dt.y}" r="3" fill="${ir.color}" />`)
                .join('');
              const endDot = ir.endDot
                ? `<circle class="host-topo-dot" cx="${ir.endDot.x}" cy="${ir.endDot.y}" r="${ir.isPrimary ? 3 : 2.5}" fill="${ir.color}" />`
                : '';
              return `
                <g class="${irCls}" data-topo-edge="${esc(ir.id)}">
                  <path class="host-topo-path" d="${ir.d}" stroke="${ir.color}" ${ir.isPrimary ? '' : 'stroke-dasharray="3 3"'} />
                  ${dots}
                  ${endDot}
                </g>
              `;
            })
            .join('')}
        </svg>
      `
      : '';
    const portsHtml = !r.ports.length
      ? `<div class="host-topo-port-card ${styleCls} is-empty-port"><span>${r.kind === 'host' ? t('无宿主机网络接口') : t('未添加网卡')}</span></div>`
      : r.ports
          .map((p) => {
            const pSelected = hostState.selectedTopoNode === p.id;
            const pOrigin = Boolean(focusId) && focusId === p.id;
            const pFocused = Boolean(focusSets) && focusSets.activeNodes.has(p.id);
            const pSecondary = !pFocused && Boolean(focusSets?.secondaryNodes?.has(p.id));
            const pDimmed = Boolean(focusSets) && !pFocused && !pSecondary;
            const pCls = [
              'host-topo-port-card',
              styleCls,
              p.active ? '' : 'is-off',
              pSelected ? 'is-selected' : '',
              pOrigin ? 'is-focus-origin' : '',
              pFocused ? 'is-focused' : '',
              pSecondary ? 'is-secondary-focused' : '',
              pDimmed ? 'is-dimmed' : ''
            ]
              .filter(Boolean)
              .join(' ');
            const portAccent = p.accentColor || r.color;
            const subRightVal = p.metricText || p.subRightText || '';
            const metricHtml = subRightVal
              ? `<span class="host-topo-metric${p.isPrimaryExit ? ' is-primary' : ''}">${esc(subRightVal)}</span>`
              : '';
            return `
              <div class="${pCls}" tabindex="0" role="button" aria-pressed="${pSelected}" data-topo-node="${esc(p.id)}" style="--topo-accent:${portAccent};">
                ${renderTopoAdapterBodyHtml({
                  icon: p.icon || '&#xE839;',
                  isSwitchIcon: Boolean(p.isSwitchIcon),
                  title: p.name,
                  badge: p.badgeLabel || '',
                  subText: p.subText || p.switchName || '',
                  subRightHtml: metricHtml,
                  footLeft: p.ipText || '--',
                  footRight: p.rateText || ''
                })}
              </div>
            `;
          })
          .join('');

    return `
      <div class="${cls}" tabindex="0" role="button" aria-pressed="${isSelected}" data-topo-node="${esc(r.nodeId)}" style="left:${r.x}px;top:${r.y}px;width:${r.w}px;height:${r.h}px;--topo-accent:${r.color};">
        ${internalRoutesSvg}
        <div class="host-topo-node-head host-topo-container-head">
          <span class="host-topo-node-swatch" style="background:${r.color};"></span>
          <span class="host-topo-node-title">${esc(t(r.name))}</span>
          ${r.kind === 'host' ? '' : `<span class="vm-badge is-mini"><span class="vm-badge-text">${r.running ? t('运行中') : t('已关机')}</span></span>`}
        </div>
        <div class="host-topo-ports">${portsHtml}</div>
      </div>
    `;
  };

  const centerHostHtml = topo.hostNode ? renderHostOrVmNodeHtml(topo.hostNode) : '';
  const rightHtml = topo.rightNodes.map(renderHostOrVmNodeHtml).join('');
  const placeholdersHtml = (topo.placeholders || [])
    .map(
      (p) => `
      <div class="host-topo-node ${styleCls} is-empty" style="left:${p.x}px;top:${p.y}px;width:${p.w}px;height:${p.h}px;">
        <div class="host-topo-node-head"><span class="host-topo-node-title">${esc(p.title)}</span></div>
        <div class="host-topo-node-sub">${esc(p.sub)}</div>
      </div>`
    )
    .join('');

  const zoomPct = Math.round((Number(hostState.topoZoom) || 1) * 100);
  const panX = Number(hostState.topoPanX) || 0;
  const panY = Number(hostState.topoPanY) || 0;
  const zoomVal = Number(hostState.topoZoom) || 1;

  const renderHostTopoInspectorHtml = () => {
    const insp = hostState.topoInspector;
    if (!insp) return '';

    const closeBtnHtml = `<button type="button" class="host-topo-drawer-close" data-topo-drawer-close="1" title="${t('关闭')}" aria-label="${t('关闭')}"><span class="fi">&#xE711;</span></button>`;

    if (insp.kind === 'create-switch') {
      const draft = hostState.switchCreateDraft;
      const availNics = getAvailableUpstreamNics(draft.mode, null);
      if ((draft.mode === 'Bridge' || draft.mode === 'NAT') && !availNics.some((n) => n.description === draft.upstream)) {
        draft.upstream = availNics[0]?.description || '';
      }
      const validation = validateSwitchConfig(draft, { isCreate: true });
      const needUpstream = draft.mode === 'Bridge' || draft.mode === 'NAT';
      return `
        <div class="host-topo-drawer" data-topo-keep-open="1">
          <div class="host-topo-drawer-head">
            <div class="host-topo-drawer-title-wrap">
              <span class="host-topo-drawer-title">${t('新建交换机')}</span>
              <span class="host-topo-mini-tag">WMI</span>
            </div>
            ${closeBtnHtml}
          </div>
          <div class="host-topo-drawer-body">
            <div class="host-topo-field">
              <span class="host-topo-field-label">${t('名称')}</span>
              <input type="text" class="winui-textbox host-topo-input" id="hostSwCreateNameInput" placeholder="${t('例如：Lab Bridge')}" value="${esc(draft.name)}" />
            </div>
            <div class="host-topo-field">
              <span class="host-topo-field-label">${t('连接模式')}</span>
              <div class="isa-pill-track cols-3 host-topo-pill-track">
                <button type="button" class="isa-pill-btn ${draft.mode === 'Bridge' ? 'active' : ''}" data-sw-create-mode="Bridge">${t('桥接')}</button>
                <button type="button" class="isa-pill-btn ${draft.mode === 'NAT' ? 'active' : ''}" data-sw-create-mode="NAT">NAT</button>
                <button type="button" class="isa-pill-btn ${draft.mode === 'Isolated' ? 'active' : ''}" data-sw-create-mode="Isolated">${t('仅内网')}</button>
              </div>
            </div>
            ${needUpstream
                ? `
            <div class="host-topo-field ${hostState.switchComboOpen === 'create' ? 'has-open-combo' : ''}">
              <span class="host-topo-field-label">${t('上游物理网卡')}</span>
              ${renderUpstreamComboHtml({
                comboKey: 'create',
                selectedDesc: draft.upstream,
                availNics,
                actionAttr: 'data-sw-create-upstream-opt'
              })}
            </div>
            `
                : ''}
            <div class="host-sw-validation-bar host-topo-val-bar" id="hostSwCreateError" ${validation.error ? '' : 'hidden'}>
              <span id="hostSwCreateErrorText">${esc(validation.error)}</span>
            </div>
          </div>
          <div class="host-topo-drawer-foot" style="justify-content:flex-end;">
            <button type="button" class="winui-btn accent" id="hostSwCreateSubmitBtn" data-sw-create-submit="1" ${validation.valid ? '' : 'disabled'}>${t('创建')}</button>
          </div>
        </div>
      `;
    }

    if (insp.kind === 'switch') {
      const sw = (hostState.switches || []).find((x) => x.id === insp.switchId);
      if (!sw || isHcnSwitch(sw)) return '';

      const readOnly = false;
      const draft = getSwitchDraftFor(sw);
      const activeMode = readOnly ? sw.mode : draft.mode;
      const keepWinNat = sw.natEngine === 'WinNat' && activeMode === 'NAT';
      const activeUpstream = readOnly ? sw.upstream : draft.upstream;
      const activeMgmt = readOnly ? Boolean(sw.allowManagementOs) : Boolean(draft.allowManagementOs);
      const needUpstream = !keepWinNat && (activeMode === 'Bridge' || activeMode === 'NAT');
      const availNics = readOnly || !needUpstream ? [] : getAvailableUpstreamNics(activeMode, sw.id);
      if (!readOnly && needUpstream && !availNics.some((n) => n.description === activeUpstream)) {
        draft.upstream = availNics[0]?.description || '';
      }
      const dirty = !readOnly && isSwitchDraftDirty(sw);
      const validation = readOnly ? { valid: true, error: '' } : validateSwitchConfig(draft, { isCreate: false, targetId: sw.id, targetSwitch: sw });
      const confirmingDelete = hostState.switchDeleteConfirmId === sw.id;
      const editComboKey = `topo-edit:${sw.id}`;
      return `
        <div class="host-topo-drawer" data-topo-keep-open="1">
          <div class="host-topo-drawer-head">
            <div class="host-topo-drawer-title-wrap">
              <span class="host-topo-drawer-title" title="${esc(sw.name)}">${esc(sw.name)}</span>
              <span class="host-topo-mini-tag">WMI</span>
              ${getSwitchEngineBadge(sw) ? `<span class="host-topo-mini-tag">${esc(getSwitchEngineBadge(sw))}</span>` : ''}
            </div>
            ${closeBtnHtml}
          </div>
          <div class="host-topo-drawer-body">
            <div class="host-topo-field">
              <span class="host-topo-field-label">${t('名称')}</span>
              <input type="text" class="winui-textbox host-topo-input" id="hostSwEditNameInput" data-sw-edit-name="${esc(sw.id)}" placeholder="${t('例如：Lab Bridge')}" value="${esc(readOnly ? sw.name : (draft.name ?? sw.name))}" ${readOnly ? 'disabled' : ''} />
            </div>
            <div class="host-topo-field">
              <span class="host-topo-field-label">${t('连接模式')}</span>
              <div class="isa-pill-track cols-3 host-topo-pill-track">
                <button type="button" class="isa-pill-btn ${activeMode === 'Bridge' ? 'active' : ''}" data-sw-edit-mode="${esc(sw.id)}:Bridge" ${readOnly ? 'disabled' : ''}>${t('桥接')}</button>
                <button type="button" class="isa-pill-btn ${activeMode === 'NAT' ? 'active' : ''}" data-sw-edit-mode="${esc(sw.id)}:NAT" ${readOnly ? 'disabled' : ''}>NAT</button>
                <button type="button" class="isa-pill-btn ${activeMode === 'Isolated' ? 'active' : ''}" data-sw-edit-mode="${esc(sw.id)}:Isolated" ${readOnly ? 'disabled' : ''}>${t('仅内网')}</button>
              </div>
            </div>
            ${needUpstream
                ? `
            <div class="host-topo-field ${hostState.switchComboOpen === editComboKey ? 'has-open-combo' : ''}" data-sw-edit-target="${esc(sw.id)}">
              <span class="host-topo-field-label">${t('上游物理网卡')}</span>
              ${readOnly
                  ? `<span class="host-sw-readonly-val">${esc(t(sw.upstream) || '--')}</span>`
                  : renderUpstreamComboHtml({
                      comboKey: editComboKey,
                      selectedDesc: draft.upstream,
                      availNics,
                      actionAttr: 'data-sw-edit-upstream-opt'
                    })}
            </div>
            `
                : ''}
            <div class="host-sw-validation-bar host-topo-val-bar" id="hostSwEditError" ${!readOnly && validation.error ? '' : 'hidden'}>
              <span id="hostSwEditErrorText">${esc(!readOnly ? validation.error : '')}</span>
            </div>
            ${confirmingDelete
                ? `<div class="host-topo-note is-warn is-danger"><span>${t('删除后已接入的虚拟机网卡将变为未连接状态，且无法撤销')}</span></div>`
                : ''}
          </div>
          ${!readOnly
              ? `
          <div class="host-topo-drawer-foot is-split">
            <div class="host-topo-foot-left">
              ${confirmingDelete
                  ? `<button type="button" class="winui-btn host-sw-danger-btn" data-sw-delete-confirm="${esc(sw.id)}"><span class="fi" style="font-size:12px;">&#xE74D;</span><span>${t('确认删除')}</span></button>`
                  : `<button type="button" class="winui-btn host-sw-subtle-danger-btn" data-sw-delete-ask="${esc(sw.id)}"><span class="fi" style="font-size:12px;">&#xE74D;</span><span>${t('删除')}</span></button>`}
            </div>
            <div class="host-topo-foot-right">
              <button type="button" class="winui-btn accent" id="hostSwEditSaveBtn" data-sw-edit-save="${esc(sw.id)}" ${dirty && validation.valid ? '' : 'disabled'}>${t('保存')}</button>
            </div>
          </div>
          `
              : ''}
        </div>
      `;
    }

    return '';
  };

  // Interactive Blender-style node sockets (scoped strictly to Switch <-> VM NIC virtual cable patching)
  const topoSockets = [];
  if (!hostState.isLive && !hostState.mockNetVms) {
    (topo.switchNodes || []).forEach((s) => {
      const hasRightEdges = topo.edges.some((e) => e.fromId === s.nodeId && e.kind !== 'switch-to-host');
      topoSockets.push({
        id: `sock:sw-out:${s.sw.id}`,
        role: 'sw-out',
        ownerNodeId: s.nodeId,
        switchId: s.sw.id,
        switchName: s.sw.name,
        x: s.portOutX,
        y: s.portOutY,
        color: s.modeColor || '#3898EC',
        connected: hasRightEdges,
        title: t('拖拽端点连接到虚拟机网卡')
      });
    });
    const switchColorById = new Map((topo.switchNodes || []).map((s) => [s.sw.id, s.modeColor || '#3898EC']));
    (topo.rightNodes || []).forEach((r) => {
      (r.ports || []).forEach((p) => {
        const connectedColor = topo.edgeMode === 'switch-mode'
          ? (switchColorById.get(p.switchId) || p.accentColor || r.color)
          : (p.accentColor || r.color);
        topoSockets.push({
          id: `sock:vm-in:${p.id}`,
          role: 'vm-in',
          ownerNodeId: p.id,
          portId: p.id,
          vmName: r.name,
          portName: p.name,
          switchId: p.switchId || null,
          x: p.anchorX,
          y: p.anchorY,
          color: p.isConnected ? connectedColor : '#94A3B8',
          connected: Boolean(p.isConnected),
          title: t('拖拽端点接入或更换交换机，拉空拆线')
        });
      });
    });
  }
  topo.sockets = topoSockets;

  const socketsSvg = topoSockets
    .map((sk) => {
      const skDimmed = Boolean(focusSets) && Boolean(sk.ownerNodeId) && !focusSets.activeNodes.has(sk.ownerNodeId) && !focusSets.secondaryNodes?.has(sk.ownerNodeId);
      const cls = ['host-topo-socket', `is-${sk.role}`, sk.connected ? 'is-connected' : 'is-disconnected', skDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      return `
        <g class="${cls}" data-topo-socket="${esc(sk.id)}" style="--sock-color:${sk.color};">
          <circle class="host-topo-socket-hit" cx="${sk.x}" cy="${sk.y}" r="11"><title>${esc(sk.title)}</title></circle>
          <circle class="host-topo-socket-ring" cx="${sk.x}" cy="${sk.y}" r="6.5" />
          <circle class="host-topo-socket-core" cx="${sk.x}" cy="${sk.y}" r="3.6" />
        </g>
      `;
    })
    .join('');

  const topoInspectorHtml = renderHostTopoInspectorHtml();
  const isCreateDrawerOpen = hostState.topoInspector?.kind === 'create-switch';
  const topoAddBtnHtml = `<button type="button" class="host-topo-add-btn ${isCreateDrawerOpen ? 'is-active' : ''}" id="hostTopoCreateSwitchBtn" data-topo-keep-open="1" title="${t('新建交换机')}" aria-label="${t('新建交换机')}"><span class="fi">&#xE710;</span></button>`;

  const stageHtml = `
    <div class="host-topo-stage ${styleCls} ${chromeCls}" id="hostTopoStage">
      <div class="host-topo-pan-layer" id="hostTopoPanLayer" data-topo-w="${topo.canvasW}" data-topo-h="${topo.canvasH}" data-topo-minx="${topo.bounds.minX}" data-topo-maxx="${topo.bounds.maxX}" data-topo-miny="${topo.bounds.minY}" data-topo-maxy="${topo.bounds.maxY}" style="width:${topo.canvasW}px;height:${topo.canvasH}px;transform:translate3d(${panX}px, ${panY}px, 0) scale(${zoomVal});">
        ${colHeadersHtml}
        <svg class="host-topo-svg" width="${topo.canvasW}" height="${topo.canvasH}">${pathsSvg}</svg>
        ${nicsHtml}
        ${centerHostHtml}
        ${switchesHtml}
        ${rightHtml}
        ${placeholdersHtml}
        <svg class="host-topo-overlay-svg" id="hostTopoOverlaySvg" width="${topo.canvasW}" height="${topo.canvasH}">
          <g class="host-topo-pending-layer" id="hostTopoPendingLayer"></g>
          <g class="host-topo-sockets-layer">${socketsSvg}</g>
          <path class="host-topo-drag-wire" id="hostTopoDragWire" d="" style="display:none" />
          <circle class="host-topo-drag-dot" id="hostTopoDragDot" cx="0" cy="0" r="4.5" style="display:none" />
          <polyline class="host-topo-knife-line" id="hostTopoKnifeLine" points="" style="display:none" />
          <g class="host-topo-particle-layer" id="hostTopoParticleLayer"></g>
        </svg>
      </div>
      ${topoInspectorHtml}
      ${topoAddBtnHtml}
      <div class="host-topo-controls ${topo.isFluent ? 'is-fluent' : ''}" data-topo-keep-open="1">
        <button type="button" class="host-topo-ctrl-btn" id="hostTopoZoomOutBtn" data-topo-keep-open="1" title="${t('缩小')}" aria-label="${t('缩小')}"><span class="fi">&#xE738;</span></button>
        <button type="button" class="host-topo-ctrl-btn is-readout" id="hostTopoZoomResetBtn" data-topo-keep-open="1" title="${t('重置缩放并居中')}" aria-label="${t('重置缩放')}">${zoomPct}%</button>
        <button type="button" class="host-topo-ctrl-btn" id="hostTopoZoomInBtn" data-topo-keep-open="1" title="${t('放大')}" aria-label="${t('放大')}"><span class="fi">&#xE710;</span></button>
        <div class="host-topo-ctrl-sep"></div>
        <button type="button" class="host-topo-ctrl-btn is-fullscreen" id="hostTopoFullscreenBtn" data-topo-keep-open="1" title="${isFullscreen ? t('退出全屏') : t('全屏')}" aria-label="${isFullscreen ? t('退出全屏') : t('全屏')}"><span class="fi">${isFullscreen ? '&#xE73F;' : '&#xE740;'}</span></button>
      </div>
    </div>
  `;

  if (cardStyle === 'fluent-legend') {
    return `
      <div class="host-rel-wrap is-legend-right is-topo-legend-layout">
        ${stageHtml}
        ${renderHostNetworkLegendSidebar(topo, focusSets)}
      </div>
    `;
  }
  return stageHtml;
}
