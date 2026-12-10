using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal static class VmMetadataKeys
{
    internal const string OsType = VmMetadataService.OsTypeKey;
    internal const string ExternalPlayback = VmMetadataService.ExternalPlaybackKey;
    internal const string GpuDrivers = VmMetadataService.GpuDriversKey;
}
