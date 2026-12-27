using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class AppStructureTests
{
    private static string FindAppDirectory()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
            {
                string app = Path.Combine(folder.FullName, "src", "ExHyperV.App");
                if (File.Exists(Path.Combine(app, "ExHyperV.App.csproj"))) return app;
            }
        }
        throw new DirectoryNotFoundException("Could not locate the ExHyperV.App source directory.");
    }

    private static IEnumerable<string> SourceFiles(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
                .Any(part => part is "bin" or "obj"));

    [TestMethod]
    public void NamespacesAndDependenciesFollowAppDirectories()
    {
        string root = FindAppDirectory();
        foreach (string file in SourceFiles(root, "*.cs"))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            string directory = relative[..(relative.LastIndexOf('/') + 1)].TrimEnd('/');
            string expected = directory.Length == 0 ? "ExHyperV.App" : "ExHyperV.App." + directory.Replace('/', '.');
            var syntax = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
            var declarations = syntax.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().ToArray();
            Assert.HasCount(1, declarations, file);
            Assert.IsInstanceOfType<FileScopedNamespaceDeclarationSyntax>(declarations[0], file);
            Assert.AreEqual(expected, declarations[0].Name.ToString(), file);

            foreach (var directive in syntax.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                string name = directive.Name?.ToString().Replace("global::", "") ?? "";
                AssertAllowed(relative, name);
            }
        }
        foreach (string file in SourceFiles(root, "*.xaml"))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (var attribute in XDocument.Load(file).Descendants().Attributes()
                .Where(attribute => attribute.IsNamespaceDeclaration && attribute.Value.StartsWith("using:", StringComparison.Ordinal)))
                AssertAllowed(relative, attribute.Value["using:".Length..]);
        }
    }

    /// <summary>Verifies that direct dashboard power-off requires an explicit choice before creating or advancing a Core session.</summary>
    [TestMethod]
    public void AttachedDeviceTitlesKeepKeyboardFocusWithoutHoverOrPressedBackgrounds()
    {
        string app = FindAppDirectory();
        string settings = Path.Combine(app, "UI", "Pages", "VirtualMachines", "Settings");
        foreach (var page in new[] { Path.Combine("Pcie", "VmPcieSettingsView.cs"), "VmDeviceOperationsView.Usb.cs" })
            StringAssert.Contains(File.ReadAllText(Path.Combine(settings, page)), "AttachedDeviceHeader(");

        const string key = "DeviceTitleButtonStyle";
        StringAssert.Contains(File.ReadAllText(Path.Combine(settings, "DeviceWorkbench.cs")), $"Resources[\"{key}\"]");
        var styles = XDocument.Load(Path.Combine(app, "Assets", "Styles.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = styles.Descendants().Single(node => (string?)node.Attribute(x + "Key") == key);
        Assert.IsTrue(style.Elements().Any(node => (string?)node.Attribute("Property") == "UseSystemFocusVisuals"
            && (string?)node.Attribute("Value") == "True"));
        var template = style.Descendants().Single(node => node.Name.LocalName == "ControlTemplate");
        var presenter = template.Elements().Single();
        Assert.AreEqual("ContentPresenter", presenter.Name.LocalName);
        Assert.AreEqual("Transparent", (string?)presenter.Attribute("Background"));
        Assert.IsFalse(template.Descendants().Any(node => (string?)node.Attribute(x + "Name") is "PointerOver" or "Pressed"));
    }

    [TestMethod]
    public void PcieReturnChecksOwnershipWithoutRequiringPowerOff()
    {
        var path = Path.Combine(FindAppDirectory(), "UI/Pages/VirtualMachines/Settings/Pcie/VmPcieSettingsView.cs");
        var methods = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot()
            .DescendantNodes().OfType<MethodDeclarationSyntax>();
        string Body(string name) => methods.Single(m => m.Identifier.ValueText == name).Body!.ToString();
        var list = Body("RenderList");
        var disconnect = Body("DisconnectAsync");
        Assert.DoesNotContain("PoweredOff", list);
        Assert.DoesNotContain("PoweredOff", disconnect);
        Assert.Contains("DisconnectAsync(device)", list);
        Assert.Contains("d.Assignment.VirtualMachineId == VmId", disconnect);
        Assert.Contains("SameId(d.InstanceId, device.DeviceInstanceId)", disconnect);
        Assert.Contains("SameId(d.Path, device.Path)", disconnect);
        Assert.Contains("PcieAssignmentTarget.Host", disconnect);
    }

    [TestMethod]
    public void DashboardTurnOffRequiresConfirmationBeforePowerSession()
    {
        string appRoot = FindAppDirectory();
        MethodDeclarationSyntax ReadMethod(string relativePath, string name) =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(appRoot, relativePath))).GetRoot()
                .DescendantNodes().OfType<MethodDeclarationSyntax>().Single(method => method.Identifier.ValueText == name);

        const string feedback = "UI/Shared/Feedback/VmPowerFallback.cs";
        var confirm = ReadMethod(feedback, "ConfirmTurnOffAsync");
        var confirmBody = confirm.Body!;
        var dialog = confirm.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Single(creation => creation.Type.ToString() == "ContentDialog");
        var properties = dialog.Initializer!.Expressions.Cast<AssignmentExpressionSyntax>()
            .ToDictionary(assignment => assignment.Left.ToString(), assignment => assignment.Right.ToString());
        Assert.AreEqual("xamlRoot", properties["XamlRoot"]);
        Assert.AreEqual("theme", properties["RequestedTheme"]);
        Assert.AreEqual("L10n.Format(\"Dash_PowerConfirmTitle\", label, vmName)", properties["Title"]);
        Assert.AreEqual("L10n.Get(\"Dash_PowerConfirm_TurnOffBody\")", properties["Content"]);
        Assert.AreEqual("label", properties["PrimaryButtonText"]);
        Assert.Contains("label = L10n.Get(\"Dash_Power_ForceTurnOff\")", confirmBody.ToString());
        Assert.Contains("[\"DangerDialogButtonStyle\"]", properties["PrimaryButtonStyle"]);
        Assert.AreEqual("L10n.Get(\"Common_Cancel\")", properties["CloseButtonText"]);
        Assert.AreEqual("ContentDialogButton.None", properties["DefaultButton"]);
        Assert.AreEqual("ShowConfirmationAsync(dialog, trackDialog)", ((ReturnStatementSyntax)confirmBody.Statements.Last()).Expression!.ToString());

        var show = ReadMethod(feedback, "ShowConfirmationAsync");
        var showBody = show.Body!;
        var showAttempt = showBody.Statements.OfType<TryStatementSyntax>().Single();
        Assert.AreEqual("trackDialog?.Invoke(dialog);", showBody.Statements[0].ToString());
        Assert.AreEqual("return await dialog.ShowAsync() == ContentDialogResult.Primary;", showAttempt.Block.Statements.Single().ToString());
        Assert.AreEqual("trackDialog?.Invoke(null);", showAttempt.Finally!.Block.Statements.Single().ToString());

        var change = ReadMethod("UI/Pages/VirtualMachines/Dashboard/VmDashboardView.xaml.cs", "ChangePowerAsync");
        var attempt = change.Body!.Statements.OfType<TryStatementSyntax>().Single();
        var backend = change.Body.Statements.OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(statement => statement.Declaration.Variables).Single(variable => variable.Identifier.ValueText == "backend");
        Assert.AreEqual("AppBackend.Current", backend.Initializer!.Value.ToString());
        Assert.IsLessThan(attempt.SpanStart, backend.SpanStart);
        var turnOff = (IfStatementSyntax)attempt.Block.Statements[0];
        Assert.AreEqual("action == VmPowerAction.TurnOff", turnOff.Condition.ToString());
        var guards = ((BlockSyntax)turnOff.Statement).Statements.Cast<IfStatementSyntax>().ToArray();
        Assert.HasCount(2, guards);
        Assert.AreEqual("!CurrentVmOperation() || XamlRoot is not { } xamlRoot", guards[0].Condition.ToString());
        Assert.IsTrue(Regex.IsMatch(guards[1].Condition.ToString(),
            @"^!await VmPowerFallback\.ConfirmTurnOffAsync\(xamlRoot, ActualTheme, vm\.Name, dialog => _activeConfirmationDialog = dialog\)\s*\|\| !CurrentVmOperation\(\)$"));
        foreach (var guard in guards) Assert.IsInstanceOfType<ReturnStatementSyntax>(guard.Statement);
        var session = ((LocalDeclarationStatementSyntax)attempt.Block.Statements[1]).Declaration;
        Assert.AreEqual("var", session.Type.ToString());
        Assert.AreEqual("session", session.Variables.Single().Identifier.ValueText);
        Assert.AreEqual("backend.Lifecycle.CreatePowerSession(vm.Id, action, vm.Name)",
            session.Variables.Single().Initializer!.Value.ToString());
        Assert.AreEqual("await session.AdvanceAsync();", attempt.Block.Statements[2].ToString());
    }

    private static void AssertAllowed(string path, string name)
    {
        string[] forbidden = path switch
        {
            _ when path.StartsWith("UI/Pages/Host/", StringComparison.Ordinal) => ["UI.Pages.VirtualMachines"],
            _ when path.StartsWith("UI/Shared/", StringComparison.Ordinal) => ["UI.Pages", "UI.Shell"],
            _ when path.StartsWith("Localization/", StringComparison.Ordinal) => ["UI"],
            _ when path.StartsWith("Backend/", StringComparison.Ordinal) => ["UI"],
            _ => []
        };
        foreach (string branch in forbidden)
        {
            string prefix = "ExHyperV.App." + branch;
            Assert.IsFalse(name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal), $"{path} imports {name}");
        }
        if (path.StartsWith("Backend/", StringComparison.Ordinal))
            Assert.IsFalse(name == "Microsoft.UI.Xaml" || name.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal),
                $"{path} imports {name}");
    }

    [TestMethod]
    public void Pages_DoNotDependOnTools()
    {
        var directory = Path.Combine(FindAppDirectory(), "UI", "Pages");
        foreach (string file in SourceFiles(directory, "*.cs"))
        {
            foreach (var options in AppParseOptions())
            {
                var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), options).GetRoot();
                foreach (var node in root.DescendantNodes().Where(node => node is QualifiedNameSyntax or MemberAccessExpressionSyntax))
                {
                    string name = string.Concat(node.DescendantTokens().Select(token => token.ValueText)).Replace("global::", "");
                    Assert.IsFalse(name == "ExHyperV.Tools" || name.StartsWith("ExHyperV.Tools.", StringComparison.Ordinal),
                        $"{file} references {node}");
                }
            }
        }
    }

    [TestMethod]
    public void Pages_RouteCoreServiceCallsThroughBackend()
    {
        var app = FindAppDirectory();
        var pagePrefix = Path.Combine(app, "UI", "Pages") + Path.DirectorySeparatorChar;
        var files = SourceFiles(app, "*.cs").Select(path => (Path: path, Source: File.ReadAllText(path))).ToArray();
        var assemblyPaths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Append(typeof(VmQueryService).Assembly.Location).Distinct(StringComparer.OrdinalIgnoreCase);
        var references = assemblyPaths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        var violations = new HashSet<string>(StringComparer.Ordinal);

        foreach (var options in AppParseOptions())
        {
            var trees = files.Select(file => CSharpSyntaxTree.ParseText(file.Source, options, file.Path)).ToArray();
            var globalUsings = SyntaxFactory.CompilationUnit().WithUsings(SyntaxFactory.List(
                new[] { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Threading", "System.Threading.Tasks" }
                    .Select(name => SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(name))
                        .WithGlobalKeyword(SyntaxFactory.Token(SyntaxKind.GlobalKeyword)))));
            var compilation = CSharpCompilation.Create("ExHyperV", trees.Append(CSharpSyntaxTree.Create(globalUsings, options)),
                references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

            foreach (var tree in trees.Where(tree => tree.FilePath.StartsWith(pagePrefix, StringComparison.OrdinalIgnoreCase)))
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var node in tree.GetRoot().DescendantNodes().Where(node => node is InvocationExpressionSyntax
                    or BaseObjectCreationExpressionSyntax or MemberAccessExpressionSyntax
                    || node is IdentifierNameSyntax identifier && identifier.Parent is not (MemberAccessExpressionSyntax or QualifiedNameSyntax)))
                {
                    var info = model.GetSymbolInfo(node);
                    foreach (var method in info.Symbol is IMethodSymbol resolved ? [resolved] : info.CandidateSymbols.OfType<IMethodSymbol>())
                    {
                        var type = method.ContainingType;
                        if (type.ContainingNamespace.ToDisplayString() != "ExHyperV.Services") continue;
                        bool service = type.Name.EndsWith("Service", StringComparison.Ordinal)
                            || type.Name.EndsWith("Session", StringComparison.Ordinal) && type.TypeKind == TypeKind.Class;
                        if (service || method.IsStatic)
                            violations.Add($"{tree.FilePath} calls {method}");
                    }
                }
            }
        }
        Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
    }

    [TestMethod]
    public void AsyncVoidMethods_RouteThroughUiEventRunAsync()
    {
        var app = FindAppDirectory();
        var violations = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in SourceFiles(app, "*.cs"))
        {
            var source = File.ReadAllText(file);
            foreach (var options in AppParseOptions())
            {
                var root = CSharpSyntaxTree.ParseText(source, options, file).GetRoot();
                foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                    Check(method.Modifiers, method.ReturnType, method.Identifier, method.Body, method.ExpressionBody);
                foreach (var local in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
                    Check(local.Modifiers, local.ReturnType, local.Identifier, local.Body, local.ExpressionBody);
            }
        }
        Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));

        void Check(SyntaxTokenList modifiers, TypeSyntax type, SyntaxToken name, BlockSyntax? body, ArrowExpressionClauseSyntax? arrow)
        {
            if (!modifiers.Any(SyntaxKind.AsyncKeyword) || type is not PredefinedTypeSyntax keyword
                || !keyword.Keyword.IsKind(SyntaxKind.VoidKeyword)) return;

            var expression = body?.Statements is [ExpressionStatementSyntax statement] ? statement.Expression : arrow?.Expression;
            if (expression is AwaitExpressionSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax
                        {
                            Expression: IdentifierNameSyntax { Identifier.ValueText: "UiEvent" },
                            Name: IdentifierNameSyntax { Identifier.ValueText: "RunAsync" }
                        }
                    }
                }) return;

            var location = name.GetLocation().GetLineSpan();
            violations.Add($"{Path.GetRelativePath(app, location.Path)}({location.StartLinePosition.Line + 1}) {name} must directly await UiEvent.RunAsync");
        }
    }

    private static IEnumerable<CSharpParseOptions> AppParseOptions() =>
        [CSharpParseOptions.Default, CSharpParseOptions.Default.WithPreprocessorSymbols("DEBUG")];

    [TestMethod]
    public void LocalBackendPreservesStructuredFailuresAndPresentation()
    {
        var cause = new InvalidOperationException("Resource state could not be confirmed");
        var failure = new ApiFailure(ApiErrorKind.OutcomeUnknown, 123, ApiErrorSource.Wmi, cause.Message);
        var step = new OperationStepResult("WriteSettings", OperationStepState.OutcomeUnknown, failure)
        {
            ResourceId = "device",
            RequiresRestart = true,
            RestartReasons = [RestartReason.BootConfiguration]
        };
        var core = ApiResponse.Fail(cause.Message, failure.Code, failure.Source, cause, failure.Kind)
            .WithDiagnostic(CoreErrorCode.InvalidState, "vm")
            .WithRestartReason(RestartReason.WindowsFeatureChange)
            .WithSteps([step]);

        var operation = BackendMapping.FromCore(new CoreOperationException(core));
        Assert.AreEqual(BackendErrorKind.OutcomeUnknown, operation.Result.ErrorKind);
        Assert.AreSame(cause, operation.InnerException);
        Assert.IsTrue(operation.Result.RequiresRestart);
        var roundTrip = BackendMapping.ToCore(operation.Result);
        Assert.AreEqual(core.Code, roundTrip.Code);
        Assert.AreEqual(core.ErrorSource, roundTrip.ErrorSource);
        Assert.AreEqual(core.DiagnosticCode, roundTrip.DiagnosticCode);
        CollectionAssert.AreEqual(core.DiagnosticArgs.ToArray(), roundTrip.DiagnosticArgs.ToArray());
        CollectionAssert.AreEqual(core.RestartReasons.ToArray(), roundTrip.RestartReasons.ToArray());
        var restoredStep = roundTrip.Steps.Single();
        Assert.AreEqual(step.Name, restoredStep.Name);
        Assert.AreEqual(step.State, restoredStep.State);
        Assert.AreEqual(step.ResourceId, restoredStep.ResourceId);
        Assert.AreEqual(step.Failure, restoredStep.Failure);
        Assert.AreEqual(step.RequiresRestart, restoredStep.RequiresRestart);
        CollectionAssert.AreEqual(step.RestartReasons.ToArray(), restoredStep.RestartReasons.ToArray());
        var expected = CoreErrorPresenter.Present(core);
        var actual = CoreMessageResolver.PresentException(operation);
        Assert.AreEqual(expected.Summary, actual.Summary);
        Assert.AreEqual(expected.Detail, actual.Detail);

        var empty = BackendMapping.ToCore(ApiResponse<Guid>.Empty().FromCore());
        Assert.IsTrue(empty.Success);
        Assert.IsTrue(empty.IsEmpty);
        Assert.IsFalse(empty.HasData);
    }

    [TestMethod]
    public async Task CurrentBackendCanBeReplacedForPageQueries()
    {
        var first = new QueryBackend(Guid.NewGuid());
        var second = new QueryBackend(Guid.NewGuid());
        var original = AppBackend.SetCurrent(first);
        try
        {
            await using var firstScope = AppBackend.Current.Query.CreateScope();
            Assert.AreSame(first, AppBackend.SetCurrent(second));
            Assert.AreSame(second, AppBackend.Current);
            await using var secondScope = AppBackend.Current.Query.CreateScope();
            var request = new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name]);
            var firstResult = await firstScope.QueryAsync(request);
            var secondResult = await secondScope.QueryAsync(request);
            Assert.AreEqual(first.MissingId, firstResult.Data!.MissingVmIds.Single());
            Assert.AreEqual(second.MissingId, secondResult.Data!.MissingVmIds.Single());
        }
        finally
        {
            AppBackend.SetCurrent(original);
        }
    }

    private sealed class QueryBackend(Guid missingId) : IHyperVBackend, IVmQueryBackend
    {
        internal Guid MissingId { get; } = missingId;

        public IHostBackend Host => throw new NotSupportedException();
        public IVmQueryBackend Query => this;
        public IVmLifecycleBackend Lifecycle => throw new NotSupportedException();
        public IVmSettingsBackend Settings => throw new NotSupportedException();
        public IExtensionBackend Extensions => throw new NotSupportedException();
        public ExHyperV.App.Backend.IConsoleBackend Console => throw new NotSupportedException();

        public IVmQueryScope CreateScope() => new QueryScope(MissingId);

        public Task<VmScreenshotImage?> CaptureScreenshotAsync(Guid vmId, int desiredWidth, int desiredHeight) =>
            throw new NotSupportedException();

        public Task<BackendResult<VmConsoleState>> GetConsoleStateAsync(Guid vmId) =>
            throw new NotSupportedException();

        public Task<BackendResult<VmConsoleFeatures>> GetEnhancedFeaturesAsync(Guid vmId) =>
            throw new NotSupportedException();
    }

    private sealed class QueryScope(Guid missingId) : IVmQueryScope
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<BackendResult<VmQueryResult>> QueryAsync(VmQueryRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(BackendResult<VmQueryResult>.Ok(new VmQueryResult([], [missingId],
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [])));
    }

    [TestMethod]
    public void StringTablesHaveMatchingUniqueKeysAndValidPunctuation()
    {
        string directory = Path.Combine(FindAppDirectory(), "Localization");
        Dictionary<string, XElement> ReadTable(string file)
        {
            var entries = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var entry in XDocument.Load(file).Root!.Elements("data"))
            {
                string key = entry.Attribute("name")!.Value;
                Assert.IsTrue(entries.TryAdd(key, entry), $"Duplicate {key} in {file}");
                string value = entry.Element("value")!.Value;
                // XML entities have already been decoded. File-picker patterns can contain semicolons.
                string copy = Regex.Replace(value, @"\*\.[\w]+(?:;\*\.[\w]+)+", "");
                Assert.IsFalse(copy.IndexOfAny(['；', ';', '·']) >= 0, $"{file} {key}: {value}");
            }
            return entries;
        }

        var neutral = ReadTable(Path.Combine(directory, "Strings.resx"));
        var chinese = ReadTable(Path.Combine(directory, "Strings.zh-CN.resx"));
        CollectionAssert.AreEquivalent(neutral.Keys.ToArray(), chinese.Keys.ToArray());
        static int[] PlaceholderIndices(string text)
        {
            string unescaped = text.Replace("{{", "", StringComparison.Ordinal).Replace("}}", "", StringComparison.Ordinal);
            return Regex.Matches(unescaped, @"\{(\d+)(?:,[^:}]+)?(?::[^}]+)?\}")
                .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                .Distinct()
                .OrderBy(index => index)
                .ToArray();
        }

        foreach (var (key, entry) in neutral)
        {
            Assert.AreNotEqual("TODO: en", entry.Element("comment")?.Value?.Trim(), $"Untranslated entry in Strings.resx: {key}");
            string enValue = entry.Element("value")!.Value;
            string zhValue = chinese[key].Element("value")!.Value;
            if (key != "Settings_Language_ZhCn")
                Assert.IsFalse(enValue.Any(ch => ch is >= '\u3400' and <= '\u9fff'), $"CJK text in Strings.resx {key}: {enValue}");
            CollectionAssert.AreEqual(PlaceholderIndices(zhValue), PlaceholderIndices(enValue), $"Placeholder mismatch for {key}");
        }

        foreach (string file in Directory.EnumerateFiles(directory, "Strings.*.resx")
            .Where(file => Path.GetFileName(file) != "Strings.zh-CN.resx"))
            CollectionAssert.AreEquivalent(neutral.Keys.ToArray(), ReadTable(file).Keys.ToArray(), file);
    }

    [TestMethod]
    public void HostNetworkUiCopyUsesResourcesAndValidPunctuation()
    {
        string root = FindAppDirectory();
        var controls = Path.Combine(root, "UI", "Shared", "Controls");
        var files = SourceFiles(Path.Combine(root, "UI", "Pages", "Host"), "*.cs")
            .Concat(new[] { "VmMiniSparkline.cs", "VmUsageChart.cs", "TransferTrace.cs" }.Select(f => Path.Combine(controls, f)));
        foreach (var file in files)
        {
            var syntax = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
            foreach (var token in syntax.DescendantTokens().Where(t => t.Parent is InterpolatedStringTextSyntax || t.Parent is LiteralExpressionSyntax && t.Value is string))
            {
                Assert.IsFalse(token.ValueText.Any(ch => ch is >= '\u3400' and <= '\u9fff'), $"{file}: {token.Text}");
                Assert.IsTrue(token.ValueText.IndexOfAny(['；', ';', '·']) < 0, $"{file}: {token.Text}");
            }
        }
    }

    [TestMethod]
    public void ChineseUiCopyComesFromResources()
    {
        string root = FindAppDirectory();
        char[] fullwidthPunctuation = ['，', '。', '、', '：', '！', '？', '（', '）', '「', '」', '【', '】', '；', '·'];
        static bool ContainsChinese(string text) => text.Any(ch => ch is >= '\u3400' and <= '\u9fff');
        foreach (string file in SourceFiles(Path.Combine(root, "UI"), "*.cs")
            .Concat(SourceFiles(Path.Combine(root, "Localization"), "*.cs")))
        {
            // Default CSharpParseOptions omits DEBUG so #if DEBUG snapshot sample strings are excluded.
            var syntax = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
            foreach (var token in syntax.DescendantTokens().Where(token =>
                token.Parent is LiteralExpressionSyntax or InterpolatedStringTextSyntax))
            {
                Assert.IsFalse(ContainsChinese(token.ValueText), $"{file}: {token.Text}");
                // The sanitizer consumes these characters as inputs to replacement.
                if (token.IsKind(SyntaxKind.CharacterLiteralToken) && token.ValueText is ("；" or "·")
                    && Path.GetFileName(file) == "HostEnvironmentView.cs"
                    && token.Parent?.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "SanitizeDiagnosticText")
                    continue;
                Assert.IsTrue(token.ValueText.IndexOfAny(fullwidthPunctuation) < 0, $"{file}: {token.Text}");
            }
        }
        foreach (string file in SourceFiles(Path.Combine(root, "UI"), "*.xaml")
            .Concat(SourceFiles(Path.Combine(root, "Localization"), "*.xaml")))
        {
            var elements = XDocument.Load(file).Descendants().ToArray();
            foreach (string text in elements.Attributes().Select(a => a.Value)
                .Concat(elements.Nodes().OfType<XText>().Select(t => t.Value)))
            {
                Assert.IsFalse(ContainsChinese(text), $"{file}: {text}");
                Assert.IsTrue(text.IndexOfAny(fullwidthPunctuation) < 0, $"{file}: {text}");
            }
        }
    }

    [TestMethod]
    public void MainWindowClose_ChecksHostPagePrepareCloseAndBusyConfirmation()
    {
        string root = FindAppDirectory();
        string mainWindow = File.ReadAllText(Path.Combine(root, "UI", "Shell", "MainWindow.xaml.cs"));
        string hostPage = File.ReadAllText(Path.Combine(root, "UI", "Pages", "Host", "HostPage.xaml.cs"));
        string hostSettings = File.ReadAllText(Path.Combine(root, "UI", "Pages", "Host", "HostSettingsView.cs"));

        var closeMethod = CSharpSyntaxTree.ParseText(mainWindow).GetRoot()
            .DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "CloseAfterCleanupAsync");
        var calls = closeMethod.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .OfType<InvocationExpressionSyntax>().ToArray();
        var prepare = calls.FirstOrDefault(call => call.Parent is AwaitExpressionSyntax
            && call.Expression is MemberAccessExpressionSyntax
                { Expression: IdentifierNameSyntax { Identifier.ValueText: "host" }, Name.Identifier.ValueText: "PrepareCloseAsync" }
            && call.ArgumentList.Arguments.Any(arg => arg.Expression.ToString() == "Root.XamlRoot"));
        var hide = calls.FirstOrDefault(call => call.Expression is MemberAccessExpressionSyntax
            { Expression: IdentifierNameSyntax { Identifier.ValueText: "AppWindow" }, Name.Identifier.ValueText: "Hide" });
        Assert.IsNotNull(prepare, "MainWindow must await HostPage.PrepareCloseAsync with the window's XamlRoot.");
        Assert.IsNotNull(hide, "MainWindow must hide the window after preparing to close.");
        Assert.IsTrue(prepare.Span.End <= hide.SpanStart, "MainWindow must prepare the host page before hiding the window.");

        Assert.IsTrue(hostSettings.Contains("internal bool IsBusy => busy;", StringComparison.Ordinal),
            "HostSettingsView must expose IsBusy so HostPage can detect in-flight host writes.");
        Assert.IsTrue(hostPage.Contains("internal bool HasPendingWriteOperations", StringComparison.Ordinal)
            && hostPage.Contains("settingsView is { IsBusy: true }", StringComparison.Ordinal),
            "HostPage.HasPendingWriteOperations must include pendingOperations and HostSettingsView.IsBusy.");
        Assert.IsTrue(hostPage.Contains("Host_CloseBusyTitle", StringComparison.Ordinal)
            && hostPage.Contains("Host_CloseBusyMessage", StringComparison.Ordinal)
            && hostPage.Contains("throw new OperationCanceledException()", StringComparison.Ordinal),
            "HostPage.PrepareCloseAsync must prompt for confirmation and cancel close when user declines.");
    }

    [TestMethod]
    public async Task ApplyLanguage_SyncsCoreResourcesAcrossAsyncSwitchAndBackgroundThreads()
    {
        var previousDefaultUi = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
        var previousResourceCulture = ExHyperV.Properties.SR.Culture;
        string previousPref = L10n.CurrentPreference;
        try
        {
            L10n.ApplyLanguage("zh-CN");
            Assert.AreEqual("当前", ExHyperV.Properties.SR.VmCheckpointService_NodeLabelCurrent);
            Assert.AreEqual("宿主机硬件不支持嵌套隔离",
                CoreMessageResolver.ResolveConditionReason(VmModificationCondition.RequiresHardwareIsolation()));

            // Simulate SettingsPage.OnLanguageChanged (async method whose AsyncLocal mutations do not flow back).
            await Task.Run(async () =>
            {
                await Task.Yield();
                L10n.ApplyLanguage("en");
            });

            Assert.AreEqual("en-US", L10n.UiCulture.Name);
            Assert.AreEqual("en-US", ExHyperV.Properties.SR.Culture?.Name);
            Assert.AreEqual("Current", ExHyperV.Properties.SR.VmCheckpointService_NodeLabelCurrent);
            Assert.AreEqual("Origin", ExHyperV.Properties.SR.VmCheckpointService_NodeLabelOrigin);
            Assert.AreEqual("Host lacks hardware isolation support.",
                CoreMessageResolver.ResolveConditionReason(VmModificationCondition.RequiresHardwareIsolation()));
            Assert.AreEqual("Supported on Generation 2 VMs only", ExHyperV.Properties.SR.Common_Gen2VmOnly);

            var bgResults = await Task.Run(() => (
                Current: ExHyperV.Properties.SR.VmCheckpointService_NodeLabelCurrent,
                Reason: CoreMessageResolver.ResolveConditionReason(VmModificationCondition.RequiresHardwareIsolation()),
                Sr: ExHyperV.Properties.SR.Common_Gen2VmOnly,
                Boot: VmBootService.CreateGen1(1).Name,
                Adapter: new VmNetworkAdapter().SwitchName,
                Host: HostPcieService.GetAssignmentDisplayName(HostPcieService.HostKey)));
            Assert.AreEqual("Current", bgResults.Current);
            Assert.AreEqual("Host lacks hardware isolation support.", bgResults.Reason);
            Assert.AreEqual("Supported on Generation 2 VMs only", bgResults.Sr);
            Assert.AreEqual("Optical Drive", bgResults.Boot);
            Assert.AreEqual("Disconnected", bgResults.Adapter);
            Assert.AreEqual("Host", bgResults.Host);

            // Switch back to Simplified Chinese asynchronously and verify all layers revert to zh-CN.
            await Task.Run(async () =>
            {
                await Task.Yield();
                L10n.ApplyLanguage("zh-CN");
            });

            Assert.AreEqual("zh-CN", L10n.UiCulture.Name);
            Assert.IsTrue(L10n.IsChinese);
            Assert.AreEqual("当前", ExHyperV.Properties.SR.VmCheckpointService_NodeLabelCurrent);
            Assert.AreEqual("初始状态", ExHyperV.Properties.SR.VmCheckpointService_NodeLabelOrigin);
            Assert.AreEqual("宿主机硬件不支持嵌套隔离",
                CoreMessageResolver.ResolveConditionReason(VmModificationCondition.RequiresHardwareIsolation()));
            Assert.AreEqual("仅第 2 代虚拟机支持", ExHyperV.Properties.SR.Common_Gen2VmOnly);
            Assert.AreEqual("光驱", VmBootService.CreateGen1(1).Name);
            Assert.AreEqual("未连接", new VmNetworkAdapter().SwitchName);
            Assert.AreEqual("宿主机", HostPcieService.GetAssignmentDisplayName(HostPcieService.HostKey));
        }
        finally
        {
            L10n.ApplyLanguage(previousPref);
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUi;
            ExHyperV.Properties.SR.Culture = previousResourceCulture;
        }
    }
}
