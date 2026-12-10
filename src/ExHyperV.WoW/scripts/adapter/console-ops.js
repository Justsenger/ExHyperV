import { t } from '../i18n.js';
import { pickField } from '../server-client.js';

/**
 * @param {Pick<ReturnType<typeof import('../server-client.js').createServerClient>, 'serverInfo' | 'consoleBackends' | 'issueWsTicket'>} client
 * @param {string} vmId
 * @param {import('../../types/contracts.js').ConsoleMode} mode
 * @param {boolean} [watchOnly]
 * @param {string[] | null} [ceiling]
 * @returns {Promise<import('../../types/contracts.js').ConsoleConnection>}
 */
export async function requestConsoleConnection(client, vmId, mode, watchOnly = false, ceiling = null) {
  const info = client.serverInfo;
  const backendId = mode === 'enhanced' ? 'RdpEnhanced' : mode === 'external' ? info.extensionBackends?.[0] || 'External' : 'RdpBasic';
  const scoped = Boolean(vmId && info.consoleProtocolVersions?.includes(2) && info.authenticationMode !== 'loopback');
  if (!scoped && (watchOnly || ceiling || info.readOnly || mode === 'external')) {
    throw new Error(mode === 'external' ? t('宿主扩展不可达（EXT-001），请在宿主桌面端查看扩展状态') : t('此连接无法授权仅观看会话'));
  }
  /** @type {import('../../types/contracts.js').ConsoleTicketScope} */
  let scope = {};
  let extension = null;
  if (scoped) {
    const directory = await client.consoleBackends(vmId);
    const entry = directory.backends.find((item) => item.backendId === backendId);
    if (!entry?.rights?.includes('Watch')) {
      const id = entry?.extension?.diagnosticId;
      const reason = entry?.extension?.reason || t('扩展不可用');
      throw new Error(mode === 'external' ? reason + t('，请在宿主桌面端查看') + (/^[a-z0-9-]{1,32}$/i.test(id || '') ? '（' + id + '）' : '') : t('观看权限未获准'));
    }
    extension = entry.extension;
    const allowed = Array.isArray(ceiling) ? entry.rights.filter(right => ceiling.includes(right)) : entry.rights;
    if (!allowed.includes('Watch')) throw new Error(t('观看权限未获准'));
    scope = { vmId, backendId, channel: 'console', requestedRights: watchOnly ? ['Watch'] : allowed };
  }
  const { ticket, serverUrl } = await client.issueWsTicket(scope);
  return { mode: 'live', serverUrl, ticket, backendId, protocol: scoped ? 2 : 1, rights: scope.requestedRights, extension, supportedEncodings: info.supportedConsoleEncodings };
}

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createConsoleOps(context) {
  const { adapterState, client } = context;

  async function issueConsoleTicket(vmId, mode, watchOnly = false, ceiling = null) {
    if (adapterState.mode !== 'live' || !client.isConnected) return null;
    return requestConsoleConnection(client, vmId, mode, watchOnly, ceiling);
  }

  // ── Screenshot ──────────────────────────────────────────────────────────
  async function captureVmScreenshot(vmId, desiredWidth = 960, desiredHeight = 540) {
    if (!vmId || adapterState.mode !== 'live' || !client.isConnected) return null;
    const imgRaw = await client.call(
      'M:ExHyperV.Services.VmScreenshotSource.CaptureAsync(System.Guid,System.Int32,System.Int32)',
      { vmId, desiredWidth: Number(desiredWidth || 960), desiredHeight: Number(desiredHeight || 540) },
      { retainResult: true, raw: true }
    );
    const handle = pickField(imgRaw, '$handle');
    if (!handle) return null;
    try {
      const blob = await client.getBinaryBlob(handle);
      return {
        blob,
        width: Number(pickField(imgRaw, 'Width', 'width') || desiredWidth),
        height: Number(pickField(imgRaw, 'Height', 'height') || desiredHeight)
      };
    } finally {
      await client.releaseObject(handle);
    }
  }

  return { issueConsoleTicket, captureVmScreenshot };
}
