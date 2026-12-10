using System.Security.Cryptography;
using System.Text;

namespace ExHyperV.Models;

// 原生路径只保留在 Core 内；公开调用方只回传与 VM、挂接和介质配置绑定的摘要。
internal sealed record VmStorageResourceIdentity(string InstanceId, string ObjectPath, int ResourceType,
    string Parent, string AddressOnParent, string ResourceSubType, string[] HostResources)
{
    internal VmStorageResourceIdentity Snapshot() => this with { HostResources = HostResources.ToArray() };

    internal bool Matches(VmStorageResourceIdentity other) =>
        Same(InstanceId, other.InstanceId) && ResourceType == other.ResourceType &&
        Same(Parent, other.Parent) && Same(AddressOnParent, other.AddressOnParent) &&
        Same(ResourceSubType, other.ResourceSubType) &&
        HostResources.SequenceEqual(other.HostResources, StringComparer.OrdinalIgnoreCase);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

internal sealed class VmStorageSelection
{
    internal Guid VmId { get; }
    internal VmStorageResourceIdentity Controller { get; }
    internal VmStorageResourceIdentity Slot { get; }
    internal VmStorageResourceIdentity[] Media { get; }
    internal HostDiskSnapshot? PhysicalDisk { get; }
    internal string Token { get; }
    internal string DeviceToken { get; }

    internal VmStorageSelection(Guid vmId, VmStorageResourceIdentity controller, VmStorageResourceIdentity slot,
        IEnumerable<VmStorageResourceIdentity> media, HostDiskSnapshot? physicalDisk = null)
    {
        VmId = vmId;
        Controller = controller.Snapshot();
        Slot = slot.Snapshot();
        Media = media.OrderBy(item => item.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Snapshot()).ToArray();
        PhysicalDisk = physicalDisk;
        Token = CreateToken();
        DeviceToken = CreateDeviceToken();
    }

    internal bool IsValid => VmId != Guid.Empty && Valid(Controller) && Valid(Slot) &&
        Media.Length <= 1 && Media.All(Valid);

    private static bool Valid(VmStorageResourceIdentity item) =>
        !string.IsNullOrWhiteSpace(item.InstanceId) && !string.IsNullOrWhiteSpace(item.ObjectPath);

    internal bool SameSlot(VmStorageSelection other) => VmId == other.VmId &&
        string.Equals(Slot.InstanceId, other.Slot.InstanceId, StringComparison.OrdinalIgnoreCase);

    internal bool Matches(VmStorageSelection other, bool mediaRemoved) => SameSlot(other) &&
        Controller.Matches(other.Controller) && Slot.Matches(other.Slot) &&
        (mediaRemoved ? other.Media.Length == 0 : Token == other.Token);

    private string CreateDeviceToken()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(VmId.ToByteArray());
            foreach (var item in new[] { Controller, Slot })
            {
                writer.Write(item.InstanceId.ToUpperInvariant());
                writer.Write(item.ResourceType);
                writer.Write(item.Parent.ToUpperInvariant());
                writer.Write(item.AddressOnParent.ToUpperInvariant());
                writer.Write(item.ResourceSubType.ToUpperInvariant());
            }
        }
        return "device.v1." + Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    private string CreateToken()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(VmId.ToByteArray());
            Write(Controller); Write(Slot);
            writer.Write(Media.Length);
            foreach (var item in Media) Write(item);
            writer.Write(PhysicalDisk != null);
            if (PhysicalDisk is { } disk)
            {
                writer.Write(disk.Number); Text(disk.UniqueId); Text(disk.SerialNumber); writer.Write(disk.SizeBytes);
            }

            void Text(string value) => writer.Write(value.ToUpperInvariant());
            void Write(VmStorageResourceIdentity item)
            {
                Text(item.InstanceId); writer.Write(item.ResourceType);
                Text(item.Parent); Text(item.AddressOnParent); Text(item.ResourceSubType);
                writer.Write(item.HostResources.Length);
                foreach (string resource in item.HostResources) Text(resource);
            }
        }
        return "v1." + Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }
}
