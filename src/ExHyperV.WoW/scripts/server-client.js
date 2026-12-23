/**
 * HTTP + WebSocket transport client for ExHyperV.Server (/api/v1 & /ws/v1).
 * Safe to import in non-browser SSR/Node test environments.
 */

import { getAcceptLanguage, getUiLang, t, tf } from './i18n.js';

const SESSION_KEY_PREFIX = 'exhyperv.wow.serverSession.';

const FORBIDDEN_OBJECT_KEYS = new Set(['__proto__', 'constructor', 'prototype']);

/**
 * @param {unknown} obj
 * @param {...string} names
 * @returns {any} The value is supplied by the selected wire contract
 */
export function pickField(obj, ...names) {
  if (!obj || typeof obj !== 'object') return undefined;
  for (const name of names) {
    const keyStr = String(name);
    if (FORBIDDEN_OBJECT_KEYS.has(keyStr.toLowerCase())) continue;
    if (Object.prototype.hasOwnProperty.call(obj, keyStr)) return obj[keyStr];
  }
  const lowerMap = new Map();
  for (const key of Object.keys(obj)) {
    const low = key.toLowerCase();
    if (!FORBIDDEN_OBJECT_KEYS.has(low)) lowerMap.set(low, key);
  }
  for (const name of names) {
    const low = String(name).toLowerCase();
    if (FORBIDDEN_OBJECT_KEYS.has(low)) continue;
    const matched = lowerMap.get(low);
    if (matched !== undefined) return obj[matched];
  }
  return undefined;
}

export function normalizeServerUrl(raw) {
  const trimmed = String(raw || '').trim();
  if (!trimmed) {
    throw new Error(t('请输入 ExHyperV.Server 服务地址'));
  }
  let parsed;
  try {
    parsed = new URL(trimmed);
  } catch {
    throw new Error(t('服务地址格式无效，请输入完整的 http:// 或 https:// 地址'));
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
    throw new Error(t('仅支持 http:// 或 https:// 协议的服务地址'));
  }
  if (parsed.username || parsed.password || (parsed.pathname && parsed.pathname !== '/') || parsed.search || parsed.hash) {
    throw new Error(t('服务地址不可包含账号口令、子路径或查询参数'));
  }
  if (!parsed.port && parsed.protocol === 'http:') {
    return `${parsed.protocol}//${parsed.hostname}`;
  }
  return `${parsed.protocol}//${parsed.host}`;
}

export function isLoopbackHostname(hostname) {
  const h = String(hostname || '').toLowerCase().replace(/^\[|\]$/g, '');
  return h === 'localhost' || h === '127.0.0.1' || h === '::1';
}

export function getBrowserConnectionHint(serverUrl) {
  if (typeof window === 'undefined' || !window.location) return '';
  try {
    const target = new URL(serverUrl);
    if (window.location.protocol === 'https:' && target.protocol === 'http:' && !isLoopbackHostname(target.hostname)) {
      return t('当前页面为 HTTPS 安全上下文，浏览器会阻止直连非本机 HTTP 地址，请为 ExHyperV.Server 启用 HTTPS 证书。');
    }
  } catch {}
  return '';
}

