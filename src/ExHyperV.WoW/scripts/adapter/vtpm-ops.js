import { sanitizeDiagnosticText } from './host-mappers.js';
import { t } from '../i18n.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createVtpmOps(context) {
  const { client } = context;

  // ── vTPM Key Protector & Guardian Operations ────────────────────────────
  async function reissueVtpmKey(vmId) {
    await client.call('M:ExHyperV.Services.VmSecurityService.ReissueLocalKeyProtectorAsync(System.Guid)', { vmId });
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function restoreVtpmKey(vmId) {
    await client.call('M:ExHyperV.Services.VmSecurityService.RestorePreviousKeyProtectorAsync(System.Guid)', { vmId });
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function setVtpmPolicy(vmId, policy, enabled) {
    await client.call(
      'M:ExHyperV.Services.VmSecurityService.SetVtpmPolicyAsync(System.Guid,ExHyperV.Services.VtpmPolicy,System.Boolean)',
      { vmId, policy, enabled: Boolean(enabled) }
    );
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function exportVtpmGuardianCert(vmId) {
    return client.exportVtpmGuardianCert(vmId);
  }

  async function grantVtpmHost(vmId, payload = {}) {
    const body = {};
    if (typeof payload === 'string') {
      body.xmlContent = payload;
    } else if (payload && typeof payload === 'object') {
      const xmlContent = pickField(payload, 'xmlContent', 'XmlContent');
      const hostPath = pickField(payload, 'hostPath', 'HostPath');
      const password = pickField(payload, 'password', 'Password');
      const metadataPath = pickField(payload, 'metadataPath', 'MetadataPath');
      if (xmlContent !== undefined && xmlContent !== null) body.xmlContent = xmlContent;
      if (hostPath !== undefined && hostPath !== null) body.hostPath = hostPath;
      if (password !== undefined && password !== null) body.password = password;
      if (metadataPath !== undefined && metadataPath !== null) body.metadataPath = metadataPath;
    }
    const res = await client.grantVtpmHost(vmId, body);
    if (res && typeof res === 'object' && pickField(res, 'success', 'Success') === false) {
      /** @type {Error & {errorKind?: string, diagnosticCode?: string, payload?: unknown}} */
      const err = new Error(sanitizeDiagnosticText(pickField(res, 'error', 'Error')) || t('授权宿主机访问失败'));
      err.errorKind = pickField(res, 'errorKind', 'ErrorKind') ?? null;
      err.diagnosticCode = pickField(res, 'diagnosticCode', 'DiagnosticCode') ?? null;
      err.payload = res;
      throw err;
    }
    await context.vmQuery.loadVmDetails(vmId, true);
    return res;
  }

  async function revokeVtpmHost(vmId, signingThumbprint, encryptionThumbprint) {
    await client.call(
      'M:ExHyperV.Services.VmSecurityService.RevokeHostAccessAsync(System.Guid,System.String,System.String)',
      { vmId, signingThumbprint, encryptionThumbprint }
    );
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  return {
    reissueVtpmKey, restoreVtpmKey, setVtpmPolicy, exportVtpmGuardianCert, grantVtpmHost,
    revokeVtpmHost
  };
}
