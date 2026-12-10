import { t, tf } from './i18n.js';
/**
 * Remote host filesystem browser modal for ExHyperV.WoW Live mode.
 * Queries GET /api/v1/host/fs via serverClient.
 */

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function formatEntrySize(bytes) {
  const num = Number(bytes);
  if (!Number.isFinite(num) || num < 0) return '';
  if (num >= 1024 ** 3) return `${(num / 1024 ** 3).toFixed(1)} GB`;
  if (num >= 1024 ** 2) return `${(num / 1024 ** 2).toFixed(1)} MB`;
  if (num >= 1024) return `${Math.max(1, Math.round(num / 1024))} KB`;
  return `${Math.round(num)} B`;
}

function inferStartDirectoryAndName(initialPath, mode, defaultFileName) {
  const raw = String(initialPath || '').trim();
  let startDir = '';
  let fileName = String(defaultFileName || '').trim();
  if (!raw) return { startDir, fileName };

  // Treat paths with a dot in the final segment (e.g. disk.vhdx) as file paths
  const clean = raw.replace(/[\\/]+$/, '');
  const sepIdx = Math.max(clean.lastIndexOf('\\'), clean.lastIndexOf('/'));
  const tail = sepIdx >= 0 ? clean.slice(sepIdx + 1) : clean;
  if (mode !== 'dir' && tail.includes('.') && !/^[A-Za-z]:$/.test(clean)) {
    if (!fileName) fileName = tail;
    startDir = sepIdx > 0 ? clean.slice(0, sepIdx) : '';
    if (/^[A-Za-z]:$/.test(startDir)) startDir += '\\';
  } else {
    startDir = /^[A-Za-z]:$/.test(clean) ? `${clean}\\` : raw;
  }
  return { startDir, fileName };
}

function joinHostPath(dir, name) {
  const base = String(dir || '').trim();
  const leaf = String(name || '').trim().replace(/^[\\/]+/, '');
  if (!base) return leaf;
  if (!leaf) return base;
  return base.endsWith('\\') || base.endsWith('/') ? `${base}${leaf}` : `${base}\\${leaf}`;
}

function resolveHostTheme() {
  if (typeof document === 'undefined') return 'dark';
  const raw =
    document.querySelector?.('.winui-window[data-theme]')?.getAttribute?.('data-theme') ||
    document.getElementById?.('winuiWindow')?.getAttribute?.('data-theme') ||
    document.documentElement?.getAttribute?.('data-theme') ||
    'dark';
  return String(raw).toLowerCase() === 'light' ? 'light' : 'dark';
}

/**
 * @param {{client?: Pick<ReturnType<typeof import("./server-client.js").createServerClient>, "hostFs">, title?: string, mode?: string, initialPath?: string, ext?: string, defaultFileName?: string}} [options]
 */
