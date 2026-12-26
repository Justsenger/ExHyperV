using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using System.Security.Principal;
using ExHyperV.App.Localization;
using ExHyperV.ConsoleIpc;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalExtensionBackend : IExtensionBackend
{
    private readonly ExtensionDirectory directory = new(1, new());
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim requests = new(0, 1);
    private readonly ConsoleIpcDiscovery devices = new();
    private Task? monitor;
    private ExtensionSnapshot? current;
    private volatile bool failed;
    public ExtensionSnapshot? Current => Volatile.Read(ref current);
    public bool Failed => failed;
    public event Action? Changed;

    public void Start()
    {
        if (monitor != null || lifetime.IsCancellationRequested) return;
        directory.Changed += Refresh;
        monitor = MonitorAsync(lifetime.Token);
    }

    public void Refresh()
    {
        if (lifetime.IsCancellationRequested) return;
        try { requests.Release(); } catch (SemaphoreFullException) { }
    }

    private static string Subject()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new UnauthorizedAccessException();
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                ExtensionSnapshot? snapshot;
                try
                {
                    string language = L10n.UiCulture.TwoLetterISOLanguageName == "en" ? "en" : "zh-CN";
                    snapshot = await directory.InspectAsync(Subject(), language, token).WaitAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    AppDiagnostics.FailureOnce("Extensions", "SnapshotReadFailed", ex, TraceEventType.Warning);
                    snapshot = null;
                }
                if (token.IsCancellationRequested) return;
                var previous = Interlocked.Exchange(ref current, snapshot);
                failed = snapshot == null;
                if (previous == null || snapshot == null || !previous.Modules.SequenceEqual(snapshot.Modules, ModuleComparer.Instance))
                    Changed?.Invoke();
                await requests.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private sealed class ModuleComparer : IEqualityComparer<ExtensionModule>
    {
        internal static readonly ModuleComparer Instance = new();
        public bool Equals(ExtensionModule? x, ExtensionModule? y) => x != null && y != null
            && x.Capabilities.SequenceEqual(y.Capabilities) && x.Restricted.SequenceEqual(y.Restricted)
            && (x with { Capabilities = y.Capabilities, Restricted = y.Restricted }) == y;
        public int GetHashCode(ExtensionModule m) => m.SlotId.GetHashCode(StringComparison.Ordinal);
    }

    public Task<ExtensionOffers> GetOffersAsync(CancellationToken token) =>
        ExtensionCatalogClient.ReadAsync(L10n.UiCulture.TwoLetterISOLanguageName == "en", token);

    public Task<byte[]?> IconAsync(string slot, string hash, CancellationToken token) =>
        directory.IconAsync(slot, hash, token);

    public Task<ConsoleDeviceList> DeviceAsync(Guid vm, IpcMessage operation, string? selection, CancellationToken token, FileStream? media = null)
    {
        var capability = ConsoleDeviceClient.Capability(operation);
        if (Current?.Console?.Allows(capability) != true) throw new UnauthorizedAccessException();
        return ConsoleDeviceClient.Call(vm, Subject(), 1, operation, selection, token, media, devices);
    }

    public Task<VmPartitionScanResult> ScanVmPartitionsForGpuQuotaAsync(Guid vmId, CancellationToken token) =>
        new VmGpuService(new VmQueryService()).ScanVmPartitionsAsync(vmId, token);

    public Task<BackendResult<GpuQuotaExecutionResult>> ApplyGpuQuotaAsync(
        Guid vmId,
        string? partitionId,
        IReadOnlyList<GpuQuotaItem> quotas,
        CancellationToken token) =>
        BackendMapping.MapAsync(() => new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuQuotaByPartitionIdAsync(
            vmId, partitionId, quotas, action: "apply", cancellationToken: token));

    public Task<BackendResult<GpuQuotaExecutionResult>> RemoveGpuQuotaAsync(
        Guid vmId,
        string? partitionId,
        CancellationToken token) =>
        BackendMapping.MapAsync(() => new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuQuotaByPartitionIdAsync(
            vmId, partitionId, [], action: "remove", cancellationToken: token));

    public Task<BackendResult<GpuCountersExecutionResult>> ApplyGpuCountersAsync(
        Guid vmId,
        string? partitionId,
        CancellationToken token) =>
        BackendMapping.MapAsync(() => new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuCountersByPartitionIdAsync(
            vmId, partitionId, action: "apply", cancellationToken: token));

    public Task<BackendResult<GpuCountersExecutionResult>> RemoveGpuCountersAsync(
        Guid vmId,
        string? partitionId,
        CancellationToken token) =>
        BackendMapping.MapAsync(() => new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuCountersByPartitionIdAsync(
            vmId, partitionId, action: "remove", cancellationToken: token));

    public Task<BackendResult<GpuCountersExecutionResult>> InspectGpuCountersAsync(
        Guid vmId,
        string? partitionId,
        CancellationToken token) =>
        BackendMapping.MapAsync(() => new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuCountersByPartitionIdAsync(
            vmId, partitionId, action: "inspect", cancellationToken: token));

    public bool HasConsoleGuestToolsIso
    {
        get
        {
            var iso = new ExtensionSlotDiscovery().FindGuestToolsIso(ExtensionFeatures.ConsoleSlot);
            return iso is not null && File.Exists(iso.Path);
        }
    }

    public Task<BackendResult<ConsoleGuestToolsStatus>> GetConsoleGuestToolsStatusAsync(Guid vmId, CancellationToken token) =>
        BackendMapping.MapAsync(() => ExtensionGuestToolsService.GetStatusAsync(vmId));

    public Task<BackendResult> MountConsoleGuestToolsIsoAsync(Guid vmId, CancellationToken token) =>
        BackendMapping.MapAsync(() => ExtensionGuestToolsService.MountAsync(vmId));

    public Task<BackendResult> EjectConsoleGuestToolsIsoAsync(Guid vmId, CancellationToken token) =>
        BackendMapping.MapAsync(() => ExtensionGuestToolsService.EjectAsync(vmId));

    public void Dispose()
    {
        directory.Changed -= Refresh;
        lifetime.Cancel();
        directory.Dispose();
        ConsoleDeviceClient.ResetPool(devices);
    }
}
