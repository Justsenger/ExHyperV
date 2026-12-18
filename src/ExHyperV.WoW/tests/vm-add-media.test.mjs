import assert from 'node:assert/strict';
import { test } from 'node:test';
import { isDemoWindowsIsoSupported, selectVmAddMedia } from '../scripts/app/vm-add-media.js';

test('demo media distinguishes Windows 11 build 22000 from Windows 2000', () => {
  for (const name of ['Win11_22000.iso', '22000.iso', 'zh-cn_22000_x64.iso', 'Win11_24H2_ARM64.iso', 'WS2022.iso']) {
    assert.equal(isDemoWindowsIsoSupported(name), true, name);
  }
  for (const name of ['Win2000.iso', 'Windows Server 2003.iso', 'Windows_XP_x86.iso', 'WinXP.iso', 'Win98.iso', 'WinPE_24H2.iso', 'Darwin.iso']) {
    assert.equal(isDemoWindowsIsoSupported(name), false, name);
  }
});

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
