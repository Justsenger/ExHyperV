/* VM dashboard summary header, screen preview, OS picker, page tabs, and dynamic layout. */
import { isEnglish, t, tf } from '../i18n.js';
import { OS_TYPES, PAGE_TABS, formatVmSummaryConfigText } from '../ui-design-data.js';
import { openHostFsPicker } from '../host-fs-picker.js';
import { TRANSITIONAL_STATE_KEYS, normalizeVmStateKey } from '../vm-state.js';

export function createVmSummary(appCtx) {
  let vmScreenHoverEnterTimer = null;

  let vmScreenHoverLeaveTimer = null;

  function clearVmScreenHoverTimers() {
    if (vmScreenHoverEnterTimer) {
      clearTimeout(vmScreenHoverEnterTimer);
      vmScreenHoverEnterTimer = null;
    }
    if (vmScreenHoverLeaveTimer) {
      clearTimeout(vmScreenHoverLeaveTimer);
      vmScreenHoverLeaveTimer = null;
    }
  }

  function buildVmScreenSvg(vm, variant = 'hd') {
    const safeName = appCtx.escapeHtmlText(vm?.name || 'NewVM');
    const osText = `${vm?.osText || ''} ${vm?.name || ''}`;
    const isLinux = /linux|ubuntu|debian|fedora|evernight vista|openwrt|arch|alpine/i.test(osText);
    const seq = Math.max(1, Number(appCtx.state.vmScreenRefreshSeq) || 1);
    const minOff = (seq - 1) % 60;
    const hh = String(12 + Math.floor((seq - 1) / 60)).padStart(2, '0');
    const mm = String((50 + minOff) % 60).padStart(2, '0');
    const cpuNum = vm?.running ? Math.min(92, Math.max(6, (12 + seq * 7) % 48)) : 0;
    const memVal = (vm?.usedMemoryGb || 1.4).toFixed(1);
    const memCap = (vm?.memoryGb || 4.0).toFixed(1);
    const genNum = Number(vm?.generation || vm?.gen || 2) === 1 ? 1 : 2;
    const bgId = `vmScrBg_${variant}_${seq}`;
    const preserveMode = variant === 'thumb' ? 'xMidYMid slice' : 'xMidYMid meet';

    if (isLinux) {
      return `
        <svg viewBox="0 0 1280 720" preserveAspectRatio="${preserveMode}" class="vm-screen-svg ${variant === 'thumb' ? 'is-thumb' : 'is-hd'}" xmlns="http://www.w3.org/2000/svg" role="img" aria-label="${tf('{0} Linux 屏幕画面', safeName)}">
          <defs>
            <linearGradient id="${bgId}" x1="0%" y1="0%" x2="100%" y2="100%">
              <stop offset="0%" stop-color="#191026"/>
              <stop offset="55%" stop-color="#2B143D"/>
              <stop offset="100%" stop-color="#0F172A"/>
            </linearGradient>
          </defs>
          <rect width="1280" height="720" fill="url(#${bgId})"/>
          <circle cx="980" cy="180" r="240" fill="#A855F7" fill-opacity="0.16"/>
          <circle cx="240" cy="580" r="210" fill="#EC4899" fill-opacity="0.12"/>
          <rect x="0" y="0" width="1280" height="38" fill="rgba(12, 12, 16, 0.84)"/>
          <text x="22" y="25" fill="#E5E7EB" font-size="16" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">Activities</text>
          <text x="640" y="25" text-anchor="middle" fill="#F9FAFB" font-size="16" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">${hh}:${mm}</text>
          <text x="1252" y="25" text-anchor="end" fill="#A7F3D0" font-size="14" font-family="Consolas, monospace">ETH0 172.24.118.94</text>
          <g transform="translate(150, 96)">
            <rect width="980" height="516" rx="14" fill="#18181F" stroke="rgba(255,255,255,0.16)" stroke-width="2"/>
            <rect width="980" height="44" rx="14" fill="#23232D"/>
            <rect y="30" width="980" height="14" fill="#23232D"/>
            <circle cx="26" cy="22" r="7" fill="#EF4444"/>
            <circle cx="48" cy="22" r="7" fill="#F59E0B"/>
            <circle cx="70" cy="22" r="7" fill="#10B981"/>
            <text x="490" y="27" text-anchor="middle" fill="#D1D5DB" font-size="16" font-family="Consolas, monospace">admin@${safeName}: ~/workspace</text>
            <text x="36" y="96" fill="#4ADE80" font-size="22" font-family="Consolas, monospace">$ uname -a &amp;&amp; uptime</text>
            <text x="36" y="138" fill="#E5E7EB" font-size="20" font-family="Consolas, monospace">Linux ${safeName} 6.8.0-generic x86_64/arm64 (Gen ${genNum})</text>
            <text x="36" y="190" fill="#4ADE80" font-size="22" font-family="Consolas, monospace">$ vmstat --session</text>
            <text x="36" y="232" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">HOST_NODE   : ${safeName}</text>
            <text x="36" y="268" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">CPU_LOAD    : ${cpuNum}% across ${vm?.cores || 4} vCPU</text>
            <text x="36" y="304" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">MEMORY      : ${memVal} GB / ${memCap} GB</text>
            <text x="36" y="340" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">DISPLAY     : 1280 x 720 (Hyper-V Basic Video Frame #${seq})</text>
            <text x="36" y="400" fill="#FDE68A" font-size="20" font-family="Consolas, monospace">systemd-journald: system ready, waiting for SSH / console</text>
            <rect x="36" y="434" width="14" height="26" fill="#4CC2FF"/>
          </g>
        </svg>
      `;
    }

    return `
      <svg viewBox="0 0 1280 720" preserveAspectRatio="${preserveMode}" class="vm-screen-svg ${variant === 'thumb' ? 'is-thumb' : 'is-hd'}" xmlns="http://www.w3.org/2000/svg" role="img" aria-label="${tf('{0} Windows 屏幕画面', safeName)}">
        <defs>
          <linearGradient id="${bgId}" x1="0%" y1="0%" x2="100%" y2="100%">
            <stop offset="0%" stop-color="#07152B"/>
            <stop offset="50%" stop-color="#0C2A57"/>
            <stop offset="100%" stop-color="#091D3E"/>
          </linearGradient>
        </defs>
        <rect width="1280" height="720" fill="url(#${bgId})"/>
        <ellipse cx="640" cy="340" rx="430" ry="250" fill="#2563EB" fill-opacity="0.22"/>
        <ellipse cx="760" cy="390" rx="280" ry="170" fill="#38BDF8" fill-opacity="0.18"/>
        <g transform="translate(170, 92)">
          <rect width="940" height="492" rx="14" fill="#141820" stroke="rgba(255,255,255,0.18)" stroke-width="2"/>
          <rect width="940" height="46" rx="14" fill="#1E2430"/>
          <rect y="32" width="940" height="14" fill="#1E2430"/>
          <rect x="18" y="13" width="20" height="20" rx="4" fill="#2563EB"/>
          <text x="23" y="28" fill="#FFFFFF" font-size="13" font-family="Consolas, monospace">&gt;_</text>
          <text x="50" y="29" fill="#F3F4F6" font-size="17" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">${t('管理员 Windows PowerShell')}</text>
          <line x1="874" y1="23" x2="888" y2="23" stroke="#9CA3AF" stroke-width="2"/>
          <rect x="904" y="16" width="12" height="12" fill="none" stroke="#9CA3AF" stroke-width="2"/>
          <text x="36" y="102" fill="#E5E7EB" font-size="22" font-family="Consolas, monospace">PS C:\\Users\\Administrator&gt; Get-VmHealthSummary</text>
          <text x="36" y="156" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">ComputerName      : ${safeName}</text>
          <text x="36" y="194" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">FirmwareGen       : Generation ${genNum} (Hyper-V VideoHead)</text>
          <text x="36" y="232" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">LogicalProcessors : ${vm?.cores || 4} vCPU  (Load ${cpuNum}%)</text>
          <text x="36" y="270" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">MemoryAssigned    : ${memVal} GB / ${memCap} GB</text>
          <text x="36" y="308" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">IPv4Address       : ${appCtx.escapeHtmlText(vm?.running ? (vm?.ipWhenRunning || '172.24.118.94') : '--')}</text>
          <text x="36" y="346" fill="#34D399" font-size="20" font-family="Consolas, monospace">ThumbnailStream   : Active  1280 x 720  Frame #${seq}</text>
          <line x1="36" y1="380" x2="904" y2="380" stroke="rgba(255,255,255,0.12)" stroke-width="1"/>
          <text x="36" y="422" fill="#CBD5E1" font-size="19" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">${t('当前来宾会话运行平稳，点击“连接”即可进入键鼠交互控制台')}</text>
          <rect x="36" y="446" width="13" height="24" fill="#4CC2FF"/>
        </g>
        <rect x="0" y="656" width="1280" height="64" fill="rgba(16, 20, 28, 0.88)"/>
        <g transform="translate(556, 672)">
          <rect x="0" y="0" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="16" y="0" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="0" y="16" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="16" y="16" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="52" y="2" width="26" height="26" rx="6" fill="rgba(255,255,255,0.16)"/>
          <rect x="92" y="2" width="26" height="26" rx="6" fill="#2563EB"/>
          <rect x="132" y="2" width="26" height="26" rx="6" fill="rgba(52,211,153,0.35)"/>
        </g>
        <text x="1250" y="695" text-anchor="end" fill="#E5E7EB" font-size="17" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">${hh}:${mm}</text>
      </svg>
    `;
  }

  const vmLiveScreenshotCache = new Map();

  function clearLiveVmScreenshotCache(targetVmId = null) {
    if (targetVmId) {
      const prev = vmLiveScreenshotCache.get(targetVmId);
      if (prev?.url) {
        try { URL.revokeObjectURL(prev.url); } catch {}
      }
      vmLiveScreenshotCache.delete(targetVmId);
      return;
    }
    vmLiveScreenshotCache.forEach((entry) => {
      if (entry?.url) {
        try { URL.revokeObjectURL(entry.url); } catch {}
      }
    });
    vmLiveScreenshotCache.clear();
  }

  let vmScreenHoverPollTimer = null;

  function hasLiveOrDemoScreenSignal(vm) {
    if (!vm?.running || vm?._empty || vm?.screenSignal === false) return false;
    if (!appCtx.serverAdapter.isLive) return true;
    const entry = vm?.id ? vmLiveScreenshotCache.get(vm.id) : null;
    return Boolean(entry?.url);
  }

  function renderVmScreenStageContent(vm, variant = 'hd') {
    if (!appCtx.serverAdapter.isLive) {
      return buildVmScreenSvg(vm, variant);
    }
    const entry = vm?.id ? vmLiveScreenshotCache.get(vm.id) : null;
    if (entry?.url) {
      return `<img class="vm-screen-live-img" src="${entry.url}" alt="${appCtx.escapeHtmlText(vm?.name || t('VM 画面'))}" style="width:100%;height:100%;object-fit:cover;display:block;border-radius:inherit;" />`;
    }
    return '';
  }

  async function requestLiveVmScreenshot(vm, force = false) {
    if (!appCtx.serverAdapter.isLive || !vm?.id || !vm.running) return;
    const seq = Math.max(1, Number(appCtx.state.vmScreenRefreshSeq) || 1);
    const existing = vmLiveScreenshotCache.get(vm.id);
    if (!force && existing?.pending) return;
    const failedCoolingDown = Boolean(existing?.failed && existing.failedAt && Date.now() - existing.failedAt < 2500);
    if (!force && existing?.seq === seq && (existing.url || failedCoolingDown)) return;
    const prevUrl = existing?.url || '';
    vmLiveScreenshotCache.set(vm.id, {
      url: prevUrl,
      seq,
      width: existing?.width || 960,
      height: existing?.height || 540,
      pending: true,
      failed: false,
      failedAt: 0
    });
    try {
      const shot = await appCtx.serverAdapter.captureVmScreenshot(vm.id, 960, 540);
      if (!appCtx.serverAdapter.isLive) return;
      if (shot?.blob) {
        const nextUrl = URL.createObjectURL(shot.blob);
        if (prevUrl) {
          try { URL.revokeObjectURL(prevUrl); } catch {}
        }
        vmLiveScreenshotCache.set(vm.id, {
          url: nextUrl,
          seq,
          width: shot.width || 960,
          height: shot.height || 540,
          pending: false,
          failed: false,
          failedAt: 0
        });
      } else {
        vmLiveScreenshotCache.set(vm.id, {
          url: prevUrl,
          seq,
          width: 960,
          height: 540,
          pending: false,
          failed: true,
          failedAt: Date.now()
        });
      }
    } catch {
      vmLiveScreenshotCache.set(vm.id, {
        url: prevUrl,
        seq,
        width: 960,
        height: 540,
        pending: false,
        failed: true,
        failedAt: Date.now()
      });
    }
    if (appCtx.getVm()?.id === vm.id) {
      syncVmScreenPreviewSurfaces();
      const overviewCard = document.getElementById('vmOverviewScreenCard');
      if (overviewCard && appCtx.state.navTarget === 'vm' && appCtx.state.activeTabKey === 'overview') {
        const inlineStage = overviewCard.querySelector('.vm-screen-stage.is-overview-inline');
        if (inlineStage) inlineStage.innerHTML = renderVmScreenStageContent(vm, 'hd');
        const shot = vmLiveScreenshotCache.get(vm.id);
        const kvVal = overviewCard.querySelector('.vm-overview-screen-kv-val');
        if (kvVal && vm.running) {
          kvVal.textContent = tf('运行中 ({0} × {1}，帧 #{2})', shot?.width || 960, shot?.height || 540, seq);
        }
      }
    }
  }

  function setVmScreenHoverOpen(open) {
    const popover = document.getElementById('vmScreenHoverPopover');
    if (!popover) return;
    const vm = appCtx.getVm();
    const hasSignal = hasLiveOrDemoScreenSignal(vm);
    const canShow =
      Boolean(open) &&
      appCtx.state.navTarget === 'vm' &&
      !appCtx.state.vmAddOpen &&
      hasSignal;
    popover.hidden = !canShow;
    if (vmScreenHoverPollTimer) {
      clearInterval(vmScreenHoverPollTimer);
      vmScreenHoverPollTimer = null;
    }
    if (canShow) {
      const stageEl = document.getElementById('vmScreenHoverStage');
      if (stageEl) {
        stageEl.innerHTML = renderVmScreenStageContent(vm, 'hd');
        const shot = appCtx.serverAdapter.isLive ? vmLiveScreenshotCache.get(vm.id) : null;
        if (shot?.width > 0 && shot?.height > 0) {
          stageEl.style.aspectRatio = `${shot.width} / ${shot.height}`;
        } else {
          stageEl.style.aspectRatio = '16 / 9';
        }
      }
      if (appCtx.serverAdapter.isLive) {
        vmScreenHoverPollTimer = setInterval(() => {
          const cur = appCtx.getVm();
          if (!popover.hidden && cur?.id === vm.id && cur.running) {
            void requestLiveVmScreenshot(cur, true);
          } else if (vmScreenHoverPollTimer) {
            clearInterval(vmScreenHoverPollTimer);
            vmScreenHoverPollTimer = null;
          }
        }, 2000);
      }
    }
  }

  function setVmScreenLightboxOpen(open) {
    const modal = document.getElementById('vmScreenLightbox');
    const vm = appCtx.getVm();
    const hasSignal = Boolean(vm?.running) && vm?.screenSignal !== false;
    const canShow = Boolean(open) && hasSignal && !vm?._empty;
    appCtx.state.vmScreenPreviewOpen = canShow;
    if (!modal) return;
    modal.hidden = !canShow;
    if (canShow) {
      if (appCtx.serverAdapter.isLive) void requestLiveVmScreenshot(vm);
      const shot = appCtx.serverAdapter.isLive ? vmLiveScreenshotCache.get(vm.id) : null;
      const dims = appCtx.serverAdapter.isLive ? `${shot?.width || 960} × ${shot?.height || 540}` : '1280 × 720';
      const titleEl = document.getElementById('vmScreenLightboxTitle');
      const metaEl = document.getElementById('vmScreenLightboxMeta');
      const stageEl = document.getElementById('vmScreenLightboxStage');
      const noteEl = document.getElementById('vmScreenLightboxNote');
      if (titleEl) titleEl.textContent = tf('{0} 屏幕预览', vm.name || 'NewVM');
      if (metaEl) metaEl.textContent = tf('{0} (帧 #{1})', dims, appCtx.state.vmScreenRefreshSeq);
      if (stageEl) stageEl.innerHTML = renderVmScreenStageContent(vm, 'hd');
      if (noteEl) noteEl.textContent = t('通过 WMI 基本会话显存抓取，无需开启控制台连接即可清晰查看桌面状态');
    }
  }

  function syncVmScreenPreviewSurfaces() {
    const vm = appCtx.getVm();
    const previewBorder = document.getElementById('vmPreviewBorder');
    const monitorInner = document.getElementById('vmMonitorInner') || previewBorder?.querySelector('.vm-monitor-inner');
    const zoomBadge = document.getElementById('vmMonitorZoomBadge');
    const isRunningVm = Boolean(vm?.running) && vm?.screenSignal !== false && !vm?._empty;

    if (appCtx.serverAdapter.isLive && isRunningVm) {
      void requestLiveVmScreenshot(vm);
    }

    const hasSignal = hasLiveOrDemoScreenSignal(vm);
    if (monitorInner) {
      monitorInner.hidden = !hasSignal;
      monitorInner.innerHTML = hasSignal ? renderVmScreenStageContent(vm, 'thumb') : '';
    }
    if (previewBorder) {
      previewBorder.classList.toggle('has-preview-interactive', false);
      previewBorder.classList.toggle('is-mode-hover', hasSignal);
      previewBorder.classList.toggle('is-mode-click', false);
      previewBorder.title = '';
    }
    if (zoomBadge) {
      zoomBadge.hidden = true;
    }
    if (!hasSignal || appCtx.state.vmAddOpen || appCtx.state.navTarget !== 'vm') {
      setVmScreenHoverOpen(false);
    } else if (!document.getElementById('vmScreenHoverPopover')?.hidden) {
      const stageEl = document.getElementById('vmScreenHoverStage');
      if (stageEl) {
        stageEl.innerHTML = renderVmScreenStageContent(vm, 'hd');
        const shot = appCtx.serverAdapter.isLive ? vmLiveScreenshotCache.get(vm.id) : null;
        if (shot?.width > 0 && shot?.height > 0) {
          stageEl.style.aspectRatio = `${shot.width} / ${shot.height}`;
        }
      }
    }
    if (appCtx.state.vmScreenPreviewOpen) {
      setVmScreenLightboxOpen(false);
    }
  }

  function bindVmScreenPreviewInteractions() {
    const previewBorder = document.getElementById('vmPreviewBorder');
    const lightbox = document.getElementById('vmScreenLightbox');

    if (previewBorder && !previewBorder.dataset.screenPreviewBound) {
      previewBorder.dataset.screenPreviewBound = '1';
      previewBorder.addEventListener('mouseenter', () => {
        const vm = appCtx.getVm();
        if (!hasLiveOrDemoScreenSignal(vm)) return;
        clearVmScreenHoverTimers();
        vmScreenHoverEnterTimer = setTimeout(() => {
          setVmScreenHoverOpen(true);
        }, 120);
      });
      previewBorder.addEventListener('mouseleave', () => {
        clearVmScreenHoverTimers();
        setVmScreenHoverOpen(false);
      });
    }

    if (lightbox && !lightbox.dataset.screenLightboxBound) {
      lightbox.dataset.screenLightboxBound = '1';
      lightbox.addEventListener('click', (e) => {
        if (e.target === lightbox) setVmScreenLightboxOpen(false);
      });
      document.getElementById('vmScreenLightboxCloseBtn')?.addEventListener('click', () => {
        setVmScreenLightboxOpen(false);
      });
      document.getElementById('vmScreenLightboxRefreshBtn')?.addEventListener('click', () => {
        appCtx.state.vmScreenRefreshSeq += 1;
        const curVm = appCtx.getVm();
        if (appCtx.serverAdapter.isLive && curVm?.running) {
          void requestLiveVmScreenshot(curVm, true);
        }
        syncVmScreenPreviewSurfaces();
      });
      document.getElementById('vmScreenLightboxConnectBtn')?.addEventListener('click', () => {
        setVmScreenLightboxOpen(false);
        document.getElementById('vmConnectBtn')?.click();
      });
      window.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && appCtx.state.vmScreenPreviewOpen) {
          setVmScreenLightboxOpen(false);
        }
      });
    }
  }

  function buildVmOverviewScreenCardHtml(vm) {
    const running = Boolean(vm?.running);
    const osName = vm?.osText || 'Windows';
    const seq = appCtx.state.vmScreenRefreshSeq || 1;
    if (appCtx.serverAdapter.isLive && running && vm?.id) {
      void requestLiveVmScreenshot(vm);
    }
    const liveShot = appCtx.serverAdapter.isLive && vm?.id ? vmLiveScreenshotCache.get(vm.id) : null;
    const dims = appCtx.serverAdapter.isLive ? `${liveShot?.width || 960} × ${liveShot?.height || 540}` : '1280 × 720';
    const statusText = running ? tf('运行中 ({0}，帧 #{1})', dims, seq) : t('已关机');
    const descText = running
      ? t('通过基本会话显存定时抓取来宾屏幕，无需连接即可清晰查看桌面与引导界面')
      : t('虚拟机当前未开机，启动后将在此卡片持续显示清晰屏幕缩略图');
    const stageHtml = running
      ? `<div class="vm-screen-stage is-overview-inline">${renderVmScreenStageContent(vm, 'hd')}</div>`
      : `
        <div class="vm-overview-screen-standby">
          <img class="vm-overview-standby-os" src="${appCtx.escapeHtmlText(vm?.osImage || '/ui-design/os/Windows.svg')}" alt="${appCtx.escapeHtmlText(osName)}" />
          <div class="vm-overview-standby-text">${t('当前虚拟机未开机')}</div>
          <button type="button" class="winui-btn accent" data-vm-screen-action="demo-start">${t('启动并查看画面')}</button>
        </div>
      `;
    return `
      <section class="vm-overview-screen-card" id="vmOverviewScreenCard" aria-label="${t('状态页屏幕实时预览')}">
        <div class="vm-overview-screen-viewport">${stageHtml}</div>
        <div class="vm-overview-screen-info">
          <div class="vm-overview-screen-title-row">
            <span class="vm-screen-live-dot ${running ? '' : 'is-off'}" aria-hidden="true"></span>
            <span class="vm-overview-screen-title">${t('屏幕画面预览')}</span>
            <span class="vm-screen-meta-pill">${appCtx.escapeHtmlText(running ? t('基本会话显存') : t('已停止'))}</span>
          </div>
          <div class="vm-overview-screen-desc">${appCtx.escapeHtmlText(descText)}</div>
          <div class="vm-overview-screen-kv">
            <div class="vm-overview-screen-kv-item">
              <span class="vm-overview-screen-kv-label">${t('采集状态')}</span>
              <span class="vm-overview-screen-kv-val">${appCtx.escapeHtmlText(statusText)}</span>
            </div>
            <div class="vm-overview-screen-kv-item">
              <span class="vm-overview-screen-kv-label">${t('刷新策略')}</span>
              <span class="vm-overview-screen-kv-val">${running ? t('每 6 秒自动同步') : t('开机后自动开始')}</span>
            </div>
          </div>
          <div class="vm-overview-screen-actions">
            ${running ? `
              <button type="button" class="winui-btn" data-vm-screen-action="refresh">${t('刷新画面')}</button>
              <button type="button" class="winui-btn accent" data-vm-screen-action="connect">${t('连接控制台')}</button>
            ` : `
              <button type="button" class="winui-btn accent" data-vm-screen-action="demo-start">${t('立即启动预览')}</button>
            `}
          </div>
        </div>
      </section>
    `;
  }

  // 2. Render Summary Card (VmDashboardView.xaml lines 11-54 & Presentation.cs)
  function renderDashboardSummary() {
    const vm = appCtx.getVm();
    const osImg = /** @type {HTMLImageElement | null} */ (document.getElementById('vmOsImage'));
    const sysIconPanel = document.getElementById('vmSystemIconPanel');
    const previewBorder = document.getElementById('vmPreviewBorder');
    if (osImg) osImg.src = vm.osImage;
    if (sysIconPanel) {
      sysIconPanel.style.cursor = vm._empty ? 'default' : 'pointer';
      sysIconPanel.title = vm._empty ? '' : t('点击切换系统标志');
      if (!sysIconPanel.dataset.osPickerBound) {
        sysIconPanel.dataset.osPickerBound = '1';
        sysIconPanel.addEventListener('click', (e) => {
          e.stopPropagation();
          if (!appCtx.getVm()._empty) toggleOsPickerFlyout();
        });
      }
    }
    if (sysIconPanel && previewBorder) {
      sysIconPanel.style.display = vm.running ? 'none' : 'flex';
      previewBorder.hidden = !vm.running;
    }
    bindVmScreenPreviewInteractions();
    syncVmScreenPreviewSurfaces();

    const titleEl = document.getElementById('vmTitleText');
    if (titleEl) {
      titleEl.textContent = vm.name;
      const vmGuidStr = String(vm.guid || vm.id || '').toUpperCase();
      titleEl.title = vm._empty ? '' : (vm.configPath ? `${vmGuidStr}\n${vm.configPath}` : vmGuidStr);
    }

    const powerWrap = document.getElementById('vmPowerWrap');
    const powerMainBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('vmPowerMainBtn'));
    const powerDropBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('vmPowerDropBtn'));
    const powerFlyout = document.getElementById('vmPowerFlyout');
    if (powerWrap && powerMainBtn && powerDropBtn) {
      const rawStateLower = normalizeVmStateKey(vm);
      const isSuspendedState = !vm.running && (rawStateLower === 'suspended' || rawStateLower === 'paused');
      const isTransitional = !rawStateLower || TRANSITIONAL_STATE_KEYS.has(rawStateLower) || rawStateLower.endsWith('critical');
      const isRunningStyle = rawStateLower === 'running' || rawStateLower === 'starting' || rawStateLower === 'resuming' || Boolean(vm.running);
      const isPendingPower = Boolean(vm.id && appCtx.state.powerPendingByVm?.[vm.id]);
      const preferSave = String(appCtx.state.defaultPowerAction || 'Shutdown').toLowerCase() === 'save';
      powerWrap.className = `power-split-wrap ${isRunningStyle ? 'running' : 'stopped'}`;
      powerMainBtn.textContent = isRunningStyle
        ? (preferSave ? t('保存') : t('关机'))
        : (isSuspendedState ? t('恢复') : t('启动'));
      powerMainBtn.disabled = Boolean(vm._empty) || isTransitional || isPendingPower;
      powerDropBtn.hidden = !isRunningStyle || Boolean(vm._empty);
      powerDropBtn.disabled = Boolean(vm._empty) || isPendingPower;
      if ((!isRunningStyle || vm._empty) && powerFlyout) powerFlyout.hidden = true;
    }
    const connectBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('vmConnectBtn'));
    if (connectBtn) connectBtn.disabled = Boolean(vm._empty);

    const stateBadge = document.getElementById('vmStateBadge');
    const uptimeBadge = document.getElementById('vmUptimeBadge');
    const stateVerWrap = document.getElementById('vmStateVersionWrap');
    const configBadgeBox = document.getElementById('vmConfigBadgeBox');
    const stateText = document.getElementById('vmStateText');
    const uptimeText = document.getElementById('vmUptimeText');
    const genTextEl = document.getElementById('vmGenText');
    const displayStateText = vm.stateText ? t(vm.stateText) : (vm.running ? t('运行中') : t('已关机'));
    const displayUptimeText = vm.running ? vm.liveUptime : '00:00:00';
    const rawGen = vm.gen ?? vm.generation;
    const hasGen = rawGen !== null && rawGen !== undefined && Number(rawGen) > 0;
    const genNum = Number(rawGen) === 1 ? 1 : 2;
    const hasVer = Boolean(vm.versionText && String(vm.versionText).trim());
    const verLabel = hasVer ? String(vm.versionText).trim() : '';

    if (stateText) stateText.textContent = displayStateText;
    if (uptimeText) uptimeText.textContent = displayUptimeText;
    if (genTextEl) genTextEl.textContent = hasGen ? tf('{0}代', genNum) : '';

    const genSwitchBtn = document.getElementById('vmGenSwitchBtn');
    if (genSwitchBtn) genSwitchBtn.hidden = !hasGen;
    if (stateVerWrap) stateVerWrap.hidden = !hasVer;

    [stateBadge, uptimeBadge, genSwitchBtn, stateVerWrap, configBadgeBox].forEach((el) => {
      if (!el) return;
      el.removeAttribute('title');
      el.removeAttribute('data-vm-tip');
      el.removeAttribute('data-vm-tip-id');
    });

    const cfgBadge = document.getElementById('vmConfigBadgeText');
    if (cfgBadge) cfgBadge.textContent = vm._empty ? t(vm.configText) : (formatVmSummaryConfigText(vm) || t(vm.configText));

    const genBadge = document.getElementById('vmGenerationBadge');
    const genText = document.getElementById('vmGenerationBadgeText');
    if (genBadge && genText) {
      genBadge.hidden = !vm.generationText;
      genText.textContent = t(vm.generationText);
      appCtx.applyVmBadgeTipAttr(genBadge, t('当前虚拟机的硬件固件代数（第 1 代 BIOS 或第 2 代 UEFI）。'), 'gen-alt');
    }

    const verBadge = document.getElementById('vmVersionBadge');
    const verText = document.getElementById('vmVersionBadgeText');
    if (verBadge && verText) {
      verBadge.hidden = !vm.versionText;
      verText.textContent = vm.versionText;
      appCtx.applyVmBadgeTipAttr(verBadge, t('决定虚拟硬件功能与宿主兼容性的配置版本，支持升级但不支持降级。'), 'ver-alt');
    }

    const ipVal = vm.running ? vm.ipWhenRunning : '--';

    if (!appCtx.state.activeTags) {
      appCtx.state.activeTags = {
        os: true,
        ip: false,
        spec: false,
        version: false,
        guid: true,
        folder: false
      };
    }
    const activeTagState = appCtx.state.activeTags;

    const stateVerText = document.getElementById('vmStateVersionText');
    if (stateVerText) stateVerText.textContent = verLabel;

    const escapeTipAttr = (text) => appCtx.escapeHtmlText(String(text || ''));

    const badgeRow2 = document.getElementById('vmBadgeRow2');
    if (badgeRow2) {
      const chips = [];
      if (activeTagState.os) {
        const osName = appCtx.escapeHtmlText(vm.osText || 'Windows');
        const osTip = escapeTipAttr(t('点击切换系统标志'));
        chips.push(
          `<button class="vm-badge" data-open-os-picker="true" title="${osTip}"><span class="fi vm-badge-icon">&#xE74C;</span><span class="vm-badge-text">${osName}</span><span class="fi vm-os-badge-chevron">&#xE70D;</span></button>`
        );
      }
      if (activeTagState.guid !== false) {
        const rawGuid = String(vm.guid || vm.id || '').trim().toUpperCase();
        if (rawGuid && !vm._empty) {
          chips.push(
            `<div class="vm-badge"><span class="vm-badge-text vm-guid-text">${appCtx.escapeHtmlText(rawGuid)}</span></div>`
          );
        }
      }
      if (activeTagState.spec) {
        const specTip = escapeTipAttr(tf('已分配 {0} 个虚拟处理器核心与 {1} GB 内存。', vm.cores, vm.memoryGb));
        chips.push(
          `<div class="vm-badge" data-vm-tip-id="spec" data-vm-tip="${specTip}"><span class="fi vm-badge-icon">&#xE81E;</span><span class="vm-badge-text">${tf('{0} 核 / {1} GB', appCtx.escapeHtmlText(vm.cores), appCtx.escapeHtmlText(vm.memoryGb))}</span></div>`
        );
      }
      if (activeTagState.ip) {
        const safeIpVal = appCtx.escapeHtmlText(ipVal);
        const ipTip = escapeTipAttr(ipVal === '--'
          ? t('当前暂未获取到经由 KVP 采集的来宾 IP 地址。')
          : t('当前采集到的来宾网络 IP 地址，点击即可复制。'));
        chips.push(
          `<button class="vm-badge" data-copy-ip="${safeIpVal}" data-vm-tip-id="ip" data-vm-tip="${ipTip}"><span class="fi vm-badge-icon">&#xE839;</span><span class="vm-badge-text">${safeIpVal}</span></button>`
        );
      }
      if (activeTagState.version) {
        const verRow2Tip = escapeTipAttr(t('决定虚拟硬件功能与宿主兼容性的配置版本，支持升级但不支持降级。'));
        chips.push(
          `<div class="vm-badge" data-vm-tip-id="ver-row2" data-vm-tip="${verRow2Tip}"><span class="fi vm-badge-icon">&#xE946;</span><span class="vm-badge-text">${appCtx.escapeHtmlText(verLabel)}</span></div>`
        );
      }
      if (activeTagState.folder) {
        const cfgPath = vm.configPath || (appCtx.serverAdapter.isLive ? '' : `D:\\Hyper-V\\Virtual Machines\\${vm.name}.vmcx`);
        if (cfgPath) {
          const cfgTip = escapeTipAttr(appCtx.serverAdapter.isLive
            ? tf('浏览配置所在目录或复制路径（{0}）', cfgPath)
            : tf('在资源管理器中定位配置文件（{0}）', cfgPath));
          chips.push(
            `<button class="vm-badge" data-open-cfg="true" data-cfg-path="${appCtx.escapeHtmlText(cfgPath)}" data-vm-tip-id="folder" data-vm-tip="${cfgTip}"><span class="fi fi-fluent vm-badge-icon">&#xF6B0;</span><span class="vm-badge-text">${t('配置目录')}</span></button>`
          );
        }
      }
      badgeRow2.innerHTML = chips.join('');

      badgeRow2.querySelectorAll('[data-open-os-picker]').forEach((btn) => {
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          appCtx.hideVmBadgeTooltip();
          toggleOsPickerFlyout();
        });
      });
      badgeRow2.querySelectorAll('[data-copy-guid]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const val = btn.getAttribute('data-copy-guid') || '';
          if (val) {
            navigator.clipboard?.writeText(val).catch(() => {});
            appCtx.showNotice(tf('已复制“{0}”的 GUID', vm.name));
          }
        });
      });
      badgeRow2.querySelectorAll('[data-toggle-fw]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (appCtx.serverAdapter.isLive) {
            appCtx.showNotice(t('虚拟机创建后不能更改代数'), 'info');
            return;
          }
          vm.firmware = (vm.firmware || 'UEFI') === 'UEFI' ? 'MBR' : 'UEFI';
          renderDashboardSummary();
        });
      });
      badgeRow2.querySelectorAll('[data-copy-ip]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const val = btn.getAttribute('data-copy-ip') || '';
          if (val && val !== '--') {
            navigator.clipboard?.writeText(val).catch(() => {});
            appCtx.showNotice(tf('已复制 IP 地址 {0}', val));
          }
        });
      });
      badgeRow2.querySelectorAll('[data-open-cfg]').forEach((btn) => {
        btn.addEventListener('click', async () => {
          const pathVal = btn.getAttribute('data-cfg-path') || vm.configPath || '';
          if (!pathVal) return;
          navigator.clipboard?.writeText(pathVal).catch(() => {});
          if (appCtx.serverAdapter.isLive) {
            const sepIdx = Math.max(pathVal.lastIndexOf('\\'), pathVal.lastIndexOf('/'));
            const dirPath = sepIdx > 0 ? pathVal.slice(0, sepIdx) : pathVal;
            await openHostFsPicker({
              client: appCtx.serverAdapter.client,
              title: tf('配置文件目录（{0}）', vm.name),
              mode: 'file',
              initialPath: dirPath
            });
            return;
          }
          appCtx.showNotice(tf('已在文件资源管理器中定位“{0}”', pathVal));
        });
      });
    }

    const matrixOs = document.getElementById('vmMatrixOs');
    const matrixSpec = document.getElementById('vmMatrixSpec');
    const matrixIp = document.getElementById('vmMatrixIp');
    if (matrixOs) matrixOs.textContent = vm.osText;
    if (matrixSpec) matrixSpec.textContent = tf('{0} 核 / {1} GB', vm.cores, vm.memoryGb);
    if (matrixIp) matrixIp.textContent = ipVal;
    if (appCtx.activeVmTipTarget && appCtx.activeVmTipTarget.isConnected) {
      appCtx.syncVmBadgeTooltip(appCtx.activeVmTipTarget);
    } else if (appCtx.activeVmTipId) {
      const nextTarget = appCtx.winEl.querySelector?.(`[data-vm-tip-id="${appCtx.activeVmTipId}"]`);
      if (nextTarget) {
        appCtx.syncVmBadgeTooltip(nextTarget);
      } else {
        appCtx.hideVmBadgeTooltip();
      }
    } else if (appCtx.activeVmTipTarget) {
      appCtx.hideVmBadgeTooltip();
    }
  }

  function closeOsPickerFlyout() {
    const flyout = document.getElementById('osPickerFlyout');
    if (flyout) flyout.hidden = true;
  }

  function renderOsPickerGrid(query = '') {
    const grid = document.getElementById('osPickerGrid');
    if (!grid) return;
    const vm = appCtx.getVm();
    const currentOs = (vm.osText || 'Windows').toLowerCase();
    const q = query.trim().toLowerCase();
    const list = q ? OS_TYPES.filter((name) => name.toLowerCase().includes(q)) : OS_TYPES;

    if (list.length === 0) {
      grid.innerHTML = `<div class="os-picker-empty">${t('未找到匹配的系统')}</div>`;
      return;
    }

    grid.innerHTML = list
      .map((name) => {
        const selected = name.toLowerCase() === currentOs ? ' selected' : '';
        const safeName = appCtx.escapeHtmlText(name);
        return `<button type="button" class="os-picker-item${selected}" data-pick-os="${safeName}" title="${safeName}">
          <img class="os-picker-item-img" src="/ui-design/os/${encodeURIComponent(name)}.svg" alt="" />
          <span class="os-picker-item-label">${safeName}</span>
        </button>`;
      })
      .join('');

    grid.querySelectorAll('[data-pick-os]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const picked = btn.getAttribute('data-pick-os');
        if (!picked) return;
        const curVm = appCtx.getVm();
        if (!curVm || curVm._empty) return;
        closeOsPickerFlyout();
        const prevOsText = curVm.osText;
        const prevOsImage = curVm.osImage;
        curVm.osText = picked;
        curVm.osImage = `/ui-design/os/${picked}.svg`;
        renderDashboardSummary();
        if (appCtx.serverAdapter.isLive) {
          appCtx.serverAdapter
            .setVmOsType(curVm.id, picked)
            .catch((err) => {
              curVm.osText = prevOsText;
              curVm.osImage = prevOsImage;
              renderDashboardSummary();
              appCtx.showNotice({ summary: tf('无法更改“{0}”的系统图标', vm.name), detail: err?.message }, 'error');
            });
        }
      });
    });
  }

  function toggleOsPickerFlyout() {
    const flyout = document.getElementById('osPickerFlyout');
    const search = /** @type {HTMLInputElement | null} */ (document.getElementById('osPickerSearch'));
    if (!flyout) return;
    const willOpen = flyout.hidden;
    if (!willOpen) {
      closeOsPickerFlyout();
      return;
    }
    if (!flyout.dataset.bound) {
      flyout.dataset.bound = '1';
      flyout.addEventListener('click', (e) => e.stopPropagation());
      search?.addEventListener('input', () => renderOsPickerGrid(search.value));
      search?.addEventListener('keydown', (e) => {
        if (e.key === 'Escape') closeOsPickerFlyout();
      });
      document.addEventListener('click', closeOsPickerFlyout);
    }
    if (search) search.value = '';
    renderOsPickerGrid('');
    flyout.hidden = false;
    search?.focus();
  }

  // 3. Render PageTabs (VmDashboardView.Settings.cs lines 24-25 + VmTabs.cs)
  function ensureSelectedTabVisible(bar) {
    const selBtn = bar.querySelector('.vm-tab-btn.selected');
    if (!selBtn || bar.clientWidth <= 0) return;
    const left = selBtn.offsetLeft;
    const right = left + selBtn.offsetWidth;
    if (left < bar.scrollLeft || selBtn.offsetWidth > bar.clientWidth) {
      bar.scrollLeft = left;
    } else if (right > bar.scrollLeft + bar.clientWidth) {
      bar.scrollLeft = right - bar.clientWidth;
    }
  }

  function getLocalizedLabel(item) {
    if (isEnglish()) {
      if (appCtx.state.enShort && item.titleEnShort) return item.titleEnShort;
      return item.titleEn || t(item.title);
    }
    return item.title;
  }

  function renderPageTabs() {
    const bar = document.getElementById('vmPageTabsBar');
    if (!bar) return;
    const prevScroll = bar.scrollLeft;
    const existingTrailing = document.getElementById('vmPageTabsTrailing');

    const tabs = [...PAGE_TABS];
    if (appCtx.state.tailOrder === 'advanced-first') {
      const spIdx = tabs.findIndex((t) => t.key === 'checkpoints');
      const adIdx = tabs.findIndex((t) => t.key === 'advanced');
      if (spIdx !== -1 && adIdx !== -1 && spIdx < adIdx) {
        [tabs[spIdx], tabs[adIdx]] = [tabs[adIdx], tabs[spIdx]];
      }
    }
    bar.innerHTML = tabs.map((tab) => {
      const selected = tab.key === appCtx.state.activeTabKey;
      const iconHtml = tab.glyph
        ? `<span class="fi ${tab.fluent ? 'fi-fluent' : ''}" style="font-size:16px;${tab.rotate ? `transform:rotate(${tab.rotate}deg);` : ''}">${tab.glyph}</span>`
        : '';
      return `
        <button class="vm-tab-btn ${selected ? 'selected' : ''}" data-page-tab="${appCtx.escapeHtmlText(tab.key)}">
          ${iconHtml}
          <span>${appCtx.escapeHtmlText(getLocalizedLabel(tab))}</span>
        </button>
      `;
    }).join('');
    const trailingHost = appCtx.ensurePageTabsTrailingHost(bar);
    if (existingTrailing && trailingHost && existingTrailing.parentElement !== trailingHost) {
      trailingHost.appendChild(existingTrailing);
    }
    bar.scrollLeft = prevScroll;
    requestAnimationFrame(() => ensureSelectedTabVisible(bar));

    if (!bar.dataset.wheelBound) {
      bar.dataset.wheelBound = 'true';
      bar.setAttribute('role', 'tablist');
      bar.addEventListener(
        'wheel',
        (e) => {
          if (bar.scrollWidth <= bar.clientWidth) return;
          if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
            e.preventDefault();
            bar.scrollLeft += (e.deltaY / 100) * 80;
          }
        },
        { passive: false }
      );
      bar.addEventListener('keydown', (e) => {
        const btns = Array.from(bar.querySelectorAll('[data-page-tab]'));
        if (!btns.length) return;
        const curIdx = btns.findIndex((b) => b === document.activeElement || b.classList.contains('selected'));
        let nextIdx = -1;
        if (e.key === 'ArrowRight') nextIdx = (curIdx + 1) % btns.length;
        else if (e.key === 'ArrowLeft') nextIdx = (curIdx - 1 + btns.length) % btns.length;
        else if (e.key === 'Home') nextIdx = 0;
        else if (e.key === 'End') nextIdx = btns.length - 1;
        if (nextIdx >= 0 && btns[nextIdx]) {
          e.preventDefault();
          appCtx.state.activeTabKey = btns[nextIdx].getAttribute('data-page-tab');
          renderPageTabs();
          appCtx.renderActiveWorkspace();
          (/** @type {HTMLElement} */ (bar.querySelector(`[data-page-tab="${appCtx.state.activeTabKey}"]`)))?.focus();
        }
      });
    }

    bar.querySelectorAll('[data-page-tab]').forEach((btn) => {
      btn.setAttribute('role', 'tab');
      btn.setAttribute('aria-selected', String(btn.classList.contains('selected')));
      btn.addEventListener('click', () => {
        appCtx.state.activeTabKey = btn.getAttribute('data-page-tab');
        renderPageTabs();
        appCtx.renderActiveWorkspace();
      });
    });
  }

  // Offscreen canvas for VmMiddleText.Fit() (VmMetricCard.cs lines 76-99)
  const measureCanvas = document.createElement('canvas');

  const measureCtx = measureCanvas.getContext('2d');

  function measureTextPx(str, fontSize = 14) {
    if (!measureCtx) return str.length * fontSize;
    measureCtx.font = `${fontSize <= 12 ? 500 : 400} ${fontSize}px 'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei UI', sans-serif`;
    return measureCtx.measureText(str).width;
  }

  function fitMiddleText(el, fontSize = 14) {
    const fullText = el.getAttribute('data-full-text') ?? el.textContent.trim();
    if (!el.hasAttribute('data-full-text')) el.setAttribute('data-full-text', fullText);
    const availW = el.clientWidth;
    if (availW <= 4) {
      el.textContent = '';
      return;
    }
    if (measureTextPx(fullText, fontSize) <= availW) {
      el.textContent = fullText;
      return;
    }
    const chars = Array.from(fullText);
    function shorten(count) {
      const left = Math.floor((count + 1) / 2);
      const right = Math.floor(count / 2);
      return (
        (left === 0 ? '' : chars.slice(0, left).join('')) +
        '…' +
        (right === 0 ? '' : chars.slice(chars.length - right).join(''))
      );
    }
    let lo = 0;
    let hi = Math.max(0, chars.length - 1);
    while (lo < hi) {
      const mid = Math.floor((lo + hi + 1) / 2);
      if (measureTextPx(shorten(mid), fontSize) <= availW) lo = mid;
      else hi = mid - 1;
    }
    const candidate = shorten(lo);
    el.textContent = measureTextPx(candidate, fontSize) <= availW ? candidate : '';
  }

  let lastAutoNavMode = 'compact';

  // Exact C# Responsive Layout Engine (NavigationView Auto Mode, LayoutCoreCharts, LayoutDeviceSelectors, SettingsFieldPanel, ArrangeProcessors, VmMiddleText)
  function layoutDynamicGrids() {
    // 0. MainWindow.xaml lines 20-21: NavigationView PaneDisplayMode="Auto", default closed (compact)
    const navView = document.getElementById('winuiNavView');
    if (navView && appCtx.winEl) {
      const winW = appCtx.winEl.clientWidth || 1140;
      const targetMode = winW < 820 ? 'minimal' : winW < 1080 ? 'compact-overlay' : 'expanded';
      if (targetMode !== lastAutoNavMode) {
        lastAutoNavMode = targetMode;
        navView.classList.toggle('minimal', targetMode === 'minimal');
        navView.classList.toggle('compact-overlay', targetMode === 'compact-overlay');
        navView.classList.toggle('compact', targetMode === 'compact-overlay' || targetMode === 'expanded');
        navView.classList.remove('minimal-open', 'overlay-open');
        const backdrop = document.getElementById('navDrawerBackdrop');
        if (backdrop) backdrop.hidden = true;
      }
      const vmPageGrid = document.getElementById('pageVirtualMachines');
      if (vmPageGrid) {
        vmPageGrid.classList.toggle('vm-compact-list', winW < 760);
      }
    }

    // Overview Dual-Column Narrow Adaptation
    const altHost = document.getElementById('vmOverviewAltHost');
    if (altHost) {
      const tcShell = altHost.querySelector('.tc-shell.tm-wide');
      if (tcShell) {
        const w = altHost.clientWidth || 0;
        tcShell.classList.toggle('tc-stacked', w > 0 && w < 560);
        tcShell.classList.toggle('tc-compact-rail', w >= 560 && w < 680);
      }
    }

    // Settings Narrow Adaptation
    const settingsArea = document.getElementById('vmSettingsArea');
    if (settingsArea && !settingsArea.classList.contains('no-subnav')) {
      const sw = settingsArea.clientWidth || 0;
      settingsArea.classList.toggle('settings-compact-subnav', sw > 0 && sw < 500);
    }

    // 1. VmDashboardView.Presentation.cs lines 34-55: LayoutCoreCharts()
    const resourceDetailsBox = document.getElementById('resourceDetailsBox');
    const coreCharts = document.getElementById('overviewCoreCharts');
    if (appCtx.state.overviewLayout === 'original' && resourceDetailsBox && coreCharts) {
      const { vm } = appCtx.getEffectiveOverviewTarget();
      const count = Math.max(1, vm.cores);
      const gap = 6;
      const minimumChartWidth = 104;
      const maximumColumns = 8;
      const actualW = resourceDetailsBox.clientWidth || 542;
      const limit = Math.max(
        1,
        Math.min(Math.min(maximumColumns, count), Math.floor((actualW + gap) / (minimumChartWidth + gap)))
      );
      const rows = Math.ceil(count / limit);
      const columns = Math.ceil(count / rows);
      const resourceHeight = rows * 104 + (rows - 1) * gap;
      coreCharts.style.gridTemplateColumns = `repeat(${columns}, minmax(0, 1fr))`;
      resourceDetailsBox.style.height = `${resourceHeight}px`;
      /** @type {HTMLElement | null} */
      const memChartEl = document.querySelector('#overviewMemoryChartHost .vm-usage-chart');
      if (memChartEl) {
        memChartEl.style.height = `${resourceHeight}px`;
      }
    }

    // 2. VmDashboardView.Devices.cs lines 38-48: LayoutDeviceSelectors()
    document.querySelectorAll('.device-selector-grid').forEach((grid) => {
      const w = grid.clientWidth;
      if (w > 0) {
        const cols = w < 560 ? 1 : 2;
        (/** @type {HTMLElement} */ (grid)).style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
      }
    });

    // 1b. VmDashboardView.Presentation.cs LayoutCoreCharts() on .dt-core-grid [M2-24]
    document.querySelectorAll('.dt-core-grid').forEach((grid) => {
      const count = grid.children.length;
      const actualW = grid.clientWidth;
      if (count > 0 && actualW > 0) {
        const gap = 6;
        const minW = 96;
        const maxCols = 8;
        const limit = Math.max(1, Math.min(Math.min(maxCols, count), Math.floor((actualW + gap) / (minW + gap))));
        const rows = Math.ceil(count / limit);
        const cols = Math.ceil(count / rows);
        (/** @type {HTMLElement} */ (grid)).style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
      }
    });

    // 3. SettingsFieldPanel.cs lines 9-12: Columns(double width) => width >= 210 * 2 + 16 ? 2 : 1 [M3-07]
    document.querySelectorAll('.settings-field-panel, .isa-grid-2x2').forEach((panel) => {
      const w = panel.clientWidth;
      if (w > 0) {
        const isSingle = w < 436;
        panel.classList.toggle('is-narrow-single-col', isSingle);
        if (panel.classList.contains('settings-field-panel')) {
          (/** @type {HTMLElement} */ (panel)).style.gridTemplateColumns = `repeat(${isSingle ? 1 : 2}, minmax(0, 1fr))`;
        }
      }
    });

    // 4. VmCpuAffinitySettingsView.cs ArrangeProcessors() [M3-09]
    document.querySelectorAll('.cpu-affinity-grid, .affinity-cores-grid').forEach((grid) => {
      const w = grid.clientWidth;
      const count = grid.children.length;
      if (w > 0 && count > 0) {
        let bestCols = count <= 4 ? count : Math.min(8, count);
        if (count > 4) {
          let bestScore = Infinity;
          for (let candidate = 4; candidate <= Math.min(10, count); candidate++) {
            const r = Math.ceil(count / candidate);
            const rem = (candidate - (count % candidate)) % candidate;
            const score = (2 * rem) / candidate + Math.abs(candidate / r - 1.5);
            if (score < bestScore) {
              bestScore = score;
              bestCols = candidate;
            }
          }
        }
        const cols = Math.min(bestCols, Math.max(1, Math.floor((w + 8) / 64)));
        (/** @type {HTMLElement} */ (grid)).style.gridTemplateColumns = `repeat(${cols}, minmax(64px, 1fr))`;
      }
    });

    // 5. VmMetricCard.cs lines 76-99: VmMiddleText.Fit()
    document.querySelectorAll('.vm-metric-title').forEach((el) => fitMiddleText(el));
    document.querySelectorAll('.tc-mid-fit').forEach((el) => fitMiddleText(el, 11.5));
  }

  Object.assign(appCtx, {
    buildVmOverviewScreenCardHtml,
    clearLiveVmScreenshotCache,
    ensureSelectedTabVisible,
    getLocalizedLabel,
    layoutDynamicGrids,
    renderDashboardSummary,
    renderPageTabs,
    requestLiveVmScreenshot,
    setVmScreenHoverOpen,
    setVmScreenLightboxOpen
  });
}
