using ExHyperV.Tools;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Services;

namespace ExHyperV.Extensions;

internal interface IGpuQuotaExtensionTransport
{
    Task<GpuQuotaExecutionResult> RunSessionAsync(
        ExtensionDirectoryFile image,
        GpuQuotaRequest request,
        CancellationToken cancellationToken);
}

internal sealed class ProcessGpuQuotaExtensionTransport : IGpuQuotaExtensionTransport
{
    private const int ProtocolVersion = 1;
    private const int MaxStdoutLineChars = 65536;
    private const int MaxStdoutLines = 256;
    private const int MaxStderrChars = 8192;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<GpuQuotaExecutionResult> RunSessionAsync(
        ExtensionDirectoryFile image,
        GpuQuotaRequest request,
        CancellationToken cancellationToken)
    {
        // Re-verify protected install path and leaf Authenticode thumbprint right before launching the extension.
        ExtensionTrust.VerifyDirectoryImage(image);

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = image.Image,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            }
        };
        process.StartInfo.ArgumentList.Add("--extension-protocol");
        process.StartInfo.ArgumentList.Add("v1");

        if (!process.Start())
            throw new IOException("Failed to start on-demand extension process.");

        return await ExecuteStartedProcessAsync(process, request, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<GpuQuotaExecutionResult> ExecuteStartedProcessAsync(
        Process process,
        GpuQuotaRequest request,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultTimeout);
        var ct = timeoutCts.Token;

        bool isWriteAction = string.Equals(request.Action, "apply", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.Action, "remove", StringComparison.OrdinalIgnoreCase);

        // Always drain StandardError asynchronously so child diagnostics cannot fill the OS pipe buffer and deadlock.
        Task<string> stderrDrain = DrainStreamBoundedAsync(process.StandardError, MaxStderrChars, ct);

        try
        {
            string requestJson = BuildRequestJson(request, isWriteAction);

            await process.StandardInput.WriteLineAsync(requestJson.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            process.StandardInput.Close();

            GpuQuotaExecutionResult? finalResult = null;
            int lineCount = 0;
            while (true)
            {
                string? line = await ReadLineBoundedAsync(process.StandardOutput, MaxStdoutLineChars, ct).ConfigureAwait(false);
                if (line == null) break;
                if (++lineCount > MaxStdoutLines)
                    throw new InvalidDataException($"Extension exceeded maximum stdout envelope count ({MaxStdoutLines}).");
                if (string.IsNullOrWhiteSpace(line)) continue;

                using var doc = JsonDocument.Parse(line.TrimStart('\uFEFF'));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new JsonException("Extension stdout envelope must be a JSON object.");
                if (root.TryGetProperty("final", out var isFinal) && isFinal.ValueKind == JsonValueKind.True)
                {
                    finalResult = ParseFinalEnvelope(root, request.OperationId);
                    break;
                }
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            try { _ = await stderrDrain.ConfigureAwait(false); } catch (OperationCanceledException) { }

            if (finalResult != null)
                return finalResult;

            return new GpuQuotaExecutionResult(
                isWriteAction ? GpuQuotaOutcome.Unknown : GpuQuotaOutcome.Failed,
                "unknown",
                DiagnosticId: isWriteAction ? "EXT-IO-LOST" : "EXT-PROC-EXIT",
                Message: $"Extension exited without final confirmation (code {process.ExitCode}).");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (isWriteAction)
            {
                return new GpuQuotaExecutionResult(
                    GpuQuotaOutcome.Unknown,
                    "unknown",
                    DiagnosticId: "EXT-CANCEL-MIDOP",
                    Message: "Extension operation was interrupted before returning a final status.");
            }
            throw;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or InvalidDataException)
        {
            TryKill(process);
            return new GpuQuotaExecutionResult(
                isWriteAction ? GpuQuotaOutcome.Unknown : GpuQuotaOutcome.Failed,
                "unknown",
                DiagnosticId: isWriteAction ? "EXT-IO-LOST" : "EXT-PROTO-ERR",
                Message: ex.Message);
        }
    }

    internal static GpuQuotaExecutionResult ParseFinalEnvelope(JsonElement root, string expectedOperationId)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("protocolVersion", out var pv)
            || pv.ValueKind != JsonValueKind.Number
            || !pv.TryGetInt32(out int protocolVersion)
            || protocolVersion != ProtocolVersion)
        {
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.Failed, "unknown",
                DiagnosticId: "EXT-PROTO-01", Message: "Incompatible extension protocol version.");
        }

        string opId = root.TryGetProperty("operationId", out var opProp) && opProp.ValueKind == JsonValueKind.String
            ? (opProp.GetString() ?? "")
            : "";
        if (!string.Equals(opId, expectedOperationId, StringComparison.Ordinal))
        {
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.Unknown, "unknown",
                DiagnosticId: "EXT-OP-MISMATCH", Message: "Extension returned a mismatched operation identifier.");
        }

        string outcomeStr = root.TryGetProperty("outcome", out var oProp) && oProp.ValueKind == JsonValueKind.String
            ? (oProp.GetString() ?? "")
            : "";
        var outcome = outcomeStr.ToLowerInvariant() switch
        {
            "none" => GpuQuotaOutcome.None,
            "completed" => GpuQuotaOutcome.Completed,
            "skipped" => GpuQuotaOutcome.Skipped,
            "unconfirmed" => GpuQuotaOutcome.Unconfirmed,
            "failed" => GpuQuotaOutcome.Failed,
            "unknown" => GpuQuotaOutcome.Unknown,
            _ => GpuQuotaOutcome.Failed
        };

        string auth = root.TryGetProperty("authorization", out var aProp) && aProp.ValueKind == JsonValueKind.String
            ? (aProp.GetString() ?? "unknown")
            : "unknown";
        bool prevQuota = root.TryGetProperty("previousQuotaDetected", out var pqProp) && pqProp.ValueKind == JsonValueKind.True;
        int deployed = root.TryGetProperty("deployedCount", out var dProp) && dProp.ValueKind == JsonValueKind.Number && dProp.TryGetInt32(out int dVal)
            ? dVal
            : 0;
        int restored = root.TryGetProperty("restoredCount", out var rProp) && rProp.ValueKind == JsonValueKind.Number && rProp.TryGetInt32(out int rVal)
            ? rVal
            : 0;
        bool verified = root.TryGetProperty("verifiedSha256", out var vProp) && vProp.ValueKind == JsonValueKind.True;
        string? diag = root.TryGetProperty("diagnosticId", out var diagProp) && diagProp.ValueKind == JsonValueKind.String
            ? diagProp.GetString()
            : null;
        string? msg = root.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
            ? msgProp.GetString()
            : null;

        // Unknown or ungranted authorization can never be reported as completed/applied.
        if (outcome == GpuQuotaOutcome.Completed && !string.Equals(auth, "granted", StringComparison.OrdinalIgnoreCase))
        {
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.Unconfirmed, "unknown", prevQuota,
                0, 0, false, "EXT-AUTH-MISMATCH", "Extension reported completion without granted authorization.");
        }

        return new GpuQuotaExecutionResult(outcome, auth, prevQuota, deployed, restored, verified, diag, msg);
    }

    internal static async Task<string?> ReadLineBoundedAsync(TextReader reader, int maxChars, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        char[] single = new char[1];
        bool sawAny = false;
        while (true)
        {
            int read = await reader.ReadAsync(single.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return sawAny ? sb.ToString() : null;
            sawAny = true;
            char ch = single[0];
            if (ch == '\n')
                return sb.ToString();
            if (ch == '\r')
                continue;
            if (sb.Length >= maxChars)
                throw new InvalidDataException($"Extension stdout line exceeded {maxChars} characters.");
            sb.Append(ch);
        }
    }

    internal static async Task<string> DrainStreamBoundedAsync(TextReader reader, int maxRetainedChars, CancellationToken cancellationToken)
    {
        var retained = new StringBuilder();
        char[] buffer = new char[1024];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (retained.Length < maxRetainedChars)
            {
                int take = Math.Min(read, maxRetainedChars - retained.Length);
                retained.Append(buffer, 0, take);
            }
        }
        return retained.ToString();
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception) { }
    }

    internal static string BuildRequestJson(GpuQuotaRequest request, bool isWriteAction = true)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("protocolVersion", ProtocolVersion);
            writer.WriteString("action", request.Action);
            writer.WriteString("operationId", request.OperationId);
            writer.WriteString("vmId", request.VmId.ToString("D"));
            writer.WriteString("flow", request.Flow switch
            {
                GpuQuotaFlow.Update => "update",
                GpuQuotaFlow.Adjust => "adjust",
                _ => "install"
            });
            WriteNullableString(writer, "guestVolumeRoot", isWriteAction ? request.GuestVolumeRoot : null);

            writer.WriteStartArray("adapters");
            foreach (var a in request.Adapters)
            {
                writer.WriteStartObject();
                writer.WriteString("deviceRef", a.DeviceRef);
                writer.WriteString("vendor", a.Vendor);
                WriteNullableString(writer, "driverVersion", a.DriverVersion);
                writer.WriteStartArray("packageNames");
                foreach (string pkg in a.PackageNames)
                    writer.WriteStringValue(pkg);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("quotas");
            foreach (var q in request.Quotas)
            {
                writer.WriteStartObject();
                writer.WriteString("deviceRef", q.DeviceRef);
                writer.WriteString("vendor", q.Vendor);
                WriteNullableInt32(writer, "computePercent", q.ComputePercent);
                WriteNullableInt64(writer, "memoryMiB", q.MemoryMiB);
                WriteNullableInt64(writer, "sharedMemoryMiB", q.SharedMemoryMiB);
                WriteNullableInt32(writer, "maxEncodeSessions", q.EffectiveMaxEncodeSessions);
                WriteNullableInt32(writer, "maxNvencSessions", q.EffectiveMaxEncodeSessions);
                WriteNullableInt32(writer, "maxDecodeSessions", q.MaxDecodeSessions);
                WriteNullableString(writer, "utilDisplayMode", q.UtilDisplayMode);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);

        static void WriteNullableString(Utf8JsonWriter w, string name, string? value)
        {
            if (value is null) w.WriteNull(name);
            else w.WriteString(name, value);
        }

        static void WriteNullableInt32(Utf8JsonWriter w, string name, int? value)
        {
            if (value.HasValue) w.WriteNumber(name, value.Value);
            else w.WriteNull(name);
        }

        static void WriteNullableInt64(Utf8JsonWriter w, string name, long? value)
        {
            if (value.HasValue) w.WriteNumber(name, value.Value);
            else w.WriteNull(name);
        }
    }
}