function attachStructuredErrorFields(error, reply, fallbackSummary = '') {
  if (!reply || typeof reply !== 'object') {
    error.summary = String(error.message || fallbackSummary || '').trim();
    error.detail = '';
    error.errorKind = '';
    error.diagnosticCode = '';
    error.diagnosticArgs = [];
    error.code = undefined;
    error.errorSource = '';
    error.payload = reply ?? null;
    return error;
  }
  const rawSummary = pickField(reply, 'error', 'Error', 'message', 'Message');
  const rawDetail = pickField(reply, 'errorDetail', 'ErrorDetail', 'detail', 'Detail');
  const rawKind = pickField(reply, 'errorKind', 'ErrorKind');
  const rawDiagCode = pickField(reply, 'diagnosticCode', 'DiagnosticCode');
  const rawDiagArgs = pickField(reply, 'diagnosticArgs', 'DiagnosticArgs');
  const rawCode = pickField(reply, 'code', 'Code');
  const rawSource = pickField(reply, 'errorSource', 'ErrorSource');
  const summarySource =
    rawSummary !== undefined && rawSummary !== null && String(rawSummary).trim() !== ''
      ? rawSummary
      : (error.message || fallbackSummary || '');
  error.summary = String(summarySource).trim();
  error.detail = rawDetail !== undefined && rawDetail !== null ? String(rawDetail) : '';
  error.errorKind = rawKind !== undefined && rawKind !== null ? String(rawKind) : '';
  error.diagnosticCode = rawDiagCode !== undefined && rawDiagCode !== null ? String(rawDiagCode) : '';
  error.diagnosticArgs = Array.isArray(rawDiagArgs) ? rawDiagArgs.map((item) => String(item ?? '')) : [];
  error.code = rawCode;
  error.errorSource = rawSource !== undefined && rawSource !== null ? String(rawSource) : '';
  error.payload = reply;
  return error;
}

export function unwrapApiResponse(rawResult) {
  if (!rawResult || typeof rawResult !== 'object') return rawResult;
  const hasSuccess = pickField(rawResult, 'Success', 'success') !== undefined;
  const hasData = pickField(rawResult, 'HasData', 'hasData');
  const data = pickField(rawResult, 'Data', 'data');
  const err = pickField(rawResult, 'Error', 'error');
  if (hasSuccess) {
    const ok = Boolean(pickField(rawResult, 'Success', 'success'));
    if (!ok) {
      const fallback = t('宿主机操作失败');
      const error = new Error(err || fallback);
      throw attachStructuredErrorFields(error, rawResult, fallback);
    }
    if (data !== undefined || hasData !== undefined) return data;
    return rawResult;
  }
  if (hasData !== undefined) {
    if (!hasData && err) {
      const error = new Error(err);
      throw attachStructuredErrorFields(error, rawResult, err);
    }
    return data;
  }
  return rawResult;
}

function formatHttpFailure(status, body, baseUrl, actionLabel) {
  const msg = pickField(body, 'error', 'Error', 'message') || '';
  if (status === 401) {
    return msg || t('访问口令或令牌无效，或会话已过期');
  }
  if (status === 403) {
    const origin = typeof window !== 'undefined' && window.location ? window.location.origin : '';
    if ((msg.includes('来源') || /\borigin\b/i.test(msg)) && origin) {
      return tf('{0}（请在服务端参数中添加 --cors-origins {1}）', msg, origin);
    }
    return msg || t('宿主机拒绝了当前来源或无凭证连接请求');
  }
  if (status === 429) {
    return msg || t('登录尝试过于频繁，请等待 60 秒后重试');
  }
  return msg || tf('{0}失败（HTTP {1}）', actionLabel, status);
}

