using System.Text.Json;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Server.Api;
using ExHyperV.Server.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Server.Hosting;

internal delegate Task<ApiResponse<GpuQuotaExecutionResult>> GpuQuotaOperationExecutor(
    Guid vmId,
    string? partitionId,
    IReadOnlyList<GpuQuotaItem> quotas,
    string action,
    CancellationToken cancellationToken);

internal static class GpuQuotaEndpoints
{
    private const int MaxQuotaItems = 16;
    private const int MaxDeviceRefLength = 256;
    private const int MaxPartitionIdLength = 64;
    private static readonly HashSet<string> AllowedVendors = new(StringComparer.OrdinalIgnoreCase)
        { "", "nvidia", "amd", "intel", "qualcomm", "unknown" };

    internal sealed record GpuQuotaItemInput(
        string? DeviceRef = null,
        string? Vendor = null,
        int? ComputePercent = null,
        long? MemoryMiB = null,
        long? SharedMemoryMiB = null,
        int? MaxNvencSessions = null,
        string? UtilDisplayMode = null,
        int? MaxEncodeSessions = null,
        int? MaxDecodeSessions = null);

    internal sealed record ApplyGpuQuotaRequest(
        string? PartitionId = null,
        IReadOnlyList<GpuQuotaItemInput>? Quotas = null);

    internal sealed record RemoveGpuQuotaRequest(string? PartitionId = null);

    internal static void Map(RouteGroupBuilder api, LaunchOptions options)
    {
        api.MapPost("/vms/{vmId:guid}/gpu/quota/apply", (Guid vmId, HttpContext context) =>
            ApplyAsync(options, vmId, context));

        api.MapPost("/vms/{vmId:guid}/gpu/quota/remove", (Guid vmId, HttpContext context) =>
            RemoveAsync(options, vmId, context));
    }

    private static void RequireAuthorizedWrite(HttpContext context, LaunchOptions options)
    {
        var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
        if (grant.Subject == "loopback" || grant.Scoped || !options.Toolsets.Contains("devices"))
            throw new UnauthorizedAccessException(L.Get("GpuQuota_AuthRequired"));
        if (options.ReadOnly)
            throw new UnauthorizedAccessException(L.Get("GpuQuota_ReadOnlyBlocked"));
    }

