using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed partial class ManagedConsoleSession
{
    public byte[]? GetClipboardPngBytes(int? maxWidth = null)
    {
        byte[]? dibCopy;
        lock (gate)
        {
            if (lastClipboardDib is not { Length: >= 40 }) return null;
            dibCopy = lastClipboardDib;
        }
        return ConsoleImageEncoder.EncodeDibAsPng(dibCopy, maxWidth);
    }

    public EncodedConsoleImage? CaptureImage(ConsoleImageOptions? options = null)
    {
        using var frame = CaptureFrameSafe();
        if (frame is null) return null;
        bool isBlank = RecordFrame(frame);
        var encoded = ConsoleImageEncoder.Encode(frame, options, precomputedIsBlank: isBlank);
        lock (gate)
        {
            lastImageMapping = new ConsoleLastImageMapping(
                encoded.ImageWidth, encoded.ImageHeight,
                encoded.CropX, encoded.CropY, encoded.CropWidth, encoded.CropHeight,
                encoded.GuestWidth, encoded.GuestHeight);
        }
        return encoded;
    }

    /// <summary>
    /// Captures ONE frame lease and atomically performs OCR, optional pure-C# icon detection, mark caching, and image encoding on that exact same frame (zero cross-frame tearing).
    /// </summary>
    public async Task<(EncodedConsoleImage? Image, ConsoleScreenMark[]? Marks)> CaptureAtomicWithMarksAsync(
        IConsoleOcrEngine ocrEngine,
        string format,
        int quality,
        int? maxWidth,
        ConsoleCropRect? crop,
        bool showGrid,
        bool showMarks,
        bool includeIcons,
        string? ocrLanguage,
        bool showLastClick,
        CancellationToken cancellationToken)
    {
        using var frame = CaptureFrameSafe();
        if (frame is null) return (null, null);
        bool isBlank = RecordFrame(frame);

        ConsoleScreenMark[]? marks = showMarks
            ? await ExtractMarksAndRecordAsync(frame, ocrEngine, crop, includeIcons, ocrLanguage, cancellationToken)
            : null;

        ConsoleClickMarker? clickMarker = showLastClick ? LastClick : null;
        var opts = new ConsoleImageOptions(format, quality, maxWidth is int m and > 0 ? m : null, crop, showGrid, marks, clickMarker);
        var encoded = ConsoleImageEncoder.Encode(frame, opts, precomputedIsBlank: isBlank);
        lock (gate)
        {
            lastImageMapping = new ConsoleLastImageMapping(
                encoded.ImageWidth, encoded.ImageHeight,
                encoded.CropX, encoded.CropY, encoded.CropWidth, encoded.CropHeight,
                encoded.GuestWidth, encoded.GuestHeight);
        }
        return (encoded, marks);
    }

    public async Task<ConsoleScreenMark[]?> CaptureMarksOnlyAsync(
        IConsoleOcrEngine ocrEngine,
        ConsoleCropRect? crop,
        bool includeIcons,
        string? ocrLanguage,
        CancellationToken cancellationToken)
    {
        using var frame = CaptureFrameSafe();
        if (frame is null) return null;
        RecordFrame(frame);
        var marks = await ExtractMarksAndRecordAsync(frame, ocrEngine, crop, includeIcons, ocrLanguage, cancellationToken);
        int mapX = crop?.X ?? 0;
        int mapY = crop?.Y ?? 0;
        int mapW = crop?.Width ?? frame.Width;
        int mapH = crop?.Height ?? frame.Height;
        lock (gate)
        {
            lastImageMapping = new ConsoleLastImageMapping(mapW, mapH, mapX, mapY, mapW, mapH, frame.Width, frame.Height);
        }
        return marks;
    }

    private async Task<ConsoleScreenMark[]> ExtractMarksAndRecordAsync(
        ConsoleFrame frame,
        IConsoleOcrEngine ocrEngine,
        ConsoleCropRect? crop,
        bool includeIcons,
        string? ocrLanguage,
        CancellationToken cancellationToken)
    {
        var ocr = await RecognizeOcrOnFrameAsync(frame, ocrEngine, crop, ocrLanguage, includeWords: true, cancellationToken);
        var list = ConsoleVisualDetector.BuildMarksFromOcr(ocr, frame, crop, includeIcons: includeIcons);
        var marks = list.ToArray();
        // Always update cached marks whenever new marks are rendered and returned to AI (mark X/Y are already in full guest coordinates).
        SetMarks(marks, frame.Sequence, frame.Width, frame.Height);
        return marks;
    }

    public async Task<ConsoleOcrResult?> RecognizeOcrAsync(
        IConsoleOcrEngine ocrEngine,
        ConsoleCropRect? crop = null,
        string? languageTag = null,
        bool includeWords = true,
        CancellationToken cancellationToken = default)
    {
        using var frame = CaptureFrameSafe();
        if (frame is null) return null;
        RecordFrame(frame);
        return await RecognizeOcrOnFrameAsync(frame, ocrEngine, crop, languageTag, includeWords, cancellationToken);
    }

    private async Task<ConsoleOcrResult> RecognizeOcrOnFrameAsync(
        ConsoleFrame frame,
        IConsoleOcrEngine ocrEngine,
        ConsoleCropRect? crop,
        string? languageTag,
        bool includeWords,
        CancellationToken cancellationToken)
    {
        string? normLang = string.IsNullOrWhiteSpace(languageTag) ? null : languageTag.Trim();
        lock (gate)
        {
            for (int i = cachedOcrEntries.Count - 1; i >= 0; i--)
            {
                var c = cachedOcrEntries[i];
                if (c.Sequence == frame.Sequence
                    && Equals(c.Crop, crop)
                    && string.Equals(c.Language, normLang, StringComparison.OrdinalIgnoreCase)
                    && (c.IncludeWords || !includeWords))
                {
                    return c.Result;
                }
            }
        }

        var result = await ocrEngine.RecognizeAsync(frame, crop, normLang, includeWords, cancellationToken);
        lock (gate)
        {
            if (cachedOcrEntries.Count > 0 && cachedOcrEntries[0].Sequence != frame.Sequence)
                cachedOcrEntries.Clear();
            cachedOcrEntries.RemoveAll(c =>
                c.Sequence == frame.Sequence
                && Equals(c.Crop, crop)
                && string.Equals(c.Language, normLang, StringComparison.OrdinalIgnoreCase));
            if (cachedOcrEntries.Count >= MaxOcrCachePerFrame)
                cachedOcrEntries.RemoveAt(0);
            cachedOcrEntries.Add(new CachedOcrEntry(frame.Sequence, crop, normLang, includeWords, result));
        }
        return result;
    }

    public async Task<CapturedConsoleAudio> CaptureAudioAsync(int durationMs, bool downsample, CancellationToken cancellationToken)
    {
        using var connLease = TryLeaseConnection();
        var audioOut = connLease?.Connection.AudioOutput
            ?? throw new InvalidOperationException(L.Get("Audio_OutUnsupported"));
        if (!audioOut.IsAvailable)
            throw new InvalidOperationException(L.Get("Audio_OutNotReady"));

        var packets = new List<ConsoleAudioPacket>();
        object packetGate = new();
        long capturedBytes = 0;
        const long maxRawBytes = 16L * 1024 * 1024;

        void Handler(ConsoleAudioPacket packet)
        {
            lock (packetGate)
            {
                if (capturedBytes + packet.Samples.Length > maxRawBytes) return;
                packets.Add(packet);
                capturedBytes += packet.Samples.Length;
            }
        }

        audioOut.AudioReceived += Handler;
        try
        {
            await WaitUntilAsync(() => disconnected || connLease.IsRetired, durationMs, cancellationToken);
        }
        finally
        {
            audioOut.AudioReceived -= Handler;
        }

        ConsoleAudioPacket[] snapshot;
        lock (packetGate) snapshot = packets.ToArray();
        return ConsoleAudioEncoder.EncodeWav(snapshot, downsample);
    }

    public async Task<(int SentPackets, int SentBytes, ConsoleAudioFormat Format)> SendAudioAsync(
        byte[] pcm16,
        int srcSampleRate,
        int srcChannels,
        CancellationToken cancellationToken)
    {
        using var connLease = TryLeaseConnection();
        var audioIn = connLease?.Connection.AudioInput
            ?? throw new NotSupportedException(L.Get("Audio_InUnsupported"));
        if (!audioIn.IsAvailable || audioIn.Format is not { } targetFormat)
            throw new InvalidOperationException(L.Get("Audio_InNotReady"));

        byte[] converted = ConsoleAudioEncoder.ConvertPcm16Format(pcm16, srcSampleRate, srcChannels, targetFormat.SampleRate, targetFormat.Channels);
        int bytesPerFrame = targetFormat.Channels * 2;
        int chunkFrames = Math.Max(1, targetFormat.SampleRate / 50); // 20ms chunks
        int chunkBytes = chunkFrames * bytesPerFrame;

        int sentPackets = 0;
        int sentBytes = 0;
        for (int offset = 0; offset < converted.Length; offset += chunkBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisconnected || connLease.IsRetired) break;
            int len = Math.Min(chunkBytes, converted.Length - offset);
            len -= len % bytesPerFrame;
            if (len <= 0) break;

            if (!audioIn.SendAudio(targetFormat, converted.AsSpan(offset, len)))
                throw new InvalidOperationException(L.Get("Audio_SendRejected"));
            sentPackets++;
            sentBytes += len;
            await Task.Delay(18, cancellationToken);
        }

        return (sentPackets, sentBytes, targetFormat);
    }
}
