import { toNullableNumber } from './formatters.js';
import { t, tf } from '../i18n.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createVmSettingsOps(context) {
  const { adapterState, client } = context;

  const READONLY_SETTINGS_META_KEYS = new Set([
    '$type',
    '$handle',
    'SupportedCapabilities',
    'supportedCapabilities',
    'SupportsBackingPageSize',
    'supportsBackingPageSize'
  ]);

  function sanitizeSettingsPayload(base, overrides = {}) {
    const out = {};
    for (const [k, v] of Object.entries(base || {})) {
      if (!READONLY_SETTINGS_META_KEYS.has(k) && v !== undefined) {
        out[k] = v;
      }
    }
    for (const [k, v] of Object.entries(overrides || {})) {
      if (!READONLY_SETTINGS_META_KEYS.has(k) && v !== undefined) {
        out[k] = v;
      }
    }
    return out;
  }

  async function saveProcessorSettings(vmId, values = {}, changedProperties = []) {
    if (!changedProperties || changedProperties.length === 0) return;
    const base = adapterState.vmDetailsByVm[vmId]?.procRaw || {};
    const overrides = {};
    for (const k of changedProperties) {
      if (k === 'Reservation' || k === 'Limit') {
        overrides[k] = Math.round(Number(values[k] ?? 0) * 1000);
      } else {
        overrides[k] = values[k];
      }
    }
    const payload = sanitizeSettingsPayload(base, overrides);
    await client.call(
      'M:ExHyperV.Services.VmProcessorService.SetVmProcessorAsync(System.Guid,ExHyperV.Models.VmProcessorSettings,System.Collections.Generic.IReadOnlyCollection{System.String})',
      { vmId, newSettings: payload, changedProperties }
    );
    await Promise.all([context.vmQuery.refreshVmList(), context.vmQuery.loadVmDetails(vmId, true)]);
  }

  async function saveProcessorCount(vmId, rawSettings, nextCount) {
    await saveProcessorSettings(vmId, { Count: Number(nextCount) }, ['Count']);
  }

  async function saveCpuAffinity(vmId, coreIndices = []) {
    const res = await client.call(
      'M:ExHyperV.Services.CpuAffinityService.SaveAsync(System.Guid,System.Collections.Generic.List{System.Int32})',
      { vmId, coreIndices: (coreIndices || []).map((n) => Number(n)) }
    );
    const status = pickField(res, 'Status', 'status');
    if (status === 'Failed' || status === 2) {
      throw new Error(pickField(res, 'Error', 'error', 'CleanupError', 'cleanupError') || t('保存核心绑定失败'));
    }
    await context.vmQuery.loadVmDetails(vmId, true);
    return res;
  }

  async function saveMemorySettings(vmId, values = {}, changedProperties = []) {
    if (!changedProperties || changedProperties.length === 0) return;
    const base = adapterState.vmDetailsByVm[vmId]?.memRaw || {};
    const payload = sanitizeSettingsPayload(base, values);
    await client.call(
      'M:ExHyperV.Services.VmMemoryService.SetVmMemorySettingsAsync(System.Guid,ExHyperV.Models.VmMemorySettings,System.Collections.Generic.IReadOnlyCollection{System.String})',
      { vmId, newSettings: payload, changedProperties }
    );
    await Promise.all([context.vmQuery.refreshVmList(), context.vmQuery.loadVmDetails(vmId, true)]);
  }

  const MMIO_PROP_API = {
    LowSizeMiB: 'P:ExHyperV.Models.VmMmioSettings.LowSizeMiB',
    HighSizeMiB: 'P:ExHyperV.Models.VmMmioSettings.HighSizeMiB',
    HighBaseMiB: 'P:ExHyperV.Models.VmMmioSettings.HighBaseMiB'
  };

  function unwrapMmioReply(reply) {
    if (!reply || typeof reply !== 'object') return null;
    if (pickField(reply, 'Success', 'success') === false) return null;
    const hasDataFlag = pickField(reply, 'HasData', 'hasData');
    const inner = pickField(reply, 'Data', 'data');
    if (hasDataFlag !== undefined || inner !== undefined) {
      return hasDataFlag === false ? null : (inner ?? null);
    }
    if (
      pickField(reply, 'LowSizeMiB', 'lowSizeMiB') !== undefined ||
      pickField(reply, 'HighSizeMiB', 'highSizeMiB') !== undefined ||
      pickField(reply, 'HighBaseMiB', 'highBaseMiB') !== undefined ||
      pickField(reply, '$handle')
    ) {
      return reply;
    }
    return null;
  }

  function normalizeMmioSettings(raw) {
    if (!raw || typeof raw !== 'object') return null;
    const lowSizeMiB = toNullableNumber(pickField(raw, 'LowSizeMiB', 'lowSizeMiB'));
    const highSizeMiB = toNullableNumber(pickField(raw, 'HighSizeMiB', 'highSizeMiB'));
    const highBaseMiB = toNullableNumber(pickField(raw, 'HighBaseMiB', 'highBaseMiB'));
    return {
      LowSizeMiB: lowSizeMiB,
      HighSizeMiB: highSizeMiB,
      HighBaseMiB: highBaseMiB,
      lowSizeMiB,
      highSizeMiB,
      highBaseMiB,
      _raw: raw
    };
  }

  async function saveMmioSetting(vmId, propName, value) {
    const propApiId = MMIO_PROP_API[propName];
    if (!propApiId) throw new Error(t('不支持的 MMIO 属性名称'));
    const numVal = toNullableNumber(value);
    if (numVal === null || numVal < 0) throw new Error(t('MMIO 容量或基址必须为非负整数'));
    const intVal = Math.trunc(numVal);

    const fetchFreshMmio = async () => {
      const reply = await client.call(
        'M:ExHyperV.Services.VmMmioService.GetSettingsAsync(System.Guid)',
        { vmId },
        { raw: true, retainResult: true }
      );
      const data = unwrapMmioReply(reply);
      return { reply, data };
    };

    const applyWith = async (sourceObj) => {
      const arg = context.handleStore.rawArg(sourceObj);
      return context.handleStore.withPinnedHandles(arg, async () => {
        const targetHandle = pickField(arg, '$handle');
        if (targetHandle) {
          await client.setProp(propApiId, intVal, targetHandle);
          await client.call(
            'M:ExHyperV.Services.VmMmioService.SetSettingAsync(System.Guid,ExHyperV.Models.VmMmioSettings,System.String)',
            { vmId, settings: { $handle: targetHandle }, propertyName: propName }
          );
        } else {
          const payload = sanitizeSettingsPayload(sourceObj || {}, { [propName]: intVal });
          await client.call(
            'M:ExHyperV.Services.VmMmioService.SetSettingAsync(System.Guid,ExHyperV.Models.VmMmioSettings,System.String)',
            { vmId, settings: payload, propertyName: propName }
          );
        }
      });
    };

    let current = adapterState.vmDetailsByVm[vmId]?.mmioRaw || null;
    let tempReply = null;
    try {
      if (!current) {
        const fresh = await fetchFreshMmio();
        tempReply = fresh.reply;
        current = fresh.data || {};
      }
      try {
        await applyWith(current);
      } catch (err) {
        if (!context.handleStore.isStaleHandleError(err)) throw err;
        const fresh = await fetchFreshMmio();
        if (tempReply) context.handleStore.releaseUnusedHandles(context.handleStore.collectTreeHandles(tempReply));
        tempReply = fresh.reply;
        current = fresh.data || {};
        await applyWith(current);
      }
    } finally {
      if (tempReply) context.handleStore.releaseUnusedHandles(context.handleStore.collectTreeHandles(tempReply));
    }
    const refreshed = await context.vmQuery.loadVmDetails(vmId, true);
    return refreshed?.mmio ?? null;
  }

  async function checkVmMmioSpace(vmId) {
    return client.call('M:ExHyperV.Services.VmMmioService.CheckMmioSpaceAsync(System.Guid)', { vmId });
  }

  async function updateVmMmioSpace(vmId) {
    const res = await client.call('M:ExHyperV.Services.VmMmioService.UpdateMmioSpaceAsync(System.Guid)', { vmId });
    await context.vmQuery.loadVmDetails(vmId, true);
    return res;
  }

  async function checkVmForGpu(vmId) {
    return context.handleStore.callWithVmGpuHandle('M:ExHyperV.Services.VmGpuService.CheckVmForGpuAsync(System.Guid)', { vmId });
  }

  const KNOWN_SB_TEMPLATE_GUIDS = {
    'Microsoft Windows': '1734c6e8-3154-4dda-ba5f-a874cc483422',
    'Microsoft UEFI 证书颁发机构': '272e7447-90a4-4563-a4b9-8e4ab00526ce',
    '受防护的开源 VM': '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3'
  };

  async function saveSecuritySetting(vmId, key, value) {
    if (key === 'secureBoot') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetSecureBootAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'secureBootTemplate') {
      const templates = adapterState.secureBootTemplates || [];
      const rawVal = String(value ?? '').trim();
      let templateId = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(rawVal)
        ? rawVal
        : (KNOWN_SB_TEMPLATE_GUIDS[rawVal] || '');
      if (!templateId) {
        const hit = templates.find((tpl) => {
          const tplName = String(pickField(tpl, 'Name', 'name') ?? '');
          const tplId = String(pickField(tpl, 'Id', 'id') ?? '');
          return tplName === rawVal || (tplId && tplId.toLowerCase() === rawVal.toLowerCase());
        });
        templateId = hit ? String(pickField(hit, 'Id', 'id') ?? '') : '';
      }
      if (!templateId) throw new Error(t('未能解析安全启动模板 GUID'));
      await client.call('M:ExHyperV.Services.VmSecurityService.SetSecureBootTemplateAsync(System.Guid,System.Guid)', {
        vmId,
        templateId
      });
    } else if (key === 'encryptState') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetEncryptionAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'shielding') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetShieldingAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'tpmEnabled') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetTpmAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function savePowerSetting(vmId, key, enabled) {
    if (key === 'hibernation') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetHibernationEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'turnOffOnRestart') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetTurnOffOnGuestRestartAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'batteryPassthrough') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetBatteryEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function saveConsoleSetting(vmId, key, val) {
    if (key === 'consoleSupport') {
      await client.call('M:ExHyperV.Services.VmConsoleSupportService.SetConsoleSupportAsync(System.Guid,System.Boolean)', {
        vmId,
        enable: Boolean(val)
      });
    } else if (key === 'lockOnDisconnect') {
      await client.call('M:ExHyperV.Services.VmConsoleSupportService.SetLockOnDisconnectAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(val)
      });
    } else if (key === 'enhancedFeatures') {
      await client.call(
        'M:ExHyperV.Services.VmConsoleSupportService.SetEnhancedFeaturesAsync(System.Guid,System.Boolean,System.Boolean,System.Boolean)',
        {
          vmId,
          clipboard: val?.clipboard !== false,
          audioOutput: val?.audioOutput !== false,
          audioInput: val?.audioInput !== false
        }
      );
    } else if (key === 'resolution') {
      if (val && typeof val === 'object') {
        const rt = Number(pickField(val, 'ResolutionType', 'resolutionType') ?? 4);
        const width = rt === 3 ? Number(pickField(val, 'Width', 'width') ?? 0) : 0;
        const height = rt === 3 ? Number(pickField(val, 'Height', 'height') ?? 0) : 0;
        await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
          vmId,
          resolutionType: rt,
          width,
          height
        });
      } else {
        const strVal = String(val || '').trim();
        const lowVal = strVal.toLowerCase();
        const m = strVal.match(/^(\d+)\s*[xX×]\s*(\d+)$/);
        if (m) {
          await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
            vmId,
            resolutionType: 3,
            width: Number(m[1]),
            height: Number(m[2])
          });
        } else if (lowVal === 'maximum' || lowVal === 'max' || lowVal === '2' || strVal.startsWith('最大分辨率')) {
          await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
            vmId,
            resolutionType: 2,
            width: 0,
            height: 0
          });
        } else {
          await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
            vmId,
            resolutionType: 4,
            width: 0,
            height: 0
          });
        }
      }
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function saveCompatSetting(vmId, key, enabled) {
    if (key === 'fullScsi') {
      await client.call('M:ExHyperV.Services.VmStorageService.SetFullScsiCommandSetEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'bootVpci') {
      await client.call('M:ExHyperV.Services.VmPcieService.SetBootPciExpressAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'numLock') {
      await client.call('M:ExHyperV.Services.VmBootService.SetBootNumLockAsync(System.Guid,System.Boolean)', {
        vmId,
        enable: Boolean(enabled)
      });
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function saveSerialPort(vmId, portNumber, pipePath, debuggerMode = null) {
    const normalizedPipe = String(pipePath ?? '').trim();
    if (!normalizedPipe) {
      // Closing the serial pipe must never overwrite or clear debuggerMode.
      await client.call(
        'M:ExHyperV.Services.VmSerialPortService.SetPipePathAsync(System.Guid,System.Int32,System.String)',
        { vmId, portNumber: Number(portNumber), pipePath: '' }
      );
    } else {
      await client.call(
        'M:ExHyperV.Services.VmSerialPortService.SetPortSettingsAsync(System.Guid,System.Int32,System.String,System.Nullable{System.Boolean})',
        {
          vmId,
          portNumber: Number(portNumber),
          pipePath: normalizedPipe,
          debuggerMode: typeof debuggerMode === 'boolean' ? debuggerMode : null
        }
      );
    }
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function saveVmBootOrder(vmId, bootEntries) {
    const rawItems = (bootEntries || []).map((b) => context.handleStore.rawArg(b)).filter(Boolean);
    await context.handleStore.withPinnedHandles(rawItems, () =>
      client.call(
        'M:ExHyperV.Services.VmBootService.SetBootOrderAsync(System.Guid,System.Collections.Generic.List{ExHyperV.Models.BootOrderItem})',
        { vmId, items: rawItems }
      )
    );
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function setVmBootNumLock(vmId, enabled) {
    await client.call('M:ExHyperV.Services.VmBootService.SetBootNumLockAsync(System.Guid,System.Boolean)', {
      vmId,
      enable: Boolean(enabled)
    });
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  return {
    unwrapMmioReply, normalizeMmioSettings, saveProcessorSettings, saveProcessorCount,
    saveCpuAffinity, saveMemorySettings, saveMmioSetting, checkVmMmioSpace, updateVmMmioSpace,
    checkVmForGpu, saveSecuritySetting, savePowerSetting, saveConsoleSetting, saveCompatSetting,
    saveSerialPort, saveVmBootOrder, setVmBootNumLock
  };
}
