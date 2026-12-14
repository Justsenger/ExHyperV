import test from 'node:test';
import assert from 'node:assert/strict';
import { normalizeDisplayNodes } from '../scripts/ui-checkpoint-designs.js';
import { layoutCheckpointTree } from '../scripts/checkpoint-tree-layout.js';

function layoutFrom(rawNodes) {
  const nodes = normalizeDisplayNodes(rawNodes);
  const byId = new Map(nodes.map((n) => [n.id, n]));
  const childrenMap = new Map(nodes.map((n) => [n.id, []]));
  for (const n of nodes) {
    if (n.parentId && childrenMap.has(n.parentId)) childrenMap.get(n.parentId).push(n);
  }
  return layoutCheckpointTree(nodes, byId, childrenMap);
}

test('0 snapshots strips Origin and inherits base creation date on Current', () => {
  const input = [
    { id: 'ORIGIN', parentId: null, name: '初始状态', date: '2026-12-06 12:22:00', type: 'Origin' },
    { id: 'CURRENT', parentId: 'ORIGIN', name: '当前', date: '2026-12-14 11:34:00', type: 'Current' }
  ];
  const result = normalizeDisplayNodes(input);
  assert.equal(result.length, 1);
  assert.equal(result[0].id, 'CURRENT');
  assert.equal(result[0].parentId, null);
  assert.equal(result[0].date, '2026-12-06 12:22:00');
});

test('1 snapshot strips Origin and promotes the snapshot to root (2 cards total)', () => {
  const input = [
    { id: 'ORIGIN', parentId: null, name: '初始状态', date: '2026-12-06 12:22:00', type: 'Origin' },
    { id: 'snap-1', parentId: 'ORIGIN', name: '快照 1', date: '2026-12-14 11:34:00', type: 'Snapshot' },
    { id: 'CURRENT', parentId: 'snap-1', name: '当前', date: '2026-12-14 11:34:00', type: 'Current' }
  ];
  const result = normalizeDisplayNodes(input);
  assert.equal(result.length, 2);
  assert.deepEqual(result.map((n) => [n.id, n.parentId]), [
    ['snap-1', null],
    ['CURRENT', 'snap-1']
  ]);
});

test('multi-root forest strips Origin and keeps every parentless snapshot and detached Current as parallel roots', () => {
  const input = [
    { id: 'ORIGIN', parentId: null, name: '初始状态', date: '2026-12-06 12:22:00', type: 'Origin' },
    { id: 'snap-a', parentId: 'ORIGIN', name: '分支 A', date: '2026-12-10 09:00:00', type: 'Snapshot' },
    { id: 'snap-b', parentId: 'ORIGIN', name: '分支 B', date: '2026-12-11 09:00:00', type: 'Snapshot' },
    { id: 'CURRENT', parentId: 'ORIGIN', name: '当前', date: '2026-12-14 11:34:00', type: 'Current' }
  ];
  const result = normalizeDisplayNodes(input);
  assert.equal(result.length, 3);
  assert.deepEqual(result.map((n) => [n.id, n.parentId]), [
    ['snap-a', null],
    ['snap-b', null],
    ['CURRENT', null]
  ]);
  assert.equal(result.find((n) => n.id === 'CURRENT').date, '2026-12-14 11:34:00');
});

test('single-root and multi-root trees lay out cleanly without synthetic anchors', () => {
  const single = layoutFrom([
    { id: 'ORIGIN', parentId: null, name: '初始状态', date: '2026-12-06 12:22:00', type: 'Origin' },
    { id: 'snap-1', parentId: 'ORIGIN', name: '快照 1', date: '2026-12-14 11:34:00', type: 'Snapshot' },
    { id: 'CURRENT', parentId: 'snap-1', name: '当前', date: '2026-12-14 11:34:00', type: 'Current' }
  ]);
  assert.equal(single.roots.length, 1);

  const multi = layoutFrom([
    { id: 'ORIGIN', parentId: null, name: '初始状态', date: '2026-12-06 12:22:00', type: 'Origin' },
    { id: 'snap-a', parentId: 'ORIGIN', name: '分支 A', date: '2026-12-10 09:00:00', type: 'Snapshot' },
    { id: 'snap-b', parentId: 'ORIGIN', name: '分支 B', date: '2026-12-11 09:00:00', type: 'Snapshot' },
    { id: 'CURRENT', parentId: 'snap-a', name: '当前', date: '2026-12-14 11:34:00', type: 'Current' }
  ]);
  assert.equal(multi.roots.length, 2);
  assert.equal(multi.pos.get('snap-a').x, multi.pos.get('snap-b').x);
  assert.notEqual(multi.pos.get('snap-a').y, multi.pos.get('snap-b').y);
});
