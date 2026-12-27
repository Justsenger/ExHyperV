using ExHyperV.App.Backend;

using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Processor;

public sealed partial class VmProcessorSettingsView
{
    private async Task UnlockAndReloadAsync()
    {
        InvalidateCompute();
        uncertain = false;
        await RunAsync(LoadAsync);
    }

    private IReadOnlyDictionary<string, VmQueryValueState> fieldStates = new Dictionary<string, VmQueryValueState>();

    private static bool IsOptionalDefaultWhenNull(string propertyName) => propertyName is
        nameof(VmProcessorSettings.PageShatterMode) or
        nameof(VmProcessorSettings.L3CacheWays) or
        nameof(VmProcessorSettings.PerfCpuFreqMinMhz) or
        nameof(VmProcessorSettings.PerfCpuFreqDesiredMhz) or
        nameof(VmProcessorSettings.PerfCpuEnergyPerformancePreference) or
        nameof(VmProcessorSettings.PerfCpuAutonomousActivityWindow) or
        nameof(VmProcessorSettings.PerfCpuIgnoreHostMaxFrequency);

    private static bool IsStateReadable(string propertyName, VmQueryValueState state) =>
        state == VmQueryValueState.Available ||
        (state == VmQueryValueState.Unavailable && IsOptionalDefaultWhenNull(propertyName));

    protected override async Task LoadAsync()
    {
        int version = FormVersion;
        if (!IsSilentLoading && !HasUnsavedDraft)
        {
            snapshot = null;
            foreach (var field in fields) field.Editor.SetAvailability(false, null);
        }
        var settingsTask = ReadFormAsync(VmSettingsCache.Processor);
        var hostTask = ReadHostCapabilitiesAsync();
        var contextTask = ReadFormAsync(VmSettingsCache.Context);
        var maxCpuTask = ReadFormAsync(VmSettingsCache.MaxProcessors);
        var memTask = ReadFormAsync(VmSettingsCache.Memory);
        var schedulerTask = AppBackend.Current.Host.GetSchedulerTypeAsync();
        await Task.WhenAll(settingsTask, hostTask, contextTask, maxCpuTask, memTask, schedulerTask).WaitAsync(CancellationToken);
        if (!CanApplyForm(version)) return;
        var observation = await settingsTask;
        var settings = observation.Values;
        var memObs = await memTask;
        bool isRootScheduler = await schedulerTask == HyperVSchedulerType.Root;
        dynamicMemoryEnabled = memObs.States.GetValueOrDefault(nameof(VmMemorySettings.DynamicMemoryEnabled)) != VmQueryValueState.Available
            || memObs.Values.DynamicMemoryEnabled;
        host = await hostTask;
        var ctx = await contextTask;
        powerState = ctx.State;
        vmVersion = ctx.Version;
        int hostLogicalCpus = Math.Max(1, Environment.ProcessorCount);
        int? reportedMaximum = await maxCpuTask;
        hostMaxVirtualCpus = reportedMaximum is > 0
            ? Math.Min(hostLogicalCpus, reportedMaximum.Value)
            : hostLogicalCpus;
        if (IsStopped) return;

        fieldStates = observation.States;
        snapshot = settings;
        Updating = true;
        List<string>? unavailableFields = null;
        try
        {
            foreach (var (field, capability) in fields)
            {
                var value = field.Property.GetValue(settings);
                if (field.Property.Name == nameof(VmProcessorSettings.Count))
                {
                    field.UpdateSliderBounds(1, hostMaxVirtualCpus);
                    if (reportedMaximum == null)
                    {
                        AppDiagnostics.Write("UI", "ProcessorMaxCountUnavailable", level: TraceEventType.Warning);
                        field.Load(value, false, L10n.Get("Err_NoValidData"));
                        continue;
                    }
                }
                if (isRootScheduler && capability is VmProcessorCapability.ResourceReservation or VmProcessorCapability.ResourceLimit or VmProcessorCapability.SchedulingWeight)
                {
                    field.Load(value, false, null, SettingDisabledTone.NotApplicable);
                    continue;
                }
                var condition = AppBackend.Current.Settings.GetProcessorModificationCondition(settings, field.Property.Name, powerState, host, vmVersion);
                if (!condition.CanModify)
                {
                    field.Load(value, false, CoreMessageResolver.ResolveConditionReason(condition), condition.IsHardUnsupported);
                    continue;
                }

                var state = observation.States.GetValueOrDefault(field.Property.Name, VmQueryValueState.Unavailable);
                if (state == VmQueryValueState.Unsupported)
                {
                    field.Load(value, false, L10n.Get("Cond_HostSettingMissing"), isHardUnsupported: true);
                    continue;
                }

                bool unavailable = !IsStateReadable(field.Property.Name, state);
                if (unavailable) (unavailableFields ??= []).Add(field.Property.Name);
                object? displayValue = value;
                if (displayValue == null && field.Property.Name == nameof(VmProcessorSettings.PageShatterMode))
                    displayValue = PageShatterMode.Default;
                field.Load(displayValue, !uncertain && !unavailable, unavailable ? L10n.Get("Err_NoValidData") : null);
            }
        }
        finally { Updating = false; }
        UpdateGroupActions();
        if (uncertain)
            ShowRecoveryWarning(L10n.Get("Err_UncertainLock"), UnlockAndReloadAsync);
        else if (unavailableFields is { Count: > 0 })
        {
            AppDiagnostics.Write("UI", "ProcessorSettingsUnavailable",
                $"fields={string.Join(',', unavailableFields)}", TraceEventType.Warning);
            ShowRecoveryWarning(L10n.Get("Err_PartialReadUnavailable"), UnlockAndReloadAsync);
        }
    }

