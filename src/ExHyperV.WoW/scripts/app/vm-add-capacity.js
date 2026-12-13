export const diskStops = Object.freeze([
  1, 2, 4, 8, 16, 32, 40, 50, 64, 80, 100, 128, 160, 200, 256, 320, 512, 768, 1024, 1536, 2048, 4096
]);

export function diskRatio(value) {
  const upper = diskStops.findIndex(stop => stop >= value);
  if (upper < 0) return 1;
  if (upper === 0) return 0;
  const low = diskStops[upper - 1];
  return (upper - 1 + (value - low) / (diskStops[upper] - low)) / (diskStops.length - 1);
}

export function diskAtRatio(ratio) {
  return diskStops[Math.round(Math.max(0, Math.min(1, ratio)) * (diskStops.length - 1))];
}

export function capacityAtKey(value, key, min, max, step) {
  if (key === 'ArrowLeft' || key === 'ArrowDown') return Math.max(min, value - step);
  if (key === 'ArrowRight' || key === 'ArrowUp') return Math.min(max, value + step);
  return undefined;
}

export function diskAtKey(value, key) {
  if (key === 'Home') return diskStops[0];
  if (key === 'End') return diskStops.at(-1);
  if (key === 'ArrowLeft' || key === 'ArrowDown') {
    for (let i = diskStops.length - 1; i >= 0; i--) {
      if (diskStops[i] < value) return diskStops[i];
    }
    return value;
  }
  if (key === 'ArrowRight' || key === 'ArrowUp') return diskStops.find(stop => stop > value) ?? value;
  return undefined;
}
