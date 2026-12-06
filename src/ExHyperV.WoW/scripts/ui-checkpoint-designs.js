// Fixed Winning Card Skeleton + Unified Directions A & C Snapshot Placeholder Art
import {
  DEFAULT_CHECKPOINT_ART_MODE,
  checkpointArtUsesBrandIcon,
  getCheckpointArtDataUrl,
  normalizeCheckpointArtMode
} from './checkpoint-placeholder-art.js';

function escapeCpHtml(text = '') {
  return String(text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function renderNodeThumbContent(homeMode) {
  const mode = normalizeCheckpointArtMode(homeMode);
  const dataUrl = getCheckpointArtDataUrl(mode);
  const showBrand = checkpointArtUsesBrandIcon(mode);
  return `
    <div class="cp-art-thumb is-${mode}" aria-hidden="true">
      ${dataUrl ? `<img class="cp-art-img" src="${dataUrl}" alt="" draggable="false" />` : ''}
      ${showBrand ? '<img class="cp-art-brand-icon" src="/ui-design/app-icon.webp" alt="" draggable="false" />' : ''}
    </div>
  `;
}

export function renderCheckpointWorkbench(host, opts) {
  const { state, initialNodes, isLive = false, onCheckpointAction = null, onCheckpointError = null } = opts || {};
  const homeMode = state.checkpointCandidate || DEFAULT_CHECKPOINT_ART_MODE;
  const rawNodes = Array.isArray(state.checkpointNodes) ? state.checkpointNodes : [];
  if (rawNodes.length === 0) {
    host.innerHTML = `<div style="opacity:0.6;font-size:13px;padding:18px 24px;">暂无快照节点</div>`;
    return;
  }
  const hasSnapshot = rawNodes.some((n) => n.type === 'Snapshot');
  const nodes = hasSnapshot
    ? rawNodes
    : (() => {
        const origin = rawNodes.find((n) => n.type === 'Origin');
        const cur = rawNodes.find((n) => n.type === 'Current');
        if (origin && cur) {
          return rawNodes
            .filter((n) => n.id !== origin.id)
            .map((n) => (n.id === cur.id ? { ...n, date: origin.date || n.date, parentId: null } : n));
        }
        return rawNodes;
      })();
  const byId = new Map(nodes.map((n) => [n.id, n]));
  const childrenMap = new Map();
  nodes.forEach((n) => childrenMap.set(n.id, []));
  nodes.forEach((n) => {
    if (n.parentId && childrenMap.has(n.parentId)) {
      childrenMap.get(n.parentId).push(n);
    }
  });

  const currentNode = nodes.find((n) => n.type === 'Current') || nodes[nodes.length - 1];
  const sel = byId.get(state.checkpointSelectedId) || currentNode;
  if (!sel) return;
  state.checkpointSelectedId = sel.id;
  const openNode = state.checkpointMenuOpenId ? byId.get(state.checkpointMenuOpenId) : null;

  const activeChainIds = new Set();
  let cursor = currentNode;
  let guard = 0;
  while (cursor && guard < 100) {
    activeChainIds.add(cursor.id);
    cursor = cursor.parentId ? byId.get(cursor.parentId) : null;
    guard++;
  }

  const shortTime = (d) => (d ? d.slice(5, 16) : '');

  const runLiveOp = async (act, payload) => {
    if (!isLive || typeof onCheckpointAction !== 'function') return false;
    if (state.checkpointBusy) return true;
    state.checkpointBusy = true;
    renderCheckpointWorkbench(host, opts);
    try {
      await onCheckpointAction(act, payload);
    } catch (err) {
      onCheckpointError?.(err?.message || '快照操作失败');
    } finally {
      state.checkpointBusy = false;
      renderCheckpointWorkbench(host, opts);
    }
    return true;
  };

  const createCheckpoint = async () => {
    const customName = (state.checkpointNewName || '').trim();
    if (isLive && typeof onCheckpointAction === 'function') {
      state.checkpointNewName = '';
      state.checkpointMenuOpenId = null;
      await runLiveOp('create', { name: customName });
      return;
    }
    const newId = `node-${Date.now()}`;
    const newName = customName || `快照 (${nodes.length})`;
    const newSnap = {
      id: newId,
      parentId: currentNode.parentId,
      name: newName,
      date: '2026-11-22 15:20:00',
      type: 'Snapshot'
    };
    currentNode.parentId = newId;
    nodes.splice(nodes.indexOf(currentNode), 0, newSnap);
    state.checkpointNewName = '';
    state.checkpointMenuOpenId = null;
    state.checkpointSelectedId = newId;
    renderCheckpointWorkbench(host, opts);
  };

  const canMergeNode = (node) => {
    if (!node || node.type !== 'Snapshot' || !node.parentId) return false;
    const parent = byId.get(node.parentId);
    if (!parent || parent.type !== 'Snapshot') return false;
    const parentKids = childrenMap.get(parent.id) || [];
    return parentKids.length === 1 && parentKids[0]?.id === node.id;
  };

  const performAction = async (act, targetId) => {
    const target = byId.get(targetId);
    if (!target) return;
    if (isLive && typeof onCheckpointAction === 'function') {
      state.checkpointMenuOpenId = null;
      state.checkpointConfirmDeleteId = null;
      await runLiveOp(act, { node: target });
      return;
    }
    if (act === 'restore') {
      currentNode.parentId = target.id;
      state.checkpointSelectedId = currentNode.id;
      state.checkpointMenuOpenId = null;
    } else if (act === 'mountDisk') {
      nodes.forEach((n) => {
        n.historicalDisk = false;
      });
      target.historicalDisk = true;
      state.checkpointMenuOpenId = null;
    } else if (act === 'dismountDisk') {
      target.historicalDisk = false;
      state.checkpointMenuOpenId = null;
    } else if (act === 'delete') {
      const removeIds = new Set();
      const collect = (id) => {
        if (id === currentNode.id) return;
        removeIds.add(id);
        (childrenMap.get(id) || []).forEach((k) => collect(k.id));
      };
      collect(target.id);
      if (removeIds.has(currentNode.parentId) && target.parentId) {
        currentNode.parentId = target.parentId;
      }
      state.checkpointNodes = nodes.filter((n) => !removeIds.has(n.id));
      state.checkpointSelectedId = currentNode.id;
      state.checkpointMenuOpenId = null;
      state.checkpointConfirmDeleteId = null;
    } else if (act === 'merge') {
      if (!canMergeNode(target)) return;
      const parent = byId.get(target.parentId);
      nodes.forEach((n) => {
        if (n.parentId === target.id) {
          n.parentId = parent.id;
        }
      });
      parent.date = target.date;
      state.checkpointNodes = nodes.filter((n) => n.id !== target.id);
      state.checkpointSelectedId = parent.id;
      state.checkpointMenuOpenId = null;
    }
    renderCheckpointWorkbench(host, opts);
  };

  const layoutTopo = () => {
    const roots = nodes.filter((n) => !n.parentId || !byId.has(n.parentId));
    const pos = new Map();
    const colStep = 212;
    const rowStep = 136;
    let leafRow = 0;
    const assign = (node, depth) => {
      const kids = childrenMap.get(node.id) || [];
      const x = 16 + depth * colStep;
      if (kids.length === 0) {
        const y = 20 + leafRow * rowStep;
        leafRow++;
        pos.set(node.id, { x, y });
        return y;
      }
      const ys = kids.map((k) => assign(k, depth + 1));
      const y = (ys[0] + ys[ys.length - 1]) / 2;
      pos.set(node.id, { x, y });
      return y;
    };
    roots.forEach((r) => assign(r, 0));
    let maxX = 800;
    let maxY = 380;
    pos.forEach((p) => {
      maxX = Math.max(maxX, p.x + 210);
      maxY = Math.max(maxY, p.y + 155);
    });
    return { pos, width: maxX, height: maxY };
  };

  const renderContextMenu = (node) => {
    const safeNodeId = escapeCpHtml(node.id);
    if (node.type === 'Current') {
      return `
        <button type="button" class="cp-ctx-item" id="cp2CreateBtn">
          <span class="fi">&#xE710;</span><span>新建快照</span>
        </button>
      `;
    }
    if (state.checkpointRenaming) {
      return `
        <div style="display:flex;align-items:center;gap:4px;padding:4px;">
          <input class="cp-input" id="cp2RenameInput" type="text" value="${escapeCpHtml(node.name)}" style="width:136px;height:25px;" />
          <button class="cp2-mini-btn is-primary" type="button" id="cp2RenameSave">保存</button>
          <button class="cp2-mini-btn" type="button" id="cp3CancelRename">取消</button>
        </div>
      `;
    }
    const mergeAllowed = canMergeNode(node);
    const mergeTip = mergeAllowed ? '' : '父节点为初始起点或存在其他分支，不可向父节点合并';
    const diskAct = node.historicalDisk ? 'dismountDisk' : 'mountDisk';
    const diskLabel = node.historicalDisk ? '卸载历史磁盘' : '挂载历史磁盘';
    const mergeLeftPath =
      'M 15.5 2 Q 15.7 2 15.85 2.15 Q 16 2.3 16 2.5 Q 16 3.38 15.74 4.22 Q 15.48 5.06 15.01 5.79 Q 14.54 6.51 13.88 7.08 Q 13.21 7.65 12.4 8 Q 13.21 8.35 13.88 8.92 Q 14.54 9.49 15.01 10.21 Q 15.48 10.94 15.74 11.78 Q 16 12.62 16 13.5 Q 16 13.7 15.85 13.85 Q 15.7 14 15.5 14 Q 15.3 14 15.15 13.85 Q 15 13.7 15 13.5 Q 15 12.15 14.33 10.99 Q 13.99 10.41 13.52 9.95 Q 13.05 9.48 12.5 9.16 Q 11.94 8.84 11.3 8.67 Q 10.67 8.5 10 8.5 H 1.7 L 4.85 11.65 Q 5 11.8 5 12 Q 5 12.2 4.85 12.35 Q 4.7 12.5 4.5 12.5 Q 4.3 12.5 4.15 12.35 L 0.15 8.35 Q 0 8.2 0 8 Q 0 7.8 0.15 7.65 L 4.15 3.65 Q 4.3 3.5 4.5 3.5 Q 4.7 3.5 4.85 3.65 Q 5 3.8 5 4 Q 5 4.2 4.85 4.35 L 1.7 7.5 H 10 Q 10.67 7.5 11.3 7.33 Q 11.94 7.16 12.5 6.84 Q 13.05 6.52 13.52 6.05 Q 13.99 5.59 14.33 5.01 Q 15 3.85 15 2.5 Q 15 2.3 15.15 2.15 Q 15.3 2 15.5 2 Z';
    return `
      <button type="button" class="cp-ctx-item" data-cp2-act="restore" data-cp2-id="${safeNodeId}">
        <span class="fi">&#xE81C;</span><span>应用</span>
      </button>
      <button type="button" class="cp-ctx-item" data-cp2-rename="${safeNodeId}">
        <span class="fi">&#xE70F;</span><span>重命名</span>
      </button>
      ${(!isLive || node.vhdPath || node.historicalDisk) ? `
        <button type="button" class="cp-ctx-item" data-cp2-act="${diskAct}" data-cp2-id="${safeNodeId}">
          <span class="fi">${node.historicalDisk ? '&#xE74E;' : '&#xEDA2;'}</span><span>${diskLabel}</span>
        </button>
      ` : ''}
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item" data-cp2-act="merge" data-cp2-id="${safeNodeId}" ${mergeAllowed ? '' : 'disabled'} title="${mergeTip}">
        <span class="fi"><svg class="fi-svg" viewBox="0 0 16 16" aria-hidden="true" focusable="false"><path d="${mergeLeftPath}"/></svg></span><span>合并</span>
      </button>
      <button type="button" class="cp-ctx-item is-danger" data-cp2-delete-prompt="${safeNodeId}">
        <span class="fi">&#xE74D;</span><span>删除</span>
      </button>
    `;
  };

  const { pos, width, height } = layoutTopo();
  const cardW = 176;
  const cardH = 118;

  const baseEdgesSvg = nodes
    .filter((n) => n.parentId && pos.has(n.parentId) && pos.has(n.id))
    .map((n) => {
      const pPos = pos.get(n.parentId);
      const nPos = pos.get(n.id);
      const x1 = pPos.x + cardW;
      const y1 = pPos.y + cardH / 2;
      const x2 = nPos.x;
      const y2 = nPos.y + cardH / 2;
      const cx = (x1 + x2) / 2;
      const onChain = activeChainIds.has(n.id) && activeChainIds.has(n.parentId);
      if (onChain) {
        return `<path d="M ${x1} ${y1} C ${cx} ${y1}, ${cx} ${y2}, ${x2} ${y2}" fill="none" stroke="var(--VmAccentBrush)" stroke-width="2.4" />`;
      }
      return `<path d="M ${x1} ${y1} C ${cx} ${y1}, ${cx} ${y2}, ${x2} ${y2}" fill="none" stroke="rgba(160,160,160,0.45)" stroke-width="1.6" stroke-dasharray="5,4" />`;
    })
    .join('');

  const mountedDiskEdgesSvg = nodes
    .filter((n) => n.historicalDisk && currentNode && n.id !== currentNode.id && pos.has(n.id) && pos.has(currentNode.id))
    .map((n) => {
      const fromPos = pos.get(n.id);
      const toPos = pos.get(currentNode.id);
      const x1 = fromPos.x + cardW / 2;
      const y1 = fromPos.y + cardH / 2;
      const x2 = toPos.x + cardW / 2;
      const y2 = toPos.y + cardH / 2;
      const dx = Math.max(40, Math.abs(x2 - x1));
      return `<path d="M ${x1} ${y1} C ${x1 + dx * 0.5} ${y1}, ${x2 - dx * 0.5} ${y2}, ${x2} ${y2}" fill="none" stroke="#ffd700" stroke-width="3" stroke-dasharray="5,4" opacity="0.95" />`;
    })
    .join('');

  const pathsSvg = baseEdgesSvg + mountedDiskEdgesSvg;

  const nodesHtml = nodes
    .map((n) => {
      const p = pos.get(n.id);
      const isCur = n.type === 'Current';
      const isSel = n.id === sel.id;
      const badge = isCur ? '<span class="cp-badge is-live">当前</span>' : '';

      const safeId = escapeCpHtml(n.id);
      const safeName = escapeCpHtml(n.name);
      return `
        <div class="cp-topo-node ${isSel ? 'is-selected' : ''} ${n.historicalDisk ? 'is-historical-disk' : ''}" data-st-node="${safeId}" style="left:${p.x}px;top:${p.y}px;width:${cardW}px;height:${cardH}px;padding:0;display:block;">
          <div class="cp-node-thumb">
            ${renderNodeThumbContent(homeMode)}
            ${badge ? `<div class="cp-node-badges">${badge}</div>` : ''}
          </div>
          <div class="cp-node-body">
            <div class="cp-node-title" title="${safeName}">${safeName}</div>
            <div class="cp-node-meta"><span>${escapeCpHtml(shortTime(n.date))}</span></div>
          </div>
        </div>
      `;
    })
    .join('');

  let flyoutHtml = '';
  if (openNode && openNode.type !== 'Origin' && pos.has(openNode.id)) {
    const pOpen = pos.get(openNode.id);
    const menuX = Number.isFinite(state.checkpointCtxX)
      ? Math.max(8, Math.min(state.checkpointCtxX, width - 170))
      : Math.min(pOpen.x + cardW - 18, width - 170);
    const menuY = Number.isFinite(state.checkpointCtxY)
      ? Math.max(8, Math.min(state.checkpointCtxY, height - 150))
      : pOpen.y + 42;
    flyoutHtml = `<div class="cp-ctx-menu" data-cp-keep-open="1" style="left:${menuX}px;top:${menuY}px;">${renderContextMenu(openNode)}</div>`;
  }

  const confirmDeleteNode = state.checkpointConfirmDeleteId
    ? byId.get(state.checkpointConfirmDeleteId)
    : null;
  const collectChildSnapshots = (nodeId) => {
    const res = [];
    const visit = (id) => {
      for (const kid of childrenMap.get(id) || []) {
        if (kid.type === 'Snapshot') {
          res.push(kid.name);
          visit(kid.id);
        }
      }
    };
    visit(nodeId);
    return res;
  };
  const deleteDescendants = confirmDeleteNode ? collectChildSnapshots(confirmDeleteNode.id) : [];
  const confirmDialogHtml = confirmDeleteNode
    ? `
      <div class="cp-confirm-backdrop" id="cpConfirmBackdrop" data-cp-keep-open="1">
        <div class="cp-confirm-dialog" role="dialog" aria-modal="true" aria-labelledby="cpConfirmTitle">
          <div class="cp-confirm-title" id="cpConfirmTitle">删除快照</div>
          <div class="cp-confirm-body">
            ${
              deleteDescendants.length > 0
                ? `<p>将删除“<strong>${escapeCpHtml(confirmDeleteNode.name)}</strong>”以及后面的全部 ${deleteDescendants.length} 个子快照（${escapeCpHtml(deleteDescendants.join('、'))}），无法恢复。如果只想移除当前节点并保留后续快照，请使用“合并”。</p>`
                : `<p>确定永久删除“<strong>${escapeCpHtml(confirmDeleteNode.name)}</strong>”吗？删除后无法恢复。</p>`
            }
          </div>
          <div class="cp-confirm-actions">
            <button type="button" class="cp-confirm-btn is-danger" id="cpConfirmDeleteOk">删除</button>
            <button type="button" class="cp-confirm-btn" id="cpConfirmDeleteCancel">取消</button>
          </div>
        </div>
      </div>
    `
    : '';

  const isFullscreen = Boolean(state.checkpointFullscreen);
  const isCheckpointsEnabled = state.checkpointEnabled !== false;
  if (!state.checkpointUserTransformed && pos.size > 0 && host.clientWidth > 60 && host.clientHeight > 60) {
    let minX = Infinity;
    let maxX = -Infinity;
    let minY = Infinity;
    let maxY = -Infinity;
    pos.forEach((p) => {
      minX = Math.min(minX, p.x);
      maxX = Math.max(maxX, p.x + cardW);
      minY = Math.min(minY, p.y);
      maxY = Math.max(maxY, p.y + cardH);
    });
    const bw = Math.max(1, maxX - minX);
    const bh = Math.max(1, maxY - minY);
    const vw = host.clientWidth;
    const vh = host.clientHeight;
    const fitZoom = Math.min((vw - 48) / bw, (vh - 48) / bh);
    const targetZoom = bw <= vw - 48 && bh <= vh - 48 ? 1.0 : Number(Math.max(0.72, Math.min(1.0, fitZoom)).toFixed(2));
    const centerX = (minX + maxX) / 2;
    const centerY = (minY + maxY) / 2;
    state.checkpointZoom = targetZoom;
    state.checkpointPanX = vw / 2 - centerX * targetZoom;
    state.checkpointPanY = vh / 2 - centerY * targetZoom;
  }
  const panX = Number(state.checkpointPanX) || 0;
  const panY = Number(state.checkpointPanY) || 0;
  const zoom = Number(state.checkpointZoom) || 1;
  const winEl = document.getElementById('winuiWindow');
  if (winEl && typeof winEl.classList?.toggle === 'function') {
    winEl.classList.toggle('is-cp-fullscreen', isFullscreen);
  }

  host.innerHTML = `
    <div class="cp2-root${state.checkpointBusy ? ' is-busy' : ''}"${state.checkpointBusy ? ' data-cp-busy="1"' : ''}>
      <div class="cp6-stage" id="cpCanvasBg">
        <div class="cp6-pan-layer${isCheckpointsEnabled ? '' : ' is-cp-disabled'}" id="cpPanLayer" style="width:${width}px;height:${height}px;transform:translate3d(${panX}px, ${panY}px, 0) scale(${zoom});">
          <svg class="cp-topo-svg" width="${width}" height="${height}">${pathsSvg}</svg>
          ${nodesHtml}
          ${isCheckpointsEnabled ? flyoutHtml : ''}
        </div>
        ${confirmDialogHtml}
        <div class="cp6-bottom-controls" data-cp-keep-open="1">
          <button type="button" role="switch" aria-checked="${isCheckpointsEnabled ? 'true' : 'false'}" class="winui-switch${isCheckpointsEnabled ? ' on' : ''}" id="cpEnabledToggleBtn" data-cp-keep-open="1" title="快照" aria-label="快照"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></button>
          <button type="button" class="cp6-reset-pill cp6-icon-btn" id="cpFullscreenBtn" data-cp-keep-open="1" title="${isFullscreen ? '退出全屏' : '全屏显示'}" aria-label="${isFullscreen ? '退出全屏' : '全屏显示'}"><span class="fi">${isFullscreen ? '&#xE73F;' : '&#xE740;'}</span></button>
        </div>
      </div>
    </div>
  `;

  // Pan & Zoom (Mouse, Touchpad & 2-finger Touch Pinch)
  let justDragged = false;
  const bg = document.getElementById('cpCanvasBg');
  const panLayer = document.getElementById('cpPanLayer');
  if (bg && panLayer) {
    let dragging = false;
    let dragPointerId = null;
    let startClientX = 0;
    let startClientY = 0;
    let origPanX = panX;
    let origPanY = panY;
    const activeTouchPointers = new Map();
    let pinching = false;
    let lastPinchDistance = 0;
    let lastPinchCenter = null;

    const applyTransform = () => {
      const x = Number(state.checkpointPanX) || 0;
      const y = Number(state.checkpointPanY) || 0;
      const z = Number(state.checkpointZoom) || 1;
      panLayer.style.transform = `translate3d(${x}px, ${y}px, 0) scale(${z})`;
    };

    const getPinchMetrics = (rect) => {
      const pts = Array.from(activeTouchPointers.values());
      const dist = Math.max(1, Math.hypot(pts[1].x - pts[0].x, pts[1].y - pts[0].y));
      const center = {
        x: (pts[0].x + pts[1].x) / 2 - rect.left,
        y: (pts[0].y + pts[1].y) / 2 - rect.top
      };
      return { dist, center };
    };

    bg.addEventListener('pointerdown', (e) => {
      if (!isCheckpointsEnabled) return;
      if (e.target.closest('input') || e.target.closest('[data-cp-keep-open]')) return;

      if (e.pointerType === 'touch') {
        activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
        if (activeTouchPointers.size >= 2) {
          dragging = false;
          dragPointerId = null;
          pinching = true;
          justDragged = true;
          const rect = bg.getBoundingClientRect();
          const metrics = getPinchMetrics(rect);
          lastPinchDistance = metrics.dist;
          lastPinchCenter = metrics.center;
          try { bg.setPointerCapture(e.pointerId); } catch {}
          return;
        }
        if (e.target.closest('button')) return;
        dragging = true;
        dragPointerId = e.pointerId;
        justDragged = false;
        startClientX = e.clientX;
        startClientY = e.clientY;
        origPanX = Number(state.checkpointPanX) || 0;
        origPanY = Number(state.checkpointPanY) || 0;
        try { bg.setPointerCapture(e.pointerId); } catch {}
        return;
      }

      if (e.button !== 0 && e.button !== 1) return;
      if (e.target.closest('button')) return;
      dragging = true;
      dragPointerId = e.pointerId;
      justDragged = false;
      startClientX = e.clientX;
      startClientY = e.clientY;
      origPanX = Number(state.checkpointPanX) || 0;
      origPanY = Number(state.checkpointPanY) || 0;
      try { bg.setPointerCapture(e.pointerId); } catch {}
    });

    bg.addEventListener('pointermove', (e) => {
      if (e.pointerType === 'touch' && activeTouchPointers.has(e.pointerId)) {
        activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
        if (activeTouchPointers.size >= 2) {
          const rect = bg.getBoundingClientRect();
          const { dist, center } = getPinchMetrics(rect);
          if (lastPinchDistance > 0 && lastPinchCenter) {
            const curZoom = Number(state.checkpointZoom) || 1;
            const nextZoom = Math.min(1.85, Math.max(0.45, curZoom * (dist / lastPinchDistance)));
            const ratio = nextZoom / curZoom;
            const curX = Number(state.checkpointPanX) || 0;
            const curY = Number(state.checkpointPanY) || 0;
            state.checkpointPanX = center.x - (lastPinchCenter.x - curX) * ratio;
            state.checkpointPanY = center.y - (lastPinchCenter.y - curY) * ratio;
            state.checkpointZoom = nextZoom;
            state.checkpointUserTransformed = true;
            applyTransform();
          }
          lastPinchDistance = dist;
          lastPinchCenter = center;
          return;
        }
        if (pinching) return;
      }

      if (!dragging || e.pointerId !== dragPointerId) return;
      const dx = e.clientX - startClientX;
      const dy = e.clientY - startClientY;
      if (!justDragged && Math.hypot(dx, dy) > 4) {
        justDragged = true;
        bg.classList.add('is-dragging');
      }
      if (justDragged) {
        state.checkpointPanX = origPanX + dx;
        state.checkpointPanY = origPanY + dy;
        state.checkpointUserTransformed = true;
        applyTransform();
      }
    });

    const endDrag = (e) => {
      if (activeTouchPointers.delete(e.pointerId)) {
        if (activeTouchPointers.size >= 2) {
          const rect = bg.getBoundingClientRect();
          const metrics = getPinchMetrics(rect);
          lastPinchDistance = metrics.dist;
          lastPinchCenter = metrics.center;
        } else {
          lastPinchDistance = 0;
          lastPinchCenter = null;
          if (activeTouchPointers.size === 0) pinching = false;
        }
        try { bg.releasePointerCapture(e.pointerId); } catch {}
      }
      if (!dragging || e.pointerId !== dragPointerId) return;
      dragging = false;
      dragPointerId = null;
      bg.classList.remove('is-dragging');
      try { bg.releasePointerCapture(e.pointerId); } catch {}
    };
    bg.addEventListener('pointerup', endDrag);
    bg.addEventListener('pointercancel', endDrag);

    bg.addEventListener(
      'wheel',
      (e) => {
        if (!isCheckpointsEnabled) return;
        e.preventDefault();
        if (!e.ctrlKey && Math.abs(e.deltaX) > Math.abs(e.deltaY) && Math.abs(e.deltaX) > 0) {
          state.checkpointPanX = (Number(state.checkpointPanX) || 0) - e.deltaX * 0.5;
          state.checkpointUserTransformed = true;
          applyTransform();
          return;
        }
        const rect = bg.getBoundingClientRect();
        const curZoom = Number(state.checkpointZoom) || 1;
        let nextZoom;
        if (e.ctrlKey || Math.abs(e.deltaY) < 40) {
          const factor = Math.exp(-e.deltaY * 0.008);
          nextZoom = Math.min(1.85, Math.max(0.45, curZoom * factor));
        } else {
          const step = e.deltaY < 0 ? 0.1 : -0.1;
          nextZoom = Math.min(1.85, Math.max(0.45, +Number((curZoom + step).toFixed(2))));
        }
        if (Math.abs(nextZoom - curZoom) < 0.0005) return;
        const mx = e.clientX - rect.left;
        const my = e.clientY - rect.top;
        const curX = Number(state.checkpointPanX) || 0;
        const curY = Number(state.checkpointPanY) || 0;
        const ratio = nextZoom / curZoom;
        state.checkpointPanX = mx - (mx - curX) * ratio;
        state.checkpointPanY = my - (my - curY) * ratio;
        state.checkpointZoom = nextZoom;
        state.checkpointUserTransformed = true;
        applyTransform();
      },
      { passive: false }
    );

    bg.addEventListener('click', (e) => {
      if (justDragged) {
        justDragged = false;
        return;
      }
      if (e.target.closest('[data-cp-keep-open]')) return;
      if (state.checkpointMenuOpenId) {
        state.checkpointMenuOpenId = null;
        state.checkpointRenaming = false;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  const enabledToggleBtn = document.getElementById('cpEnabledToggleBtn');
  if (enabledToggleBtn) {
    enabledToggleBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      const nextEnabled = state.checkpointEnabled === false;
      if (isLive && typeof onCheckpointAction === 'function') {
        void runLiveOp('setEnabled', { enabled: nextEnabled });
        return;
      }
      state.checkpointEnabled = nextEnabled;
      if (state.selectedVmId && state.checkpointEnabledByVm) {
        state.checkpointEnabledByVm[state.selectedVmId] = state.checkpointEnabled;
      }
      renderCheckpointWorkbench(host, opts);
    });
  }

  const fullscreenBtn = document.getElementById('cpFullscreenBtn');
  if (fullscreenBtn) {
    fullscreenBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointFullscreen = !state.checkpointFullscreen;
      renderCheckpointWorkbench(host, opts);
    });
  }

  host.querySelectorAll('[data-st-node]').forEach((el) => {
    el.addEventListener('click', (e) => {
      if (!isCheckpointsEnabled) return;
      if (justDragged) {
        justDragged = false;
        return;
      }
      if (e.target.closest('button') || e.target.closest('input') || e.target.closest('[data-cp-keep-open]')) return;
      e.stopPropagation();
      const clickedId = el.getAttribute('data-st-node');
      state.checkpointSelectedId = clickedId;
      state.checkpointMenuOpenId = null;
      state.checkpointRenaming = false;
      renderCheckpointWorkbench(host, opts);
    });

    el.addEventListener('contextmenu', (e) => {
      if (!isCheckpointsEnabled || state.checkpointBusy) return;
      const clickedId = el.getAttribute('data-st-node');
      const clickedNode = byId.get(clickedId);
      if (!clickedNode || clickedNode.type === 'Origin') return;
      e.preventDefault();
      e.stopPropagation();
      if (bg && typeof bg.getBoundingClientRect === 'function') {
        const rect = bg.getBoundingClientRect();
        const curX = Number(state.checkpointPanX) || 0;
        const curY = Number(state.checkpointPanY) || 0;
        const curZ = Number(state.checkpointZoom) || 1;
        state.checkpointCtxX = Math.round((e.clientX - rect.left - curX) / curZ);
        state.checkpointCtxY = Math.round((e.clientY - rect.top - curY) / curZ);
      } else {
        state.checkpointCtxX = undefined;
        state.checkpointCtxY = undefined;
      }
      state.checkpointSelectedId = clickedId;
      state.checkpointMenuOpenId = clickedId;
      state.checkpointRenaming = false;
      renderCheckpointWorkbench(host, opts);
    });
  });

  const nameInput = document.getElementById('cp2NewNameInput');
  if (nameInput) {
    nameInput.addEventListener('input', (e) => {
      state.checkpointNewName = e.target.value;
    });
    nameInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        void createCheckpoint();
      } else if (e.key === 'Escape') {
        e.preventDefault();
        state.checkpointMenuOpenId = null;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  const createBtn = document.getElementById('cp2CreateBtn');
  if (createBtn) {
    createBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      void createCheckpoint();
    });
  }

  host.querySelectorAll('[data-cp2-act]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      void performAction(btn.getAttribute('data-cp2-act'), btn.getAttribute('data-cp2-id'));
    });
  });

  host.querySelectorAll('[data-cp2-delete-prompt]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointConfirmDeleteId = btn.getAttribute('data-cp2-delete-prompt');
      state.checkpointMenuOpenId = null;
      renderCheckpointWorkbench(host, opts);
    });
  });

  const confirmDeleteOk = document.getElementById('cpConfirmDeleteOk');
  if (confirmDeleteOk) {
    confirmDeleteOk.addEventListener('click', (e) => {
      e.stopPropagation();
      if (state.checkpointConfirmDeleteId) {
        void performAction('delete', state.checkpointConfirmDeleteId);
      }
    });
  }

  const confirmDeleteCancel = document.getElementById('cpConfirmDeleteCancel');
  if (confirmDeleteCancel) {
    confirmDeleteCancel.focus?.();
    confirmDeleteCancel.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointConfirmDeleteId = null;
      renderCheckpointWorkbench(host, opts);
    });
  }

  const confirmBackdrop = document.getElementById('cpConfirmBackdrop');
  if (confirmBackdrop) {
    confirmBackdrop.addEventListener('click', (e) => {
      if (e.target === confirmBackdrop) {
        state.checkpointConfirmDeleteId = null;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  host.querySelectorAll('[data-cp2-rename]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointSelectedId = btn.getAttribute('data-cp2-rename');
      state.checkpointRenaming = true;
      renderCheckpointWorkbench(host, opts);
    });
  });

  const commitRename = async () => {
    const target = openNode || sel;
    const val = (document.getElementById('cp2RenameInput')?.value || '').trim();
    state.checkpointRenaming = false;
    state.checkpointMenuOpenId = null;
    if (isLive && typeof onCheckpointAction === 'function') {
      if (val && target) {
        await runLiveOp('rename', { node: target, newName: val });
        return;
      }
      renderCheckpointWorkbench(host, opts);
      return;
    }
    if (val && target) target.name = val;
    renderCheckpointWorkbench(host, opts);
  };

  const renameInput = document.getElementById('cp2RenameInput');
  if (renameInput) {
    renameInput.focus?.();
    renameInput.select?.();
    renameInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        void commitRename();
      } else if (e.key === 'Escape') {
        e.preventDefault();
        state.checkpointRenaming = false;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  const renameSave = document.getElementById('cp2RenameSave');
  if (renameSave) {
    renameSave.addEventListener('click', (e) => {
      e.stopPropagation();
      void commitRename();
    });
  }

  const cancelRename = document.getElementById('cp3CancelRename');
  if (cancelRename) {
    cancelRename.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointRenaming = false;
      renderCheckpointWorkbench(host, opts);
    });
  }

  if (typeof document !== 'undefined' && !host.__cpKeyBound) {
    host.__cpKeyBound = true;
    document.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape') return;
      if (state.activeTabKey !== 'checkpoints' || state.navTarget !== 'vm') return;
      if (state.checkpointConfirmDeleteId) {
        state.checkpointConfirmDeleteId = null;
        renderCheckpointWorkbench(host, opts);
      } else if (state.checkpointMenuOpenId) {
        state.checkpointRenaming = false;
        state.checkpointMenuOpenId = null;
        renderCheckpointWorkbench(host, opts);
      } else if (state.checkpointFullscreen) {
        state.checkpointFullscreen = false;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }
}
