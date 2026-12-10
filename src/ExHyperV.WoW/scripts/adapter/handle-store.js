import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createHandleStore(context) {
  const { client, adapterState } = context;

  const scopeHandles = new Map();
  const activeHandlePins = new Map();
  const deferredReleaseHandles = new Set();
  let vmQueryFieldHandlesPromise = null;

  function collectTreeHandles(node, out = new Set()) {
    if (!node || typeof node !== 'object') return out;
    if (Array.isArray(node)) {
      for (const item of node) collectTreeHandles(item, out);
      return out;
    }
    const h = pickField(node, '$handle');
    if (typeof h === 'string' && h) out.add(h);
    for (const [k, v] of Object.entries(node)) {
      if (k !== '$handle' && v && typeof v === 'object') collectTreeHandles(v, out);
    }
    return out;
  }

  function pinHandlesFrom(value) {
    const handles = Array.from(collectTreeHandles(value));
    for (const h of handles) {
      activeHandlePins.set(h, (activeHandlePins.get(h) || 0) + 1);
      deferredReleaseHandles.delete(h);
    }
    return () => {
      for (const h of handles) {
        const nextCount = (activeHandlePins.get(h) || 0) - 1;
        if (nextCount > 0) {
          activeHandlePins.set(h, nextCount);
        } else {
          activeHandlePins.delete(h);
          if (deferredReleaseHandles.delete(h) && client.isConnected) {
            void client.releaseObject(h);
          }
        }
      }
    };
  }

  async function withPinnedHandles(values, fn) {
    const unpin = pinHandlesFrom(values);
    try {
      return await fn();
    } finally {
      unpin?.();
    }
  }

  function releaseUnusedHandles(candidates) {
    if (!candidates || candidates.size === 0 || !client.isConnected) return;
    const pinned = new Set();
    if (adapterState.vmQueryHandle) pinned.add(adapterState.vmQueryHandle);
    if (adapterState.vmGpuHandle) pinned.add(adapterState.vmGpuHandle);
    for (const set of scopeHandles.values()) {
      for (const h of set) pinned.add(h);
    }
    for (const h of candidates) {
      if (!pinned.has(h)) {
        if ((activeHandlePins.get(h) || 0) > 0) {
          deferredReleaseHandles.add(h);
        } else {
          void client.releaseObject(h);
        }
      }
    }
  }

  function replaceScopeHandles(scopeKey, payload) {
    const prev = scopeHandles.get(scopeKey);
    const next = collectTreeHandles(payload);
    if (next.size > 0) scopeHandles.set(scopeKey, next);
    else scopeHandles.delete(scopeKey);
    if (prev && prev.size > 0) {
      const obsolete = new Set();
      for (const h of prev) {
        if (!next.has(h)) obsolete.add(h);
      }
      releaseUnusedHandles(obsolete);
    }
  }

  function clearAllScopeHandles() {
    scopeHandles.clear();
    deferredReleaseHandles.clear();
    activeHandlePins.clear();
    vmQueryFieldHandlesPromise = null;
  }

  function rawArg(item) {
    if (!item || typeof item !== 'object') return item;
    const raw = item._raw || item;
    const h = pickField(raw, '$handle');
    if (typeof h === 'string' && h) return { $handle: h };
    return raw;
  }

  function isStaleHandleError(err) {
    if (!err) return false;
    const msg = String(err.message || '');
    const errKind = String(pickField(err.payload, 'errorKind', 'ErrorKind') || '');
    return (
      msg.includes('对象编号已失效') ||
      msg.includes('对象句柄') ||
      (err.status === 404 && /objects|handle|对象/i.test(msg)) ||
      (errKind === 'NotFound' && /handle|对象/i.test(msg)) ||
      /object\s*(?:id|handle).*(?:invalid|expired|not\s*found)/i.test(msg)
    );
  }

  function invalidateCachedHandles() {
    if (adapterState.vmQueryHandle) {
      client.forgetHandle?.(adapterState.vmQueryHandle);
      adapterState.vmQueryHandle = null;
    }
    if (adapterState.vmGpuHandle) {
      client.forgetHandle?.(adapterState.vmGpuHandle);
      adapterState.vmGpuHandle = null;
    }
    clearAllScopeHandles();
  }

  const VM_DETAIL_QUERY_KEYS = [
    'StorageGlobal.AllowFullScsiCommandSet',
    'PowerBattery.EnableHibernation',
    'PowerBattery.TurnOffOnGuestRestart',
    'Console.LockOnDisconnect',
    'Identity.ConfigurationFilePath',
    'Identity.GuestStateFilePath',
    'Identity.RuntimeStateFilePath'
  ];

  async function ensureVmQueryFields() {
    if (vmQueryFieldHandlesPromise) return vmQueryFieldHandlesPromise;
    const pending = (async () => {
      const entries = await Promise.all(
        VM_DETAIL_QUERY_KEYS.map(async (key) => {
          try {
            const raw = await client.call('M:ExHyperV.Services.VmQueryFields.Find(System.String)', { id: key }, { retainResult: true, raw: true });
            const h = pickField(raw, '$handle');
            return h ? [key, h] : null;
          } catch {
            return null;
          }
        })
      );
      const map = {};
      for (const item of entries) {
        if (item) map[item[0]] = item[1];
      }
      if (Object.keys(map).length === 0 && VM_DETAIL_QUERY_KEYS.length > 0 && vmQueryFieldHandlesPromise === pending) {
        vmQueryFieldHandlesPromise = null;
      }
      return map;
    })().catch(() => {
      if (vmQueryFieldHandlesPromise === pending) {
        vmQueryFieldHandlesPromise = null;
      }
      return {};
    });
    vmQueryFieldHandlesPromise = pending;
    return pending;
  }

  async function readVmQueryFieldValues(vmId) {
    const fieldMap = await ensureVmQueryFields();
    const fieldHandles = Object.values(fieldMap).map((h) => ({ $handle: h }));
    if (fieldHandles.length === 0) return {};
    let reqHandle = null;
    try {
      const reqRaw = await client.call(
        'M:ExHyperV.Services.VmQueryRequest.#ctor(System.Collections.Generic.IEnumerable{ExHyperV.Services.VmQueryField},System.Collections.Generic.IEnumerable{System.Guid})',
        { fields: fieldHandles, vmIds: [vmId] },
        { retainResult: true, raw: true }
      );
      reqHandle = pickField(reqRaw, '$handle');
      if (!reqHandle) return {};
      /** @type {import('../../types/contracts.js').FieldCase<import('../../types/contracts.js').VmQueryResult> | null} */
      const res = await callWithVmQueryHandle(
        'M:ExHyperV.Services.VmQueryService.QueryAsync(ExHyperV.Services.VmQueryRequest,System.Threading.CancellationToken)',
        { request: { $handle: reqHandle } }
      );
      const rows = Array.isArray(pickField(res, 'VirtualMachines', 'virtualMachines'))
        ? pickField(res, 'VirtualMachines', 'virtualMachines')
        : [];
      const row = rows[0];
      const vals = pickField(row, 'Values', 'values') || {};
      const out = {};
      for (const [k, entry] of Object.entries(vals)) {
        const hasVal = pickField(entry, 'HasValue', 'hasValue');
        const state = pickField(entry, 'State', 'state');
        if (hasVal === true || state === 'Available' || state === 0) {
          out[k] = pickField(entry, 'UntypedValue', 'untypedValue', 'Value', 'value');
        }
      }
      return out;
    } catch {
      return {};
    } finally {
      if (reqHandle) void client.releaseObject(reqHandle);
    }
  }

  async function ensureVmQueryHandle() {
    if (adapterState.vmQueryHandle) return adapterState.vmQueryHandle;
    adapterState.vmQueryHandle = await client.retainService('M:ExHyperV.Services.VmQueryService.#ctor');
    return adapterState.vmQueryHandle;
  }

  async function callWithVmQueryHandle(apiId, args = {}, opts = {}) {
    let handle = await ensureVmQueryHandle();
    try {
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      handle = await ensureVmQueryHandle();
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    }
  }

  async function ensureVmGpuHandle() {
    if (adapterState.vmGpuHandle) return adapterState.vmGpuHandle;
    try {
      const vmQueryHandle = await ensureVmQueryHandle();
      adapterState.vmGpuHandle = await client.retainService(
        'M:ExHyperV.Services.VmGpuService.#ctor(ExHyperV.Services.VmQueryService)',
        { queryService: { $handle: vmQueryHandle } }
      );
      return adapterState.vmGpuHandle;
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      const vmQueryHandle = await ensureVmQueryHandle();
      adapterState.vmGpuHandle = await client.retainService(
        'M:ExHyperV.Services.VmGpuService.#ctor(ExHyperV.Services.VmQueryService)',
        { queryService: { $handle: vmQueryHandle } }
      );
      return adapterState.vmGpuHandle;
    }
  }

  async function callWithVmGpuHandle(apiId, args = {}, opts = {}) {
    let handle = await ensureVmGpuHandle();
    try {
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      handle = await ensureVmGpuHandle();
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    }
  }

  return {
    callWithVmQueryHandle, replaceScopeHandles, rawArg, withPinnedHandles, clearAllScopeHandles,
    isStaleHandleError, releaseUnusedHandles, collectTreeHandles, callWithVmGpuHandle,
    readVmQueryFieldValues, pinHandlesFrom, ensureVmQueryHandle, ensureVmGpuHandle
  };
}
