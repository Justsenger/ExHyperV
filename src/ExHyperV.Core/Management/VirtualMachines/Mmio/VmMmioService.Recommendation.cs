using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmMmioService
{

        /// <summary>比较指定虚拟机当前高 MMIO 空间与主机分配要求。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>成功时为满足或需要扩展；读取失败返回错误，不当作空间不足。</returns>
        /// <queryentry label="MMIO 空间检查" category="MMIO"/>
        public static Task<ApiResponse<MmioCheckResultType>> CheckMmioSpaceAsync(Guid vmId)
            => CheckMmioSpaceCoreAsync(vmId, requireGuestControlledCacheTypes: false);

        /// <summary>检查 PCIe 直通所需的静态配置（高位 MMIO 空间与来宾写合并缓存控制）。</summary>
        internal static Task<ApiResponse<MmioCheckResultType>> CheckPcieStaticConfigAsync(Guid vmId)
            => CheckMmioSpaceCoreAsync(vmId, requireGuestControlledCacheTypes: true);

        internal static MmioCheckResultType EvaluateMmioRequirement(ulong highSizeMiB, ulong requiredMiB, bool guestControlledCacheTypes, bool requireGuestControlledCacheTypes)
            => highSizeMiB < requiredMiB || (requireGuestControlledCacheTypes && !guestControlledCacheTypes)
                ? MmioCheckResultType.NeedsExpansion : MmioCheckResultType.Ok;

        private static async Task<ApiResponse<MmioCheckResultType>> CheckMmioSpaceCoreAsync(Guid vmId, bool requireGuestControlledCacheTypes)
        {
            if (vmId == Guid.Empty) return ApiResponse<MmioCheckResultType>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            var response = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                obj => new
                {
                    HighSizeMiB = Convert.ToUInt64(obj["HighMmioGapSize"] ?? 0UL),
                    GuestControlledCacheTypes = Convert.ToBoolean(obj["GuestControlledCacheTypes"] ?? false),
                    Generation = (obj["VirtualSystemSubType"]?.ToString() ?? string.Empty) == "Microsoft:Hyper-V:SubType:1" ? 1 : 2,
                    ConfigVersion = Version.TryParse(obj["Version"]?.ToString(), out var parsed) ? parsed : null,
                    IsIsolated = (obj.TryGet<bool>("GuestStateIsolationEnabled") ?? false)
                        || (obj.TryGet<ushort>("GuestStateIsolationType") is > 0)
                });
            if (!response.Success) return ApiResponse<MmioCheckResultType>.Fail(response.Error, response.Code,
                response.ErrorSource, response.Exception, response.ErrorKind);
            if (!response.HasData) return ApiResponse<MmioCheckResultType>.Fail(SR.Mmio_ConfigNotFound, kind: ApiErrorKind.NotFound);
            var settings = response.Data!;
            var plan = await ResolveEffectiveMmioPlanAsync(vmId, settings.Generation, settings.ConfigVersion, settings.IsIsolated);
            ulong requiredMiB = plan?.HighSizeMiB ?? DefaultHighSizeMiB;
            return ApiResponse<MmioCheckResultType>.Ok(EvaluateMmioRequirement(
                settings.HighSizeMiB, requiredMiB, settings.GuestControlledCacheTypes, requireGuestControlledCacheTypes));
        }


        /// <summary>确保指定虚拟机完全关机后应用主机推荐的 MMIO 配置。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>关机及配置结果；失败前可能已经关机或完成部分探测。</returns>
        /// <remarks>先强制关闭目标虚拟机，再配置 MMIO；探测期间可能反复启停，结束时保持关闭。执行前确认允许这些电源操作。</remarks>
        /// <editentry label="应用推荐 MMIO 配置" category="MMIO"/>
        public static async Task<ApiResponse> UpdateMmioSpaceAsync(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            var stopped = await VmPowerService.EnsureStoppedForDeviceChangeAsync(vmId);
            return stopped.Success ? await VmMmioService.ConfigureMmioAsync(vmId) : stopped;
        }

}
