using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.Server.Hosting;
using ExHyperV.Server.Localization;

namespace ExHyperV.Server.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LocalizationTests
{
    private static readonly Regex CjkRegex = new(@"[\u3000-\u303F\u4E00-\u9FFF\uFF00-\uFFEF]", RegexOptions.Compiled);
    private static readonly Regex CjkOrMiddleDotRegex = new(@"[\u3000-\u303F\u4E00-\u9FFF\uFF00-\uFFEF\u00B7]", RegexOptions.Compiled);
    private static readonly Regex ForbiddenPunctuationRegex = new(@"[;\uFF1B\u00B7]", RegexOptions.Compiled);
    private static readonly Regex PlaceholderRegex = new(@"(?<!\{)\{(\d+)(?:,[^}]+)?(?::[^}]+)?\}(?!\})", RegexOptions.Compiled);

    private static string FindServerProjectDirectory([CallerFilePath] string sourceFile = "")
    {
        foreach (string? seed in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Path.GetDirectoryName(sourceFile) })
        {
            if (string.IsNullOrWhiteSpace(seed) || !Directory.Exists(seed)) continue;
            for (var dir = new DirectoryInfo(seed); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "src", "ExHyperV.Server");
                if (File.Exists(Path.Combine(candidate, "ExHyperV.Server.csproj")))
                    return candidate;
            }
        }
        throw new DirectoryNotFoundException("Unable to locate src/ExHyperV.Server from test base directory.");
    }

    private static Dictionary<string, string> LoadResx(string path)
    {
        var doc = XDocument.Load(path);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            string? name = (string?)data.Attribute("name");
            Assert.IsFalse(string.IsNullOrWhiteSpace(name), $"Empty resource key in {path}.");
            Assert.IsTrue(entries.TryAdd(name!, data.Element("value")?.Value ?? string.Empty), $"Duplicate resource key '{name}' in {path}.");
        }
        return entries;
    }

    private static string[] ExtractPlaceholders(string text)
        => PlaceholderRegex.Matches(text)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => int.Parse(value, CultureInfo.InvariantCulture))
            .ToArray();

    [TestMethod]
    public void ResxFilesHaveSymmetricUniqueNonEmptyKeysAndMatchingPlaceholders()
    {
        string locDir = Path.Combine(FindServerProjectDirectory(), "Localization");
        var en = LoadResx(Path.Combine(locDir, "Strings.resx"));
        var zh = LoadResx(Path.Combine(locDir, "Strings.zh-CN.resx"));

        Assert.IsTrue(en.Count > 0, "Strings.resx must not be empty.");
        CollectionAssert.AreEquivalent(en.Keys.ToArray(), zh.Keys.ToArray(), "Strings.resx and Strings.zh-CN.resx keys must match.");

        foreach (var (key, enValue) in en)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(enValue), $"English value is empty for key '{key}'.");
            string zhValue = zh[key];
            Assert.IsFalse(string.IsNullOrWhiteSpace(zhValue), $"Simplified Chinese value is empty for key '{key}'.");
            CollectionAssert.AreEqual(ExtractPlaceholders(enValue), ExtractPlaceholders(zhValue), $"Placeholder mismatch for key '{key}'.");
        }
    }

    [TestMethod]
    public void NeutralEnglishResxContainsNoCjkCharacters()
    {
        string enPath = Path.Combine(FindServerProjectDirectory(), "Localization", "Strings.resx");
        var en = LoadResx(enPath);
        var offending = en.Where(pair => CjkRegex.IsMatch(pair.Value)).Select(pair => pair.Key).ToArray();
        Assert.AreEqual(0, offending.Length, "Found CJK characters in Strings.resx keys: " + string.Join(", ", offending));
    }

    [TestMethod]
    public void ResxFilesContainNoForbiddenPunctuation()
    {
        string locDir = Path.Combine(FindServerProjectDirectory(), "Localization");
        foreach (string file in new[] { "Strings.resx", "Strings.zh-CN.resx" })
        {
            var entries = LoadResx(Path.Combine(locDir, file));
            var offending = entries.Where(pair => ForbiddenPunctuationRegex.IsMatch(pair.Value)).Select(pair => pair.Key).ToArray();
            Assert.AreEqual(0, offending.Length, $"Found forbidden punctuation (;, fullwidth semicolon, or middle dot) in {file}: {string.Join(", ", offending)}");
        }
    }

    [TestMethod]
    public void ServerSourceContainsNoHardcodedCjkStringLiterals()
    {
        string serverDir = FindServerProjectDirectory();
        var findings = new List<string>();
        foreach (string file in Directory.EnumerateFiles(serverDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(serverDir, file);
            string[] parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Contains("bin", StringComparer.OrdinalIgnoreCase) || parts.Contains("obj", StringComparer.OrdinalIgnoreCase))
                continue;

            string source = File.ReadAllText(file);
            foreach (var (line, snippet) in FindCjkLiterals(source))
                findings.Add($"{rel}:{line}: {snippet}");
        }

        Assert.AreEqual(0, findings.Count, "Found hardcoded CJK string literals in ExHyperV.Server:\n" + string.Join("\n", findings));
    }

    [TestMethod]
    public void NormalizePreferenceAndCliLangSupportOnlyAutoZhCnAndEn()
    {
        Assert.AreEqual("auto", L.NormalizePreference(null));
        Assert.AreEqual("auto", L.NormalizePreference(""));
        Assert.AreEqual("auto", L.NormalizePreference("  "));
        Assert.AreEqual("auto", L.NormalizePreference("AUTO"));

        foreach (string zh in new[] { "zh-CN", "zh-cn", "zh_CN", "zh-Hans", "zh-SG", "zh", "cn", "sc", "chs" })
            Assert.AreEqual("zh-CN", L.NormalizePreference(zh), zh);

        foreach (string en in new[] { "en", "EN", "en-US", "en-GB", "en_us", "english" })
            Assert.AreEqual("en", L.NormalizePreference(en), en);

        string tempDir = TestStorage.CreatePath();
        string? previousEnv = Environment.GetEnvironmentVariable("EXHYPERV_SERVER_LANG");
        try
        {
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_LANG", null);
            foreach (string invalid in new[] { "zh-TW", "zh-HK", "zh-Hant", "zh-Hant-TW", "tw", "fr", "ja", "unknown" })
            {
                Assert.Throws<ArgumentException>(() => L.NormalizePreference(invalid), invalid);
                Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--state-dir", tempDir, "--lang", invalid]), invalid);
                Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--state-dir", tempDir, "--lang=" + invalid]), invalid);
            }

            Assert.AreEqual("en", LaunchOptions.Parse(["--state-dir", tempDir, "--lang", "en"]).Language);
            Assert.AreEqual("zh-CN", LaunchOptions.Parse(["--state-dir", tempDir, "--lang=zh-CN"]).Language);
            Assert.AreEqual("auto", LaunchOptions.Parse(["--state-dir", tempDir, "--lang", "auto"]).Language);
            Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--state-dir", tempDir, "--lang"]));
            Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--state-dir", tempDir, "--lang="]));
            Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--state-dir", tempDir, "--lang", "en", "--lang=zh-CN"]));

            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_LANG", "en");
            Assert.AreEqual("en", LaunchOptions.Parse(["--state-dir", tempDir]).Language);
            Assert.AreEqual("zh-CN", LaunchOptions.Parse(["--state-dir", tempDir, "--lang", "zh-CN"]).Language);

            string[] installArgs = ["--install-service", "--state-dir", tempDir, "--lang=en", "--service-name", "ExHyperV.LangTest"];
            var install = ServiceCommandBuilder.Build(LaunchOptions.Parse(installArgs), @"C:\ExHyperV\ExHyperV.Server.exe", installArgs);
            StringAssert.Contains(install.ArgumentList[3], "\"--lang\" \"en\"");
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_LANG", previousEnv);
            TestStorage.Delete(tempDir);
        }
    }

    [TestMethod]
    public void ResolveCultureMapsAllChineseVariantsToZhCnAndOthersToEnUs()
    {
        Assert.AreEqual("zh-CN", L.ResolveCulture("zh-CN", CultureInfo.GetCultureInfo("en-US")).Name);
        Assert.AreEqual("en-US", L.ResolveCulture("en", CultureInfo.GetCultureInfo("zh-CN")).Name);

        foreach (string tag in new[] { "zh-CN", "zh-TW", "zh-HK", "zh-Hant", "zh-Hans", "zh-SG" })
            Assert.AreEqual("zh-CN", L.ResolveCulture("auto", CultureInfo.GetCultureInfo(tag)).Name, tag);

        foreach (string tag in new[] { "en-US", "en-GB", "fr-FR", "ja-JP", "de-DE" })
            Assert.AreEqual("en-US", L.ResolveCulture("auto", CultureInfo.GetCultureInfo(tag)).Name, tag);

        Assert.AreEqual("en-US", L.ResolveCulture("auto", CultureInfo.InvariantCulture).Name);
    }

    [TestMethod]
    public void TryResolveAcceptLanguageParsesWeightsAndMapsChineseVariants()
    {
        Assert.IsNull(L.TryResolveAcceptLanguage(null));
        Assert.IsNull(L.TryResolveAcceptLanguage(""));
        Assert.IsNull(L.TryResolveAcceptLanguage("*"));
        Assert.IsNull(L.TryResolveAcceptLanguage("zh-CN;q=0"));
        Assert.IsNull(L.TryResolveAcceptLanguage("???"));

        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-CN")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-TW")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-HK")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-Hant, en;q=0.8")?.Name);
        Assert.AreEqual("en-US", L.TryResolveAcceptLanguage("en-US, en;q=0.9, zh-CN;q=0.8")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("en-US;q=0.5, zh-TW;q=0.9")?.Name);
        Assert.AreEqual("en-US", L.TryResolveAcceptLanguage("zh-CN;q=0.4, en-GB;q=0.8")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("*, zh-HK;q=0.7")?.Name);
        Assert.AreEqual("en-US", L.TryResolveAcceptLanguage("fr-FR, de-DE;q=0.8")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("fr-FR;q=0.9, zh-CN;q=0.6")?.Name);
        Assert.AreEqual("en-US", L.TryResolveAcceptLanguage("zh-CN;q=0, en-US;q=0.5")?.Name);
    }

    [TestMethod]
    public void OpenApiDocumentOutputsEnglishAndSimplifiedChineseByCulture()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            var relaxed = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var enDoc = OpenApiDocument.Document;
            string enText = JsonSerializer.Serialize(enDoc, relaxed);
            string enHealth = enDoc.GetProperty("paths").GetProperty("/api/v1/health").GetProperty("get").GetProperty("summary").GetString()!;
            Assert.IsFalse(CjkRegex.IsMatch(enText), "English OpenAPI document must not contain CJK characters.");
            Assert.AreEqual(L.Get("OpenApi_GetHealth"), enHealth);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var zhDoc = OpenApiDocument.Document;
            string zhText = JsonSerializer.Serialize(zhDoc, relaxed);
            string zhHealth = zhDoc.GetProperty("paths").GetProperty("/api/v1/health").GetProperty("get").GetProperty("summary").GetString()!;
            Assert.IsTrue(CjkRegex.IsMatch(zhText), "Simplified Chinese OpenAPI document must contain CJK characters.");
            Assert.IsTrue(CjkRegex.IsMatch(zhHealth), "Simplified Chinese health summary must contain CJK characters.");
            Assert.AreEqual(L.Get("OpenApi_GetHealth"), zhHealth);
            Assert.AreNotEqual(enHealth, zhHealth);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public async Task RequestMiddlewareHonorsQueryThenAcceptLanguageThenServerDefault()
    {
        await using var host = await SocketHost.Start(["--lang", "zh-CN"]);

        async Task<string> GetHealthSummary(string uri, string? acceptLanguage = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (acceptLanguage != null) req.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
            using var resp = await host.Http.SendAsync(req);
            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            var doc = JsonSerializer.Deserialize<JsonElement>(await resp.Content.ReadAsStringAsync());
            return doc.GetProperty("paths").GetProperty("/api/v1/health").GetProperty("get").GetProperty("summary").GetString()!;
        }

        string defaultSummary = await GetHealthSummary("openapi.json");
        Assert.IsTrue(CjkRegex.IsMatch(defaultSummary), defaultSummary);

        string headerEnSummary = await GetHealthSummary("openapi.json", "en-US,en;q=0.9");
        Assert.IsFalse(CjkRegex.IsMatch(headerEnSummary), headerEnSummary);

        string queryEnSummary = await GetHealthSummary("openapi.json?lang=en", "zh-CN");
        Assert.AreEqual(headerEnSummary, queryEnSummary);

        string queryZhSummary = await GetHealthSummary("openapi.json?lang=zh-CN", "en-US");
        Assert.AreEqual(defaultSummary, queryZhSummary);

        string invalidQueryFallback = await GetHealthSummary("openapi.json?lang=invalid", "en-US");
        Assert.AreEqual(headerEnSummary, invalidQueryFallback);

        string twHeaderSummary = await GetHealthSummary("openapi.json", "en;q=0.5, zh-TW;q=0.9");
        Assert.AreEqual(defaultSummary, twHeaderSummary);

        using var enErrResp = await host.Http.GetAsync("core/catalog?limit=999&lang=en");
        Assert.AreEqual(HttpStatusCode.BadRequest, enErrResp.StatusCode);
        string enErr = JsonSerializer.Deserialize<JsonElement>(await enErrResp.Content.ReadAsStringAsync()).GetProperty("error").GetString()!;
        Assert.IsFalse(CjkRegex.IsMatch(enErr), enErr);

        using var zhErrResp = await host.Http.GetAsync("core/catalog?limit=999&lang=zh-CN");
        Assert.AreEqual(HttpStatusCode.BadRequest, zhErrResp.StatusCode);
        string zhErr = JsonSerializer.Deserialize<JsonElement>(await zhErrResp.Content.ReadAsStringAsync()).GetProperty("error").GetString()!;
        Assert.IsTrue(CjkRegex.IsMatch(zhErr), zhErr);
    }

    private static List<(int Line, string Snippet)> FindCjkLiterals(string source)
    {
        var results = new List<(int, string)>();
        int i = 0, n = source.Length, line = 1;
        while (i < n)
        {
            char ch = source[i];
            if (ch == '\n') { line++; i++; continue; }
            if (ch == '/' && i + 1 < n && source[i + 1] == '/')
            {
                while (i < n && source[i] != '\n') i++;
                continue;
            }
            if (ch == '/' && i + 1 < n && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') line++;
                    i++;
                }
                i += 2;
                continue;
            }
            if (ch is '$' or '"')
            {
                int j = i;
                while (j < n && source[j] == '$') j++;
                if (j + 2 < n && source[j] == '"' && source[j + 1] == '"' && source[j + 2] == '"')
                {
                    int startLine = line, quotes = 0;
                    while (j < n && source[j] == '"') { quotes++; j++; }
                    int contentStart = j;
                    string closer = new('"', quotes);
                    while (j < n)
                    {
                        if (source[j] == '\n') { line++; j++; continue; }
                        if (source.AsSpan(j).StartsWith(closer, StringComparison.Ordinal))
                        {
                            string content = source[contentStart..j];
                            if (CjkOrMiddleDotRegex.IsMatch(content))
                                results.Add((startLine, TrimSnippet(content)));
                            j += quotes;
                            break;
                        }
                        j++;
                    }
                    i = j;
                    continue;
                }
            }
            if ((i + 2 < n && (source.AsSpan(i, 3).SequenceEqual("$@\"") || source.AsSpan(i, 3).SequenceEqual("@$\"")))
                || (i + 1 < n && source.AsSpan(i, 2).SequenceEqual("@\"")))
            {
                int startLine = line;
                int j = i + (source[i] == '$' || (i + 1 < n && source[i + 1] == '$') ? 3 : 2);
                int contentStart = j;
                while (j < n)
                {
                    if (source[j] == '\n') { line++; j++; }
                    else if (source[j] == '"')
                    {
                        if (j + 1 < n && source[j + 1] == '"') j += 2;
                        else { j++; break; }
                    }
                    else j++;
                }
                string content = source[contentStart..Math.Max(contentStart, j - 1)];
                if (CjkOrMiddleDotRegex.IsMatch(content))
                    results.Add((startLine, TrimSnippet(content)));
                i = j;
                continue;
            }
            if (ch == '"' || (ch == '$' && i + 1 < n && source[i + 1] == '"'))
            {
                bool interp = ch == '$';
                int startLine = line;
                int j = i + (interp ? 2 : 1);
                int contentStart = j;
                int braceDepth = 0;
                while (j < n)
                {
                    char c = source[j];
                    if (c == '\n') { line++; j++; }
                    else if (c == '\\' && braceDepth == 0) j += 2;
                    else if (interp && c == '{')
                    {
                        if (j + 1 < n && source[j + 1] == '{') j += 2;
                        else { braceDepth++; j++; }
                    }
                    else if (interp && c == '}' && braceDepth > 0) { braceDepth--; j++; }
                    else if (c == '"' && braceDepth == 0) { j++; break; }
                    else j++;
                }
                string content = source[contentStart..Math.Max(contentStart, j - 1)];
                if (CjkOrMiddleDotRegex.IsMatch(content))
                    results.Add((startLine, TrimSnippet(content)));
                i = j;
                continue;
            }
            if (ch == '\'')
            {
                int startLine = line;
                int j = i + 1;
                int contentStart = j;
                while (j < n)
                {
                    if (source[j] == '\\') j += 2;
                    else if (source[j] == '\'') { j++; break; }
                    else j++;
                }
                string content = source[contentStart..Math.Max(contentStart, j - 1)];
                if (CjkOrMiddleDotRegex.IsMatch(content))
                    results.Add((startLine, TrimSnippet(content)));
                i = j;
                continue;
            }
            i++;
        }
        return results;
    }

    private static string TrimSnippet(string text)
    {
        string flat = text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        return flat.Length <= 80 ? flat : flat[..80] + "…";
    }
}
