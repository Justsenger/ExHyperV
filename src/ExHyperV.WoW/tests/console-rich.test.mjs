import test from 'node:test';
import assert from 'node:assert/strict';
import { encodeClipboardMessage, decodeClipboardMessage } from '../scripts/console-wire.js';
import { mapPointerButton, wheelSteps } from '../scripts/console/input-clipboard.js';

test('five pointer buttons map without reordering the browser side buttons', () => {
  assert.deepEqual([0, 1, 2, 3, 4, 5].map(mapPointerButton),
    ['Left', 'Middle', 'Right', 'XButton1', 'XButton2', 'None']);
});

test('clipboard preserves PNG bytes and counts UTF-8 bytes in CF_HTML', () => {
  const png = Uint8Array.from(Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64'));
  const html = '<p>你好 🐳</p>';
  const text = 'first\nsecond';
  const message = encodeClipboardMessage(text, html, png);
  assert.deepEqual(decodeClipboardMessage(message), { text, html, png });
  const body = Buffer.from(message.formats[1].data, 'base64');
  assert.equal(body.at(-1), 0);
  assert.equal(Number(/EndHTML:(\d+)/.exec(body.toString())[1]), body.length - 1);
  message.formats[1].data = '!';
  assert.deepEqual(decodeClipboardMessage(message), { text, html: '', png });
  assert.deepEqual(decodeClipboardMessage(encodeClipboardMessage('', '', png)), { text: null, html: '', png });
});

test('diagonal, high-resolution and line scrolling use distinct bounded events', () => {
  assert.deepEqual([...wheelSteps(245, 15, 0)], [
    { wheel: -15 }, { horizontalWheel: 120 }, { horizontalWheel: 120 }, { horizontalWheel: 5 }
  ]);
  assert.deepEqual([...wheelSteps(-1, -3, 1)], [{ wheel: 120 }, { horizontalWheel: -40 }]);
  assert.deepEqual([...wheelSteps(0.3, NaN, 0)], [{ horizontalWheel: 1 }]);
});
