import { ST_PARENT_BADGE_GLYPHS, escapeDeviceHtml, formatStorageFileName } from './shared.js';
import {
  isAttachedAncestor,
  isAttachedDisk,
  getStorageAddExistingDiskPath,
  getStorageAddNewDiskPath,
  isAbsoluteStoragePath,
  normalizeCoreChainStatus
} from './storage-model.js';
import { t, tf, tk } from '../i18n.js';

export const ST_PARENT_DISK_SCENARIOS = [
  { key: 'idmismatch', label: tk('父盘 ID 不一致'), path: 'D:\\Hyper-V\\Base\\Win11_24H2_Base_Copy.vhdx' },
  { key: 'valid', label: tk('有效 VHDX'), path: 'D:\\Hyper-V\\Virtual Hard Disks\\base_win11.vhdx' },
  { key: 'chain2', label: tk('二级差异链'), path: 'D:\\Hyper-V\\Virtual Hard Disks\\child_stage.vhdx' },
  { key: 'chain4', label: tk('四级差异链'), path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage4.vhdx' },
  { key: 'mismatch', label: tk('格式冲突'), path: 'D:\\Hyper-V\\Base\\Legacy_System.vhd' },
  { key: 'locked', label: tk('占用中'), path: 'D:\\Hyper-V\\VMs\\win11_running\\os.vhdx' },
  { key: 'broken', label: tk('上游断链'), path: 'D:\\Hyper-V\\VMs\\broken_diff.vhdx' }
];

export function inspectParentDiskState(f, opts = {}) {
  const mode = opts.mode === 'edit' ? 'edit' : 'create';
  const raw = String(f?.parentPath || '').trim();
  if (!raw) {
    return { severity: 'info', title: t('未选择父盘'), chain: null, fixExt: '' };
  }

  const lower = raw.toLowerCase();
  const targetPath =
    mode === 'edit' ? String(opts.targetPath || f?.newDiskPath || '').trim() : getStorageAddNewDiskPath(f).trim();
  const targetExt = /\.(?:a?vhd)$/i.test(targetPath) ? '.vhd' : /\.(?:a?vhdx)$/i.test(targetPath) ? '.vhdx' : '';
  const hasDiskExt = /\.(?:a?vhdx?)$/i.test(lower);

  if (!hasDiskExt) {
    const hasOtherExt = /\.[a-z0-9]{1,8}$/i.test(raw);
    return hasOtherExt
      ? { severity: 'error', title: t('请选择 VHD 或 VHDX 磁盘文件'), chain: null, fixExt: '' }
      : { severity: 'info', title: t('输入 .vhd 或 .vhdx 文件路径'), chain: null, fixExt: '' };
  }

  if (mode === 'edit' && targetPath && lower === targetPath.toLowerCase()) {
    return { severity: 'error', title: t('父盘路径不能指向当前磁盘自身'), chain: null, fixExt: '' };
  }

  const targetName = formatStorageFileName(targetPath, 'new_disk.vhdx');
  const targetNode = { name: targetName, path: targetPath || targetName };
  const fileName = formatStorageFileName(raw, 'parent.vhdx');
  const parentNode = { name: fileName, path: raw };

  if (opts.isLive) {
    const liveChain = opts.liveChain || null;
    if (!liveChain || liveChain.status === 'idle') {
      return { severity: 'info', title: t('正在准备父盘链检查…'), chain: null, fixExt: '', uninspected: true };
    }
    if (liveChain.status === 'loading') {
      return { severity: 'info', title: t('正在检查父盘链…'), chain: null, fixExt: '', loading: true };
    }
    if (liveChain.status === 'error' || !liveChain.data) {
      return {
        severity: 'error',
        title: liveChain.error || t('无法检查父盘链状态'),
        chain: null,
        fixExt: ''
      };
    }
    const rawData = liveChain.data;
    const chainStatus = normalizeCoreChainStatus(rawData.status ?? rawData.Status);
    const msg = String(rawData.message ?? rawData.Message ?? '').trim();
    const rawNodes = Array.isArray(rawData.nodes ?? rawData.Nodes) ? (rawData.nodes ?? rawData.Nodes) : [];
    const mappedNodes = rawNodes.map((n, idx) => {
      const nodePath = String(n?.path ?? n?.Path ?? '').trim();
      return {
        name: formatStorageFileName(nodePath, `node_${idx}.vhdx`),
        path: nodePath,
        format: String(n?.format ?? n?.Format ?? '').trim(),
        missing: chainStatus === 'Missing' && idx === rawNodes.length - 1
      };
    });
    const displayNodes =
      mode === 'create' && mappedNodes.length >= 1
        ? [targetNode, ...mappedNodes]
        : mappedNodes.length >= 2
          ? mappedNodes
          : null;
    const firstNodeFormat = String(rawNodes[0]?.format ?? rawNodes[0]?.Format ?? '').trim().toLowerCase();
    const inferredParentExt = firstNodeFormat === '.vhd' || firstNodeFormat === 'vhd'
      ? '.vhd'
      : firstNodeFormat === '.vhdx' || firstNodeFormat === 'vhdx'
        ? '.vhdx'
        : lower.endsWith('.vhd')
          ? '.vhd'
          : '.vhdx';
    const inferredParentFormat = inferredParentExt === '.vhd' ? 'VHD' : 'VHDX';

    if (chainStatus === 'Complete') {
      if (mode === 'create' && targetExt && targetExt !== inferredParentExt) {
        return {
          severity: 'warning',
          title: tf('保存后缀与父盘 {0} 不一致', inferredParentFormat),
          chain: displayNodes,
          fixExt: inferredParentExt,
          idMismatch: false,
          forceAllowed: false
        };
      }
      if (mode === 'edit' && targetExt && targetExt !== inferredParentExt) {
        return {
          severity: 'error',
          title: tf('父盘格式 {0} 与当前磁盘不一致', inferredParentFormat),
          chain: displayNodes,
          fixExt: '',
          idMismatch: false,
          forceAllowed: false
        };
      }
      return {
        severity: 'success',
        title: f?.ignoreParentId && mode === 'edit' ? t('已允许忽略 ID 强制连接') : msg || t('已连接到父盘'),
        chain: displayNodes,
        fixExt: '',
        idMismatch: Boolean(mode === 'edit' && f?.ignoreParentId && rawNodes.length === 2),
        forceAllowed: Boolean(f?.ignoreParentId)
      };
    }
    if (chainStatus === 'IdMismatch') {
      const allowForce = mode === 'edit' && rawNodes.length === 2;
      return {
        severity: 'warning',
        title: msg || (f?.ignoreParentId ? t('已允许忽略 ID 强制连接') : t('父盘 ID 不一致')),
        chain: displayNodes,
        fixExt: '',
        idMismatch: allowForce,
        forceAllowed: allowForce && Boolean(f?.ignoreParentId)
      };
    }
    if (chainStatus === 'Locked' || chainStatus === 'HostMounted') {
      return {
        severity: 'warning',
        title: msg || t('父盘文件正被占用'),
        chain: displayNodes,
        fixExt: '',
        locked: true
      };
    }
    if (chainStatus === 'Unavailable') {
      return {
        severity: 'warning',
        title: msg || t('暂时无法确认父盘链状态'),
        chain: displayNodes,
        fixExt: ''
      };
    }
    return {
      severity: 'error',
      title: msg || (chainStatus === 'Missing' ? t('上游父盘缺失') : chainStatus === 'Cycle' ? t('父盘链存在循环引用') : t('父盘链检查未通过')),
      chain: displayNodes,
      fixExt: ''
    };
  }

  if (lower.includes('broken') || lower.includes('missing')) {
    return {
      severity: 'error',
      title: t('上游父盘缺失'),
      chain: [
        targetNode,
        parentNode,
        { name: 'missing_base.vhdx', path: 'D:\\Hyper-V\\Base\\missing_base.vhdx', missing: true }
      ],
      fixExt: ''
    };
  }

  const parentIsVhd = /\.(?:a?vhd)$/i.test(lower);
  const parentExt = parentIsVhd ? '.vhd' : '.vhdx';
  const parentFormat = parentIsVhd ? 'VHD' : 'VHDX';

  if (lower.includes('running') || lower.includes('locked')) {
    return {
      severity: 'warning',
      title: t('父盘文件正被占用'),
      chain: [targetNode, parentNode],
      fixExt: mode === 'create' && targetExt && targetExt !== parentExt ? parentExt : ''
    };
  }

  const isChain4 = lower.includes('stage4') || (lower.includes('4') && lower.includes('stage'));
  const isChain3 = !isChain4 && lower.includes('win11_24h2_base');
  const isChain2 = !isChain4 && !isChain3 && (lower.includes('child') || lower.includes('diff'));
  const chainNodes = isChain4
    ? [
        targetNode,
        parentNode,
        { name: 'stage3.vhdx', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage3.vhdx' },
        { name: 'stage2.vhdx', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage2.vhdx' },
        { name: 'base_win11.vhdx', path: 'D:\\Hyper-V\\Base\\base_win11.vhdx' }
      ]
    : isChain3
      ? [
          targetNode,
          parentNode,
          { name: 'Win11_24H2_Sysprep.vhdx', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Sysprep.vhdx' },
          { name: 'Win11_24H2_Golden.vhdx', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Golden.vhdx' }
        ]
      : isChain2
        ? [
            targetNode,
            parentNode,
            { name: 'base_win11.vhdx', path: 'D:\\Hyper-V\\Base\\base_win11.vhdx' }
          ]
        : [targetNode, parentNode];

  if (targetExt && targetExt !== parentExt) {
    if (mode === 'edit') {
      return {
        severity: 'error',
        title: tf('父盘格式 {0} 与当前磁盘不一致', parentFormat),
        chain: chainNodes,
        fixExt: ''
      };
    }
    return {
      severity: 'warning',
      title: tf('保存后缀与父盘 {0} 不一致', parentFormat),
      chain: chainNodes,
      fixExt: parentExt
    };
  }

  const linkedLower = String(opts.linkedParentPath || '').trim().toLowerCase();
  const isIdMismatch = mode === 'edit' && /(?:copy|clone|rebuilt|id[-_]?mismatch)/i.test(raw) && lower !== linkedLower;
  if (isIdMismatch) {
    const allowForce = chainNodes.length === 2;
    return {
      severity: 'warning',
      title: allowForce && f?.ignoreParentId ? t('已允许忽略 ID 强制连接') : t('父盘 ID 不一致'),
      chain: chainNodes,
      fixExt: '',
      idMismatch: allowForce,
      forceAllowed: allowForce && Boolean(f?.ignoreParentId)
    };
  }

  return {
    severity: 'success',
    title: t('已连接到父盘'),
    chain: chainNodes,
    fixExt: '',
    idMismatch: false,
    forceAllowed: false
  };
}

function renderInlineChainHtml(chain) {
  if (!Array.isArray(chain) || chain.length < 2) return { html: '', title: '' };
  const fullChainTitle = chain.map((n) => (n.missing ? tf('{0} (缺失)', n.path) : n.path)).join(' → ');
  const visible =
    chain.length > 3
      ? [chain[0], chain[1], { name: '…' }, chain[chain.length - 1]]
      : chain;
  const parts = visible.map((node) => {
    if (node.missing) {
      return `<span class="st-pinspect-missing">${escapeDeviceHtml(tf('{0} (缺失)', node.name))}</span>`;
    }
    return escapeDeviceHtml(node.name);
  });
  return {
    html: `<span class="st-pinspect-chain">${parts.join(' &#x2192; ')}</span>`,
    title: fullChainTitle
  };
}

export function duplicateDiskError() {
  return { severity: 'error', text: t('这块硬盘已挂载到当前虚拟机。'), valid: false };
}

export function diskConflictError() {
  return { severity: 'error', text: t('父盘和差异磁盘不能同时挂载到这台虚拟机。'), valid: false };
}

export function inspectExistingPathState(f, effectiveDriveType, items = []) {
  const isDisk = effectiveDriveType === 'HardDisk';
  const raw = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
  if (!raw) {
    return isDisk ? null : { severity: 'info', text: t('将连接空光驱'), valid: true };
  }
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (isDisk && isAttachedDisk(raw, items)) return duplicateDiskError();
  if (isDisk && isAttachedAncestor(raw, items)) return diskConflictError();
  if (isDisk ? /\.(?:a?vhdx?)$/i.test(raw) : /\.iso$/i.test(raw)) return null;
  return {
    severity: 'error',
    text: isDisk ? t('请选择 VHD 或 VHDX 磁盘文件') : t('请选择 .iso 文件'),
    valid: false
  };
}

export function inspectCreateDiskPathState(rawPath, { items = [], isLive = false } = {}) {
  const raw = String(rawPath || '').trim();
  if (!raw) return null;
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (!/\.vhdx?$/i.test(raw)) {
    return { severity: 'error', text: t('新磁盘须使用 .vhd 或 .vhdx 扩展名'), valid: false };
  }
  const lower = raw.toLowerCase();
  if (Array.isArray(items) && items.some((x) => x?.path && String(x.path).trim().toLowerCase() === lower)) {
    return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
  }
  if (!isLive) {
    if (/(?:^|[\\/])missing[-_]?dir(?:[\\/]|$)/i.test(raw)) {
      return { severity: 'error', text: t('目标文件夹不存在'), valid: false };
    }
    if (/(?:already[-_]?exists|existing[-_]?target)/i.test(raw)) {
      return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
    }
  }
  return null;
}

export function inspectNewDiskPathState(f, opts = {}) {
  return inspectCreateDiskPathState(getStorageAddNewDiskPath(f), opts);
}

export function inspectNewDiskCapState(f) {
  if ((f.vhdType || 'Dynamic') === 'Differencing') return null;
  const path = getStorageAddNewDiskPath(f).trim();
  const isVhd = /\.vhd$/i.test(path);
  const max = isVhd ? 2040 : 65536;
  const raw = String(f.sizeGb ?? '').trim();
  const isInt = /^\d+$/.test(raw);
  const sizeVal = isInt ? Number.parseInt(raw, 10) : NaN;
  if (isInt && Number.isFinite(sizeVal) && sizeVal >= 1 && sizeVal <= max) return null;
  if (isVhd && isInt && Number.isFinite(sizeVal) && sizeVal > 2040) {
    return { severity: 'warning', text: t('VHD 格式上限为 2040 GiB'), fixVhdx: true };
  }
  return { severity: 'warning', text: tf('容量须为 1 至 {0} GiB 的整数', max), fixVhdx: false };
}

export function inspectNewIsoOutputState(f, { items = [], isLive = false } = {}) {
  const raw = String(f.isoOutputPath || '').trim();
  if (!raw) return null;
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (!/\.iso$/i.test(raw)) {
    return { severity: 'error', text: t('请选择 .iso 文件'), valid: false };
  }
  const lower = raw.toLowerCase();
  if (Array.isArray(items) && items.some((x) => x?.path && String(x.path).trim().toLowerCase() === lower)) {
    return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
  }
  if (!isLive && /(?:already[-_]?exists|existing[-_]?target)/i.test(raw)) {
    return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
  }
  return null;
}

export function renderParentInspectHtml(f, opts = {}) {
  const insp = inspectParentDiskState(f, opts);
  const sevCls = insp.severity === 'error' ? '' : `is-${insp.severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[insp.severity] || ST_PARENT_BADGE_GLYPHS.info;
  const inlineChain = renderInlineChainHtml(insp.chain);
  const canShowForceBtn = Boolean(
    insp.forceAllowed || (insp.idMismatch && Array.isArray(insp.chain) && insp.chain.length === 2)
  );
  const forceDisabledAttr = opts.forceDisabled ? 'disabled' : '';
  const forceBtnHtml = canShowForceBtn
    ? insp.forceAllowed
      ? `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-force-connect="false" ${forceDisabledAttr}>${t('取消强制')}</button>`
      : `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-force-connect="true" title="${t('若确认父盘内容完全一致，可跳过 ID 校验直接连接')}" ${forceDisabledAttr}>${t('强制连接')}</button>`
    : '';
  const fixBtnHtml = insp.fixExt
    ? `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-fix-ext="${insp.fixExt}">${tf('改为 {0}', insp.fixExt)}</button>`
    : forceBtnHtml;

  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="st-pinspect-line" title="${escapeDeviceHtml(inlineChain.title || insp.title)}">
        <span class="st-pinspect-title">${escapeDeviceHtml(insp.title)}</span>
        ${inlineChain.html}
      </div>
      ${fixBtnHtml}
    </div>
  `;
}
