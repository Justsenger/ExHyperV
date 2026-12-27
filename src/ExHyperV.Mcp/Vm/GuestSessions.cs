using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Vm;

internal sealed record GuestTarget(Guid VmId, string CredentialRef, Guid? ViaVmId = null, string ViaCredentialRef = "admin");

internal sealed class GuestSessions(GuestCredentials store, VmScopeGuard scope, VmQueryService query)
{
    private static readonly SemaphoreSlim Sessions = new(16, 16);
    internal static ProcessStartInfo StartInfo()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", GuestCommands.Direct })
            info.ArgumentList.Add(arg);
        foreach (string key in info.Environment.Keys.Where(k => k.StartsWith("EXHYPERV_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        return info;
    }

    internal async Task DemandAsync(GuestTarget target, CancellationToken token)
    {
        if (target.ViaVmId == target.VmId) throw new ArgumentException(L.Get("Access_InvalidArgs"));
        await scope.DemandWriteAsync(ToolReply.VmId(target.VmId), token);
        if (target.ViaVmId is Guid via) await scope.DemandWriteAsync(ToolReply.VmId(via), token);
        ToolReply.RequireAdministrator();
    }

    internal async Task<JsonElement> InvokeAsync(GuestTarget target, string worker, object payload, CancellationToken token,
        Func<Process, CancellationToken, Task>? transfer = null)
    {
        await DemandAsync(target, token);
        return await InvokeAuthorizedAsync(target, worker, payload, token, transfer);
    }

    private async Task<JsonElement> InvokeAuthorizedAsync(GuestTarget target, string worker, object payload,
        CancellationToken token, Func<Process, CancellationToken, Task>? transfer = null)
    {
        await Sessions.WaitAsync(token);
        try
        {
            var credential = await store.ReadAsync(target.CredentialRef, token);
            JsonElement? via = target.ViaVmId.HasValue ? await store.ReadAsync(target.ViaCredentialRef, token) : null;
            string id = Guid.NewGuid().ToString("N");
            var input = new { vm = target.VmId, via = target.ViaVmId, credential, viaCredential = via, id,
                worker = worker, payload, runner = worker == GuestCommands.Execute ? GuestCommands.Runner : null };
            using var process = Process.Start(StartInfo())!;
            try
            {
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
                await process.StandardInput.WriteLineAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(McpJson.Serialize(input))).AsMemory(), token);
                if (transfer != null) await transfer(process, token);
                var output = process.StandardOutput.ReadLineAsync();
                // The second stdin line is a cancellation signal. The host stays alive until guest cleanup finishes.
                try { await process.WaitForExitAsync(token); }
                catch (OperationCanceledException)
                {
                    try
                    {
                        await process.StandardInput.WriteLineAsync("cancel").WaitAsync(TimeSpan.FromSeconds(1));
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
                    }
                    catch { }
                    // A stopped runner can still report its bounded output before the host releases the session.
                    if (worker != GuestCommands.Execute || !process.HasExited || process.ExitCode != 0) throw;
                }
                await errors;
                string? line = await output;
                if (process.ExitCode != 0 || string.IsNullOrEmpty(line)) throw new InvalidOperationException();
                using var doc = JsonDocument.Parse(Convert.FromBase64String(line));
                return doc.RootElement.Clone();
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (GuestFileException) { throw; }
        catch (CredentialUnavailableException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch { throw new InvalidOperationException(L.Get("Guest_Failed")); }
        finally { Sessions.Release(); }
    }

    internal async Task<CallToolResult> ExecuteAsync(GuestTarget target, object payload, string format, CancellationToken token)
    {
        await DemandAsync(target, token);
        return await ExecuteCheckedAsync(target, query.GetVmStateAsync,
            () => InvokeAuthorizedAsync(target, GuestCommands.Execute, payload, token), format, token);
    }

    internal static async Task<CallToolResult> ExecuteCheckedAsync(GuestTarget target,
        Func<Guid, Task<ApiResponse<VmState>>> readState, Func<Task<JsonElement>> invoke, string format, CancellationToken token)
    {
        async Task<CallToolResult?> PowerFailureAsync()
        {
            token.ThrowIfCancellationRequested();
            // A nested target belongs to the intermediate host, not this host's VM inventory.
            if (target.ViaVmId.HasValue) return null;
            ApiResponse<VmState> state;
            try { state = await readState(target.VmId).WaitAsync(token); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                CoreDiagnostics.Report("McpGuestStateProbeFailed", TraceEventType.Verbose, error: error);
                return null;
            }
            if (!state.HasData || state.Data is not (VmState.PoweredOff or VmState.Saved or VmState.Suspended
                or VmState.FastSaved or VmState.Hibernated)) return null;
            return ToolReply.Result(new
            {
                vmId = target.VmId, powerState = state.Data,
                errorKind = nameof(ApiErrorKind.InvalidState),
                error = L.Format("Guest_VmNotRunning", VmTools.FormatVmState(state.Data))
            }, failed: true);
        }

        if (await PowerFailureAsync() is { } unavailable) return unavailable;
        var watch = Stopwatch.StartNew();
        JsonElement reply;
        try { reply = await invoke(); }
        catch (InvalidOperationException)
        {
            if (await PowerFailureAsync() is { } stopped) return stopped;
            throw;
        }
        if (reply.TryGetProperty("noSession", out _))
            return ToolReply.Result(new { errorKind = "NoInteractiveSession", error = L.Get("Guest_Desktop") }, true);
        object stdout = reply.GetProperty("stdout").GetString() ?? "";
        bool invalid = false;
        if (format == "json")
        {
            try { using var data = JsonDocument.Parse((string)stdout); stdout = data.RootElement.Clone(); }
            catch (JsonException) { invalid = true; }
        }
        bool timedOut = reply.GetProperty("timedOut").GetBoolean();
        return ToolReply.Result(new
        {
            stdout, stderr = reply.GetProperty("stderr"), exitCode = reply.GetProperty("exitCode"),
            stdoutTruncated = reply.GetProperty("stdoutTruncated"), stderrTruncated = reply.GetProperty("stderrTruncated"),
            sessionId = reply.GetProperty("sessionId"), user = reply.GetProperty("user"), pid = reply.GetProperty("pid"),
            build = reply.GetProperty("build"), durationMs = watch.ElapsedMilliseconds, timedOut,
            errorKind = timedOut ? "Timeout" : invalid ? "InvalidOutput" : null,
            error = timedOut ? L.Get("Guest_Timeout") : invalid ? L.Get("Guest_Failed") : null
        }, timedOut || invalid);
    }
}
