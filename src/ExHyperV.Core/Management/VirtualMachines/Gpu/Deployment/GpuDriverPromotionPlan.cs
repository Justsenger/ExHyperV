using System.IO;
using System.Text.RegularExpressions;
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
    bool AllowAbsentInPackage = false);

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

internal sealed record GpuNvidiaServiceSpec(IReadOnlyList<GpuRegistryValueSpec> Values);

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
                destination.Add(new GpuFilePromotionRule(sourceSearch, targetLinkName, targetSubDir, mode, preferredPackageNames));
            }
        }
    }

    internal static IReadOnlyList<GpuFilePromotionRule> GetVendorPromotions(GpuDriverPackagePlan packagePlan)
    {
        if (packagePlan.IsComputeAccelerator)
            return Array.Empty<GpuFilePromotionRule>();

        return packagePlan.Vendor switch
        {
            GpuDriverVendor.Nvidia => GetNvidiaPromotions(),
            GpuDriverVendor.Intel => GetIntelPromotions(),
            GpuDriverVendor.Amd => GetAmdPromotions(packagePlan),
            GpuDriverVendor.Qualcomm => GetQualcommPromotions(packagePlan),
            _ => Array.Empty<GpuFilePromotionRule>()
        };
    }

    private static IReadOnlyList<GpuFilePromotionRule> GetNvidiaPromotions()
    {
        const string s32 = "System32";
        const string sw64 = "SysWOW64";
        const string lxss = @"System32\lxss\lib";
        return
        [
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
            new("libnvidia-encode.so.1", "libnvidia-encode.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-encode.so.1", "libnvidia-encode.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-ml_loader.so", "libnvidia-ml.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-ngx.so.1", "libnvidia-ngx.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-opticalflow.so.1", "libnvidia-opticalflow.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-opticalflow.so.1", "libnvidia-opticalflow.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvoptix_loader.so.1", "libnvoptix.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvwgf2umx.so", "libnvwgf2umx.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-gpucomp.so", "libnvidia-gpucomp.so", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
            new("libnvidia-ptxjitcompiler.so.1", "libnvidia-ptxjitcompiler.so.1", lxss, GpuFilePromotionMode.WhenNewer, AllowAbsentInPackage: true),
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
        ];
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
        return
        [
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
        ];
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
        return
        [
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
        ];
    }

    internal static GpuNvidiaServiceSpec? ReadNvidiaServiceSpec(GpuDriverPackagePlan packagePlan)
    {
        using RegistryKey hostBaseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? hostServiceKey = hostBaseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
        if (hostServiceKey == null) return null;

        string packageDirectory = Path.Combine(packagePlan.HostFileRepository, packagePlan.PrimaryPackageName);
        string[] driverFiles = Directory.GetFiles(packageDirectory, "nvlddmkm.sys", SearchOption.AllDirectories);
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
        return new GpuNvidiaServiceSpec(values);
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
            if (isVulkanJson)
            {
                if (!GpuWindowsHostCollector.TryResolveVerifiedPackageFile(entry, packagePlan, requirePeBinary: false, out VerifiedPackageFile jsonFile) ||
                    !GpuWindowsHostCollector.TryInspectVulkanJsonManifest(jsonFile, packagePlan, out bool isIcd, out _, out PeBinaryArchitecture vkArch) ||
                    !isIcd)
                {
                    return false;
                }
                if (isWow && vkArch != PeBinaryArchitecture.X86) return false;
                if (!isWow && vkArch == PeBinaryArchitecture.X86) return false;
                guestFilePath = jsonFile.GuestRuntimePath;
                return true;
            }

            if (!GpuWindowsHostCollector.TryResolveVerifiedPackageFile(entry, packagePlan, requirePeBinary: true, out VerifiedPackageFile peFile))
                return false;
            if (isWow && peFile.Architecture != PeBinaryArchitecture.X86) return false;
            if (!isWow && peFile.Architecture == PeBinaryArchitecture.X86) return false;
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
            foreach (string item in multiPaths)
            {
                if (string.IsNullOrWhiteSpace(item)) continue;
                if (!TryVerifySingleFileEntry(item, out string verifiedPath))
                    return false;
                verifiedList.Add(verifiedPath);
            }
            if (verifiedList.Count == 0)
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
