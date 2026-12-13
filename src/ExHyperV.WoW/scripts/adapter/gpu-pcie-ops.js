import { toNullableNumber } from './formatters.js';
import { cleanVendorName, extractPcieCardKey, sanitizeDiagnosticText } from './host-mappers.js';
import { t } from '../i18n.js';
import { pickField } from '../server-client.js';

const PCIE_STEP_ENUM = [
  'Ready',
  'ConfirmLastGpu',
  'ConfirmOfflineDisks',
  'ConfirmCompanions',
  'Completed',
  'Cancelled',
  'Failed',
  'ConfirmMmio'
];
function mapPcieStep(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return PCIE_STEP_ENUM[raw] ?? 'Failed';
  const s = String(raw ?? '').trim();
  if (!s) return 'Ready';
  if (/^\d+$/.test(s)) return PCIE_STEP_ENUM[Number(s)] ?? 'Failed';
  return PCIE_STEP_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

const PCIE_ERROR_ENUM = ['None', 'MmioCheck', 'MmioUpdate', 'SystemDisk', 'Execution'];
function mapPcieError(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return PCIE_ERROR_ENUM[raw] ?? 'None';
  const s = String(raw ?? '').trim();
  if (!s) return 'None';
  if (/^\d+$/.test(s)) return PCIE_ERROR_ENUM[Number(s)] ?? 'None';
  return PCIE_ERROR_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createGpuPcieOps(context) {
  const { client } = context;

  async function removeVmGpu(vmId, gpuAssignmentRaw) {
    const assignmentArg = context.handleStore.rawArg(gpuAssignmentRaw);
    await context.handleStore.withPinnedHandles(assignmentArg, () =>
      context.handleStore.callWithVmGpuHandle(
        'M:ExHyperV.Services.VmGpuService.RemoveGpuPartitionAsync(System.Guid,ExHyperV.Models.VmGpuAssignment)',
        { vmId, assignment: assignmentArg }
      )
    );
    await Promise.all([context.vmQuery.refreshVmList(), context.vmQuery.loadVmDetails(vmId, true), context.hostOps.refreshHostSnapshot()]);
  }

  // ── GPU / NPU Deployment & Repair ───────────────────────────────────────
  /** @param {{vmId?: string, vmName?: string, gpus?: object[], mode?: string, onSnapshot?: (snapshot: object) => void}} [options] */
  async function startGpuDeploymentSession({ vmId, vmName, gpus = [], mode = 'AddWithDrivers', onSnapshot } = {}) {
    const qHandle = await context.handleStore.ensureVmQueryHandle();
    const gHandle = await context.handleStore.ensureVmGpuHandle();
    const rawGpus = (Array.isArray(gpus) ? gpus : [gpus]).filter(Boolean).map((g) => context.handleStore.rawArg(g));
    if (rawGpus.length === 0) throw new Error(t('请选择需要部署的显卡或加速器设备'));
    const sessionRaw = await context.handleStore.withPinnedHandles(rawGpus, () =>
      rawGpus.length === 1
        ? client.call(
            'M:ExHyperV.Services.GpuDeploymentSession.#ctor(System.Guid,System.String,ExHyperV.Models.HostGpuInfo,ExHyperV.Services.VmGpuService,ExHyperV.Services.VmQueryService,ExHyperV.Models.GpuDeploymentMode)',
            { vmId, vmName, gpu: rawGpus[0], gpuService: { $handle: gHandle }, queryService: { $handle: qHandle }, mode },
            { retainResult: true, raw: true }
          )
        : client.call(
            'M:ExHyperV.Services.GpuDeploymentSession.#ctor(System.Guid,System.String,System.Collections.Generic.IReadOnlyList{ExHyperV.Models.HostGpuInfo},ExHyperV.Services.VmGpuService,ExHyperV.Services.VmQueryService,ExHyperV.Models.GpuDeploymentMode)',
            { vmId, vmName, gpus: rawGpus, gpuService: { $handle: gHandle }, queryService: { $handle: qHandle }, mode },
            { retainResult: true, raw: true }
          )
    );
    const sessionHandle = pickField(sessionRaw, '$handle');
    if (!sessionHandle) throw new Error(t('未能创建 GPU 部署会话'));
    let lastPendingRequestId = null;
    const normalizeGpuSnapshot = (snap) => {
      if (!snap || typeof snap !== 'object') return snap;
      const pendingRaw = pickField(snap, 'PendingDecision', 'pendingDecision') ?? null;
      const allowedRaw = pickField(snap, 'AllowedActions', 'allowedActions');
      const allowedActions = Array.isArray(allowedRaw) ? allowedRaw : [];
      const canGoBack =
        Boolean(pickField(pendingRaw, 'CanGoBack', 'canGoBack')) ||
        allowedActions.some((a) => a === 'BackToPartitions' || a === 2);
      const pendingId = pickField(pendingRaw, 'Id', 'id') ?? null;
      if (pendingId) lastPendingRequestId = pendingId;
      else lastPendingRequestId = null;
      const allowFullFallback = Boolean(pickField(pendingRaw, 'AllowFullRepositoryFallback', 'allowFullRepositoryFallback'));
      const allowSkipRaw = pickField(pendingRaw, 'AllowSkipDriver', 'allowSkipDriver');
      const allowSkipDriver = allowSkipRaw === undefined ? true : Boolean(allowSkipRaw);
      const fallbackReasonCode = pickField(pendingRaw, 'FallbackReasonCode', 'fallbackReasonCode') ?? null;
      const normalizedPending = pendingRaw && typeof pendingRaw === 'object'
        ? {
            ...pendingRaw,
            id: pendingId,
            canGoBack,
            CanGoBack: canGoBack,
            allowFullRepositoryFallback: allowFullFallback,
            AllowFullRepositoryFallback: allowFullFallback,
            allowSkipDriver,
            AllowSkipDriver: allowSkipDriver,
            fallbackReasonCode,
            FallbackReasonCode: fallbackReasonCode
          }
        : null;
      const stepPct = toNullableNumber(pickField(snap, 'StepProgressPercent', 'stepProgressPercent'));
      return {
        ...snap,
        canGoBack,
        pendingDecision: normalizedPending,
        PendingDecision: normalizedPending,
        allowedActions,
        guestSetupCommand: pickField(snap, 'GuestSetupCommand', 'guestSetupCommand') ?? null,
        linuxIsoPath: pickField(snap, 'LinuxIsoPath', 'linuxIsoPath') ?? null,
        bundleError: pickField(snap, 'BundleError', 'bundleError') ?? null,
        stepProgressPercent: stepPct,
        outcomeUnknown: Boolean(pickField(snap, 'OutcomeUnknown', 'outcomeUnknown'))
      };
    };
    const notifySnap = (snap) => {
      const normalized = normalizeGpuSnapshot(snap);
      if (normalized && typeof normalized === 'object' && onSnapshot) onSnapshot(normalized);
      return normalized;
    };
    const normalizeFallbackAction = (rawAction) => {
      const s = String(rawAction ?? '').trim();
      if (!s || s === 'SkipDrivers' || s.toLowerCase() === 'skipdriver' || s.toLowerCase() === 'skipdrivers') {
        return 'SkipDriver';
      }
      return s;
    };
    const buildDecisionModel = (requestId, kind, payload = {}) => {
      const effectiveReqId = requestId || lastPendingRequestId;
      if (kind === 'confirmation') return { $type: 'ExHyperV.Models.GpuConfirmation', requestId: effectiveReqId, accepted: Boolean(payload.accepted) };
      if (kind === 'partition') return { $type: 'ExHyperV.Models.GpuPartitionSelection', requestId: effectiveReqId, partitionId: String(payload.partitionId || '') };
      if (kind === 'fallback') return { $type: 'ExHyperV.Models.GpuDriverFallbackSelection', requestId: effectiveReqId, action: normalizeFallbackAction(payload.action) };
      if (kind === 'linuxBundle') {
        return {
          $type: 'ExHyperV.Models.GpuLinuxBundleSelection',
          requestId: effectiveReqId,
          source: payload.source || 'LocalFile',
          localBundlePath: payload.localBundlePath || null
        };
      }
      if (kind === 'backToPartitions') return { $type: 'ExHyperV.Models.GpuBackToPartitions', requestId: effectiveReqId };
      throw new Error(t('未知的 GPU 部署决策类型'));
    };
    const refreshAfter = async () => {
      await Promise.all([context.vmQuery.refreshVmList(), vmId ? context.vmQuery.loadVmDetails(vmId, true) : Promise.resolve(), context.hostOps.refreshHostSnapshot()]);
    };
    const handleProgressEvents = (events) => {
      for (const ev of events || []) {
        const arg = ev?.arguments?.[0];
        if (arg && typeof arg === 'object') notifySnap(arg);
      }
    };
    let activeOperationId = null;
    const runTrackedSessionCall = async (apiId, args) => {
      try {
        return await client.call(apiId, args, {
          targetObjectId: sessionHandle,
          background: true,
          timeoutMs: 600000,
          onOperationStart: (opId) => { activeOperationId = opId; },
          onProgress: handleProgressEvents
        });
      } finally {
        activeOperationId = null;
      }
    };
    const submitDecision = async (requestId, kind, payload) => {
      const snap = await runTrackedSessionCall(
        'M:ExHyperV.Services.GpuDeploymentSession.SubmitDecisionAsync(ExHyperV.Models.GpuDeploymentDecision)',
        { decision: buildDecisionModel(requestId, kind, payload) }
      );
      const normalized = notifySnap(snap);
      await refreshAfter();
      return normalized;
    };
    return {
      sessionHandle,
      start: async () => {
        const snap = await runTrackedSessionCall(
          'M:ExHyperV.Services.GpuDeploymentSession.StartAsync(System.Action{ExHyperV.Models.GpuDeploymentSnapshot})',
          { progress: { $callback: true } }
        );
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      submitDecision,
      backToPartitions: async (requestId = null) => submitDecision(requestId || lastPendingRequestId, 'backToPartitions'),
      cancel: async () => {
        const runningOp = activeOperationId;
        if (runningOp && typeof client.cancelOperation === 'function') {
          // 通过操作取消端点直接触发 CancellationToken -> RequestCancellation，绕开实例 callGate 串行锁阻塞。
          await client.cancelOperation(runningOp).catch(() => {});
        } else {
          await client.call('M:ExHyperV.Services.GpuDeploymentSession.RequestCancellation', {}, { targetObjectId: sessionHandle }).catch(() => {});
        }
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.CancelAsync', {});
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      retryCleanup: async () => {
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.RetryCleanupAsync', {});
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      reconcile: async () => {
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.ReconcileAsync', {});
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      getStatus: async () => normalizeGpuSnapshot(
        await client.call('M:ExHyperV.Services.GpuDeploymentSession.GetStatus', {}, { targetObjectId: sessionHandle })
      ),
      release: async (opts) => client.releaseObject(sessionHandle, opts)
    };
  }

  async function inspectLinuxGpuPvBundle(bundlePath) {
    const raw = await client.call(
      'M:ExHyperV.Services.VmGpuService.InspectLinuxGpuPvBundleAsync(System.String,System.Threading.CancellationToken)',
      { bundlePath }
    );
    if (!raw || typeof raw !== 'object') return raw;
    const kernelCountRaw = toNullableNumber(pickField(raw, 'KernelCount', 'kernelCount'));
    const fileSizeRaw = toNullableNumber(pickField(raw, 'FileSizeBytes', 'fileSizeBytes'));
    return {
      ...raw,
      filePath: String(pickField(raw, 'FilePath', 'filePath') || bundlePath || ''),
      fileName: String(pickField(raw, 'FileName', 'fileName') || ''),
      fileSizeBytes: fileSizeRaw,
      version: String(pickField(raw, 'Version', 'version') || ''),
      architecture: String(pickField(raw, 'Architecture', 'architecture') || ''),
      kernelCount: kernelCountRaw != null ? Math.max(0, Math.trunc(kernelCountRaw)) : 0,
      KernelCount: kernelCountRaw != null ? Math.max(0, Math.trunc(kernelCountRaw)) : 0
    };
  }

  async function findStaleGpuPartitions(vmId) {
    return client.call('M:ExHyperV.Services.VmGpuRepairService.FindStaleGpuPartitionsAsync(System.Guid)', { vmId });
  }

  async function repairStaleGpuPartitions(vmId, targets) {
    const rawTargets = (targets || []).map((t) => context.handleStore.rawArg(t));
    const res = await context.handleStore.withPinnedHandles(rawTargets, () =>
      client.call(
        'M:ExHyperV.Services.VmGpuRepairService.RepairAsync(System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Services.VmGpuRepairService.StaleGpuPartition})',
        { vmId, targets: rawTargets }
      )
    );
    await Promise.all([context.vmQuery.refreshVmList(), context.vmQuery.loadVmDetails(vmId, true), context.hostOps.refreshHostSnapshot()]);
    return res;
  }

  // ── PCIe Passthrough Session & VM PCIe Settings ─────────────────────────
  /** @param {{device?: import("../../types/adapter.js").PcieDeviceView, allDevices?: import("../../types/adapter.js").PcieDeviceView[], targetKind?: string, targetVmId?: string | null, targetVmName?: string | null}} [options] */
  async function createPcieAssignmentSession({ device, allDevices = [], targetKind = 'vm', targetVmId = null, targetVmName = null } = {}) {
    let targetObj = null;
    if (targetKind === 'host') {
      targetObj = await client.getProp('P:ExHyperV.Models.PcieAssignmentTarget.Host');
    } else if (targetKind === 'vm' && targetVmId) {
      targetObj = await client.call(
        'M:ExHyperV.Models.PcieAssignmentTarget.ForVirtualMachine(System.Guid,System.String)',
        { virtualMachineId: targetVmId, displayName: targetVmName || targetVmId },
        { raw: true }
      );
    }
    if (!targetObj) throw new Error(t('无效的 PCIe 分配目标'));
    const targetHandle = pickField(targetObj, '$handle');
    const rawDevice = context.handleStore.rawArg(device);
    const rawDevices = (allDevices || []).map((d) => context.handleStore.rawArg(d));
    const sessionRaw = await context.handleStore.withPinnedHandles({ device: rawDevice, devices: rawDevices }, () =>
      client.call(
        'M:ExHyperV.Services.PcieAssignmentSession.#ctor(ExHyperV.Models.PcieDeviceInfo,System.Collections.Generic.IEnumerable{ExHyperV.Models.PcieDeviceInfo},ExHyperV.Models.PcieAssignmentTarget)',
        {
          device: rawDevice,
          devices: rawDevices,
          target: targetHandle ? { $handle: targetHandle } : targetObj
        },
        { retainResult: true, raw: true }
      )
    );
    const sessionHandle = pickField(sessionRaw, '$handle');
    if (!sessionHandle) throw new Error(t('未能创建 PCIe 直通调度会话'));
    const resolveSessionCompanions = () => {
      const devRaw = device?._raw || device || {};
      const devInst = String(device?.instanceId ?? pickField(devRaw, 'InstanceId', 'instanceId') ?? '').toLowerCase();
      const devPath = String(device?.path ?? pickField(devRaw, 'Path', 'path') ?? '');
      const cardKey = extractPcieCardKey(devPath);
      if (!cardKey) return [];
      const devAssign = pickField(devRaw, 'Assignment', 'assignment') || {};
      const devOwnerKind = device?.ownerKind || String(pickField(devAssign, 'Kind', 'kind') || 'Host').toLowerCase();
      const devOwnerVmId = String(device?.ownerVmId ?? pickField(devAssign, 'VirtualMachineId', 'virtualMachineId') ?? '').toLowerCase();
      return (Array.isArray(allDevices) ? allDevices : [])
        .filter((cand) => {
          if (!cand) return false;
          const cr = cand._raw || cand;
          const ci = String(cand.instanceId ?? pickField(cr, 'InstanceId', 'instanceId') ?? '').toLowerCase();
          if (ci && devInst && ci === devInst) return false;
          const cp = String(cand.path ?? pickField(cr, 'Path', 'path') ?? '');
          if (extractPcieCardKey(cp) !== cardKey) return false;
          const ca = pickField(cr, 'Assignment', 'assignment') || {};
          const cok = cand.ownerKind || String(pickField(ca, 'Kind', 'kind') || 'Host').toLowerCase();
          if (cok !== devOwnerKind) return false;
          if (cok === 'vm' || cok === 'virtualmachine') {
            const cov = String(cand.ownerVmId ?? pickField(ca, 'VirtualMachineId', 'virtualMachineId') ?? '').toLowerCase();
            return cov === devOwnerVmId;
          }
          return true;
        })
        .map((cand, idx) => {
          const cr = cand._raw || cand;
          const ci = String(cand.instanceId ?? pickField(cr, 'InstanceId', 'instanceId') ?? `companion-${idx}`);
          const cls = String(cand.classType ?? pickField(cr, 'ClassType', 'classType') ?? '');
          return {
            id: cand.id || ci,
            name: String(cand.name ?? pickField(cr, 'FriendlyName', 'friendlyName') ?? t('PCIe 设备')),
            classType: cls,
            displayClassType: String(cand.displayClassType ?? pickField(cr, 'DisplayClassType', 'displayClassType') ?? cls),
            vendor: cleanVendorName(cand.vendor ?? pickField(cr, 'Vendor', 'vendor')),
            instanceId: ci,
            path: String(cand.path ?? pickField(cr, 'Path', 'path') ?? '')
          };
        });
    };
    const PCIE_DECISION_STEPS = new Set([
      'ConfirmLastGpu',
      'ConfirmOfflineDisks',
      'ConfirmCompanions',
      'ConfirmMmio'
    ]);
    let lastPendingRequestId = null;
    const normalizePcieState = (res) => {
      if (!res || typeof res !== 'object') return res;
      const step = mapPcieStep(pickField(res, 'Step', 'step'));
      const error = mapPcieError(pickField(res, 'Error', 'error'));
      const title = sanitizeDiagnosticText(pickField(res, 'Title', 'title'));
      const message = sanitizeDiagnosticText(pickField(res, 'Message', 'message'));
      const requestId = pickField(res, 'RequestId', 'requestId') ?? null;
      const requiresDecision =
        pickField(res, 'RequiresDecision', 'requiresDecision') === true ||
        PCIE_DECISION_STEPS.has(step);
      const isCompleted = step === 'Completed';
      const isCancelled = step === 'Cancelled';
      const isFailed = step === 'Failed';
      const isFinished =
        pickField(res, 'IsFinished', 'isFinished') === true ||
        isCompleted ||
        isCancelled ||
        isFailed;
      lastPendingRequestId = requiresDecision ? requestId : null;
      const companions = step === 'ConfirmCompanions' ? resolveSessionCompanions() : [];
      const refreshRequired = Boolean(pickField(res, 'RefreshRequired', 'refreshRequired'));
      const outcomeUnknown = Boolean(pickField(res, 'OutcomeUnknown', 'outcomeUnknown'));
      const steps = Array.isArray(pickField(res, 'Steps', 'steps')) ? pickField(res, 'Steps', 'steps') : [];
      const failure = pickField(res, 'Failure', 'failure') ?? null;
      return {
        ...res,
        step,
        Step: step,
        decisionKind: requiresDecision ? step : null,
        error,
        Error: error,
        title,
        message,
        messageCard: requiresDecision
          ? {
              kind: step,
              title,
              message,
              requestId,
              companions
            }
          : null,
        companions,
        requestId,
        requiresDecision,
        isFinished,
        isCompleted,
        isCancelled,
        isFailed,
        outcomeUnknown,
        refreshRequired,
        steps,
        failure
      };
    };
    const buildPcieDecision = (decision) => {
      if (decision == null) return null;
      if (typeof decision === 'boolean') {
        return { requestId: lastPendingRequestId, approve: decision };
      }
      if (typeof decision === 'object') {
        const reqId = pickField(decision, 'requestId', 'RequestId') ?? lastPendingRequestId;
        const approveRaw = pickField(decision, 'approve', 'Approve', 'accepted', 'Accepted');
        return {
          requestId: reqId,
          approve: Boolean(approveRaw)
        };
      }
      return decision;
    };
    const advance = async (decision = null) => {
      const res = await client.call(
        'M:ExHyperV.Services.PcieAssignmentSession.AdvanceAsync(ExHyperV.Services.PcieAssignmentDecision)',
        { decision: buildPcieDecision(decision) },
        { targetObjectId: sessionHandle, background: true, timeoutMs: 300000 }
      );
      const normalized = normalizePcieState(res);
      if (normalized?.isFinished || normalized?.refreshRequired) {
        await Promise.all([context.hostOps.refreshHostSnapshot(), context.vmQuery.refreshVmList(), targetVmId ? context.vmQuery.loadVmDetails(targetVmId, true) : Promise.resolve()]);
      }
      return normalized;
    };
    return {
      sessionHandle,
      advance,
      confirm: async (approve = true, requestId = null) => advance({ requestId: requestId ?? lastPendingRequestId, approve: Boolean(approve) }),
      getState: async () => normalizePcieState(
        await client.getProp('P:ExHyperV.Services.PcieAssignmentSession.State', sessionHandle)
      ),
      release: async () => {
        await client.releaseObject(sessionHandle);
        if (targetHandle) await client.releaseObject(targetHandle);
      }
    };
  }

  async function setVmPcieDeviceMode(vmId, deviceSetting, mode) {
    const rawDevice = context.handleStore.rawArg(deviceSetting);
    await context.handleStore.withPinnedHandles(rawDevice, () =>
      client.call(
        'M:ExHyperV.Services.VmPcieService.SetDeviceModeAsync(System.Guid,ExHyperV.Models.VmPcieDeviceSetting,ExHyperV.Models.VmPcieGuestMode)',
        { vmId, device: rawDevice, mode }
      )
    );
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function setVmPcieSystemSettings(vmId, enableEmulation, topology) {
    await client.call(
      'M:ExHyperV.Services.VmPcieService.SetSystemSettingsAsync(System.Guid,System.Boolean,System.UInt16)',
      { vmId, enableEmulation: Boolean(enableEmulation), topology: Number(topology || 0) }
    );
    await context.vmQuery.loadVmDetails(vmId, true);
  }

  async function getHostPcieControllerDisks(controllerInstanceId) {
    return client.call('M:ExHyperV.Services.HostPcieService.GetControllerDisksAsync(System.String)', { controllerInstanceId });
  }

  return {
    removeVmGpu, startGpuDeploymentSession, inspectLinuxGpuPvBundle, findStaleGpuPartitions,
    repairStaleGpuPartitions, createPcieAssignmentSession, setVmPcieDeviceMode,
    setVmPcieSystemSettings, getHostPcieControllerDisks
  };
}
