// Only round for display. The two endpoints mean actually empty or actually full.
export function memoryPercent(raw) {
  if (!Number.isFinite(raw) || raw <= 0) return 0;
  return raw >= 100 ? 100 : Math.max(1, Math.min(99, Math.round(raw)));
}

export function memoryPair(used, total, spaced = true) {
  if (!Number.isFinite(total) || total <= 0) return '--';
  const sep = spaced ? ' / ' : '/';
  const [unit, divisor, digits] = total >= 1048576 ? ['TB', 1048576, 1]
    : total >= 1024 ? ['GB', 1024, 1] : ['MB', 1, 0];
  const factor = 10 ** digits;
  const capacity = Math.round(total * factor / divisor);
  const right = (capacity / factor).toFixed(digits) + ' ' + unit;
  if (used == null || !Number.isFinite(used)) return right;
  let left = Math.round(Math.max(0, used) * factor / divisor);
  if (used > 0 && (left === 0 || (unit === 'MB' && used < 1))) {
    const small = used >= 1024 ? +(used / 1024).toFixed(2) + ' GB'
      : used >= 1 ? +used.toFixed(1) + ' MB' : Math.max(1, Math.round(used * 1024)) + ' KB';
    return small + sep + right;
  }
  if (used < total && left >= capacity && capacity > 1) left = capacity - 1;
  return (left / factor).toFixed(digits) + sep + right;
}
