using System.Security.Cryptography;
using System.Text.Json;
using ExHyperV.Vmcx;
using ExHyperV.Vmcx.Internal;

namespace ExHyperV.Tools;

// Running VMs keep .vmcx open with write access in vmms.exe, which rejects FileShare.Read and direct VmcxStore.Open.
// Snapshot a SHA-256 verified read-only temporary copy without beginning a write transaction, then delete it immediately.
internal static class VmcxManifest
{
    private const long MaxBytes = 32L * 1024 * 1024;
    internal readonly record struct Slot(int Number, bool Gpu, Guid Instance);
    private static readonly Guid Gpu = new("99dcd00c-fbd6-42d3-9dfd-1b5ad7058f61");
    private static readonly Guid Dda = new("2fcc454e-a36a-4c77-bb5e-a2d75a51f02c");

    internal static List<Slot> Read(long count, Func<string, string> read)
    {
        if (count is < 0 or > 4096) throw new InvalidDataException();
        var devices = new List<Slot>();
        for (int n = 1; n <= count; n++)
        {
            string path = FormattableString.Invariant($"/configuration/manifest/vdev{n:D3}/");
            if (!Guid.TryParse(read(path + "device"), out var kind) || (kind != Gpu && kind != Dda)) continue;
            if (!Guid.TryParse(read(path + "instance"), out var id)) throw new InvalidDataException();
            devices.Add(new(n, kind == Gpu, id));
        }
        return devices;
    }

    internal static List<Slot> Capture(string? root, string? file, Func<string, List<Slot>>? readSnapshot = null)
    {
        if (file == null || !string.Equals(Path.GetExtension(file), ".vmcx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        string path = Path.IsPathFullyQualified(file) ? file
            : root != null && Path.IsPathFullyQualified(root) ? Path.Combine(root, file) : throw new InvalidDataException();
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.AsSpan(2).Contains(':') ||
            new DriveInfo(path).DriveType != DriveType.Fixed) throw new NotSupportedException();
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new NotSupportedException();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new NotSupportedException();

        if (readSnapshot == null)
        {
            byte[] buffer;
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1))
            {
                long length = source.Length;
                if (length is <= 0 or > MaxBytes) throw new InvalidDataException();
                buffer = new byte[checked((int)length)];
                bool consistent = false;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(15);
                    source.Position = 0;
                    byte[] before = SHA256.HashData(source);
                    source.Position = 0;
                    source.ReadExactly(buffer);
                    byte[] copied = SHA256.HashData(buffer);
                    source.Position = 0;
                    byte[] after = SHA256.HashData(source);
                    if (before.AsSpan().SequenceEqual(copied) && before.AsSpan().SequenceEqual(after))
                    {
                        consistent = true;
                        break;
                    }
                }
                if (!consistent) throw new IOException();
            }

            var entries = VmDataStoreReader.ReadEntriesFromBuffer(buffer, Guid.NewGuid());
            var values = new Dictionary<string, VmcxValue>(entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry.Value is not null)
                    values.TryAdd(entry.Path, entry.Value);
            }

            long size = values.TryGetValue("/configuration/manifest/size", out var sizeVal) && sizeVal.Type == VmcxValueType.Integer
                ? sizeVal.GetInteger()
                : throw new InvalidDataException();
            return Read(size, key => values.TryGetValue(key, out var val) && val.Type == VmcxValueType.String
                ? val.GetString()
                : throw new InvalidDataException());
        }

        string tempCopy = Path.Combine(Path.GetTempPath(), "ExHyperV-Diag-" + Guid.NewGuid().ToString("N") + ".vmcx");
        try
        {
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1))
            {
                if (source.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
                bool consistent = false;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(15);
                    source.Position = 0;
                    byte[] before = SHA256.HashData(source);
                    source.Position = 0;
                    using (var dst = new FileStream(tempCopy, attempt == 0 ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        source.CopyTo(dst);
                        if (dst.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
                    }
                    byte[] copied;
                    using (var verify = new FileStream(tempCopy, FileMode.Open, FileAccess.Read, FileShare.Read))
                        copied = SHA256.HashData(verify);
                    source.Position = 0;
                    byte[] after = SHA256.HashData(source);
                    if (before.AsSpan().SequenceEqual(copied) && before.AsSpan().SequenceEqual(after))
                    {
                        consistent = true;
                        break;
                    }
                }
                if (!consistent) throw new IOException();
            }

            return readSnapshot(tempCopy);
        }
        finally
        {
            try { if (File.Exists(tempCopy)) File.Delete(tempCopy); }
            catch (Exception) { }
        }
    }

    internal static void Write(Utf8JsonWriter json, PackageIds ids, Func<string, object?> get, Func<string, List<Slot>>? readSnapshot = null)
    {
        List<Slot> slots;
        try { slots = Capture(get("ConfigurationDataRoot") as string, get("ConfigurationFile") as string, readSnapshot); }
        catch (Exception e) { json.WriteNumber("vmcxHResult", e.HResult); return; }
        json.WriteStartArray("manifestDevices");
        foreach (var slot in slots)
        {
            json.WriteStartObject();
            json.WriteNumber("vdev", slot.Number);
            json.WriteString("type", slot.Gpu ? "gpuPartition" : "dda");
            json.WriteString("instance", ids.Map("vdev", slot.Instance.ToString("D")));
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
