using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.Mcp.Api;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class McpArchitectureTests
{
    private static readonly string[] ForbiddenReferences =
    [
        "ExHyperV.Server",
        "ExHyperV.App",
        "Microsoft.WindowsAppSDK",
        "System.Management.Automation"
    ];

    [TestMethod]
    public void McpProjectAndAssemblyRespectDependencyAndEmbeddingBoundaries()
    {
        string repoRoot = FindRepoRoot();
        string csprojPath = Path.Combine(repoRoot, "src", "ExHyperV.Mcp", "ExHyperV.Mcp.csproj");
        string csprojText = File.ReadAllText(csprojPath);

        Assert.IsFalse(csprojText.Contains("<Compile Include=", StringComparison.OrdinalIgnoreCase),
            "ExHyperV.Mcp.csproj must not use <Compile Include=> source linking.");

        var csprojXml = XDocument.Load(csprojPath);
        foreach (string forbidden in ForbiddenReferences)
        {
            Assert.IsFalse(csprojText.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                $"ExHyperV.Mcp.csproj must not reference forbidden dependency '{forbidden}'.");
        }

        foreach (var embedded in csprojXml.Descendants("EmbeddedResource"))
        {
            string include = (string?)embedded.Attribute("Include") ?? string.Empty;
            Assert.IsFalse(include.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase),
                $"ExHyperV.Mcp.csproj must not embed PowerShell scripts: {include}");
        }

        var assembly = typeof(ApiCatalog).Assembly;
        var referencedNames = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        foreach (string forbidden in ForbiddenReferences)
        {
            Assert.IsFalse(referencedNames.Any(n => string.Equals(n, forbidden, StringComparison.OrdinalIgnoreCase)),
                $"Compiled ExHyperV.Mcp assembly must not reference '{forbidden}'.");
        }

        var resourceNames = assembly.GetManifestResourceNames();
        Assert.IsFalse(resourceNames.Any(r => r.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)),
            $"Compiled ExHyperV.Mcp assembly must not embed .ps1 scripts: {string.Join(", ", resourceNames)}");
    }

    [TestMethod]
    public void AllMcpSourceFilesMatchDirectoryNamespacesOneToOne()
    {
        string repoRoot = FindRepoRoot();
        string mcpDir = Path.Combine(repoRoot, "src", "ExHyperV.Mcp");
        var nsRegex = new Regex(@"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)\s*[;{]", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        int checkedFiles = 0;
        foreach (string csFile in Directory.EnumerateFiles(mcpDir, "*.cs", SearchOption.AllDirectories))
        {
            if (csFile.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || csFile.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;

            string relPath = Path.GetRelativePath(mcpDir, csFile);
            if (string.Equals(relPath, "Program.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            string? relDir = Path.GetDirectoryName(relPath);
            string expectedNamespace = string.IsNullOrEmpty(relDir)
                ? "ExHyperV.Mcp"
                : "ExHyperV.Mcp." + relDir.Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.');

            string content = File.ReadAllText(csFile);
            var matches = nsRegex.Matches(content);
            Assert.AreEqual(1, matches.Count, $"Expected exactly one namespace declaration in {relPath}.");
            Assert.AreEqual(expectedNamespace, matches[0].Groups[1].Value,
                $"Namespace mismatch in {relPath}: expected '{expectedNamespace}', found '{matches[0].Groups[1].Value}'.");
            checkedFiles++;
        }

        Assert.IsTrue(checkedFiles >= 30, $"Expected >= 30 MCP source files checked, got {checkedFiles}.");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "ExHyperV.Mcp", "ExHyperV.Mcp.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        Assert.Fail("Failed to locate ExHyperV repository root.");
        return string.Empty;
    }
}
