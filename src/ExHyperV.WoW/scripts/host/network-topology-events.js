import {
  applyHostTopoFocusDom,
  applyTopoEdgeCut,
  attachWmiSwitchToHost,
  bindWmiSwitchToNic,
  captureMockVmPortState,
  connectVmPortToSwitch,
  isCuttableTopoEdge,
  latestHostTopo,
  recordTopoWireUserAction,
  sampleTopoEdgePoints,
  syncHostTopoViewport,
  topoPolylineCrossesEdge
} from './network-overview.js';
import { renderHostAndNetworkPages, renderHostPage, syncHostLedTooltip } from './page.js';
import { hostState } from './state.js';
import { isHcnSwitch } from './switch-helpers.js';
import { t, tf } from '../i18n.js';

export function bindNetworkTopologyEvents({ page }) {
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

  const canSwitchAttachHost = (_switchId) => false;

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
    const wireColor = snap?.role === 'host-drop'
      ? (snap.color || drag.sourceSock.color)
      : drag.sourceSock.role === 'sw-out'
        ? drag.sourceSock.color
        : (snap ? (snap.color || drag.sourceSock.color) : drag.sourceSock.color);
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
        const cutHistoryItems = [];
        (latestHostTopo?.edges || []).forEach((edge) => {
          if (!hitIds.has(edge.id)) return;
          const isVmWire = edge.kind === 'vm-live' || edge.kind === 'vm-off';
          const before = isVmWire ? captureMockVmPortState(edge.toPortId) : null;
          if (applyTopoEdgeCut(edge)) {
            cutCount++;
            if (before?.isConnected) {
              cutHistoryItems.push({
                portId: before.portId,
                vmName: before.vmName,
                portName: before.portName,
                before: { isConnected: true, switchId: before.switchId, switchName: before.switchName },
                after: { isConnected: false, switchId: null, switchName: null }
              });
            }
          }
        });
        if (cutHistoryItems.length > 0) recordTopoWireUserAction(cutHistoryItems);
        if (cutCount > 0) {
          hostState.notice = { severity: 'success', text: cutCount === 1 ? t('已断开 1 条连线') : tf('已断开 {0} 条连线', cutCount) };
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
              text: tf('宿主机已连接到虚拟交换机“{0}”', res.sw.name)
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
          const before = captureMockVmPortState(vmSock.portId);
          if (connectVmPortToSwitch(vmSock.portId, swSock.switchId)) {
            if (before) {
              recordTopoWireUserAction([{
                portId: before.portId,
                vmName: before.vmName,
                portName: before.portName,
                before: { isConnected: before.isConnected, switchId: before.switchId, switchName: before.switchName },
                after: { isConnected: true, switchId: swSock.switchId, switchName: swSock.switchName }
              }]);
            }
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
        const before = captureMockVmPortState(src.portId);
        if (connectVmPortToSwitch(src.portId, null)) {
          if (before?.isConnected) {
            recordTopoWireUserAction([{
              portId: before.portId,
              vmName: before.vmName,
              portName: before.portName,
              before: { isConnected: true, switchId: before.switchId, switchName: before.switchName },
              after: { isConnected: false, switchId: null, switchName: null }
            }]);
          }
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
  function clearDragClick() {
    topoJustDragged = false;
  }

  function consumeDragClick() {
    const dragged = topoJustDragged;
    clearDragClick();
    return dragged;
  }

  return { clearDragClick, consumeDragClick };
}
