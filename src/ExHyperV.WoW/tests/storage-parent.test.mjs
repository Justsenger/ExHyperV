import assert from 'node:assert/strict';
import { test } from 'node:test';
import { findAttachedParent, isAttachedAncestor } from '../scripts/devices/storage-model.js';

test('duplicate disk checks exclude only the drive being edited', async () => {
  const { inspectSettingsMediaPathState } = await import('../scripts/devices/storage-settings-inspection.js');
  const { inspectExistingPathState } = await import('../scripts/devices/storage-path-inspection.js');
  const disk = { id: 1, driveType: 'HardDisk', diskType: 'Virtual', path: 'C:/vm/a.vhdx' };
  const options = { items: [disk], isLive: true };
  const path = 'c:\\VM\\A.VHDX';
  const error = inspectExistingPathState({ existingFilePath: path }, 'HardDisk', [disk]);
  assert.equal(error.valid, false);
  assert.deepEqual(inspectSettingsMediaPathState({ ...disk, id: 2, path: 'C:/vm/b.vhdx' }, path, options), error);
  assert.equal(inspectSettingsMediaPathState(disk, path, options).valid, true);
});

test('only a directly attached parent conflicts with the new disk', () => {
  const parent = { driveType: 'HardDisk', diskType: 'Virtual', path: 'C:\\vm\\parent.vhd' };
  const f = { vhdType: 'Differencing', parentPath: ' c:/VM/Parent.VHD ' };
  assert.equal(findAttachedParent(f, [parent]), parent);
  assert.equal(findAttachedParent(f, [{ ...parent, path: 'C:\\vm\\other.vhd', parentPath: parent.path }]), null);
  assert.equal(findAttachedParent({ ...f, vhdType: 'Dynamic' }, [parent]), null);
});

test('path changes reject another disk’s parent but allow replacing the child itself', () => {
  const child = { id: 'child', driveType: 'HardDisk', diskType: 'Virtual', parentPath: 'C:\\vm\\parent.vhd' };
  assert.equal(isAttachedAncestor('c:/VM/PARENT.vhd', [child], { id: 'other' }), true);
  assert.equal(isAttachedAncestor(child.parentPath, [child], { ...child }), false);
  assert.equal(isAttachedAncestor('C:\\vm\\sibling.vhd', [child]), false);
});

test('add and edit report the same parent conflict before submission', async () => {
  const { inspectSettingsMediaPathState } = await import('../scripts/devices/storage-settings-inspection.js');
  const { inspectExistingPathState } = await import('../scripts/devices/storage-path-inspection.js');
  const child = { id: 1, driveType: 'HardDisk', diskType: 'Virtual', parentPath: 'C:/vm/p.vhd' };
  const options = { items: [child], isLive: true };
  const other = { id: 2, driveType: 'HardDisk', diskType: 'Virtual' };
  const error = inspectSettingsMediaPathState(other, child.parentPath, options);
  assert.equal(error.valid, false);
  assert.equal(error.severity, 'error');
  assert.deepEqual(inspectExistingPathState({ existingFilePath: child.parentPath }, 'HardDisk', [child]), error);
  assert.equal(inspectSettingsMediaPathState(other, 'C:/vm/free.vhd', options).valid, true);
  assert.equal(inspectSettingsMediaPathState(child, child.parentPath, options).valid, true);
});
