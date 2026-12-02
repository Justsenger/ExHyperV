using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Mcp.Localization;
using Microsoft.AspNetCore.Http;

namespace ExHyperV.Mcp.Hosting;

internal static class HttpAccess
{
    public static async Task InvokeAsync(HttpContext context, RequestDelegate next, McpLaunchOptions options)
    {
        var previousCulture = CultureInfo.CurrentUICulture;
        if (options.Language == "auto"
            && context.Request.Headers.TryGetValue("Accept-Language", out var acceptLang)
            && L.TryResolveAcceptLanguage(acceptLang.ToString()) is { } requestCulture)
        {
            CultureInfo.CurrentUICulture = requestCulture;
        }

        try
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            var request = context.Request;
            string host = request.Host.Host.Trim('[', ']');
            bool localhost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
            bool isIp = IPAddress.TryParse(host, out var ip);
            // Restrict Host independently of the socket binding to reject DNS rebinding.
            bool allowedHost = options.LoopbackOnly
                ? localhost || isIp && IPAddress.IsLoopback(ip!)
                : options.Url!.DnsSafeHost is "0.0.0.0" or "::" ? localhost || isIp
                : isIp && IPAddress.TryParse(options.Url.DnsSafeHost, out var listenIp) ? ip!.Equals(listenIp)
                : string.Equals(host, options.Url.DnsSafeHost, StringComparison.OrdinalIgnoreCase);
            if (!allowedHost)
            {
                await Reject(context, StatusCodes.Status403Forbidden, L.Get("Http_HostMismatch"));
                return;
            }

            if (request.Headers.TryGetValue("Origin", out var origins))
            {
                if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out var origin)
                    || origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0
                    || !Uri.TryCreate($"{request.Scheme}://{request.Host}", UriKind.Absolute, out var endpoint)
                    || !string.Equals(origin.GetLeftPart(UriPartial.Authority), endpoint.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                {
                    await Reject(context, StatusCodes.Status403Forbidden, L.Get("Http_OriginMismatch"));
                    return;
                }
            }
            else if (request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSites)
                && (fetchSites.Count != 1 || fetchSites[0] is not ("same-origin" or "none")))
            {
                await Reject(context, StatusCodes.Status403Forbidden, L.Get("Http_OriginMismatch"));
                return;
            }

            if (options.TokenHash is { } expected)
            {
                bool valid = AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
                    && header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                    && header.Parameter is { Length: >= 32 and <= 512 } token
                    && CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
                if (!valid)
                {
                    context.Response.Headers.WWWAuthenticate = "Bearer realm=\"ExHyperV.Mcp\"";
                    await Reject(context, StatusCodes.Status401Unauthorized, L.Get("Http_BearerRequired"));
                    return;
                }
            }
            else if (context.Connection.RemoteIpAddress is not { } remote
                || !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote))
            {
                await Reject(context, StatusCodes.Status403Forbidden, L.Get("Http_LoopbackOnly"));
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    private static Task Reject(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(new { error = message }, context.RequestAborted);
    }
}
