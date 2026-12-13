import test from 'node:test';
import assert from 'node:assert/strict';
import { demoGpuEngines, resolveEngineSlots } from '../scripts/host/gpu-engine-picker.js';

const channels = [18, 32, 9, 23].map(total => ({ total, slices: [{ key: 'vm', val: total }] }));
const demo = vendor => demoGpuEngines({ vendor, id: vendor }, channels);

test('WoW GPU engine presets are per vendor and never invent live readings', () => {
  assert.equal(demo('Unknown'), null);
  assert.deepEqual(demo('AMD').engines.map(e => e.raw), ['3D', 'Copy', 'Compute 0, Compute 1', 'Video Codec 0']);
  assert.equal(demo('Intel').engines[3].raw, 'VideoProcessing');
  assert.equal(demo('Qualcomm').engines[2].raw, 'Video Encode/Decode');
  const gpu = demo('NVIDIA');
  assert.equal(gpu.engines[2].raw, 'VideoEncode');
  const copy = gpu.engines[1];
  assert.equal(copy.nodes.length, 7);
  assert.equal(copy.total, Math.max(...copy.nodes.map(n => n.total)));
  assert.equal(gpu.peak, 32);
  for (const node of copy.nodes) assert.equal(node.total, node.slices[0].val);
});

test('duplicate groups and nodes never displace a different valid engine', () => {
  const { groups, slots } = demo('NVIDIA').menu;
  const duplicate = [slots[0], slots[1], slots[0], slots[3]];
  const view = demoGpuEngines({ vendor: 'NVIDIA' }, channels, duplicate);
  assert.deepEqual(view.engines.map(e => e.id), slots);
  assert.ok(view.engines.every(e => !('meta' in e)));
  const security = groups.find(g => g.id === 'Security');
  const [a, b] = security.nodes.map(n => n.id);
  assert.deepEqual(resolveEngineSlots(groups, [a, a, b, slots[1]]), [a, slots[0], b, slots[1]]);
  const current = [a, b, security.id, slots[3]];
  assert.deepEqual(resolveEngineSlots(groups, current), current);
  assert.deepEqual(resolveEngineSlots(groups.map(g => ({ ...g, nodes: [] })), current),
    [slots[0], slots[1], security.id, slots[3]]);
  assert.deepEqual(demo('NVIDIA').menu.slots, slots);
});
