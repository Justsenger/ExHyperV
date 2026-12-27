using System.Diagnostics;
using ExHyperV.Tools;
using System.Buffers.Binary;
using System.Text;
using ExHyperV.Services;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    private const ulong ClipHostEpochBit = 0x8000000000000000UL;
    private const int ClipMaxFormatBytes = 16 * 1024 * 1024;
    private const int ClipMaxBundleBytes = 32 * 1024 * 1024;
    private const int ClipMaxSliceBytes = ConsoleIpcWire.MaxClipboardSliceBytes;
    private const int ClipMaxOutboundItems = 64;
    private const uint WireDib = 8u;
    private const uint WireText = 13u;
    private const uint WireHtml = 0x48544D01u;
    private const uint WirePng = 0x504E4701u;
    private static readonly TimeSpan ExtFileTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ExtPasteTimeout = TimeSpan.FromSeconds(10);

    private volatile bool extendedClipboardReady;
    private bool extClipWriterRunning;

    // 3 atomic coalesced control slots (never blocked by bounded data slices)
    private ulong pendingRevokeEpoch;
    private ulong maxRevokedLocalEpoch;
    private (ulong Generation, ulong Epoch, bool Accepted)? pendingFileAck;
    private (ulong Generation, ulong Epoch, ulong PasteId)? pendingPaste;
    private readonly InboundFileRequestGate inboundFiles = new();
    private readonly ExtOutboundBuffer extOutboundQueue = new();
    private TaskCompletionSource? extQueueSpaceWaiter;

    // Local (Host -> Guest) state
    private ulong nextLocalEpochSeq;
    private ulong activeLocalEpoch;
    private ConsoleLocalFiles? localFiles;
    private TaskCompletionSource<bool>? localAnnouncementTcs;
    private bool localAnnounceAccepted;
    private ulong nextPasteId;
    private (ulong Generation, ulong Epoch, ulong PasteId, TaskCompletionSource<bool> Tcs)? pasteInFlight;

    // Remote (Guest -> Host) state
    private ulong activeIncomingEpoch;
    private GuestRichStaging? stagingGuestRich;
    private GuestFileAnnounceStaging? stagingGuestFiles;
    private ConsoleRemoteFiles? remoteFiles;
    private ulong nextRemoteReqId;
    private readonly Dictionary<ulong, PendingRemoteRead> remoteReads = [];

    public event Action<ConsoleRemoteFiles>? FilesReceived;

    public bool IsFileClipboardReady
    {
        get
        {
            lock (gate)
                return ExtendedFileChannelUsableLocked;
        }
    }

    private bool ExtendedFileChannelUsableLocked =>
        !stopping &&
        pipe is { Closed: false } &&
        (pipe.Features & ConsoleIpcWire.ExtendedClipboard) != 0 &&
        extendedClipboardReady &&
        CanWrite(ConsoleCapabilities.Clipboard) &&
        ProviderInfo is { IsReady: true, CanWrite: true };

    private bool ExtendedFileReadUsableLocked =>
        !stopping &&
        pipe is { Closed: false } &&
        (pipe.Features & ConsoleIpcWire.ExtendedClipboard) != 0 &&
        extendedClipboardReady &&
        control.CanView &&
        Clipboard != null &&
        ProviderInfo is { IsReady: true, CanRead: true };

    internal sealed record ExtOutboundItem(
        IpcMessage Type,
        ulong Generation,
        ulong LocalEpochToMatch,
        Action<BinaryWriter> Write);

    // Accessed only under gate. Check whole offers before revoking the previous clipboard.
    internal sealed class ExtOutboundBuffer
    {
        private readonly Queue<ExtOutboundItem> items = [];
        internal int Count => items.Count;
        internal bool CanFit(int count) => count >= 0 && count <= ClipMaxOutboundItems - items.Count;
        internal bool TryEnqueueExtOutboundLocked(ExtOutboundItem item)
        {
            if (!CanFit(1)) return false;
            items.Enqueue(item);
            return true;
        }

        internal bool TryDequeue([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ExtOutboundItem? item)
            => items.TryDequeue(out item);

        internal void Clear() => items.Clear();
    }

    private sealed class GuestRichFormatSlot(uint localId, uint wireId, string? name, int totalBytes)
    {
        internal uint LocalId => localId;
        internal uint WireId => wireId;
        internal string? Name => name;
        internal int TotalBytes => totalBytes;
        internal byte[] Data { get; } = new byte[totalBytes];
        internal int NextOffset;
    }

    private sealed class GuestRichStaging(ulong epoch, List<GuestRichFormatSlot> formats)
    {
        internal ulong Epoch => epoch;
        internal List<GuestRichFormatSlot> Formats => formats;
        internal bool IsComplete => formats.All(f => f.NextOffset == f.TotalBytes);
    }

    private sealed class GuestFileAnnounceStaging(ulong epoch, int entryCount, int totalBytes)
    {
        internal ulong Epoch => epoch;
        internal int EntryCount => entryCount;
        internal int TotalBytes => totalBytes;
        internal byte[] Buffer { get; } = new byte[totalBytes];
        internal int NextOffset;
    }

    private sealed record PendingRemoteRead(
        ulong Epoch,
        int FileIndex,
        uint Flags,
        long Offset,
        int Length,
        TaskCompletionSource<byte[]> Tcs);

    public bool IsCurrent(ConsoleRemoteFiles files)
    {
        lock (gate)
            return ExtendedFileReadUsableLocked && files == remoteFiles;
    }

    bool IConsoleFileClipboard.IsCurrent(ConsoleLocalFiles selection)
    {
        lock (gate)
            return ExtendedFileChannelUsableLocked && selection == localFiles;
    }

    public void ReportPublishResult(ConsoleRemoteFiles files, bool accepted)
    {
        lock (gate)
        {
            if (!ExtendedFileReadUsableLocked || files.Epoch != activeIncomingEpoch)
                return;
            if (!accepted && remoteFiles == files)
                remoteFiles = null;
            pendingFileAck = (control.Generation, files.Epoch, accepted);
            EnsureExtWriterLocked();
        }
    }

    public void RevokeFiles()
    {
        ConsoleLocalFiles? toDispose;
        TaskCompletionSource<bool>? oldAnnounce;
        TaskCompletionSource<bool>? oldPaste;
        lock (gate)
        {
            toDispose = localFiles;
            localFiles = null;
            localAnnounceAccepted = false;
            oldAnnounce = localAnnouncementTcs;
            localAnnouncementTcs = null;
            oldPaste = pasteInFlight?.Tcs;
            pasteInFlight = null;
            pendingPaste = null;

            if (activeLocalEpoch != 0)
            {
                ulong rev = activeLocalEpoch;
                activeLocalEpoch = 0;
                maxRevokedLocalEpoch = Math.Max(maxRevokedLocalEpoch, rev);
                if (!stopping && pipe is { Closed: false } && extendedClipboardReady && CanWrite(ConsoleCapabilities.Clipboard))
                {
                    pendingRevokeEpoch = Math.Max(pendingRevokeEpoch, rev);
                    PurgeObsoleteExtQueueLocked();
                    EnsureExtWriterLocked();
                }
            }

            remoteFiles = null;
            stagingGuestFiles = null;
            CancelAllRemoteReadsLocked();
        }
        toDispose?.Dispose();
        oldAnnounce?.TrySetResult(false);
        oldPaste?.TrySetResult(false);
    }

    public async Task<bool> AnnounceAsync(ConsoleLocalFiles files, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(files);
        ConsoleLocalFiles? previousLocal = null;
        TaskCompletionSource<bool>? previousAnnounce = null;
        TaskCompletionSource<bool>? previousPaste = null;
        TaskCompletionSource<bool> currentAnnounce = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong generation;
        ulong epoch;
        byte[] descriptor = files.Descriptor;
        int entryCount;

        try
        {
            entryCount = BinaryPrimitives.ReadInt32LittleEndian(descriptor);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("ConsoleIpcFileDescriptorInvalid", TraceEventType.Verbose, error: ex);
            files.Dispose();
            return false;
        }

        lock (gate)
        {
            if (token.IsCancellationRequested || !ExtendedFileChannelUsableLocked ||
                entryCount is < 1 or > ConsoleFileDescriptor.MaxFiles ||
                descriptor.Length != 4 + entryCount * 592)
            {
                files.Dispose();
                return false;
            }

            previousLocal = localFiles;
            previousAnnounce = localAnnouncementTcs;
            previousPaste = pasteInFlight?.Tcs;
            pasteInFlight = null;
            pendingPaste = null;
            remoteFiles = null;
            stagingGuestFiles = null;
            stagingGuestRich = null;
            CancelAllRemoteReadsLocked();

            epoch = NextHostEpochLocked();
            generation = control.Generation;
            activeLocalEpoch = epoch;
            pendingRevokeEpoch = 0;
            localFiles = files;
            localAnnounceAccepted = false;
            localAnnouncementTcs = currentAnnounce;
            PurgeObsoleteExtQueueLocked();
        }

        previousLocal?.Dispose();
        previousAnnounce?.TrySetResult(false);
        previousPaste?.TrySetResult(false);

        try
        {
            int totalBytes = descriptor.Length;
            for (int off = 0; off < totalBytes;)
            {
                int sliceLen = Math.Min(ClipMaxSliceBytes, totalBytes - off);
                int capturedOff = off;
                int capturedLen = sliceLen;
                await EnqueueExtOutboundAsync(new ExtOutboundItem(
                    IpcMessage.ClipboardFileAnnounce,
                    generation,
                    epoch,
                    w =>
                    {
                        w.Write(generation);
                        w.Write(epoch);
                        w.Write(entryCount);
                        w.Write(totalBytes);
                        w.Write(capturedOff);
                        w.Write(capturedLen);
                        w.Write(descriptor, capturedOff, capturedLen);
                    }), token).ConfigureAwait(false);
                off += sliceLen;
            }

            if (await currentAnnounce.Task.WaitAsync(ExtFileTimeout, token).ConfigureAwait(false))
            {
                lock (gate)
                {
                    if (localFiles == files && ExtendedFileChannelUsableLocked && !token.IsCancellationRequested)
                    {
                        localAnnounceAccepted = true;
                        return true;
                    }
                }
            }
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) { }

        bool shouldRevoke;
        lock (gate) shouldRevoke = localFiles == files;
        if (shouldRevoke) RevokeFiles();
        return false;
    }

    public async Task<bool> PasteIfCurrentAsync(ConsoleLocalFiles selection, CancellationToken token)
    {
        TaskCompletionSource<bool> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong generation;
        ulong epoch;
        ulong pasteId;

        lock (gate)
        {
            if (token.IsCancellationRequested ||
                !ExtendedFileChannelUsableLocked ||
                !CanWrite(ConsoleCapabilities.Input) ||
                localFiles != selection ||
                !localAnnounceAccepted ||
                activeLocalEpoch == 0 ||
                pasteInFlight != null)
            {
                return false;
            }

            generation = control.Generation;
            epoch = activeLocalEpoch;
            pasteId = ++nextPasteId;
            if (pasteId == 0) pasteId = ++nextPasteId;
            pasteInFlight = (generation, epoch, pasteId, tcs);
            pendingPaste = (generation, epoch, pasteId);
            EnsureExtWriterLocked();
        }

        try
        {
            return await tcs.Task.WaitAsync(ExtPasteTimeout, token).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        catch (OperationCanceledException) { return false; }
        finally
        {
            lock (gate)
            {
                if (pasteInFlight is { } p && p.Generation == generation && p.Epoch == epoch && p.PasteId == pasteId)
                {
                    pasteInFlight = null;
                    if (pendingPaste is { } pp && pp.Generation == generation && pp.Epoch == epoch && pp.PasteId == pasteId)
                        pendingPaste = null;
                }
            }
        }
    }

    public async Task<byte[]> RequestFileAsync(
        ConsoleRemoteFiles files,
        int index,
        uint flags,
        long offset,
        int length,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)index >= files.Entries.Count || files.Entries[index].Directory || offset < 0 ||
            length is < 0 or > ConsoleFileDescriptor.MaxChunk || flags is not (1u or 2u) ||
            (flags == 1u && (offset != 0 || length != 8)) ||
            (flags == 2u && files.Entries[index].Size is long known && (offset > known || length > known - offset)))
            throw new InvalidDataException("Invalid remote file request.");

        ulong reqId;
        ulong generation;
        ulong epoch = files.Epoch;
        TaskCompletionSource<byte[]> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (gate)
        {
            if (!IsCurrent(files) || !CanWrite(ConsoleCapabilities.Clipboard) || remoteReads.Count >= 32)
                throw new IOException("The file clipboard is unavailable.");
            reqId = ++nextRemoteReqId;
            if (reqId == 0) reqId = ++nextRemoteReqId;
            generation = control.Generation;
            if (!extOutboundQueue.TryEnqueueExtOutboundLocked(new ExtOutboundItem(
                IpcMessage.ClipboardFileRequest,
                generation,
                0,
                w =>
                {
                    w.Write(generation);
                    w.Write(epoch);
                    w.Write(reqId);
                    w.Write(index);
                    w.Write(flags);
                    w.Write(offset);
                    w.Write(length);
                }))) throw new IOException("The file clipboard queue is full.");
            remoteReads.Add(reqId, new PendingRemoteRead(epoch, index, flags, offset, length, tcs));
            EnsureExtWriterLocked();
        }

        try
        {
            byte[] bytes = await tcs.Task.WaitAsync(ExtFileTimeout, token).ConfigureAwait(false);
            if (!IsCurrent(files) || bytes.Length > length || (flags == 1u && bytes.Length != 8))
                throw new IOException("Invalid or obsolete clipboard response.");
            if (flags == 2u && files.Entries[index].Size is long expectedSize &&
                offset < expectedSize && length > 0 && bytes.Length == 0)
                throw new IOException("Unexpected premature EOF from remote clipboard stream.");
            return bytes;
        }
        finally
        {
            lock (gate) remoteReads.Remove(reqId);
        }
    }

    private bool SetExtendedClipboardLocked(ConsoleClipboardData clipboard)
    {
        if (!ExtendedFileChannelUsableLocked || clipboard?.Formats == null || clipboard.Formats.Count > 6)
            return false;

        var accepted = new List<(uint LocalId, uint WireId, string? Name, ReadOnlyMemory<byte> Data)>(clipboard.Formats.Count);
        long budget = 4;
        foreach (var f in clipboard.Formats)
        {
            if (f == null || !TryMapFormatToWire(f.Id, f.Name, out uint wireId, out string? normName) ||
                accepted.Any(x => x.WireId == wireId))
                continue;
            int len = f.Data.Length;
            if (len is <= 0 or > ClipMaxFormatBytes) return false;
            if (wireId == WireText && (len < 2 || (len & 1) != 0 || f.Data.Span[^1] != 0 || f.Data.Span[^2] != 0))
                return false;
            int nameBytes = normName == null ? 0 : ConsoleIpcWire.Utf8.GetByteCount(normName);
            budget += len + 12L + nameBytes;
            if (budget > ClipMaxBundleBytes) return false;
            accepted.Add((f.Id, wireId, normName, f.Data));
        }

        if (clipboard.Formats.Count > 0 && accepted.Count == 0)
            return false;

        int batchCount = 1 + accepted.Sum(x => (x.Data.Length + ClipMaxSliceBytes - 1) / ClipMaxSliceBytes);
        if (!extOutboundQueue.CanFit(batchCount)) return false;

        var oldLocal = localFiles;
        var oldAnnounce = localAnnouncementTcs;
        var oldPaste = pasteInFlight?.Tcs;
        localFiles = null;
        localAnnounceAccepted = false;
        localAnnouncementTcs = null;
        pasteInFlight = null;
        pendingPaste = null;
        remoteFiles = null;
        stagingGuestFiles = null;
        stagingGuestRich = null;
        CancelAllRemoteReadsLocked();

        ulong epoch = NextHostEpochLocked();
        ulong generation = control.Generation;
        activeLocalEpoch = epoch;
        pendingRevokeEpoch = 0;
        PurgeObsoleteExtQueueLocked();

        var snapshot = accepted.Select(x => (x.LocalId, x.WireId, x.Name, Bytes: x.Data.ToArray())).ToArray();
        extOutboundQueue.TryEnqueueExtOutboundLocked(new ExtOutboundItem(
            IpcMessage.ClipboardRichAnnounce,
            generation,
            epoch,
            w =>
            {
                w.Write(generation);
                w.Write(epoch);
                w.Write(snapshot.Length);
                foreach (var item in snapshot)
                {
                    w.Write(item.LocalId);
                    w.Text(item.Name);
                    w.Write(item.Bytes.Length);
                }
            }));

        foreach (var item in snapshot)
        {
            for (int off = 0; off < item.Bytes.Length;)
            {
                int take = Math.Min(ClipMaxSliceBytes, item.Bytes.Length - off);
                int capturedOff = off;
                int capturedLen = take;
                uint wireId = item.WireId;
                byte[] buf = item.Bytes;
                extOutboundQueue.TryEnqueueExtOutboundLocked(new ExtOutboundItem(
                    IpcMessage.ClipboardRichSlice,
                    generation,
                    epoch,
                    w =>
                    {
                        w.Write(generation);
                        w.Write(epoch);
                        w.Write(wireId);
                        w.Write(capturedOff);
                        w.Write(capturedLen);
                        w.Write(buf, capturedOff, capturedLen);
                    }));
                off += take;
            }
        }

        EnsureExtWriterLocked();
        oldLocal?.Dispose();
        oldAnnounce?.TrySetResult(false);
        oldPaste?.TrySetResult(false);
        return true;
    }

    private void ExtendedClipboardPush(IpcMessage type, IpcReader r)
    {
        if (pipe == null || (pipe.Features & ConsoleIpcWire.ExtendedClipboard) == 0)
            throw new IpcFailure(IpcFailure.Incompatible);

        switch (type)
        {
            case IpcMessage.ClipboardCapabilityChanged:
            {
                bool ready = r.Flag();
                EnsureEnd(r);
                bool notifyAvail = false;
                lock (gate)
                {
                    if (extendedClipboardReady != ready)
                    {
                        extendedClipboardReady = ready;
                        if (!ready) ClearExtendedClipboardStateLocked();
                        notifyAvail = Clipboard != null && ProviderInfo.IsReady;
                    }
                }
                if (notifyAvail) Raise(ClipboardAvailabilityChanged, true);
                break;
            }
            case IpcMessage.ClipboardRichAnnounce:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                int count = r.Count(4);
                if ((epoch & ClipHostEpochBit) != 0 || epoch == 0)
                    throw new IpcFailure(IpcFailure.Incompatible);

                var slots = new List<GuestRichFormatSlot>(count);
                long budget = 4;
                for (int i = 0; i < count; i++)
                {
                    uint localId = r.ReadUInt32();
                    string? name = r.Text();
                    int bytes = r.Count(ClipMaxFormatBytes);
                    if (!TryMapFormatToWire(localId, name, out uint wireId, out string? normName) ||
                        slots.Any(s => s.WireId == wireId))
                        throw new IpcFailure(IpcFailure.Incompatible);
                    if (wireId == WireText && (bytes < 2 || (bytes & 1) != 0))
                        throw new IpcFailure(IpcFailure.Incompatible);
                    if (wireId != WireText && bytes == 0)
                        throw new IpcFailure(IpcFailure.Incompatible);
                    budget += bytes + 12L + (normName == null ? 0 : ConsoleIpcWire.Utf8.GetByteCount(normName));
                    if (budget > ClipMaxBundleBytes)
                        throw new IpcFailure(IpcFailure.Incompatible);
                    slots.Add(new GuestRichFormatSlot(localId, wireId, normName, bytes));
                }
                EnsureEnd(r);

                bool deliverEmpty = false;
                lock (gate)
                {
                    if (!ExtendedFileReadUsableLocked || generation != control.Generation)
                        return;
                    activeIncomingEpoch = epoch;
                    remoteFiles = null;
                    stagingGuestFiles = null;
                    CancelAllRemoteReadsLocked();
                    if (count == 0)
                    {
                        stagingGuestRich = null;
                        deliverEmpty = true;
                    }
                    else
                    {
                        stagingGuestRich = new GuestRichStaging(epoch, slots);
                    }
                }
                if (deliverEmpty) Raise(ClipboardReceived, new([]));
                break;
            }
            case IpcMessage.ClipboardRichSlice:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                uint wireFmt = r.ReadUInt32();
                int offset = r.ReadInt32();
                int sliceBytes = r.Count(ClipMaxSliceBytes);
                byte[] data = r.Bytes(sliceBytes);
                EnsureEnd(r);

                if ((epoch & ClipHostEpochBit) != 0 || epoch == 0 || offset < 0 || sliceBytes == 0)
                    throw new IpcFailure(IpcFailure.Incompatible);

                ConsoleClipboardFormat[]? completed = null;
                lock (gate)
                {
                    if (!ExtendedFileReadUsableLocked || generation != control.Generation ||
                        epoch != activeIncomingEpoch || stagingGuestRich == null || stagingGuestRich.Epoch != epoch)
                        return;

                    var slot = stagingGuestRich.Formats.FirstOrDefault(s => s.WireId == wireFmt);
                    if (slot == null || offset != slot.NextOffset || sliceBytes > slot.TotalBytes - slot.NextOffset)
                    {
                        stagingGuestRich = null;
                        throw new IpcFailure(IpcFailure.Incompatible);
                    }
                    data.AsSpan().CopyTo(slot.Data.AsSpan(offset, sliceBytes));
                    slot.NextOffset += sliceBytes;
                    if (slot.WireId == WireText && slot.NextOffset == slot.TotalBytes &&
                        (slot.Data[^1] != 0 || slot.Data[^2] != 0))
                    {
                        stagingGuestRich = null;
                        throw new IpcFailure(IpcFailure.Incompatible);
                    }
                    if (stagingGuestRich.IsComplete)
                    {
                        completed = stagingGuestRich.Formats
                            .Select(s => new ConsoleClipboardFormat(s.LocalId, s.Name, s.Data))
                            .ToArray();
                        stagingGuestRich = null;
                    }
                }
                if (completed != null) Raise(ClipboardReceived, new(completed));
                break;
            }
            case IpcMessage.ClipboardFileAnnounce:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                int entryCount = r.Count(ConsoleFileDescriptor.MaxFiles);
                int totalBytes = r.ReadInt32();
                int offset = r.ReadInt32();
                int sliceBytes = r.Count(ClipMaxSliceBytes);
                byte[] slice = r.Bytes(sliceBytes);
                EnsureEnd(r);

                if ((epoch & ClipHostEpochBit) != 0 || epoch == 0 ||
                    entryCount < 1 || totalBytes != 4 + entryCount * 592 ||
                    offset < 0 || sliceBytes == 0 || offset > totalBytes || sliceBytes > totalBytes - offset)
                    throw new IpcFailure(IpcFailure.Incompatible);

                byte[]? fullGroup = null;
                lock (gate)
                {
                    if (!ExtendedFileReadUsableLocked || generation != control.Generation)
                        return;

                    if (offset == 0)
                    {
                        activeIncomingEpoch = epoch;
                        remoteFiles = null;
                        stagingGuestRich = null;
                        CancelAllRemoteReadsLocked();
                        stagingGuestFiles = new GuestFileAnnounceStaging(epoch, entryCount, totalBytes);
                    }
                    else if (stagingGuestFiles == null || stagingGuestFiles.Epoch != epoch)
                    {
                        return;
                    }

                    if (offset != stagingGuestFiles.NextOffset ||
                        entryCount != stagingGuestFiles.EntryCount ||
                        totalBytes != stagingGuestFiles.TotalBytes)
                    {
                        stagingGuestFiles = null;
                        throw new IpcFailure(IpcFailure.Incompatible);
                    }

                    slice.AsSpan().CopyTo(stagingGuestFiles.Buffer.AsSpan(offset, sliceBytes));
                    stagingGuestFiles.NextOffset += sliceBytes;
                    if (stagingGuestFiles.NextOffset == stagingGuestFiles.TotalBytes)
                    {
                        fullGroup = stagingGuestFiles.Buffer;
                        stagingGuestFiles = null;
                    }
                }

                if (fullGroup != null)
                {
                    ConsoleFileDescriptor[] entries;
                    try { entries = ConsoleFileDescriptor.Decode(fullGroup); }
                    catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
                    {
                        lock (gate)
                        {
                            if (epoch == activeIncomingEpoch && ExtendedFileReadUsableLocked)
                            {
                                pendingFileAck = (generation, epoch, false);
                                EnsureExtWriterLocked();
                            }
                        }
                        return;
                    }

                    ConsoleRemoteFiles? created = null;
                    bool hasSubscribers = false;
                    lock (gate)
                    {
                        if (!ExtendedFileReadUsableLocked || epoch != activeIncomingEpoch)
                            return;
                        hasSubscribers = FilesReceived != null;
                        if (!hasSubscribers)
                        {
                            pendingFileAck = (generation, epoch, false);
                            EnsureExtWriterLocked();
                            return;
                        }
                        created = new ConsoleRemoteFiles(entries, epoch, this);
                        remoteFiles = created;
                    }
                    Raise(FilesReceived, created);
                }
                break;
            }
            case IpcMessage.ClipboardFileAck:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                bool accepted = r.Flag();
                EnsureEnd(r);

                TaskCompletionSource<bool>? tcs = null;
                lock (gate)
                {
                    if (generation == control.Generation && epoch == activeLocalEpoch && localAnnouncementTcs != null)
                        tcs = localAnnouncementTcs;
                }
                tcs?.TrySetResult(accepted);
                break;
            }
            case IpcMessage.ClipboardFileRequest:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                ulong reqId = r.ReadUInt64();
                int fileIndex = r.ReadInt32();
                uint flags = r.ReadUInt32();
                long offset = r.ReadInt64();
                int length = r.ReadInt32();
                EnsureEnd(r);

                if ((epoch & ClipHostEpochBit) == 0 || reqId == 0 || (uint)fileIndex >= ConsoleFileDescriptor.MaxFiles ||
                    offset < 0 || flags is not (1u or 2u) ||
                    (flags == 1u && (offset != 0 || length != 8)) ||
                    (flags == 2u && length is < 0 or > ClipMaxSliceBytes))
                    throw new IpcFailure(IpcFailure.Incompatible);

                lock (gate)
                {
                    if (!ExtendedFileChannelUsableLocked || generation != control.Generation) return;
                    var source = localFiles;
                    if (epoch != activeLocalEpoch || source == null)
                    {
                        QueueHostFileResponseLocked(generation, epoch, reqId, 1u, []);
                        return;
                    }
                    if (!inboundFiles.TryEnter())
                    {
                        QueueHostFileResponseLocked(generation, epoch, reqId, 4u, []);
                        return;
                    }

                    _ = Task.Run(() =>
                    {
                        try { ReplyToHostFileRequest(source, generation, epoch, reqId, fileIndex, flags, offset, length); }
                        finally { inboundFiles.Exit(); }
                    });
                }
                break;
            }
            case IpcMessage.ClipboardFileResponse:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                ulong reqId = r.ReadUInt64();
                uint errorCode = r.ReadUInt32();
                int length = r.Count(ClipMaxSliceBytes);
                byte[] data = r.Bytes(length);
                EnsureEnd(r);

                if ((epoch & ClipHostEpochBit) != 0 || epoch == 0 || reqId == 0 || errorCode > 4u || (errorCode != 0 && length != 0))
                    throw new IpcFailure(IpcFailure.Incompatible);

                PendingRemoteRead? pending = null;
                lock (gate)
                {
                    if (generation == control.Generation && remoteReads.TryGetValue(reqId, out var found) && found.Epoch == epoch)
                        pending = found;
                }

                if (pending != null)
                {
                    if (errorCode == 0)
                        pending.Tcs.TrySetResult(data);
                    else
                        pending.Tcs.TrySetException(new IOException($"Remote clipboard read failed ({errorCode})."));
                }
                break;
            }
            case IpcMessage.ClipboardObjectRevoke:
            {
                _ = r.ReadUInt64(); // generation
                ulong epoch = r.ReadUInt64();
                EnsureEnd(r);

                if ((epoch & ClipHostEpochBit) != 0 || epoch == 0)
                    throw new IpcFailure(IpcFailure.Incompatible);

                lock (gate)
                {
                    if (activeIncomingEpoch != 0 && activeIncomingEpoch <= epoch)
                    {
                        activeIncomingEpoch = 0;
                        remoteFiles = null;
                        stagingGuestFiles = null;
                        stagingGuestRich = null;
                        CancelAllRemoteReadsLocked();
                    }
                }
                break;
            }
            case IpcMessage.ClipboardPasteAck:
            {
                ulong generation = r.ReadUInt64();
                ulong epoch = r.ReadUInt64();
                ulong pasteId = r.ReadUInt64();
                bool submitted = r.Flag();
                EnsureEnd(r);

                TaskCompletionSource<bool>? tcs = null;
                lock (gate)
                {
                    if (pasteInFlight is { } p &&
                        p.Generation == generation &&
                        p.Epoch == epoch &&
                        p.PasteId == pasteId)
                    {
                        tcs = p.Tcs;
                        pasteInFlight = null;
                    }
                }
                tcs?.TrySetResult(submitted);
                break;
            }
            default:
                throw new IpcFailure(IpcFailure.Incompatible);
        }
    }

    private void ReplyToHostFileRequest(
        ConsoleLocalFiles source,
        ulong generation,
        ulong epoch,
        ulong reqId,
        int fileIndex,
        uint flags,
        long offset,
        int length)
    {
        byte[]? data = null;
        uint errCode = 0;
        try
        {
            data = source.Read((uint)fileIndex, flags, offset, (uint)length);
        }
        catch (InvalidDataException) { errCode = 3u; }
        catch (ObjectDisposedException) { errCode = 2u; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errCode = 4u; }

        lock (gate)
        {
            if (!ExtendedFileChannelUsableLocked || generation != control.Generation)
                return;
            if (epoch != activeLocalEpoch || source != localFiles)
            {
                data = null;
                if (errCode == 0) errCode = 2u; // Revoked/Expired
            }

            QueueHostFileResponseLocked(generation, epoch, reqId, errCode, data ?? []);
        }
    }

    private void QueueHostFileResponseLocked(ulong generation, ulong epoch, ulong reqId, uint error, byte[] payload)
    {
        if (!extOutboundQueue.TryEnqueueExtOutboundLocked(new ExtOutboundItem(
            IpcMessage.ClipboardFileResponse, generation, error == 0 ? epoch : 0,
            w =>
            {
                w.Write(generation);
                w.Write(epoch);
                w.Write(reqId);
                w.Write(error);
                w.Write(payload.Length);
                if (payload.Length > 0) w.Write(payload);
            })))
        {
            // As in Queue(), fail the channel if even a mandatory reply cannot be delivered.
            CoreDiagnostics.Report("ConsoleIpcClipboardQueueFull", TraceEventType.Warning);
            pipe?.Dispose();
            return;
        }
        EnsureExtWriterLocked();
    }

    private async Task EnqueueExtOutboundAsync(ExtOutboundItem item, CancellationToken token)
    {
        for (;;)
        {
            Task? waitTask = null;
            lock (gate)
            {
                if (!ExtendedFileChannelUsableLocked ||
                    item.Generation != control.Generation ||
                    (item.LocalEpochToMatch != 0 &&
                     (item.LocalEpochToMatch != activeLocalEpoch || item.LocalEpochToMatch <= maxRevokedLocalEpoch)))
                    throw new OperationCanceledException(token);

                if (extOutboundQueue.TryEnqueueExtOutboundLocked(item))
                {
                    EnsureExtWriterLocked();
                    return;
                }
                extQueueSpaceWaiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = extQueueSpaceWaiter.Task;
            }
            await waitTask.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void EnsureExtWriterLocked()
    {
        if (extClipWriterRunning || pipe == null || pipe.Closed || stopping)
            return;
        extClipWriterRunning = true;
        _ = Task.Run(WriteExtendedClipboardAsync);
    }

    private async Task WriteExtendedClipboardAsync()
    {
        for (;;)
        {
            ConsoleIpcChannel channel;
            ulong sessionId;
            IpcMessage msgType;
            Action<BinaryWriter> msgPayload;
            TaskCompletionSource? wakeSpace = null;

            lock (gate)
            {
                if (pipe == null || pipe.Closed || stopping || SessionGrant.IsCancellationRequested)
                {
                    extOutboundQueue.Clear();
                    pendingRevokeEpoch = 0;
                    pendingFileAck = null;
                    pendingPaste = null;
                    wakeSpace = extQueueSpaceWaiter;
                    extQueueSpaceWaiter = null;
                    extClipWriterRunning = false;
                    wakeSpace?.TrySetResult();
                    return;
                }

                channel = pipe;
                sessionId = session;

                if (pendingRevokeEpoch != 0)
                {
                    ulong rev = pendingRevokeEpoch;
                    pendingRevokeEpoch = 0;
                    ulong gen = control.Generation;
                    msgType = IpcMessage.ClipboardObjectRevoke;
                    msgPayload = w => { w.Write(gen); w.Write(rev); };
                }
                else if (pendingFileAck is { } ack)
                {
                    pendingFileAck = null;
                    if (ack.Epoch != activeIncomingEpoch) continue;
                    msgType = IpcMessage.ClipboardFileAck;
                    msgPayload = w => { w.Write(ack.Generation); w.Write(ack.Epoch); w.Write(ack.Accepted); };
                }
                else if (pendingPaste is { } paste)
                {
                    pendingPaste = null;
                    if (paste.Epoch != activeLocalEpoch || pasteInFlight is not { } cur ||
                        cur.PasteId != paste.PasteId || cur.Epoch != paste.Epoch)
                        continue;
                    msgType = IpcMessage.ClipboardPasteFiles;
                    msgPayload = w => { w.Write(paste.Generation); w.Write(paste.Epoch); w.Write(paste.PasteId); };
                }
                else
                {
                    ExtOutboundItem? found = null;
                    while (extOutboundQueue.TryDequeue(out var cand))
                    {
                        if (!extendedClipboardReady ||
                            cand.Generation != control.Generation ||
                            (cand.LocalEpochToMatch != 0 &&
                             (cand.LocalEpochToMatch != activeLocalEpoch || cand.LocalEpochToMatch <= maxRevokedLocalEpoch)))
                            continue;
                        found = cand;
                        break;
                    }
                    if (extOutboundQueue.Count < ClipMaxOutboundItems && extQueueSpaceWaiter != null)
                    {
                        wakeSpace = extQueueSpaceWaiter;
                        extQueueSpaceWaiter = null;
                    }
                    if (found == null)
                    {
                        extClipWriterRunning = false;
                        wakeSpace?.TrySetResult();
                        return;
                    }
                    msgType = found.Type;
                    msgPayload = found.Write;
                }
            }

            wakeSpace?.TrySetResult();
            try
            {
                await channel.Notify(msgType, sessionId, msgPayload).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) CoreDiagnostics.Report("ConsoleIpcFileNotificationFailed", TraceEventType.Verbose, error: ex);
                channel.Dispose();
                return;
            }
        }
    }

    private ulong NextHostEpochLocked()
    {
        ulong seq = ++nextLocalEpochSeq & ~ClipHostEpochBit;
        if (seq == 0) seq = ++nextLocalEpochSeq & ~ClipHostEpochBit;
        return ClipHostEpochBit | seq;
    }

    private void PurgeObsoleteExtQueueLocked()
    {
        int n = extOutboundQueue.Count;
        for (int i = 0; i < n; i++)
        {
            if (!extOutboundQueue.TryDequeue(out var item)) break;
            if (item.LocalEpochToMatch == 0 ||
                (item.LocalEpochToMatch == activeLocalEpoch && item.LocalEpochToMatch > maxRevokedLocalEpoch))
            {
                extOutboundQueue.TryEnqueueExtOutboundLocked(item);
            }
        }
        if (extOutboundQueue.Count < ClipMaxOutboundItems && extQueueSpaceWaiter != null)
        {
            var waiter = extQueueSpaceWaiter;
            extQueueSpaceWaiter = null;
            waiter.TrySetResult();
        }
    }

    private void CancelAllRemoteReadsLocked()
    {
        foreach (var pending in remoteReads.Values)
            pending.Tcs.TrySetCanceled();
        remoteReads.Clear();
    }

    private void ClearExtendedClipboardStateLocked()
    {
        var oldLocal = localFiles;
        var oldAnnounce = localAnnouncementTcs;
        var oldPaste = pasteInFlight?.Tcs;
        var spaceWaiter = extQueueSpaceWaiter;

        localFiles = null;
        localAnnounceAccepted = false;
        localAnnouncementTcs = null;
        activeLocalEpoch = 0;
        pasteInFlight = null;
        pendingPaste = null;
        pendingFileAck = null;
        pendingRevokeEpoch = 0;
        extOutboundQueue.Clear();
        extQueueSpaceWaiter = null;

        activeIncomingEpoch = 0;
        remoteFiles = null;
        stagingGuestFiles = null;
        stagingGuestRich = null;
        CancelAllRemoteReadsLocked();

        if (oldLocal != null) ThreadPool.QueueUserWorkItem(_ => oldLocal.Dispose());
        oldAnnounce?.TrySetResult(false);
        oldPaste?.TrySetResult(false);
        spaceWaiter?.TrySetResult();
    }

    private void StopExtendedClipboardLocked()
    {
        extendedClipboardReady = false;
        ClearExtendedClipboardStateLocked();
    }

    private static bool TryMapFormatToWire(uint id, string? name, out uint wireId, out string? normalizedName)
    {
        if (string.IsNullOrEmpty(name) && id is WireDib or WireText)
        {
            wireId = id;
            normalizedName = null;
            return true;
        }
        if (name == "HTML Format" && (id == WireHtml || id == 0 || id is >= 0xc000 and <= 0xffff))
        {
            wireId = WireHtml;
            normalizedName = "HTML Format";
            return true;
        }
        if (name == "PNG" && (id == WirePng || id == 0 || id is >= 0xc000 and <= 0xffff))
        {
            wireId = WirePng;
            normalizedName = "PNG";
            return true;
        }
        wireId = 0;
        normalizedName = null;
        return false;
    }

    private static void EnsureEnd(IpcReader r)
    {
        if (r.BaseStream.Position != r.BaseStream.Length)
            throw new IpcFailure(IpcFailure.Incompatible);
    }
}
