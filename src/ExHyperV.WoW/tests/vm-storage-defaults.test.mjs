import assert from 'node:assert/strict';
import { test } from 'node:test';
import { resolveVmRoot } from '../scripts/vm-storage-defaults.js';

test('use the ExHyperV root for Windows defaults without changing the host snapshot', () => {
  const paths = Object.freeze({
    defaultVmPath: 'C:\\ProgramData\\Microsoft\\Windows\\Hyper-V',
    defaultVhdPath: 'C:\\ProgramData\\Microsoft\\Windows\\Virtual Hard Disks'
  });
  assert.equal(resolveVmRoot(paths), 'C:\\Hyper-V');
  assert.equal(resolveVmRoot({ defaultVmPath: 'c:/ProgramData/Microsoft/Windows/HYPER-V/' }), 'C:\\Hyper-V');
  assert.equal(resolveVmRoot({}), 'C:\\Hyper-V');
});

test('keep a unified selection or the custom configuration root when the paths differ', () => {
  for (const path of ['D:\\Hyper-V', 'C:\\ProgramData\\Microsoft\\Windows\\Hyper-V', '\\\\server\\share\\VMs']) {
    assert.equal(resolveVmRoot({ defaultVmPath: path, defaultVhdPath: path.toLowerCase() + '\\' }), path);
  }
  assert.equal(resolveVmRoot({ defaultVmPath: 'D:\\VMs', defaultVhdPath: 'E:\\Disks' }), 'D:\\VMs');
});
