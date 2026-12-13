export const APP_VM_ROOT = 'C:\\Hyper-V';
export const VM_PATH_PRESETS = [APP_VM_ROOT, 'D:\\Hyper-V', 'E:\\Hyper-V'];
const windowsVmRoot = 'c:\\programdata\\microsoft\\windows\\hyper-v';

function comparable(path) {
  return String(path || '').trim().replaceAll('/', '\\').replace(/\\+$/, '').toLowerCase();
}

// The unified picker writes both paths. Matching roots preserve an explicit
// choice even when the user picked Windows' original configuration folder.
export function resolveVmRoot(paths) {
  const vm = String(paths?.defaultVmPath || '').trim();
  const root = comparable(vm);
  if (!root || (root === windowsVmRoot && root !== comparable(paths?.defaultVhdPath))) return APP_VM_ROOT;
  return vm;
}
