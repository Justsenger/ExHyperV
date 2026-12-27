using System.ComponentModel;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools.Console;

[McpServerToolType]
public sealed class ConsoleMediaTools
{
    private readonly ConsoleSessions sessions;
    private readonly Action requireAdministrator;

    public ConsoleMediaTools(ConsoleSessions sessions)
        : this(sessions, ToolReply.RequireAdministrator)
    { }

    internal ConsoleMediaTools(ConsoleSessions sessions, Action requireAdministrator)
    {
        this.sessions = sessions;
        this.requireAdministrator = requireAdministrator;
    }

    [McpServerTool(Name = "console_clipboard_get", Title = "Read VM Clipboard", ReadOnly = false, OpenWorld = false)]
    [Description("Read the latest clipboard payload received from the VM under RdpEnhanced (supports text, html, and image converted to standard image/png), truncating oversized text safely without touching the host clipboard.")]
    public Task<CallToolResult> ClipboardGet(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Optional maximum wait in milliseconds for a new clipboard update (0 to 10000), default 0 reads cached value.")] int waitForUpdateMs = 0,
        [Description("Optional baseline updateCount used with waitForUpdateMs.")] long? sinceUpdateCount = null,
        [Description("Clipboard format to read: text (default), html, or image (returns CF_DIB as image/png).")] string format = "text",
        [Description("Maximum returned character count for text or html (256 to 262144), default 32768.")] int maxLength = 32768,
        [Description("Maximum output width in pixels when format=image (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (waitForUpdateMs is < 0 or > 10000)
            throw new ArgumentException(L.Get("Clip_WaitRange"));
        if (maxLength is < 256 or > 262144)
            throw new ArgumentException(L.Get("Clip_MaxLengthRange"));
        if (maxImageWidth < 0)
            throw new ArgumentException(L.Get("Clip_MaxImageWidthNegative"));
        string fmt = (format ?? "text").Trim().ToLowerInvariant();
        if (fmt is not ("text" or "html" or "image"))
            throw new ArgumentException(L.Get("Clip_InvalidFormat"));

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        if (session.Connection.Clipboard is null)
            return ToolReply.Error(L.Get("Clip_UnsupportedBackend"), ApiErrorKind.Unsupported);

        var before = session.ClipboardSnapshot();
        long baseline = sinceUpdateCount ?? before.UpdateCount;
        bool updated = waitForUpdateMs > 0
            && await session.WaitForClipboardUpdateAsync(baseline, waitForUpdateMs, cancellationToken)
            && !session.IsDisconnected;

        var current = session.ClipboardSnapshot();
        if (fmt == "image")
        {
            byte[]? png = session.GetClipboardPngBytes(maxImageWidth > 0 ? maxImageWidth : null);
            var imgPayload = new
            {
                available = current.Available,
                hasText = current.HasText,
                text = (string?)null,
                hasHtml = current.HasHtml,
                hasImage = png is not null,
                imageByteLength = png?.Length ?? 0,
                truncated = false,
                totalLength = png?.Length ?? 0,
                updateCount = current.UpdateCount,
                updatedAt = current.UpdatedAt,
                updated = updated || current.UpdateCount > baseline
            };
            return png is not null
                ? ToolReply.ResultWithImage(imgPayload, png, "image/png")
                : ToolReply.Result(imgPayload);
        }

        string? raw = fmt == "html" ? current.Html : current.Text;
        int totalLength = raw?.Length ?? 0;
        bool truncated = raw is not null && raw.Length > maxLength;
        string? output = truncated ? TruncateClipboard(raw!, maxLength) : raw;

        return ToolReply.Result(new
        {
            available = current.Available,
            hasText = current.HasText,
            text = fmt == "text" ? output : null,
            hasHtml = current.HasHtml,
            html = fmt == "html" ? output : null,
            hasImage = current.HasImage,
            imageByteLength = current.ImageByteLength,
            truncated,
            totalLength,
            updateCount = current.UpdateCount,
            updatedAt = current.UpdatedAt,
            updated = updated || current.UpdateCount > baseline
        });
    });

    private static string TruncateClipboard(string value, int limit)
    {
        if (char.IsHighSurrogate(value[limit - 1])) limit--;
        return value[..limit];
    }

    [McpServerTool(Name = "console_clipboard_set", Title = "Write VM Clipboard Text", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Write plain text (and optional HTML Format payload) into the VM clipboard under RdpEnhanced without modifying the host system clipboard.")]
    public Task<CallToolResult> ClipboardSet(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Plain text content to write to the VM clipboard.")] string text,
        [Description("Optional HTML Format content written alongside plain text.")] string? html = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (text is null) throw new ArgumentException(L.Get("Clip_TextNull"));
        if (text.Length > 262144) throw new ArgumentException(L.Get("Clip_TextTooLong"));
        if (html is { Length: > 262144 }) throw new ArgumentException(L.Get("Clip_HtmlTooLong"));
        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);
        ConsoleInputExecutor.ExecuteClipboardSet(session, text, html);
        return ToolReply.Result(new { accepted = true, length = text.Length });
    });

    [McpServerTool(Name = "console_audio_capture", Title = "Capture VM Audio Output", ReadOnly = false, OpenWorld = false)]
    [Description("Record guest audio output under RdpEnhanced, returning silence/peak/RMS metrics and an optional audio/wav content block for multimodal audio inspection.")]
    public Task<CallToolResult> AudioCapture(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Recording duration in milliseconds (200 to 10000), default 3000.")] int durationMs = 3000,
        [Description("Downsample and mix to 16 kHz mono WAV to reduce payload size, default true.")] bool downsample = true,
        [Description("Attach the MCP audio/wav block when audio packets were captured, default true.")] bool includeAudio = true,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (durationMs is < 200 or > 10000)
            throw new ArgumentException(L.Get("Audio_DurationRange"));

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        var audioOut = session.Connection.AudioOutput;
        if (audioOut is null)
            return ToolReply.Error(L.Get("Audio_OutUnsupported"), ApiErrorKind.Unsupported);
        if (!audioOut.IsAvailable)
            return ToolReply.Error(L.Get("Audio_OutNotReady"), ApiErrorKind.InvalidState);

        CapturedConsoleAudio captured = await session.CaptureAudioAsync(durationMs, downsample, cancellationToken);
        bool attachAudio = includeAudio && captured.WavBytes.Length > 0;
        var payload = new
        {
            hasAudio = attachAudio,
            hasSound = captured.HasSound,
            peakDb = captured.PeakDb,
            rmsDb = captured.RmsDb,
            durationMs = captured.DurationMs,
            requestedDurationMs = durationMs,
            packetCount = captured.PacketCount,
            sampleRate = captured.SampleRate,
            channels = captured.Channels,
            wavByteLength = captured.WavBytes.Length,
            session = session.Snapshot()
        };
        return attachAudio
            ? ToolReply.ResultWithAudio(payload, captured.WavBytes, "audio/wav")
            : ToolReply.Result(payload);
    });

