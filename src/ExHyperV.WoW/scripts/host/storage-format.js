function parseStorageRateMb(rateStr) {
  const m = String(rateStr || '0 KB/s').trim().match(/^([\d.]+)\s*(KB\/s|MB\/s|GB\/s)$/i);
  if (!m) return 0;
  const val = parseFloat(m[1]) || 0;
  const unit = m[2].toUpperCase();
  if (unit === 'GB/S') return val * 1024;
  if (unit === 'KB/S') return val / 1024;
  return val;
}

function parseStorageSizeGb(sizeStr) {
  const cleaned = String(sizeStr || '0 GB').replaceAll(',', '').trim();
  const m = cleaned.match(/^([\d.]+)\s*(TiB|TB|GiB|GB|MiB|MB)$/i);
  if (!m) return 100;
  const val = parseFloat(m[1]) || 0;
  const unit = m[2].toUpperCase();
  if (unit === 'TB' || unit === 'TIB') return val * 1024;
  if (unit === 'MB' || unit === 'MIB') return val / 1024;
  return val || 100;
}

export function formatStorageSizeGb(gb) {
  const val = Math.max(0, Number(gb) || 0);
  if (val <= 0) return '0.0 GB';
  if (val >= 1000) return `${(val / 1024).toFixed(2)} TB`;
  if (val >= 1) return `${val.toFixed(1)} GB`;
  const mb = val * 1024;
  if (mb >= 1) return `${mb >= 10 ? Math.round(mb) : mb.toFixed(1)} MB`;
  const kb = mb * 1024;
  if (kb >= 1) return `${Math.round(kb)} KB`;
  return `${Math.max(1, Math.round(kb * 1024))} B`;
}

function formatStorageRateMb(mb) {
  const val = Math.max(0, Number(mb) || 0);
  if (val <= 0) return '0 KB/s';
  if (val >= 1024) return `${(val / 1024).toFixed(2)} GB/s`;
  if (val >= 1) return `${val.toFixed(1)} MB/s`;
  const kb = val * 1024;
  if (kb >= 1) return `${kb >= 10 ? Math.round(kb) : kb.toFixed(1)} KB/s`;
  return `${Math.max(1, Math.round(kb * 1024))} B/s`;
}

export function formatStoragePairReading(usedGb, totalGb) {
  const totalText = formatStorageSizeGb(totalGb);
  const ti = totalText.lastIndexOf(' ');
  const totalUnit = ti > 0 ? totalText.slice(ti + 1) : '';
  const uVal = Math.max(0, Number(usedGb) || 0);
  if (uVal <= 0 && totalUnit) {
    return `${totalUnit === 'TB' ? '0.00' : '0.0'} / ${totalText}`;
  }
  const usedText = formatStorageSizeGb(uVal);
  const ui = usedText.lastIndexOf(' ');
  const usedUnit = ui > 0 ? usedText.slice(ui + 1) : '';
  return usedUnit && usedUnit === totalUnit ? `${usedText.slice(0, ui)} / ${totalText}` : `${usedText} / ${totalText}`;
}

export { parseStorageSizeGb, parseStorageRateMb, formatStorageRateMb };
