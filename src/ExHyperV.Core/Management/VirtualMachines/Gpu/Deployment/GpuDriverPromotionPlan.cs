using System.IO;
using System.Text.RegularExpressions;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal enum GpuFilePromotionMode
{
    PreserveExisting,
    WhenNewer,
    Overwrite
}

internal sealed record GpuFilePromotionRule(
    string SourceName,
    string TargetName,
    string TargetSubDir,
    GpuFilePromotionMode Mode = GpuFilePromotionMode.PreserveExisting,
    IReadOnlyList<string>? PreferredPackageNames = null,
    bool RequirePreferredPackage = false,
    bool AllowAbsentInPackage = false,
    bool UsePhysicalCopy = false);

internal sealed record GpuRegistryValueSpec(
    string Name,
    string Kind,
    string? StringValue = null,
    string[]? MultiStringValue = null,
    int? DwordValue = null,
    byte[]? BinaryValue = null)
{
    internal RegistryValueKind ToRegistryValueKind() => Kind switch
    {
        nameof(RegistryValueKind.ExpandString) => RegistryValueKind.ExpandString,
        nameof(RegistryValueKind.MultiString) => RegistryValueKind.MultiString,
        nameof(RegistryValueKind.DWord) => RegistryValueKind.DWord,
        nameof(RegistryValueKind.Binary) => RegistryValueKind.Binary,
        _ => RegistryValueKind.String
    };

    internal object ToRegistryObject() => Kind switch
    {
        nameof(RegistryValueKind.ExpandString) => StringValue ?? string.Empty,
        nameof(RegistryValueKind.MultiString) => MultiStringValue ?? Array.Empty<string>(),
        nameof(RegistryValueKind.DWord) => DwordValue ?? 0,
        nameof(RegistryValueKind.Binary) => BinaryValue ?? Array.Empty<byte>(),
        _ => StringValue ?? string.Empty
    };
}

internal sealed record GpuNvidiaServiceSubkeySpec(string RelativePath, IReadOnlyList<GpuRegistryValueSpec> Values);
internal sealed record GpuNvidiaServiceSpec(
    IReadOnlyList<GpuRegistryValueSpec> Values,
    IReadOnlyList<GpuNvidiaServiceSubkeySpec>? Subkeys = null);

internal sealed record GpuIntelRuntimeSpec(
    string DisplayClassSubKeyName,
    IReadOnlyList<GpuRegistryValueSpec> RuntimeValues,
    string? LevelZeroDriverPath);

internal sealed record GpuProgramFolderSpec(
    string SourcePath,
    string RelativePath);

internal static class GpuDriverPromotionBuilder
{
    internal const string DisplayClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";

    private static readonly string[] IntelGpuRuntimeRegistryValueNames =
    {
        "UserModeDriverName",
        "UserModeDriverNameWow",
        "UserModeDriverCompiler",
        "UserModeDriverCompilerWow",
        "OpenCLDriverName",
        "OpenCLDriverNameWow",
        "LevelZeroDriverPath",
        "IntelGfxDrvInstallPath",
        "DriverStorePathForComputeRuntime",
        "DriverStorePathForMediaSDK",
        "DriverStorePathForVPL",
        "DriverStorePathForMDF",
        "VulkanDriverName",
        "VulkanDriverNameWow",
        "OpenGLDriverName",
        "OpenGLDriverNameWow",
        "OpenGLFlags",
        "OpenGLFlagsWow",
        "OpenGLInstalled",
        "OpenGLVersion",
        "OpenGLVersionWow",
        "ContentProtectionDriverName",
        "ControlApiPath",
        "ControlApiPath32"
    };

    internal static IReadOnlyList<GpuFilePromotionRule> CollectRegistryPromotions(
        GpuDriverPackagePlan packagePlan,
        bool includeWow64)
    {
        var rules = new List<GpuFilePromotionRule>();
        string classGuidPath = $@"SYSTEM\CurrentControlSet\Control\Class\{packagePlan.ResolvedDeviceClassGuid}";
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? classKey = baseKey.OpenSubKey(classGuidPath);
        if (classKey == null || string.IsNullOrEmpty(packagePlan.DisplayClassSubKeyName))
            return rules;

        using RegistryKey? selectedKey = classKey.OpenSubKey(packagePlan.DisplayClassSubKeyName);
        if (selectedKey == null)
            throw new InvalidOperationException("The selected display-class registry key could not be opened.");

        IReadOnlyList<string> preferred = packagePlan.PrimaryPackageNames.ToArray();
        CollectKey(selectedKey, "CopyToVmWhenNewer", "System32", GpuFilePromotionMode.WhenNewer, preferred, rules);
        CollectKey(selectedKey, "CopyToVmOverwrite", "System32", GpuFilePromotionMode.Overwrite, preferred, rules);
        if (includeWow64)
        {
            CollectKey(selectedKey, "CopyToVmWhenNewerWow64", "SysWOW64", GpuFilePromotionMode.WhenNewer, preferred, rules);
            CollectKey(selectedKey, "CopyToVmOverwriteWow64", "SysWOW64", GpuFilePromotionMode.Overwrite, preferred, rules);
        }

        return rules;
    }

    private static void CollectKey(
        RegistryKey adapterKey,
        string subKeyName,
        string targetSubDir,
        GpuFilePromotionMode mode,
        IReadOnlyList<string> preferredPackageNames,
        List<GpuFilePromotionRule> destination)
    {
        using RegistryKey? promotionKey = adapterKey.OpenSubKey(subKeyName);
        if (promotionKey == null) return;

        foreach (string valName in promotionKey.GetValueNames())
        {
            object? val = promotionKey.GetValue(valName);
            string? sourceSearch = null;
            string? targetLinkName = null;

            if (val is string[] pairs && pairs.Length > 0)
            {
                sourceSearch = pairs[0];
                targetLinkName = pairs.Length > 1 ? pairs[1] : pairs[0];
            }
            else if (val is string single)
            {
                sourceSearch = targetLinkName = single;
            }

            if (!string.IsNullOrEmpty(sourceSearch) && !string.IsNullOrEmpty(targetLinkName))
            {
                // 来宾启动时 dxgkrnl!DxgkpPopulateFile 会对 CopyToVm* 目标执行 ZwDeleteFile（无 FILE_OPEN_REPARSE_POINT），
                // 若目标为符号链接会穿透删除 HostDriverStore 源文件，因此显式声明的 CopyToVm* 统一走只读实体拷贝。
                destination.Add(new GpuFilePromotionRule(
                    sourceSearch,
                    targetLinkName,
                    targetSubDir,
                    mode,
                    preferredPackageNames,
                    UsePhysicalCopy: true));
            }
        }
    }

