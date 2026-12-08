using System.Text.Json;
using System.Text.RegularExpressions;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.IO.Compression;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class ArchitectureTests
{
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
    [DataRow("win-x64")]
    [DataRow("win-arm64")]
    public void ConsolePackage_ContainsNativeLibrariesForEachSupportedArchitecture(string runtime)
    {
        using var stream = typeof(VmIpService).Assembly.GetManifestResourceStream($"ExHyperV.ConsoleNative.{runtime}.zip");
        Assert.IsNotNull(stream, $"Missing embedded console package for {runtime}.");
        using var archive = new ZipArchive(stream);
        Assert.IsTrue(archive.Entries.Any(e => e.Name == "ExHyperV.FreeRdp.dll"),
            "A console package must contain the Core native entry library.");
        Assert.IsTrue(archive.Entries.All(e => !Path.IsPathRooted(e.FullName) && !e.FullName.Split('/', '\\').Contains("..")),
            "Package paths must stay within their extraction directory.");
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
        foreach (string csproj in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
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
        foreach (string file in Directory.EnumerateFiles(root, ext, SearchOption.AllDirectories))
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
