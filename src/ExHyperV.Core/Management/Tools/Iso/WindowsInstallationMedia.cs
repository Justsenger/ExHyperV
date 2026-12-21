using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace ExHyperV.Services;

/// <summary>单个可安装 Windows 映像及其对所选虚拟机的适用性。</summary>
public sealed class WindowsInstallEdition
{
    internal WindowsInstallEdition(int index, string name, string edition, string type, string architecture,
        Version version, string[] languages, bool compatible, bool useImageIndexDeployment = false,
        string? mediaSetupKey = null, bool usesPreloadSplitImage = false)
    {
        Index = index;
        DisplayName = name;
        EditionId = edition;
        InstallationType = type;
        Architecture = architecture;
        Version = version;
        Languages = Array.AsReadOnly(languages);
        IsCompatible = compatible;
        UseImageIndexDeployment = useImageIndexDeployment;
        MediaSetupKey = mediaSetupKey;
        UsesPreloadSplitImage = usesPreloadSplitImage;
    }
    /// <summary>Windows Setup 使用的映像索引，从 1 开始。</summary>
    public int Index { get; }
    /// <summary>映像自己的显示名称。</summary>
    public string DisplayName { get; }
    /// <summary>Windows 版本标识，如 Professional。</summary>
    public string EditionId { get; }
    /// <summary>安装类型，如 Client、Server Core。</summary>
    public string InstallationType { get; }
    /// <summary>安装体系结构，使用 x86、amd64、arm64。</summary>
    public string Architecture { get; }
    /// <summary>WIM 元数据中的主次版本、内部版本和修订号。</summary>
    public Version Version { get; }
    /// <summary>此索引可选的界面语言。</summary>
    public IReadOnlyList<string> Languages { get; }
    /// <summary>映像是否属于单语言版本。</summary>
    public bool IsSingleLanguage => EditionId.EndsWith("SingleLanguage", StringComparison.OrdinalIgnoreCase);
    /// <summary>单语言 SKU 或该索引最多提供一种语言，向导应锁定语言选择。</summary>
    public bool IsLanguageLocked => IsSingleLanguage || Languages.Count <= 1;
    /// <summary>服务器安装要求为本地管理员设置非空密码。</summary>
    public bool RequiresPassword => IsServerCore || InstallationType.Equals("Server", StringComparison.OrdinalIgnoreCase);
    internal bool UseImageIndexDeployment { get; private set; }
    internal string? MediaSetupKey { get; private set; }
    internal bool UsesPreloadSplitImage { get; }
    /// <summary>此索引缺少可用的无人值守安装方式。</summary>
    public bool RequiresKeyWarning => !UseImageIndexDeployment && string.IsNullOrWhiteSpace(UnattendAnswerBuilder.SetupKey(this));
    /// <summary>安装类型是否为无桌面体验的服务器。</summary>
    public bool IsServerCore => InstallationType.Equals("Server Core", StringComparison.OrdinalIgnoreCase);
    /// <summary>宿主、虚拟机代数和安装环境是否均支持此映像。</summary>
    public bool IsCompatible { get; }

    internal static WindowsInstallEdition FromWim(WimImage image, bool compatible, bool canApplyImage, bool split,
        bool preload, IReadOnlyDictionary<string, string?>? mediaKeys, string? foundationLanguage)
    {
        // A Foundation staging image contains packages for named editions. Setup must compose them.
        if (image.OffersFoundationServerArm64 && mediaKeys?.GetValueOrDefault("ServerARM64") is { } foundationKey
            && foundationLanguage != null)
            return new(image.Index, image.Name, "ServerARM64", "Server", image.Arch,
                image.Version, [foundationLanguage], compatible, mediaSetupKey: foundationKey);
        var edition = new WindowsInstallEdition(image.Index, image.Name, image.Edition, image.Type, image.Arch,
            image.Version, image.Languages, compatible, usesPreloadSplitImage: preload);
        if (canApplyImage && image.Version >= new Version(6, 2)
            && (split || !image.HasSetupIdentity || edition.RequiresKeyWarning) && edition.SupportsIndexedInstallation())
        {
            edition.UseImageIndexDeployment = true;
            if (edition.RequiresPassword && mediaKeys != null)
            {
                string sku = edition.EditionId;
                edition.MediaSetupKey = edition.IsServerCore && mediaKeys.TryGetValue(sku + "Core", out var coreKey)
                    ? coreKey : mediaKeys.GetValueOrDefault(sku);
            }
        }
        return edition;
    }

