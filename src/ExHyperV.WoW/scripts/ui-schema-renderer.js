/* Schema-driven toggle card renderer for ExHyperV.WoW.
 * Consumes the byte-for-byte synced copy of src/ExHyperV.Core/Contracts/UiSchema.json.
 * Pure, side-effect-free, and safe in both Node ESM tests and Vite/Astro browser bundles.
 */

import uiSchema from './ui-schema.json' with { type: 'json' };
import { getVmFieldCondition } from './vm-conditions.js';

const ALLOWED_TOGGLE_DATA_ATTRS = Object.freeze(new Set([
  'data-setting-key',
  'data-compat-key',
  'data-vtpm-policy-key'
]));

function deepFreeze(value) {
  if (!value || typeof value !== 'object' || Object.isFrozen(value)) {
    return value;
  }
  if (Array.isArray(value)) {
    for (let i = 0; i < value.length; i += 1) {
      deepFreeze(value[i]);
    }
  } else {
    for (const key of Object.keys(value)) {
      deepFreeze(value[key]);
    }
  }
  return Object.freeze(value);
}

const FROZEN_SCHEMA = deepFreeze(uiSchema);
const SECTION_BY_ID = new Map(
  (Array.isArray(FROZEN_SCHEMA.sections) ? FROZEN_SCHEMA.sections : []).map((section) => [section.id, section])
);

export function escapeAttr(value = '') {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

export function getUiSchema() {
  return FROZEN_SCHEMA;
}

export function getUiSchemaSection(sectionId) {
  const key = String(sectionId ?? '');
  const section = SECTION_BY_ID.get(key);
  if (!section) {
    throw new Error(`Unknown UI schema section: ${key}`);
  }
  return section;
}

export function getUiSchemaField(sectionId, fieldId) {
  const section = getUiSchemaSection(sectionId);
  const key = String(fieldId ?? '');
  const field = section.items.find((item) => item.id === key);
  if (!field) {
    throw new Error(`Unknown UI schema field: ${section.id}.${key}`);
  }
  return field;
}

export function resolveSchemaFieldCondition(vm, vmDetail, item, localFallback) {
  if (!item || typeof item !== 'object' || typeof item.conditionKey !== 'string' || !item.conditionKey.trim()) {
    throw new Error('UI schema item must declare a non-empty conditionKey');
  }
  return getVmFieldCondition(vm, vmDetail, item.conditionKey, localFallback);
}

function defaultRenderLabel(title, desc, reason, tone) {
  const safeTitle = escapeAttr(title);
  const safeDesc = desc ? `<div class="isa-card-desc">${escapeAttr(desc)}</div>` : '';
  const safeReason = reason
    ? `<div class="isa-card-reason" data-tone="${escapeAttr(tone || 'action')}">${escapeAttr(reason)}</div>`
    : '';
  return `<div class="isa-card-label"><div class="isa-card-title">${safeTitle}</div>${safeDesc}${safeReason}</div>`;
}

function joinClassTokens(tokens) {
  return tokens
    .flatMap((token) => String(token ?? '').trim().split(/\s+/))
    .filter(Boolean)
    .join(' ');
}

export function renderSchemaToggleCardsHtml(sectionId, options = {}) {
  const section = getUiSchemaSection(sectionId);
  const {
    t: translate = (text) => String(text ?? ''),
    renderSettingLabelHtml = defaultRenderLabel,
    resolveItem = () => ({})
  } = options;

  const cards = [];
  for (const item of section.items) {
    if (item.controlKind !== 'Toggle') {
      throw new Error(
        `Section "${section.id}" item "${item.id}" has controlKind "${String(item.controlKind)}", expected "Toggle"`
      );
    }
    if (!ALLOWED_TOGGLE_DATA_ATTRS.has(item.wowDataAttr)) {
      throw new Error(
        `Disallowed wowDataAttr "${String(item.wowDataAttr)}" on schema item "${section.id}.${item.id}"`
      );
    }
    if (typeof item.wowSettingKey !== 'string' || !item.wowSettingKey.trim()) {
      throw new Error(`Missing wowSettingKey on schema item "${section.id}.${item.id}"`);
    }

    const title = translate(item.zhTitle);
    const desc = item.zhHelp ? translate(item.zhHelp) : '';
    const state = resolveItem(item, { title, desc }) || {};
    if (state.visible === false) continue;

    const cond = state.cond || null;
    const busy = Boolean(state.busy);
    const condLocked = cond ? !cond.canModify : false;
    const locked = typeof state.locked === 'boolean' ? state.locked : (condLocked || busy);
    const checked = Boolean(state.checked);
    const tone = cond?.isHardUnsupported ? 'hard' : 'action';
    const resolvedReason =
      cond && cond.source === 'server' && cond.reason
        ? cond.reason
        : (cond?.reason || state.fallbackReason || '');
    const showReason = cond ? (condLocked || (locked && Boolean(state.showReasonWhenBusy))) : locked;
    const labelReason = showReason ? resolvedReason : '';

    const cardClass = joinClassTokens([
      'isa-card',
      'uniform-1row',
      item.span === 2 ? 'span-2' : '',
      locked ? 'is-disabled' : '',
      state.extraCardClass || ''
    ]);

    const lockedSwitchClass =
      state.lockedSwitchClass !== undefined ? state.lockedSwitchClass : 'disabled is-locked';
    const switchClass = joinClassTokens([
      'winui-switch',
      checked ? 'on' : '',
      locked ? lockedSwitchClass : '',
      state.extraSwitchClass || ''
    ]);

    const dataAttr = `${item.wowDataAttr}="${escapeAttr(item.wowSettingKey)}"`;
    const disabledAttr =
      state.switchDisabledAttr !== undefined
        ? String(state.switchDisabledAttr || '').trim()
        : (locked ? 'aria-disabled="true"' : '');
    const customAttrHtml = String(state.customAttrHtml || '').trim();
    const onLabelHtml = state.onLabel
      ? `<span class="winui-switch-label">${escapeAttr(state.onLabel)}</span>`
      : '';

    const switchAttrs = [dataAttr, customAttrHtml, disabledAttr].filter(Boolean).join(' ');
    const labelRenderer = typeof state.renderLabel === 'function' ? state.renderLabel : renderSettingLabelHtml;
    const labelHtml = labelRenderer(title, desc, labelReason, tone, item);

    cards.push(
      `<div class="${escapeAttr(cardClass)}">` +
        `<div class="isa-card-row">` +
          `${labelHtml}` +
          `<div class="${escapeAttr(switchClass)}" ${switchAttrs}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>${onLabelHtml}</div>` +
        `</div>` +
      `</div>`
    );
  }

  return cards.join('\n');
}
