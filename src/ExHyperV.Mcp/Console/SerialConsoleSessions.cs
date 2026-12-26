using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Console;

public sealed record SerialSessionSnapshot(
    Guid SerialSessionId,
    Guid VmId,
    int PortNumber,
    string PipePath,
    bool Connected,
    int BufferedChars,
    long TotalCharsReceived,
    DateTimeOffset CreatedAt);

public sealed partial class ManagedSerialSession : IAsyncDisposable
{
    private const int MaxBufferChars = 262144;
    private readonly object gate = new();
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly StringBuilder buffer = new();
    private readonly List<TaskCompletionSource> waiters = [];
    private readonly CancellationTokenSource readCts = new();
    private readonly Stream stream;
    private readonly Task readerTask;
    private bool disconnected;
    private bool disposed;
    private long totalCharsReceived;

    public Guid SerialSessionId { get; internal set; }
    public Guid VmId { get; }
    public int PortNumber { get; }
    public string PipePath { get; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;

    internal ManagedSerialSession(Guid vmId, int portNumber, string pipePath, Stream stream)
    {
        VmId = vmId;
        PortNumber = portNumber;
        PipePath = pipePath;
        this.stream = stream;
        readerTask = Task.Run(() => ReadLoopAsync(readCts.Token));
    }

    public SerialSessionSnapshot Snapshot()
    {
        lock (gate)
        {
            return new SerialSessionSnapshot(
                SerialSessionId, VmId, PortNumber, PipePath,
                !disconnected && !disposed,
                buffer.Length, totalCharsReceived, CreatedAt);
        }
    }

    public long TotalCharsReceived { get { lock (gate) return totalCharsReceived; } }
    public bool IsDisconnected { get { lock (gate) return disconnected || disposed; } }

    public string Read(int maxChars = 16384, bool clear = false, bool stripAnsi = true)
    {
        string raw;
        lock (gate)
        {
            if (buffer.Length == 0) return string.Empty;
            int take = Math.Min(buffer.Length, Math.Clamp(maxChars, 64, MaxBufferChars));
            raw = buffer.ToString(buffer.Length - take, take);
            if (clear) buffer.Clear();
        }
        return stripAnsi ? StripAnsiSequences(raw) : raw;
    }

    public string ReadSince(long previousTotalChars, int maxChars = 16384, bool stripAnsi = true)
    {
        string raw;
        lock (gate)
        {
            long delta = totalCharsReceived - previousTotalChars;
            if (delta <= 0 || buffer.Length == 0) return string.Empty;
            int take = (int)Math.Min(Math.Min(delta, buffer.Length), Math.Clamp(maxChars, 64, MaxBufferChars));
            raw = buffer.ToString(buffer.Length - take, take);
        }
        return stripAnsi ? StripAnsiSequences(raw) : raw;
    }

    public async Task SendAsync(string text, bool appendNewline, string lineEnding, CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            if (IsDisconnected) throw new InvalidOperationException(L.Get("Ser_Disconnected"));
            string payload = appendNewline ? text + lineEnding : text;
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            await stream.WriteAsync(bytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task SendSpecialKeyAsync(string specialKey, CancellationToken cancellationToken)
    {
        byte[] bytes = EncodeSpecialKey(specialKey);
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            if (IsDisconnected) throw new InvalidOperationException(L.Get("Ser_Disconnected"));
            await stream.WriteAsync(bytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            writeGate.Release();
        }
    }

    internal static byte[] EncodeSpecialKey(string specialKey)
    {
        string key = (specialKey ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", "");
        return key switch
        {
            "CTRL+C" or "ETX" => [0x03],
            "CTRL+D" or "EOT" => [0x04],
            "CTRL+Z" or "SUB" => [0x1A],
            "CTRL+]" or "GS" => [0x1D],
            "CTRL+L" or "FF" => [0x0C],
            "CTRL+A" => [0x01],
            "CTRL+E" => [0x05],
            "CTRL+U" => [0x15],
            "ESC" or "ESCAPE" => [0x1B],
            "ENTER" or "RETURN" => [(byte)'\r'],
            "TAB" => [(byte)'\t'],
            "BACKSPACE" or "BS" => [0x7F],
            "SPACE" => [(byte)' '],
            "UP" => "\x1B[A"u8.ToArray(),
            "DOWN" => "\x1B[B"u8.ToArray(),
            "RIGHT" => "\x1B[C"u8.ToArray(),
            "LEFT" => "\x1B[D"u8.ToArray(),
            "HOME" => "\x1B[H"u8.ToArray(),
            "END" => "\x1B[F"u8.ToArray(),
            "PAGEUP" or "PGUP" => "\x1B[5~"u8.ToArray(),
            "PAGEDOWN" or "PGDN" => "\x1B[6~"u8.ToArray(),
            "DELETE" or "DEL" => "\x1B[3~"u8.ToArray(),
            "F1" => "\x1BOP"u8.ToArray(),
            "F2" => "\x1BOQ"u8.ToArray(),
            "F3" => "\x1BOR"u8.ToArray(),
            "F4" => "\x1BOS"u8.ToArray(),
            "F5" => "\x1B[15~"u8.ToArray(),
            "F6" => "\x1B[17~"u8.ToArray(),
            "F7" => "\x1B[18~"u8.ToArray(),
            "F8" => "\x1B[19~"u8.ToArray(),
            "F9" => "\x1B[20~"u8.ToArray(),
            "F10" => "\x1B[21~"u8.ToArray(),
            "F11" => "\x1B[23~"u8.ToArray(),
            "F12" => "\x1B[24~"u8.ToArray(),
            _ => throw new ArgumentException(L.Format("Ser_UnsupportedSpecialKey", specialKey))
        };
    }

    public async Task<(bool Matched, string Text)> WaitForTextAsync(
        string literalText,
        long? sinceTotalChars,
        int timeoutMs,
        bool stripAnsi,
        CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        while (true)
        {
            long observedChars = TotalCharsReceived;
            string current = sinceTotalChars.HasValue
                ? ReadSince(sinceTotalChars.Value, MaxBufferChars, stripAnsi)
                : Read(MaxBufferChars, clear: false, stripAnsi);

            if (current.Contains(literalText, StringComparison.OrdinalIgnoreCase))
                return (true, current);

            if (IsDisconnected)
                return (false, current);

            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
                return (false, current);

            TaskCompletionSource? waiter = null;
            lock (gate)
            {
                if (disconnected || disposed) return (false, current);
                // Re-check counter inside lock to eliminate lost-wakeup race when fast guest echo arrives between Read and waiters.Add.
                if (totalCharsReceived != observedChars) continue;
                waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                waiters.Add(waiter);
            }

            try
            {
                await waiter.Task.WaitAsync(TimeSpan.FromMilliseconds(remaining), cancellationToken);
            }
            catch (TimeoutException)
            {
                lock (gate) waiters.Remove(waiter);
                string final = sinceTotalChars.HasValue
                    ? ReadSince(sinceTotalChars.Value, MaxBufferChars, stripAnsi)
                    : Read(MaxBufferChars, clear: false, stripAnsi);
                return (final.Contains(literalText, StringComparison.OrdinalIgnoreCase), final);
            }
            catch
            {
                lock (gate) waiters.Remove(waiter);
                throw;
            }
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        byte[] rawBuf = new byte[4096];
        var decoder = Encoding.UTF8.GetDecoder();
        char[] charBuf = new char[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(rawBuf, ct);
                if (read <= 0) break;
                int charCount = decoder.GetChars(rawBuf, 0, read, charBuf, 0, flush: false);
                if (charCount <= 0) continue;

                lock (gate)
                {
                    buffer.Append(charBuf, 0, charCount);
                    totalCharsReceived += charCount;
                    if (buffer.Length > MaxBufferChars)
                        buffer.Remove(0, buffer.Length - MaxBufferChars);
                    SignalWaitersLocked();
                }
            }
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) CoreDiagnostics.Report("McpSerialReadFailed", TraceEventType.Warning, error: ex);
        }
        finally
        {
            lock (gate)
            {
                disconnected = true;
                SignalWaitersLocked();
            }
        }
    }

    private void SignalWaitersLocked()
    {
        if (waiters.Count == 0) return;
        foreach (var waiter in waiters) waiter.TrySetResult();
        waiters.Clear();
    }

    internal static string StripAnsiSequences(string text)
        => string.IsNullOrEmpty(text) ? text : AnsiRegex().Replace(text, string.Empty);

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)")]
    private static partial Regex AnsiRegex();

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            disconnected = true;
            SignalWaitersLocked();
        }
        try { readCts.Cancel(); } catch { }
        try { await stream.DisposeAsync(); } catch { }
        try { await readerTask.WaitAsync(TimeSpan.FromMilliseconds(500)); } catch { }
        readCts.Dispose();
        writeGate.Dispose();
    }
}

