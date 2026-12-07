import { t, tf } from '../i18n.js';
import {
  UNIFIED_VM_PATH_PRESETS,
  dispatchHostMutation,
  esc,
  getSchedulerLabel,
  getSwitchModeLabel,
  hostRuntime,
  hostState,
  isMacPoolDefault,
  isMacPoolDirty,
  normalizeMacForCompare,
  openHostProductSwitchConfirmDialog,
  resolveEffectiveServerProductSwitch,
  toggleSelectionKey,
  writePersistedUnifiedVmPath
} from './state.js';
import {
  getAvailableUpstreamNics,
  getSwitchDraftFor,
  getSwitchEngineBadge,
  getSwitchModeToneClass,
  getSwitchReadOnlyReason,
  isHcnSwitch,
  isSwitchDraftDirty,
  resetSwitchCreateDraft,
  validateSwitchConfig
} from './switch-helpers.js';
import { syncSwitchEndpointsFromAdapters } from './network-topology.js';
import {
  applyHostTopoFocusDom,
  applyTopoEdgeCut,
  attachWmiSwitchToHost,
  bindWmiSwitchToNic,
  connectVmPortToSwitch,
  isCuttableTopoEdge,
  latestHostTopo,
  sampleTopoEdgePoints,
  syncHostTopoViewport,
  topoPolylineCrossesEdge
} from './network-overview.js';
import { resolveHyperVRowFromState } from './tabs.js';
import {
  applyKeys,
  renderHostAndNetworkPages,
  renderHostPage,
  showFlyout,
  syncHostCpuGridColumns,
  syncHostLedTooltip
} from './page.js';

