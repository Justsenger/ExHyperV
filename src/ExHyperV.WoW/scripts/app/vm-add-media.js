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
