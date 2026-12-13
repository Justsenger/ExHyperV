namespace ExHyperV.App.Backend.Local;

internal sealed class LocalHyperVBackend : IHyperVBackend
{
    public IHostBackend Host { get; } = new LocalHostBackend();
    public IVmQueryBackend Query { get; } = new LocalVmQueryBackend();
    public IVmLifecycleBackend Lifecycle { get; } = new LocalVmLifecycleBackend();
    public IVmSettingsBackend Settings { get; } = new LocalVmSettingsBackend();
    public IExtensionBackend Extensions { get; } = new LocalExtensionBackend();
    public IConsoleBackend Console { get; } = new LocalConsoleBackend();
}
