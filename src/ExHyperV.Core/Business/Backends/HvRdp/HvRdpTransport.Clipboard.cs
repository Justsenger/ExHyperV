using System.Buffers.Binary;
using System.Text;
using HvRDP;

namespace ExHyperV.Services;

internal sealed partial class HvRdpTransport
{
    private readonly InboundFileRequestGate inboundFiles = new();
    private volatile uint revision;

    internal static long? TryToFileTime(DateTimeOffset? value) =>
        value is { } time && time.UtcDateTime >= DateTime.FromFileTimeUtc(0) ? time.ToFileTime() : null;

    private uint remoteRevision;
    public bool SupportsStreamingFiles => session.Clipboard?.SupportsStreamingFiles == true;

    private void BindClipboard(IHvRdpClipboardEndpoint endpoint)
    {
        endpoint.AvailabilityChanged += ready =>
        {
            display.ClipboardChanged(ready);
            notify(5, [], ready ? 1u : 0u, 0);
        };
        endpoint.RemoteClipboardReset += epoch =>
        {
            remoteRevision = revision;
            notify(16, [], remoteRevision, epoch);
        };
        endpoint.ClipboardReceived += snapshot =>
        {
            if (ConsolePayload.TryWriteClipboard(FromSnapshot(snapshot), out var packet))
                notify(4, packet, remoteRevision, 0);
        };
        endpoint.FilesReceived += list =>
        {
            try
            {
                var entries = list.Entries.Select(e => new ConsoleFileDescriptor(e.RelativePath, e.IsDirectory,
                    e.FileSize, TryToFileTime(e.LastWriteTimeUtc))).ToArray();
                notify(13, ConsoleFileDescriptor.Encode(entries), remoteRevision, list.Epoch);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
            { /* Reject unsafe or inconsistent descriptor trees. */ }
        };
    }

    internal static ConsoleClipboardData FromSnapshot(HvRdpClipboardSnapshot snapshot)
    {
        var formats = new List<ConsoleClipboardFormat>(6);
        if (snapshot.PngBytes is { Length: > 0 } png) formats.Add(new(0xc004, "PNG", png));
        if (snapshot.DibV5Bytes is { Length: > 0 } v5) formats.Add(new(17, null, v5));
        if (snapshot.Text is { } text) formats.Add(new(13, null, Encoding.Unicode.GetBytes(text.TrimEnd('\0') + "\0")));
        if (snapshot.DibBytes is { Length: > 0 } dib) formats.Add(new(8, null, dib));
        if (snapshot.HtmlBytes is { Length: > 0 } html) formats.Add(new(0xc001, "HTML Format", Terminate(html)));
        if (snapshot.RtfBytes is { Length: > 0 } rtf) formats.Add(new(0xc005, "Rich Text Format", Terminate(rtf)));
        return new(formats);
    }

    private static ReadOnlyMemory<byte> Terminate(ReadOnlyMemory<byte> data)
    {
        int count = data.Span.TrimEnd((byte)0).Length;
        if (count < data.Length) return data[..(count + 1)];
        byte[] result = new byte[count + 1];
        data.Span.CopyTo(result);
        return result;
    }

    public bool SetClipboard(byte[] packet)
    {
        if (session.Clipboard is not { } endpoint || !ConsolePayload.TryReadClipboard(packet, out var data))
            return false;
        string? text = null;
        ReadOnlyMemory<byte>? dib = null, html = null, v5 = null, png = null, rtf = null;
        foreach (var item in data.Formats)
        {
            if (item.Id == 13) text = Encoding.Unicode.GetString(item.Data.Span[..^2]);
            else if (item.Id == 8) dib = item.Data;
            else if (item.Id == 17) v5 = item.Data;
            else if (item.Name == "PNG") png = item.Data;
            else if (item.Name == "Rich Text Format") rtf = Terminate(item.Data);
            else if (item.Name == "HTML Format") html = Terminate(item.Data);
            else return false;
        }
        if (!endpoint.SetClipboard(new(text, dib, html, v5, png, rtf))) return false;
        revision++;
        return true;
    }

    public bool AnnounceFiles(ConsoleLocalFiles files, uint nextRevision, CancellationToken token)
    {
        if (session.Clipboard is not { SupportsStreamingFiles: true } endpoint) return false;
        HvRdpFileDescriptor[] entries;
        try
        {
            entries = ConsoleFileDescriptor.Decode(files.Descriptor).Select(e => new HvRdpFileDescriptor(
                e.Name, e.Directory, e.Size, e.WriteTime is long time ? DateTimeOffset.FromFileTime(time) : null,
                e.Directory ? 0x10u : 0x80u)).ToArray();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { return false; }

        revision = nextRevision;
        // Read the pinned selection on a worker, never on the protocol receive loop.
        Task<bool> ack;
        try
        {
            ack = endpoint.AnnounceFilesAsync(entries, (index, size, offset, count, cancel) =>
                inboundFiles.ReadAsync(() => files.Read((uint)index, size ? 1u : 2u, offset, (uint)count), cancel), token);
        }
        catch (InvalidOperationException ex) { ack = Task.FromException<bool>(ex); }
        _ = RelayAcknowledgementAsync(ack, nextRevision, notify);
        return true;
    }

    internal static async Task RelayAcknowledgementAsync(Task<bool> ack, uint version, Action<uint, byte[], uint, uint> notify)
    {
        // The connection installs the pending announcement before releasing its lock.
        await Task.Yield();
        bool accepted;
        try { accepted = await ack.ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or HvRdpProtocolException or ArgumentException or IOException
            or ObjectDisposedException or InvalidOperationException)
        { accepted = false; }
        notify(15, [], version, accepted ? 1u : 0u);
    }

    public bool RequestFile(ReadOnlySpan<byte> request, CancellationToken token)
    {
        if (session.Clipboard is not { SupportsStreamingFiles: true } endpoint || request.Length != 28) return false;
        uint epoch = BinaryPrimitives.ReadUInt32LittleEndian(request);
        uint streamId = BinaryPrimitives.ReadUInt32LittleEndian(request[4..]);
        int index = BinaryPrimitives.ReadInt32LittleEndian(request[8..]);
        bool size = BinaryPrimitives.ReadUInt32LittleEndian(request[12..]) == 1;
        long offset = BinaryPrimitives.ReadInt64LittleEndian(request[16..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(request[24..]);
        _ = ReadFileAsync(endpoint, streamId, epoch, index, size, offset, length, token);
        return true;
    }

    private async Task ReadFileAsync(IHvRdpClipboardEndpoint endpoint, uint streamId, uint epoch,
        int index, bool size, long offset, int length, CancellationToken token)
    {
        byte[] content;
        try
        {
            content = size
                ? BitConverter.GetBytes(await endpoint.ReadRemoteFileSizeAsync(epoch, index, token).ConfigureAwait(false))
                : await endpoint.ReadRemoteFileRangeAsync(epoch, index, offset, length, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HvRdpProtocolException or ArgumentException
            or IOException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) notify(14, [], streamId, 0);
            return;
        }
        notify(14, content, streamId, 1);
    }
}
