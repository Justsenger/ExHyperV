/* Shared error formatting and unified notice details modal controller for VM and Host views. */
import { isEnglish, t } from './i18n.js';

// Match desktop NoticePolicy. Preserve the backend's kind before formatting its text.
export function noticeSeverity(message, fallback) {
  const kind = message?.errorKind ?? message?.ErrorKind ?? message?.payload?.errorKind ?? message?.payload?.ErrorKind;
  if (!kind) return fallback;
  switch (kind) {
    case 'InvalidArgument':
    case 'InvalidState':
    case 'Conflict':
    case 'AmbiguousTarget':
    case 'CleanupRequired':
    case 'OutcomeUnknown':
      return 'warning';
    case 'None':
      return message?.requiresRestart || message?.RequiresRestart ? 'info' : fallback;
    default:
      return 'error';
  }
}

// Only the outcome controls lifetime. Details remain available for the whole notice.
export function noticeDurationMs(severity) {
  return severity === 'success' ? 1500 : severity === 'info' ? 3000 : 0;
}

export function scheduleNoticeDismiss(banner, severity, hasDetails, dismiss, expiresAt = null) {
  const text = banner.querySelector('.winui-floating-banner-text');
  const details = banner.querySelector('.winui-floating-banner-details');
  if (details) details.hidden = true;
  const overflow = hasDetails || text?.textContent?.length > 60 || text?.scrollWidth > text?.clientWidth + 1;
  if (details) details.hidden = !overflow;
  const duration = noticeDurationMs(severity);
  if (!duration) return null;
  const timer = setTimeout(dismiss, expiresAt == null ? duration : Math.max(0, expiresAt - Date.now()));
  timer?.unref?.();
  return timer;
}

let lastNoticeFullText = '';
let noticeCopyResetTimer = null;

function clearCopyResetTimer() {
  if (noticeCopyResetTimer !== null) {
    clearTimeout(noticeCopyResetTimer);
    noticeCopyResetTimer = null;
  }
}

function resolveCultureIsEnglish(culture) {
  if (typeof culture === 'string' && culture.trim()) {
    const lower = culture.trim().replaceAll('_', '-').toLowerCase();
    if (lower === 'en' || lower.startsWith('en-')) return true;
    if (lower === 'zh' || lower.startsWith('zh-')) return false;
  }
  return isEnglish();
}

export function cleanNoticeText(raw, options = {}) {
  if (raw === null || raw === undefined) return '';
  const en = resolveCultureIsEnglish(options?.culture);
  const comma = en ? ',' : '，';
  const opFailed = en ? 'Operation failed' : '操作失败';
  const merged = String(raw)
    .replace(/\r\n/g, '\n')
    .replace(/\r/g, '\n')
    .replace(/\n[ \t]*([。，、！？：,.!?:）)])/g, '$1')
    .replace(/[ \t]*[:：][ \t]*%%2147749889(?:\s*[（(]\s*0x80041001\s*[）)])?/gi, en ? `: ${opFailed}` : `：${opFailed}`)
    .replace(/%%2147749889(?:\s*[（(]\s*0x80041001\s*[）)])?/gi, opFailed)
    .replace(/[ \t]*[（(]\s*(?:虚拟机\s*ID|Virtual\s+machine\s+ID)\s+[0-9a-fA-F-]{8,64}\s*[）)][ \t]*/gi, '')
    .replace(/[\u003b\uff1b]/g, comma)
    .replace(/\u00b7/g, ' ')
    .replace(/[ \t]{2,}/g, ' ');
  const rawLines = merged.split('\n').map((line) => line.trim());
  let start = 0;
  let end = rawLines.length;
  while (start < end && !rawLines[start]) start += 1;
  while (end > start && !rawLines[end - 1]) end -= 1;
  const trimmed = [];
  const seen = new Set();
  let prevBlank = false;
  for (let i = start; i < end; i += 1) {
    const line = rawLines[i];
    if (!line) {
      if (!prevBlank && trimmed.length > 0) trimmed.push('');
      prevBlank = true;
    } else {
      const dedupKey = line.replace(/[。.]+\s*$/, '').trim();
      if (dedupKey && seen.has(dedupKey)) continue;
      if (dedupKey) seen.add(dedupKey);
      trimmed.push(line);
      prevBlank = false;
    }
  }
  while (trimmed.length > 0 && !trimmed[trimmed.length - 1]) trimmed.pop();
  return trimmed.join('\n');
}

function isGenericWrapperLine(line) {
  return (
    /0x80041001/i.test(line) ||
    /%%\d+/.test(line) ||
    /WBEM_E_FAILED/i.test(line) ||
    /[:：]\s*(?:操作失败|Operation failed)[。.]?$/i.test(line.trim())
  );
}

function isVmIdOnlyLine(line) {
  return /^[（(]\s*(?:虚拟机\s*ID|Virtual\s+machine\s+ID)\b[^）)]*[）)][。.]?$/i.test(line);
}

export function extractBannerSummary(cleanedText) {
  const lines = String(cleanedText || '')
    .split('\n')
    .map((line) => line.trim())
    .filter(Boolean);
  if (lines.length === 0) return '';
  if (lines.length === 1) return lines[0];
  const rootCause = lines.find((line) => !isGenericWrapperLine(line) && !isVmIdOnlyLine(line));
  if (rootCause) return rootCause;
  const nonId = lines.find((line) => !isVmIdOnlyLine(line));
  return nonId || lines[0];
}

