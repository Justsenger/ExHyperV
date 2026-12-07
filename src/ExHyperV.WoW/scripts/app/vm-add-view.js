/* VM create/import wizard UI rendering and step bindings. */
import { t, tf } from '../i18n.js';
import { OS_TYPES } from '../ui-design-data.js';
import { openHostFsPicker } from '../host-fs-picker.js';

const DEFAULT_WIZARD_VM_PATH = 'C:\\Hyper-V';

export function createVmAddView(appCtx) {
  function getHostCpuMax() {
    return appCtx.serverAdapter.isLive
      ? Math.max(1, appCtx.state.hostLogicalCores || appCtx.serverAdapter.state?.liveHostSnapshot?.sys?.threads || 12)
      : 12;
  }

  function getHostMemMaxGb() {
    if (!appCtx.serverAdapter.isLive) return 64;
    const totalMiB = Number(appCtx.serverAdapter.state?.liveHostSnapshot?.sys?.totalMiB ?? 0);
    if (Number.isFinite(totalMiB) && totalMiB > 0) {
      return Math.max(1, Math.floor(totalMiB / 1024));
    }
    const memGb = Number(appCtx.serverAdapter.state?.liveHostSnapshot?.sys?.memoryGb ?? 0);
    if (Number.isFinite(memGb) && memGb > 0) {
      return Math.max(1, Math.floor(memGb));
    }
    return 64;
  }

  function resetVmAddDraft() {
    const d = appCtx.state.vmAddDraft;
    const hostCpuMax = getHostCpuMax();
    d.osKey = 'win11';
    d.osType = 'Windows';
    d.sourceFile = '';
    d.sourceKind = '';
    d.name = 'NewVM';
    d.path = DEFAULT_WIZARD_VM_PATH;
    d.manualPathEdited = false;
    d.diskMode = 'iso';
    d.isoPath = '';
    d.diskSizeGb = 128;
    d.diskType = 'Dynamic';
    d.existingDiskPath = '';
    d.createDiffDisk = false;
    d.cpuCount = Math.min(4, hostCpuMax);
    d.memoryGb = 4;
    d.memoryEdited = false;
    d._lowMemAdjusted = false;
    d.generation = 2;
    d.secureBoot = true;
    d.secureBootTemplate = appCtx.getRecommendedSecureBootTemplate('Windows');
    d.tpm = true;
    d.dynamicMemory = true;
    d.nestedVirtualization = false;
    d.snapshotsEnabled = true;
    d.isolation = 'Disabled';
    d.igvmPath = '';
    d.startAfterCreate = true;
    appCtx.state.vmAddError = '';
    appCtx.state.vmAddLiveProbe = null;
    appCtx.state.vmAddConfigExpanded = false;
    if (appCtx.state.vmAddCreate) {
      appCtx.state.vmAddCreate.partialCreation = false;
      appCtx.state.vmAddCreate.configurationIssues = [];
    }
  }

  function syncVmAddVisibility() {
    const dash = document.getElementById('vmDashboardBorder');
    const addView = document.getElementById('vmAddView');
    const emptyView = document.getElementById('vmEmptyView');
    const isEmpty = appCtx.activeVms.length === 0 && (!appCtx.serverAdapter.isLive || appCtx.state.hasLoadedLiveVms);
    if (dash) dash.hidden = appCtx.state.vmAddOpen || isEmpty;
    if (addView) addView.hidden = !appCtx.state.vmAddOpen;
    if (emptyView) emptyView.hidden = appCtx.state.vmAddOpen || !isEmpty;
    appCtx.notifyParentHostState();
  }

  function renderVmAddView() {
    const root = document.getElementById('vmAddView');
    if (!root) return;
    const d = appCtx.state.vmAddDraft;
    if (appCtx.serverAdapter.isLive) {
      appCtx.ensureLiveVmCreationOptions();
    }
    const liveSwitchList = appCtx.serverAdapter.isLive ? appCtx.getLiveSwitchList() : [
      { id: 'Default Switch', name: 'Default Switch' },
      { id: 'External Switch', name: 'External Switch' }
    ];
    if (appCtx.serverAdapter.isLive && d._switchInitUrl !== (appCtx.serverAdapter.client?.baseUrl || '')) {
      d._switchInitUrl = appCtx.serverAdapter.client?.baseUrl || '';
      const defSw = liveSwitchList.find((s) => String(s.name || '').toLowerCase().includes('default')) || null;
      d.switchId = defSw ? defSw.id : '';
      d.switchName = defSw ? defSw.name : '';
    }
    const hostCpuMax = getHostCpuMax();
    const hostMemMaxGb = getHostMemMaxGb();
    const availMiB = Number(appCtx.serverAdapter.state?.liveHostSnapshot?.sys?.availableMiB ?? 0);
    if (appCtx.serverAdapter.isLive && !d.memoryEdited && !d._lowMemAdjusted && Number.isFinite(availMiB) && availMiB > 0 && availMiB < 4608) {
      const floorGb = Math.min(String(d.osType || 'Windows').toLowerCase() === 'windows' ? 2 : 1, hostMemMaxGb);
      const safeGb = Math.max(floorGb, Math.min(Math.min(4, hostMemMaxGb), Math.floor((availMiB - 512) / 1024)));
      d.memoryGb = safeGb;
      d._lowMemAdjusted = true;
    }
    d.cpuCount = Math.max(1, Math.min(hostCpuMax, Number(d.cpuCount) || Math.min(4, hostCpuMax)));
    d.memoryGb = Math.max(1, Math.min(hostMemMaxGb, Number(d.memoryGb) || 4));
    const versionOptions = appCtx.serverAdapter.isLive && appCtx.state.vmAddLiveOptions?.versions?.length
      ? [...appCtx.state.vmAddLiveOptions.versions].sort((a, b) => parseFloat(b) - parseFloat(a))
      : ['12.3', '12.0', '11.0', '10.0'];
    const firstStableVer = versionOptions.find((v) => {
      const maj = parseInt(String(v).split('.')[0], 10);
      return Number.isFinite(maj) && maj < 200;
    }) || versionOptions[0];
    if (versionOptions.length > 0 && !versionOptions.includes(String(d.version || ''))) {
      d.version = firstStableVer;
    }
    const isolationOptions = appCtx.serverAdapter.isLive && appCtx.state.vmAddLiveOptions?.isolationTypes?.length
      ? Array.from(new Set(['Disabled', ...appCtx.state.vmAddLiveOptions.isolationTypes]))
      : ['Disabled', 'TrustedLaunch', 'VBS', 'SNP', 'TDX', 'RME', 'OpenHCL'];
    if (!isolationOptions.includes(d.isolation)) {
      d.isolation = 'Disabled';
    }

    const isDemoWindowsIsoSupported = (fileName) => {
      const lower = String(fileName || '').toLowerCase();
      return /win(dows)?|ws20\d\d|\b(10586|14\d\d\d|16299|17134|17763|18362|18363|1904\d|21286|21390|22000|223\d\d|224\d\d|226\d\d|25\d\d\d|26\d\d\d|29\d\d\d)\b|24h2|25h2|26h1|26h2/i.test(lower)
        && !/winpe|\bxp\b|2003|2000|\b98\b/i.test(lower);
    };

    const parseSourceFile = async (fileOrName) => {
      const isFileObj = fileOrName && typeof fileOrName === 'object' && 'name' in fileOrName;
      const clean = String(isFileObj ? (fileOrName.path || fileOrName.name || '') : fileOrName || '').trim();
      const base = clean.split(/[\\/]/).filter(Boolean).pop() || clean;
      const lower = base.toLowerCase();
      if (!clean) return false;
      if (appCtx.serverAdapter.isLive && isFileObj && !fileOrName.path) {
        appCtx.state.vmAddError = t('网页端连接模式无法直接读取本地拖入文件的宿主机路径，请点击虚线框通过宿主机文件浏览器选择');
        return false;
      }
      appCtx.state.vmAddError = '';

      if (lower.endsWith('.iso')) {
        d.sourceKind = 'iso';
        d.sourceFile = clean;
        d.diskMode = 'iso';
        d.isoPath = clean;
        d.existingDiskPath = '';
        d.createDiffDisk = false;
        if (appCtx.serverAdapter.isLive) {
          appCtx.triggerLiveInstallMediaProbe(clean, d.generation);
        } else {
          appCtx.state.vmAddLiveProbe = {
            isoPath: clean,
            generation: d.generation,
            pending: false,
            probe: { isSupported: isDemoWindowsIsoSupported(base) },
            error: ''
          };
        }
        appCtx.state.vmAddStep = 2;
        appCtx.state.vmAddConfigExpanded = false;
        return true;
      }

      if (lower.endsWith('.vhdx') || lower.endsWith('.vhd')) {
        d.sourceKind = 'disk';
        d.sourceFile = clean;
        d.diskMode = 'existing';
        d.existingDiskPath = clean;
        d.isoPath = '';
        appCtx.state.vmAddLiveProbe = null;
        d.createDiffDisk = false;
        appCtx.state.vmAddStep = 2;
        appCtx.state.vmAddConfigExpanded = false;
        return true;
      }

      appCtx.state.vmAddError = t('请选择单个 .iso、.vhd 或 .vhdx 文件');
      return false;
    };

    const step = appCtx.state.vmAddStep || 1;
    const isStep1Done = step > 1;
    const isSkipped = isStep1Done && d.sourceKind === 'empty';

    const step1Status = step === 1 ? 'active' : (isSkipped ? 'skipped' : 'done');
    const step2Status = step === 2 ? 'active' : step > 2 ? 'done' : 'pending';

    const step1BodyHtml = step === 1 ? `
      <div class="vm-add-step-body is-fill">
        <div class="vm-add-dropzone" data-vm-dropzone title="${t('点击选择或将安装媒介拖到这里')}">
          <input type="file" id="vmAddFileInput" accept=".iso,.vhdx,.vhd" hidden />
          <div class="vm-add-dropzone-pair" aria-hidden="true">
            <div class="vm-add-pair-card"><span class="fi">&#xE958;</span></div>
            <div class="vm-add-pair-card"><span class="fi">&#xEDA2;</span></div>
          </div>
          <div class="vm-add-dropzone-title">${t('支持 .iso、.vhd、.vhdx')}</div>
        </div>
      </div>
    ` : '';

    const renderEnergyCard = (id, title, min, max, val, unit, disabled = false, readonlyHtml = '') => {
      const ratio = max <= min ? 0 : Math.max(0, Math.min(1, (val - min) / (max - min)));
      const tipText = `${val} ${unit}`;
      const sliderHtml = `
        <div class="winui-energy-slider mode-fader thumb-slim-bar is-step2-thick ${disabled ? 'is-disabled' : ''}" data-vm-bar-slider="${id}"
             style="--energy-ratio:${ratio.toFixed(4)};${disabled ? 'opacity:0.4;pointer-events:none;' : ''}"
             role="slider" aria-valuemin="${min}" aria-valuemax="${max}" aria-valuenow="${val}" aria-disabled="${disabled ? 'true' : 'false'}" tabindex="${disabled ? '-1' : '0'}">
          <div class="winui-energy-tooltip" data-vm-energy-tooltip="${id}">${appCtx.escapeHtmlText(tipText)}</div>
          <div class="winui-energy-track">
            <div class="winui-energy-fill">
              <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
              <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
              <span class="energy-bubble"></span>
            </div>
            <div class="winui-energy-cells-overlay"></div>
          </div>
          <div class="winui-energy-thumb"><span class="thumb-grip"></span></div>
        </div>
      `;
      const valHtml = disabled
        ? readonlyHtml
        : `<input type="text" class="energy-num-input compact-num" data-vm-energy-input="${id}" value="${val}" maxlength="9" inputmode="numeric" style="width:${Math.max(2, String(val).length + 0.5)}ch;max-width:none;" /><span class="energy-num-unit">${unit}</span>`;

      return `
        <div class="energy-card compact-head-mode vm-add-step2-card ${disabled ? 'is-disabled' : ''}">
          <div class="energy-card-head">
            <div class="vm-add-card-title-group">
              <span class="setting-label">${title}</span>
            </div>
            <div class="energy-val-inline">${valHtml}</div>
          </div>
          ${sliderHtml}
        </div>
      `;
    };

    const renderSwitch = (id, isOn, disabled = false) => `
      <button type="button" class="winui-switch ${isOn ? 'on' : ''} ${disabled ? 'disabled' : ''}" id="${id}"
              style="background:transparent;border:none;padding:0;" ${disabled ? 'disabled' : ''}>
        <span class="winui-switch-track"><span class="winui-switch-thumb"></span></span>
      </button>
    `;

    if (!d.manualPathEdited) {
      d.path = DEFAULT_WIZARD_VM_PATH;
    }

    const normalizeVmAddConstraints = () => {
      if (appCtx.state.vmAddHostArch === 'arm64' && d.generation === 1) {
        d.generation = 2;
      }
      if (d.nestedVirtualization) {
        d.dynamicMemory = false;
      }
      if (d.generation !== 2) {
        return;
      }
      if (d.isolation === 'TrustedLaunch') {
        d.secureBoot = true;
        d.tpm = true;
      } else if (['VBS', 'SNP', 'TDX', 'RME'].includes(d.isolation)) {
        d.tpm = true;
      }
    };
    normalizeVmAddConstraints();

    const currentOsType = d.osType || 'Windows';
    const isExistingDisk = d.sourceKind === 'disk';
    const isDiskEmpty = d.sourceKind === 'empty' && d.diskMode === 'empty';
    const isDiskDisabled = isExistingDisk || isDiskEmpty;
    const diskReadonlyHtml = isExistingDisk
      ? `<span class="vm-add-readonly-tag">${t('继承')}</span>`
      : `<span class="vm-add-readonly-tag">${t('暂不添加磁盘')}</span>`;
    const pathDescText = t('配置文件与新创建的虚拟磁盘默认存放在同一目录');
    const isGen2 = d.generation === 2;
    const isSbLockedByIsolation = isGen2 && d.isolation === 'TrustedLaunch';
    const isTpmLockedByIsolation = isGen2 && ['TrustedLaunch', 'VBS', 'SNP', 'TDX', 'RME'].includes(d.isolation);
    const genInfoDesc = t('第 2 代使用 UEFI 固件，第 1 代使用传统 BIOS');
    const genInfoReason = appCtx.state.vmAddHostArch === 'arm64' ? t('当前 ARM64 宿主机不支持第 1 代虚拟机（无 IDE 控制器）') : '';
    const verInfoDesc = t('默认使用宿主机支持的最新稳定版本');
    const verInfoReason = '';
    const dynMemDesc = t('允许 Hyper-V 按虚拟机实际负载动态分配内存（Windows 保底 2 GB，其他系统保底 512 MB，上限 1 TB）');
    const nestedInfoDesc = t('向虚拟机系统公开虚拟化扩展。启用后会关闭动态内存。');
    const snapshotsInfoDesc = t('允许为此虚拟机创建和还原快照');
    const sbInfoDesc = t('第 2 代虚拟机默认开启，Windows 11 建议保持开启');
    const sbInfoReason = !isGen2
      ? t('此设置需要第 2 代虚拟机')
      : isSbLockedByIsolation
        ? t('受信任启动要求启用安全启动')
        : '';
    const sbTplInfoDesc = t('选择固件验证启动程序时信任的证书颁发机构');
    const sbTplInfoReason = !isGen2
      ? t('此设置需要第 2 代虚拟机')
      : !d.secureBoot
        ? t('开启安全启动后可选择模板')
        : '';
    const tpmInfoDesc = t('Windows 11 安全启动与 BitLocker 所需');
    const tpmInfoReason = !isGen2
      ? t('此设置需要第 2 代虚拟机')
      : isTpmLockedByIsolation
        ? t('当前隔离模式要求启用虚拟 TPM')
        : '';
    const isolationDesc = t('为虚拟机启用受信任启动、VBS 或机密计算硬件隔离保护');
    const hostIsolationUnsupported = appCtx.serverAdapter.isLive && appCtx.state.vmAddLiveOptions?.isolationSupported === false;
    const isolationDisabled = !isGen2 || hostIsolationUnsupported;
    const isolationReason = !isGen2
      ? t('此设置需要第 2 代虚拟机')
      : hostIsolationUnsupported
        ? t('此宿主机未提供硬件隔离功能')
        : '';

    const step2AdvPanelHtml = appCtx.state.vmAddConfigExpanded ? `
      <div class="vm-add-adv-panel" id="vmAddAdvPanel">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2">
            <div class="isa-card-row vm-add-adv-path-row">
              ${appCtx.renderSettingLabelHtml(t('存放位置'), pathDescText)}
              <div class="vm-add-input-row vm-add-adv-path-input">
                <input type="text" class="winui-textbox" id="vmAddPath" value="${appCtx.escapeHtmlText(d.path)}" style="flex:1;min-width:0;height:32px;" />
                <button type="button" class="winui-btn" id="vmAddPickPath" style="height:32px;">${t('浏览')}</button>
              </div>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('虚拟机代数'), genInfoDesc, genInfoReason, 'hard')}
              <div class="isa-pill-track">
                <button type="button" class="isa-pill-btn ${isGen2 ? 'active' : ''}" data-vm-gen="2">${t('第 2 代')}</button>
                <button type="button" class="isa-pill-btn ${d.generation === 1 ? 'active' : ''}" data-vm-gen="1" ${appCtx.state.vmAddHostArch === 'arm64' ? 'disabled' : ''}>${t('第 1 代')}</button>
              </div>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('Hyper-V 配置版本'), verInfoDesc, verInfoReason)}
              <select class="winui-select" id="vmAddVersionSelect">
                ${versionOptions.map((v) => `<option value="${appCtx.escapeHtmlText(v)}" ${d.version === v ? 'selected' : ''}>${appCtx.escapeHtmlText(v)}</option>`).join('')}
              </select>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('嵌套虚拟化'), nestedInfoDesc)}
              ${renderSwitch('vmAddNestedSwitch', Boolean(d.nestedVirtualization))}
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('动态内存'), dynMemDesc)}
              ${renderSwitch('vmAddDynMemSwitch', d.dynamicMemory)}
            </div>
          </div>
          ${d.sourceKind === 'disk' ? `
            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row">
                ${appCtx.renderSettingLabelHtml(t('差异磁盘'), t('将更改写入独立的差异磁盘，所选磁盘作为父盘保留'))}
                ${renderSwitch('vmAddDiffSwitch', d.createDiffDisk)}
              </div>
            </div>
          ` : d.sourceKind === 'empty' ? `
            <div class="isa-card uniform-1row ${d.diskMode !== 'new' ? 'span-2' : ''}">
              <div class="isa-card-row">
                ${appCtx.renderSettingLabelHtml(t('虚拟磁盘'), t('可立即创建空白虚拟磁盘，也可在创建虚拟机后挂载磁盘'))}
                <select class="winui-select" id="vmAddEmptyDiskSelect">
                  <option value="new" ${d.diskMode === 'new' ? 'selected' : ''}>${t('新建空白磁盘')}</option>
                  <option value="empty" ${d.diskMode === 'empty' ? 'selected' : ''}>${t('暂不添加磁盘')}</option>
                </select>
              </div>
            </div>
            ${d.diskMode === 'new' ? `
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('磁盘类型'), t('动态扩展磁盘按实际写入占用空间，固定大小磁盘在创建时分配全部容量'))}
                  <div class="isa-pill-track">
                    <button type="button" class="isa-pill-btn ${d.diskType !== 'Fixed' ? 'active' : ''}" data-vm-disk-type="Dynamic">${t('动态扩展')}</button>
                    <button type="button" class="isa-pill-btn ${d.diskType === 'Fixed' ? 'active' : ''}" data-vm-disk-type="Fixed">${t('固定大小')}</button>
                  </div>
                </div>
              </div>
            ` : ''}
          ` : `
            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row">
                ${appCtx.renderSettingLabelHtml(t('磁盘类型'), t('动态扩展磁盘按实际写入占用空间，固定大小磁盘在创建时分配全部容量'))}
                <div class="isa-pill-track">
                  <button type="button" class="isa-pill-btn ${d.diskType !== 'Fixed' ? 'active' : ''}" data-vm-disk-type="Dynamic">${t('动态扩展')}</button>
                  <button type="button" class="isa-pill-btn ${d.diskType === 'Fixed' ? 'active' : ''}" data-vm-disk-type="Fixed">${t('固定大小')}</button>
                </div>
              </div>
            </div>
          `}
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('虚拟交换机'), t('默认交换机即可让虚拟机正常访问网络'))}
              <select class="winui-select" id="vmAddSwitchSelect">
                <option value="" ${(appCtx.serverAdapter.isLive ? !d.switchId : !d.switchName) ? 'selected' : ''}>${t('未连接')}</option>
                ${liveSwitchList.map((sw) => {
                  const sel = appCtx.serverAdapter.isLive ? d.switchId === sw.id : d.switchName === sw.name;
                  return `<option value="${appCtx.escapeHtmlText(sw.id)}" ${sel ? 'selected' : ''}>${appCtx.escapeHtmlText(sw.name)}</option>`;
                }).join('')}
              </select>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('快照'), snapshotsInfoDesc)}
              ${renderSwitch('vmAddSnapshotsSwitch', d.snapshotsEnabled !== false)}
            </div>
          </div>
          <div class="isa-card uniform-1row ${!isGen2 ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('安全启动'), sbInfoDesc, sbInfoReason, !isGen2 ? 'hard' : 'action')}
              ${renderSwitch('vmAddSbSwitch', Boolean(d.secureBoot), !isGen2 || isSbLockedByIsolation)}
            </div>
          </div>
          ${(() => {
            const liveTpls = appCtx.serverAdapter.isLive ? appCtx.serverAdapter.state.secureBootTemplates : null;
            const hasEmptyLiveTpls = appCtx.serverAdapter.isLive && Array.isArray(liveTpls) && liveTpls.length === 0;
            const tplDisabled = !d.secureBoot || !isGen2 || hasEmptyLiveTpls;
            const effTplReason = sbTplInfoReason || (hasEmptyLiveTpls ? t('当前仅可使用宿主机默认模板') : '');
            const tplOpts = Array.isArray(liveTpls) && liveTpls.length > 0
              ? liveTpls.map((tpl) => {
                  const tid = String(tpl?.Id ?? tpl?.id ?? '').trim();
                  const tname = String(tpl?.Name ?? tpl?.name ?? tid).trim();
                  return { value: tid || tname, label: tname || tid };
                })
              : hasEmptyLiveTpls
                ? []
                : [
                    { value: 'MicrosoftWindows', label: 'Microsoft Windows' },
                    { value: 'MicrosoftUEFICertificateAuthority', label: t('Microsoft UEFI 证书颁发机构') },
                    { value: 'OpenSourceShieldedVM', label: t('受防护的开源 VM') }
                  ];
            return `
              <div class="isa-card uniform-1row ${tplDisabled ? 'is-disabled' : ''}">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('安全启动模板'), sbTplInfoDesc, effTplReason, !isGen2 ? 'hard' : 'action')}
                  <select class="winui-select" id="vmAddSbTemplateSelect" ${tplDisabled ? 'disabled' : ''}>
                    <option value="" ${!d.secureBootTemplate ? 'selected' : ''}>${t('宿主机默认')}</option>
                    ${tplOpts.map((o) => `<option value="${appCtx.escapeHtmlText(o.value)}" ${d.secureBootTemplate === o.value ? 'selected' : ''}>${appCtx.escapeHtmlText(o.label)}</option>`).join('')}
                  </select>
                </div>
              </div>
            `;
          })()}
          <div class="isa-card uniform-1row ${!isGen2 ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('虚拟 TPM'), tpmInfoDesc, tpmInfoReason, !isGen2 ? 'hard' : 'action')}
              ${renderSwitch('vmAddTpmSwitch', Boolean(d.tpm), !isGen2 || isTpmLockedByIsolation)}
            </div>
          </div>
          <div class="isa-card uniform-1row ${isolationDisabled ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('硬件隔离模式'), isolationDesc, isolationReason, 'hard')}
              <select class="winui-select" id="vmAddIsolationSelect" ${isolationDisabled ? 'disabled' : ''}>
                ${isolationOptions.map((mode) => {
                  const label = mode === 'Disabled' ? t('关闭') : mode;
                  return `<option value="${appCtx.escapeHtmlText(mode)}" ${d.isolation === mode ? 'selected' : ''}>${appCtx.escapeHtmlText(label)}</option>`;
                }).join('')}
              </select>
            </div>
          </div>
          ${isGen2 && d.isolation === 'OpenHCL' ? `
            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row vm-add-adv-path-row">
                ${appCtx.renderSettingLabelHtml(t('OpenHCL IGVM 固件'), t('选择 OpenHCL 使用的 IGVM 固件镜像'))}
                <div class="vm-add-input-row vm-add-adv-path-input">
                  <input type="text" class="winui-textbox" id="vmAddIgvmPath" value="${appCtx.escapeHtmlText(d.igvmPath || '')}" style="flex:1;min-width:0;height:32px;" />
                  <button type="button" class="winui-btn" id="vmAddPickIgvm" style="height:32px;">${t('浏览')}</button>
                </div>
              </div>
            </div>
          ` : ''}
        </div>
      </div>
    ` : '';

    const step2BodyHtml = step === 2 ? `
      <div class="vm-add-step-body">
        <div class="vm-add-cfg-stack">
          <div class="isa-grid-2x2">
            <div class="energy-card compact-head-mode vm-add-step2-card vm-add-name-card">
              <div class="energy-card-head">
                <div class="vm-add-card-title-group">
                  <span class="setting-label">${t('虚拟机名称')}</span>
                </div>
                <button type="button" class="vm-add-os-chip" id="vmAddIconBtn" title="${t('选择系统图标')}">
                  <img id="vmAddOsImg" src="/ui-design/os/${appCtx.escapeHtmlText(currentOsType)}.svg" alt="" />
                  <span id="vmAddOsLabel">${appCtx.escapeHtmlText(currentOsType)}</span>
                  <span class="fi vm-add-os-caret">&#xE70D;</span>
                </button>
              </div>
              <input type="text" class="winui-textbox vm-add-card-input" id="vmAddName" value="${appCtx.escapeHtmlText(d.name)}" placeholder="${t('输入虚拟机名称')}" />
              <div class="os-picker-flyout" id="vmAddOsFlyout" hidden>
                <div class="os-picker-search-wrap">
                  <input type="text" class="os-picker-search" id="vmAddOsSearch" placeholder="${t('搜索系统…')}" autocomplete="off" />
                </div>
                <div class="os-picker-grid" id="vmAddOsGrid"></div>
              </div>
            </div>
            ${renderEnergyCard('cpu', t('CPU 数量'), 1, hostCpuMax, d.cpuCount, t('核'))}
            ${renderEnergyCard('mem', t('内存容量'), 1, hostMemMaxGb, d.memoryGb, 'GB')}
            ${renderEnergyCard('disk', t('磁盘容量'), 20, 512, d.diskSizeGb, 'GB', isDiskDisabled, diskReadonlyHtml)}
          </div>
          <button type="button" class="vm-add-adv-expander ${appCtx.state.vmAddConfigExpanded ? 'is-open' : ''}" id="vmAddToggleAdv">
            <span class="vm-add-adv-expander-main">
              <span class="vm-add-adv-expander-title">${appCtx.state.vmAddConfigExpanded ? t('更少设置') : t('更多设置')}</span>
            </span>
            <span class="fi vm-add-adv-expander-chevron">&#xE70D;</span>
          </button>
          ${step2AdvPanelHtml}
        </div>
      </div>
    ` : '';

    const c = appCtx.state.vmAddCreate;
    const hasStep4 = appCtx.canUnattendInstall(d);
    const step3Status = step < 3
      ? 'pending'
      : step > 3 || c.status === 'success'
        ? 'done'
        : c.status === 'error'
          ? 'error'
          : 'creating';
    const step3HeaderActionsHtml = step !== 3
      ? ''
      : c.status === 'success'
        ? hasStep4
          ? `
            <div class="vm-add-step-actions">
              <button type="button" class="vm-add-btn-sm" id="vmAddCreateDoneBtn">${t('完成')}</button>
              <button type="button" class="winui-btn accent" id="vmAddCreateNextStep4Btn">${t('下一步')}</button>
            </div>
          `
          : `
            <div class="vm-add-step-actions">
              <button type="button" class="winui-btn accent" id="vmAddCreateDoneBtn">${t('完成')}</button>
            </div>
          `
        : c.status === 'error'
          ? c.partialCreation
            ? `
              <div class="vm-add-step-actions">
                <button type="button" class="vm-add-btn-sm" id="vmAddCreateBackBtn" disabled>${t('返回修改')}</button>
                <button type="button" class="winui-btn accent" id="vmAddCreateRetryBtn" disabled>${t('重新尝试')}</button>
                <button type="button" class="vm-add-btn-sm" id="vmAddCreateDoneBtn">${t('完成')}</button>
              </div>
            `
            : `
              <div class="vm-add-step-actions">
                <button type="button" class="vm-add-btn-sm" id="vmAddCreateBackBtn">${t('返回修改')}</button>
                <button type="button" class="winui-btn accent" id="vmAddCreateRetryBtn">${t('重新尝试')}</button>
              </div>
            `
          : '';

    const activeCreateStage = (c.stages || []).find((s) => s.state === 'running');
    const createTitleText = c.status === 'success'
      ? tf('已创建 {0}', appCtx.escapeHtmlText(c.actualName || d.name || 'NewVM'))
      : c.status === 'error'
        ? t('创建虚拟机失败')
        : (activeCreateStage?.runningText || t('正在准备创建…'));
    const createSubText = c.status === 'error'
      ? (c.errorHint || (c.partialCreation ? t('请先核对虚拟机列表与保留的文件') : t('请返回修改配置后重试')))
      : '';
    const createRatio = c.status === 'success' || c.status === 'error'
      ? 1
      : Math.max(0.03, Math.min(0.97, (c.progress || 3) / 100));
    const createAlpha = c.status === 'success' || c.status === 'error'
      ? '1'
      : (0.52 + createRatio * 0.48).toFixed(3);

    const step3BodyHtml = step === 3 ? `
      <div class="vm-add-step-body is-fill">
        <div class="vm-add-create-panel">
          <div class="vm-monitor-preview is-vm-add" data-create-alpha style="--create-alpha:${createAlpha};">
            <div class="vm-monitor-screen">
              <div class="vm-monitor-inner">
                <img src="/ui-design/os/${appCtx.escapeHtmlText(currentOsType)}.svg" alt="" />
              </div>
            </div>
            <div class="vm-monitor-neck"></div>
            <div class="vm-monitor-base"></div>
          </div>
          <div class="vm-add-dropzone-title" data-create-sub>${createTitleText}</div>
          ${createSubText ? `<div class="vm-add-dropzone-sub">${appCtx.escapeHtmlText(createSubText)}</div>` : ''}
          <div class="winui-energy-slider mode-fader is-create-progress ${c.status === 'creating' ? 'is-dragging' : ''}"
               data-create-energy style="--energy-ratio:${createRatio.toFixed(4)};">
            <div class="winui-energy-track">
              <div class="winui-energy-fill" ${c.status === 'error' ? 'style="background:#f87171;"' : ''}>
                <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
                <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
                <span class="energy-bubble"></span>
              </div>
            </div>
          </div>
        </div>
      </div>
    ` : '';

    const ins = appCtx.state.vmAddInstall;
    const unattendOpts = hasStep4 ? appCtx.ensureVmAddInstallDefaults() : null;
    const unattendCompName = String(c.actualName || d.name || 'NewVM').trim();
    const unattendErr = hasStep4 ? appCtx.validateVmAddUnattend(ins, unattendCompName) : '';
    const step4Status = !hasStep4 || step < 4
      ? 'pending'
      : ins.phase === 'done'
        ? 'done'
        : ins.phase === 'error'
          ? 'error'
          : ins.phase === 'installing'
            ? 'creating'
            : 'active';
    const step4HeaderActionsHtml = !hasStep4 || step !== 4
      ? ''
      : ins.phase === 'config'
        ? `
          <div class="vm-add-step-actions">
            <button type="button" class="vm-add-btn-sm" id="vmAddUnattendSkipBtn">${t('完成')}</button>
            <button type="button" class="winui-btn accent" id="vmAddUnattendStartBtn" ${unattendErr ? 'disabled' : ''}>${t('开始安装')}</button>
          </div>
        `
        : ins.phase === 'installing'
          ? `
            <div class="vm-add-step-actions">
              <button type="button" class="vm-add-btn-sm" id="vmAddInstallConsoleBtn">${t('连接')}</button>
              <button type="button" class="winui-btn accent" id="vmAddInstallBgBtn">${t('后台继续')}</button>
            </div>
          `
          : ins.phase === 'done'
            ? `
              <div class="vm-add-step-actions">
                <button type="button" class="vm-add-btn-sm" id="vmAddInstallConsoleBtn">${t('连接')}</button>
                <button type="button" class="winui-btn accent" id="vmAddInstallDoneBtn">${t('完成')}</button>
              </div>
            `
            : `
              <div class="vm-add-step-actions">
                <button type="button" class="winui-btn accent" id="vmAddInstallDoneBtn">${t('完成')}</button>
              </div>
            `;

    const installRatio = ins.phase === 'done' || ins.phase === 'exited' || ins.phase === 'error'
      ? 1
      : Math.max(0.03, Math.min(0.97, (ins.progress || 3) / 100));
    const installAlpha = ins.phase === 'done' || ins.phase === 'exited' || ins.phase === 'error' ? '1' : (0.52 + installRatio * 0.48).toFixed(3);
    const installTitleText = ins.phase === 'done'
      ? tf('已完成 {0} 系统安装', appCtx.escapeHtmlText(unattendCompName))
      : ins.phase === 'exited'
        ? t('已退出系统安装')
        : ins.phase === 'error'
          ? t('自动安装未完成')
          : (ins.stageText || t('正在准备安装…'));
    const installLiveExpanded = appCtx.isVmAddInstallLiveExpanded(ins);
    const installLiveScene = appCtx.serverAdapter.isLive
      ? (appCtx.vmAddInstallShotUrl
          ? { key: 'live-shot', className: 'scene-live-shot', html: `<img src="${appCtx.vmAddInstallShotUrl}" alt="${appCtx.escapeHtmlText(unattendCompName)}" style="width:100%;height:100%;object-fit:contain;display:block;background:#000;" />` }
          : { key: 'live-empty', className: '', html: '' })
      : appCtx.getVmAddInstallLiveScene(ins.progress, ins.edition || unattendCompName);
    const isSelectedServerCore = unattendOpts?.selectedMeta
      ? Boolean(unattendOpts.selectedMeta.isServerCore)
      : /核心模式|core/i.test(String(unattendOpts?.editions?.find((e) => e.value === ins.edition)?.label || ins.edition || ''));
    const isSelectedPwdRequired = unattendOpts?.selectedMeta
      ? Boolean(unattendOpts.selectedMeta.requiresPassword)
      : /server/i.test(String(ins.edition || ''));

    const step4BodyHtml = hasStep4 && step === 4 ? `
      <div class="vm-add-step-body ${ins.phase === 'config' ? '' : 'is-fill'}">
        ${ins.phase === 'config' ? `
          <div class="vm-add-adv-panel">
            <div class="isa-grid-2x2">
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('系统版本'))}
                  <select class="winui-select" id="vmAddUnattendEdition">
                    ${unattendOpts.editions.map((opt) => `<option value="${appCtx.escapeHtmlText(opt.value)}" ${ins.edition === opt.value ? 'selected' : ''} ${opt.disabled ? 'disabled' : ''}>${appCtx.escapeHtmlText(opt.label)}</option>`).join('')}
                  </select>
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('界面语言'))}
                  <select class="winui-select" id="vmAddUnattendLang" ${unattendOpts.isSingleLanguage ? 'disabled' : ''}>
                    ${unattendOpts.languages.map((lang) => `<option value="${appCtx.escapeHtmlText(lang.value)}" ${ins.language === lang.value ? 'selected' : ''}>${appCtx.escapeHtmlText(lang.label)}</option>`).join('')}
                  </select>
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('用户名'))}
                  <input type="text" class="winui-textbox vm-add-unattend-input" id="vmAddUnattendUser" value="${appCtx.escapeHtmlText(ins.username)}" placeholder="${t('输入本地用户名')}" autocomplete="off" />
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('登录密码'))}
                  <div class="vm-add-unattend-pass-wrap">
                    <input type="${ins.showPassword ? 'text' : 'password'}" class="winui-textbox vm-add-unattend-input has-toggle" id="vmAddUnattendPass" value="${appCtx.escapeHtmlText(ins.password || '')}" placeholder="${isSelectedPwdRequired ? t('服务器版本必须设置登录密码') : t('留空则免密登录')}" autocomplete="new-password" />
                    <button type="button" class="vm-add-pass-eye" id="vmAddUnattendPassToggle" title="${ins.showPassword ? t('隐藏密码') : t('显示密码')}">
                      <span class="fi">${ins.showPassword ? '&#xED1A;' : '&#xE7B3;'}</span>
                    </button>
                  </div>
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t('跳过硬件检查与 OOBE'), t('跳过 TPM、安全启动与内存等硬件检查，并在 OOBE 首次设置中跳过强制联网与在线账户要求，离线完成安装'))}
                  ${renderSwitch('vmAddUnattendBypass', ins.bypassChecks)}
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(
                    isSelectedServerCore ? t('首次自动登录') : t('自动登录桌面'),
                    isSelectedServerCore ? t('首次配置完成后自动登录 Server Core 并进入命令行会话') : t('首次配置完成后自动跳过锁屏并进入桌面')
                  )}
                  ${renderSwitch('vmAddUnattendAutoLogon', ins.autoLogon)}
                </div>
              </div>
            </div>
          </div>
        ` : `
          <div class="vm-add-create-panel is-install-stage ${installLiveExpanded ? 'is-live-expanded-stage' : ''}" data-install-stage>
            ${ins.phase === 'installing' ? `
              <button type="button" class="vm-install-mode-toggle" id="vmAddInstallLiveToggleBtn"
                      title="${ins.livePreview ? t('切换为简约图标') : t('展开实时画面')}">
                <span class="fi">${ins.livePreview ? '&#xED1A;' : '&#xE7B3;'}</span>
                <span>${ins.livePreview ? t('简约图标') : t('实时画面')}</span>
              </button>
            ` : ''}
            <div class="vm-monitor-preview is-vm-add ${ins.phase === 'installing' ? 'is-live-toggleable' : ''} ${installLiveExpanded ? 'is-live-expanded' : ''}"
                 id="vmAddInstallMonitorPreview"
                 title="${installLiveExpanded ? t('打开完整控制台') : (ins.phase === 'installing' ? t('展开实时画面') : '')}"
                 data-install-alpha style="--create-alpha:${installAlpha};">
              <div class="vm-monitor-screen">
                <div class="vm-monitor-inner">
                  <img src="/ui-design/os/${appCtx.escapeHtmlText(currentOsType)}.svg" alt="" />
                  <div class="vm-install-live-feed ${installLiveScene.className}" data-install-live-feed data-scene-key="${installLiveScene.key}">
                    ${installLiveScene.html}
                  </div>
                  <div class="vm-install-live-hover-cta"><span class="fi" style="font-size:11px;">&#xE8A7;</span><span>${t('打开完整控制台')}</span></div>
                </div>
              </div>
              <div class="vm-monitor-neck"></div>
              <div class="vm-monitor-base"></div>
            </div>
            <div class="vm-add-dropzone-title" data-install-sub>${installTitleText}</div>
            <div class="winui-energy-slider mode-fader is-create-progress ${ins.phase === 'installing' ? 'is-dragging' : ''}"
                 data-install-energy style="--energy-ratio:${installRatio.toFixed(4)};">
              <div class="winui-energy-track">
                <div class="winui-energy-fill" ${ins.phase === 'error' ? 'style="background:#f87171;"' : ''}>
                  <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
                  <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                </div>
              </div>
            </div>
          </div>
        `}
      </div>
    ` : '';

    const stepperBadgeHtml = (num, status) => {
      if (status === 'skipped') return '<span class="fi" style="font-size:14px;color:var(--TextFillColorTertiaryBrush);">&#xE738;</span>';
      if (status === 'done') return '<span class="winui-floating-toast-badge" style="width:16px;height:16px;"><span class="fi" style="font-size:9px;">&#xE73E;</span></span>';
      if (status === 'creating') return '<span class="vm-add-step-ring" aria-hidden="true"></span>';
      if (status === 'error') return '<span class="winui-floating-banner-badge" style="width:16px;height:16px;"><span class="fi" style="font-size:9px;">&#xE711;</span></span>';
      return `<span class="vm-add-step-num-badge ${status === 'active' ? 'is-active' : ''}">${num}</span>`;
    };
    const crumbClassFor = (status) => (status === 'error'
      ? 'is-error'
      : status === 'active' || status === 'creating'
        ? 'is-active'
        : status === 'skipped'
          ? 'is-skipped'
          : status === 'done'
            ? 'is-done'
            : 'is-pending');
    const crumbStyleFor = (status, clickable = false) => (status === 'skipped'
      ? ` style="font-weight:400;opacity:0.85;color:var(--TextFillColorSecondaryBrush);${clickable ? 'cursor:pointer;' : ''}"`
      : status === 'done'
        ? ' style="font-weight:600;opacity:1;"'
        : '');
    const step1CanClick = step === 2;
    const step2CanClick = step === 3 && c.status !== 'creating' && c.status !== 'success' && !c.partialCreation;
    const isNextDisabled = appCtx.serverAdapter.isLive && Boolean(appCtx.state.vmAddLiveOptionsPending);
    const activeHeaderActionsHtml = step === 1
      ? `<button type="button" class="winui-btn accent" data-vm-skip>${t('跳过')}</button>`
      : step === 2
        ? `
          <button type="button" class="vm-add-btn-sm" id="vmAddBackStep1Btn">${t('返回')}</button>
          <button type="button" class="winui-btn accent" id="vmAddSubmit" ${isNextDisabled ? 'disabled' : ''}>${t('下一步')}</button>
        `
        : step === 3
          ? step3HeaderActionsHtml
          : step4HeaderActionsHtml;
    const topStepperBarHtml = `
      <div class="vm-add-stepper-bar">
        <div class="vm-add-stepper-crumbs">
          ${step1CanClick ? `
            <button type="button" class="vm-add-stepper-crumb ${crumbClassFor(step1Status)}"${crumbStyleFor(step1Status, true)} data-vmadd-back-step1 title="${t('返回')}">
              ${stepperBadgeHtml(1, step1Status)}
              <span>${t('准备安装媒介')}</span>
            </button>
          ` : `
            <span class="vm-add-stepper-crumb ${crumbClassFor(step1Status)}"${crumbStyleFor(step1Status, false)}>
              ${stepperBadgeHtml(1, step1Status)}
              <span>${t('准备安装媒介')}</span>
            </span>
          `}
          <span class="fi vm-add-stepper-sep">&#xE76C;</span>
          ${step2CanClick ? `
            <button type="button" class="vm-add-stepper-crumb ${crumbClassFor(step2Status)}"${crumbStyleFor(step2Status, true)} data-vmadd-back-step2 title="${t('返回修改')}">
              ${stepperBadgeHtml(2, step2Status)}
              <span>${t('配置虚拟机')}</span>
            </button>
          ` : `
            <span class="vm-add-stepper-crumb ${crumbClassFor(step2Status)}"${crumbStyleFor(step2Status, false)}>
              ${stepperBadgeHtml(2, step2Status)}
              <span>${t('配置虚拟机')}</span>
            </span>
          `}
          <span class="fi vm-add-stepper-sep">&#xE76C;</span>
          <span class="vm-add-stepper-crumb ${crumbClassFor(step3Status)}"${crumbStyleFor(step3Status, false)}>
            ${stepperBadgeHtml(3, step3Status)}
            <span>${t('创建虚拟机')}</span>
          </span>
          ${hasStep4 ? `
            <span class="fi vm-add-stepper-sep">&#xE76C;</span>
            <span class="vm-add-stepper-crumb ${crumbClassFor(step4Status)}"${crumbStyleFor(step4Status, false)}>
              ${stepperBadgeHtml(4, step4Status)}
              <span>${t('安装系统')}</span>
            </span>
          ` : ''}
        </div>
        ${activeHeaderActionsHtml ? `<div class="vm-add-stepper-actions">${activeHeaderActionsHtml}</div>` : ''}
      </div>
    `;

    const step3ErrorNoticeText = c.partialCreation && c.errorMessage
      ? `${c.errorMessage} ${t('请先核对虚拟机列表和保留的文件，再创建其他虚拟机')}`
      : (c.errorMessage || t('创建虚拟机失败'));
    const wizardBottomNotice = (step === 1 || step === 2) && appCtx.state.vmAddError
      ? { severity: 'warning', text: appCtx.state.vmAddError }
      : step === 3 && c.status === 'error'
        ? { severity: 'error', text: step3ErrorNoticeText }
        : step === 4 && hasStep4 && ins.phase === 'config' && unattendErr
          ? { severity: 'warning', text: unattendErr }
          : step === 4 && hasStep4 && ins.phase === 'error'
            ? { severity: 'error', text: ins.errorMessage || t('自动安装未完成') }
            : null;
    const isWarnNotice = wizardBottomNotice?.severity === 'warning';

    const basicBody = `
      <div class="vm-add-scroll">
        <div class="vm-add-workflow is-wizard-fill" style="padding-bottom:12px;">
          ${topStepperBarHtml}
          ${step1BodyHtml}
          ${step2BodyHtml}
          ${step3BodyHtml}
          ${step4BodyHtml}
        </div>
      </div>
      <div class="winui-floating-banner ${isWarnNotice ? 'is-warning' : 'is-error'}" id="vmAddUnattendErrorBanner" ${wizardBottomNotice ? '' : 'hidden'}>
        <span class="winui-floating-banner-badge ${isWarnNotice ? 'is-warning' : ''}" ${isWarnNotice ? 'style="width:18px;height:18px;border-radius:9px;"' : ''}><span class="fi" ${isWarnNotice ? 'style="font-size:18px;"' : ''}>${isWarnNotice ? '&#xF13C;' : '&#xE711;'}</span></span>
        <span class="winui-floating-banner-text" id="vmAddUnattendErrorText">${wizardBottomNotice ? appCtx.escapeHtmlText(wizardBottomNotice.text) : ''}</span>
        <div class="winui-floating-banner-actions">
          <button type="button" class="winui-floating-banner-close" onclick="this.closest('.winui-floating-banner').hidden=true" title="${t('关闭')}">
            <span class="fi" style="font-size:11px;">&#xE711;</span>
          </button>
        </div>
      </div>
    `;

    const prevInnerScroll = root.querySelector('.vm-add-scroll')?.scrollTop || 0;
    const prevRootScroll = root.scrollTop || 0;
    const sameStep = root.dataset.vmAddStep === String(appCtx.state.vmAddStep || 1);

    root.innerHTML = `
      <div style="display:flex;flex-direction:column;flex:1;min-height:0;">
        ${basicBody}
      </div>
    `;

    root.dataset.vmAddStep = String(appCtx.state.vmAddStep || 1);
    const nextInner = root.querySelector('.vm-add-scroll');
    if (nextInner) nextInner.scrollTop = sameStep ? prevInnerScroll : 0;
    root.scrollTop = sameStep ? prevRootScroll : 0;

    const closeAdd = () => {
      if (appCtx.state.vmAddStep === 3 && appCtx.state.vmAddCreate?.status === 'creating') {
        appCtx.showNotice(t('正在创建虚拟机，请等待创建完成后再关闭或切换界面'), 'warning');
        return;
      }
      appCtx.cancelVmAddCreation();
      appCtx.state.vmAddOpen = false;
      syncVmAddVisibility();
    };
    document.getElementById('vmAddCloseBtn')?.addEventListener('click', closeAdd);
    document.getElementById('vmAddCancel')?.addEventListener('click', closeAdd);

    document.getElementById('vmBasicBrowseBtn')?.addEventListener('click', async () => {
      if (appCtx.serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: appCtx.serverAdapter.client,
          title: t('选择安装媒介（.iso / .vhd / .vhdx）'),
          mode: 'file',
          ext: '.iso,.vhd,.vhdx',
          initialPath: d.path || DEFAULT_WIZARD_VM_PATH
        });
        if (!picked) return;
        await parseSourceFile(picked);
        renderVmAddView();
        return;
      }
      await parseSourceFile('D:\\ISOs\\Win11_24H2_ARM64.iso');
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-skip]').forEach((btn) => {
      btn.addEventListener('click', () => {
        appCtx.cancelVmAddCreation();
        d.sourceKind = 'empty';
        d.sourceFile = '';
        d.diskMode = 'new';
        d.isoPath = '';
        d.existingDiskPath = '';
        d.createDiffDisk = false;
        appCtx.state.vmAddLiveProbe = null;
        appCtx.state.vmAddError = '';
        appCtx.state.vmAddStep = 2;
        appCtx.state.vmAddConfigExpanded = false;
        renderVmAddView();
      });
    });
    document.getElementById('vmAddBackStep1Btn')?.addEventListener('click', () => {
      appCtx.cancelVmAddCreation(1);
      appCtx.state.vmAddError = '';
      renderVmAddView();
    });
    root.querySelectorAll('[data-vmadd-back-step1]').forEach((btn) => {
      btn.addEventListener('click', () => {
        appCtx.cancelVmAddCreation(1);
        appCtx.state.vmAddError = '';
        renderVmAddView();
      });
    });
    root.querySelectorAll('[data-vmadd-back-step2]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (appCtx.state.vmAddCreate?.partialCreation || appCtx.state.vmAddCreate?.status === 'creating') return;
        appCtx.cancelVmAddCreation(2);
        appCtx.state.vmAddError = '';
        if (appCtx.serverAdapter.isLive && d.sourceKind === 'iso' && d.isoPath) {
          appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
        }
        renderVmAddView();
      });
    });
    document.getElementById('vmAddToggleAdv')?.addEventListener('click', () => {
      appCtx.state.vmAddConfigExpanded = !appCtx.state.vmAddConfigExpanded;
      renderVmAddView();
    });
    const bindBarSlider = (id, min, max, stepSize, onVal, unit = '') => {
      const el = root.querySelector(`[data-vm-bar-slider="${id}"]`);
      const inputEl = root.querySelector(`[data-vm-energy-input="${id}"]`);
      const tipEl = root.querySelector(`[data-vm-energy-tooltip="${id}"]`);
      if (!el) return;
      let currentVal = Number(el.getAttribute('aria-valuenow')) || min;
      const syncInputReadout = (val) => {
        if (!inputEl) return;
        inputEl.value = String(val);
        inputEl.style.width = `${Math.max(2, String(val).length + 0.5)}ch`;
      };
      const syncUi = (val, keepTypedInput = false) => {
        const clamped = Math.max(min, Math.min(max, Math.round(val / stepSize) * stepSize));
        currentVal = clamped;
        const ratio = max <= min ? 0 : (clamped - min) / (max - min);
        el.style.setProperty('--energy-ratio', ratio.toFixed(4));
        el.setAttribute('aria-valuenow', String(clamped));
        if (tipEl) tipEl.textContent = unit ? `${clamped} ${unit}` : String(clamped);
        if (!keepTypedInput) syncInputReadout(clamped);
        onVal(clamped);
      };
      const updateFromClientX = (clientX) => {
        const rect = el.getBoundingClientRect();
        const pad = 7;
        const usable = Math.max(1, rect.width - pad * 2);
        const ratio = Math.max(0, Math.min(1, (clientX - rect.left - pad) / usable));
        syncUi(min + ratio * (max - min), false);
      };
      el.addEventListener('pointerdown', (e) => {
        if (el.classList.contains('is-disabled')) return;
        e.preventDefault();
        el.setPointerCapture(e.pointerId);
        el.classList.add('is-dragging');
        updateFromClientX(e.clientX);
        const onMove = (ev) => updateFromClientX(ev.clientX);
        const onUp = () => {
          el.classList.remove('is-dragging');
          el.removeEventListener('pointermove', onMove);
          el.removeEventListener('pointerup', onUp);
          el.removeEventListener('pointercancel', onUp);
        };
        el.addEventListener('pointermove', onMove);
        el.addEventListener('pointerup', onUp);
        el.addEventListener('pointercancel', onUp);
      });
      inputEl?.addEventListener('focus', () => {
        inputEl.select();
      });
      inputEl?.addEventListener('input', () => {
        const clean = inputEl.value.replace(/[^0-9]/g, '');
        if (inputEl.value !== clean) inputEl.value = clean;
        inputEl.style.width = `${Math.max(2, (clean || '0').length + 0.5)}ch`;
        if (clean !== '') {
          const parsed = parseInt(clean, 10);
          if (!Number.isNaN(parsed)) syncUi(parsed, true);
        }
      });
      inputEl?.addEventListener('blur', () => {
        syncInputReadout(currentVal);
      });
      inputEl?.addEventListener('change', () => {
        const parsed = parseInt(inputEl.value, 10);
        if (!Number.isNaN(parsed)) syncUi(parsed, false);
        else syncInputReadout(currentVal);
      });
      inputEl?.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          const parsed = parseInt(inputEl.value, 10);
          if (!Number.isNaN(parsed)) syncUi(parsed, false);
          else syncInputReadout(currentVal);
          el.focus();
        }
      });
    };
    bindBarSlider('cpu', 1, hostCpuMax, 1, (v) => { d.cpuCount = v; }, t('核'));
    bindBarSlider('mem', 1, hostMemMaxGb, 1, (v) => { d.memoryGb = v; d.memoryEdited = true; }, 'GB');
    bindBarSlider('disk', 20, 512, 1, (v) => { d.diskSizeGb = v; }, 'GB');
    document.getElementById('vmAddDynMemSwitch')?.addEventListener('click', () => {
      d.dynamicMemory = !d.dynamicMemory;
      if (d.dynamicMemory) d.nestedVirtualization = false;
      renderVmAddView();
    });
    document.getElementById('vmAddNestedSwitch')?.addEventListener('click', () => {
      d.nestedVirtualization = !d.nestedVirtualization;
      if (d.nestedVirtualization) d.dynamicMemory = false;
      renderVmAddView();
    });
    document.getElementById('vmAddSnapshotsSwitch')?.addEventListener('click', (e) => {
      d.snapshotsEnabled = !d.snapshotsEnabled;
      e.currentTarget.classList.toggle('on', d.snapshotsEnabled);
    });
    document.getElementById('vmAddDiffSwitch')?.addEventListener('click', () => {
      d.createDiffDisk = !d.createDiffDisk;
      renderVmAddView();
    });
    document.getElementById('vmAddEmptyDiskSelect')?.addEventListener('change', (e) => {
      d.diskMode = e.target.value;
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-disk-type]').forEach((btn) => {
      btn.addEventListener('click', () => {
        d.diskType = btn.getAttribute('data-vm-disk-type') || 'Dynamic';
        root.querySelectorAll('[data-vm-disk-type]').forEach((b) => {
          b.classList.toggle('active', b.getAttribute('data-vm-disk-type') === d.diskType);
        });
      });
    });
    document.getElementById('vmAddSwitchSelect')?.addEventListener('change', (e) => {
      const val = e.target.value;
      if (appCtx.serverAdapter.isLive) {
        d.switchId = val;
        const matched = liveSwitchList.find((s) => s.id === val);
        d.switchName = matched ? matched.name : '';
      } else {
        d.switchName = val;
      }
    });
    document.getElementById('vmAddVersionSelect')?.addEventListener('change', (e) => {
      d.version = e.target.value;
    });
    document.getElementById('vmAddSbTemplateSelect')?.addEventListener('change', (e) => {
      d.secureBootTemplate = e.target.value;
    });
    document.getElementById('vmAddIsolationSelect')?.addEventListener('change', (e) => {
      d.isolation = e.target.value;
      normalizeVmAddConstraints();
      renderVmAddView();
    });
    document.getElementById('vmAddIgvmPath')?.addEventListener('input', (e) => {
      d.igvmPath = e.target.value;
    });
    document.getElementById('vmAddPickIgvm')?.addEventListener('click', async () => {
      if (appCtx.serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: appCtx.serverAdapter.client,
          title: t('选择 OpenHCL IGVM 固件文件'),
          mode: 'file',
          ext: '.igvm,.bin,.img',
          initialPath: d.igvmPath || 'C:\\Windows\\System32'
        });
        if (!picked) return;
        d.igvmPath = picked;
        renderVmAddView();
        return;
      }
      d.igvmPath = 'C:\\Windows\\System32\\openhcl.igvm';
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-gen]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextGen = Number(btn.getAttribute('data-vm-gen')) || 2;
        if (appCtx.state.vmAddHostArch === 'arm64' && nextGen === 1) return;
        d.generation = nextGen;
        normalizeVmAddConstraints();
        if (d.sourceKind === 'iso' && d.isoPath) {
          if (appCtx.serverAdapter.isLive) {
            appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
          } else if (appCtx.state.vmAddLiveProbe && appCtx.state.vmAddLiveProbe.isoPath === d.isoPath) {
            appCtx.state.vmAddLiveProbe.generation = d.generation;
          }
        }
        renderVmAddView();
      });
    });
    document.getElementById('vmAddSbSwitch')?.addEventListener('click', () => {
      if (!isGen2 || isSbLockedByIsolation) return;
      d.secureBoot = !d.secureBoot;
      renderVmAddView();
    });
    document.getElementById('vmAddTpmSwitch')?.addEventListener('click', () => {
      if (!isGen2 || isTpmLockedByIsolation) return;
      d.tpm = !d.tpm;
      renderVmAddView();
    });
    const fileInput = document.getElementById('vmAddFileInput');
    fileInput?.addEventListener('change', async () => {
      const file = fileInput.files?.[0];
      if (!file) return;
      await parseSourceFile(file);
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-dropzone]').forEach((dropzone) => {
      dropzone.addEventListener('click', async (e) => {
        if (e.target === fileInput) return;
        if (appCtx.serverAdapter.isLive) {
          const picked = await openHostFsPicker({
            client: appCtx.serverAdapter.client,
            title: t('选择安装媒介（.iso / .vhd / .vhdx）'),
            mode: 'file',
            ext: '.iso,.vhd,.vhdx',
            initialPath: d.path || DEFAULT_WIZARD_VM_PATH
          });
          if (!picked) return;
          await parseSourceFile(picked);
          renderVmAddView();
          return;
        }
        fileInput?.click();
      });
      dropzone.addEventListener('dragover', (e) => {
        e.preventDefault();
        dropzone.classList.add('dragover');
      });
      dropzone.addEventListener('dragleave', () => dropzone.classList.remove('dragover'));
      dropzone.addEventListener('drop', async (e) => {
        e.preventDefault();
        dropzone.classList.remove('dragover');
        const files = e.dataTransfer?.files;
        if (!files || files.length === 0) return;
        if (files.length > 1) {
          appCtx.state.vmAddError = t('请选择单个 .iso、.vhd 或 .vhdx 文件');
          renderVmAddView();
          return;
        }
        await parseSourceFile(files[0]);
        renderVmAddView();
      });
    });

    document.getElementById('vmAddName')?.addEventListener('input', (e) => { d.name = e.target.value; });

    const vmAddOsFlyout = document.getElementById('vmAddOsFlyout');
    const vmAddOsSearch = document.getElementById('vmAddOsSearch');
    const vmAddOsGrid = document.getElementById('vmAddOsGrid');
    const renderVmAddOsGrid = (query = '') => {
      if (!vmAddOsGrid) return;
      const cur = (d.osType || 'Windows').toLowerCase();
      const q = query.trim().toLowerCase();
      const list = q ? OS_TYPES.filter((n) => n.toLowerCase().includes(q)) : OS_TYPES;
      if (list.length === 0) {
        vmAddOsGrid.innerHTML = `<div class="os-picker-empty">${t('未找到匹配的系统')}</div>`;
        return;
      }
      vmAddOsGrid.innerHTML = list.map((name) => {
        const selected = name.toLowerCase() === cur ? ' selected' : '';
        return `<button type="button" class="os-picker-item${selected}" data-vmadd-pick-os="${name}" title="${name}">
          <img class="os-picker-item-img" src="/ui-design/os/${name}.svg" alt="" />
          <span class="os-picker-item-label">${name}</span>
        </button>`;
      }).join('');
      vmAddOsGrid.querySelectorAll('[data-vmadd-pick-os]').forEach((btn) => {
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          const picked = btn.getAttribute('data-vmadd-pick-os');
          if (!picked) return;
          d.osType = picked;
          d.secureBootTemplate = appCtx.getRecommendedSecureBootTemplate(picked);
          const img = document.getElementById('vmAddOsImg');
          const lbl = document.getElementById('vmAddOsLabel');
          const tplSelect = document.getElementById('vmAddSbTemplateSelect');
          if (img) img.src = `/ui-design/os/${picked}.svg`;
          if (lbl) lbl.textContent = picked;
          if (tplSelect) tplSelect.value = d.secureBootTemplate;
          if (vmAddOsFlyout) vmAddOsFlyout.hidden = true;
        });
      });
    };
    const positionVmAddOsFlyout = () => {
      const iconBtn = document.getElementById('vmAddIconBtn');
      if (!vmAddOsFlyout || !iconBtn || vmAddOsFlyout.hidden) return;
      const btnRect = iconBtn.getBoundingClientRect();
      const cardRect = iconBtn.closest('.vm-add-name-card')?.getBoundingClientRect() || btnRect;
      const flyoutW = Math.min(440, Math.max(260, window.innerWidth - 24));
      const left = Math.max(12, Math.min(cardRect.left, window.innerWidth - flyoutW - 12));
      const availBelow = Math.floor(window.innerHeight - btnRect.bottom - 18);
      const availAbove = Math.floor(btnRect.top - 18);
      const openUp = availBelow < 220 && availAbove > availBelow;
      const availH = openUp ? availAbove : availBelow;
      const gridMaxH = Math.max(140, Math.min(336, availH - 76));
      vmAddOsFlyout.style.width = `${flyoutW}px`;
      vmAddOsFlyout.style.left = `${Math.round(left)}px`;
      vmAddOsFlyout.style.right = 'auto';
      if (vmAddOsGrid) vmAddOsGrid.style.maxHeight = `${gridMaxH}px`;
      if (openUp) {
        vmAddOsFlyout.style.top = 'auto';
        vmAddOsFlyout.style.bottom = `${Math.round(window.innerHeight - btnRect.top + 6)}px`;
      } else {
        vmAddOsFlyout.style.bottom = 'auto';
        vmAddOsFlyout.style.top = `${Math.round(btnRect.bottom + 6)}px`;
      }
    };
    const toggleVmAddOsPicker = (e) => {
      e.stopPropagation();
      if (!vmAddOsFlyout) return;
      const willOpen = vmAddOsFlyout.hidden;
      vmAddOsFlyout.hidden = !willOpen;
      if (willOpen) {
        if (vmAddOsSearch) vmAddOsSearch.value = '';
        renderVmAddOsGrid('');
        positionVmAddOsFlyout();
        vmAddOsSearch?.focus();
      }
    };
    document.getElementById('vmAddIconBtn')?.addEventListener('click', toggleVmAddOsPicker);
    vmAddOsFlyout?.addEventListener('click', (e) => e.stopPropagation());
    vmAddOsSearch?.addEventListener('input', () => renderVmAddOsGrid(vmAddOsSearch.value));
    vmAddOsSearch?.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && vmAddOsFlyout) vmAddOsFlyout.hidden = true;
    });
    if (vmAddOsFlyout) {
      root.querySelector('.vm-add-scroll')?.addEventListener('scroll', () => {
        if (!vmAddOsFlyout.hidden) positionVmAddOsFlyout();
      }, { passive: true });
    }
    if (root.dataset.vmAddOutsideBound !== '1') {
      root.dataset.vmAddOutsideBound = '1';
      document.addEventListener('click', (e) => {
        const flyout = document.getElementById('vmAddOsFlyout');
        if (flyout && !flyout.hidden && !e.target?.closest?.('#vmAddOsFlyout, #vmAddIconBtn')) {
          flyout.hidden = true;
        }
      });
    }
    document.getElementById('vmAddPath')?.addEventListener('input', (e) => {
      d.path = e.target.value;
      d.manualPathEdited = true;
    });
    document.getElementById('vmAddPickPath')?.addEventListener('click', async () => {
      if (appCtx.serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: appCtx.serverAdapter.client,
          title: t('选择虚拟机存放位置'),
          mode: 'dir',
          initialPath: d.path || DEFAULT_WIZARD_VM_PATH
        });
        if (!picked) return;
        d.path = picked;
        d.manualPathEdited = true;
        renderVmAddView();
        return;
      }
      const idx = appCtx.UNIFIED_VM_PATH_FALLBACKS.indexOf(d.path);
      d.path = appCtx.UNIFIED_VM_PATH_FALLBACKS[(idx + 1) % appCtx.UNIFIED_VM_PATH_FALLBACKS.length];
      d.manualPathEdited = true;
      renderVmAddView();
    });

    document.getElementById('vmAddSubmit')?.addEventListener('click', () => {
      if (appCtx.serverAdapter.isLive && appCtx.state.vmAddLiveOptionsPending) return;
      appCtx.startVmAddCreationRun(appCtx.state.vmAddCreate.simOutcome || 'success', { loop: false });
    });

    document.getElementById('vmAddCreateBackBtn')?.addEventListener('click', () => {
      if (appCtx.state.vmAddCreate?.partialCreation) return;
      appCtx.cancelVmAddCreation(2);
      appCtx.state.vmAddError = '';
      if (appCtx.serverAdapter.isLive && d.sourceKind === 'iso' && d.isoPath) {
        appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
      }
      renderVmAddView();
    });
    document.getElementById('vmAddCreateRetryBtn')?.addEventListener('click', () => {
      if (appCtx.state.vmAddCreate?.partialCreation) return;
      appCtx.state.vmAddError = '';
      appCtx.startVmAddCreationRun(appCtx.state.vmAddCreate.simOutcome || 'success', { loop: false });
    });
    const closeWizardToVm = ({ keepInstalling = false } = {}) => {
      if (!appCtx.serverAdapter.isLive && appCtx.state.vmAddCreate.status === 'success' && !appCtx.state.vmAddCreate.createdVmId && appCtx.state.vmAddCreate.pendingSnap) {
        const committedId = appCtx.commitCreatedDemoVm(appCtx.state.vmAddCreate.pendingSnap);
        appCtx.state.vmAddCreate.createdVmId = committedId;
        appCtx.state.vmAddCreate.pendingSnap = null;
        appCtx.state.selectedVmId = committedId;
      }
      const targetId = appCtx.state.vmAddCreate.createdVmId || appCtx.state.selectedVmId;
      const vm = appCtx.activeVms.find((item) => item.id === targetId) || appCtx.activeVms[0];
      appCtx.clearVmAddCreationTimers();
      if (!keepInstalling) {
        appCtx.clearVmAddInstallTimers();
        if (appCtx.serverAdapter.isLive && targetId && appCtx.state.vmAddStep === 4) {
          if (appCtx.state.vmAddInstall.phase === 'installing') {
            void appCtx.serverAdapter.exitUnattendedInstall(targetId).catch(() => {});
          } else if (appCtx.state.vmAddInstall.phase === 'error') {
            const dismissFn = appCtx.serverAdapter.dismissFailedUnattendedInstall || appCtx.serverAdapter.exitUnattendedInstall;
            if (typeof dismissFn === 'function') {
              void dismissFn.call(appCtx.serverAdapter, targetId).catch(() => {});
            }
          }
        }
        appCtx.releaseLiveCreationReceipt();
        appCtx.state.vmAddInstall.phase = 'config';
        appCtx.state.vmAddInstall.loopPreview = false;
        appCtx.state.vmAddInstall.progress = 0;
        appCtx.state.vmAddInstall.stageText = '';
        appCtx.state.vmAddInstall.errorMessage = '';
      }
      if (vm) {
        appCtx.state.selectedVmId = vm.id;
        if (appCtx.serverAdapter.isLive) void appCtx.safeLoadVmDetails(vm.id);
        else appCtx.activateDemoVm(vm.id);
      }
      appCtx.state.activeTabKey = 'overview';
      appCtx.state.vmAddOpen = false;
      appCtx.state.vmAddStep = 1;
      appCtx.state.vmAddLiveProbe = null;
      appCtx.state.vmAddCreate.loopPreview = false;
      appCtx.state.vmAddCreate.status = 'idle';
      appCtx.state.vmAddCreate.partialCreation = false;
      appCtx.state.vmAddCreate.configurationIssues = [];
      appCtx.state.vmAddCreate.pendingSnap = null;
      syncVmAddVisibility();
      appCtx.renderVmList();
      appCtx.renderDashboardSummary();
      appCtx.renderActiveWorkspace();
    };

    document.getElementById('vmAddCreateDoneBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: false });
    });
    document.getElementById('vmAddCreateNextStep4Btn')?.addEventListener('click', () => {
      if (!appCtx.canUnattendInstall(d)) return;
      appCtx.clearVmAddCreationTimers();
      if (!appCtx.serverAdapter.isLive && appCtx.state.vmAddCreate.status === 'success' && !appCtx.state.vmAddCreate.createdVmId && appCtx.state.vmAddCreate.pendingSnap) {
        const committedId = appCtx.commitCreatedDemoVm(appCtx.state.vmAddCreate.pendingSnap);
        appCtx.state.vmAddCreate.createdVmId = committedId;
        appCtx.state.vmAddCreate.pendingSnap = null;
        appCtx.state.selectedVmId = committedId;
        appCtx.renderVmList();
        appCtx.renderDashboardSummary();
      }
      if (appCtx.serverAdapter.isLive && d.isoPath) {
        appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
      }
      appCtx.ensureVmAddInstallDefaults();
      appCtx.state.vmAddInstall.phase = 'config';
      appCtx.state.vmAddInstall.loopPreview = false;
      appCtx.state.vmAddInstall.progress = 0;
      appCtx.state.vmAddInstall.stageText = '';
      appCtx.state.vmAddInstall.errorMessage = '';
      appCtx.state.vmAddStep = 4;
      renderVmAddView();
    });

    const syncVmAddUnattendValidationUi = () => {
      const msg = appCtx.validateVmAddUnattend(appCtx.state.vmAddInstall, appCtx.state.vmAddCreate.actualName || d.name || 'NewVM', unattendOpts?.selectedMeta || null);
      const banner = document.getElementById('vmAddUnattendErrorBanner');
      const errText = document.getElementById('vmAddUnattendErrorText');
      const startBtn = document.getElementById('vmAddUnattendStartBtn');
      if (banner) {
        banner.hidden = !msg;
        if (msg) {
          banner.classList.add('is-warning');
          banner.classList.remove('is-error');
          const badge = banner.querySelector('.winui-floating-banner-badge');
          if (badge) {
            badge.classList.add('is-warning');
            badge.style.width = '18px';
            badge.style.height = '18px';
            badge.style.borderRadius = '9px';
          }
          const icon = banner.querySelector('.winui-floating-banner-badge .fi');
          if (icon) {
            icon.innerHTML = '&#xF13C;';
            icon.style.fontSize = '18px';
          }
        }
      }
      if (errText) errText.textContent = msg;
      if (startBtn) startBtn.disabled = Boolean(msg);
      return msg;
    };

    document.getElementById('vmAddUnattendEdition')?.addEventListener('change', (e) => {
      appCtx.state.vmAddInstall.edition = e.target.value;
      renderVmAddView();
    });
    document.getElementById('vmAddUnattendLang')?.addEventListener('change', (e) => {
      appCtx.state.vmAddInstall.language = e.target.value;
    });
    document.getElementById('vmAddUnattendUser')?.addEventListener('input', (e) => {
      appCtx.state.vmAddInstall.username = e.target.value;
      syncVmAddUnattendValidationUi();
    });
    document.getElementById('vmAddUnattendPass')?.addEventListener('input', (e) => {
      appCtx.state.vmAddInstall.password = e.target.value;
      syncVmAddUnattendValidationUi();
    });
    document.getElementById('vmAddUnattendPassToggle')?.addEventListener('click', () => {
      const nextShow = !appCtx.state.vmAddInstall.showPassword;
      appCtx.state.vmAddInstall.showPassword = nextShow;
      const passEl = document.getElementById('vmAddUnattendPass');
      const toggleBtn = document.getElementById('vmAddUnattendPassToggle');
      if (passEl) {
        passEl.type = nextShow ? 'text' : 'password';
        passEl.focus();
      }
      if (toggleBtn) {
        toggleBtn.title = nextShow ? t('隐藏密码') : t('显示密码');
        const iconSpan = toggleBtn.querySelector('.fi');
        if (iconSpan) iconSpan.innerHTML = nextShow ? '&#xED1A;' : '&#xE7B3;';
      }
    });
    document.getElementById('vmAddUnattendBypass')?.addEventListener('click', () => {
      appCtx.state.vmAddInstall.bypassChecks = !appCtx.state.vmAddInstall.bypassChecks;
      renderVmAddView();
    });
    document.getElementById('vmAddUnattendAutoLogon')?.addEventListener('click', () => {
      appCtx.state.vmAddInstall.autoLogon = !appCtx.state.vmAddInstall.autoLogon;
      renderVmAddView();
    });
    document.getElementById('vmAddUnattendSkipBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: false });
    });
    document.getElementById('vmAddUnattendStartBtn')?.addEventListener('click', () => {
      if (syncVmAddUnattendValidationUi()) return;
      appCtx.startVmAddInstallRun({ loop: false });
    });
    document.getElementById('vmAddInstallBgBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: true });
    });
    document.getElementById('vmAddInstallDoneBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: false });
    });
    document.getElementById('vmAddInstallBackCfgBtn')?.addEventListener('click', () => {
      appCtx.cancelVmAddInstall();
      renderVmAddView();
    });
    document.getElementById('vmAddInstallBackToCfgChip')?.addEventListener('click', () => {
      appCtx.cancelVmAddInstall();
      renderVmAddView();
    });
    document.getElementById('vmAddInstallRetryBtn')?.addEventListener('click', () => {
      appCtx.startVmAddInstallRun({ loop: false });
    });
    document.getElementById('vmAddInstallLiveToggleBtn')?.addEventListener('click', () => {
      appCtx.state.vmAddInstall.livePreview = !appCtx.state.vmAddInstall.livePreview;
      try { localStorage.setItem('exhyperv.wow.installLivePreview', appCtx.state.vmAddInstall.livePreview ? '1' : '0'); } catch {}
      const btn = document.getElementById('vmAddInstallLiveToggleBtn');
      if (btn) {
        btn.title = appCtx.state.vmAddInstall.livePreview ? t('切换为简约图标') : t('展开实时画面');
        btn.innerHTML = `<span class="fi">${appCtx.state.vmAddInstall.livePreview ? '&#xED1A;' : '&#xE7B3;'}</span><span>${appCtx.state.vmAddInstall.livePreview ? t('简约图标') : t('实时画面')}</span>`;
      }
      appCtx.syncVmAddStep4LiveDom();
    });
    document.getElementById('vmAddInstallMonitorPreview')?.addEventListener('click', () => {
      const insNow = appCtx.state.vmAddInstall;
      if (insNow.phase !== 'installing') return;
      if (appCtx.isVmAddInstallLiveExpanded(insNow)) {
        document.getElementById('vmAddInstallConsoleBtn')?.click();
      } else {
        insNow.livePreview = true;
        try { localStorage.setItem('exhyperv.wow.installLivePreview', '1'); } catch {}
        const btn = document.getElementById('vmAddInstallLiveToggleBtn');
        if (btn) {
          btn.title = t('切换为简约图标');
          btn.innerHTML = `<span class="fi">&#xED1A;</span><span>${t('简约图标')}</span>`;
        }
        appCtx.syncVmAddStep4LiveDom();
      }
    });
    document.getElementById('vmAddInstallConsoleBtn')?.addEventListener('click', () => {
      const targetId = appCtx.state.vmAddCreate.createdVmId || appCtx.state.selectedVmId;
      const vm = appCtx.activeVms.find((item) => item.id === targetId) || appCtx.activeVms[0];
      if (appCtx.serverAdapter.isLive) {
        if (vm) {
          appCtx.state.selectedVmId = vm.id;
          appCtx.renderVmList();
          appCtx.renderDashboardSummary();
        }
        void appCtx.openVmConsole(appCtx.preferredConsoleMode());
        return;
      }
      if (vm) {
        vm.running = true;
        appCtx.state.selectedVmId = vm.id;
        appCtx.activateDemoVm(vm.id);
        appCtx.renderVmList();
        appCtx.renderDashboardSummary();
      }
      document.getElementById('vmConnectBtn')?.click();
    });

  }

  Object.assign(appCtx, {
    renderVmAddView,
    syncVmAddVisibility
  });

  function mount() {
    document.getElementById('vmAddBtn')?.addEventListener('click', () => {
      if (appCtx.state.vmAddOpen) {
        if (appCtx.state.vmAddStep === 3 && appCtx.state.vmAddCreate?.status === 'creating') {
          appCtx.showNotice(t('正在创建虚拟机，请等待创建完成后再关闭或切换界面'), 'warning');
        }
        return;
      }
      appCtx.state.vmAddOpen = true;
      if (appCtx.serverAdapter.isLive) {
        appCtx.ensureLiveVmCreationOptions();
      }
      const isBusyWizard = appCtx.state.vmAddCreate?.status === 'creating' || appCtx.state.vmAddInstall?.phase === 'installing';
      if (!isBusyWizard) {
        appCtx.cancelVmAddCreation(1);
        resetVmAddDraft();
      } else if (!appCtx.state.vmAddDraft.manualPathEdited) {
        appCtx.state.vmAddDraft.path = DEFAULT_WIZARD_VM_PATH;
      }
      renderVmAddView();
      syncVmAddVisibility();
    });

    document.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape' || !appCtx.state.vmAddOpen) return;
      const osFlyout = document.getElementById('vmAddOsFlyout');
      if (osFlyout && !osFlyout.hidden) return;
      if (typeof document.querySelector === 'function' && document.querySelector('[role="dialog"], .vm-delete-backdrop, .host-fs-backdrop')) {
        return;
      }
      if (appCtx.state.vmAddStep === 3 && appCtx.state.vmAddCreate?.status === 'creating') {
        e.preventDefault();
        e.stopPropagation();
        appCtx.showNotice(t('正在创建虚拟机，请等待创建完成后再关闭或切换界面'), 'warning');
        return;
      }
      e.preventDefault();
      appCtx.cancelVmAddCreation();
      appCtx.state.vmAddOpen = false;
      syncVmAddVisibility();
    });

    (() => {
      const searchBox = document.getElementById('vmSearchBox');
      if (!searchBox) return;
      const searchWrap = searchBox.parentElement;
      let clearBtn = document.getElementById('vmSearchClearBtn');
      if (!clearBtn && searchWrap) {
        clearBtn = document.createElement('button');
        clearBtn.type = 'button';
        clearBtn.id = 'vmSearchClearBtn';
        clearBtn.className = 'vm-search-clear-btn';
        clearBtn.hidden = true;
        clearBtn.setAttribute('aria-label', t('清除搜索'));
        clearBtn.title = t('清除搜索');
        clearBtn.innerHTML = '<span class="fi">&#xE711;</span>';
        searchWrap.appendChild(clearBtn);
      }
      const searchIcon = searchWrap?.querySelector('.vm-search-icon');
      const syncSearchIcons = () => {
        const hasVal = String(searchBox.value || '').length > 0;
        if (clearBtn) clearBtn.hidden = !hasVal;
        if (searchIcon) searchIcon.hidden = hasVal;
      };
      searchBox.addEventListener('input', (e) => {
        appCtx.state.searchQuery = e.target.value;
        syncSearchIcons();
        appCtx.renderVmList();
      });
      clearBtn?.addEventListener('click', () => {
        searchBox.value = '';
        appCtx.state.searchQuery = '';
        syncSearchIcons();
        appCtx.renderVmList();
        searchBox.focus();
      });
      syncSearchIcons();
    })();

    document.getElementById('vmPowerMainBtn')?.addEventListener('click', appCtx.toggleVmPower);

    document.getElementById('vmConnectBtn')?.addEventListener('click', () => appCtx.openVmConsole(appCtx.preferredConsoleMode()));
  }

  return { mount };
}