public sealed partial class SerialConsoleSessions
{
    public const int MaxSessions = 16;
    private readonly ApiObjects objects;
    private readonly Func<Guid, Task<ApiResponse<List<VmSerialPort>>>> getSerialPorts;
    private readonly Func<Guid, string, int, CancellationToken, Task<Stream>> openPipe;
    private readonly object gate = new();
    private readonly HashSet<(Guid VmId, int PortNumber)> pendingPorts = [];

    public SerialConsoleSessions(ApiObjects objects)
        : this(objects, VmSerialPortService.GetSerialPortsAsync, OpenNamedPipeAsync) { }

    internal SerialConsoleSessions(
        ApiObjects objects,
        Func<Guid, Task<ApiResponse<List<VmSerialPort>>>> getSerialPorts,
        Func<string, int, CancellationToken, Task<Stream>> openPipe)
        : this(objects, getSerialPorts, (_, pipePath, timeoutMs, ct) => openPipe(pipePath, timeoutMs, ct)) { }

    internal SerialConsoleSessions(
        ApiObjects objects,
        Func<Guid, Task<ApiResponse<List<VmSerialPort>>>> getSerialPorts,
        Func<Guid, string, int, CancellationToken, Task<Stream>> openPipe)
    {
        this.objects = objects;
        this.getSerialPorts = getSerialPorts;
        this.openPipe = openPipe;
    }

