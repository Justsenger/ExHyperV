using ExHyperV.Models;

namespace ExHyperV.App.Backend;

internal interface IHostCpuThreadMonitor : IDisposable, IAsyncDisposable
{
    HostCpuThreadReport GetThreadUsage();
}
