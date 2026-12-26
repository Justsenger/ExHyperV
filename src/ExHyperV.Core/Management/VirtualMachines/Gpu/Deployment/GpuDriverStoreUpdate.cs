using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExHyperV.Tools;
using ExHyperV.Models;

namespace ExHyperV.Services;

// One offline Windows deployment. All package versions are prepared before retiring any old version.
internal sealed class GpuDriverStoreUpdate(GuestVolumeFiles volume, string repository, Action<string> log) : IDisposable
{
    internal sealed record Package(string Name, string Identity, string[] Owners);
    private readonly List<Action> undo = [];
    private readonly List<Action> cleanup = [];
    private readonly Dictionary<string, HashSet<string>> requested = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> installedPackages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Version> previousVersions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> devices = new(StringComparer.OrdinalIgnoreCase);
    private bool canRetire = true;
    private bool committed;
    private readonly string manifest = Path.Combine(Path.GetDirectoryName(repository)!, "ExHyperV.Packages.v1.json");

    internal IReadOnlyList<string> InstalledPackageNames => installedPackages.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();

    internal IReadOnlyList<string> GetPackagesForDevice(string? hostInstanceId)
    {
        if (string.IsNullOrWhiteSpace(hostInstanceId)) return InstalledPackageNames;
        string key = DeviceKey(GpuDriverPackageResolver.NormalizeGpuInstanceId(hostInstanceId));
        var owned = requested
            .Where(pair => pair.Value.Contains(key) && installedPackages.Contains(pair.Key))
            .Select(pair => pair.Key)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return owned.Length > 0 ? owned : InstalledPackageNames;
    }

