import assert from 'node:assert/strict';
import { test } from 'node:test';
import { renderSectorOptions, renderBlockOptions } from '../scripts/devices/storage-attach-view.js';

test('VHD only shows default block size, VHDX keeps all block sizes', () => {
  for (const size of [1, 2, 4, 8, 16, 32, 64, 128, 256]) {
    const f = { newDiskPath: 'disk.VHD ', blockSize: String(size * 1048576) };
    const vhd = renderBlockOptions(f, title => title);
    assert.doesNotMatch(vhd, /stBlockSlider|MiB/);
    assert.match(vhd, /默认|Default/);
    f.newDiskPath = 'disk.vhdx';
    const html = renderBlockOptions(f, title => title);
    assert.match(html, /stBlockSlider/);
    assert.ok(html.includes('>' + size + ' MiB<'));
  }
});

test('VHD shows only the default sector format even with a previous VHDX selection', () => {
  for (const sectorFormat of ['Default', '512n', '512e', '4kn']) {
    const f = { newDiskPath: 'C:\\vm\\disk.VHD ', sectorFormat };
    const html = renderSectorOptions(f, title => title);
    assert.doesNotMatch(html, /stSectorSlider|512n|512e|4kn/i);
    assert.match(html, /默认|Default/);
    f.newDiskPath = 'C:\\vm\\disk.vhdx';
    const vhdx = renderSectorOptions(f, title => title);
    assert.match(vhdx, /stSectorSlider/);
    assert.match(vhdx, new RegExp(sectorFormat === 'Default' ? '默认|Default' : sectorFormat, 'i'));
  }
});
