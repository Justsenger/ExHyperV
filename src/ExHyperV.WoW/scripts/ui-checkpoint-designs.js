// Fixed Winning Card Skeleton + Unified Directions A & C Snapshot Placeholder Art
import {
  DEFAULT_CHECKPOINT_ART_MODE,
  checkpointArtUsesBrandIcon,
  getCheckpointArtDataUrl,
  normalizeCheckpointArtMode
} from './checkpoint-placeholder-art.js';

import { t, tf } from './i18n.js';

const MERGE_LEFT_PATH =
  'M 15.5 2 Q 15.7 2 15.85 2.15 Q 16 2.3 16 2.5 Q 16 3.38 15.74 4.22 Q 15.48 5.06 15.01 5.79 Q 14.54 6.51 13.88 7.08 Q 13.21 7.65 12.4 8 Q 13.21 8.35 13.88 8.92 Q 14.54 9.49 15.01 10.21 Q 15.48 10.94 15.74 11.78 Q 16 12.62 16 13.5 Q 16 13.7 15.85 13.85 Q 15.7 14 15.5 14 Q 15.3 14 15.15 13.85 Q 15 13.7 15 13.5 Q 15 12.15 14.33 10.99 Q 13.99 10.41 13.52 9.95 Q 13.05 9.48 12.5 9.16 Q 11.94 8.84 11.3 8.67 Q 10.67 8.5 10 8.5 H 1.7 L 4.85 11.65 Q 5 11.8 5 12 Q 5 12.2 4.85 12.35 Q 4.7 12.5 4.5 12.5 Q 4.3 12.5 4.15 12.35 L 0.15 8.35 Q 0 8.2 0 8 Q 0 7.8 0.15 7.65 L 4.15 3.65 Q 4.3 3.5 4.5 3.5 Q 4.7 3.5 4.85 3.65 Q 5 3.8 5 4 Q 5 4.2 4.85 4.35 L 1.7 7.5 H 10 Q 10.67 7.5 11.3 7.33 Q 11.94 7.16 12.5 6.84 Q 13.05 6.52 13.52 6.05 Q 13.99 5.59 14.33 5.01 Q 15 3.85 15 2.5 Q 15 2.3 15.15 2.15 Q 15.3 2 15.5 2 Z';

const CARD_W = 176;
const CARD_H = 118;
const COL_STEP = 212;
const ROW_STEP = 136;

