using System.Runtime.CompilerServices;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalConsoleBackend : IConsoleBackend
{
    private readonly ConditionalWeakTable<ConsoleIpcSession, LocalConsoleDesktopControls> desktopControls = new();

    public bool ExtensionRegistered => ConsoleExtensionCatalog.Local.Registered;

    public event Action<Guid>? ExtensionChanged
    {
        add => ConsoleExtensionCatalog.Local.Changed += value;
        remove => ConsoleExtensionCatalog.Local.Changed -= value;
    }

    public event Action<Guid>? AppCatalogUpdated
    {
        add => LocalConsoleAppCatalog.CatalogUpdated += value;
        remove => LocalConsoleAppCatalog.CatalogUpdated -= value;
    }

    public ConsoleExtensionSnapshot InspectExtension(Guid vmId) => ConsoleExtensionCatalog.Local.Inspect(vmId);

    public Task<ConsoleExtensionSnapshot> InspectExtensionForConnectionAsync(Guid vmId, CancellationToken token) =>
        ConsoleExtensionCatalog.Local.InspectForConnectionAsync(vmId, token);

    public Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token) =>
        ConsoleExtensionCatalog.Local.AllowsFallbackAsync(vmId, targetBackend, token);

    public IReadOnlyList<ConsoleDisplayMode> GetExtensionModes(Guid vmId) => ConsoleExtensionCatalog.Local.GetModes(vmId);

    public Task<IConsoleConnection> ConnectAsync(string backend, ConsoleConnectionOptions options, CancellationToken token) =>
        BackendMapping.RunAsync(() => ConsoleExtensionCatalog.Local.ConnectAsync(backend, options, token));

    public IConsoleAppSession CreateAppSession(ConsoleConnectionOptions options, string? domain, string user,
        string password, string? program, string? arguments) =>
        new FreeRdpRailSession(options, domain, user, password, program, arguments);

    public Task<IReadOnlyList<ConsoleGuestApp>> ListAppsAsync(Guid vmId, string account, string password,
        CancellationToken token, IProgress<IReadOnlyList<ConsoleGuestApp>>? names = null) =>
        LocalConsoleAppCatalog.ReadAsync(vmId, account, password, token, names);

    public bool TryGetCachedApps(Guid vmId, string account, string password, out IReadOnlyList<ConsoleGuestApp> apps) =>
        LocalConsoleAppCatalog.TryGetCached(vmId, account, password, out apps);

    public bool TryGetAnyCachedAppsForVm(Guid vmId, out IReadOnlyList<ConsoleGuestApp> apps) =>
        LocalConsoleAppCatalog.TryGetAnyCachedForVm(vmId, out apps);

    public bool IsAppGuestConfigured(Guid vmId) =>
        LocalConsoleAppCatalog.IsGuestConfigured(vmId);

    public void PrewarmApps(Guid vmId, string account, string password) =>
        LocalConsoleAppCatalog.Prewarm(vmId, account, password);

    public Task<int> ClearConflictingDesktopSessionsAsync(Guid vmId, string account, string password, CancellationToken token) =>
        LocalConsoleAppCatalog.ClearConflictingDesktopSessionsAsync(vmId, account, password, token);

    public void ReleaseAppCatalogSession(Guid vmId) =>
        LocalConsoleAppCatalog.ReleaseSession(vmId);

    public IConsoleDesktopControls? GetDesktopControls(IConsoleConnection? connection) =>
        connection is ConsoleIpcSession session
            ? desktopControls.GetValue(session, static value => new LocalConsoleDesktopControls(value))
            : null;

    public IConsoleGpuSource? GetGpuSource(IConsoleConnection connection, IConsoleVideoSource? video) =>
        ConsoleCoreGpuSource.Wrap(connection) ?? ConsoleCoreGpuSource.Wrap(video);

    public ConsoleFileDescriptor[] DecodeFileDescriptors(ReadOnlySpan<byte> group) =>
        ConsoleFileDescriptor.Decode(group);

    public byte[] EncodeFileDescriptors(IReadOnlyList<ConsoleFileDescriptor> entries) =>
        BackendMapping.Run(() => ConsoleFileDescriptor.Encode(entries));

    public ConsoleLocalFiles CaptureLocalFiles(IReadOnlyList<string> paths, CancellationToken token) =>
        BackendMapping.Run(() => ConsoleLocalFiles.Capture(paths, token));

    public ConsoleLocalFiles CaptureVirtualFiles(
        IReadOnlyList<ConsoleFileDescriptor> entries,
        System.Func<uint, uint, long, uint, byte[]> read,
        System.IDisposable? owner) =>
        BackendMapping.Run(() => ConsoleLocalFiles.FromVirtual(entries, read, owner));

    public IReadOnlyList<ConsoleBackendInfo> GetBackends() =>
        BackendMapping.Run(() => ConsoleService.GetBackends());

    public Task<BackendResult> SetEnhancedSessionModeEnabledAsync(bool enabled) =>
        BackendMapping.MapAsync(() => HostConsoleService.SetEnhancedSessionModeEnabledAsync(enabled));
}

internal sealed class LocalConsoleDesktopControls(ConsoleIpcSession session) : IConsoleDesktopControls
{
    public IConsoleConnection Connection => session;
    public bool HasControl => session.HasControl;
    public bool CanTakeControl => session.CanTakeControl;
    public bool CanSetResolution => session.CanSetResolution;
    public bool CanDynamicDisplay => session.CanDynamicDisplay;
    public bool HasGpuUpgrade => session.HasGpuUpgrade;

    public event Action? InputReadinessChanged
    {
        add => session.InputReadinessChanged += value;
        remove => session.InputReadinessChanged -= value;
    }

    public event Action? GpuDeliveryAvailable
    {
        add => session.GpuDeliveryAvailable += value;
        remove => session.GpuDeliveryAvailable -= value;
    }

    public bool AllowsDesktopInput(ConsoleCapabilities capability, ulong generation) =>
        session.AllowsDesktopInput(capability, generation);

    public Task<bool> TakeControlAsync() => session.TakeControlAsync();

    public ConsoleDisplayModeResult SetResolution(string id) => session.SetResolution(id);

    public ConsoleDisplayModeResult ResizeDisplay(int width, int height, uint desktopScale, bool dynamic) =>
        session.ResizeDisplay(width, height, desktopScale, dynamic);
}
