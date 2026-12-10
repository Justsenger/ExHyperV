using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IVmQueryBackend
{
    IVmQueryScope CreateScope();
    Task<VmScreenshotImage?> CaptureScreenshotAsync(Guid vmId, int desiredWidth, int desiredHeight);
    Task<BackendResult<VmConsoleState>> GetConsoleStateAsync(Guid vmId);
    Task<BackendResult<VmConsoleFeatures>> GetEnhancedFeaturesAsync(Guid vmId);
}
