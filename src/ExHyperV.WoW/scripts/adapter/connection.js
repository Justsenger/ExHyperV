import { getLocaleTag, t } from '../i18n.js';
import { pickField } from '../server-client.js';

const STORAGE_PROFILES_KEY = 'exhyperv.wow.remoteProfiles';
const STORAGE_PREFS_KEY = 'exhyperv.wow.remotePrefs';

function readLocalJson(key, fallback) {
  try {
    if (typeof localStorage === 'undefined') return fallback;
    const raw = localStorage.getItem(key);
    return raw ? JSON.parse(raw) : fallback;
  } catch {
    return fallback;
  }
}

function writeLocalJson(key, value) {
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(key, JSON.stringify(value));
    }
  } catch {}
}

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createConnection(context) {
  const { hooks, adapterState, client } = context;
  const { runtime } = context;

  function emitStateChange(extra = {}) {
    hooks.onStatusChange?.({
      mode: adapterState.mode,
      status: adapterState.status,
      serverUrl: adapterState.serverUrl,
      serverInfo: adapterState.serverInfo,
      lastError: adapterState.lastError,
      lastProbeResult: adapterState.lastProbeResult,
      lastConnectedAt: adapterState.lastConnectedAt,
      rememberSession: adapterState.rememberSession,
      profiles: adapterState.profiles,
      ...extra
    });
  }

  function rememberProfile(url) {
    const clean = String(url || '').trim().replace(/\/+$/, '');
    if (!clean) return;
    const list = [clean, ...adapterState.profiles.filter((u) => u !== clean)].slice(0, 8);
    adapterState.profiles = list;
    adapterState.serverUrl = clean;
    writeLocalJson(STORAGE_PROFILES_KEY, list);
    writeLocalJson(STORAGE_PREFS_KEY, {
      lastUrl: clean,
      rememberSession: adapterState.rememberSession
    });
  }

  function hasToolset(name) {
    const list = adapterState.serverInfo?.toolsets;
    return Array.isArray(list) ? list.includes(name) : true;
  }

  async function probeServer(url) {
    adapterState.serverUrl = String(url || '').trim();
    adapterState.lastError = '';
    adapterState.lastProbeResult = null;
    try {
      const health = await client.probeHealth(adapterState.serverUrl);
      adapterState.lastProbeResult = {
        ok: true,
        version: pickField(health, 'version') || t('未知版本'),
        authRequired: Boolean(pickField(health, 'authRequired'))
      };
      emitStateChange();
      return adapterState.lastProbeResult;
    } catch (err) {
      adapterState.lastProbeResult = { ok: false, error: err.message };
      adapterState.lastError = err.message;
      emitStateChange();
      throw err;
    }
  }

  /** @param {import('../../types/contracts.js').ServerConnectOptions} [options] */
  async function connectToServer({ url, password = '', rootToken = '', rememberSession = false, useStoredSession = true } = {}) {
    context.telemetryStream.closeTelemetrySocket();
    adapterState.serverUrl = String(url || adapterState.serverUrl || '').trim();
    adapterState.rememberSession = Boolean(rememberSession);
    adapterState.status = 'connecting';
    adapterState.lastError = '';
    emitStateChange();

    try {
      const session = await client.connect({
        url: adapterState.serverUrl,
        password,
        rootToken,
        rememberSession,
        useStoredSession
      });
      rememberProfile(session.url);
      adapterState.mode = 'live';
      adapterState.status = 'connected';
      adapterState.serverInfo = session.info;
      adapterState.lastConnectedAt = new Date().toLocaleTimeString(getLocaleTag(), { hour12: false });
      adapterState.lastProbeResult = {
        ok: true,
        version: session.health?.version || session.info?.version || '',
        authRequired: Boolean(session.health?.authRequired)
      };

      await context.vmQuery.refreshVmList();
      await context.hostOps.refreshHostSnapshot();
      runtime.lastSlowPollAt = Date.now();
      context.telemetryStream.ensureVisibilitySyncBound();
      context.telemetryStream.startLivePolling();
      emitStateChange();
      hooks.onModeSwitched?.('live');
      return session;
    } catch (err) {
      context.telemetryStream.stopLivePolling();
      runtime.desiredTelemetryArgs = null;
      runtime.telemetryPausedByVisibility = false;
      adapterState.mode = 'demo';
      adapterState.status = 'error';
      adapterState.serverInfo = null;
      adapterState.lastError = err.message || t('连接 ExHyperV.Server 失败');
      emitStateChange();
      throw err;
    }
  }

  function handleUnauthorizedSession(err) {
    if (adapterState.mode !== 'live' && adapterState.status !== 'connected') return;
    context.telemetryStream.stopLivePolling();
    runtime.desiredTelemetryArgs = null;
    runtime.telemetryPausedByVisibility = false;
    runtime.networkPollGeneration++;
    context.telemetryStream.closeTelemetrySocket();
    adapterState.vmQueryHandle = null;
    adapterState.vmGpuHandle = null;
    context.handleStore.clearAllScopeHandles();
    if (adapterState.serverUrl) {
      client.clearStoredSession(adapterState.serverUrl);
    }
    adapterState.mode = 'demo';
    adapterState.status = 'error';
    adapterState.serverInfo = null;
    adapterState.lastError = err?.message || t('访问口令或令牌无效，或会话已过期');
    adapterState.liveHostSnapshot = null;
    adapterState.liveVms = [];
    adapterState.vmDetailsByVm = {};
    adapterState.checkpointPendingWritesByVm = {};
    adapterState.secureBootTemplates = null;
    context.vmQuery.inflightVmDetails.clear();
    emitStateChange({ authExpired: true });
    hooks.onModeSwitched?.('demo', { reason: 'unauthorized', error: adapterState.lastError });
  }

  async function switchToDemoMode() {
    adapterState.mode = 'demo';
    adapterState.status = 'demo';
    runtime.networkPollGeneration++;
    context.telemetryStream.stopLivePolling();
    runtime.desiredTelemetryArgs = null;
    runtime.telemetryPausedByVisibility = false;
    context.telemetryStream.closeTelemetrySocket();
    const pendingInflight = [runtime.inflightVmPoll, runtime.networkPoll, ...context.vmQuery.inflightVmDetails.values()].filter(Boolean);
    if (pendingInflight.length > 0) {
      await Promise.race([
        Promise.allSettled(pendingInflight),
        new Promise((resolve) => setTimeout(resolve, 1500))
      ]);
    }
    adapterState.vmQueryHandle = null;
    adapterState.vmGpuHandle = null;
    context.handleStore.clearAllScopeHandles();
    await client.disconnect();
    adapterState.serverInfo = null;
    adapterState.lastError = '';
    adapterState.liveHostSnapshot = null;
    adapterState.liveVms = [];
    adapterState.vmDetailsByVm = {};
    adapterState.checkpointPendingWritesByVm = {};
    adapterState.secureBootTemplates = null;
    context.vmQuery.inflightVmDetails.clear();
    emitStateChange();
    hooks.onModeSwitched?.('demo');
  }

  return {
    hasToolset, handleUnauthorizedSession, emitStateChange, probeServer, connectToServer,
    switchToDemoMode
  };
}

export { writeLocalJson, STORAGE_PREFS_KEY, readLocalJson, STORAGE_PROFILES_KEY };
