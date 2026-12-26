using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal static class VmStorageRemoval
{
    internal static ApiResponse<VmStorageAttachment> SelectDevice(Guid vmId, string token,
        ApiResponse<List<VmStorageAttachment>> inventory)
    {
        if (!inventory.HasData)
            return ApiResponse<VmStorageAttachment>.Fail(inventory.Error, inventory.Code, inventory.ErrorSource,
                inventory.Exception, inventory.ErrorKind);
        var matches = inventory.Data.Where(item => item.DeviceToken == token &&
            item.Selection is { IsValid: true } selection && selection.VmId == vmId).ToArray();
        return matches.Length == 1 ? ApiResponse<VmStorageAttachment>.Ok(matches[0]) :
            ApiResponse<VmStorageAttachment>.Fail(SR.Storage_SelectedDriveNotFoundOrChanged, kind: ApiErrorKind.Conflict);
    }

    internal static ApiResponse Failure<T>(ApiResponse<T> response) => ApiResponse.Fail(
        response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind);

    internal static ApiResponse<VmStorageAttachment> Select(Guid vmId, string token,
        ApiResponse<List<VmStorageAttachment>> inventory)
    {
        if (!inventory.HasData)
            return ApiResponse<VmStorageAttachment>.Fail(inventory.Error, inventory.Code, inventory.ErrorSource,
                inventory.Exception, inventory.ErrorKind);
        var matches = inventory.Data!.Where(item => item.SelectionToken == token &&
            item.Selection is { IsValid: true } selection && selection.VmId == vmId).ToArray();
        return matches.Length == 1 ? ApiResponse<VmStorageAttachment>.Ok(matches[0]) :
            ApiResponse<VmStorageAttachment>.Fail(SR.Storage_SelectedAttachmentChanged, kind: ApiErrorKind.Conflict);
    }

    // WMI 没有原子比较并删除接口。这里只按原对象身份及配置复核，绝不退回槽位定位；
    // 无法识别外部在最后一次核对后替换对象或按完全相同配置重建的 ABA。
    internal static async Task<ApiResponse> ExecuteAsync(VmStorageSelection expected,
        Func<Task<ApiResponse<List<VmStorageAttachment>>>> read,
        Func<string, Task<ApiResponse>> remove)
    {
        using var diagnosticScope = DiagnosticScope.Begin();
        bool mediaRemoved = false;
        try
        {
            if (!expected.IsValid)
                return ApiResponse.Fail(SR.Storage_AttachmentIdentityIncomplete, kind: ApiErrorKind.InvalidArgument);
            var before = await CurrentAsync();
            if (!before.HasData) return Failure(before);
            if (expected.Media.Length != 0)
            {
                var result = await remove(before.Data!.Media[0].ObjectPath);
                if (!result.Success) return result;
                mediaRemoved = true;
            }

            // 介质卸除后再查原槽位；若出现新介质，保留槽位和新介质。
            var slot = await CurrentAsync();
            if (!slot.HasData) return Failure(slot);
            var removed = await remove(slot.Data!.Slot.ObjectPath);
            if (!removed.Success) return mediaRemoved ? Partial(removed) : removed;
            var after = await read();
            if (!after.HasData || after.Data!.Any(item => item.Selection is { } value && expected.SameSlot(value)))
                return ApiResponse.Fail(SR.Storage_AttachmentRemovalUnconfirmed + after.Error,
                    kind: ApiErrorKind.CleanupRequired);
            return ApiResponse.Ok();
        }
        catch (Exception error)
        {
            return ApiResponse.Fail(error.Message, exception: error,
                kind: mediaRemoved ? ApiErrorKind.CleanupRequired : ApiErrorKind.OperationFailed);
        }

        async Task<ApiResponse<VmStorageSelection>> CurrentAsync()
        {
            var inventory = await read();
            if (!inventory.HasData)
                return ApiResponse<VmStorageSelection>.Fail(inventory.Error, inventory.Code, inventory.ErrorSource,
                    inventory.Exception, inventory.ErrorKind);
            var current = inventory.Data!.Select(item => item.Selection).Where(item => item != null && expected.SameSlot(item)).ToArray();
            if (current.Length != 1 || !expected.Matches(current[0]!, mediaRemoved))
                return ApiResponse<VmStorageSelection>.Fail(SR.Storage_OriginalAttachmentChanged, kind: ApiErrorKind.Conflict);
            return ApiResponse<VmStorageSelection>.Ok(current[0]!);
        }

        ApiResponse Failure<T>(ApiResponse<T> response) => mediaRemoved
            ? Partial(VmStorageRemoval.Failure(response)) : VmStorageRemoval.Failure(response);
        static ApiResponse Partial(ApiResponse response) => ApiResponse.Fail(
            SR.Storage_MediaRemovedSlotCleanupIncomplete + response.Error,
            response.Code, response.ErrorSource, response.Exception,
            response.ErrorKind == ApiErrorKind.OutcomeUnknown ? ApiErrorKind.OutcomeUnknown : ApiErrorKind.CleanupRequired);
    }
}
