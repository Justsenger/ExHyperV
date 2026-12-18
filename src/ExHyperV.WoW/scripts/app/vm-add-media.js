// Offline demo only. Live connections probe the contents on the host.
export function isDemoWindowsIsoSupported(fileName) {
  const name = String(fileName || '').toLowerCase().replaceAll('_', ' ');
  if (/win(?:dows)?[ .-]*pe|(?:\b|win(?:dows)?)(?:xp|98)\b|(?:^|\D)200[03](?!\d)/.test(name)) return false;
  const windowsName = /\bwin(?:dows)?(?:server|srv)?(?![a-z])|\bws20\d\d|24h2|25h2|26h1|26h2/;
  const windowsBuild = /\b(?:10586|14\d\d\d|16299|17134|17763|18362|18363|1904\d|21286|21390|22000|223\d\d|224\d\d|226\d\d|25\d\d\d|26\d\d\d|29\d\d\d)\b/;
  return windowsName.test(name) || windowsBuild.test(name);
}

// Re-entering configuration with the same source keeps the user's disk choices.
export function selectVmAddMedia(d, kind, path) {
  const changed = d.sourceKind !== kind ||
    d.sourceFile.replaceAll('/', '\\').toLowerCase() !== path.replaceAll('/', '\\').toLowerCase();
  if (changed) {
    d.diskMode = kind === 'disk' ? 'existing' : kind === 'iso' ? 'iso' : 'new';
    d.createDiffDisk = false;
  }
  d.sourceKind = kind;
  d.sourceFile = path;
  d.isoPath = kind === 'iso' ? path : '';
  d.existingDiskPath = kind === 'disk' ? path : '';
}
