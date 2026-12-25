using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.Properties;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class CoreLocalizationTests
{
    private static readonly Regex SemanticKeyRegex = new(@"^[A-Z][A-Za-z0-9]+_[A-Z][A-Za-z0-9_]+$", RegexOptions.Compiled);
    private static readonly Regex HashSuffixRegex = new(@"_[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly Regex CjkRegex = new(@"[\u3400-\u9FFF\uF900-\uFAFF]", RegexOptions.Compiled);
    private static readonly Regex ForbiddenPunctRegex = new(@"[;\uFF1B\u00B7]", RegexOptions.Compiled);
    private static readonly Regex AllowedSemicolonRegex = new(@"\*\.\w+;|&\w+;", RegexOptions.Compiled);
    private static readonly Regex PlaceholderRegex = new(@"(?<!\{)\{(\d+)(?:[:,][^}]*)?\}(?!\})", RegexOptions.Compiled);
    private static readonly Regex SrMemberUseRegex = new(@"\bSR\.([A-Z][A-Za-z0-9_]+)\b", RegexOptions.Compiled);
    private static readonly Regex RawSrLiteralRegex = new(@"\bSR\.(?:Get|Format)\s*\(\s*""", RegexOptions.Compiled);

    private static string FindCoreDirectory()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
            {
                string core = Path.Combine(folder.FullName, "src", "ExHyperV.Core");
                if (File.Exists(Path.Combine(core, "ExHyperV.Core.csproj"))) return core;
            }
        }
        throw new DirectoryNotFoundException("Could not locate the ExHyperV.Core source directory.");
    }

    private static Dictionary<string, string> LoadResx(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var doc = XDocument.Load(path);
        foreach (var data in doc.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
        {
            string? name = (string?)data.Attribute("name");
            Assert.IsFalse(string.IsNullOrEmpty(name), $"Empty resource key in {path}");
            Assert.IsTrue(map.TryAdd(name!, data.Element("value")?.Value ?? string.Empty),
                $"Duplicate resource key '{name}' in {path}");
        }
        return map;
    }

    private static IEnumerable<string> CoreSourceFiles(string coreRoot) =>
        Directory.EnumerateFiles(coreRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                string rel = Path.GetRelativePath(coreRoot, path);
                string[] parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(p => p is "bin" or "obj" or "external")) return false;
                if (parts[0] == "Contracts" && parts[1] != "Generator") return false;
                string fn = Path.GetFileName(path);
                return fn is not ("SR.cs" or "SR.Keys.cs");
            });

    [TestMethod]
    public void RuntimeStringsResxTablesAreSymmetricSemanticAndClean()
    {
        string coreRoot = FindCoreDirectory();
        var en = LoadResx(Path.Combine(coreRoot, "Properties", "RuntimeStrings.resx"));
        var zh = LoadResx(Path.Combine(coreRoot, "Properties", "RuntimeStrings.zh-CN.resx"));

        Assert.IsNotEmpty(en);
        CollectionAssert.AreEquivalent(en.Keys.ToList(), zh.Keys.ToList(),
            "RuntimeStrings.resx and RuntimeStrings.zh-CN.resx must have identical key sets.");

        var ciKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string enVal) in en)
        {
            Assert.IsTrue(SemanticKeyRegex.IsMatch(key), $"Non-semantic resource key: {key}");
            Assert.IsFalse(HashSuffixRegex.IsMatch(key), $"Hash-like suffix in resource key: {key}");
            Assert.IsTrue(ciKeys.Add(key), $"Case-insensitive key collision: {key}");

            string zhVal = zh[key];
            Assert.IsFalse(string.IsNullOrWhiteSpace(enVal), $"Empty English value for key: {key}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(zhVal), $"Empty zh-CN value for key: {key}");
            Assert.IsFalse(CjkRegex.IsMatch(enVal), $"Unexpected CJK in neutral English key '{key}': {enVal}");

            if (ForbiddenPunctRegex.IsMatch(enVal))
                Assert.IsTrue(AllowedSemicolonRegex.IsMatch(enVal), $"Forbidden punctuation in English key '{key}': {enVal}");
            if (ForbiddenPunctRegex.IsMatch(zhVal))
                Assert.IsTrue(AllowedSemicolonRegex.IsMatch(zhVal), $"Forbidden punctuation in zh-CN key '{key}': {zhVal}");

            int[] enPh = PlaceholderRegex.Matches(enVal).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order().ToArray();
            int[] zhPh = PlaceholderRegex.Matches(zhVal).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order().ToArray();
            CollectionAssert.AreEqual(zhPh, enPh, $"Placeholder mismatch for key '{key}': zh=[{string.Join(",", zhPh)}] en=[{string.Join(",", enPh)}]");
        }
    }

    [TestMethod]
    public void EveryRuntimeStringKeyHasStronglyTypedAccessorAndActiveReference()
    {
        string coreRoot = FindCoreDirectory();
        var en = LoadResx(Path.Combine(coreRoot, "Properties", "RuntimeStrings.resx"));

        const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var srMembers = typeof(SR).GetProperties(Flags).Select(p => p.Name)
            .Concat(typeof(SR).GetMethods(Flags).Where(m => !m.IsSpecialName).Select(m => m.Name))
            .ToHashSet(StringComparer.Ordinal);

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in CoreSourceFiles(coreRoot))
        {
            string text = File.ReadAllText(file);
            Assert.IsFalse(RawSrLiteralRegex.IsMatch(text),
                $"Raw string literal passed to SR.Get/SR.Format in {file}. Use strongly-typed SR.<Key> instead.");
            foreach (Match match in SrMemberUseRegex.Matches(text))
            {
                string member = match.Groups[1].Value;
                if (en.ContainsKey(member))
                    referenced.Add(member);
            }
        }

        var missingAccessors = en.Keys.Where(k => !srMembers.Contains(k)).ToList();
        Assert.IsEmpty(missingAccessors, $"Missing SR.Keys.cs accessors: {string.Join(", ", missingAccessors.Take(10))}");

        var unused = en.Keys.Where(k => !referenced.Contains(k)).ToList();
        Assert.IsEmpty(unused, $"Unused RuntimeStrings keys: {string.Join(", ", unused.Take(10))}");
    }

    [TestMethod]
    public void RuntimeStringsSwitchDynamicallyBetweenEnglishAndSimplifiedChinese()
    {
        var previousOverride = SR.Culture;
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            SR.Culture = null;

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            Assert.AreEqual("虚拟机 GUID 不能为空。", SR.Common_VmGuidRequired);
            Assert.AreEqual("虚拟处理器编号", VmProcessorMetricFields.Index.Name);
            Assert.AreEqual("处理器", VmProcessorMetricFields.Index.Category);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
            Assert.AreEqual("虚拟机 GUID 不能为空。", SR.Common_VmGuidRequired);
            Assert.AreEqual("虚拟处理器编号", VmProcessorMetricFields.Index.Name);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.AreEqual("VM GUID cannot be empty.", SR.Common_VmGuidRequired);
            Assert.AreEqual("Virtual processor number", VmProcessorMetricFields.Index.Name);
            Assert.AreEqual("Processor", VmProcessorMetricFields.Index.Category);
            Assert.AreEqual("Invalid offline registry path: C:\\test", SR.Gpu_OfflineRegistryPathInvalid("C:\\test"));

            SR.Culture = CultureInfo.GetCultureInfo("zh-CN");
            Assert.AreEqual("虚拟机 GUID 不能为空。", SR.Common_VmGuidRequired);
        }
        finally
        {
            SR.Culture = previousOverride;
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }
}
