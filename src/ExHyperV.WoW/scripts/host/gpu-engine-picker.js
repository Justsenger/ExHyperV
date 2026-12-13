import { isEnglish } from '../i18n.js';
import { esc, hostState } from './state.js';

const local = (zh, en) => isEnglish() ? en : zh;

// WoW fixtures only. Each tuple describes one display group and its node numbers.
// Sample channels refer to the existing four sets of demo slices, never to live counters.
const render = ['3D', '3D 渲染', '3D rendering', [0], 0];
const copy = (nodes) => ['Copy', '数据复制', 'Copy', nodes, 1];
const decode = (nodes) => ['VideoDecode', '视频解码', 'Video decode', nodes, 3];
const compute = (raw, nodes) => [raw, '通用计算', 'Compute', nodes, 2];
const processVideo = (nodes) => ['VideoProcessing', '视频处理', 'Video processing', nodes, 2];
const fixtures = {
  NVIDIA: [
    render, copy([4, 5, 6, 13, 14, 15, 17]), ['VideoEncode', '视频编码', 'Video encode', [8], 2], decode([3]),
    compute('Compute_#', [1, 11]), ['Cuda', 'CUDA 计算', 'CUDA compute', [10], 0, 0.62],
    ['Graphics_1', '图形处理', 'Graphics', [9], 0, 0.22],
    ['LegacyOverlay', '传统叠加层', 'Legacy overlay', [2]], ['Security', '安全处理', 'Security', [7, 16]],
    ['VR', 'VR', 'VR', [12]]
  ],
  AMD: [
    render, copy([1, 4]), compute('Compute #', [2, 3]), ['Video Codec 0', '视频编解码', 'Video codec', [12], 3],
    ['Video JPEG 0', 'JPEG 图像', 'JPEG image', [10], 1, 0.26],
    ['High Priority 3D', '高优先级 3D', 'High priority 3D', [9], 0, 0.33],
    ['High Priority Compute', '高优先级计算', 'High priority compute', [8], 2, 0.45],
    ['True Audio #', 'True Audio 音频', 'True Audio', [7, 11]],
    ['Security 1', '安全处理', 'Security', [6]], ['Timer 0', '计时器', 'Timer', [5]]
  ],
  Intel: [
    render, copy([2]), decode([1, 4]), processVideo([3, 10]),
    ['GDI Render', 'GDI 绘制', 'GDI rendering', [9], 0, 0.12],
    ['LegacyOverlay', '传统叠加层', 'Legacy overlay', [8]],
    ...[5, 6, 7].map(n => ['', '引擎 ' + n, 'Engine ' + n, [n]])
  ],
  Qualcomm: [
    ['3D Core', '3D 渲染', '3D rendering', [0], 0], compute('Compute', [1]),
    ['Video Encode/Decode', '视频编解码', 'Video codec', [2], 3],
    ['Video Processor', '视频处理', 'Video processing', [3], 1],
    ['HW Rotator', '图像旋转', 'Image rotation', [4], 1, 0.3], ['Decryption', '解密', 'Decryption', [5]]
  ]
};

export function resolveEngineSlots(groups, current = []) {
  const valid = new Set(groups.flatMap(g => [g.id, ...g.nodes.map(n => n.id)]));
  const defaults = groups.slice(0, 4).map(group => group.id);
  const slots = defaults.map((_, i) => valid.delete(current[i]) ? current[i] : null);
  return slots.map((id, i) => {
    if (id !== null) return id;
    const fallback = valid.has(defaults[i]) ? defaults[i] : defaults.find(key => valid.has(key));
    valid.delete(fallback);
    return fallback;
  });
}

