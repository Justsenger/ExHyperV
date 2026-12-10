using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalHostDeviceTelemetry(HostDeviceTelemetryService service) : IHostDeviceTelemetry
{
    public (double? CpuGHz, IReadOnlyDictionary<int, HostDiskActivity> Disks, IReadOnlyDictionary<string, HostGpuActivity> Gpus) Read(IReadOnlyCollection<int> diskNumbers) =>
        BackendMapping.Run(() => service.Read(diskNumbers));

    public void Dispose() => service.Dispose();
}
