namespace ExHyperV.Services;

internal interface IConsoleRemoteFileSource
{
    bool IsCurrent(ConsoleRemoteFiles files);
    Task<byte[]> RequestFileAsync(ConsoleRemoteFiles files, int index, uint flags, long offset, int length, CancellationToken token);
    void ReportPublishResult(ConsoleRemoteFiles files, bool accepted);
}

internal interface IConsoleFileClipboard
{
    bool IsFileClipboardReady => true;
    event Action<ConsoleRemoteFiles>? FilesReceived;
    // Transfers ownership of the pinned selection, including on failure.
    Task<bool> AnnounceAsync(ConsoleLocalFiles files, CancellationToken token);
    bool IsCurrent(ConsoleLocalFiles selection);
    bool PasteIfCurrent(ConsoleLocalFiles selection);
    Task<bool> PasteIfCurrentAsync(ConsoleLocalFiles selection, CancellationToken token) =>
        Task.FromResult(PasteIfCurrent(selection));
    void RevokeFiles();
}

internal sealed class ConsoleRemoteFiles(ConsoleFileDescriptor[] entries, ulong epoch, IConsoleRemoteFileSource source)
{
    internal IReadOnlyList<ConsoleFileDescriptor> Entries => entries;
    internal ulong Epoch => epoch;
    internal bool IsCurrent => source.IsCurrent(this);
    internal Task<byte[]> RequestAsync(int index, uint flags, long offset, int length, CancellationToken token) =>
        source.RequestFileAsync(this, index, flags, offset, length, token);
    internal void ReportPublishResult(bool accepted) => source.ReportPublishResult(this, accepted);
}
