using ExHyperV.Tools;
using System.Diagnostics;
using System.Threading.Channels;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Console;

public sealed partial class ManagedConsoleSession
{
    internal async Task<CallToolResult> RecordAsync(string backend, int seconds, int every, CancellationToken token)
    {
        using var lease = TryLeaseConnection();
        if (lease == null || backend != "auto" && !backend.Equals(lease.Connection.BackendId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Get("Record_Backend"));
        string path = Path.Combine(InvocationJournal.StateDirectory, "recordings", Guid.NewGuid().ToString("N"));
        return await ConsoleRecording.RunAsync(lease.Connection, path, TimeSpan.FromSeconds(seconds), every, token);
    }
}

internal static class ConsoleRecording
{
    private sealed record Sample(long Sequence, long Qpc, long SourceSequence, int Width, int Height, ConsoleFrame? Frame);

    internal static async Task<CallToolResult> RunAsync(IConsoleConnection connection, string path, TimeSpan duration,
        int every, CancellationToken token)
    {
        var video = connection.Video ?? throw new InvalidOperationException(L.Get("Record_Backend"));
        LocalFilePaths.EnsurePrivateDirectory(path);
        string file = Path.Combine(path, "frames.jsonl");
        await using var writer = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        var frames = Channel.CreateBounded<Sample>(new BoundedChannelOptions(512) { SingleReader = true });
        object gate = new();
        long next = 0, written = 0, saved = 0;
        int pendingImages = 0;
        string? stopped = null;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        void Stop(string? reason)
        {
            lock (gate)
            {
                if (frames.Writer.TryComplete()) stopped = reason;
            }
        }
        void Disconnected(ConsoleDisconnectInfo _) => Stop("Disconnected");
        void Frame(ConsoleFrame frame)
        {
            lock (gate)
            {
                if (stopped != null || timer.IsCancellationRequested) return;
                long qpc = Stopwatch.GetTimestamp();
                bool save = every > 0 && next % every == 0;
                ConsoleFrame? retained = null;
                try
                {
                    if (save)
                    {
                        if (Volatile.Read(ref pendingImages) >= 8) { Stop("ImageQueueFull"); return; }
                        retained = frame.Retain();
                        Interlocked.Increment(ref pendingImages);
                    }
                    if (!frames.Writer.TryWrite(new(next + 1, qpc, frame.Sequence, frame.Width, frame.Height, retained)))
                        Stop("FrameQueueFull");
                    else { next++; retained = null; }
                }
                catch (Exception ex)
                {
                    CoreDiagnostics.Report("McpRecordingFrameUnavailable", TraceEventType.Warning, error: ex);
                    Stop("FrameUnavailable");
                }
                finally { retained?.Dispose(); }
            }
        }
        using var registration = timer.Token.Register(() => Stop(token.IsCancellationRequested ? "Cancelled" : null));
        connection.Disconnected += Disconnected;
        video.FrameReceived += Frame;
        timer.CancelAfter(duration);
        try
        {
            await foreach (var sample in frames.Reader.ReadAllAsync())
            {
                using var image = sample.Frame;
                string? name = null;
                if (image != null)
                {
                    name = $"{sample.Sequence:D9}.png";
                    var png = ConsoleImageEncoder.Encode(image, new ConsoleImageOptions("png", MaxWidth: null));
                    await File.WriteAllBytesAsync(Path.Combine(path, name), png.Bytes);
                    Interlocked.Decrement(ref pendingImages);
                    saved++;
                }
                await writer.WriteLineAsync(McpJson.Serialize(new
                {
                    sequence = sample.Sequence, qpc = sample.Qpc, width = sample.Width, height = sample.Height,
                    sourceSequence = sample.SourceSequence, image = name
                }));
                written++;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { stopped = "WriteFailed"; }
        finally
        {
            video.FrameReceived -= Frame;
            connection.Disconnected -= Disconnected;
            Stop(stopped);
            while (frames.Reader.TryRead(out var pending)) pending.Frame?.Dispose();
        }
        return ToolReply.Result(new { backend = connection.BackendId, qpcFrequency = Stopwatch.Frequency, file,
            frameCount = written, imageCount = saved, imageEvery = every, stopped,
            errorKind = stopped, error = stopped == null ? null : L.Get("Record_Stopped") }, stopped != null);
    }
}
