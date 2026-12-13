using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Catalog;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Catalog;

[TestClass]
public sealed class OsCatalogToolsTests
{
    private const string SampleIndexJson = """
    {
      "schemaVersion": 1,
      "checkedOn": "2026-12-08",
      "totalCategories": 2,
      "totalVersions": 2,
      "totalRoutes": 3,
      "categories": [
        { "id": "windows", "name": "Windows", "icon": "windows", "versionCount": 1, "detailPath": "/api/os/windows.json" },
        { "id": "ubuntu", "name": "Ubuntu", "icon": "ubuntu", "versionCount": 1, "detailPath": "/api/os/ubuntu.json" }
      ],
      "versions": [
        {
          "id": "windows-11-24h2",
          "name": "Windows 11 24H2",
          "categoryId": "windows",
          "group": "Windows 11",
          "groupKey": "windows-11",
          "architectures": ["x64", "arm64"],
          "defaultArchitecture": "x64",
          "releaseVersion": "24H2",
          "buildNumber": "26100",
          "releaseDate": "2024-10-01",
          "hyperv": {
            "generation": 2,
            "secureBootTemplate": "MicrosoftWindows",
            "secureBootTemplateId": "1734c6e8-3154-4dda-ba5f-a874cc483422",
            "minimumMemoryMiB": 2048
          },
          "pagePath": "/os/windows-11-24h2/",
          "summary": "Windows 11 24H2 desktop release"
        },
        {
          "id": "ubuntu-24.04-lts",
          "name": "Ubuntu 24.04 LTS",
          "categoryId": "ubuntu",
          "group": "LTS",
          "groupKey": "lts",
          "architectures": ["x64", "arm64"],
          "defaultArchitecture": "x64",
          "releaseVersion": "24.04.2",
          "releaseDate": "2024-04-25",
          "hyperv": {
            "generation": 2,
            "secureBootTemplate": "MicrosoftUEFICertificateAuthority",
            "secureBootTemplateId": "272e7447-90a4-4563-a4b9-8e4ab00526ce",
            "minimumMemoryMiB": 512
          },
          "pagePath": "/os/ubuntu-24.04-lts/",
          "summary": "Ubuntu Noble Numbat LTS"
        }
      ],
      "aliases": [
        { "id": "win11-arm64", "baseVersionId": "windows-11-24h2", "architecture": "arm64", "kind": "architecture" }
      ]
    }
    """;

    private const string SampleWindowsJson = """
    {
      "schemaVersion": 1,
      "checkedOn": "2026-12-08",
      "category": { "id": "windows", "name": "Windows", "icon": "windows", "detailPath": "/api/os/windows.json" },
      "versions": [
        {
          "id": "windows-11-24h2",
          "name": "Windows 11 24H2",
          "group": "Windows 11",
          "groupKey": "windows-11",
          "architectures": ["x64", "arm64"],
          "defaultArchitecture": "x64",
          "releaseVersion": "24H2",
          "buildNumber": "26100",
          "releaseDate": "2024-10-01",
          "pagePath": "/os/windows-11-24h2/",
          "summary": "Windows 11 24H2 desktop release",
          "panels": {
            "x64": {
              "hyperv": {
                "generation": 2,
                "secureBootTemplate": "MicrosoftWindows",
                "secureBootTemplateId": "1734c6e8-3154-4dda-ba5f-a874cc483422",
                "minimumMemoryMiB": 2048
              },
              "preview": { "image": "/os/previews/win11-x64.webp", "width": 1280, "height": 720 },
              "sources": [
                {
                  "provider": "microsoft",
                  "label": "Microsoft Official",
                  "href": "https://example.invalid/win11-x64-en.iso",
                  "kind": "direct",
                  "variantLabel": { "zh-CN": "商业版", "en": "Business" },
                  "match": "exact",
                  "language": "en-US",
                  "fileName": "Win11_24H2_English_x64.iso",
                  "sha256": "aaaa",
                  "verification": { "status": "verified" },
                  "variants": [
                    {
                      "href": "https://example.invalid/win11-x64-en.iso",
                      "language": "en-US",
                      "fileName": "Win11_24H2_English_x64.iso",
                      "sha256": "aaaa"
                    },
                    {
                      "href": "https://example.invalid/win11-x64-zh.iso",
                      "language": "zh-CN",
                      "fileName": "Win11_24H2_Chinese_Simplified_x64.iso",
                      "sha256": "bbbb"
                    }
                  ]
                }
              ]
            },
            "arm64": {
              "hyperv": {
                "generation": 2,
                "secureBootTemplate": "MicrosoftWindows",
                "secureBootTemplateId": "1734c6e8-3154-4dda-ba5f-a874cc483422",
                "minimumMemoryMiB": 2048
              },
              "preview": { "image": "/os/previews/win11-arm64.webp", "width": 1280, "height": 720 },
              "sources": [
                {
                  "provider": "microsoft",
                  "label": "Microsoft Official",
                  "href": "https://example.invalid/win11-arm64.iso",
                  "variantLabel": "Legacy",
                  "kind": "direct",
                  "match": "exact",
                  "language": "en-US",
                  "verification": { "status": "verified" }
                }
              ]
            }
          }
        }
      ]
    }
    """;

