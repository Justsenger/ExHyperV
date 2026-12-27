using System.IO;
using System.Reflection.PortableExecutable;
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
    Arm32 = 0x01C4, // IMAGE_FILE_MACHINE_ARMNT
    X64 = 0x8664,
    Arm64 = 0xAA64,
    Arm64Ec = 0xA641,
    Arm64X = 0xAA65,
    Chpe = 0x014D
}

internal sealed record GuestWindowsCapabilities(
    GuestWindowsArchitecture NativeArchitecture,
    bool HasSysWow64,
    bool HasSyChpe32,
    bool HasProgramData)
{
    internal bool HasSysArm32 { get; init; }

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
                if (machine is PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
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

        return new GuestWindowsCapabilities(nativeArch, hasSysWow64, hasSyChpe32, hasProgramData)
        {
            HasSysArm32 = nativeArch == GuestWindowsArchitecture.Arm64 && HasArm32Runtime(volume, windowsDir)
        };
    }

    // Older ARM64 images can run ARM32 code. A leftover directory alone does not prove support.
    private static bool HasArm32Runtime(GuestVolumeFiles volume, string windowsDir)
    {
        string path = Path.Combine(windowsDir, "SysArm32");
        if (!HasVerifiedDirectory(volume, path)) return false;
        foreach (string probe in new[] { "ntdll.dll", "kernel32.dll" })
        {
            string runtime = Path.Combine(path, probe);
            if (!File.Exists(runtime)) continue;
            try
            {
                using var handle = volume.OpenReadOnlyInboxFile(runtime);
                if (PeArchitectureInspector.ReadMachine(handle) == PeBinaryArchitecture.Arm32)
                    return true;
            }
            catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex) &&
                                       ex is IOException or UnauthorizedAccessException)
            {
                // Continue to the other inbox binary.
            }
        }
        return false;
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
        if (targetSubDir.Equals("SysArm32", StringComparison.OrdinalIgnoreCase))
            return NativeArchitecture == GuestWindowsArchitecture.Arm64 && HasSysArm32;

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
        string normSubDir = targetSubDir.Trim().Replace('/', '\\').Trim('\\');
        bool arm32 = normSubDir.Equals("SysArm32", StringComparison.OrdinalIgnoreCase);
        if (!PeArchitectureInspector.RequiresPeArchitectureCheck(filePath))
            return !arm32;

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

        if (arm32)
            return SupportsTargetSubDir(normSubDir) && arch == PeBinaryArchitecture.Arm32;
        if (normSubDir.StartsWith(@"System32\lxss", StringComparison.OrdinalIgnoreCase))
            return true;

        if (normSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) ||
            normSubDir.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
        {
            return PeArchitectureInspector.IsX86Compatible(arch);
        }

        if (normSubDir.Equals("SyChpe32", StringComparison.OrdinalIgnoreCase) ||
            normSubDir.StartsWith(@"SyChpe32\", StringComparison.OrdinalIgnoreCase))
        {
            return PeArchitectureInspector.IsX86Compatible(arch) ||
                   arch is PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64X;
        }

        if (arch == PeBinaryArchitecture.X86 && PeArchitectureInspector.IsPortableUserModeImage(filePath))
            return true;

        return NativeArchitecture switch
        {
            GuestWindowsArchitecture.X64 => arch == PeBinaryArchitecture.X64,
            GuestWindowsArchitecture.Arm64 => arch is PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X or PeBinaryArchitecture.X64,
            _ => false
        };
    }
}

