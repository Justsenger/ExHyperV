using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ExHyperV.Services;

internal readonly record struct Elf64BinaryInfo(
    ushort Type,
    ushort Machine,
    string? Soname,
    IReadOnlyList<string> NeededLibraries,
    bool HasProgramInterpreterOrPie = false);

internal readonly record struct Elf64ExportMapping(
    string TargetFileName,
    string SourceFullPath,
    bool IsExecutableTool);

/// <summary>
/// 解析 64 位小端 ELF 头部与 PT_DYNAMIC 段（DT_SONAME / DT_NEEDED），
/// 为 Windows WSL lxss 映射与 Linux GPU-PV ISO 合成提供统一的二进制证据推导。
/// </summary>
internal static class Elf64Inspector
{
    internal const ushort EtExec = 2;
    internal const ushort EtDyn = 3;
    internal const ushort EmX86_64 = 62;
    internal const ushort EmAarch64 = 183;

    private const uint PtLoad = 1;
    private const uint PtDynamic = 2;
    private const uint PtInterp = 3;
    private const long DtNull = 0;
    private const long DtNeeded = 1;
    private const long DtStrTab = 5;
    private const long DtStrSz = 10;
    private const long DtSoname = 14;
    private const long DtFlags1 = 0x6FFFFFFBL;
    private const ulong Df1Pie = 0x08000000UL;

