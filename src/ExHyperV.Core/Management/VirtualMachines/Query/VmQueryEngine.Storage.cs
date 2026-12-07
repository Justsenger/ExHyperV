using System.Text.RegularExpressions;
using ExHyperV.Models;

namespace ExHyperV.Services;

internal sealed partial class VmQueryEngine
{
    private ReadResult BuildStorage()
    {
        var rasd = Read("Rasd"); var sasd = Read("Sasd");
        if (rasd.State != VmQueryValueState.Available) return rasd;
        if (sasd.State != VmQueryValueState.Available) return sasd;
        var host = Read("HostDisks"); var hv = Read("HvDisks");
        var result = new List<RawRow>();
        foreach (Guid id in _ids)
        {
            var all = rasd.Rows.Concat(sasd.Rows).Where(r => Owned(r, id)).GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First()).ToArray();
            var children = all.Where(r => r.Text("Parent").Length > 0).ToLookup(r => RefId(r.Text("Parent")), StringComparer.OrdinalIgnoreCase);
            int scsi = 0, ide = 0;
            foreach (var controller in all.Where(r => Convert.ToInt32(r["ResourceType"]) is 5 or 6).OrderBy(r => Convert.ToInt32(r["ResourceType"])))
            {
                bool isScsi = Convert.ToInt32(controller["ResourceType"]) == 6;
                int number = isScsi ? scsi++ : ide++;
                foreach (var slot in children[controller.Key].Where(r => Convert.ToInt32(r["ResourceType"]) is 16 or 17))
                {
                    var media = children[slot.Key].Where(r => Convert.ToInt32(r["ResourceType"]) is 31 or 16 or 22).ToArray();
                    var attachment = media.Length == 1 ? media[0] : slot;
                    string path = attachment.Strings("HostResource").FirstOrDefault()?.Trim('"') ?? "";
                    bool physical = path.Contains("Msvm_DiskDrive", StringComparison.OrdinalIgnoreCase) || path.Contains("PHYSICALDRIVE", StringComparison.OrdinalIgnoreCase);
                    bool physicalOptical = path.Contains("CDROM", StringComparison.OrdinalIgnoreCase) || path.Contains("Msvm_OpticalDrive", StringComparison.OrdinalIgnoreCase);
                    var row = Row(slot.Key, id, ("AttachmentId", slot.Key), ("ControllerType", isScsi ? "SCSI" : "IDE"),
                        ("ControllerNumber", number), ("ControllerLocation", int.TryParse(slot.Text("AddressOnParent"), out var loc) ? loc : null),
                        ("DriveType", Convert.ToInt32(slot["ResourceType"]) == 16 ? "DvdDrive" : "HardDisk"),
                        ("DiskType", path.Length == 0 ? "Empty" : physical || physicalOptical ? "Physical" : "Virtual"), ("Path", path));
                    if (media.Length > 1)
                    {
                        foreach (var field in request.Fields.Where(f => f.Collection == VmQueryCollection.Storage && f.Property is not ("AttachmentId" or "ControllerType" or "ControllerNumber" or "ControllerLocation" or "DriveType")))
                            row.Values[field.Property] = field.Make(VmQueryValueState.Ambiguous, null, sasd.Time, SR.Query_MultipleSlotMediaRecords);
                        result.Add(row); continue;
                    }
                    foreach (string prop in new[] { "DiskNumber", "DiskModel", "SerialNumber", "PnpDeviceId", "IsPassthroughStale" })
                        row.Values[prop] = null;
                    if (physical)
                    {
                        string deviceId = RefId(path, "DeviceID");
                        var disks = hv.Rows.Where(r => r.Key.Equals(deviceId, StringComparison.OrdinalIgnoreCase)).ToArray();
                        int? diskNumber = disks.Length == 1 && disks[0]["DriveNumber"] != null ? Convert.ToInt32(disks[0]["DriveNumber"]) : null;
                        bool stale = diskNumber == null;
                        if (diskNumber == null)
                        {
                            var match = Regex.Match(deviceId.Length > 0 ? deviceId : path, deviceId.Length > 0 ? @"\\(\d+)$" : @"PHYSICALDRIVE(\d+)", RegexOptions.IgnoreCase);
                            if (match.Success && int.TryParse(match.Groups[1].Value, out int parsed)) diskNumber = parsed;
                        }
                        var disk = diskNumber.HasValue ? host.Rows.SingleOrDefault(r => r.Key == diskNumber.Value.ToString()) : null;
                        row.Values["DiskNumber"] = diskNumber;
                        row.Values["IsPassthroughStale"] = hv.State == VmQueryValueState.Available ? stale : Failure(VmStorageFields.IsPassthroughStale, hv);
                        row.Values["DiskModel"] = disk?["Model"];
                        row.Values["SerialNumber"] = disk?["SerialNumber"]?.ToString()?.Trim();
                        row.Values["PnpDeviceId"] = disk?["PNPDeviceID"];
                        row.Values["@PhysicalSize"] = host.State == VmQueryValueState.Available ? disk?["Size"] : Failure(VmStorageFields.CapacityBytes, host);
                        foreach (var field in request.Fields.Where(f => f.Collection == VmQueryCollection.Storage && f.Property is "DiskModel" or "SerialNumber" or "PnpDeviceId"))
                            if (host.State != VmQueryValueState.Available) row.Values[field.Property] = Failure(field, host);
                        if (hv.State != VmQueryValueState.Available) row.Values["DiskNumber"] = Failure(VmStorageFields.DiskNumber, hv);
                    }
                    else foreach (var field in request.Fields.Where(f => f.Collection == VmQueryCollection.Storage && f.Property is "DiskNumber" or "DiskModel" or "SerialNumber" or "PnpDeviceId" or "IsPassthroughStale"))
                        row.Values[field.Property] = field.Make(VmQueryValueState.NotApplicable, null, rasd.Time, SR.Query_NotPhysicalHardDisk);
                    result.Add(row);
                }
            }
        }
        return Done(result);
    }

    private async Task<ReadResult> BuildDiskFilesAsync()
    {
        var storage = await DerivedAsync("Storage").ConfigureAwait(false);
        if (storage.State != VmQueryValueState.Available) return storage;
        return await Task.Run(() =>
        {
            using var reader = new VmQueryService.DiskSettingsReader();
            var cached = new Dictionary<string, (long Size, long Max, string Type, PerformanceSampleInfo? SizeSample, PerformanceSampleInfo? CapacitySample, string? ParentPath, int? DiffDepth, string? BasePath, string? ChainError, bool IsOptical)>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<RawRow>();
            bool readCapacity = request.Fields.Contains(VmStorageFields.CapacityBytes) || request.Fields.Contains(VmStorageFields.VirtualDiskType);
            bool readDiffChain = request.Fields.Contains(VmStorageFields.ParentPath)
                || request.Fields.Contains(VmStorageFields.DiffDepth)
                || request.Fields.Contains(VmStorageFields.BasePath);
            foreach (var item in storage.Rows)
            {
                token.ThrowIfCancellationRequested();
                var values = new Dictionary<string, object?>();
                string path = item.Text("Path");
                if (item["Path"] is VmQueryValue invalid)
                {
                    foreach (var field in request.Fields.Where(f => f.Source == "DiskFiles")) values[field.Property] = field.Make(invalid.State, null, invalid.ObservedAtUtc, invalid.Error);
                }
                else if (item.Text("DiskType") == "Empty")
                {
                    foreach (var field in request.Fields.Where(f => f.Source == "DiskFiles")) values[field.Property] = field.Make(VmQueryValueState.NotApplicable, null, storage.Time, SR.Query_SlotEmpty);
                }
                else if (item.Text("DiskType") == "Physical")
                {
                    values["CapacityBytes"] = item["@PhysicalSize"] is VmQueryValue sizeFailure ? sizeFailure
                        : item["@PhysicalSize"] == null ? null : Convert.ToInt64(item["@PhysicalSize"]);
                    values["FileSizeBytes"] = VmStorageFields.FileSizeBytes.Make(VmQueryValueState.NotApplicable, null, storage.Time, SR.Query_PhysicalDiskNoFileUsage);
                    values["VirtualDiskType"] = VmStorageFields.VirtualDiskType.Make(VmQueryValueState.NotApplicable, null, storage.Time, SR.Query_NotVirtualDiskFile);
                    values["ParentPath"] = VmStorageFields.ParentPath.Make(VmQueryValueState.NotApplicable, null, storage.Time, SR.Query_NotVirtualDiskFile);
                    values["DiffDepth"] = VmStorageFields.DiffDepth.Make(VmQueryValueState.NotApplicable, null, storage.Time, SR.Query_NotVirtualDiskFile);
                    values["BasePath"] = VmStorageFields.BasePath.Make(VmQueryValueState.NotApplicable, null, storage.Time, SR.Query_NotVirtualDiskFile);
                }
                else
                {
                    bool isOptical = path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Text("DriveType"), "DvdDrive", StringComparison.OrdinalIgnoreCase);
                    if (!cached.TryGetValue(path, out var entry))
                    {
                        if (isOptical || (!readCapacity && !readDiffChain))
                        {
                            try { long length = new FileInfo(path).Length; entry = (length, length, "ISO", new(PerformanceSampleState.Valid, DateTimeOffset.UtcNow), new(PerformanceSampleState.Valid, DateTimeOffset.UtcNow), null, null, null, null, isOptical); }
                            catch (Exception ex) { entry = (0, 0, "Unknown", new(PerformanceSampleState.Failed, DateTimeOffset.UtcNow, ex.Message), new(PerformanceSampleState.Failed, DateTimeOffset.UtcNow, ex.Message), null, null, null, ex.Message, isOptical); }
                        }
                        else
                        {
                            PerformanceSampleInfo? size = null, capacity = null;
                            var info = VmQueryService.GetDiskSizes(path, reader.Read, (s, c) => { size = s; capacity = c; });
                            (string? ParentPath, int? DiffDepth, string? BasePath, string? Error) chain = readDiffChain
                                ? VmQueryService.GetDiskChainSummary(path, info.DiskType, (p, t) => reader.ReadChain(p, t))
                                : default;
                            entry = (info.Current, info.Max, info.DiskType, size, capacity, chain.ParentPath, chain.DiffDepth, chain.BasePath, chain.Error, false);
                        }
                        cached.Add(path, entry);
                    }
                    DateTimeOffset observed = entry.CapacitySample?.ObservedAtUtc ?? entry.SizeSample?.ObservedAtUtc ?? storage.Time;
                    values["FileSizeBytes"] = VmStorageFields.FileSizeBytes.Make(SampleState(entry.SizeSample), entry.Size, entry.SizeSample?.ObservedAtUtc ?? storage.Time, entry.SizeSample?.Error);
                    values["CapacityBytes"] = VmStorageFields.CapacityBytes.Make(SampleState(entry.CapacitySample), entry.Max, entry.CapacitySample?.ObservedAtUtc ?? storage.Time, entry.CapacitySample?.Error);
                    values["VirtualDiskType"] = VmStorageFields.VirtualDiskType.Make(SampleState(entry.CapacitySample), entry.Type, entry.CapacitySample?.ObservedAtUtc ?? storage.Time, entry.CapacitySample?.Error);
                    if (readDiffChain)
                    {
                        if (entry.IsOptical)
                        {
                            values["ParentPath"] = VmStorageFields.ParentPath.Make(VmQueryValueState.NotApplicable, null, observed, SR.Query_OpticalNoDifferencingParent);
                            values["DiffDepth"] = VmStorageFields.DiffDepth.Make(VmQueryValueState.NotApplicable, null, observed, SR.Query_OpticalNoDifferencingChain);
                            values["BasePath"] = VmStorageFields.BasePath.Make(VmQueryValueState.NotApplicable, null, observed, SR.Query_OpticalNoRootBaseDisk);
                        }
                        else if (string.Equals(entry.Type, "Unknown", StringComparison.OrdinalIgnoreCase))
                        {
                            string err = entry.ChainError ?? entry.CapacitySample?.Error ?? SR.Query_DiskTypeOrChainUnavailable;
                            values["ParentPath"] = VmStorageFields.ParentPath.Make(VmQueryValueState.Unavailable, null, observed, err);
                            values["DiffDepth"] = VmStorageFields.DiffDepth.Make(VmQueryValueState.Unavailable, null, observed, err);
                            values["BasePath"] = VmStorageFields.BasePath.Make(VmQueryValueState.Unavailable, null, observed, err);
                        }
                        else if (!string.Equals(entry.Type, "Differencing", StringComparison.OrdinalIgnoreCase))
                        {
                            values["ParentPath"] = VmStorageFields.ParentPath.Make(VmQueryValueState.NotApplicable, null, observed, SR.Query_StandaloneDiskNoParentPath);
                            values["DiffDepth"] = VmStorageFields.DiffDepth.Make(VmQueryValueState.Available, 0, observed, null);
                            values["BasePath"] = VmStorageFields.BasePath.Make(VmQueryValueState.NotApplicable, null, observed, SR.Query_StandaloneDiskNoRootBasePath);
                        }
                        else
                        {
                            values["ParentPath"] = !string.IsNullOrWhiteSpace(entry.ParentPath)
                                ? VmStorageFields.ParentPath.Make(VmQueryValueState.Available, entry.ParentPath, observed, null)
                                : VmStorageFields.ParentPath.Make(VmQueryValueState.Unavailable, null, observed, entry.ChainError ?? SR.Query_DifferencingParentPathReadFailed);
                            values["DiffDepth"] = entry.DiffDepth.HasValue
                                ? VmStorageFields.DiffDepth.Make(VmQueryValueState.Available, entry.DiffDepth.Value, observed, null)
                                : VmStorageFields.DiffDepth.Make(VmQueryValueState.Unavailable, null, observed, entry.ChainError ?? SR.Query_DifferencingChainDepthUnavailable);
                            values["BasePath"] = !string.IsNullOrWhiteSpace(entry.BasePath)
                                ? VmStorageFields.BasePath.Make(VmQueryValueState.Available, entry.BasePath, observed, null)
                                : VmStorageFields.BasePath.Make(VmQueryValueState.Unavailable, null, observed, entry.ChainError ?? SR.Query_RootBaseDiskUnresolvable);
                        }
                    }
                }
                rows.Add(new(item.Key, values));
            }
            return Done(rows);
        }, token).ConfigureAwait(false);
    }
}
