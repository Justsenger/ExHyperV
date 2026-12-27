using System.Net;
using System.Net.Http.Headers;
using ExHyperV.Server.Api;
using ExHyperV.Server.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace ExHyperV.Server.Hosting;

internal static class HttpAccess
{
    internal static bool SecureConsole(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        return context.Request.IsHttps || remote != null && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
    }

    internal static readonly object SessionKey = new();
    internal static async Task Invoke(HttpContext context, RequestDelegate next, LaunchOptions options, Authentication auth)
    {
        context.Response.Headers.CacheControl = "no-store";
        var request = context.Request;
        if (request.Path.StartsWithSegments("/api") || request.Path.StartsWithSegments("/ws"))
        {
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
        }
        string host = request.Host.Host.Trim('[', ']');
        bool localhost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        bool ipHost = IPAddress.TryParse(host, out var ip);
        bool allowed = options.LoopbackOnly ? localhost || ipHost && IPAddress.IsLoopback(ip!)
            : options.Url.DnsSafeHost is "::" or "0.0.0.0" ? localhost || ipHost : ipHost && ip!.Equals(IPAddress.Parse(options.Url.DnsSafeHost));
        if (!allowed) { await Error(context, 403, L.Get("Http_HostMismatch")); return; }
        var remote = context.Connection.RemoteIpAddress;
        if (!auth.Required && (remote == null || !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote)))
        { await Error(context, 403, L.Get("Http_LoopbackOnly")); return; }

        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers.Vary = "Origin";
        if (request.Headers.TryGetValue("Origin", out var origins))
        {
            if (origins.Count != 1 || !LaunchOptions.TryOrigin(origins[0], out var origin)
                || !LaunchOptions.TryOrigin($"{request.Scheme}://{request.Host}", out var endpoint)
                || origin != endpoint && !options.Origins.Contains(origin.GetLeftPart(UriPartial.Authority)))
            { await Error(context, 403, L.Get("Http_OriginNotAuthorized")); return; }
            headers.AccessControlAllowOrigin = origins[0];
            headers.AccessControlAllowMethods = "GET, POST, DELETE, OPTIONS";
            headers.AccessControlAllowHeaders = "Authorization, Content-Type";
            if (HttpMethods.IsOptions(request.Method))
            {
                if (request.Headers["Access-Control-Request-Private-Network"] == "true")
                    headers["Access-Control-Allow-Private-Network"] = "true";
                context.Response.StatusCode = 204;
                return;
            }
        }
        else if (request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSites)
            && (fetchSites.Count != 1 || fetchSites[0] is not ("same-origin" or "none")))
        {
            await Error(context, 403, L.Get("Http_CrossSiteNotAuthorized"));
            return;
        }
        bool ws = request.Path.StartsWithSegments("/ws");
        if (ws && request.Query.Keys.Any(key => key.Equals("token", StringComparison.OrdinalIgnoreCase)
            || key.Equals("access_token", StringComparison.OrdinalIgnoreCase) || key.Equals("rootToken", StringComparison.OrdinalIgnoreCase)))
        {
            headers.WWWAuthenticate = "Bearer";
            await Error(context, 401, L.Get("Http_QueryTicketOnly"));
            return;
        }
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() == null)
        {
            Guid? session = null;
            bool bearer = AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
                && header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) && auth.Authenticate(header.Parameter, out session);
            SocketAuthorization? grant = null;
            if (ws && request.Query.TryGetValue("ticket", out var ticket))
                grant = ticket.Count == 1 ? auth.ConsumeTicket(ticket[0]!) : null;
            else if (bearer || !auth.Required)
            {
                try { grant = auth.Principal(session, !bearer); } catch (InvalidCredentialException) { }
            }
            bool authorized = grant != null;
            if (!authorized)
            {
                headers.WWWAuthenticate = "Bearer";
                await Error(context, 401, L.Get("Http_BearerRequired"));
                return;
            }
            if (grant!.Scoped && (!request.Path.StartsWithSegments("/ws/v2/console")
                || !Guid.TryParse(request.RouteValues["vmId"]?.ToString(), out var vm) || vm != grant.VmId
                || (request.Query["backend"].FirstOrDefault() ?? "RdpBasic") != grant.BackendId))
            { await Error(context, 403, L.Get("Http_TicketConsoleMismatch")); return; }
            context.Items[SessionKey] = grant;
        }
        if (ws && !context.WebSockets.IsWebSocketRequest)
        {
            await Error(context, 400, L.Get("Http_WebSocketRequired"));
            return;
        }
        try
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<Endpoints.LoginEndpoint>() != null)
            {
                auth.CheckLoginLimit(remote!.ToString());
                const int limit = 4096;
                if (request.ContentLength > limit) throw new BadHttpRequestException(L.Get("Http_LoginBodyTooLarge"), 413);
                var size = context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>();
                size.MaxRequestBodySize = Math.Min(size.MaxRequestBodySize ?? limit, limit);
            }
            if (request.HasJsonContentType() && context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize is long maximum
                && request.ContentLength > maximum)
            {
                await Error(context, 413, L.Get("Socket_MessageTooLarge"));
                return;
            }
            await next(context);
            // Minimal API binding can set a status without throwing or writing a body.
            var response = context.Response;
            if (!response.HasStarted && response.StatusCode is >= 400 and < 500 && response.ContentLength is null or 0)
                await Error(context, response.StatusCode, ClientError(request, response.StatusCode));
        }
        catch (LoginLimitedException)
        {
            headers.RetryAfter = "60";
            await Error(context, 429, L.Get("Http_LoginRateLimited"));
        }
        catch (InvalidCredentialException) { await Error(context, 401, L.Get("Http_InvalidCredential")); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception error) when (!context.Response.HasStarted)
        {
            if (error is System.Reflection.TargetInvocationException { InnerException: { } inner }) error = inner;
            int status = error switch { BadHttpRequestException bad => bad.StatusCode, UnauthorizedAccessException => 403,
                ArgumentException or System.Text.Json.JsonException or FormatException or OverflowException or System.Reflection.TargetException => 400,
                KeyNotFoundException => 404, InvalidOperationException => 409, _ => 500 };
            string message = status == 500 ? L.Get("Http_InternalError") : DisplayText.Clean(error.Message);
            await Error(context, status, string.IsNullOrWhiteSpace(message) ? ClientError(request, status) : message);
        }
    }

    private static string ClientError(HttpRequest request, int status) => status switch
    {
        400 when request.HasJsonContentType() => L.Get("Browse_InvalidBody"),
        400 => ExHyperV.Properties.SR.Err_InvalidParameter,
        413 => L.Get("Socket_MessageTooLarge"),
        _ => L.Get("OpenApi_Resp_DefaultError")
    };

    private static Task Error(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentLength = null;
        return context.Response.WriteAsJsonAsync(new ErrorReply(message), ServerWebJsonContext.Default.ErrorReply, cancellationToken: context.RequestAborted);
    }
}
