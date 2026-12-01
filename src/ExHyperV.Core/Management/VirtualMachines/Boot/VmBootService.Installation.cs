using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal sealed record InstallBootOrder(string[] Original, string[] Installed, string Disk, string Dvd, string? Auxiliary,
    Dictionary<string, string> NetworkSources);

public static partial class VmBootService
{
    private static string Key(BootOrderItem item) => item.FwPath ?? item.Reference.ToString()!;
    private static bool FileBoot(BootOrderItem item) => item.FwPath?.Contains(@".efi", StringComparison.OrdinalIgnoreCase) == true;
    internal static InstallBootOrder PlanInstallBoot(List<BootOrderItem> items, string diskPath, string isoPath, string auxiliaryPath)
    {
        var disk = Device(BootDeviceKind.HardDisk, diskPath);
        var dvd = Device(BootDeviceKind.OpticalDrive, isoPath);
        var other = items.Where(i => i != disk && i != dvd && i.Kind != BootDeviceKind.Network);
        string[] original = items.Select(Key).ToArray();
        if (original.Distinct().Count() != original.Length) throw new InvalidDataException("Ambiguous firmware entries.");
        string? auxiliary = items.SingleOrDefault(i => i.Kind == BootDeviceKind.OpticalDrive &&
            string.Equals(i.Description, Path.GetFileName(auxiliaryPath), StringComparison.OrdinalIgnoreCase))?.FwPath;
        return new(original, new[] { disk, dvd }.Concat(other).Select(Key).ToArray(), Key(disk), Key(dvd), auxiliary,
            items.Where(i => i.Kind == BootDeviceKind.Network).ToDictionary(Key, i => i.Reference.ToString()!));

        BootOrderItem Device(BootDeviceKind kind, string path) => items.Single(i => i.Kind == kind && !FileBoot(i) &&
            string.Equals(i.Description, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
    }

    internal static Task<ApiResponse> ApplyInstallBootAsync(Guid vm, List<BootOrderItem> current, InstallBootOrder plan)
        => WriteBootOrderAsync(vm, plan.Installed.Select(key => current.Single(i => Key(i) == key)).ToList(), plan.Original);

    internal static Task<bool> RestoreInstallBootAsync(Guid vm, InstallBootOrder plan) =>
        HostResourceLock.RunAsync(VmSettingsWriteLock.Resource(vm), () => RestoreLockedAsync(vm, plan));

    private static async Task<bool> RestoreLockedAsync(Guid vm, InstallBootOrder plan)
    {
        var state = await VmConfigurationState.ReadAsync(vm);
        if (!state.HasData) return false;
        var order = await GetBootOrderAsync(vm);
        if (!order.HasData) return false;
        var items = order.Data!;
        string[] keys = items.Select(Key).ToArray();
        // A relative reorder/removal of the surviving protected entries belongs to the user.
        string[] managed = plan.Installed.Where(k => k != plan.Auxiliary || keys.Contains(k)).ToArray();
        if (!keys.Where(plan.Installed.Contains).SequenceEqual(managed) || keys.Any(plan.NetworkSources.ContainsKey)) return true;
        if (state.Data!.Generation == 1 && !state.Data.IsPoweredOff) return false;
        var byKey = items.ToDictionary(Key);
        foreach (var (key, reference) in plan.NetworkSources)
        {
            if (byKey.ContainsKey(key)) continue;
            if (state.Data.Generation == 1)
                byKey[key] = new() { OwnerVmId = vm, Reference = 3, Kind = BootDeviceKind.Network };
            else
            {
                var fw = await WmiApi.GetByPathAsync(reference, obj => obj["FirmwareDevicePath"]?.ToString() ?? "");
                if (!fw.HasData || fw.Data != key) continue;
                byKey[key] = new() { OwnerVmId = vm, Reference = reference, FwPath = key, Kind = BootDeviceKind.Network };
            }
        }
        // Preserve positions of newly created firmware entries and the installed OS/disk priority.
        var restore = new Queue<BootOrderItem>(plan.Original.Where(k => k != plan.Disk && byKey.ContainsKey(k)).Select(k => byKey[k]));
        var merged = new List<BootOrderItem>();
        foreach (var i in items)
        {
            if (!plan.Installed.Contains(Key(i)) || Key(i) == plan.Disk) merged.Add(i);
            else if (restore.TryDequeue(out var next)) merged.Add(next);
        }
        merged.AddRange(restore);
        return (await WriteBootOrderAsync(vm, merged, keys)).Success;
    }
}
