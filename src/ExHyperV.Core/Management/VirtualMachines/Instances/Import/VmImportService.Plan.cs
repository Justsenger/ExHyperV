using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    private const string ServiceWql = "SELECT * FROM Msvm_VirtualSystemManagementService";

    private static async Task CreatePlannedSystemAsync(
        VmImportSession session,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(session.PlannedSystemPath)) return;
        session.PlannedSystemDestructionConfirmed = false;

        // 在原生创建前再核对；不把保留身份的冲突悄悄变成复制新身份。
        if (!session.GenerateNewGuid)
            ValidateImportGuid(session.Preview.OriginalGuid, VmImportGuidMode.Preserve, await GetUsedVmGuidsAsync());

        await InvokeObservedImportMethodAsync(session, "ImportSystemDefinition", input =>
        {
            input["SystemDefinitionFile"] = session.MainConfigurationPath;
            input["SnapshotFolder"] = session.SnapshotFolder;
            input["GenerateNewSystemIdentifier"] = session.GenerateNewGuid;
        }, "ImportedSystem", "Msvm_PlannedComputerSystem", path =>
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException(SR.VmImport_PlannedVmNotReturned);
            session.PlannedSystemPath = path;
            using var planned = new ManagementObject(path);
            planned.Get();
            if (!Guid.TryParse(planned["Name"]?.ToString(), out Guid id) || id == Guid.Empty)
                throw new InvalidDataException(SR.VmImport_PlannedVmGuidInvalid);
            session.PlannedGuid = id;
        }, cancellationToken);
        // 身份已取得且原生创建已结束；策略不符是已知失败，仍可清理本次计划系统。
        if ((!session.GenerateNewGuid && session.PlannedGuid != session.Preview.OriginalGuid)
            || (session.GenerateNewGuid && session.PlannedGuid == session.Preview.OriginalGuid))
            throw new InvalidDataException(SR.VmImport_ReturnedGuidMismatch);
    }

    private static async Task ImportSnapshotDefinitionsAsync(
        VmImportSession session,
        CancellationToken cancellationToken)
    {
        string[] snapshotFolders = Directory
            .EnumerateFiles(session.SourceRoot, "*.vmcx", SearchOption.AllDirectories)
            .Where(path => !IsMainConfigurationPath(path))
            .Select(path => Path.GetDirectoryName(path)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (string snapshotFolder in snapshotFolders)
        {
            await InvokeObservedImportMethodAsync(session, "ImportSnapshotDefinitions", input =>
            {
                input["PlannedSystem"] = session.PlannedSystemPath;
                input["SnapshotFolder"] = snapshotFolder;
            }, null, null, null, cancellationToken);
        }
    }

    private static async Task ApplyImportNetworksAsync(
        VmImportSession session,
        CancellationToken cancellationToken)
    {
        string prefix = WmiApi.Escape(session.PlannedGuid.ToString("D"));
        var allocations = await WmiApi.QueryAsync(
            $"SELECT * FROM Msvm_EthernetPortAllocationSettingData WHERE InstanceID LIKE 'Microsoft:{prefix}%'",
            obj => new
            {
                Path = obj.Path.Path,
                Host = (obj["HostResource"] as string[])?.FirstOrDefault() ?? string.Empty
            });
        if (!allocations.Success)
            throw new InvalidOperationException(allocations.Error);

        var available = await GetAvailableSwitchesAsync(cancellationToken);
        var items = allocations.Data ?? [];
        var sourceIds = items.Select(item => Guid.TryParse(ExtractNameKey(item.Host), out Guid id) ? id : Guid.Empty).ToHashSet();
        if (session.SwitchMappings.Keys.Any(id => !sourceIds.Contains(id)))
            throw new InvalidOperationException(SR.VmImport_PlannedVmNetworkMismatch);
        // 先解析全部明确指定的目标，防止发现缺失目标前已修改其他连接。
        var changes = items.Select(item => (item.Path, Target: ResolveImportNetworkTarget(
            Guid.TryParse(ExtractNameKey(item.Host), out Guid id) ? id : Guid.Empty,
            session.SwitchMappings, available))).Where(item => item.Target != null).ToArray();
        foreach (var item in changes)
        {
            using var allocation = new ManagementObject(item.Path);
            allocation.Get();
            allocation["EnabledState"] = (ushort)(item.Target!.Length == 0 ? 3 : 2);
            allocation["HostResource"] = item.Target.Length == 0 ? Array.Empty<string>() : new[] { item.Target };
            await InvokeObservedImportMethodAsync(session, "ModifyResourceSettings",
                input => input["ResourceSettings"] = new[] { allocation.GetText(TextFormat.CimDtd20) },
                null, null, null, cancellationToken);
        }
    }

    private static async Task MovePlannedDataRootsAsync(
        VmImportSession session,
        string configRoot,
        CancellationToken cancellationToken)
    {
        using var planned = new ManagementObject(session.PlannedSystemPath);
        planned.Get();
        using var settingsCollection = planned.GetRelated("Msvm_VirtualSystemSettingData");
        using var settings = settingsCollection.Cast<ManagementObject>().FirstOrDefault(item =>
                string.Equals(item["VirtualSystemType"]?.ToString(),
                    "Microsoft:Hyper-V:System:Planned", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(SR.VmImport_PlannedVmPrimaryConfigMissing);
        settings["ElementName"] = session.TargetName;
        // Hyper-V accepts the same writable data roots here as it does during DefineSystem.
        // Suspend/guest/log roots are derived by the platform and serializing them back causes
        // ModifySystemSettings to reject the otherwise valid planned system with WBEM_E_INVALID_PARAMETER.
        foreach (string property in new[]
                 {
                     "ConfigurationDataRoot", "SnapshotDataRoot", "SwapFileDataRoot"
                 })
        {
            if (settings.Properties[property] != null)
                settings[property] = configRoot;
        }

        await InvokeObservedImportMethodAsync(session, "ModifySystemSettings",
            input => input["SystemSettings"] = settings.GetText(TextFormat.CimDtd20),
            null, null, null, cancellationToken);
    }

    private static Task InvokeObservedImportMethodAsync(VmImportSession session, string method,
        Action<ManagementBaseObject> configure, string? resultField, string? resultClass,
        Action<string?>? captureResult, CancellationToken cancellationToken, bool imageService = false) => Task.Run(async () =>
    {
        using var service = (imageService ? WmiApi.GetImageManagementService() : WmiApi.GetVirtualSystemManagementService())
            ?? throw new InvalidOperationException(SR.VmImport_OperationServiceNotFound);
        using var input = service.GetRequiredMethodParameters(method);
        configure(input);
        string? jobPath = null;
        uint returnCode = 0;
        string? directPath = null;
        string? failure = null;
        ApiResponse? jobCompletion = null;
        WmiOperationReceipt? receipt = null;
        await session.CleanupGuard.ObserveAsync(() =>
        {
            receipt = WmiOperationCapture.Start(method, service.Path.Path, WmiScope.HyperV, WmiContext.Local);
            using var output = service.InvokeMethod(method, input, null)
                ?? throw new InvalidOperationException(SR.VmImport_OperationResultMissing(method));
            object returned = output["ReturnValue"]
                ?? throw new InvalidOperationException(SR.VmImport_OperationStatusMissing(method));
            returnCode = Convert.ToUInt32(returned);
            if (resultField != null) directPath = output[resultField] as string;
            if (returnCode != 4096) return Task.FromResult<string?>(null);
            jobPath = output["Job"] as string
                ?? throw new InvalidOperationException(SR.VmImport_OperationJobIdMissing(method));
            if (receipt != null) receipt.Job = jobPath;
            return Task.FromResult<string?>(jobPath);
        }, () =>
        {
            using var job = new ManagementObject(jobPath!);
            job.Get();
            jobCompletion = EvaluateImportJobCompletion(WmiJobWaiter.Read(job));
            return Task.FromResult(jobCompletion is not null);
        }, cancellationToken, TimeSpan.FromMinutes(30), TimeSpan.FromMilliseconds(150), () =>
        {
            if (returnCode != 0 && returnCode != 4096)
                failure = SR.VmImport_OperationErrorCode(method,returnCode);
            else if (jobPath != null && jobCompletion?.Success != true)
                failure = jobCompletion?.Error ?? SR.VmImport_OperationResultUnconfirmed(method);
            if (failure != null) return Task.CompletedTask;
            if (captureResult != null)
            {
                string? path = directPath;
                if (jobPath != null && resultClass != null)
                {
                    using var job = new ManagementObject(jobPath);
                    using var related = job.GetRelated(resultClass, "Msvm_AffectedJobElement",
                        null, null, null, null, false, null);
                    foreach (ManagementObject result in related)
                    {
                        using (result) { path = result.Path.Path; }
                        break;
                    }
                }
                captureResult(path);
            }
            return Task.CompletedTask;
        });
        receipt?.Complete(jobCompletion ?? (returnCode == 0 ? ApiResponse.Ok() : ApiResponse.Fail(failure ?? method,
            unchecked((int)returnCode), ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)));
        if (failure != null) throw new CoreOperationException(
            jobCompletion is { Success: false } ? jobCompletion : ApiResponse.Fail(failure,
                unchecked((int)returnCode), ApiErrorSource.Wmi,
                kind: returnCode == 4096 ? ApiErrorKind.OutcomeUnknown : ApiErrorKind.OperationFailed));
    }, cancellationToken);

    internal static Task<string[]> ValidatePlannedSystemAsync(string plannedPath, VmImportCleanupGuard guard,
        CancellationToken cancellationToken, bool allowValidationErrors = false, TimeSpan? timeout = null) => Task.Run(async () =>
    {
        if (new ManagementPath(plannedPath).ClassName != "Msvm_PlannedComputerSystem")
            throw new ArgumentException(nameof(plannedPath));
        using var service = WmiApi.GetVirtualSystemManagementService();
        using var input = service.GetRequiredMethodParameters("ValidatePlannedSystem");
        input["PlannedSystem"] = plannedPath;
        string? jobPath = null;
        uint result = 0;
        ApiResponse? jobCompletion = null;
        WmiOperationReceipt? receipt = null;
        await guard.ObserveAsync(() =>
        {
            receipt = WmiOperationCapture.Start("ValidatePlannedSystem", plannedPath, WmiScope.HyperV, WmiContext.Local);
            using var output = service.InvokeMethod("ValidatePlannedSystem", input, null)
                ?? throw new InvalidOperationException(SR.VmImport_ValidatePlannedResultMissing);
            object returned = output["ReturnValue"]
                ?? throw new InvalidOperationException(SR.VmImport_ValidatePlannedStatusMissing);
            result = Convert.ToUInt32(returned);
            if (result != 4096) return Task.FromResult<string?>(null);
            jobPath = output["Job"] as string
                ?? throw new InvalidOperationException(SR.VmImport_ValidatePlannedJobIdMissing);
            if (receipt != null) receipt.Job = jobPath;
            return Task.FromResult<string?>(jobPath);
        }, () =>
        {
            using var job = new ManagementObject(jobPath!);
            job.Get();
            jobCompletion = EvaluateImportJobCompletion(WmiJobWaiter.Read(job));
            return Task.FromResult(jobCompletion is not null);
        }, cancellationToken, timeout ?? TimeSpan.FromMinutes(30), TimeSpan.FromMilliseconds(150));
        receipt?.Complete(jobCompletion ?? (result == 0 ? ApiResponse.Ok() : ApiResponse.Fail("ValidatePlannedSystem",
            unchecked((int)result), ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)));
        if (result == 0) return Array.Empty<string>();
        if (result != 4096) throw new InvalidOperationException($"ValidatePlannedSystem: {result}");
        if (jobCompletion?.Success == true)
            return Array.Empty<string>();
        if (!allowValidationErrors)
            throw new InvalidOperationException(jobCompletion?.Error ?? "ValidatePlannedSystem failed.");
        using var job = new ManagementObject(jobPath!);
        using var errorInput = job.GetMethodParameters("GetErrorEx");
        using var errors = job.InvokeMethod("GetErrorEx", errorInput, null) ?? throw new InvalidDataException("GetErrorEx");
        if (Convert.ToUInt32(errors["ReturnValue"]) != 0) throw new InvalidOperationException("GetErrorEx");
        return errors["Errors"] as string[] ?? [];
    }, cancellationToken);

    internal static ApiResponse? EvaluateImportJobCompletion(WmiJobObservation observation)
    {
        var result = WmiJobWaiter.Evaluate(observation, hyperV: true);
        // 未知状态必须在 ObserveAsync 解除保护前抛出，保留计划系统及导入工作文件。
        if (result is not null) OperationOutcomeUnknownException.ThrowIfUnknown(result);
        return result;
    }

    internal static async Task<bool> DestroyPlannedSystemAsync(VmImportSession session)
    {
        string plannedPath = session.PlannedSystemPath;
        if (new ManagementPath(plannedPath).ClassName != "Msvm_PlannedComputerSystem")
            throw new InvalidOperationException(SR.VmImport_PlannedSystemIdTypeInvalid);
        if (!session.PlannedSystemDestructionConfirmed)
        {
            await InvokeObservedImportMethodAsync(session, "DestroySystem",
                input => input["AffectedSystem"] = plannedPath,
                null, null, _ => session.PlannedSystemDestructionConfirmed = true,
                CancellationToken.None);
        }
        // 已确认本次 Destroy 成功之后才检查对象消失；读取失败时保留收据供下次重试。
        using var planned = new ManagementObject(plannedPath);
        try { planned.Get(); }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound) { return true; }
        return false;
    }

    private static string ExtractNameKey(string path)
    {
        Match match = Regex.Match(path ?? string.Empty, "Name=\\\"([^\\\"]+)\\\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }
}
