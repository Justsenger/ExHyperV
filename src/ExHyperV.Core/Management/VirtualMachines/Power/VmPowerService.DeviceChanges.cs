using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmPowerService
{

        internal static async Task<ApiResponse> EnsureStoppedForDeviceChangeAsync(Guid vmId)
        {
            if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            async Task<ApiResponse<ushort>> ReadState() => await WmiApi.QueryFirstAsync(
                $"SELECT EnabledState FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}",
                obj => Convert.ToUInt16(obj["EnabledState"]));
            var state = await ReadState();
            if (!state.Success) return ApiResponse.Fail(state.Error, state.Code, state.ErrorSource, state.Exception, state.ErrorKind);
            if (!state.HasData) return ApiResponse.Fail(SR.Common_SpecifiedVmNotFound, kind: ApiErrorKind.NotFound);
            if (state.Data == 3) return ApiResponse.Ok();
            var off = await VmPowerService.ExecuteControlActionAsync(vmId, VmPowerAction.TurnOff);
            if (!off.Success) return off;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                await Task.Delay(1000);
                state = await ReadState();
                if (!state.Success) return ApiResponse.Fail(state.Error, state.Code, state.ErrorSource, state.Exception, state.ErrorKind);
                if (!state.HasData) return ApiResponse.Fail(SR.Power_VmUnqueryableDuringShutdown, kind: ApiErrorKind.NotFound);
                if (state.Data == 3) return ApiResponse.Ok();
            }
            return ApiResponse.Fail(SR.Power_ShutdownConfirmationTimedOut, kind: ApiErrorKind.InvalidState);
        }

}
