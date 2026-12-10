using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalHostNetworkTelemetry(HostNetworkTelemetryService service) : IHostNetworkTelemetry
{
    public IReadOnlyDictionary<Guid, NetworkThroughputReading> GetAdapterThroughput(IEnumerable<Guid> connectionIds) =>
        BackendMapping.Run(() => service.GetAdapterThroughput(connectionIds));

    public NetworkThroughputReading GetSwitchThroughput(string switchName) =>
        BackendMapping.Run(() => service.GetSwitchThroughput(switchName));

    public void Dispose() => service.Dispose();
}
