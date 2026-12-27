using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace ExHyperV.Tools;

internal enum DiagnosticMode { Off, Basic, Detailed }

internal sealed class RollingLog : IDisposable
{
    private readonly record struct Entry(string? Line, Action? Control, TaskCompletionSource? Completion, bool HardFlush = false);
    private readonly object control = new(), admission = new();
    private readonly string session = Guid.NewGuid().ToString("N");
    private readonly int? customSize, customCount;
    private readonly int capacity;
    private readonly string mutexName;
    private BlockingCollection<Entry>? queue;
    private Thread? worker;
    private FileStream? output;
    private int? lastWriteError;
    private bool closed;
    private int submitting;
    private long dropped;
    private volatile DiagnosticMode mode;
    internal string DirectoryPath { get; }
    internal PackageIds? Ids { get; private set; }
    internal DiagnosticMode Mode => mode;
    internal long Dropped => Interlocked.Read(ref dropped);
    private const int BasicFiles = 4, DetailedFiles = 32;
    internal int FileCount => customCount ?? (mode == DiagnosticMode.Detailed ? DetailedFiles : BasicFiles);
    internal int FileBytes => customSize ?? 2 * 1024 * 1024;
    internal long Quota => mode == DiagnosticMode.Off ? 0 : (long)FileCount * FileBytes;

