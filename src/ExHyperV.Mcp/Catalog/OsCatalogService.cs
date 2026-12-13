using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExHyperV.Mcp.Localization;

namespace ExHyperV.Mcp.Catalog;

public sealed class OsCatalogService : IDisposable
{
    public const string DefaultBaseUrl = "https://exhyperv.com";
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(30);
    private static readonly CatalogJsonContext Json = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly Uri baseUri;
    private readonly TimeSpan cacheTtl;
    private readonly SemaphoreSlim indexGate = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> categoryGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CacheEntry<OsCatalogCategoryPayload>> categoryCache = new(StringComparer.OrdinalIgnoreCase);
    private CacheEntry<OsCatalogIndexPayload>? indexCache;

    public OsCatalogService(HttpClient? httpClient = null, Uri? baseUri = null, TimeSpan? cacheTtl = null)
    {
        this.baseUri = ResolveBaseUri(baseUri);
        this.cacheTtl = cacheTtl ?? DefaultCacheTtl;

        if (httpClient is not null)
        {
            this.httpClient = httpClient;
            ownsHttpClient = false;
        }
        else
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                UseProxy = true
            };
            this.httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            this.httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ExHyperV.Mcp", "1.0"));
            this.httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            ownsHttpClient = true;
        }
    }

    public async Task<object> SearchAsync(
        string? query = null,
        string? category = null,
        string? architecture = null,
        int offset = 0,
        int limit = 20,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new ArgumentException(L.Get("OsCatalog_OffsetLimit100"));

        OsCatalogIndexPayload index = await GetIndexAsync(refresh, cancellationToken);
        string? normalizedCategory = NormalizeCategoryFilter(index, category);
        string? normalizedArch = NormalizeArchitecture(architecture);
        string trimmedQuery = query?.Trim() ?? string.Empty;

        var aliasTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (trimmedQuery.Length > 0 && index.Aliases is { Count: > 0 })
        {
            foreach (var alias in index.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias.Id)
                    && !string.IsNullOrWhiteSpace(alias.BaseVersionId)
                    && alias.Id.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
                {
                    aliasTargets.TryAdd(alias.BaseVersionId, alias.Id);
                }
            }
        }

        string[] queryTokens = trimmedQuery.Length > 0
            ? trimmedQuery.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

        var scored = new List<(OsCatalogIndexVersion Version, int Score, string? MatchedAlias)>();
        foreach (var version in index.Versions)
        {
            if (normalizedCategory is not null
                && !string.Equals(version.CategoryId, normalizedCategory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (normalizedArch is not null && !MatchesArchitecture(version, normalizedArch))
                continue;

            aliasTargets.TryGetValue(version.Id, out string? matchedAlias);
            if (queryTokens.Length > 0)
            {
                int score = ScoreVersion(version, trimmedQuery, queryTokens, matchedAlias);
                if (score <= 0)
                    continue;
                scored.Add((version, score, matchedAlias));
            }
            else
            {
                scored.Add((version, 0, null));
            }
        }

        IEnumerable<(OsCatalogIndexVersion Version, int Score, string? MatchedAlias)> ordered = queryTokens.Length > 0
            ? scored.OrderByDescending(item => item.Score).ThenBy(item => item.Version.Name, StringComparer.OrdinalIgnoreCase)
            : scored;

        var materialised = ordered.ToArray();
        var page = materialised.Skip(offset).Take(limit).Select(item => new
        {
            id = item.Version.Id,
            name = item.Version.Name,
            categoryId = item.Version.CategoryId,
            group = item.Version.Group,
            architectures = item.Version.Architectures,
            defaultArchitecture = item.Version.DefaultArchitecture,
            releaseVersion = item.Version.ReleaseVersion,
            buildNumber = item.Version.BuildNumber,
            releaseDate = item.Version.ReleaseDate,
            hyperv = item.Version.Hyperv,
            summary = item.Version.Summary,
            matchedAlias = item.MatchedAlias,
            pageUrl = BuildAbsoluteUrl(item.Version.PagePath)
        }).ToArray();

        bool includeCategories = string.IsNullOrWhiteSpace(trimmedQuery) && string.IsNullOrWhiteSpace(category) && offset == 0;
        return new
        {
            source = baseUri.GetLeftPart(UriPartial.Authority),
            checkedOn = index.CheckedOn,
            totalCategories = index.TotalCategories,
            totalVersions = index.TotalVersions,
            matched = materialised.Length,
            offset,
            limit,
            categories = includeCategories
                ? index.Categories.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    versionCount = c.VersionCount
                }).ToArray()
                : null,
            versions = page
        };
    }

    public async Task<object> GetVersionAsync(
        string id,
        string? architecture = null,
        string? language = null,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException(L.Get("OsCatalog_IdRequired"));

        string lookup = id.Trim();
        OsCatalogIndexPayload index = await GetIndexAsync(refresh, cancellationToken);

        OsCatalogIndexVersion? indexEntry = index.Versions.FirstOrDefault(v =>
            string.Equals(v.Id, lookup, StringComparison.OrdinalIgnoreCase));
        string? matchedAlias = null;
        string? aliasArchitecture = null;

        if (indexEntry is null && index.Aliases is { Count: > 0 })
        {
            var alias = index.Aliases.FirstOrDefault(a =>
                string.Equals(a.Id, lookup, StringComparison.OrdinalIgnoreCase));
            if (alias is not null)
            {
                matchedAlias = alias.Id;
                aliasArchitecture = alias.Architecture;
                indexEntry = index.Versions.FirstOrDefault(v =>
                    string.Equals(v.Id, alias.BaseVersionId, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (indexEntry is null)
        {
            string[] suggestions = FindSuggestions(index, lookup);
            throw new ArgumentException(suggestions.Length > 0
                ? L.Format("OsCatalog_NotFoundWithSuggestions", lookup, string.Join(", ", suggestions))
                : L.Format("OsCatalog_NotFound", lookup));
        }

        OsCatalogCategoryPayload categoryPayload = await GetCategoryAsync(indexEntry.CategoryId, refresh, cancellationToken);
        JsonElement row = categoryPayload.Versions.FirstOrDefault(v => v.ValueKind == JsonValueKind.Object
            && v.TryGetProperty("id", out var rowId) && rowId.ValueKind == JsonValueKind.String
            && string.Equals(rowId.GetString(), indexEntry.Id, StringComparison.OrdinalIgnoreCase));
        OsCatalogVersionDetail detail;
        try
        {
            if (row.ValueKind == JsonValueKind.Undefined) throw new JsonException("$.versions[].id");
            detail = row.Deserialize(Json.OsCatalogVersionDetail)!;
            if (detail.Panels is not { Count: > 0 }) throw new JsonException("$.panels");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(L.Format("OsCatalog_InvalidVersion", indexEntry.CategoryId, indexEntry.Id,
                error.Path ?? error.Message), error);
        }

        string requestedArch = NormalizeArchitecture(architecture)
            ?? NormalizeArchitecture(aliasArchitecture)
            ?? detail.DefaultArchitecture
            ?? detail.Panels.Keys.FirstOrDefault()
            ?? "default";

        string? matchedArchKey = detail.Panels.Keys.FirstOrDefault(k =>
            string.Equals(k, requestedArch, StringComparison.OrdinalIgnoreCase));

        if (matchedArchKey is null)
        {
            string available = string.Join(", ", detail.Panels.Keys);
            throw new ArgumentException(L.Format("OsCatalog_ArchNotFound", detail.Id, architecture ?? requestedArch, available));
        }

        OsCatalogPanel panel = detail.Panels[matchedArchKey];
        string? normalizedLanguage = NormalizeLanguage(language);
        var projectedSources = panel.Sources.Select(source => ProjectSource(source, normalizedLanguage)).ToArray();

        return new
        {
            id = detail.Id,
            name = detail.Name,
            categoryId = categoryPayload.Category.Id,
            categoryName = categoryPayload.Category.Name,
            group = detail.Group,
            matchedAlias,
            architecture = matchedArchKey,
            availableArchitectures = detail.Panels.Keys.ToArray(),
            defaultArchitecture = detail.DefaultArchitecture,
            releaseVersion = detail.ReleaseVersion,
            buildNumber = detail.BuildNumber,
            releaseDate = detail.ReleaseDate,
            summary = detail.Summary,
            checkedOn = categoryPayload.CheckedOn,
            pageUrl = BuildAbsoluteUrl(detail.PagePath),
            hyperv = panel.Hyperv,
            preview = panel.Preview is null
                ? null
                : new
                {
                    imageUrl = BuildAbsoluteUrl(panel.Preview.Image),
                    width = panel.Preview.Width,
                    height = panel.Preview.Height
                },
            languageFilter = normalizedLanguage,
            sourceCount = projectedSources.Length,
            sources = projectedSources
        };
    }

    private async Task<OsCatalogIndexPayload> GetIndexAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (!refresh && indexCache is { } cached && DateTimeOffset.UtcNow - cached.FetchedAt < cacheTtl)
            return cached.Value;

        await indexGate.WaitAsync(cancellationToken);
        try
        {
            if (!refresh && indexCache is { } secondCheck && DateTimeOffset.UtcNow - secondCheck.FetchedAt < cacheTtl)
                return secondCheck.Value;

            var payload = await FetchJsonAsync("/api/os/index.json", Json.OsCatalogIndexPayload, cancellationToken);
            ValidateSchema(payload.SchemaVersion, "/api/os/index.json");
            indexCache = new CacheEntry<OsCatalogIndexPayload>(payload, DateTimeOffset.UtcNow);
            return payload;
        }
        finally
        {
            indexGate.Release();
        }
    }

    private async Task<OsCatalogCategoryPayload> GetCategoryAsync(string categoryId, bool refresh, CancellationToken cancellationToken)
    {
        if (!refresh && categoryCache.TryGetValue(categoryId, out var cached) && DateTimeOffset.UtcNow - cached.FetchedAt < cacheTtl)
            return cached.Value;

        var gate = categoryGates.GetOrAdd(categoryId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!refresh && categoryCache.TryGetValue(categoryId, out var secondCheck) && DateTimeOffset.UtcNow - secondCheck.FetchedAt < cacheTtl)
                return secondCheck.Value;

            var payload = await FetchJsonAsync($"/api/os/{Uri.EscapeDataString(categoryId)}.json", Json.OsCatalogCategoryPayload, cancellationToken);
            ValidateSchema(payload.SchemaVersion, categoryId);
            categoryCache[categoryId] = new CacheEntry<OsCatalogCategoryPayload>(payload, DateTimeOffset.UtcNow);
            return payload;
        }
        finally
        {
            gate.Release();
        }
    }

    private static void ValidateSchema(int version, string source)
    {
        if (version != 1) throw new InvalidDataException(L.Format("OsCatalog_UnsupportedSchema", version, source));
    }

    private async Task<T> FetchJsonAsync<T>(string relativePath, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        var requestUri = new Uri(baseUri, relativePath);
        try
        {
            using var response = await httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(L.Format("OsCatalog_FetchFailed", requestUri.AbsoluteUri, $"HTTP {(int)response.StatusCode}"));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            T? parsed = await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken);
            return parsed ?? throw new InvalidOperationException(L.Format("OsCatalog_FetchFailed", requestUri.AbsoluteUri, "Empty JSON payload"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(L.Format("OsCatalog_FetchFailed", requestUri.AbsoluteUri, ex.Message), ex);
        }
    }

    private static Uri ResolveBaseUri(Uri? explicitBaseUri)
    {
        if (explicitBaseUri is not null)
            return explicitBaseUri;

        string? envUrl = Environment.GetEnvironmentVariable("EXHYPERV_OS_CATALOG_BASE_URL");
        if (!string.IsNullOrWhiteSpace(envUrl)
            && Uri.TryCreate(envUrl.Trim(), UriKind.Absolute, out var parsed)
            && parsed.Scheme is ("http" or "https"))
        {
            return parsed;
        }

        return new Uri(DefaultBaseUrl, UriKind.Absolute);
    }

    private string? BuildAbsoluteUrl(string? pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl))
            return null;
        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var absolute))
            return absolute.AbsoluteUri;
        return new Uri(baseUri, pathOrUrl).AbsoluteUri;
    }

    private static string? NormalizeCategoryFilter(OsCatalogIndexPayload index, string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return null;

        string trimmed = category.Trim();
        var matched = index.Categories.FirstOrDefault(c =>
            string.Equals(c.Id, trimmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Icon, trimmed, StringComparison.OrdinalIgnoreCase));
        return matched?.Id ?? trimmed;
    }

    internal static string? NormalizeArchitecture(string? architecture)
    {
        if (string.IsNullOrWhiteSpace(architecture))
            return null;

        return architecture.Trim().ToLowerInvariant() switch
        {
            "amd64" or "x86_64" or "x86-64" or "x64" => "x64",
            "aarch64" or "arm64" => "arm64",
            "i386" or "i486" or "i586" or "i686" or "ia32" or "x86" => "x86",
            "arm" or "arm32" or "armv7" or "armhf" => "arm",
            var other => other
        };
    }

    private static string? NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return null;

        return language.Trim().Replace('_', '-');
    }

    private static bool MatchesArchitecture(OsCatalogIndexVersion version, string normalizedArch)
    {
        if (version.Architectures.Any(a => string.Equals(NormalizeArchitecture(a), normalizedArch, StringComparison.OrdinalIgnoreCase)))
            return true;
        return string.Equals(NormalizeArchitecture(version.DefaultArchitecture), normalizedArch, StringComparison.OrdinalIgnoreCase);
    }

    private static int ScoreVersion(OsCatalogIndexVersion version, string fullQuery, string[] tokens, string? matchedAlias)
    {
        if (string.Equals(version.Id, fullQuery, StringComparison.OrdinalIgnoreCase)
            || string.Equals(matchedAlias, fullQuery, StringComparison.OrdinalIgnoreCase))
            return 1000;

        if (string.Equals(version.Name, fullQuery, StringComparison.OrdinalIgnoreCase))
            return 900;

        string searchable = $"{version.Id} {version.Name} {version.CategoryId} {version.Group} {version.ReleaseVersion} {version.BuildNumber} {version.Summary} {matchedAlias}";
        foreach (string token in tokens)
        {
            if (!searchable.Contains(token, StringComparison.OrdinalIgnoreCase))
                return 0;
        }

        int score = 100;
        if (version.Id.StartsWith(fullQuery, StringComparison.OrdinalIgnoreCase)) score += 300;
        else if (version.Id.Contains(fullQuery, StringComparison.OrdinalIgnoreCase)) score += 200;

        if (version.Name.StartsWith(fullQuery, StringComparison.OrdinalIgnoreCase)) score += 250;
        else if (version.Name.Contains(fullQuery, StringComparison.OrdinalIgnoreCase)) score += 150;

        if (matchedAlias is not null) score += 180;
        if (string.Equals(version.CategoryId, fullQuery, StringComparison.OrdinalIgnoreCase)) score += 120;
        return score;
    }

    private static string[] FindSuggestions(OsCatalogIndexPayload index, string lookup)
    {
        string[] tokens = lookup.Split(['-', '_', ' ', '.'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return [];

        return index.Versions
            .Select(v => new
            {
                v.Id,
                Hits = tokens.Count(t =>
                    v.Id.Contains(t, StringComparison.OrdinalIgnoreCase)
                    || v.Name.Contains(t, StringComparison.OrdinalIgnoreCase))
            })
            .Where(x => x.Hits > 0)
            .OrderByDescending(x => x.Hits)
            .ThenBy(x => x.Id.Length)
            .Take(5)
            .Select(x => x.Id)
            .ToArray();
    }

    private static object ProjectSource(OsCatalogSource source, string? languageFilter)
    {
        OsCatalogSourceVariant? selectedVariant = null;
        if (!string.IsNullOrWhiteSpace(languageFilter) && source.Variants is { Count: > 0 })
        {
            selectedVariant = source.Variants.FirstOrDefault(v =>
                string.Equals(v.Language, languageFilter, StringComparison.OrdinalIgnoreCase))
                ?? source.Variants.FirstOrDefault(v =>
                    !string.IsNullOrWhiteSpace(v.Language)
                    && (v.Language.StartsWith(languageFilter, StringComparison.OrdinalIgnoreCase)
                        || languageFilter.StartsWith(v.Language, StringComparison.OrdinalIgnoreCase)));
        }

        return new
        {
            provider = source.Provider,
            label = source.Label,
            href = selectedVariant?.Href ?? source.Href,
            url = selectedVariant?.Url ?? source.Url,
            directUrl = selectedVariant?.DirectUrl ?? source.DirectUrl,
            sourcePageUrl = source.SourcePageUrl,
            kind = selectedVariant?.Kind ?? source.Kind,
            match = selectedVariant?.Match ?? source.Match,
            language = selectedVariant?.Language ?? source.Language,
            originProvider = selectedVariant?.OriginProvider ?? source.OriginProvider,
            mediaFormat = selectedVariant?.MediaFormat ?? source.MediaFormat,
            mediaRole = selectedVariant?.MediaRole ?? source.MediaRole,
            authRequired = selectedVariant?.AuthRequired ?? source.AuthRequired,
            variantSlot = source.VariantSlot,
            variantLabel = ResolveVariantLabel(source.VariantLabel),
            fileName = selectedVariant?.FileName ?? source.FileName,
            sha256 = selectedVariant?.Sha256 ?? source.Sha256,
            verification = selectedVariant?.Verification ?? source.Verification,
            availableLanguages = source.Variants is { Count: > 0 }
                ? source.Variants.Select(v => v.Language).Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : null
        };
    }

    private static string? ResolveVariantLabel(JsonElement? value)
    {
        if (value is not { } label) return null;
        if (label.ValueKind == JsonValueKind.String) return label.GetString();
        if (label.ValueKind != JsonValueKind.Object) return null;

        string preferred = L.CurrentLanguageCode;
        string fallback = preferred == "en" ? "zh-CN" : "en";
        foreach (string key in new[] { preferred, fallback })
        {
            if (label.TryGetProperty(key, out var text) && text.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(text.GetString()))
                return text.GetString();
        }
        return null;
    }

    public void Dispose()
    {
        if (ownsHttpClient)
            httpClient.Dispose();
        indexGate.Dispose();
        foreach (var gate in categoryGates.Values)
            gate.Dispose();
    }

    private sealed record CacheEntry<T>(T Value, DateTimeOffset FetchedAt);
}

public sealed class OsCatalogIndexPayload
{
    public int SchemaVersion { get; set; }
    public string? CheckedOn { get; set; }
    public int TotalCategories { get; set; }
    public int TotalVersions { get; set; }
    public int TotalRoutes { get; set; }
    public List<OsCatalogCategorySummary> Categories { get; set; } = [];
    public List<OsCatalogIndexVersion> Versions { get; set; } = [];
    public List<OsCatalogAlias> Aliases { get; set; } = [];
}

public sealed class OsCatalogCategorySummary
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public int VersionCount { get; set; }
    public string? DetailPath { get; set; }
}

