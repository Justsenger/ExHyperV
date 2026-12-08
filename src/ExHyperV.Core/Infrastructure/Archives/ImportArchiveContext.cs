using ExHyperV.Services;

namespace ExHyperV.Tools;

// One budget for the entire preparation batch, including parallel child imports.
internal sealed class ImportArchiveContext
{
    private readonly object gate = new();
    private long consumed;
    internal string? Password { get; private set; }
    internal int? MaxEntries { get; }
    internal long? MaxEntryBytes { get; }
    internal long? MaxTotalBytes { get; }
    internal string TemporaryDirectory { get; }
    internal (string Path, string Identity, string Sha256)? PreviewSource { get; set; }

    internal ImportArchiveContext(VmImportArchiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxEntries < 0 || options.MaxEntryBytes < 0 || options.MaxTotalBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(options), SR.Infra_ZipDecompressionQuotaNegative);
        Password = options.Password;
        MaxEntries = options.MaxEntries;
        MaxEntryBytes = options.MaxEntryBytes;
        MaxTotalBytes = options.MaxTotalBytes;
        if (options.TemporaryDirectory != null
            && (string.IsNullOrWhiteSpace(options.TemporaryDirectory)
                || !Path.IsPathFullyQualified(options.TemporaryDirectory)))
            throw new ArgumentException(SR.Infra_ZipPreviewDirectoryNotAbsolute, nameof(options));
        TemporaryDirectory = Path.GetFullPath(options.TemporaryDirectory ?? Path.GetTempPath());
        if (!Directory.Exists(TemporaryDirectory))
            throw new DirectoryNotFoundException(SR.Infra_ZipPreviewDirectoryNotFound + TemporaryDirectory);
        for (DirectoryInfo? parent = new(TemporaryDirectory); parent != null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(SR.Infra_ZipPreviewDirectoryReparsePoint + parent.FullName);
    }

    internal void ClearPassword() => Password = null;

    internal static void Check(long value, long? limit, string name, string? entry = null)
    {
        if (limit is long maximum && value > maximum)
            throw new VmImportArchiveException(VmImportArchiveError.LimitExceeded,
                SR.Infra_ZipLimitExceeded(name,maximum), entry, name, maximum, value);
    }

    internal void CheckRemaining(long declaredBytes)
    {
        lock (gate)
            Check(checked(consumed + declaredBytes), MaxTotalBytes, nameof(VmImportArchiveOptions.MaxTotalBytes));
    }

    internal void Consume(int bytes, string entry)
    {
        lock (gate)
        {
            consumed = checked(consumed + bytes);
            Check(consumed, MaxTotalBytes, nameof(VmImportArchiveOptions.MaxTotalBytes), entry);
        }
    }
}
