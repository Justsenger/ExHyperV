using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalHostCpuThreadMonitor(HostCpuThreadMonitorService service) : IHostCpuThreadMonitor
{
    public HostCpuThreadReport GetThreadUsage() =>
        BackendMapping.Run(() => service.GetThreadUsage());

    public void Dispose() => service.Dispose();

    public ValueTask DisposeAsync() => service.DisposeAsync();
}