internal static class PeArchitectureInspector
{
    internal static bool IsPortableUserModeImage(string filePath)
    {
        string extension = Path.GetExtension(filePath);
        if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var image = new PEReader(file);
            var headers = image.PEHeaders;
            var pe = headers.PEHeader;
            var clr = headers.CorHeader;
            if (pe == null || headers.CoffHeader.Machine != Machine.I386 || pe.Magic != PEMagic.PE32) return false;
            // A resource-only DLL has no native code to execute when Windows maps it as data.
            if (clr == null)
                return headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll) &&
                       pe.ResourceTableDirectory.Size > 0 && pe.AddressOfEntryPoint == 0 && pe.SizeOfCode == 0 &&
                       pe.ImportTableDirectory.Size == 0 && pe.ExportTableDirectory.Size == 0 &&
                       pe.ThreadLocalStorageTableDirectory.Size == 0 && pe.DelayImportTableDirectory.Size == 0 &&
                       headers.SectionHeaders.All(s => (s.SectionCharacteristics &
                           (SectionCharacteristics.ContainsCode | SectionCharacteristics.MemExecute)) == 0);
            // AnyCPU assemblies use the same I386/PE32 header as native 32-bit images.
            const CorFlags platformFlags = CorFlags.ILOnly | CorFlags.Requires32Bit | CorFlags.Prefers32Bit | CorFlags.NativeEntryPoint;
            return image.HasMetadata && (clr.Flags & platformFlags) == CorFlags.ILOnly &&
                   clr.ManagedNativeHeaderDirectory.Size == 0;
        }
        catch (BadImageFormatException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool IsX86Compatible(PeBinaryArchitecture arch) =>
        arch is PeBinaryArchitecture.X86 or PeBinaryArchitecture.Chpe;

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

    private readonly record struct PeSectionHeader(uint VirtualAddress, uint VirtualSize, uint RawSize, uint RawPointer);

    private static PeBinaryArchitecture ReadMachineFromStream(FileStream stream)
    {
        if (stream.Length < 64)
            return PeBinaryArchitecture.Unknown;

        byte[] dos = new byte[64];
        stream.ReadExactly(dos);
        if (dos[0] != (byte)'M' || dos[1] != (byte)'Z')
            return PeBinaryArchitecture.Unknown;

        int peOffset = BitConverter.ToInt32(dos, 60);
        if (peOffset < 0 || peOffset > stream.Length - 24)
            return PeBinaryArchitecture.Unknown;

        stream.Position = peOffset;
        byte[] pe = new byte[24];
        stream.ReadExactly(pe);
        if (pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0)
            return PeBinaryArchitecture.Unknown;

        ushort machine = BitConverter.ToUInt16(pe, 4);
        ushort sectionCount = BitConverter.ToUInt16(pe, 6);
        ushort optionalSize = BitConverter.ToUInt16(pe, 20);
        long optionalOffset = peOffset + 24L;
        if (optionalSize == 0)
            return ClassicMachine(machine);
        if (optionalSize < 2 || optionalOffset + optionalSize + sectionCount * 40L > stream.Length)
            return PeBinaryArchitecture.Unknown;

        byte[] optional = new byte[optionalSize];
        stream.Position = optionalOffset;
        stream.ReadExactly(optional);
        ushort magic = BitConverter.ToUInt16(optional, 0);
        if (magic != 0x20B && magic != 0x10B)
            return PeBinaryArchitecture.Unknown;

        int dataDirectoryOffset = magic == 0x20B ? 112 : 96;
        int imageBaseOffset = magic == 0x20B ? 24 : 28;
        if (optional.Length < imageBaseOffset + (magic == 0x20B ? 8 : 4))
            return PeBinaryArchitecture.Unknown;

        if (machine == (ushort)PeBinaryArchitecture.Arm32)
            return magic == 0x10B && optional.Length >= 96 && sectionCount > 0
                ? PeBinaryArchitecture.Arm32 : PeBinaryArchitecture.Unknown;

        ulong imageBase = magic == 0x20B
            ? BitConverter.ToUInt64(optional, imageBaseOffset)
            : BitConverter.ToUInt32(optional, imageBaseOffset);

        if (dataDirectoryOffset + 11 * 8 > optional.Length)
            return ClassicMachine(machine);

        uint loadConfigRva = BitConverter.ToUInt32(optional, dataDirectoryOffset + 10 * 8);
        uint loadConfigDirSize = BitConverter.ToUInt32(optional, dataDirectoryOffset + 10 * 8 + 4);
        if (loadConfigRva == 0 || loadConfigDirSize == 0)
            return ClassicMachine(machine);

        var sections = ReadSectionHeaders(stream, optionalOffset + optionalSize, sectionCount);
        if (!TryRvaToFileOffset(sections, stream.Length, loadConfigRva, out long loadConfigOffset, out long sectionRemaining))
            return PeBinaryArchitecture.Unknown;
        if (sectionRemaining < 4)
            return PeBinaryArchitecture.Unknown;

        Span<byte> sizeBuf = stackalloc byte[4];
        stream.Position = loadConfigOffset;
        stream.ReadExactly(sizeBuf);
        uint structSize = BitConverter.ToUInt32(sizeBuf);
        if (structSize < 4)
            return PeBinaryArchitecture.Unknown;

        long readableLong = Math.Min(Math.Min((long)loadConfigDirSize, (long)structSize), sectionRemaining);
        int readable = (int)Math.Min(readableLong, 0x4000L);
        byte[] config = new byte[readable];
        stream.Position = loadConfigOffset;
        stream.ReadExactly(config);

        ulong dynamicTableVa = 0;
        ushort dynamicTableSection = 0;
        uint dynamicTableOffset = 0;
        ulong chpeMetadataVa = 0;
        bool hasArm64XFixups = false;

        if (magic == 0x20B)
        {
            if (readable >= 0xC8) dynamicTableVa = BitConverter.ToUInt64(config, 0xC0);
            if (readable >= 0xD0) chpeMetadataVa = BitConverter.ToUInt64(config, 0xC8);
            if (readable >= 0xE4) dynamicTableOffset = BitConverter.ToUInt32(config, 0xE0);
            if (readable >= 0xE6) dynamicTableSection = BitConverter.ToUInt16(config, 0xE4);

            if (chpeMetadataVa != 0)
            {
                if (chpeMetadataVa < imageBase || chpeMetadataVa - imageBase > uint.MaxValue ||
                    !TryRvaToFileOffset(sections, stream.Length, (uint)(chpeMetadataVa - imageBase), out _, out _))
                    return PeBinaryArchitecture.Unknown;
            }

            if (machine == (ushort)PeBinaryArchitecture.Arm64 && (dynamicTableVa != 0 || dynamicTableSection != 0))
            {
                if (!TryInspectArm64XDynamicRelocations(
                        stream, sections, imageBase, dynamicTableVa, dynamicTableSection, dynamicTableOffset,
                        out hasArm64XFixups))
                    return PeBinaryArchitecture.Unknown;
            }
        }
        else
        {
            if (readable >= 0x80) chpeMetadataVa = BitConverter.ToUInt32(config, 0x7C);
            if (chpeMetadataVa != 0)
            {
                if (chpeMetadataVa < imageBase || chpeMetadataVa - imageBase > uint.MaxValue ||
                    !TryRvaToFileOffset(sections, stream.Length, (uint)(chpeMetadataVa - imageBase), out _, out _))
                    return PeBinaryArchitecture.Unknown;
            }
        }

        return Classify(machine, magic, dynamicTableVa, dynamicTableSection, hasArm64XFixups, chpeMetadataVa);
    }

    private static PeBinaryArchitecture Classify(
        ushort machine,
        ushort magic,
        ulong dynamicTableVa,
        ushort dynamicTableSection,
        bool hasArm64XFixups,
        ulong chpeMetadataVa)
    {
        if (machine == (ushort)PeBinaryArchitecture.Arm64 && magic == 0x20B)
        {
            bool hasLocator = dynamicTableVa != 0 || dynamicTableSection != 0;
            return hasLocator && hasArm64XFixups ? PeBinaryArchitecture.Arm64X : PeBinaryArchitecture.Arm64;
        }
        if (machine == (ushort)PeBinaryArchitecture.X86 && magic == 0x10B)
            return chpeMetadataVa != 0 ? PeBinaryArchitecture.Chpe : PeBinaryArchitecture.X86;
        return ClassicMachine(machine);
    }

    private static bool TryInspectArm64XDynamicRelocations(
        FileStream stream,
        PeSectionHeader[] sections,
        ulong imageBase,
        ulong dynamicTableVa,
        ushort dynamicTableSection,
        uint dynamicTableOffset,
        out bool hasArm64XFixups)
    {
        hasArm64XFixups = false;
        long tableFileOffset;
        long maxTableBytes;
        if (dynamicTableVa != 0)
        {
            if (dynamicTableVa < imageBase || dynamicTableVa - imageBase > uint.MaxValue)
                return false;
            if (!TryRvaToFileOffset(sections, stream.Length, (uint)(dynamicTableVa - imageBase), out tableFileOffset, out maxTableBytes))
                return false;
        }
        else if (dynamicTableSection != 0)
        {
            if (dynamicTableSection > sections.Length)
                return false;
            PeSectionHeader sec = sections[dynamicTableSection - 1];
            if (sec.RawPointer == 0 || dynamicTableOffset >= sec.RawSize)
                return false;
            tableFileOffset = (long)sec.RawPointer + dynamicTableOffset;
            maxTableBytes = Math.Min((long)sec.RawSize - dynamicTableOffset, stream.Length - tableFileOffset);
            if (tableFileOffset < 0 || maxTableBytes <= 0)
                return false;
        }
        else
        {
            return true;
        }

        if (maxTableBytes < 8)
            return false;

        Span<byte> headerBuf = stackalloc byte[8];
        stream.Position = tableFileOffset;
        stream.ReadExactly(headerBuf);
        uint version = BitConverter.ToUInt32(headerBuf[..4]);
        uint tableSize = BitConverter.ToUInt32(headerBuf[4..8]);
        if ((version != 1 && version != 2) || (long)tableSize > maxTableBytes - 8)
            return false;
        if (tableSize == 0)
            return true;

        byte[] payload = new byte[tableSize];
        stream.ReadExactly(payload);

        int pos = 0;
        const ulong ImageDynamicRelocationArm64X = 6;
        while (pos < payload.Length)
        {
            if (version == 1)
            {
                if (payload.Length - pos < 12) return false;
                ulong symbol = BitConverter.ToUInt64(payload, pos);
                uint baseRelocSize = BitConverter.ToUInt32(payload, pos + 8);
                long next = (long)pos + 12L + baseRelocSize;
                if (next > payload.Length) return false;
                if (symbol == ImageDynamicRelocationArm64X) hasArm64XFixups = true;
                pos = (int)next;
            }
            else
            {
                if (payload.Length - pos < 16) return false;
                uint recHeaderSize = BitConverter.ToUInt32(payload, pos);
                uint fixupInfoSize = BitConverter.ToUInt32(payload, pos + 4);
                ulong symbol = BitConverter.ToUInt64(payload, pos + 8);
                if (recHeaderSize < 16) return false;
                long next = (long)pos + recHeaderSize + fixupInfoSize;
                if (next > payload.Length) return false;
                if (symbol == ImageDynamicRelocationArm64X) hasArm64XFixups = true;
                pos = (int)next;
            }
        }
        return true;
    }

    private static PeSectionHeader[] ReadSectionHeaders(FileStream stream, long sectionTableOffset, ushort sectionCount)
    {
        var sections = new PeSectionHeader[sectionCount];
        byte[] buf = new byte[40];
        for (int i = 0; i < sectionCount; i++)
        {
            stream.Position = sectionTableOffset + i * 40L;
            stream.ReadExactly(buf);
            sections[i] = new PeSectionHeader(
                VirtualAddress: BitConverter.ToUInt32(buf, 12),
                VirtualSize: BitConverter.ToUInt32(buf, 8),
                RawSize: BitConverter.ToUInt32(buf, 16),
                RawPointer: BitConverter.ToUInt32(buf, 20));
        }
        return sections;
    }

    private static bool TryRvaToFileOffset(PeSectionHeader[] sections, long fileLength, uint rva, out long offset, out long sectionRemaining)
    {
        offset = 0;
        sectionRemaining = 0;
        foreach (PeSectionHeader sec in sections)
        {
            if (sec.RawPointer != 0 && rva >= sec.VirtualAddress && rva - sec.VirtualAddress < sec.RawSize)
            {
                long delta = rva - sec.VirtualAddress;
                offset = (long)sec.RawPointer + delta;
                if (offset >= 0 && offset < fileLength)
                {
                    sectionRemaining = Math.Min((long)sec.RawSize - delta, fileLength - offset);
                    return sectionRemaining > 0;
                }
            }
        }
        return false;
    }

    private static PeBinaryArchitecture ClassicMachine(ushort machine) => machine switch
        {
            (ushort)PeBinaryArchitecture.X86 => PeBinaryArchitecture.X86,
            (ushort)PeBinaryArchitecture.X64 => PeBinaryArchitecture.X64,
            (ushort)PeBinaryArchitecture.Arm64 => PeBinaryArchitecture.Arm64,
            (ushort)PeBinaryArchitecture.Arm64Ec => PeBinaryArchitecture.Arm64Ec,
            _ => PeBinaryArchitecture.Unknown
        };

    internal static bool MatchesRegistryView(
        PeBinaryArchitecture binaryArch,
        GuestWindowsArchitecture guestArch,
        GpuRegistryView view)
    {
        return view switch
        {
            GpuRegistryView.Wow64X86 => binaryArch is PeBinaryArchitecture.X86 or PeBinaryArchitecture.Chpe,
            GpuRegistryView.Native64 => guestArch switch
            {
                GuestWindowsArchitecture.X64 => binaryArch == PeBinaryArchitecture.X64,
                GuestWindowsArchitecture.Arm64 => binaryArch is PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X or PeBinaryArchitecture.X64,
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
    private readonly string[] _adapterClassCategoryGuids;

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
        bool isDecoder,
        IEnumerable<string>? adapterClassCategoryGuids = null)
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
        _adapterClassCategoryGuids = adapterClassCategoryGuids == null
            ? Array.Empty<string>()
            : adapterClassCategoryGuids
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(NormalizeCategoryGuid)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToArray();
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
    internal IReadOnlyList<string> AdapterClassCategoryGuids => _adapterClassCategoryGuids;
    internal bool HasAdapterClassCategory => _adapterClassCategoryGuids.Length > 0;
    internal bool IsEncoder { get; }
    internal bool IsDecoder { get; }

    internal bool HasAdapterClassCategoryFor(string categoryGuid)
    {
        if (_adapterClassCategoryGuids.Length == 0 || string.IsNullOrWhiteSpace(categoryGuid))
            return false;
        string normalized = NormalizeCategoryGuid(categoryGuid);
        return _adapterClassCategoryGuids.Contains(normalized, StringComparer.OrdinalIgnoreCase);
    }

    private static string NormalizeCategoryGuid(string value) =>
        Guid.TryParse(value.Trim(), out Guid g)
            ? g.ToString("B").ToUpperInvariant()
            : value.Trim();
}

internal sealed record GpuVulkanManifestSpec(
    GpuRegistryView View,
    string PackageName,
    string PackageRelativeJsonPath,
    string GuestJsonPath,
    PeBinaryArchitecture BinaryArchitecture,
    bool IsDriverIcd,
    bool IsImplicitLayer,
    bool IsVulkanSc = false,
    bool AdapterOnly = false);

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

internal sealed record GpuVgpuDriverMetadataSpec(
    GpuDriverVendor Vendor,
    string PrimaryPackageName,
    string DriverDate,
    byte[] DriverDateData,
    string DriverVersion,
    string? PartitionChannelGuid = null,
    string? HostInstanceId = null,
    string? DeviceDescription = null);

internal sealed record GpuIntelNpuRuntimeSpec(
    string DisplayClassSubKeyName,
    string PrimaryPackageName,
    string LevelZeroDriverPath,
    PeBinaryArchitecture BinaryArchitecture,
    string? PartitionChannelGuid = null);

internal sealed record GpuWindowsHostSnapshot(
    IReadOnlyList<GpuFilePromotionRule> RegistryFileRules,
    GpuNvidiaServiceSpec? NvidiaServiceSpec,
    GpuIntelRuntimeSpec? IntelRuntimeSpec,
    IReadOnlyList<GpuMftRegistrationSpec> MftSpecs,
    IReadOnlyList<GpuVulkanManifestSpec> VulkanSpecs,
    IReadOnlyList<GpuOpenClIcdSpec> OpenClSpecs,
    IReadOnlySet<string>? DisabledKhronosKeys = null,
    IReadOnlyList<GpuVgpuDriverMetadataSpec>? VgpuMetadataSpecs = null,
    GpuIntelNpuRuntimeSpec? IntelNpuRuntimeSpec = null)
{
    internal IReadOnlyList<GpuVgpuDriverMetadataSpec> VgpuMetadataSpecsOrEmpty => VgpuMetadataSpecs ?? Array.Empty<GpuVgpuDriverMetadataSpec>();
    internal static GpuWindowsHostSnapshot Empty { get; } = new(
        Array.Empty<GpuFilePromotionRule>(),
        NvidiaServiceSpec: null,
        IntelRuntimeSpec: null,
        Array.Empty<GpuMftRegistrationSpec>(),
        Array.Empty<GpuVulkanManifestSpec>(),
        Array.Empty<GpuOpenClIcdSpec>(),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        Array.Empty<GpuVgpuDriverMetadataSpec>(),
        IntelNpuRuntimeSpec: null);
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
    IReadOnlyList<GpuIntelMdfSpec>? IntelMdfSpecs = null,
    IReadOnlyList<GpuVgpuDriverMetadataSpec>? VgpuMetadataSpecs = null,
    GpuIntelNpuRuntimeSpec? IntelNpuRuntimeSpec = null);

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
    IReadOnlyList<GpuIntelMdfSpec>? IntelMdfSpecs = null,
    IReadOnlyList<GpuVgpuDriverMetadataSpec>? VgpuMetadataSpecs = null,
    IReadOnlyList<GpuIntelNpuRuntimeSpec>? IntelNpuRuntimeSpecs = null,
    bool MultipleDisplayAdapters = false,
    bool MultipleComputeAdapters = false)
{
    internal IReadOnlyList<GpuIntelNpuRuntimeSpec> IntelNpuRuntimeSpecsOrEmpty =>
        IntelNpuRuntimeSpecs ?? Array.Empty<GpuIntelNpuRuntimeSpec>();
}
