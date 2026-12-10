/* App settings page, theme/color picker flyout, and window drag/resize. */
import {
  getLangPreference,
  isEnglish,
  setLangPreference,
  t,
  tk
} from '../i18n.js';

export function createAppSettings(appCtx) {
  // SettingsPage.xaml top-tabs + single-column cards
  const APP_SETTINGS_SUBNAV = [
    { key: 'appearance', get title() { return t('外观'); }, glyph: '&#xE790;' },
    { key: 'startup', get title() { return t('系统'); }, glyph: '&#xE770;' },
    { key: 'extensions', get title() { return t('扩展'); }, glyph: '&#xE74C;' },
    { key: 'diagnostics', get title() { return t('日志'); }, glyph: '&#xE9D9;' },
    { key: 'about', get title() { return t('关于'); }, glyph: '&#xE946;' }
  ];

  const APP_SETTINGS_SWATCHES = [
    [tk('蓝色'), '#4CC2FF'],
    [tk('紫色'), '#B69CFF'],
    [tk('粉色'), '#F39BC1'],
    [tk('橙色'), '#FFB36B'],
    [tk('黄色'), '#F2D66D'],
    [tk('绿色'), '#7BDCB5'],
    [tk('青色'), '#64D8E4']
  ];

  function applyThemeFromMode(mode) {
    appCtx.state.themeMode = mode;
    const prefersLight = typeof window !== 'undefined' && window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches;
    const resolved = mode === 'light' ? 'light' : mode === 'dark' ? 'dark' : prefersLight ? 'light' : 'dark';
    appCtx.winEl.setAttribute('data-theme', resolved);
    ['vmDeleteDialogBackdrop', 'vmNewGroupDialogBackdrop', 'hostFsPickerBackdrop', 'hostLedTooltip'].forEach((id) => {
      document.getElementById(id)?.setAttribute('data-theme', resolved);
    });
    appCtx.applyAccentVariables();
    if (appCtx.state.navTarget === 'settings') renderAppSettingsPage();
    if (appCtx.state.navTarget === 'host' && appCtx.hostMod) appCtx.hostMod.renderHostPage();
    if (appCtx.state.activeTabKey === 'overview') appCtx.renderOverview();
    appCtx.notifyParentHostState();
  }

  function buildAppSettingsControlsHtml() {
    const langLabels = { system: t('跟随系统'), 'zh-CN': t('简体中文'), en: 'English' };
    const langOptionsHtml = Object.entries(langLabels)
      .map(([val, label]) => {
        const sel = appCtx.state.language === val;
        return `<button type="button" class="winui-combo-item ${sel ? 'is-selected' : ''}" data-lang-val="${val}" role="option" aria-selected="${sel}"><span>${label}</span></button>`;
      })
      .join('');

    const isPreset = APP_SETTINGS_SWATCHES.some(([, hex]) => hex.toUpperCase() === appCtx.state.accentHex.toUpperCase());
    const swatchesHtml =
      APP_SETTINGS_SWATCHES.map(([name, hex]) => {
        const active = hex.toUpperCase() === appCtx.state.accentHex.toUpperCase();
        return `
        <button type="button" class="app-settings-swatch-btn ${active ? 'is-selected' : ''}" data-swatch-hex="${hex}" title="${t(name)}" aria-label="${t(name)}" style="background:${hex};">
          <span class="fi swatch-check" style="font-size:14px;color:#000;visibility:${active ? 'visible' : 'hidden'};">&#xE73E;</span>
        </button>
      `;
      }).join('') +
      `<button type="button" class="app-settings-swatch-btn ${isPreset ? 'app-settings-swatch-custom' : 'is-selected'}" id="settingsCustomColorBtn" title="${t('自定义颜色')}" aria-label="${t('自定义颜色')}" ${isPreset ? '' : `style="background:${appCtx.state.accentHex};"`}>
        <span class="fi" style="font-size:14px;color:${isPreset ? '#fff' : appCtx.getContrastOnColor(appCtx.state.accentHex)};">&#xE790;</span>
      </button>`;

    const themeLabels = { default: t('跟随系统'), light: t('浅色'), dark: t('深色') };
    const themeOptionsHtml = Object.entries(themeLabels)
      .map(([val, label]) => {
        const sel = appCtx.state.themeMode === val;
        return `<button type="button" class="winui-combo-item ${sel ? 'is-selected' : ''}" data-theme-val="${val}" role="option" aria-selected="${sel}"><span>${label}</span></button>`;
      })
      .join('');

    const themeCtrl = `
      <div class="winui-combo" id="settingsThemeCombo">
        <button type="button" class="winui-combo-trigger" id="settingsThemeTrigger" aria-haspopup="listbox" aria-expanded="false">
          <span id="settingsThemeText">${themeLabels[appCtx.state.themeMode] || t('跟随系统')}</span>
          <span class="fi winui-combo-chevron">&#xE70D;</span>
        </button>
        <div class="winui-combo-flyout" id="settingsThemeFlyout" role="listbox" hidden>${themeOptionsHtml}</div>
      </div>`;

    const langCtrl = `
      <div class="winui-combo" id="settingsLangCombo">
        <button type="button" class="winui-combo-trigger" id="settingsLangTrigger" aria-haspopup="listbox" aria-expanded="false">
          <span id="settingsLangText">${langLabels[appCtx.state.language] || t('跟随系统')}</span>
          <span class="fi winui-combo-chevron">&#xE70D;</span>
        </button>
        <div class="winui-combo-flyout" id="settingsLangFlyout" role="listbox" hidden>${langOptionsHtml}</div>
      </div>`;

    const accentToggleCtrl = `
      <div class="winui-switch ${appCtx.state.useThemeAccentForHeader ? 'on' : ''}" id="settingsAccentSwitch" role="switch" aria-checked="${appCtx.state.useThemeAccentForHeader}" tabindex="0">
        <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
      </div>`;

    const paletteInner = `
      <div class="app-settings-swatches">${swatchesHtml}</div>
      <div class="app-settings-row-ctrl">
        <div class="app-settings-accent-chip" id="settingsAccentChip">
          <span class="app-settings-accent-dot" id="settingsAccentChipDot" style="background:${appCtx.state.useThemeAccentForHeader ? appCtx.state.accentHex : 'var(--TextFillColorSecondaryBrush)'};"></span>
          <span id="settingsColorValueText" style="user-select:text;">${appCtx.state.useThemeAccentForHeader ? String(appCtx.state.accentHex || '#4CC2FF').toUpperCase() : t('中性灰')}</span>
        </div>
      </div>`;

    const switchHtml = (id, on, disabled = false, label = '') => `
      <div class="winui-switch ${on ? 'on' : ''} ${disabled ? 'disabled' : ''}" id="${id}" role="switch" ${label ? `aria-label="${label}"` : ''} aria-checked="${on}" tabindex="${disabled ? -1 : 0}">
        <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
      </div>`;

    const autoStartCtrl = `
      <div class="isa-pill-track cols-3" id="settingsAutoStartSeg" style="min-width:264px;width:fit-content;max-width:100%;grid-template-columns:repeat(3,minmax(max-content,auto));flex-shrink:0;" role="radiogroup" aria-label="${t('开机自启动')}">
        <button type="button" class="isa-pill-btn ${appCtx.state.autoStartMode === 'off' ? 'active' : ''}" data-autostart-val="off">${t('关闭')}</button>
        <button type="button" class="isa-pill-btn ${appCtx.state.autoStartMode === 'normal' ? 'active' : ''}" data-autostart-val="normal">${t('正常启动')}</button>
        <button type="button" class="isa-pill-btn ${appCtx.state.autoStartMode === 'silent' ? 'active' : ''}" data-autostart-val="silent">${t('静默启动')}</button>
      </div>`;

    const closeBehaviorCtrl = `
      <div class="isa-pill-track" id="settingsCloseBehaviorSeg" style="min-width:220px;width:fit-content;max-width:100%;grid-template-columns:repeat(2,minmax(max-content,auto));flex-shrink:0;" role="radiogroup" aria-label="${t('关闭主窗口时')}">
        <button type="button" class="isa-pill-btn ${appCtx.state.closeBehavior === 'exit' ? 'active' : ''}" data-close-val="exit">${t('退出应用')}</button>
        <button type="button" class="isa-pill-btn ${appCtx.state.closeBehavior === 'tray' ? 'active' : ''}" data-close-val="tray">${t('最小化到托盘')}</button>
      </div>`;

    const diagBtnsCtrl = `
      <div class="app-settings-row-ctrl">
        <button type="button" class="winui-btn" id="settingsExportLogsBtn">${t('导出')}</button>
        <button type="button" class="winui-btn" id="settingsOpenLogsBtn">${t('打开目录')}</button>
        <button type="button" class="winui-btn" id="settingsClearLogsBtn">${t('清空')}</button>
      </div>`;

    const githubSvg = '<svg class="about-github-svg" viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M12 2C6.477 2 2 6.484 2 12.017c0 4.425 2.865 8.18 6.839 9.504.5.092.682-.217.682-.483 0-.237-.008-.868-.013-1.703-2.782.605-3.369-1.343-3.369-1.343-.454-1.158-1.11-1.466-1.11-1.466-.908-.62.069-.608.069-.608 1.003.07 1.53 1.032 1.53 1.032.892 1.53 2.341 1.088 2.91.832.092-.647.35-1.088.636-1.338-2.22-.253-4.555-1.113-4.555-4.951 0-1.093.39-1.988 1.029-2.688-.103-.253-.446-1.272.098-2.65 0 0 .84-.27 2.75 1.026A9.564 9.564 0 0 1 12 6.844a9.59 9.59 0 0 1 2.504.337c1.909-1.296 2.747-1.027 2.747-1.027.546 1.379.202 2.398.1 2.651.64.7 1.028 1.595 1.028 2.688 0 3.848-2.339 4.695-4.566 4.943.359.309.678.92.678 1.855 0 1.338-.012 2.419-.012 2.747 0 .268.18.58.688.482A10.02 10.02 0 0 0 22 12.017C22 6.484 17.522 2 12 2Z"/></svg>';

    const aboutLinks = [
      { title: t('官网文档'), href: 'https://exhyperv.com', icon: '<span class="fi about-glass-badge-icon is-tone-blue">&#xE8A7;</span>' },
      { title: 'GitHub', href: 'https://github.com/Justsenger/ExHyperV', icon: githubSvg },
      { title: t('问题反馈'), href: 'https://github.com/Justsenger/ExHyperV/issues', icon: '<span class="fi about-glass-badge-icon is-tone-amber">&#xE71B;</span>' },
      { title: t('赞助支持'), href: 'https://afdian.com/a/saniye', icon: '<span class="fi about-glass-badge-icon is-tone-heart">&#xEB52;</span>' }
    ];

    const aboutHtml = `
      <div class="about-open-stage is-grand">
        <div class="about-open-hero is-clean">
          <div class="about-open-logo-wrap">
            <div class="about-open-logo-glow" aria-hidden="true"></div>
            <img class="about-open-logo is-grand" src="/ui-design/app-icon.webp" alt="ExHyperV" draggable="false" />
          </div>
          <div class="app-settings-about-title-row">
            <span class="app-settings-about-name is-grand">ExHyperV</span>
            <button type="button" class="app-settings-about-ver about-ver-copy" id="settingsCopyVersionBtn" title="${t('点击复制版本号')}">2.0.0-Alpha</button>
          </div>
        </div>
        <div class="about-open-panel is-w480">
          <div class="about-update-bar is-pill is-grand">
            <div class="about-update-bar-left">
              <span class="about-update-bar-title">${t('启动时自动检查更新')}</span>
              ${switchHtml('settingsAutoUpdateSwitch', appCtx.state.autoCheckUpdate)}
            </div>
            <button type="button" class="winui-btn accent about-primary-btn is-pill" id="settingsCheckUpdateBtn">
              <span class="fi" style="font-size:13px;">&#xE72C;</span>
              <span>${t('检查更新')}</span>
            </button>
          </div>
        </div>
        <div class="about-badge-glass-row">
          ${aboutLinks.map((item) => `
            <a class="about-glass-badge" href="${item.href}" target="_blank" rel="noopener noreferrer">
              ${item.icon}
              <span class="about-glass-badge-label">${item.title}</span>
            </a>`).join('')}
        </div>
      </div>`;

    return { themeCtrl, langCtrl, accentToggleCtrl, paletteInner, switchHtml, autoStartCtrl, closeBehaviorCtrl, diagBtnsCtrl, aboutHtml };
  }

  function renderAppSettingsPage() {
    const root = document.getElementById('pageSettings');
    if (!root) return;

    const prevScroll = root.querySelector('.app-settings-body')?.scrollTop || 0;
    const c = buildAppSettingsControlsHtml();

    const rowCard = (title, desc, ctrl, extraClass = '', idAttr = '', disabledReason = '') => `
      <div class="isa-card uniform-1row ${extraClass}" ${idAttr ? `id="${idAttr}"` : ''}>
        <div class="isa-card-row">
          ${appCtx.renderSettingLabelHtml(title, desc, disabledReason)}
          ${ctrl}
        </div>
      </div>`;

    if (!APP_SETTINGS_SUBNAV.some((s) => s.key === appCtx.state.appSettingsSub)) {
      appCtx.state.appSettingsSub = 'appearance';
    }
    const navItemsHtml = APP_SETTINGS_SUBNAV.map(
      (s) => `
        <button type="button" class="subnav-btn ${appCtx.state.appSettingsSub === s.key ? 'selected' : ''}" data-app-sub="${s.key}">
          <span class="fi subnav-icon">${s.glyph}</span>
          <span>${s.title}</span>
        </button>`
    ).join('');

    let bodyHtml = '';
    if (appCtx.state.appSettingsSub === 'appearance') {
      bodyHtml = `
        ${rowCard(t('显示语言'), t('更改界面显示语言，切换后立即生效'), c.langCtrl)}
        ${rowCard(t('应用主题'), t('选择界面的深色或浅色外观，或跟随系统设置'), c.themeCtrl)}
        <div class="isa-card">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(t('主题色'), t('展开的监控卡片使用主题色，关闭后使用灰色'))}
            ${c.accentToggleCtrl}
          </div>
          <div class="isa-card-row app-settings-palette-inline ${appCtx.state.useThemeAccentForHeader ? '' : 'is-disabled'}" id="settingsPaletteRow">
            ${c.paletteInner}
          </div>
        </div>`;
    } else if (appCtx.state.appSettingsSub === 'startup') {
      bodyHtml = `
        ${rowCard(t('开机自启动'), t('登录 Windows 时自动启动 ExHyperV，可选择显示主窗口或静默进入托盘。Windows 可能会请求管理员授权。'), c.autoStartCtrl)}
        ${rowCard(t('关闭主窗口时'), t('选择关闭主窗口后直接退出应用，或最小化到系统托盘继续运行'), c.closeBehaviorCtrl)}`;
    } else if (appCtx.state.appSettingsSub === 'extensions') {
      const extension = appCtx.serverAdapter.isLive
        ? appCtx.serverAdapter.client.serverInfo?.extensionSummary?.find(item => item.backendId === 'External')
        : null;
      const demo = appCtx.serverAdapter.state.mode === 'demo';
      const rawHost = extension?.host?.rawCode;
      const serviceStatus = demo
        ? t('未连接')
        : !appCtx.serverAdapter.isLive
          ? t('未连接')
          : rawHost === 6
            ? t('已就绪')
            : rawHost === 5
              ? t('版本不兼容')
              : rawHost === 3
                ? t('访问被拒绝')
                : t('未连接');
      const statusRow = (label, value) => `<div class="isa-card-row">
        <span class="setting-label-title">${label}</span><span class="app-settings-ext-status-val">${value}</span>
      </div>`;
      bodyHtml = `
        ${rowCard(t('显示功能'), t('在控制台与设置等界面中显示极致会话等扩展功能入口，关闭后将隐藏对应入口，可随时再次开启'), c.switchHtml('settingsShowExtensionsSwitch', appCtx.state.showExtensionEntries, false, t('显示功能')))}
        <section class="isa-card" aria-label="${t('扩展服务状态')}">
          ${statusRow(t('扩展服务'), serviceStatus)}
        </section>`;
    } else if (appCtx.state.appSettingsSub === 'diagnostics') {
      bodyHtml = `
        ${rowCard(t('运行日志'), t('在本地记录操作日志与异常信息，滚动日志最多占用 12 MiB'), c.switchHtml('settingsLoggingSwitch', appCtx.state.loggingEnabled))}
        ${rowCard(t('详细日志'), t('额外记录常规监控采样，用于排查性能或采样异常'), c.switchHtml('settingsVerboseSwitch', appCtx.state.verboseDiagnostics, !appCtx.state.loggingEnabled), appCtx.state.loggingEnabled ? '' : 'is-disabled', 'settingsVerboseRow', appCtx.state.loggingEnabled ? '' : t('需要先开启“运行日志”'))}
        ${rowCard(t('日志管理'), t('可以打开日志目录、导出脱敏的 ZIP 诊断包，或清空已保留的运行日志'), c.diagBtnsCtrl)}
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(t('配置与数据目录'), t('打开保存当前用户 ExHyperV 配置和数据的目录'))}
            <div class="app-settings-row-ctrl">
              <span class="app-settings-about-kv-val" title="%LocalAppData%\\ExHyperV" style="user-select:text;">%LocalAppData%\\ExHyperV</span>
              <button type="button" class="winui-btn" id="settingsOpenDataDirBtn">${t('打开目录')}</button>
            </div>
          </div>
        </div>`;
    } else {
      bodyHtml = c.aboutHtml;
    }

    root.innerHTML = `
      <div class="app-settings-shell">
        <div class="app-settings-nav-pane">
          <div class="settings-subnav">${navItemsHtml}</div>
        </div>
        <div class="app-settings-body">
          <div class="app-settings-stack">${bodyHtml}</div>
        </div>
      </div>`;

    root.querySelectorAll('[data-app-sub]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextSub = btn.getAttribute('data-app-sub') || 'appearance';
        const changed = appCtx.state.appSettingsSub !== nextSub;
        appCtx.state.appSettingsSub = nextSub;
        renderAppSettingsPage();
        if (changed) {
          const nextScroller = root.querySelector('.app-settings-body');
          if (nextScroller) nextScroller.scrollTop = 0;
        }
      });
    });

    const scroller = root.querySelector('.app-settings-body');
    if (scroller) scroller.scrollTop = prevScroll;

    bindAppSettingsEvents(root);
  }

  function bindAppSettingsEvents(root) {
    const themeCombo = root.querySelector('#settingsThemeCombo');
    const themeTrigger = root.querySelector('#settingsThemeTrigger');
    const themeFlyout = root.querySelector('#settingsThemeFlyout');
    const langCombo = root.querySelector('#settingsLangCombo');
    const langTrigger = root.querySelector('#settingsLangTrigger');
    const langFlyout = root.querySelector('#settingsLangFlyout');

    themeTrigger?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!themeFlyout || !themeCombo) return;
      if (langFlyout && langCombo && langTrigger) {
        langFlyout.hidden = true;
        langCombo.classList.remove('is-open');
        langTrigger.setAttribute('aria-expanded', 'false');
      }
      const willOpen = themeFlyout.hidden;
      themeFlyout.hidden = !willOpen;
      themeCombo.classList.toggle('is-open', willOpen);
      themeTrigger.setAttribute('aria-expanded', String(willOpen));
    });
    root.querySelectorAll('#settingsThemeFlyout [data-theme-val]').forEach((item) => {
      item.addEventListener('click', () => {
        const next = item.getAttribute('data-theme-val') || 'dark';
        if (themeFlyout && themeCombo && themeTrigger) {
          themeFlyout.hidden = true;
          themeCombo.classList.remove('is-open');
          themeTrigger.setAttribute('aria-expanded', 'false');
        }
        applyThemeFromMode(next);
      });
    });

    langTrigger?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!langFlyout || !langCombo) return;
      if (themeFlyout && themeCombo && themeTrigger) {
        themeFlyout.hidden = true;
        themeCombo.classList.remove('is-open');
        themeTrigger.setAttribute('aria-expanded', 'false');
      }
      const willOpen = langFlyout.hidden;
      langFlyout.hidden = !willOpen;
      langCombo.classList.toggle('is-open', willOpen);
      langTrigger.setAttribute('aria-expanded', String(willOpen));
    });
    root.querySelectorAll('#settingsLangFlyout [data-lang-val]').forEach((item) => {
      item.addEventListener('click', () => {
        const next = item.getAttribute('data-lang-val') || 'system';
        if (langFlyout && langCombo && langTrigger) {
          langFlyout.hidden = true;
          langCombo.classList.remove('is-open');
          langTrigger.setAttribute('aria-expanded', 'false');
        }
        if (appCtx.state.language === next) return;
        const res = setLangPreference(next);
        appCtx.state.language = getLangPreference();
        appCtx.state.uiLang = isEnglish() ? 'en' : 'zh';
        if (!res.changed) appCtx.rerenderForLanguageChange();
      });
    });

    root.querySelectorAll('#settingsAutoStartSeg [data-autostart-val]').forEach((btn) => {
      btn.addEventListener('click', () => {
        appCtx.state.autoStartMode = btn.getAttribute('data-autostart-val') || 'off';
        renderAppSettingsPage();
      });
    });

    root.querySelectorAll('#settingsCloseBehaviorSeg [data-close-val]').forEach((btn) => {
      btn.addEventListener('click', () => {
        appCtx.state.closeBehavior = btn.getAttribute('data-close-val') || 'exit';
        renderAppSettingsPage();
      });
    });

    const accentSwEl = root.querySelector('#settingsAccentSwitch');
    if (accentSwEl) {
      const toggleAccent = () => {
        appCtx.state.useThemeAccentForHeader = !appCtx.state.useThemeAccentForHeader;
        appCtx.applyAccentVariables();
        renderAppSettingsPage();
        if (appCtx.state.activeTabKey === 'overview') appCtx.renderOverview();
      };
      accentSwEl.addEventListener('click', toggleAccent);
      accentSwEl.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') {
          e.preventDefault();
          toggleAccent();
        }
      });
    }

    root.querySelectorAll('[data-swatch-hex]').forEach((btn) => {
      btn.addEventListener('click', () => {
        appCtx.state.accentHex = btn.getAttribute('data-swatch-hex') || '#4CC2FF';
        appCtx.applyAccentVariables();
        renderAppSettingsPage();
        if (appCtx.state.activeTabKey === 'overview') appCtx.renderOverview();
      });
    });

    root.querySelector('#settingsCustomColorBtn')?.addEventListener('click', (e) => {
      e.stopPropagation();
      const flyout = document.getElementById('settingsColorFlyout');
      if (!flyout) return;
      const willOpen = flyout.hidden;
      if (willOpen) {
        openColorPickerFlyout(e.currentTarget);
      } else {
        flyout.hidden = true;
      }
    });

    const bindToggle = (id, getVal, setVal) => {
      const el = root.querySelector(`#${id}`);
      if (!el) return;
      const toggle = () => {
        if (el.classList.contains('disabled')) return;
        setVal(!getVal());
        renderAppSettingsPage();
      };
      el.addEventListener('click', toggle);
      el.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') {
          e.preventDefault();
          toggle();
        }
      });
    };

    bindToggle('settingsShowExtensionsSwitch', () => appCtx.state.showExtensionEntries, (v) => {
      appCtx.state.showExtensionEntries = v;
      appCtx.renderPageTabs();
      if (appCtx.state.activeTabKey === 'devices' || appCtx.state.activeTabKey === 'advanced') appCtx.renderActiveWorkspace();
      try { localStorage.setItem('exhyperv.extensions.showEntries', v ? '1' : '0'); } catch {}
      if (!v) {
        if (appCtx.state.defaultConsoleMode === 'External') {
          appCtx.state.defaultConsoleMode = 'RdpBasic';
          try { localStorage.setItem('exhyperv.console.defaultBackend', 'RdpBasic'); } catch {}
        }
        if (appCtx.state.vmConsolePrefs && typeof appCtx.state.vmConsolePrefs === 'object') {
          let changed = false;
          Object.keys(appCtx.state.vmConsolePrefs).forEach((vmId) => {
            if (appCtx.state.vmConsolePrefs[vmId]?.defaultConsoleMode === 'External') {
              appCtx.state.vmConsolePrefs[vmId] = { ...appCtx.state.vmConsolePrefs[vmId], defaultConsoleMode: 'RdpBasic' };
              changed = true;
            }
          });
          if (changed) appCtx.persistVmConsolePrefs();
        }
      }
      appCtx.consoleCtrl?.syncVmState?.();
    });
    bindToggle('settingsAutoUpdateSwitch', () => appCtx.state.autoCheckUpdate, (v) => { appCtx.state.autoCheckUpdate = v; });
    bindToggle('settingsLoggingSwitch', () => appCtx.state.loggingEnabled, (v) => {
      appCtx.state.loggingEnabled = v;
      if (!v) appCtx.state.verboseDiagnostics = false;
    });
    bindToggle('settingsVerboseSwitch', () => appCtx.state.verboseDiagnostics, (v) => { appCtx.state.verboseDiagnostics = v; });

    root.querySelector('#settingsExportLogsBtn')?.addEventListener('click', () => {
      if (appCtx.serverAdapter.isLive) {
        appCtx.showNotice(t('当前远程连接模式暂不支持直接导出本地诊断包，请在宿主机桌面端操作'), 'info');
        return;
      }
      appCtx.showNotice(t('诊断包已保存'), 'success');
    });
    root.querySelector('#settingsOpenLogsBtn')?.addEventListener('click', () => {
      if (appCtx.serverAdapter.isLive) {
        appCtx.showNotice(t('浏览器端无法直接打开宿主机本地目录，请在宿主机桌面端操作'), 'info');
        return;
      }
      appCtx.showNotice(t('已打开日志目录 %LocalAppData%\\ExHyperV\\Logs'), 'success');
    });
    root.querySelector('#settingsOpenDataDirBtn')?.addEventListener('click', () => {
      if (appCtx.serverAdapter.isLive) {
        appCtx.showNotice(t('浏览器端无法直接打开宿主机本地目录，请在宿主机桌面端操作'), 'info');
        return;
      }
      appCtx.showNotice(t('已打开配置目录 %LocalAppData%\\ExHyperV'), 'success');
    });
    root.querySelector('#settingsCheckUpdateBtn')?.addEventListener('click', () => {
      appCtx.showNotice(t('当前版本为 2.0.0-Alpha，暂无更新的稳定版本'), 'success');
    });
    root.querySelector('#settingsCopyVersionBtn')?.addEventListener('click', async () => {
      try {
        await navigator.clipboard?.writeText('ExHyperV 2.0.0-Alpha');
      } catch {}
      appCtx.showNotice(t('已复制版本信息'), 'success');
    });
    root.querySelector('#settingsClearLogsBtn')?.addEventListener('click', () => {
      const modal = document.getElementById('settingsClearLogsModal');
      if (modal) modal.hidden = false;
    });
  }

  const clearLogsModal = document.getElementById('settingsClearLogsModal');

  const closeClearLogsModal = () => {
    if (clearLogsModal) clearLogsModal.hidden = true;
  };

  const cpFlyout = document.getElementById('settingsColorFlyout');

  const cpSv = document.getElementById('settingsCpSv');

  const cpThumb = document.getElementById('settingsCpThumb');

  const cpHue = /** @type {HTMLInputElement | null} */ (document.getElementById('settingsCpHue'));

  const cpPreview = document.getElementById('settingsCpPreview');

  const cpHexInput = /** @type {HTMLInputElement | null} */ (document.getElementById('settingsCpHexInput'));

  let cpH = 200;

  let cpS = 0.7;

  let cpV = 1.0;

  const hexToHsv = (hex) => {
    const m = /^#?([0-9a-f]{6})$/i.exec(String(hex || '').trim());
    if (!m) return [200, 0.7, 1];
    const n = parseInt(m[1], 16);
    const r = ((n >> 16) & 255) / 255;
    const g = ((n >> 8) & 255) / 255;
    const b = (n & 255) / 255;
    const max = Math.max(r, g, b);
    const min = Math.min(r, g, b);
    const d = max - min;
    let h = 0;
    if (d !== 0) {
      if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) * 60;
      else if (max === g) h = ((b - r) / d + 2) * 60;
      else h = ((r - g) / d + 4) * 60;
    }
    return [Math.round(h), max === 0 ? 0 : d / max, max];
  };

  const hsvToHex = (h, s, v) => {
    const c = v * s;
    const x = c * (1 - Math.abs(((h / 60) % 2) - 1));
    const m = v - c;
    let r = 0, g = 0, b = 0;
    if (h < 60) [r, g, b] = [c, x, 0];
    else if (h < 120) [r, g, b] = [x, c, 0];
    else if (h < 180) [r, g, b] = [0, c, x];
    else if (h < 240) [r, g, b] = [0, x, c];
    else if (h < 300) [r, g, b] = [x, 0, c];
    else [r, g, b] = [c, 0, x];
    const toByte = (u) => Math.round((u + m) * 255).toString(16).padStart(2, '0').toUpperCase();
    return `#${toByte(r)}${toByte(g)}${toByte(b)}`;
  };

  const syncColorPickerUi = (updateHexField = true) => {
    const hex = hsvToHex(cpH, cpS, cpV);
    if (cpSv) cpSv.style.backgroundColor = `hsl(${cpH}, 100%, 50%)`;
    if (cpThumb) {
      cpThumb.style.left = `${cpS * 100}%`;
      cpThumb.style.top = `${(1 - cpV) * 100}%`;
    }
    if (cpHue) cpHue.value = String(cpH);
    if (cpPreview) cpPreview.style.background = hex;
    if (updateHexField && cpHexInput) cpHexInput.value = hex;
  };

  function openColorPickerFlyout(anchorEl) {
    if (!cpFlyout || !anchorEl) return;
    [cpH, cpS, cpV] = hexToHsv(appCtx.state.accentHex);
    syncColorPickerUi(true);
    cpFlyout.hidden = false;
    const winRect = appCtx.winEl.getBoundingClientRect();
    const btnRect = anchorEl.getBoundingClientRect();
    const flyW = cpFlyout.offsetWidth || 264;
    const flyH = cpFlyout.offsetHeight || 290;
    const left = Math.max(12, Math.min(winRect.width - flyW - 12, btnRect.left - winRect.left - 8));
    const spaceBelow = winRect.bottom - btnRect.bottom;
    const top = spaceBelow >= flyH + 16
      ? btnRect.bottom - winRect.top + 8
      : Math.max(12, btnRect.top - winRect.top - flyH - 8);
    cpFlyout.style.left = `${left}px`;
    cpFlyout.style.top = `${top}px`;
  }

  // Window Dragging, Maximize/Restore, and Edge/Corner Resizing
  let winOffsetX = 0;

  let winOffsetY = 0;

  let isDraggingWin = false;

  let dragStartX = 0;

  let dragStartY = 0;

  const titleBar = document.getElementById('winuiTitleBar');

  const maxBtn = document.getElementById('winMaximizeBtn');

  const maxIcon = document.getElementById('winMaximizeIcon');

  function toggleMaximize() {
    const isMax = appCtx.winEl.classList.toggle('maximized');
    if (maxIcon) maxIcon.innerHTML = isMax ? '&#xE923;' : '&#xE922;';
    document.body.style.overflow = isMax ? 'hidden' : '';
    requestAnimationFrame(() => {
      appCtx.layoutDynamicGrids();
      const bar = document.getElementById('vmPageTabsBar');
      if (bar) appCtx.ensureSelectedTabVisible(bar);
    });
  }

  // 8-Way Window Resizing (Top / Bottom / Left / Right / 4 Corners)
  // dirX: -1 (left), 0 (none), 1 (right)
  // dirY: -1 (top),  0 (none), 1 (bottom)
  function bindResize(handleId, dirX, dirY) {
    const handle = document.getElementById(handleId);
    if (!handle) return;
    let resizing = false;
    let startX = 0;
    let startY = 0;
    let startW = 0;
    let startH = 0;
    let startOffX = 0;
    let startOffY = 0;

    handle.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || appCtx.winEl.classList.contains('maximized')) return;
      e.preventDefault();
      e.stopPropagation();
      resizing = true;
      startX = e.clientX;
      startY = e.clientY;
      const rect = appCtx.winEl.getBoundingClientRect();
      startW = rect.width;
      startH = rect.height;
      startOffX = winOffsetX;
      startOffY = winOffsetY;
      handle.setPointerCapture(e.pointerId);
    });

    handle.addEventListener('pointermove', (e) => {
      if (!resizing) return;
      if (dirX !== 0) {
        const rawW = startW + dirX * (e.clientX - startX);
        const nextW = Math.max(520, Math.min(2400, rawW));
        const deltaW = nextW - startW;
        appCtx.winEl.style.maxWidth = 'none';
        appCtx.winEl.style.width = `${nextW}px`;
        // Parent is horizontally centered (align-items: center), so shift by half deltaW to anchor opposite edge
        winOffsetX = startOffX + (dirX * deltaW) / 2;
      }
      if (dirY !== 0) {
        const rawH = startH + dirY * (e.clientY - startY);
        const nextH = Math.max(400, Math.min(2000, rawH));
        const deltaH = nextH - startH;
        appCtx.winEl.style.height = `${nextH}px`;
        // Parent is top-aligned in column flex, so resizing from top shifts Y by -deltaH to anchor bottom edge
        if (dirY === -1) {
          winOffsetY = startOffY - deltaH;
        }
      }
      appCtx.winEl.style.transform = `translate3d(${winOffsetX}px, ${winOffsetY}px, 0)`;
      appCtx.layoutDynamicGrids();
      const bar = document.getElementById('vmPageTabsBar');
      if (bar) appCtx.ensureSelectedTabVisible(bar);
    });

    handle.addEventListener('pointerup', (e) => {
      if (!resizing) return;
      resizing = false;
      handle.releasePointerCapture(e.pointerId);
    });
  }

  Object.assign(appCtx, {
    applyThemeFromMode,
    renderAppSettingsPage
  });

  function mount() {
    document.getElementById('settingsClearLogsCancelBtn')?.addEventListener('click', closeClearLogsModal);

    clearLogsModal?.addEventListener('click', (e) => {
      if (e.target === clearLogsModal) closeClearLogsModal();
    });

    document.getElementById('settingsClearLogsConfirmBtn')?.addEventListener('click', () => {
      closeClearLogsModal();
      if (appCtx.serverAdapter.isLive) {
        appCtx.showNotice(t('当前远程连接模式暂不支持清空宿主机运行日志，请在宿主机桌面端操作'), 'info');
        return;
      }
      appCtx.showNotice(t('运行日志已清空'), 'success');
    });

    if (cpSv) {
      let draggingSv = false;
      const pickSv = (e) => {
        const rect = cpSv.getBoundingClientRect();
        if (!rect.width || !rect.height) return;
        cpS = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
        cpV = Math.max(0, Math.min(1, 1 - (e.clientY - rect.top) / rect.height));
        syncColorPickerUi(true);
      };
      cpSv.addEventListener('pointerdown', (e) => {
        draggingSv = true;
        cpSv.setPointerCapture(e.pointerId);
        pickSv(e);
      });
      cpSv.addEventListener('pointermove', (e) => {
        if (draggingSv) pickSv(e);
      });
      cpSv.addEventListener('pointerup', (e) => {
        if (!draggingSv) return;
        draggingSv = false;
        cpSv.releasePointerCapture(e.pointerId);
      });
    }

    cpHue?.addEventListener('input', (e) => {
      cpH = Number((/** @type {HTMLInputElement} */ (e.target)).value) || 0;
      syncColorPickerUi(true);
    });

    cpHexInput?.addEventListener('input', (e) => {
      const val = String((/** @type {HTMLInputElement} */ (e.target)).value || '').trim();
      if (/^#[0-9a-f]{6}$/i.test(val)) {
        [cpH, cpS, cpV] = hexToHsv(val);
        syncColorPickerUi(false);
      }
    });

    document.getElementById('settingsCpCancelBtn')?.addEventListener('click', () => {
      if (cpFlyout) cpFlyout.hidden = true;
    });

    document.getElementById('settingsCpApplyBtn')?.addEventListener('click', () => {
      const hex = hsvToHex(cpH, cpS, cpV);
      if (cpFlyout) cpFlyout.hidden = true;
      appCtx.state.accentHex = hex;
      appCtx.applyAccentVariables();
      renderAppSettingsPage();
      if (appCtx.state.activeTabKey === 'overview') appCtx.renderOverview();
    });

    appCtx.winEl.addEventListener('click', (e) => {
      const themeCombo = document.getElementById('settingsThemeCombo');
      const themeTrigger = document.getElementById('settingsThemeTrigger');
      const themeFlyout = document.getElementById('settingsThemeFlyout');
      if (themeFlyout && !themeFlyout.hidden && !e.target.closest('#settingsThemeCombo')) {
        themeFlyout.hidden = true;
        themeCombo?.classList.remove('is-open');
        themeTrigger?.setAttribute('aria-expanded', 'false');
      }
      const langCombo = document.getElementById('settingsLangCombo');
      const langTrigger = document.getElementById('settingsLangTrigger');
      const langFlyout = document.getElementById('settingsLangFlyout');
      if (langFlyout && !langFlyout.hidden && !e.target.closest('#settingsLangCombo')) {
        langFlyout.hidden = true;
        langCombo?.classList.remove('is-open');
        langTrigger?.setAttribute('aria-expanded', 'false');
      }
      if (cpFlyout && !cpFlyout.hidden && !e.target.closest('#settingsColorFlyout') && !e.target.closest('#settingsCustomColorBtn')) {
        cpFlyout.hidden = true;
      }
    });

    renderAppSettingsPage();

    // Global click handler for SettingInfoButton Flyout & PowerFlyout dismissal
    appCtx.winEl.addEventListener('click', (e) => {
      const infoBtn = e.target.closest('[data-info-desc]');
      const flyout = document.getElementById('settingInfoFlyout');
      if (infoBtn && flyout) {
        e.stopPropagation();
        appCtx.openSettingInfoFlyout(infoBtn, infoBtn.getAttribute('data-info-desc') || '');
        return;
      }
      if (flyout && !flyout.hidden && !e.target.closest('#settingInfoFlyout')) {
        flyout.hidden = true;
      }
      const powerFlyout = document.getElementById('vmPowerFlyout');
      if (powerFlyout && !powerFlyout.hidden && !e.target.closest('#vmPowerWrap')) {
        powerFlyout.hidden = true;
      }
    });

    maxBtn?.addEventListener('click', toggleMaximize);

    titleBar?.addEventListener('dblclick', (e) => {
      if ((/** @type {Element} */ (e.target)).closest('.caption-buttons')) return;
      toggleMaximize();
    });

    titleBar?.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || (/** @type {Element} */ (e.target)).closest('.caption-buttons') || appCtx.winEl.classList.contains('maximized')) return;
      isDraggingWin = true;
      dragStartX = e.clientX - winOffsetX;
      dragStartY = e.clientY - winOffsetY;
      titleBar.setPointerCapture(e.pointerId);
    });

    titleBar?.addEventListener('pointermove', (e) => {
      if (!isDraggingWin) return;
      winOffsetX = e.clientX - dragStartX;
      winOffsetY = e.clientY - dragStartY;
      appCtx.winEl.style.transform = `translate3d(${winOffsetX}px, ${winOffsetY}px, 0)`;
    });

    titleBar?.addEventListener('pointerup', (e) => {
      if (!isDraggingWin) return;
      isDraggingWin = false;
      titleBar.releasePointerCapture(e.pointerId);
    });

    bindResize('winResizeT', 0, -1);

    bindResize('winResizeB', 0, 1);

    bindResize('winResizeL', -1, 0);

    bindResize('winResizeR', 1, 0);

    bindResize('winResizeTL', -1, -1);

    bindResize('winResizeTR', 1, -1);

    bindResize('winResizeBL', -1, 1);

    bindResize('winResizeBR', 1, 1);
  }

  return { mount };
}