    private static string DeviceKey(string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.Trim().ToUpperInvariant())));

    internal void UsePreviousAssignments(IReadOnlyList<VmGpuAssignment> assignments)
    {
        previousVersions.Clear();
        foreach (var gpu in assignments)
        {
            if (string.IsNullOrWhiteSpace(gpu.HostDeviceInstanceId) ||
                !Version.TryParse(gpu.GuestDriverVersion, out var version))
            {
                previousVersions.Clear();
                return;
            }
            previousVersions[DeviceKey(GpuDriverPackageResolver.NormalizeGpuInstanceId(gpu.HostDeviceInstanceId))] = version;
        }
    }

    internal void RecordSelection(GpuDriverClosureResult result)
    {
        if (!result.IsMinimal || result.PackagesByAdapter.Count == 0 ||
            result.PackagesByAdapter.Keys.Any(p => string.IsNullOrWhiteSpace(p.HostInstanceId)))
        {
            canRetire = false;
            return;
        }
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (plan, names) in result.PackagesByAdapter)
        {
            string key = DeviceKey(plan.HostInstanceId!);
            devices.Add(key);
            keys.Add(key);
            foreach (string name in names)
            {
                if (!requested.TryGetValue(name, out var owners))
                    requested[name] = owners = new(StringComparer.OrdinalIgnoreCase);
                owners.Add(key);
            }
        }
        // A merged-only dependency is shared until each participating adapter has been refreshed.
        foreach (string name in result.SelectedPackageDirectories)
            if (!requested.ContainsKey(name)) requested.Add(name, new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase));
    }

    internal async Task InstallAsync(string source, string name, Func<string, string, Task> copy)
    {
        if (!ValidName(name)) throw new GuestVolumeBoundaryException(SR.Gpu_DriverPackageDirectoryNameInvalid(name));
        using var parent = volume.PinDirectory(repository, create: true);
        string destination = Path.Combine(repository, name);
        bool replace = Directory.Exists(destination);
        string? oldId = replace ? volume.PackageIdentity(destination) : null;
        if (replace && await Task.Run(() => Matches(source, destination)))
        {
            installedPackages.Add(name);
            log($"[GPU DriverStore] Unchanged: {name}");
            return;
        }

        string staged = Path.Combine(repository, $".exhv-new-{Guid.NewGuid():N}");
        using (volume.PinDirectory(staged, create: true)) { }
        string id = volume.PackageIdentity(staged);
        string current = staged;
        // The rollback order removes the new tree before restoring the previous one.
        var index = undo.Count;
        undo.Add(() => volume.DeletePackage(current, id));
        await copy(source, staged);
        if (oldId != null) Retire(destination, oldId, index);
        volume.RenamePackage(staged, destination, id);
        current = destination;
        installedPackages.Add(name);
        log($"[GPU DriverStore] {(replace ? "Replaced" : "Installed")}: {name}");
    }

    // 宿主运行中的显示驱动服务会在 DriverStore 包目录内写入或持续锁定运行时日志与转储（如 AMD atikmdag_dce_*.log、
    // amdfendr AppHistoryDumps/Persistent/*.log）。静态未锁定的文件仍按整包保留；仅当此类宿主运行态日志被宿主
    // 驱动服务独占锁定或拷贝期间持续写入时允许跳过并忽略增量漂移，避免拖垮整次 GPU-PV 驱动注入。
    internal static bool IsEphemeralHostDriverStoreFile(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return ext.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".etl", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".dmp", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsHostFileContention(Exception error)
    {
        const int errorSharingViolation = 32;
        const int errorLockViolation = 33;
        const int hrSharingViolation = unchecked((int)0x80070020);
        const int hrLockViolation = unchecked((int)0x80070021);
        return error switch
        {
            System.ComponentModel.Win32Exception w32 =>
                w32.NativeErrorCode is errorSharingViolation or errorLockViolation,
            IOException io =>
                io.HResult is hrSharingViolation or hrLockViolation ||
                io.Message.StartsWith("Driver source changed during copy:", StringComparison.Ordinal),
            _ => false
        };
    }

    private bool Matches(string source, string destination)
    {
        using var pin = volume.PinDirectory(destination);
        var incoming = new DirectoryInfo(source);
        if (incoming.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(SR.Gpu_HostReparseSourceCopyRefused(source));
        var existing = new DirectoryInfo(destination).GetFileSystemInfos()
            .ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in incoming.EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            bool isEphemeral = entry is FileInfo incomingFile && IsEphemeralHostDriverStoreFile(incomingFile.Name);
            if (!existing.Remove(entry.Name, out var other))
            {
                if (isEphemeral) continue;
                return false;
            }
            if (other.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            if (entry is DirectoryInfo)
            {
                if (other is not DirectoryInfo || !Matches(entry.FullName, other.FullName)) return false;
            }
            else if (other is not FileInfo file)
            {
                return false;
            }
            else if (isEphemeral)
            {
                // 宿主驱动服务持续追加运行时日志时允许跳过内容比对，避免触发整包无意义重写。
                continue;
            }
            else if (file.Length != ((FileInfo)entry).Length ||
                !volume.MatchesSource(entry.FullName, other.FullName))
            {
                return false;
            }
        }
        return existing.Values.All(other =>
            other is FileInfo file &&
            !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            IsEphemeralHostDriverStoreFile(file.Name));
    }

    private static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name)
        && !name.StartsWith('.') && name == name.Trim() && !name.EndsWith('.')
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private void Retire(string path, string id, int index)
    {
        string backup = Path.Combine(repository, $".exhv-old-{Guid.NewGuid():N}");
        volume.RenamePackage(path, backup, id);
        undo.Insert(index, () => volume.RenamePackage(backup, path, id));
        cleanup.Add(() => volume.DeletePackage(backup, id));
    }

    internal void TrackFile(string target, string? backup, string? identity)
    {
        undo.Add(() =>
        {
            volume.DeleteFileIfExists(target);
            if (backup != null) volume.RestoreStagedLeaf(backup, target, identity!);
        });
        if (backup != null) cleanup.Add(() => volume.DeleteStagedLeaf(backup, identity!));
    }

    private byte[]? ReadManifest()
    {
        if (!File.Exists(manifest)) return null;
        using var handle = volume.OpenReadOnlyInboxFile(manifest);
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Oversized driver package manifest.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // Older deployments only recorded a version per device. Require full adapter coverage,
    // an exact driver store family (INF + architecture), and a recorded version. Never infer
    // ownership from the vendor or from the directory prefix alone.
    private IEnumerable<Package> LegacyPackages(HashSet<string> known)
    {
        if (previousVersions.Count == 0 || !devices.SetEquals(previousVersions.Keys)) yield break;
        var families = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, owners) in requested)
        {
            if (!TryGetFamily(name, out string family, out _)) continue;
            if (!families.TryGetValue(family, out var keys))
                families[family] = keys = new(StringComparer.OrdinalIgnoreCase);
            keys.UnionWith(owners);
        }
        foreach (var dir in new DirectoryInfo(repository).EnumerateDirectories())
        {
            if (known.Contains(dir.Name) || requested.ContainsKey(dir.Name) ||
                dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || !TryGetFamily(dir.Name, out string family, out string inf) ||
                !families.TryGetValue(family, out var keys)) continue;
            using var pin = volume.PinDirectory(dir.FullName);
            string file = Path.Combine(dir.FullName, inf);
            if (!File.Exists(file)) continue;
            Version? previous;
            try
            {
                using var handle = volume.OpenReadOnlyInboxFile(file);
                using var doc = new DriverInfFile(new FileInfo(file));
                string[]? ver = doc.ReadFields("Version", "DriverVer");
                if (ver == null || ver.Length < 2 || !Version.TryParse(ver[1].Trim(), out previous)) continue;
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidDataException)
            {
                CoreDiagnostics.Report("GpuLegacyPackageNotVerified", error: error);
                continue;
            }
            var owners = keys.Where(k => previousVersions[k] == previous).ToArray();
            if (owners.Length != 0) yield return new Package(dir.Name, volume.PackageIdentity(dir.FullName), owners);
        }

        static bool TryGetFamily(string name, out string family, out string inf)
        {
            family = inf = "";
            int marker = name.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
            int suffix = name.LastIndexOf('_');
            if (marker <= 0 || suffix <= marker + 5 || suffix == name.Length - 1 ||
                !name[(suffix + 1)..].All(char.IsAsciiHexDigit)) return false;
            family = name[..suffix];
            inf = name[..(marker + 4)];
            return true;
        }
    }

    internal void TrackNewJunction(string name) => undo.Add(() => volume.RemoveMatchingStoreJunction(name));

    /// <summary>
    /// 预览本次提交将退役的旧驱动包名集合（不修改卷上任何文件或清单），供离线注册表清理失效的 Khronos 路径引用。
    /// </summary>
    internal IReadOnlySet<string> PreviewRetirablePackages()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!canRetire || devices.Count == 0 || !Directory.Exists(repository))
            return result;

        try
        {
            using var pin = volume.PinDirectory(repository);
            byte[]? previous = ReadManifest();
            Package[] entries = previous == null ? [] :
                JsonSerializer.Deserialize(previous, CoreJson.Default.PackageArray) ?? [];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var references = new Lazy<HashSet<string>>(ReferencedPackages);
            var legacy = LegacyPackages(entries.Where(x => x != null).Select(x => x.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var entry in entries.Concat(legacy))
            {
                if (entry == null || !ValidName(entry.Name) || !seen.Add(entry.Name) ||
                    entry.Owners is not { Length: > 0 } || entry.Owners.Any(o => o == null || o.Length != 64))
                {
                    continue;
                }
                string path = Path.Combine(repository, entry.Name);
                if (!Directory.Exists(path)) continue;
                string id = volume.PackageIdentity(path);
                if (requested.ContainsKey(entry.Name) || id != entry.Identity) continue;
                bool hasOtherOwners = entry.Owners.Any(o => !devices.Contains(o));
                if (!hasOtherOwners && !references.Value.Contains(entry.Name))
                    result.Add(entry.Name);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            CoreDiagnostics.Report("GpuRetirablePreviewFailed", error: error);
        }

        return result;
    }

    private HashSet<string> ReferencedPackages()
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string prefix = @"C:\Windows\System32\HostDriverStore\FileRepository\";

        void ScanDirectory(string relativeFolder, bool recurseSubDirs)
        {
            string dir = Path.Combine(volume.Root, "Windows", relativeFolder);
            if (!Directory.Exists(dir)) return;
            using var pin = volume.PinDirectory(dir);
            foreach (var entry in new DirectoryInfo(dir).EnumerateFiles())
            {
                if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                string? target = entry.LinkTarget;
                if (target == null) continue;
                string full = Path.GetFullPath(target, Path.Combine(@"C:\Windows", relativeFolder));
                if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    referenced.Add(full[prefix.Length..].Split('\\')[0]);
            }
            if (!recurseSubDirs) return;
            foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories())
            {
                if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                ScanDirectory(Path.Combine(relativeFolder, sub.Name), recurseSubDirs: true);
            }
        }

        foreach (string folder in new[] { "System32", "SysWOW64", "SysArm32", "SyChpe32", @"System32\lxss\lib" })
            ScanDirectory(folder, recurseSubDirs: false);
        foreach (string folder in new[] { @"System32\drivers", @"System32\AMD" })
            ScanDirectory(folder, recurseSubDirs: true);
        return referenced;
    }

    private void UpdateOwners(bool retire)
    {
        using var pin = volume.PinDirectory(repository);
        byte[]? previous = ReadManifest();
        Package[] entries = previous == null ? [] :
            JsonSerializer.Deserialize(previous, CoreJson.Default.PackageArray) ?? throw new InvalidDataException("Invalid driver package manifest.");
        var next = new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new Lazy<HashSet<string>>(ReferencedPackages);
        var legacy = LegacyPackages(entries.Where(x => x != null).Select(x => x.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var entry in entries.Concat(legacy))
        {
            if (entry == null || !ValidName(entry.Name) || !seen.Add(entry.Name) ||
                entry.Owners is not { Length: > 0 } || entry.Owners.Any(o => o == null || o.Length != 64))
                throw new InvalidDataException("Invalid driver package ownership.");
            string path = Path.Combine(repository, entry.Name);
            if (!Directory.Exists(path)) continue;
            string id = volume.PackageIdentity(path);
            if (!requested.TryGetValue(entry.Name, out var owners) && id != entry.Identity)
                continue; // Never retire an unrelated replacement at the old path.
            var keep = entry.Owners.Where(o => !devices.Contains(o)).ToArray();
            if (owners != null) owners.UnionWith(keep);
            else if (keep.Length != 0) next.Add(entry.Name, entry with { Owners = keep });
            else if (retire && !references.Value.Contains(entry.Name))
            {
                Retire(path, id, undo.Count);
                cleanup.Add(() => volume.RemoveMatchingStoreJunction(entry.Name));
                log($"[GPU DriverStore] Retired: {entry.Name}");
            }
            else
            {
                log($"[GPU DriverStore] Retained pending references or registry verification: {entry.Name}");
                next.Add(entry.Name, entry);
            }
        }
        foreach (var (name, owners) in requested)
            next.Add(name, new(name, volume.PackageIdentity(Path.Combine(repository, name)), owners.Order().ToArray()));
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(
            next.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            CoreJson.Default.PackageArray);
        if (previous != null && previous.AsSpan().SequenceEqual(data)) return;
        string? backup = previous == null ? null : manifest + ".bak-" + Guid.NewGuid().ToString("N");
        string? identity = backup == null ? null : volume.StageExistingLeafForReplacement(manifest, backup);
        TrackFile(manifest, backup, identity);
        volume.WriteAllBytes(manifest, data);
    }

    internal void Commit(bool retire = true)
    {
        if (canRetire && devices.Count != 0) UpdateOwners(retire);
        committed = true;
        foreach (var remove in cleanup)
        {
            try { remove(); }
            catch (Exception error)
            {
                CoreDiagnostics.Report("GpuPackageBackupCleanupFailed", error: error);
                log($"[GPU DriverStore] Backup retained: {error.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (committed) return;
        List<Exception> failures = [];
        for (int i = undo.Count - 1; i >= 0; --i)
        {
            try { undo[i](); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) throw new AggregateException("GPU package rollback incomplete", failures);
    }
}
