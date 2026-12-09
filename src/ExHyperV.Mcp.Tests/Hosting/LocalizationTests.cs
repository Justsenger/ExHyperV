using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.Infrastructure.Interop;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class LocalizationTests
{
    private static string Exe => Path.ChangeExtension(typeof(ApiCatalog).Assembly.Location, ".exe");

    private static IDisposable WithCulture(string cultureName)
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previous = CultureInfo.CurrentCulture;
        var target = CultureInfo.GetCultureInfo(cultureName);
        CultureInfo.CurrentUICulture = target;
        CultureInfo.CurrentCulture = target;
        return new CultureScope(previousUi, previous);
    }

    private sealed class CultureScope(CultureInfo previousUi, CultureInfo previous) : IDisposable
    {
        public void Dispose()
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void LanguagePreferenceAndAcceptLanguageResolutionWork()
    {
        Assert.AreEqual("auto", L.NormalizePreference(null));
        Assert.AreEqual("auto", L.NormalizePreference("AUTO"));
        Assert.AreEqual("zh-CN", L.NormalizePreference("zh-CN"));
        Assert.AreEqual("zh-CN", L.NormalizePreference("zh_hans"));
        Assert.Throws<ArgumentException>(() => L.NormalizePreference("zh-TW"));
        Assert.Throws<ArgumentException>(() => L.NormalizePreference("zh-HK"));
        Assert.Throws<ArgumentException>(() => L.NormalizePreference("zh-Hant"));
        Assert.AreEqual("en", L.NormalizePreference("en"));
        Assert.AreEqual("en", L.NormalizePreference("en-GB"));
        Assert.Throws<ArgumentException>(() => L.NormalizePreference("fr-FR"));

        Assert.AreEqual("zh-CN", L.ResolveCulture("auto", CultureInfo.GetCultureInfo("zh-CN")).Name);
        Assert.AreEqual("zh-CN", L.ResolveCulture("auto", CultureInfo.GetCultureInfo("zh-TW")).Name);
        Assert.AreEqual("zh-CN", L.ResolveCulture("auto", CultureInfo.GetCultureInfo("zh-HK")).Name);
        Assert.AreEqual("en-US", L.ResolveCulture("auto", CultureInfo.GetCultureInfo("ja-JP")).Name);

        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-TW,zh;q=0.9,en-US;q=0.8")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-HK,en;q=0.8")?.Name);
        Assert.AreEqual("zh-CN", L.TryResolveAcceptLanguage("zh-CN,en;q=0.7")?.Name);
        Assert.AreEqual("en-US", L.TryResolveAcceptLanguage("de-DE,en;q=0.5")?.Name);
        Assert.IsNull(L.TryResolveAcceptLanguage("*"));

        var parsed = McpLaunchOptions.Parse(["--lang", "zh-CN"]);
        Assert.AreEqual("zh-CN", parsed.Language);
    }

    [TestMethod]
    public void AllToolsPromptsAndResourcesLocalizeCleanlyInEnAndZhCn()
    {
        var cjkRegex = new Regex(@"[\u4E00-\u9FFF]", RegexOptions.CultureInvariant);
        var titlesByLang = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var descsByLang = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var instructionsByLang = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (string lang in new[] { "en-US", "zh-CN" })
        {
            using var _ = WithCulture(lang);
            string instructions = L.Get("Server_Instructions");
            Assert.IsFalse(string.IsNullOrWhiteSpace(instructions));
            AssertNoForbiddenPunctuation(instructions, $"Server_Instructions ({lang})");
            instructionsByLang[lang] = instructions;

            string liteInstructions = L.Get("Server_Instructions_Lite");
            Assert.IsFalse(string.IsNullOrWhiteSpace(liteInstructions));
            AssertNoForbiddenPunctuation(liteInstructions, $"Server_Instructions_Lite ({lang})");
            var liteTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "lite"]));
            Assert.AreEqual(11, liteTools.Count);
            foreach (var lt in liteTools)
            {
                string ltDesc = lt.ProtocolTool.Description ?? string.Empty;
                AssertNoForbiddenPunctuation(ltDesc, $"Lite {lt.ProtocolTool.Name}.Description ({lang})");
                if (lang == "en-US")
                    Assert.IsFalse(cjkRegex.IsMatch(ltDesc), $"Lite {lt.ProtocolTool.Name}.Description in en-US contains CJK: {ltDesc}");
                foreach (var lp in lt.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject())
                {
                    string lpDesc = lp.Value.GetProperty("description").GetString() ?? string.Empty;
                    AssertNoForbiddenPunctuation(lpDesc, $"Lite {lt.ProtocolTool.Name}.{lp.Name} ({lang})");
                }
            }

            var tools = ToolRegistry.Create(new McpLaunchOptions());
            Assert.IsTrue(tools.Count >= 60, $"Expected >= 60 tools, got {tools.Count}");
            var tMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var dMap = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var tool in tools)
            {
                string name = tool.ProtocolTool.Name;
                string title = tool.ProtocolTool.Title ?? string.Empty;
                string desc = tool.ProtocolTool.Description ?? string.Empty;
                Assert.IsFalse(string.IsNullOrWhiteSpace(title), $"{name} missing Title in {lang}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(desc), $"{name} missing Description in {lang}");
                AssertNoForbiddenPunctuation(title, $"{name}.Title ({lang})");
                AssertNoForbiddenPunctuation(desc, $"{name}.Description ({lang})");

                if (lang == "en-US")
                {
                    Assert.IsFalse(cjkRegex.IsMatch(title), $"{name}.Title in en-US contains CJK: {title}");
                    Assert.IsFalse(cjkRegex.IsMatch(desc), $"{name}.Description in en-US contains CJK: {desc}");
                }
                else
                {
                    Assert.IsTrue(cjkRegex.IsMatch(title) || cjkRegex.IsMatch(desc), $"{name} in {lang} was not localized into Chinese");
                }

                if (tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var props))
                {
                    foreach (var prop in props.EnumerateObject())
                    {
                        Assert.IsTrue(prop.Value.TryGetProperty("description", out var pDescEl), $"{name}.{prop.Name} missing description in {lang}");
                        string pDesc = pDescEl.GetString() ?? string.Empty;
                        Assert.IsFalse(string.IsNullOrWhiteSpace(pDesc), $"{name}.{prop.Name} empty description in {lang}");
                        AssertNoForbiddenPunctuation(pDesc, $"{name}.{prop.Name} ({lang})");
                        if (lang == "en-US")
                            Assert.IsFalse(cjkRegex.IsMatch(pDesc), $"{name}.{prop.Name} in en-US contains CJK: {pDesc}");

                        if (name == "console_batch" && prop.Name == "steps"
                            && prop.Value.TryGetProperty("items", out var itemsEl)
                            && itemsEl.TryGetProperty("properties", out var stepProps))
                        {
                            foreach (var sp in stepProps.EnumerateObject())
                            {
                                string sDesc = sp.Value.GetProperty("description").GetString() ?? string.Empty;
                                Assert.IsFalse(string.IsNullOrWhiteSpace(sDesc));
                                AssertNoForbiddenPunctuation(sDesc, $"console_batch.steps.{sp.Name} ({lang})");
                                if (lang == "en-US")
                                    Assert.IsFalse(cjkRegex.IsMatch(sDesc), $"console_batch.steps.{sp.Name} in en-US contains CJK: {sDesc}");
                            }
                        }
                    }
                }

                tMap[name] = title;
                dMap[name] = desc;
            }

            titlesByLang[lang] = tMap;
            descsByLang[lang] = dMap;

            var prompts = McpPrompts.Create();
            Assert.AreEqual(4, prompts.Count);
            foreach (var p in prompts)
            {
                string pDesc = p.ProtocolPrompt.Description ?? string.Empty;
                Assert.IsFalse(string.IsNullOrWhiteSpace(pDesc));
                AssertNoForbiddenPunctuation(pDesc, $"Prompt {p.ProtocolPrompt.Name} ({lang})");
            }
            string workflowBody = McpPrompts.ComputerUseWorkflow("TestVM").Text;
            Assert.IsFalse(string.IsNullOrWhiteSpace(workflowBody));
            AssertNoForbiddenPunctuation(workflowBody, $"ComputerUseWorkflow body ({lang})");

            var resources = CoreResources.Create();
            Assert.AreEqual(2, resources.Count);
            foreach (var r in resources)
            {
                AssertNoForbiddenPunctuation(r.ProtocolResource?.Title ?? string.Empty, $"Resource title ({lang})");
                AssertNoForbiddenPunctuation(r.ProtocolResource?.Description ?? string.Empty, $"Resource desc ({lang})");
            }
        }

        Assert.AreNotEqual(instructionsByLang["en-US"], instructionsByLang["zh-CN"]);
        Assert.AreNotEqual(titlesByLang["en-US"]["console_connect"], titlesByLang["zh-CN"]["console_connect"]);
    }

    [TestMethod]
    public void CoreSharedResourcesErrorResolverAndImageCodecSupportTwoLanguages()
    {
        string enErr, cnErr;
        string enCoreRes, cnCoreRes;
        using (WithCulture("en-US"))
        {
            enCoreRes = ExHyperV.Properties.Resources.Err_InvalidVmGuid;
            var resp = ApiResponse.Fail(string.Empty, kind: ApiErrorKind.AccessDenied);
            var toolRes = ToolReply.Normalize(ToolReply.From(resp));
            enErr = toolRes.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        }
        using (WithCulture("zh-CN"))
        {
            cnCoreRes = ExHyperV.Properties.Resources.Err_InvalidVmGuid;
            var resp = ApiResponse.Fail(string.Empty, kind: ApiErrorKind.AccessDenied);
            var toolRes = ToolReply.Normalize(ToolReply.From(resp));
            cnErr = toolRes.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        }

        Assert.AreNotEqual(enCoreRes, cnCoreRes);
        Assert.AreNotEqual(enErr, cnErr);

        // Specific caller-supplied error text must not be overwritten by generic CoreErrorCode buckets.
        var specific = ToolReply.Normalize(ToolReply.From(ApiResponse.Fail("Specific context detail", kind: ApiErrorKind.InvalidState)));
        Assert.AreEqual("Specific context detail", specific.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString());

        // Verify sunk WindowsImageCodec CropAndEncodeBgra32 & Dimensions in Core.
        byte[] bgra = new byte[8 * 8 * 4];
        for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 40; bgra[i + 1] = 120; bgra[i + 2] = 200; bgra[i + 3] = 255; }
        byte[] pngBytes = WindowsImageCodec.CropAndEncodeBgra32(bgra, 8, 8, 32, 0, 0, 8, 8, 6, 6, jpeg: false, quality: 85);
        var (outW, outH) = WindowsImageCodec.Dimensions(pngBytes);
        Assert.AreEqual(6, outW);
        Assert.AreEqual(6, outH);
        Assert.IsTrue(pngBytes.Length > 24 && pngBytes[1] == (byte)'P' && pngBytes[2] == (byte)'N' && pngBytes[3] == (byte)'G');
    }

    [TestMethod]
    public void SourceFilesContainZeroHardcodedCjkAndZeroCoreCompileStealing()
    {
        string? repoRoot = FindRepoRoot();
        Assert.IsNotNull(repoRoot, "Failed to locate ExHyperV repository root.");

        string mcpDir = Path.Combine(repoRoot, "src", "ExHyperV.Mcp");
        string csprojText = File.ReadAllText(Path.Combine(mcpDir, "ExHyperV.Mcp.csproj"));
        Assert.IsFalse(csprojText.Contains("<Compile Include=", StringComparison.OrdinalIgnoreCase),
            "ExHyperV.Mcp.csproj must reference ExHyperV.Core cleanly without <Compile Include> source-file linking.");

        var cjk = new Regex(@"[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF]", RegexOptions.CultureInvariant);
        foreach (string csFile in Directory.EnumerateFiles(mcpDir, "*.cs", SearchOption.AllDirectories))
        {
            if (csFile.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || csFile.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            string content = File.ReadAllText(csFile);
            Assert.IsFalse(cjk.IsMatch(content), $"Hardcoded CJK text found in {Path.GetRelativePath(repoRoot, csFile)}");
        }
    }

    [TestMethod]
    public async Task CliHelpOutputsSelectedLanguageForEnAndZhCn()
    {
        string enHelp = await RunHelpAsync("en");
        string cnHelp = await RunHelpAsync("zh-CN");

        Assert.Contains("MCP endpoint:", enHelp);
        Assert.Contains("监听地址", cnHelp);
        AssertNoForbiddenPunctuation(enHelp, "CLI Help (en)");
        AssertNoForbiddenPunctuation(cnHelp, "CLI Help (zh-CN)");
        Assert.Contains("--version", enHelp);
        Assert.Contains("--version", cnHelp);
    }

    [TestMethod]
    public async Task CliVersionPrintsVersionAndArchitecture()
    {
        foreach (string flag in new[] { "--version", "-v" })
        {
            var psi = new ProcessStartInfo(Exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            psi.ArgumentList.Add(flag);
            using var proc = Process.Start(psi)!;
            string stdout = await proc.StandardOutput.ReadToEndAsync();
            string stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            Assert.AreEqual(0, proc.ExitCode, stderr);
            Assert.Contains("ExHyperV.Mcp ", stdout);
            Assert.IsTrue(stdout.Contains("(arm64)", StringComparison.Ordinal) || stdout.Contains("(x64)", StringComparison.Ordinal), stdout);
        }
    }

    private static async Task<string> RunHelpAsync(string lang)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        psi.ArgumentList.Add("--help");
        psi.ArgumentList.Add("--lang");
        psi.ArgumentList.Add(lang);
        using var proc = Process.Start(psi)!;
        string stdout = await proc.StandardOutput.ReadToEndAsync();
        string stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert.AreEqual(0, proc.ExitCode, stderr);
        return stdout;
    }

    private static void AssertNoForbiddenPunctuation(string text, string context)
    {
        Assert.IsFalse(text.Contains(';'), $"{context} contains forbidden ASCII semicolon: {text}");
        Assert.IsFalse(text.Contains('；'), $"{context} contains forbidden fullwidth semicolon: {text}");
        Assert.IsFalse(text.Contains('·'), $"{context} contains forbidden middle dot: {text}");
    }

    private static string? FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (string? seed in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Path.GetDirectoryName(sourceFile) })
        {
            if (string.IsNullOrWhiteSpace(seed) || !Directory.Exists(seed)) continue;
            for (var dir = new DirectoryInfo(seed); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "src", "ExHyperV.Mcp", "ExHyperV.Mcp.csproj")))
                    return dir.FullName;
            }
        }
        return null;
    }

    private static Dictionary<string, string> LoadResxEntries(string path)
    {
        var doc = XDocument.Load(path);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            string name = (string)data.Attribute("name")!;
            string value = data.Element("value")?.Value ?? string.Empty;
            map[name] = value;
        }
        return map;
    }

    private static int[] ExtractPlaceholderIndices(string value)
    {
        string unescaped = value.Replace("{{", string.Empty, StringComparison.Ordinal).Replace("}}", string.Empty, StringComparison.Ordinal);
        return Regex.Matches(unescaped, @"\{(\d+)(?:,[^}:]+)?(?::[^}]+)?\}", RegexOptions.CultureInvariant)
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .Distinct()
            .OrderBy(i => i)
            .ToArray();
    }

    [TestMethod]
    public void ResxFilesAreSymmetricNonEmptyPlaceholderMatchedAndPunctuationClean()
    {
        string? repoRoot = FindRepoRoot();
        Assert.IsNotNull(repoRoot, "Failed to locate ExHyperV repository root.");

        var en = LoadResxEntries(Path.Combine(repoRoot, "src", "ExHyperV.Mcp", "Localization", "Strings.resx"));
        var zh = LoadResxEntries(Path.Combine(repoRoot, "src", "ExHyperV.Mcp", "Localization", "Strings.zh-CN.resx"));

        Assert.IsTrue(en.Count > 100, $"Expected > 100 resource keys, got {en.Count}.");
        string[] onlyInEn = en.Keys.Except(zh.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string[] onlyInZh = zh.Keys.Except(en.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.AreEqual(0, onlyInEn.Length, $"Keys missing in Strings.zh-CN.resx: {string.Join(", ", onlyInEn)}");
        Assert.AreEqual(0, onlyInZh.Length, $"Extra keys only in Strings.zh-CN.resx: {string.Join(", ", onlyInZh)}");

        var halfwidthChineseParen = new Regex(@"\([^()\r\n]*[\u4E00-\u9FFF][^()\r\n]*\)", RegexOptions.CultureInvariant);

        foreach (string key in en.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            string enVal = en[key];
            string zhVal = zh[key];
            Assert.IsFalse(string.IsNullOrWhiteSpace(enVal), $"Strings.resx key '{key}' is empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(zhVal), $"Strings.zh-CN.resx key '{key}' is empty.");

            AssertNoForbiddenPunctuation(enVal, $"Strings.resx[{key}]");
            AssertNoForbiddenPunctuation(zhVal, $"Strings.zh-CN.resx[{key}]");

            CollectionAssert.AreEqual(
                ExtractPlaceholderIndices(enVal),
                ExtractPlaceholderIndices(zhVal),
                $"Placeholder mismatch between EN and zh-CN for key '{key}'.");

            Assert.IsFalse(enVal.Contains("  ", StringComparison.Ordinal), $"Strings.resx[{key}] contains broken double space: {enVal}");
            Assert.IsFalse(zhVal.Contains("  ", StringComparison.Ordinal), $"Strings.zh-CN.resx[{key}] contains broken double space: {zhVal}");
            Assert.IsFalse(zhVal.Contains(" 。", StringComparison.Ordinal) || zhVal.Contains("\n。", StringComparison.Ordinal),
                $"Strings.zh-CN.resx[{key}] contains broken sentence punctuation: {zhVal}");
            Assert.IsFalse(halfwidthChineseParen.IsMatch(zhVal),
                $"Strings.zh-CN.resx[{key}] contains halfwidth Chinese parentheses: {zhVal}");
        }
    }

    [TestMethod]
    public void ZhCnLocalizesEveryToolTitleDescriptionParameterPromptAndResource()
    {
        var cjkRegex = new Regex(@"[\u4E00-\u9FFF]", RegexOptions.CultureInvariant);
        using var _ = WithCulture("zh-CN");

        var tools = ToolRegistry.Create(new McpLaunchOptions());
        Assert.IsTrue(tools.Count >= 60);

        bool checkedTaskReleaseVerified = false;
        foreach (var tool in tools)
        {
            string name = tool.ProtocolTool.Name;
            string title = tool.ProtocolTool.Title ?? string.Empty;
            string desc = tool.ProtocolTool.Description ?? string.Empty;
            Assert.IsTrue(cjkRegex.IsMatch(title), $"zh-CN tool {name}.Title not localized: {title}");
            Assert.IsTrue(cjkRegex.IsMatch(desc), $"zh-CN tool {name}.Description not localized: {desc}");

            if (tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var props))
            {
                foreach (var prop in props.EnumerateObject())
                {
                    string pDesc = prop.Value.GetProperty("description").GetString() ?? string.Empty;
                    Assert.IsTrue(cjkRegex.IsMatch(pDesc), $"zh-CN param {name}.{prop.Name} not localized: {pDesc}");
                    if (name == "server_task_release" && prop.Name == "verified")
                        checkedTaskReleaseVerified = true;

                    if (name == "console_batch" && prop.Name == "steps"
                        && prop.Value.TryGetProperty("items", out var itemsEl)
                        && itemsEl.TryGetProperty("properties", out var stepProps))
                    {
                        foreach (var sp in stepProps.EnumerateObject())
                        {
                            string sDesc = sp.Value.GetProperty("description").GetString() ?? string.Empty;
                            Assert.IsTrue(cjkRegex.IsMatch(sDesc), $"zh-CN console_batch.steps.{sp.Name} not localized: {sDesc}");
                        }
                    }
                }
            }
        }
        Assert.IsTrue(checkedTaskReleaseVerified, "Expected to verify server_task_release.verified parameter localization.");

        var prompts = McpPrompts.Create();
        Assert.AreEqual(4, prompts.Count);
        foreach (var p in prompts)
        {
            string pDesc = p.ProtocolPrompt.Description ?? string.Empty;
            Assert.IsTrue(cjkRegex.IsMatch(pDesc), $"zh-CN Prompt {p.ProtocolPrompt.Name} description not localized: {pDesc}");
            if (p.ProtocolPrompt.Arguments is { Count: > 0 } pArgs)
            {
                foreach (var arg in pArgs)
                    Assert.IsTrue(cjkRegex.IsMatch(arg.Description ?? string.Empty), $"zh-CN Prompt {p.ProtocolPrompt.Name}.{arg.Name} arg not localized.");
            }
        }
        Assert.IsTrue(cjkRegex.IsMatch(McpPrompts.ComputerUseWorkflow("TestVM").Text));

        var resources = CoreResources.Create();
        Assert.AreEqual(2, resources.Count);
        foreach (var r in resources)
        {
            Assert.IsTrue(cjkRegex.IsMatch(r.ProtocolResource?.Title ?? string.Empty), $"zh-CN Resource title not localized: {r.ProtocolResource?.Title}");
            Assert.IsTrue(cjkRegex.IsMatch(r.ProtocolResource?.Description ?? string.Empty), $"zh-CN Resource description not localized: {r.ProtocolResource?.Description}");
        }
    }

    [TestMethod]
    public void CliHelpContainsAllFlagsAndCoreGroupAndLGetNeverCallsFormatKeys()
    {
        string? repoRoot = FindRepoRoot();
        Assert.IsNotNull(repoRoot, "Failed to locate ExHyperV repository root.");

        string[] requiredFlags =
        [
            "--transport", "--url", "--toolsets", "--profile", "--read-only",
            "--text-only-vision", "--allowed-iso-paths", "--vm-allowlist", "--lang",
            "--help", "--version", "--verify-contracts", "--contract-fingerprint", "--api-catalog",
            "core"
        ];

        foreach (string culture in new[] { "en-US", "zh-CN" })
        {
            using var _ = WithCulture(culture);
            string help = L.Get("Cli_Help");
            foreach (string token in requiredFlags)
                Assert.Contains(token, help, $"Cli_Help ({culture}) missing expected token '{token}'.");
        }

        var en = LoadResxEntries(Path.Combine(repoRoot, "src", "ExHyperV.Mcp", "Localization", "Strings.resx"));
        var lGetCallRegex = new Regex(@"\bL\.Get\(\s*""([^""]+)""\s*\)", RegexOptions.CultureInvariant);
        string mcpDir = Path.Combine(repoRoot, "src", "ExHyperV.Mcp");

        foreach (string csFile in Directory.EnumerateFiles(mcpDir, "*.cs", SearchOption.AllDirectories))
        {
            if (csFile.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || csFile.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            string text = File.ReadAllText(csFile);
            foreach (Match match in lGetCallRegex.Matches(text))
            {
                string key = match.Groups[1].Value;
                Assert.IsTrue(en.TryGetValue(key, out string? value), $"L.Get(\"{key}\") in {Path.GetRelativePath(repoRoot, csFile)} references missing resource key.");
                Assert.AreEqual(0, ExtractPlaceholderIndices(value!).Length,
                    $"L.Get(\"{key}\") in {Path.GetRelativePath(repoRoot, csFile)} calls a format key with placeholders; use L.Format instead.");
            }
        }
    }
}
