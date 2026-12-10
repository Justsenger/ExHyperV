using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IHostDeviceTelemetry : IDisposable
{
    (double? CpuGHz, IReadOnlyDictionary<int, HostDiskActivity> Disks, IReadOnlyDictionary<string, HostGpuActivity> Gpus) Read(IReadOnlyCollection<int> diskNumbers);
}
