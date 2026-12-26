using System.Diagnostics;
using ExHyperV.Models;
using ExHyperV.Tools;
using System.Collections.Concurrent;
using System.IO;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        private sealed record DiskChainCacheEntry(DiskFileStamp Stamp, string? ParentPath, int? DiffDepth, string? BasePath, string? Error);
        private static readonly ConcurrentDictionary<string, DiskSizeCacheEntry> _diskSizeCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, DiskChainCacheEntry> _diskChainCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly record struct DiskFileStamp(long Length, long CreationTicks, long WriteTicks);
        private sealed record DiskSizeCacheEntry(DiskFileStamp Stamp, long Max, string Type);

        internal static (long Current, long Max, string DiskType) GetDiskSizes(string path,
            Func<string, (long Max, string Type)> readSettings,
            Action<PerformanceSampleInfo, PerformanceSampleInfo>? reportSamples = null)
        {
            var observed = DateTimeOffset.UtcNow;
            var unavailable = new PerformanceSampleInfo(PerformanceSampleState.Unavailable, observed, SR.Query_DiskFileInfoUnavailable);
            if (string.IsNullOrEmpty(path))
            {
                reportSamples?.Invoke(unavailable, unavailable);
                return (0, 0, "Unknown");
            }
            var before = ReadDiskFileStamp(path, out bool missing);
            if (missing)
            {
                _diskSizeCache.TryRemove(path, out _);
                reportSamples?.Invoke(unavailable, unavailable);
                return (0, 0, "Unknown");
            }
            if (before is DiskFileStamp stamp && _diskSizeCache.TryGetValue(path, out var cached) && cached.Stamp == stamp)
            {
                reportSamples?.Invoke(new(PerformanceSampleState.Valid, observed), new(PerformanceSampleState.Valid, observed));
                return (stamp.Length, cached.Max, cached.Type);
            }
            _diskSizeCache.TryRemove(path, out _);

            (long Max, string Type) metadata = (0, "Unknown");
            string? metadataError = null;
            try { metadata = readSettings(path); }
            catch (Exception error) { metadataError = error.Message; }
            var after = ReadDiskFileStamp(path, out _);
            long currentSize = after?.Length ?? 0;
            bool replaced = before.HasValue && (!after.HasValue || after.Value.CreationTicks != before.Value.CreationTicks);
            bool capacityValid = metadata.Max > 0 && !replaced;
            reportSamples?.Invoke(after.HasValue ? new(PerformanceSampleState.Valid, observed) : unavailable,
                capacityValid ? new(PerformanceSampleState.Valid, observed)
                    : new(PerformanceSampleState.Unavailable, observed, metadataError
                        ?? (replaced ? SR.Query_DiskFileChangedWhileReading : SR.Query_DiskCapacityUnavailable)));
            // Do not persist fallback/error results, or publish a query against a file
            // that changed while metadata was read. Concurrent readers publish complete entries.
            if (metadata.Max > 0 && before is DiskFileStamp unchanged && after == before)
                _diskSizeCache[path] = new(unchanged, metadata.Max, metadata.Type);
            return (currentSize, capacityValid ? metadata.Max : 0, capacityValid ? metadata.Type : "Unknown");
        }

        internal static (string? ParentPath, int? DiffDepth, string? BasePath, string? Error) GetDiskChainSummary(
            string path,
            string diskType,
            Func<string, string, (string? ParentPath, int? DiffDepth, string? BasePath)> readChain)
        {
            if (string.IsNullOrEmpty(path))
                return (null, null, null, SR.Query_DiskFilePathUnavailable);
            if (string.Equals(diskType, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                _diskChainCache.TryRemove(path, out _);
                return (null, null, null, SR.Query_DiskAllocationTypeUnavailable);
            }
            if (!string.Equals(diskType, "Differencing", StringComparison.OrdinalIgnoreCase))
            {
                _diskChainCache.TryRemove(path, out _);
                return (null, 0, null, null);
            }
            var before = ReadDiskFileStamp(path, out bool missing);
            if (missing)
            {
                _diskChainCache.TryRemove(path, out _);
                return (null, null, null, SR.Query_DiskFileNotFound);
            }
            if (before is DiskFileStamp stamp && _diskChainCache.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                return (cached.ParentPath, cached.DiffDepth, cached.BasePath, cached.Error);
            _diskChainCache.TryRemove(path, out _);

            (string? ParentPath, int? DiffDepth, string? BasePath) chain = default;
            string? chainError = null;
            try { chain = readChain(path, diskType); }
            catch (Exception error) { chainError = error.Message; }
            var after = ReadDiskFileStamp(path, out _);
            bool replaced = before.HasValue && (!after.HasValue || after.Value.CreationTicks != before.Value.CreationTicks);
            if (replaced)
                return (null, null, null, SR.Query_DiskFileChangedWhileReading);
            if (!string.IsNullOrWhiteSpace(chain.ParentPath) && !string.IsNullOrWhiteSpace(chain.BasePath)
                && before is DiskFileStamp unchanged && after == before)
            {
                _diskChainCache[path] = new(unchanged, chain.ParentPath, chain.DiffDepth, chain.BasePath, chainError);
            }
            return (chain.ParentPath, chain.DiffDepth, chain.BasePath, chainError);
        }

        private static DiskFileStamp? ReadDiskFileStamp(string path, out bool missing)
        {
            missing = false;
            try
            {
                var file = new FileInfo(path);
                // Length preserves the precise exception that Exists would hide (including access denied).
                long length = file.Length;
                return new(length, file.CreationTimeUtc.Ticks, file.LastWriteTimeUtc.Ticks);
            }
            catch (Exception exception)
            {
                missing = IsMissingLocalDiskFile(path, exception);
                return null;
            }
        }

        internal static bool IsMissingLocalDiskFile(string path, Exception exception) =>
            // Keep UNC, device and relative paths conservative: a host service may see them differently.
            path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
            (path[2] == '\\' || path[2] == '/') &&
            exception is FileNotFoundException or DirectoryNotFoundException;

        // 单次组装范围内的读取器；不缓存磁盘句柄或跨调用持有原生缓冲区。
        internal sealed class DiskSettingsReader : IDisposable
        {
            private readonly Func<IDisposable?> _createService;
            private readonly Func<IDisposable, string, (bool Success, long Max, string Type)> _readSettings;
            private IDisposable? _service;
            private bool _disposed;

            internal DiskSettingsReader() : this(() => new VirtualDiskMetadataReader(),
                (reader, path) => ReadDiskSettings((VirtualDiskMetadataReader)reader, path)) { }

            internal DiskSettingsReader(Func<IDisposable?> createService,
                Func<IDisposable, string, (bool Success, long Max, string Type)> readSettings)
            {
                _createService = createService;
                _readSettings = readSettings;
            }

            internal (long Max, string Type) Read(string path)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                try
                {
                    _service ??= _createService();
                    if (_service == null) return (0, "Unknown");
                    var result = _readSettings(_service, path);
                    if (!result.Success) ReleaseService();
                    return (result.Max, result.Type);
                }
                catch (Exception ex)
                {
                    CoreDiagnostics.Report("DiskSettingsQueryFailed", TraceEventType.Verbose, error: ex);
                    ReleaseService();
                    return (0, "Unknown");
                }
            }

            internal (string? ParentPath, int? DiffDepth, string? BasePath) ReadChain(string path, string? knownType)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                try
                {
                    _service ??= _createService();
                    if (_service is VirtualDiskMetadataReader metadataReader)
                        return metadataReader.ReadDifferencingChainSummary(path, knownType);
                    return (null, null, null);
                }
                catch
                {
                    ReleaseService();
                    throw;
                }
            }

            private void ReleaseService()
            {
                var service = _service;
                _service = null;
                // Cleanup failure must not replace the existing per-disk fallback or abort the list.
                try { service?.Dispose(); } catch (Exception diagnosticError) { CoreDiagnostics.Report("StorageServiceCleanupFailed", error: diagnosticError); }
            }

            public void Dispose()
            {
                _disposed = true;
                ReleaseService();
            }
        }

        private static (bool Success, long Max, string Type) ReadDiskSettings(VirtualDiskMetadataReader reader, string path)
        {
            try
            {
                var (max, type) = reader.ReadSettings(path);
                return (true, max, type);
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("DiskSettingsReadFailed", TraceEventType.Verbose, error: ex);
                return (false, 0, "Unknown");
            }
        }
    }
}
