using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Mcp.Localization;
using Microsoft.AspNetCore.Http;

namespace ExHyperV.Mcp.Hosting;

internal static class HttpAccess
{
    private const int AuthFailureLimitPerWindow = 20;
    private const int AuthFailureWindowSeconds = 60;
    private const int MaxTrackedClientBuckets = 1024;

    private static readonly StoreJsonContext ErrorJson = new(new JsonSerializerOptions()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    private sealed class FailureBucket
    {
        public readonly object Gate = new();
        public readonly Queue<long> TimestampsMs = new();
        public long LastSeenMs;
    }

    private static readonly ConcurrentDictionary<string, FailureBucket> AuthFailureBuckets = new(StringComparer.Ordinal);

    internal static void ResetRateLimitsForTests() => AuthFailureBuckets.Clear();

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
            ApplySecurityHeaders(context.Response);

            var request = context.Request;
            if (request.Path.HasValue && !request.Path.Equals("/mcp", StringComparison.Ordinal))
            {
                await Reject(context, StatusCodes.Status404NotFound, L.Get("Http_NotFound"));
                return;
            }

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

            if (request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSites)
                && (fetchSites.Count != 1 || fetchSites[0] is not ("same-origin" or "none")))
            {
                await Reject(context, StatusCodes.Status403Forbidden, L.Get("Http_OriginMismatch"));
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

            if (options.TokenHash is { } expected)
            {
                string clientKey = NormalizeClientKey(context.Connection.RemoteIpAddress);
                if (IsRateLimited(clientKey))
                {
                    context.Response.Headers.RetryAfter = AuthFailureWindowSeconds.ToString(CultureInfo.InvariantCulture);
                    await Reject(context, StatusCodes.Status429TooManyRequests, L.Get("Http_TooManyAuthFailures"));
                    return;
                }

                bool valid = request.Headers.Authorization.Count == 1
                    && AuthenticationHeaderValue.TryParse(request.Headers.Authorization[0], out var header)
                    && header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                    && header.Parameter is { Length: >= 32 and <= 512 } token
                    && CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
                if (!valid)
                {
                    RecordAuthFailure(clientKey);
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

            await next(context);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    private static void ApplySecurityHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.XFrameOptions = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
    }

    internal static string NormalizeClientKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (normalized.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(normalized))
        {
            Span<byte> bytes = stackalloc byte[16];
            normalized.TryWriteBytes(bytes, out _);
            return Convert.ToHexString(bytes[..8]);
        }
        return normalized.ToString();
    }

    private static bool IsRateLimited(string clientKey) =>
        AuthFailureBuckets.TryGetValue(clientKey, out var bucket)
        && IsBucketLocked(bucket, Environment.TickCount64 - AuthFailureWindowSeconds * 1000L);

    private static bool IsBucketLocked(FailureBucket bucket, long cutoff)
    {
        lock (bucket.Gate)
        {
            PruneExpiredFailuresLocked(bucket, cutoff);
            return bucket.TimestampsMs.Count >= AuthFailureLimitPerWindow;
        }
    }

    private static void PruneExpiredFailuresLocked(FailureBucket bucket, long cutoff)
    {
        while (bucket.TimestampsMs.Count > 0 && bucket.TimestampsMs.Peek() < cutoff)
            bucket.TimestampsMs.Dequeue();
    }

    private static void RecordAuthFailure(string clientKey)
    {
        long now = Environment.TickCount64;
        long cutoff = now - AuthFailureWindowSeconds * 1000L;
        if (!AuthFailureBuckets.TryGetValue(clientKey, out var bucket))
        {
            lock (AuthFailureBuckets)
            {
                if (!AuthFailureBuckets.TryGetValue(clientKey, out bucket))
                {
                    if (AuthFailureBuckets.Count >= MaxTrackedClientBuckets)
                    {
                        string? victimKey = AuthFailureBuckets
                            .Where(pair => !IsBucketLocked(pair.Value, cutoff))
                            .OrderBy(pair => Volatile.Read(ref pair.Value.LastSeenMs))
                            .Select(pair => pair.Key)
                            .FirstOrDefault()
                            ?? AuthFailureBuckets.MinBy(pair => Volatile.Read(ref pair.Value.LastSeenMs)).Key;
                        if (victimKey is not null)
                            AuthFailureBuckets.TryRemove(victimKey, out _);
                    }
                    bucket = new FailureBucket { LastSeenMs = now };
                    AuthFailureBuckets[clientKey] = bucket;
                }
            }
        }
        lock (bucket.Gate)
        {
            bucket.LastSeenMs = now;
            PruneExpiredFailuresLocked(bucket, cutoff);
            bucket.TimestampsMs.Enqueue(now);
        }
    }

    private static Task Reject(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        ApplySecurityHeaders(context.Response);
        return context.Response.WriteAsJsonAsync(new AccessError(message), ErrorJson.AccessError, cancellationToken: context.RequestAborted);
    }
}