/** @param {{onUnauthorized?: (error: Error) => void}} [hooks] */
export function createServerClient(hooks = {}) {
  let generation = 0;
  function requireCurrent(expected) {
    if (expected !== generation) throw new DOMException('Connection changed', 'AbortError');
  }
  let baseUrl = '';
  let token = '';
  let sessionId = '';
  let expiresAt = '';
  let authMode = 'loopback';
  /** @type {import('../types/contracts.js').ServerInfo | null} */
  let serverInfo = null;
  const retainedHandles = new Set();

  function clearSessionState() {
    generation++;
    baseUrl = '';
    token = '';
    sessionId = '';
    expiresAt = '';
    authMode = 'loopback';
    serverInfo = null;
    retainedHandles.clear();
  }

  function storageKey(url) {
    return `${SESSION_KEY_PREFIX}${url}`;
  }

  function readStoredSession(url) {
    try {
      const normalized = normalizeServerUrl(url);
      const raw =
        (typeof sessionStorage !== 'undefined' && sessionStorage.getItem(storageKey(normalized))) ||
        (typeof localStorage !== 'undefined' && localStorage.getItem(storageKey(normalized))) ||
        '';
      if (!raw) return null;
      const parsed = JSON.parse(raw);
      if (!parsed || typeof parsed !== 'object' || !parsed.token) return null;
      if (parsed.expiresAt && Date.parse(parsed.expiresAt) <= Date.now() + 10000) {
        clearStoredSession(normalized);
        return null;
      }
      return parsed;
    } catch {
      return null;
    }
  }

  function saveStoredSession(url, data, persistLocal = false) {
    try {
      const normalized = normalizeServerUrl(url);
      const serialized = JSON.stringify({
        token: data.token,
        sessionId: data.sessionId || '',
        expiresAt: data.expiresAt || '',
        authMode: data.authMode || 'password',
        savedAt: new Date().toISOString()
      });
      if (typeof sessionStorage !== 'undefined') {
        sessionStorage.setItem(storageKey(normalized), serialized);
      }
      if (typeof localStorage !== 'undefined') {
        if (persistLocal) localStorage.setItem(storageKey(normalized), serialized);
        else localStorage.removeItem(storageKey(normalized));
      }
    } catch {}
  }

  function clearStoredSession(url) {
    try {
      const key = storageKey(url);
      sessionStorage?.removeItem(key);
      localStorage?.removeItem(key);
    } catch {}
  }

  function prepareRequest(url, extraHeaders = {}, overrideBaseUrl = null, overrideToken = null) {
    const root = overrideBaseUrl || baseUrl;
    if (!root) throw new Error(t('尚未连接到 ExHyperV.Server'));
    const hint = getBrowserConnectionHint(root);
    if (hint) throw new Error(hint);
    /** @type {Record<string, string>} */
    const headers = { ...extraHeaders };
    const hasAcceptLang = Object.keys(headers).some((k) => k.toLowerCase() === 'accept-language');
    if (!hasAcceptLang) {
      headers['Accept-Language'] = getAcceptLanguage();
    }
    const activeToken = overrideToken ?? (!overrideBaseUrl ? token : '');
    if (activeToken) {
      headers.Authorization = `Bearer ${activeToken}`;
    }
    return { root, headers };
  }

  async function executeFetch(url, method = 'GET', init = {}, overrideBaseUrl = null, overrideToken = null) {
    const owner = generation;
    const { root, headers } = prepareRequest(url, init.headers, overrideBaseUrl, overrideToken);
    let response;
    try {
      response = await fetch(`${root}${url}`, { ...init, method, headers });
    } catch (err) {
      const origin = typeof window !== 'undefined' && window.location ? window.location.origin : '';
      const rawMsg = err && err.message ? String(err.message) : t('网络不可达');
      throw new Error(
        origin
          ? tf('无法访问 {0}（{1}）。请确认 ExHyperV.Server 正在运行，且已配置 --cors-origins {2}', root, rawMsg, origin)
          : tf('无法访问 {0}（{1}）。请确认 ExHyperV.Server 正在运行', root, rawMsg)
      );
    }

    if (!response.ok) {
      let payload = null;
      const text = await response.text().catch(() => '');
      if (text) {
        try {
          payload = JSON.parse(text);
        } catch {
          payload = { error: text };
        }
      }
      const formatted = formatHttpFailure(response.status, payload, root, `${method} ${url}`);
      /** @type {Error & {status?: number}} */
      const error = new Error(formatted);
      error.status = response.status;
      attachStructuredErrorFields(error, payload, formatted);
      if (!overrideBaseUrl) requireCurrent(owner);
      if (response.status === 401 && !overrideBaseUrl && root === baseUrl && owner === generation) {
        const wasConnected = Boolean(serverInfo);
        clearStoredSession(root);
        clearSessionState();
        if (wasConnected) {
          hooks.onUnauthorized?.(error);
        }
      }
      throw error;
    }
    if (!overrideBaseUrl) requireCurrent(owner);
    return response;
  }

  async function requestJson(url, method = 'GET', body = undefined, extraHeaders = {}, overrideBaseUrl = null, signal, overrideToken = null) {
    const headers = { ...extraHeaders };
    /** @type {RequestInit} */
    const init = { headers, signal };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }
    const owner = generation;
    const response = await executeFetch(url, method, init, overrideBaseUrl, overrideToken);
    if (response.status === 204) return null;
    const text = await response.text();
    if (!overrideBaseUrl) requireCurrent(owner);
    if (!text) return null;
    try {
      return JSON.parse(text);
    } catch {
      return { error: text };
    }
  }

  async function requestFormData(url, formData, signal) {
    const owner = generation;
    const response = await executeFetch(url, 'POST', { body: formData, signal });
    if (response.status === 204) return null;
    const text = await response.text();
    requireCurrent(owner);
    if (!text) return null;
    try {
      return JSON.parse(text);
    } catch {
      return { error: text };
    }
  }

  async function getBinaryBlob(objectId, signal) {
    const response = await executeFetch(`/api/v1/binaries/${encodeURIComponent(objectId)}`, 'GET', { signal });
    return response.blob();
  }

  /** @returns {Promise<import('../types/contracts.js').ServerHealth>} */
  async function probeHealth(rawUrl) {
    const normalized = normalizeServerUrl(rawUrl);
    return requestJson('/api/v1/health', 'GET', undefined, {}, normalized);
  }

  /** @param {import('../types/contracts.js').ServerConnectOptions} [options] */
  async function connect({ url, password = '', rootToken = '', rememberSession = false, useStoredSession = true } = {}) {
    const normalized = normalizeServerUrl(url);
    const owner = ++generation;
    const health = await probeHealth(normalized);
    requireCurrent(owner);
    const authRequired = Boolean(pickField(health, 'authRequired'));

    let nextToken = '';
    let nextSessionId = '';
    let nextExpiresAt = '';
    let nextAuthMode = authRequired ? 'password' : 'loopback';

    if (authRequired) {
      const cleanToken = String(rootToken || '').trim();
      const cleanPass = String(password || '');
      if (!cleanPass && !cleanToken && useStoredSession) {
        const stored = readStoredSession(normalized);
        if (stored?.token) {
          nextToken = stored.token;
          nextSessionId = stored.sessionId || '';
          nextExpiresAt = stored.expiresAt || '';
          nextAuthMode = stored.authMode || 'session';
        }
      }

      if (!nextToken) {
        if (!cleanPass && !cleanToken) {
          throw new Error(t('该宿主机已启用鉴权，请输入访问口令或 32 位以上根令牌'));
        }
        const loginBody = cleanToken
          ? { token: cleanToken, clientName: 'ExHyperV.WoW' }
          : { password: cleanPass, clientName: 'ExHyperV.WoW' };
        const loginReply = await requestJson('/api/v1/auth/login', 'POST', loginBody, {}, normalized);
        nextToken = pickField(loginReply, 'token') || '';
        nextSessionId = pickField(loginReply, 'sessionId') || '';
        nextExpiresAt = pickField(loginReply, 'expiresAt') || '';
        nextAuthMode = cleanToken ? 'token' : 'password';
        if (!nextToken) {
          throw new Error(t('登录响应中缺少会话令牌'));
        }
      }
    }

    requireCurrent(owner);
    baseUrl = normalized;
    token = nextToken;
    sessionId = nextSessionId;
    expiresAt = nextExpiresAt;
    authMode = nextAuthMode;

    try {
      const info = await requestJson('/api/v1/server/info', 'GET');
      requireCurrent(owner);
      serverInfo = info;
    } catch (err) {
      if (owner !== generation) throw err;
      clearStoredSession(normalized);
      clearSessionState();
      throw err;
    }

    if (authRequired && token) {
      saveStoredSession(normalized, { token, sessionId, expiresAt, authMode }, rememberSession);
    }

    return {
      url: baseUrl,
      health,
      info: serverInfo,
      authMode,
      expiresAt
    };
  }

  async function disconnect() {
    const oldUrl = baseUrl;
    const oldToken = token;
    const oldSessionId = sessionId;
    const handles = Array.from(retainedHandles);
    if (oldUrl) clearStoredSession(oldUrl);
    clearSessionState();
    if (oldUrl) {
      for (const id of handles) {
        try {
          await requestJson(`/api/v1/objects/${encodeURIComponent(id)}`, 'DELETE', undefined, {}, oldUrl, undefined, oldToken);
        } catch {}
      }
      if (oldToken && oldSessionId) {
        try {
          await requestJson('/api/v1/auth/logout', 'POST', {}, {}, oldUrl, undefined, oldToken);
        } catch {}
      }
    }
  }

  async function replyOperation(operationId, requestId, value) {
    return requestJson(
      `/api/v1/operations/${encodeURIComponent(operationId)}/reply`,
      'POST',
      { requestId, value }
    );
  }

  async function cancelOperation(operationId) {
    return requestJson(`/api/v1/operations/${encodeURIComponent(operationId)}/cancel`, 'POST', {});
  }

  async function waitOperation(operationId, onProgress, opts = {}) {
    const safeOpId = encodeURIComponent(operationId);
    const timeoutMs = Number(opts.timeoutMs) > 0 ? Number(opts.timeoutMs) : 180000;
    const deadline = Date.now() + timeoutMs;
    const handledCallbacks = new Set();
    while (Date.now() < deadline) {
      if (opts.signal?.aborted) {
        await cancelOperation(operationId).catch(() => {});
        throw new Error(t('操作已取消'));
      }
      /** @type {import('../types/contracts.js').OperationStatus} */
      const status = await requestJson(`/api/v1/operations/${safeOpId}?eventLimit=50`, 'GET', undefined, {}, null, opts.signal);
      const eventItems = Array.isArray(status?.events)
        ? status.events
        : Array.isArray(status?.events?.events)
          ? status.events.events
          : [];
      if (onProgress && eventItems.length > 0) {
        await onProgress(eventItems, status, {
          operationId,
          reply: (requestId, value) => replyOperation(operationId, requestId, value),
          cancel: () => cancelOperation(operationId)
        });
      }
      const pending = Array.isArray(status?.pendingCallbacks) ? status.pendingCallbacks : [];
      if (pending.length > 0 && typeof opts.onCallback === 'function') {
        for (const cb of pending) {
          const reqId = pickField(cb, 'requestId', 'RequestId');
          if (!reqId || handledCallbacks.has(reqId)) continue;
          handledCallbacks.add(reqId);
          try {
            const answer = await opts.onCallback(cb, status, operationId);
            if (answer !== undefined) {
              await replyOperation(operationId, reqId, answer);
            }
          } catch (err) {
            await cancelOperation(operationId).catch(() => {});
            throw err;
          }
        }
      }
      if (
        status?.state === 'Completed' ||
        status?.state === 'Failed' ||
        status?.state === 'Cancelled' ||
        status?.state === 'RequiresVerification'
      ) {
        try {
          await requestJson(`/api/v1/operations/${safeOpId}`, 'DELETE');
        } catch {}
        const opResult = status?.result;
        if (opResult && typeof opResult === 'object' && ('success' in opResult || 'Success' in opResult)) {
          return opResult;
        }
        if (status?.state === 'Cancelled') {
          return { success: false, result: null, errorKind: 'Cancelled', error: t('后台操作已取消') };
        }
        if (status?.state !== 'Completed') {
          return { success: false, result: null, errorKind: status?.state || 'Failed', error: t('后台操作未完成') };
        }
        return { success: true, result: opResult ?? null, errorKind: null, error: null };
      }
      await new Promise((resolve) => setTimeout(resolve, 300));
    }
    await cancelOperation(operationId).catch(() => {});
    throw new Error(t('宿主机后台操作等待超时'));
  }

  async function call(apiId, args = {}, opts = {}) {
    const body = {
      apiId,
      arguments: args && typeof args === 'object' ? args : {},
      background: Boolean(opts.background),
      retainResult: Boolean(opts.retainResult)
    };
    if (opts.targetObjectId) body.targetObjectId = opts.targetObjectId;
    if (opts.typeArguments) body.typeArguments = opts.typeArguments;
    if (opts.methodArguments) body.methodArguments = opts.methodArguments;

    /** @type {import('../types/contracts.js').CoreApiReply<unknown> | {operationId: string} | null} */
    let reply = await requestJson('/api/v1/core/call', 'POST', body, {}, null, opts.signal);
    const replySuccess = pickField(reply, 'success', 'Success');
    if (reply && reply.operationId && replySuccess === undefined && opts.waitBackground !== false) {
      try { opts.onOperationStart?.(reply.operationId); } catch {}
      reply = /** @type {import('../types/contracts.js').CoreApiReply<unknown>} */ (await waitOperation(reply.operationId, opts.onProgress, opts));
    }

    if (reply && pickField(reply, 'success', 'Success') === false) {
      const fallback = tf('调用 {0} 失败', apiId);
      const rawErr = pickField(reply, 'error', 'Error');
      const msg = rawErr !== undefined && rawErr !== null && String(rawErr).trim() !== ''
        ? String(rawErr).trim()
        : fallback;
      const error = new Error(msg);
      throw attachStructuredErrorFields(error, reply, fallback);
    }
    const rawResult = reply ? pickField(reply, 'result', 'Result') ?? null : null;
    if (opts.retainResult) {
      const handle = pickField(rawResult, '$handle');
      if (handle) retainedHandles.add(handle);
    }
    if (opts.raw) return rawResult;
    return unwrapApiResponse(rawResult);
  }

  async function retainService(ctorApiId, args = {}) {
    const raw = await call(ctorApiId, args, { retainResult: true, raw: true });
    const handle = pickField(raw, '$handle');
    if (!handle) {
      throw new Error(tf('服务实例创建未返回对象句柄（{0}）', ctorApiId));
    }
    return handle;
  }

  async function releaseObject(objectId, opts = {}) {
    if (!objectId || !baseUrl) return true;
    try {
      await requestJson(`/api/v1/objects/${encodeURIComponent(objectId)}`, 'DELETE');
      retainedHandles.delete(objectId);
      return true;
    } catch (err) {
      const status = Number(err?.status ?? err?.statusCode ?? 0);
      const msg = String(err?.message || '');
      if (status === 404 || msg.includes('已失效') || msg.includes('不存在')) {
        retainedHandles.delete(objectId);
        return true;
      }
      if (opts?.throwOnError) throw err;
      return false;
    }
  }

  async function getProp(apiId, targetObjectId = null, args = {}) {
    const body = { apiId, arguments: args };
    if (targetObjectId) body.targetObjectId = targetObjectId;
    const reply = await requestJson('/api/v1/core/get', 'POST', body);
    return pickField(reply, 'value');
  }

  async function setProp(apiId, value, targetObjectId = null, args = {}) {
    const body = { apiId, arguments: args, value };
    if (targetObjectId) body.targetObjectId = targetObjectId;
    return requestJson('/api/v1/core/set', 'POST', body);
  }

  /**
   * @param {import('../types/contracts.js').ConsoleTicketScope} [scope]
   * @returns {Promise<import('../types/contracts.js').ConsoleTicket>}
   */
  async function issueWsTicket(scope = {}) {
    if (!baseUrl) throw new Error(t('尚未连接到 ExHyperV.Server'));
    if (!serverInfo?.authenticationMode || serverInfo.authenticationMode === 'loopback') {
      return { ticket: null, serverUrl: baseUrl };
    }
    const res = await requestJson('/api/v1/auth/ws-ticket', 'POST', scope);
    return { ticket: pickField(res, 'ticket'), expiresAt: pickField(res, 'expiresAt'), serverUrl: baseUrl };
  }

  async function openWebSocket(wsPath, queryParams = {}) {
    if (!baseUrl) throw new Error(t('尚未连接到 ExHyperV.Server'));
    const url = new URL(`/ws/v1/${String(wsPath).replace(/^\/+/, '')}`, baseUrl);
    url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
    const { ticket } = await issueWsTicket();
    if (ticket) {
      url.searchParams.set('ticket', ticket);
    }
    url.searchParams.set('lang', getUiLang());
    for (const [k, v] of Object.entries(queryParams || {})) {
      if (v !== undefined && v !== null && v !== '') {
        url.searchParams.set(k, String(v));
      }
    }
    const socket = new WebSocket(url.toString());
    socket.binaryType = 'arraybuffer';
    return socket;
  }

  return {
    get connectionGeneration() {
      return generation;
    },
    get isConnected() {
      return Boolean(baseUrl && serverInfo);
    },
    get baseUrl() {
      return baseUrl;
    },
    get serverInfo() {
      return serverInfo;
    },
    get authMode() {
      return authMode;
    },
    get hasStoredSession() {
      return Boolean(baseUrl ? readStoredSession(baseUrl) : null);
    },
    hasStoredSessionForUrl: (url) => Boolean(readStoredSession(url)),
    probeHealth,
    connect,
    disconnect,
    refreshInfo: async () => {
      serverInfo = await requestJson('/api/v1/server/info', 'GET');
      return serverInfo;
    },
    call,
    replyOperation,
    cancelOperation,
    waitOperation,
    getBinaryBlob,
    /** @returns {Promise<import('../types/contracts.js').HostFsResult>} */
    hostFs: ({ path = '', kind = 'any', ext = '' } = {}, signal) => {
      const qs = new URLSearchParams();
      if (path) qs.set('path', path);
      if (kind && kind !== 'any') qs.set('kind', kind);
      if (ext) qs.set('ext', ext);
      const query = qs.toString();
      return requestJson(`/api/v1/host/fs${query ? `?${query}` : ''}`, 'GET', undefined, {}, null, signal);
    },
    exportVtpmGuardianCert: (vmId) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/vtpm/guardian-cert/export`, 'POST', {}),
    grantVtpmHost: (vmId, body) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/vtpm/grant-host`, 'POST', body),
    applyGpuQuota: (vmId, body) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/gpu/quota/apply`, 'POST', body),
    removeGpuQuota: (vmId, body = {}) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/gpu/quota/remove`, 'POST', body),
    uploadCameraFile: (vmId, file) => {
      const form = new FormData();
      form.append('file', file);
      return requestFormData(`/api/v1/vms/${encodeURIComponent(vmId)}/console/devices/camera/startFile`, form);
    },
    retainService,
    releaseObject,
    forgetHandle: (objectId) => {
      if (objectId) retainedHandles.delete(objectId);
    },
    getProp,
    setProp,
    get extensionScope() { return baseUrl + '/' + (sessionId || authMode); },
    extensions: (language, signal) => requestJson('/api/v1/extensions?language=' + encodeURIComponent(language), 'GET', undefined, {}, null, signal),
    extensionIcon: async (slot, hash, signal) => {
      const response = await executeFetch('/api/v1/extensions/' + encodeURIComponent(slot) + '/icon/' + encodeURIComponent(hash), 'GET', { signal });
      return response.blob();
    },
    /** @returns {Promise<import('../types/contracts.js').ConsoleBackendDirectory>} */
    consoleBackends: (vmId) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/console/backends`, 'GET'),
    consoleDevices: (vm, kind, signal) => requestJson(`/api/v1/vms/${encodeURIComponent(vm)}/console/devices/${kind}`, 'GET', undefined, {}, null, signal),
    changeConsoleDevice: (vm, kind, action, payloadOrId) => {
      const body = payloadOrId && typeof payloadOrId === 'object' ? payloadOrId : { id: payloadOrId };
      return requestJson(`/api/v1/vms/${encodeURIComponent(vm)}/console/devices/${kind}/${action}`, 'POST', body);
    },
    consoleGuestTools: (vmId, signal) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/console/guest-tools`, 'GET', undefined, {}, null, signal),
    mountConsoleGuestTools: (vmId) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/console/guest-tools/mount`, 'POST'),
    ejectConsoleGuestTools: (vmId) => requestJson(`/api/v1/vms/${encodeURIComponent(vmId)}/console/guest-tools/eject`, 'POST'),
    issueWsTicket,
    openWebSocket,
    clearStoredSession
  };
}