export function demoGpuEngines(gpu, channels, current = []) {
  const vendor = Object.keys(fixtures).find(v => gpu.vendor?.startsWith(v));
  if (!vendor) return null;
  const groups = fixtures[vendor].map(([raw, zh, en, indices, source, factor = 1]) => {
    const label = local(zh, en);
    const id = raw || 'unnamed-' + indices[0];
    const nodes = indices.map((node, i) => {
      const channel = channels[source];
      const scale = factor * (i === 0 ? 1 : 0.72 / i);
      const total = (channel?.total ?? 0) * scale;
      const name = raw === 'Security' && i ? 'Security_' + i : raw.replace('#', i);
      return {
        id: id + ':' + node, label: label + ' ' + i, raw: name, node, total,
        slices: (channel?.slices || []).map(slice => ({ ...slice, val: slice.val * scale }))
      };
    });
    const busiest = nodes.reduce((a, b) => b.total > a.total ? b : a);
    const names = [...new Set(nodes.map(n => n.raw))].join(', ');
    return { ...busiest, id, label, raw: names, nodes: nodes.length > 1 ? nodes : [] };
  });
  const slots = resolveEngineSlots(groups, current);
  const options = groups.flatMap(g => [g, ...g.nodes]);
  const engines = slots.map(id => options.find(n => n.id === id));
  const item = ({ id, label, total }) => ({ id, label, total });
  const menu = groups.map(g => ({ ...item(g), nodes: g.nodes.map(item) }));
  return { engines, menu: { slots, groups: menu }, peak: Math.max(...groups.map(g => g.total)) };
}

export function engineButton(label, index) {
  return `<span class="host-led-lp-wrap"><button type="button" class="gpu-engine-trigger" data-engine-slot="${index}" aria-haspopup="menu" aria-expanded="false"
    aria-label="${local('选择引擎', 'Select engine')}, ${esc(label)}">
    <span class="host-led-lp">${esc(label)}</span><span class="fi" aria-hidden="true">&#xE70D;</span></button></span>`;
}

function position(panel, anchor, nested = false) {
  const box = anchor.getBoundingClientRect();
  const gap = 8;
  const w = panel.offsetWidth, h = panel.offsetHeight;
  let x = box.left - 8, y = box.bottom + 6;
  if (nested) {
    x = box.right + 4 + w <= innerWidth - gap ? box.right + 4 : box.left - w - 4;
    y = box.top - 5;
  } else if (y + h > innerHeight - gap && box.top > innerHeight - box.bottom) {
    y = box.top - h - 6;
  }
  panel.style.left = Math.max(gap, Math.min(x, innerWidth - w - gap)) + 'px';
  panel.style.top = Math.max(gap, Math.min(y, innerHeight - h - gap)) + 'px';
}

