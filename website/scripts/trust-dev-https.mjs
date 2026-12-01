import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { X509Certificate } from 'node:crypto';
import { CER_PATH, ensureDevHttpsCert } from './dev-https.mjs';

const ensure = ensureDevHttpsCert();
if (!ensure.ready) {
  console.error(`无法生成开发证书：${ensure.error ?? 'unknown error'}`);
  process.exit(1);
}

if (process.platform !== 'win32') {
  console.log(`已生成公钥证书：${CER_PATH}，请在当前系统的受信任根证书存储中手动信任。`);
  process.exit(0);
}

const thumbprint = new X509Certificate(readFileSync(CER_PATH)).fingerprint256.replaceAll(':', '');
const escapedCer = CER_PATH.replace(/'/g, "''");
const psScript = [
  '$ErrorActionPreference = "Stop"',
  `$cer = '${escapedCer}'`,
  `$thumb = '${thumbprint}'`,
  'if ((Test-Path "Cert:\\LocalMachine\\Root\\$thumb") -or (Test-Path "Cert:\\CurrentUser\\Root\\$thumb")) { Write-Output "ALREADY_TRUSTED:$thumb"; exit 0 }',
  '$id = [Security.Principal.WindowsIdentity]::GetCurrent()',
  '$isAdmin = ([Security.Principal.WindowsPrincipal]::new($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)',
  '$store = if ($isAdmin) { "Cert:\\LocalMachine\\Root" } else { "Cert:\\CurrentUser\\Root" }',
  'Import-Certificate -FilePath $cer -CertStoreLocation $store | Out-Null',
  'Write-Output "TRUSTED:$store`:$thumb"',
].join('; ');

const res = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', psScript], {
  stdio: 'inherit',
  windowsHide: true,
});
process.exit(res.status ?? 1);
