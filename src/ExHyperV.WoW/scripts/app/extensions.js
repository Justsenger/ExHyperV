import { availableProducts, loadCatalog, parseCatalog } from './extension-catalog.js';
import { isEnglish, t } from '../i18n.js';
import demo from '../../data/extensions.js';

const consoleSlot = 'console';
const gpuQuotaSlot = 'gpu-quota';
const gpuCountersSlot = 'gpu-counters';
const capabilitySlotMap = {
  'console.session': consoleSlot,
  'device.usb': consoleSlot,
  'device.camera': consoleSlot,
  'gpu.memory-quota': gpuQuotaSlot,
  'gpu.compute-quota': gpuQuotaSlot,
  'gpu.legacy-counters': gpuCountersSlot,
  'storage.audit': 'storage'
};
const slotAttribute = value => String(value).replace(/[^a-zA-Z0-9.-]/gu, ch => '_' + ch.codePointAt(0).toString(16) + '_');
const keyOf = m => m.slotId.toLowerCase();
const resolveSlot = (slotOrCap = consoleSlot) => {
  const raw = String(slotOrCap || consoleSlot);
  return capabilitySlotMap[raw] || raw.toLowerCase();
};

export function withVisibility(prefs, slot, value) {
  const next = { ...prefs, extensionEntries: { ...prefs.extensionEntries, [slot]: value } };
  if (slot === consoleSlot && !value) {
    if (next.defaultConsoleMode === 'External') next.defaultConsoleMode = 'RdpBasic';
    next.vmConsolePrefs = Object.fromEntries(Object.entries(next.vmConsolePrefs).map(([id, p]) =>
      [id, p.defaultConsoleMode === 'External' ? { ...p, defaultConsoleMode: 'RdpBasic' } : p]));
  }
  return next;
}

function service(m) {
  switch (m.service) {
    case 'ready': return t('已就绪');
    case 'incompatible': return t('版本不兼容');
    case 'denied': return t('访问被拒绝');
    case 'invalid': case 'conflict': return t('扩展登记异常');
    default: return t('未连接');
  }
}

function authorization(m) {
  switch (m.authorization) {
    case 'granted': return t('已授权');
    case 'denied': return t('未授权');
    case 'expired': return t('授权已过期');
    case 'target': return t('按虚拟机确认');
    case 'partial': return t('部分可用');
    default: return t('未确认');
  }
}

function summary(m) {
  if (m.onDemand && m.service === 'ready') return authorization(m);
  return m.service === 'ready' && m.authorization !== 'granted' && m.authorization !== 'target'
    ? authorization(m) : service(m);
}

function capabilityName(id) {
  switch (id) {
    case 'console.session': return t('极致会话');
    case 'device.usb': return 'USB';
    case 'device.camera': return t('摄像头');
    case 'gpu.compute-quota': return t('GPU 性能限制');
    case 'gpu.memory-quota': return t('GPU 显存限制');
    case 'gpu.legacy-counters': return t('旧版 GPU 性能指标');
    case 'storage.audit': return t('存储分析');
    default: return id;
  }
}