export function formatNoticePayload(input, fallback = '', options = {}) {
  const en = resolveCultureIsEnglish(options?.culture);
  const baseFallback = fallback || (en ? 'Operation failed' : t('操作失败'));
  const defaultFallback = cleanNoticeText(baseFallback, options) || baseFallback;
  let rawSummary = '';
  let rawDetail = '';
  if (input && typeof input === 'object') {
    rawSummary = input.summary ?? input.error ?? input.Error ?? input.text ?? input.message ?? '';
    rawDetail = input.detail ?? input.errorDetail ?? input.ErrorDetail ?? '';
  } else if (input !== null && input !== undefined) {
    rawSummary = String(input);
  }
  const cleanedSummarySrc = cleanNoticeText(rawSummary, options);
  const cleanedDetailSrc = cleanNoticeText(rawDetail, options);
  const detail = cleanedDetailSrc || cleanedSummarySrc || defaultFallback;
  const summary = cleanedSummarySrc && !cleanedSummarySrc.includes('\n')
    ? cleanedSummarySrc
    : extractBannerSummary(cleanedSummarySrc || detail) || defaultFallback;
  const hasDetails = Boolean(detail && (detail !== summary || detail.includes('\n')));
  return { summary, detail, hasDetails };
}

export function setLastNoticeFullText(text) {
  lastNoticeFullText = cleanNoticeText(text);
}

export function getLastNoticeFullText() {
  return lastNoticeFullText;
}

function resetCopyButtonText(doc) {
  clearCopyResetTimer();
  const copyBtn = doc?.getElementById?.('vmNoticeCopyAllBtn');
  if (copyBtn) copyBtn.textContent = t('复制全文');
}

export function openNoticeDetailsModal(fullText, title = '', container = null) {
  const doc = typeof document !== 'undefined' ? document : null;
  const resolved = fullText !== undefined && fullText !== null
    ? cleanNoticeText(fullText)
    : lastNoticeFullText;
  if (!resolved) return false;
  lastNoticeFullText = resolved;
  if (!doc || typeof doc.getElementById !== 'function') return false;
  bindNoticeDetailsModal(doc);
  const modal = doc.getElementById('vmNoticeDetailsModal');
  const titleEl = doc.getElementById('vmNoticeDetailsTitle');
  const bodyEl = doc.getElementById('vmNoticeDetailsText');
  if (!modal || !bodyEl) return false;
  const parent = container || doc.getElementById('winuiWindow');
  if (parent && modal.parentElement !== parent) parent.appendChild(modal);
  if (titleEl) titleEl.textContent = title || t('详细信息');
  bodyEl.textContent = lastNoticeFullText;
  resetCopyButtonText(doc);
  modal.hidden = false;
  return true;
}

export function closeNoticeDetailsModal() {
  const doc = typeof document !== 'undefined' ? document : null;
  resetCopyButtonText(doc);
  const modal = doc?.getElementById?.('vmNoticeDetailsModal');
  if (modal) modal.hidden = true;
}

export function bindNoticeDetailsModal(doc = typeof document !== 'undefined' ? document : null, { copyResetMs = 2000 } = {}) {
  if (!doc || typeof doc.getElementById !== 'function') return;

  const closeBtn = doc.getElementById('vmNoticeModalCloseBtn');
  if (closeBtn && closeBtn.dataset?.noticeModalBound !== 'true') {
    if (closeBtn.dataset) closeBtn.dataset.noticeModalBound = 'true';
    closeBtn.addEventListener?.('click', closeNoticeDetailsModal);
  }

  const modal = doc.getElementById('vmNoticeDetailsModal');
  if (modal && modal.dataset?.noticeModalBound !== 'true') {
    if (modal.dataset) modal.dataset.noticeModalBound = 'true';
    modal.addEventListener?.('click', (e) => {
      if ((/** @type {Element} */ (e?.target))?.id === 'vmNoticeDetailsModal') closeNoticeDetailsModal();
    });
  }

  const copyBtn = doc.getElementById('vmNoticeCopyAllBtn');
  if (copyBtn && copyBtn.dataset?.noticeModalBound !== 'true') {
    if (copyBtn.dataset) copyBtn.dataset.noticeModalBound = 'true';
    copyBtn.addEventListener?.('click', async () => {
      if (!lastNoticeFullText) return;
      try {
        await (typeof navigator !== 'undefined' ? navigator.clipboard?.writeText?.(lastNoticeFullText) : undefined);
      } catch {}
      const btn = doc.getElementById('vmNoticeCopyAllBtn') || copyBtn;
      if (btn) btn.textContent = t('已复制');
      clearCopyResetTimer();
      noticeCopyResetTimer = setTimeout(() => {
        noticeCopyResetTimer = null;
        const activeBtn = doc.getElementById('vmNoticeCopyAllBtn') || copyBtn;
        if (activeBtn) activeBtn.textContent = t('复制全文');
      }, copyResetMs);
      if (typeof noticeCopyResetTimer?.unref === 'function') {
        noticeCopyResetTimer.unref();
      }
    });
  }

  if (typeof doc.addEventListener === 'function' && !doc._noticeModalEscapeBound) {
    doc._noticeModalEscapeBound = true;
    doc.addEventListener('keydown', (e) => {
      if (e?.key !== 'Escape') return;
      const activeModal = doc.getElementById('vmNoticeDetailsModal');
      if (activeModal && !activeModal.hidden) {
        e.preventDefault?.();
        closeNoticeDetailsModal();
      }
    });
  }
}
