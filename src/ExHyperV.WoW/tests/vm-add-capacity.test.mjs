import assert from 'node:assert/strict';
import { test } from 'node:test';
import { diskStops, diskRatio, diskAtRatio, diskAtKey, capacityAtKey } from '../scripts/app/vm-add-capacity.js';

test('CPU and memory arrow keys move one unit and stop at the host bounds', () => {
  for (const max of [4, 7]) {
    for (const key of ['ArrowRight', 'ArrowUp']) {
      assert.equal(capacityAtKey(2, key, 1, max, 1), 3);
      assert.equal(capacityAtKey(max, key, 1, max, 1), max);
    }
    for (const key of ['ArrowLeft', 'ArrowDown']) {
      assert.equal(capacityAtKey(3, key, 1, max, 1), 2);
      assert.equal(capacityAtKey(1, key, 1, max, 1), 1);
    }
    assert.equal(capacityAtKey(2, 'Tab', 1, max, 1), undefined);
  }
});

test('disk slider has 22 evenly spaced stops, including the default', () => {
  assert.equal(diskStops.length, 22);
  assert.equal(diskStops[11], 128);
  diskStops.forEach((value, index) => {
    assert.equal(diskAtRatio(index / 21), value);
    assert.equal(diskRatio(value), index / 21);
  });
  assert.equal(diskAtRatio(-1), 1);
  assert.equal(diskAtRatio(2), 4096);
});

test('manual capacities use interpolated positions and keyboard steps', () => {
  assert.equal(diskRatio(12), 3.5 / 21);
  assert.equal(diskRatio(5000), 1);
  assert.equal(diskAtKey(5000, 'ArrowLeft'), 4096);
  assert.equal(diskAtKey(13, 'ArrowRight'), 16);
  assert.equal(diskAtKey(128, 'ArrowLeft'), 100);
  assert.equal(diskAtKey(128, 'ArrowRight'), 160);
  assert.equal(diskAtKey(4096, 'ArrowRight'), 4096);
  assert.equal(diskAtKey(1, 'ArrowLeft'), 1);
});