function escapeCpHtml(text = '') {
  return String(text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function normalizePendingKind(raw) {
  const val = String(raw ?? '').trim().toLowerCase();
  if (val === 'outcomeunknown') return 'OutcomeUnknown';
  if (val === 'cleanuprequired') return 'CleanupRequired';
  return '';
}

function extractPendingWriteInfo(source, fallbackMount = null) {
  if (!source || typeof source !== 'object') return null;
  const containers = [
    source,
    source.payload,
    source.result,
    source.data,
    source.payload?.result,
    source.result?.result
  ].filter((c) => c && typeof c === 'object');

  let kind = '';
  let errorText = '';
  let steps = [];
  for (const obj of containers) {
    if (!kind) {
      kind = normalizePendingKind(obj.errorKind ?? obj.ErrorKind ?? obj.kind ?? obj.Kind);
    }
    if (!errorText) {
      const candidateErr = obj.error ?? obj.Error ?? obj.message ?? obj.Message;
      if (typeof candidateErr === 'string' && candidateErr.trim()) {
        errorText = candidateErr.trim();
      }
    }
    if (steps.length === 0) {
      const rawSteps = obj.steps ?? obj.Steps;
      if (Array.isArray(rawSteps) && rawSteps.length > 0) {
        steps = rawSteps;
      }
    }
  }
  if (!kind) return null;

  const stepLines = steps
    .map((step) => {
      if (!step || typeof step !== 'object') return '';
      const name = String(step.name ?? step.Name ?? '').trim();
      const st = String(step.state ?? step.State ?? '').trim();
      const resId = String(step.resourceId ?? step.ResourceId ?? '').trim();
      if (!name && !st && !resId) return '';
      return [name, st ? `(${st})` : '', resId].filter(Boolean).join(' ');
    })
    .filter(Boolean);

  const lines = [t('快照写入已暂停，请先核实原 Hyper-V 作业和剩余挂接状态')];
  if (errorText) lines.push(errorText);
  if (stepLines.length > 0) lines.push(stepLines.join('\n'));
  return {
    detail: lines.join('\n'),
    kind,
    mount: source.mount || fallbackMount || null
  };
}

function getPendingVmKey(state, opts) {
  return String(opts?.vm?.id || state?.selectedVmId || '__default__');
}

function readPendingWrite(state, opts, vmKey) {
  const fromMap = state?.checkpointPendingWritesByVm?.[vmKey];
  if (fromMap && typeof fromMap === 'object') return fromMap;
  const external = opts?.pendingWrite || opts?.vm?.pendingCheckpointWrite || state?.checkpointPendingWrite || null;
  if (!external || typeof external !== 'object') return null;
  const kind = normalizePendingKind(external.kind ?? external.errorKind ?? external.ErrorKind) || 'OutcomeUnknown';
  const detail = typeof external.detail === 'string' && external.detail.trim()
    ? external.detail
    : extractPendingWriteInfo({ ...external, errorKind: kind }, external.mount)?.detail ||
      t('快照写入已暂停，请先核实原 Hyper-V 作业和剩余挂接状态');
  return { detail, kind, mount: external.mount || null };
}

function setPendingWrite(state, vmKey, entry) {
  if (!state.checkpointPendingWritesByVm || typeof state.checkpointPendingWritesByVm !== 'object') {
    state.checkpointPendingWritesByVm = {};
  }
  if (entry) {
    state.checkpointPendingWritesByVm[vmKey] = entry;
  } else {
    delete state.checkpointPendingWritesByVm[vmKey];
    if (state.checkpointPendingWrite) state.checkpointPendingWrite = null;
  }
}

function parseDateSortKey(raw) {
  const str = String(raw ?? '').trim();
  if (!str) return { ts: NaN, str: '' };
  const normalized = str.includes('T') ? str : str.replace(' ', 'T');
  const ts = Date.parse(normalized);
  return { ts, str };
}

function compareNodesByDate(a, b) {
  const ka = parseDateSortKey(a?.date);
  const kb = parseDateSortKey(b?.date);
  if (Number.isFinite(ka.ts) && Number.isFinite(kb.ts) && ka.ts !== kb.ts) {
    return ka.ts - kb.ts;
  }
  return ka.str.localeCompare(kb.str);
}

function normalizeDisplayNodes(rawNodes) {
  const list = Array.isArray(rawNodes) ? rawNodes : [];
  const hasSnapshot = list.some((n) => n.type === 'Snapshot');
  if (hasSnapshot) return list;
  const origin = list.find((n) => n.type === 'Origin');
  const cur = list.find((n) => n.type === 'Current');
  if (origin && cur) {
    return list
      .filter((n) => n.id !== origin.id)
      .map((n) => (n.id === cur.id ? { ...n, date: origin.date || n.date, parentId: null } : n));
  }
  return list;
}

function collectDescendantSnapshots(treeNodes, rootId) {
  const byParent = new Map();
  for (const n of treeNodes) {
    if (!n?.parentId) continue;
    if (!byParent.has(n.parentId)) byParent.set(n.parentId, []);
    byParent.get(n.parentId).push(n);
  }
  byParent.forEach((kids) => kids.sort(compareNodesByDate));
  const visited = new Set([rootId]);
  const queue = [rootId];
  const result = [];
  while (queue.length > 0) {
    const parentId = queue.shift();
    for (const child of byParent.get(parentId) || []) {
      if (visited.has(child.id)) continue;
      visited.add(child.id);
      queue.push(child.id);
      if (child.type === 'Snapshot') {
        result.push(child);
      }
    }
  }
  return result;
}

function sameIdSet(idsA, idsB) {
  if (idsA.length !== idsB.length) return false;
  const setA = new Set(idsA);
  if (setA.size !== idsB.length) return false;
  return idsB.every((id) => setA.has(id));
}

function renderNodeThumbContent(homeMode) {
  const mode = normalizeCheckpointArtMode(homeMode);
  const dataUrl = getCheckpointArtDataUrl(mode);
  const showBrand = checkpointArtUsesBrandIcon(mode);
  return `
    <div class="cp-art-thumb is-${mode}" aria-hidden="true" style="width:100%;height:100%;position:relative;transform:none;">
      ${dataUrl ? `<img class="cp-art-img" src="${dataUrl}" alt="" draggable="false" style="width:100%;height:100%;object-fit:cover;display:block;" />` : ''}
      ${
        showBrand
          ? '<img class="cp-art-brand-icon" src="/ui-design/app-icon.webp" alt="" draggable="false" style="width:32px;height:32px;left:50%;top:50%;transform:translate(-50%,-50%);opacity:1;" />'
          : ''
      }
    </div>
  `;
}

export function renderCheckpointWorkbench(host, opts) {
  const {
    state,
    isLive = false,
    onCheckpointAction = null,
    onCheckpointError = null,
    onCheckpointReload = null
  } = opts || {};

  const homeMode = state.checkpointCandidate || DEFAULT_CHECKPOINT_ART_MODE;
  const rawNodes = Array.isArray(state.checkpointNodes) ? state.checkpointNodes : [];
  const vmKey = getPendingVmKey(state, opts);
  const pendingWrite = readPendingWrite(state, opts, vmKey);
  const blockedByPending = Boolean(pendingWrite);
  const isFullscreen = Boolean(state.checkpointFullscreen);
  const isCheckpointsEnabled = state.checkpointEnabled !== false;
  const loadErrorText = typeof state.checkpointLoadError === 'string' ? state.checkpointLoadError.trim() : '';
  const stateAvailable =
    state.checkpointStateAvailable !== false &&
    !loadErrorText &&
    (rawNodes.length > 0 || typeof state.checkpointEnabled === 'boolean' || !isLive);

  const nodes = normalizeDisplayNodes(rawNodes);
  const byId = new Map(nodes.map((n) => [n.id, n]));
  const childrenMap = new Map();
  nodes.forEach((n) => childrenMap.set(n.id, []));
  nodes.forEach((n) => {
    if (n.parentId && childrenMap.has(n.parentId)) {
      childrenMap.get(n.parentId).push(n);
    }
  });
  // [M4-08] Sort sibling children by CreatedDate ascending
  childrenMap.forEach((kids) => kids.sort(compareNodesByDate));

  const hasMountedHistoricalDisk = nodes.some((n) => Boolean(n.historicalDisk));
  const mountedHistoricalNode = nodes.find((n) => Boolean(n.historicalDisk)) || null;
  const currentNode = nodes.find((n) => n.type === 'Current') || nodes[nodes.length - 1] || null;
  const sel = (state.checkpointSelectedId && byId.get(state.checkpointSelectedId)) || currentNode || null;
  if (sel) {
    state.checkpointSelectedId = sel.id;
  }

  const renameNode =
    state.checkpointRenaming && !blockedByPending && isCheckpointsEnabled
      ? byId.get(state.checkpointRenameNodeId || state.checkpointMenuOpenId || state.checkpointSelectedId) || null
      : null;
  if (state.checkpointRenaming && !renameNode) {
    state.checkpointRenaming = false;
    state.checkpointRenameNodeId = null;
  }
  const openNode =
    !state.checkpointRenaming && state.checkpointMenuOpenId ? byId.get(state.checkpointMenuOpenId) || null : null;

  const activeChainIds = new Set();
  let cursor = currentNode;
  let guard = 0;
  while (cursor && guard < 256) {
    if (activeChainIds.has(cursor.id)) break;
    activeChainIds.add(cursor.id);
    cursor = cursor.parentId ? byId.get(cursor.parentId) : null;
    guard++;
  }

  const shortTime = (d) => (d ? String(d).slice(5, 16) : '');
  const pendingReasonTip = t('快照写入已暂停，请先核实原 Hyper-V 作业和剩余挂接状态');
  const mountedDiskReasonTip = t('存在已挂载的历史磁盘，请先卸载后再创建、删除或合并快照');

  const reloadLiveCheckpoints = async () => {
    if (typeof onCheckpointReload === 'function') {
      await onCheckpointReload();
      return true;
    }
    if (isLive && typeof onCheckpointAction === 'function') {
      await onCheckpointAction('reload', {});
      return true;
    }
    return false;
  };

  const runLiveOp = async (act, payload, { allowWhilePending = false, mountForPending = null } = {}) => {
    if (!isLive || typeof onCheckpointAction !== 'function') return { handled: false, ok: false };
    if (state.checkpointBusy) return { handled: true, ok: false };
    if (blockedByPending && !allowWhilePending) return { handled: true, ok: false };
    state.checkpointBusy = true;
    renderCheckpointWorkbench(host, opts);
    try {
      const res = await onCheckpointAction(act, payload);
      const pendingInfo = extractPendingWriteInfo(res, mountForPending || payload?.node || mountedHistoricalNode);
      if (pendingInfo) {
        setPendingWrite(state, vmKey, pendingInfo);
        onCheckpointError?.(res?.error || res?.Error || pendingInfo.detail);
        return { handled: true, ok: false, result: res, pendingInfo };
      }
      if (res && typeof res === 'object' && (res.success === false || res.Success === false)) {
        onCheckpointError?.(res.error || res.Error || t('快照操作失败'));
        return { handled: true, ok: false, result: res };
      }
      return { handled: true, ok: true, result: res };
    } catch (err) {
      const pendingInfo = extractPendingWriteInfo(err, mountForPending || payload?.node || mountedHistoricalNode);
      if (pendingInfo) {
        setPendingWrite(state, vmKey, pendingInfo);
      }
      onCheckpointError?.(err?.message || t('快照操作失败'));
      return { handled: true, ok: false, error: err, pendingInfo };
    } finally {
      state.checkpointBusy = false;
      renderCheckpointWorkbench(host, opts);
    }
  };

  const canCreateSnapshot = !blockedByPending && isCheckpointsEnabled && !hasMountedHistoricalDisk;

  const canMutateNode = (node) =>
    !blockedByPending && Boolean(node) && node.type === 'Snapshot' && !hasMountedHistoricalDisk;

  const canMergeNode = (node, treeList = nodes, treeById = byId, treeChildren = childrenMap) => {
    const anyMounted = treeList.some((n) => Boolean(n.historicalDisk));
    if (blockedByPending || anyMounted || !node || node.type !== 'Snapshot' || !node.parentId) return false;
    const parent = treeById.get(node.parentId);
    if (!parent || parent.type !== 'Snapshot') return false;
    const parentKids = treeChildren.get(parent.id) || [];
    return parentKids.length === 1 && parentKids[0]?.id === node.id;
  };

  const createCheckpoint = async () => {
    if (!canCreateSnapshot) return;
    const customName = (state.checkpointNewName || '').trim();
    if (isLive && typeof onCheckpointAction === 'function') {
      state.checkpointNewName = '';
      state.checkpointMenuOpenId = null;
      await runLiveOp('create', { name: customName });
      return;
    }
    if (!currentNode) return;
    const newId = `node-${Date.now()}`;
    const newName = customName || tf('快照 ({0})', nodes.length);
    const newSnap = {
      id: newId,
      parentId: currentNode.parentId,
      name: newName,
      date: '2026-11-22 15:20:00',
      type: 'Snapshot'
    };
    const nextNodes = nodes.map((n) => (n === currentNode ? { ...n, parentId: newId } : n));
    const curIdx = nextNodes.findIndex((n) => n.id === currentNode.id);
    nextNodes.splice(curIdx >= 0 ? curIdx : nextNodes.length, 0, newSnap);
    state.checkpointNodes = nextNodes;
    state.checkpointNewName = '';
    state.checkpointMenuOpenId = null;
    state.checkpointSelectedId = newId;
    renderCheckpointWorkbench(host, opts);
  };

  const performAction = async (act, targetId) => {
    if (blockedByPending) return;
    const target = byId.get(targetId);
    if (!target) return;
    if (act === 'delete' && !canMutateNode(target)) return;
    if (act === 'merge' && !canMergeNode(target)) return;
    if (act === 'mountDisk' || act === 'dismountDisk') return;

    if (isLive && typeof onCheckpointAction === 'function') {
      const expectedDescIds =
        (act === 'delete' && Array.isArray(state.checkpointConfirmDeleteDescIds))
          ? state.checkpointConfirmDeleteDescIds
          : (act === 'merge' && Array.isArray(state.checkpointConfirmMergeDescIds))
            ? state.checkpointConfirmMergeDescIds
            : collectDescendantSnapshots(nodes, target.id).map((n) => n.id);
      state.checkpointMenuOpenId = null;
      state.checkpointConfirmDeleteId = null;
      state.checkpointConfirmDeleteDescIds = null;
      state.checkpointConfirmMergeId = null;
      state.checkpointConfirmMergeDescIds = null;

      // [M4-13] When an explicit reload callback is provided, re-verify subtree scope before delete/merge
      if ((act === 'delete' || act === 'merge') && typeof onCheckpointReload === 'function') {
        state.checkpointBusy = true;
        renderCheckpointWorkbench(host, opts);
        let latestTarget = null;
        let scopeValid = false;
        try {
          await onCheckpointReload();
          const latestNodes = normalizeDisplayNodes(state.checkpointNodes);
          const latestById = new Map(latestNodes.map((n) => [n.id, n]));
          const latestChildren = new Map();
          latestNodes.forEach((n) => latestChildren.set(n.id, []));
          latestNodes.forEach((n) => {
            if (n.parentId && latestChildren.has(n.parentId)) latestChildren.get(n.parentId).push(n);
          });
          latestTarget = latestById.get(target.id) || null;
          const latestDescIds = latestTarget
            ? collectDescendantSnapshots(latestNodes, latestTarget.id).map((n) => n.id)
            : [];
          const anyMountedNow = latestNodes.some((n) => Boolean(n.historicalDisk));
          scopeValid =
            Boolean(latestTarget) &&
            !anyMountedNow &&
            sameIdSet(expectedDescIds, latestDescIds) &&
            (act !== 'merge' || canMergeNode(latestTarget, latestNodes, latestById, latestChildren));
        } catch (err) {
          state.checkpointBusy = false;
          onCheckpointError?.(err?.message || t('快照操作失败'));
          renderCheckpointWorkbench(host, opts);
          return;
        }
        state.checkpointBusy = false;
        if (!scopeValid) {
          onCheckpointError?.(t('快照范围已变化，请核对最新范围后再次确认'));
          renderCheckpointWorkbench(host, opts);
          return;
        }
        await runLiveOp(act, { node: latestTarget });
        return;
      }

      await runLiveOp(act, { node: target });
      return;
    }

    if (act === 'restore') {
      if (!currentNode) return;
      currentNode.parentId = target.id;
      state.checkpointSelectedId = currentNode.id;
      state.checkpointMenuOpenId = null;
    } else if (act === 'delete') {
      const removeIds = new Set();
      const collect = (id) => {
        if ((currentNode && id === currentNode.id) || removeIds.has(id)) return;
        removeIds.add(id);
        (childrenMap.get(id) || []).forEach((k) => collect(k.id));
      };
      collect(target.id);
      if (currentNode && removeIds.has(currentNode.parentId) && target.parentId) {
        currentNode.parentId = target.parentId;
      }
      state.checkpointNodes = nodes.filter((n) => !removeIds.has(n.id));
      state.checkpointSelectedId = currentNode ? currentNode.id : null;
      state.checkpointMenuOpenId = null;
      state.checkpointConfirmDeleteId = null;
      state.checkpointConfirmDeleteDescIds = null;
    } else if (act === 'merge') {
      const parent = byId.get(target.parentId);
      if (!parent) return;
      nodes.forEach((n) => {
        if (n.parentId === target.id) {
          n.parentId = parent.id;
        }
      });
      parent.date = target.date;
      state.checkpointNodes = nodes.filter((n) => n.id !== target.id);
      state.checkpointSelectedId = parent.id;
      state.checkpointMenuOpenId = null;
      state.checkpointConfirmMergeId = null;
      state.checkpointConfirmMergeDescIds = null;
    }
    renderCheckpointWorkbench(host, opts);
  };

  // [M4-08] Leaf-count proportional sector DAG layout with cycle detection
  const layoutTopo = () => {
    const pos = new Map();
    if (nodes.length === 0) {
      return { pos, width: 800, height: 380, cyclic: false };
    }
    const roots = nodes.filter((n) => !n.parentId || !byId.has(n.parentId));
    if (roots.length === 0) {
      return { pos, width: 800, height: 380, cyclic: true };
    }
    roots.sort(compareNodesByDate);

    const leaves = new Map();
    const visiting = new Set();
    const countLeaves = (node) => {
      if (visiting.has(node.id)) return -1;
      if (leaves.has(node.id)) return leaves.get(node.id);
      visiting.add(node.id);
      const kids = childrenMap.get(node.id) || [];
      let sum = 0;
      if (kids.length === 0) {
        sum = 1;
      } else {
        for (const kid of kids) {
          const c = countLeaves(kid);
          if (c < 0) return -1;
          sum += c;
        }
      }
      visiting.delete(node.id);
      leaves.set(node.id, sum);
      return sum;
    };

    let totalLeaves = 0;
    for (const r of roots) {
      const c = countLeaves(r);
      if (c < 0) return { pos: new Map(), width: 800, height: 380, cyclic: true };
      totalLeaves += c;
    }
    if (leaves.size < nodes.length) {
      // Check unreached nodes for isolated cycles
      for (const n of nodes) {
        if (!leaves.has(n.id)) {
          const c = countLeaves(n);
          if (c < 0) return { pos: new Map(), width: 800, height: 380, cyclic: true };
          roots.push(n);
          totalLeaves += c;
        }
      }
    }

    const depthOf = (node) => {
      const kids = childrenMap.get(node.id) || [];
      if (kids.length === 0) return 0;
      let maxD = 0;
      for (const k of kids) maxD = Math.max(maxD, 1 + depthOf(k));
      return maxD;
    };
    const maxDepth = roots.reduce((acc, r) => Math.max(acc, depthOf(r)), 0);

    const spanY = Math.max(1, totalLeaves) * ROW_STEP;
    const width = Math.max(800, maxDepth * COL_STEP + CARD_W + 180);
    const height = Math.max(380, spanY + 120);
    const startCenterX = 52 + CARD_W / 2;
    const topY = (height - spanY) / 2;

    const place = (node, centerX, start, end) => {
      const centerY = (start + end) / 2;
      pos.set(node.id, { x: centerX - CARD_W / 2, y: centerY - CARD_H / 2 });
      const kids = childrenMap.get(node.id) || [];
      if (kids.length === 0) return;
      const nodeLeaves = Math.max(1, leaves.get(node.id) || 1);
      let offset = start;
      for (const child of kids) {
        const sector = ((leaves.get(child.id) || 1) * (end - start)) / nodeLeaves;
        place(child, centerX + COL_STEP, offset, offset + sector);
        offset += sector;
      }
    };

    let rootOffset = topY;
    for (const r of roots) {
      const sector = ((leaves.get(r.id) || 1) * spanY) / Math.max(1, totalLeaves);
      place(r, startCenterX, rootOffset, rootOffset + sector);
      rootOffset += sector;
    }
    return { pos, width, height, cyclic: false };
  };

  // [M4-01] [M4-02] [M4-10] Context menu aligned 1:1 with WinUI 3 VmCheckpointSettingsView.cs:751-820
  const renderContextMenu = (node) => {
    const safeNodeId = escapeCpHtml(node.id);
    if (node.type === 'Current') {
      const createDisabledTip = blockedByPending
        ? pendingReasonTip
        : hasMountedHistoricalDisk
          ? mountedDiskReasonTip
          : '';
      return `
        <button type="button" class="cp-ctx-item" id="cp2CreateBtn" ${canCreateSnapshot ? '' : 'disabled'}${
          createDisabledTip ? ` title="${escapeCpHtml(createDisabledTip)}"` : ''
        }>
          <span class="fi">&#xE710;</span><span>${escapeCpHtml(t('新建快照'))}</span>
        </button>
      `;
    }

    const canMutate = canMutateNode(node);
    const mergeAllowed = canMergeNode(node);
    const pendingTitleAttr = blockedByPending ? ` title="${escapeCpHtml(pendingReasonTip)}"` : '';
    const mergeTip = blockedByPending
      ? pendingReasonTip
      : hasMountedHistoricalDisk
        ? mountedDiskReasonTip
        : mergeAllowed
          ? ''
          : t('父节点为初始起点或存在其他分支，不可向父节点合并');
    const deleteTip = blockedByPending
      ? pendingReasonTip
      : hasMountedHistoricalDisk
        ? mountedDiskReasonTip
        : '';

    return `
      <button type="button" class="cp-ctx-item" data-cp2-act="restore" data-cp2-id="${safeNodeId}" ${blockedByPending ? 'disabled' : ''}${pendingTitleAttr}>
        <span class="fi">&#xE81C;</span><span>${escapeCpHtml(t('应用'))}</span>
      </button>
      <button type="button" class="cp-ctx-item" data-cp2-rename="${safeNodeId}" ${blockedByPending ? 'disabled' : ''}${pendingTitleAttr}>
        <span class="fi">&#xE70F;</span><span>${escapeCpHtml(t('重命名'))}</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item" data-cp2-merge-prompt="${safeNodeId}" ${mergeAllowed ? '' : 'disabled'}${
        mergeTip ? ` title="${escapeCpHtml(mergeTip)}"` : ''
      }>
        <span class="fi"><svg class="fi-svg" viewBox="0 0 16 16" aria-hidden="true" focusable="false"><path d="${MERGE_LEFT_PATH}"/></svg></span><span>${escapeCpHtml(t('合并'))}</span>
      </button>
      <button type="button" class="cp-ctx-item is-danger" data-cp2-delete-prompt="${safeNodeId}" style="color:#E05349;" ${canMutate ? '' : 'disabled'}${
        deleteTip ? ` title="${escapeCpHtml(deleteTip)}"` : ''
      }>
        <span class="fi" style="color:#E05349;">&#xE74D;</span><span>${escapeCpHtml(t('删除'))}</span>
      </button>
    `;
  };

  const { pos, width, height, cyclic } = layoutTopo();

  // [M4-10] Inactive edges use TextFillColorTertiaryBrush + opacity 0.7
  const baseEdgesSvg = cyclic
    ? ''
    : nodes
        .filter((n) => n.parentId && pos.has(n.parentId) && pos.has(n.id))
        .map((n) => {
          const pPos = pos.get(n.parentId);
          const nPos = pos.get(n.id);
          const x1 = pPos.x + CARD_W;
          const y1 = pPos.y + CARD_H / 2;
          const x2 = nPos.x;
          const y2 = nPos.y + CARD_H / 2;
          const dx = Math.max(40, Math.abs(x2 - x1));
          const d = `M ${x1} ${y1} C ${x1 + dx * 0.5} ${y1}, ${x2 - dx * 0.5} ${y2}, ${x2} ${y2}`;
          const onChain = activeChainIds.has(n.id) && activeChainIds.has(n.parentId);
          if (onChain) {
            return `<path d="${d}" fill="none" stroke="var(--VmAccentBrush)" stroke-width="2.4" />`;
          }
          return `<path d="${d}" fill="none" stroke="var(--TextFillColorTertiaryBrush)" stroke-width="1.6" stroke-dasharray="5,4" opacity="0.7" />`;
        })
        .join('');

  const mountedDiskEdgesSvg = cyclic
    ? ''
    : nodes
        .filter((n) => n.historicalDisk && currentNode && n.id !== currentNode.id && pos.has(n.id) && pos.has(currentNode.id))
        .map((n) => {
          const fromPos = pos.get(n.id);
          const toPos = pos.get(currentNode.id);
          const x1 = fromPos.x + CARD_W / 2;
          const y1 = fromPos.y + CARD_H / 2;
          const x2 = toPos.x + CARD_W / 2;
          const y2 = toPos.y + CARD_H / 2;
          const dx = Math.max(40, Math.abs(x2 - x1));
          return `<path d="M ${x1} ${y1} C ${x1 + dx * 0.5} ${y1}, ${x2 - dx * 0.5} ${y2}, ${x2} ${y2}" fill="none" stroke="#FFD700" stroke-width="3" stroke-dasharray="5,4" opacity="0.95" />`;
        })
        .join('');

  const pathsSvg = baseEdgesSvg + mountedDiskEdgesSvg;

  // [M4-05] [M4-06] [M4-07] 4-level border priority, z-index, 64px thumb, #169C54 badge, no hover lift/glow
  const nodesHtml = cyclic
    ? ''
    : nodes
        .map((n) => {
          const p = pos.get(n.id);
          if (!p) return '';
          const isCur = n.type === 'Current';
          const isSel = Boolean(sel && n.id === sel.id);
          const isHistDisk = Boolean(n.historicalDisk);
          const borderStyle = isHistDisk
            ? '2px solid #FFD700'
            : isCur
              ? '2px solid var(--VmAccentBrush)'
              : isSel
                ? '1.5px solid var(--TextFillColorSecondaryBrush)'
                : '1px solid var(--CardStrokeColorDefaultBrush)';
          const zIdx = isSel ? 100 : isCur ? 80 : 50;
          const badge = isCur
            ? `<span class="cp-badge is-live" style="background:#169C54;font-size:10.5px;line-height:1.2;padding:2px 6px;border-radius:4px;font-weight:600;color:#ffffff;backdrop-filter:none;">${escapeCpHtml(t('当前'))}</span>`
            : '';

          const safeId = escapeCpHtml(n.id);
          const rawName = t(String(n.name ?? ''));
          const safeName = escapeCpHtml(rawName);
          const titleAttr = rawName.length > 18 ? ` title="${safeName}"` : '';
          const nodeClasses = [
            'cp-topo-node',
            isCur ? 'is-current-node' : '',
            isSel ? 'is-selected' : '',
            isHistDisk ? 'is-historical-disk' : ''
          ]
            .filter(Boolean)
            .join(' ');
          return `
            <div class="${nodeClasses}" data-st-node="${safeId}" aria-label="${safeName}"${titleAttr} style="left:${p.x}px;top:${p.y}px;width:${CARD_W}px;height:${CARD_H}px;padding:0;display:block;border:${borderStyle};border-radius:8px;box-shadow:none;transform:none;z-index:${zIdx};transition:border-color 0.12s ease;box-sizing:border-box;">
              <div class="cp-node-thumb" style="height:64px;border-bottom:none;background:#11141a;border-radius:7px 7px 0 0;overflow:hidden;position:relative;">
                ${renderNodeThumbContent(homeMode)}
                ${badge ? `<div class="cp-node-badges" style="top:6px;left:8px;right:8px;">${badge}</div>` : ''}
              </div>
              <div class="cp-node-body" style="height:calc(100% - 64px);padding:4px 9px;gap:2px;justify-content:center;box-sizing:border-box;background:var(--CardBackgroundFillColorDefaultBrush);">
                <div class="cp-node-title"${titleAttr}>${safeName}</div>
                <div class="cp-node-meta"><span>${escapeCpHtml(shortTime(n.date))}</span></div>
              </div>
            </div>
          `;
        })
        .join('');

  // [M4-11] Inline rename bar positioned directly beneath the target card (168px wide input)
  let renameBarHtml = '';
  if (renameNode && !cyclic && pos.has(renameNode.id)) {
    const pRename = pos.get(renameNode.id);
    renameBarHtml = `
      <div class="cp-rename-bar" id="cpRenameBar" data-cp-keep-open="1" style="position:absolute;left:${pRename.x}px;top:${pRename.y + CARD_H + 4}px;z-index:200;padding:6px;border-radius:6px;background:var(--LayerFillColorDefaultBrush, var(--SolidBackgroundFillColorTertiaryBrush, #282828));border:1px solid var(--CardStrokeColorDefaultBrush);box-shadow:0 4px 14px rgba(0,0,0,0.28);display:inline-flex;align-items:center;gap:6px;box-sizing:border-box;">
        <input class="cp-input winui-textbox" id="cp2RenameInput" type="text" value="${escapeCpHtml(renameNode.name)}" aria-label="${escapeCpHtml(t('名称'))}" style="width:168px;height:32px;min-height:32px;box-sizing:border-box;" />
        <button class="winui-btn accent" type="button" id="cp2RenameSave" style="height:32px;white-space:nowrap;">${escapeCpHtml(t('保存'))}</button>
        <button class="winui-btn" type="button" id="cp3CancelRename" style="height:32px;white-space:nowrap;">${escapeCpHtml(t('取消'))}</button>
      </div>
    `;
  }

  // [M4-09] Initial auto-center: focus selected node horizontally when tree exceeds viewport width
  if (!state.checkpointUserTransformed && pos.size > 0 && host.clientWidth > 60 && host.clientHeight > 60) {
    let minX = Infinity;
    let maxX = -Infinity;
    let minY = Infinity;
    let maxY = -Infinity;
    pos.forEach((p) => {
      minX = Math.min(minX, p.x);
      maxX = Math.max(maxX, p.x + CARD_W);
      minY = Math.min(minY, p.y);
      maxY = Math.max(maxY, p.y + CARD_H);
    });
    const bw = Math.max(1, maxX - minX);
    const bh = Math.max(1, maxY - minY);
    const vw = host.clientWidth;
    const vh = host.clientHeight;
    const fitZoom = Math.min((vw - 48) / bw, (vh - 48) / bh);
    const targetZoom =
      bw <= vw - 48 && bh <= vh - 48 ? 1.0 : Number(Math.max(0.72, Math.min(1.0, fitZoom)).toFixed(2));
    const centerX = (minX + maxX) / 2;
    const centerY = (minY + maxY) / 2;
    const selPos = sel && pos.has(sel.id) ? pos.get(sel.id) : null;
    const focusX = bw * targetZoom <= vw - 32 || !selPos ? centerX : selPos.x + CARD_W / 2;
    state.checkpointZoom = targetZoom;
    state.checkpointPanX = vw / 2 - focusX * targetZoom;
    state.checkpointPanY = vh / 2 - centerY * targetZoom;
  }
  const panX = Number(state.checkpointPanX) || 0;
  const panY = Number(state.checkpointPanY) || 0;
  const zoom = Number(state.checkpointZoom) || 1;

  // [M4-12] Context menu rendered outside #cpPanLayer scale(zoom) layer in #cpCanvasBg coordinates
  let flyoutHtml = '';
  if (isCheckpointsEnabled && !cyclic && openNode && openNode.type !== 'Origin' && pos.has(openNode.id)) {
    const pOpen = pos.get(openNode.id);
    const stageW = host.clientWidth > 0 ? host.clientWidth : width;
    const stageH = host.clientHeight > 0 ? host.clientHeight : height;
    const rawMenuX = Number.isFinite(state.checkpointCtxStageX)
      ? state.checkpointCtxStageX
      : panX + (pOpen.x + CARD_W - 18) * zoom;
    const rawMenuY = Number.isFinite(state.checkpointCtxStageY)
      ? state.checkpointCtxStageY
      : panY + (pOpen.y + 42) * zoom;
    const menuX = Math.max(8, Math.min(rawMenuX, Math.max(8, stageW - 168)));
    const menuY = Math.max(8, Math.min(rawMenuY, Math.max(8, stageH - 160)));
    flyoutHtml = `<div class="cp-ctx-menu" id="cpCtxMenu" data-cp-keep-open="1" style="position:absolute;left:${Math.round(menuX)}px;top:${Math.round(menuY)}px;z-index:42;">${renderContextMenu(openNode)}</div>`;
  }

  // [M4-03] PendingWrites top-centered banner
  const pendingMount =
    pendingWrite?.mount && pendingWrite.mount.id && byId.has(pendingWrite.mount.id)
      ? byId.get(pendingWrite.mount.id)
      : pendingWrite?.mount || mountedHistoricalNode;
  const showPendingCleanup =
    Boolean(pendingWrite) &&
    pendingWrite.kind === 'CleanupRequired' &&
    Boolean(pendingMount?.historicalDisk);
  const pendingBannerHtml = pendingWrite
    ? `
      <div class="cp-pending-banner" id="cpPendingBanner" role="alert" data-cp-keep-open="1" style="position:absolute;top:16px;left:50%;transform:translateX(-50%);z-index:25;max-width:min(560px, calc(100% - 32px));border-radius:8px;padding:12px 16px;background:var(--CardBackgroundFillColorDefaultBrush);border:1px solid var(--CardStrokeColorDefaultBrush);display:flex;flex-direction:column;gap:8px;box-sizing:border-box;">
        <div class="cp-pending-detail" style="font-size:12.5px;line-height:1.5;color:var(--TextFillColorPrimaryBrush);white-space:pre-wrap;word-break:break-word;user-select:text;">${escapeCpHtml(pendingWrite.detail)}</div>
        <div class="cp-pending-actions" style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          ${
            showPendingCleanup
              ? `<button type="button" class="winui-btn" id="cpPendingCleanupBtn" ${state.checkpointBusy ? 'disabled' : ''}>${escapeCpHtml(t('重试清理原挂接'))}</button>`
              : ''
          }
          <button type="button" class="winui-btn" id="cpPendingRecheckBtn" ${state.checkpointBusy ? 'disabled' : ''}>${escapeCpHtml(t('重新读取快照状态'))}</button>
        </div>
      </div>
    `
    : '';

  // [M4-13] Delete / Merge confirm dialogs: first 4 child snapshots + ellipsis, no <strong>, equal-width buttons
  const confirmDeleteNode =
    !blockedByPending && state.checkpointConfirmDeleteId ? byId.get(state.checkpointConfirmDeleteId) : null;
  const confirmMergeNode =
    !blockedByPending && !confirmDeleteNode && state.checkpointConfirmMergeId ? byId.get(state.checkpointConfirmMergeId) : null;
  const confirmMergeParent = confirmMergeNode ? byId.get(confirmMergeNode.parentId) : null;
  const deleteDescendants = confirmDeleteNode ? collectDescendantSnapshots(nodes, confirmDeleteNode.id) : [];
  const mergeDescendants = confirmMergeNode ? collectDescendantSnapshots(nodes, confirmMergeNode.id) : [];
  const deletePreviewNames =
    deleteDescendants.length > 0
      ? deleteDescendants
          .slice(0, 4)
          .map((d) => tf('“{0}”', String(d.name ?? '')))
          .join(t('、')) + (deleteDescendants.length > 4 ? '…' : '')
      : '';
  const confirmDialogHtml = confirmDeleteNode
    ? `
      <div class="cp-confirm-backdrop" id="cpConfirmBackdrop" data-cp-keep-open="1">
        <div class="cp-confirm-dialog" role="dialog" aria-modal="true" aria-labelledby="cpConfirmTitle">
          <div class="cp-confirm-title" id="cpConfirmTitle">${escapeCpHtml(t('删除快照'))}</div>
          <div class="cp-confirm-body" style="max-height:320px;overflow-y:auto;">
            ${
              deleteDescendants.length > 0
                ? `<p>${tf('将永久删除“{0}”及其后 {1} 个子快照：{2}。删除后无法恢复。', escapeCpHtml(confirmDeleteNode.name), deleteDescendants.length, escapeCpHtml(deletePreviewNames))}</p>`
                : `<p>${tf('确定永久删除“{0}”吗？删除后无法恢复。', escapeCpHtml(confirmDeleteNode.name))}</p>`
            }
          </div>
          <div class="cp-confirm-actions" style="display:flex;gap:8px;margin-top:4px;">
            <button type="button" class="cp-confirm-btn is-danger" id="cpConfirmDeleteOk" style="flex:1;">${escapeCpHtml(t('删除'))}</button>
            <button type="button" class="cp-confirm-btn" id="cpConfirmDeleteCancel" style="flex:1;">${escapeCpHtml(t('取消'))}</button>
          </div>
        </div>
      </div>
    `
    : confirmMergeNode && confirmMergeParent
      ? `
      <div class="cp-confirm-backdrop" id="cpConfirmMergeBackdrop" data-cp-keep-open="1">
        <div class="cp-confirm-dialog" role="dialog" aria-modal="true" aria-labelledby="cpConfirmMergeTitle">
          <div class="cp-confirm-title" id="cpConfirmMergeTitle">${escapeCpHtml(t('合并快照'))}</div>
          <div class="cp-confirm-body" style="max-height:320px;overflow-y:auto;">
            ${
              mergeDescendants.length > 0
                ? `<p>${tf('将把“{0}”合并进“{1}”，覆盖“{1}”原有的状态，无法恢复。后续快照将直接连接到“{1}”。', escapeCpHtml(confirmMergeNode.name), escapeCpHtml(confirmMergeParent.name))}</p>`
                : `<p>${tf('将把“{0}”合并进“{1}”，覆盖“{1}”原有的状态，无法恢复。', escapeCpHtml(confirmMergeNode.name), escapeCpHtml(confirmMergeParent.name))}</p>`
            }
          </div>
          <div class="cp-confirm-actions" style="display:flex;gap:8px;margin-top:4px;">
            <button type="button" class="cp-confirm-btn is-danger" id="cpConfirmMergeOk" style="flex:1;">${escapeCpHtml(t('合并'))}</button>
            <button type="button" class="cp-confirm-btn" id="cpConfirmMergeCancel" style="flex:1;">${escapeCpHtml(t('取消'))}</button>
          </div>
        </div>
      </div>
    `
      : '';

  // [M4-03] Recheck confirmation modal (danger primary button, equal-width buttons, no backdrop close)
  const recheckDialogHtml =
    pendingWrite && state.checkpointConfirmRecheck
      ? `
      <div class="cp-confirm-backdrop" id="cpRecheckBackdrop" data-cp-keep-open="1">
        <div class="cp-confirm-dialog" role="dialog" aria-modal="true" aria-labelledby="cpRecheckTitle">
          <div class="cp-confirm-title" id="cpRecheckTitle">${escapeCpHtml(t('重新读取快照状态'))}</div>
          <div class="cp-confirm-body" style="max-height:320px;overflow-y:auto;">
            <p style="white-space:pre-wrap;word-break:break-word;">${escapeCpHtml(pendingWrite.detail)}</p>
          </div>
          <div class="cp-confirm-actions" style="display:flex;gap:8px;margin-top:4px;">
            <button type="button" class="cp-confirm-btn is-danger" id="cpConfirmRecheckOk" style="flex:1;">${escapeCpHtml(t('我已核实原作业及剩余资源'))}</button>
            <button type="button" class="cp-confirm-btn" id="cpConfirmRecheckCancel" style="flex:1;">${escapeCpHtml(t('取消'))}</button>
          </div>
        </div>
      </div>
    `
      : '';

  // [M4-14] Keep stage and bottom-right controls even when node list is empty / failed / cyclic
  let emptyStateHtml = '';
  if (cyclic) {
    emptyStateHtml = `<div class="cp-empty-state" style="position:absolute;inset:0;display:flex;align-items:center;justify-content:center;pointer-events:none;padding:24px;"><span style="opacity:0.75;font-size:13px;color:var(--TextFillColorSecondaryBrush);">${escapeCpHtml(t('快照关系存在循环，无法绘制'))}</span></div>`;
  } else if (rawNodes.length === 0) {
    const canRetry = Boolean(loadErrorText && (typeof onCheckpointReload === 'function' || (isLive && typeof onCheckpointAction === 'function')));
    emptyStateHtml = `
      <div class="cp-empty-state" style="position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:10px;padding:24px;pointer-events:${canRetry ? 'auto' : 'none'};">
        <span style="opacity:0.7;font-size:13px;color:var(--TextFillColorSecondaryBrush);">${escapeCpHtml(loadErrorText || t('暂无快照节点'))}</span>
        ${canRetry ? `<button type="button" class="winui-btn" id="cpRetryLoadBtn" data-cp-keep-open="1" ${state.checkpointBusy ? 'disabled' : ''}>${escapeCpHtml(t('重新读取'))}</button>` : ''}
      </div>
    `;
  }

  const winEl = document.getElementById('winuiWindow');
  if (winEl && typeof winEl.classList?.toggle === 'function') {
    winEl.classList.toggle('is-cp-fullscreen', isFullscreen);
  }

  // [M4-04] Dim disabled canvas with opacity 0.42 only (inline filter:none removes grayscale(0.85))
  const isCanvasDimmed = !blockedByPending && stateAvailable && !isCheckpointsEnabled;
  const canInteractCanvas = rawNodes.length > 0 && !cyclic && isCheckpointsEnabled && stateAvailable;
  const showEnabledToggle = !blockedByPending && stateAvailable;

  host.innerHTML = `
    <div class="cp2-root${state.checkpointBusy ? ' is-busy' : ''}"${state.checkpointBusy ? ' data-cp-busy="1"' : ''}>
      <div class="cp6-stage" id="cpCanvasBg">
        <div class="cp6-pan-layer${isCanvasDimmed ? ' is-cp-disabled' : ''}" id="cpPanLayer" style="width:${width}px;height:${height}px;transform:translate3d(${panX}px, ${panY}px, 0) scale(${zoom});filter:none;${isCanvasDimmed ? 'opacity:0.42;pointer-events:none;' : 'opacity:1;'}">
          ${rawNodes.length > 0 && !cyclic ? `<svg class="cp-topo-svg" width="${width}" height="${height}">${pathsSvg}</svg>` : ''}
          ${nodesHtml}
          ${renameBarHtml}
        </div>
        ${emptyStateHtml}
        ${flyoutHtml}
        ${pendingBannerHtml}
        ${confirmDialogHtml}
        ${recheckDialogHtml}
        <div class="cp6-bottom-controls" data-cp-keep-open="1">
          ${
            showEnabledToggle
              ? `<button type="button" role="switch" aria-checked="${isCheckpointsEnabled ? 'true' : 'false'}" class="winui-switch${isCheckpointsEnabled ? ' on' : ''}" id="cpEnabledToggleBtn" data-custom-switch="true" data-cp-keep-open="1" title="${escapeCpHtml(t('快照'))}" aria-label="${escapeCpHtml(t('快照'))}" ${state.checkpointBusy ? 'disabled' : ''}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></button>`
              : ''
          }
          <button type="button" class="cp6-reset-pill cp6-icon-btn" id="cpFullscreenBtn" data-cp-keep-open="1" title="${escapeCpHtml(isFullscreen ? t('退出全屏') : t('全屏显示'))}" aria-label="${escapeCpHtml(isFullscreen ? t('退出全屏') : t('全屏显示'))}"><span class="fi">${isFullscreen ? '&#xE73F;' : '&#xE740;'}</span></button>
        </div>
      </div>
    </div>
  `;

  // [M4-12] Clamp mounted context menu cleanly against actual #cpCanvasBg viewport dimensions
  const bg = document.getElementById('cpCanvasBg');
  const panLayer = document.getElementById('cpPanLayer');
  const ctxMenuEl = document.getElementById('cpCtxMenu');
  if (bg && ctxMenuEl && bg.clientWidth > 0 && bg.clientHeight > 0 && ctxMenuEl.offsetWidth > 0 && ctxMenuEl.offsetHeight > 0) {
    const curLeft = parseFloat(ctxMenuEl.style.left) || 8;
    const curTop = parseFloat(ctxMenuEl.style.top) || 8;
    const maxLeft = Math.max(8, bg.clientWidth - ctxMenuEl.offsetWidth - 8);
    const maxTop = Math.max(8, bg.clientHeight - ctxMenuEl.offsetHeight - 8);
    ctxMenuEl.style.left = `${Math.round(Math.max(8, Math.min(curLeft, maxLeft)))}px`;
    ctxMenuEl.style.top = `${Math.round(Math.max(8, Math.min(curTop, maxTop)))}px`;
  }

  const dismissContextMenuInPlace = () => {
    if (!state.checkpointMenuOpenId) return;
    state.checkpointMenuOpenId = null;
    const menu = document.getElementById('cpCtxMenu');
    menu?.remove?.();
  };

  // Pan & Zoom (Mouse, Touchpad & 2-finger Touch Pinch)
  let justDragged = false;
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
      if (!canInteractCanvas) return;
      if ((/** @type {Element} */ (e.target)).closest('input') || (/** @type {Element} */ (e.target)).closest('[data-cp-keep-open]')) return;

      if (e.pointerType === 'touch') {
        activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
        if (activeTouchPointers.size >= 2) {
          dragging = false;
          dragPointerId = null;
          pinching = true;
          justDragged = true;
          dismissContextMenuInPlace();
          const rect = bg.getBoundingClientRect();
          const metrics = getPinchMetrics(rect);
          lastPinchDistance = metrics.dist;
          lastPinchCenter = metrics.center;
          try { bg.setPointerCapture(e.pointerId); } catch {}
          return;
        }
        if ((/** @type {Element} */ (e.target)).closest('button')) return;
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
      if ((/** @type {Element} */ (e.target)).closest('button')) return;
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
        dismissContextMenuInPlace();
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
        if (!canInteractCanvas) return;
        if ((/** @type {Element} */ (e.target)).closest('[data-cp-keep-open]')) return;
        e.preventDefault();
        dismissContextMenuInPlace();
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
      if ((/** @type {Element} */ (e.target)).closest('[data-cp-keep-open]')) return;
      if (state.checkpointMenuOpenId || state.checkpointRenaming) {
        state.checkpointMenuOpenId = null;
        state.checkpointRenaming = false;
        state.checkpointRenameNodeId = null;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  const enabledToggleBtn = document.getElementById('cpEnabledToggleBtn');
  if (enabledToggleBtn) {
    enabledToggleBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (state.checkpointBusy || blockedByPending || !stateAvailable) return;
      const nextEnabled = state.checkpointEnabled === false;
      if (isLive && typeof onCheckpointAction === 'function') {
        void runLiveOp('setEnabled', { enabled: nextEnabled });
        return;
      }
      state.checkpointEnabled = nextEnabled;
      if (state.selectedVmId && state.checkpointEnabledByVm) {
        state.checkpointEnabledByVm[state.selectedVmId] = state.checkpointEnabled;
      }
      state.checkpointMenuOpenId = null;
      state.checkpointRenaming = false;
      state.checkpointRenameNodeId = null;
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

  const retryLoadBtn = document.getElementById('cpRetryLoadBtn');
  if (retryLoadBtn) {
    retryLoadBtn.addEventListener('click', async (e) => {
      e.stopPropagation();
      if (state.checkpointBusy) return;
      state.checkpointBusy = true;
      renderCheckpointWorkbench(host, opts);
      try {
        await reloadLiveCheckpoints();
        state.checkpointLoadError = '';
      } catch (err) {
        onCheckpointError?.(err?.message || t('无法读取或修改快照'));
      } finally {
        state.checkpointBusy = false;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  // [M4-03] PendingWrites banner actions
  const pendingCleanupBtn = document.getElementById('cpPendingCleanupBtn');
  if (pendingCleanupBtn && pendingWrite && pendingMount) {
    pendingCleanupBtn.addEventListener('click', async (e) => {
      e.stopPropagation();
      if (state.checkpointBusy) return;
      const expectedPending = pendingWrite;
      if (isLive && typeof onCheckpointAction === 'function') {
        state.checkpointBusy = true;
        renderCheckpointWorkbench(host, opts);
        try {
          const res = await onCheckpointAction('dismountDisk', { node: pendingMount });
          const failed = res && typeof res === 'object' && (res.success === false || res.Success === false);
          if (failed) {
            const nextKind =
              normalizePendingKind(res.errorKind ?? res.ErrorKind) || expectedPending.kind || 'CleanupRequired';
            const errMsg = String(res.error ?? res.Error ?? t('无法读取或修改快照')).trim();
            setPendingWrite(state, vmKey, {
              ...expectedPending,
              kind: nextKind,
              detail: `${t('快照写入已暂停，请先核实原 Hyper-V 作业和剩余挂接状态')}\n${errMsg}`
            });
          } else {
            setPendingWrite(state, vmKey, null);
            state.checkpointSelectedId = pendingMount.id;
          }
        } catch (err) {
          const nextKind =
            normalizePendingKind(err?.errorKind ?? err?.payload?.errorKind ?? err?.payload?.ErrorKind) ||
            expectedPending.kind ||
            'CleanupRequired';
          const errMsg = String(err?.message || t('无法读取或修改快照')).trim();
          setPendingWrite(state, vmKey, {
            ...expectedPending,
            kind: nextKind,
            detail: `${t('快照写入已暂停，请先核实原 Hyper-V 作业和剩余挂接状态')}\n${errMsg}`
          });
        } finally {
          state.checkpointBusy = false;
          renderCheckpointWorkbench(host, opts);
        }
        return;
      }
      pendingMount.historicalDisk = false;
      setPendingWrite(state, vmKey, null);
      renderCheckpointWorkbench(host, opts);
    });
  }

  const pendingRecheckBtn = document.getElementById('cpPendingRecheckBtn');
  if (pendingRecheckBtn && pendingWrite) {
    pendingRecheckBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (state.checkpointBusy) return;
      state.checkpointConfirmRecheck = true;
      renderCheckpointWorkbench(host, opts);
    });
  }

  const confirmRecheckOk = document.getElementById('cpConfirmRecheckOk');
  if (confirmRecheckOk && pendingWrite) {
    confirmRecheckOk.addEventListener('click', async (e) => {
      e.stopPropagation();
      if (state.checkpointBusy) return;
      const expectedPending = pendingWrite;
      state.checkpointConfirmRecheck = false;
      state.checkpointBusy = true;
      renderCheckpointWorkbench(host, opts);
      try {
        await reloadLiveCheckpoints();
        const latest = readPendingWrite(state, opts, vmKey);
        if (!latest || (latest.detail === expectedPending.detail && latest.kind === expectedPending.kind)) {
          setPendingWrite(state, vmKey, null);
        }
      } catch (err) {
        onCheckpointError?.(err?.message || t('无法读取或修改快照'));
      } finally {
        state.checkpointBusy = false;
        renderCheckpointWorkbench(host, opts);
      }
    });
  }

  const confirmRecheckCancel = document.getElementById('cpConfirmRecheckCancel');
  if (confirmRecheckCancel) {
    confirmRecheckCancel.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointConfirmRecheck = false;
      renderCheckpointWorkbench(host, opts);
    });
  }

  host.querySelectorAll('[data-st-node]').forEach((el) => {
    el.addEventListener('click', (e) => {
      if (!canInteractCanvas) return;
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
      state.checkpointRenameNodeId = null;
      renderCheckpointWorkbench(host, opts);
    });

    el.addEventListener('contextmenu', (e) => {
      if (!canInteractCanvas || state.checkpointBusy) return;
      const clickedId = el.getAttribute('data-st-node');
      const clickedNode = byId.get(clickedId);
      if (!clickedNode || clickedNode.type === 'Origin') return;
      e.preventDefault();
      e.stopPropagation();
      // [M4-12] Store stage-relative (unscaled) pointer coordinates
      if (bg && typeof bg.getBoundingClientRect === 'function') {
        const rect = bg.getBoundingClientRect();
        state.checkpointCtxStageX = Math.round(e.clientX - rect.left);
        state.checkpointCtxStageY = Math.round(e.clientY - rect.top);
      } else {
        state.checkpointCtxStageX = undefined;
        state.checkpointCtxStageY = undefined;
      }
      state.checkpointSelectedId = clickedId;
      state.checkpointMenuOpenId = clickedId;
      state.checkpointRenaming = false;
      state.checkpointRenameNodeId = null;
      renderCheckpointWorkbench(host, opts);
    });
  });

  const nameInput = document.getElementById('cp2NewNameInput');
  if (nameInput) {
    nameInput.addEventListener('input', (e) => {
      state.checkpointNewName = (/** @type {HTMLInputElement} */ (e.target)).value;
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
      if (!canCreateSnapshot) return;
      void createCheckpoint();
    });
  }

  host.querySelectorAll('[data-cp2-act]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (btn.disabled) return;
      void performAction(btn.getAttribute('data-cp2-act'), btn.getAttribute('data-cp2-id'));
    });
  });

  host.querySelectorAll('[data-cp2-merge-prompt]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (btn.disabled || blockedByPending || hasMountedHistoricalDisk) return;
      const targetId = btn.getAttribute('data-cp2-merge-prompt');
      const target = byId.get(targetId);
      if (!canMergeNode(target)) return;
      state.checkpointConfirmMergeId = targetId;
      state.checkpointConfirmMergeDescIds = collectDescendantSnapshots(nodes, targetId).map((n) => n.id);
      state.checkpointConfirmDeleteId = null;
      state.checkpointConfirmDeleteDescIds = null;
      state.checkpointMenuOpenId = null;
      renderCheckpointWorkbench(host, opts);
    });
  });

  const confirmMergeOk = document.getElementById('cpConfirmMergeOk');
  if (confirmMergeOk) {
    confirmMergeOk.addEventListener('click', (e) => {
      e.stopPropagation();
      if (state.checkpointConfirmMergeId) {
        void performAction('merge', state.checkpointConfirmMergeId);
      }
    });
  }

  const confirmMergeCancel = document.getElementById('cpConfirmMergeCancel');
  if (confirmMergeCancel) {
    confirmMergeCancel.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointConfirmMergeId = null;
      state.checkpointConfirmMergeDescIds = null;
      renderCheckpointWorkbench(host, opts);
    });
  }

  host.querySelectorAll('[data-cp2-delete-prompt]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (btn.disabled || blockedByPending || hasMountedHistoricalDisk) return;
      const targetId = btn.getAttribute('data-cp2-delete-prompt');
      const target = byId.get(targetId);
      if (!canMutateNode(target)) return;
      state.checkpointConfirmDeleteId = targetId;
      state.checkpointConfirmDeleteDescIds = collectDescendantSnapshots(nodes, targetId).map((n) => n.id);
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

  // [M4-13] DefaultButton = None: do not pre-focus Cancel, and do not dismiss on backdrop click
  const confirmDeleteCancel = document.getElementById('cpConfirmDeleteCancel');
  if (confirmDeleteCancel) {
    confirmDeleteCancel.addEventListener('click', (e) => {
      e.stopPropagation();
      state.checkpointConfirmDeleteId = null;
      state.checkpointConfirmDeleteDescIds = null;
      renderCheckpointWorkbench(host, opts);
    });
  }

  host.querySelectorAll('[data-cp2-rename]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (btn.disabled || blockedByPending) return;
      const targetId = btn.getAttribute('data-cp2-rename');
      state.checkpointSelectedId = targetId;
      state.checkpointRenameNodeId = targetId;
      state.checkpointMenuOpenId = null;
      state.checkpointRenaming = true;
      renderCheckpointWorkbench(host, opts);
    });
  });

  // [M4-16] Short-circuit rename when trimmed value equals current node name
  const commitRename = async () => {
    const target = renameNode || openNode || sel;
    const val = ((/** @type {HTMLInputElement} */ (document.getElementById('cp2RenameInput')))?.value || '').trim();
    state.checkpointRenaming = false;
    state.checkpointRenameNodeId = null;
    state.checkpointMenuOpenId = null;
    if (!val || !target || val === String(target.name ?? '')) {
      renderCheckpointWorkbench(host, opts);
      return;
    }
    if (blockedByPending) {
      renderCheckpointWorkbench(host, opts);
      return;
    }
    if (isLive && typeof onCheckpointAction === 'function') {
      await runLiveOp('rename', { node: target, newName: val });
      return;
    }
    target.name = val;
    renderCheckpointWorkbench(host, opts);
  };

  const renameInput = /** @type {HTMLInputElement | null} */ (document.getElementById('cp2RenameInput'));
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
        state.checkpointRenameNodeId = null;
        state.checkpointMenuOpenId = null;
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
      state.checkpointRenameNodeId = null;
      state.checkpointMenuOpenId = null;
      renderCheckpointWorkbench(host, opts);
    });
  }

  host.__cpOpts = opts;
  if (typeof document !== 'undefined' && !host.__cpKeyBound) {
    host.__cpKeyBound = true;
    document.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape') return;
      const latestOpts = host.__cpOpts || opts;
      const latestState = latestOpts?.state;
      if (!latestState || latestState.activeTabKey !== 'checkpoints' || latestState.navTarget !== 'vm') return;
      if (latestState.checkpointConfirmRecheck) {
        latestState.checkpointConfirmRecheck = false;
        renderCheckpointWorkbench(host, latestOpts);
      } else if (latestState.checkpointConfirmDeleteId || latestState.checkpointConfirmMergeId) {
        latestState.checkpointConfirmDeleteId = null;
        latestState.checkpointConfirmDeleteDescIds = null;
        latestState.checkpointConfirmMergeId = null;
        latestState.checkpointConfirmMergeDescIds = null;
        renderCheckpointWorkbench(host, latestOpts);
      } else if (latestState.checkpointRenaming || latestState.checkpointMenuOpenId) {
        latestState.checkpointRenaming = false;
        latestState.checkpointRenameNodeId = null;
        latestState.checkpointMenuOpenId = null;
        renderCheckpointWorkbench(host, latestOpts);
      } else if (latestState.checkpointFullscreen) {
        latestState.checkpointFullscreen = false;
        renderCheckpointWorkbench(host, latestOpts);
      }
    });
  }
}