    private bool SupportsIndexedInstallation()
    {
        string sku = EditionId.ToUpperInvariant();
        if (InstallationType.Equals("Client", StringComparison.OrdinalIgnoreCase))
            return UnattendAnswerBuilder.ClientSetupKey(sku) != null || sku is
                "ENTERPRISEEVAL" or "ENTERPRISES" or "ENTERPRISESEVAL" or "IOTENTERPRISE" or "IOTENTERPRISEK"
                or "IOTENTERPRISES" or "IOTENTERPRISESEVAL" or "IOTENTERPRISESK" or "PROFESSIONALEDUCATIONN"
                or "PROFESSIONALWORKSTATIONN" or "PROFESSIONALCOUNTRYSPECIFIC" or "PROFESSIONALSINGLELANGUAGE"
                or "CLOUD" or "CLOUDN" or "CLOUDEDITION" or "CLOUDEDITIONN" or "PPIPRO" or "SERVERRDSH" or "WNC";

        return RequiresPassword && sku is ("SERVERSTANDARD" or "SERVERSTANDARDEVAL" or "SERVERDATACENTER"
            or "SERVERDATACENTEREVAL" or "SERVERARM64" or "SERVERTURBINE" or "SERVERAZURESTACKHCICOR");
    }
}

internal enum WindowsUtilityMediaKind { WindowsPe, ValidationOs }
internal sealed record WindowsUtilityMedia(WindowsUtilityMediaKind Kind, string Architecture, Version Version,
    IReadOnlyList<string> Languages);

/// <summary>安装介质的只读探测结果，供创建向导选择安装索引。</summary>
public sealed class WindowsInstallMediaProbe
{
    internal WindowsInstallMediaProbe(string? reason, bool answer, bool ei, bool pid, WindowsInstallEdition[] editions,
        ulong bootWimBytes = 0, ulong elToritoImageBytes = 0, WindowsInstallEdition[]? x64PreviewEditions = null,
        WindowsUtilityMedia? utilityMedia = null)
    {
        UnsupportedReason = reason;
        HasEmbeddedAutounattend = answer;
        HasEiCfg = ei;
        HasPidTxt = pid;
        Editions = Array.AsReadOnly(editions);
        X64PreviewEditions = Array.AsReadOnly(x64PreviewEditions ?? []);
        UtilityMedia = utilityMedia;
        BootWimBytes = bootWimBytes;
        ElToritoImageBytes = elToritoImageBytes;
    }
    /// <summary>介质至少含一项可用于当前宿主及代数的自动安装选项。</summary>
    public bool IsSupported => UnsupportedReason == null;
    /// <summary>降级原因代码，符合条件时为空。</summary>
    public string? UnsupportedReason { get; }
    /// <summary>根目录包含预置的应答文件。</summary>
    public bool HasEmbeddedAutounattend { get; }
    /// <summary>sources 目录包含预置的版本配置。</summary>
    public bool HasEiCfg { get; }
    /// <summary>sources 目录包含预置的产品密钥文件。</summary>
    public bool HasPidTxt { get; }
    /// <summary>可安装映像列表，保留各索引自己的语言与兼容性。</summary>
    public IReadOnlyList<WindowsInstallEdition> Editions { get; }
    // These indices can be inspected on ARM64. Their IsCompatible remains false.
    internal IReadOnlyList<WindowsInstallEdition> X64PreviewEditions { get; }
    internal WindowsUtilityMedia? UtilityMedia { get; }
    internal ulong BootWimBytes { get; }
    internal ulong ElToritoImageBytes { get; }
}

