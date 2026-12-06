import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { resolveOsSummary } from '../src/data/os-hyperv-profiles.js';

const root = process.cwd();
const catalog = JSON.parse(await readFile(path.join(root, 'src/data/catalog.json'), 'utf8'));
const descriptions = JSON.parse(await readFile(path.join(root, 'src/data/os-descriptions.json'), 'utf8'));

const FORBIDDEN_PUNCT = /[;；·]/;
const FORBIDDEN_PLACEHOLDER = /\{[a-z_]+\}|\bundefined\b|\bnull\b/i;
const FORBIDDEN_RELATIVE_TIME = /目前最新|当前最新|刚刚发布|距离停服|即将发布|暂未发布|现已停止/;
const FORBIDDEN_MARKETING = /划时代|革命性|极致体验|完美支持|深受喜爱/;
const FORBIDDEN_ENGINE_NOTES = /(?:需使用|仅支持)[^。]*第一代虚拟机|关闭安全启动|转换为\s*VHD|安全启动设置/;

const issues = [];
const branchPairs = new Set();
const families = new Set();
let checked = 0;

for (const category of catalog.categories) {
  families.add(category.name);
  for (const group of category.groups) {
    branchPairs.add(`${category.name}::${group.name}`);
    for (const device of group.devices) {
      const version = { ...device, family: category.name, branch: group.name };
      const summary = resolveOsSummary(version);
      checked++;
      const ctx = `${category.name}/${group.name}/${device.codename}`;
      if (!summary || typeof summary !== 'string') {
        issues.push(`${ctx}: 缺少描述`);
        continue;
      }
      if (summary.length < 24 || summary.length > 110) {
        issues.push(`${ctx}: 长度超出 24-110 字范围 (${summary.length}): ${summary}`);
      }
      if (FORBIDDEN_PUNCT.test(summary)) {
        issues.push(`${ctx}: 含禁用标点 (;, ；, ·): ${summary}`);
      }
      if (FORBIDDEN_PLACEHOLDER.test(summary)) {
        issues.push(`${ctx}: 含未替换占位符: ${summary}`);
      }
      if (FORBIDDEN_RELATIVE_TIME.test(summary)) {
        issues.push(`${ctx}: 含易过时相对时间表述: ${summary}`);
      }
      if (FORBIDDEN_MARKETING.test(summary)) {
        issues.push(`${ctx}: 含空洞营销词: ${summary}`);
      }
      if (FORBIDDEN_ENGINE_NOTES.test(summary)) {
        issues.push(`${ctx}: 混入安装引擎注意点文案: ${summary}`);
      }
    }
  }
}

for (const pair of branchPairs) {
  if (!descriptions.branch_templates?.[pair]) {
    issues.push(`branch_templates 缺少分支兜底模板: ${pair}`);
  }
}
for (const fam of families) {
  if (!descriptions.family_templates?.[fam]) {
    issues.push(`family_templates 缺少家族兜底模板: ${fam}`);
  }
}

// Verify future unseen versions auto-resolve cleanly via L3 templates
const futureSamples = [
  { family: 'Ubuntu', branch: 'Desktop', codename: 'ubuntu-28-04', name: 'Ubuntu 28.04 LTS' },
  { family: 'Fedora', branch: 'Workstation', codename: 'fedora-workstation-46', name: 'Fedora Workstation 46', release_version: '46' },
  { family: 'Alpine Linux', branch: 'Virtual', codename: 'alpine-virtual-3-26-0', name: 'Alpine Linux 3.26.0 Virtual', release_version: '3.26.0' },
  { family: 'Windows', branch: 'Windows Desktop', codename: 'windows-12-27h2', name: 'Windows 12 27H2' },
];
for (const sample of futureSamples) {
  const s = resolveOsSummary(sample);
  assert(s.length >= 24 && !FORBIDDEN_PLACEHOLDER.test(s) && !FORBIDDEN_PUNCT.test(s), `Future fallback invalid for ${sample.codename}: ${s}`);
}

assert.equal(issues.length, 0, `OS description quality check failed (${issues.length}):\n${issues.slice(0, 20).join('\n')}`);
console.log(`OS descriptions verified: ${checked}/${catalog.total} versions, ${branchPairs.size} branch templates, ${families.size} family fallbacks, 0 issues.`);
