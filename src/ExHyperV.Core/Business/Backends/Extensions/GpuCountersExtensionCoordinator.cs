using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Services;

namespace ExHyperV.Extensions;

internal interface IGpuCountersExtensionTransport
{
    Task<GpuCountersExecutionResult> RunSessionAsync(
        ExtensionDirectoryFile image,
        GpuCountersRequest request,
        CancellationToken cancellationToken);
}

internal sealed class ProcessGpuCountersExtensionTransport : IGpuCountersExtensionTransport
{
    private const int ProtocolVersion = 1;
    private const int MaxStdoutLineChars = 65536;
    private const int MaxStdoutLines = 128;
    private const int MaxStderrChars = 8192;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<GpuCountersExecutionResult> RunSessionAsync(
        ExtensionDirectoryFile image,
        GpuCountersRequest request,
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
            throw new IOException("Failed to start on-demand legacy GPU metrics extension process.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultTimeout);
        var ct = timeoutCts.Token;

        bool isWriteAction = string.Equals(request.Action, "apply", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.Action, "remove", StringComparison.OrdinalIgnoreCase);

        Task<string> stderrDrain = ProcessGpuQuotaExtensionTransport.DrainStreamBoundedAsync(process.StandardError, MaxStderrChars, ct);

        try
        {
            string requestJson = BuildRequestJson(request);

            await process.StandardInput.WriteLineAsync(requestJson.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            process.StandardInput.Close();

            GpuCountersExecutionResult? finalResult = null;
            int lineCount = 0;
            while (true)
            {
                string? line = await ProcessGpuQuotaExtensionTransport.ReadLineBoundedAsync(process.StandardOutput, MaxStdoutLineChars, ct).ConfigureAwait(false);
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

            return new GpuCountersExecutionResult(
                isWriteAction ? GpuCountersOutcome.Unknown : GpuCountersOutcome.Failed,
                "unknown",
                DiagnosticId: isWriteAction ? "EXT-IO-LOST" : "EXT-PROC-EXIT",
                Message: $"Extension exited without final confirmation (code {process.ExitCode}).");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (isWriteAction)
            {
                return new GpuCountersExecutionResult(
                    GpuCountersOutcome.Unknown,
                    "unknown",
                    DiagnosticId: "EXT-CANCEL-MIDOP",
                    Message: "Extension operation was interrupted before returning a final status.");
            }
            throw;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            TryKill(process);
            return new GpuCountersExecutionResult(
                isWriteAction ? GpuCountersOutcome.Unknown : GpuCountersOutcome.Failed,
                "unknown",
                DiagnosticId: isWriteAction ? "EXT-IO-LOST" : "EXT-PROTO-ERR",
                Message: ex.Message);
        }
    }

    internal static GpuCountersExecutionResult ParseFinalEnvelope(JsonElement root, string expectedOperationId)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("protocolVersion", out var pv)
            || pv.ValueKind != JsonValueKind.Number
            || !pv.TryGetInt32(out int protocolVersion)
            || protocolVersion != ProtocolVersion)
        {
            return new GpuCountersExecutionResult(GpuCountersOutcome.Failed, "unknown",
                DiagnosticId: "EXT-PROTO-01", Message: "Incompatible extension protocol version.");
        }

        string opId = root.TryGetProperty("operationId", out var opProp) && opProp.ValueKind == JsonValueKind.String
            ? (opProp.GetString() ?? "")
            : "";
        if (!string.Equals(opId, expectedOperationId, StringComparison.Ordinal))
        {
            return new GpuCountersExecutionResult(GpuCountersOutcome.Unknown, "unknown",
                DiagnosticId: "EXT-OP-MISMATCH", Message: "Extension returned a mismatched operation identifier.");
        }

        string outcomeStr = root.TryGetProperty("outcome", out var oProp) && oProp.ValueKind == JsonValueKind.String
            ? (oProp.GetString() ?? "")
            : "";
        var outcome = outcomeStr.ToLowerInvariant() switch
        {
            "none" => GpuCountersOutcome.None,
            "completed" => GpuCountersOutcome.Completed,
            "skipped" => GpuCountersOutcome.Skipped,
            "failed" => GpuCountersOutcome.Failed,
            "unknown" => GpuCountersOutcome.Unknown,
            _ => GpuCountersOutcome.Failed
        };

        string auth = root.TryGetProperty("authorization", out var aProp) && aProp.ValueKind == JsonValueKind.String
            ? (aProp.GetString() ?? "unknown")
            : "unknown";
        int guestBuild = root.TryGetProperty("guestBuild", out var bProp) && bProp.ValueKind == JsonValueKind.Number && bProp.TryGetInt32(out int bVal)
            ? bVal
            : 0;
        string guestArch = root.TryGetProperty("guestArch", out var archProp) && archProp.ValueKind == JsonValueKind.String
            ? (archProp.GetString() ?? "")
            : "";
        bool installed = root.TryGetProperty("installed", out var instProp) && instProp.ValueKind == JsonValueKind.True;
        bool origBackedUp = root.TryGetProperty("originalBackedUp", out var bakProp) && bakProp.ValueKind == JsonValueKind.True;
        string? diag = root.TryGetProperty("diagnosticId", out var diagProp) && diagProp.ValueKind == JsonValueKind.String
            ? diagProp.GetString()
            : null;
        string? msg = root.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
            ? msgProp.GetString()
            : null;

        if (outcome == GpuCountersOutcome.Completed && !string.Equals(auth, "granted", StringComparison.OrdinalIgnoreCase))
        {
            return new GpuCountersExecutionResult(GpuCountersOutcome.Unknown, "unknown", guestBuild, guestArch,
                false, origBackedUp, "EXT-AUTH-MISMATCH", "Extension reported completion without granted authorization.");
        }

        return new GpuCountersExecutionResult(outcome, auth, guestBuild, guestArch, installed, origBackedUp, diag, msg);
    }

    internal static string BuildRequestJson(GpuCountersRequest request)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("protocolVersion", ProtocolVersion);
            writer.WriteString("action", request.Action);
            writer.WriteString("operationId", request.OperationId);
            writer.WriteString("vmId", request.VmId.ToString("D"));
            if (request.GuestVolumeRoot is null) writer.WriteNull("guestVolumeRoot");
            else writer.WriteString("guestVolumeRoot", request.GuestVolumeRoot);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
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
}

// ExHyperV retains sole ownership of mounting, locking, and dismounting the guest disk.
// Within that mounted lease, Core hands the verified guest volume root to the trusted gpu-counters
// extension, waits for its self-contained execution and status report, and then finishes cleanup.
internal sealed class GpuCountersExtensionCoordinator(
    ExtensionSlotDiscovery? discovery = null,
    IGpuCountersExtensionTransport? transport = null)
{
    private readonly ExtensionSlotDiscovery discovery = discovery ?? new ExtensionSlotDiscovery();
    private readonly IGpuCountersExtensionTransport transport = transport ?? new ProcessGpuCountersExtensionTransport();

    internal async Task<GpuCountersExecutionResult> ExecuteWindowsDriverStepAsync(
        GuestVolumeFiles volume,
        GpuCountersRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(request);

        var slots = discovery.Discover();
        var matching = slots.Where(s => string.Equals(s.SlotId, ExtensionFeatures.GpuCountersSlot, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 0)
            return new GpuCountersExecutionResult(GpuCountersOutcome.None, "none");

        if (matching.Length > 1)
            return new GpuCountersExecutionResult(GpuCountersOutcome.Blocked, "unknown",
                DiagnosticId: ExtensionSlotDiscovery.ConflictDiagnostic,
                Message: "Multiple providers registered for gpu-counters slot.");

        var slot = matching[0];
        if (slot.Status != ExtensionSlotStatus.Valid || slot.DirectoryFile is not { } directoryFile)
        {
            return new GpuCountersExecutionResult(GpuCountersOutcome.Blocked, "unknown",
                DiagnosticId: slot.DiagnosticId ?? ExtensionSlotDiscovery.InvalidDiagnostic,
                Message: "Registered gpu-counters provider is invalid or conflicted.");
        }

        var boundRequest = request with { GuestVolumeRoot = volume.Root };
        try
        {
            return await transport.RunSessionAsync(directoryFile, boundRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            return new GpuCountersExecutionResult(GpuCountersOutcome.Blocked, "unknown",
                DiagnosticId: "EXT-TRUST-02",
                Message: "Registered gpu-counters provider failed trust verification.");
        }
    }
}
