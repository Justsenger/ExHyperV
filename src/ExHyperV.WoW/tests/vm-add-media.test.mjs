import assert from 'node:assert/strict';
import { test } from 'node:test';
import { selectVmAddMedia } from '../scripts/app/vm-add-media.js';

test('first skip defaults to a new disk, repeated skip preserves no disk and other settings', () => {
  const d = { sourceKind: '', sourceFile: '', diskMode: 'iso', cpuCount: 3, diskSizeGb: 60, secureBoot: false };
  selectVmAddMedia(d, 'empty', '');
  assert.equal(d.diskMode, 'new');
  d.diskMode = 'empty';
  const before = { ...d };
  selectVmAddMedia(d, 'empty', '');
  assert.deepEqual(d, before);
});

test('only the same parent disk retains differencing', () => {
  const d = {};
  selectVmAddMedia(d, 'disk', 'D:\\Parent.vhdx');
  d.createDiffDisk = true;
  selectVmAddMedia(d, 'disk', 'd:/parent.VHDX');
  assert.equal(d.createDiffDisk, true);
  assert.equal(d.diskMode, 'existing');
  selectVmAddMedia(d, 'disk', 'D:\\Other.vhdx');
  assert.equal(d.createDiffDisk, false);
  assert.equal(d.existingDiskPath, 'D:\\Other.vhdx');
  d.createDiffDisk = true;
  selectVmAddMedia(d, 'iso', 'D:\\install.iso');
  assert.equal(d.diskMode, 'iso');
  assert.equal(d.existingDiskPath, '');
  assert.equal(d.createDiffDisk, false);
  selectVmAddMedia(d, 'empty', '');
  assert.equal(d.isoPath, '');
  assert.equal(d.diskMode, 'new');
});
