using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ExHyperV.Tools;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
[DoNotParallelize]
public sealed class LocalDiagnosticsTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"ExHyperV-Diagnostics-{Guid.NewGuid():N}");

    [TestMethod]
    public void ReportDetailsCannotReintroduceErrorTextAndPersistenceCannotConsumeLegacyPayloads()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "ExHyperV.Core", "ExHyperV.Core.csproj")))
            directory = directory.Parent;
        Assert.IsNotNull(directory);
        string core = Path.Combine(directory.FullName, "src", "ExHyperV.Core");
        int reports = 0;
        foreach (var source in new[] { "Business", "Common", "Infrastructure", "Management" })
        foreach (var path in Directory.EnumerateFiles(Path.Combine(core, source), "*.cs", SearchOption.AllDirectories))
        {
            string code = File.ReadAllText(path);
            if (!code.Contains("CoreDiagnostics", StringComparison.Ordinal)) continue;
            var tree = CSharpSyntaxTree.ParseText(code).GetCompilationUnitRoot();
            foreach (var call in tree.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Report" } access ||
                    !access.Expression.ToString().EndsWith("CoreDiagnostics", StringComparison.Ordinal)) continue;
                reports++;
                var args = call.ArgumentList.Arguments;
                var details = args.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "details")
                    ?? (args.Count > 3 && args[3].NameColon == null ? args[3] : null);
                if (details == null) continue;
                foreach (var node in details.Expression.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
                    Assert.IsFalse(node.Identifier.ValueText is "Error" or "Message" or "Data" or "StackTrace",
                        $"{Path.GetFileName(path)} line {call.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
            }
        }
        Assert.IsGreaterThan(0, reports);
        var persisted = new List<CoreDiagnosticEvent>();
        CoreDiagnostics.Structured += persisted.Add;
        try
        {
            CoreDiagnostics.Report("ExecutionFailed", error: new IOException("private"), details: "private");
        }
        finally { CoreDiagnostics.Structured -= persisted.Add; }
        var item = persisted.Single();
        Assert.IsNull(item.Details);
        Assert.IsNull(item.Stack);
        Assert.IsNotNull(item.HResult);
    }

    [TestMethod]
    public void AllDiagnosticCallSitesResolveToRegisteredLabelsWithoutSilentOtherFallback()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "ExHyperV.Core", "ExHyperV.Core.csproj")))
            directory = directory.Parent;
        Assert.IsNotNull(directory);
        string src = Path.Combine(directory.FullName, "src");
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        int inspected = 0;

        static string? EnclosingCaller(Microsoft.CodeAnalysis.SyntaxNode node)
        {
            for (var cur = node.Parent; cur != null; cur = cur.Parent)
            {
                switch (cur)
                {
                    case MethodDeclarationSyntax m: return m.Identifier.ValueText;
                    case PropertyDeclarationSyntax p: return p.Identifier.ValueText;
                    case ConstructorDeclarationSyntax: return ".ctor";
                    case IndexerDeclarationSyntax: return "Item";
                }
            }
            return null;
        }

        foreach (var project in new[] { "ExHyperV.Core", "ExHyperV.App", "ExHyperV.Server", "ExHyperV.Mcp" })
        foreach (var path in Directory.EnumerateFiles(Path.Combine(src, project), "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(src, path).Replace('\\', '/');
            if (rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
                rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                rel.Contains("/Contracts/", StringComparison.OrdinalIgnoreCase)) continue;
            string code = File.ReadAllText(path);
            if (!code.Contains("CoreDiagnostics", StringComparison.Ordinal) &&
                !code.Contains("DiagnosticScope", StringComparison.Ordinal) &&
                !code.Contains("AppDiagnostics", StringComparison.Ordinal) &&
                !code.Contains("BackendMapping", StringComparison.Ordinal) &&
                !code.Contains("ApiResponse", StringComparison.Ordinal)) continue;

            string module = DiagnosticScope.ModuleName(path);
            var rootNode = CSharpSyntaxTree.ParseText(code).GetCompilationUnitRoot();
            foreach (var call in rootNode.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax access) continue;
                string target = access.Expression.ToString();
                string method = access.Name.Identifier.ValueText;

                bool isCoreReport = method == "Report" && target.EndsWith("CoreDiagnostics", StringComparison.Ordinal);
                bool isScope = method is "Begin" or "Step" or "Context" && target.EndsWith("DiagnosticScope", StringComparison.Ordinal);
                bool isAppWrite = method is "Write" or "Failure" or "FailureOnce" or "Crash" && target.EndsWith("AppDiagnostics", StringComparison.Ordinal);
                bool isBackend = method is "Run" or "RunAsync" or "Map" or "MapAsync" && target.EndsWith("BackendMapping", StringComparison.Ordinal);
                bool isApiFail = method == "Fail" && (target == "ApiResponse" || target.StartsWith("ApiResponse<", StringComparison.Ordinal));
                if (!isCoreReport && !isScope && !isAppWrite && !isBackend && !isApiFail) continue;

                inspected++;
                if (!LogRecord.IsRegisteredLabel(module)) missing.Add(module);
                if (EnclosingCaller(call) is { } caller && caller != ".ctor" && !LogRecord.IsRegisteredLabel(caller))
                    missing.Add(caller);

                var args = call.ArgumentList.Arguments;
                if ((isCoreReport || (isScope && method == "Step") || (isAppWrite && method == "Crash")) &&
                    args.Count > 0 && args[0].Expression is LiteralExpressionSyntax { Token.Value: string evt })
                {
                    if (evt != "Sample" && !LogRecord.IsRegisteredLabel(evt)) missing.Add(evt);
                }
                else if (isAppWrite && method is "Write" or "Failure" or "FailureOnce" &&
                    args.Count > 1 && args[0].Expression is LiteralExpressionSyntax { Token.Value: string cat } &&
                    args[1].Expression is LiteralExpressionSyntax { Token.Value: string appEvt })
                {
                    // RollingLog intentionally drops category == "Clipboard" and eventName == "Sample".
                    if (cat != "Clipboard" && appEvt != "Sample")
                    {
                        if (!LogRecord.IsRegisteredLabel(cat)) missing.Add(cat);
                        if (!LogRecord.IsRegisteredLabel(appEvt)) missing.Add(appEvt);
                    }
                }
            }
        }

        Assert.IsGreaterThan(100, inspected);
        Assert.IsEmpty(missing, "Unregistered diagnostic labels (would degrade to Other): " + string.Join(", ", missing));
    }

    private static void EmptySnapshot(DiagnosticBundle.Section section, Utf8JsonWriter json, PackageIds ids, bool detailed) { }

    [TestInitialize]
    public void Initialize() => Directory.CreateDirectory(root);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, recursive: true);

    [TestMethod]
    public void CorePublishesBothFailureOverloadsAndIsolatesObservers()
    {
        var received = new List<CoreDiagnosticEvent>();
        var vm = Guid.NewGuid();
        static void BrokenObserver(CoreDiagnosticEvent _) => throw new InvalidOperationException();
        CoreDiagnostics.Reported += BrokenObserver;
        CoreDiagnostics.Reported += received.Add;
        try
        {
            ApiResponse.Fail("private text", code: 5, kind: ApiErrorKind.AccessDenied);
            ApiResponse<int>.Fail("another private value", exception: new IOException("secret"));
            CoreDiagnostics.Report("Probe", TraceEventType.Verbose, vmId: vm);
        }
        finally
        {
            CoreDiagnostics.Reported -= BrokenObserver;
            CoreDiagnostics.Reported -= received.Add;
        }
        Assert.HasCount(3, received);
        Assert.AreEqual("ApiResponse.Fail", received[0].EventName);
        Assert.AreEqual(TraceEventType.Error, received[0].Level);
        Assert.AreEqual(ApiErrorKind.AccessDenied, received[0].ErrorKind);
        Assert.AreEqual(5, received[0].ErrorCode);
        StringAssert.Contains(received[0].Stack!, nameof(CorePublishesBothFailureOverloadsAndIsolatesObservers));
        Assert.AreEqual(typeof(IOException).FullName, received[1].ExceptionType);
        Assert.IsNotNull(received[1].HResult);
        Assert.AreEqual(vm, received[2].VmId);
        Assert.AreEqual("Probe", received[2].EventName);
        Assert.AreEqual(nameof(CorePublishesBothFailureOverloadsAndIsolatesObservers), received[2].Caller);
    }

    [TestMethod]
    public void RollsByEncodedByteLengthAndRetainsNewestCompleteRecords()
    {
        using var log = new RollingLog(root, true, true, maxBytes: 210, fileCount: 3);
        for (int n = 0; n < 12; n++)
            log.Write(TraceEventType.Information, "App", "Startup", $"count={n}");
        log.Write(TraceEventType.Error, "App", "ProcessExit", new string('界', 9999));
        // Returning from an error write guarantees the bytes are already visible.
        StringAssert.Contains(File.ReadAllText(Path.Combine(root, "runtime-0.log")), "ProcessExit");
        var files = log.Snapshot(out _);
        Assert.HasCount(3, files);
        Assert.AreEqual(3, Directory.GetFiles(root, "*.log").Length);
        var utf8 = new UTF8Encoding(false, true);
        foreach (var (_, bytes) in files)
        {
            Assert.IsTrue(bytes.Length <= 210);
            StringAssert.EndsWith(utf8.GetString(bytes), "\n");
        }
        StringAssert.Contains(utf8.GetString(files[0].Bytes), "count=10");
        StringAssert.Contains(utf8.GetString(files[1].Bytes), "count=11");
        StringAssert.EndsWith(utf8.GetString(files[2].Bytes), "event=ProcessExit\n");
    }

    [TestMethod]
    public void ToggleGatesAllLevelsAndClearIsOrderedWithConcurrentWriters()
    {
        using var log = new RollingLog(root, true, false);
        log.Write(TraceEventType.Verbose, "App", "TraceEvent");
        log.Write(TraceEventType.Information, "App", "Startup");
        log.Configure(false, true);
        log.Write(TraceEventType.Error, "App", "CallbackFailed");
        log.Configure(true, true);
        log.Write(TraceEventType.Verbose, "App", "ProcessExit");
        Parallel.For(0, 200, i => log.Write(TraceEventType.Information, "App", "Ready", $"count={i}"));
        string data = Encoding.UTF8.GetString(log.Snapshot(out _).Single().Bytes);
        Assert.AreEqual(202, data.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        StringAssert.Contains(data, "event=Startup");
        StringAssert.Contains(data, "event=ProcessExit");
        Assert.IsFalse(data.Contains("TraceEvent") || data.Contains("CallbackFailed"));
        File.WriteAllText(Path.Combine(root, "unrelated.log"), "preserve");
        log.Clear();
        Assert.IsEmpty(log.Snapshot(out _));
        log.Write(TraceEventType.Information, "App", "Ready");
        StringAssert.Contains(Encoding.UTF8.GetString(log.Snapshot(out _).Single().Bytes), "Ready");
        Assert.AreEqual("preserve", File.ReadAllText(Path.Combine(root, "unrelated.log")));
    }

    [TestMethod]
    public void InstancesShareRotationAndClearWhilePreservingUnrelatedFiles()
    {
        using var first = new RollingLog(root, true, false, 1024, 2);
        using var second = new RollingLog(root, true, false, 1024, 2);
        Parallel.For(0, 400, n =>
            (n % 2 == 0 ? first : second).Write(TraceEventType.Information, "App", "Startup", $"count={n}"));
        first.Flush();
        second.Flush();
        var snapshot = first.Snapshot(out var error);
        Assert.IsNull(error);
        Assert.HasCount(2, snapshot);
        Assert.IsTrue(snapshot.All(file => file.Bytes.Length <= 1024));
        first.Clear();
        Assert.IsEmpty(second.Snapshot(out _));
        second.Write(TraceEventType.Critical, "Crash", "PendingRecord");
        StringAssert.Contains(Encoding.UTF8.GetString(first.Snapshot(out _).Single().Bytes), "PendingRecord");
    }

    [TestMethod]
    public void UnreadableConfigurationCanBeExportedWithoutFollowingExternalReferences()
    {
        string config = Path.Combine(root, "Config.xml"), zip = Path.Combine(root, "export.zip");
        string external = Path.Combine(root, "private.txt");
        File.WriteAllText(external, "private credentials");
        File.WriteAllText(config, $"<!DOCTYPE Config [<!ENTITY external SYSTEM '{new Uri(external).AbsoluteUri}'>]><Config><MmioCeilingMb>&external;</MmioCeilingMb></Config>");
        using (var off = new RollingLog(root, false, false))
            Assert.ThrowsExactly<InvalidOperationException>(() => DiagnosticBundle.Export(off, config, zip, EmptySnapshot));
        Assert.IsFalse(File.Exists(zip));
        using var log = new RollingLog(root, true, false);
        DiagnosticBundle.Export(log, config, zip, EmptySnapshot);
        using var archive = ZipFile.OpenRead(zip);
        Assert.HasCount(8, archive.Entries);
        using var xml = archive.GetEntry("Config.xml")!.Open();
        Assert.IsTrue(XNode.DeepEquals(new XElement("Config", new XAttribute("status", "unavailable")), XElement.Load(xml)));
    }

    [TestMethod]
    public void ExportUsesOnlyReviewedLogFieldsAndReconstructsSafeConfiguration()
    {
        const string secret = "credential-剪贴板-4f2d";
        string config = Path.Combine(root, "Config.xml");
        File.WriteAllText(config, $"<Config password='{secret}'><MmioCeilingMb secret='{secret}'>1234</MmioCeilingMb>" +
            $"<VtpmCertificatePassword>{secret}</VtpmCertificatePassword><ArchivePassword>{secret}</ArchivePassword>" +
            $"<!-- {secret} --><FutureSetting>{secret}</FutureSetting></Config>");
        using var log = new RollingLog(root, true, true);
        using var listener = new LocalTraceListener(log);
        CoreDiagnostics.Reported += listener.OnCoreEvent;
        try
        {
            ApiResponse.Fail(secret, exception: new InvalidOperationException(secret));
            listener.TraceEvent(null, secret, TraceEventType.Error, 7, "UI event failed: {0}", new IOException(secret));
            listener.TraceEvent(null, secret, TraceEventType.Warning, 8, secret);
            listener.WriteLine(secret);
        }
        finally { CoreDiagnostics.Reported -= listener.OnCoreEvent; }

        string destination = Path.Combine(root, "diagnostics.zip");
        DiagnosticBundle.Export(log, config, destination, EmptySnapshot);
        using var archive = ZipFile.OpenRead(destination);
        CollectionAssert.AreEquivalent(new[] { "Logs/runtime-0.log", "Config.xml", "manifest.json",
            "Snapshot/Host.json", "Snapshot/Binaries.json", "Snapshot/Devices.json", "Snapshot/Topology.json",
            "Snapshot/Events.json", "Snapshot/Crashes.json" },
            archive.Entries.Select(e => e.FullName).ToArray());
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            string text = reader.ReadToEnd();
            Assert.IsFalse(text.Contains(secret), entry.FullName);
            if (entry.FullName == "Config.xml")
                Assert.IsTrue(XNode.DeepEquals(XElement.Parse("<Config><MmioCeilingMb>1234</MmioCeilingMb></Config>"), XElement.Parse(text)));
            if (entry.FullName.EndsWith(".json")) Assert.AreEqual(2, JsonDocument.Parse(text).RootElement.GetProperty("schema").GetInt32());
            if (entry.FullName.EndsWith(".log"))
            {
                StringAssert.Contains(text, "event=ApiResponse.Fail");
                StringAssert.Contains(text, "event=UiEventFailed");
                StringAssert.Contains(text, "System.IO.IOException");
            }
        }
        StringAssert.Contains(File.ReadAllText(config), secret);
    }
}