    private static (OsCatalogTools Tools, FakeCatalogHandler Handler) CreateSuite(string windows = SampleWindowsJson, string index = SampleIndexJson)
    {
        var handler = new FakeCatalogHandler(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["/api/os/index.json"] = index,
            ["/api/os/windows.json"] = windows
        });
        var http = new HttpClient(handler);
        var service = new OsCatalogService(http, new Uri("https://exhyperv.com"), TimeSpan.FromMinutes(30));
        return (new OsCatalogTools(service), handler);
    }

    private static JsonElement ParseEnvelope(CallToolResult result)
    {
        var normalized = ToolReply.Normalize(result);
        string text = normalized.Content.OfType<TextContentBlock>().First().Text;
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [TestMethod]
    public async Task SearchSupportsBrowsingFilteringAndCaching()
    {
        var (tools, handler) = CreateSuite();

        var browse = ParseEnvelope(await tools.Search());
        Assert.IsTrue(browse.GetProperty("success").GetBoolean());
        var data = browse.GetProperty("data");
        Assert.AreEqual(2, data.GetProperty("totalCategories").GetInt32());
        Assert.AreEqual(2, data.GetProperty("categories").GetArrayLength());
        Assert.AreEqual(2, data.GetProperty("versions").GetArrayLength());
        Assert.AreEqual(1, handler.RequestCount("/api/os/index.json"));

        // Cached search with architecture alias amd64 -> x64 and query
        var search = ParseEnvelope(await tools.Search(query: "noble", architecture: "amd64"));
        Assert.IsTrue(search.GetProperty("success").GetBoolean());
        var searchData = search.GetProperty("data");
        Assert.AreEqual(1, searchData.GetProperty("matched").GetInt32());
        Assert.AreEqual("ubuntu-24.04-lts", searchData.GetProperty("versions")[0].GetProperty("id").GetString());
        Assert.AreEqual("https://exhyperv.com/os/ubuntu-24.04-lts/", searchData.GetProperty("versions")[0].GetProperty("pageUrl").GetString());
        Assert.AreEqual(1, handler.RequestCount("/api/os/index.json"));

        // Refresh bypasses cache
        var refreshed = ParseEnvelope(await tools.Search(category: "windows", refresh: true));
        Assert.IsTrue(refreshed.GetProperty("success").GetBoolean());
        Assert.AreEqual(1, refreshed.GetProperty("data").GetProperty("matched").GetInt32());
        Assert.AreEqual(2, handler.RequestCount("/api/os/index.json"));
    }

    [TestMethod]
    public async Task GetResolvesAliasLanguageVariantsAndValidationErrors()
    {
        var (tools, handler) = CreateSuite();

        // Language variant promotion on direct ID
        var zh = ParseEnvelope(await tools.Get("windows-11-24h2", architecture: "amd64", language: "zh-CN"));
        Assert.IsTrue(zh.GetProperty("success").GetBoolean());
        var zhData = zh.GetProperty("data");
        Assert.AreEqual("x64", zhData.GetProperty("architecture").GetString());
        Assert.AreEqual("https://exhyperv.com/os/previews/win11-x64.webp", zhData.GetProperty("preview").GetProperty("imageUrl").GetString());
        var source = zhData.GetProperty("sources")[0];
        Assert.AreEqual("https://example.invalid/win11-x64-zh.iso", source.GetProperty("href").GetString());
        Assert.AreEqual("bbbb", source.GetProperty("sha256").GetString());
        Assert.AreEqual("zh-CN", source.GetProperty("language").GetString());
        Assert.AreEqual(1, handler.RequestCount("/api/os/windows.json"));

        // Alias resolution picks arm64 automatically from alias metadata and uses cached category JSON
        var alias = ParseEnvelope(await tools.Get("win11-arm64"));
        Assert.IsTrue(alias.GetProperty("success").GetBoolean());
        var aliasData = alias.GetProperty("data");
        Assert.AreEqual("windows-11-24h2", aliasData.GetProperty("id").GetString());
        Assert.AreEqual("win11-arm64", aliasData.GetProperty("matchedAlias").GetString());
        Assert.AreEqual("arm64", aliasData.GetProperty("architecture").GetString());
        Assert.AreEqual("https://example.invalid/win11-arm64.iso", aliasData.GetProperty("sources")[0].GetProperty("href").GetString());
        Assert.AreEqual(1, handler.RequestCount("/api/os/windows.json"));

        // Missing ID returns suggestions
        var missing = ParseEnvelope(await tools.Get("windows-11-25h2"));
        Assert.IsFalse(missing.GetProperty("success").GetBoolean());
        StringAssert.Contains(missing.GetProperty("error").GetProperty("message").GetString()!, "windows-11-24h2");

        // Unsupported architecture returns available architectures
        var badArch = ParseEnvelope(await tools.Get("windows-11-24h2", architecture: "x86"));
        Assert.IsFalse(badArch.GetProperty("success").GetBoolean());
        StringAssert.Contains(badArch.GetProperty("error").GetProperty("message").GetString()!, "x64");
    }

    [TestMethod]
    public async Task MalformedSiblingDoesNotBlockValidVersions()
    {
        var index = System.Text.Json.Nodes.JsonNode.Parse(SampleIndexJson)!;
        var versions = index["versions"]!.AsArray();
        var sibling = versions[0]!.DeepClone();
        sibling["id"] = "broken";
        versions.Add(sibling);
        var windows = System.Text.Json.Nodes.JsonNode.Parse(SampleWindowsJson)!;
        windows["versions"]!.AsArray().Insert(0, System.Text.Json.Nodes.JsonNode.Parse("""{"id":"broken","panels":{"x64":{"sources":false}}}"""));
        var (tools, handler) = CreateSuite(windows.ToJsonString(), index.ToJsonString());
        Assert.IsTrue(ParseEnvelope(await tools.Get("windows-11-24h2")).GetProperty("success").GetBoolean());
        var error = ParseEnvelope(await tools.Get("broken")).GetProperty("error").GetProperty("message").GetString()!;
        StringAssert.Contains(error, "windows/broken");
        StringAssert.Contains(error, "$.panels.x64.sources");
        Assert.AreEqual(1, handler.RequestCount("/api/os/windows.json"));
    }

    [TestMethod]
    public async Task VariantLabelFollowsUiLanguageAcrossCachedRequests()
    {
        var (tools, handler) = CreateSuite();
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, expected) in new[] { ("en-US", "Business"), ("zh-CN", "商业版") })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                var reply = ParseEnvelope(await tools.Get("windows-11-24h2", language: "en-US"));
                Assert.AreEqual(expected, reply.GetProperty("data").GetProperty("sources")[0].GetProperty("variantLabel").GetString());
            }
            var legacy = ParseEnvelope(await tools.Get("win11-arm64"));
            Assert.AreEqual("Legacy", legacy.GetProperty("data").GetProperty("sources")[0].GetProperty("variantLabel").GetString());
            Assert.AreEqual(1, handler.RequestCount("/api/os/windows.json"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    private sealed class FakeCatalogHandler(Dictionary<string, string> responses) : HttpMessageHandler
    {
        private readonly Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);

        public int RequestCount(string path) => counts.TryGetValue(path, out int count) ? count : 0;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            counts[path] = RequestCount(path) + 1;
            if (responses.TryGetValue(path, out string? json))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
