import { toNullableBool } from './formatters.js';
import { sanitizeDiagnosticText } from './host-mappers.js';
import { t } from '../i18n.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createVmLifecycleOps(context) {
  const { client, adapterState } = context;

  async function executeVmPower(vmId, actionName) {
    const mapAction = {
      start: 'Start',
      stop: 'Stop',
      shutdown: 'Stop',
      turnoff: 'TurnOff',
      restart: 'Restart',
      save: 'Save',
      pause: 'Suspend',
      suspend: 'Suspend'
    };
    const action = mapAction[String(actionName || '').toLowerCase()] || actionName;
    await client.call(
      'M:ExHyperV.Services.VmPowerService.ExecuteControlActionAsync(System.Guid,ExHyperV.Models.VmPowerAction)',
      { vmId, action }
    );
    await context.vmQuery.refreshVmList();
  }

  async function setVmOsType(vmId, osType) {
    await client.call(
      'M:ExHyperV.Services.VmMetadataService.SetOperatingSystemTypeAsync(System.Guid,System.String)',
      { vmId, osType }
    );
    await context.vmQuery.refreshVmList();
  }

  // ── VM Lifecycle, Wizard, Unattended & Groups ───────────────────────────
  async function renameVm(vmId, newName) {
    await client.call('M:ExHyperV.Services.VmEditService.RenameVmAsync(System.Guid,System.String)', {
      vmId,
      newName: String(newName || '').trim()
    });
    await Promise.all([context.vmQuery.refreshVmList(), context.vmQuery.loadVmDetails(vmId, true)]);
  }

  async function previewVmPurge(vmId) {
    return client.call('M:ExHyperV.Services.VmDeleteService.PreviewPurgeAsync(System.Guid)', { vmId });
  }

  async function deleteVm(vmId, vmName, purge = false) {
    const res = await client.call(
      purge
        ? 'M:ExHyperV.Services.VmDeleteService.PurgeVmAsync(System.String,System.Guid)'
        : 'M:ExHyperV.Services.VmDeleteService.DeleteVmAsync(System.String,System.Guid)',
      { vmName, vmId }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || pickField(res, 'CleanupError', 'cleanupError') || t('删除虚拟机失败'));
    }
    delete adapterState.vmDetailsByVm[vmId];
    delete adapterState.checkpointPendingWritesByVm[vmId];
    context.handleStore.replaceScopeHandles(`vmDetail:${vmId}`, null);
    await Promise.all([context.vmQuery.refreshVmList(), context.hostOps.refreshHostSnapshot()]);
    return res;
  }

  async function getVmCreationOptions() {
    const [opts, sbTemplatesRaw] = await Promise.all([
      context.hostOps.safeCall('M:ExHyperV.Services.VmCreateService.GetCreationOptionsAsync', {}, null),
      adapterState.secureBootTemplates
        ? Promise.resolve(adapterState.secureBootTemplates)
        : context.hostOps.safeCall('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, [])
    ]);
    if (!adapterState.secureBootTemplates && Array.isArray(sbTemplatesRaw) && sbTemplatesRaw.length > 0) {
      adapterState.secureBootTemplates = sbTemplatesRaw;
    }
    const rawTpls = Array.isArray(adapterState.secureBootTemplates)
      ? adapterState.secureBootTemplates
      : Array.isArray(sbTemplatesRaw)
        ? sbTemplatesRaw
        : [];
    const secureBootTemplates = rawTpls.map((tpl) => {
      const id = String(pickField(tpl, 'Id', 'id') || '');
      const name = String(pickField(tpl, 'Name', 'name') || '');
      const description = String(pickField(tpl, 'Description', 'description') || '');
      return { ...tpl, id, name, description, Id: id, Name: name, Description: description };
    });

    if (opts && typeof opts === 'object') {
      const versionsRaw = pickField(opts, 'Versions', 'versions');
      const versions = Array.isArray(versionsRaw) ? versionsRaw.map(String) : [];
      const isoSupported = toNullableBool(pickField(opts, 'IsolationSupported', 'isolationSupported'));
      const isoTypesRaw = pickField(opts, 'IsolationTypes', 'isolationTypes');
      const isolationTypes = Array.isArray(isoTypesRaw) && isoTypesRaw.length > 0 ? isoTypesRaw.map(String) : ['Disabled'];
      const isolationSupport = {
        supported: isoSupported === true,
        supportedState: isoSupported,
        types: isolationTypes
      };
      return {
        ...opts,
        defaultVmPath: String(pickField(opts, 'DefaultVmPath', 'defaultVmPath') || adapterState.liveHostSnapshot?.saved?.defaultVmPath || ''),
        defaultVhdPath: String(pickField(opts, 'DefaultVhdPath', 'defaultVhdPath') || adapterState.liveHostSnapshot?.saved?.defaultVhdPath || ''),
        versions,
        Versions: versions,
        isolationSupported: isoSupported === true,
        isolationTypes,
        isolationSupport,
        hostIsolation: isolationSupport,
        switches: pickField(opts, 'Switches', 'switches') || {},
        secureBootTemplates
      };
    }

    const [paths, versionsRaw, iso] = await Promise.all([
      context.hostOps.safeCall('M:ExHyperV.Services.VmCreateService.GetHostDefaultPathsAsync', {}, null),
      context.hostOps.safeCall('M:ExHyperV.Services.VmCreateService.GetSupportedVersionsAsync', {}, []),
      context.hostOps.safeCall('M:ExHyperV.Services.VmCreateService.GetIsolationSupportAsync', {}, null)
    ]);
    const versions = Array.isArray(versionsRaw) ? versionsRaw.map(String) : [];
    const isoSupported = toNullableBool(pickField(iso, 'Supported', 'supported'));
    const isoTypesRaw = pickField(iso, 'Types', 'types');
    const isolationTypes = Array.isArray(isoTypesRaw) && isoTypesRaw.length > 0 ? isoTypesRaw.map(String) : ['Disabled'];
    const isolationSupport = {
      supported: isoSupported === true,
      supportedState: isoSupported,
      types: isolationTypes
    };
    return {
      defaultVmPath: String(pickField(paths, 'DefaultVmPath', 'defaultVmPath') || adapterState.liveHostSnapshot?.saved?.defaultVmPath || ''),
      defaultVhdPath: String(pickField(paths, 'DefaultVhdPath', 'defaultVhdPath') || adapterState.liveHostSnapshot?.saved?.defaultVhdPath || ''),
      versions,
      Versions: versions,
      isolationSupported: isoSupported === true,
      isolationTypes,
      isolationSupport,
      hostIsolation: isolationSupport,
      switches: {},
      secureBootTemplates
    };
  }

  async function validateVmCreation(parameters) {
    return client.call('M:ExHyperV.Services.VmCreateService.GetCreationError(ExHyperV.Models.VmCreationParameters)', {
      p: parameters
    });
  }

  async function createVm(parameters, onProgress, onOperationStart, onCommitted) {
    const res = await client.call(
      'M:ExHyperV.Services.VmCreateService.CreateVirtualMachineAsync(ExHyperV.Models.VmCreationParameters,System.IProgress{ExHyperV.Models.VmCreationProgress})',
      { p: parameters, progress: { $callback: true } },
      { background: true, retainResult: true, raw: true, onProgress, onOperationStart, timeoutMs: 300000 }
    );
    if (pickField(res, 'Success', 'success') === false) {
      /** @type {Error & {vmId?: string, outcomeUnknown?: boolean, partialCreation?: boolean, configurationIssues?: object[], result?: unknown}} */
      const err = new Error(sanitizeDiagnosticText(pickField(res, 'Error', 'error')) || t('创建虚拟机失败'));
      const vmIdVal = pickField(res, 'VmId', 'vmId') ?? null;
      const outcomeUnknown = Boolean(pickField(res, 'OutcomeUnknown', 'outcomeUnknown'));
      err.vmId = vmIdVal;
      err.outcomeUnknown = outcomeUnknown;
      err.partialCreation = Boolean(vmIdVal || outcomeUnknown || res.CleanupError || res.cleanupError);
      err.configurationIssues = Array.isArray(pickField(res, 'ConfigurationIssues', 'configurationIssues'))
        ? pickField(res, 'ConfigurationIssues', 'configurationIssues')
        : [];
      err.result = res;
      throw err;
    }
    onCommitted?.(res);
    await Promise.all([context.vmQuery.refreshVmList(), context.hostOps.refreshHostSnapshot()]);
    return res;
  }

  async function createVmGroup(name, kind = 'VirtualMachines', parentId = null) {
    const id = await client.call(
      'M:ExHyperV.Services.VmGroupService.CreateAsync(System.String,ExHyperV.Models.VmGroupKind,System.Nullable{System.Guid})',
      { name, kind, parentId }
    );
    await context.hostOps.refreshHostSnapshot();
    return id;
  }

  async function renameVmGroup(id, name) {
    await client.call('M:ExHyperV.Services.VmGroupService.RenameAsync(System.Guid,System.String)', { id, name });
    await context.hostOps.refreshHostSnapshot();
  }

  async function deleteVmGroup(id) {
    await client.call('M:ExHyperV.Services.VmGroupService.DeleteAsync(System.Guid)', { id });
    await context.hostOps.refreshHostSnapshot();
  }

  async function moveVmGroup(moves, targetId = null) {
    const res = await client.call(
      'M:ExHyperV.Services.VmGroupService.MoveAsync(System.Collections.Generic.IReadOnlyList{ExHyperV.Models.VmGroupMove},System.Nullable{System.Guid})',
      { moves, targetId }
    );
    await context.hostOps.refreshHostSnapshot();
    return res;
  }

  return {
    executeVmPower, setVmOsType, renameVm, previewVmPurge, deleteVm, getVmCreationOptions,
    validateVmCreation, createVm, createVmGroup, renameVmGroup, deleteVmGroup, moveVmGroup
  };
}
