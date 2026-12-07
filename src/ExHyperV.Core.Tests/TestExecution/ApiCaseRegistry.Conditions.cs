using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Core.Tests.TestExecution;

internal static partial class ApiCaseRegistry
{
    private static void AddConditionCases(Action<string, Action<ApiCaseContext>[]> add)
    {
        add("VmProcessorService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().OfflineProcessorConditionMatchesSubmissionForEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmProcessorSettings.Clone()", [c => { c.Call(() => new ModificationConditionTests().RuntimeAndUnsupportedProcessorSettingsAreDistinct()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmMemoryService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().MemoryConditionsMatchWritesForStaticAndDynamicMemory()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmPcieService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PcieAndCompactionStayDisabledBeforeSubmission()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmPcieService.GetDeviceModeModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PcieAndCompactionStayDisabledBeforeSubmission()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmStorageService.GetCompactionCondition()", [c => { c.Call(() => new ModificationConditionTests().PcieAndCompactionStayDisabledBeforeSubmission()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmStorageService.GetMediaModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PcieAndCompactionStayDisabledBeforeSubmission()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmStorageService.GetRemovalCondition()", [c => { c.Call(() => new ModificationConditionTests().PcieAndCompactionStayDisabledBeforeSubmission()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmBootService.GetBootOrderModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().GenerationAndSecurityDependenciesHaveActionableReasons()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmSecurityService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().GenerationAndSecurityDependenciesHaveActionableReasons()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmBootService.GetNumLockModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmConsoleSupportService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmDisplaySettingsService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmMmioService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmNetworkService.GetMacModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmPowerService.GetHibernationModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmPowerService.GetBatteryModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmPowerService.GetTurnOffOnGuestRestartModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PoweredOffOrRunningSwitchesBlockSavedAndTransitionalStates()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmConsoleSupportService.GetLockOnDisconnectModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PoweredOffOrRunningSwitchesBlockSavedAndTransitionalStates()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmCheckpointService.GetCheckpointsEnabledModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PoweredOffOrRunningSwitchesBlockSavedAndTransitionalStates()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmGpuService.GetPartitionModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().PoweredOffOrRunningSwitchesBlockSavedAndTransitionalStates()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmStorageService.GetFullScsiModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().FullScsiConditionEnforcesPowerAndSecurityInterlocksFailClosed()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmNetworkService.GetAddAdapterModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().NetworkAdapterAndFeatureConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmNetworkService.GetRemoveAdapterModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().NetworkAdapterAndFeatureConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmNetworkService.GetFeatureModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().NetworkAdapterAndFeatureConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmSecurityService.GetKeyChangeCondition()", [c => { c.Call(() => new ModificationConditionTests().VtpmConditionsCoverEveryPowerStateAndInterlock()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmSecurityService.GetVtpmPolicyModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().VtpmConditionsCoverEveryPowerStateAndInterlock()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmSerialPortService.GetModificationCondition()", [c => { c.Call(() => new ModificationConditionTests().SingleStateConditionsCoverEveryPowerState()); c.Require(true, "电源状态、能力与配置依赖矩阵通过"); }]);
        add("VmWorkspaceService.EvaluateConditions()", [c => { c.Call(() => new ArchitectureContractGateTests().G3_SharedDualUiVectors_VmStatesAndFieldConditionsMatchCore()); c.Require(true, "工作区页面级条件快照与共享测试向量一致"); }]);
        add("VmWorkspaceService.GetConditionsSnapshotAsync()", [c =>
        {
            var resp = c.Call(() => VmWorkspaceService.GetConditionsSnapshotAsync(Guid.Empty).GetAwaiter().GetResult());
            c.Require(!resp.Success && resp.ErrorKind == ApiErrorKind.InvalidArgument, "空 GUID 必须返回 InvalidArgument");
        }]);
    }
}
