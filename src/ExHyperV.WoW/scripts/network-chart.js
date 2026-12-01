export function networkScale(device) {
  const peak = Math.max(0, ...(device.sendPts || []).filter(Number.isFinite), ...(device.recvPts || []).filter(Number.isFinite));
  return Math.max(1, peak, (device.linkSpeedBps || 0) / 1e6);
}

export function networkTraceSvg(points, scale, color = 'var(--VmAccentBrush)') {
  const runs = [];
  let run = [];
  for (const [index, value] of (points || []).entries()) {
    if (!Number.isFinite(value)) { run = []; continue; }
    if (!run.length) runs.push(run);
    run.push([1 + 238 * index / Math.max(1, points.length - 1), 98 - 96 * value / scale]);
  }
  const paths = runs.map(group => group.length === 1
    ? `<circle cx="${group[0][0]}" cy="${group[0][1]}" r="1.5" fill="${color}"/>`
    : `<polyline points="${group.map(p => p.join(',')).join(' ')}" fill="none" stroke="${color}" stroke-width="1.5" vector-effect="non-scaling-stroke"/>`);
  return `<svg class="vm-usage-chart-svg" viewBox="0 0 240 100" preserveAspectRatio="none">${paths.join('')}</svg>`;
}
