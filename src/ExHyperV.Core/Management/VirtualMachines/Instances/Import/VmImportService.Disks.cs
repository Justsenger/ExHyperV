using System.Buffers.Binary;
using System.IO;
using ZipArchive = ExHyperV.Tools.CoreZipArchive;
using ZipArchiveEntry = ExHyperV.Tools.CoreZipArchive.CoreZipEntry;
using System.Management;
using System.Text;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    private static readonly string[] DiskExtensions = [".vhd", ".vhdx", ".avhd", ".avhdx", ".vhds"];

    private sealed record DiskAllocation(string Path, string InstanceId, string HostResource, string Parent);
    private sealed record VhdMetadata(string Format, string Type, ulong VirtualSize, string? ParentPath);

    private static async Task ReadAndCheckArchiveParentAsync(
        VmImportSession session,
        string childEntryName,
        string? parentLocator,
        IReadOnlyDictionary<string, ZipArchiveEntry> entries,
        HashSet<string> visitedEntries,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parentLocator)) return;
        RequireSupportedDiskExtension(parentLocator);
        if (!TryFindArchiveDiskEntry(session, parentLocator, childEntryName, out string? parentEntryName)
            || parentEntryName == null
            || !entries.TryGetValue(parentEntryName, out ZipArchiveEntry? parentEntry))
        {
            throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);
        }
        if (!visitedEntries.Add(NormalizeEntryName(parentEntry.FullName)))
            throw new InvalidDataException(SR.VmImport_CircularDifferencingDiskChain);

        VhdMetadata parentMeta = await ReadArchiveDiskMetadataAsync(parentEntry, cancellationToken);
        await ReadAndCheckArchiveParentAsync(
            session,
            NormalizeEntryName(parentEntry.FullName),
            parentMeta.ParentPath,
            entries,
            visitedEntries,
            cancellationToken);
    }

    private static Task ValidateArchiveParentChainAsync(
        VmImportSession session,
        string childEntryName,
        string? parentLocator,
        IReadOnlyDictionary<string, ZipArchiveEntry> entries,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parentLocator)) return Task.CompletedTask;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { NormalizeEntryName(childEntryName) };
        return ReadAndCheckArchiveParentAsync(session, childEntryName, parentLocator, entries, visited, cancellationToken);
    }

    private static async Task ValidateFolderDiskChainAsync(
        VmImportSession session,
        string childPath,
        string? initialParentLocator,
        bool requireSingleLink,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(initialParentLocator)) return;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(childPath) };
        string currentChild = Path.GetFullPath(childPath);
        string? locator = initialParentLocator;
        while (!string.IsNullOrWhiteSpace(locator))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string parent = ResolveParentDiskPath(session, currentChild, locator);
            RequireSupportedDiskExtension(parent);
            RequireAllowedDiskInSessionBounds(session, parent);
            if (!File.Exists(parent))
                throw new FileNotFoundException(SR.VmImport_DifferencingDiskChainIncomplete, parent);
            if (!visited.Add(Path.GetFullPath(parent)))
                throw new InvalidDataException(SR.VmImport_CircularDifferencingDiskChain);
            EnsureVerifiedDiskFile(parent, requireSingleLink);
            VhdMetadata parentMeta = await ReadLocalVhdMetadataAsync(parent, cancellationToken);
            currentChild = Path.GetFullPath(parent);
            locator = parentMeta.ParentPath;
        }
    }

    private static async Task<VhdMetadata> ReadArchiveDiskMetadataAsync(
        ZipArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        string extension = Path.GetExtension(entry.FullName);
        // VHD 的关键页脚位于文件末尾；大体积压缩条目顺序跳过耗时高，对小条目仍直接核验页脚与差分父链。
        if ((extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase)
             || extension.Equals(".avhd", StringComparison.OrdinalIgnoreCase))
            && entry.Length > 16L * 1024 * 1024)
        {
            return new VhdMetadata(
                extension.TrimStart('.').ToUpperInvariant(),
                string.Empty,
                checked((ulong)entry.Length),
                null);
        }

        return await ReadVhdMetadataFromFactoryAsync(
            () => entry.Open(),
            entry.Length,
            extension,
            cancellationToken);
    }

    private static async Task CopyAndRelinkDisksAsync(
        VmImportSession session,
        string diskRoot,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var allocations = ReadAllPlannedDiskAllocations(session.PlannedSystemPath);

        var sourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parentByChild = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var allocation in allocations)
        {
            string resolved = ResolveSourceDiskPath(session, allocation.HostResource);
            RequireSupportedDiskExtension(resolved);
            RequireAllowedDiskInSessionBounds(session, resolved);
            if (!File.Exists(resolved)) throw new FileNotFoundException(SR.VmImport_VirtualDiskNotFound, allocation.HostResource);
            await AddDiskChainAsync(session, resolved, sourcePaths, parentByChild, cancellationToken);
        }

        var destinationBySource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var usedDestinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string source in sourcePaths)
        {
            string destination;
            if (session.SourceKind == VmImportSourceKind.Zip && IsWithin(source, diskRoot))
            {
                destination = Path.GetFullPath(source);
            }
            else
            {
                string relative = IsWithin(source, session.SourceRoot)
                    ? Path.GetRelativePath(session.SourceRoot, source)
                    : Path.GetFileName(source);
                relative = TrimVirtualHardDiskDirectory(relative);
                destination = Path.GetFullPath(Path.Combine(diskRoot, relative));
            }

            if (!IsWithin(destination, diskRoot)) throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);
            if (usedDestinations.TryGetValue(destination, out string? other)
                && !string.Equals(other, source, StringComparison.OrdinalIgnoreCase))
                throw new IOException(SR.VmImport_DuplicateDiskTarget(destination));
            if (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
                EnsureTargetAbsent(destination);
            usedDestinations[destination] = source;
            destinationBySource[source] = destination;
        }

        long total = destinationBySource
            .Where(pair => !string.Equals(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase))
            .Sum(pair => new FileInfo(pair.Key).Length);
        long copied = 0;
        byte[] buffer = new byte[1024 * 1024];
        foreach (var pair in destinationBySource)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase))
                continue;

            await using var input = OpenVerifiedSourceDiskForCopy(session, pair.Key, buffer.Length);
            await using var output = CreateOwnedImportFile(pair.Value, buffer.Length, session.OwnedCreatedPaths, session.OwnedPathIdentities);
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                copied += read;
                int start = session.SourceKind == VmImportSourceKind.Zip ? 40 : 5;
                int span = 80 - start;
                progress?.Report(start + (int)Math.Min(span, total == 0 ? span : copied * span / total));
            }
        }
        progress?.Report(80);

        foreach (var pair in parentByChild)
        {
            if (!destinationBySource.TryGetValue(pair.Key, out string? child)
                || !destinationBySource.TryGetValue(pair.Value, out string? parent))
                continue;
            await SetParentAsync(session, child, parent, cancellationToken);
        }

        foreach (var allocationInfo in allocations)
        {
            string source = ResolveSourceDiskPath(session, allocationInfo.HostResource);
            if (!destinationBySource.TryGetValue(source, out string? destination)) continue;
            using var allocation = new ManagementObject(allocationInfo.Path);
            allocation.Get();
            allocation["HostResource"] = new[] { destination };
            await InvokeObservedImportMethodAsync(session, "ModifyResourceSettings",
                input => input["ResourceSettings"] = new[] { allocation.GetText(TextFormat.CimDtd20) },
                null, null, null, cancellationToken);
        }
    }

    private static async Task RelinkPlannedDisksToSourceAsync(
        VmImportSession session,
        CancellationToken cancellationToken)
    {
        List<DiskAllocation> allocations = ReadAllPlannedDiskAllocations(
            session.PlannedSystemPath);
        var sourceByAllocation = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (DiskAllocation allocation in allocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = ResolveSourceDiskPath(session, allocation.HostResource);
            RequireSupportedDiskExtension(source);
            RequireAllowedDiskInSessionBounds(session, source);
            if (!File.Exists(source))
                throw new FileNotFoundException(SR.VmImport_DirectoryDiskNotFound, allocation.HostResource);
            EnsureVerifiedDiskFile(source, requireSingleLink: false);
            VhdMetadata metadata = await ReadLocalVhdMetadataAsync(source, cancellationToken);
            await ValidateFolderDiskChainAsync(session, source, metadata.ParentPath, requireSingleLink: false, cancellationToken);
            sourceByAllocation[allocation.Path] = source;
        }

        foreach (DiskAllocation allocationInfo in allocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var allocation = new ManagementObject(allocationInfo.Path);
            allocation.Get();
            allocation["HostResource"] = new[] { sourceByAllocation[allocationInfo.Path] };
            await InvokeObservedImportMethodAsync(session, "ModifyResourceSettings",
                input => input["ResourceSettings"] = new[] { allocation.GetText(TextFormat.CimDtd20) },
                null, null, null, cancellationToken);
        }
    }

    private static List<DiskAllocation> ReadAllPlannedDiskAllocations(string plannedSystemPath)
    {
        var result = new List<DiskAllocation>();
        using var planned = new ManagementObject(plannedSystemPath);
        planned.Get();
        using var settingsCollection = planned.GetRelated("Msvm_VirtualSystemSettingData");
        foreach (ManagementObject settings in settingsCollection)
        using (settings)
        using (var disks = settings.GetRelated("Msvm_StorageAllocationSettingData"))
        {
            foreach (ManagementObject disk in disks)
            using (disk)
            {
                string hostResource = (disk["HostResource"] as string[])?.FirstOrDefault()
                    ?? disk["HostResource"]?.ToString()
                    ?? string.Empty;
                if (!DiskExtensions.Contains(Path.GetExtension(hostResource), StringComparer.OrdinalIgnoreCase))
                    continue;
                result.Add(new DiskAllocation(
                    disk.Path.Path,
                    disk["InstanceID"]?.ToString() ?? string.Empty,
                    hostResource,
                    disk["Parent"]?.ToString() ?? string.Empty));
            }
        }
        return result
            .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    private static async Task AddDiskChainAsync(
        VmImportSession session,
        string path,
        HashSet<string> paths,
        Dictionary<string, string> parents,
        CancellationToken cancellationToken)
    {
        string current = Path.GetFullPath(path);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (visited.Add(current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireSupportedDiskExtension(current);
            RequireAllowedDiskInSessionBounds(session, current);
            if (!File.Exists(current)) throw new FileNotFoundException(SR.VmImport_DifferencingDiskChainIncomplete, current);
            EnsureVerifiedDiskFile(current, requireSingleLink: session.PlacementMode == VmImportPlacementMode.HostDirectories);
            paths.Add(current);
            VhdMetadata metadata = await ReadLocalVhdMetadataAsync(current, cancellationToken);
            if (string.IsNullOrWhiteSpace(metadata.ParentPath)) return;
            string parent = ResolveParentDiskPath(session, current, metadata.ParentPath);
            parents[current] = parent;
            current = parent;
        }
        throw new InvalidDataException(SR.VmImport_CircularDifferencingDiskChain);
    }

    private static Task SetParentAsync(VmImportSession session, string child, string parent, CancellationToken cancellationToken)
        => InvokeObservedImportMethodAsync(session, "SetParentVirtualHardDisk", input =>
        {
            input["ChildPath"] = child;
            input["ParentPath"] = parent;
            input["LeafPath"] = null;
            input["IgnoreIDMismatch"] = false;
        }, null, null, null, cancellationToken, imageService: true);

    private static Task<VhdMetadata> ReadLocalVhdMetadataAsync(string path, CancellationToken cancellationToken)
    {
        RequireSupportedDiskExtension(path);
        EnsureVerifiedDiskFile(path, requireSingleLink: false);
        return ReadVhdMetadataFromFactoryAsync(
            () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            new FileInfo(path).Length,
            Path.GetExtension(path),
            cancellationToken);
    }

    private static async Task<VhdMetadata> ReadVhdMetadataFromFactoryAsync(
        Func<Stream> streamFactory,
        long length,
        string extension,
        CancellationToken cancellationToken)
    {
        if (extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".avhdx", StringComparison.OrdinalIgnoreCase))
            return await ReadVhdxMetadataAsync(streamFactory, length, cancellationToken);
        if (extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".avhd", StringComparison.OrdinalIgnoreCase))
            return await ReadVhdMetadataAsync(streamFactory, length, cancellationToken);
        throw new InvalidDataException(SR.VmImport_InvalidVhdxSignature);
    }

    private static async Task<VhdMetadata> ReadVhdxMetadataAsync(
        Func<Stream> factory,
        long length,
        CancellationToken cancellationToken)
    {
        byte[] identifier = await ReadRangeAsync(factory, 0, 8, cancellationToken);
        if (Encoding.ASCII.GetString(identifier) != "vhdxfile")
            throw new InvalidDataException(SR.VmImport_InvalidVhdxSignature);

        Guid metadataRegionGuid = new("8B7CA206-4790-4B9A-B8FE-575F050F886E");
        (long Offset, int Length)? metadataRegion = null;
        foreach (long regionOffset in new[] { 192L * 1024, 256L * 1024 })
        {
            byte[] table = await ReadRangeAsync(factory, regionOffset, 64 * 1024, cancellationToken);
            if (Encoding.ASCII.GetString(table, 0, 4) != "regi") continue;
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(8, 4));
            for (int i = 0; i < Math.Min((int)count, 2047); i++)
            {
                int pos = 16 + i * 32;
                Guid id = new(table.AsSpan(pos, 16));
                if (id != metadataRegionGuid) continue;
                metadataRegion = (
                    BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(pos + 16, 8)),
                    BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(pos + 24, 4)));
                break;
            }
            if (metadataRegion.HasValue) break;
        }
        if (!metadataRegion.HasValue) throw new InvalidDataException(SR.VmImport_VhdxMetadataRegionMissing);

        if (metadataRegion.Value.Length is < 32 or > 2 * 1024 * 1024
            || metadataRegion.Value.Offset < 0 || metadataRegion.Value.Offset > length - metadataRegion.Value.Length)
            throw new InvalidDataException(SR.VmImport_InvalidVhdxMetadataRegionSize);

        byte[] metadata = await ReadRangeAsync(factory, metadataRegion.Value.Offset, metadataRegion.Value.Length, cancellationToken);
        if (Encoding.ASCII.GetString(metadata, 0, 8) != "metadata")
            throw new InvalidDataException(SR.VmImport_InvalidVhdxMetadataTable);
        ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(metadata.AsSpan(10, 2));
        if (entryCount > 2047 || entryCount > (metadata.Length - 32) / 32)
            throw new InvalidDataException(SR.VmImport_InvalidVhdxMetadataEntryTable);
        Guid fileParametersGuid = new("CAA16737-FA36-4D43-B3B6-33F0AA44E76B");
        Guid sizeGuid = new("2FA54224-CD1B-4876-B211-5DBED83BF4B8");
        Guid parentLocatorGuid = new("A8D35F2D-B30B-454D-ABF7-D3D84834AB0C");
        uint flags = 0;
        ulong virtualSize = 0;
        string? parentPath = null;
        for (int i = 0; i < entryCount; i++)
        {
            int pos = 32 + i * 32;
            Guid id = new(metadata.AsSpan(pos, 16));
            int itemOffset = BinaryPrimitives.ReadInt32LittleEndian(metadata.AsSpan(pos + 16, 4));
            int itemLength = BinaryPrimitives.ReadInt32LittleEndian(metadata.AsSpan(pos + 20, 4));
            if (itemOffset < 0 || itemLength < 0 || itemOffset > metadata.Length || itemLength > metadata.Length - itemOffset) continue;
            if (id == fileParametersGuid && itemLength >= 8)
                flags = BinaryPrimitives.ReadUInt32LittleEndian(metadata.AsSpan(itemOffset + 4, 4));
            else if (id == sizeGuid && itemLength >= 8)
                virtualSize = BinaryPrimitives.ReadUInt64LittleEndian(metadata.AsSpan(itemOffset, 8));
            else if (id == parentLocatorGuid)
                parentPath = ParseVhdxParentLocator(metadata.AsSpan(itemOffset, itemLength));
        }

        bool hasParent = (flags & 2) != 0;
        string type = hasParent
            ? Properties.Resources.VmImport_DiskDifferencing
            : (flags & 1) != 0
                ? Properties.Resources.VmImport_DiskFixed
                : Properties.Resources.VmImport_DiskDynamic;
        return new VhdMetadata("VHDX", type, virtualSize, parentPath);
    }

    private static string? ParseVhdxParentLocator(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20) return null;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(18, 2));
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Math.Min((int)count, 128); i++)
        {
            int pos = 20 + i * 12;
            if (pos + 12 > data.Length) break;
            int keyOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4));
            int valueOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos + 4, 4));
            int keyLength = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 8, 2));
            int valueLength = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 10, 2));
            if (keyOffset < 0 || keyOffset > data.Length || keyLength > data.Length - keyOffset
                || valueOffset < 0 || valueOffset > data.Length || valueLength > data.Length - valueOffset) continue;
            string key = Encoding.Unicode.GetString(data.Slice(keyOffset, keyLength)).TrimEnd('\0');
            string value = Encoding.Unicode.GetString(data.Slice(valueOffset, valueLength)).TrimEnd('\0');
            values[key] = value;
        }
        foreach (string key in new[] { "relative_path", "absolute_win32_path", "volume_path" })
            if (values.TryGetValue(key, out string? value) && value.Length > 0) return value;
        return null;
    }

    private static async Task<VhdMetadata> ReadVhdMetadataAsync(
        Func<Stream> factory,
        long length,
        CancellationToken cancellationToken)
    {
        if (length < 512) throw new InvalidDataException(SR.VmImport_VhdFileTooSmall);
        byte[] footer = await ReadRangeAsync(factory, length - 512, 512, cancellationToken);
        if (Encoding.ASCII.GetString(footer, 0, 8) != "conectix")
            throw new InvalidDataException(SR.VmImport_InvalidVhdSignature);
        ulong virtualSize = BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(48, 8));
        uint type = BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(60, 4));
        string? parentPath = null;
        if (type == 4)
        {
            ulong dataOffset = BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(16, 8));
            if (dataOffset <= (ulong)Math.Max(0, length - 1024))
            {
                byte[] header = await ReadRangeAsync(factory, checked((long)dataOffset), 1024, cancellationToken);
                if (Encoding.ASCII.GetString(header, 0, 8) == "cxsparse")
                {
                    string parentName = Encoding.BigEndianUnicode.GetString(header, 64, 512).TrimEnd('\0');
                    if (!string.IsNullOrWhiteSpace(parentName)) parentPath = parentName;
                }
            }
        }
        return new VhdMetadata(
            "VHD",
            type == 2 ? Properties.Resources.VmImport_DiskFixed
                : type == 3 ? Properties.Resources.VmImport_DiskDynamic
                : type == 4 ? Properties.Resources.VmImport_DiskDifferencing
                : string.Empty,
            virtualSize,
            parentPath);
    }

    private static async Task<byte[]> ReadRangeAsync(
        Func<Stream> factory,
        long offset,
        int length,
        CancellationToken cancellationToken)
    {
        await using Stream stream = factory();
        if (offset < 0 || length < 0 || offset > stream.Length || length > stream.Length - offset)
            throw new InvalidDataException(SR.VmImport_DiskMetadataOutOfRange);
        if (stream.CanSeek) stream.Seek(offset, SeekOrigin.Begin);
        else
        {
            byte[] skip = new byte[1024 * 1024];
            long remaining = offset;
            while (remaining > 0)
            {
                int read = await stream.ReadAsync(skip.AsMemory(0, (int)Math.Min(skip.Length, remaining)), cancellationToken);
                if (read == 0) throw new EndOfStreamException();
                remaining -= read;
            }
        }
        byte[] buffer = new byte[length];
        int total = 0;
        while (total < length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, length - total), cancellationToken);
            if (read == 0) throw new EndOfStreamException();
            total += read;
        }
        return buffer;
    }

    private static string ResolveSourceDiskPath(VmImportSession session, string configuredPath)
    {
        // Folder previews fix the chosen source. A vanished export disk must not
        // silently become the still-existing disk at the original host path.
        if (session.SourceKind != VmImportSourceKind.Folder)
            return ResolveSourceDiskPathCore(session, configuredPath);
        if (session.ResolvedSourceDisks.TryGetValue(configuredPath, out string? selected))
            return selected;
        selected = ResolveSourceDiskPathCore(session, configuredPath);
        session.ResolvedSourceDisks.Add(configuredPath, selected);
        return selected;
    }

    private static string ResolveSourceDiskPathCore(VmImportSession session, string configuredPath)
    {
        if (session.SourceKind == VmImportSourceKind.Zip)
        {
            if (session.ArchiveFullyExtracted
                && TryFindArchiveDiskEntry(session, configuredPath, null, out string? entryName)
                && entryName != null
                && session.ExtractedArchivePaths?.TryGetValue(entryName, out string? extracted) == true)
            {
                return Path.GetFullPath(extracted);
            }
            throw new InvalidDataException(SR.VmImport_VirtualDiskPathNotFound(Path.GetFileName(configuredPath)));
        }

        // 来源目录优先于配置里记录的旧绝对路径。Hyper-V 导出会复制 VHD，但 VMCX
        // 仍可能保留源路径；先接受旧路径会让导入后的 VM 继续使用源盘。
        if (Path.IsPathRooted(configuredPath)
            && IsWithin(configuredPath, session.SourceRoot)
            && File.Exists(configuredPath))
            return Path.GetFullPath(configuredPath);

        string candidate = Path.Combine(session.SourceRoot, "Virtual Hard Disks", Path.GetFileName(configuredPath));
        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        string? imported = FindUniqueSourceFile(session.SourceRoot, Path.GetFileName(configuredPath));
        if (imported != null) return imported;
        imported = FindUniqueSourceFile(session.TargetDiskRoot, Path.GetFileName(configuredPath));
        if (imported != null) return imported;

        if (session.PlacementMode == VmImportPlacementMode.HostDirectories)
        {
            string missingName = Path.GetFileName(configuredPath);
            if (string.IsNullOrWhiteSpace(missingName)) missingName = "__missing__.vhdx";
            return Path.Combine(session.SourceRoot, "__outside_source__", missingName);
        }

        // 原位注册（ExistingDirectory，不拷贝磁盘文件）允许引用目录外既有虚拟磁盘，后续强制校验扩展名、无重解析点与真实 VHD/VHDX 头。
        return File.Exists(configuredPath) ? Path.GetFullPath(configuredPath) : configuredPath;
    }

    internal static string ResolveParentDiskPath(
        VmImportSession session,
        string childPath,
        string parentLocator)
    {
        RequireSupportedDiskExtension(parentLocator);
        string? relative = !Path.IsPathRooted(parentLocator)
            ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(childPath)!, parentLocator))
            : null;

        if (session.SourceKind == VmImportSourceKind.Zip)
        {
            if (relative != null && IsExtractedArchiveDiskPath(session, relative) && File.Exists(relative))
                return relative;

            string? childEntry = session.ExtractedArchivePaths?
                .FirstOrDefault(pair => string.Equals(Path.GetFullPath(pair.Value), Path.GetFullPath(childPath), StringComparison.OrdinalIgnoreCase))
                .Key;
            if (TryFindArchiveDiskEntry(session, parentLocator, childEntry, out string? entryName)
                && entryName != null
                && session.ExtractedArchivePaths?.TryGetValue(entryName, out string? extracted) == true)
            {
                return Path.GetFullPath(extracted);
            }

            throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);
        }

        if (session.PlacementMode == VmImportPlacementMode.HostDirectories)
        {
            if (relative != null && IsWithinAllowedHostCopyRoots(session, relative) && File.Exists(relative))
                return relative;

            string? inBounds = FindUniqueSourceFile(session.TargetDiskRoot, Path.GetFileName(parentLocator));
            inBounds ??= FindUniqueSourceFile(session.SourceRoot, Path.GetFileName(parentLocator));
            if (inBounds != null) return inBounds;

            throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);
        }

        if (relative != null && File.Exists(relative)) return relative;
        string? imported = FindUniqueSourceFile(session.TargetDiskRoot, Path.GetFileName(parentLocator));
        imported ??= FindUniqueSourceFile(session.SourceRoot, Path.GetFileName(parentLocator));
        if (imported != null) return imported;
        if (Path.IsPathRooted(parentLocator)) return Path.GetFullPath(parentLocator);
        return relative!;
    }

    private static string? FindUniqueSourceFile(string root, string fileName)
    {
        if (!Directory.Exists(root) || string.IsNullOrWhiteSpace(fileName)) return null;
        string[] matches = Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories)
            .Take(2)
            .ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => Path.GetFullPath(matches[0]),
            _ => throw new InvalidDataException(SR.VmImport_AmbiguousSourceDiskName(fileName))
        };
    }

    private static string TrimVirtualHardDiskDirectory(string relative)
    {
        string normalized = relative.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        string prefix = "Virtual Hard Disks" + Path.DirectorySeparatorChar;
        return normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? normalized[prefix.Length..] : normalized;
    }

    private static string SanitizeFileName(string name)
    {
        string result = string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        return result.Length == 0 ? "Imported VM" : result;
    }

    internal static void RequireSupportedDiskExtension(string path)
    {
        string ext = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(ext) || !DiskExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException(SR.VmImport_InvalidVhdxSignature);
    }
}