    private async Task<bool> ApplyAsync(params SettingFieldEditor[] submitted)
    {
        if (snapshot == null || host == null || submitted.Any(f => f.InvalidNumber)) return false;
        var proposed = snapshot.Clone();
        var changed = new List<string>();
        foreach (var field in submitted)
        {
            if (!field.IsFieldEnabled || !fieldStates.TryGetValue(field.Property.Name, out var availability) || !IsStateReadable(field.Property.Name, availability))
                throw new InvalidOperationException(L10n.Get("Err_NoValidData"));
            object? value = field.Read();
            if (Equals(field.Property.GetValue(snapshot), value)) continue;
            field.Property.SetValue(proposed, value);
            changed.Add(field.Property.Name);
        }
        if (changed.Count == 0) return false;
        ValidateProcessorSubmission(proposed, changed);
        // A cache hit is not a write precondition. Read through to the backend before committing.
        var cpuRead = AppBackend.Current.Settings.GetVmProcessorAsync(VmId, includePreviewSettings: true);
        var memoryRead = AppBackend.Current.Settings.GetVmMemorySettingsAsync(VmId);
        await Task.WhenAll(cpuRead, memoryRead).WaitAsync(CancellationToken);
        var current = (await cpuRead).RequireData();
        var values = current.Values;
        var memory = (await memoryRead).RequireData();
        CheckEditBaseline(submitted.All(f => fieldStates.GetValueOrDefault(f.Property.Name) == current.States.GetValueOrDefault(f.Property.Name)
            && SnapshotsEqual(f.Property.GetValue(snapshot), f.Property.GetValue(values))) &&
            dynamicMemoryEnabled == (memory.States.GetValueOrDefault(nameof(VmMemorySettings.DynamicMemoryEnabled)) != VmQueryValueState.Available
                || memory.Values.DynamicMemoryEnabled));
        var otherDrafts = fields.Select(f => f.Editor).Where(f => f.HasPendingEdit && !submitted.Contains(f))
            .Select(f => (Field: f, Draft: f.CaptureDraft())).ToArray();
        BackendResult result;
        try
        {
            InvalidateCompute();
            result = await AppBackend.Current.Settings.SetVmProcessorAsync(VmId, proposed, changed);
            if (result.ErrorKind == BackendErrorKind.OutcomeUnknown) uncertain = true;
            if (result.Success) NotifyChanged();
        }
        catch (BackendOperationException ex) when (ex.Result.ErrorKind == BackendErrorKind.OutcomeUnknown)
        {
            uncertain = true;
            throw CreateApplyFailure(CoreMessageResolver.ResolveException(ex));
        }
        finally { InvalidateCompute(); }
        // A rejected write leaves the editors and their original baseline intact.
        if (!result.Success || uncertain) throw CreateApplyFailure(CoreMessageResolver.ResolveError(result));
        if (IsStopped) return false;
        await LoadAsync();
        foreach (var draft in otherDrafts)
            draft.Field.RestoreDraft(draft.Draft);
        UpdateGroupActions();
        return true;
    }

