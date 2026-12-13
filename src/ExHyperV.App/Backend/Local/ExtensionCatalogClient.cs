using System.Net.Http;
using System.Text.Json;
using ExHyperV.Extensions;

namespace ExHyperV.App.Backend.Local;

// A public, anonymous feed. Never send the local inventory, server credentials or VM identity.
internal sealed class ExtensionCatalogClient(HttpClient client, string source, string[] origins)
{
    private const int MaxBytes = 256 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = MaxBytes
    };

    internal static async Task<ExtensionOffers> ReadAsync(bool english, CancellationToken token)
    {
        try
        {
            using var stream = typeof(ExtensionCatalogClient).Assembly.GetManifestResourceStream("ExHyperV.Extensions.Catalog.json")!;
            using var config = JsonDocument.Parse(stream);
            string url = config.RootElement.GetProperty("catalogUrl").GetString() ?? "";
            if (url.Length == 0) return new(CatalogState.Disabled, []);
            string[] allowed = config.RootElement.GetProperty("productOrigins").EnumerateArray()
                .Select(value => value.GetString()!).ToArray();
            return await new ExtensionCatalogClient(Http, url, allowed).FetchAsync(english, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new(CatalogState.Failed, []); }
    }

    private static Uri? Official(string? value, string[] allowed)
    {
        if (value is not { Length: > 0 and <= 2048 } || value.Any(char.IsWhiteSpace) || value.Contains('\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || !allowed.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase))
            return null;
        return uri;
    }

    internal static ExtensionOffer[] Parse(JsonElement feed, bool english, string[] allowed)
    {
        var modules = feed.GetProperty("modules");
        if (modules.GetArrayLength() > 128) throw new InvalidDataException();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<ExtensionOffer>();
        foreach (var item in modules.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? Field(string key, int limit)
            {
                if (!item.TryGetProperty(key, out var node) || node.ValueKind != JsonValueKind.String) return null;
                string? value = node.GetString();
                if (string.IsNullOrWhiteSpace(value) || value.Length > limit ||
                    value.Any(c => char.IsControl(c) || c is '<' or '>' or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
                    return null;
                return value;
            }
            string? slot = Field("slotId", 64);
            if (slot == null || !ExtensionSlotDiscovery.IsValidSlotId(slot) ||
                Field("name", 96) is not { } name || Field("description", 320) is not { } description ||
                Field("version", 48) is not { } version || Official(Field("pageUrl", 2048), allowed) is not { } page ||
                !seen.Add(slot)) continue;
            if (english)
            {
                name = Field("nameEn", 96) ?? name;
                description = Field("descriptionEn", 320) ?? description;
            }
            string icon = Field("icon", 16) switch
            {
                "display" => "display", "network" => "network", "backup" => "backup", _ => "extension"
            };
            items.Add(new(slot.ToLowerInvariant(), name, description, version, icon, page));
        }
        if (modules.GetArrayLength() > 0 && items.Count == 0) throw new InvalidDataException();
        return items.ToArray();
    }

    private ExtensionOffer[] Decode(byte[] data, bool english)
    {
        if (data.Length > MaxBytes) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(data);
        return Parse(doc.RootElement, english, origins);
    }

    internal async Task<ExtensionOffers> FetchAsync(bool english, CancellationToken token)
    {
        if (string.IsNullOrEmpty(source)) return new(CatalogState.Disabled, []);
        if (Official(source, origins) is not { } url) return new(CatalogState.Failed, []);
        token.ThrowIfCancellationRequested();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            byte[] data = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            return new(CatalogState.Ready, Decode(data, english));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new(CatalogState.Failed, []); }
    }
}
