import test from 'node:test';
import assert from 'node:assert/strict';
import { availableProducts, loadCatalog, parseCatalog, productPage } from '../scripts/app/extension-catalog.js';

const offer = { slotId: 'console', name: 'Console', version: '1.0', description: 'Display', pageUrl: 'https://exhyperv.com/display' };

test('only official HTTPS product pages are accepted', () => {
  assert.equal(productPage(offer.pageUrl), offer.pageUrl);
  for (const bad of ['javascript:void(0)', 'file:///bad', 'https://exhyperv.com.invalid/app', 'http://exhyperv.com/app',
    'https://exhyperv.com:9443/', 'https://other@exhyperv.com/app', '//exhyperv.com/app']) {
    assert.equal(productPage(bad), null);
  }
  assert.throws(() => parseCatalog({ modules: [{ ...offer, pageUrl: 'file:///bad' }] }));
  assert.throws(() => parseCatalog({ modules: Array(129).fill(offer) }));
  assert.deepEqual(parseCatalog({ modules: [] }), []);
});

test('an installed module wins regardless of its state and cannot be acquired twice', () => {
  const rows = parseCatalog({ modules: [offer, { ...offer, slotId: 'CONSOLE' }, { ...offer, slotId: 'network', pageUrl: 'https://exhyperv.com/network' }] });
  assert.equal(rows.length, 2);
  assert.deepEqual(availableProducts(rows, null), []);
  assert.equal(availableProducts(rows, []).length, 2);
  for (const service of ['ready', 'offline', 'denied', 'conflict']) {
    const available = availableProducts(rows, [{ slotId: 'Console', service }]);
    assert.deepEqual(available.map(item => item.pageUrl), ['https://exhyperv.com/network']);
  }
});

test('the blank production endpoint stays offline and a configured source is anonymous', async t => {
  const signal = new AbortController().signal;
  const fetch = t.mock.method(globalThis, 'fetch', async () => Response.json({ modules: [offer] }));
  assert.equal((await loadCatalog(signal, '')).status, 'disabled');
  assert.equal((await loadCatalog(signal, 'http://exhyperv.com/catalog')).status, 'failed');
  assert.equal(fetch.mock.callCount(), 0);
  const result = await loadCatalog(signal, 'https://exhyperv.com/catalog');
  assert.equal(result.status, 'ready');
  assert.equal(result.modules[0].pageUrl, offer.pageUrl);
  const options = fetch.mock.calls[0].arguments[1];
  assert.equal(options.cache, 'no-store');
  assert.equal(options.credentials, 'omit');
  assert.equal(options.redirect, 'error');
  assert.equal(options.referrerPolicy, 'no-referrer');
  fetch.mock.mockImplementation(async () => { throw new Error('offline'); });
  const offline = await loadCatalog(signal, 'https://exhyperv.com/catalog');
  assert.equal(fetch.mock.callCount(), 2);
  assert.deepEqual(offline.modules, []);
});
