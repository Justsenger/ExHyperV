using ExHyperV.Models;
using R = ExHyperV.Properties.Resources;

namespace ExHyperV.Tools;

internal enum GpuDeploymentFailureCategory
{
    StatusNotice,
    OutcomeUnknown,
    CleanupRequired,
    Cancelled,
    RepoMissing,
    RepoAbnormal,
    PrimaryDriverMissing,
    VmDiskFull,
    NoSystemPartition,
    PartitionInvalid,
    LinuxDownloadFailed,
    LinuxVerifyFailed,
    LinuxSynthFailed,
    LinuxMountFailed,
    DriverWriteFailed,
    DriverInstallFailed
}

internal static class GpuDeploymentErrorClassifier
{
    internal static GpuDeploymentFailureCategory Classify(GpuDeploymentSnapshot snapshot, string? rawDetail)
    {
        if (snapshot.OutcomeUnknown) return GpuDeploymentFailureCategory.OutcomeUnknown;
        if (snapshot.State == GpuDeploymentState.CleanupRequired) return GpuDeploymentFailureCategory.CleanupRequired;
        if (snapshot.State == GpuDeploymentState.Cancelled) return GpuDeploymentFailureCategory.Cancelled;

        string text = rawDetail ?? string.Empty;
        if (snapshot.State != GpuDeploymentState.Failed && string.IsNullOrWhiteSpace(text))
            return GpuDeploymentFailureCategory.StatusNotice;

        if (ContainsAny(text, "REPOSITORY_MISSING", "FileRepository 不存在", "FileRepository was not found"))
            return GpuDeploymentFailureCategory.RepoMissing;
        if (ContainsAny(text, "REPARSE_POINT", "MERGED_REFERENCE_UNSAFE", "重解析点", "越界", "outside DriverStore", "DriverStore 之外"))
            return GpuDeploymentFailureCategory.RepoAbnormal;
        if (text.Contains("PRIMARY_PACKAGE_INVALID", StringComparison.OrdinalIgnoreCase))
            return GpuDeploymentFailureCategory.PrimaryDriverMissing;
        if (ContainsAny(text, "磁盘空间不足", "空间不足", "0x80070070", "0x80070027", "not enough space", "disk is full"))
            return GpuDeploymentFailureCategory.VmDiskFull;
        if (ContainsAny(text, R.Error_Gpu_NoPartFound, "未能在任何硬盘上识别到有效分区", "No valid partition found on any disk"))
            return GpuDeploymentFailureCategory.NoSystemPartition;
        if (ContainsAny(text, "[GPU Partition]", R.Gpu_InvalidPartition, "所选分区不可用", "not a supported Windows system partition", "磁盘身份", "映像文件身份", "分区身份"))
            return GpuDeploymentFailureCategory.PartitionInvalid;
        if (ContainsAny(text, "下载部署包失败", "获取在线部署包失败", "在线发布", "download bundle", "online release"))
            return GpuDeploymentFailureCategory.LinuxDownloadFailed;
        if (ContainsAny(text, "SHA-256", "ELF64", "manifest.json", "校验失败", "部署包缺少", "部署包包含", "部署包架构", "部署包清单", "预编译内核"))
            return GpuDeploymentFailureCategory.LinuxVerifyFailed;
        if (ContainsAny(text, "Linux 用户态运行库", "伴随驱动包", "同名内容冲突", "缺少映射文件", "Linux 映射项", "Linux user-mode runtime"))
            return GpuDeploymentFailureCategory.LinuxSynthFailed;
        if (ContainsAny(text, "挂载驱动光盘", "挂载光盘", "MountLinuxIso", "MountIso"))
            return GpuDeploymentFailureCategory.LinuxMountFailed;
        if (ContainsAny(text, "注入失败", "Injection failed", "DriverStore", "拒绝访问", "Access is denied", "写入"))
            return GpuDeploymentFailureCategory.DriverWriteFailed;

        return snapshot.State == GpuDeploymentState.Failed
            ? GpuDeploymentFailureCategory.DriverInstallFailed
            : GpuDeploymentFailureCategory.StatusNotice;
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (string needle in needles)
        {
            if (!string.IsNullOrEmpty(needle) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