export function initHostPage(options = {}) {
  hostRuntime.onHostRenderCallback = options.onRender || null;
  hostRuntime.onHostFullscreenChangeCallback = options.onFullscreenChange || options.onImmersiveChange || null;
  const page = document.getElementById('pageHost');
  if (!page || page.dataset.bound === 'true') return;
  page.dataset.bound = 'true';

  page.addEventListener('keydown', e => {
    if (e.key === 'Escape' && hostState.topoInspector) {
      if (hostState.topoInspector.kind === 'switch' && hostState.topoInspector.switchId) {
        delete hostState.switchEditDrafts[hostState.topoInspector.switchId];
      }
      hostState.topoInspector = null;
      hostState.selectedTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      hostState.topoRightInset = 0;
      renderHostPage();
      return;
    }
    const swTarget = e.target?.closest?.('[data-host-draft-switch]');
    if (swTarget && (e.key === 'Enter' || e.key === ' ')) {
      if (swTarget.classList.contains('disabled') || swTarget.getAttribute('aria-disabled') === 'true') return;
      e.preventDefault();
      if (!e.repeat) swTarget.click();
      return;
    }
    if (['Enter', ' '].includes(e.key) && e.target.matches('[data-topo-node]')) {
      e.preventDefault();
      if (!e.repeat) e.target.click();
    }
  });
  let topoDragging = false;
  let topoJustDragged = false;
  let topoPointerId = null;
  let topoDragStartX = 0;
  let topoDragStartY = 0;
  let topoDragOrigX = 0;
  let topoDragOrigY = 0;

  let topoKnifeActive = false;
  let topoKnifePointerId = null;
  let topoKnifePoints = [];
  let topoKnifeHitEdgeIds = new Set();

  let topoWireDrag = null;

  const clientToTopoCanvas = (stage, clientX, clientY) => {
    const rect = stage.getBoundingClientRect();
    const z = Number(hostState.topoZoom) || 1;
    const px = Number(hostState.topoPanX) || 0;
    const py = Number(hostState.topoPanY) || 0;
    return {
      x: (clientX - rect.left - px) / z,
      y: (clientY - rect.top - py) / z
    };
  };

  const getValidTargetSockets = (sourceSock) => {
    const allSocks = latestHostTopo?.sockets || [];
    if (!sourceSock) return [];
    if (sourceSock.role === 'vm-in') return allSocks.filter((s) => s.role === 'sw-out');
    if (sourceSock.role === 'sw-out') return allSocks.filter((s) => s.role === 'vm-in');
    if (sourceSock.role === 'nic-out') {
      if (sourceSock.connected) return [];
      return allSocks.filter((s) => s.role === 'sw-in');
    }
    if (sourceSock.role === 'sw-in') {
      return allSocks.filter((s) => s.role === 'nic-out' && !s.connected);
    }
    return [];
  };

  const findSnapTargetSocket = (sourceSock, cx, cy, validTargets) => {
    const z = Number(hostState.topoZoom) || 1;
    const snapRadius = Math.max(24, 28 / z);
    let best = null;
    let bestDist = snapRadius;
    for (const cand of validTargets) {
      const d = Math.hypot(cand.x - cx, cand.y - cy);
      if (d < bestDist) {
        bestDist = d;
        best = cand;
      }
    }
    if (best) return best;
    // Also allow dropping directly on the target node body (just like Blender node auto-snap)
    if (sourceSock.role === 'vm-in') {
      const swNode = (latestHostTopo?.switchNodes || []).find(
        (s) => cx >= s.x && cx <= s.x + s.w && cy >= s.y && cy <= s.y + s.h
      );
      if (swNode) return validTargets.find((t) => t.switchId === swNode.sw.id) || null;
    } else if (sourceSock.role === 'nic-out') {
      const swNode = (latestHostTopo?.switchNodes || []).find(
        (s) => !isHcnSwitch(s.sw) && s.sw.mode === 'Bridge' && cx >= s.x && cx <= s.x + s.w && cy >= s.y && cy <= s.y + s.h
      );
      if (swNode) return validTargets.find((t) => t.switchId === swNode.sw.id) || null;
    } else if (sourceSock.role === 'sw-out' || sourceSock.role === 'sw-in') {
      if (sourceSock.role === 'sw-out') {
        for (const r of latestHostTopo?.rightNodes || []) {
          if (cx < r.x || cx > r.x + r.w || cy < r.y || cy > r.y + r.h) continue;
          let closestPort = null;
          let minDy = 36;
          for (const p of r.ports || []) {
            const dy = Math.abs(p.anchorY - cy);
            if (dy < minDy) {
              minDy = dy;
              closestPort = p;
            }
          }
          if (closestPort) return validTargets.find((t) => t.portId === closestPort.id) || null;
        }
      }
      const hostNode = latestHostTopo?.hostNode;
      if (hostNode && canSwitchAttachHost(sourceSock.switchId)) {
        const pad = 14;
        if (cx >= hostNode.x - pad && cx <= hostNode.x + hostNode.w + pad && cy >= hostNode.y - pad && cy <= hostNode.y + hostNode.h + pad) {
          const clampedY = Math.max(hostNode.y + 46, Math.min(hostNode.y + hostNode.h - 16, cy));
          return {
            id: 'host:drop',
            role: 'host-drop',
            x: hostNode.x + hostNode.w,
            y: clampedY,
            color: hostNode.color || '#3898EC'
          };
        }
      }
    }
    return null;
  };

  const canSwitchAttachHost = (switchId) => {
    const sw = (hostState.switches || []).find((s) => s.id === switchId);
    return Boolean(sw && !isHcnSwitch(sw) && sw.mode !== 'NAT' && !sw.allowManagementOs);
  };

  const spawnTopoWirePowderDissolve = (stage, pathD, baseColor = '#3898EC') => {
    if (!stage || !pathD) return;
    const svgNs = 'http://www.w3.org/2000/svg';
    const layer = stage.querySelector('#hostTopoParticleLayer');
    if (!layer) return;

    const crit = document.documentElement.classList.contains('theme-light') ? '#c42b1c' : '#f87171';
    const ember = document.documentElement.classList.contains('theme-light') ? '#e05252' : '#fca5a5';
    const flash = document.createElementNS(svgNs, 'path');
    flash.setAttribute('d', pathD);
    flash.setAttribute('fill', 'none');
    flash.setAttribute('stroke', crit);
    flash.setAttribute('stroke-width', '2.6');
    flash.setAttribute('stroke-dasharray', '4 3');
    flash.setAttribute('stroke-linecap', 'round');
    layer.appendChild(flash);

    let totalLen = 0;
    try {
      totalLen = flash.getTotalLength();
    } catch {
      totalLen = 0;
    }
    if (!Number.isFinite(totalLen) || totalLen < 4) {
      flash.remove();
      return;
    }

    const count = Math.max(48, Math.min(105, Math.round(totalLen / 3.8)));
    const particles = [];
    for (let i = 0; i < count; i++) {
      const u = count === 1 ? 0.5 : i / (count - 1);
      const dist = u * totalLen;
      const p0 = flash.getPointAtLength(Math.max(0, dist - 1));
      const p1 = flash.getPointAtLength(Math.min(totalLen, dist + 1));
      const segLen = Math.max(0.001, Math.hypot(p1.x - p0.x, p1.y - p0.y));
      const tx = (p1.x - p0.x) / segLen;
      const ty = (p1.y - p0.y) / segLen;
      const nx = -ty;
      const ny = tx;
      const side = (Math.random() - 0.5) * 2;
      const burst = 22 + Math.random() * 68;
      const roll = Math.random();
      const fill = roll < 0.48 ? crit : roll < 0.78 ? baseColor : ember;
      const r = 0.8 + Math.random() * 1.25;
      const el = document.createElementNS(svgNs, 'circle');
      el.setAttribute('r', r.toFixed(2));
      el.setAttribute('fill', fill);
      el.setAttribute('opacity', '0');
      layer.appendChild(el);
      particles.push({
        el,
        x: p0.x + (Math.random() - 0.5) * 3.6,
        y: p0.y + (Math.random() - 0.5) * 3.6,
        vx: nx * side * burst + tx * (Math.random() - 0.5) * 26 + (Math.random() - 0.5) * 14,
        vy: ny * side * burst + ty * (Math.random() - 0.5) * 26 - (6 + Math.random() * 24),
        r,
        delay: Math.abs(u - 0.5) * 0.28 + Math.random() * 0.06,
        life: 0.48 + Math.random() * 0.34,
        age: 0,
        wobblePhase: Math.random() * Math.PI * 2,
        wobbleAmp: 6 + Math.random() * 14
      });
    }

    let flashAge = 0;
    let lastTs = performance.now();
    const step = (ts) => {
      if (!layer.isConnected) return;
      const dt = Math.min(0.05, Math.max(0, (ts - lastTs) / 1000));
      lastTs = ts;
      let alive = false;
      if (flash.parentNode) {
        flashAge += dt;
        const fp = flashAge / 0.16;
        if (fp >= 1) flash.remove();
        else {
          flash.setAttribute('opacity', ((1 - fp) * 0.9).toFixed(3));
          flash.setAttribute('stroke-width', (2.6 * (1 - fp * 0.65)).toFixed(2));
          alive = true;
        }
      }
      const drag = Math.exp(-2.4 * dt);
      for (let i = particles.length - 1; i >= 0; i--) {
        const pt = particles[i];
        pt.age += dt;
        if (pt.age < pt.delay) {
          alive = true;
          continue;
        }
        const liveAge = pt.age - pt.delay;
        const prog = liveAge / pt.life;
        if (prog >= 1) {
          pt.el.remove();
          particles.splice(i, 1);
          continue;
        }
        alive = true;
        pt.vx *= drag;
        pt.vy = pt.vy * drag + 18 * dt;
        pt.x += pt.vx * dt + Math.sin(pt.wobblePhase + liveAge * 9) * pt.wobbleAmp * dt;
        pt.y += pt.vy * dt;
        const ease = 1 - prog;
        pt.el.setAttribute('cx', pt.x.toFixed(1));
        pt.el.setAttribute('cy', pt.y.toFixed(1));
        pt.el.setAttribute('r', Math.max(0.35, pt.r * (0.35 + 0.65 * ease)).toFixed(2));
        pt.el.setAttribute('opacity', (ease * ease * 0.94).toFixed(3));
      }
      if (alive) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  };

  const distPointToSeg = (px, py, x1, y1, x2, y2) => {
    const dx = x2 - x1;
    const dy = y2 - y1;
    const lenSq = dx * dx + dy * dy;
    if (lenSq === 0) return Math.hypot(px - x1, py - y1);
    const t = Math.max(0, Math.min(1, ((px - x1) * dx + (py - y1) * dy) / lenSq));
    return Math.hypot(px - (x1 + t * dx), py - (y1 + t * dy));
  };

  const activeTouchPointers = new Map();
  let topoPinchState = null;

  const startTopoPinch = (stage) => {
    const pts = [...activeTouchPointers.values()];
    if (pts.length < 2) return;
    const rect = stage.getBoundingClientRect();
    const p1 = pts[0];
    const p2 = pts[1];
    const dist = Math.max(12, Math.hypot(p2.x - p1.x, p2.y - p1.y));
    const midX = (p1.x + p2.x) / 2 - rect.left;
    const midY = (p1.y + p2.y) / 2 - rect.top;
    const startZoom = Number(hostState.topoZoom) || 1;
    const startPanX = Number(hostState.topoPanX) || 0;
    const startPanY = Number(hostState.topoPanY) || 0;
    topoPinchState = {
      startDist: dist,
      startZoom,
      worldX: (midX - startPanX) / startZoom,
      worldY: (midY - startPanY) / startZoom
    };
    topoDragging = false;
    topoPointerId = null;
    topoJustDragged = true;
    stage.classList.remove('is-dragging');
  };

  const resetTopoWireVisuals = (stage) => {
    if (!stage) return;
    stage.classList.remove('is-wiring');
    const dragWire = stage.querySelector('#hostTopoDragWire');
    if (dragWire) {
      dragWire.setAttribute('d', '');
      dragWire.style.display = 'none';
      dragWire.classList.remove('is-snapped');
    }
    const dragDot = stage.querySelector('#hostTopoDragDot');
    if (dragDot) {
      dragDot.style.display = 'none';
    }
    stage.querySelectorAll('.is-detaching').forEach((el) => el.classList.remove('is-detaching'));
    stage.querySelectorAll('.is-host-drop-ready, .is-host-drop-target').forEach((el) => {
      el.classList.remove('is-host-drop-ready', 'is-host-drop-target');
    });
    stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
      el.classList.remove('is-source', 'is-valid-target', 'is-snap-target');
    });
  };

  const buildHostAttachDragPath = (swNode, tx, ty) => {
    if (!swNode) return '';
    const ax = swNode.x;
    const ay = swNode.sw?.mode === 'Bridge'
      ? swNode.y + Math.round(swNode.h * 0.78)
      : swNode.y + swNode.h / 2;
    const dx = Math.max(40, Math.abs(ax - tx) * 0.48);
    return `M ${tx} ${ty} C ${tx + dx} ${ty}, ${ax - dx} ${ay}, ${ax} ${ay}`;
  };

  const updateTopoWireVisuals = (stage, drag, clientX, clientY) => {
    const pt = clientToTopoCanvas(stage, clientX, clientY);
    const snap = findSnapTargetSocket(drag.sourceSock, pt.x, pt.y, drag.validTargets);
    drag.snapTarget = snap;
    const tx = snap ? snap.x : pt.x;
    const ty = snap ? snap.y : pt.y;
    const sx = drag.sourceSock.x;
    const sy = drag.sourceSock.y;
    let d;
    if (snap?.role === 'host-drop') {
      const swNode = (latestHostTopo?.switchNodes || []).find((s) => s.sw.id === drag.sourceSock.switchId);
      d = buildHostAttachDragPath(swNode, tx, ty);
    } else if (drag.sourceSock.role === 'sw-out' && drag.canDropHost) {
      const swNode = (latestHostTopo?.switchNodes || []).find((s) => s.sw.id === drag.sourceSock.switchId);
      if (swNode && tx < swNode.x) {
        d = buildHostAttachDragPath(swNode, tx, ty);
      }
    }
    if (!d) {
      const isLeftward = drag.sourceSock.role === 'vm-in' || drag.sourceSock.role === 'sw-in';
      const dx = Math.max(42, Math.abs(tx - sx) * 0.48);
      const c1x = isLeftward ? sx - dx : sx + dx;
      const c2x = isLeftward ? tx + dx : tx - dx;
      d = `M ${sx} ${sy} C ${c1x} ${sy}, ${c2x} ${ty}, ${tx} ${ty}`;
    }
    drag.lastPathD = d;
    const wireColor = snap ? snap.color || drag.sourceSock.color : drag.sourceSock.color;
    drag.lastWireColor = wireColor;
    const dragWire = stage.querySelector('#hostTopoDragWire');
    if (dragWire) {
      dragWire.setAttribute('d', d);
      dragWire.setAttribute('stroke', wireColor);
      dragWire.classList.toggle('is-snapped', Boolean(snap));
      dragWire.style.display = '';
    }
    const dragDot = stage.querySelector('#hostTopoDragDot');
    if (dragDot) {
      dragDot.setAttribute('cx', tx.toFixed(1));
      dragDot.setAttribute('cy', ty.toFixed(1));
      dragDot.setAttribute('fill', wireColor);
      dragDot.style.display = '';
    }
    stage.querySelector('[data-topo-node="host-os"]')?.classList.toggle('is-host-drop-target', snap?.role === 'host-drop');
    stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
      el.classList.toggle('is-snap-target', Boolean(snap && el.getAttribute('data-topo-socket') === snap.id));
    });
  };

  page.addEventListener('contextmenu', (e) => {
    if (e.target.closest?.('#hostTopoStage') && !e.target.closest('[data-topo-keep-open]')) {
      e.preventDefault();
    }
  });

  page.addEventListener('pointerdown', (e) => {
    const stage = e.target.closest?.('#hostTopoStage');
    if (!stage) return;

    // Multi-touch tracking for pinch-to-zoom & two-finger pan
    if (e.pointerType === 'touch' && !e.target.closest('[data-topo-keep-open]')) {
      activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      if (activeTouchPointers.size >= 2) {
        if (topoWireDrag) {
          topoWireDrag = null;
          resetTopoWireVisuals(stage);
        }
        startTopoPinch(stage);
        try {
          stage.setPointerCapture(e.pointerId);
        } catch {}
        return;
      }
    }

    // Right-click: Blender-style scissors knife cut
    if (e.button === 2) {
      if (hostState.isLive || hostState.mockNetVms || e.target.closest('[data-topo-keep-open]')) return;
      e.preventDefault();
      topoKnifeActive = true;
      topoKnifePointerId = e.pointerId;
      topoKnifeHitEdgeIds = new Set();
      const pt = clientToTopoCanvas(stage, e.clientX, e.clientY);
      topoKnifePoints = [pt];
      stage.classList.add('is-knife-cutting');
      try {
        stage.setPointerCapture(e.pointerId);
      } catch {}
      return;
    }

    if (e.button !== 0 && e.button !== 1) return;

    // Left-click on a socket dot: Blender-style wire drag-to-connect
    const sockEl = e.button === 0 ? e.target.closest?.('[data-topo-socket]') : null;
    if (sockEl && !hostState.isLive && !hostState.mockNetVms) {
      const sockId = sockEl.getAttribute('data-topo-socket');
      const sourceSock = (latestHostTopo?.sockets || []).find((s) => s.id === sockId);
      if (sourceSock) {
        e.preventDefault();
        e.stopPropagation();
        const validTargets = getValidTargetSockets(sourceSock);
        const validSet = new Set(validTargets.map((s) => s.id));
        const canDropHost = (sourceSock.role === 'sw-out' || sourceSock.role === 'sw-in') && canSwitchAttachHost(sourceSock.switchId);
        topoWireDrag = {
          sourceSock,
          validTargets,
          canDropHost,
          pointerId: e.pointerId,
          startClientX: e.clientX,
          startClientY: e.clientY,
          moved: false,
          snapTarget: null,
          lastPathD: '',
          lastWireColor: sourceSock.color || '#3898EC'
        };
        stage.classList.add('is-wiring');
        if (canDropHost) {
          stage.querySelector('[data-topo-node="host-os"]')?.classList.add('is-host-drop-ready');
        }
        stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
          const id = el.getAttribute('data-topo-socket');
          el.classList.toggle('is-source', id === sourceSock.id);
          el.classList.toggle('is-valid-target', validSet.has(id));
          el.classList.remove('is-snap-target');
        });
        if (sourceSock.role === 'vm-in' && sourceSock.connected && sourceSock.switchId) {
          const oldEdgeId = `edge:sw:${sourceSock.switchId}:${sourceSock.portId}`;
          stage.querySelector(`[data-topo-edge="${CSS.escape(oldEdgeId)}"]`)?.classList.add('is-detaching');
        }
        updateTopoWireVisuals(stage, topoWireDrag, e.clientX, e.clientY);
        try {
          stage.setPointerCapture(e.pointerId);
        } catch {}
        return;
      }
    }

    if (
      e.target.closest('button') ||
      e.target.closest('input') ||
      e.target.closest('[data-topo-keep-open]') ||
      e.target.closest('[data-topo-socket]') ||
      e.target.closest('[data-topo-node]')
    ) {
      return;
    }
    topoDragging = true;
    topoJustDragged = false;
    topoPointerId = e.pointerId;
    topoDragStartX = e.clientX;
    topoDragStartY = e.clientY;
    topoDragOrigX = Number(hostState.topoPanX) || 0;
    topoDragOrigY = Number(hostState.topoPanY) || 0;
  });

  page.addEventListener('pointermove', (e) => {
    const stage = page.querySelector?.('#hostTopoStage');
    if (!stage) return;

    if (e.pointerType === 'touch' && activeTouchPointers.has(e.pointerId)) {
      activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      if (topoPinchState && activeTouchPointers.size >= 2) {
        const pts = [...activeTouchPointers.values()];
        const rect = stage.getBoundingClientRect();
        const p1 = pts[0];
        const p2 = pts[1];
        const dist = Math.max(12, Math.hypot(p2.x - p1.x, p2.y - p1.y));
        const midX = (p1.x + p2.x) / 2 - rect.left;
        const midY = (p1.y + p2.y) / 2 - rect.top;
        const nextZoom = Math.min(1.85, Math.max(0.18, Number((topoPinchState.startZoom * (dist / topoPinchState.startDist)).toFixed(3))));
        hostState.topoAutoFit = false;
        hostState.topoZoom = nextZoom;
        hostState.topoPanX = midX - topoPinchState.worldX * nextZoom;
        hostState.topoPanY = midY - topoPinchState.worldY * nextZoom;
        syncHostTopoViewport(page);
        return;
      }
    }

    if (topoKnifeActive) {
      const pt = clientToTopoCanvas(stage, e.clientX, e.clientY);
      const last = topoKnifePoints[topoKnifePoints.length - 1];
      if (!last || Math.hypot(pt.x - last.x, pt.y - last.y) >= 3) {
        topoKnifePoints.push(pt);
        const knifeLine = stage.querySelector('#hostTopoKnifeLine');
        if (knifeLine) {
          knifeLine.setAttribute('points', topoKnifePoints.map((p) => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' '));
          knifeLine.style.display = '';
        }
        const hitIds = new Set();
        (latestHostTopo?.edges || []).forEach((edge) => {
          if (isCuttableTopoEdge(edge) && topoPolylineCrossesEdge(topoKnifePoints, edge)) {
            hitIds.add(edge.id);
          }
        });
        topoKnifeHitEdgeIds = hitIds;
        stage.querySelectorAll('[data-topo-edge]').forEach((el) => {
          el.classList.toggle('is-knife-hit', hitIds.has(el.getAttribute('data-topo-edge')));
        });
      }
      return;
    }

    if (topoWireDrag) {
      const distMoved = Math.hypot(e.clientX - topoWireDrag.startClientX, e.clientY - topoWireDrag.startClientY);
      if (distMoved > 4) topoWireDrag.moved = true;
      updateTopoWireVisuals(stage, topoWireDrag, e.clientX, e.clientY);
      return;
    }

    if (!topoDragging) return;
    const panLayer = page.querySelector?.('#hostTopoPanLayer');
    if (!panLayer) return;
    const dx = e.clientX - topoDragStartX;
    const dy = e.clientY - topoDragStartY;
    if (!topoJustDragged && Math.hypot(dx, dy) > 4) {
      topoJustDragged = true;
      stage.classList.add('is-dragging');
      try {
        if (topoPointerId != null) stage.setPointerCapture(topoPointerId);
      } catch {}
    }
    if (topoJustDragged) {
      hostState.topoAutoFit = false;
      hostState.topoPanX = topoDragOrigX + dx;
      hostState.topoPanY = topoDragOrigY + dy;
      const z = Number(hostState.topoZoom) || 1;
      panLayer.style.transform = `translate3d(${hostState.topoPanX}px, ${hostState.topoPanY}px, 0) scale(${z})`;
    }
  });

  const endTopoDrag = (e) => {
    const stage = page.querySelector?.('#hostTopoStage');

    if (e.pointerType === 'touch' && activeTouchPointers.has(e.pointerId)) {
      activeTouchPointers.delete(e.pointerId);
      if (topoPinchState) {
        if (activeTouchPointers.size < 2) {
          topoPinchState = null;
          if (activeTouchPointers.size === 1) {
            const [remId, remPt] = [...activeTouchPointers.entries()][0];
            topoDragging = true;
            topoPointerId = remId;
            topoDragStartX = remPt.x;
            topoDragStartY = remPt.y;
            topoDragOrigX = Number(hostState.topoPanX) || 0;
            topoDragOrigY = Number(hostState.topoPanY) || 0;
          }
        }
        try {
          stage?.releasePointerCapture(e.pointerId);
        } catch {}
        return;
      }
    }

    if (topoKnifeActive) {
      topoKnifeActive = false;
      const hitIds = new Set(topoKnifeHitEdgeIds);
      // Also allow quick right-click directly on a wire to snip it
      if (hitIds.size === 0 && topoKnifePoints.length > 0) {
        const clickPt = topoKnifePoints[0];
        const z = Number(hostState.topoZoom) || 1;
        const clickTol = Math.max(8, 11 / z);
        for (const edge of latestHostTopo?.edges || []) {
          if (!isCuttableTopoEdge(edge)) continue;
          const pts = edge._samplePts || (edge._samplePts = sampleTopoEdgePoints(edge));
          let hit = false;
          for (let i = 0; i < pts.length - 1; i++) {
            if (distPointToSeg(clickPt.x, clickPt.y, pts[i].x, pts[i].y, pts[i + 1].x, pts[i + 1].y) <= clickTol) {
              hit = true;
              break;
            }
          }
          if (hit) {
            hitIds.add(edge.id);
            break;
          }
        }
      }
      topoKnifePoints = [];
      topoKnifeHitEdgeIds = new Set();
      if (stage) {
        stage.classList.remove('is-knife-cutting');
        const knifeLine = stage.querySelector('#hostTopoKnifeLine');
        if (knifeLine) {
          knifeLine.setAttribute('points', '');
          knifeLine.style.display = 'none';
        }
        stage.querySelectorAll('.is-knife-hit').forEach((el) => el.classList.remove('is-knife-hit'));
        try {
          if (topoKnifePointerId != null) stage.releasePointerCapture(topoKnifePointerId);
        } catch {}
      }
      topoKnifePointerId = null;

      if (hitIds.size > 0) {
        let cutCount = 0;
        (latestHostTopo?.edges || []).forEach((edge) => {
          if (hitIds.has(edge.id) && applyTopoEdgeCut(edge)) cutCount++;
        });
        if (cutCount > 0) {
          hostState.notice = { severity: 'success', text: cutCount === 1 ? t('已剪断 1 条连线') : tf('已剪断 {0} 条连线', cutCount) };
          renderHostAndNetworkPages();
        }
      }
      return;
    }

    if (topoWireDrag) {
      const drag = topoWireDrag;
      topoWireDrag = null;
      resetTopoWireVisuals(stage);
      if (stage) {
        try {
          stage.releasePointerCapture(drag.pointerId);
        } catch {}
      }
      if (drag.moved) topoJustDragged = true;

      const src = drag.sourceSock;
      const dst = drag.snapTarget;
      if (dst) {
        if (dst.role === 'host-drop' && (src.role === 'sw-out' || src.role === 'sw-in')) {
          const res = attachWmiSwitchToHost(src.switchId);
          if (res.ok) {
            hostState.notice = {
              severity: 'success',
              text: tf('已将“{0}”接入宿主 OS', res.sw.name)
            };
            renderHostAndNetworkPages();
          } else if (res.reason) {
            hostState.notice = { severity: 'error', text: res.reason };
            renderHostPage();
            const freshStage = page.querySelector?.('#hostTopoStage');
            spawnTopoWirePowderDissolve(freshStage, drag.lastPathD, drag.lastWireColor);
          }
        } else if ((src.role === 'vm-in' && dst.role === 'sw-out') || (src.role === 'sw-out' && dst.role === 'vm-in')) {
          const vmSock = src.role === 'vm-in' ? src : dst;
          const swSock = src.role === 'sw-out' ? src : dst;
          if (connectVmPortToSwitch(vmSock.portId, swSock.switchId)) {
            hostState.notice = {
              severity: 'success',
              text: tf('已将“{0} / {1}”接入“{2}”', vmSock.vmName, vmSock.portName, swSock.switchName)
            };
            renderHostAndNetworkPages();
          }
        } else if ((src.role === 'nic-out' && dst.role === 'sw-in') || (src.role === 'sw-in' && dst.role === 'nic-out')) {
          const nicSock = src.role === 'nic-out' ? src : dst;
          const swSock = src.role === 'sw-in' ? src : dst;
          const res = bindWmiSwitchToNic(swSock.switchId, nicSock.nicId);
          if (res.ok) {
            hostState.notice = {
              severity: 'success',
              text: tf('已将“{0}”桥接到物理网卡“{1}”', res.sw.name, res.nic.name)
            };
            renderHostAndNetworkPages();
          } else if (res.reason) {
            hostState.notice = { severity: 'error', text: res.reason };
            renderHostPage();
            const freshStage = page.querySelector?.('#hostTopoStage');
            spawnTopoWirePowderDissolve(freshStage, drag.lastPathD, drag.lastWireColor);
          }
        }
      } else if (drag.moved && src.role === 'vm-in' && src.connected) {
        // Blender-style pull-off input socket to disconnect
        if (connectVmPortToSwitch(src.portId, null)) {
          hostState.notice = {
            severity: 'success',
            text: tf('已断开“{0} / {1}”的连线', src.vmName, src.portName)
          };
          renderHostAndNetworkPages();
        }
      }
      return;
    }

    if (!topoDragging) return;
    topoDragging = false;
    topoPointerId = null;
    if (stage) {
      stage.classList.remove('is-dragging');
      try {
        stage.releasePointerCapture(e.pointerId);
      } catch {}
    }
  };
  page.addEventListener('pointerup', endTopoDrag);
  page.addEventListener('pointercancel', endTopoDrag);

  page.addEventListener(
    'wheel',
    (e) => {
      const stage = e.target.closest?.('#hostTopoStage');
      if (!stage || e.target.closest('[data-topo-keep-open]')) return;
      e.preventDefault();
      const rect = stage.getBoundingClientRect();
      const curZoom = Number(hostState.topoZoom) || 1;
      let nextZoom;
      if (e.ctrlKey) {
        // Precision touchpad pinch-to-zoom
        const factor = Math.exp(-e.deltaY * 0.01);
        nextZoom = Math.min(1.85, Math.max(0.18, Number((curZoom * factor).toFixed(3))));
      } else {
        const step = e.deltaY < 0 ? 0.1 : -0.1;
        nextZoom = Math.min(1.85, Math.max(0.18, Number((curZoom + step).toFixed(2))));
      }
      if (nextZoom === curZoom) return;
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;
      const curX = Number(hostState.topoPanX) || 0;
      const curY = Number(hostState.topoPanY) || 0;
      const ratio = nextZoom / curZoom;
      hostState.topoAutoFit = false;
      hostState.topoPanX = mx - (mx - curX) * ratio;
      hostState.topoPanY = my - (my - curY) * ratio;
      hostState.topoZoom = nextZoom;
      syncHostTopoViewport(page);
    },
    { passive: false }
  );

  page.addEventListener('dblclick', (e) => {
    const stage = e.target.closest?.('#hostTopoStage');
    if (!stage) return;
    if (e.target.closest('[data-topo-node]') || e.target.closest('[data-topo-keep-open]')) return;
    hostState.topoAutoFit = true;
    syncHostTopoViewport(page, true);
  });

  page.addEventListener(
    'scroll',
    () => {
      if (
        hostState.hoveredLedLp !== null ||
        hostState.selectedLedLp !== null ||
        hostState.hoveredMemSeg !== null ||
        hostState.hoveredStorageSeg !== null ||
        hostState.hoveredGpuEngine !== null ||
        hostState.selectedGpuEngine !== null
      ) {
        syncHostLedTooltip(page);
      }
    },
    true
  );

  page.addEventListener('mouseover', (e) => {
    if (topoDragging || topoWireDrag || topoKnifeActive || topoPinchState) return;
    let tipDirty = false;
    let pageDirty = false;

    const memSeg = e.target.closest?.('[data-mem-seg]');
    const nextMemSeg = memSeg ? memSeg.getAttribute('data-mem-seg') : null;
    if (hostState.hoveredMemSeg !== nextMemSeg) {
      hostState.hoveredMemSeg = nextMemSeg;
      tipDirty = true;
    }
    const storageSeg = e.target.closest?.('[data-storage-seg]');
    const nextStorageSeg = storageSeg ? storageSeg.getAttribute('data-storage-seg') : null;
    if (hostState.hoveredStorageSeg !== nextStorageSeg) {
      hostState.hoveredStorageSeg = nextStorageSeg;
      tipDirty = true;
    }
    const lpTile = e.target.closest?.('[data-led-lp]');
    const nextLp = lpTile ? lpTile.getAttribute('data-led-lp') : null;
    if (hostState.hoveredLedLp !== nextLp) {
      hostState.hoveredLedLp = nextLp;
      tipDirty = true;
    }
    const gpuEngCard = e.target.closest?.('[data-gpu-eng-card]');
    const nextGpuEng = gpuEngCard ? gpuEngCard.getAttribute('data-gpu-eng-card') : null;
    if (hostState.hoveredGpuEngine !== nextGpuEng) {
      hostState.hoveredGpuEngine = nextGpuEng;
      tipDirty = true;
    }

    const infoTarget = e.target.closest?.('[data-guest-limit-info]');
    const target = e.target.closest?.('[data-host-led-vm]');
    const nextVm = target ? target.getAttribute('data-host-led-vm') : null;
    const nextLedLegend = Boolean(infoTarget);
    if (hostState.hoveredLedVm !== nextVm) {
      hostState.hoveredLedVm = nextVm;
      pageDirty = true;
    }
    if (Boolean(hostState.hoveredLedLegend) !== nextLedLegend) {
      hostState.hoveredLedLegend = nextLedLegend;
      tipDirty = true;
    }
    const memTarget = e.target.closest?.('[data-mem-key]');
    const nextMem = memTarget ? memTarget.getAttribute('data-mem-key') : null;
    if (hostState.hoveredMemKey !== nextMem) {
      hostState.hoveredMemKey = nextMem;
      pageDirty = true;
    }
    const gpuTarget = e.target.closest?.('[data-gpu-key]');
    const nextGpu = gpuTarget ? gpuTarget.getAttribute('data-gpu-key') : null;
    if (hostState.hoveredGpuKey !== nextGpu) {
      hostState.hoveredGpuKey = nextGpu;
      pageDirty = true;
    }
    const storageTarget = e.target.closest?.('[data-storage-key]');
    const nextStorage = storageTarget ? storageTarget.getAttribute('data-storage-key') : null;
    if (hostState.hoveredStorageKey !== nextStorage) {
      hostState.hoveredStorageKey = nextStorage;
      pageDirty = true;
    }

    const topoTarget = e.target.closest?.('[data-topo-node], [data-topo-legend]');
    const nextTopo = topoTarget ? (topoTarget.getAttribute('data-topo-node') || topoTarget.getAttribute('data-topo-legend')) : null;
    if (hostState.suppressedHoverTopoNode && nextTopo !== hostState.suppressedHoverTopoNode) {
      hostState.suppressedHoverTopoNode = null;
    }
    if (hostState.hoveredTopoNode !== nextTopo) {
      hostState.hoveredTopoNode = nextTopo;
      applyHostTopoFocusDom(page);
    }

    if (pageDirty) {
      renderHostPage();
    }
    if (pageDirty || tipDirty) {
      syncHostLedTooltip(page);
    }
  });

  page.addEventListener('mouseleave', () => {
    let changed = false;
    if (hostState.hoveredLedVm || hostState.hoveredLedLegend) {
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLegend = false;
      changed = true;
    }
    if (hostState.hoveredMemKey) {
      hostState.hoveredMemKey = null;
      changed = true;
    }
    if (hostState.hoveredGpuKey) {
      hostState.hoveredGpuKey = null;
      changed = true;
    }
    if (hostState.hoveredStorageKey) {
      hostState.hoveredStorageKey = null;
      changed = true;
    }
    hostState.suppressedHoverTopoNode = null;
    if (hostState.hoveredTopoNode) {
      hostState.hoveredTopoNode = null;
      applyHostTopoFocusDom(page);
    }
    if (hostState.hoveredMemSeg !== null) {
      hostState.hoveredMemSeg = null;
      syncHostLedTooltip(page);
    }
    if (hostState.hoveredStorageSeg !== null) {
      hostState.hoveredStorageSeg = null;
      syncHostLedTooltip(page);
    }
    if (hostState.hoveredLedLp !== null) {
      hostState.hoveredLedLp = null;
      syncHostLedTooltip(page);
    }
    if (hostState.hoveredGpuEngine !== null) {
      hostState.hoveredGpuEngine = null;
      syncHostLedTooltip(page);
    }
    if (changed) renderHostPage();
  });

  page.addEventListener('click', (e) => {
    const copyBtn = e.target.closest('[data-copy]');
    if (copyBtn) {
      e.stopPropagation();
      const val = copyBtn.getAttribute('data-copy') || '';
      if (val) {
        navigator.clipboard?.writeText(val).catch(() => {});
        hostState.notice = { severity: 'success', text: tf('已复制到剪贴板：{0}', val) };
        renderHostPage();
      }
      return;
    }

    const infoBtn = e.target.closest('[data-info-desc]');
    if (infoBtn) {
      e.stopPropagation();
      showFlyout(infoBtn);
      return;
    }

    if (e.target.closest('#hostNoticeDetailsBtn')) {
      const modal = document.getElementById('vmNoticeDetailsModal');
      const titleEl = document.getElementById('vmNoticeDetailsTitle');
      const textEl = document.getElementById('vmNoticeDetailsText');
      if (titleEl) titleEl.textContent = t('详细信息');
      if (textEl) textEl.textContent = String(hostState.notice?.text || '');
      if (modal) modal.hidden = false;
      return;
    }
    if (e.target.closest('#hostNoticeCloseBtn')) {
      hostState.notice = null;
      renderHostPage();
      return;
    }

    if (e.target.closest('#hostTopoFullscreenBtn')) {
      e.stopPropagation();
      hostState.topoFullscreen = !hostState.topoFullscreen;
      hostState.topoAutoFit = true;
      renderHostPage();
      return;
    }

    if (e.target.closest('#hostTopoZoomInBtn') || e.target.closest('#hostTopoZoomOutBtn')) {
      e.stopPropagation();
      const stage = page.querySelector?.('#hostTopoStage');
      const curZoom = Number(hostState.topoZoom) || 1;
      const step = e.target.closest('#hostTopoZoomInBtn') ? 0.15 : -0.15;
      const nextZoom = Math.min(1.85, Math.max(0.18, Number((curZoom + step).toFixed(2))));
      if (stage && nextZoom !== curZoom) {
        const cx = (stage.clientWidth || 0) / 2;
        const cy = (stage.clientHeight || 0) / 2;
        const curX = Number(hostState.topoPanX) || 0;
        const curY = Number(hostState.topoPanY) || 0;
        const ratio = nextZoom / curZoom;
        hostState.topoAutoFit = false;
        hostState.topoPanX = cx - (cx - curX) * ratio;
        hostState.topoPanY = cy - (cy - curY) * ratio;
        hostState.topoZoom = nextZoom;
        syncHostTopoViewport(page);
      }
      return;
    }

    if (e.target.closest('#hostTopoZoomResetBtn')) {
      e.stopPropagation();
      hostState.topoAutoFit = true;
      syncHostTopoViewport(page, true);
      return;
    }

    const discardTopoSwitchDraft = () => {
      if (hostState.topoInspector?.kind === 'switch' && hostState.topoInspector.switchId) {
        delete hostState.switchEditDrafts[hostState.topoInspector.switchId];
      }
    };

    if (e.target.closest('#hostTopoCreateSwitchBtn')) {
      e.stopPropagation();
      discardTopoSwitchDraft();
      if (hostState.topoInspector?.kind === 'create-switch') {
        hostState.topoInspector = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      hostState.selectedTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      resetSwitchCreateDraft('Bridge');
      hostState.topoInspector = { kind: 'create-switch' };
      hostState.topoRightInset = 316;
      renderHostPage();
      requestAnimationFrame(() => {
        const input = page.querySelector('#hostSwCreateNameInput');
        input?.focus();
        input?.select();
      });
      return;
    }

    if (e.target.closest('[data-topo-drawer-close]')) {
      e.stopPropagation();
      discardTopoSwitchDraft();
      hostState.topoInspector = null;
      hostState.selectedTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      hostState.topoRightInset = 0;
      renderHostPage();
      return;
    }

    if (e.target.closest('[data-topo-socket]')) {
      topoJustDragged = false;
      return;
    }

    const topoNode = e.target.closest?.('[data-topo-node], [data-topo-legend]');
    if (topoNode) {
      if (topoJustDragged) {
        topoJustDragged = false;
        return;
      }
      e.stopPropagation();
      const nodeId = topoNode.getAttribute('data-topo-node') || topoNode.getAttribute('data-topo-legend');
      const isSwNode = nodeId && nodeId.startsWith('sw:');
      if (hostState.selectedTopoNode === nodeId) {
        hostState.selectedTopoNode = null;
        hostState.suppressedHoverTopoNode = nodeId;
        if (hostState.topoInspector) {
          discardTopoSwitchDraft();
          hostState.topoInspector = null;
          hostState.switchDeleteConfirmId = null;
          hostState.switchComboOpen = null;
          hostState.topoRightInset = 0;
          renderHostPage();
          return;
        }
      } else {
        discardTopoSwitchDraft();
        hostState.selectedTopoNode = nodeId;
        hostState.suppressedHoverTopoNode = null;
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        if (isSwNode) {
          const clickedSw = (hostState.switches || []).find((s) => s.id === nodeId.slice(3));
          if (clickedSw && !isHcnSwitch(clickedSw)) {
            hostState.topoInspector = { kind: 'switch', switchId: clickedSw.id };
            hostState.topoRightInset = 316;
            renderHostPage();
            return;
          }
        }
        if (hostState.topoInspector) {
          hostState.topoInspector = null;
          hostState.topoRightInset = 0;
          renderHostPage();
          return;
        }
      }
      applyHostTopoFocusDom(page);
      return;
    }

    if (e.target.closest('[data-topo-keep-open]')) {
      return;
    }

    if (e.target.closest('#hostTopoStage')) {
      if (topoJustDragged) {
        topoJustDragged = false;
        return;
      }
      if (hostState.topoInspector) {
        discardTopoSwitchDraft();
        hostState.topoInspector = null;
        hostState.selectedTopoNode = null;
        hostState.suppressedHoverTopoNode = null;
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      if (hostState.selectedTopoNode || hostState.suppressedHoverTopoNode) {
        hostState.selectedTopoNode = null;
        hostState.suppressedHoverTopoNode = null;
        applyHostTopoFocusDom(page);
      }
      return;
    }

    const ledChip = e.target.closest('[data-host-led-vm]');
    if (ledChip) {
      const vmKey = ledChip.getAttribute('data-host-led-vm');
      hostState.selectedLedVms = toggleSelectionKey(hostState.selectedLedVms, vmKey);
      hostState.selectedLedLp = null;
      if (hostState.hoveredLedVm !== vmKey) hostState.hoveredLedVm = null;
      renderHostPage();
      return;
    }

    const lpTile = e.target.closest('[data-led-lp]');
    if (lpTile) {
      const lpNum = Number(lpTile.getAttribute('data-led-lp'));
      if (Number.isFinite(lpNum)) {
        hostState.selectedLedLp = hostState.selectedLedLp === lpNum ? null : lpNum;
        hostState.selectedLedVms = [];
        renderHostPage();
        return;
      }
    }

    if (
      hostState.activeTab === 'overview' &&
      hostState.overviewResource === 'cpu' &&
      (hostState.selectedLedLp !== null || (hostState.selectedLedVms || []).length > 0) &&
      !e.target.closest('button') &&
      !e.target.closest('[data-led-lp]') &&
      !e.target.closest('[data-host-led-vm]')
    ) {
      hostState.selectedLedLp = null;
      hostState.selectedLedVms = [];
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLp = null;
      renderHostPage();
      return;
    }

    const memChip = e.target.closest('[data-mem-key]');
    if (memChip) {
      const memKey = memChip.getAttribute('data-mem-key');
      hostState.selectedMemKeys = toggleSelectionKey(hostState.selectedMemKeys, memKey);
      if (hostState.hoveredMemKey !== memKey) hostState.hoveredMemKey = null;
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      hostState.overviewResource === 'mem' &&
      (hostState.selectedMemKeys || []).length > 0 &&
      !e.target.closest('button') &&
      !e.target.closest('[data-mem-key]') &&
      !e.target.closest('[data-mem-seg]')
    ) {
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      renderHostPage();
      return;
    }

    const gpuChip = e.target.closest('[data-gpu-key]');
    if (gpuChip) {
      const gpuKey = gpuChip.getAttribute('data-gpu-key');
      hostState.selectedGpuKeys = toggleSelectionKey(hostState.selectedGpuKeys, gpuKey);
      hostState.selectedGpuEngine = null;
      if (hostState.hoveredGpuKey !== gpuKey) hostState.hoveredGpuKey = null;
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      (hostState.overviewResource === 'gpu' || hostState.overviewResource === 'npu') &&
      (hostState.selectedGpuKeys || []).length > 0 &&
      !e.target.closest('button') &&
      !e.target.closest('[data-gpu-key]')
    ) {
      hostState.selectedGpuEngine = null;
      hostState.selectedGpuKeys = [];
      hostState.hoveredGpuKey = null;
      hostState.hoveredGpuEngine = null;
      renderHostPage();
      return;
    }

    const storageChip = e.target.closest('[data-storage-key]');
    if (storageChip) {
      const storageKey = storageChip.getAttribute('data-storage-key');
      hostState.selectedStorageKeys = toggleSelectionKey(hostState.selectedStorageKeys, storageKey);
      if (hostState.hoveredStorageKey !== storageKey) hostState.hoveredStorageKey = null;
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      hostState.overviewResource === 'storage' &&
      (hostState.selectedStorageKeys || []).length > 0 &&
      !e.target.closest('button') &&
      !e.target.closest('[data-storage-key]')
    ) {
      hostState.selectedStorageKeys = [];
      hostState.hoveredStorageKey = null;
      renderHostPage();
      return;
    }

    const tabBtn = e.target.closest('[data-host-tab]');
    if (tabBtn) {
      hostState.activeTab = tabBtn.getAttribute('data-host-tab') || 'overview';
      if (hostState.activeTab !== 'overview') hostState.topoFullscreen = false;
      renderHostPage();
      return;
    }

    const resourceButton = e.target.closest('[data-overview-resource]');
    if (resourceButton) {
      hostState.overviewResource = resourceButton.dataset.overviewResource;
      hostState.selectedLedLp = null;
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLp = null;
      hostState.hoveredMemKey = null;
      hostState.hoveredMemSeg = null;
      hostState.hoveredGpuKey = null;
      hostState.hoveredGpuEngine = null;
      hostState.selectedGpuKeys = [];
      hostState.selectedGpuEngine = null;
      hostState.hoveredStorageKey = null;
      hostState.hoveredStorageSeg = null;
      hostState.hoveredTopoNode = null;
      hostState.suppressedHoverTopoNode = null;
      if (hostState.overviewResource !== 'net') hostState.topoFullscreen = false;
      else hostState.topoAutoFit = true;
      syncHostLedTooltip(page);
      renderHostPage();
      return;
    }

    const jumpBtn = e.target.closest('[data-host-jump]');
    if (jumpBtn) {
      const [tab, section] = (jumpBtn.getAttribute('data-host-jump') || 'policy:general').split(':');
      hostState.activeTab = tab === 'switches' ? 'switches' : 'policy';
      if (hostState.activeTab === 'policy' && section) {
        hostState.policySub = section;
      }
      renderHostPage();
      return;
    }

    const policySubBtn = e.target.closest('[data-host-policy-sub]');
    if (policySubBtn) {
      hostState.policySub = policySubBtn.getAttribute('data-host-policy-sub') || 'general';
      renderHostPage();
      return;
    }

    const expHead = e.target.closest('[data-host-expand]');
    if (expHead) {
      const [kind, id] = (expHead.getAttribute('data-host-expand') || '').split(':');
      if (kind === 'switch') {
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw) sw.expanded = !sw.expanded;
      }
      renderHostPage();
      return;
    }

    if (e.target.closest('#hostToggleHyperVBtn')) {
      const cur = resolveHyperVRowFromState();
      const op = cur.action?.op;
      if (op === 'disable') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: false },
          () => {
            hostState.hyperVServiceState = 'pending-disable';
            hostState.hyperVEnabled = true;
          },
          { severity: 'warning', text: t('已请求关闭虚拟机监控程序引导启动项，重启宿主机后生效') },
          () => {
            hostState.hyperVServiceState = 'pending-disable';
          }
        );
      } else if (op === 'enable') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: true },
          () => {
            hostState.hyperVServiceState = 'pending-enable';
            hostState.hyperVEnabled = false;
          },
          { severity: 'warning', text: t('已请求启用 Hyper-V，重启宿主机后生效') },
          () => {
            hostState.hyperVServiceState = 'pending-enable';
          }
        );
      } else if (op === 'start-vmms') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: true },
          () => {
            hostState.hyperVServiceState = 'ready';
            hostState.hyperVEnabled = true;
          },
          { severity: 'success', text: t('已启动 Hyper-V 管理服务，现已就绪') }
        );
      }
      return;
    }

    if (e.target.closest('#hostRefreshSwitchesBtn')) {
      if (hostState.isLive) dispatchHostMutation('refreshNetwork', {}, null, null);
      else renderHostAndNetworkPages();
      return;
    }

    const schedBtn = e.target.closest('[data-host-sched]');
    if (schedBtn && !schedBtn.disabled && !hostState.policyBusy) {
      const next = schedBtn.getAttribute('data-host-sched') || 'Core';
      if (hostState.saved.scheduler !== next) {
        dispatchHostMutation(
          'scheduler',
          { type: next },
          () => {
            hostState.draft.scheduler = next;
            hostState.saved.scheduler = next;
          },
          { severity: 'warning', text: tf('调度器已切换为“{0}”，需重启宿主机后生效', getSchedulerLabel(next, true)) },
          () => {
            hostState.draft.scheduler = next;
            hostState.saved.scheduler = next;
          }
        );
      } else {
        renderHostPage();
      }
      return;
    }

    const pickBtn = e.target.closest('[data-host-pick]');
    if (pickBtn && !pickBtn.disabled && !hostState.policyBusy) {
      const applyUnified = (nextPath) => {
        if (!nextPath) return;
        dispatchHostMutation(
          'defaultUnifiedVmPath',
          { path: nextPath },
          () => {
            writePersistedUnifiedVmPath(nextPath);
            hostState.draft.defaultVmPath = nextPath;
            hostState.saved.defaultVmPath = nextPath;
            hostState.draft.defaultVhdPath = nextPath;
            hostState.saved.defaultVhdPath = nextPath;
          },
          { severity: 'success', text: t('已应用') },
          () => {
            hostState.draft.defaultVmPath = nextPath;
            hostState.saved.defaultVmPath = nextPath;
            hostState.draft.defaultVhdPath = nextPath;
            hostState.saved.defaultVhdPath = nextPath;
          }
        );
      };
      if (hostState.isLive && typeof hostRuntime.hostFsPickerHandler === 'function') {
        Promise.resolve(
          hostRuntime.hostFsPickerHandler({
            title: t('选择宿主机默认虚拟机存储目录'),
            mode: 'dir',
            initialPath: hostState.draft.defaultVmPath || hostState.saved.defaultVmPath || ''
          })
        ).then((picked) => {
          if (picked) applyUnified(picked);
        });
        return;
      }
      const current = hostState.draft.defaultVmPath;
      const next = UNIFIED_VM_PATH_PRESETS[(UNIFIED_VM_PATH_PRESETS.indexOf(current) + 1) % UNIFIED_VM_PATH_PRESETS.length];
      applyUnified(next);
      return;
    }

    const draftSw = e.target.closest('[data-host-draft-switch]');
    if (draftSw && !draftSw.classList.contains('disabled') && draftSw.getAttribute('aria-disabled') !== 'true' && !hostState.policyBusy) {
      const key = draftSw.getAttribute('data-host-draft-switch');
      if (key && key in hostState.draft) {
        const curVal = key === 'serverProductTypeSpoof' ? resolveEffectiveServerProductSwitch() : hostState.draft[key];
        if (curVal === null) return;
        const next = !curVal;
        const commitToggle = () => {
          const notice =
            key === 'serverProductTypeSpoof'
              ? { severity: 'warning', text: t('已提交，需重启宿主机后生效') }
              : key === 'nativeNvme'
                ? { severity: 'warning', text: t('宿主机原生 NVMe 已更新，需重启宿主机后生效') }
                : { severity: 'success', text: t('已应用') };
          dispatchHostMutation(
            key,
            { enabled: next },
            () => {
              hostState.draft[key] = next;
              hostState.saved[key] = next;
              if (key === 'serverProductTypeSpoof') {
                hostState.pendingProductSwitch = next !== Boolean(hostState.isWindowsServer)
                  ? { isConfirmed: true, targetType: next ? 'ServerNT' : 'WinNT' }
                  : null;
              }
            },
            notice
          );
        };
        if (key === 'serverProductTypeSpoof') {
          void openHostProductSwitchConfirmDialog(next).then((confirmed) => {
            if (confirmed) commitToggle();
          });
          return;
        }
        commitToggle();
      }
      return;
    }

    if (e.target.closest('#hostResetMacBtn') && !hostState.policyBusy) {
      const minMac = '00-15-5D-01-00-00';
      const maxMac = '00-15-5D-01-FF-FF';
      dispatchHostMutation(
        'macRange',
        { minMac, maxMac },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        },
        { severity: 'success', text: t('已应用') },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        }
      );
      return;
    }

    if (e.target.closest('#hostSaveMacBtn') && !hostState.policyBusy) {
      const macRe = /^([0-9A-F]{2}-){5}[0-9A-F]{2}$/;
      const minMac = normalizeMacForCompare(hostState.draft.macMin);
      const maxMac = normalizeMacForCompare(hostState.draft.macMax);
      if (!macRe.test(minMac) || !macRe.test(maxMac)) {
        hostState.notice = {
          severity: 'error',
          text: t('MAC 地址格式无效，请输入有效的 12 位十六进制地址（格式 XX-XX-XX-XX-XX-XX）')
        };
        renderHostPage();
        return;
      }
      if (minMac.replace(/-/g, '') > maxMac.replace(/-/g, '')) {
        hostState.notice = {
          severity: 'error',
          text: t('MAC 地址范围无效：起始地址不能大于结束地址')
        };
        renderHostPage();
        return;
      }
      dispatchHostMutation(
        'macRange',
        { minMac, maxMac },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        },
        { severity: 'success', text: t('已应用') },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        }
      );
      return;
    }
  });

  if (typeof document !== 'undefined') {
    document.addEventListener('click', (e) => {
      if (hostState.switchComboOpen && !e.target.closest('[data-sw-combo]')) {
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
      }
    });
    document.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape') return;
      if (hostState.switchComboOpen) {
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }
      if (hostState.topoInspector) {
        if (hostState.topoInspector.kind === 'switch' && hostState.topoInspector.switchId) {
          delete hostState.switchEditDrafts[hostState.topoInspector.switchId];
        }
        hostState.topoInspector = null;
        hostState.selectedTopoNode = null;
        hostState.switchDeleteConfirmId = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      if (hostState.topoFullscreen) {
        hostState.topoFullscreen = false;
        hostState.topoAutoFit = true;
        renderHostPage();
      }
    });
  }

  if (typeof window !== 'undefined') {
    window.addEventListener('resize', () => {
      if (hostState.activeTab === 'overview' && hostState.overviewResource === 'net') {
        syncHostTopoViewport(page, Boolean(hostState.topoAutoFit));
      } else if (hostState.activeTab === 'overview' && hostState.overviewResource === 'cpu') {
        syncHostCpuGridColumns(page);
      }
    });
  }

  function bindSwitchWorkspaceEvents(rootEl) {
    if (!rootEl || rootEl.dataset.swBound === 'true') return;
    rootEl.dataset.swBound = 'true';

    rootEl.addEventListener('click', (e) => {
      if (e.target.closest('#hostNoticeDetailsBtn')) {
      const modal = document.getElementById('vmNoticeDetailsModal');
      const titleEl = document.getElementById('vmNoticeDetailsTitle');
      const textEl = document.getElementById('vmNoticeDetailsText');
      if (titleEl) titleEl.textContent = t('详细信息');
      if (textEl) textEl.textContent = String(hostState.notice?.text || '');
      if (modal) modal.hidden = false;
      return;
    }
    if (e.target.closest('#hostNoticeCloseBtn')) {
        hostState.notice = null;
        renderHostAndNetworkPages();
        return;
      }

      const comboTrigger = e.target.closest('[data-sw-combo-trigger]');
      if (comboTrigger && !comboTrigger.disabled) {
        e.stopPropagation();
        const key = comboTrigger.getAttribute('data-sw-combo-trigger');
        hostState.switchComboOpen = hostState.switchComboOpen === key ? null : key;
        renderHostAndNetworkPages();
        return;
      }

      const createUpstreamOpt = e.target.closest('[data-sw-create-upstream-opt]');
      if (createUpstreamOpt) {
        hostState.switchCreateDraft.upstream = createUpstreamOpt.getAttribute('data-sw-create-upstream-opt') || '';
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      const editUpstreamOpt = e.target.closest('[data-sw-edit-upstream-opt]');
      if (editUpstreamOpt) {
        const card = editUpstreamOpt.closest('[data-sw-edit-target]');
        const id = card?.getAttribute('data-sw-edit-target');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          getSwitchDraftFor(sw).upstream = editUpstreamOpt.getAttribute('data-sw-edit-upstream-opt') || '';
        }
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      const swSelectBtn = e.target.closest('[data-sw-select]');
      if (swSelectBtn) {
        hostState.selectedSwitchId = swSelectBtn.getAttribute('data-sw-select');
        hostState.switchViewMode = 'detail';
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-open-policy]')) {
        hostState.switchViewMode = 'policy';
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-open-create]')) {
        hostState.switchViewMode = 'create';
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        resetSwitchCreateDraft('Bridge');
        renderHostAndNetworkPages();
        requestAnimationFrame(() => {
          const input = rootEl.querySelector('#hostSwCreateNameInput');
          input?.focus();
          input?.select();
        });
        return;
      }

      if (e.target.closest('[data-sw-create-cancel]')) {
        hostState.switchViewMode = 'detail';
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      const createModeBtn = e.target.closest('[data-sw-create-mode]');
      if (createModeBtn) {
        const nextMode = createModeBtn.getAttribute('data-sw-create-mode') || 'Bridge';
        const avail = getAvailableUpstreamNics(nextMode, null);
        hostState.switchCreateDraft.mode = nextMode;
        hostState.switchCreateDraft.upstream = avail[0]?.description || '';
        hostState.switchCreateDraft.allowManagementOs = nextMode === 'Bridge' || nextMode === 'NAT';
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-create-mgmt]')) {
        hostState.switchCreateDraft.allowManagementOs = !hostState.switchCreateDraft.allowManagementOs;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-create-submit]')) {
        const draft = hostState.switchCreateDraft;
        const v = validateSwitchConfig(draft, { isCreate: true });
        if (!v.valid) {
          hostState.notice = { severity: 'error', text: v.error };
          renderHostAndNetworkPages();
          return;
        }
        const swName = String(draft.name || '').trim();
        const mode = draft.mode;
        const newId = `sw-custom-${Date.now()}`;
        const allowMgmt = mode === 'Bridge' || mode === 'NAT';
        const upstreamNic = (hostState.nics || []).find(
          (n) => n && (n.description === draft.upstream || n.name === draft.upstream)
        ) || null;
        dispatchHostMutation(
          'createSwitch',
          { name: swName, mode, upstream: upstreamNic, upstreamId: upstreamNic?.id || null, allowManagementOs: allowMgmt },
          () => {
            const newSw = {
              id: newId,
              name: swName,
              provider: 'WMI',
              switchKind: mode === 'Bridge' ? 'External' : allowMgmt ? 'Internal' : 'Private',
              mode,
              natEngine: mode === 'NAT' ? 'IcsShared' : 'None',
              subnetPrefix: mode === 'NAT' ? '192.168.137.0/24' : null,
              allowManagementOs: allowMgmt,
              upstream:
                mode === 'Bridge'
                  ? draft.upstream
                  : mode === 'NAT'
                    ? draft.upstream || t('宿主 ICS 共享出口转发')
                    : allowMgmt
                      ? t('宿主与虚拟机二层互通')
                      : t('仅虚拟机之间二层互通'),
              hostIpv4: mode === 'NAT' ? '192.168.137.1' : allowMgmt ? '192.168.1.120' : '',
              sendRate: '0 Kbps',
              recvRate: '0 Kbps',
              sendPts: [0, 0, 0, 0, 0, 0, 0],
              recvPts: [0, 0, 0, 0, 0, 0, 0],
              endpoints: [],
              expanded: true
            };
            hostState.switches.forEach((s) => { s.expanded = false; });
            hostState.switches.unshift(newSw);
            hostState.selectedSwitchId = newId;
            hostState.switchViewMode = 'detail';
            if (hostState.topoInspector?.kind === 'create-switch') {
              hostState.topoInspector = null;
              hostState.topoRightInset = 0;
            }
          },
          { severity: 'success', text: tf('已创建虚拟交换机“{0}”', swName) },
          () => {
            hostState.switchViewMode = 'detail';
            const created = (hostState.switches || []).find((s) => s.name === swName);
            if (created) {
              hostState.selectedSwitchId = created.id;
            }
            if (hostState.topoInspector?.kind === 'create-switch') {
              hostState.topoInspector = null;
              hostState.topoRightInset = 0;
            }
          }
        );
        return;
      }

      const editModeBtn = e.target.closest('[data-sw-edit-mode]');
      if (editModeBtn && !editModeBtn.disabled) {
        const [id, nextMode] = (editModeBtn.getAttribute('data-sw-edit-mode') || '').split(':');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          const draft = getSwitchDraftFor(sw);
          draft.mode = nextMode;
          const avail = getAvailableUpstreamNics(nextMode, sw.id);
          if (!avail.some((n) => n.description === draft.upstream)) {
            draft.upstream = avail[0]?.description || '';
          }
          if (nextMode === 'NAT') draft.allowManagementOs = true;
          else if (nextMode === 'Bridge' && sw.mode !== 'Bridge') draft.allowManagementOs = true;
          else draft.allowManagementOs = Boolean(sw.allowManagementOs);
          renderHostAndNetworkPages();
        }
        return;
      }

      const editMgmtSw = e.target.closest('[data-sw-edit-mgmt]');
      if (editMgmtSw && !editMgmtSw.classList.contains('disabled')) {
        const id = editMgmtSw.getAttribute('data-sw-edit-mgmt');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          const draft = getSwitchDraftFor(sw);
          draft.allowManagementOs = !draft.allowManagementOs;
          renderHostAndNetworkPages();
        }
        return;
      }

      const discardBtn = e.target.closest('[data-sw-edit-discard]');
      if (discardBtn) {
        const id = discardBtn.getAttribute('data-sw-edit-discard');
        if (id) delete hostState.switchEditDrafts[id];
        renderHostAndNetworkPages();
        return;
      }

      const saveBtn = e.target.closest('[data-sw-edit-save]');
      if (saveBtn && !saveBtn.disabled) {
        const id = saveBtn.getAttribute('data-sw-edit-save');
        const sw = hostState.switches.find((x) => x.id === id);
        if (!sw || getSwitchReadOnlyReason(sw)) return;
        const draft = getSwitchDraftFor(sw);
        const v = validateSwitchConfig(draft, { isCreate: false, targetId: sw.id, targetSwitch: sw });
        if (!v.valid) {
          hostState.notice = { severity: 'error', text: v.error };
          renderHostAndNetworkPages();
          return;
        }
        const trimmedName = String(draft.name ?? sw.name ?? '').trim();
        const nameChanged = trimmedName !== String(sw.name || '');
        const keepWinNat = sw.natEngine === 'WinNat' && draft.mode === 'NAT';
        const configChanged =
          draft.mode !== (sw.mode || 'Isolated') ||
          (!keepWinNat && (draft.mode === 'Bridge' || draft.mode === 'NAT') && String(draft.upstream || '') !== String(sw.upstream || ''));
        const targetMgmt =
          draft.mode === 'NAT'
            ? true
            : draft.mode === 'Bridge' && sw.mode !== 'Bridge'
              ? true
              : Boolean(draft.allowManagementOs ?? sw.allowManagementOs);
        const upstreamNic = (hostState.nics || []).find(
          (n) => n && (n.description === draft.upstream || n.name === draft.upstream)
        ) || null;
        dispatchHostMutation(
          'updateSwitch',
          {
            id: sw.id,
            name: trimmedName,
            nameChanged,
            configChanged: configChanged || targetMgmt !== Boolean(sw.allowManagementOs),
            mode: draft.mode,
            upstream: upstreamNic,
            upstreamId: upstreamNic?.id || null,
            allowManagementOs: targetMgmt
          },
          () => {
            sw.name = trimmedName;
            if (configChanged || targetMgmt !== Boolean(sw.allowManagementOs)) {
              sw.mode = draft.mode;
              sw.allowManagementOs = targetMgmt;
              sw.switchKind = sw.mode === 'Bridge' ? 'External' : sw.allowManagementOs ? 'Internal' : 'Private';
              sw.natEngine = sw.mode === 'NAT' ? 'IcsShared' : 'None';
              sw.subnetPrefix = sw.mode === 'NAT' ? '192.168.137.0/24' : null;
              sw.upstream =
                sw.mode === 'Bridge'
                  ? draft.upstream
                  : sw.mode === 'NAT'
                    ? draft.upstream || t('宿主 ICS 共享出口转发')
                    : sw.allowManagementOs
                      ? t('宿主与虚拟机二层互通')
                      : t('仅虚拟机之间二层互通');
            }
            delete hostState.switchEditDrafts[sw.id];
            syncSwitchEndpointsFromAdapters();
          },
          { severity: 'success', text: t('已保存') },
          () => {
            delete hostState.switchEditDrafts[sw.id];
          }
        );
        return;
      }

      const delAskBtn = e.target.closest('[data-sw-delete-ask]');
      if (delAskBtn) {
        hostState.switchDeleteConfirmId = delAskBtn.getAttribute('data-sw-delete-ask');
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-delete-cancel]')) {
        hostState.switchDeleteConfirmId = null;
        renderHostAndNetworkPages();
        return;
      }

      const delConfirmBtn = e.target.closest('[data-sw-delete-confirm]');
      if (delConfirmBtn) {
        const id = delConfirmBtn.getAttribute('data-sw-delete-confirm');
        const idx = hostState.switches.findIndex((x) => x.id === id);
        if (idx >= 0 && !isHcnSwitch(hostState.switches[idx])) {
          const removedName = hostState.switches[idx].name;
          dispatchHostMutation(
            'deleteSwitch',
            { id },
            () => {
              hostState.switches.splice(idx, 1);
              delete hostState.switchEditDrafts[id];
              hostState.switchDeleteConfirmId = null;
              hostState.selectedSwitchId = hostState.switches[Math.min(idx, hostState.switches.length - 1)]?.id || null;
              syncSwitchEndpointsFromAdapters();
              if (hostState.topoInspector?.switchId === id) {
                hostState.topoInspector = null;
                hostState.selectedTopoNode = null;
                hostState.topoRightInset = 0;
              }
            },
            { severity: 'success', text: tf('已删除虚拟交换机“{0}”', removedName) },
            () => {
              delete hostState.switchEditDrafts[id];
              hostState.switchDeleteConfirmId = null;
              if (hostState.selectedSwitchId === id) {
                hostState.selectedSwitchId = hostState.switches[0]?.id || null;
              }
              if (hostState.topoInspector?.switchId === id) {
                hostState.topoInspector = null;
                hostState.selectedTopoNode = null;
                hostState.topoRightInset = 0;
              }
            }
          );
        }
        return;
      }

      if (rootEl.id === 'pageNetwork') {
        if (e.target.closest('#hostResetMacBtn')) {
          const minMac = '00-15-5D-01-00-00';
          const maxMac = '00-15-5D-01-FF-FF';
          dispatchHostMutation(
            'macRange',
            { minMac, maxMac },
            () => {
              hostState.draft.macMin = minMac;
              hostState.draft.macMax = maxMac;
              applyKeys(['macMin', 'macMax']);
            },
            { severity: 'success', text: t('已应用') }
          );
          return;
        }
        if (e.target.closest('#hostSaveMacBtn')) {
          const macRe = /^([0-9A-F]{2}-){5}[0-9A-F]{2}$/;
          const minMac = normalizeMacForCompare(hostState.draft.macMin);
          const maxMac = normalizeMacForCompare(hostState.draft.macMax);
          if (!macRe.test(minMac) || !macRe.test(maxMac)) {
            hostState.notice = {
              severity: 'error',
              text: t('MAC 地址格式无效，请输入有效的 12 位十六进制地址（格式 XX-XX-XX-XX-XX-XX）')
            };
            renderHostAndNetworkPages();
            return;
          }
          if (minMac.replace(/-/g, '') > maxMac.replace(/-/g, '')) {
            hostState.notice = {
              severity: 'error',
              text: t('MAC 地址范围无效：起始地址不能大于结束地址')
            };
            renderHostAndNetworkPages();
            return;
          }
          dispatchHostMutation(
            'macRange',
            { minMac, maxMac },
            () => {
              hostState.draft.macMin = minMac;
              hostState.draft.macMax = maxMac;
              applyKeys(['macMin', 'macMax']);
            },
            { severity: 'success', text: t('已应用') }
          );
          return;
        }
      }
    });

    rootEl.addEventListener('change', (e) => {
      if (e.target.matches('[data-sw-create-upstream]')) {
        hostState.switchCreateDraft.upstream = e.target.value;
        renderHostAndNetworkPages();
        return;
      }
      if (e.target.matches('[data-sw-edit-upstream]')) {
        const id = e.target.getAttribute('data-sw-edit-upstream');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          getSwitchDraftFor(sw).upstream = e.target.value;
          renderHostAndNetworkPages();
        }
      }
    });

    rootEl.addEventListener('input', (e) => {
      if (e.target.id === 'hostSwCreateNameInput') {
        hostState.switchCreateDraft.name = e.target.value;
        const v = validateSwitchConfig(hostState.switchCreateDraft, { isCreate: true });
        const submitBtn = rootEl.querySelector('#hostSwCreateSubmitBtn');
        const errBox = rootEl.querySelector('#hostSwCreateError');
        const errText = rootEl.querySelector('#hostSwCreateErrorText');
        if (submitBtn) submitBtn.disabled = !v.valid;
        if (errBox) errBox.hidden = !v.error;
        if (errText) errText.textContent = v.error;
        return;
      }
      if (e.target.id === 'hostSwEditNameInput') {
        const swId = e.target.getAttribute('data-sw-edit-name');
        const sw = (hostState.switches || []).find((x) => x.id === swId);
        if (!sw) return;
        const draft = getSwitchDraftFor(sw);
        draft.name = e.target.value;
        const v = validateSwitchConfig(draft, { isCreate: false, targetId: sw.id, targetSwitch: sw });
        const dirty = isSwitchDraftDirty(sw);
        const saveBtn = rootEl.querySelector('#hostSwEditSaveBtn');
        const errBox = rootEl.querySelector('#hostSwEditError');
        const errText = rootEl.querySelector('#hostSwEditErrorText');
        if (saveBtn) saveBtn.disabled = !(dirty && v.valid);
        if (errBox) errBox.hidden = !v.error;
        if (errText) errText.textContent = v.error;
        return;
      }
      if (e.target.id === 'hostSwSearchInput') {
        hostState.switchSearch = e.target.value;
        const listEl = rootEl.querySelector('.host-sw-list-scroll');
        if (listEl) {
          const q = String(hostState.switchSearch || '').trim().toLowerCase();
          const all = hostState.switches || [];
          const filtered = q
            ? all.filter(
                (s) =>
                  String(s.name || '').toLowerCase().includes(q) ||
                  String(s.upstream || '').toLowerCase().includes(q) ||
                  String(getSwitchModeLabel(s)).toLowerCase().includes(q)
              )
            : all;
          listEl.innerHTML = filtered.length
            ? filtered
                .map((sw) => {
                  const isSel = hostState.switchViewMode === 'detail' && hostState.selectedSwitchId === sw.id;
                  const eng = getSwitchEngineBadge(sw);
                  const dirtyDot = isSwitchDraftDirty(sw) ? `<span class="host-sw-item-dot" title="${t('有未保存更改')}"></span>` : '';
                  return `
                    <button type="button" class="host-sw-list-item ${isSel ? 'selected' : ''}" data-sw-select="${esc(sw.id)}">
                      <div class="host-sw-item-top">
                        <span class="host-sw-item-icon ${getSwitchModeToneClass(sw)}"><span class="fi">&#xE774;</span></span>
                        <span class="host-sw-item-name" title="${esc(sw.name)}">${esc(sw.name)}</span>
                        ${dirtyDot}
                      </div>
                      <div class="host-sw-item-bottom">
                        <div class="host-sw-item-badges">
                          <span class="host-sw-pill is-sm ${getSwitchModeToneClass(sw)}">${esc(getSwitchModeLabel(sw))}</span>
                          ${eng ? `<span class="host-sw-pill is-sm is-engine">${esc(eng)}</span>` : ''}
                        </div>
                        <span class="host-sw-item-count">${tf('{0} 台 VM', sw.endpoints.length)}</span>
                      </div>
                    </button>
                  `;
                })
                .join('')
            : `<div class="host-sw-list-empty">${q ? t('没有匹配的虚拟交换机') : t('暂无交换机')}</div>`;
        }
        return;
      }
      if (rootEl.id === 'pageNetwork' && (e.target.id === 'hostMacMinInput' || e.target.id === 'hostMacMaxInput')) {
        if (e.target.id === 'hostMacMinInput') hostState.draft.macMin = e.target.value;
        else hostState.draft.macMax = e.target.value;
        const saveMacBtn = rootEl.querySelector('#hostSaveMacBtn');
        const resetMacBtn = rootEl.querySelector('#hostResetMacBtn');
        if (saveMacBtn) saveMacBtn.disabled = !isMacPoolDirty() || Boolean(hostState.policyBusy);
        if (resetMacBtn) resetMacBtn.disabled = isMacPoolDefault() || Boolean(hostState.policyBusy);
      }
    });
  }

  bindSwitchWorkspaceEvents(page);

  page.addEventListener('input', (e) => {
    if (e.target.id === 'hostMacMinInput' || e.target.id === 'hostMacMaxInput') {
      if (e.target.id === 'hostMacMinInput') hostState.draft.macMin = e.target.value;
      else hostState.draft.macMax = e.target.value;
      const saveMacBtn = page.querySelector('#hostSaveMacBtn');
      const resetMacBtn = page.querySelector('#hostResetMacBtn');
      if (saveMacBtn) saveMacBtn.disabled = !isMacPoolDirty() || Boolean(hostState.policyBusy);
      if (resetMacBtn) resetMacBtn.disabled = isMacPoolDefault() || Boolean(hostState.policyBusy);
    }
  });

  renderHostPage();
}