export function createExtensions(ctx) {
  const state = ctx.state;
  const expanded = new Set();
  const icons = new Map();
  let catalog, catalogRequest, fixture;
  let scope = '', pending, timer, generation = 0;
  const inSettings = () => state.navTarget === 'settings' && state.appSettingsSub === 'extensions';
  const moduleFor = (slotOrCap = consoleSlot) => {
    const slot = resolveSlot(slotOrCap);
    return state.extensionModules?.find(m => keyOf(m) === slot);
  };
  const visible = (slotOrCap = consoleSlot) => {
    const slot = resolveSlot(slotOrCap);
    return !moduleFor(slot) || state.extensionEntries[slot] === true;
  };
  const available = (capability = 'console.session') => {
    const slot = resolveSlot(capability);
    const m = moduleFor(slot);
    return Boolean(visible(slot) && m?.service === 'ready' && ['granted','target','partial'].includes(m.authorization)
      && m.capabilities.includes(capability) && !m.restricted?.includes(capability));
  };
  const reason = (slotOrCap = consoleSlot) => {
    if (state.extensionError) return t('无法读取扩展列表');
    if (!state.extensionModules) return t('正在读取扩展…');
    const isCap = Object.prototype.hasOwnProperty.call(capabilitySlotMap, slotOrCap);
    const slot = resolveSlot(slotOrCap);
    const m = moduleFor(slot);
    if (!m) return slot === gpuQuotaSlot ? t('需要安装扩展') : t('需要先安装扩展');
    if (m.service === 'incompatible') return t('扩展版本不兼容');
    if (m.service === 'denied') return t('访问被拒绝');
    if (m.service === 'invalid' || m.service === 'conflict') return t('扩展登记异常');
    if (m.service !== 'ready') return t('扩展未连接');
    if (m.authorization === 'denied') return t('扩展未授权');
    if (m.authorization === 'expired') return t('授权已过期');
    if (m.authorization === 'unknown') return t('授权状态未确认，暂不可用');
    if (isCap && m.restricted?.includes(slotOrCap)) return t('当前功能受限，暂不可用');
    if (isCap && !m.capabilities?.includes(slotOrCap)) return t('当前扩展未提供此功能');
    return t('扩展不可用');
  };
  const inspectSlot = (slotOrCap = consoleSlot) => {
    const slot = resolveSlot(slotOrCap);
    if (state.extensionError) {
      const msg = t('无法读取扩展列表');
      return { slot, status: 'error', visible: true, usable: false, module: null, authorization: 'unknown', service: 'offline', reason: msg, canUse: () => false, reasonFor: () => msg };
    }
    if (!state.extensionModules) {
      const msg = t('正在读取扩展…');
      return { slot, status: 'loading', visible: true, usable: false, module: null, authorization: 'unknown', service: 'loading', reason: msg, canUse: () => false, reasonFor: () => msg };
    }
    const m = moduleFor(slot);
    if (!m) {
      const msg = reason(slot);
      return { slot, status: 'absent', visible: true, usable: false, module: null, authorization: 'none', service: 'absent', reason: msg, canUse: () => false, reasonFor: () => msg };
    }
    if (['invalid', 'conflict'].includes(m.service)) {
      const isHidden = state.extensionEntries[slot] !== true;
      const msg = t('扩展登记异常');
      return { slot, status: isHidden ? 'hidden' : 'unavailable', visible: !isHidden, usable: false, module: m, authorization: m.authorization || 'unknown', service: m.service, reason: msg, canUse: () => false, reasonFor: () => msg };
    }
    if (state.extensionEntries[slot] !== true) {
      return { slot, status: 'hidden', visible: false, usable: false, module: m, authorization: m.authorization || 'unknown', service: m.service, reason: '', canUse: () => false, reasonFor: () => '' };
    }
    const caps = Array.isArray(m.capabilities) ? m.capabilities : [];
    const restricted = Array.isArray(m.restricted) ? m.restricted : [];
    const serviceOk = m.service === 'ready';
    const authOk = ['granted', 'target', 'partial'].includes(m.authorization);
    const canUse = (cap) => Boolean(serviceOk && authOk && caps.includes(cap) && !restricted.includes(cap));
    const anyUsable = Boolean(serviceOk && authOk && caps.some(c => !restricted.includes(c)));
    return {
      slot,
      status: anyUsable ? 'ready' : 'unavailable',
      visible: true,
      usable: anyUsable,
      module: m,
      authorization: m.authorization || 'unknown',
      service: m.service || 'offline',
      reason: anyUsable ? '' : reason(slot),
      canUse,
      reasonFor: (cap) => canUse(cap) ? '' : reason(cap || slot)
    };
  };
  const storageKey = () => 'exhyperv.preferences.extensions.' + scope;
  const preferences = () => ({ extensionEntries: state.extensionEntries, defaultConsoleMode: state.defaultConsoleMode, vmConsolePrefs: state.vmConsolePrefs });
  function persist(next = preferences()) {
    try { localStorage.setItem(storageKey(), JSON.stringify(next)); }
    catch { ctx.showNotice(t('无法保存扩展设置'), 'error'); return false; }
    Object.assign(state, next);
    return true;
  }
  function renderAgain() {
    if (inSettings()) {
      const focus = document.activeElement?.id;
      ctx.renderAppSettingsPage();
      if (focus) document.getElementById(focus)?.focus({ preventScroll: true });
    } else if (state.navTarget === 'vm' && ['devices','advanced'].includes(state.activeTabKey)) {
      ctx.renderActiveWorkspace();
    }
    ctx.consoleCtrl?.syncVmState?.();
  }
  const getScope = () => ctx.serverAdapter?.state.mode === 'demo' ? 'demo' :
    ctx.serverAdapter?.isLive ? ctx.serverAdapter.client.extensionScope : 'disconnected';
  async function refresh() {
    if (scope !== getScope()) return start();
    if (pending || !ctx.serverAdapter?.isLive) return;
    const controller = new AbortController();
    pending = controller;
    const current = () => pending === controller && scope === getScope();
    const client = ctx.serverAdapter.client;
    try {
      const data = await client.extensions(isEnglish() ? 'en' : 'zh-CN', controller.signal);
      if (!current()) return;
      if (!Array.isArray(data.modules)) throw new Error();
      const modules = data.modules;
      const changed = JSON.stringify(state.extensionModules) !== JSON.stringify(modules);
      state.extensionModules = modules;
      state.extensionError = false;
      for (const [hash, url] of icons) {
        if (!modules.some(m => m.iconHash === hash)) { URL.revokeObjectURL(url); icons.delete(hash); }
      }
      if (changed) renderAgain();
      if (inSettings()) await Promise.all(modules.map(async m => {
        if (!m.iconHash || icons.has(m.iconHash)) return;
        try {
          const blob = await client.extensionIcon(m.slotId, m.iconHash, controller.signal);
          if (!current() || blob.type !== 'image/png' || blob.size > 131072 || icons.has(m.iconHash)) return;
          icons.set(m.iconHash, URL.createObjectURL(blob));
          if (inSettings()) renderAgain();
        } catch { /* The generic icon remains available. */ }
      }));
    } catch {
      if (current() && !state.extensionError) {
        state.extensionModules = null;
        state.extensionError = true;
        renderAgain();
      }
    } finally { if (pending === controller) pending = null; }
  }
  function start() {
    leave();
    clearInterval(timer);
    pending?.abort();
    pending = null;
    generation++;
    scope = getScope();
    expanded.clear();
    for (const url of icons.values()) URL.revokeObjectURL(url);
    icons.clear();
    let prefs;
    try { prefs = JSON.parse(localStorage.getItem(storageKey()) || '{}'); } catch {}
    state.extensionEntries = prefs?.extensionEntries || {};
    state.defaultConsoleMode = prefs?.defaultConsoleMode || 'RdpBasic';
    state.vmConsolePrefs = prefs?.vmConsolePrefs || {};
    state.extensionError = scope === 'disconnected';
    const pageLocation = globalThis.location ?? globalThis.window?.location;
    fixture = scope === 'demo' ? new URLSearchParams(pageLocation?.search || '').get('extensionFixture') : null;
    const buildGpuQuotaFixtureModule = (name) => {
      const base = {
        slotId: gpuQuotaSlot,
        name: t('GPU 配额'),
        description: t('为虚拟机的 GPU 分区配置显存与性能限制'),
        version: '1.0.0',
        service: 'ready',
        onDemand: true,
        authorization: 'granted',
        capabilities: ['gpu.memory-quota', 'gpu.compute-quota'],
        restricted: []
      };
      if (name === 'gpu-quota-denied' || name === 'gpu-quota-update-warn') {
        return { ...base, authorization: 'denied' };
      }
      if (name === 'gpu-quota-unconfirmed') {
        return { ...base, authorization: 'unknown' };
      }
      if (name === 'gpu-quota-partial') {
        return { ...base, authorization: 'partial', restricted: ['gpu.compute-quota'] };
      }
      return base;
    };
    const isGpuQuotaFixture = typeof fixture === 'string' && fixture.startsWith('gpu-quota');
    state.extensionModules = scope !== 'demo' ? null
      : isGpuQuotaFixture ? [buildGpuQuotaFixtureModule(fixture)]
      : fixture === 'installed' ? demo.modules.slice(0, 1)
      : ['mixed', 'error'].includes(fixture) ? demo.modules : [];
    if (isGpuQuotaFixture) {
      state.extensionEntries = {
        ...state.extensionEntries,
        [gpuQuotaSlot]: fixture !== 'gpu-quota-hidden'
      };
      state.gpuQuotaDemoFixture = fixture;
    } else {
      state.gpuQuotaDemoFixture = '';
    }
    if (scope !== 'demo') {
      void refresh();
      timer = setInterval(() => {
        if (!document.hidden && (inSettings() || state.navTarget === 'vm' || getScope() !== scope)) void refresh();
      }, 5000);
    }
    if (inSettings()) renderAgain();
  }

  function connectionChanged() {
    leave();
    if (inSettings()) renderAgain();
  }

  function leave() {
    window.removeEventListener('online', connectionChanged);
    window.removeEventListener('offline', connectionChanged);
    catalogRequest?.abort();
    catalogRequest = null;
    catalog = null;
  }

  function enter() {
    if (catalog) return;
    if (fixture === 'single' || fixture === 'mixed') {
      const modules = parseCatalog(demo.catalog, ['https://example.invalid']);
      catalog = { status: 'ready', modules: fixture === 'single' ? modules.slice(0, 1) : modules };
      return;
    }
    if (fixture === 'installed' || fixture === 'error' || fixture === 'empty' || (typeof fixture === 'string' && fixture.startsWith('gpu-quota'))) {
      catalog = { status: 'failed', modules: [] };
      return;
    }
    window.addEventListener('offline', connectionChanged);
    window.addEventListener('online', connectionChanged);
    catalog = { status: 'loading', modules: [] };
    const request = new AbortController();
    catalogRequest = request;
    void loadCatalog(request.signal).then(result => {
      if (request.signal.aborted || request !== catalogRequest || !inSettings()) return;
      catalog = result;
      renderAgain();
    });
  }

  function render(toggle) {
    enter();
    const esc = ctx.escapeHtmlText;
    const localized = m => isEnglish() ? [m.nameEn, m.descriptionEn] : [m.name, m.description];
    const glyphs = { display: 0xE7F4, network: 0xE968, backup: 0xE896, extension: 0xE74C };
    const simulated = fixture === 'single' || fixture === 'mixed';
    const pageLocation = globalThis.location ?? globalThis.window?.location;
    const preview = simulated && catalog.modules.find(m => m.slotId === new URLSearchParams(pageLocation?.search || '').get('extensionPreview'));
    if (preview) {
      const [name, description] = localized(preview);
      return `<section class="isa-card"><strong>${esc(name)}</strong><span>${esc(description)}</span>
        <span class="ext-description">${t('此页为扩展预览，暂不提供下载')}</span>
        <a class="winui-btn ext-back" href="${esc(pageLocation?.pathname || '')}?extensionFixture=${fixture}#settings/extensions">${t('返回扩展列表')}</a></section>`;
    }
    const renderProduct = m => {
      const [name, description] = localized(m);
      const url = simulated
        ? (pageLocation?.pathname || '') + '?extensionFixture=' + fixture + '&extensionPreview=' + encodeURIComponent(m.slotId) + '#settings/extensions'
        : m.pageUrl;
      return `<section class="isa-card ext-product"><div class="ext-head">
        <span class="fi ext-icon" aria-hidden="true">${String.fromCodePoint(glyphs[m.icon])}</span>
        <div class="ext-copy"><div class="ext-title"><span class="setting-label-title">${esc(name)}</span><span>${esc(m.version)}</span></div>
        <div class="ext-description">${esc(description)}</div></div>
        <a class="winui-btn ext-get" id="ext-get-${slotAttribute(m.slotId)}" href="${esc(url)}" target="_blank" rel="noopener noreferrer"
          aria-label="${t('获取')} ${esc(name)}"><span>${t('获取')}</span><span class="fi" aria-hidden="true">&#xE8A7;</span></a>
      </div></section>`;
    };
    const modules = state.extensionModules;
    if (!modules || state.extensionError) return '';
    const installed = installedCards(toggle, modules);
    const products = catalog.status === 'ready' ? availableProducts(catalog.modules, modules) : [];
    return installed + products.map(renderProduct).join('');
  }

  function installedCards(toggle, modules) {
    const esc = ctx.escapeHtmlText;
    const row = (key, val) => '<div class="ext-detail"><span>' + key + '</span><span>' + esc(val) + '</span></div>';
    return modules.map((m, index) => {
      if (!m.name?.trim() || ['invalid', 'conflict'].includes(m.service)) return '';
      const slot = keyOf(m), open = expanded.has(slot), icon = icons.get(m.iconHash);
      const name = esc((scope === 'demo'
        ? (slot === consoleSlot ? t('极致会话') : slot === gpuQuotaSlot ? t('GPU 配额') : t('存储分析'))
        : m.name) || t('扩展'));
      const description = esc((scope === 'demo'
        ? (slot === consoleSlot
          ? t('提供极致会话、USB 和摄像头重定向')
          : slot === gpuQuotaSlot
            ? t('为虚拟机的 GPU 分区配置显存与性能限制')
            : t('查看虚拟磁盘的空间使用情况'))
        : m.description) || m.diagnosticId || '');
      const hidden = ['invalid','conflict','denied'].includes(m.service);
      const warning = slot === consoleSlot && state.extensionEntries[slot] && (state.defaultConsoleMode === 'External' ||
        Object.values(state.vmConsolePrefs).some((/** @type {any} */ p) => p.defaultConsoleMode === 'External'));
      return `<section class="isa-card ext-module" data-ext-index="${index}">
        <div class="ext-head">
          ${icon ? `<img class="ext-icon" src="${icon}" alt="">` : '<span class="fi ext-icon" aria-hidden="true">&#xE74C;</span>'}
          <div class="ext-copy"><div class="ext-title"><span class="setting-label-title">${name}</span><span>${esc(m.version || '')}</span></div>
          <div class="ext-description">${description}</div></div>
          <div class="ext-actions">
            <span class="ext-summary">${summary(m)}</span>
            ${hidden ? '' : toggle('ext-switch-' + slotAttribute(slot), state.extensionEntries[slot] === true, false, name + ' ' + t('显示功能入口'))}
            <button id="ext-expand-${slotAttribute(slot)}" class="ext-expand fi" aria-label="${name}" aria-expanded="${open}">${open ? '&#xE70E;' : '&#xE70D;'}</button>
          </div>
        </div>
        ${warning ? '<div class="ext-description">' + t('关闭后，使用此扩展的默认会话将改为基本会话') + '</div>' : ''}
        ${open ? `<div class="ext-details">
          ${m.onDemand && m.service === 'ready' ? row(t('运行方式'), t('按需运行')) : row(t('服务状态'), service(m))}
          ${row(t('授权状态'), authorization(m))}
          ${m.capabilities.length ? row(t('支持的功能'), m.capabilities.map(c => capabilityName(c) + (m.restricted?.includes(c) ? t('（不可用）') : '')).join(' / ')) : ''}
          ${m.diagnosticId ? row(t('诊断编号'), m.diagnosticId) : ''}
        </div>` : ''}
      </section>`;
    }).join('');
  }

  function bind(root) {
    const version = generation;
    root.querySelectorAll('[data-ext-index]').forEach(card => {
      const slot = keyOf(state.extensionModules[Number(card.dataset.extIndex)]);
      const button = card.querySelector('.winui-switch');
      card.querySelector('.ext-expand').onclick = () => {
        if (expanded.has(slot)) expanded.delete(slot); else expanded.add(slot);
        renderAgain();
      };
      if (!button) return;
      button.title = t('显示功能入口');
      button.onclick = () => {
        if (version !== generation || scope !== getScope()) return;
        if (!persist(withVisibility(preferences(), slot, !state.extensionEntries[slot]))) return;
        ctx.renderPageTabs();
        renderAgain();
      };
      button.onkeydown = e => { if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); button.click(); } };
    });
  }
  return { start, leave, persist, visible, available, reason, inspectSlot, render, bind };
}
