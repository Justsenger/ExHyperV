using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IHostNetworkTelemetry : IDisposable
{
    IReadOnlyDictionary<Guid, NetworkThroughputReading> GetAdapterThroughput(IEnumerable<Guid> connectionIds);
    NetworkThroughputReading GetSwitchThroughput(string switchName);
}
