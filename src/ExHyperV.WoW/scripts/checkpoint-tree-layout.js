export const CP_CARD_W = 176;
export const CP_CARD_H = 118;
export const CP_COL_STEP = 212;
export const CP_ROW_STEP = 136;

function parseDateSortKey(raw) {
  const str = String(raw ?? '').trim();
  if (!str) return { ts: NaN, str: '' };
  const normalized = str.includes('T') ? str : str.replace(' ', 'T');
  const ts = Date.parse(normalized);
  return { ts, str };
}

export function compareNodesByDate(a, b) {
  const ka = parseDateSortKey(a?.date);
  const kb = parseDateSortKey(b?.date);
  if (Number.isFinite(ka.ts) && Number.isFinite(kb.ts) && ka.ts !== kb.ts) {
    return ka.ts - kb.ts;
  }
  return ka.str.localeCompare(kb.str);
}

export function normalizeDisplayNodes(rawNodes) {
  const list = Array.isArray(rawNodes) ? rawNodes : [];
  const origin = list.find((n) => n?.type === 'Origin');
  if (!origin) return list;
  const originId = String(origin.id || '').toLowerCase();
  const hasSnapshot = list.some((n) => n?.type === 'Snapshot');
  return list.filter((n) => n !== origin).map((n) => {
    const reparent = Boolean(n?.parentId) && String(n.parentId).toLowerCase() === originId;
    const inheritDate = !hasSnapshot && n?.type === 'Current' && Boolean(origin.date);
    if (!reparent && !inheritDate) return n;
    return { ...n, ...(reparent ? { parentId: null } : {}), ...(inheritDate ? { date: origin.date } : {}) };
  });
}

export function layoutCheckpointTree(nodes, byId, childrenMap) {
  const pos = new Map();
  if (nodes.length === 0) {
    return { pos, roots: [], width: 800, height: 380, cyclic: false };
  }
  const roots = nodes.filter((n) => !n.parentId || !byId.has(n.parentId));
  if (roots.length === 0) {
    return { pos, roots: [], width: 800, height: 380, cyclic: true };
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
    if (c < 0) return { pos: new Map(), roots: [], width: 800, height: 380, cyclic: true };
    totalLeaves += c;
  }
  if (leaves.size < nodes.length) {
    for (const n of nodes) {
      if (!leaves.has(n.id)) {
        const c = countLeaves(n);
        if (c < 0) return { pos: new Map(), roots: [], width: 800, height: 380, cyclic: true };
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

  const spanY = Math.max(1, totalLeaves) * CP_ROW_STEP;
  const width = Math.max(800, maxDepth * CP_COL_STEP + CP_CARD_W + 180);
  const height = Math.max(380, spanY + 120);
  const startCenterX = 52 + CP_CARD_W / 2;
  const topY = (height - spanY) / 2;

  const place = (node, centerX, start, end) => {
    const centerY = (start + end) / 2;
    pos.set(node.id, { x: centerX - CP_CARD_W / 2, y: centerY - CP_CARD_H / 2 });
    const kids = childrenMap.get(node.id) || [];
    if (kids.length === 0) return;
    const nodeLeaves = Math.max(1, leaves.get(node.id) || 1);
    let offset = start;
    for (const child of kids) {
      const sector = ((leaves.get(child.id) || 1) * (end - start)) / nodeLeaves;
      place(child, centerX + CP_COL_STEP, offset, offset + sector);
      offset += sector;
    }
  };

  let rootOffset = topY;
  for (const r of roots) {
    const sector = ((leaves.get(r.id) || 1) * spanY) / Math.max(1, totalLeaves);
    place(r, startCenterX, rootOffset, rootOffset + sector);
    rootOffset += sector;
  }

  return { pos, roots, width, height, cyclic: false };
}
