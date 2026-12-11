using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace ExHyperV.Services;

/// <summary>单个可安装 Windows 映像及其对所选虚拟机的适用性。</summary>
public sealed class WindowsInstallEdition
{
    internal WindowsInstallEdition(int index, string name, string edition, string type, string architecture,
        Version version, string[] languages, bool compatible)
    {
        Index = index;
        DisplayName = name;
        EditionId = edition;
        InstallationType = type;
        Architecture = architecture;
        Version = version;
        Languages = Array.AsReadOnly(languages);
        IsCompatible = compatible;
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
    /// <summary>缺少已知的自动密钥策略，调用方应退回普通创建。</summary>
    public bool RequiresKeyWarning => !UnattendAnswerBuilder.KeyPolicy(this).Supported;
    /// <summary>安装类型是否为无桌面体验的服务器。</summary>
    public bool IsServerCore => InstallationType.Equals("Server Core", StringComparison.OrdinalIgnoreCase);
    /// <summary>宿主、虚拟机代数和安装环境是否均支持此映像。</summary>
    public bool IsCompatible { get; }
}

/// <summary>安装介质的只读探测结果，供创建向导选择安装索引。</summary>
public sealed class WindowsInstallMediaProbe
{
    internal WindowsInstallMediaProbe(string? reason, bool answer, bool ei, bool pid, WindowsInstallEdition[] editions,
        ulong bootWimBytes = 0, ulong elToritoImageBytes = 0)
    {
        UnsupportedReason = reason;
        HasEmbeddedAutounattend = answer;
        HasEiCfg = ei;
        HasPidTxt = pid;
        Editions = Array.AsReadOnly(editions);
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
            if (files.ContainsKey("install.swm")) return Result("SplitImage");
            if (!files.TryGetValue("boot.wim", out var boot)) return Result("MissingBootImage");
            if (!files.TryGetValue("install.wim", out var install) && !files.TryGetValue("install.esd", out install))
                return Result("MissingInstallImage");
            var pe = WimMetadata.Read(boot, true, cancel).SingleOrDefault();
            if (pe == null) return Result("InvalidBootImage");
            string? mediaLanguage = files.TryGetValue("lang.ini", out var langIni) ? SingleSetupLanguage(langIni, pe.Languages) : null;
            var editions = WimMetadata.Read(install, false, cancel, mediaLanguage).Select(i => new WindowsInstallEdition(i.Index, i.Name,
                i.Edition, i.Type, i.Arch, i.Version, i.Languages, i.Arch == pe.Arch &&
                Compatible(host, generation, i.Arch, i.Version) && Compatible(host, generation, pe.Arch, pe.Version))).ToArray();
            bool eiRestrictsEdition = ei && EiCfgLocksEdition(files["ei.cfg"]);
            string? reason = !editions.Any(e => e.IsCompatible) ? "NoCompatibleImage"
                : answer || eiRestrictsEdition || pid ? "PresetConflict"
                : !editions.Any(e => e.IsCompatible && !e.RequiresKeyWarning && e.Languages.Count > 0) ? "NoUnattendedEdition" : null;
            ulong bootWimBytes = boot.Length > 0 ? (ulong)boot.Length : 0UL;
            ulong elToritoBytes = TryReadElToritoBootImageBytes(stream, generation);
            return new(reason, answer, ei, pid, editions, bootWimBytes, elToritoBytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or OverflowException or FormatException)
        { return Result("InvalidMedia"); }
    }

    internal static ulong TryReadElToritoBootImageBytes(Stream stream, int generation)
    {
        try
        {
            long sectors = stream.Length / OpticalFile.Sector;
            if (sectors <= 17) return 0;
            uint catalogLba = 0;
            long maxDescriptorSector = Math.Min(sectors, 64);
            for (long s = 16; s < maxDescriptorSector; s++)
            {
                var vd = OpticalFile.Block(stream, s);
                if (vd[0] == 0xFF) break;
                if (vd[0] == 0x00 &&
                    vd.AsSpan(1, 5).SequenceEqual("CD001"u8) &&
                    vd[6] == 0x01 &&
                    vd.AsSpan(7, 23).SequenceEqual("EL TORITO SPECIFICATION"u8))
                {
                    catalogLba = OpticalFile.U32(vd, 0x47);
                    break;
                }
            }
            if (catalogLba == 0 || catalogLba >= sectors) return 0;
            var catalog = OpticalFile.Block(stream, catalogLba);
            if (catalog[0] != 0x01 || catalog[30] != 0x55 || catalog[31] != 0xAA) return 0;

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
                if (entryBytes > fallbackBytes) fallbackBytes = entryBytes;
                if (currentPlatform == preferredPlatform && entryBytes > preferredBytes)
                    preferredBytes = entryBytes;
            }
            return preferredBytes > 0 ? preferredBytes : fallbackBytes;
        }
        catch
        {
            return 0;
        }
    }

    private static string? SingleSetupLanguage(OpticalFile ini, IReadOnlyList<string> bootLanguages)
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
            if (language != null || separator <= 0 || line[(separator + 1)..].Trim() != "3") return null;
            string name = line[..separator].Trim();
            language = bootLanguages.FirstOrDefault(l => l.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (language == null) return null;
        }
        return language;
    }

    private static bool EiCfgLocksEdition(OpticalFile file)
    {
        if (file.Length <= 0) return false;
        int len = (int)Math.Min(file.Length, 64 * 1024);
        using var reader = new StreamReader(new MemoryStream(file.Read(0, len)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string? section = null;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); continue; }
            if (string.Equals(section, "EditionID", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool Compatible(Architecture host, int generation, string arch, Version version) => (host, generation) switch
    {
        (Architecture.Arm64, 2) => arch == "arm64" && version.Major >= 10,
        (Architecture.X64, 2) => arch == "amd64" && version >= new Version(6, 2),
        (Architecture.X64, 1) => arch is "amd64" or "x86",
        _ => false
    };
}
