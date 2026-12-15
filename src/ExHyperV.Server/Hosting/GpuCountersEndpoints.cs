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

internal delegate Task<ApiResponse<GpuCountersExecutionResult>> GpuCountersOperationExecutor(
    Guid vmId,
    string? partitionId,
    string action,
    CancellationToken cancellationToken);

internal static class GpuCountersEndpoints
{
    private const int MaxPartitionIdLength = 64;

    internal sealed record GpuCountersPartitionRequest(string? PartitionId = null);

    internal static void Map(RouteGroupBuilder api, LaunchOptions options)
    {
        api.MapPost("/vms/{vmId:guid}/gpu/counters/apply", (Guid vmId, HttpContext context) =>
            ExecuteAsync(options, vmId, "apply", requireWrite: true, context));

        api.MapPost("/vms/{vmId:guid}/gpu/counters/remove", (Guid vmId, HttpContext context) =>
            ExecuteAsync(options, vmId, "remove", requireWrite: true, context));

        api.MapPost("/vms/{vmId:guid}/gpu/counters/inspect", (Guid vmId, HttpContext context) =>
            ExecuteAsync(options, vmId, "inspect", requireWrite: false, context));
    }

    private static void RequireAuthorized(HttpContext context, LaunchOptions options, bool requireWrite)
    {
        var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
        if (grant.Subject == "loopback" || grant.Scoped || !options.Toolsets.Contains("devices"))
            throw new UnauthorizedAccessException(L.Get("GpuQuota_AuthRequired"));
        if (requireWrite && options.ReadOnly)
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

    private static GpuCountersOperationExecutor ResolveExecutor(HttpContext context) =>
        context.RequestServices.GetService<GpuCountersOperationExecutor>() ??
        ((vmId, partitionId, action, token) =>
            new VmGpuService(new VmQueryService()).ExecuteStandaloneGpuCountersByPartitionIdAsync(
                vmId, partitionId, action: action, cancellationToken: token));

    private static object FormatResponse(ApiResponse<GpuCountersExecutionResult> resp) => new
    {
        success = resp.Success,
        errorKind = resp.Success ? null : resp.ErrorKind.ToString(),
        error = resp.Success ? null : DisplayText.Clean(resp.Error),
        result = resp.Data is { } data ? new
        {
            outcome = data.Outcome.ToString(),
            authorization = data.Authorization,
            guestBuild = data.GuestBuild,
            guestArch = data.GuestArch,
            installed = data.Installed,
            originalBackedUp = data.OriginalBackedUp,
            diagnosticId = data.DiagnosticId,
            message = data.Message
        } : null
    };

    private static async Task<object> ExecuteAsync(LaunchOptions options, Guid vmId, string action, bool requireWrite, HttpContext context)
    {
        RequireAuthorized(context, options, requireWrite);
        if (vmId == Guid.Empty)
            throw new ArgumentException(L.Get("GpuQuota_ValidVmIdRequired"));

        string? partitionId = null;
        if (context.Request.ContentLength is null or > 0)
        {
            using var reader = new StreamReader(context.Request.Body);
            string raw = await reader.ReadToEndAsync(context.RequestAborted);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                GpuCountersPartitionRequest? body;
                try
                {
                    body = JsonSerializer.Deserialize(raw, ServerWebJsonContext.Default.GpuCountersPartitionRequest);
                }
                catch (JsonException)
                {
                    throw new ArgumentException(L.Get("GpuQuota_InvalidBody"));
                }
                partitionId = ValidatePartitionId(body?.PartitionId);
            }
        }

        var resp = await ResolveExecutor(context)(vmId, partitionId, action, context.RequestAborted);
        return FormatResponse(resp);
    }
}
