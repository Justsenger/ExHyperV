using ExHyperV.ConsoleIpc;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IConsoleBackend
{
    bool ExtensionRegistered { get; }
    event Action<Guid>? ExtensionChanged;
    ConsoleExtensionSnapshot InspectExtension(Guid vmId);
    Task<ConsoleExtensionSnapshot> InspectExtensionForConnectionAsync(Guid vmId, CancellationToken token);
    Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token);
    IReadOnlyList<ConsoleDisplayMode> GetExtensionModes(Guid vmId);
    Task<IConsoleConnection> ConnectAsync(string backend, ConsoleConnectionOptions options, CancellationToken token);
    IConsoleDesktopControls? GetDesktopControls(IConsoleConnection? connection);
    IConsoleGpuSource? GetGpuSource(IConsoleConnection connection, IConsoleVideoSource? video);

    ConsoleFileDescriptor[] DecodeFileDescriptors(ReadOnlySpan<byte> group);
    byte[] EncodeFileDescriptors(IReadOnlyList<ConsoleFileDescriptor> entries);
    ConsoleLocalFiles CaptureLocalFiles(IReadOnlyList<string> paths, CancellationToken token);
    ConsoleLocalFiles CaptureVirtualFiles(
        IReadOnlyList<ConsoleFileDescriptor> entries,
        System.Func<uint, uint, long, uint, byte[]> read,
        System.IDisposable? owner);
    IReadOnlyList<ConsoleBackendInfo> GetBackends();
    Task<BackendResult> SetEnhancedSessionModeEnabledAsync(bool enabled);
}

internal interface IConsoleDesktopControls
{
    IConsoleConnection Connection { get; }
    bool HasControl { get; }
    bool CanTakeControl { get; }
    bool CanSetResolution { get; }
    bool CanDynamicDisplay { get; }
    bool HasGpuUpgrade { get; }
    event Action? InputReadinessChanged;
    event Action? GpuDeliveryAvailable;

    bool AllowsDesktopInput(ConsoleCapabilities capability, ulong generation);
    Task<bool> TakeControlAsync();
    Task<ConsoleDisplayModeResult> SetResolutionAsync(string id);
    Task<ConsoleDisplayModeResult> ResizeDisplayAsync(int width, int height, uint desktopScale, bool dynamic);
}