    private Exception CreateApplyFailure(string primaryMessage) => uncertain
        ? new ActionableException(L10n.Format("Err_UncertainAfterFail", primaryMessage), L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync)
        : new InvalidOperationException(primaryMessage);

    private string CountRangeError() =>
        L10n.Get("Slider_InvalidInteger") + Environment.NewLine +
        L10n.Format("Common_LabeledValue", L10n.Get("Cpu_Count_Title"), $"1–{hostMaxVirtualCpus}");

    private void ValidateProcessorSubmission(VmProcessorSettings proposed, IReadOnlyCollection<string> changed)
    {
        if (changed.Contains(nameof(VmProcessorSettings.Count)) && proposed.Count < 1)
            throw new ArgumentException(L10n.Get("Cpu_Val_CountPositive"));
        if (changed.Contains(nameof(VmProcessorSettings.Count)) && proposed.Count > hostMaxVirtualCpus)
            throw new ArgumentException(CountRangeError());
        if (changed.Contains(nameof(VmProcessorSettings.Reservation)) && proposed.Reservation > 100000)
            throw new ArgumentException(L10n.Get("Cpu_Val_ResRange"));
        if (changed.Contains(nameof(VmProcessorSettings.Limit)) && proposed.Limit > 100000)
            throw new ArgumentException(L10n.Get("Cpu_Val_LimRange"));
        if (changed.Contains(nameof(VmProcessorSettings.RelativeWeight)) && (proposed.RelativeWeight < 1 || proposed.RelativeWeight > 10000))
            throw new ArgumentException(L10n.Get("Cpu_Val_WeightRange"));
        if ((changed.Contains(nameof(VmProcessorSettings.Reservation)) || changed.Contains(nameof(VmProcessorSettings.Limit)))
            && proposed.Reservation > proposed.Limit)
            throw new ArgumentException(L10n.Format("Cpu_Val_ResGtLim", $"{proposed.Reservation / 1000m:0.##}", $"{proposed.Limit / 1000m:0.##}"));

        if (changed.Any(name => name is nameof(VmProcessorSettings.PerfCpuFreqCapMhz)
            or nameof(VmProcessorSettings.PerfCpuFreqMinMhz)
            or nameof(VmProcessorSettings.PerfCpuFreqDesiredMhz)))
        {
            uint cap = proposed.PerfCpuFreqCapMhz ?? 0;
            uint minFreq = proposed.PerfCpuFreqMinMhz ?? 0;
            uint desired = proposed.PerfCpuFreqDesiredMhz ?? 0;
            if (minFreq > 0 && cap > 0 && minFreq > cap)
                throw new ArgumentException(L10n.Format("Cpu_Val_FreqMinGtCap", minFreq, cap));
            if (desired > 0 && cap > 0 && desired > cap)
                throw new ArgumentException(L10n.Format("Cpu_Val_FreqDesiredGtCap", desired, cap));
            if (desired > 0 && minFreq > 0 && desired < minFreq)
                throw new ArgumentException(L10n.Format("Cpu_Val_FreqDesiredLtMin", desired, minFreq));
        }
    }
}