    private static string? ValidatePartitionId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        if (trimmed.Length > MaxPartitionIdLength)
            throw new ArgumentException(L.Get("GpuQuota_InvalidPartitionId"));
        if (Guid.TryParse(trimmed, out var guid) && guid != Guid.Empty)
            return guid.ToString("D");
        if (int.TryParse(trimmed, out int num) && num > 0 && num <= 128)
            return num.ToString();
        throw new ArgumentException(L.Get("GpuQuota_InvalidPartitionId"));
    }

    private static IReadOnlyList<GpuQuotaItem> ValidateQuotas(IReadOnlyList<GpuQuotaItemInput>? inputs)
    {
        if (inputs == null || inputs.Count == 0 || inputs.Count > MaxQuotaItems)
            throw new ArgumentException(L.Get("GpuQuota_QuotasRequired"));

        var items = new List<GpuQuotaItem>(inputs.Count);
        foreach (var item in inputs)
        {
            if (item == null)
                throw new ArgumentException(L.Get("GpuQuota_InvalidBody"));

            string deviceRef = (item.DeviceRef ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(deviceRef) || deviceRef.Length > MaxDeviceRefLength || deviceRef.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new ArgumentException(L.Get("GpuQuota_InvalidDeviceRef"));

            string vendor = (item.Vendor ?? string.Empty).Trim().ToLowerInvariant();
            if (!AllowedVendors.Contains(vendor))
                throw new ArgumentException(L.Get("GpuQuota_InvalidVendor"));

            if (item.ComputePercent is < 1 or > 100)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));
            if (item.MemoryMiB is < 64 or > 1048576)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));
            if (item.SharedMemoryMiB is < 0 or > 1048576)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));
            if (item.MaxNvencSessions is < 0 or > 256)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));
            if (item.MaxEncodeSessions is < 1 or > 256)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));
            if (item.MaxDecodeSessions is < 1 or > 256)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));
            if (item.MaxEncodeSessions.HasValue && item.MaxNvencSessions.HasValue && item.MaxEncodeSessions.Value != item.MaxNvencSessions.Value)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));

            int? effectiveEncode = item.MaxEncodeSessions ?? item.MaxNvencSessions;

            if (item.ComputePercent == null && item.MemoryMiB == null &&
                item.SharedMemoryMiB == null && effectiveEncode == null && item.MaxDecodeSessions == null)
                throw new ArgumentException(L.Get("GpuQuota_InvalidLimit"));

            string? utilMode = null;
            if (!string.IsNullOrWhiteSpace(item.UtilDisplayMode))
            {
                utilMode = item.UtilDisplayMode.Trim().ToLowerInvariant();
                if (utilMode is not ("normalized" or "physical" or "relative" or "absolute"))
                    throw new ArgumentException(L.Get("GpuQuota_InvalidUtilDisplayMode"));
            }

            items.Add(new GpuQuotaItem(
                deviceRef,
                vendor,
                item.ComputePercent,
                item.MemoryMiB,
                item.SharedMemoryMiB,
                effectiveEncode,
                utilMode,
                effectiveEncode,
                item.MaxDecodeSessions));
        }

        return items;
    }

    private static GpuQuotaOperationExecutor ResolveExecutor(HttpContext context) =>
        context.RequestServices.GetService<GpuQuotaOperationExecutor>() ??
        ((vmId, partitionId, quotas, action, token) =>
            new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuQuotaByPartitionIdAsync(
                vmId, partitionId, quotas, action: action, cancellationToken: token));

    private static object FormatResponse(ApiResponse<GpuQuotaExecutionResult> resp) => new
    {
        success = resp.Success,
        errorKind = resp.Success ? null : resp.ErrorKind.ToString(),
        error = resp.Success ? null : DisplayText.Clean(resp.Error),
        result = resp.Data is { } data ? new
        {
            outcome = data.Outcome.ToString(),
            authorization = data.Authorization,
            previousQuotaDetected = data.PreviousQuotaDetected,
            deployedCount = data.DeployedCount,
            restoredCount = data.RestoredCount,
            verifiedSha256 = data.VerifiedSha256,
            diagnosticId = data.DiagnosticId,
            message = data.Message
        } : null
    };

    private static async Task<object> ApplyAsync(LaunchOptions options, Guid vmId, HttpContext context)
    {
        RequireAuthorizedWrite(context, options);
        if (vmId == Guid.Empty)
            throw new ArgumentException(L.Get("GpuQuota_ValidVmIdRequired"));

        ApplyGpuQuotaRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync(
                context.Request.Body, ServerWebJsonContext.Default.ApplyGpuQuotaRequest, context.RequestAborted);
        }
        catch (JsonException)
        {
            throw new ArgumentException(L.Get("GpuQuota_InvalidBody"));
        }

        if (body == null)
            throw new ArgumentException(L.Get("GpuQuota_InvalidBody"));

        string? partitionId = ValidatePartitionId(body.PartitionId);
        var quotas = ValidateQuotas(body.Quotas);
        var resp = await ResolveExecutor(context)(vmId, partitionId, quotas, "apply", context.RequestAborted);
        return FormatResponse(resp);
    }

    private static async Task<object> RemoveAsync(LaunchOptions options, Guid vmId, HttpContext context)
    {
        RequireAuthorizedWrite(context, options);
        if (vmId == Guid.Empty)
            throw new ArgumentException(L.Get("GpuQuota_ValidVmIdRequired"));

        string? partitionId = null;
        if (context.Request.ContentLength is null or > 0)
        {
            using var reader = new StreamReader(context.Request.Body);
            string raw = await reader.ReadToEndAsync(context.RequestAborted);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                RemoveGpuQuotaRequest? body;
                try
                {
                    body = JsonSerializer.Deserialize(raw, ServerWebJsonContext.Default.RemoveGpuQuotaRequest);
                }
                catch (JsonException)
                {
                    throw new ArgumentException(L.Get("GpuQuota_InvalidBody"));
                }
                partitionId = ValidatePartitionId(body?.PartitionId);
            }
        }

        var resp = await ResolveExecutor(context)(vmId, partitionId, [], "remove", context.RequestAborted);
        return FormatResponse(resp);
    }
}
