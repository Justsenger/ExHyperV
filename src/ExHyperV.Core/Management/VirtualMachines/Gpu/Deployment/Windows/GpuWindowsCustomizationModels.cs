using System.IO;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

internal enum GuestWindowsArchitecture
{
    X64,
    Arm64
}

internal enum GpuRegistryView
{
    Native64,
    Wow64X86
}

internal enum PeBinaryArchitecture : ushort
{
    Unknown = 0,
    X86 = 0x014C,
    X64 = 0x8664,
    Arm64 = 0xAA64,
    Arm64Ec = 0xA641
}

internal enum GpuFilePresencePolicy
{
    Optional,
    RequiredInSelectedPackage
}

internal sealed record GuestWindowsCapabilities(
    GuestWindowsArchitecture NativeArchitecture,
    bool HasSysWow64,
    bool HasSyChpe32,
    bool HasProgramData)
{
    internal static GuestWindowsCapabilities Inspect(GuestVolumeFiles volume)
    {
        string windowsDir = Path.Combine(volume.Root, "Windows");
        string system32Dir = Path.Combine(windowsDir, "System32");
        using (volume.PinDirectory(system32Dir))
        {
            // Verify System32 is inside the guest volume without reparse points.
        }

        GuestWindowsArchitecture nativeArch = GuestWindowsArchitecture.X64;
        foreach (string probeName in new[] { "kernel32.dll", "ntdll.dll", "ntoskrnl.exe" })
        {
            string probePath = Path.Combine(system32Dir, probeName);
            if (!File.Exists(probePath)) continue;
            try
            {
                // Inbox Windows System32 files (kernel32.dll, ntdll.dll) are hardlinked to WinSxS (Links >= 2);
                // open read-only while still pinning parent directories and rejecting reparse points or volume escapes.
                using var handle = volume.OpenReadOnlyInboxFile(probePath);
                PeBinaryArchitecture machine = PeArchitectureInspector.ReadMachine(handle);
                if (machine is PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec)
                {
                    nativeArch = GuestWindowsArchitecture.Arm64;
                    break;
                }

                if (machine == PeBinaryArchitecture.X64)
                {
                    nativeArch = GuestWindowsArchitecture.X64;
                    break;
                }
            }
            catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
            {
                // Keep probing next inbox binary.
            }
        }

        bool hasSysWow64 = HasVerifiedDirectory(volume, Path.Combine(windowsDir, "SysWOW64"));
        bool hasSyChpe32 = HasVerifiedDirectory(volume, Path.Combine(windowsDir, "SyChpe32"));
        bool hasProgramData = HasVerifiedDirectory(volume, Path.Combine(volume.Root, "ProgramData"));

        return new GuestWindowsCapabilities(nativeArch, hasSysWow64, hasSyChpe32, hasProgramData);
    }

    private static bool HasVerifiedDirectory(GuestVolumeFiles volume, string fullPath)
    {
        if (!Directory.Exists(fullPath))
            return false;

        using (volume.PinDirectory(fullPath, create: false))
        {
            return true;
        }
    }

    internal bool SupportsTargetSubDir(string targetSubDir)
    {
        if (targetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) ||
            targetSubDir.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
        {
            return HasSysWow64;
        }

        if (targetSubDir.Equals("SyChpe32", StringComparison.OrdinalIgnoreCase) ||
            targetSubDir.StartsWith(@"SyChpe32\", StringComparison.OrdinalIgnoreCase))
        {
            return NativeArchitecture == GuestWindowsArchitecture.Arm64 && HasSyChpe32;
        }

        if (targetSubDir.StartsWith(@"System32\lxss", StringComparison.OrdinalIgnoreCase))
        {
            return NativeArchitecture == GuestWindowsArchitecture.X64;
        }

        return true;
    }

    internal bool SupportsRegistryView(GpuRegistryView view) => view switch
    {
        GpuRegistryView.Native64 => true,
        GpuRegistryView.Wow64X86 => HasSysWow64,
        _ => false
    };

    internal bool MatchesTargetSubDirBinaryArchitecture(string targetSubDir, string filePath)
    {
        if (!PeArchitectureInspector.RequiresPeArchitectureCheck(filePath))
            return true;

        PeBinaryArchitecture arch;
        try
        {
            arch = PeArchitectureInspector.ReadMachine(filePath);
        }
        catch
        {
            return false;
        }

        if (arch == PeBinaryArchitecture.Unknown)
            return false;

        string normSubDir = targetSubDir.Trim().Replace('/', '\\').Trim('\\');
        if (normSubDir.StartsWith(@"System32\lxss", StringComparison.OrdinalIgnoreCase))
            return true;

        if (normSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) ||
            normSubDir.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
        {
            return arch == PeBinaryArchitecture.X86;
        }

        if (normSubDir.Equals("SyChpe32", StringComparison.OrdinalIgnoreCase) ||
            normSubDir.StartsWith(@"SyChpe32\", StringComparison.OrdinalIgnoreCase))
        {
            return arch is PeBinaryArchitecture.X86 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64;
        }

        return NativeArchitecture switch
        {
            GuestWindowsArchitecture.X64 => arch == PeBinaryArchitecture.X64,
            GuestWindowsArchitecture.Arm64 => arch is PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.X64,
            _ => false
        };
    }
}

internal static class PeArchitectureInspector
{
    internal static bool RequiresPeArchitectureCheck(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".sys", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".drv", StringComparison.OrdinalIgnoreCase);
    }

    internal static PeBinaryArchitecture ReadMachine(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadMachineFromStream(stream);
    }

    internal static PeBinaryArchitecture ReadMachine(SafeFileHandle fileHandle)
    {
        using var stream = new FileStream(fileHandle, FileAccess.Read, bufferSize: 256, isAsync: false);
        return ReadMachineFromStream(stream);
    }

    private static PeBinaryArchitecture ReadMachineFromStream(FileStream stream)
    {
        if (stream.Length < 64)
            return PeBinaryArchitecture.Unknown;

        Span<byte> dos = stackalloc byte[64];
        stream.ReadExactly(dos);
        if (dos[0] != (byte)'M' || dos[1] != (byte)'Z')
            return PeBinaryArchitecture.Unknown;

        int peOffset = BitConverter.ToInt32(dos.Slice(60, 4));
        if (peOffset < 0 || peOffset > stream.Length - 6)
            return PeBinaryArchitecture.Unknown;

        stream.Position = peOffset;
        Span<byte> pe = stackalloc byte[6];
        stream.ReadExactly(pe);
        if (pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0)
            return PeBinaryArchitecture.Unknown;

        ushort machine = BitConverter.ToUInt16(pe.Slice(4, 2));
        return machine switch
        {
            (ushort)PeBinaryArchitecture.X86 => PeBinaryArchitecture.X86,
            (ushort)PeBinaryArchitecture.X64 => PeBinaryArchitecture.X64,
            (ushort)PeBinaryArchitecture.Arm64 => PeBinaryArchitecture.Arm64,
            (ushort)PeBinaryArchitecture.Arm64Ec => PeBinaryArchitecture.Arm64Ec,
            _ => PeBinaryArchitecture.Unknown
        };
    }

    internal static bool MatchesRegistryView(
        PeBinaryArchitecture binaryArch,
        GuestWindowsArchitecture guestArch,
        GpuRegistryView view)
    {
        return view switch
        {
            GpuRegistryView.Wow64X86 => binaryArch == PeBinaryArchitecture.X86,
            GpuRegistryView.Native64 => guestArch switch
            {
                GuestWindowsArchitecture.X64 => binaryArch == PeBinaryArchitecture.X64,
                GuestWindowsArchitecture.Arm64 => binaryArch is PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.X64,
                _ => false
            },
            _ => false
        };
    }
}

internal sealed class GpuMftRegistrationSpec
{
    private readonly byte[]? _attributes;
    private readonly byte[]? _inputTypes;
    private readonly byte[]? _outputTypes;
    private readonly string[] _categoryGuids;

    internal GpuMftRegistrationSpec(
        GpuRegistryView view,
        string clsid,
        string friendlyName,
        string packageName,
        string packageRelativeDllPath,
        string guestDllPath,
        PeBinaryArchitecture binaryArchitecture,
        string? threadingModel,
        int? mftFlags,
        byte[]? attributes,
        byte[]? inputTypes,
        byte[]? outputTypes,
        IEnumerable<string> categoryGuids,
        bool isEncoder,
        bool isDecoder)
    {
        View = view;
        Clsid = clsid;
        FriendlyName = friendlyName;
        PackageName = packageName;
        PackageRelativeDllPath = packageRelativeDllPath;
        GuestDllPath = guestDllPath;
        BinaryArchitecture = binaryArchitecture;
        ThreadingModel = threadingModel;
        MftFlags = mftFlags;
        _attributes = attributes?.ToArray();
        _inputTypes = inputTypes?.ToArray();
        _outputTypes = outputTypes?.ToArray();
        _categoryGuids = categoryGuids.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        IsEncoder = isEncoder;
        IsDecoder = isDecoder;
    }

    internal GpuRegistryView View { get; }
    internal string Clsid { get; }
    internal string FriendlyName { get; }
    internal string PackageName { get; }
    internal string PackageRelativeDllPath { get; }
    internal string GuestDllPath { get; }
    internal PeBinaryArchitecture BinaryArchitecture { get; }
    internal string? ThreadingModel { get; }
    internal int? MftFlags { get; }
    internal byte[]? Attributes => _attributes?.ToArray();
    internal byte[]? InputTypes => _inputTypes?.ToArray();
    internal byte[]? OutputTypes => _outputTypes?.ToArray();
    internal IReadOnlyList<string> CategoryGuids => _categoryGuids;
    internal bool IsEncoder { get; }
    internal bool IsDecoder { get; }
}

internal sealed record GpuVulkanManifestSpec(
    GpuRegistryView View,
    string PackageName,
    string PackageRelativeJsonPath,
    string GuestJsonPath,
    PeBinaryArchitecture BinaryArchitecture,
    bool IsDriverIcd,
    bool IsImplicitLayer);

internal sealed record GpuOpenClIcdSpec(
    GpuRegistryView View,
    string PackageName,
    string PackageRelativeDllPath,
    string GuestDllPath,
    PeBinaryArchitecture BinaryArchitecture);

internal sealed record GpuNvidiaNgxSpec(
    string PrimaryPackageName,
    string GuestPackagePath,
    IReadOnlyList<string> VerifiedHostDllNames);

internal sealed record GpuNvidiaDrsSpec(
    string PrimaryPackageName,
    string GoldPath,
    string DrsDataPath);

internal sealed record GpuIntelMdfSpec(
    GpuRegistryView View,
    string PrimaryPackageName,
    string GuestPackagePath,
    PeBinaryArchitecture BinaryArchitecture);

internal sealed record GpuWindowsHostSnapshot(
    IReadOnlyList<GpuFilePromotionRule> RegistryFileRules,
    GpuNvidiaServiceSpec? NvidiaServiceSpec,
    GpuIntelRuntimeSpec? IntelRuntimeSpec,
    IReadOnlyList<GpuMftRegistrationSpec> MftSpecs,
    IReadOnlyList<GpuVulkanManifestSpec> VulkanSpecs,
    IReadOnlyList<GpuOpenClIcdSpec> OpenClSpecs,
    IReadOnlySet<string>? DisabledKhronosKeys = null)
{
    internal static GpuWindowsHostSnapshot Empty { get; } = new(
        Array.Empty<GpuFilePromotionRule>(),
        NvidiaServiceSpec: null,
        IntelRuntimeSpec: null,
        Array.Empty<GpuMftRegistrationSpec>(),
        Array.Empty<GpuVulkanManifestSpec>(),
        Array.Empty<GpuOpenClIcdSpec>(),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase));
}

internal sealed record GpuWindowsVendorPlan(
    GpuDriverPackagePlan PackagePlan,
    IReadOnlyList<GpuFilePromotionRule> RegistryFileRules,
    IReadOnlyList<GpuFilePromotionRule> VendorFileRules,
    GpuNvidiaServiceSpec? NvidiaServiceSpec,
    GpuIntelRuntimeSpec? IntelRuntimeSpec,
    IReadOnlyList<GpuMftRegistrationSpec> MftSpecs,
    IReadOnlyList<GpuVulkanManifestSpec> VulkanSpecs,
    IReadOnlyList<GpuOpenClIcdSpec> OpenClSpecs,
    GpuNvidiaNgxSpec? NvidiaNgxSpec,
    GpuNvidiaDrsSpec? NvidiaDrsSpec,
    IReadOnlyList<GpuIntelMdfSpec>? IntelMdfSpecs = null);

internal sealed record GpuBoundFilePromotion(
    GpuDriverPackagePlan PackagePlan,
    GpuFilePromotionRule Rule);

internal sealed record GpuWindowsMergedPlan(
    GuestWindowsCapabilities GuestCapabilities,
    IReadOnlyList<GpuBoundFilePromotion> FilePromotions,
    GpuNvidiaServiceSpec? NvidiaServiceSpec,
    IReadOnlyList<GpuIntelRuntimeSpec> IntelRuntimeSpecs,
    IReadOnlyList<GpuMftRegistrationSpec> MftSpecs,
    IReadOnlyList<GpuVulkanManifestSpec> VulkanSpecs,
    IReadOnlyList<GpuOpenClIcdSpec> OpenClSpecs,
    GpuNvidiaNgxSpec? NvidiaNgxSpec,
    GpuNvidiaDrsSpec? NvidiaDrsSpec,
    IReadOnlyList<GpuIntelMdfSpec>? IntelMdfSpecs = null);
