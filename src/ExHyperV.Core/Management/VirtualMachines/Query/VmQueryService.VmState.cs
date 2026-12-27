using ExHyperV.Models;
using ExHyperV.Tools;
using System.IO;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        /// <summary>按稳定身份读取虚拟机当前运行状态。</summary>
        /// <param name="vmId">目标虚拟机的非空 GUID。</param>
        /// <returns>成功时返回业务状态；目标不存在与查询失败分别返回失败，不伪装成未知状态。</returns>
        public async Task<ApiResponse<VmState>> GetVmStateAsync(Guid vmId)
        {
            if (vmId == Guid.Empty)
                return ApiResponse<VmState>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            var result = await WmiApi.QueryFirstAsync(
                $"SELECT EnabledState FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}",
                obj => VmMapper.MapState(Convert.ToUInt16(obj["EnabledState"])));
            return RequireVmResult(vmId, result);
        }

        internal static ApiResponse<T> RequireVmResult<T>(Guid vmId, ApiResponse<T> result)
        {
            if (!result.IsEmpty) return result;
            string id = vmId.ToString("D");
            return ApiResponse<T>.Fail(string.Format(SR.Error_Net_VmNotFound, id), kind: ApiErrorKind.NotFound)
                .WithDiagnostic(CoreErrorCode.NotFound, id);
        }

        /// <summary>按稳定身份检查虚拟机是否处于完全关机状态。</summary>
        /// <param name="vmId">目标虚拟机的非空 GUID。</param>
        /// <returns>成功时返回是否完全关机；目标不存在或查询失败返回失败。</returns>
        public async Task<ApiResponse<bool>> IsVmPoweredOffAsync(Guid vmId)
        {
            var state = await GetVmStateAsync(vmId);
            return state.HasData ? ApiResponse<bool>.Ok(state.Data == VmState.PoweredOff)
                : ApiResponse<bool>.FromFailure(state);
        }

        /// <summary>按稳定身份读取虚拟机配置文件所在的根路径。</summary>
        /// <param name="vmId">目标虚拟机的非空 GUID。</param>
        /// <returns>成功时返回配置根路径；配置缺失与查询失败分别返回失败。</returns>
        internal async Task<ApiResponse<string>> GetVmConfigRootAsync(Guid vmId)
        {
            if (vmId == Guid.Empty)
                return ApiResponse<string>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            var result = await WmiApi.QueryFirstAsync(
                $"SELECT ConfigurationDataRoot FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                obj => obj.Required<string>("ConfigurationDataRoot"), WmiScope.HyperV);
            return RequireVmResult(vmId, result);
        }

        internal async Task<string> GetVmStateAsync(string vmName)
        {
            var identity = await VmIdentity.ResolveAsync(vmName);
            if (!identity.HasData) throw new InvalidOperationException(identity.Error);
            var response = await GetVmStateAsync(identity.Data);
            if (!response.HasData) throw new InvalidOperationException(response.Error);
            return VmMapper.ToStateCode(response.Data).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        internal async Task<(bool IsOff, string CurrentState)> IsVmPoweredOffAsync(string vmName)
        {
            var state = await GetVmStateAsync(vmName);
            return (state == "3", state);
        }

        internal async Task<string?> GetVmConfigRootAsync(string vmName)
        {
            var identity = await VmIdentity.ResolveAsync(vmName);
            if (!identity.HasData) throw new InvalidOperationException(identity.Error);
            var response = await GetVmConfigRootAsync(identity.Data);
            if (!response.HasData) throw new InvalidOperationException(response.Error);
            return response.Data;
        }
    }
}
