using System.Buffers.Binary;
using System.Text;

namespace ExHyperV.Services;

internal sealed partial class HvRdpConsoleConnection : IConsoleRemoteFileSource
{
    private readonly InboundFileRequestGate inboundFiles = new();
    private ConsoleLocalFiles? localFiles;
    private ConsoleRemoteFiles? remoteFiles;
    private TaskCompletionSource<bool>? announcement;
    private readonly Dictionary<uint, TaskCompletionSource<byte[]>> reads = [];
    private uint nextStreamId, remoteFileEpoch;
    private static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(30);
    private Action<ConsoleRemoteFiles>? filesReceived;
    public event Action<ConsoleRemoteFiles>? FilesReceived
    {
        add
        {
            lock (gate)
            {
                if (!stopping && filesReceived == null) transport?.Send(15, [1, 0, 0, 0]);
                filesReceived += value;
            }
        }
        remove
        {
            lock (gate)
            {
                filesReceived -= value;
                if (!stopping && filesReceived == null) transport?.Send(15, [0, 0, 0, 0]);
            }
        }
    }

    private bool FileChannelReady => !stopping && transport is { SupportsStreamingFiles: true } && clipboardAvailable && state == ConsoleConnectionState.Connected;
    public bool IsFileClipboardReady { get { lock (gate) return FileChannelReady; } }
    public bool IsCurrent(ConsoleRemoteFiles files) { lock (gate) return FileChannelReady && files == remoteFiles; }
    public void ReportPublishResult(ConsoleRemoteFiles files, bool accepted) { }
    bool IConsoleFileClipboard.IsCurrent(ConsoleLocalFiles files) { lock (gate) return FileChannelReady && files == localFiles; }

    public Task<bool> PasteIfCurrentAsync(ConsoleLocalFiles selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(PasteIfCurrent(selection));
    }

    private bool PasteIfCurrent(ConsoleLocalFiles selection)
    {
        lock (gate)
        {
            if (!FileChannelReady || localFiles != selection || announcement?.Task is not { IsCompletedSuccessfully: true, Result: true })
                return false;
            Span<byte> revision = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(revision, clipboardRevision);
            return transport!.Send(14, revision);
        }
    }

    private void ClearFileState()
    {
        localFiles?.Dispose();
        localFiles = null;
        remoteFiles = null;
        announcement?.TrySetResult(false);
        announcement = null;
        foreach (var pending in reads.Values) pending.TrySetCanceled();
        reads.Clear();
    }

    public void RevokeFiles()
    {
        lock (gate)
        {
            if (localFiles != null && FileChannelReady && transport!.SetClipboard(new byte[4])) unchecked { clipboardRevision++; }
            ClearFileState();
        }
    }