    internal static IReadOnlyList<GpuFilePromotionRule> GetVendorPromotions(GpuDriverPackagePlan packagePlan)
    {
        if (packagePlan.IsComputeAccelerator)
            return Array.Empty<GpuFilePromotionRule>();

        return packagePlan.Vendor switch
        {
            GpuDriverVendor.Nvidia => GetNvidiaPromotions(packagePlan),
            GpuDriverVendor.Intel => GetIntelPromotions(),
            GpuDriverVendor.Amd => GetAmdPromotions(packagePlan),
            GpuDriverVendor.Qualcomm => GetQualcommPromotions(packagePlan),
            _ => Array.Empty<GpuFilePromotionRule>()
        };
    }

    private static IReadOnlyList<GpuFilePromotionRule> GetNvidiaPromotions(GpuDriverPackagePlan packagePlan)
    {
        const string s32 = "System32";
        const string sw64 = "SysWOW64";
        const string lxss = @"System32\lxss\lib";
        var baseline = new List<GpuFilePromotionRule>
        {
            new("MCU.exe", "MCU.exe", s32, GpuFilePromotionMode.WhenNewer),
            new("nvapi64.dll", "nvapi64.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("nvcpl.dll", "nvcpl.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("nvcuda_loader64.dll", "nvcuda.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("nvcudadebugger.dll", "nvcudadebugger.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvcuvid64.dll", "nvcuvid.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("nvdebugdump.exe", "nvdebugdump.exe", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvEncodeAPI64.dll", "nvEncodeAPI64.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("NvFBC64.dll", "NvFBC64.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvidia-pcc.exe", "nvidia-pcc.exe", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvidia-smi.exe", "nvidia-smi.exe", s32, GpuFilePromotionMode.WhenNewer),
            new("NvIFR64.dll", "NvIFR64.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvinfo.pb", "nvinfo.pb", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvml_loader.dll", "nvml.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("nvofapi64.dll", "nvofapi64.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("OpenCL64.dll", "OpenCL.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkan-1-x64.dll", "vulkan-1.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkan-1-x64.dll", "vulkan-1-999-0-0-0.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-x64.exe", "vulkaninfo.exe", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-x64.exe", "vulkaninfo-1-999-0-0-0.exe", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),

            new("nvEncMFTH264x.dll", "nvEncMFTH264x.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvEncMFThevcx.dll", "nvEncMFThevcx.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvEncMFTav1x.dll", "nvEncMFTav1x.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvDecMFTMjpegx.dll", "nvDecMFTMjpegx.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),

            new("license.txt", "license.txt", @"System32\drivers\NVIDIA Corporation", GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("dbInstaller.exe", "dbInstaller.exe", @"System32\drivers\NVIDIA Corporation\Drs", GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvdrsdb.bin", "nvdrsdb.bin", @"System32\drivers\NVIDIA Corporation\Drs", GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),

            new("libcuda_loader.so", "libcuda.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libcuda_loader.so", "libcuda.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libcuda_loader.so", "libcuda.so.1.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libcudadebugger.so.1", "libcudadebugger.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvcuvid.so.1", "libnvcuvid.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvcuvid.so.1", "libnvcuvid.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvdxdlkernels.so", "libnvdxdlkernels.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-allocator.so.1", "libnvidia-allocator.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-cfg.so.1", "libnvidia-cfg.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-encode.so.1", "libnvidia-encode.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-encode.so.1", "libnvidia-encode.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-ml_loader.so", "libnvidia-ml.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-ngx.so.1", "libnvidia-ngx.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-opticalflow.so.1", "libnvidia-opticalflow.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-opticalflow.so.1", "libnvidia-opticalflow.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-pkcs11-openssl3.so", "libnvidia-pkcs11-openssl3.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-ptxjitcompiler.so.1", "libnvidia-ptxjitcompiler.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-sandboxutils.so.1", "libnvidia-sandboxutils.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvoptix_loader.so.1", "libnvoptix.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvwgf2umx.so", "libnvwgf2umx.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-gpucomp.so", "libnvidia-gpucomp.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-nvvm.so.4", "libnvidia-nvvm.so.4", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-nvvm70.so.4", "libnvidia-nvvm70.so.4", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-tileiras.so", "libnvidia-tileiras.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvdxgdmal.so.1", "libnvdxgdmal.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvvamanager.so.1", "libnvvamanager.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvdiagclt.so.1", "libnvdiagclt.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvidia-ngx-updater", "nvidia-ngx-updater", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvidia-smi", "nvidia-smi", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),

            new("nvapi.dll", "nvapi.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("nvcuda_loader32.dll", "nvcuda.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("nvcuvid32.dll", "nvcuvid.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("nvEncodeAPI.dll", "nvEncodeAPI.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("NvFBC.dll", "NvFBC.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("NvIFR.dll", "NvIFR.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvofapi.dll", "nvofapi.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("OpenCL32.dll", "OpenCL.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkan-1-x86.dll", "vulkan-1.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkan-1-x86.dll", "vulkan-1-999-0-0-0.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-x86.exe", "vulkaninfo.exe", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-x86.exe", "vulkaninfo-1-999-0-0-0.exe", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvEncMFTH264.dll", "nvEncMFTH264.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvEncMFThevc.dll", "nvEncMFThevc.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvEncMFTav1.dll", "nvEncMFTav1.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("nvDecMFTMjpeg.dll", "nvDecMFTMjpeg.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true)
        };

        string primaryDir = Path.Combine(packagePlan.HostFileRepository, packagePlan.PrimaryPackageName);
        if (Directory.Exists(primaryDir))
        {
            ushort expectedElfMachine = packagePlan.PrimaryPackageName.Contains("_arm64_", StringComparison.OrdinalIgnoreCase)
                ? Elf64Inspector.EmAarch64
                : Elf64Inspector.EmX86_64;
            IReadOnlyList<Elf64ExportMapping> elfExports = Elf64Inspector.DiscoverPackageExports([primaryDir], expectedElfMachine);
            AddInfSupplements(baseline, elfExports.Select(export => new GpuFilePromotionRule(
                Path.GetRelativePath(primaryDir, export.SourceFullPath),
                export.TargetFileName,
                lxss,
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                AllowAbsentInPackage: true)));
        }

        return baseline;
    }

    private static IReadOnlyList<GpuFilePromotionRule> GetIntelPromotions()
    {
        const string s32 = "System32";
        const string sw64 = "SysWOW64";
        return
        [
            new("ControlLib.dll", "ControlLib.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("IntelControlLib.dll", "IntelControlLib.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("intel_gfx_api-x64.dll", "intel_gfx_api-x64.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("vpl_dispatcher_64.dll", "libvpl.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libmfx64-gen.dll", "libmfx64-gen.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("enctools64.dll", "enctools64.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("mfxplugin64_hw.dll", "mfxplugin64_hw.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("mfxplugin64_av1e_gacc.dll", "mfxplugin64_av1e_gacc.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("msvcp140.dll", "msvcp140.dll", s32, GpuFilePromotionMode.PreserveExisting, AllowAbsentInPackage: true),
            new("vcruntime140.dll", "vcruntime140.dll", s32, GpuFilePromotionMode.PreserveExisting, AllowAbsentInPackage: true),
            new("vcruntime140_1.dll", "vcruntime140_1.dll", s32, GpuFilePromotionMode.PreserveExisting, AllowAbsentInPackage: true),
            new("Intel_OpenCL_ICD64.dll", "OpenCL.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("vulkan-1-64.dll", "vulkan-1.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkan-1-64.dll", "vulkan-1-999-0-0-0.dll", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-64.exe", "vulkaninfo.exe", s32, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-64.exe", "vulkaninfo-1-999-0-0-0.exe", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("ze_intel_gpu_raytracing.dll", "ze_intel_gpu_raytracing.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("ze_loader.dll", "ze_loader.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("ze_tracing_layer.dll", "ze_tracing_layer.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("ze_validation_layer.dll", "ze_validation_layer.dll", s32, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),

            new("ControlLib32.dll", "ControlLib32.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("IntelControlLib32.dll", "IntelControlLib32.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("intel_gfx_api-x86.dll", "intel_gfx_api-x86.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("vpl_dispatcher_32.dll", "libvpl.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libmfx32-gen.dll", "libmfx32-gen.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("enctools32.dll", "enctools32.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("mfxplugin32_hw.dll", "mfxplugin32_hw.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("mfxplugin32_av1e_gacc.dll", "mfxplugin32_av1e_gacc.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("Intel_OpenCL_ICD32.dll", "OpenCL.dll", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("vulkan-1-32.dll", "vulkan-1.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkan-1-32.dll", "vulkan-1-999-0-0-0.dll", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-32.exe", "vulkaninfo.exe", sw64, GpuFilePromotionMode.WhenNewer),
            new("vulkaninfo-32.exe", "vulkaninfo-1-999-0-0-0.exe", sw64, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true)
        ];
    }

    private static IReadOnlyList<GpuFilePromotionRule> GetAmdPromotions(GpuDriverPackagePlan packagePlan)
    {
        const string s32 = "System32";
        const string sw64 = "SysWOW64";
        IReadOnlyList<string> selectedPackageNames = packagePlan.PrimaryPackageNames.ToArray();
        IReadOnlyList<string> openClPackageNames = packagePlan.AmdOpenClPackageNames.ToArray();
        IReadOnlyList<string> amdWinPackageNames = packagePlan.AmdWinPackageNames.ToArray();
        var baseline = new List<GpuFilePromotionRule>
        {
            new("atidxxstub64.dll", "atidxx64.dll", s32),
            new("amdxcstub64.dll", "amdxc64.dll", s32),
            new("amdxc64.so", "amdxc64.so", s32),
            new("amdadlx64.dll", "amdadlx64.dll", s32),
            new("amdave64.dll", "amdave64.dll", s32),
            new("amdgfxinfo64.dll", "amdgfxinfo64.dll", s32),
            new("amdlvr64.dll", "amdlvr64.dll", s32),
            new("amdpcom64.dll", "amdpcom64.dll", s32),
            new("amfrt64.dll", "amfrt64.dll", s32),
            new("atiadlxx.dll", "atiadlxx.dll", s32),
            new("atimpc64.dll", "atimpc64.dll", s32),
            new("atisamu64.dll", "atisamu64.dll", s32),
            new("amdsasrv64.dll", "amdsasrv64.dll", s32),
            new("amdsacli64.dll", "amdsacli64.dll", s32),
            new("atieclxx.exe", "atieclxx.exe", s32),
            new("atieah64.exe", "atieah64.exe", s32),
            new("EEURestart.exe", "EEURestart.exe", s32),
            new("GameManager64.dll", "GameManager64.dll", s32),
            new("amdmiracast.dll", "amdmiracast.dll", s32, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("amf-mft-mjpeg-decoder64.dll", "amf-mft-mjpeg-decoder64.dll", s32, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("atidemgy.dll", "atidemgy.dll", s32, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("atimuixx.dll", "atimuixx.dll", s32, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("amd_comgr_2.dll", "amd_comgr_2.dll", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("amdhip64_6.dll", "amdhip64_6.dll", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("amdmmcl.dll", "amdmmcl.dll", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("amdmmcl6.dll", "amdmmcl6.dll", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("clinfo.exe", "clinfo.exe", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("hiprt02000_amd.hipfb", "hiprt02000_amd.hipfb", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("hiprt0200064.dll", "hiprt0200064.dll", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("oro_compiled_kernels.hipfb", "oro_compiled_kernels.hipfb", s32, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("amdlogum.exe", "amdlogum.exe", s32, GpuFilePromotionMode.PreserveExisting, amdWinPackageNames, true),
            new("dgtrayicon.exe", "dgtrayicon.exe", s32, GpuFilePromotionMode.PreserveExisting, amdWinPackageNames, true),
            new("Rapidfire64.dll", "Rapidfire64.dll", s32, GpuFilePromotionMode.PreserveExisting, amdWinPackageNames, true),
            new("RapidFireServer64.dll", "RapidFireServer64.dll", s32, GpuFilePromotionMode.PreserveExisting, amdWinPackageNames, true),
            new("atiapfxx.blb", "atiapfxx.blb", s32),
            new("ativvsva.dat", "ativvsva.dat", s32),
            new("ativvsvl.dat", "ativvsvl.dat", s32),
            new("AMDKernelEvents.mc", "AMDKernelEvents.man", s32),
            new("detoured64.dll", "detoured.dll", s32),

            new("atidxxstub32.dll", "atidxx32.dll", sw64),
            new("amdxcstub32.dll", "amdxc32.dll", sw64),
            new("amdadlx32.dll", "amdadlx32.dll", sw64),
            new("amdave32.dll", "amdave32.dll", sw64),
            new("amdgfxinfo32.dll", "amdgfxinfo32.dll", sw64),
            new("amdlvr32.dll", "amdlvr32.dll", sw64),
            new("amdpcom32.dll", "amdpcom32.dll", sw64),
            new("amfrt32.dll", "amfrt32.dll", sw64),
            new("atimpc32.dll", "atimpc32.dll", sw64),
            new("atisamu32.dll", "atisamu32.dll", sw64),
            new("GameManager32.dll", "GameManager32.dll", sw64),
            new("atiadlxy.dll", "atiadlxx.dll", sw64),
            new("detoured32.dll", "detoured.dll", sw64),
            new("amdsacli32.dll", "amdsacli32.dll", sw64, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("amf-mft-mjpeg-decoder32.dll", "amf-mft-mjpeg-decoder32.dll", sw64, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("atiadlxy.dll", "atiadlxy.dll", sw64, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("atieah32.exe", "atieah32.exe", sw64, GpuFilePromotionMode.PreserveExisting, selectedPackageNames),
            new("amd_comgr32.dll", "amd_comgr32.dll", sw64, GpuFilePromotionMode.PreserveExisting, openClPackageNames, true),
            new("Rapidfire.dll", "Rapidfire.dll", sw64, GpuFilePromotionMode.PreserveExisting, amdWinPackageNames, true),
            new("RapidFireServer.dll", "RapidFireServer.dll", sw64, GpuFilePromotionMode.PreserveExisting, amdWinPackageNames, true),
            new("atiapfxx.blb", "atiapfxx.blb", sw64),
            new("ativvsva.dat", "ativvsva.dat", sw64),
            new("ativvsvl.dat", "ativvsvl.dat", sw64),

            new("vulkan64.dll", "vulkan-1.dll", s32, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkan64.dll", "vulkan-1-999-0-0-0.dll", s32, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkaninfo64.exe", "vulkaninfo.exe", s32, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkaninfo64.exe", "vulkaninfo-1-999-0-0-0.exe", s32, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkan32.dll", "vulkan-1.dll", sw64, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkan32.dll", "vulkan-1-999-0-0-0.dll", sw64, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkaninfo32.exe", "vulkaninfo.exe", sw64, GpuFilePromotionMode.WhenNewer, selectedPackageNames),
            new("vulkaninfo32.exe", "vulkaninfo-1-999-0-0-0.exe", sw64, GpuFilePromotionMode.WhenNewer, selectedPackageNames)
        };
        MergeAmdDiscoveredRules(baseline, DiscoverAmdComputeAndRayTracingPromotions(packagePlan));
        AddInfSupplements(baseline, ReadInfCopyFilePromotions(packagePlan));
        return baseline;
    }

    private static void MergeAmdDiscoveredRules(List<GpuFilePromotionRule> baseline, IReadOnlyList<GpuFilePromotionRule> discovered)
    {
        if (discovered.Count == 0)
            return;

        var indexByTarget = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < baseline.Count; i++)
        {
            indexByTarget.TryAdd($"{baseline[i].TargetSubDir}|{baseline[i].TargetName}", i);
        }

        foreach (GpuFilePromotionRule rule in discovered)
        {
            string key = $"{rule.TargetSubDir}|{rule.TargetName}";
            if (!indexByTarget.TryGetValue(key, out int existingIndex))
            {
                indexByTarget[key] = baseline.Count;
                baseline.Add(rule);
                continue;
            }

            GpuFilePromotionRule existing = baseline[existingIndex];
            // When an AMD package ships unified compute files inside the display package (no separate amdocl CAB),
            // replace the unresolvable empty-package baseline entry with the verified package-scoped rule.
            if (existing.RequirePreferredPackage && (existing.PreferredPackageNames == null || existing.PreferredPackageNames.Count == 0))
            {
                baseline[existingIndex] = rule;
            }
        }
    }

    /// <summary>
    /// Dynamically discovers AMD HIP / COMGR / HIPRT compute and ray tracing runtimes inside the selected
    /// package scope so legacy (amdhip64.dll / amd_comgr.dll), HIP 6 (amdhip64_6.dll / amd_comgr_2.dll),
    /// HIP 7+ (amdhip64_7.dll / amd_comgr_3.dll), and future HIPRT libraries &amp; .hipfb archives are promoted
    /// without hardcoded version ceilings or cross-package borrowing.
    /// </summary>
    internal static IReadOnlyList<GpuFilePromotionRule> DiscoverAmdComputeAndRayTracingPromotions(GpuDriverPackagePlan packagePlan)
    {
        if (string.IsNullOrWhiteSpace(packagePlan.HostFileRepository))
            return Array.Empty<GpuFilePromotionRule>();

        var scopePackages = new List<string>();
        var seenPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pkg in packagePlan.AmdOpenClPackageNames.Concat(packagePlan.PrimaryPackageNames))
        {
            if (!string.IsNullOrWhiteSpace(pkg) && seenPackages.Add(pkg))
                scopePackages.Add(pkg);
        }

        if (scopePackages.Count == 0)
            return Array.Empty<GpuFilePromotionRule>();

        var discovered = new List<GpuFilePromotionRule>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string pkgName in scopePackages)
        {
            string pkgDir = Path.Combine(packagePlan.HostFileRepository, pkgName);
            if (!Directory.Exists(pkgDir))
                continue;

            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(pkgDir)
                    .EnumerateFiles("*", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                        MatchCasing = MatchCasing.CaseInsensitive,
                        IgnoreInaccessible = true
                    })
                    .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                continue;
            }

            IReadOnlyList<string> boundPkg = [pkgName];
            foreach (FileInfo fi in files)
            {
                string fileName = fi.Name;
                string relPath = Path.GetRelativePath(pkgDir, fi.FullName);
                if (relPath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relPath))
                    continue;

                if (IsAmdComputeBlobFileName(fileName))
                {
                    string key = $"System32|{fileName}";
                    if (seenTargets.Add(key))
                    {
                        discovered.Add(new GpuFilePromotionRule(
                            relPath,
                            fileName,
                            "System32",
                            GpuFilePromotionMode.PreserveExisting,
                            boundPkg,
                            RequirePreferredPackage: true,
                            AllowAbsentInPackage: true));
                    }
                    continue;
                }

                if (!IsAmdComputeDllFileName(fileName))
                    continue;

                PeBinaryArchitecture arch;
                try
                {
                    arch = PeArchitectureInspector.ReadMachine(fi.FullName);
                }
                catch
                {
                    continue;
                }

                string? targetSubDir = arch switch
                {
                    PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X => "System32",
                    _ when PeArchitectureInspector.IsX86Compatible(arch) => "SysWOW64",
                    _ => null
                };
                if (targetSubDir == null)
                    continue;

                string dllKey = $"{targetSubDir}|{fileName}";
                if (seenTargets.Add(dllKey))
                {
                    discovered.Add(new GpuFilePromotionRule(
                        relPath,
                        fileName,
                        targetSubDir,
                        GpuFilePromotionMode.PreserveExisting,
                        boundPkg,
                        RequirePreferredPackage: true,
                        AllowAbsentInPackage: true));
                }
            }
        }

        return discovered;
    }

    private static bool IsAmdComputeDllFileName(string fileName) =>
        fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
        (fileName.StartsWith("amdhip", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("amd_comgr", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("hiprt", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("amdmmcl", StringComparison.OrdinalIgnoreCase));

    private static bool IsAmdComputeBlobFileName(string fileName) =>
        fileName.EndsWith(".hipfb", StringComparison.OrdinalIgnoreCase) &&
        (fileName.StartsWith("hiprt", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("oro_compiled_kernels", StringComparison.OrdinalIgnoreCase));

    internal static IReadOnlyList<GpuFilePromotionRule> ReadInfCopyFilePromotions(GpuDriverPackagePlan plan)
    {
        var rules = new List<GpuFilePromotionRule>();
        foreach (string packageName in plan.AllKnownPackageNames)
        {
            string root = Path.Combine(plan.HostFileRepository, packageName);
            if (!Directory.Exists(root)) continue;
            var rootInfo = new DirectoryInfo(root);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0) continue;

            bool isPrimary = packageName.Equals(plan.PrimaryPackageName, StringComparison.OrdinalIgnoreCase);
            IEnumerable<FileInfo> infs = rootInfo.EnumerateFiles("*.inf", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true
            });
            if (isPrimary && !string.IsNullOrWhiteSpace(plan.PrimaryInfRelativePath))
            {
                string exact = Path.Combine(root, plan.PrimaryInfRelativePath);
                if (File.Exists(exact) && (File.GetAttributes(exact) & FileAttributes.ReparsePoint) == 0)
                    infs = new[] { new FileInfo(exact) };
            }
            foreach (FileInfo inf in infs)
            {
                var parsed = new List<GpuFilePromotionRule>();
                try
                {
                    ReadInfFile(
                        inf,
                        packageName,
                        parsed,
                        isPrimary ? plan.PrimaryInfSection : null,
                        isPrimary ? plan.PrimaryInfSectionExt : null);
                    rules.AddRange(parsed);
                }
                catch { }
            }
        }
        return rules.GroupBy(r => $"{r.PreferredPackageNames?.SingleOrDefault()}|{r.TargetSubDir}|{r.TargetName}|{r.SourceName}", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).ToArray();
    }

    private static void ReadInfFile(
        FileInfo inf,
        string packageName,
        List<GpuFilePromotionRule> rules,
        string? primaryInfSection,
        string? primaryInfSectionExt)
    {
        using var doc = new DriverInfFile(inf);
        IReadOnlyList<string> allSections = doc.ReadSectionNames();
        var destinations = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string destSec in GpuDriverPackageResolver.ResolveActiveInfSections(allSections, "DestinationDirs", primaryInfSectionExt, packageName))
        {
            foreach ((string key, string[] fields) in doc.ReadKeyValueSection(destSec))
                if (!string.IsNullOrWhiteSpace(key) && fields.Length >= 1)
                    destinations[key.Trim()] = fields;
        }

        var diskPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string section in allSections.Where(s => s.Equals("SourceDisksNames", StringComparison.OrdinalIgnoreCase) || s.StartsWith("SourceDisksNames.", StringComparison.OrdinalIgnoreCase)))
            foreach ((string key, string[] fields) in doc.ReadKeyValueSection(section))
                if (fields.Length >= 4 && !string.IsNullOrWhiteSpace(fields[0]))
                    diskPaths[key.Trim()] = fields[^1].Trim().Trim('"').Replace('/', '\\').Trim('\\');
        var sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string section in allSections.Where(s => s.Equals("SourceDisksFiles", StringComparison.OrdinalIgnoreCase) || s.StartsWith("SourceDisksFiles.", StringComparison.OrdinalIgnoreCase)))
            foreach ((string key, string[] fields) in doc.ReadKeyValueSection(section))
            {
                if (fields.Length == 0) continue;
                string prefix = fields.Length >= 2 ? fields[1].Trim().Trim('"').Replace('/', '\\').Trim('\\') : string.Empty;
                if (fields.Length >= 1 && diskPaths.TryGetValue(fields[0].Trim(), out string? diskPath) && !string.IsNullOrEmpty(diskPath))
                    prefix = string.IsNullOrEmpty(prefix) ? diskPath : $"{diskPath}\\{prefix}";
                if (prefix.Length > 0) sourcePaths[key.Trim()] = prefix;
            }

        IReadOnlyList<string> rootSections = GpuDriverPackageResolver.ResolveActiveInfSections(
            allSections,
            primaryInfSection,
            primaryInfSectionExt,
            packageName);
        IReadOnlyList<string> sections = GpuDriverPackageResolver.ExpandSectionsWithLocalNeeds(
            doc,
            rootSections,
            packageName,
            primaryInfSectionExt);
        foreach (string section in sections)
        {
            IReadOnlyList<string[]> copyRows = doc.ReadKeyValueSection(section)
                .Where(row => row.Key.Equals("CopyFiles", StringComparison.OrdinalIgnoreCase))
                .Select(row => row.Fields)
                .ToArray();
            foreach (string group in copyRows.SelectMany(fields => fields).Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                string[] destination = destinations.TryGetValue(group.TrimStart('@'), out var d) ? d :
                    destinations.TryGetValue("DefaultDestDir", out var dd) ? dd : Array.Empty<string>();
                if (!TryMapDestination(destination, out string targetDir)) continue;
                IReadOnlyList<string[]> rows = group.StartsWith("@", StringComparison.Ordinal)
                    ? new[] { new[] { group } }
                    : doc.ReadListSection(group);
                foreach (string[] row in rows)
                {
                    if (row.Length == 0) continue;
                    string target = row[0].Trim().TrimStart('@').Replace('/', '\\');
                    string source = row.Length > 1 && !string.IsNullOrWhiteSpace(row[1]) ? row[1].Trim() : target;
                    source = source.TrimStart('@').Replace('/', '\\');
                    if (!source.Contains('\\') && sourcePaths.TryGetValue(source, out string sourcePrefix))
                        source = $"{sourcePrefix}\\{source}";
                    target = Path.GetFileName(target);
                    if (target.Length == 0 || source.Length == 0) continue;
                    rules.Add(new GpuFilePromotionRule(source, target, targetDir, GpuFilePromotionMode.PreserveExisting,
                        new[] { packageName }, RequirePreferredPackage: true));
                }
            }
        }
    }

    private static bool TryMapDestination(string[] fields, out string targetDir)
    {
        targetDir = string.Empty;
        if (fields.Length == 0 || !int.TryParse(fields[0], out int dirId)) return false;
        string subdir = fields.Length > 1 ? fields[1].Trim().Replace('/', '\\').Trim('\\') : string.Empty;
        if (dirId == 11) targetDir = string.IsNullOrEmpty(subdir) ? "System32" : $"System32\\{subdir}";
        else if (dirId == 16425) targetDir = string.IsNullOrEmpty(subdir) ? "SysWOW64" : $"SysWOW64\\{subdir}";
        else if (dirId == 10 && (subdir.StartsWith("SysWOW64", StringComparison.OrdinalIgnoreCase) || subdir.StartsWith("SyChpe32", StringComparison.OrdinalIgnoreCase))) targetDir = subdir;
        else return false;
        return true;
    }

    private static IReadOnlyList<GpuFilePromotionRule> GetQualcommPromotions(GpuDriverPackagePlan packagePlan)
    {
        const string s32 = "System32";
        const string sw64 = "SysWOW64";
        const string sc32 = "SyChpe32";
        IReadOnlyList<string> primary = packagePlan.PrimaryPackageNames;
        GpuFilePromotionRule Vendor(string source, string target, string directory) =>
            new(source, target, directory, GpuFilePromotionMode.Overwrite, primary, RequirePreferredPackage: true, AllowAbsentInPackage: true);
        GpuFilePromotionRule Shared(string source, string target) =>
            new(source, target, s32, GpuFilePromotionMode.WhenNewer, primary, RequirePreferredPackage: true, AllowAbsentInPackage: true);

        // The INF keeps native graphics UMDs and board data in DIRID 13. Only DIRID 11 and the
        // two x86 destinations below need links outside the selected display package.
        var baseline = new List<GpuFilePromotionRule>
        {
            Shared("OpenCL.dll", "OpenCL.dll"),
            Vendor("qcdxkmsuc8380.mbn", "qcdxkmsuc8380.mbn", s32),
            Vendor("qcdxkmsucpurwa.mbn", "qcdxkmsucpurwa.mbn", s32),
            Vendor("qchdcpumd8380.dll", "qchdcpumd8380.dll", s32),
            Shared("vulkan-1.dll", "vulkan-1.dll"),
            Shared("vulkan-1.dll", "vulkan-1-999-0-0-0.dll"),
            Shared("vulkaninfo.exe", "vulkaninfo.exe"),
            Shared("vulkaninfo.exe", "vulkaninfo-1-999-0-0-0.exe"),

            Vendor("qcdx11x86um.dll", "qcdx11x86um.dll", sw64),
            Vendor("qcdx12x86um.dll", "qcdx12x86um.dll", sw64),
            Vendor("qcdxdmlx86.dll", "qcdxdmlx86.dll", sw64),
            Vendor("qcdxsdx86.dll", "qcdxsdx86.dll", sw64),
            Vendor("qcegpx86.dll", "qcegpx86.dll", sw64),
            Vendor("qcgpux86compilercore.DLL", "qcgpux86compilercore.DLL", sw64),
            Vendor("qcvidencx86um.DLL", "qcvidencum.DLL", sw64),

            Vendor("qcdx11chpeum.dll", "qcdx11x86um.dll", sc32),
            Vendor("qcdx12chpeum.dll", "qcdx12x86um.dll", sc32),
            Vendor("qcdxdmlchpe.dll", "qcdxdmlx86.dll", sc32),
            Vendor("qcdxsdchpe.dll", "qcdxsdx86.dll", sc32),
            Vendor("qcegpchpe.dll", "qcegpx86.dll", sc32),
            Vendor("qcgpuchpecompilercore.dll", "qcgpux86compilercore.DLL", sc32)
        };
        AddInfSupplements(baseline, ReadInfCopyFilePromotions(packagePlan).Select(rule => rule with
        {
            Mode = rule.TargetSubDir.Equals(s32, StringComparison.OrdinalIgnoreCase)
                ? GpuFilePromotionMode.WhenNewer : GpuFilePromotionMode.Overwrite,
            PreferredPackageNames = rule.PreferredPackageNames ?? primary,
            RequirePreferredPackage = true,
            AllowAbsentInPackage = true
        }));
        return baseline;
    }

    private static void AddInfSupplements(List<GpuFilePromotionRule> baseline, IEnumerable<GpuFilePromotionRule> supplements)
    {
        var keys = baseline.Select(r => $"{r.TargetSubDir}|{r.TargetName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (GpuFilePromotionRule rule in supplements)
            if (keys.Add($"{rule.TargetSubDir}|{rule.TargetName}")) baseline.Add(rule);
    }

    internal static GpuNvidiaServiceSpec? ReadNvidiaServiceSpec(GpuDriverPackagePlan packagePlan)
    {
        using RegistryKey hostBaseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? hostServiceKey = hostBaseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
        if (hostServiceKey == null) return null;

        string packageDirectory = Path.Combine(packagePlan.HostFileRepository, packagePlan.PrimaryPackageName);
        string[] driverFiles = new DirectoryInfo(packageDirectory)
            .GetFiles("nvlddmkm.sys", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = true
            })
            .Select(f => f.FullName)
            .ToArray();
        if (driverFiles.Length != 1)
            throw new InvalidOperationException(
                $"The selected NVIDIA package must contain exactly one nvlddmkm.sys. Found {driverFiles.Length}: {packageDirectory}");

        string relativeDriverPath = Path.GetRelativePath(packagePlan.HostFileRepository, driverFiles[0]);
        if (relativeDriverPath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativeDriverPath))
            throw new InvalidOperationException($"The selected NVIDIA kernel driver is outside FileRepository: {driverFiles[0]}");

        var values = new List<GpuRegistryValueSpec>();
        foreach (string valueName in new[] { "Type", "Start", "ErrorControl", "Group" })
        {
            object? value = hostServiceKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null)
                throw new InvalidOperationException($"The host nvlddmkm service is missing the required value {valueName}.");
            values.Add(ToSpec(valueName, value, hostServiceKey.GetValueKind(valueName)));
        }

        string guestImagePath = $@"\SystemRoot\System32\HostDriverStore\FileRepository\{relativeDriverPath}";
        values.Add(new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: guestImagePath));
        var subkeys = new List<GpuNvidiaServiceSubkeySpec>();
        foreach (string relativePath in new[] { "NGXCore", @"Global\DRS", @"Parameters\Global\DRS", @"Parameters\NGXCore" })
        {
            using RegistryKey? source = hostServiceKey.OpenSubKey(relativePath, writable: false);
            if (source == null) continue;
            var subkeyValues = new List<GpuRegistryValueSpec>();
            foreach (string name in source.GetValueNames())
            {
                object? raw = source.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                RegistryValueKind kind;
                try { kind = source.GetValueKind(name); } catch { continue; }
                if (raw is string text && IsNvidiaPathValue(name, text))
                {
                    if (!TryRebaseNvidiaServicePath(text, packagePlan, out string guestPath))
                    {
                        Tools.CoreDiagnostics.Report("NvidiaServicePathSkipped", details: $"{relativePath}:{name}");
                        continue;
                    }
                    raw = guestPath;
                    kind = RegistryValueKind.String;
                }
                subkeyValues.Add(ToSpec(name, raw!, kind));
            }
            if (subkeyValues.Count > 0) subkeys.Add(new GpuNvidiaServiceSubkeySpec(relativePath, subkeyValues));
        }
        return new GpuNvidiaServiceSpec(values, subkeys);
    }

    private static bool IsNvidiaPathValue(string name, string value) =>
        name.EndsWith("Path", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("InstalledDisplayServers", StringComparison.OrdinalIgnoreCase) ||
        value.Contains(@"\DriverStore\FileRepository\", StringComparison.OrdinalIgnoreCase) ||
        Regex.IsMatch(value, @"[A-Za-z]:\\|\\SystemRoot\\|%SystemRoot%|%13%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool TryRebaseNvidiaServicePath(string raw, GpuDriverPackagePlan plan, out string guestPath)
    {
        guestPath = string.Empty;
        string normalized = raw.Trim().Trim('"').Replace('/', '\\');
        int marker = normalized.IndexOf("FileRepository\\", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            string tail = normalized[(marker + "FileRepository\\".Length)..].TrimEnd('\\');
            if (string.IsNullOrWhiteSpace(tail))
                return false;
            string synth = $@"C:\Windows\System32\DriverStore\FileRepository\{tail}";
            if (GpuWindowsHostCollector.TryResolveVerifiedPackageDirectory(synth, plan, out guestPath))
                return true;
            if (GpuWindowsHostCollector.TryResolveVerifiedPackageFile(synth, plan, requirePeBinary: false, out VerifiedPackageFile file))
            {
                guestPath = file.GuestRuntimePath;
                return true;
            }
            return false;
        }

        int dirId13 = normalized.IndexOf("%13%", StringComparison.OrdinalIgnoreCase);
        if (dirId13 >= 0)
        {
            string suffix = normalized[(dirId13 + 4)..].Trim('\\');
            string synthDir = string.IsNullOrEmpty(suffix)
                ? $@"C:\Windows\System32\DriverStore\FileRepository\{plan.PrimaryPackageName}"
                : $@"C:\Windows\System32\DriverStore\FileRepository\{plan.PrimaryPackageName}\{suffix}";
            if (GpuWindowsHostCollector.TryResolveVerifiedPackageDirectory(synthDir, plan, out guestPath))
                return true;
            if (!string.IsNullOrEmpty(suffix) &&
                GpuWindowsHostCollector.TryResolvePackageRelativeFile(plan.PrimaryPackageName, suffix, plan, requirePeBinary: false, out VerifiedPackageFile relFile))
            {
                guestPath = relFile.GuestRuntimePath;
                return true;
            }
            return false;
        }

        return false;
    }

    internal static GpuIntelRuntimeSpec? ReadIntelRuntimeSpec(GpuDriverPackagePlan packagePlan)
    {
        if (string.IsNullOrWhiteSpace(packagePlan.DisplayClassSubKeyName))
            throw new InvalidOperationException("Unable to map the selected Intel GPU-PV instance to its display-class registry key.");

        using RegistryKey hostBaseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? hostAdapterKey = hostBaseKey.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Control\Class\{DisplayClassGuid}\{packagePlan.DisplayClassSubKeyName}");
        if (hostAdapterKey == null)
            throw new InvalidOperationException("The selected Intel display-class registry key does not exist.");

        var runtimeValues = new List<GpuRegistryValueSpec>();
        foreach (string valueName in IntelGpuRuntimeRegistryValueNames)
        {
            object? value = hostAdapterKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) continue;

            RegistryValueKind valueKind;
            try { valueKind = hostAdapterKey.GetValueKind(valueName); }
            catch { continue; }

            if (TryVerifyIntelRuntimeValue(valueName, value, valueKind, packagePlan, out GpuRegistryValueSpec? verifiedSpec) &&
                verifiedSpec != null)
            {
                runtimeValues.Add(verifiedSpec);
            }
        }

        if (runtimeValues.Count == 0)
            throw new InvalidOperationException("The selected Intel driver does not expose GPU runtime registry values.");

        string? levelZero = runtimeValues
            .FirstOrDefault(item => item.Name.Equals("LevelZeroDriverPath", StringComparison.OrdinalIgnoreCase))
            ?.StringValue;
        return new GpuIntelRuntimeSpec(packagePlan.DisplayClassSubKeyName, runtimeValues, levelZero);
    }

    private static bool TryVerifyIntelRuntimeValue(
        string valueName,
        object rawValue,
        RegistryValueKind valueKind,
        GpuDriverPackagePlan packagePlan,
        out GpuRegistryValueSpec? verifiedSpec)
    {
        verifiedSpec = null;

        // 1. Scalar DWORD capability flags.
        if (valueName is "OpenGLFlags" or "OpenGLFlagsWow" or "OpenGLInstalled" or "OpenGLVersion" or "OpenGLVersionWow")
        {
            if (valueKind == RegistryValueKind.DWord && rawValue is int dwordVal)
            {
                verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.DWord), DwordValue: dwordVal);
                return true;
            }
            return false;
        }

        // 2. Package directory paths (must resolve to a non-reparse directory inside the selected Intel package set).
        if (valueName is "IntelGfxDrvInstallPath" or "DriverStorePathForComputeRuntime" or
            "DriverStorePathForMediaSDK" or "DriverStorePathForVPL" or "DriverStorePathForMDF")
        {
            if (rawValue is string dirText &&
                GpuWindowsHostCollector.TryResolveVerifiedPackageDirectory(dirText, packagePlan, out string guestDir))
            {
                verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.String), StringValue: guestDir);
                return true;
            }
            return false;
        }

        // 3. Package file paths (DLLs or Vulkan JSON manifests; verify PE architecture on DLLs and manifest validity on JSONs).
        bool isWow = valueName.EndsWith("Wow", StringComparison.OrdinalIgnoreCase) ||
                     valueName.EndsWith("32", StringComparison.OrdinalIgnoreCase);
        bool isVulkanJson = valueName.StartsWith("VulkanDriverName", StringComparison.OrdinalIgnoreCase);

        bool TryVerifySingleFileEntry(string entry, out string guestFilePath)
        {
            guestFilePath = string.Empty;
            string trimmedEntry = entry.Trim().Trim('"');
            if (trimmedEntry.Length == 0)
                return false;

            bool isBareFileName = !trimmedEntry.Contains('\\') && !trimmedEntry.Contains('/') && !trimmedEntry.Contains(':');
            if (isVulkanJson)
            {
                bool foundJson = GpuWindowsHostCollector.TryResolveVerifiedPackageFile(trimmedEntry, packagePlan, requirePeBinary: false, out VerifiedPackageFile jsonFile) ||
                    (isBareFileName && (GpuWindowsHostCollector.TryResolvePackageRelativeFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: false, out jsonFile) ||
                                        GpuWindowsHostCollector.TryFindPackageFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: false, out jsonFile)));
                if (!foundJson ||
                    !GpuWindowsHostCollector.TryInspectVulkanJsonManifest(jsonFile, packagePlan, out bool isIcd, out _, out PeBinaryArchitecture vkArch) ||
                    !isIcd)
                {
                    return false;
                }
                if (isWow && !PeArchitectureInspector.IsX86Compatible(vkArch)) return false;
                if (!isWow && PeArchitectureInspector.IsX86Compatible(vkArch)) return false;
                guestFilePath = jsonFile.GuestRuntimePath;
                return true;
            }

            bool foundPe = GpuWindowsHostCollector.TryResolveVerifiedPackageFile(trimmedEntry, packagePlan, requirePeBinary: true, out VerifiedPackageFile peFile) ||
                (isBareFileName && (GpuWindowsHostCollector.TryResolvePackageRelativeFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: true, out peFile) ||
                                    GpuWindowsHostCollector.TryFindPackageFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: true, out peFile)));
            if (!foundPe)
                return false;
            if (isWow && !PeArchitectureInspector.IsX86Compatible(peFile.Architecture)) return false;
            if (!isWow && PeArchitectureInspector.IsX86Compatible(peFile.Architecture)) return false;
            guestFilePath = peFile.GuestRuntimePath;
            return true;
        }

        if (rawValue is string singlePath)
        {
            if (!TryVerifySingleFileEntry(singlePath, out string verifiedPath))
                return false;
            verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.String), StringValue: verifiedPath);
            return true;
        }

        if (rawValue is string[] multiPaths && multiPaths.Length > 0)
        {
            var verifiedList = new List<string>(multiPaths.Length);
            bool hasVerifiedRealEntry = false;
            foreach (string item in multiPaths)
            {
                if (string.IsNullOrWhiteSpace(item) || item.Trim() is "<>" or "< >")
                {
                    verifiedList.Add(item);
                    continue;
                }
                if (!TryVerifySingleFileEntry(item, out string verifiedPath))
                    return false;
                verifiedList.Add(verifiedPath);
                hasVerifiedRealEntry = true;
            }
            if (!hasVerifiedRealEntry)
                return false;
            verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.MultiString), MultiStringValue: verifiedList.ToArray());
            return true;
        }

        return false;
    }

    internal static IReadOnlyList<GpuProgramFolderSpec> CollectVendorProgramFolders(IEnumerable<GpuDriverVendor> vendors)
    {
        (string HostRoot, string GuestRootName)[] roots =
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData")
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var specs = new List<GpuProgramFolderSpec>();

        foreach (GpuDriverVendor vendor in vendors.Distinct())
        {
            string[] names = vendor switch
            {
                GpuDriverVendor.Nvidia => new[] { "NVIDIA Corporation", "NVIDIA" },
                GpuDriverVendor.Amd => new[] { "AMD", "ATI Technologies" },
                GpuDriverVendor.Intel => new[] { "Intel", "Intel Corporation" },
                GpuDriverVendor.Qualcomm => new[] { "Qualcomm", "Qualcomm Incorporated" },
                _ => Array.Empty<string>()
            };

            foreach (var (hostRoot, guestRootName) in roots)
            {
                if (string.IsNullOrWhiteSpace(hostRoot)) continue;
                foreach (string name in names)
                {
                    string candidate = Path.Combine(hostRoot, name);
                    if (!Directory.Exists(candidate)) continue;
                    var dirInfo = new DirectoryInfo(candidate);
                    if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (!seen.Add(candidate)) continue;
                    string guestRelativePath = Path.Combine(guestRootName, name);
                    specs.Add(new GpuProgramFolderSpec(candidate, guestRelativePath));
                }
            }
        }

        return specs;
    }

    internal static object RewriteDriverStoreRegistryValue(object value)
    {
        static string Rewrite(string text) => Regex.Replace(
            text,
            @"(?i)([\\/])System32([\\/])DriverStore([\\/])",
            "$1System32$2HostDriverStore$3");

        return value switch
        {
            string text => Rewrite(text),
            string[] texts => texts.Select(Rewrite).ToArray(),
            _ => value
        };
    }

    private static GpuRegistryValueSpec ToSpec(string name, object value, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.ExpandString => new(name, nameof(RegistryValueKind.ExpandString), StringValue: Convert.ToString(value)),
        RegistryValueKind.MultiString => new(name, nameof(RegistryValueKind.MultiString), MultiStringValue: value as string[] ?? Array.Empty<string>()),
        RegistryValueKind.DWord => new(name, nameof(RegistryValueKind.DWord), DwordValue: Convert.ToInt32(value)),
        RegistryValueKind.Binary => new(name, nameof(RegistryValueKind.Binary), BinaryValue: value as byte[] ?? Array.Empty<byte>()),
        _ => new(name, nameof(RegistryValueKind.String), StringValue: Convert.ToString(value))
    };
}