    public async Task<ManagedSerialSession> ConnectAsync(
        Guid vmId,
        int portNumber,
        string? explicitPipePath,
        int connectTimeoutMs,
        CancellationToken cancellationToken,
        bool forceReplace = false)
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        if (portNumber is not (1 or 2)) throw new ArgumentException(L.Get("Ser_InvalidPortNumber"));

        // Auto-evict dead serial sessions and handle same-VM/port conflicts cleanly.
        List<Guid> deadIds = [];
        List<Guid> replaceIds = [];
        Guid? activeConflictId = null;
        lock (gate)
        {
            foreach (var existing in objects.ValuesOf<ManagedSerialSession>())
            {
                if (existing.IsDisconnected)
                {
                    deadIds.Add(existing.SerialSessionId);
                }
                else if (existing.VmId == vmId && existing.PortNumber == portNumber)
                {
                    if (forceReplace) replaceIds.Add(existing.SerialSessionId);
                    else activeConflictId = existing.SerialSessionId;
                }
            }
        }
        foreach (Guid deadId in deadIds)
        {
            try { await objects.ReleaseAsync(deadId); } catch { }
        }
        foreach (Guid existingId in replaceIds)
        {
            // Do not swallow ReleaseAsync failures (such as Obj_BusyActiveCalls): never open a duplicate pipe while the old session is still in use.
            await objects.ReleaseAsync(existingId);
        }
        if (activeConflictId.HasValue)
            throw new InvalidOperationException(L.Format("Ser_ConflictActive", portNumber, activeConflictId.Value));

        var portKey = (vmId, portNumber);
        bool reserved = false;
        lock (gate)
        {
            if (objects.IsStopping)
                throw new InvalidOperationException(L.Get("Exec_Stopping"));
            objects.RequireCapacity();
            if (objects.CountOf<ManagedSerialSession>() + pendingPorts.Count >= MaxSessions)
                throw new InvalidOperationException(L.Format("Ser_MaxSessions", MaxSessions));
            var activeConflict = objects.ValuesOf<ManagedSerialSession>()
                .FirstOrDefault(s => !s.IsDisconnected && s.VmId == vmId && s.PortNumber == portNumber);
            if (activeConflict is not null)
                throw new InvalidOperationException(L.Format("Ser_ConflictActive", portNumber, activeConflict.SerialSessionId));
            if (!pendingPorts.Add(portKey))
                throw new InvalidOperationException(L.Format("Ser_ConflictActive", portNumber, Guid.Empty));
            reserved = true;
        }

