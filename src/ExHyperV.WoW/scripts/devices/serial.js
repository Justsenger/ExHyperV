import { t, tf } from '../i18n.js';
import { isVmPoweredOff } from '../vm-state.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { escapeDeviceHtml, withFreshVmContext } from './shared.js';

/* ============================================================================
 * Serial Port Workbench (Aligned 1:1 with GPU / Storage / Network Cards)
 * ============================================================================ */

function normalizeSerialPipePath(raw) {
  const trimmed = String(raw || '').trim();
  if (!trimmed) return '';
  if (trimmed.startsWith('\\\\')) return trimmed;
  return `\\\\.\\pipe\\${trimmed.replace(/^\\+/, '')}`;
}

function getSerialPipePathError(pipePath) {
  const normalized = normalizeSerialPipePath(pipePath);
  if (!normalized) return null;
  if (!normalized.startsWith('\\\\')) {
    return t('命名管道路径必须以 \\\\.\\pipe\\ 或 \\\\服务器\\pipe\\ 开头。');
  }
  const pipeMarker = normalized.toLowerCase().indexOf('\\pipe\\', 2);
  if (pipeMarker <= 2 || pipeMarker + 6 >= normalized.length) {
    return t('命名管道路径格式无效，示例：\\\\.\\pipe\\my-vm-com1。');
  }
  const server = normalized.slice(2, pipeMarker);
  if (!server.trim() || server.includes('\\') || server.includes('/') || /\s/.test(server)) {
    return t('命名管道服务器名格式无效，本地请使用 \\\\.\\pipe\\名称。');
  }
  const pipeName = normalized.slice(pipeMarker + 6);
  if (
    !pipeName.trim() ||
    pipeName === '.' ||
    pipeName === '..' ||
    pipeName.startsWith('\\') ||
    pipeName.endsWith('\\') ||
    pipeName.includes('\\\\') ||
    /[\x00-\x1f:/\*?"<>|]/.test(pipeName)
  ) {
    return t('命名管道名称包含无效字符或格式有误，示例：\\\\.\\pipe\\my-vm-com1。');
  }
  return null;
}

function buildDefaultSerialPipePath(vm, port) {
  const seg =
    String(vm?.name || 'vm')
      .trim()
      .replace(/[^A-Za-z0-9._-]+/g, '-')
      .replace(/^-+|-+$/g, '') || 'vm';
  return `\\\\.\\pipe\\${seg}-com${port.portNumber}`;
}

function ensureSerialPortsForVm(state, vm, initialPorts) {
  if (!state.serialPortsByVm) state.serialPortsByVm = {};
  if (!state.serialPortsByVm[vm.id]) {
    state.serialPortsByVm[vm.id] = (initialPorts || []).map((p) => structuredClone(p));
  }
  return state.serialPortsByVm[vm.id];
}

export function renderSerialWorkbench(host, ctx) {
  const {
    state,
    vm,
    INITIAL_SERIAL_PORTS = [],
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    setPageTabsTrailingAction
  } = ctx;

  setPageTabsTrailingAction?.('', null);

  const rerender = () => {
    renderSerialWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const vmDetail = ctx.vmDetail ?? (vm?.id ? (ctx.getVmDetail?.(vm.id) ?? ctx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null);
  const serialCond = getVmFieldCondition(vm, vmDetail, 'Serial.Ports', () => {
    const off = isVmPoweredOff(vm);
    return { canModify: off, reason: off ? '' : t('需要先关闭虚拟机') };
  });
  const canModify = serialCond.canModify;
  const serialLockReason = serialCond.source === 'server' && serialCond.reason
    ? serialCond.reason
    : (serialCond.reason || t('需要先关闭虚拟机'));
  const serialSwitchLockTip = serialCond.source === 'server' && serialCond.reason
    ? serialCond.reason
    : t('关闭虚拟机后可修改');
  const serialLockTone = serialCond.isHardUnsupported ? 'hard' : 'action';
  const ports = ctx.isLive
    ? (state.serialPortsByVm[vm.id] = (INITIAL_SERIAL_PORTS || []).map((p) => structuredClone(p)))
    : ensureSerialPortsForVm(state, vm, INITIAL_SERIAL_PORTS);
  if (state.serialEditVmId !== vm.id) {
    state.serialMode = 'list';
    state.serialDraft = null;
  }

  const lockBannerHtml = '';

  // =========================================================================
  // View 2: 单独的串口设置子页（精简两项：命名管道路径 + 内核调试模式）
  // =========================================================================
  if (state.serialMode === 'config') {
    const targetIdx = ports.findIndex((p) => p.portNumber === state.serialEditPortNumber);
    const portIdx = targetIdx >= 0 ? targetIdx : 0;
    const port = ports[portIdx];
    if (!port) {
      state.serialMode = 'list';
      rerender();
      return;
    }

    if (!state.serialDraft || state.serialDraft.portNumber !== port.portNumber) {
      state.serialDraft = {
        portNumber: port.portNumber,
        pipePath: String(port.pipePath || '').trim(),
        debuggerMode: Boolean(port.debuggerMode)
      };
    }

    const draft = state.serialDraft;
    const draftTrimmed = String(draft.pipePath || '').trim();
    const hasDraftPipe = Boolean(draftTrimmed);
    const normalizedDraft = normalizeSerialPipePath(draftTrimmed);
    const dbgSupported = port.debuggerModeAvailable !== false;
    const debugEditable = canModify && dbgSupported && (hasDraftPipe || Boolean(normalizedDraft) || Boolean(draft.debuggerMode));
    const isSerialDirty = () => {
      const curNorm = normalizeSerialPipePath(draft.pipePath).toLowerCase();
      const origNorm = normalizeSerialPipePath(port.pipePath).toLowerCase();
      return curNorm !== origNorm || (dbgSupported && Boolean(draft.debuggerMode) !== Boolean(port.debuggerMode));
    };
    const applyEnabled = canModify && isSerialDirty();

    setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="serialSubviewBackBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="serialSubApplyBtn" type="button" ${applyEnabled ? '' : 'disabled'}>${t('应用')}</button>`,
      null
    );

    host.innerHTML = `
      <div class="dev-stack">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2 ${canModify ? '' : 'is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(
                t('命名管道路径'),
                t('输入短名称会自动补全为 \\\\.\\pipe\\名称，供 PuTTY / WinDbg 连接，留空后应用可断开连接'),
                canModify ? '' : serialLockReason,
                canModify ? 'action' : serialLockTone
              )}
              <input
                type="text"
                class="winui-textbox"
                id="serialSubPipeInput"
                style="width:260px;font-family:Consolas,monospace;font-size:13px;"
                value="${escapeDeviceHtml(draft.pipePath)}"
                placeholder="${t('管道名或 \\\\.\\pipe\\名称')}"
                ${canModify ? '' : 'disabled'}
              />
            </div>
          </div>

          <div class="isa-card uniform-1row span-2 ${debugEditable ? '' : 'is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(
                t('内核调试模式'),
                t('为 Windows 内核调试器（WinDbg）优化传输，普通串口控制台无需开启'),
                !dbgSupported ? t('当前宿主机未提供 DebuggerMode 属性') : !canModify ? serialLockReason : (debugEditable ? '' : t('需先配置命名管道后才可开启内核调试模式')),
                !dbgSupported ? 'hard' : (!canModify ? serialLockTone : 'action')
              )}
              <div
                class="winui-switch ${draft.debuggerMode ? 'on' : ''} ${debugEditable ? '' : 'disabled'}"
                id="serialSubDebugSwitch"
                data-custom-switch="true"
                role="switch"
                aria-checked="${Boolean(draft.debuggerMode)}"
                title="${!dbgSupported
                    ? t('当前宿主机未提供 DebuggerMode 属性')
                    : !canModify
                      ? escapeDeviceHtml(serialSwitchLockTip)
                      : debugEditable
                        ? t('切换内核调试模式')
                        : t('需先配置命名管道后才可开启内核调试模式')}"
              >
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
        </div>

        ${lockBannerHtml}
      </div>
    `;

    const syncSubDebugAvailability = () => {
      const applyBtn = document.getElementById('serialSubApplyBtn') || host.querySelector('#serialSubApplyBtn');
      if (applyBtn) applyBtn.disabled = !(canModify && isSerialDirty());
      const dbgSw = host.querySelector('#serialSubDebugSwitch');
      if (!dbgSw) return;
      const norm = normalizeSerialPipePath(draft.pipePath);
      const canDbg = canModify && dbgSupported && (Boolean(norm) || Boolean(draft.debuggerMode));
      dbgSw.classList.toggle('disabled', !canDbg);
      dbgSw.closest('.isa-card')?.classList.toggle('is-disabled', !canDbg);
      const reason = !dbgSupported ? t('当前宿主机未提供 DebuggerMode 属性') : !canModify ? serialLockReason : canDbg ? '' : t('需先配置命名管道后才可开启内核调试模式');
      const dbgInfoBtn = dbgSw.closest('.isa-card-row')?.querySelector('.setting-info-btn');
      if (dbgInfoBtn) {
        const baseDesc = dbgInfoBtn.getAttribute('data-info-desc') || '';
        if (reason) {
          dbgInfoBtn.setAttribute('data-info-reason', reason);
          dbgInfoBtn.setAttribute('data-info-tone', !dbgSupported ? 'hard' : 'action');
        } else {
          dbgInfoBtn.removeAttribute('data-info-reason');
          dbgInfoBtn.removeAttribute('data-info-tone');
        }
        dbgInfoBtn.setAttribute('title', [baseDesc, reason].filter(Boolean).join('\n\n'));
      }
      dbgSw.setAttribute(
        'title',
        !dbgSupported ? t('当前宿主机未提供 DebuggerMode 属性') : !canModify ? serialSwitchLockTip : canDbg ? t('切换内核调试模式') : t('需先配置命名管道后才可开启内核调试模式')
      );
    };

    (document.getElementById('serialSubviewBackBtn') || host.querySelector('#serialSubviewBackBtn'))?.addEventListener('click', () => {
      state.serialMode = 'list';
      state.serialDraft = null;
      rerender();
    });

    host.querySelector('#serialSubPipeInput')?.addEventListener('input', (e) => {
      draft.pipePath = e.target.value;
      syncSubDebugAvailability();
    });

    host.querySelector('#serialSubDebugSwitch')?.addEventListener('click', () => {
      if (!canModify || !dbgSupported) return;
      const canDbg = Boolean(normalizeSerialPipePath(draft.pipePath)) || Boolean(draft.debuggerMode);
      if (!canDbg) return;
      draft.debuggerMode = !draft.debuggerMode;
      rerender();
    });

    const applyAndClose = async () => {
      if (!canModify || !isSerialDirty()) return;
      const raw = String(draft.pipePath || '').trim();
      if (raw) {
        const err = getSerialPipePathError(raw);
        if (err) {
          showNotice?.(err, 'error');
          return;
        }
      }
      const normalizedPipe = raw ? normalizeSerialPipePath(raw) : '';
      const nextDbg = Boolean(draft.debuggerMode);
      const dbgChanged = nextDbg !== Boolean(port.debuggerMode);
      const submitDbg = dbgChanged ? nextDbg : null;
      if (ctx.isLive && ctx.serverAdapter) {
        const applyBtn = document.getElementById('serialSubApplyBtn') || host.querySelector('#serialSubApplyBtn');
        if (applyBtn) applyBtn.disabled = true;
        try {
          await ctx.serverAdapter.saveSerialPort(vm.id, port.portNumber, normalizedPipe, submitDbg);
          port.pipePath = normalizedPipe;
          if (dbgChanged) port.debuggerMode = nextDbg;
          state.serialMode = 'list';
          state.serialDraft = null;
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.(t('已应用'));
        } catch (err) {
          if (applyBtn) applyBtn.disabled = false;
          showNotice?.(err?.message || tf('无法保存串口 {0} 的设置', port.name), 'error');
        }
        return;
      }
      port.pipePath = normalizedPipe;
      port.debuggerMode = nextDbg;
      state.serialMode = 'list';
      state.serialDraft = null;
      rerender();
      showNotice?.(t('已应用'));
    };

    host.querySelector('#serialSubPipeInput')?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        applyAndClose();
      }
    });

    (document.getElementById('serialSubApplyBtn') || host.querySelector('#serialSubApplyBtn'))?.addEventListener('click', applyAndClose);

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: 串口列表主视图（默认全部展开、无右侧箭头、齿轮进设置页、关闭直接清空）
  // =========================================================================
  const cardsHtml = ports
    .map((port, idx) => {
      const pipe = String(port.pipePath || '').trim();
      const isEnabled = Boolean(pipe);

      const badges = [];
      if (port.debuggerMode) badges.push(t('内核调试'));
      const badgesHtml = badges.map((b) => `<span class="nic-head-badge">${escapeDeviceHtml(b)}</span>`).join('');

      const pipeDisplayText = isEnabled ? pipe : t('未配置');

      return `
        <div class="dev-b-card is-expanded">
          <div class="dev-b-head is-static">
            <div class="tc-head-icon-box ${isEnabled ? '' : 'is-dimmed'}" style="width:38px;height:38px;font-size:17px;">
              <span class="fi fi-fluent">&#xF6A3;</span>
            </div>
            <div class="dev-b-identity">
              <div style="display:flex;align-items:center;gap:8px;min-width:0;flex-wrap:wrap;">
                <span class="dev-b-title">${escapeDeviceHtml(port.name)}</span>
                ${badgesHtml}
              </div>
            </div>
            <div class="dev-b-actions">
              <button
                class="round-icon-btn"
                title="${t('配置串口设置')}"
                data-serial-open-config="${idx}"
                type="button"
              >
                <span class="fi" style="font-size:15px;">&#xE713;</span>
              </button>
              <div
                class="winui-switch ${isEnabled ? 'on' : ''} ${canModify ? '' : 'disabled'}"
                data-serial-enable="${idx}"
                data-custom-switch="true"
                role="switch"
                aria-checked="${isEnabled}"
                title="${canModify ? (isEnabled ? t('关闭并清空命名管道') : t('开启默认命名管道连接')) : escapeDeviceHtml(serialSwitchLockTip)}"
              >
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
          <div class="dev-b-body">
            <div class="dt-kv-grid is-title-first is-2col">
              ${renderTitleFirstKvItemHtml({
                title: t('命名管道路径'),
                stateText: escapeDeviceHtml(pipeDisplayText),
                copyVal: isEnabled ? escapeDeviceHtml(pipe) : '',
                wide: true
              })}
            </div>
          </div>
        </div>
      `;
    })
    .join('');

  host.innerHTML = `
    <div class="dev-stack">
      ${
        ports.length === 0
          ? `<div class="host-exp-muted" style="padding:12px 4px;">${t('未找到可用虚拟串口')}</div>`
          : `<div style="display:flex;flex-direction:column;gap:10px;">${cardsHtml}</div>`
      }
      ${lockBannerHtml}
    </div>
  `;

  host.querySelectorAll('[data-serial-open-config]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-serial-open-config'));
      const port = ports[idx];
      if (!port) return;
      state.serialEditVmId = vm.id;
      state.serialEditPortNumber = port.portNumber;
      state.serialDraft = null;
      state.serialMode = 'config';
      rerender();
    });
  });

  host.querySelectorAll('[data-serial-enable]').forEach((sw) => {
    sw.addEventListener('click', async () => {
      if (!canModify) return;
      const idx = Number(sw.getAttribute('data-serial-enable'));
      const port = ports[idx];
      if (!port) return;
      const wasEnabled = Boolean(port.pipePath && port.pipePath.trim());
      const nextPipe = wasEnabled ? '' : buildDefaultSerialPipePath(vm, port);
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          // Pass null for debuggerMode so VmSerialPortService.SetPortSettingsAsync leaves DebuggerMode untouched (matches SetPipePathAsync).
          await ctx.serverAdapter.saveSerialPort(vm.id, port.portNumber, nextPipe, null);
          port.pipePath = nextPipe;
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.(t('已应用'));
        } catch (err) {
          showNotice?.(err?.message || tf('无法更改串口 {0} 的开关状态', port.name), 'error');
        }
        return;
      }
      port.pipePath = nextPipe;
      rerender();
      showNotice?.(t('已应用'));
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