function openMenu(page, trigger, render) {
  const section = trigger.closest('[data-engine-menu]');
  const { slots, groups } = JSON.parse(section.dataset.engineMenu);
  const slot = Number(trigger.dataset.engineSlot);
  const selected = slots[slot];
  const occupied = new Set(slots.filter((_, index) => index !== slot));
  const popup = document.createElement('div');
  popup.popover = 'auto';
  popup.className = 'gpu-engine-flyout';
  const main = document.createElement('div');
  const sub = document.createElement('div');
  for (const panel of [main, sub]) {
    panel.className = 'gpu-engine-menu';
    panel.setAttribute('role', 'menu');
    popup.append(panel);
  }
  sub.hidden = true;
  let parent = null;
  function row(item, branch = false) {
    const taken = occupied.has(item.id);
    const checked = item.id === selected || item.nodes?.some(n => n.id === selected);
    const button = document.createElement('button');
    button.type = 'button';
    button.tabIndex = -1;
    button.setAttribute('role', 'menuitemradio');
    button.setAttribute('aria-checked', String(Boolean(checked)));
    // A selected group still exposes its individual engines via the chevron.
    if (taken) {
      button.setAttribute('aria-disabled', 'true');
      button.disabled = !branch;
    }
    if (branch) {
      button.setAttribute('aria-haspopup', 'menu');
      button.setAttribute('aria-expanded', 'false');
    }
    button.innerHTML = `<span class="fi" aria-hidden="true">${checked ? '&#xE73E;' : ''}</span>
      <span>${esc(item.label)}</span><span class="gpu-engine-rate">${item.total.toFixed(1)}%</span>
      <span class="fi" aria-hidden="true">${branch ? '&#xE76C;' : ''}</span>`;
    button.onclick = () => {
      if (taken) return;
      slots[slot] = item.id;
      hostState.gpuEngineSlots[Number(section.dataset.gpuSection)] = slots;
      popup.hidePopover();
      render();
      page.querySelector(`[data-gpu-section="${section.dataset.gpuSection}"] [data-engine-slot="${slot}"]`)?.focus({ preventScroll: true });
    };
    return button;
  }
  function collapse() {
    parent?.setAttribute('aria-expanded', 'false');
    parent = null;
    sub.hidden = true;
  }
  /** @param {HTMLElement} panel */
  function enabledButtons(panel) {
    return Array.from(panel.querySelectorAll('button')).filter(button => !button.disabled);
  }
  function focusCurrent(panel) {
    const buttons = enabledButtons(panel);
    (buttons.find(b => b.getAttribute('aria-checked') === 'true') || buttons[0])?.focus({ preventScroll: true });
  }
  for (const group of groups) {
    const branch = group.nodes.length > 0;
    const button = row(group, branch);
    main.append(button);
    const expand = () => {
      collapse();
      if (!branch) return;
      parent = button;
      button.setAttribute('aria-expanded', 'true');
      sub.replaceChildren(...group.nodes.map(item => row(item)));
      sub.hidden = false;
      position(sub, button, true);
    };
    button.onpointerenter = event => { if (event.pointerType === 'mouse') expand(); };
    if (branch) {
      const openNodes = event => {
        event.stopPropagation();
        expand();
        focusCurrent(sub);
      };
      button.lastElementChild.addEventListener('click', openNodes);
      button.onkeydown = event => {
        if (event.key !== 'ArrowRight') return;
        event.preventDefault();
        openNodes(event);
      };
    }
  }
  main.onscroll = collapse;
  popup.onclick = e => e.stopPropagation();
  popup.onkeydown = e => {
    const target = /** @type {HTMLElement} */ (e.target);
    const panel = target.parentElement;
    const items = enabledButtons(panel);
    const index = items.findIndex(el => el === target);
    if (e.key === 'ArrowLeft' && panel === sub) {
      parent?.focus();
      collapse();
    } else if (['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(e.key)) {
      if (panel === main) collapse();
      const delta = e.key === 'ArrowDown' ? 1 : -1;
      items[e.key === 'Home' ? 0 : e.key === 'End' ? items.length - 1 : (index + delta + items.length) % items.length].focus();
    } else if (e.key === 'Escape' && panel === sub) {
      parent?.focus();
      collapse();
    } else if (e.key === 'Escape' || e.key === 'Tab') {
      popup.hidePopover();
      trigger.focus({ preventScroll: true });
      if (e.key === 'Tab') return;
    } else return;
    e.preventDefault();
    e.stopPropagation();
  };
  trigger.setAttribute('aria-expanded', 'true');
  section.append(popup);
  popup.addEventListener('beforetoggle', event => {
    if (event.newState === 'closed') {
      trigger.setAttribute('aria-expanded', 'false');
      queueMicrotask(() => popup.remove());
    }
  });
  popup.showPopover();
  position(popup, trigger);
  focusCurrent(main);
}

export function bindEnginePicker(page, render, hideTip) {
  let dismiss = null;
  page.addEventListener('pointerdown', event => {
    dismiss = event.target.closest('[data-engine-slot][aria-expanded="true"]');
  }, true);
  page.addEventListener('click', event => {
    const trigger = event.target.closest('[data-engine-slot]');
    if (!trigger) return;
    if (event.detail && dismiss === trigger) {
      dismiss = null;
      return;
    }
    hideTip();
    openMenu(page, trigger, render);
  });
  const close = () => page.querySelector('.gpu-engine-flyout:popover-open')?.hidePopover();
  page.addEventListener('scroll', event => {
    if (!event.target.closest('.gpu-engine-flyout')) close();
  }, true);
  page.ownerDocument?.defaultView?.addEventListener('resize', close);
}


