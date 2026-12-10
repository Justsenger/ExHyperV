using ExHyperV.Tools;
using System.ComponentModel;
using System.Security.Cryptography;

namespace ExHyperV.Services;

// Captured by the successful CreateVirtualHardDisk callback, before the new disk is attached.
// Hash the freshly created dynamic container, not its (potentially terabyte-sized) virtual
// capacity. This also detects in-place edits that didn't update the VHDX data-write GUID.
internal sealed record InstallDiskReceipt(Guid VmId, int Generation, string Path, string FileId, long Length, string ContentHash)
{
    internal static InstallDiskReceipt? TryCapture(Guid vmId, int generation, string path)
    {
        if (!System.IO.Path.GetExtension(path).Equals(".vhdx", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var file = File.OpenRead(path);
            return new(vmId, generation, System.IO.Path.GetFullPath(path), HostDiskResource.Image(file.SafeFileHandle),
                file.Length, Convert.ToHexString(SHA256.HashData(file)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or NotSupportedException)
        { return null; } // Optional install eligibility must never fail ordinary VM creation.
    }
}