export function openHostFsPicker({
  client,
  title = t('选择宿主机路径'),
  mode = 'file',
  initialPath = '',
  ext = '',
  defaultFileName = ''
} = {}) {
  if (typeof document === 'undefined' || !client) {
    return Promise.resolve(null);
  }

  return new Promise((resolve) => {
    document.getElementById('hostFsPickerBackdrop')?.remove();

    const backdrop = document.createElement('div');
    backdrop.id = 'hostFsPickerBackdrop';
    backdrop.className = 'vm-delete-backdrop';
    const syncTheme = () => {
      backdrop.setAttribute('data-theme', resolveHostTheme());
    };
    syncTheme();

    let themeObserver = null;
    if (typeof MutationObserver === 'function') {
      const hostWin = document.querySelector?.('.winui-window[data-theme]') || document.getElementById?.('winuiWindow');
      themeObserver = new MutationObserver(syncTheme);
      if (hostWin) themeObserver.observe(hostWin, { attributes: true, attributeFilter: ['data-theme'] });
      if (document.documentElement && document.documentElement !== hostWin) {
        themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
      }
    }

    const inferred = inferStartDirectoryAndName(initialPath, mode, defaultFileName);
    let currentPath = inferred.startDir;
    let parentPath = '';
    let selectedPath = '';
    let selectedIsDir = false;
    let fileNameDraft = inferred.fileName;
    let pathInputValue = currentPath;
    let loading = true;
    let errorMsg = '';
    let truncated = false;
    let entries = [];
    let settled = false;
    let loadTicket = 0;

    const closeWith = (val) => {
      if (settled) return;
      settled = true;
      themeObserver?.disconnect();
      themeObserver = null;
      document.removeEventListener('keydown', onKeyDown);
      backdrop.remove();
      resolve(val);
    };

    const onKeyDown = (e) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        closeWith(null);
      }
    };
    document.addEventListener('keydown', onKeyDown);

    const requestKind = mode === 'dir' ? 'dir' : 'any';

    async function loadDir(targetPath, allowDriveFallback = false) {
      const ticket = ++loadTicket;
      loading = true;
      errorMsg = '';
      render();
      try {
        const res = await client.hostFs({
          path: targetPath || '',
          kind: requestKind,
          ext: mode === 'dir' ? '' : ext
        });
        if (ticket !== loadTicket || settled) return;
        currentPath = String(res?.currentPath ?? '');
        parentPath = String(res?.parentPath ?? '');
        truncated = Boolean(res?.truncated);
        entries = Array.isArray(res?.entries) ? res.entries : [];
        pathInputValue = currentPath;
        if (mode === 'dir') {
          selectedPath = currentPath;
          selectedIsDir = Boolean(currentPath);
        } else {
          selectedPath = '';
          selectedIsDir = false;
        }
        loading = false;
        render();
      } catch (err) {
        if (ticket !== loadTicket || settled) return;
        if (allowDriveFallback && targetPath) {
          await loadDir('', false);
          return;
        }
        loading = false;
        errorMsg = err?.message || t('读取宿主机目录失败');
        render();
      }
    }

    function computeResultPath() {
      if (mode === 'dir') {
        if (selectedPath && selectedIsDir) return selectedPath;
        return String(pathInputValue || currentPath || '').trim() || null;
      }
      if (mode === 'saveFile') {
        const dir = currentPath || String(pathInputValue || '').trim();
        const leaf = String(fileNameDraft || '').trim();
        if (!dir || !leaf) return null;
        return joinHostPath(dir, leaf);
      }
      if (selectedPath && !selectedIsDir) return selectedPath;
      return null;
    }

    function render() {
      syncTheme();
      const resultCandidate = computeResultPath();
      const canConfirm = !loading && Boolean(resultCandidate);
      const listHtml = loading
        ? `<div class="host-fs-empty">${t('正在读取宿主机目录…')}</div>`
        : errorMsg
          ? `<div class="host-fs-error">${escapeHtml(errorMsg)}</div>`
          : entries.length === 0
            ? `<div class="host-fs-empty">${t('当前位置没有可显示的条目')}</div>`
            : entries
                .map((entry, idx) => {
                  const full = String(entry.fullPath || '');
                  const isDir = Boolean(entry.isDirectory);
                  const isDrive = entry.kind === 'drive';
                  const active = selectedPath && selectedPath.toLowerCase() === full.toLowerCase();
                  const icon = isDrive ? '\uEDA2' : isDir ? '\uE8B7' : '\uE8A5';
                  const meta = isDrive
                    ? `${entry.driveType || t('磁盘')}${entry.freeBytes != null ? tf(' / 可用 {0}', formatEntrySize(entry.freeBytes)) : ''}`
                    : isDir
                      ? t('文件夹')
                      : formatEntrySize(entry.sizeBytes);
                  return `
                    <button type="button" class="host-fs-row${active ? ' is-selected' : ''}" data-fs-idx="${idx}">
                      <span class="fi host-fs-row-ico">${icon}</span>
                      <span class="host-fs-row-name" title="${escapeHtml(full)}">${escapeHtml(entry.name || full)}</span>
                      <span class="host-fs-row-meta">${escapeHtml(meta)}</span>
                    </button>
                  `;
                })
                .join('');

      backdrop.innerHTML = `
        <div class="vm-delete-dialog host-fs-dialog" role="dialog" aria-modal="true" style="width:min(680px,94vw);max-width:680px;">
          <div class="vm-delete-body" style="gap:12px;">
            <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;">
              <div class="vm-delete-title" style="margin:0;">${escapeHtml(title)}</div>
              ${ext ? `<span class="winui-demo-tag">${tf('筛选：{0}', escapeHtml(ext))}</span>` : ''}
            </div>
            <div style="display:flex;align-items:center;gap:8px;">
              <button type="button" class="winui-btn host-fs-tool-btn" id="hostFsDrivesBtn" title="${t('查看磁盘驱动器')}">
                <span class="fi" style="font-size:13px;">&#xE7F4;</span>
                <span>${t('此电脑')}</span>
              </button>
              <button type="button" class="winui-btn host-fs-tool-btn" id="hostFsUpBtn" ${!currentPath ? 'disabled' : ''} title="${t('返回上级目录')}">
                <span class="fi" style="font-size:13px;">&#xE74A;</span>
                <span>${t('上级')}</span>
              </button>
              <input type="text" class="winui-textbox host-fs-path-input" id="hostFsPathInput"
                value="${escapeHtml(pathInputValue)}" placeholder="${t('输入宿主机路径或选择下方磁盘')}" />
              <button type="button" class="winui-btn host-fs-tool-btn" id="hostFsGoBtn">${t('打开')}</button>
            </div>
            <div class="host-fs-list">
              ${listHtml}
            </div>
            ${truncated ? `<div class="host-fs-caption is-muted">${t('当前目录条目较多，仅展示前 500 项，可直接输入完整子路径精准定位。')}</div>` : ''}
            ${mode === 'saveFile' ? `
              <div style="display:flex;align-items:center;gap:8px;">
                <span class="host-fs-caption" style="min-width:56px;">${t('文件名')}</span>
                <input type="text" class="winui-textbox" id="hostFsFileNameInput" style="flex:1;height:32px;"
                  value="${escapeHtml(fileNameDraft)}" placeholder="${t('例如 NewDisk.vhdx')}" />
              </div>
            ` : ''}
            <div class="host-fs-caption is-ellipsis">
              ${tf('当前选择：{0}', escapeHtml(resultCandidate || (mode === 'dir' ? t('请浏览到目标目录') : t('请选择目标文件'))))}
            </div>
          </div>
          <div class="vm-delete-footer">
            <button type="button" class="winui-btn accent" id="hostFsConfirmBtn" ${canConfirm ? '' : 'disabled'}>
              ${t('确定选择')}
            </button>
            <button type="button" class="winui-btn" id="hostFsCancelBtn">${t('取消')}</button>
          </div>
        </div>
      `;

      backdrop.querySelector('#hostFsCancelBtn')?.addEventListener('click', () => closeWith(null));
      backdrop.querySelector('#hostFsDrivesBtn')?.addEventListener('click', () => loadDir('', false));
      backdrop.querySelector('#hostFsUpBtn')?.addEventListener('click', () => loadDir(parentPath || '', false));
      /** @type {HTMLInputElement | null} */
      const pathInput = backdrop.querySelector('#hostFsPathInput');
      pathInput?.addEventListener('input', (e) => {
        pathInputValue = (/** @type {HTMLInputElement} */ (e.target)).value;
      });
      pathInput?.addEventListener('keydown', (e) => {
        if ((/** @type {KeyboardEvent} */ (e)).key === 'Enter') {
          e.preventDefault();
          loadDir(pathInput.value.trim(), false);
        }
      });
      backdrop.querySelector('#hostFsGoBtn')?.addEventListener('click', () => {
        loadDir(String(pathInputValue || '').trim(), false);
      });
      const fileInput = backdrop.querySelector('#hostFsFileNameInput');
      fileInput?.addEventListener('input', (e) => {
        fileNameDraft = (/** @type {HTMLInputElement} */ (e.target)).value;
        /** @type {HTMLButtonElement | null} */
        const confirmBtn = backdrop.querySelector('#hostFsConfirmBtn');
        if (confirmBtn) confirmBtn.disabled = loading || !computeResultPath();
      });

      backdrop.querySelector('#hostFsConfirmBtn')?.addEventListener('click', () => {
        const res = computeResultPath();
        if (res) closeWith(res);
      });

      backdrop.querySelectorAll('.host-fs-row').forEach((btn) => {
        btn.addEventListener('click', () => {
          const idx = Number(btn.getAttribute('data-fs-idx'));
          const item = entries[idx];
          if (!item) return;
          selectedPath = String(item.fullPath || '');
          selectedIsDir = Boolean(item.isDirectory);
          if (!selectedIsDir && mode === 'saveFile' && item.name) {
            fileNameDraft = String(item.name);
          }
          render();
        });
        btn.addEventListener('dblclick', () => {
          const idx = Number(btn.getAttribute('data-fs-idx'));
          const item = entries[idx];
          if (!item) return;
          if (item.isDirectory) {
            loadDir(item.fullPath, false);
          } else if (mode === 'file') {
            closeWith(item.fullPath);
          } else if (mode === 'saveFile') {
            fileNameDraft = String(item.name || '');
            const res = computeResultPath();
            if (res) closeWith(res);
          }
        });
      });
    }

    backdrop.addEventListener('click', (e) => {
      if (e.target === backdrop) closeWith(null);
    });

    document.body.appendChild(backdrop);
    loadDir(currentPath, true);
  });
}
