import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { resolveOsDisplay } from '../scripts/adapter/vm-mappers.js';
import { OS_TYPES } from '../scripts/ui-design-data.js';

test('Evernight Vista keeps its full name and the same icon on desktop and web', () => {
  assert.ok(OS_TYPES.includes('Evernight Vista'));
  const display = resolveOsDisplay('evernight vista');
  assert.deepEqual(display, {
    osText: 'Evernight Vista',
    osIcon: 'Evernight Vista.svg',
    osImage: '/ui-design/os/Evernight Vista.svg'
  });
  const web = new URL('../public' + display.osImage, import.meta.url);
  const desktop = new URL('../../ExHyperV.App/Assets/OperatingSystems/' + display.osIcon, import.meta.url);
  assert.deepEqual(readFileSync(web), readFileSync(desktop));
});
