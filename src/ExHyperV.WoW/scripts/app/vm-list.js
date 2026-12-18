/* VM sidebar list, groups, dialogs, context menus, and badge tooltips. */
import { t, tf, tk } from '../i18n.js';
import { VM_ITEMS } from '../ui-design-data.js';
import { openHostFsPicker } from '../host-fs-picker.js';
import { cleanupVmDeviceSessions } from '../devices/shared.js';

export function createVmList(appCtx) {
  let renamingVmId = null;

  let renamingGroupId = null;

  let vmGroupBadgeMode = 'collapsed';

 // 'collapsed' | 'always' | 'off'

  function buildDemoVmGroups(vms) {
    const list = Array.isArray(vms) ? vms : [];
    const byName = new Map();
    for (const vm of list) {
      const gName = String(vm?.groupName || '').trim();
      if (!gName || !vm?.id) continue;
      if (!byName.has(gName)) byName.set(gName, []);
      byName.get(gName).push(vm.id);
    }
    if (byName.size > 0) {
      return [...byName.entries()].map(([name, vmIds], idx) => ({
        id: `grp-fixture-${idx + 1}`,
        name,
        collapsed: false,
        vmIds
      }));
    }
    return [
      {
        id: 'grp-dev',
        name: tk('开发环境'),
        collapsed: false,
        vmIds: list[1] ? [list[1].id] : []
      }
    ];
  }

  const vmGroupsState = buildDemoVmGroups(appCtx.activeVms);

  function resetDemoVmGroups() {
    const next = buildDemoVmGroups(appCtx.activeVms?.length ? appCtx.activeVms : VM_ITEMS);
    vmGroupsState.splice(0, vmGroupsState.length, ...next.map((g) => ({
      ...g,
      name: g.id === 'grp-dev' ? t('开发环境') : g.name
    })));
  }

  function syncLiveVmGroups(rawGroups) {
    if (!appCtx.serverAdapter.isLive || !Array.isArray(rawGroups)) return;
    const collapsedMap = new Map(vmGroupsState.map((g) => [g.id, Boolean(g.collapsed)]));
    const nextGroups = rawGroups
      .filter((g) => String(g.kind || 'VirtualMachines').toLowerCase() !== 'managementcollection')
      .map((g) => ({
        id: g.id,
        name: g.name,
        collapsed: collapsedMap.get(g.id) || false,
        vmIds: Array.isArray(g.vms) ? [...g.vms] : []
      }));
    vmGroupsState.splice(0, vmGroupsState.length, ...nextGroups);
    if (!renamingVmId && !renamingGroupId) renderVmList();
  }

  function findGroupForVm(vmId) {
    return vmGroupsState.find((g) => g.vmIds.includes(vmId)) || null;
  }

  function moveVmToGroup(vmId, targetGroupId) {
    if (appCtx.serverAdapter.isLive) {
      const vmName = appCtx.activeVms.find(item => item.id === vmId)?.name || vmId;
      const curGrp = findGroupForVm(vmId);
      const nextTarget = targetGroupId || null;
      if ((curGrp?.id || null) === nextTarget) return;
      void appCtx.serverAdapter
        .moveVmGroup(
          [{ id: vmId, isGroup: false, sourceParentId: curGrp?.id || null }],
          nextTarget
        )
        .catch((err) => {
          appCtx.showNotice({ summary: tf('无法移动虚拟机“{0}”', vmName), detail: err?.message }, 'error');
        });
      return;
    }
    vmGroupsState.forEach((g) => {
      g.vmIds = g.vmIds.filter((id) => id !== vmId);
    });
    if (targetGroupId) {
      const target = vmGroupsState.find((g) => g.id === targetGroupId);
      if (target && !target.vmIds.includes(vmId)) {
        target.vmIds.push(vmId);
        target.collapsed = false;
      }
    }
    renderVmList();
  }

  function syncBodyDialogTheme(el) {
    if (!el) return;
    el.setAttribute('data-theme', appCtx.winEl.getAttribute('data-theme') || 'dark');
  }

  function formatDeleteFileBytes(bytes) {
    const n = Number(bytes);
    if (!Number.isFinite(n) || n < 0) return '';
    if (n >= 1024 ** 3) return `${(n / 1024 ** 3).toFixed(2).replace(/\.?0+$/, '')} GB`;
    if (n >= 1024 ** 2) return `${(n / 1024 ** 2).toFixed(2).replace(/\.?0+$/, '')} MB`;
    if (n >= 1024) return `${(n / 1024).toFixed(1).replace(/\.0$/, '')} KB`;
    return `${Math.round(n)} B`;
  }

  function showNewGroupDialog(vmId = null) {
    document.getElementById('vmNewGroupDialogBackdrop')?.remove();
    const defaultName = tf('新建分组 {0}', vmGroupsState.length + 1);
    const backdrop = document.createElement('div');
    backdrop.id = 'vmNewGroupDialogBackdrop';
    backdrop.className = 'vm-delete-backdrop';
    syncBodyDialogTheme(backdrop);
    backdrop.innerHTML = `
      <div class="vm-delete-dialog vm-new-group-dialog" role="dialog" aria-modal="true" aria-label="${appCtx.escapeHtmlText(t('新建分组'))}">
        <div class="vm-delete-body">
          <div class="vm-delete-title">${t('新建分组')}</div>
          <input type="text" class="winui-textbox" id="vmNewGroupNameInput" value="${appCtx.escapeHtmlText(defaultName)}" placeholder="${appCtx.escapeHtmlText(t('输入分组名称'))}" style="width:100%;height:32px;" />
        </div>
        <div class="vm-delete-footer is-equal-buttons">
          <button type="button" class="winui-btn accent" id="vmNewGroupConfirmBtn">${t('创建')}</button>
          <button type="button" class="winui-btn" id="vmNewGroupCancelBtn">${t('取消')}</button>
        </div>
      </div>
    `;
    document.body.appendChild(backdrop);
    const input = /** @type {HTMLInputElement | null} */ (document.getElementById('vmNewGroupNameInput'));
    const confirmBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('vmNewGroupConfirmBtn'));
    const cancelBtn = document.getElementById('vmNewGroupCancelBtn');
    const close = () => backdrop.remove();
    const syncState = () => {
      if (confirmBtn) confirmBtn.disabled = !String(input?.value || '').trim();
    };
    const submit = async () => {
      const clean = String(input?.value || '').trim();
      if (!clean) return;
      close();
      if (appCtx.serverAdapter.isLive) {
        try {
          const createdId = await appCtx.serverAdapter.createVmGroup(clean, 'VirtualMachines', null);
          if (vmId && createdId) {
            const curGrp = findGroupForVm(vmId);
            await appCtx.serverAdapter.moveVmGroup(
              [{ id: vmId, isGroup: false, sourceParentId: curGrp?.id || null }],
              createdId
            );
          }
          renderVmList();
        } catch (err) {
          appCtx.showNotice({ summary: tf('无法创建分组“{0}”', clean), detail: err?.message }, 'error');
        }
        return;
      }
      createGroupWithOptionalVm(clean, vmId);
    };
    input?.addEventListener('input', syncState);
    input?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); void submit(); }
      else if (e.key === 'Escape') { e.preventDefault(); close(); }
    });
    confirmBtn?.addEventListener('click', () => { void submit(); });
    cancelBtn?.addEventListener('click', close);
    syncState();
    requestAnimationFrame(() => {
      if (input) { input.focus(); input.select(); }
    });
  }

  function createGroupWithOptionalVm(name, vmId = null) {
    const clean = String(name || '').trim() || tf('新建分组 {0}', vmGroupsState.length + 1);
    const newGrp = {
      id: `grp-${Date.now().toString(16)}`,
      name: clean,
      collapsed: false,
      vmIds: []
    };
    vmGroupsState.push(newGrp);
    if (vmId) moveVmToGroup(vmId, newGrp.id);
    else renderVmList();
    return newGrp;
  }

  function closeVmListContextMenu() {
    const existing = document.getElementById('vmListContextMenu');
    if (existing) existing.remove();
  }

  function showDeleteVmDialog(vm) {
    document.getElementById('vmDeleteDialogBackdrop')?.remove();
    if (!vm) return;

    const isLive = appCtx.serverAdapter.isLive;
    let deleteDisks = false;
    let previewLoading = false;
    let previewLoaded = false;
    let previewError = '';
    let previewData = null;

    const backdrop = document.createElement('div');
    backdrop.id = 'vmDeleteDialogBackdrop';
    backdrop.className = 'vm-delete-backdrop';
    syncBodyDialogTheme(backdrop);

    const mockFiles = [
      { path: `D:\\Hyper-V\\VMs\\${vm.name}\\Virtual Hard Disks\\${vm.name}.vhdx`, sizeText: vm.disks?.[0]?.fileSizeText || '24.6 GB' },
      { path: `D:\\Hyper-V\\VMs\\${vm.name}\\Virtual Machines\\${vm.id}.vmcx`, sizeText: '64 KB' }
    ];

    const ensureLivePurgePreview = async () => {
      if (!isLive || previewLoading || previewLoaded) return;
      previewLoading = true;
      previewError = '';
      renderDialog();
      try {
        previewData = await appCtx.serverAdapter.previewVmPurge(vm.id);
        previewLoaded = true;
      } catch (err) {
        previewError = err?.message || t('无法预览待删除文件清单');
      } finally {
        previewLoading = false;
        if (backdrop.isConnected) renderDialog();
      }
    };

    const normalizePreviewEntry = (entry) => {
      if (typeof entry === 'string') return { path: entry, sizeText: '' };
      const p = String(entry?.Path ?? entry?.path ?? entry?.FilePath ?? entry?.filePath ?? '');
      const rawBytes = entry?.SizeBytes ?? entry?.sizeBytes ?? entry?.Length ?? entry?.length;
      return { path: p, sizeText: rawBytes != null ? formatDeleteFileBytes(rawBytes) : '' };
    };

    const buildLiveFilesHtml = () => {
      if (previewLoading) {
        return `<div class="vm-delete-files"><div class="vm-delete-file-row"><span class="vm-delete-file-path">${t('正在检查关联磁盘与配置文件…')}</span></div></div>`;
      }
      if (previewError) {
        return `<div class="vm-delete-files"><div class="vm-delete-file-row"><span class="vm-delete-file-path">${appCtx.escapeHtmlText(previewError)}</span></div></div>`;
      }
      const cfgFiles = previewData?.ConfigFiles ?? previewData?.configFiles ?? [];
      const diskFiles = previewData?.DiskFiles ?? previewData?.diskFiles ?? [];
      const sizeMap = previewData?.FileSizes ?? previewData?.fileSizes ?? null;
      const rows = [
        ...diskFiles.map(normalizePreviewEntry),
        ...cfgFiles.map(normalizePreviewEntry)
      ].filter((r) => r.path).map((r) => {
        if (!r.sizeText && sizeMap && sizeMap[r.path] != null) {
          r.sizeText = formatDeleteFileBytes(sizeMap[r.path]);
        }
        return r;
      });
      const rowsHtml = rows.length > 0
        ? rows.map((f) => `
            <div class="vm-delete-file-row">
              <span class="vm-delete-file-path" title="${appCtx.escapeHtmlText(f.path)}">${appCtx.escapeHtmlText(f.path)}</span>
              ${f.sizeText ? `<span class="vm-delete-file-size">${appCtx.escapeHtmlText(f.sizeText)}</span>` : ''}
            </div>
          `).join('')
        : `<div class="vm-delete-file-row"><span class="vm-delete-file-path">${t('未检测到可删除的专属磁盘或配置文件')}</span></div>`;
      return `<div class="vm-delete-files">${rowsHtml}</div>`;
    };

    const renderDialog = () => {
      const filesSectionHtml = !deleteDisks
        ? ''
        : isLive
          ? buildLiveFilesHtml()
          : `
            <div class="vm-delete-files">
              ${mockFiles.map((f) => `
                <div class="vm-delete-file-row">
                  <span class="vm-delete-file-path" title="${appCtx.escapeHtmlText(f.path)}">${appCtx.escapeHtmlText(f.path)}</span>
                  <span class="vm-delete-file-size">${appCtx.escapeHtmlText(f.sizeText)}</span>
                </div>
              `).join('')}
            </div>
          `;

      backdrop.innerHTML = `
        <div class="vm-delete-dialog" role="dialog" aria-modal="true">
          <div class="vm-delete-body">
            <div class="vm-delete-title">${tf('删除虚拟机“{0}”？', appCtx.escapeHtmlText(vm.name))}</div>
            <label class="vm-add-radio">
              <input type="checkbox" id="vmDeleteDiskCheck" ${deleteDisks ? 'checked' : ''} />
              ${t('同时删除关联的虚拟磁盘与配置文件（不可恢复）')}
            </label>
            ${filesSectionHtml}
          </div>
          <div class="vm-delete-footer is-equal-buttons">
            <button type="button" class="vm-delete-danger-btn" id="vmDeleteConfirmBtn">
              ${deleteDisks ? t('确认彻底删除') : t('确认删除')}
            </button>
            <button type="button" class="vm-add-btn-sm" id="vmDeleteCancelBtn">${t('取消')}</button>
          </div>
        </div>
      `;

      document.getElementById('vmDeleteDiskCheck')?.addEventListener('change', (e) => {
        deleteDisks = Boolean((/** @type {HTMLInputElement} */ (e.target)).checked);
        renderDialog();
        if (deleteDisks && isLive) {
          void ensureLivePurgePreview();
        }
      });
      document.getElementById('vmDeleteCancelBtn')?.addEventListener('click', () => {
        backdrop.remove();
      });
      document.getElementById('vmDeleteConfirmBtn')?.addEventListener('click', () => {
        const visibleIds = Array.from(document.querySelectorAll('#vmListContainer [data-vm-id]')).map((el) => el.getAttribute('data-vm-id'));
        const prevVisibleIdx = visibleIds.indexOf(vm.id);
        const shouldPurge = deleteDisks;
        backdrop.remove();
        if (isLive) {
          appCtx.state.deletingVmIds.add(vm.id);
          void appCtx.serverAdapter.deleteVm(vm.id, vm.name, shouldPurge)
            .then(() => {
              appCtx.clearLiveVmScreenshotCache(vm.id);
              if (appCtx.state.selectedVmId === vm.id && appCtx.activeVms.length > 0) {
                const nextIdx = Math.max(0, Math.min(prevVisibleIdx >= 0 ? prevVisibleIdx : 0, appCtx.activeVms.length - 1));
                appCtx.state.selectedVmId = appCtx.activeVms[nextIdx]?.id || appCtx.activeVms[0]?.id || '';
              }
            })
            .catch((err) => {
              appCtx.showNotice({ summary: tf('无法删除虚拟机“{0}”', vm.name), detail: err?.message }, 'error');
            })
            .finally(() => {
              appCtx.state.deletingVmIds.delete(vm.id);
            });
          return;
        }
        const idx = appCtx.activeVms.findIndex((item) => item.id === vm.id);
        if (idx >= 0) appCtx.activeVms.splice(idx, 1);
        vmGroupsState.forEach((g) => {
          g.vmIds = g.vmIds.filter((id) => id !== vm.id);
        });
        if (appCtx.state.selectedVmId === vm.id) {
          const remainingIds = visibleIds.filter((id) => id !== vm.id && appCtx.activeVms.some((v) => v.id === id));
          const fallbackIdx = Math.max(0, Math.min(prevVisibleIdx >= 0 ? prevVisibleIdx : 0, remainingIds.length - 1));
          appCtx.state.selectedVmId = remainingIds[fallbackIdx] || appCtx.activeVms[0]?.id || null;
        }
        appCtx.syncVmAddVisibility();
        renderVmList();
        appCtx.renderDashboardSummary();
        appCtx.renderActiveWorkspace();
      });
    };

    document.body.appendChild(backdrop);
    renderDialog();
  }

  function showGroupContextMenu(grp, clientX, clientY) {
    closeVmListContextMenu();
    if (!grp) return;
    const menu = document.createElement('div');
    menu.id = 'vmListContextMenu';
    menu.className = 'cp-ctx-menu vm-list-ctx-menu';
    menu.innerHTML = `
      <button type="button" class="cp-ctx-item" data-grp-ctx="rename">
        <span class="fi">&#xE8AC;</span><span>${t('重命名分组')}</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item is-danger" data-grp-ctx="dissolve">
        <span class="fi">&#xE74D;</span><span>${t('解散分组')}</span>
      </button>
    `;
    document.body.appendChild(menu);
    const rect = menu.getBoundingClientRect();
    menu.style.left = `${Math.max(8, Math.min(clientX, window.innerWidth - rect.width - 8))}px`;
    menu.style.top = `${Math.max(8, Math.min(clientY, window.innerHeight - rect.height - 8))}px`;

    menu.querySelectorAll('[data-grp-ctx]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const act = btn.getAttribute('data-grp-ctx');
        closeVmListContextMenu();
        if (act === 'rename') {
          renamingGroupId = grp.id;
          renderVmList();
          const input = /** @type {HTMLInputElement | null} */ (document.getElementById('vmGroupInlineRenameInput'));
          if (input) { input.focus(); input.select(); }
        } else if (act === 'dissolve') {
          if (appCtx.serverAdapter.isLive) {
            void appCtx.serverAdapter
              .deleteVmGroup(grp.id)
              .catch((err) => appCtx.showNotice({ summary: tf('无法解散分组“{0}”', grp.name), detail: err?.message }, 'error'));
            return;
          }
          const idx = vmGroupsState.findIndex((g) => g.id === grp.id);
          if (idx >= 0) vmGroupsState.splice(idx, 1);
          renderVmList();
        }
      });
    });
  }

  function showListBlankContextMenu(clientX, clientY) {
    closeVmListContextMenu();
    const menu = document.createElement('div');
    menu.id = 'vmListContextMenu';
    menu.className = 'cp-ctx-menu vm-list-ctx-menu';
    menu.innerHTML = `
      <button type="button" class="cp-ctx-item" data-blank-ctx="new-group">
        <span class="fi">&#xE8F4;</span><span>${t('新建分组…')}</span>
      </button>
      ${vmGroupsState.length > 0 ? `
        <div class="cp-ctx-sep"></div>
        <button type="button" class="cp-ctx-item" data-blank-ctx="expand-all">
          <span class="fi">&#xE70D;</span><span>${t('全部展开')}</span>
        </button>
        <button type="button" class="cp-ctx-item" data-blank-ctx="collapse-all">
          <span class="fi">&#xE76C;</span><span>${t('全部折叠')}</span>
        </button>
      ` : ''}
    `;
    document.body.appendChild(menu);
    const rect = menu.getBoundingClientRect();
    menu.style.left = `${Math.max(8, Math.min(clientX, window.innerWidth - rect.width - 8))}px`;
    menu.style.top = `${Math.max(8, Math.min(clientY, window.innerHeight - rect.height - 8))}px`;

    menu.querySelectorAll('[data-blank-ctx]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const act = btn.getAttribute('data-blank-ctx');
        closeVmListContextMenu();
        if (act === 'new-group') {
          showNewGroupDialog(null);
        } else if (act === 'expand-all') {
          vmGroupsState.forEach((g) => { g.collapsed = false; });
          renderVmList();
        } else if (act === 'collapse-all') {
          vmGroupsState.forEach((g) => { g.collapsed = true; });
          renderVmList();
        }
      });
    });
  }

  function showVmListContextMenu(vm, clientX, clientY) {
    closeVmListContextMenu();
    if (!vm) return;

    const menu = document.createElement('div');
    menu.id = 'vmListContextMenu';
    menu.className = 'cp-ctx-menu vm-list-ctx-menu';
    const currentGroup = findGroupForVm(vm.id);

    menu.innerHTML = `
      <button type="button" class="cp-ctx-item" data-vm-ctx="power">
        <span class="fi">&#xE7E8;</span><span>${vm.running ? t('关机') : t('启动')}</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <div class="cp-ctx-item-wrap">
        <button type="button" class="cp-ctx-item" style="width:100%;">
          <span class="fi">&#xE8B7;</span><span>${t('移动到分组')}</span><span class="fi cp-ctx-item-arrow">&#xE76C;</span>
        </button>
        <div class="cp-ctx-menu vm-ctx-submenu">
          ${vmGroupsState.map((g) => `
            <button type="button" class="cp-ctx-item" data-vm-move-grp="${appCtx.escapeHtmlText(g.id)}">
              <span class="fi">${currentGroup?.id === g.id ? '&#xE73E;' : ''}</span><span>${appCtx.escapeHtmlText(g.name)}</span>
            </button>
          `).join('')}
          ${currentGroup ? `
            <div class="cp-ctx-sep"></div>
            <button type="button" class="cp-ctx-item" data-vm-move-grp="">
              <span class="fi">&#xE711;</span><span>${t('移出分组')}</span>
            </button>
          ` : ''}
          ${vmGroupsState.length > 0 ? '<div class="cp-ctx-sep"></div>' : ''}
          <button type="button" class="cp-ctx-item" data-vm-new-grp="true">
            <span class="fi">&#xE710;</span><span>${t('新建分组…')}</span>
          </button>
        </div>
      </div>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item" data-vm-ctx="open-folder">
        <span class="fi">&#xE838;</span><span>${t('打开文件夹')}</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item" data-vm-ctx="rename">
        <span class="fi">&#xE8AC;</span><span>${t('重命名')}</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item is-danger" data-vm-ctx="delete" ${appCtx.state.deletingVmIds?.has(vm.id) ? 'disabled' : ''}>
        <span class="fi">&#xE74D;</span><span>${t('删除')}</span>
      </button>
    `;

    document.body.appendChild(menu);
    const rect = menu.getBoundingClientRect();
    const x = Math.min(clientX, window.innerWidth - rect.width - 8);
    const y = Math.min(clientY, window.innerHeight - rect.height - 8);
    menu.style.left = `${Math.max(8, x)}px`;
    menu.style.top = `${Math.max(8, y)}px`;

    menu.querySelectorAll('[data-vm-move-grp]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const targetId = btn.getAttribute('data-vm-move-grp') || null;
        closeVmListContextMenu();
        moveVmToGroup(vm.id, targetId);
      });
    });

    menu.querySelector('[data-vm-new-grp]')?.addEventListener('click', (e) => {
      e.stopPropagation();
      closeVmListContextMenu();
      showNewGroupDialog(vm.id);
    });

    menu.querySelectorAll('[data-vm-ctx]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const action = btn.getAttribute('data-vm-ctx');
        closeVmListContextMenu();

        if (action === 'power') {
          if (!selectVmById(vm.id)) return;
          appCtx.toggleVmPower();
        } else if (action === 'open-folder') {
          if (appCtx.serverAdapter.isLive) {
            void (async () => {
              let pathVal = vm.configPath || '';
              if (!pathVal) {
                const detail = await appCtx.safeLoadVmDetails(vm.id);
                pathVal = detail?.configurationFilePath || vm.configPath || '';
              }
              if (!pathVal) {
                appCtx.showNotice(tf('找不到“{0}”的配置文件路径', vm.name), 'error');
                return;
              }
              navigator.clipboard?.writeText(pathVal).catch(() => {});
              const sepIdx = Math.max(pathVal.lastIndexOf('\\'), pathVal.lastIndexOf('/'));
              await openHostFsPicker({
                client: appCtx.serverAdapter.client,
                title: tf('配置文件目录（{0}）', vm.name),
                mode: 'file',
                initialPath: sepIdx > 0 ? pathVal.slice(0, sepIdx) : pathVal
              });
            })();
            return;
          }
          appCtx.showNotice(tf('将打开“{0}”的配置文件夹', vm.name), 'info');
        } else if (action === 'rename') {
          renamingVmId = vm.id;
          renderVmList();
          const input = /** @type {HTMLInputElement | null} */ (document.getElementById('vmInlineRenameInput'));
          if (input) {
            input.focus();
            input.select();
          }
        } else if (action === 'delete') {
          showDeleteVmDialog(vm);
        }
      });
    });
  }

  function selectVmById(vmId, reselect = false) {
    const { state } = appCtx;
    if (state.vmAddOpen && state.vmAddCreate?.status === 'creating') {
      appCtx.showNotice(t('虚拟机正在创建，请等创建完成后再离开'), 'warning');
      return false;
    }
    if (!reselect && state.selectedVmId === vmId) return true;
    cleanupVmDeviceSessions(appCtx.state, appCtx.setPageTabsTrailingAction);
    state.vmAddOpen = false;
    appCtx.syncVmAddVisibility();
    state.selectedVmId = vmId;
    state.selectedGpuIdx = 0;
    state.selectedDiskIdx = 0;
    state.selectedNetIdx = 0;
    state.storageMode = 'list';
    state.storageInlineEditIdx = null;
    state.nicMode = 'list';
    state.vtpmMode = 'main';
    state.vtpmSettingsTab = 'keys';
    state.vtpmConfirmDisable = false;
    state.gpuScenario = 'normal';
    state.gpuSelectedRebindId = '';
    state.ribbonComboOpen = false;
    appCtx.notifyParentHostState();
    const isLive = appCtx.serverAdapter.isLive;
    if (isLive) appCtx.applyVmDetailToState(vmId);
    else appCtx.activateDemoVm(vmId);
    renderVmList();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
    appCtx.syncTelemetryTarget();
    if (isLive) void appCtx.safeLoadVmDetails(vmId);
    return true;
  }

  // 1. Render Left VM List (VirtualMachinesPage.xaml lines 15-38)
  function renderVmList() {
    const container = document.getElementById('vmListContainer');
    if (!container) return;
    const q = appCtx.state.searchQuery.trim().toLowerCase();
    const sortVms = (list) =>
      [...list].sort((a, b) => {
        const aRun = a.running ? 0 : 1;
        const bRun = b.running ? 0 : 1;
        if (aRun !== bRun) return aRun - bRun;
        return String(a.name || '').localeCompare(String(b.name || ''), undefined, { sensitivity: 'base' });
      });
    const filtered = sortVms(
      appCtx.activeVms.filter(
        (vm) =>
          !q ||
          String(vm.name || '').toLowerCase().includes(q) ||
          String(vm.id || '').toLowerCase().includes(q)
      )
    );
    const filteredById = new Map(filtered.map((vm) => [vm.id, vm]));

    const vmRowIconHtml =
      '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false" style="display:block;flex-shrink:0;">' +
      '<path fill="currentColor" fill-rule="evenodd" d="M 3.283 1.476 H 12.717 A 2.444 2.444 0 0 1 15.161 3.92 V 8.892 A 2.444 2.444 0 0 1 12.717 11.336 H 8.574 V 13.164 H 11.188 A 0.574 0.574 0 0 1 11.188 14.311 H 4.812 A 0.574 0.574 0 0 1 4.812 13.164 H 7.426 V 11.336 H 3.283 A 2.444 2.444 0 0 1 0.839 8.892 V 3.92 A 2.444 2.444 0 0 1 3.283 1.476 Z M 3.282 2.624 A 1.296 1.296 0 0 0 1.986 3.92 V 8.893 A 1.296 1.296 0 0 0 3.282 10.189 H 12.718 A 1.296 1.296 0 0 0 14.014 8.893 V 3.92 A 1.296 1.296 0 0 0 12.718 2.624 Z" />' +
      '</svg>';
    const renderVmRowHtml = (vm, inGroup) => {
      const selected = vm.id === appCtx.state.selectedVmId;
      const isRenaming = vm.id === renamingVmId;
      return `
        <div class="vm-listitem ${selected ? 'selected' : ''} ${inGroup ? 'in-group' : ''}" data-vm-id="${appCtx.escapeHtmlText(vm.id)}" title="${appCtx.escapeHtmlText(vm.name)}" draggable="${!isRenaming}">
          <span class="vm-state-ellipse ${vm.running ? 'running' : ''}"></span>
          <span class="fi fi-vec vm-item-glyph">${vmRowIconHtml}</span>
          ${isRenaming
            ? `<input type="text" class="vm-rename-input" id="vmInlineRenameInput" value="${appCtx.escapeHtmlText(vm.name)}" />`
            : `<span class="vm-item-name">${appCtx.escapeHtmlText(vm.name)}</span>`}
        </div>
      `;
    };

    const groupedVmIds = new Set();
    let html = '';

    vmGroupsState.forEach((grp) => {
      const members = sortVms(grp.vmIds.map((id) => filteredById.get(id)).filter(Boolean));
      members.forEach((m) => groupedVmIds.add(m.id));
      if (q && members.length === 0) return;

      const isGrpRenaming = grp.id === renamingGroupId;
      const showCount = Boolean(grp.collapsed && !q);
      html += `
        <div class="vm-group-header" data-grp-id="${appCtx.escapeHtmlText(grp.id)}" title="${appCtx.escapeHtmlText(t(grp.name))}">
          <span class="fi vm-group-chevron">${grp.collapsed && !q ? '&#xE76C;' : '&#xE70D;'}</span>
          <span class="fi vm-group-icon">&#xE8B7;</span>
          ${isGrpRenaming
            ? `<input type="text" class="vm-rename-input" id="vmGroupInlineRenameInput" value="${appCtx.escapeHtmlText(grp.name)}" />`
            : `<span class="vm-group-name">${appCtx.escapeHtmlText(t(grp.name))}</span>`}
          ${showCount ? `<span class="vm-group-count">${members.length}</span>` : ''}
        </div>
      `;
      if (!grp.collapsed || q) {
        html += members.map((m) => renderVmRowHtml(m, true)).join('');
      }
    });

    const ungrouped = filtered.filter((vm) => !groupedVmIds.has(vm.id));
    html += ungrouped.map((vm) => renderVmRowHtml(vm, false)).join('');
    if (!html && q) {
      html = `<div class="vm-list-empty">${t('未找到匹配的虚拟机')}</div>`;
    }
    container.innerHTML = html;

    if (container.dataset.blankBound !== 'true') {
      container.dataset.blankBound = 'true';
      let scrollEndTimer;
      container.addEventListener('scroll', () => {
        container.classList.add('is-scrolling');
        window.clearTimeout(scrollEndTimer);
        scrollEndTimer = window.setTimeout(() => container.classList.remove('is-scrolling'), 800);
      }, { passive: true });
      container.addEventListener('contextmenu', (e) => {
        if ((/** @type {Element} */ (e.target)).closest('[data-vm-id]') || (/** @type {Element} */ (e.target)).closest('[data-grp-id]')) return;
        e.preventDefault();
        showListBlankContextMenu(e.clientX, e.clientY);
      });
      container.addEventListener('dragover', (e) => {
        if ((/** @type {Element} */ (e.target)).closest('[data-grp-id]')) return;
        e.preventDefault();
        container.classList.add('dragover-ungroup');
      });
      container.addEventListener('dragleave', (e) => {
        if (e.target === container) container.classList.remove('dragover-ungroup');
      });
      container.addEventListener('drop', (e) => {
        if ((/** @type {Element} */ (e.target)).closest('[data-grp-id]')) return;
        e.preventDefault();
        container.classList.remove('dragover-ungroup');
        const draggedVmId = e.dataTransfer?.getData('text/plain');
        if (draggedVmId) moveVmToGroup(draggedVmId, null);
      });
    }

    const grpRenameInput = /** @type {HTMLInputElement | null} */ (document.getElementById('vmGroupInlineRenameInput'));
    if (grpRenameInput) {
      const targetGrp = vmGroupsState.find((g) => g.id === renamingGroupId);
      let grpCommitted = false;
      const commitGrpRename = () => {
        if (grpCommitted) return;
        grpCommitted = true;
        const nextName = grpRenameInput.value.trim();
        renamingGroupId = null;
        if (targetGrp && nextName && nextName !== targetGrp.name) {
          const prevName = targetGrp.name;
          targetGrp.name = nextName;
          if (appCtx.serverAdapter.isLive) {
            void appCtx.serverAdapter
              .renameVmGroup(targetGrp.id, nextName)
              .catch((err) => {
                targetGrp.name = prevName;
                renderVmList();
                appCtx.showNotice({ summary: tf('无法重命名分组“{0}”', prevName), detail: err?.message }, 'error');
              });
          }
        }
        renderVmList();
      };
      const grpRenameOpenedAt = Date.now();
      grpRenameInput.addEventListener('click', (e) => e.stopPropagation());
      grpRenameInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') { e.preventDefault(); commitGrpRename(); }
        else if (e.key === 'Escape') { e.preventDefault(); grpCommitted = true; renamingGroupId = null; renderVmList(); }
      });
      grpRenameInput.addEventListener('blur', () => {
        if (!grpCommitted && Date.now() - grpRenameOpenedAt < 250) {
          requestAnimationFrame(() => { if (grpRenameInput.isConnected && !grpCommitted) grpRenameInput.focus(); });
          return;
        }
        commitGrpRename();
      });
    }

    container.querySelectorAll('[data-grp-id]').forEach((el) => {
      const grpId = el.getAttribute('data-grp-id');
      const grp = vmGroupsState.find((g) => g.id === grpId);
      if (!grp) return;
      el.addEventListener('click', (e) => {
        if (renamingGroupId || (/** @type {CustomEvent} */ (e)).detail >= 2) return;
        grp.collapsed = !grp.collapsed;
        renderVmList();
      });
      el.addEventListener('dblclick', (e) => {
        e.preventDefault();
        e.stopPropagation();
        renamingGroupId = grp.id;
        renderVmList();
        const input = /** @type {HTMLInputElement | null} */ (document.getElementById('vmGroupInlineRenameInput'));
        if (input) { input.focus(); input.select(); }
      });
      el.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        e.stopPropagation();
        showGroupContextMenu(grp, (/** @type {MouseEvent} */ (e)).clientX, (/** @type {MouseEvent} */ (e)).clientY);
      });
      el.addEventListener('dragover', (e) => {
        e.preventDefault();
        el.classList.add('dragover');
      });
      el.addEventListener('dragleave', () => el.classList.remove('dragover'));
      el.addEventListener('drop', (e) => {
        e.preventDefault();
        e.stopPropagation();
        el.classList.remove('dragover');
        const draggedVmId = (/** @type {DragEvent} */ (e)).dataTransfer?.getData('text/plain');
        if (draggedVmId) moveVmToGroup(draggedVmId, grp.id);
      });
    });

    container.querySelectorAll('[data-vm-id]').forEach((el) => {
      el.addEventListener('dragstart', (e) => {
        const vmId = el.getAttribute('data-vm-id');
        if (vmId && (/** @type {DragEvent} */ (e)).dataTransfer) (/** @type {DragEvent} */ (e)).dataTransfer.setData('text/plain', vmId);
      });
      el.addEventListener('dblclick', (e) => {
        e.preventDefault();
        e.stopPropagation();
        const vmId = el.getAttribute('data-vm-id');
        if (!vmId) return;
        renamingVmId = vmId;
        renderVmList();
        const input = /** @type {HTMLInputElement | null} */ (document.getElementById('vmInlineRenameInput'));
        if (input) { input.focus(); input.select(); }
      });
    });

    const renameInput = /** @type {HTMLInputElement | null} */ (document.getElementById('vmInlineRenameInput'));
    if (renameInput) {
      const targetVm = filtered.find((v) => v.id === renamingVmId);
      let vmCommitted = false;
      const commitRename = () => {
        if (vmCommitted) return;
        vmCommitted = true;
        const nextName = renameInput.value.trim();
        renamingVmId = null;
        if (targetVm && nextName && nextName !== targetVm.name) {
          const prevName = targetVm.name;
          targetVm.name = nextName;
          appCtx.renderDashboardSummary();
          if (appCtx.serverAdapter.isLive) {
            void appCtx.serverAdapter
              .renameVm(targetVm.id, nextName)
              .catch((err) => {
                targetVm.name = prevName;
                appCtx.renderDashboardSummary();
                renderVmList();
                appCtx.showNotice({ summary: tf('无法重命名虚拟机“{0}”', prevName), detail: err?.message }, 'error');
              });
          }
        }
        renderVmList();
      };
      const vmRenameOpenedAt = Date.now();
      renameInput.addEventListener('click', (e) => e.stopPropagation());
      renameInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') { e.preventDefault(); commitRename(); }
        else if (e.key === 'Escape') { e.preventDefault(); vmCommitted = true; renamingVmId = null; renderVmList(); }
      });
      renameInput.addEventListener('blur', () => {
        if (!vmCommitted && Date.now() - vmRenameOpenedAt < 250) {
          requestAnimationFrame(() => { if (renameInput.isConnected && !vmCommitted) renameInput.focus(); });
          return;
        }
        commitRename();
      });
    }

    container.querySelectorAll('[data-vm-id]').forEach((el) => {
      el.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        const vmId = el.getAttribute('data-vm-id');
        const vm = appCtx.activeVms.find((item) => item.id === vmId);
        if (!vm || !selectVmById(vmId)) return;
        showVmListContextMenu(vm, (/** @type {MouseEvent} */ (e)).clientX, (/** @type {MouseEvent} */ (e)).clientY);
      });

      el.addEventListener('click', () => {
        if (renamingVmId) return;
        selectVmById(el.getAttribute('data-vm-id'), true);
      });
    });
  }

  let activeVmTipTarget = null;

  let activeVmTipId = null;

  function getVmBadgeTooltipEl() {
    if (typeof document === 'undefined' || !document.body) return null;
    let tip = document.getElementById('vmBadgeTooltip');
    if (!tip) {
      tip = document.createElement('div');
      tip.id = 'vmBadgeTooltip';
      tip.className = 'vm-badge-tooltip';
      tip.hidden = true;
      document.body.appendChild(tip);
    }
    return tip;
  }

  function hideVmBadgeTooltip() {
    activeVmTipTarget = null;
    activeVmTipId = null;
    const tip = document.getElementById('vmBadgeTooltip');
    if (tip) tip.hidden = true;
  }

  function syncVmBadgeTooltip(targetEl = activeVmTipTarget) {
    const tip = getVmBadgeTooltipEl();
    if (!tip) return;
    if (!targetEl || !targetEl.isConnected) {
      tip.hidden = true;
      activeVmTipTarget = null;
      return;
    }
    const osFlyout = document.getElementById('osPickerFlyout');
    if (osFlyout && !osFlyout.hidden) {
      tip.hidden = true;
      return;
    }
    const raw = targetEl.getAttribute('data-vm-tip');
    if (!raw) {
      tip.hidden = true;
      return;
    }
    activeVmTipTarget = targetEl;
    activeVmTipId = targetEl.getAttribute('data-vm-tip-id') || null;
    tip.textContent = raw;
    tip.hidden = false;
    const rect = targetEl.getBoundingClientRect?.();
    if (rect) {
      const tipRect = tip.getBoundingClientRect();
      const left = Math.max(8, Math.min(window.innerWidth - tipRect.width - 8, rect.left + rect.width / 2 - tipRect.width / 2));
      const fitsBelow = rect.bottom + 8 + tipRect.height <= window.innerHeight - 8;
      const top = fitsBelow ? rect.bottom + 8 : Math.max(8, rect.top - tipRect.height - 8);
      tip.style.left = `${Math.round(left)}px`;
      tip.style.top = `${Math.round(top)}px`;
    }
  }

  function applyVmBadgeTipAttr(el, tipText, tipId = '') {
    if (!el) return;
    if (!tipText) {
      el.removeAttribute('data-vm-tip');
      el.removeAttribute('data-vm-tip-id');
      return;
    }
    el.removeAttribute('title');
    if (tipId) el.setAttribute('data-vm-tip-id', tipId);
    el.setAttribute('data-vm-tip', String(tipText));
  }

  Object.assign(appCtx, {
    applyVmBadgeTipAttr,
    hideVmBadgeTooltip,
    renderVmList,
    resetDemoVmGroups,
    syncLiveVmGroups,
    syncVmBadgeTooltip,
    vmGroupsState
  });

  Object.defineProperties(appCtx, {
    activeVmTipId: { get: () => activeVmTipId, set: (v) => { activeVmTipId = v; }, enumerable: true },
    activeVmTipTarget: { get: () => activeVmTipTarget, set: (v) => { activeVmTipTarget = v; }, enumerable: true },
    renamingGroupId: { get: () => renamingGroupId, set: (v) => { renamingGroupId = v; }, enumerable: true },
    renamingVmId: { get: () => renamingVmId, set: (v) => { renamingVmId = v; }, enumerable: true },
    vmGroupBadgeMode: { get: () => vmGroupBadgeMode, set: (v) => { vmGroupBadgeMode = v; }, enumerable: true }
  });

  function mount() {
    document.addEventListener('click', (e) => {
      const menu = document.getElementById('vmListContextMenu');
      if (menu && !menu.contains(/** @type {Node | null} */ (e.target))) closeVmListContextMenu();
    });

    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') closeVmListContextMenu();
    });

    if (!appCtx.winEl.dataset.vmBadgeTipBound) {
      appCtx.winEl.dataset.vmBadgeTipBound = '1';
      appCtx.winEl.addEventListener('mouseover', (e) => {
        const target = e.target.closest?.('[data-vm-tip]');
        if (target !== activeVmTipTarget) {
          activeVmTipTarget = target || null;
          syncVmBadgeTooltip(activeVmTipTarget);
        }
      });
      appCtx.winEl.addEventListener('focusin', (e) => {
        const target = e.target.closest?.('[data-vm-tip]');
        if (target) syncVmBadgeTooltip(target);
      });
      appCtx.winEl.addEventListener('focusout', () => {
        hideVmBadgeTooltip();
      });
      appCtx.winEl.addEventListener('mouseleave', () => {
        hideVmBadgeTooltip();
      });
      appCtx.winEl.addEventListener('scroll', () => {
        if (activeVmTipTarget) syncVmBadgeTooltip(activeVmTipTarget);
      }, true);
    }
  }

  return { mount };
}
