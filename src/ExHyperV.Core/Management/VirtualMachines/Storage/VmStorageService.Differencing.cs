using System.Management;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmStorageService
{
    /// <summary>以现有 VHDX 为只读父盘创建新的差异磁盘，不挂接到虚拟机。</summary>
    /// <param name="childPath">新磁盘的绝对路径，扩展名为 .vhdx，文件不得已存在。</param>
    /// <param name="parentPath">已有父磁盘的绝对路径。</param>
    /// <param name="cancellationToken">提交创建请求前检查的取消令牌。提交后等待系统返回实际结果。</param>
    /// <returns>创建结果。结果未知时应先核验目标文件和父链，不能直接重试或删除。</returns>
    /// <exception cref="OperationCanceledException">提交前已请求取消。</exception>
    public static async Task<ApiResponse> CreateDifferencingDiskAsync(string childPath, string parentPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            childPath = FullPath(childPath);
            parentPath = FullPath(parentPath);
            if (Extension(childPath) != ".vhdx" || ContainerExtension(parentPath) != ".vhdx")
                return Invalid(SR.Storage_VirtualDiskFileRequired);
            if (File.Exists(childPath) || Directory.Exists(childPath))
                return Conflict(Properties.Resources.Error_Storage_FileExists);
            if (!File.Exists(parentPath)) return Invalid(Properties.Resources.Error_Storage_FileNotExist);
            using var svcForScope = WmiApi.GetVirtualSystemManagementService();
            using var settingClass = new ManagementClass(
                svcForScope.Scope,
                new ManagementPath("Msvm_VirtualHardDiskSettingData"),
                null);
            using var setting = settingClass.CreateInstance();
            setting["Type"] = (ushort)4;
            setting["Format"] = (ushort)3;
            setting["Path"] = childPath;
            setting["ParentPath"] = parentPath;
            setting["BlockSize"] = 0u;
            setting["LogicalSectorSize"] = 0u;
            setting["PhysicalSectorSize"] = 0u;
            setting["MaxInternalSize"] = 0ul;
            string xml = setting.GetText(TextFormat.CimDtd20);

            cancellationToken.ThrowIfCancellationRequested();
            return await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_ImageManagementService",
                "CreateVirtualHardDisk",
                p => p["VirtualDiskSettingData"] = xml,
                WmiScope.HyperV);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Failure(ex); }
    }
}