    private static readonly Regex SafeElfFileNameRegex = new(@"^[A-Za-z0-9_+.-]+$", RegexOptions.Compiled);
    private static readonly Regex SharedObjectFileNameRegex = new(@"\.so(?:\.[A-Za-z0-9_+.-]+)*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> KnownExtensionlessTools = new(StringComparer.Ordinal)
    {
        "nvidia-smi",
        "nvidia-ngx-updater"
    };

    private readonly record struct LoadSegment(ulong FileOffset, ulong VirtualAddress, ulong FileSize);

    internal static bool IsSafeElfFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name is not "." and not ".." &&
        SafeElfFileNameRegex.IsMatch(name);

    internal static bool IsCandidateLinuxPayloadFileName(string fileName) =>
        SharedObjectFileNameRegex.IsMatch(fileName) ||
        KnownExtensionlessTools.Contains(fileName) ||
        (!string.IsNullOrWhiteSpace(fileName) && string.IsNullOrEmpty(Path.GetExtension(fileName)) && IsSafeElfFileName(fileName));

    internal static bool IsSharedObjectFileName(string fileName) =>
        SharedObjectFileNameRegex.IsMatch(fileName);

    internal static bool TryInspect(string filePath, out Elf64BinaryInfo info)
    {
        info = default;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TryInspect(stream, out info);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryInspect(Stream stream, out Elf64BinaryInfo info)
    {
        info = default;
        if (!stream.CanRead || !stream.CanSeek || stream.Length < 64)
            return false;

        long fileLength = stream.Length;
        Span<byte> header = stackalloc byte[64];
        stream.Position = 0;
        if (!TryReadExact(stream, header))
            return false;

        // 0x7F 'E' 'L' 'F', ELFCLASS64 (2), ELFDATA2LSB (1)
        if (header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F' ||
            header[4] != 2 || header[5] != 1)
        {
            return false;
        }

        ushort eType = BitConverter.ToUInt16(header[16..18]);
        ushort eMachine = BitConverter.ToUInt16(header[18..20]);
        ulong ePhoff = BitConverter.ToUInt64(header[32..40]);
        ushort ePhentSize = BitConverter.ToUInt16(header[54..56]);
        ushort ePhNum = BitConverter.ToUInt16(header[56..58]);

        if (ePhoff == 0 || ePhNum == 0)
        {
            info = new Elf64BinaryInfo(eType, eMachine, null, Array.Empty<string>());
            return true;
        }

        if (ePhentSize < 56 || ePhNum > 2048 || ePhoff > (ulong)fileLength)
            return false;

        ulong phTotalBytes = (ulong)ePhentSize * ePhNum;
        if (phTotalBytes > (ulong)fileLength - ePhoff)
            return false;

        var loads = new List<LoadSegment>(8);
        ulong dynOffset = 0;
        ulong dynSize = 0;
        bool hasInterp = false;
        byte[] phBuf = new byte[ePhentSize];

        for (int i = 0; i < ePhNum; i++)
        {
            stream.Position = (long)(ePhoff + (ulong)i * ePhentSize);
            if (!TryReadExact(stream, phBuf))
                return false;

            uint pType = BitConverter.ToUInt32(phBuf, 0);
            ulong pOffset = BitConverter.ToUInt64(phBuf, 8);
            ulong pVaddr = BitConverter.ToUInt64(phBuf, 16);
            ulong pFileSz = BitConverter.ToUInt64(phBuf, 32);

            if (pFileSz > 0 && (pOffset > (ulong)fileLength || pFileSz > (ulong)fileLength - pOffset))
                return false;

            if (pType == PtLoad && pFileSz > 0)
            {
                loads.Add(new LoadSegment(pOffset, pVaddr, pFileSz));
            }
            else if (pType == PtDynamic && pFileSz >= 16)
            {
                dynOffset = pOffset;
                dynSize = pFileSz;
            }
            else if (pType == PtInterp)
            {
                hasInterp = true;
            }
        }

        if (dynSize == 0 || dynSize > 4 * 1024 * 1024)
        {
            info = new Elf64BinaryInfo(eType, eMachine, null, Array.Empty<string>(), hasInterp);
            return true;
        }

        byte[] dynBytes = new byte[(int)dynSize];
        stream.Position = (long)dynOffset;
        if (!TryReadExact(stream, dynBytes))
            return false;

        ulong? sonameStrOffset = null;
        ulong? strTabVaddr = null;
        ulong? strTabSize = null;
        bool hasPieFlag = false;
        var neededOffsets = new List<ulong>();

        for (int pos = 0; pos + 16 <= dynBytes.Length; pos += 16)
        {
            long tag = BitConverter.ToInt64(dynBytes, pos);
            ulong val = BitConverter.ToUInt64(dynBytes, pos + 8);
            if (tag == DtNull)
                break;

            switch (tag)
            {
                case DtSoname:
                    sonameStrOffset = val;
                    break;
                case DtNeeded:
                    neededOffsets.Add(val);
                    break;
                case DtStrTab:
                    strTabVaddr = val;
                    break;
                case DtStrSz:
                    strTabSize = val;
                    break;
                case DtFlags1:
                    if ((val & Df1Pie) != 0)
                        hasPieFlag = true;
                    break;
            }
        }

        string? soname = null;
        var needed = new List<string>(neededOffsets.Count);
        if (strTabVaddr.HasValue && TryMapVaddrToFileOffset(loads, fileLength, strTabVaddr.Value, out long strTabFileOffset, out long maxReadableBytes))
        {
            long strWindow = strTabSize.HasValue
                ? Math.Min(maxReadableBytes, (long)Math.Min(strTabSize.Value, 4UL * 1024 * 1024))
                : Math.Min(maxReadableBytes, 1024L * 1024);

            if (strWindow > 0)
            {
                byte[] strBytes = new byte[(int)strWindow];
                stream.Position = strTabFileOffset;
                if (TryReadExact(stream, strBytes))
                {
                    if (sonameStrOffset.HasValue && TryReadNullTerminatedAscii(strBytes, sonameStrOffset.Value, out string parsedSoname) &&
                        IsSafeElfFileName(parsedSoname))
                    {
                        soname = parsedSoname;
                    }

                    foreach (ulong neededOff in neededOffsets)
                    {
                        if (TryReadNullTerminatedAscii(strBytes, neededOff, out string dep) && IsSafeElfFileName(dep))
                            needed.Add(dep);
                    }
                }
            }
        }

        info = new Elf64BinaryInfo(eType, eMachine, soname, needed, hasInterp || hasPieFlag);
        return true;
    }

    /// <summary>
    /// 扫描驱动包目录内匹配目标架构的 ELF64 动态库与命令行工具，按 DT_SONAME 与 *_loader.so 优先级生成导出映射。
    /// 非目标架构的固件/嵌入式 ELF（如 GSP RISC-V、Hexagon DSP、嵌套 Android 库）自动跳过。
    /// </summary>
    internal static IReadOnlyList<Elf64ExportMapping> DiscoverPackageExports(
        IEnumerable<string> packageDirectories,
        ushort expectedMachine)
    {
        var candidates = new List<(string FullPath, string FileName, Elf64BinaryInfo Info)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string dir in packageDirectories)
        {
            if (!Directory.Exists(dir)) continue;
            var dirInfo = new DirectoryInfo(dir);
            if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0) continue;

            IEnumerable<FileInfo> files;
            try
            {
                files = dirInfo.EnumerateFiles("*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = true
                });
            }
            catch
            {
                continue;
            }

            foreach (FileInfo file in files)
            {
                if (!IsCandidateLinuxPayloadFileName(file.Name))
                    continue;
                if (!seenPaths.Add(file.FullName))
                    continue;
                if (!TryInspect(file.FullName, out Elf64BinaryInfo info))
                    continue;
                if (info.Machine != expectedMachine)
                    continue;

                bool isSo = IsSharedObjectFileName(file.Name);
                if (isSo && info.Type != EtDyn)
                    continue;
                if (!isSo)
                {
                    bool validExec = info.Type == EtExec ||
                        (info.Type == EtDyn && string.IsNullOrEmpty(info.Soname) &&
                         (info.HasProgramInterpreterOrPie || KnownExtensionlessTools.Contains(file.Name)));
                    if (!validExec)
                        continue;
                }

                candidates.Add((file.FullName, file.Name, info));
            }
        }

        var mappings = new Dictionary<string, Elf64ExportMapping>(StringComparer.Ordinal);
        var sonameWinners = new Dictionary<string, (string FullPath, string FileName, bool IsLoader)>(StringComparer.Ordinal);