/// <summary>从本地 ISO 文件读取 Windows 安装环境与可选版本。</summary>
public static class WindowsInstallationMedia
{
    /// <summary>在后台只读打开 ISO 并按当前宿主体系结构和目标代数评估安装资格。</summary>
    /// <param name="isoPath">本地系统安装 ISO 文件路径。</param>
    /// <param name="generation">目标 Hyper-V 虚拟机代数，取 1 或 2。</param>
    /// <param name="cancellationToken">取消遍历或读取。</param>
    /// <returns>介质资格、冲突标志与逐索引版本。无法读取或识别时返回原因代码。</returns>
    public static Task<WindowsInstallMediaProbe> ProbeAsync(string isoPath, int generation, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            if (!string.Equals(Path.GetExtension(isoPath), ".iso", StringComparison.OrdinalIgnoreCase))
                return Rejected("IsoRequired");
            try
            {
                using var stream = File.OpenRead(isoPath);
                return Probe(stream, generation, RuntimeInformation.OSArchitecture, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { return Rejected("MediaUnavailable"); }
        }, cancellationToken);

    private static WindowsInstallMediaProbe Rejected(string reason) => new(reason, false, false, false, []);

    internal static WindowsInstallMediaProbe Probe(Stream stream, int generation, Architecture host, CancellationToken cancel)
    {
        bool answer = false, ei = false, pid = false;
        WindowsInstallMediaProbe Result(string reason) => new(reason, answer, ei, pid, []);
        try
        {
            cancel.ThrowIfCancellationRequested();
            var files = UdfDirectory.TryRead(stream, cancel) ?? Iso9660Directory.Read(stream, cancel);
            answer = files.ContainsKey("autounattend.xml");
            ei = files.ContainsKey("ei.cfg");
            pid = files.ContainsKey("pid.txt");
            bool standardSplit = files.Keys.Any(n => OpticalFile.IsSplitPart(n, "install"));
            bool preload = files.Keys.Any(n => OpticalFile.IsSplitPart(n, "preload/base"));
            bool split = standardSplit || preload;
            string splitStem = preload ? "preload/base" : "install";
            if (split && (standardSplit && preload || !WimMetadata.HasCompleteSplitSet(files, splitStem, cancel)
                || files.ContainsKey("install.wim") || files.ContainsKey("install.esd"))) return Result("SplitImage");
            bool hasBoot = files.TryGetValue("boot.wim", out var boot);
            bool hasInstall = files.TryGetValue("install.wim", out var install) || files.TryGetValue("install.esd", out install)
                || files.TryGetValue(splitStem + ".swm", out install);
            if (!hasBoot || !hasInstall)
            {
                string missing = hasBoot ? "MissingInstallImage" : "MissingBootImage";
                var utility = !hasInstall && !answer && !ei && !pid && !split && generation == 2
                    ? RecognizeUtility(files, stream, boot, host, cancel) : null;
                return new(missing, answer, ei, pid, [], utilityMedia: utility);
            }
            var pe = WimMetadata.Read(boot!, true, cancel).SingleOrDefault();
            if (pe == null) return Result("InvalidBootImage");
            string? mediaLanguage = files.TryGetValue("lang.ini", out var langIni) ? SingleSetupLanguage(langIni, pe.Languages) : null;
            bool peCompatible = Compatible(host, generation, pe.Arch, pe.Version);
            var images = WimMetadata.Read(install!, false, cancel, mediaLanguage, split);
            var mediaKeys = files.TryGetValue("product.ini", out var productIni) ? ReadMediaSetupKeys(productIni) : null;
            string? foundationLanguage = null;
            if (images.Any(i => i.OffersFoundationServerArm64) && langIni != null && mediaKeys != null)
            {
                var language = SingleSetupLanguage(langIni, pe.Languages, external: true);
                if (language != null && files.TryGetValue($"langpacks/{language}/lp.cab", out var pack)
                    && pack.Length >= 36 && pack.Read(0, 4).AsSpan().SequenceEqual("MSCF"u8))
                    foundationLanguage = language;
            }
            var editions = images.Select(i => WindowsInstallEdition.FromWim(i,
                i.Arch == pe.Arch && peCompatible && Compatible(host, generation, i.Arch, i.Version),
                pe.Version >= new Version(6, 2), split, preload, mediaKeys, foundationLanguage)).ToArray();
            string? lockedEdition = ei ? ReadLockedEdition(files["ei.cfg"]) : null;
            var choices = lockedEdition == null ? editions
                : editions.Where(e => e.EditionId.Equals(lockedEdition, StringComparison.OrdinalIgnoreCase)).ToArray();
            static bool HasInstallSettings(WindowsInstallEdition edition) =>
                !edition.RequiresKeyWarning && edition.Languages.Count > 0;
            string? reason = !editions.Any(e => e.IsCompatible) ? "NoCompatibleImage"
                : answer || pid || lockedEdition != null && !choices.Any(e => e.IsCompatible) ? "PresetConflict"
                : !choices.Any(e => e.IsCompatible && HasInstallSettings(e)) ? "NoUnattendedEdition" : null;
            WindowsInstallEdition[] preview = [];
            if (host == Architecture.Arm64 && generation == 2 && pe.Arch == "amd64" && !answer && !pid &&
                Compatible(Architecture.X64, generation, pe.Arch, pe.Version))
            {
                preview = choices.Where(e => e.Architecture == pe.Arch && HasInstallSettings(e) &&
                    Compatible(Architecture.X64, generation, e.Architecture, e.Version)).ToArray();
            }
            ulong bootWimBytes = boot!.Length > 0 ? (ulong)boot.Length : 0UL;
            ulong elToritoBytes = TryReadElToritoBootImageBytes(stream, generation);
            return new(reason, answer, ei, pid, choices, bootWimBytes, elToritoBytes, preview);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or OverflowException or FormatException)
        { return Result("InvalidMedia"); }
    }

    private static WindowsUtilityMedia? RecognizeUtility(OpticalFiles files, Stream stream, OpticalFile? boot,
        Architecture host, CancellationToken cancel)
    {
        WindowsUtilityMedia? Describe(WindowsUtilityMediaKind kind, WimImage? image) =>
            image is { Languages.Length: > 0 } && Compatible(host, 2, image.Arch, image.Version)
                ? new(kind, image.Arch, image.Version, Array.AsReadOnly(image.Languages)) : null;
        if (boot == null)
        {
            if (files.ContainsKey("setup.exe") || !files.TryGetValue("validationos.wim", out var wim)
                || ElToritoCatalog(stream) != null) return null;
            var images = WimMetadata.Read(wim, false, cancel).Where(i => i.IsValidationInstall).Take(2).ToArray();
            return images.Length == 1 ? Describe(WindowsUtilityMediaKind.ValidationOs, images[0]) : null;
        }
        if (!files.StandardPeLayout || boot.Length < 208 || OpticalFile.U32(boot.Read(44, 4), 0) != 1
            || TryReadElToritoBootImageBytes(stream, 2, requirePlatform: true) == 0) return null;
        var pe = WimMetadata.Read(boot, true, cancel).SingleOrDefault();
        if (pe == null || !pe.Type.Equals("WindowsPE", StringComparison.OrdinalIgnoreCase)
            || !pe.Edition.Equals("WindowsPE", StringComparison.OrdinalIgnoreCase)) return null;
        var (archName, efiPath, machine) = pe.Arch switch
        {
            "arm64" => ("arm64", "efi/boot/bootaa64.efi", 0xAA64),
            "amd64" => ("x64", "efi/boot/bootx64.efi", 0x8664),
            _ => ("", "", 0)
        };
        return machine != 0 && pe.Name.Equals($"Microsoft Windows PE ({archName})", StringComparison.OrdinalIgnoreCase)
            && files.TryGetValue(efiPath, out var loader) && IsEfiApplication(loader, machine)
                ? Describe(WindowsUtilityMediaKind.WindowsPe, pe) : null;
    }

    private static bool IsEfiApplication(OpticalFile file, int machine)
    {
        if (file.Length < 64) return false;
        byte[] dos = file.Read(0, 64);
        uint offset = OpticalFile.U32(dos, 60);
        if (OpticalFile.U16(dos, 0) != 0x5A4D || offset < 64 || offset > file.Length - 94) return false;
        var pe = file.Read(offset, 94);
        return OpticalFile.U32(pe, 0) == 0x4550 && OpticalFile.U16(pe, 4) == machine
            && OpticalFile.U16(pe, 20) >= 70 && OpticalFile.U16(pe, 24) == 0x20B && OpticalFile.U16(pe, 92) == 10;
    }

    internal static ulong TryReadElToritoBootImageBytes(Stream stream, int generation, bool requirePlatform = false)
    {
        try
        {
            if (ElToritoCatalog(stream) is not { } catalogLba || catalogLba == 0 || catalogLba >= stream.Length / OpticalFile.Sector) return 0;
            var catalog = OpticalFile.Block(stream, catalogLba);
            if (catalog[0] != 0x01 || catalog[30] != 0x55 || catalog[31] != 0xAA) return 0;
            if (requirePlatform)
            {
                int checksum = 0;
                for (int i = 0; i < 32; i += 2) checksum += OpticalFile.U16(catalog, i);
                if ((checksum & 0xffff) != 0) return 0;
            }

            byte preferredPlatform = generation == 2 ? (byte)0xEF : (byte)0x00;
            byte currentPlatform = catalog[1];
            int remainingSectionEntries = 1;
            ulong preferredBytes = 0, fallbackBytes = 0;

            for (int offset = 32; offset + 32 <= catalog.Length; offset += 32)
            {
                byte indicator = catalog[offset];
                if (indicator == 0x00) break;
                if (indicator is 0x90 or 0x91)
                {
                    currentPlatform = catalog[offset + 1];
                    remainingSectionEntries = OpticalFile.U16(catalog, offset + 2);
                    continue;
                }
                if (remainingSectionEntries <= 0) break;
                remainingSectionEntries--;
                if (indicator != 0x88) continue;
                ulong entryBytes = OpticalFile.U16(catalog, offset + 6) * 512UL;
                if (entryBytes == 0) continue;
                if (requirePlatform)
                {
                    uint start = OpticalFile.U32(catalog, offset + 8);
                    if (currentPlatform != preferredPlatform || catalog[offset + 1] != 0 || start == 0
                        || (ulong)start * OpticalFile.Sector + entryBytes > (ulong)stream.Length
                        || !IsEfiSystemVolume(OpticalFile.Block(stream, start), entryBytes)) continue;
                }
                if (entryBytes > fallbackBytes) fallbackBytes = entryBytes;
                if (currentPlatform == preferredPlatform && entryBytes > preferredBytes)
                    preferredBytes = entryBytes;
            }
            return preferredBytes > 0 || requirePlatform ? preferredBytes : fallbackBytes;
        }
        catch
        {
            return 0;
        }
    }

    private static uint? ElToritoCatalog(Stream stream)
    {
        long end = Math.Min(stream.Length / OpticalFile.Sector, 64);
        for (long sector = 16; sector < end; sector++)
        {
            var vd = OpticalFile.Block(stream, sector);
            if (vd[0] == 0xFF) break;
            if (vd[0] == 0 && vd.AsSpan(1, 5).SequenceEqual("CD001"u8) && vd[6] == 1
                && vd.AsSpan(7, 23).SequenceEqual("EL TORITO SPECIFICATION"u8))
                return OpticalFile.U32(vd, 0x47);
        }
        return null;
    }

    private static bool IsEfiSystemVolume(byte[] bootSector, ulong imageBytes)
    {
        // A no-emulation EFI entry points to a FAT system volume. Validate its BPB before
        // treating a boot catalog entry as evidence that the standalone PE disc can boot.
        int sector = OpticalFile.U16(bootSector, 11);
        int cluster = bootSector[13], reserved = OpticalFile.U16(bootSector, 14), fats = bootSector[16];
        uint sectors = OpticalFile.U16(bootSector, 19);
        if (sectors == 0) sectors = OpticalFile.U32(bootSector, 32);
        uint fatSize = OpticalFile.U16(bootSector, 22);
        if (fatSize == 0) fatSize = OpticalFile.U32(bootSector, 36);
        return bootSector[0] is 0xEB or 0xE9 && OpticalFile.U16(bootSector, 510) == 0xAA55
            && sector is 512 or 1024 or 2048 or 4096 && cluster is > 0 and <= 128 && (cluster & (cluster - 1)) == 0
            && reserved > 0 && fats is 1 or 2 && fatSize > 0 && (ulong)reserved + (ulong)fats * fatSize < sectors
            && (ulong)sector * sectors <= imageBytes;
    }

    private static string? SingleSetupLanguage(OpticalFile ini, IReadOnlyList<string> bootLanguages, bool external = false)
    {
        // Sparse single-index media can omit WINDOWS/LANGUAGES. Accept a single default (=3)
        // in Setup's distribution manifest only when boot.wim independently lists the locale.
        if (ini.Length is <= 0 or > 65536) return null;
        using var reader = new StreamReader(new MemoryStream(ini.Read(0, (int)ini.Length)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        bool inLanguages = false;
        string? language = null;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[')
            {
                inLanguages = line.Equals("[Available UI Languages]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inLanguages) continue;
            int separator = line.IndexOf('=');
            if (language != null || separator <= 0 || line[(separator + 1)..].Trim() != (external ? "1" : "3")) return null;
            string name = line[..separator].Trim();
            language = bootLanguages.FirstOrDefault(l => l.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (language == null) return null;
        }
        return language;
    }

    private static Dictionary<string, string?>? ReadMediaSetupKeys(OpticalFile ini)
    {
        if (ini.Length is <= 0 or > 65536) return null;
        using var reader = new StreamReader(new MemoryStream(ini.Read(0, (int)ini.Length)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        bool keys = false;
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.StartsWith('[')) { keys = line.Equals("[cmi]", StringComparison.OrdinalIgnoreCase); continue; }
            int separator = line.IndexOf('=');
            if (!keys || separator < 1) continue;
            string sku = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            bool valid = value.Length == 29 && value.Split('-') is { Length: 5 } groups
                && groups.All(g => g.Length == 5 && g.All(char.IsAsciiLetterOrDigit));
            if (!result.TryAdd(sku, valid ? value : null)) result[sku] = null;
        }
        return result;
    }

    private static string? ReadLockedEdition(OpticalFile file)
    {
        if (file.Length > 64 * 1024) throw new InvalidDataException("Invalid EI.cfg length.");
        using var reader = new StreamReader(new MemoryStream(file.Read(0, (int)file.Length)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string? edition = null;
        string? section = null;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); continue; }
            if (!string.Equals(section, "EditionID", StringComparison.OrdinalIgnoreCase)) continue;
            if (edition != null || line.Length > 256) throw new InvalidDataException("Ambiguous EI.cfg edition.");
            edition = line;
        }
        return edition;
    }

    private static bool Compatible(Architecture host, int generation, string arch, Version version) => (host, generation) switch
    {
        (Architecture.Arm64, 2) => arch == "arm64" && version.Major >= 10,
        (Architecture.X64, 2) => arch == "amd64" && version >= new Version(6, 2),
        (Architecture.X64, 1) => arch is "amd64" or "x86",
        _ => false
    };
}
