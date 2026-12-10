using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmQueryBackend : IVmQueryBackend
{
    public Task<BackendResult<VmConsoleState>> GetConsoleStateAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmConsoleSupportService.GetConsoleStateAsync(vmId));

    public Task<BackendResult<VmConsoleFeatures>> GetEnhancedFeaturesAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmConsoleSupportService.GetEnhancedFeaturesAsync(vmId));

    public IVmQueryScope CreateScope() =>
        BackendMapping.Run(() => new LocalVmQueryScope(new VmQueryService()));

    public Task<VmScreenshotImage?> CaptureScreenshotAsync(Guid vmId, int desiredWidth, int desiredHeight) =>
        BackendMapping.RunAsync(() => VmScreenshotSource.CaptureAsync(vmId, desiredWidth, desiredHeight));
}