        // 1. Resolve DT_SONAME groups, preferring *_loader.so* shims over raw bare-metal implementations (e.g. libcuda_loader.so -> libcuda.so.1).
        foreach (var group in candidates
                     .Where(c => IsSharedObjectFileName(c.FileName) && !string.IsNullOrWhiteSpace(c.Info.Soname))
                     .GroupBy(c => c.Info.Soname!, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderByDescending(c => IsLoaderFileName(c.FileName))
                .ThenBy(c => !string.Equals(c.FileName, group.Key, StringComparison.Ordinal))
                .ThenBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var winner = ordered[0];
            bool isLoader = IsLoaderFileName(winner.FileName);
            sonameWinners[group.Key] = (winner.FullPath, winner.FileName, isLoader);
            mappings[group.Key] = new Elf64ExportMapping(group.Key, winner.FullPath, IsExecutableTool: false);

            if (isLoader)
            {
                foreach (var sibling in ordered.Skip(1))
                {
                    if (!IsLoaderFileName(sibling.FileName) && IsSafeElfFileName(sibling.FileName) && !mappings.ContainsKey(sibling.FileName))
                        mappings[sibling.FileName] = new Elf64ExportMapping(sibling.FileName, winner.FullPath, IsExecutableTool: false);
                }
            }
        }

        // 2. Strip "_loader" stem aliases (e.g. libnvoptix_loader.so.1 -> libnvoptix.so.1) and unversioned .so links for loader/API entrypoints.
        foreach (var candidate in candidates.Where(c => IsSharedObjectFileName(c.FileName)))
        {
            if (IsLoaderFileName(candidate.FileName))
            {
                string stripped = StripLoaderMarker(candidate.FileName);
                if (IsSafeElfFileName(stripped) && !mappings.ContainsKey(stripped))
                    mappings[stripped] = new Elf64ExportMapping(stripped, candidate.FullPath, IsExecutableTool: false);
            }
        }

        // 3. Emit physical file names that are not shadowed by a *_loader.so* winner on the same SONAME, plus extensionless tools.
        foreach (var candidate in candidates.OrderBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase))
        {
            if (!IsSafeElfFileName(candidate.FileName))
                continue;

            bool isTool = !IsSharedObjectFileName(candidate.FileName);
            if (mappings.ContainsKey(candidate.FileName))
                continue;

            mappings[candidate.FileName] = new Elf64ExportMapping(candidate.FileName, candidate.FullPath, isTool);
        }

        // 4. For libcuda / libnvcuvid / libnvidia-encode / libnvidia-opticalflow, ensure unversioned .so link points to the SONAME/loader winner if present.
        foreach (string stem in new[] { "libcuda.so", "libnvcuvid.so", "libnvidia-encode.so", "libnvidia-opticalflow.so" })
        {
            if (mappings.ContainsKey(stem)) continue;
            string? versionedKey = mappings.Keys
                .Where(k => k.StartsWith(stem + ".", StringComparison.Ordinal))
                .OrderBy(k => k.Length)
                .ThenBy(k => k, StringComparer.Ordinal)
                .FirstOrDefault();
            if (versionedKey != null)
            {
                mappings[stem] = mappings[versionedKey] with { TargetFileName = stem };
            }
        }

        return mappings.Values
            .OrderBy(m => m.TargetFileName, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsLoaderFileName(string fileName) =>
        fileName.Contains("_loader.so", StringComparison.OrdinalIgnoreCase);

    private static string StripLoaderMarker(string fileName)
    {
        int idx = fileName.IndexOf("_loader.so", StringComparison.OrdinalIgnoreCase);
        if (idx <= 0) return fileName;
        return fileName[..idx] + fileName[(idx + "_loader".Length)..];
    }

    private static bool TryMapVaddrToFileOffset(
        List<LoadSegment> loads,
        long fileLength,
        ulong vaddr,
        out long fileOffset,
        out long remainingBytes)
    {
        foreach (LoadSegment seg in loads)
        {
            if (vaddr >= seg.VirtualAddress && vaddr - seg.VirtualAddress < seg.FileSize)
            {
                ulong delta = vaddr - seg.VirtualAddress;
                ulong mapped = seg.FileOffset + delta;
                if (mapped < (ulong)fileLength)
                {
                    fileOffset = (long)mapped;
                    remainingBytes = Math.Min((long)(seg.FileSize - delta), fileLength - fileOffset);
                    return remainingBytes > 0;
                }
            }
        }

        fileOffset = 0;
        remainingBytes = 0;
        return false;
    }

    private static bool TryReadNullTerminatedAscii(byte[] table, ulong offset, out string result)
    {
        result = string.Empty;
        if (offset >= (ulong)table.Length)
            return false;

        int start = (int)offset;
        int end = Array.IndexOf(table, (byte)0, start);
        if (end <= start)
            return false;

        result = Encoding.ASCII.GetString(table, start, end - start);
        return result.Length > 0;
    }

    private static bool TryReadExact(Stream stream, Span<byte> destination)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int n = stream.Read(destination[total..]);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }
}
