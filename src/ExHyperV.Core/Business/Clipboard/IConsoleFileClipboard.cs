namespace ExHyperV.Services;

internal interface IConsoleFileClipboard
{
    event Action<ConsoleRemoteFiles>? FilesReceived;
    // Transfers ownership of the pinned selection, including on failure.
    Task<bool> AnnounceAsync(ConsoleLocalFiles files, CancellationToken token);
    bool IsCurrent(ConsoleLocalFiles selection);
    bool PasteIfCurrent(ConsoleLocalFiles selection);
    void RevokeFiles();
}

internal sealed class ConsoleRemoteFiles(ConsoleFileDescriptor[] entries, uint epoch, FreeRdpConsoleConnection connection)
{
    internal IReadOnlyList<ConsoleFileDescriptor> Entries => entries;
    internal uint Epoch => epoch;
    internal bool IsCurrent => connection.IsCurrent(this);
    internal Task<byte[]> RequestAsync(int index, uint flags, long offset, int length, CancellationToken token) =>
        connection.RequestFileAsync(this, index, flags, offset, length, token);
}
