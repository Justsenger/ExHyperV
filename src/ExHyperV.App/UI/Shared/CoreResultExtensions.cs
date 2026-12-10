
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.Tools;

namespace ExHyperV.App.UI.Shared;

internal static class CoreResultExtensions
{
    internal static T RequireData<T>(this BackendResult<T> result)
    {
        if (!result.HasData)
            throw new BackendOperationException(BackendResult.FromFailure(result));
        return result.Data;
    }

    internal static T RequireData<T>(this ApiResponse<T> result)
    {
        if (!result.Success || !result.HasData)
            throw new CoreOperationException(ApiResponse.FromFailure(result));
        return result.Data!;
    }
}