    [McpServerTool(Name = "console_audio_send", Title = "Inject Microphone Audio into VM", Destructive = true, OpenWorld = false)]
    [Description("Inject 16-bit PCM WAV audio (Base64) or a generated sine test tone into the guest microphone under RdpEnhanced while a guest app has the microphone open.")]
    public Task<CallToolResult> AudioSend(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Optional Base64-encoded 16-bit PCM WAV audio (up to 4 MiB), omit when using toneFrequencyHz.")] string? wavBase64 = null,
        [Description("Sine test-tone frequency in Hz when wavBase64 is omitted (100 to 4000), default 440.")] int? toneFrequencyHz = null,
        [Description("Test-tone duration in milliseconds (100 to 5000), default 500.")] int toneDurationMs = 500,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (string.IsNullOrWhiteSpace(wavBase64) && !toneFrequencyHz.HasValue)
            throw new ArgumentException(L.Get("Audio_WavOrToneRequired"));

        byte[] pcm16;
        int sampleRate;
        int channels;
        if (!string.IsNullOrWhiteSpace(wavBase64))
        {
            string trimmed = wavBase64.Trim();
            if (trimmed.Length > ((4 * 1024 * 1024) / 3 + 1) * 4)
                throw new ArgumentException(L.Get("Audio_WavTooLarge"));
            byte[] rawWav = Convert.FromBase64String(trimmed);
            if (rawWav.Length > 4 * 1024 * 1024)
                throw new ArgumentException(L.Get("Audio_WavTooLarge"));
            (pcm16, sampleRate, channels) = ConsoleAudioEncoder.DecodePcm16Wav(rawWav);
        }
        else
        {
            int freq = toneFrequencyHz!.Value;
            if (freq is < 100 or > 4000) throw new ArgumentException(L.Get("Audio_ToneFreqRange"));
            if (toneDurationMs is < 100 or > 5000) throw new ArgumentException(L.Get("Audio_ToneDurationRange"));
            sampleRate = 16000;
            channels = 1;
            pcm16 = ConsoleAudioEncoder.GenerateTonePcm16(freq, toneDurationMs, sampleRate, channels);
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        var (sentPackets, sentBytes, targetFormat) = await session.SendAudioAsync(pcm16, sampleRate, channels, cancellationToken);
        return ToolReply.Result(new
        {
            accepted = true,
            sentPackets,
            sentBytes,
            sampleRate = targetFormat.SampleRate,
            channels = targetFormat.Channels
        });
    });
}