        try
        {
            var portsReply = await getSerialPorts(vmId);
            if (!portsReply.HasData)
                throw new InvalidOperationException(portsReply.Error ?? L.Get("Ser_ReadPortsFailed"));
            var port = portsReply.Data.FirstOrDefault(p => p.PortNumber == portNumber)
                ?? throw new InvalidOperationException(L.Format("Ser_PortNotConfigured", portNumber));
            if (string.IsNullOrWhiteSpace(port.PipePath))
                throw new InvalidOperationException(L.Format("Ser_PortNoPipe", portNumber));
            string configuredPipe = VmSerialPortService.NormalizePipePath(port.PipePath);

            string pipePath;
            if (!string.IsNullOrWhiteSpace(explicitPipePath))
            {
                string? err = VmSerialPortService.GetPipePathError(explicitPipePath);
                if (err is not null) throw new ArgumentException(err);
                string normalizedExplicit = VmSerialPortService.NormalizePipePath(explicitPipePath);
                ValidateLocalPipePath(normalizedExplicit);
                if (!string.Equals(normalizedExplicit, configuredPipe, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException(L.Get("Ser_PipeNotBoundToVm"));
                pipePath = normalizedExplicit;
            }
            else
            {
                pipePath = configuredPipe;
            }

            Stream stream = await openPipe(vmId, pipePath, connectTimeoutMs, cancellationToken);
            var session = new ManagedSerialSession(vmId, portNumber, pipePath, stream);
            try
            {
                lock (gate)
                {
                    if (objects.IsStopping)
                        throw new InvalidOperationException(L.Get("Exec_Stopping"));
                    objects.RequireCapacity();
                    if (objects.CountOf<ManagedSerialSession>() >= MaxSessions)
                        throw new InvalidOperationException(L.Format("Ser_MaxSessions", MaxSessions));
                    var concurrentConflict = objects.ValuesOf<ManagedSerialSession>()
                        .FirstOrDefault(s => !s.IsDisconnected && s.VmId == vmId && s.PortNumber == portNumber);
                    if (concurrentConflict is not null)
                        throw new InvalidOperationException(L.Format("Ser_ConflictActive", portNumber, concurrentConflict.SerialSessionId));
                    session.SerialSessionId = objects.Add(session);
                    pendingPorts.Remove(portKey);
                    reserved = false;
                }
                return session;
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }
        }
        finally
        {
            if (reserved)
            {
                lock (gate) pendingPorts.Remove(portKey);
            }
        }
    }

    public ManagedSerialSession Get(Guid id) => objects.Get(id) as ManagedSerialSession
        ?? throw new ArgumentException(L.Get("Ser_InvalidSessionId"));

    public ApiObjects.Lease Use(Guid id)
    {
        var lease = objects.Use(id);
        if (lease.Value is not ManagedSerialSession)
        {
            lease.Dispose();
            throw new ArgumentException(L.Get("Ser_InvalidSessionId"));
        }
        return lease;
    }

    public SerialSessionSnapshot[] List() =>
        objects.ValuesOf<ManagedSerialSession>().Select(s => s.Snapshot()).OrderBy(s => s.CreatedAt).ToArray();

    internal async Task<ApiObjects.Lease> UseAsync(Guid id, VmScopeGuard scopeGuard, CancellationToken cancellationToken)
    {
        var lease = Use(id);
        try
        {
            await scopeGuard.DemandWriteAsync(((ManagedSerialSession)lease.Value).VmId, cancellationToken);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public async Task<bool> DisconnectAsync(Guid id, VmScopeGuard? scopeGuard = null, CancellationToken cancellationToken = default)
    {
        var session = Get(id);
        if (scopeGuard is not null) await scopeGuard.DemandWriteAsync(session.VmId, cancellationToken);
        await objects.ReleaseAsync(id);
        return true;
    }

    internal static string ValidateLocalPipePath(string fullPipePath)
    {
        string normalized = VmSerialPortService.NormalizePipePath(fullPipePath);
        if (!normalized.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(L.Get("Ser_LocalPipeOnly"));
        string pipeName = normalized[9..];
        if (string.IsNullOrWhiteSpace(pipeName)
            || pipeName.Length > 240
            || pipeName.Contains("..", StringComparison.Ordinal)
            || pipeName.Contains('\\')
            || pipeName.Contains('/')
            || pipeName.Contains('\0'))
            throw new ArgumentException(L.Format("Ser_InvalidPipePath", fullPipePath));
        return pipeName;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeProcessHandle process,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] image, ref uint length);

    internal static bool IsWorkerCommandLineForVm(string? commandLine, Guid expectedVmId)
    {
        if (expectedVmId == Guid.Empty || string.IsNullOrWhiteSpace(commandLine))
            return false;
        ReadOnlySpan<char> span = commandLine.AsSpan().Trim();
        int pos = 0;
        if (span[0] == '"')
        {
            int endQuote = span[1..].IndexOf('"');
            if (endQuote < 0) return false;
            pos = endQuote + 2;
        }
        else
        {
            while (pos < span.Length && !char.IsWhiteSpace(span[pos])) pos++;
        }
        if (pos >= span.Length) return false;

        bool matched = false;
        foreach (string rawToken in span[pos..].ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = rawToken.Trim('"', '\'', '{', '}');
            if (Guid.TryParse(token, out Guid parsed))
            {
                if (parsed != expectedVmId) return false;
                matched = true;
            }
        }
        return matched;
    }

    internal static void VerifyWorkerIdentity(string? imagePath, string? commandLine, Guid expectedVmId, string? systemDirectory = null)
    {
        string expectedImage = Path.Combine(systemDirectory ?? Environment.SystemDirectory, "vmwp.exe");
        if (string.IsNullOrWhiteSpace(imagePath)
            || !string.Equals(imagePath, expectedImage, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(L.Get("Ser_NotWorkerPipe"));
        }
        if (!IsWorkerCommandLineForVm(commandLine, expectedVmId))
        {
            throw new UnauthorizedAccessException(L.Get("Ser_WorkerPipeVmMismatch"));
        }
    }

    private static string? ReadProcessCommandLine(uint processId)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\cimv2",
                $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {processId}");
            using var results = searcher.Get();
            foreach (ManagementObject proc in results)
            {
                using (proc)
                {
                    return proc["CommandLine"]?.ToString();
                }
            }
        }
        catch (Exception ex) { CoreDiagnostics.Report("McpSerialProcessProbeFailed", TraceEventType.Verbose, error: ex); }
        return null;
    }

    internal static void DemandWorkerPipe(SafePipeHandle pipe, Guid expectedVmId, Func<uint, string?>? readCommandLine = null)
    {
        if (expectedVmId == Guid.Empty)
            throw new UnauthorizedAccessException(L.Get("Ser_WorkerPipeVmMismatch"));
        if (!GetNamedPipeServerProcessId(pipe, out uint pid) || pid == 0)
            throw new UnauthorizedAccessException(L.Get("Ser_NotWorkerPipe"));

        const uint queryLimitedInformation = 0x1000;
        using var process = OpenProcess(queryLimitedInformation, false, pid);
        if (process.IsInvalid
            || !GetProcessTimes(process, out long created, out long exited, out _, out _)
            || exited != 0)
        {
            throw new UnauthorizedAccessException(L.Get("Ser_NotWorkerPipe"));
        }

        char[] image = new char[32768];
        uint length = (uint)image.Length;
        if (!QueryFullProcessImageNameW(process, 0, image, ref length))
            throw new UnauthorizedAccessException(L.Get("Ser_NotWorkerPipe"));

        string imagePath = new(image, 0, (int)length);
        string expectedImage = Path.Combine(Environment.SystemDirectory, "vmwp.exe");
        if (!string.Equals(imagePath, expectedImage, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(L.Get("Ser_NotWorkerPipe"));

        string? commandLine = (readCommandLine ?? ReadProcessCommandLine)(pid);

        if (!GetNamedPipeServerProcessId(pipe, out uint pidAfter) || pidAfter != pid
            || !GetProcessTimes(process, out long createdAfter, out long exitedAfter, out _, out _)
            || createdAfter != created || exitedAfter != 0)
        {
            throw new UnauthorizedAccessException(L.Get("Ser_NotWorkerPipe"));
        }

        VerifyWorkerIdentity(imagePath, commandLine, expectedVmId);
    }

    internal static async Task<Stream> OpenNamedPipeAsync(Guid expectedVmId, string fullPipePath, int timeoutMs, CancellationToken ct)
    {
        // Only local named pipes (\\.\pipe\name) are allowed, preventing outbound SMB/NTLM relay.
        // Connect with Anonymous SQOS so a local pipe server cannot impersonate the elevated MCP token.
        string pipeName = ValidateLocalPipePath(fullPipePath);

        var client = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Anonymous);
        try
        {
            await client.ConnectAsync(timeoutMs, ct);
            DemandWorkerPipe(client.SafePipeHandle, expectedVmId);
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }
}
