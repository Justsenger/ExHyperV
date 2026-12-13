import { test } from 'node:test';
import assert from 'node:assert/strict';
import { parseSliderInteger } from '../scripts/app/slider-integer.js';

test('memory editor accepts only complete numbers in range', () => {
  for (const input of ['7000','7,000','7，000']) assert.equal(parseSliderInteger(input,10000),7000);
  for (const input of ['', '7,', '7,00','7,0000','7x','-10','10,001','7000.5']) assert.equal(parseSliderInteger(input,10000),null);
  assert.equal(parseSliderInteger('0',10000),0);
  assert.equal(parseSliderInteger('2147483648'),null);
});
