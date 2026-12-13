import assert from 'node:assert/strict';
import { test } from 'node:test';
import { bindSliderKeys } from '../scripts/app/slider-keys.js';

test('slider arrows follow adjacent positions, including off-grid and end values', () => {
  function slider(min, max, value, step = 1) {
    let press;
    bindSliderKeys({
      classList: { contains: () => false },
      getAttribute: key => ({ 'aria-valuemin': min, 'aria-valuemax': max, 'aria-valuenow': value })[key],
      addEventListener: (_, handler) => { press = handler; }
    }, next => { value = next; }, step);
    return key => { press({ key, preventDefault() {} }); return value; };
  }
  const index = slider(0, 3, 0);
  assert.deepEqual(['ArrowLeft', 'ArrowUp', 'ArrowRight', 'ArrowUp', 'ArrowRight', 'ArrowDown'].map(index),
    [0, 1, 2, 3, 3, 2]);
  const memory = slider(32, 8100, 32, 128);
  assert.deepEqual(['ArrowRight', 'ArrowLeft', 'Tab'].map(memory), [128, 32, 32]);
  assert.equal(slider(32, 8100, 8050, 128)('ArrowUp'), 8064);
  assert.equal(slider(32, 8100, 8100, 128)('ArrowDown'), 8064);
});
