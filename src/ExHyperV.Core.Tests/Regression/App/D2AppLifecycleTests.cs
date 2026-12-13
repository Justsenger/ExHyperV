using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class D2AppLifecycleTests
{
    private const string HostPagePath = "UI/Pages/Host/HostPage.xaml.cs";
    private const string ConsoleWindowPath = "UI/Pages/VirtualMachines/Console/ConsoleWindow.xaml.cs";
    private const string StorageViewPath = "UI/Pages/VirtualMachines/Settings/Storage/VmStorageSettingsView";

    [TestMethod]
    public void HostDeviceSamplingRestartWaitsForPreviousSampleAndQuery()
    {
        var loop = ReadMethod(HostPagePath, "SampleDeviceLoopAsync");
        AssertSequence(loop.ToString(),
            "await activeDeviceSampleTask.WaitAsync(token)",
            "token.ThrowIfCancellationRequested()",
            "deviceTelemetry ??=",
            "networkTelemetry ??=",
            "hostVmQuery ??=",
            "await StartDeviceSample(() => HostTelemetrySampler.SampleDevicesAsync",
            ", token).WaitAsync(token)");

        var start = ReadMethod(HostPagePath, "StartDeviceSample");
        AssertSequence(start.ToString(), "Task.Run(sample, token)", "activeDeviceSampleTask = work", "return work");

        var query = ReadMethod("UI/Pages/Host/HostTelemetrySampler.cs", "ReadVmScopeAsync");
        var wait = query.DescendantNodes().OfType<ConditionalExpressionSyntax>()
            .Single(expression => expression.Condition.ToString() == "reusableQuery == null" && expression.WhenTrue is AwaitExpressionSyntax);
        StringAssert.Contains(wait.WhenTrue.ToString(), "queryTask.WaitAsync(cancellationToken)");
        Assert.AreEqual("await queryTask.ConfigureAwait(false)", wait.WhenFalse.ToString());
    }

    [TestMethod]
    public void HostDeviceShutdownDefersDisposalWhileEitherTaskIsRunning()
    {
        var stop = ReadMethod(HostPagePath, "StopAsync");
        var guardedDisposal = stop.Statements.OfType<IfStatementSyntax>()
            .Single(statement => statement.Condition.ToString() == "deviceDrain.IsCompleted");
        AssertSequence(stop.ToString(),
            "deviceCts?.Cancel()",
            "var deviceDrain = Task.WhenAll(deviceTask, activeDeviceSampleTask)",
            ".Append(deviceDrain)",
            "await UiEvent.WaitBoundedAsync(drainTask",
            "if (deviceDrain.IsCompleted)");
        AssertSequence(guardedDisposal.Statement.ToString(), "dev?.Dispose()", "net?.Dispose()", "UiEvent.DisposeAsyncBounded(vmQuery");
        var deferred = (BlockSyntax)guardedDisposal.Else!.Statement;
        Assert.AreEqual("UiEvent.DisposeAfter(deviceDrain, dev, net, vmQuery);", deferred.Statements.Single().ToString());
    }

    [TestMethod]
    public void ConsoleCloseDuringSwitchKeepsTheOriginalMappingUntilCleanup()
    {
        var switching = ReadMethod(ConsoleWindowPath, "SwitchAsync");
        const string closeGuard = "if (closing || exiting) return;";
        AssertSequence(switching.ToString(),
            closeGuard,
            "var previous = vm;",
            "await StopMonitoringAsync();",
            closeGuard,
            "await externalMuteSave;",
            closeGuard,
            "WindowsByVm.TryAdd(target.Id, this)",
            "vm = target;",
            "RemoveVmMapping(previous.Id)");
        Assert.HasCount(1, switching.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(assignment => assignment.Left.ToString() == "vm").ToArray());
        Assert.DoesNotContain("WindowsByVm.Add(", switching.ToString());
        AssertSequence(ReadMethod(ConsoleWindowPath, "RequestSwitch").ToString(),
            "if (switchWork.IsCompleted)", "switchWork = SwitchAsync(target)");
        AssertSequence(ReadMethod(ConsoleWindowPath, "OnClosed").ToString(),
            "closing = true;", "closed = true;", "RemoveVmMapping(vm.Id)");
        AssertSequence(ReadMethod(ConsoleWindowPath, "RemoveVmMapping").ToString(),
            "WindowsByVm.TryGetValue(id, out var owner)", "ReferenceEquals(owner, this)", "WindowsByVm.Remove(id)");
    }

    [TestMethod]
    public void ConsoleReopenEvictsClosedMappingWithoutRecursion()
    {
        var open = ReadMethod(ConsoleWindowPath, "OpenOrGetCloseWork");
        var retry = open.Statements.OfType<WhileStatementSyntax>().Single();
        Assert.AreEqual("!exiting", retry.Condition.ToString());
        var cases = ((BlockSyntax)retry.Statement).Statements.OfType<IfStatementSyntax>().ToArray();
        var missing = cases.Single(statement => statement.Condition.ToString().StartsWith("!WindowsByVm.TryGetValue(", StringComparison.Ordinal));
        AssertSequence(missing.Statement.ToString(), "new ConsoleWindow(target)", "WindowsByVm.Add(target.Id, window)", "return null;");
        var stale = cases.Single(statement => statement.Condition.ToString().Contains("existing.closed", StringComparison.Ordinal));
        StringAssert.Contains(stale.Condition.ToString(), "existing.closeWork is { IsCompleted: true }");
        StringAssert.Contains(stale.Condition.ToString(), "existing.vm.Id != target.Id");
        AssertSequence(stale.Statement.ToString(), "WindowsByVm.Remove(target.Id)", "continue;");
        var closing = cases.Single(statement => statement.Condition.ToString() == "existing.closing");
        StringAssert.Contains(closing.Statement.ToString(), "return existing.closeWork;");
        Assert.DoesNotContain("Open(target)", open.ToString());
        Assert.DoesNotContain("OpenOrGetCloseWork(", open.ToString());
        var request = ReadMethod(ConsoleWindowPath, "Open");
        var wait = request.DescendantNodes().OfType<WhileStatementSyntax>().Single();
        AssertSequence(wait.ToString(), "await waitFor;", "waitFor = OpenOrGetCloseWork(target, autoStartIfStopped);");
        Assert.DoesNotContain("Open(target)", request.ToString());
    }

    [TestMethod]
    public void ConsoleFullscreenTransitionPreservesFixedResolutionAcrossBackends()
    {
        var changed = ReadMethod(ConsoleWindowPath, "OnAppWindowChanged");
        var fullscreenGuard = changed.Statements.OfType<IfStatementSyntax>()
            .Single(statement => statement.Condition.ToString() == "updatingFullscreen");
        Assert.AreEqual("return;", fullscreenGuard.Statement.ToString());
        AssertSequence(changed.ToString(),
            "lastPresenterKind = kind;",
            "lastPresenterState = state;",
            "SyncCompositorBoost();",
            "if (updatingFullscreen) return;",
            "if (previousSize.Width > 0 && currentSize == previousSize) return;",
            "autoResizes.TryConsume(",
            "fixedSize = null;");

        var setFullscreen = ReadMethod(ConsoleWindowPath, "SetFullscreen");
        AssertSequence(setFullscreen.ToString(),
            "updatingFullscreen = true;",
            "updatingFullscreen = false;",
            "autoResizes.Clear();",
            "TrackAutoResize(sizeBefore, AppWindow.Size);",
            "FitWindowToAspect();",
            "RestoreGuestSizeIfNeeded();");
    }

    [TestMethod]
    public void ConsoleSessionSwitchUsesWaitingForFrameFastPathAndClearsSwitchFreezeOnClose()
    {
        const string connectionPath = "UI/Pages/VirtualMachines/Console/ConsoleWindow.Connection.cs";
        var startConn = ReadMethod(connectionPath, "StartConnectionAsync");
        StringAssert.Contains(startConn.ToString(), "SetView(View.WaitingForFrame);");
        Assert.DoesNotContain("snapshot == null ? View.Connected : View.WaitingForFrame", startConn.ToString());

        var monitor = ReadMethod(connectionPath, "MonitorAsync");
        AssertSequence(monitor.ToString(),
            "bool fastSwitch = reconnect && fastModeSwitch && cachedSettingsRow != null",
            "await DropConnectionAsync();",
            "if (fastSwitch)",
            "StartConnectionAsync(id, mode, token, fastAttempt.Token, cachedSettingsRow!)");

        var onClosed = ReadMethod(ConsoleWindowPath, "OnClosed");
        AssertSequence(onClosed.ToString(), "blankFrameRevealTimer.Stop();", "ClearResizeFreeze();", "ClearSwitchFreeze();");

        var renderToolbar = ReadMethod("UI/Pages/VirtualMachines/Console/ConsoleWindow.Toolbar.cs", "Render");
        AssertSequence(renderToolbar.ToString(),
            "Zoom.IsEnabled = CapsuleZoom.IsEnabled = connected && !disabled;",
            "Fps.IsEnabled = CapsuleFps.IsEnabled = connected && !disabled;",
            "Fullscreen.IsEnabled = fullscreen || (connected && !disabled);",
            "backend.Settings.GetConsoleSupportModificationCondition(",
            "CoreMessageResolver.ResolveConditionReason(enableCondition)");

        var enableConsole = ReadMethod("UI/Pages/VirtualMachines/Console/ConsoleWindow.Toolbar.cs", "EnableConsoleAsync");
        AssertSequence(enableConsole.ToString(),
            "backend.Settings.SetConsoleSupportAsync(id, true)",
            "cachedSettingsRow = null;",
            "consoleEnablePending = true;",
            "RefreshSoon();");
    }

    [TestMethod]
    public void StoragePreReadCancellationPreventsFirstWrite()
    {
        var runner = ReadMethod(StorageViewPath + ".Task.cs", "RunStorageTaskAsync");
        AssertSequence(runner.ToString(),
            "var ct = CancellationToken;",
            "Task.Run(() => write(progress, ct))",
            "catch (OperationCanceledException ex) when (ct.IsCancellationRequested && ex.CancellationToken == ct) { return; }",
            "SettingsCache.Invalidate");

        var apply = ReadMethod(StorageViewPath + ".Apply.cs", "ApplyDetailsAsync");
        var workflow = apply.DescendantNodes().OfType<ParenthesizedLambdaExpressionSyntax>()
            .Single(lambda => lambda.ParameterList.ToString() == "(progress, ct)").Block!;
        AssertSequence(workflow.ToString(),
            "ct.ThrowIfCancellationRequested();",
            "var inventoryTask = AppBackend.Current.Settings.GetVmStorageItemsAsync(VmId)",
            "await inventoryTask.WaitAsync(ct)",
            "catch (OperationCanceledException ex)",
            "ct.ThrowIfCancellationRequested();",
            "if (!inventory.HasData) return Failure(inventory);");
        var writes = workflow.Statements.OfType<ForStatementSyntax>().Single();
        AssertSequence(writes.Statement.ToString(),
            "if (i == 0) ct.ThrowIfCancellationRequested();",
            "await step.Write(selected)");
    }

    [TestMethod]
    public void ShutdownWatchdogArmsBeforeCleanupAndBypassesProcessExit()
    {
        var shutdown = ReadMethod("App.xaml.cs", "Shutdown");
        var callback = shutdown.DescendantNodes().OfType<ParenthesizedLambdaExpressionSyntax>().Single().Block!;
        Assert.AreEqual(2, callback.Statements.Count);
        AssertSequence(callback.ToString(), "Thread.Sleep(2500);", "TerminateProcess((nint)(-1), 0);");
        AssertSequence(shutdown.ToString(),
            "watchdog.Start();", "ReleaseSingleInstance();", "WindowsInstallCoordinator.Shutdown();",
            "ipcClient.Dispose();", "SharedBackgroundServices.ShutdownAsync()", "Exit();");
        AssertSequence(ReadAppSource("App.xaml.cs"), "[LibraryImport(\"kernel32.dll\")]", "partial int TerminateProcess(");
        StringAssert.Contains(ReadMethod("Diagnostics/AppDiagnostics.cs", "Start").ToString(),
            "AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();");
        AssertSequence(ReadMethod("Diagnostics/AppDiagnostics.cs", "Shutdown").ToString(),
            "Write(\"App\", \"ProcessExit\");", "log?.Dispose();");
    }

    [TestMethod]
    public void NormalRollingLogDisposalFlushesPendingExitRecord()
    {
        string directory = Directory.CreateTempSubdirectory("ExHyperV-D2-").FullName;
        try
        {
            using (var log = new RollingLog(directory, enabled: true, verbose: false))
            {
                log.Write(TraceEventType.Information, "App", "PendingRecord");
                log.Write(TraceEventType.Information, "App", "ProcessExit");
            }

            string persisted = File.ReadAllText(Path.Combine(directory, "runtime-0.log"));
            AssertSequence(persisted, "event=PendingRecord", "event=ProcessExit");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static BlockSyntax ReadMethod(string path, string name) => CSharpSyntaxTree.ParseText(ReadAppSource(path))
        .GetCompilationUnitRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
        .Single(method => method.Identifier.ValueText == name).Body!;

    private static string ReadAppSource(string path)
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
            {
                string file = Path.Combine(folder.FullName, "src", "ExHyperV.App", path);
                if (File.Exists(file)) return File.ReadAllText(file);
            }
        }

        throw new FileNotFoundException("Could not locate the App source file.", path);
    }

    private static void AssertSequence(string source, params string[] fragments)
    {
        int offset = 0;
        foreach (string fragment in fragments)
        {
            int index = source.IndexOf(fragment, offset, StringComparison.Ordinal);
            Assert.IsGreaterThanOrEqualTo(0, index, $"Missing or out of order: {fragment}");
            offset = index + fragment.Length;
        }
    }
}
