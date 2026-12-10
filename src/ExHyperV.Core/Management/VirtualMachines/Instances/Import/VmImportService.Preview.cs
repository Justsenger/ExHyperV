using System.Buffers.Binary;
using System.IO;
using ZipArchive = ExHyperV.Tools.CoreZipArchive;
using ZipArchiveEntry = ExHyperV.Tools.CoreZipArchive.CoreZipEntry;
using System.Management;
using System.Text.RegularExpressions;
using ExHyperV.Models;
using ExHyperV.Tools;
using ExHyperV.Vmcx;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    // Preview issues block the existing import action; callers must prepare a new
    // preview after resolving them. Native validation still runs before realization.
    /// <summary>检查预览集合是否为空或包含阻止导入的兼容性问题。</summary>
    /// <param name="previews">待校验的单机预览集合。</param>
    /// <returns>首个阻止继续的说明；可进入下一阶段时为 null。修复源问题后需要重新生成预览。</returns>
    public static string? GetPreviewError(IEnumerable<VmImportPreview> previews)
    {
        bool any = false;
        foreach (VmImportPreview preview in previews)
        {
            any = true;
            if (preview.CompatibilityIssues.Count > 0)
            {
                string error = string.Join(Environment.NewLine, preview.CompatibilityIssues);
                return string.IsNullOrWhiteSpace(error) ? Properties.Resources.VmImport_Failed : error;
            }
        }
        return any ? null : SR.VmImport_PreviewUnavailable;
    }
    private static readonly Regex VmcxDiskPathRegex = new(
        @"^/configuration/_[^/]+_/controller(?<controller>\d+)/drive(?<drive>\d+)/pathname$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed record SourceLayout(
        string SourceRoot,
        string MainConfigurationPath,
        string SnapshotFolder,
        string? TemporaryRoot,
        string? ZipRootPrefix,
        string? MainConfigurationEntry,
        IReadOnlyDictionary<string, long>? ArchiveEntries);
    private sealed record VmcxDiskReference(string ConfiguredPath, string Controller);
    private sealed record VmcxPreviewData(
        string Name,
        Guid Guid,
        int Generation,
        string ConfigurationVersion,
        DateTime Created,
        string OsType,
        int ProcessorCount,
        ulong StartupMemoryMiB,
        IReadOnlyList<VmcxDiskReference> Disks,
        IReadOnlyList<Guid> SourceSwitchIds);

    /// <summary>解析目录或 ZIP 中的虚拟机配置，生成待导入预览及拥有暂存资源的批次。</summary>
    /// <param name="sourcePath">包含导出配置的目录或 ZIP 文件路径。</param>
    /// <param name="placementMode">在原目录就地导入或复制到新位置；ZIP 不支持原目录模式。</param>
    /// <param name="progress">可选的预览扫描计数回调，Current 为已处理数量，Total 为总数。</param>
    /// <param name="cancellationToken">协作取消令牌；默认不请求取消。取消不撤销已完成的主机或文件修改。</param>
    /// <returns>Success 表示预览是否准备完成；Batch 非 null 时始终由调用方管理，失败时也应检查清理结果并保留待重试对象。ZIP 不支持原目录就地导入。</returns>
    public static Task<VmImportPreparationResult> PreparePreviewsAsync(
        string sourcePath,
        VmImportPlacementMode placementMode,
        IProgress<(int Current, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
        => PreparePreviewsAsync(sourcePath, new VmImportArchiveOptions(), placementMode, progress, cancellationToken);

    /// <summary>使用指定的 ZIP 密码、解压额度和预览工作目录准备导入预览。</summary>
    /// <param name="sourcePath">包含导出配置的目录或 ZIP 文件路径。</param>
    /// <param name="archiveOptions">ZIP 读取选项，贯穿预览和后续导入；目录来源不使用这些选项。一个批次的各单机会话共享累计额度。</param>
    /// <param name="placementMode">文件放置方式；ZIP 只能复制到目标目录。</param>
    /// <param name="progress">预览处理计数；null 不通知。</param>
    /// <param name="cancellationToken">取消预览准备；已创建的工作文件仍按批次清理规则处理。</param>
    /// <returns>预览批次或失败信息；密码、加密方式和额度失败可从 Result.Exception 取得 VmImportArchiveException。失败时也应检查并释放 Batch。</returns>
    /// <remarks>支持未加密 ZIP 及 AES-128/AES-256 ZIP。预览校验配置条目并读取磁盘头，整盘内容与 AES 认证在解压时校验。密码缺失或错误时，释放失败批次后重新准备；密码引用随批次释放。</remarks>
    public static async Task<VmImportPreparationResult> PreparePreviewsAsync(
        string sourcePath,
        VmImportArchiveOptions archiveOptions,
        VmImportPlacementMode placementMode,
        IProgress<(int Current, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
        => await PreparePreviewsCoreAsync(sourcePath, archiveOptions, placementMode, VmcxMetadata.ReadSnapshot, progress, cancellationToken);

    internal static async Task<VmImportPreparationResult> PreparePreviewsCoreAsync(
        string sourcePath, VmImportArchiveOptions archiveOptions, VmImportPlacementMode placementMode,
        Func<string, List<VmcxNode>> readSnapshot, IProgress<(int Current, int Total)>? progress,
        CancellationToken cancellationToken)
    {
        VmImportBatchSession? batch = null;
        try
        {
            ArgumentNullException.ThrowIfNull(archiveOptions);
            if (string.IsNullOrWhiteSpace(sourcePath))
                return new(ApiResponse.Fail(SR.VmImport_SourceRequired), null);
            if (!Enum.IsDefined(placementMode))
                return new(ApiResponse.Fail(SR.VmImport_InvalidPlacementMode, kind: ApiErrorKind.InvalidArgument), null);

            VmImportSourceKind kind = File.Exists(sourcePath)
                && string.Equals(Path.GetExtension(sourcePath), ".zip", StringComparison.OrdinalIgnoreCase)
                    ? VmImportSourceKind.Zip
                    : VmImportSourceKind.Folder;

            if (kind == VmImportSourceKind.Zip && placementMode == VmImportPlacementMode.ExistingDirectory)
                return new(ApiResponse.Fail(SR.VmImport_ZipRequiresHostDirectory), null);

            cancellationToken.ThrowIfCancellationRequested();
            batch = new VmImportBatchSession
            {
                SourcePath = sourcePath,
                SourceKind = kind,
                PlacementMode = placementMode,
                ArchiveContext = kind == VmImportSourceKind.Zip ? new ImportArchiveContext(archiveOptions) : null
            };

            string? zipPath = kind == VmImportSourceKind.Zip ? Path.GetFullPath(sourcePath) : null;
            using var archiveSource = zipPath != null ? OpenImportReadGuard(zipPath) : null;
            if (archiveSource != null)
            {
                batch.ArchiveContext!.PreviewSource = (
                    zipPath!, HostDiskResource.Image(archiveSource.SafeFileHandle),
                    await HashZipSourceAsync(archiveSource, cancellationToken));
            }
            IReadOnlyList<SourceLayout> layouts = kind == VmImportSourceKind.Zip
                ? await PrepareZipLayoutsAsync(archiveSource!, batch, cancellationToken)
                : PrepareFolderLayouts(sourcePath);

            var sessions = new List<VmImportSession>(layouts.Count);
            for (int index = 0; index < layouts.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report((index + 1, layouts.Count));
                VmImportSession session = await PrepareSessionAsync(
                    batch,
                    layouts[index],
                    archiveSource,
                    readSnapshot,
                    cancellationToken);
                sessions.Add(session);
                batch.VirtualMachines = sessions.AsReadOnly();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new(ApiResponse.Ok(), batch);
        }
        catch (Exception ex)
        {
            if (batch != null)
            {
                try { await batch.DisposeAsync(); }
                catch (Exception cleanupError) { batch.RecordCleanupFailure(cleanupError); }
            }
            return new(ApiResponse.Fail(ex.Message, -1, ApiErrorSource.None, ex,
                ex is OperationCanceledException ? ApiErrorKind.Cancelled : ex is ArgumentException ? ApiErrorKind.InvalidArgument : ApiErrorKind.OperationFailed), batch);
        }
    }

    private static async Task<VmImportSession> PrepareSessionAsync(
        VmImportBatchSession batch,
        SourceLayout layout,
        FileStream? archiveSource,
        Func<string, List<VmcxNode>> readSnapshot,
        CancellationToken cancellationToken)
    {
        using var previewGuard = archiveSource != null ? OpenImportReadGuard(layout.MainConfigurationPath) : null;
        if (previewGuard != null && HostDiskResource.Image(previewGuard.SafeFileHandle)
            != batch.OwnedPathIdentities[layout.MainConfigurationPath].Identity)
            throw new IOException(SR.VmImport_ZipStagingCommitFailed);
        VmcxPreviewData data = await ReadVmcxPreviewAsync(layout.MainConfigurationPath, readSnapshot, cancellationToken);
        Guid originalGuid = data.Guid != Guid.Empty
            ? data.Guid
            : TryReadGuidFromConfigurationName(layout.MainConfigurationPath);
        var preview = new VmImportPreview
        {
            Name = data.Name,
            OriginalGuid = originalGuid,
            SourceSwitchIds = Array.AsReadOnly(data.SourceSwitchIds.ToArray()),
            Generation = data.Generation,
            ConfigurationVersion = data.ConfigurationVersion,
            Created = data.Created,
            OsType = data.OsType,
            ProcessorCount = data.ProcessorCount,
            StartupMemoryMiB = data.StartupMemoryMiB
        };
        var session = new VmImportSession
        {
            SourcePath = batch.SourcePath,
            SourceKind = batch.SourceKind,
            PlacementMode = batch.PlacementMode,
            SourceRoot = layout.SourceRoot,
            MainConfigurationPath = layout.MainConfigurationPath,
            SnapshotFolder = layout.SnapshotFolder,
            TemporaryRoot = layout.TemporaryRoot,
            OwnsTemporaryRoot = false,
            ZipRootPrefix = layout.ZipRootPrefix,
            MainConfigurationEntry = layout.MainConfigurationEntry,
            ArchiveEntries = layout.ArchiveEntries,
            ArchiveContext = batch.ArchiveContext,
            Preview = preview
        };

        await PopulateDiskPreviewsAsync(session, data.Disks, archiveSource, cancellationToken);

        return session;
    }

    private static IReadOnlyList<SourceLayout> PrepareFolderLayouts(string sourcePath)
    {
        if (!Directory.Exists(sourcePath))
            throw new DirectoryNotFoundException(SR.VmImport_SelectedFolderNotFound);

        string fullRoot = Path.GetFullPath(sourcePath);
        EnsureDirectoryTreeNoReparse(fullRoot);
        string[] candidates = Directory.GetFiles(fullRoot, "*.vmcx", SearchOption.AllDirectories)
            .Where(IsMainConfigurationPath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
            throw new InvalidDataException(SR.VmImport_FolderConfigFileNotFound);

        return candidates
            .Select(main =>
            {
                string root = Directory.GetParent(Path.GetDirectoryName(main)!)?.FullName ?? fullRoot;
                return new SourceLayout(root, main, root, null, null, null, null);
            })
            .ToArray();
    }

    private static Task<VmcxPreviewData> ReadVmcxPreviewAsync(
        string configurationPath,
        Func<string, List<VmcxNode>> readSnapshot,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<VmcxNode> nodes = readSnapshot(configurationPath);
            IReadOnlyDictionary<string, string> hostOnlyItems = VmcxMetadata.ReadHostOnlyItems(nodes);
            hostOnlyItems.TryGetValue(VmMetadataService.OsTypeKey, out string? osType);
            Dictionary<string, VmcxNode> values = nodes
                .Where(node => node.IsValue)
                .GroupBy(node => node.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            string ReadString(string path)
                => values.TryGetValue(path, out VmcxNode node) ? node.Value ?? string.Empty : string.Empty;
            long ReadInteger(string path, long fallback = 0)
                => values.TryGetValue(path, out VmcxNode node)
                   && long.TryParse(node.Value, out long value)
                    ? value
                    : fallback;

            string name = ReadString("/configuration/properties/name");
            if (string.IsNullOrWhiteSpace(name))
            {
                DirectoryInfo? virtualMachines = Directory.GetParent(Path.GetDirectoryName(configurationPath)!);
                name = virtualMachines?.Parent?.Name
                       ?? Path.GetFileNameWithoutExtension(configurationPath);
            }

            Guid guid = Guid.TryParse(ReadString("/configuration/properties/global_id"), out Guid parsedGuid)
                ? parsedGuid
                : TryReadGuidFromConfigurationName(configurationPath);

            long subtype = ReadInteger("/configuration/properties/subtype", -1);
            bool hasGen2Firmware = values.ContainsKey(
                "/configuration/_ac6b8dc1-3257-4a70-b1b2-a9c9215659ad_/secure_boot_enabled");
            int generation = subtype switch
            {
                0 => 1,
                1 => 2,
                _ => hasGen2Firmware ? 2 : 1
            };

            long packedVersion = ReadInteger("/configuration/properties/version");
            string configurationVersion = packedVersion > 0
                ? $"{(packedVersion >> 8) & 0xffff}.{packedVersion & 0xff}"
                : string.Empty;

            DateTime created = DateTime.MinValue;
            string creationText = ReadString("/configuration/properties/creation_time");
            if (!string.IsNullOrWhiteSpace(creationText))
            {
                try
                {
                    byte[] raw = Convert.FromBase64String(creationText);
                    if (raw.Length >= sizeof(long))
                    {
                        long fileTime = BinaryPrimitives.ReadInt64LittleEndian(raw);
                        if (fileTime > 0) created = DateTime.FromFileTimeUtc(fileTime).ToLocalTime();
                    }
                }
                catch (ArgumentOutOfRangeException) { }
                catch (FormatException) { }
            }

            VmcxDiskReference[] disks = values.Values
                .Select(node => (Node: node, Match: VmcxDiskPathRegex.Match(node.Path)))
                .Where(item => item.Match.Success
                               && !string.IsNullOrWhiteSpace(item.Node.Value)
                               && DiskExtensions.Contains(
                                   Path.GetExtension(item.Node.Value),
                                   StringComparer.OrdinalIgnoreCase))
                .OrderBy(item => int.Parse(item.Match.Groups["controller"].Value))
                .ThenBy(item => int.Parse(item.Match.Groups["drive"].Value))
                .Select(item => new VmcxDiskReference(
                    item.Node.Value,
                    $"{item.Match.Groups["controller"].Value}:{item.Match.Groups["drive"].Value}"))
                .ToArray();

            return new VmcxPreviewData(
                name,
                guid,
                generation,
                configurationVersion,
                created,
                OsImages.Canonical(osType),
                checked((int)Math.Max(0, ReadInteger("/configuration/settings/processors/count"))),
                checked((ulong)Math.Max(0, ReadInteger("/configuration/settings/memory/bank/size"))),
                disks,
                values.Values.Where(node => Regex.IsMatch(node.Path,
                    @"^/configuration/_[^/]+_/SwitchName$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    .Select(node => Guid.TryParse(node.Value, out Guid id) ? id : Guid.Empty)
                    .Where(id => id != Guid.Empty).Distinct().Order().ToArray());
        }, cancellationToken);
    }

    private static async Task PopulateDiskPreviewsAsync(
        VmImportSession session,
        IReadOnlyList<VmcxDiskReference> references,
        FileStream? archiveSource,
        CancellationToken cancellationToken)
    {
        if (references.Count == 0) return;

        if (session.SourceKind == VmImportSourceKind.Zip)
        {
            archiveSource!.Position = 0;
            var context = session.ArchiveContext!;
            using var archive = new ZipArchive(archiveSource, context.Password, context, leaveOpen: true);
            Dictionary<string, ZipArchiveEntry> entries = ValidateArchiveEntries(archive)
                .Where(entry => !string.IsNullOrEmpty(entry.Name))
                .ToDictionary(
                    entry => NormalizeEntryName(entry.FullName),
                    entry => entry,
                    StringComparer.OrdinalIgnoreCase);

            foreach (VmcxDiskReference reference in references)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ZipArchiveEntry? entry = null;
                bool found = TryFindArchiveDiskEntry(
                    session,
                    reference.ConfiguredPath,
                    null,
                    out string? entryName)
                    && entryName != null
                    && entries.TryGetValue(entryName, out entry);

                if (!found || entry == null)
                {
                    session.Preview.AddDisk(CreateMissingDiskPreview(reference));
                    session.Preview.AddIssue(
                        SR.VmImport_VirtualDiskPathNotFound(Path.GetFileName(reference.ConfiguredPath)));
                    continue;
                }

                VhdMetadata metadata;
                try
                {
                    metadata = await ReadArchiveDiskMetadataAsync(
                        entry,
                        cancellationToken);
                    await ValidateArchiveParentChainAsync(
                        session,
                        entryName!,
                        metadata.ParentPath,
                        entries,
                        cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    session.Preview.AddDisk(CreateMissingDiskPreview(reference));
                    session.Preview.AddIssue(ex.Message);
                    continue;
                }

                session.Preview.AddDisk(new VmImportDiskPreview
                {
                    Name = Path.GetFileName(entry.FullName),
                    SourcePath = entry.FullName,
                    Controller = reference.Controller,
                    Format = metadata.Format,
                    Type = metadata.Type,
                    VirtualSize = metadata.VirtualSize == 0
                        ? checked((ulong)entry.Length)
                        : metadata.VirtualSize,
                    ActualSize = entry.Length,
                    ParentPath = metadata.ParentPath,
                    Exists = true
                });
            }

            return;
        }

        foreach (VmcxDiskReference reference in references)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sourcePath = ResolveSourceDiskPath(session, reference.ConfiguredPath);
            if (!File.Exists(sourcePath)
                || (session.PlacementMode == VmImportPlacementMode.HostDirectories && !IsWithinAllowedHostCopyRoots(session, sourcePath)))
            {
                session.Preview.AddDisk(CreateMissingDiskPreview(reference));
                session.Preview.AddIssue(
                    SR.VmImport_VirtualDiskPathNotFound(Path.GetFileName(reference.ConfiguredPath)));
                continue;
            }

            VhdMetadata metadata;
            long actualSize;
            try
            {
                EnsureVerifiedDiskFile(sourcePath, requireSingleLink: session.PlacementMode == VmImportPlacementMode.HostDirectories);
                metadata = await ReadLocalVhdMetadataAsync(sourcePath, cancellationToken);
                await ValidateFolderDiskChainAsync(
                    session,
                    sourcePath,
                    metadata.ParentPath,
                    requireSingleLink: session.PlacementMode == VmImportPlacementMode.HostDirectories,
                    cancellationToken);
                actualSize = new FileInfo(sourcePath).Length;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                session.Preview.AddDisk(CreateMissingDiskPreview(reference));
                session.Preview.AddIssue(ex.Message);
                continue;
            }

            session.Preview.AddDisk(new VmImportDiskPreview
            {
                Name = Path.GetFileName(sourcePath),
                SourcePath = sourcePath,
                Controller = reference.Controller,
                Format = metadata.Format,
                Type = metadata.Type,
                VirtualSize = metadata.VirtualSize == 0
                    ? checked((ulong)actualSize)
                    : metadata.VirtualSize,
                ActualSize = actualSize,
                ParentPath = metadata.ParentPath,
                Exists = true
            });
        }
    }

    private static VmImportDiskPreview CreateMissingDiskPreview(VmcxDiskReference reference) => new()
    {
        Name = Path.GetFileName(reference.ConfiguredPath),
        SourcePath = reference.ConfiguredPath,
        Controller = reference.Controller,
        Format = Path.GetExtension(reference.ConfiguredPath).TrimStart('.').ToUpperInvariant(),
        Exists = false
    };

    private static async Task<HashSet<Guid>> GetUsedVmGuidsAsync()
    {
        var result = new HashSet<Guid>();
        var realized = await WmiApi.QueryAsync(
            "SELECT Name FROM Msvm_ComputerSystem",
            obj => obj["Name"]?.ToString() ?? string.Empty);
        if (!realized.Success) throw new InvalidOperationException(realized.Error);
        foreach (string value in realized.Data ?? [])
            if (Guid.TryParse(value, out Guid guid)) result.Add(guid);

        var planned = await WmiApi.QueryAsync(
            "SELECT Name FROM Msvm_PlannedComputerSystem",
            obj => obj["Name"]?.ToString() ?? string.Empty);
        if (!planned.Success) throw new InvalidOperationException(planned.Error);
        foreach (string value in planned.Data ?? [])
            if (Guid.TryParse(value, out Guid guid)) result.Add(guid);
        return result;
    }

    private static async Task<IReadOnlyDictionary<Guid, string>> GetAvailableSwitchesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var switches = await WmiApi.QueryAsync(
            "SELECT * FROM Msvm_VirtualEthernetSwitch",
            obj => new { Id = obj["Name"]?.ToString() ?? string.Empty, Path = obj.Path.Path });
        if (!switches.Success) throw new InvalidOperationException(switches.Error);
        var result = new Dictionary<Guid, string>();
        foreach (var item in switches.Data ?? [])
        {
            if (!Guid.TryParse(item.Id, out Guid id) || id == Guid.Empty || string.IsNullOrWhiteSpace(item.Path) || !result.TryAdd(id, item.Path))
                throw new InvalidDataException(SR.VmImport_SwitchListInvalidIdentities);
        }
        return result;
    }

    internal static bool IsMainConfigurationPath(string path)
        => string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "Virtual Machines", StringComparison.OrdinalIgnoreCase);

    private static Guid TryReadGuidFromConfigurationName(string path)
        => Guid.TryParse(Path.GetFileNameWithoutExtension(path), out Guid guid) ? guid : Guid.Empty;
}