    internal RollingLog(string directory, bool enabled, bool verbose, int? maxBytes = null, int? fileCount = null, int capacity = 2048)
    {
        if (maxBytes < 64 || fileCount < 1 || capacity < 1) throw new ArgumentOutOfRangeException();
        customSize = maxBytes;
        customCount = fileCount;
        this.capacity = capacity;
        DirectoryPath = Path.GetFullPath(directory);
        mutexName = @"Local\ExHyperV.Logs." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DirectoryPath.ToUpperInvariant())));
        Configure(enabled, verbose);
    }

    internal void Configure(bool enable, bool detail)
    {
        lock (control)
        {
            var next = !enable ? DiagnosticMode.Off : detail ? DiagnosticMode.Detailed : DiagnosticMode.Basic;
            if (closed || next == mode) return;
            Drain();
            if (next == DiagnosticMode.Off) { Ids = null; return; }
            Ids ??= PackageIds.ForLogs(DirectoryPath);
            var pending = new BlockingCollection<Entry>(next == DiagnosticMode.Detailed ? capacity * 4 : capacity);
            Mutex? directoryLock = null;
            try
            {
                directoryLock = new Mutex(false, mutexName);
                worker = new Thread(() => Consume(pending, directoryLock)) { IsBackground = true, Name = "ExHyperV log writer" };
                worker.Start();
            }
            catch (Exception ex)
            {
                lastWriteError = ex.HResult;
                directoryLock?.Dispose();
                pending.Dispose();
                return;
            }
            lock (admission) { queue = pending; mode = next; }
            if (next == DiagnosticMode.Basic && customCount == null)
                Barrier(() =>
                {
                    if (!Directory.Exists(DirectoryPath)) return;
                    for (int i = FileCount; i < DetailedFiles; i++) File.Delete(PathAt(i));
                }, tolerateFailure: true);
        }
    }

    internal void Write(TraceEventType level, string category, string eventName, string? fields = null,
        DateTimeOffset? timestamp = null, CoreDiagnosticEvent? item = null)
    {
        var observed = mode;
        if (observed == DiagnosticMode.Off || (level == TraceEventType.Verbose && observed != DiagnosticMode.Detailed)
            || category == "Clipboard" || eventName == "Sample") return;
        var line = LogRecord.Format(timestamp ?? DateTimeOffset.UtcNow, level, session, category, eventName, fields, item);
        bool reliable = level is TraceEventType.Error or TraceEventType.Critical;
        bool hardFlush = level == TraceEventType.Critical;
        BlockingCollection<Entry> pending;
        lock (admission)
        {
            if (mode != observed || queue == null) return;
            pending = queue;
            if (!reliable)
            {
                if (!pending.TryAdd(new(line, null, null))) Interlocked.Increment(ref dropped);
                return;
            }
            submitting++;
        }
        var done = NewCompletion();
        try { pending.Add(new(line, null, done, hardFlush)); }
        finally { lock (admission) { submitting--; Monitor.PulseAll(admission); } }
        done.Task.GetAwaiter().GetResult();
    }

    private string PathAt(int i) => Path.Combine(DirectoryPath, $"runtime-{i}.log");
    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Flush() { lock (control) Barrier(); }

    private void Barrier(Action? action = null, bool tolerateFailure = false)
    {
        if (queue == null) return;
        var done = NewCompletion();
        queue.Add(new(null, action, done));
        try { done.Task.GetAwaiter().GetResult(); }
        catch (Exception ex) when (tolerateFailure) { lastWriteError = ex.HResult; }
    }

    internal IReadOnlyList<(string Name, byte[] Bytes)> Snapshot(out int? lastWriteHResult)
    {
        List<(string, byte[])> result = [];
        lock (control)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            Barrier(() =>
            {
                for (int i = FileCount - 1; i >= 0; i--)
                {
                    string path = PathAt(i);
                    if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length > FileBytes) continue;
                    using var reader = new StreamReader(stream, Encoding.UTF8, false);
                    var safe = new StringBuilder();
                    while (reader.ReadLine() is { } line)
                        if (LogRecord.Valid(line)) safe.Append(line).Append('\n');
                    if (safe.Length != 0) result.Add((Path.GetFileName(path), Encoding.UTF8.GetBytes(safe.ToString())));
                }
            }, tolerateFailure: true);
            lastWriteHResult = lastWriteError;
        }
        return result;
    }

    internal void Clear()
    {
        lock (control)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            void Delete()
            {
                if (Directory.Exists(DirectoryPath))
                    for (int i = 0; i < (customCount ?? DetailedFiles); i++) File.Delete(PathAt(i));
                lastWriteError = null;
                Interlocked.Exchange(ref dropped, 0);
            }
            if (queue != null) Barrier(Delete);
            else { using var guard = new Mutex(false, mutexName); Enter(guard); try { Delete(); } finally { guard.ReleaseMutex(); } }
        }
    }

    private static void Enter(Mutex guard)
    {
        try { guard.WaitOne(); }
        catch (AbandonedMutexException) { }
    }

    private void Consume(BlockingCollection<Entry> pending, Mutex directoryLock)
    {
        using var guard = directoryLock;
        while (pending.TryTake(out var entry, Timeout.Infinite))
        {
            Enter(guard);
            try
            {
                int count = 0;
                do
                {
                    try
                    {
                        if (entry.Line != null) Append(entry.Line);
                        if (entry.Completion != null)
                        {
                            if (output == null && entry.HardFlush && File.Exists(PathAt(0))) Open();
                            output?.Flush(entry.HardFlush);
                            Close();
                            entry.Control?.Invoke();
                        }
                        entry.Completion?.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        lastWriteError = ex.HResult;
                        Close();
                        if (entry.Control != null) entry.Completion!.TrySetException(ex);
                        else entry.Completion?.TrySetResult();
                    }
                } while (++count < 128 && pending.TryTake(out entry));
            }
            finally { Close(); guard.ReleaseMutex(); }
        }
    }

    private void Close()
    {
        try { output?.Dispose(); }
        catch (Exception ex) { lastWriteError = ex.HResult; }
        output = null;
    }

    private void Open()
    {
        Directory.CreateDirectory(DirectoryPath);
        output = new FileStream(PathAt(0), FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    private void Append(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        if (bytes.Length > FileBytes) { Interlocked.Increment(ref dropped); return; }
        if (output == null) Open();
        if (output!.Length + bytes.Length > FileBytes)
        {
            output.Flush(true);
            Close();
            File.Delete(PathAt(FileCount - 1));
            for (int i = FileCount - 2; i >= 0; i--)
                if (File.Exists(PathAt(i))) File.Move(PathAt(i), PathAt(i + 1), true);
            Open();
        }
        output!.Write(bytes);
    }

    private void Drain()
    {
        if (queue == null) return;
        var pending = queue;
        lock (admission)
        {
            queue = null;
            while (submitting != 0) Monitor.Wait(admission);
        }
        // All admitted critical writers have enqueued. Flush managed buffers to the OS page cache
        // without blocking shutdown on synchronous FlushFileBuffers under heavy host disk load.
        pending.Add(new(null, null, NewCompletion(), HardFlush: false));
        pending.CompleteAdding();
        bool exited = worker!.Join(1000);
        if (exited) pending.Dispose();
        worker = null;
        mode = DiagnosticMode.Off;
    }

    public void Dispose()
    {
        lock (control)
        {
            if (closed) return;
            closed = true;
            Drain();
            Ids = null;
        }
    }
}
