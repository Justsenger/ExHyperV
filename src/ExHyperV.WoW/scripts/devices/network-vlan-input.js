// Temporary edits must survive switching policy tabs but never enter the adapter payload.
const invalidIds = new WeakMap();

export function editVlanId(draft, field, text) {
  const raw = text.trim();
  const value = /^[0-9]+$/.test(raw) ? Number(raw) : NaN;
  if (value >= 1 && value <= 4094) {
    invalidIds.get(draft)?.delete(field);
    draft[field] = value;
    return true;
  }
  if (!invalidIds.has(draft)) invalidIds.set(draft, new Map());
  invalidIds.get(draft).set(field, text);
  return false;
}

export function invalidVlanText(draft, field) {
  return invalidIds.get(draft)?.get(field);
}

export function hasInvalidVlanId(draft) {
  const fields = invalidIds.get(draft);
  if (!fields) return false;
  switch (draft.vlanMode) {
    case 'Access': return fields.has('accessVlanId');
    case 'Trunk': return fields.has('nativeVlanId');
    case 'Private': return fields.has('pvlanPrimaryId') ||
      (draft.pvlanMode !== 'Promiscuous' && fields.has('pvlanSecondaryId'));
    default: return false;
  }
}
