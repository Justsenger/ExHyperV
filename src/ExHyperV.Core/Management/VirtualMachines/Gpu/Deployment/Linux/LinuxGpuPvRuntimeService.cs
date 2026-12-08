using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.Win32;
using R = ExHyperV.Properties.Resources;

namespace ExHyperV.Services;

internal static class LinuxGpuPvRuntimeService
{
    private static readonly SecurityIdentifier HyperVVirtualMachinesSid = new("S-1-5-83-0");
    private static readonly object IsoAclLock = new();
    private static readonly Regex RegValueFilterRegex = new(@"WSL|OpenCLDriverName|LevelZeroDriverPath|DriverStorePathForComputeRuntime", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CopyInfNameRegex = new(@"^[\w.\\-]+\.inf$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex InfArchSectionRegex = new(@"(?:^|\.)(?:NT)?(amd64|arm64|x86|arm)(?:\.|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DestDirsLxssRegex = new(@"^lxss\\lib$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SafeDriverFilenameRegex = new(@"^[A-Za-z0-9_+.-]+$", RegexOptions.Compiled);
    private static readonly Regex LoaderFileRegex = new(@"^(.+)_loader(\.so(?:\.[A-Za-z0-9_+.-]+)*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex[] GuestSystemLibPatterns =
    [
        new(@"^ld-linux.*\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libc\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libm\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libdl\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libpthread\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^librt\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libutil\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libresolv\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libstdc\+\+\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libgcc_s\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libz\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libedit\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libtinfo\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libncursesw?\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libexpat\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libdrm(?:_[A-Za-z0-9]+)?\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libva(?:-drm|-x11|-wayland)?\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libX11(?:-xcb)?\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libxcb(?:-[A-Za-z0-9]+)?\.so(?:\.\d+)*$", RegexOptions.Compiled),
        new(@"^libwayland-(?:client|server|egl)\.so(?:\.\d+)*$", RegexOptions.Compiled),
    ];

    internal sealed record GpuLinuxRuntime(
        string PrimaryPackageName,
        IReadOnlyDictionary<string, string> Packages,
        IReadOnlyDictionary<string, string>? ScopeByPackage = null);

    internal sealed record LinuxAdapterDriverInput(
        string AdapterName,
        IReadOnlyDictionary<string, string> Packages,
        IReadOnlyDictionary<string, string>? ScopeByPackage = null);

    internal sealed record LinuxDriverStagePlan(
        IReadOnlyList<(string SourceFullPath, string DestRelativePosix)> CopyEntries,
        Dictionary<string, string> Links,
        Dictionary<string, string> LinkSourcePaths,
        string[] Executables);

    private sealed record ScopedElfCandidate(
        string SourceFullPath,
        string DestRelativePosix,
        string FileName,
        Elf64BinaryInfo Info,
        bool IsLoader,
        bool IsExecutableTool);

    internal static bool IsGuestSystemLibraryName(string name)
    {
        foreach (var regex in GuestSystemLibPatterns)
        {
            if (regex.IsMatch(name))
                return true;
        }
        return false;
    }

    internal static bool IsConfirmedWindowsPeFile(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 64) return false;
            Span<byte> dos = stackalloc byte[64];
            if (!ReadExactSpan(fs, dos)) return false;
            if (dos[0] != (byte)'M' || dos[1] != (byte)'Z') return false;
            uint peOffset = BitConverter.ToUInt32(dos[0x3C..0x40]);
            if (peOffset < 4 || peOffset > fs.Length - 4) return false;
            fs.Position = peOffset;
            Span<byte> sig = stackalloc byte[4];
            if (!ReadExactSpan(fs, sig)) return false;
            return sig[0] == (byte)'P' && sig[1] == (byte)'E' && sig[2] == 0 && sig[3] == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static GpuLinuxRuntime ResolveHostGpuRuntime(HostGpuInfo card, string arch)
    {
        GpuDriverPackagePlan plan = GpuDriverPackageResolver.Resolve(card.InstanceId, card.Manu);
        ushort expectedMachine = LinuxGpuPvBundleService.GetExpectedElfMachine(arch);
        string storeRoot = Path.GetFullPath(plan.HostFileRepository).TrimEnd(Path.DirectorySeparatorChar);
        var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void AddPackageDir(string dirPath)
        {
            string full = Path.GetFullPath(dirPath).TrimEnd(Path.DirectorySeparatorChar);
            var info = new DirectoryInfo(full);
            if (!info.Exists) return;
            if (!string.Equals(info.Parent?.FullName.TrimEnd(Path.DirectorySeparatorChar), storeRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.Format(R.GpuDriverPackage_OutsideFileRepository, full));
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(string.Format(R.Error_Gpu_LinuxPackageReparse, full));
            packages[info.Name] = info.FullName;
        }

        AddPackageDir(Path.Combine(storeRoot, plan.PrimaryPackageName));
        foreach (string pkgName in plan.AllKnownPackageNames)
            AddPackageDir(Path.Combine(storeRoot, pkgName));

        // 1. 宿主设备类注册表（Display 或 ComputeAccelerator）中声明的 WSL / Compute / OpenCL Linux 运行库
        var observedSubdirsByPackage = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        string normalizedInstanceId = GpuDriverPackageResolver.NormalizeGpuInstanceId(card.InstanceId);
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? adapterKey = baseKey.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{plan.ResolvedDeviceClassGuid}\{plan.DisplayClassSubKeyName}");
        if (adapterKey != null)
        {
            foreach (string valueName in adapterKey.GetValueNames())
            {
                if (!RegValueFilterRegex.IsMatch(valueName)) continue;
                object? rawVal = adapterKey.GetValue(valueName);
                IEnumerable<string> paths = rawVal switch
                {
                    string single => [single],
                    string[] multi => multi,
                    _ => []
                };
                foreach (string entry in paths)
                {
                    if (string.IsNullOrWhiteSpace(entry) || !Elf64Inspector.IsSharedObjectFileName(Path.GetFileName(entry)) || !File.Exists(entry)) continue;
                    string actual = Path.GetFullPath(entry);
                    if (!actual.StartsWith(storeRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxOutsideStore, actual));
                    string relative = actual[(storeRoot.Length + 1)..];
                    string[] parts = relative.Split(Path.DirectorySeparatorChar);
                    string pkgName = parts[0];
                    AddPackageDir(Path.Combine(storeRoot, pkgName));
                    if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[1]))
                    {
                        if (!observedSubdirsByPackage.TryGetValue(pkgName, out var subdirs))
                        {
                            subdirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            observedSubdirsByPackage[pkgName] = subdirs;
                        }
                        subdirs.Add(parts[1]);
                    }
                }
            }
        }

        // 2. SoftwareComponent 子设备（Intel 等厂商常将 WSL UMD 置于独立组件驱动包中）
        foreach (string childId in Win32Api.GetDeviceChildren(normalizedInstanceId))
        {
            string compInfName = Win32Api.GetPresentSoftwareComponentInfPath(childId);
            if (string.IsNullOrWhiteSpace(compInfName)) continue;
            string compInfPath = Win32Api.GetInfDriverStoreLocation(compInfName);
            DirectoryInfo? compDir = new FileInfo(compInfPath).Directory;
            if (compDir == null || !compDir.Exists) continue;
            if (!string.Equals(compDir.Parent?.FullName.TrimEnd(Path.DirectorySeparatorChar), storeRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.Format(R.GpuDriverPackage_OutsideFileRepository, compInfPath));
            if (Elf64Inspector.DiscoverPackageExports([compDir.FullName], expectedMachine).Count > 0)
                AddPackageDir(compDir.FullName);
        }

        // 3. 主驱动 INF 激活安装节 CopyINF 引用的伴随包（含 NVIDIA/AMD 独立计算包）
        string primaryDirPath = Path.Combine(storeRoot, plan.PrimaryPackageName);
        IEnumerable<string> primaryInfs = Directory.EnumerateFiles(primaryDirPath, "*.inf", SearchOption.TopDirectoryOnly);
        if (!string.IsNullOrWhiteSpace(plan.PrimaryInfRelativePath))
        {
            string exactPrimaryInf = Path.Combine(primaryDirPath, plan.PrimaryInfRelativePath);
            if (File.Exists(exactPrimaryInf))
                primaryInfs = [exactPrimaryInf];
        }

        foreach (string primaryInf in primaryInfs)
        {
            foreach (string refEntry in ReadCopyInfReferences(primaryInf, plan.PrimaryInfSection, plan.PrimaryInfSectionExt, plan.PrimaryPackageName))
            {
                string leaf = Path.GetFileName(refEntry);
                string embeddedPath = Path.Combine(primaryDirPath, refEntry);
                string? embeddedHash = File.Exists(embeddedPath) ? ComputeSha256Hex(embeddedPath) : null;

                var candidates = new List<DirectoryInfo>();
                foreach (string dir in Directory.EnumerateDirectories(storeRoot, leaf + "_*", SearchOption.TopDirectoryOnly))
                {
                    string infInCandidate = Path.Combine(dir, leaf);
                    if (!File.Exists(infInCandidate)) continue;
                    if (GpuDriverClosureResolver.IsNonGpuHardwareClassInf(infInCandidate)) continue;
                    if (embeddedHash != null && !string.Equals(ComputeSha256Hex(infInCandidate), embeddedHash, StringComparison.OrdinalIgnoreCase))
                        continue;
                    candidates.Add(new DirectoryInfo(dir));
                }

                var withElf = candidates
                    .Where(c => Elf64Inspector.DiscoverPackageExports([c.FullName], expectedMachine).Count > 0)
                    .ToList();
                if (withElf.Count > 1 && plan.AllKnownPackageNames.Count > 0)
                {
                    var known = withElf
                        .Where(c => plan.AllKnownPackageNames.Contains(c.Name, StringComparer.OrdinalIgnoreCase))
                        .ToList();
                    if (known.Count == 1)
                        withElf = known;
                }

                if (withElf.Count > 1)
                    throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAmbiguousCompanion, refEntry));
                if (withElf.Count == 1)
                    AddPackageDir(withElf[0].FullName);
            }
        }

        IReadOnlyList<Elf64ExportMapping> linuxExports = Elf64Inspector.DiscoverPackageExports(packages.Values, expectedMachine);
        if (linuxExports.Count == 0)
            throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxNoHostUmd, card.Name));

        Dictionary<string, string>? scopeByPackage = null;
        foreach (var (pkgName, subdirs) in observedSubdirsByPackage)
        {
            if (subdirs.Count == 1)
            {
                scopeByPackage ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                scopeByPackage[pkgName] = subdirs.First();
            }
        }

        return new GpuLinuxRuntime(plan.PrimaryPackageName, packages, scopeByPackage);
    }

    internal static IReadOnlyDictionary<string, string> ReadWslFileMap(FileInfo infFile, string arch)
    {
        string targetDecoration = arch == "aarch64" ? "arm64" : "amd64";
        bool IsApplicableSection(string sectionName)
        {
            var m = InfArchSectionRegex.Match(sectionName);
            return !m.Success || string.Equals(m.Groups[1].Value, targetDecoration, StringComparison.OrdinalIgnoreCase);
        }

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        using var document = new DriverInfFile(infFile);
        foreach (string sectionName in document.ReadSectionNames())
        {
            if (!sectionName.StartsWith("DestinationDirs", StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsApplicableSection(sectionName)) continue;

            foreach (var (copySectionName, fields) in document.ReadKeyValueSection(sectionName))
            {
                if (string.IsNullOrWhiteSpace(copySectionName) || fields.Length < 2) continue;
                if (!string.Equals(fields[0].Trim(), "11", StringComparison.Ordinal)) continue;
                if (!DestDirsLxssRegex.IsMatch(fields[1].Trim())) continue;
                if (!IsApplicableSection(copySectionName)) continue;

                foreach (string[] copyRow in document.ReadListSection(copySectionName))
                {
                    if (copyRow.Length == 0) continue;
                    string rawDst = copyRow[0].Trim();
                    string dst;
                    string src;
                    if (rawDst.StartsWith('@') && (copyRow.Length < 2 || string.IsNullOrWhiteSpace(copyRow[1])))
                    {
                        dst = rawDst[1..].Trim();
                        src = dst;
                    }
                    else
                    {
                        dst = rawDst;
                        src = copyRow.Length > 1 && !string.IsNullOrWhiteSpace(copyRow[1])
                            ? copyRow[1].Trim()
                            : dst;
                    }

                    if (!SafeDriverFilenameRegex.IsMatch(dst) || !SafeDriverFilenameRegex.IsMatch(src)
                        || dst is "." or ".." || src is "." or "..")
                        throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxInvalidInfEntry, infFile.Name, string.Join(',', copyRow)));

                    if (aliases.TryGetValue(dst, out string? existingSrc) && !string.Equals(existingSrc, src, StringComparison.Ordinal))
                        throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, dst));
                    aliases[dst] = src;
                }
            }
        }
        return aliases;
    }

    internal static LinuxDriverStagePlan BuildDriverStagePlan(
        IReadOnlyList<LinuxAdapterDriverInput> adapters,
        string arch,
        bool keepWindowsFiles = false,
        CancellationToken cancellationToken = default)
    {
        ushort expectedMachine = LinuxGpuPvBundleService.GetExpectedElfMachine(arch);
        var copyMap = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var sameDirNames = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var allTargetElfs = new List<(string DestRelPosix, string SourceDir, Elf64BinaryInfo Info)>();
        var claims = new Dictionary<string, List<ScopedElfCandidate>>(StringComparer.Ordinal);
        var executables = new SortedSet<string>(StringComparer.Ordinal);
        var processedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Claim(string pubName, ScopedElfCandidate item)
        {
            if (!SafeDriverFilenameRegex.IsMatch(pubName) || pubName is "." or "..")
                throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, pubName));
            if (LinuxGpuPvBundleService.RequiredLibraries.Contains(pubName, StringComparer.Ordinal))
                throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, pubName));
            if (!claims.TryGetValue(pubName, out var list))
            {
                list = new List<ScopedElfCandidate>();
                claims[pubName] = list;
            }
            list.Add(item);
        }

        foreach (var adapter in adapters)
        {
            foreach (var (pkgName, rawPkgDir) in adapter.Packages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string pkgDir = Path.GetFullPath(rawPkgDir).TrimEnd(Path.DirectorySeparatorChar);
                string? scopePrefixPosix = null;
                if (adapter.ScopeByPackage != null &&
                    adapter.ScopeByPackage.TryGetValue(pkgName, out string? rawScope) &&
                    !string.IsNullOrWhiteSpace(rawScope))
                {
                    scopePrefixPosix = rawScope.Replace('\\', '/').Trim('/');
                }

                string scopeKey = $"{pkgName}::{scopePrefixPosix ?? "*"}";
                if (!processedScopes.Add(scopeKey))
                    continue;

                var infAliases = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string infPath in Directory.EnumerateFiles(pkgDir, "*.inf", SearchOption.TopDirectoryOnly))
                {
                    foreach (var (dst, src) in ReadWslFileMap(new FileInfo(infPath), arch))
                    {
                        if (infAliases.TryGetValue(dst, out string? prev) && !string.Equals(prev, src, StringComparison.Ordinal))
                            throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, dst));
                        infAliases[dst] = src;
                    }
                }

                var scopedElfs = new List<ScopedElfCandidate>();
                var scopedByFileName = new Dictionary<string, ScopedElfCandidate>(StringComparer.Ordinal);

                void WalkPackageDir(string currentDir)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (string filePath in Directory.EnumerateFiles(currentDir, "*", SearchOption.TopDirectoryOnly)
                                 .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                            continue;

                        string fileName = Path.GetFileName(filePath);
                        string relPosix = Path.GetRelativePath(pkgDir, filePath).Replace('\\', '/');
                        string destRelPosix = $"{pkgName}/{relPosix}";
                        bool inScope = string.IsNullOrEmpty(scopePrefixPosix) ||
                                       !relPosix.Contains('/') ||
                                       relPosix.Equals(scopePrefixPosix, StringComparison.OrdinalIgnoreCase) ||
                                       relPosix.StartsWith(scopePrefixPosix + "/", StringComparison.OrdinalIgnoreCase);

                        if (TryReadAnyElfMachine(filePath, out ushort? rawElfMachine))
                        {
                            if (Elf64Inspector.TryInspect(filePath, out Elf64BinaryInfo elfInfo) &&
                                elfInfo.Machine == expectedMachine &&
                                elfInfo.Type is Elf64Inspector.EtExec or Elf64Inspector.EtDyn)
                            {
                                copyMap[destRelPosix] = filePath;
                                string srcDir = Path.GetDirectoryName(filePath) ?? pkgDir;
                                if (!sameDirNames.TryGetValue(srcDir, out var dirSet))
                                {
                                    dirSet = new HashSet<string>(StringComparer.Ordinal);
                                    sameDirNames[srcDir] = dirSet;
                                }
                                dirSet.Add(fileName);
                                if (!string.IsNullOrEmpty(elfInfo.Soname))
                                    dirSet.Add(elfInfo.Soname!);

                                if (inScope)
                                {
                                    bool isSo = Elf64Inspector.IsSharedObjectFileName(fileName);
                                    bool isExec = elfInfo.Type == Elf64Inspector.EtExec ||
                                                  (!isSo && elfInfo.Type == Elf64Inspector.EtDyn &&
                                                   string.IsNullOrEmpty(elfInfo.Soname) &&
                                                   (elfInfo.HasProgramInterpreterOrPie || fileName is "nvidia-smi" or "nvidia-ngx-updater"));
                                    bool isLoader = LoaderFileRegex.IsMatch(fileName);
                                    var candidate = new ScopedElfCandidate(filePath, destRelPosix, fileName, elfInfo, isLoader, isExec);
                                    scopedElfs.Add(candidate);
                                    scopedByFileName.TryAdd(fileName, candidate);
                                    allTargetElfs.Add((destRelPosix, srcDir, elfInfo));
                                }
                            }
                            else if (!keepWindowsFiles && rawElfMachine is ushort em &&
                                     em is 3 or 40 or 62 or 164 or 183 or 243 && em != expectedMachine)
                            {
                                // 仅剔除异构宿主 CPU 与协处理器固件（如 EM_HEXAGON=164、EM_RISCV=243 GSP 固件），
                                // 对 GPU 设备着色器容器 ELF（EM_CUDA=190、EM_INTELGT=205、EM_AMDGPU=224）默认原样保留在 drivers/ 下。
                            }
                            else
                            {
                                copyMap[destRelPosix] = filePath;
                            }
                            continue;
                        }

                        if (!keepWindowsFiles)
                        {
                            string ext = Path.GetExtension(fileName);
                            bool isPreservedNgxDll = ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
                                                     fileName.Contains("nvngx", StringComparison.OrdinalIgnoreCase);
                            if (ext.Equals(".cat", StringComparison.OrdinalIgnoreCase) ||
                                ext.Equals(".pnf", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Equals("dxg_on_android.cab", StringComparison.OrdinalIgnoreCase) ||
                                (!isPreservedNgxDll && IsConfirmedWindowsPeFile(filePath)))
                            {
                                continue;
                            }
                        }

                        copyMap[destRelPosix] = filePath;
                    }

                    foreach (string subDir in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly)
                                 .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                            continue;
                        WalkPackageDir(subDir);
                    }
                }

                WalkPackageDir(pkgDir);

                var loaderSonames = new HashSet<string>(StringComparer.Ordinal);
                var loaderStems = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in scopedElfs.Where(e => e.IsLoader))
                {
                    if (!string.IsNullOrEmpty(item.Info.Soname))
                        loaderSonames.Add(item.Info.Soname!);
                    var m = LoaderFileRegex.Match(item.FileName);
                    if (m.Success)
                        loaderStems.Add(m.Groups[1].Value + ".so");
                }

                foreach (var (dstName, srcName) in infAliases)
                {
                    if (!scopedByFileName.TryGetValue(srcName, out var mappedItem))
                    {
                        string directPath = Path.Combine(pkgDir, srcName);
                        if (!File.Exists(directPath))
                            throw new FileNotFoundException(string.Format(R.Error_Gpu_LinuxMissingMappedFile, srcName, pkgName), directPath);
                        ushort[] allowed = Elf64Inspector.IsSharedObjectFileName(dstName) ? [3] : [2, 3];
                        LinuxGpuPvBundleService.AssertValidElf64File(directPath, expectedMachine, allowed, dstName);
                        Elf64Inspector.TryInspect(directPath, out Elf64BinaryInfo directInfo);
                        string directRel = $"{pkgName}/{Path.GetRelativePath(pkgDir, directPath).Replace('\\', '/')}";
                        copyMap[directRel] = directPath;
                        mappedItem = new ScopedElfCandidate(
                            directPath,
                            directRel,
                            Path.GetFileName(directPath),
                            directInfo,
                            LoaderFileRegex.IsMatch(Path.GetFileName(directPath)),
                            !Elf64Inspector.IsSharedObjectFileName(dstName));
                    }

                    bool shadowedByLoader = !mappedItem.IsLoader &&
                        (loaderSonames.Contains(dstName) ||
                         loaderStems.Any(ls => dstName.Equals(ls, StringComparison.Ordinal) || dstName.StartsWith(ls + ".", StringComparison.Ordinal)));
                    if (!shadowedByLoader)
                    {
                        Claim(dstName, mappedItem);
                        if (mappedItem.IsExecutableTool)
                            executables.Add(dstName);
                    }
                }

                foreach (var item in scopedElfs)
                {
                    if (item.IsExecutableTool)
                        executables.Add(item.FileName);

                    if (item.IsLoader)
                    {
                        Claim(item.FileName, item);
                        if (!string.IsNullOrEmpty(item.Info.Soname))
                            Claim(item.Info.Soname!, item);
                        var m = LoaderFileRegex.Match(item.FileName);
                        if (m.Success)
                        {
                            string stripped = m.Groups[1].Value + m.Groups[2].Value;
                            Claim(stripped, item);
                            Claim(m.Groups[1].Value + ".so", item);
                        }
                        continue;
                    }

                    bool shadowed = (!string.IsNullOrEmpty(item.Info.Soname) && loaderSonames.Contains(item.Info.Soname!)) ||
                                    loaderStems.Any(ls => item.FileName.Equals(ls, StringComparison.Ordinal) ||
                                                          item.FileName.StartsWith(ls + ".", StringComparison.Ordinal));
                    if (shadowed)
                        continue;

                    if (!LinuxGpuPvBundleService.RequiredLibraries.Contains(item.FileName, StringComparer.Ordinal))
                        Claim(item.FileName, item);
                    if (!string.IsNullOrEmpty(item.Info.Soname) &&
                        !LinuxGpuPvBundleService.RequiredLibraries.Contains(item.Info.Soname!, StringComparer.Ordinal))
                    {
                        Claim(item.Info.Soname!, item);
                    }
                }
            }
        }

        var links = new Dictionary<string, string>(StringComparer.Ordinal);
        var linkSourcePaths = new Dictionary<string, string>(StringComparer.Ordinal);
        var shaCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string GetCachedSha(string fullPath)
        {
            if (!shaCache.TryGetValue(fullPath, out string? hash))
            {
                hash = ComputeSha256Hex(fullPath);
                shaCache[fullPath] = hash;
            }
            return hash;
        }

        foreach (string pubName in claims.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var cands = claims[pubName];
            var loaders = cands.Where(c => c.IsLoader).ToList();
            var pool = loaders.Count > 0 ? loaders : cands;
            var hashes = pool.Select(c => GetCachedSha(c.SourceFullPath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (hashes.Count > 1)
                throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, pubName));

            var winner = pool.OrderBy(c => c.DestRelativePosix, StringComparer.Ordinal).First();
            links[pubName] = "../drivers/" + winner.DestRelativePosix;
            linkSourcePaths[pubName] = winner.SourceFullPath;
        }

        foreach (string stem in new[] { "libcuda.so", "libnvcuvid.so", "libnvidia-encode.so", "libnvidia-opticalflow.so", "libnvidia-ml.so" })
        {
            if (links.ContainsKey(stem)) continue;
            string? verKey = links.Keys
                .Where(k => k.StartsWith(stem + ".", StringComparison.Ordinal))
                .OrderBy(k => k.Length)
                .ThenBy(k => k, StringComparer.Ordinal)
                .FirstOrDefault();
            if (verKey != null)
            {
                links[stem] = links[verKey];
                linkSourcePaths[stem] = linkSourcePaths[verKey];
            }
        }

        // 校验所有入盘目标 ELF 的包内厂商 DT_NEEDED 依赖闭包
        foreach (var (destRelPosix, srcDir, elfInfo) in allTargetElfs)
        {
            var localBucket = sameDirNames.TryGetValue(srcDir, out var b) ? b : null;
            foreach (string dep in elfInfo.NeededLibraries)
            {
                if (links.ContainsKey(dep) ||
                    LinuxGpuPvBundleService.RequiredLibraries.Contains(dep, StringComparer.Ordinal) ||
                    (localBucket != null && localBucket.Contains(dep)) ||
                    IsGuestSystemLibraryName(dep))
                {
                    continue;
                }
                throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxMissingMappedFile, dep, destRelPosix));
            }
        }

        var copyEntries = copyMap
            .Select(kv => (SourceFullPath: kv.Value, DestRelativePosix: kv.Key))
            .ToArray();

        return new LinuxDriverStagePlan(copyEntries, links, linkSourcePaths, executables.ToArray());
    }

    internal static async Task<string> SynthesizeIsoAsync(
        Guid vmId,
        IReadOnlyList<HostGpuInfo> selectedGpus,
        string bundleZipPath,
        Action<int, string>? progress,
        CancellationToken cancellationToken)
    {
        string arch = LinuxGpuPvBundleService.GetTargetArchitecture();
        string stageRoot = Path.Combine(Path.GetTempPath(), $"exhyperv-gpupv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageRoot);

        try
        {
            string payloadDir = Path.Combine(stageRoot, "payload");
            progress?.Invoke(0, string.Format(R.Msg_Gpu_VerifyingBundlePct, 0));
            await LinuxGpuPvBundleService.ExtractAndVerifyAsync(
                bundleZipPath,
                payloadDir,
                arch,
                pct =>
                {
                    int mapped = pct * 45 / 100;
                    string phaseMsg = pct < 50
                        ? string.Format(R.Msg_Gpu_VerifyingBundlePct, pct * 2)
                        : string.Format(R.Msg_Gpu_SynthesizingIsoPct, mapped);
                    progress?.Invoke(mapped, phaseMsg);
                },
                cancellationToken).ConfigureAwait(false);

            string libDir = Path.Combine(payloadDir, "lib");
            string driversDir = Path.Combine(payloadDir, "drivers");
            Directory.CreateDirectory(libDir);
            Directory.CreateDirectory(driversDir);

            var adapterManifests = new List<LinuxIsoAdapterEntry>();
            var adapterInputs = new List<LinuxAdapterDriverInput>(selectedGpus.Count);

            await Task.Run(() =>
            {
                for (int gpuIdx = 0; gpuIdx < selectedGpus.Count; gpuIdx++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    HostGpuInfo card = selectedGpus[gpuIdx];
                    progress?.Invoke(45 + gpuIdx * 10 / Math.Max(1, selectedGpus.Count),
                        string.Format(R.Msg_Gpu_SynthesizingIsoPct, 45 + gpuIdx * 10 / Math.Max(1, selectedGpus.Count)));

                    GpuLinuxRuntime runtime = ResolveHostGpuRuntime(card, arch);
                    adapterInputs.Add(new LinuxAdapterDriverInput(card.Name, runtime.Packages, runtime.ScopeByPackage));
                    adapterManifests.Add(new LinuxIsoAdapterEntry
                    {
                        Name = card.Name,
                        Device = card.InstanceId,
                        Version = card.DriverVersion,
                        Package = runtime.PrimaryPackageName
                    });
                }

                LinuxDriverStagePlan stagePlan = BuildDriverStagePlan(adapterInputs, arch, keepWindowsFiles: false, cancellationToken);
                foreach (var (srcPath, destRelPosix) in stagePlan.CopyEntries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string dstPath = Path.Combine(driversDir, destRelPosix.Replace('/', Path.DirectorySeparatorChar));
                    string? dstParent = Path.GetDirectoryName(dstPath);
                    if (!string.IsNullOrEmpty(dstParent))
                        Directory.CreateDirectory(dstParent);
                    File.Copy(srcPath, dstPath, overwrite: true);
                }

                string guestCliPath = Path.Combine(payloadDir, "guest", "gpupv-guest");
                bool guestSupportsLinks = File.Exists(guestCliPath) &&
                    File.ReadAllText(guestCliPath, Encoding.UTF8).Contains("materialize_driver_links", StringComparison.Ordinal);
                if (!guestSupportsLinks)
                {
                    foreach (var (pubName, srcPath) in stagePlan.LinkSourcePaths)
                        AddDriverFileStrict(srcPath, libDir, pubName);
                }

                progress?.Invoke(72, string.Format(R.Msg_Gpu_SynthesizingIsoPct, 72));
                var deviceManifest = new LinuxIsoDeviceManifest
                {
                    SchemaVersion = 1,
                    Arch = arch,
                    Adapters = adapterManifests,
                    Links = stagePlan.Links,
                    Executables = stagePlan.Executables
                };
                string deviceJson = JsonSerializer.Serialize(deviceManifest, CoreJson.Default.LinuxIsoDeviceManifest);
                File.WriteAllText(Path.Combine(payloadDir, "device.json"), deviceJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                string setupPath = Path.Combine(payloadDir, "setup");
                if (!File.Exists(setupPath))
                {
                    File.WriteAllText(
                        setupPath,
                        "#!/bin/sh\nexec sh \"$(dirname \"$0\")/guest/setup\" \"$@\"\n",
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }, cancellationToken).ConfigureAwait(false);

            string targetIsoPath = await ResolveIsoDestinationPathAsync(vmId).ConfigureAwait(false);
            string targetDir = Path.GetDirectoryName(targetIsoPath)!;
            Directory.CreateDirectory(targetDir);
            string partIsoPath = Path.Combine(targetDir, $"{Path.GetFileNameWithoutExtension(targetIsoPath)}.{Guid.NewGuid():N}.part");

            try
            {
                await Task.Run(() =>
                {
                    IsoBuilderService.BuildUdfIso(
                        [new IsoDirectorySource(payloadDir, string.Empty)],
                        partIsoPath,
                        LinuxGpuPvBundleService.IsoVolumeLabel,
                        pct => progress?.Invoke(75 + pct * 25 / 100, string.Format(R.Msg_Gpu_SynthesizingIsoPct, 75 + pct * 25 / 100)),
                        forceUdfOnly: true,
                        cancellationToken);
                }, cancellationToken).ConfigureAwait(false);

                File.Move(partIsoPath, targetIsoPath, overwrite: true);
                EnsureHyperVReadAccess(targetIsoPath);
                progress?.Invoke(100, string.Format(R.Msg_Gpu_SynthesizingIsoPct, 100));
                return targetIsoPath;
            }
            catch
            {
                try { if (File.Exists(partIsoPath)) File.Delete(partIsoPath); } catch { }
                throw;
            }
        }
        finally
        {
            try { if (Directory.Exists(stageRoot)) Directory.Delete(stageRoot, recursive: true); } catch { }
        }
    }

    internal static async Task MountIsoToVmAsync(Guid vmId, string isoPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(isoPath) || !File.Exists(isoPath))
            throw new FileNotFoundException(R.Error_Storage_FileNotExist, isoPath);

        string fullIsoPath = Path.GetFullPath(isoPath);
        EnsureHyperVReadAccess(fullIsoPath);

        await MountIsoCoreAsync(vmId, fullIsoPath, VmStorageService.GetVmStorageItemsAsync,
            VmStorageService.ModifyDvdDrivePathAsync).ConfigureAwait(false);
    }

    internal static async Task MountIsoCoreAsync(Guid vmId, string fullIsoPath,
        Func<Guid, Task<ApiResponse<List<VmStorageAttachment>>>> readStorage,
        Func<Guid, VmStorageAttachment, string, Task<ApiResponse>> changeMedia)
    {
        var itemsResponse = await readStorage(vmId).ConfigureAwait(false);
        OperationOutcomeUnknownException.ThrowIfUnknown(itemsResponse);
        if (!itemsResponse.HasData)
            throw new InvalidOperationException(itemsResponse.Error, itemsResponse.Exception);

        var items = itemsResponse.Data!;
        var virtualDvds = items
            .Where(item => item.DriveType == "DvdDrive" && item.DiskType == "Virtual")
            .ToList();

        // 1. 若已有搭载 GPUPV ISO（含当前每 VM 命名或旧版共享 exhyperv-gpupv.iso）的虚拟光驱，直接替换或确认路径。
        string targetFileName = Path.GetFileName(fullIsoPath);
        var existingGpupvDvd = virtualDvds.FirstOrDefault(d =>
            !string.IsNullOrWhiteSpace(d.PathOrDiskNumber)
            && (string.Equals(Path.GetFileName(d.PathOrDiskNumber), targetFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(d.PathOrDiskNumber), "exhyperv-gpupv.iso", StringComparison.OrdinalIgnoreCase)));
        if (existingGpupvDvd != null)
        {
            if (string.Equals(Path.GetFullPath(existingGpupvDvd.PathOrDiskNumber), fullIsoPath, StringComparison.OrdinalIgnoreCase))
                return;
            var swapExisting = await changeMedia(vmId, existingGpupvDvd, fullIsoPath).ConfigureAwait(false);
            OperationOutcomeUnknownException.ThrowIfUnknown(swapExisting);
            if (!swapExisting.Success)
                throw new InvalidOperationException(swapExisting.Error, swapExisting.Exception);
            return;
        }

        // 2. 优先复用空的虚拟光驱槽位，避免占用原有系统安装镜像光驱。
        var emptyDvd = virtualDvds.FirstOrDefault(d => string.IsNullOrWhiteSpace(d.PathOrDiskNumber));
        if (emptyDvd != null)
        {
            var insertResult = await changeMedia(vmId, emptyDvd, fullIsoPath).ConfigureAwait(false);
            OperationOutcomeUnknownException.ThrowIfUnknown(insertResult);
            if (!insertResult.Success)
                throw new InvalidOperationException(insertResult.Error, insertResult.Exception);
            return;
        }

        // 3. 其次尝试新挂载一个虚拟光驱。
        var configState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
        OperationOutcomeUnknownException.ThrowIfUnknown(configState);
        if (!configState.HasData)
            throw new InvalidOperationException(configState.Error, configState.Exception);

        var slotPlan = VmStorageService.GetBestSlot(
            configState.Data!.Generation,
            !configState.Data.IsPoweredOff,
            "DvdDrive",
            items);
        if (slotPlan.Slot != null)
        {
            var addResult = await VmStorageService.AddDriveAsync(vmId, new VmStorageAddRequest
            {
                ControllerType = slotPlan.Slot.ControllerType,
                ControllerNumber = slotPlan.Slot.ControllerNumber,
                Location = slotPlan.Slot.Location,
                DriveType = "DvdDrive",
                PathOrNumber = fullIsoPath
            }).ConfigureAwait(false);
            OperationOutcomeUnknownException.ThrowIfUnknown(addResult);
            if (!addResult.Success)
                throw new InvalidOperationException(addResult.Error, addResult.Exception);
            return;
        }

        // 4. 若无空闲槽位但存在现有虚拟光驱，回退替换首个虚拟光驱介质。
        if (virtualDvds.Count > 0)
        {
            var replaceResult = await changeMedia(vmId, virtualDvds[0], fullIsoPath).ConfigureAwait(false);
            OperationOutcomeUnknownException.ThrowIfUnknown(replaceResult);
            if (!replaceResult.Success)
                throw new InvalidOperationException(replaceResult.Error, replaceResult.Exception);
            return;
        }

        throw new InvalidOperationException(string.IsNullOrWhiteSpace(slotPlan.Error) ? R.Error_Storage_NoSlots : slotPlan.Error);
    }

    internal static string BuildIsoDestinationPath(Guid vmId, string? configurationDataRoot, string fallbackCommonFolder)
    {
        if (!string.IsNullOrWhiteSpace(configurationDataRoot) && Directory.Exists(configurationDataRoot))
            return Path.Combine(configurationDataRoot, $"exhyperv-gpupv-{vmId:D}.iso");
        return Path.Combine(fallbackCommonFolder, $"{vmId:D}.iso");
    }

    private static async Task<string> ResolveIsoDestinationPathAsync(Guid vmId)
    {
        var configRoot = await WmiApi.QueryFirstAsync(
            $"SELECT ConfigurationDataRoot FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
            obj => obj["ConfigurationDataRoot"]?.ToString() ?? string.Empty).ConfigureAwait(false);

        string commonFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ExHyperV",
            "gpupv-iso");
        return BuildIsoDestinationPath(vmId, configRoot.HasData ? configRoot.Data : null, commonFolder);
    }

    private static void EnsureHyperVReadAccess(string filePath)
    {
        try
        {
            lock (IsoAclLock)
            {
                var file = new FileInfo(filePath);
                if (!file.Exists) return;
                FileSecurity security = file.GetAccessControl(AccessControlSections.Access);
                bool hasRule = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .OfType<FileSystemAccessRule>()
                    .Any(r => r.AccessControlType == AccessControlType.Allow
                        && HyperVVirtualMachinesSid.Equals(r.IdentityReference)
                        && (r.FileSystemRights & FileSystemRights.ReadData) != 0);
                if (!hasRule)
                {
                    security.AddAccessRule(new FileSystemAccessRule(
                        HyperVVirtualMachinesSid,
                        FileSystemRights.Read,
                        AccessControlType.Allow));
                    file.SetAccessControl(security);
                }
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("LinuxGpuPvIsoAclWarning", error: ex);
        }
    }

    private static void AddDriverFileStrict(string sourcePath, string destinationDirectory, string fileName)
    {
        if (!SafeDriverFilenameRegex.IsMatch(fileName) || fileName is "." or "..")
            throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, fileName));

        string dst = Path.Combine(destinationDirectory, fileName);
        if (File.Exists(dst))
        {
            if (!string.Equals(ComputeSha256Hex(dst), ComputeSha256Hex(sourcePath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.Format(R.Error_Gpu_LinuxAliasConflict, fileName));
            return;
        }
        File.Copy(sourcePath, dst);
    }

    private static IReadOnlyList<string> ReadCopyInfReferences(
        string infPath,
        string? activeSection = null,
        string? activeSectionExt = null,
        string? packageName = null)
    {
        var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var document = new DriverInfFile(new FileInfo(infPath));
        var localSections = document.ReadSectionNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> rootSections = GpuDriverPackageResolver.ResolveActiveInfSections(
            localSections,
            activeSection,
            activeSectionExt,
            packageName);
        IReadOnlyList<string> sections = GpuDriverPackageResolver.ExpandSectionsWithLocalNeeds(
            document,
            rootSections,
            packageName,
            activeSectionExt);

        foreach (string section in sections)
        {
            foreach ((string key, string[] fields) in document.ReadKeyValueSection(section))
            {
                if (!key.Equals("CopyINF", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string raw in fields)
                {
                    string cleaned = raw.Trim().Replace('/', '\\');
                    if (cleaned.Length == 0 || Path.IsPathRooted(cleaned)
                        || cleaned.Split('\\').Contains("..", StringComparer.Ordinal))
                        continue;
                    if (CopyInfNameRegex.IsMatch(cleaned))
                        refs.Add(cleaned);
                }
            }
        }
        return refs.ToArray();
    }

    private static bool TryReadAnyElfMachine(string filePath, out ushort? elfMachine)
    {
        elfMachine = null;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 4) return false;
            Span<byte> head = stackalloc byte[20];
            int toRead = (int)Math.Min(20, fs.Length);
            if (!ReadExactSpan(fs, head[..toRead])) return false;
            if (head[0] != 0x7F || head[1] != (byte)'E' || head[2] != (byte)'L' || head[3] != (byte)'F')
                return false;
            if (toRead >= 20)
            {
                elfMachine = head[5] == 2
                    ? (ushort)((head[18] << 8) | head[19])
                    : BitConverter.ToUInt16(head[18..20]);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadExactSpan(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer[total..]);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    private static string ComputeSha256Hex(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
