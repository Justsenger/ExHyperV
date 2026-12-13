using ExHyperV.App.Backend.Local;

namespace ExHyperV.App.Backend;

internal static class AppBackend
{
    private static IHyperVBackend current = new LocalHyperVBackend();

    internal static IHyperVBackend Current => Volatile.Read(ref current);

    internal static IHyperVBackend SetCurrent(IHyperVBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        return Interlocked.Exchange(ref current, backend);
    }
}

internal interface IHyperVBackend
{
    IHostBackend Host { get; }
    IVmQueryBackend Query { get; }
    IVmLifecycleBackend Lifecycle { get; }
    IVmSettingsBackend Settings { get; }
    IConsoleBackend Console { get; }
    IExtensionBackend Extensions { get; }
}
