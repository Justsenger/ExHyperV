import { execFileSync } from 'node:child_process';
import { cpSync, existsSync, lstatSync, mkdirSync, readlinkSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const WEBSITE_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const REPO_ROOT = path.resolve(WEBSITE_ROOT, '..');
const DEFAULT_SIBLING = path.resolve(REPO_ROOT, '..', 'WinOnWeb');
const CACHE_CLONE = path.join(REPO_ROOT, '.cache', 'website', 'winonweb');
const SAFE_GIT_REF_RE = /^(?!\/|-)(?!.*(?:\.\.|\/\/|@\{|\\))[\w./-]{1,128}(?<!\.lock|\/|\.)$/;
const FULL_COMMIT_SHA_RE = /^[0-9a-f]{40}$/i;

export function isPinnedCommitSha(rawRef) {
  return FULL_COMMIT_SHA_RE.test(String(rawRef || '').trim());
}

export function validateGitRef(rawRef, { requirePinnedRef = false } = {}) {
  const trimmed = String(rawRef || '').trim();
  if (!SAFE_GIT_REF_RE.test(trimmed)) {
    throw new Error(`[sync-winonweb] Unsafe WINONWEB_REF rejected: ${JSON.stringify(rawRef)}`);
  }
  if (requirePinnedRef && !isPinnedCommitSha(trimmed)) {
    throw new Error(
      `[sync-winonweb] Release/strict mode requires WINONWEB_REF to be pinned to a 40-character hex commit SHA, got: ${JSON.stringify(rawRef)}`,
    );
  }
  return isPinnedCommitSha(trimmed) ? trimmed.toLowerCase() : trimmed;
}

export function validateGitRepoUrl(rawUrl) {
  const trimmed = String(rawUrl || '').trim();
  if (!trimmed || trimmed.startsWith('-')) {
    throw new Error(`[sync-winonweb] Unsafe WINONWEB_REPO rejected: ${JSON.stringify(rawUrl)}`);
  }
  let parsed;
  try {
    parsed = new URL(trimmed);
  } catch {
    throw new Error(`[sync-winonweb] Invalid WINONWEB_REPO URL: ${JSON.stringify(rawUrl)}`);
  }
  if (parsed.protocol !== 'https:') {
    throw new Error(`[sync-winonweb] WINONWEB_REPO must use https://: ${trimmed}`);
  }
  return trimmed;
}

export function resolveSyncConfig(env = process.env, argv = process.argv.slice(2)) {
  const requirePinnedRef =
    String(env.WINONWEB_REQUIRE_PINNED_REF || '').trim() === '1' ||
    argv.includes('--require-pinned-ref') ||
    argv.includes('--strict');
  const rawRef = env.WINONWEB_REF;
  if (requirePinnedRef && !String(rawRef || '').trim()) {
    throw new Error('[sync-winonweb] Release/strict mode requires WINONWEB_REF to be set to a 40-character hex commit SHA.');
  }
  return {
    requirePinnedRef,
    remoteUrl: validateGitRepoUrl(env.WINONWEB_REPO || 'https://github.com/Justsenger/WinOnWeb.git'),
    remoteRef: validateGitRef(rawRef || 'main', { requirePinnedRef }),
  };
}

function hasShellSource(dir) {
  return (
    Boolean(dir) &&
    existsSync(path.join(dir, 'src', 'shells', 'win11')) &&
    existsSync(path.join(dir, 'src', 'wow'))
  );
}

function verifyCheckedOutSha(dir, expectedSha) {
  const head = execFileSync('git', ['-C', dir, 'rev-parse', 'HEAD'], { encoding: 'utf8' }).trim().toLowerCase();
  if (head !== expectedSha.toLowerCase()) {
    throw new Error(`[sync-winonweb] Checked out commit ${head} does not match pinned WINONWEB_REF ${expectedSha}`);
  }
}

function resolveSourceRoot({ remoteUrl, remoteRef, requirePinnedRef }) {
  const explicit = process.env.WINONWEB_DIR ? path.resolve(process.env.WINONWEB_DIR) : null;
  if (hasShellSource(explicit)) {
    if (requirePinnedRef) verifyCheckedOutSha(explicit, remoteRef);
    return { dir: explicit, mode: 'env' };
  }
  if (!requirePinnedRef && process.env.WINONWEB_REMOTE !== '1' && hasShellSource(DEFAULT_SIBLING)) {
    return { dir: DEFAULT_SIBLING, mode: 'local-sibling' };
  }

  mkdirSync(path.dirname(CACHE_CLONE), { recursive: true });
  const pinnedSha = isPinnedCommitSha(remoteRef);
  if (existsSync(path.join(CACHE_CLONE, '.git'))) {
    try {
      execFileSync('git', ['-C', CACHE_CLONE, 'remote', 'set-url', 'origin', remoteUrl], { stdio: 'inherit' });
      execFileSync('git', ['-C', CACHE_CLONE, 'fetch', '--depth', '1', '--', 'origin', remoteRef], {
        stdio: 'inherit',
      });
      execFileSync('git', ['-C', CACHE_CLONE, 'checkout', '-f', 'FETCH_HEAD'], { stdio: 'inherit' });
    } catch (error) {
      if (!requirePinnedRef && !process.env.CI && hasShellSource(CACHE_CLONE)) {
        console.warn(`[sync-winonweb] Unable to reach ${remoteUrl}; using cached checkout.`);
        return { dir: CACHE_CLONE, mode: 'cached-offline' };
      }
      throw error;
    }
  } else if (pinnedSha) {
    rmSync(CACHE_CLONE, { recursive: true, force: true });
    mkdirSync(CACHE_CLONE, { recursive: true });
    execFileSync('git', ['-C', CACHE_CLONE, 'init'], { stdio: 'inherit' });
    execFileSync('git', ['-C', CACHE_CLONE, 'remote', 'add', 'origin', remoteUrl], { stdio: 'inherit' });
    execFileSync('git', ['-C', CACHE_CLONE, 'fetch', '--depth', '1', '--', 'origin', remoteRef], { stdio: 'inherit' });
    execFileSync('git', ['-C', CACHE_CLONE, 'checkout', '-f', 'FETCH_HEAD'], { stdio: 'inherit' });
  } else {
    rmSync(CACHE_CLONE, { recursive: true, force: true });
    execFileSync('git', ['clone', '--depth', '1', `--branch=${remoteRef}`, '--', remoteUrl, CACHE_CLONE], {
      stdio: 'inherit',
    });
  }
  if (pinnedSha) {
    verifyCheckedOutSha(CACHE_CLONE, remoteRef);
  }
  return { dir: CACHE_CLONE, mode: 'remote-clone' };
}

function linkOrCopyDir(sourceDir, targetDir, preferCopy = false) {
  if (!existsSync(sourceDir)) {
    throw new Error(`Missing WinOnWeb directory: ${sourceDir}`);
  }
  mkdirSync(path.dirname(targetDir), { recursive: true });

  const existingStat = lstatSync(targetDir, { throwIfNoEntry: false });
  if (existingStat) {
    if (!preferCopy && existingStat.isSymbolicLink()) {
      const currentTarget = path.resolve(path.dirname(targetDir), readlinkSync(targetDir));
      if (currentTarget === path.resolve(sourceDir)) return;
    }
    rmSync(targetDir, { recursive: true, force: true });
  }

  if (!preferCopy) {
    try {
      const linkType = process.platform === 'win32' ? 'junction' : 'dir';
      symlinkSync(sourceDir, targetDir, linkType);
      return;
    } catch {
      // Fall back to copying when symlinks/junctions are disallowed.
    }
  }
  cpSync(sourceDir, targetDir, { recursive: true, force: true });
}

function main() {
  const config = resolveSyncConfig(process.env, process.argv.slice(2));
  const { dir: winOnWebDir, mode } = resolveSourceRoot(config);
  if (mode === 'local-sibling' || mode === 'env') {
    rmSync(CACHE_CLONE, { recursive: true, force: true });
  }
  const preferCopy = Boolean(process.env.CI) || mode === 'remote-clone' || mode === 'cached-offline';
  rmSync(path.join(WEBSITE_ROOT, 'src', 'win11-shell'), { recursive: true, force: true });
  linkOrCopyDir(path.join(winOnWebDir, 'src', 'shells', 'win11'), path.join(WEBSITE_ROOT, 'src', 'shells', 'win11'), preferCopy);
  linkOrCopyDir(path.join(winOnWebDir, 'src', 'wow'), path.join(WEBSITE_ROOT, 'src', 'wow'), preferCopy);
  linkOrCopyDir(path.join(winOnWebDir, 'public', 'win11'), path.join(WEBSITE_ROOT, 'public', 'win11'), preferCopy);
  linkOrCopyDir(path.join(winOnWebDir, 'public', 'wow'), path.join(WEBSITE_ROOT, 'public', 'wow'), preferCopy);
  rmSync(path.join(WEBSITE_ROOT, 'public', 'wow-bundles'), { recursive: true, force: true });
  // Copy public/packages excluding static .wow game archives (Survivalcraft is served from R2 via worker.js)
  const packagesSrc = path.join(winOnWebDir, 'public', 'packages');
  const packagesDst = path.join(WEBSITE_ROOT, 'public', 'packages');
  rmSync(packagesDst, { recursive: true, force: true });
  mkdirSync(packagesDst, { recursive: true });
  cpSync(packagesSrc, packagesDst, {
    recursive: true,
    filter: (src) => !src.toLowerCase().endsWith('.wow'),
  });
  writeFileSync(path.join(packagesDst, 'catalog.json'), '[]\n', 'utf8');

  console.log(`[sync-winonweb] Ready (${mode}): ${winOnWebDir}`);
}

const isMainModule = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMainModule) {
  main();
}