public sealed class OsCatalogIndexVersion
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CategoryId { get; set; } = string.Empty;
    public string? Group { get; set; }
    public string? GroupKey { get; set; }
    public List<string> Architectures { get; set; } = [];
    public string? DefaultArchitecture { get; set; }
    public OsCatalogHyperVDefaults? Hyperv { get; set; }
    public string? PagePath { get; set; }
    public string? ReleaseVersion { get; set; }
    public JsonElement? BuildNumber { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Summary { get; set; }
}

public sealed class OsCatalogAlias
{
    public string Id { get; set; } = string.Empty;
    public string BaseVersionId { get; set; } = string.Empty;
    public string? Architecture { get; set; }
    public string? Kind { get; set; }
}

public sealed class OsCatalogHyperVDefaults
{
    public int Generation { get; set; }
    public string? SecureBootTemplate { get; set; }
    public string? SecureBootTemplateId { get; set; }
    public int MinimumMemoryMiB { get; set; }
}

public sealed class OsCatalogCategoryPayload
{
    public int SchemaVersion { get; set; }
    public string? CheckedOn { get; set; }
    public OsCatalogCategorySummary Category { get; set; } = new();
    public List<JsonElement> Versions { get; set; } = [];
}

public sealed class OsCatalogVersionDetail
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Group { get; set; }
    public string? GroupKey { get; set; }
    public List<string> Architectures { get; set; } = [];
    public string? DefaultArchitecture { get; set; }
    public string? PagePath { get; set; }
    public string? ReleaseVersion { get; set; }
    public JsonElement? BuildNumber { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Summary { get; set; }
    public Dictionary<string, OsCatalogPanel> Panels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OsCatalogPanel
{
    public OsCatalogHyperVDefaults? Hyperv { get; set; }
    public OsCatalogPreview? Preview { get; set; }
    public List<OsCatalogSource> Sources { get; set; } = [];
}

public sealed class OsCatalogPreview
{
    public string? Image { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
}

public sealed class OsCatalogVerification
{
    public string? Status { get; set; }
    public string? CheckedOn { get; set; }
}

public sealed class OsCatalogSource
{
    public string Provider { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Href { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string? DirectUrl { get; set; }
    public string? SourcePageUrl { get; set; }
    public string? Kind { get; set; }
    public string? Match { get; set; }
    public string? Language { get; set; }
    public string? OriginProvider { get; set; }
    public string? MediaFormat { get; set; }
    public string? MediaRole { get; set; }
    public bool? AuthRequired { get; set; }
    public string? VariantSlot { get; set; }
    public JsonElement? VariantLabel { get; set; }
    public string? FileName { get; set; }
    public string? Sha256 { get; set; }
    public OsCatalogVerification? Verification { get; set; }
    public List<OsCatalogSourceVariant>? Variants { get; set; }
}

public sealed class OsCatalogSourceVariant
{
    public string Href { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string? DirectUrl { get; set; }
    public string? Language { get; set; }
    public string? OriginProvider { get; set; }
    public string? Kind { get; set; }
    public string? Match { get; set; }
    public string? MediaFormat { get; set; }
    public string? MediaRole { get; set; }
    public bool? AuthRequired { get; set; }
    public string? FileName { get; set; }
    public string? Sha256 { get; set; }
    public OsCatalogVerification? Verification { get; set; }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(OsCatalogIndexPayload))]
[System.Text.Json.Serialization.JsonSerializable(typeof(OsCatalogCategoryPayload))]
[System.Text.Json.Serialization.JsonSerializable(typeof(OsCatalogVersionDetail))]
internal partial class CatalogJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