// ExHyperV retains sole ownership of mounting, locking, and dismounting the guest disk.
// Within that mounted lease, Core hands the verified guest volume root to the trusted gpu-quota
// extension, waits for its self-contained execution and status report, and then finishes cleanup.
internal sealed class GpuQuotaExtensionCoordinator(
    ExtensionSlotDiscovery? discovery = null,
    IGpuQuotaExtensionTransport? transport = null)
{
    private readonly ExtensionSlotDiscovery discovery = discovery ?? new ExtensionSlotDiscovery();
    private readonly IGpuQuotaExtensionTransport transport = transport ?? new ProcessGpuQuotaExtensionTransport();

    internal async Task<GpuQuotaExecutionResult> ExecuteWindowsDriverStepAsync(
        GuestVolumeFiles volume,
        GpuQuotaRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(request);

        var slots = discovery.Discover();
        var matching = slots.Where(s => string.Equals(s.SlotId, ExtensionFeatures.GpuQuotaSlot, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 0)
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.None, "none");

        if (matching.Length > 1)
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.Blocked, "unknown",
                DiagnosticId: ExtensionSlotDiscovery.ConflictDiagnostic,
                Message: "Multiple providers registered for gpu-quota slot.");

        var slot = matching[0];
        if (slot.Status != ExtensionSlotStatus.Valid || slot.DirectoryFile is not { } directoryFile)
        {
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.Blocked, "unknown",
                DiagnosticId: slot.DiagnosticId ?? ExtensionSlotDiscovery.InvalidDiagnostic,
                Message: "Registered gpu-quota provider is invalid or conflicted.");
        }

        var boundRequest = request with { GuestVolumeRoot = volume.Root };
        GpuQuotaExecutionResult result;
        try
        {
            result = await transport.RunSessionAsync(directoryFile, boundRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            return new GpuQuotaExecutionResult(GpuQuotaOutcome.Blocked, "unknown",
                DiagnosticId: "EXT-TRUST-02",
                Message: "Registered gpu-quota provider failed trust verification.");
        }

        // If communication dropped during apply, query read-only reconcile(operationId) once
        // without repeating writes.
        if (result.Outcome == GpuQuotaOutcome.Unknown && string.Equals(request.Action, "apply", StringComparison.OrdinalIgnoreCase))
        {
            var reconcileReq = request with
            {
                Action = "reconcile",
                GuestVolumeRoot = null,
                Adapters = [],
                Quotas = []
            };
            try
            {
                var reconciled = await transport.RunSessionAsync(directoryFile, reconcileReq, cancellationToken).ConfigureAwait(false);
                if (reconciled.Outcome is GpuQuotaOutcome.Completed or GpuQuotaOutcome.Skipped or GpuQuotaOutcome.Unconfirmed or GpuQuotaOutcome.Failed)
                    return reconciled;
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) CoreDiagnostics.Report("GpuQuotaReconciliationFailed", TraceEventType.Warning, error: ex);
                // Preserve OutcomeUnknown so Core keeps recovery safeguards before releasing the disk.
            }
        }

        return result;
    }
}
