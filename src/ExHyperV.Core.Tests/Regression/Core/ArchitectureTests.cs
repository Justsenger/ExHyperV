using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Reflection;
using System.IO.Compression;
using ExHyperV.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class ArchitectureTests
{
    [TestMethod]
    public void HypervisorProbesDoNotGateArm64OnWindowsRevisionOrInferRootFromServices()
    {
        // x64 的委托测试无法触发仅针对 ARM64 26100 的提前返回，额外检查两套平台代码。
        string core = Path.Combine(FindRepositoryRoot(), "src", "ExHyperV.Core");
        foreach (string file in new[] { "HypervisorAddressWidthInfo.cs", "HypervisorPlatformInfo.cs" })
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(core, "Infrastructure", "Hardware", file)));
            var calls = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>();
            Assert.IsFalse(calls.Any(call => call.Expression is MemberAccessExpressionSyntax access &&
                access.Name.Identifier.ValueText == "IsWindowsVersionAtLeast" && call.ArgumentList.Arguments.Count == 4), file);
        }

        var scheduler = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(core, "Management", "Host", "Scheduler", "HyperVSchedulerService.cs")));
        Assert.IsFalse(scheduler.GetRoot().DescendantTokens().Any(token =>
            token.ValueText.Contains("hvhost", StringComparison.OrdinalIgnoreCase)));
        var platform = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(core, "Infrastructure", "Hardware", "HypervisorPlatformInfo.cs")));
        Assert.IsFalse(platform.GetRoot().DescendantTokens().Any(token => token.ValueText == "WHvGetCapability" ||
            token.ValueText.Contains("Win32_ComputerSystem", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void AllTestClassesHaveValidSuiteCategoryAndMethodPlacement()
    {
        const BindingFlags declaredMethods = BindingFlags.DeclaredOnly | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var type in typeof(ArchitectureTests).Assembly.GetTypes())
        {
            bool isTestClass = type.IsDefined(typeof(TestClassAttribute), inherit: false);
            var firstTestMethod = type.GetMethods(declaredMethods)
                .FirstOrDefault(method => method.IsDefined(typeof(TestMethodAttribute), inherit: false));
            if (firstTestMethod is null)
            {
                Assert.IsFalse(isTestClass, $"{type.FullName} has [TestClass] but no [TestMethod].");
                continue;
            }

            Assert.IsTrue(isTestClass, $"{type.FullName}.{firstTestMethod.Name} requires [TestClass] on its declaring type.");

            var categories = type.GetCustomAttributes<TestCategoryAttribute>(inherit: false)
                .SelectMany(attribute => attribute.TestCategories)
                .ToHashSet(StringComparer.Ordinal);
            bool isWindowsIntegration = type == typeof(WindowsIntegrationTests)
                || type == typeof(WmiInteropTests)
                || type == typeof(DesktopConsoleGraphicsTests)
                || type == typeof(HvRdpVmConnectNegotiationTests);
            string requiredCategory = isWindowsIntegration ? "WindowsIntegration" : "Regression";
            string otherSuiteCategory = isWindowsIntegration ? "Regression" : "WindowsIntegration";
            Assert.IsTrue(categories.Contains(requiredCategory),
                $"{type.FullName} must declare [TestCategory(\"{requiredCategory}\")].");
            Assert.IsFalse(categories.Contains(otherSuiteCategory),
                $"{type.FullName} must not declare [TestCategory(\"{otherSuiteCategory}\")].");
        }
    }

    [TestMethod]
    public void AllPInvokes_UseLibraryImportWithoutLegacyDllImport()
    {
        var scan = InteropScan.Value;
        Assert.IsEmpty(scan.Violations, string.Join(Environment.NewLine, scan.Violations));
        Assert.IsNotEmpty(scan.Imports);
    }

    [TestMethod]
    public void SystemLibraryImports_ResolveRealExportedEntryPoints()
    {
        if (!OperatingSystem.IsWindows()) return;

        var errors = new List<string>();
        var imports = InteropScan.Value.Imports;
        Assert.IsNotEmpty(imports);
        foreach (var group in imports.GroupBy(item => item.Library, StringComparer.OrdinalIgnoreCase))
        {
            string library = group.Key;
            if (library is "ExHyperV.FreeRdp" or "ExHyperV.FreeRdp.dll") continue;
            if (library != Path.GetFileName(library) || string.IsNullOrWhiteSpace(library))
            {
                errors.Add($"{group.First().Location} expected a system library name, found '{library}'");
                continue;
            }
            if (!NativeLibrary.TryLoad(library, typeof(ArchitectureTests).Assembly, DllImportSearchPath.System32, out nint handle))
            {
                // Some Windows editions ship without the Hyper-V or Media Foundation components.
                if (library is ("vid.dll" or "computecore.dll" or "computenetwork.dll" or "WinHvPlatform.dll" or "mfplat.dll")
                    && !File.Exists(Path.Combine(Environment.SystemDirectory, library))) continue;
                errors.Add($"{group.First().Location} cannot load {library} from System32");
                continue;
            }
            try
            {
                foreach (var item in group)
                    if (!NativeLibrary.TryGetExport(handle, item.EntryPoint, out _))
                        errors.Add($"{item.Location} missing export {library}!{item.EntryPoint}");
            }
            finally { NativeLibrary.Free(handle); }
        }
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
    }

    private sealed record NativeImport(string Library, string EntryPoint, string Location);
    private static readonly Lazy<(List<NativeImport> Imports, List<string> Violations)> InteropScan = new(ScanInterop);

    private static (List<NativeImport>, List<string>) ScanInterop()
    {
        string src = Path.Combine(FindRepositoryRoot(), "src");
        var imports = new List<NativeImport>();
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string path = Path.GetRelativePath(src, file).Replace('\\', '/');
            if (path.Split('/').Any(part => part is "bin" or "obj" or ".cache" or "Contracts")) continue;
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file);
            // Audit every build configuration. Remove only directive spans, keeping source line numbers.
            if (tree.GetRoot().ContainsDirectives)
            {
                var changes = tree.GetRoot().DescendantTrivia()
                    .Where(t => t.Kind() is SyntaxKind.IfDirectiveTrivia or SyntaxKind.ElifDirectiveTrivia
                        or SyntaxKind.ElseDirectiveTrivia or SyntaxKind.EndIfDirectiveTrivia)
                    .Select(t => new TextChange(t.Span, string.Empty));
                tree = tree.WithChangedText(tree.GetText().WithChanges(changes));
            }
            string Location(SyntaxNode node) => $"{path}({tree.GetLineSpan(node.Span).StartLinePosition.Line + 1})";

            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                switch (node)
                {
                    case MethodDeclarationSyntax method when IsStaticExtern(method.Modifiers):
                    case LocalFunctionStatementSyntax local when IsStaticExtern(local.Modifiers):
                        violations.Add($"{Location(node)} external static method");
                        break;
                    case UsingDirectiveSyntax { Alias: not null, Name: { } name }
                        when ImportKind(name) is nameof(DllImportAttribute) or nameof(LibraryImportAttribute):
                        violations.Add($"{Location(node)} use the interop attribute name directly so the export is audited");
                        break;
                    case AttributeSyntax attribute when ImportKind(attribute.Name) == nameof(DllImportAttribute):
                        violations.Add($"{Location(node)} legacy native import");
                        break;
                    case AttributeSyntax attribute when ImportKind(attribute.Name) == nameof(LibraryImportAttribute):
                        if (attribute.Parent?.Parent is not MethodDeclarationSyntax declaration
                            || attribute.ArgumentList is not { Arguments.Count: > 0 } args)
                        {
                            violations.Add($"{Location(node)} invalid native import");
                            break;
                        }
                        var entry = args.Arguments.FirstOrDefault(arg => arg.NameEquals?.Name.Identifier.ValueText == "EntryPoint");
                        string? library = StringLiteral(args.Arguments[0].Expression);
                        string? symbol = entry == null ? declaration.Identifier.ValueText : StringLiteral(entry.Expression);
                        if (string.IsNullOrEmpty(library) || string.IsNullOrEmpty(symbol))
                            violations.Add($"{Location(node)} expected literal native library and entry point names");
                        else
                            imports.Add(new(library, symbol, Location(node)));
                        break;
                }
            }
        }
        return (imports, violations);

        static bool IsStaticExtern(SyntaxTokenList modifiers) =>
            modifiers.Any(SyntaxKind.ExternKeyword) && modifiers.Any(SyntaxKind.StaticKeyword);
        static string ImportKind(NameSyntax name)
        {
            string identifier = name.GetLastToken().ValueText;
            return identifier.EndsWith("Attribute", StringComparison.Ordinal) ? identifier : identifier + "Attribute";
        }
        static string? StringLiteral(ExpressionSyntax expression) =>
            expression is LiteralExpressionSyntax { Token.Value: string value } ? value : null;
    }

    [TestMethod]
    public void Core_DoesNotReferenceDesktopUiAssemblies()
    {
        string[] forbidden = ["ExHyperV", "ExHyperV.App", "Wpf.Ui", "Wpf.Ui.Tray", "Wpf.Ui.Abstractions",
            "ExHyperV.WinUI3", "Microsoft.WinUI", "Microsoft.UI.Xaml", "Microsoft.InteractiveExperiences.Projection", "PresentationFramework", "PresentationCore", "WindowsBase", "System.Windows.Forms"];
        // ExHyperV (desktop host) intentionally accesses internal ConsoleIpc types merged into Core (commit d3e1af56).
        string[] forbiddenFriends = forbidden.Where(name => !string.Equals(name, "ExHyperV", StringComparison.OrdinalIgnoreCase)).ToArray();
        var references = typeof(VmIpService).Assembly.GetReferencedAssemblies().Select(a => a.Name);
        Assert.IsFalse(references.Any(name => name != null && (name.StartsWith("Microsoft.WindowsApp", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Microsoft.UI.", StringComparison.OrdinalIgnoreCase))));
        var friends = typeof(VmIpService).Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(friend => new AssemblyName(friend.AssemblyName).Name);
        CollectionAssert.AreEqual(Array.Empty<string>(), friends.Intersect(forbiddenFriends, StringComparer.OrdinalIgnoreCase).ToArray(),
            "Core must not grant unexpected desktop UI assemblies access to its internals.");
        CollectionAssert.AreEqual(Array.Empty<string>(), references.Intersect(forbidden, StringComparer.OrdinalIgnoreCase).ToArray(),
            "Core must remain consumable without a desktop UI.");
    }

    [TestMethod]
    public void Core_DoesNotDependOnWindowsAppSdkPackages()
    {
        string deps = Path.ChangeExtension(typeof(ArchitectureTests).Assembly.Location, ".deps.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(deps));
        string targetName = document.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        var target = document.RootElement.GetProperty("targets").GetProperty(targetName);
        var core = target.EnumerateObject().Single(package => package.Name.StartsWith("ExHyperV.Core/", StringComparison.Ordinal));
        var pending = new Stack<string>([core.Name]);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryPop(out string? packageId))
        {
            if (!visited.Add(packageId)) continue;
            Assert.IsFalse(packageId.StartsWith("Microsoft.WindowsAppSDK", StringComparison.OrdinalIgnoreCase), packageId);
            if (target.TryGetProperty(packageId, out var package) && package.TryGetProperty("dependencies", out var dependencies))
                foreach (var dependency in dependencies.EnumerateObject())
                    pending.Push($"{dependency.Name}/{dependency.Value.GetString()}");
        }
    }

    [TestMethod]
    public void Core_DoesNotEmbedPowerShellScriptsOrReferenceAutomation()
    {
        var assembly = typeof(VmIpService).Assembly;
        using var file = File.OpenRead(assembly.Location);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
        {
            string literal = metadata.GetUserString(handle);
            Assert.IsFalse(literal.Contains("$ErrorActionPreference", StringComparison.OrdinalIgnoreCase)
                || literal.Contains("powershell.exe -", StringComparison.OrdinalIgnoreCase),
                "Core contains a PowerShell installer or launcher literal.");
        }
        var embeddedPs = assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        CollectionAssert.AreEqual(Array.Empty<string>(), embeddedPs,
            "Core must not embed PowerShell scripts.");

        var references = assembly.GetReferencedAssemblies().Select(a => a.Name);
        CollectionAssert.AreEqual(Array.Empty<string>(),
            references.Where(name => string.Equals(name, "System.Management.Automation", StringComparison.OrdinalIgnoreCase)).ToArray(),
            "Core must not reference System.Management.Automation.");
    }

    [TestMethod]
    public void PciDatabase_IsAvailableAsAnEmbeddedResource()
    {
        using var stream = typeof(VmIpService).Assembly.GetManifestResourceStream("ExHyperV.Assets.pci.ids");
        Assert.IsNotNull(stream);
        using var reader = new StreamReader(stream);
        StringAssert.Contains(reader.ReadToEnd(), "8086  Intel Corporation");
    }

    [TestMethod]
    public void ConsolePackage_UsesManagedEngineWithoutEmbeddedArchives()
    {
        var core = typeof(VmIpService).Assembly;
        Assert.IsTrue(core.GetReferencedAssemblies().Any(a => a.Name == "HvRDP"));
        Assert.IsFalse(core.GetManifestResourceNames().Any(n =>
            n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".zip.br", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ManagementModelsAndVmcx_DoNotDependOnServices()
    {
        string root = FindRepositoryRoot();
        string coreRoot = Path.Combine(root, "src", "ExHyperV.Core");
        string management = Path.Combine(coreRoot, "Management");
        string common = Path.Combine(coreRoot, "Common");
        string contractsGenerator = Path.Combine(coreRoot, "Contracts", "Generator") + Path.DirectorySeparatorChar;
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(coreRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.StartsWith(contractsGenerator, StringComparison.OrdinalIgnoreCase))
                continue;
            bool inManagement = file.StartsWith(management + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            bool inCommon = file.StartsWith(common + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file);
            var nodes = tree.GetRoot().DescendantNodes().ToArray();
            bool isLowerLayer = nodes.OfType<BaseNamespaceDeclarationSyntax>().Select(NamespaceName).Any(name =>
                name is "ExHyperV.Models" or "ExHyperV.Vmcx"
                || name.StartsWith("ExHyperV.Models.", StringComparison.Ordinal)
                || name.StartsWith("ExHyperV.Vmcx.", StringComparison.Ordinal)
                || (inCommon && (name is "ExHyperV.Tools" || name.StartsWith("ExHyperV.Tools.", StringComparison.Ordinal))));
            if (!inManagement && !isLowerLayer)
                continue;

            foreach (var directive in nodes.OfType<UsingDirectiveSyntax>())
            {
                if (directive.Name is { } name && IsServicesNamespace(name))
                    Report(directive, "Services namespace import");
            }

            if (!isLowerLayer)
                continue;

            foreach (var node in nodes)
            {
                if ((node is QualifiedNameSyntax { Right.Identifier.ValueText: "Services" }
                     or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Services" }) && IsServicesNamespace(node)
                    || node is QualifiedNameSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "Services" } }
                        or MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Services" } })
                    Report(node, "Services reference in lower-layer code");
            }

            void Report(SyntaxNode node, string issue)
            {
                int line = tree.GetLineSpan(node.Span).StartLinePosition.Line + 1;
                violations.Add($"{Path.GetRelativePath(root, file)}({line}) {issue}");
            }
        }

        Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));

        static string SyntaxName(SyntaxNode node) => string.Concat(node.DescendantTokens().Select(token => token.ValueText));
        static bool IsServicesNamespace(SyntaxNode node) => SyntaxName(node) is "ExHyperV.Services" or "global::ExHyperV.Services";
        static string NamespaceName(BaseNamespaceDeclarationSyntax declaration) => string.Join('.',
            declaration.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(part => SyntaxName(part.Name)));
    }

    [TestMethod]
    public void SourceFileLineCounts_StayWithinBudgets()
    {
        string root = FindRepositoryRoot();
        string src = Path.Combine(root, "src");
        var legacyCaps = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ExHyperV.App/UI/Pages/Host/HostNetworkOverviewView.Interactive.cs"] = 2500,
            ["ExHyperV.App/UI/Pages/VirtualMachines/Console/ConsoleWindow.Display.cs"] = 2100,
            ["ExHyperV.Core/Management/VirtualMachines/Workspace/VmWorkspaceFixtureCatalog.cs"] = 2100
        };
        var splitFiles = new Regex(@"^(VmImportService|VmQueryService|GpuWindowsPlanMergerAndExecutor).*\.cs$");
        var violations = new List<string>();
        foreach (string project in new[] { "ExHyperV.Core", "ExHyperV.App", "ExHyperV.Server", "ExHyperV.Mcp" })
        {
            string projectRoot = Path.Combine(src, project);
            foreach (string file in Directory.EnumerateFiles(projectRoot, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
                if (relative.Split('/').Any(part => part is "bin" or "obj" or ".cache")
                    || relative.StartsWith("Contracts/", StringComparison.Ordinal)
                    || relative is "Properties/SR.Keys.cs" or "UI/Schema/UiSchemaCatalog.g.cs")
                    continue;
                int budget = splitFiles.IsMatch(Path.GetFileName(file)) ? 800
                    : project == "ExHyperV.App" && relative.StartsWith("Backend/", StringComparison.Ordinal) ? 500
                    : legacyCaps.GetValueOrDefault(project + "/" + relative, 1850);
                Check(file, budget);
            }
        }
        foreach (string file in Directory.EnumerateFiles(Path.Combine(src, "ExHyperV.WoW", "scripts"), "*.js", SearchOption.AllDirectories))
            Check(file, 1500);

        Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));

        void Check(string file, int budget)
        {
            int lines = File.ReadLines(file).Count();
            if (lines > budget)
                violations.Add($"{Path.GetRelativePath(root, file)} has {lines} lines and a limit of {budget}.");
        }
    }

    [TestMethod]
    public void DeletionServices_UseSafeReparseAwareFilePrimitives()
    {
        string root = FindRepositoryRoot();
        string deletionDir = Path.Combine(root, "src", "ExHyperV.Core", "Management", "VirtualMachines", "Instances", "Deletion");
        foreach (string file in Directory.EnumerateFiles(deletionDir, "*.cs", SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFileName(file), "VmPurgeFileSafety.cs", StringComparison.OrdinalIgnoreCase))
                continue;
            string source = File.ReadAllText(file);
            Assert.IsFalse(source.Contains("SearchOption.AllDirectories", StringComparison.Ordinal),
                $"Reparse-blind recursive enumeration found in {file}");
            Assert.IsFalse(source.Contains("Directory.Delete(", StringComparison.Ordinal),
                $"Raw Directory.Delete found in {file}");
            Assert.IsFalse(source.Contains("File.Delete(", StringComparison.Ordinal),
                $"Raw File.Delete found in {file}");
        }
    }

    [TestMethod]
    public void NuGetSupplyChain_LocksAllPackageDependenciesAndScriptsUseLockedRestore()
    {
        string root = FindRepositoryRoot();
        string cachePrefix = Path.Combine(root, ".cache") + Path.DirectorySeparatorChar;
        var scanOptions = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (string csproj in Directory.EnumerateFiles(root, "*.csproj", scanOptions))
        {
            if (csproj.StartsWith(cachePrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            string xml = File.ReadAllText(csproj);
            if (!xml.Contains("<PackageReference", StringComparison.OrdinalIgnoreCase)
                && !xml.Contains("<PublishAot", StringComparison.OrdinalIgnoreCase))
                continue;

            Assert.IsTrue(xml.Contains("<RestorePackagesWithLockFile", StringComparison.OrdinalIgnoreCase),
                $"Missing RestorePackagesWithLockFile in {csproj}");
            string lockPath = Path.Combine(Path.GetDirectoryName(csproj)!, "packages.lock.json");
            Assert.IsTrue(File.Exists(lockPath) && new FileInfo(lockPath).Length > 0,
                $"Missing or empty packages.lock.json next to {csproj}");
        }

        string[] lockedRestoreScripts =
        [
            ".github/workflows/core-tests.yml",
            ".github/workflows/website.yml",
            ".github/setup/Build-Installer.ps1",
            ".github/setup/Build-NativePortable.ps1",
            ".github/build/winui-publish/CompressedResources.targets",
            "src/ExHyperV.Mcp/Build.ps1",
            "src/ExHyperV.Mcp.Tests/Test-Mcp.ps1",
            "src/ExHyperV.Server/Build.ps1",
            "src/ExHyperV.Server.Tests/Test-Server.ps1"
        ];
        foreach (string rel in lockedRestoreScripts)
        {
            string content = File.ReadAllText(Path.Combine(root, rel));
            Assert.IsTrue(content.Contains("RestoreLockedMode=true", StringComparison.OrdinalIgnoreCase),
                $"Missing RestoreLockedMode=true in {rel}");
        }

        foreach (string ext in new[] { "*.ps1", "*.targets", "*.csproj", "*.yml" })
        foreach (string file in Directory.EnumerateFiles(root, ext, scanOptions))
        {
            string rel = Path.GetRelativePath(root, file);
            if (rel.StartsWith(".cache", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("artifacts", StringComparison.OrdinalIgnoreCase))
                continue;
            string content = File.ReadAllText(file);
            Assert.IsFalse(content.Contains("NuGetAudit=false", StringComparison.OrdinalIgnoreCase),
                $"NuGetAudit=false must not be disabled in {rel}");
        }
    }

    [TestMethod]
    public void GitHubWorkflows_PinAllExternalActionsToFullShaAndIsolateReleasePatJobs()
    {
        string root = FindRepositoryRoot();
        string workflowsDir = Path.Combine(root, ".github", "workflows");
        var usesLine = new Regex(@"^\s*(?:-\s*)?uses:\s*([^\s#]+)", RegexOptions.Compiled);
        var shaPinned = new Regex(@"@[0-9a-f]{40}$", RegexOptions.Compiled);
        var jobHeader = new Regex(@"^  ([A-Za-z0-9_-]+):\s*(?:#.*)?$", RegexOptions.Compiled);

        foreach (string workflow in Directory.EnumerateFiles(workflowsDir, "*.yml"))
        {
            string[] lines = File.ReadAllLines(workflow);
            foreach (string line in lines)
            {
                var match = usesLine.Match(line);
                if (!match.Success) continue;
                string action = match.Groups[1].Value;
                if (action.StartsWith("./", StringComparison.Ordinal)) continue;
                Assert.IsTrue(shaPinned.IsMatch(action),
                    $"Unpinned GitHub Action '{action}' in {Path.GetFileName(workflow)}");
            }

            var jobLines = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            string? currentJob = null;
            bool inJobs = false;
            foreach (string line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line) && !line.StartsWith(' ') && !line.StartsWith('#'))
                    inJobs = line.StartsWith("jobs:", StringComparison.Ordinal);
                if (!inJobs) continue;
                var match = jobHeader.Match(line);
                if (match.Success)
                {
                    currentJob = match.Groups[1].Value;
                    jobLines[currentJob] = [];
                }
                else if (currentJob != null)
                {
                    jobLines[currentJob].Add(line);
                }
            }

            foreach (var (jobName, body) in jobLines)
            {
                string text = string.Join('\n', body);
                bool hasExternalPat = text.Contains("secrets.WINGET_TOKEN", StringComparison.Ordinal)
                    || text.Contains("secrets.CLOUDFLARE_API_TOKEN", StringComparison.Ordinal);
                if (hasExternalPat)
                    Assert.IsFalse(Regex.IsMatch(text, @"contents:\s*write"),
                        $"Job '{jobName}' in {Path.GetFileName(workflow)} combines external PAT secret with contents: write");
            }
        }
    }

    [TestMethod]
    public void GitHubWorkflows_PathFiltersCoverCrossProjectBuildAndTestInputs()
    {
        Assert.IsTrue(MatchesGitHubPath("docs/*.md", "docs/README.md"));
        Assert.IsFalse(MatchesGitHubPath("docs/*.md", "docs/guides/README.md"));
        Assert.IsTrue(MatchesGitHubPath("docs/**", "docs/guides/setup/README.md"));
        Assert.IsTrue(MatchesGitHubPath("docs/**/*.md", "docs/README.md"));
        Assert.IsTrue(MatchesGitHubPath("**/NuGet.Config", "NuGet.Config"));
        Assert.IsTrue(MatchesGitHubPath("*.jsx?", "page.js"));
        Assert.IsTrue(MatchesGitHubPath("*.jsx?", "page.jsx"));
        Assert.IsFalse(MatchesGitHubPath("*.jsx?", "page.jsz"));

        string root = FindRepositoryRoot();
        const string styles = "src/ExHyperV.App/Assets/Styles.xaml";
        const string appStrings = "src/ExHyperV.App/Localization/Strings.resx";
        string[] coreScanInputs =
        [
            styles,
            appStrings,
            "src/ExHyperV.App/UI/Shell/MainWindow.xaml",
            ".github/workflows/website.yml",
            ".github/setup/Build-Installer.ps1",
            ".github/build/native-portable/Portable.cpp",
            ".github/build/winui-publish/CompressedResources.targets",
            ".github/scripts/install-simplysign.sh",
            ".github/workflows/publish.yml",
            "src/ExHyperV.Server/ExHyperV.Server.csproj",
            "src/ExHyperV.Server/packages.lock.json",
            "src/ExHyperV.Mcp/Build.ps1",
            "src/ExHyperV.Mcp/Program.cs",
            "src/ExHyperV.Server/Localization/Strings.zh-CN.resx",
            "src/ExHyperV.WoW/scripts/i18n-en.js",
            "website/src/api/WebTemplate.html"
        ];
        string[] websiteInputs =
        [
            styles,
            appStrings,
            "src/ExHyperV.App/Localization/Strings.zh-CN.resx",
            "src/ExHyperV.App/UI/Schema/UiSchemaCatalog.g.cs",
            "src/ExHyperV.App/UI/Pages/VirtualMachines/Console/ConsoleWindow.xaml",
            "src/ExHyperV.Server/Localization/Strings.resx",
            "src/ExHyperV.Server/Localization/Strings.zh-CN.resx",
            "src/ExHyperV.Mcp/Localization/Strings.resx",
            "src/ExHyperV.Mcp/Localization/Strings.zh-CN.resx",
            "src/ExHyperV.Core/Contracts/Tokens.json",
            "src/ExHyperV.WoW/scripts/console-wire.js"
        ];
        // Probe the shared MSBuild and restore configuration names at both directory depths.
        string[] sharedBuildInputs =
        [
            "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "NuGet.Config", "nuget.config",
            "src/Directory.Build.props", "src/Directory.Build.targets", "src/Directory.Packages.props",
            "src/NuGet.Config", "src/nuget.config"
        ];

        AssertWorkflowCoverage("core-tests.yml", coreScanInputs.Concat(ReadCrossProjectIncludes(
            "src/ExHyperV.Core.Tests/ExHyperV.Core.Tests.csproj", "Compile")));
        AssertWorkflowCoverage("website.yml", websiteInputs);
        AssertWorkflowCoverage("server-tests.yml", sharedBuildInputs.Concat(ReadCrossProjectIncludes(
            "src/ExHyperV.Server.Tests/ExHyperV.Server.Tests.csproj", "Compile", "None")));
        AssertWorkflowCoverage("mcp-tests.yml", sharedBuildInputs);

        IEnumerable<string> ReadCrossProjectIncludes(string projectFile, params string[] itemTypes)
        {
            string projectPath = Path.Combine(root, projectFile);
            string projectDirectory = Path.GetDirectoryName(projectPath)!;
            return XDocument.Load(projectPath).Descendants()
                .Where(item => itemTypes.Contains(item.Name.LocalName, StringComparer.Ordinal))
                .SelectMany(item => ((string?)item.Attribute("Include") ?? "")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Select(include => include.Replace('\\', '/'))
                .Where(include => include.StartsWith("../", StringComparison.Ordinal))
                .Select(include => Path.GetRelativePath(root, Path.GetFullPath(include, projectDirectory)).Replace('\\', '/'));
        }

        void AssertWorkflowCoverage(string workflow, IEnumerable<string> inputs)
        {
            string yaml = File.ReadAllText(Path.Combine(root, ".github", "workflows", workflow)).ReplaceLineEndings("\n");
            string[] push = ReadWorkflowPaths(yaml, workflow, "push");
            string[] pullRequest = ReadWorkflowPaths(yaml, workflow, "pull_request");
            Assert.IsTrue(push.ToHashSet(StringComparer.Ordinal).SetEquals(pullRequest),
                $"{workflow} must use the same path filters for push and pull_request.");

            foreach (string input in inputs.Distinct(StringComparer.Ordinal))
            {
                Assert.IsTrue(IsIncluded(push, input), $"{workflow} push.paths does not cover '{input}'.");
                Assert.IsTrue(IsIncluded(pullRequest, input), $"{workflow} pull_request.paths does not cover '{input}'.");
            }
        }

        static bool IsIncluded(string[] patterns, string input)
        {
            // The last matching pattern determines inclusion when exclusions are present.
            string? lastMatch = patterns.LastOrDefault(pattern =>
                MatchesGitHubPath(pattern.StartsWith('!') ? pattern[1..] : pattern, input));
            return lastMatch != null && !lastMatch.StartsWith('!');
        }
    }

    private static string[] ReadWorkflowPaths(string yaml, string workflow, string eventName)
    {
        // Scope this reader to the trigger mapping and the two path-list forms used by these workflows.
        string triggers = Regex.Match(yaml, @"(?m)^on: *(?:#[^\n]*)?\n(?<body>(?:[ \t][^\n]*\n?| *\n|#[^\n]*\n?)*)")
            .Groups["body"].Value;
        string eventBody = Regex.Match(triggers, $@"(?m)^  {eventName}: *(?:#[^\n]*)?\n(?<body>(?: {{4}}[^\n]*\n?| *\n| *#[^\n]*\n?)*)")
            .Groups["body"].Value;
        var paths = Regex.Match(eventBody, @"(?m)^    paths: *(?<value>[^\n]*)");
        string context = $"{workflow} on.{eventName}.paths";
        Assert.IsTrue(paths.Success, $"Missing {context}.");

        const string scalar = """'(?<single>(?:[^'\n]|'')+)'|"(?<double>[^"\n]+)"|(?<plain>[^,\s#\[\]'"]+)""";
        string value = paths.Groups["value"].Value.TrimEnd();
        if (value.StartsWith('['))
        {
            var inline = Regex.Match(value, $@"^\[ *(?<items>(?:{scalar})(?: *, *(?:{scalar}))*) *,? *\] *(?:#.*)?$");
            Assert.IsTrue(inline.Success, $"Expected an inline path list in {context}.");
            return Regex.Matches(inline.Groups["items"].Value,
                $@"(?:^|,) *(?:{scalar})").Select(ReadScalar).ToArray();
        }

        Assert.IsTrue(value.Length == 0 || value.StartsWith('#'), $"Expected a path list in {context}.");
        string[] list = eventBody[(paths.Index + paths.Length)..].Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#'))
            .TakeWhile(line => line.StartsWith("      ", StringComparison.Ordinal))
            .Select(line =>
            {
                var item = Regex.Match(line, $@"^      - +(?:{scalar}) *(?:#.*)?$");
                Assert.IsTrue(item.Success, $"Invalid path list item in {context}: {line}");
                return ReadScalar(item);
            })
            .ToArray();
        Assert.IsTrue(list.Length > 0, $"Expected at least one path filter in {context}.");
        return list;

        static string ReadScalar(Match item) => item.Groups["single"].Success
            ? item.Groups["single"].Value.Replace("''", "'")
            : item.Groups["double"].Success ? item.Groups["double"].Value : item.Groups["plain"].Value;
    }

    private static bool MatchesGitHubPath(string pattern, string path)
    {
        // GitHub's ? and + repeat the preceding character or character class.
        string expression = Regex.Replace(pattern, """\*\*/|\*\*|\*|(?<atom>\\.|(\[[a-zA-Z0-9-]+\])|.)(?<repeat>[?+]?)""", token =>
        {
            string atom = token.Groups["atom"].Value;
            return token.Value switch
            {
                "**/" => "(?:[^/]+/)*",
                "**" => ".*",
                "*" => "[^/]*",
                _ => (atom.StartsWith('[') && atom.Length > 1
                    ? atom
                    : Regex.Escape(atom.StartsWith('\\') && atom.Length > 1 ? atom[1..] : atom))
                    + token.Groups["repeat"].Value
            };
        });
        return Regex.IsMatch(path, $@"\A{expression}\z", RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    [TestMethod]
    public void PortableLauncher_UsesCrossSessionExclusiveLockInsteadOfLocalMutex()
    {
        string root = FindRepositoryRoot();
        string portableCpp = File.ReadAllText(Path.Combine(root, ".github", "build", "native-portable", "Portable.cpp"));
        Assert.IsFalse(portableCpp.Contains(@"Local\\ExHyperV-Portable-", StringComparison.Ordinal),
            "Portable launcher must not use session-scoped Local\\ mutexes for cross-session orphan sweeping.");
        Assert.IsTrue(portableCpp.Contains(@"Global\\ExHyperV-Portable-", StringComparison.Ordinal),
            "Portable launcher must use host-wide Global\\ synchronization.");
        Assert.IsTrue(portableCpp.Contains("kInstanceLockFile", StringComparison.Ordinal)
            && portableCpp.Contains("tryAcquireExclusiveFile", StringComparison.Ordinal),
            "Portable launcher must hold and verify an exclusive lock file inside the extracted directory.");
        Assert.IsTrue(portableCpp.Contains("kSingleInstanceCommandPipePrefix", StringComparison.Ordinal)
            && portableCpp.Contains("TokenOwner", StringComparison.Ordinal)
            && portableCpp.Contains("SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION", StringComparison.Ordinal),
            "Portable single-instance pipe fast-forward must verify TokenOwner and use SQOS identification.");
    }

    [TestMethod]
    public void ReleaseWorkflowAndSimplySignScript_EnforcePinnedWinOnWebAndMandatorySha256()
    {
        string root = FindRepositoryRoot();
        string publishYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "publish.yml"));
        Assert.IsTrue(publishYml.Contains("WINONWEB_REQUIRE_PINNED_REF: '1'", StringComparison.Ordinal),
            "publish.yml must enable WINONWEB_REQUIRE_PINNED_REF strict pinning.");
        Assert.IsTrue(Regex.IsMatch(publishYml, @"WINONWEB_REF:\s*'[0-9a-f]{40}'"),
            "publish.yml must pin WINONWEB_REF to a 40-character hex commit SHA.");
        Assert.IsTrue(publishYml.Contains("CERTUM_REQUIRE_SHA256: '1'", StringComparison.Ordinal),
            "publish.yml must enable mandatory Certum MSI SHA-256 verification.");
        Assert.IsTrue(publishYml.Contains("install-simplysign.sh --require-sha256", StringComparison.Ordinal),
            "publish.yml must invoke install-simplysign.sh with --require-sha256.");
        Assert.IsTrue(publishYml.Contains("secrets.CERTUM_INSTALLER_SHA256", StringComparison.Ordinal),
            "publish.yml must supply secrets.CERTUM_INSTALLER_SHA256.");

        string simplySign = File.ReadAllText(Path.Combine(root, ".github", "scripts", "install-simplysign.sh"));
        Assert.IsTrue(simplySign.Contains("--require-sha256", StringComparison.Ordinal)
            && simplySign.Contains("CERTUM_REQUIRE_SHA256", StringComparison.Ordinal),
            "install-simplysign.sh must support fail-closed strict SHA-256 verification.");
        Assert.IsTrue(simplySign.Contains("^[0-9a-fA-F]{64}$", StringComparison.Ordinal),
            "install-simplysign.sh must validate 64-character hex SHA-256 digests.");
    }

    [TestMethod]
    public void ReleaseDesktopApp_UsesPrunedSelfContainedWinUiAndMultiRangeBcj()
    {
        string root = FindRepositoryRoot();
        string appCsproj = File.ReadAllText(Path.Combine(root, "src", "ExHyperV.App", "ExHyperV.App.csproj"));
        Assert.IsTrue(appCsproj.Contains("<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>", StringComparison.Ordinal),
            "Release ExHyperV.App must enable WindowsAppSDKSelfContained.");
        Assert.IsTrue(appCsproj.Contains("PruneSelfContainedWinUiOutputs", StringComparison.Ordinal)
            && appCsproj.Contains("*.winmd", StringComparison.Ordinal)
            && appCsproj.Contains("Microsoft.UI.Designer.dll", StringComparison.Ordinal),
            "ExHyperV.App.csproj must prune unused WinUI3 self-contained payload files and foreign locales.");
        Assert.IsFalse(appCsproj.Contains("WinUIEdit.dll", StringComparison.Ordinal)
            || appCsproj.Contains("Microsoft.UI.Xaml.Phone.dll", StringComparison.Ordinal)
            || appCsproj.Contains("Microsoft.ui.xaml.resources.19h1.dll", StringComparison.Ordinal),
            "ExHyperV.App.csproj must retain WinUI 3 startup-required DLLs (WinUIEdit, Phone, resources.19h1) to prevent 0xC000027B crashes.");

        string nativeArchive = File.ReadAllText(Path.Combine(root, ".github", "build", "winui-publish", "NativeArchive.cs"));
        string portableCpp = File.ReadAllText(Path.Combine(root, ".github", "build", "native-portable", "Portable.cpp"));
        Assert.IsTrue(nativeArchive.Contains("codeRanges", StringComparison.Ordinal)
            && portableCpp.Contains("rangeCount", StringComparison.Ordinal)
            && portableCpp.Contains("codeRanges", StringComparison.Ordinal),
            "NativeArchive.cs and Portable.cpp must stay aligned on multi-range All-DLL BCJ archive framing.");

        string publishYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "publish.yml"));
        Assert.IsFalse(publishYml.Contains("Microsoft.WindowsAppRuntime.2.msix", StringComparison.Ordinal),
            "publish.yml must not pre-install Windows App Runtime MSIX when Release desktop builds are self-contained.");
    }

    [TestMethod]
    public void PublicSourceFiles_ContainNoPrivateKeysTokensOrPersonalUserPaths()
    {
        string root = FindRepositoryRoot();
        string[] scanRoots = [Path.Combine(root, "src"), Path.Combine(root, "website"), Path.Combine(root, ".github")];
        var skipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "bin", "obj", "node_modules", "dist", "dist-pages", ".astro", ".cache", ".git" };
        var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".cs", ".js", ".mjs", ".ts", ".astro", ".json", ".yml", ".yaml", ".ps1", ".sh", ".c", ".h", ".cpp", ".mdx", ".md", ".xaml", ".resx" };
        var neutralUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Administrator", "Default", "Public", "demo", "user", "test", "runner", "runneradmin", "ContainerAdministrator" };

        var privateKeyRe = new Regex("-----BEGIN (?:RSA |EC |OPENSSH |DSA |PGP |PRIVATE )?PRIVATE KEY-----", RegexOptions.Compiled);
        var tokenRe = new Regex(@"\b(?:ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{35})\b", RegexOptions.Compiled);
        var userPathRe = new Regex(@"(?i)C:[\\/]Users[\\/]([A-Za-z0-9._-]+)[\\/]", RegexOptions.Compiled);
        var localDevToolRe = new Regex(@"(?i)(?:\.codex[\\/]worktrees|\.gemini[\\/]antigravity[\\/]brain)", RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (string scanRoot in scanRoots)
        {
            if (!Directory.Exists(scanRoot)) continue;
            var stack = new Stack<string>();
            stack.Push(scanRoot);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    if (!skipDirs.Contains(Path.GetFileName(sub)))
                        stack.Push(sub);
                }
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(file);
                    if (!allowedExtensions.Contains(ext)) continue;
                    string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (rel.EndsWith("packages.lock.json", StringComparison.OrdinalIgnoreCase)
                        || rel.EndsWith("packages.trimmed.lock.json", StringComparison.OrdinalIgnoreCase)
                        || rel.Equals("src/ExHyperV.Core.Tests/Regression/Core/ArchitectureTests.cs", StringComparison.OrdinalIgnoreCase)
                        || rel.Equals("website/scripts/test-architecture-gates.mjs", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string content = File.ReadAllText(file);
                    if (privateKeyRe.IsMatch(content))
                        violations.Add($"{rel}: contains private key header");
                    if (tokenRe.IsMatch(content))
                        violations.Add($"{rel}: contains hardcoded API/cloud token");
                    if (localDevToolRe.IsMatch(content))
                        violations.Add($"{rel}: contains local agent workspace path");
                    foreach (Match m in userPathRe.Matches(content))
                    {
                        string user = m.Groups[1].Value;
                        if (!neutralUsers.Contains(user))
                            violations.Add($"{rel}: contains personal user profile path C:\\Users\\{user}\\");
                    }
                }
            }
        }

        Assert.AreEqual(0, violations.Count,
            "Open-source hygiene violations detected:\n" + string.Join("\n", violations));
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
            {
                if (File.Exists(Path.Combine(folder.FullName, "src", "ExHyperV.Core", "ExHyperV.Core.csproj")))
                    return folder.FullName;
            }
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
