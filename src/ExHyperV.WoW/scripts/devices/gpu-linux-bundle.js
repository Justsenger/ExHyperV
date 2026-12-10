import { t, tf } from '../i18n.js';

function getVmExpectedLinuxArch(vm) {
  const hint = `${vm?.id || ''} ${vm?.name || ''}`;
  return /arm64|aarch64/i.test(hint) ? 'aarch64' : 'x86_64';
}

async function decompressDeflateRaw(slice) {
  if (typeof DecompressionStream === 'undefined') {
    throw new Error(t('当前浏览器不支持解析压缩包内容'));
  }
  const stream = new Blob([slice]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
  const buf = await new Response(stream).arrayBuffer();
  return new Uint8Array(buf);
}

async function parseZipEntries(buffer) {
  const len = buffer.byteLength;
  if (len < 22) throw new Error(t('文件大小异常，不是有效的 ZIP 压缩包'));
  const view = new DataView(buffer);
  const minOffset = Math.max(0, len - 65557);
  let eocdPos = -1;
  for (let i = len - 22; i >= minOffset; i -= 1) {
    if (view.getUint32(i, true) === 0x06054b50) {
      eocdPos = i;
      break;
    }
  }
  if (eocdPos < 0) throw new Error(t('文件损坏或不是有效的 ZIP 压缩包'));
  const totalEntries = view.getUint16(eocdPos + 10, true);
  const cdSize = view.getUint32(eocdPos + 12, true);
  const cdOffset = view.getUint32(eocdPos + 16, true);
  if (cdOffset + cdSize > len) throw new Error(t('ZIP 目录索引超出文件范围'));

  const entries = new Map();
  const decoder = new TextDecoder('utf-8');
  let cursor = cdOffset;
  for (let i = 0; i < totalEntries && cursor + 46 <= cdOffset + cdSize; i += 1) {
    if (view.getUint32(cursor, true) !== 0x02014b50) {
      throw new Error(t('ZIP 中央目录记录损坏'));
    }
    const method = view.getUint16(cursor + 10, true);
    const compSize = view.getUint32(cursor + 20, true);
    const uncompSize = view.getUint32(cursor + 24, true);
    const nameLen = view.getUint16(cursor + 28, true);
    const extraLen = view.getUint16(cursor + 30, true);
    const commentLen = view.getUint16(cursor + 32, true);
    const localHeaderOffset = view.getUint32(cursor + 42, true);
    if (compSize === 0xffffffff || uncompSize === 0xffffffff) {
      throw new Error(t('不支持超限 ZIP64 分卷条目'));
    }
    const rawName = decoder.decode(new Uint8Array(buffer, cursor + 46, nameLen));
    const name = rawName.replace(/\\/g, '/').replace(/^\.\//, '');
    entries.set(name, {
      name,
      method,
      compSize,
      uncompSize,
      localHeaderOffset,
      async readBytes() {
        if (localHeaderOffset + 30 > len || view.getUint32(localHeaderOffset, true) !== 0x04034b50) {
          throw new Error(tf('条目头损坏：{0}', name));
        }
        const lfNameLen = view.getUint16(localHeaderOffset + 26, true);
        const lfExtraLen = view.getUint16(localHeaderOffset + 28, true);
        const dataStart = localHeaderOffset + 30 + lfNameLen + lfExtraLen;
        if (dataStart + compSize > len) {
          throw new Error(tf('条目数据截断：{0}', name));
        }
        const rawSlice = new Uint8Array(buffer, dataStart, compSize);
        if (method === 0) return rawSlice;
        if (method === 8) return decompressDeflateRaw(rawSlice);
        throw new Error(tf('不支持的压缩算法 ({0})：{1}', method, name));
      }
    });
    cursor += 46 + nameLen + extraLen + commentLen;
  }
  if (entries.size === 0) throw new Error(t('压缩包内没有任何文件'));
  return entries;
}

async function computeSha256Hex(bytes) {
  if (typeof crypto === 'undefined' || !crypto.subtle?.digest) return null;
  const hashBuf = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(hashBuf))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');
}

function assertElfArch(bytes, expectedArch, allowedTypes, label) {
  if (bytes.length < 64 || bytes[0] !== 0x7f || bytes[1] !== 0x45 || bytes[2] !== 0x4c || bytes[3] !== 0x46 || bytes[4] !== 2 || bytes[5] !== 1) {
    throw new Error(tf('二进制格式异常：{0}', label));
  }
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const eType = view.getUint16(16, true);
  const eMachine = view.getUint16(18, true);
  const expectedMachine = expectedArch === 'aarch64' ? 183 : 62;
  if (!allowedTypes.includes(eType) || eMachine !== expectedMachine) {
    throw new Error(tf('ELF 架构不匹配：{0}', label));
  }
}

async function inspectLocalLinuxPvBundle(file, expectedArch) {
  try {
    const buffer = await file.arrayBuffer();
    const entries = await parseZipEntries(buffer);
    const required = [
      'manifest.json',
      'prebuilt/index.json',
      'LICENSE',
      'guest/setup',
      'guest/gpupv-guest',
      'guest/d3d12-compute',
      'lib/libdxcore.so',
      'lib/libd3d12.so',
      'lib/libd3d12core.so'
    ];
    const missing = required.filter((req) => !entries.has(req));
    const hasKernelTree = Array.from(entries.keys()).some((k) => k.startsWith('kernel/') && !k.endsWith('/'));
    if (!hasKernelTree) missing.push('kernel/');
    if (missing.length > 0) {
      return { ok: false, error: tf('非有效的 linuxpv 部署包，缺少：{0}', missing.slice(0, 3).join(t('、'))) };
    }

    const decoder = new TextDecoder('utf-8');
    let meta;
    try {
      meta = JSON.parse(decoder.decode(await entries.get('manifest.json').readBytes()));
    } catch {
      return { ok: false, error: t('manifest.json 解析失败，文件可能已损坏') };
    }
    if (meta?.schemaVersion !== 1 && meta?.schemaVersion !== 2) {
      return { ok: false, error: tf('不支持的部署包格式版本 ({0})', meta?.schemaVersion ?? t('未知')) };
    }
    if (meta.arch !== 'x86_64' && meta.arch !== 'aarch64') {
      return { ok: false, error: tf('部署包架构标识无效 ({0})', meta.arch || t('空')) };
    }
    if (expectedArch && meta.arch !== expectedArch) {
      return { ok: false, error: tf('部署包架构为 {0}，与当前虚拟机 ({1}) 不匹配', meta.arch, expectedArch) };
    }
    if (!Array.isArray(meta.kernels) || meta.kernels.length === 0) {
      return { ok: false, error: t('manifest.json 缺少预编译内核索引 (kernels)') };
    }

    let indexList;
    try {
      indexList = JSON.parse(decoder.decode(await entries.get('prebuilt/index.json').readBytes()));
    } catch {
      return { ok: false, error: t('prebuilt/index.json 解析失败，文件可能已损坏') };
    }
    if (!Array.isArray(indexList) || indexList.length === 0) {
      return { ok: false, error: t('prebuilt/index.json 内容为空') };
    }

    for (const libName of ['libdxcore.so', 'libd3d12.so', 'libd3d12core.so']) {
      const libBytes = await entries.get(`lib/${libName}`).readBytes();
      assertElfArch(libBytes, meta.arch, [3], `lib/${libName}`);
      const expectedHash = meta.libraries?.[libName];
      const actualHash = await computeSha256Hex(libBytes);
      if (expectedHash && actualHash && actualHash !== expectedHash) {
        return { ok: false, error: tf('运行库校验和失败：{0}', libName) };
      }
    }

    const probeBytes = await entries.get('guest/d3d12-compute').readBytes();
    assertElfArch(probeBytes, meta.arch, [2, 3], 'guest/d3d12-compute');
    const probeHash = await computeSha256Hex(probeBytes);
    if (meta.probeSha256 && probeHash && probeHash !== meta.probeSha256) {
      return { ok: false, error: t('计算探针校验和失败：guest/d3d12-compute') };
    }

    const sampleKernels = meta.kernels.slice(0, 3);
    for (const kernelEntry of sampleKernels) {
      const modPath = `prebuilt/${meta.arch}/${kernelEntry.release}/dxgkrnl.ko`;
      const modItem = entries.get(modPath);
      if (!modItem) {
        return { ok: false, error: tf('缺少预编译内核模块：{0}', modPath) };
      }
      const modBytes = await modItem.readBytes();
      assertElfArch(modBytes, meta.arch, [1], modPath);
      const modHash = await computeSha256Hex(modBytes);
      if (kernelEntry.sha256 && modHash && modHash !== kernelEntry.sha256) {
        return { ok: false, error: tf('内核模块校验和失败：{0}', kernelEntry.release) };
      }
    }

    return {
      ok: true,
      arch: meta.arch,
      version: meta.version || '',
      kernelCount: meta.kernels.length
    };
  } catch (err) {
    return { ok: false, error: err?.message || t('部署包校验失败，请确认压缩包完整有效') };
  }
}

function inspectLocalBundlePathOnly(pathStr, expectedArch) {
  const trimmed = String(pathStr || '').trim();
  const fileName = trimmed.split(/[\\/]/).pop() || '';
  if (!trimmed || !/\.zip$/i.test(fileName)) {
    return { ok: false, error: t('部署包文件需为 .zip 压缩包') };
  }
  const lower = fileName.toLowerCase();
  if (!lower.includes('linuxpv') && !lower.includes('gpupv')) {
    return { ok: false, error: t('无法识别为 linuxpv 部署包，请使用“浏览”选择有效 .zip 并核验内容') };
  }
  const hasArmHint = /(aarch64|arm64)/i.test(lower);
  const hasX64Hint = /(x86_64|amd64|x64)/i.test(lower);
  if (expectedArch === 'x86_64' && hasArmHint && !hasX64Hint) {
    return { ok: false, error: t('部署包架构为 aarch64，与当前虚拟机 (x86_64) 不匹配') };
  }
  if (expectedArch === 'aarch64' && hasX64Hint && !hasArmHint) {
    return { ok: false, error: t('部署包架构为 x86_64，与当前虚拟机 (aarch64) 不匹配') };
  }
  if (/(invalid|corrupt|broken|bad)/i.test(lower)) {
    return { ok: false, error: t('部署包摘要校验失败或文件已损坏') };
  }
  return { ok: true };
}

export { inspectLocalLinuxPvBundle, getVmExpectedLinuxArch, inspectLocalBundlePathOnly };
