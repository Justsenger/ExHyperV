using System.IO;
using ExHyperV.Models;

namespace ExHyperV.Models;

internal static class DiskAttachmentConflict
{
    internal static bool IsAttached(IEnumerable<VmStorageAttachment> items, string path, string? replacingToken)
    {
        var target = Path.GetFullPath(path);
        return items.Any(d => d.DriveType == "HardDisk" && d.DiskType == "Virtual" &&
            (string.IsNullOrEmpty(replacingToken) || d.DeviceToken != replacingToken) &&
            !string.IsNullOrWhiteSpace(d.PathOrDiskNumber) &&
            StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(d.PathOrDiskNumber), target));
    }

    // A child may share an ancestor with a sibling. Only compare each leaf with
    // the other chain's ancestors, never the two full sets of ancestors.
    internal static async Task<bool> HasConflictAsync(
        IEnumerable<VmStorageAttachment> items, string path, bool newChild,
        string? replacingToken, Func<string, Task<VmDiskChainInspection>> inspect)
    {
        var disks = items.Where(d => d.DriveType == "HardDisk" && d.DiskType == "Virtual"
            && !string.IsNullOrWhiteSpace(d.PathOrDiskNumber)
            && (string.IsNullOrEmpty(replacingToken) || d.DeviceToken != replacingToken)).ToArray();
        if (disks.Length == 0) return false;
        var target = Path.GetFullPath(path);
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (!newChild)
        {
            foreach (var disk in disks)
            {
                if (!string.IsNullOrWhiteSpace(disk.ParentPath) && comparer.Equals(Path.GetFullPath(disk.ParentPath), target))
                    return true;
                if (disk.VhdType == "Differencing" && (await inspect(disk.PathOrDiskNumber)).Nodes
                    .Skip(1).Any(n => comparer.Equals(n.Path, target))) return true;
            }
        }
        var ancestors = (await inspect(target)).Nodes.Skip(newChild ? 0 : 1)
            .Select(n => n.Path).ToHashSet(comparer);
        return disks.Any(d => ancestors.Contains(Path.GetFullPath(d.PathOrDiskNumber)));
    }
}