    public async Task<bool> AnnounceAsync(ConsoleLocalFiles files, CancellationToken token)
    {
        Task<bool> accepted;
        lock (gate)
        {
            if (token.IsCancellationRequested || !FileChannelReady || !transport!.AnnounceFiles(files, unchecked(clipboardRevision + 1), token))
            {
                files.Dispose();
                return false;
            }
            ClearFileState();
            unchecked { clipboardRevision++; }
            localFiles = files;
            announcement = new(TaskCreationOptions.RunContinuationsAsynchronously);
            accepted = announcement.Task;
        }
        try
        {
            if (await accepted.WaitAsync(FileTimeout, token).ConfigureAwait(false))
            {
                lock (gate)
                    if (localFiles == files && FileChannelReady && !token.IsCancellationRequested) return true;
            }
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        lock (gate) { if (localFiles == files) RevokeFiles(); }
        return false;
    }

    private void OnFileEvent(uint kind, byte[] data, uint a, uint b)
    {
        ConsoleRemoteFiles? receivedFiles = null;
        Action<ConsoleRemoteFiles>? receivedHandlers = null;
        lock (gate)
        {
            if (!FileChannelReady) return;
            switch (kind)
            {
                case 12 when data.Length == 28:
                    // At most 32 requests can be outstanding. Disk IO runs outside both transport locks.
                    var source = a == clipboardRevision ? localFiles : null;
                    if (source == null || !inboundFiles.TryEnter())
                    {
                        ReplyToFileRequest(null, a, data);
                        break;
                    }
                    _ = Task.Run(() =>
                    {
                        try { ReplyToFileRequest(source, a, data); }
                        finally { inboundFiles.Exit(); }
                    });
                    break;
                case 13 when a == clipboardRevision && b == remoteFileEpoch:
                    ConsoleFileDescriptor[] entries;
                    try { entries = ConsoleFileDescriptor.Decode(data); }
                    catch (Exception e) when (e is InvalidDataException or DecoderFallbackException) { return; }
                    receivedFiles = new ConsoleRemoteFiles(entries, b, this);
                    remoteFiles = receivedFiles;
                    receivedHandlers = filesReceived;
                    break;
                case 14 when reads.TryGetValue(a, out var pending):
                    if (b == 1) pending.TrySetResult(data);
                    else pending.TrySetException(new IOException("The remote clipboard read failed."));
                    break;
                case 15 when a == clipboardRevision:
                    announcement?.TrySetResult(b == 1);
                    break;
                case 16 when a == clipboardRevision:
                    ClearFileState();
                    remoteFileEpoch = b;
                    break;
            }
        }
        if (receivedFiles != null) Raise(receivedHandlers, receivedFiles);
    }

    private void ReplyToFileRequest(ConsoleLocalFiles? source, uint revision, byte[] request)
    {
        byte[]? content = null;
        try
        {
            content = source?.Read(BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(4)),
                BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(8)), BinaryPrimitives.ReadInt64LittleEndian(request.AsSpan(12)),
                BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(20)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException or UnauthorizedAccessException) { }
        lock (gate)
        {
            if (!FileChannelReady) return;
            if (revision != clipboardRevision || source != localFiles) content = null;
            byte[] packet = new byte[12 + (content?.Length ?? 0)];
            BinaryPrimitives.WriteUInt32LittleEndian(packet, revision);
            request.AsSpan(0, 4).CopyTo(packet.AsSpan(4));
            if (content != null)
            {
                packet[8] = 1;
                content.CopyTo(packet, 12);
            }
            transport!.Send(12, packet);
        }
    }

    public async Task<byte[]> RequestFileAsync(ConsoleRemoteFiles files, int index, uint flags, long offset, int length, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)index >= files.Entries.Count || files.Entries[index].Directory || offset < 0 ||
            length is < 0 or > ConsoleFileDescriptor.MaxChunk || flags is not (1 or 2) || flags == 1 && (offset != 0 || length != 8) ||
            flags == 2 && files.Entries[index].Size is long size && (offset > size || length > size - offset))
            throw new InvalidDataException("Invalid remote file request.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(FileTimeout);
        uint streamId;
        TaskCompletionSource<byte[]> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (!IsCurrent(files) || reads.Count >= 32 || nextStreamId == uint.MaxValue)
                throw new IOException("The file clipboard is unavailable.");
            streamId = ++nextStreamId; // Never reuse an ID in a connection, including after timeout.
            Span<byte> packet = stackalloc byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(packet, checked((uint)files.Epoch));
            BinaryPrimitives.WriteUInt32LittleEndian(packet[4..], streamId);
            BinaryPrimitives.WriteInt32LittleEndian(packet[8..], index);
            BinaryPrimitives.WriteUInt32LittleEndian(packet[12..], flags);
            BinaryPrimitives.WriteInt64LittleEndian(packet[16..], offset);
            BinaryPrimitives.WriteInt32LittleEndian(packet[24..], length);
            reads.Add(streamId, pending);
            if (!transport!.RequestFile(packet, deadline.Token)) { reads.Remove(streamId); throw new IOException("The clipboard request was refused."); }
        }
        try
        {
            var bytes = await pending.Task.WaitAsync(FileTimeout, token).ConfigureAwait(false);
            if (!IsCurrent(files) || bytes.Length > length || flags == 1 && bytes.Length != 8)
                throw new IOException("Invalid or obsolete clipboard response.");
            return bytes;
        }
        finally { deadline.Cancel(); lock (gate) reads.Remove(streamId); }
    }
}
