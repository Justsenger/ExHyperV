using System.Diagnostics;
using System.Runtime.CompilerServices;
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

    [TestMethod]
    public void McpBuildPublishesToStageBeforeDeliveringOutput()
    {
        string script = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "ExHyperV.Mcp", "Build.ps1"));
        int protection = script.IndexOf("$scriptDirectory.StartsWith(\"$normalizedOut\\\", $comparison)", StringComparison.Ordinal);
        int toolchain = script.IndexOf("$vswhere =", StringComparison.Ordinal);
        int stage = script.IndexOf("[IO.Directory]::CreateDirectory($stage)", StringComparison.Ordinal);
        int publish = script.IndexOf("& $msbuild", StringComparison.Ordinal);
        int successCheck = script.IndexOf("if ($LASTEXITCODE -ne 0)", StringComparison.Ordinal);
        int delivery = script.IndexOf("CreateDirectory($OutputDirectory)", StringComparison.Ordinal);
        int copy = script.IndexOf("Copy-Item -LiteralPath $_.FullName -Destination $OutputDirectory", StringComparison.Ordinal);

        Assert.IsTrue(protection >= 0 && protection < toolchain && toolchain < stage && stage < publish &&
            publish < successCheck && successCheck < delivery && delivery < copy,
            "MCP build must protect the output path, publish to a stage, and check success before delivery.");
        StringAssert.Contains(script, "$normalizedOut.StartsWith(\"$scriptDirectory\\\", $comparison)");
        StringAssert.Contains(script, "exhyperv-mcp-stage-$([guid]::NewGuid())");
        StringAssert.Contains(script, "$stage = Join-Path $build 'publish'");
        string publishCommand = script[publish..successCheck];
        StringAssert.Contains(publishCommand, "/t:Publish");
        StringAssert.Contains(publishCommand, "/p:PublishDir=$stage");
        StringAssert.Contains(publishCommand, "/p:RestoreLockedMode=true");
        StringAssert.Contains(script, "$isManagedOutput = $normalizedOut.StartsWith(\"$cache\\\", $comparison)");

        var removalCommands = Regex.Matches(script, @"\bRemove-Item\b[^\r\n]*");
        Assert.AreEqual(2, removalCommands.Count, "Only managed output and stage cleanup may remove files.");
        Assert.IsTrue(removalCommands[0].Index > delivery, "Output cleanup must follow successful publish.");
        StringAssert.Matches(script, new Regex(
            @"if \(\$isManagedOutput\)\s*\{\s*Get-ChildItem -LiteralPath \$OutputDirectory -Force \| Remove-Item -Recurse -Force\s*\}"));
        StringAssert.Matches(script, new Regex(@"finally\s*\{\s*Remove-Item -LiteralPath \$build -Recurse -Force\s*\}"));
    }

    [TestMethod]
    [DataRow(".")]
    [DataRow("src")]
    [DataRow("src/ExHyperV.Mcp")]
    [DataRow("src/ExHyperV.Mcp/Api")]
    public async Task McpBuildRejectsProtectedOutputWithoutChangingFiles(string relativeOutput)
    {
        // Run the real script in a disposable layout so a regression cannot delete the checkout.
        string scriptPath = Path.Combine("src", "ExHyperV.Mcp", "Build.ps1");
        DirectoryInfo repo = Directory.CreateTempSubdirectory("exhyperv-mcp-build-");
        try
        {
            string script = Path.Combine(repo.FullName, scriptPath);
            string api = Path.Combine(repo.FullName, "src", "ExHyperV.Mcp", "Api");
            Directory.CreateDirectory(api);
            File.Copy(Path.Combine(FindRepoRoot(), scriptPath), script);
            File.WriteAllText(Path.Combine(repo.FullName, "repo.txt"), "repo");
            File.WriteAllText(Path.Combine(repo.FullName, "src", "source.txt"), "source");
            File.WriteAllText(Path.Combine(api, "api.txt"), "api");
            string[] before = SnapshotFixture(repo.FullName);

            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(powershell)
            {
                WorkingDirectory = repo.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                "-Runtime", "win-x64", "-OutputDirectory", Path.GetFullPath(Path.Combine(repo.FullName, relativeOutput)) })
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                Assert.Fail("MCP build did not promptly reject the protected output path.");
            }

            string output = await stdout + await stderr;
            Assert.AreNotEqual(0, process.ExitCode, output);
            StringAssert.Contains(output, "Protected output directory");
            CollectionAssert.AreEqual(before, SnapshotFixture(repo.FullName),
                "Rejecting a protected path must leave the fixture unchanged.");
        }
        finally
        {
            repo.Delete(recursive: true);
        }
    }

    private static string[] SnapshotFixture(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Directory.Exists(path)
                ? Path.GetRelativePath(root, path) + "/"
                : Path.GetRelativePath(root, path) + "=" + Convert.ToBase64String(File.ReadAllBytes(path)))
            .ToArray();

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (string? start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Path.GetDirectoryName(sourceFile) })
        {
            if (string.IsNullOrEmpty(start))
                continue;
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "src", "ExHyperV.Mcp", "ExHyperV.Mcp.csproj")))
                    return dir.FullName;
            }
        }
        Assert.Fail("Failed to locate ExHyperV repository root.");
        return string.Empty;
    }
}
