import test from 'node:test';
import assert from 'node:assert/strict';
import { parseCpuPercent } from '../scripts/ui-design-compute.js';

test('CPU percentages reject partial numbers and unsupported precision', () => {
  for (const input of ['1,5', '0,5', '1.0001', '100.001', '-1', '1e1', '1%', '.', '']) {
    assert.ok(Number.isNaN(parseCpuPercent(input)), input);
  }
});

test('CPU percentages preserve thousandths through conversion', () => {
  for (const [input, raw] of [['0', 0], ['.5', 500], ['1.5', 1500], [' 3.021 ', 3021], ['100', 100000]]) {
    assert.equal(Math.round(parseCpuPercent(input) * 1000), raw);
  }
});
