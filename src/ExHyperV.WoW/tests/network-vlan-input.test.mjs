import test from 'node:test';
import assert from 'node:assert/strict';
import { editVlanId, invalidVlanText, hasInvalidVlanId } from '../scripts/devices/network-vlan-input.js';
import { secondaryListError, buildNicVlanContextInfobarHtml } from '../scripts/devices/network-policy-view.js';

test('promiscuous VLAN validates both the edited primary and the secondary ranges', () => {
  const nic = { isConnected: false, vlanMode: 'Private', pvlanMode: 'Promiscuous', pvlanPrimaryId: 100, pvlanSecondaryVlans: '' };
  for (const list of ['', '100', '99-101', '0', '4095', '103-102', '101,,102']) {
    nic.pvlanSecondaryVlans = list;
    assert.ok(secondaryListError(nic));
  }
  nic.pvlanSecondaryVlans = '101, 103 - 105';
  assert.equal(secondaryListError(nic), null);
  const normal = buildNicVlanContextInfobarHtml(nic);
  nic.pvlanPrimaryId = 104;
  assert.ok(secondaryListError(nic));
  assert.ok(buildNicVlanContextInfobarHtml(nic).startsWith(normal));
  nic.pvlanMode = 'Community';
  assert.equal(secondaryListError(nic), null);
});

test('invalid single VLAN IDs never replace the last valid value', () => {
  for (const [vlanMode, field] of [['Access','accessVlanId'], ['Trunk','nativeVlanId'], ['Private','pvlanPrimaryId'], ['Private','pvlanSecondaryId']]) {
    const draft = { vlanMode, [field]: 1000, trunkAllowedVlans: '1,2,20-30' };
    for (const raw of ['1,000', '', '0', '4095', '2.1', '1e2', '10-20']) {
      assert.equal(editVlanId(draft, field, raw), false);
      assert.equal(hasInvalidVlanId(draft), true);
      assert.equal(invalidVlanText(draft, field), raw);
      assert.equal(draft[field], 1000);
    }
    for (const id of [1000, 1, 4094]) {
      assert.equal(editVlanId(draft, field, String(id)), true);
      assert.equal(hasInvalidVlanId(draft), false);
      assert.equal(draft[field], id);
    }
    assert.equal(draft.trunkAllowedVlans, '1,2,20-30');
  }
});

test('inactive IDs do not block other modes or leak into the adapter', () => {
  const draft = { vlanMode: 'Private', pvlanSecondaryId: 101 };
  editVlanId(draft, 'pvlanSecondaryId', '1,000');
  assert.equal(hasInvalidVlanId(structuredClone(draft)), false);
  draft.pvlanMode = 'Promiscuous';
  assert.equal(hasInvalidVlanId(draft), false);
  draft.pvlanMode = 'Community';
  assert.equal(hasInvalidVlanId(draft), true);
  draft.vlanMode = 'Off';
  assert.equal(hasInvalidVlanId(draft), false);
});
