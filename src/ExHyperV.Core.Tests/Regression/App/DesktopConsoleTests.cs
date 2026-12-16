using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using ExHyperV.App;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class DesktopConsoleTests
{
    private sealed class AppNames : IProgress<IReadOnlyList<ConsoleGuestApp>>
    {
        public IReadOnlyList<ConsoleGuestApp>? Items { get; private set; }
        public void Report(IReadOnlyList<ConsoleGuestApp> value) => Items = value;
    }

    [TestMethod]
    public async Task GuestAppNamesAreReadyBeforeIconsAndCannotBeRetargeted()
    {
        const string rows = """
            [{"Name":"Calculator","Id":"Calc!App"},{"Name":"Event Viewer","Id":"EventVwr"},{"Name":"Custom App","Id":"CustomApp"}]
            [{"Name":"Changed","Id":"Calc!App","Icon":"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=","Category":1},{"Name":"Event Viewer","Id":"EventVwr","Icon":"","Category":2},{"Name":"Custom App","Id":"CustomApp","Icon":"","Category":0},{"Name":"Extra","Id":"Other","Category":0}]
            """;
        var names = new AppNames();
        using var input = new StringReader(rows);
        var apps = await LocalConsoleAppCatalog.ReadOutputAsync(input, names, CancellationToken.None);
        Assert.IsNotNull(names.Items);
        Assert.HasCount(3, names.Items);
        Assert.HasCount(3, apps);
        var calc = apps.Single(a => a.Id == "Calc!App");
        var eventVwr = apps.Single(a => a.Id == "EventVwr");
        var custom = apps.Single(a => a.Id == "CustomApp");
        Assert.AreEqual("Calculator", calc.Name);
        Assert.AreEqual(names.Items.Single(a => a.Id == "Calc!App").Arguments, calc.Arguments);
        Assert.IsNotNull(calc.Icon);
        Assert.AreEqual(ConsoleGuestAppCategory.BuiltIn, calc.Category);
        Assert.AreEqual(ConsoleGuestAppCategory.SystemTool, eventVwr.Category);
        Assert.AreEqual(ConsoleGuestAppCategory.Installed, custom.Category);
    }

    [TestMethod]
    public async Task GuestAppCatalogHandlesEmptyMissingAndCancelledReads()
    {
        var names = new AppNames();
        using var empty = new StringReader("[]");
        Assert.HasCount(0, await LocalConsoleAppCatalog.ReadOutputAsync(empty, names, CancellationToken.None));
        using var missing = new StringReader("");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LocalConsoleAppCatalog.ReadOutputAsync(missing, names, CancellationToken.None));
        using var pending = new StringReader("""[{"Name":"Calculator","Id":"Calc!App"}]""");
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            LocalConsoleAppCatalog.ReadOutputAsync(pending, names, new CancellationToken(true)));
        Assert.IsNull(names.Items);
    }

    [TestMethod]
    public void ApplicationTilesLaunchOnlyRegisteredGuestIds()
    {
        const string apps = """
            [
                {"Name":"Calculator","Id":"Microsoft.WindowsCalculator_8wekyb3d8bbwe!App","Icon":"bad"},
                {"Name":"Duplicate","Id":"microsoft.windowscalculator_8wekyb3d8bbwe!app"},
                {"Name":"System utility","Id":"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\charmap.exe"},
                {"Name":"Local path","Id":"C:\\ignored.exe"},
                {"Name":"Path traversal","Id":"..\\file"},
                {"Name":"Quoted","Id":"fake\" /select,xyz"},
                {"Name":"Missing"}
            ]
            """;
        var result = ConsoleGuestApp.Parse(apps);
        Assert.HasCount(2, result);
        var calculator = result.Single(a => a.Name == "Calculator");
        Assert.IsNull(calculator.Icon);
        Assert.AreEqual("\"shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App\"", calculator.Arguments);
        Assert.AreEqual("\"shell:AppsFolder\\{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\charmap.exe\"", result.Single(a => a.Name == "System utility").Arguments);
    }

    [TestMethod]
    public void HyperVSocketEndPointSerializesSockAddrHvLayout()
    {
        var vmId = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        var serviceId = Guid.Parse("999e53d4-3d5c-4c3e-8779-bed06ec056e1");
        var endpoint = new HyperVSocketEndPoint(vmId, serviceId);
        var raw = endpoint.Serialize();
        Assert.AreEqual(36, raw.Size);
        Assert.AreEqual(HyperVSocketEndPoint.AfHyperV, raw.Family);
        Assert.AreEqual(0, raw[2]);
        Assert.AreEqual(0, raw[3]);
        var restored = (HyperVSocketEndPoint)endpoint.Create(raw);
        Assert.AreEqual(vmId, restored.VmId);
        Assert.AreEqual(serviceId, restored.ServiceId);
    }

    [TestMethod]
    public void HvDirectSessionEscapesAndUnescapesCliXmlStrings()
    {
        const string sample = "Line1\r\nLine2\t<tag attr=\"v\" & 'x'> literal _x000A_ 中文";
        string escaped = HvDirectSession.EscapeCliXmlString(sample);
        Assert.IsFalse(escaped.Contains('\r'));
        Assert.IsFalse(escaped.Contains('\n'));
        Assert.IsTrue(escaped.Contains("_x000D__x000A_"));
        Assert.IsTrue(escaped.Contains("_x005F_x000A_"));
        string xmlDecoded = System.Xml.Linq.XElement.Parse($"<S>{escaped}</S>").Value;
        Assert.AreEqual(sample, HvDirectSession.UnescapeCliXmlString(xmlDecoded));
    }

    [TestMethod]
    public void FreeRdpRailSessionAllowsGpuPresentationRequestBeforeStartAndRejectsZeroWindowAttach()
    {
        var options = new ConsoleConnectionOptions
        {
            VmId = Guid.NewGuid(),
            Width = 1280,
            Height = 720,
            DesktopScale = 100
        };
        using var session = new FreeRdpRailSession(options, null, "user", "pass", program: null, arguments: null);
        Assert.IsFalse(session.IsReady);
        Assert.IsFalse(session.GpuPresentationEnabled);
        Assert.IsTrue(session.EnableGpuPresentation(true));
        Assert.IsFalse(session.GpuPresentationEnabled); // Only becomes active once native RAIL connection initializes DComp.
        Assert.IsFalse(session.AttachWindowHwnd(0, 1234));
        Assert.IsFalse(session.AttachWindowHwnd(1, 0));
        Assert.AreEqual(0, session.FlushWindowPresent(0, false));
        Assert.AreEqual(0, session.FlushWindowPresent(1, true));
        Assert.IsFalse(session.EnableGpuPresentation(false));
    }

    [TestMethod]
    public void RailInitialWindowFilterMinimizesPreExistingWindowsAndAllowsLaterRestore()
    {
        var filter = new ConsoleRailInitialWindowFilter();
        Assert.IsTrue(filter.IsSuppressing);

        // Pre-existing top-level window is suppressed and minimized once.
        var first = filter.Evaluate(0x704BA, showState: 5, ownerWindowId: 0, style: 0x800F0000, extendedStyle: 0, width: 1125, height: 634);
        Assert.AreEqual((true, true), first);
        Assert.AreEqual(1, filter.PendingSuppressedCount);
        Assert.AreEqual(1, filter.PendingMinimizeCount);

        // Subsequent title/position update before minimize completes stays suppressed without re-sending SC_MINIMIZE.
        var second = filter.Evaluate(0x704BA, showState: 5, ownerWindowId: 0, style: 0x800F0000, extendedStyle: 0, width: 1125, height: 634);
        Assert.AreEqual((true, false), second);
        Assert.AreEqual(1, filter.PendingMinimizeCount);

        // Owned/tool windows and 0x0 shell windows during initial sweep are suppressed without SC_MINIMIZE
        // and must not keep PendingMinimizeCount non-zero.
        var popup = filter.Evaluate(0x80001, showState: 5, ownerWindowId: 0x704BA, style: 0x80000000, extendedStyle: 0x80, width: 300, height: 200);
        Assert.AreEqual((true, false), popup);
        var zeroShell = filter.Evaluate(0x504B6, showState: 5, ownerWindowId: 0, style: 0x80000000, extendedStyle: 0x8000088, width: 0, height: 0);
        Assert.AreEqual((true, false), zeroShell);
        Assert.AreEqual(1, filter.PendingMinimizeCount);

        // Guest confirms the pre-existing window is now minimized (SW_SHOWMINIMIZED = 2).
        var minimized = filter.Evaluate(0x704BA, showState: 2, ownerWindowId: 0, style: 0x800F0000, extendedStyle: 0, width: 146, height: 28);
        Assert.AreEqual((false, false), minimized);
        Assert.AreEqual(0, filter.PendingMinimizeCount);
        Assert.AreEqual(2, filter.PendingSuppressedCount); // popup + zero-size shell window remain suppressed

        filter.EndSuppression();
        Assert.IsFalse(filter.IsSuppressing);

        // A newly launched user app appears immediately.
        var launched = filter.Evaluate(0x9011C, showState: 5, ownerWindowId: 0, style: 0x000F0000, extendedStyle: 0, width: 800, height: 600);
        Assert.AreEqual((false, false), launched);

        // Re-launching the minimized single-instance app restores it cleanly onto the host.
        var restored = filter.Evaluate(0x704BA, showState: 5, ownerWindowId: 0, style: 0x800F0000, extendedStyle: 0, width: 1125, height: 634);
        Assert.AreEqual((false, false), restored);

        // A stubborn pre-existing popup that never minimized stays suppressed until deleted.
        var stubborn = filter.Evaluate(0x80001, showState: 5, ownerWindowId: 0x704BA, style: 0x80000000, extendedStyle: 0x80, width: 300, height: 200);
        Assert.AreEqual((true, false), stubborn);
        filter.OnWindowDeleted(0x80001);
        filter.OnWindowDeleted(0x504B6);
        Assert.AreEqual(0, filter.PendingSuppressedCount);
    }

    [TestMethod]
    public void RailInitialWindowFilterSuppressesPreExistingSurfaceBeforeLateWindowCreateAndWaitsForStreamingSurfaces()
    {
        var filter = new ConsoleRailInitialWindowFilter();
        // HiDef RAIL sends WindowSurface frames for pre-existing windows before WindowCreate.
        filter.ObservePreExistingSurface(0x9011C);
        filter.ObservePreExistingSurface(0x704BA);

        // Even if suppression ends before WindowCreate arrives, a window whose surface was seen
        // during suppression is still suppressed and minimized when its WindowCreate arrives.
        filter.EndSuppression();
        var lateVisible = filter.Evaluate(0x9011C, showState: 5, ownerWindowId: 0, style: 0x000F0000, extendedStyle: 0, width: 1580, height: 1046);
        Assert.AreEqual((true, true), lateVisible);

        // A pre-existing window whose WindowCreate arrives already minimized releases cleanly.
        var lateAlreadyMinimized = filter.Evaluate(0x704BA, showState: 2, ownerWindowId: 0, style: 0x000F0000, extendedStyle: 0, width: 292, height: 56);
        Assert.AreEqual((false, false), lateAlreadyMinimized);
        var laterRestore = filter.Evaluate(0x704BA, showState: 5, ownerWindowId: 0, style: 0x000F0000, extendedStyle: 0, width: 1100, height: 700);
        Assert.AreEqual((false, false), laterRestore);

        // Sweep settle policy must NOT expire at +2500ms while initial WindowSurface frames are still arriving.
        Assert.IsFalse(ConsoleRailInitialWindowFilter.IsSweepSettled(
            nowTick: 12_550, loginCompletedTick: 10_000,
            hasWindowCreateSnapshot: false, hasPendingMinimizes: false,
            lastInitialSurfaceTick: 12_480, lastWindowCreateTick: 0,
            lastSuppressedActivityTick: 0, lastMinimizeSentTick: 0));

        // Once WindowCreate snapshot arrives and SC_MINIMIZE is in flight, keep waiting.
        Assert.IsFalse(ConsoleRailInitialWindowFilter.IsSweepSettled(
            nowTick: 12_700, loginCompletedTick: 10_000,
            hasWindowCreateSnapshot: true, hasPendingMinimizes: true,
            lastInitialSurfaceTick: 12_580, lastWindowCreateTick: 12_650,
            lastSuppressedActivityTick: 12_650, lastMinimizeSentTick: 12_650));

        // After minimizes complete and activity has been quiet for 300ms, sweep settles.
        Assert.IsTrue(ConsoleRailInitialWindowFilter.IsSweepSettled(
            nowTick: 13_000, loginCompletedTick: 10_000,
            hasWindowCreateSnapshot: true, hasPendingMinimizes: false,
            lastInitialSurfaceTick: 12_580, lastWindowCreateTick: 12_650,
            lastSuppressedActivityTick: 12_680, lastMinimizeSentTick: 12_650));

        // Clean guest desktop with zero surfaces/windows settles after emptyDesktopFallbackMs.
        Assert.IsTrue(ConsoleRailInitialWindowFilter.IsSweepSettled(
            nowTick: 12_550, loginCompletedTick: 10_000,
            hasWindowCreateSnapshot: false, hasPendingMinimizes: false,
            lastInitialSurfaceTick: 0, lastWindowCreateTick: 0,
            lastSuppressedActivityTick: 0, lastMinimizeSentTick: 0));
    }

    [TestMethod]
    public void RailKeepsFloatingComboListsSeparateFromOrdinaryChildren()
    {
        Assert.IsTrue(ConsoleRailWindowPolicy.IsFloatingChild(0x40000000, 0x88));
        Assert.IsFalse(ConsoleRailWindowPolicy.IsFloatingChild(0x40000000, 0x80));
        Assert.IsFalse(ConsoleRailWindowPolicy.IsFloatingChild(0x40000000, 0x08));
        Assert.IsFalse(ConsoleRailWindowPolicy.IsFloatingChild(0x80000000, 0x80088));
    }

    [TestMethod]
    public void RailSuppressesGuestSnapStripWithoutHidingAppWindowsOrMenus()
    {
        static bool Suppressed(int x, int y, int w, int h, uint style = 0x80000000, uint ex = 0x80088) =>
            ConsoleRailWindowPolicy.IsGuestSnapStrip(style, ex, x, y, w, h, 2880, 1920);

        Assert.IsTrue(Suppressed(0, 0, 2880, 720));
        Assert.IsTrue(ConsoleRailWindowPolicy.IsGuestSnapStrip(0x90000000, 0x80088, 0, 0, 1920, 360, 1920, 1080));
        Assert.IsFalse(Suppressed(2140, 808, 78, 35));
        Assert.IsFalse(Suppressed(1954, 953, 412, 268));
        Assert.IsFalse(Suppressed(0, 0, 412, 268));
        Assert.IsFalse(Suppressed(0, 0, 2880, 720, 0x80C00000));
        Assert.IsFalse(Suppressed(0, 0, 2880, 720, ex: 0x80080));
        Assert.IsFalse(Suppressed(0, 0, 2880, 1920));
        Assert.IsFalse(Suppressed(0, 1200, 2880, 720));
    }

    [TestMethod]
    public void RailResizeHaloAppliesOnlyToResizableNonMaximizedTopLevelWindowsAndMapsOuterPointsToEdges()
    {
        Assert.IsTrue(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x000F0000, 0, 5, 200, 200, 1200, 800, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x000F0000, 0, 3, 0, 0, 2880, 1920, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x000F0000, 0, 2, -32000, -32000, 160, 28, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x000F0000, 0, 0, 200, 200, 1200, 800, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x000F0000, 0, 5, 0, 0, 2880, 1920, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0x1234, 0x000F0000, 0, 5, 200, 200, 600, 400, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x80000000, 0, 5, 200, 200, 600, 400, 2880, 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.ShouldUseResizeHalo(0, 0x000F0000, 0x80, 5, 200, 200, 600, 400, 2880, 1920));

        Assert.AreEqual((7, 5), ConsoleRailWindowPolicy.ComputeResizeHaloMargins(96));
        Assert.AreEqual((11, 8), ConsoleRailWindowPolicy.ComputeResizeHaloMargins(144));
        Assert.AreEqual((14, 10), ConsoleRailWindowPolicy.ComputeResizeHaloMargins(192));

        Assert.AreEqual((296, 500), ConsoleRailWindowPolicy.MapHaloPointToGuest(290, 500, 300, 200, 1000, 700));
        Assert.AreEqual((298, 500), ConsoleRailWindowPolicy.MapHaloPointToGuest(298, 500, 300, 200, 1000, 700));
        Assert.AreEqual((1303, 500), ConsoleRailWindowPolicy.MapHaloPointToGuest(1310, 500, 300, 200, 1000, 700));
        Assert.AreEqual((1301, 500), ConsoleRailWindowPolicy.MapHaloPointToGuest(1301, 500, 300, 200, 1000, 700));
        Assert.AreEqual((700, 201), ConsoleRailWindowPolicy.MapHaloPointToGuest(700, 192, 300, 200, 1000, 700));
        Assert.AreEqual((700, 903), ConsoleRailWindowPolicy.MapHaloPointToGuest(700, 910, 300, 200, 1000, 700));
        Assert.AreEqual((296, 201), ConsoleRailWindowPolicy.MapHaloPointToGuest(290, 192, 300, 200, 1000, 700));
        Assert.AreEqual((1303, 903), ConsoleRailWindowPolicy.MapHaloPointToGuest(1310, 910, 300, 200, 1000, 700));
    }

    [TestMethod]
    public void RailMatchesSpawnedGuestWindowsToCatalogAppsByTitleOrToken()
    {
        ConsoleGuestApp[] catalog =
        [
            new("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "设置", null),
            new("Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App", "录音机", null),
            new("Microsoft.Paint_8wekyb3d8bbwe!App", "画图", null),
            new("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "记事本", null),
            new("MSEdge", "Microsoft Edge", null),
        ];

        Assert.AreEqual("设置", ConsoleRailWindowPolicy.TryMatchCatalogApp("设置", catalog)?.Name);
        Assert.AreEqual("画图", ConsoleRailWindowPolicy.TryMatchCatalogApp("无标题 - 画图", catalog)?.Name);
        Assert.AreEqual("Microsoft Edge", ConsoleRailWindowPolicy.TryMatchCatalogApp("新标签页 - 个人 - Microsoft\u200B Edge", catalog)?.Name);
        Assert.AreEqual("记事本", ConsoleRailWindowPolicy.TryMatchCatalogApp("无标题 - Notepad", catalog)?.Name);
        Assert.AreEqual("记事本", ConsoleRailWindowPolicy.TryMatchCatalogApp("Notepad", catalog)?.Name);
        Assert.IsNull(ConsoleRailWindowPolicy.TryMatchCatalogApp("未匹配窗口", catalog));
        Assert.IsNull(ConsoleRailWindowPolicy.TryMatchCatalogApp("", catalog));

        var noIconIdentity = ConsoleAppShortcutService.BuildIdentity(Guid.NewGuid(), catalog[0]);
        Assert.IsNull(noIconIdentity.IconPath, "Unloaded catalog apps must not pin ExHyperV's fallback diamond icon on guest taskbar windows.");
        Assert.IsFalse(ConsoleAppShortcutService.IsAppSpecificIconPath(ConsoleAppShortcutService.ResolveFallbackAppIconFile()));
        Assert.IsFalse(ConsoleAppShortcutService.IsAppSpecificIconPath(Environment.ProcessPath));
    }

    [TestMethod]
    public void AppLauncherQueuesDistinctSelectionsUntilReadyOnlyOnce()
    {
        var queue = new ConsoleAppLaunchQueue();
        var first = new ConsoleGuestApp("SoundRecorder", "Recorder", null);
        var second = new ConsoleGuestApp("Calc", "Calculator", null);
        var third = new ConsoleGuestApp("Notepad", "Notepad", null);
        queue.Begin(first);
        queue.Enqueue(first);
        queue.Enqueue(second);
        queue.Enqueue(second with { Id = "CALC" });
        queue.Enqueue(third);
        CollectionAssert.AreEqual(new[] { second, third }, queue.Drain());
        Assert.HasCount(0, queue.Drain());
        queue.Begin(first);
        queue.Enqueue(second);
        queue.Clear();
        Assert.HasCount(0, queue.Drain());
        queue.Begin(first);
        queue.Enqueue(second);
        queue.Begin(third);
        Assert.HasCount(0, queue.Drain());
    }

    [TestMethod]
    public void AppLaunchTimeoutRequiresAnUnconfirmedDesktopAndNeverTreatsItAsAnApp()
    {
        Assert.IsFalse(ConsoleSessionState.AppSignInTimedOut(true, false, false, null));
        Assert.IsFalse(ConsoleSessionState.AppSignInTimedOut(true, false, false, 19_999));
        Assert.IsTrue(ConsoleSessionState.AppSignInTimedOut(true, false, false, 20_000));
        Assert.IsFalse(ConsoleSessionState.AppSignInTimedOut(false, false, false, 30_000));
        Assert.IsFalse(ConsoleSessionState.AppSignInTimedOut(true, true, false, 30_000));
        Assert.IsFalse(ConsoleSessionState.AppSignInTimedOut(true, false, true, 30_000));
    }

    [TestMethod]
    public void AppSessionWaitsForRemoteAppAndAcceptsALateHandshake()
    {
        Assert.AreEqual(ConsoleAppPhase.Connecting, ConsoleSessionState.AppPhase(true, false, false, null));
        Assert.AreEqual(ConsoleAppPhase.Waiting, ConsoleSessionState.AppPhase(true, false, false, 0));
        Assert.AreEqual(ConsoleAppPhase.Waiting, ConsoleSessionState.AppPhase(true, false, false, 9999));
        Assert.AreEqual(ConsoleAppPhase.Delayed, ConsoleSessionState.AppPhase(true, false, false, 10000));
        Assert.AreEqual(ConsoleAppPhase.Waiting, ConsoleSessionState.AppPhase(true, false, true, 50));
        Assert.AreEqual(ConsoleAppPhase.SignIn, ConsoleSessionState.AppPhase(false, false, true, null));
        Assert.AreEqual(ConsoleAppPhase.Ready, ConsoleSessionState.AppPhase(true, true, true, 30001));
        Assert.AreEqual(ConsoleAppPhase.Ended, ConsoleSessionState.AppPhase(false, false, false, null));
    }

    [TestMethod]
    public void AppSessionOnlyPromptsAgainForRejectedGuestCredentials()
    {
        foreach (uint code in new uint[] { 0x20014, 0x20015, 0x2001B })
        {
            Assert.IsTrue(ConsoleSessionState.CredentialsRejected(code));
            Assert.IsFalse(ConsoleSessionState.NeedsInteractiveSignIn(code));
        }
        foreach (uint code in new uint[] { 0x2000E, 0x20013, 0x20016, 0x20018, 0x2001A })
        {
            Assert.IsFalse(ConsoleSessionState.CredentialsRejected(code));
            Assert.IsTrue(ConsoleSessionState.NeedsInteractiveSignIn(code));
        }
        foreach (uint code in new uint[] { 0, 0x10005, 0x20009, 0x2000D, 0xFFFFFFFE })
        {
            Assert.IsFalse(ConsoleSessionState.CredentialsRejected(code));
            Assert.IsFalse(ConsoleSessionState.NeedsInteractiveSignIn(code));
        }
    }

    [TestMethod]
    public unsafe void WaveHeaderStaysOwnedUntilUnprepareSucceeds()
    {
        nint header = (nint)NativeMemory.AllocZeroed(32);
        nint unplugged = (nint)NativeMemory.AllocZeroed(32);
        nint original = header;
        try
        {
            Assert.IsFalse(ConsoleWaveBuffers.TryReleaseHeader(ref header, 33));
            Assert.IsFalse(ConsoleWaveBuffers.DriverReleased(33));
            Assert.AreEqual(original, header);
            Assert.IsTrue(ConsoleWaveBuffers.TryReleaseHeader(ref header, 0));
            Assert.AreEqual((nint)0, header);
            Assert.IsTrue(ConsoleWaveBuffers.TryReleaseHeader(ref unplugged, 6));
            Assert.AreEqual((nint)0, unplugged);
        }
        finally
        {
            NativeMemory.Free((void*)header);
            NativeMemory.Free((void*)unplugged);
        }
    }

    [TestMethod]
    public unsafe void ReadbackReleasesBothReferencesAfterRenderWorkerStops()
    {
        using var worker = new ConsoleRenderWorker();
        var renderGate = new Lock();
        var gateBox = new System.Runtime.CompilerServices.StrongBox<Lock>(renderGate);
        var gateHandle = GCHandle.Alloc(gateBox);
        nint* vtable = stackalloc nint[3];
        vtable[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&OnReadbackRelease;
        nint* context = stackalloc nint[] { (nint)vtable, GCHandle.ToIntPtr(gateHandle), 0, 0 };
        nint* texture = stackalloc nint[] { (nint)vtable, GCHandle.ToIntPtr(gateHandle), 0, 0 };
        try
        {
            using var readback = new ConsoleSwapChainRenderer.Readback((nint)context, (nint)texture, 1, 1, renderGate,
                () => throw new InvalidOperationException("A disposed readback must skip mapping."));
            worker.Dispose();

            readback.Dispose();
            readback.Dispose();

            Assert.AreEqual((nint)1, context[2]);
            Assert.AreEqual((nint)1, texture[2]);
            Assert.AreEqual((nint)1, context[3]);
            Assert.AreEqual((nint)1, texture[3]);
            Assert.IsNull(readback.Read());
        }
        finally
        {
            gateHandle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe uint OnReadbackRelease(nint instance)
    {
        nint* reference = (nint*)instance;
        var gate = ((System.Runtime.CompilerServices.StrongBox<Lock>)GCHandle.FromIntPtr(reference[1]).Target!).Value!;
        reference[2]++;
        reference[3] = gate.IsHeldByCurrentThread ? 1 : 0;
        return 0;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MailboxCompletionOutlivesStoppedReader(bool complete)
    {
        using var section = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view = section.CreateViewAccessor();
        using var ready = new AutoResetEvent(false);
        using var ack = new AutoResetEvent(false);
        using var map = new Microsoft.Win32.SafeHandles.SafeFileHandle(section.SafeMemoryMappedFileHandle.DangerousGetHandle(), false);
        using var notify = new Microsoft.Win32.SafeHandles.SafeFileHandle(ready.SafeWaitHandle.DangerousGetHandle(), false);
        using var released = new Microsoft.Win32.SafeHandles.SafeFileHandle(ack.SafeWaitHandle.DangerousGetHandle(), false);
        var mailbox = new ConsoleGpuMailbox(map, notify, released);
        using var token = mailbox.RetainCompletion(9);
        mailbox.MarkInFlight(9);
        Assert.AreEqual(9L, view.ReadInt64(5 * sizeof(long)));
        mailbox.Stop();
        mailbox.Read(1, (_, _) => Assert.Fail(), () => { });
        if (complete) token.Complete();
        else token.Abandon();
        token.Complete();
        Assert.AreEqual(complete ? 9L : 0L, view.ReadInt64(4 * sizeof(long)));
        Assert.AreEqual(complete, ack.WaitOne(0));
        Assert.IsFalse(ack.WaitOne(0));
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, true)]
    public void MailboxReportsResizePendingOnlyForRolloverMarker(int marker, bool expectedResize)
    {
        using var section = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view = section.CreateViewAccessor();
        using var ready = new AutoResetEvent(false);
        using var ack = new AutoResetEvent(false);
        using var map = new Microsoft.Win32.SafeHandles.SafeFileHandle(section.SafeMemoryMappedFileHandle.DangerousGetHandle(), false);
        using var notify = new Microsoft.Win32.SafeHandles.SafeFileHandle(ready.SafeWaitHandle.DangerousGetHandle(), false);
        using var released = new Microsoft.Win32.SafeHandles.SafeFileHandle(ack.SafeWaitHandle.DangerousGetHandle(), false);
        var mailbox = new ConsoleGpuMailbox(map, notify, released);
        view.Write(28, marker);
        ready.Set();
        bool? reported = null;
        mailbox.Read(1, (_, _) => Assert.Fail(), resize => reported = resize);
        Assert.AreEqual(expectedResize, reported);
    }

    [TestMethod]
    public void FramePresenterDropsPreFailureCpuFrameWhenActiveGpuFallsBack()
    {
        using var harness = new RecoverySession();
        harness.SendGpuFrame();
        Assert.AreEqual(1, harness.GpuFrames);

        // Once GPU frames have been presented, any CPU frame racing into fallback is dropped.
        using var staleCpu = Frame(1, 0, ConsoleFrameUpdateKind.Full);
        harness.Presenter.Receive(staleCpu);
        harness.Current.Ended = true;
        harness.Current.Publish();
        harness.Drain();

        Assert.AreEqual(1, harness.CpuNotifications);
        Assert.AreEqual(0, harness.CpuFrames, "Stale CPU frame received while showing GPU must be dropped.");

        harness.SendCpuFrame();
        Assert.AreEqual(1, harness.CpuFrames);
    }

    [TestMethod]
    public void GpuDeliveryHoldsResizeRolloverForReplacementEpochBeforeFallback()
    {
        using var section1 = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view1 = section1.CreateViewAccessor();
        using var ready1 = new AutoResetEvent(false);
        using var ack1 = new AutoResetEvent(false);
        using var tex1 = new AutoResetEvent(false);
        using var delivery = new ConsoleIpcGpuDelivery(1, _ => 99, _ => { });
        using var available = new AutoResetEvent(false);
        delivery.Available += () => available.Set();

        static Microsoft.Win32.SafeHandles.SafeFileHandle Borrow(System.Runtime.InteropServices.SafeHandle handle) =>
            new(handle.DangerousGetHandle(), ownsHandle: false);

        using var texHandle = Borrow(tex1.SafeWaitHandle);
        using var map1 = Borrow(section1.SafeMemoryMappedFileHandle);
        using var notify1 = Borrow(ready1.SafeWaitHandle);
        using var released1 = Borrow(ack1.SafeWaitHandle);
        delivery.Attach(1, 0, 0x100, 64, 64, texHandle);
        delivery.AttachLease(1, map1, notify1, released1);

        view1.Write(28, 2); // Clean source-generation rollover marker.
        ready1.Set();
        Assert.IsFalse(available.WaitOne(120), "Resize rollover must not immediately fail the GPU delivery.");
        Assert.IsNull(delivery.TakeLatest());

        // Replacement epoch arrives seamlessly on the same delivery without triggering RequestCpu.
        using var section2 = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view2 = section2.CreateViewAccessor();
        using var ready2 = new AutoResetEvent(false);
        using var ack2 = new AutoResetEvent(false);
        using var map2 = Borrow(section2.SafeMemoryMappedFileHandle);
        using var notify2 = Borrow(ready2.SafeWaitHandle);
        using var released2 = Borrow(ack2.SafeWaitHandle);
        delivery.Attach(2, 0, 0x100, 128, 72, texHandle);
        delivery.AttachLease(2, map2, notify2, released2);
        view2.Write(0, 1L);
        view2.Write(8, 2UL);
        view2.Write(16, 1L);
        view2.Write(24, 0);
        view2.Write(0, 2L);
        ready2.Set();
        Assert.IsTrue(available.WaitOne(1000));
        using var frame = delivery.TakeLatest();
        Assert.IsNotNull(frame);
        Assert.AreEqual(2UL, frame.Epoch);
        Assert.AreEqual(128, frame.Width);
        Assert.AreEqual(72, frame.Height);
    }

    [TestMethod]
    public void ClassifiesGpuStatusAndFailuresAtTheirReportedStage()
    {
        const int timeout = unchecked((int)0x800705B4);
        Assert.AreEqual(ConsoleGpuPresentResult.UnresolvedReadTimeout,
            ConsoleSwapChainRenderer.ClassifyGpuPresentError(timeout, "CopyShared", leased: true));
        Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure,
            ConsoleSwapChainRenderer.ClassifyGpuPresentError(timeout, "CopyShared", leased: false));
        Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure,
            ConsoleSwapChainRenderer.ClassifyGpuPresentError(timeout, "CopyShared", true, unchecked((int)0x887A0005)));
        foreach (int hr in new[] { 0, 0x087A0001, 0x087A0002, 0x087A0008 })
            Assert.AreEqual(ConsoleGpuPresentResult.Presented, ConsoleSwapChainRenderer.ClassifyGpuPresentError(hr, "Present"));

        foreach (uint hr in new uint[] { 0x800705B4, 0x80070006, 0x887A0002, 0x887A0005, 0x887A0006,
            0x887A0007, 0x887A000A, 0x887A0020, 0x887A0027, 0x887A0001 })
            Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure, ConsoleSwapChainRenderer.ClassifyGpuPresentError(unchecked((int)hr), "ResizeOutput"));

        foreach (string stage in new[] { "Validate", "AdapterMismatch", "Sequence", "SlotLimit" })
            Assert.AreEqual(ConsoleGpuPresentResult.PermanentFailure, ConsoleSwapChainRenderer.ClassifyGpuPresentError(unchecked((int)0x887A0001), stage));

        foreach (uint hr in new uint[] { 0x80070057, 0x887A0004, 0x80004002, 0x80070005 })
            Assert.AreEqual(ConsoleGpuPresentResult.PermanentFailure, ConsoleSwapChainRenderer.ClassifyGpuPresentError(unchecked((int)hr), "OpenSlot"));
    }

    [TestMethod]
    [DataRow("\"RdpBasic\"", 0)]
    [DataRow("\"RdpEnhanced\"", 1)]
    [DataRow("\"External\"", 2)]
    [DataRow("0", 0)]
    [DataRow("1", 1)]
    [DataRow("2", 2)]
    [DataRow("\"FutureBackend\"", 0)]
    [DataRow("-1", 0)]
    [DataRow("3.5", 0)]
    [DataRow("\"RdpEnhanced, External\"", 0)]
    [DataRow("null", 0)]
    [DataRow("true", 0)]
    [DataRow("{\"nested\":[1,2]}", 0)]
    public void SessionPreferenceReadsIndependently(string field, int expected)
    {
        string json = $$"""{"Theme":2,"AccentColor":"#ABCDEF","DefaultConsoleSession":{{field}},"Language":"zh-CN","LoggingEnabled":false}""";
        var type = DesktopJson.Default.AppearanceSettings;
        var prefs = JsonSerializer.Deserialize(json, type)!;
        Assert.AreEqual((ConsoleSessionMode)expected, prefs.DefaultConsoleSession);
        Assert.AreEqual((2, "#ABCDEF", "zh-CN", false), (prefs.ThemeValue, prefs.AccentColor, prefs.Language, prefs.LoggingEnabled));
        var roundTrip = JsonSerializer.Serialize(prefs, type);
        StringAssert.Contains(roundTrip, $"\"DefaultConsoleSession\":\"{(ConsoleSessionMode)expected}\"");
        Assert.AreEqual(prefs, JsonSerializer.Deserialize(roundTrip, type));
    }

    [TestMethod]
    [DataRow(2560, 1424, 3840, 2160, 2560, 1424)]
    [DataRow(1734, 1106, 3840, 2160, 1734, 1106)]
    [DataRow(1735, 1107, 3840, 2160, 1734, 1106)]
    [DataRow(200, 100, 3840, 2160, 640, 480)]
    [DataRow(4000, 3000, 2561, 1441, 2560, 1440)]
    [DataRow(9000, 9000, 8192, 8192, 4094, 4094)]
    [DataRow(8192, 4096, 8192, 4096, 5792, 2896)]
    [DataRow(5000, 3000, 0, -1, 3840, 2160)]
    public void DynamicDisplaySizeFitsModeAndFrameBuffer(int w, int h, int maxW, int maxH, int expectedW, int expectedH)
    {
        var size = ConsoleDisplayPolicy.ComputeDynamicDisplaySize(w, h, maxW, maxH);
        Assert.AreEqual((expectedW, expectedH), size);
        Assert.IsTrue((long)size.Width * size.Height * 4 <= 64L * 1024 * 1024 - 64);
    }

    [TestMethod]
    [DataRow(2560, 1598, 2560, 1600)]
    [DataRow(1920, 1078, 1920, 1080)]
    [DataRow(2048, 1150, 2048, 1152)]
    [DataRow(1880, 1410, 1880, 1410)]
    public void DynamicDisplaySnapsNearbyPresets(int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.AreEqual((expectedWidth, expectedHeight), ConsoleDisplayPolicy.SnapDynamicDisplaySize(
            width, height, [(2560, 1600), (1920, 1080), (2048, 1152)]));
    }

    [TestMethod]
    public void DynamicDisplayRanksPresetsAndRespectsLimits()
    {
        Assert.AreEqual((1002, 1000), ConsoleDisplayPolicy.SnapDynamicDisplaySize(1000, 1000,
            [(1002, 1002), (998, 1000), (1002, 1000)]));
        Assert.AreEqual((1010, 1000), ConsoleDisplayPolicy.SnapDynamicDisplaySize(1000, 1000,
            [(1006, 1008), (1010, 1000)], tolerance: 10));
        Assert.AreEqual((2560, 1598), ConsoleDisplayPolicy.SnapDynamicDisplaySize(2560, 1598,
            [(2560, 1599), (2560, 1600)], maxHeight: 1599));
        Assert.AreEqual((640, 480), ConsoleDisplayPolicy.SnapDynamicDisplaySize(639, 479, [(638, 478)]));
        Assert.AreEqual((4094, 4094), ConsoleDisplayPolicy.SnapDynamicDisplaySize(4096, 4096, [(4096, 4096)]));
    }

    private static readonly ConsoleFrameRegion A = new(0, 0, 1, 1), B = new(3, 1, 1, 1);
    private static ConsoleFrame Frame(long sequence, long basis, ConsoleFrameUpdateKind kind,
        ConsoleFrameRegion[]? dirty = null, ConsoleFrameMove[]? moves = null) =>
        new(4, 2, 16, new byte[32], sequence, basis, kind, dirty, moves);

    private static ConsoleDamageAccumulator Begin()
    {
        var merge = new ConsoleDamageAccumulator();
        using var full = Frame(1, 0, ConsoleFrameUpdateKind.Full);
        merge.Add(full);
        Assert.IsTrue(merge.Take().Full);
        return merge;
    }

    [TestMethod]
    public void CoalescedFramesKeepDamageSinceRenderedSequence()
    {
        var merge = Begin();
        using var second = Frame(2, 1, ConsoleFrameUpdateKind.Delta, [A]);
        using var third = Frame(3, 2, ConsoleFrameUpdateKind.Delta, [B]);
        merge.Add(second);
        merge.Add(third);
        var result = merge.Take();
        Assert.IsFalse(result.Full);
        Assert.AreEqual(1L, result.BaseSequence);
        CollectionAssert.AreEqual(new[] { A, B }, result.Dirty);
        using var idle = Frame(4, 3, ConsoleFrameUpdateKind.Unchanged);
        merge.Add(idle);
        Assert.IsEmpty(merge.Take().Dirty);
    }

    [TestMethod]
    public void OnlyConsecutiveSingleFrameMovesCanBeReplayed()
    {
        var merge = Begin();
        using var moving = Frame(2, 1, ConsoleFrameUpdateKind.Delta, [A], [new(0, 0, B)]);
        using var dirty = Frame(3, 2, ConsoleFrameUpdateKind.Delta, [B]);
        merge.Add(moving);
        Assert.HasCount(1, merge.Take().Moves);
        merge = Begin();
        merge.Add(moving);
        merge.Add(dirty);
        Assert.IsTrue(merge.Take().Full);
    }

    [TestMethod]
    public void MissingBaseSequenceSizeLimitAndFullFrameForceFullUpload()
    {
        static void Check(ConsoleFrame frame)
        {
            using (frame)
            {
                var merge = Begin();
                merge.Add(frame);
                Assert.IsTrue(merge.Take().Full);
            }
        }
        Check(Frame(3, 2, ConsoleFrameUpdateKind.Delta, [A]));
        Check(Frame(4, 1, ConsoleFrameUpdateKind.Delta, [A]));
        Check(Frame(2, 1, ConsoleFrameUpdateKind.Full));
        Check(Frame(2, 1, ConsoleFrameUpdateKind.Delta, Enumerable.Repeat(A, ConsoleDamageAccumulator.RegionLimit + 1).ToArray()));
    }

    [TestMethod]
    public void ViewersCannotSendOrReleaseInputsOrEscalateByFallingBack()
    {
        var state = new ConsoleSessionState { Preference = ConsoleSessionMode.External };
        var caps = ConsoleCapabilities.Video | ConsoleCapabilities.Input;
        state.Activate("External", caps, caps, new(true, false, 8));
        Assert.IsFalse(state.CanInput);
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.BackendUnavailable, true));
        Assert.IsFalse(state.StopInputs());
        state.Activate("External", caps, caps, new(true, true, 9));
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.ViewDenied, true));
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.Unknown, true));
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.ProtocolIncompatible, false));
        state.SetTransport(ConsoleTransportKind.GpuShared);
        state.SetTransport(ConsoleTransportKind.CpuShared);
        Assert.AreEqual("External", state.ActiveBackend);
        Assert.AreEqual(ConsoleSessionMode.External, state.Target);
        Assert.AreEqual(9ul, state.Control.Generation);
        Assert.IsTrue(state.CanInput);
        Assert.IsTrue(state.TryFallback(ConsoleBackendFailure.ProtocolIncompatible, true));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, state.Target);
        Assert.IsTrue(state.StopInputs());
        Assert.IsFalse(state.CanInput);
        Assert.IsFalse(state.StopInputs());
        state.Clear();
        Assert.IsNull(state.ActiveBackend);
        state.Activate("RdpEnhanced", caps, caps, new(true, true, 1));
        Assert.IsTrue(state.TryFallback(ConsoleBackendFailure.BackendUnavailable, true));
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, state.Target);
        Assert.AreEqual(ConsoleSessionMode.External, state.Preference);
    }

    [TestMethod]
    public void ExtensionsStartHiddenAndOnlyResetTheirOwnDefaultsOnClose()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        var vm = Guid.NewGuid();
        var initial = new AppearanceSettings();
        Assert.IsFalse(initial.ShowsConsole);
        var prefs = initial.WithExtension("console", true).WithExtension("storage", true)
            .WithVmDefaultConsoleSession(Guid.Empty, ConsoleSessionMode.External)
            .WithVmDefaultConsoleSession(vm, ConsoleSessionMode.External);
        var other = prefs.WithExtension("storage", false);
        Assert.AreEqual(ConsoleSessionMode.External, other.GetDefaultConsoleSession(vm));
        var saved = prefs.WithExtension("console", false);
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(saved, type), type)!;
        Assert.IsTrue(restored.ShowsExtension("storage"));
        Assert.IsFalse(restored.ShowsConsole);
        var enabled = restored.WithExtension("console", true);
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, enabled.DefaultConsoleSession);
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, enabled.GetDefaultConsoleSession(vm));
    }

    [TestMethod]
    public void VmConsolePreferencesRoundTripAndInheritGlobalDefaults()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        Guid vmA = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        Guid vmB = Guid.Parse("911f5d4d-b477-445b-bf5f-28e17cdecab4");

        var basePrefs = new AppearanceSettings
        {
            AutoOpenConsole = true,
            DefaultConsoleSession = ConsoleSessionMode.RdpEnhanced,
            ExtensionEntries = new() { ["console"] = true }
        };
        Assert.IsTrue(basePrefs.GetAutoOpenConsole(vmA));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, basePrefs.GetDefaultConsoleSession(vmA));

        var updated = basePrefs
            .WithVmAutoOpenConsole(vmA, false)
            .WithVmDefaultConsoleSession(vmA, ConsoleSessionMode.External);
        Assert.AreSame(updated, updated.WithVmAutoOpenConsole(vmA, false));

        var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(updated, type), type)!;
        Assert.IsFalse(roundTrip.GetAutoOpenConsole(vmA));
        Assert.AreEqual(ConsoleSessionMode.External, roundTrip.GetDefaultConsoleSession(vmA));
        Assert.IsTrue(roundTrip.GetAutoOpenConsole(vmB));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, roundTrip.GetDefaultConsoleSession(vmB));

        var clamped = roundTrip.WithExtension("console", false);
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, clamped.GetDefaultConsoleSession(vmA));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, clamped.GetDefaultConsoleSession(vmB));

        Assert.IsFalse(basePrefs.GetConsoleAudioMuted(vmA));
        Assert.IsFalse(basePrefs.GetConsoleMicrophoneEnabled(vmA));
        var withAudio = basePrefs
            .WithVmConsoleAudioMuted(vmA, true)
            .WithVmConsoleMicrophoneEnabled(vmA, true)
            .WithVmConsoleMicrophoneEnabled(vmB, false);
        Assert.AreSame(withAudio, withAudio.WithVmConsoleAudioMuted(vmA, true));
        Assert.AreSame(withAudio, withAudio.WithVmConsoleMicrophoneEnabled(vmA, true));
        var audioRoundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(withAudio, type), type)!;
        Assert.IsTrue(audioRoundTrip.GetConsoleAudioMuted(vmA));
        Assert.IsTrue(audioRoundTrip.GetConsoleMicrophoneEnabled(vmA));
        Assert.IsFalse(audioRoundTrip.GetConsoleAudioMuted(vmB));
        Assert.IsFalse(audioRoundTrip.GetConsoleMicrophoneEnabled(vmB));
    }

    [TestMethod]
    public void EnhancedQualityDefaultsToFrameRateAndRoundTripsPerVm()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        Guid vmA = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        Guid vmB = Guid.Parse("911f5d4d-b477-445b-bf5f-28e17cdecab4");

        var initial = new AppearanceSettings();
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, initial.EnhancedQuality);
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, initial.GetEnhancedQuality(vmA));

        var updated = initial
            .WithVmEnhancedQuality(vmA, ConsoleEnhancedQuality.Quality)
            .WithVmEnhancedQuality(vmB, ConsoleEnhancedQuality.Balanced);
        Assert.AreSame(updated, updated.WithVmEnhancedQuality(vmA, ConsoleEnhancedQuality.Quality));

        var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(updated, type), type)!;
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, roundTrip.GetEnhancedQuality(vmA));
        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, roundTrip.GetEnhancedQuality(vmB));
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, roundTrip.GetEnhancedQuality(Guid.NewGuid()));

        var validOptions = new ConsoleConnectionOptions { VmId = vmA, EnhancedQuality = ConsoleEnhancedQuality.Quality };
        validOptions.Validate();
        var invalidOptions = new ConsoleConnectionOptions { VmId = vmA, EnhancedQuality = (ConsoleEnhancedQuality)99 };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => invalidOptions.Validate());
    }

    [TestMethod]
    public void RailModeFlagsAvoidHevcFrameRateAndPreserveBalancedAndQuality()
    {
        Guid vmId = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, FreeRdpNative.ResolveRailEnhancedQuality(ConsoleEnhancedQuality.FrameRate));
        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, FreeRdpNative.ResolveRailEnhancedQuality(ConsoleEnhancedQuality.Balanced));
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, FreeRdpNative.ResolveRailEnhancedQuality(ConsoleEnhancedQuality.Quality));

        uint frameRateFlags = FreeRdpNative.BuildRailModeFlags(new ConsoleConnectionOptions
        {
            VmId = vmId,
            EnhancedQuality = ConsoleEnhancedQuality.FrameRate,
            RedirectClipboard = true,
            RedirectAudioOutput = true,
            RedirectAudioInput = true
        });
        Assert.AreEqual(1u | ((uint)ConsoleEnhancedQuality.Balanced << 4), frameRateFlags);

        uint qualityFlags = FreeRdpNative.BuildRailModeFlags(new ConsoleConnectionOptions
        {
            VmId = vmId,
            EnhancedQuality = ConsoleEnhancedQuality.Quality,
            RedirectClipboard = false,
            RedirectAudioOutput = false,
            RedirectAudioInput = false
        });
        Assert.AreEqual(1u | 2u | 4u | 8u | ((uint)ConsoleEnhancedQuality.Quality << 4), qualityFlags);
    }

    [TestMethod]
    public async Task RenderWorkerRunsFramesOnDedicatedBackgroundThread()
    {
        int callerThread = Environment.CurrentManagedThreadId;
        int workerThread = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var worker = new ConsoleRenderWorker();
        Assert.IsTrue(worker.Enqueue(() =>
        {
            workerThread = Environment.CurrentManagedThreadId;
            done.SetResult();
        }));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreNotEqual(0, workerThread);
        Assert.AreNotEqual(callerThread, workerThread);
        int value = await worker.InvokeAsync(() => 42);
        Assert.AreEqual(42, value);
    }

    [TestMethod]
    public void CatalogInspectsReadOnlySnapshotsAndValidatesDiagnostics()
    {
        var catalog = new ConsoleExtensionCatalog();
        var vm = Guid.NewGuid();
        var offline = catalog.Inspect(vm);
        Assert.IsFalse(ConsoleBackendIds.IsExtensionReady(offline));
        Assert.AreEqual("EXT-001", offline.DiagnosticId);
        Assert.IsEmpty(offline.AvailableActions);
        CollectionAssert.AreEqual(new[] { "RdpBasic", "RdpEnhanced", "External" }, catalog.Backends.ToArray());
        var connector = new Connector();
        catalog.Register(connector);
        Assert.ThrowsExactly<ArgumentException>(() => catalog.Register(connector));
        var snapshot = catalog.Inspect(vm);
        Assert.IsTrue(ConsoleBackendIds.IsExtensionReady(snapshot));
        Assert.IsEmpty(snapshot.AvailableActions);
        Assert.IsNull(ConsoleBackendIds.SanitizeDiagnostic("private/text"));
        Assert.AreEqual("EXT-123", ConsoleBackendIds.SanitizeDiagnostic("EXT-123"));

        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: false, offline, out string? missingRegKey));
        Assert.AreEqual("Console_ExternalExtensionRequired", missingRegKey);
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: true, offline, out string? offlineKey));
        Assert.AreEqual("Console_ExternalUnavailable", offlineKey);
        var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
        var missing = new ConsoleExtensionSnapshot(
            2, new((int)ConsoleExtensionStateCode.Missing), ready, ready, ready,
            ConsoleTransportKind.Unknown, 0, ConsoleCapabilities.None, ConsoleCapabilities.None,
            new(false, false, 0), [], null, "EXT-001");
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(true, missing, out string? missingKey));
        Assert.AreEqual("Console_ExternalExtensionRequired", missingKey);
        var incompatible = new ConsoleExtensionSnapshot(
            2, new((int)ConsoleExtensionStateCode.Incompatible), ready, ready, ready,
            ConsoleTransportKind.Unknown, 0, ConsoleCapabilities.None, ConsoleCapabilities.None,
            new(false, false, 0), [], null, "EXT-002");
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: true, incompatible, out string? incompatibleKey));
        Assert.AreEqual("Extreme_ExtensionIncompatible", incompatibleKey);
        var denied = new ConsoleExtensionSnapshot(
            2, ready, new((int)ConsoleExtensionStateCode.AccessDenied), ready, ready,
            ConsoleTransportKind.GpuShared, 4, ConsoleCapabilities.Video, ConsoleCapabilities.Video,
            new(false, false, 1), [], null, "EXT-403");
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: true, denied, out string? deniedKey));
        Assert.AreEqual("Console_ExternalViewDenied", deniedKey);
        foreach (var (guest, transport) in new[] { (offline.Guest, ready), (ready, offline.Transport), (offline.Guest, offline.Transport) })
        {
            var unavailable = new ConsoleExtensionSnapshot(
                2, ready, ready, guest, transport, ConsoleTransportKind.GpuShared, 4,
                ConsoleCapabilities.Video, ConsoleCapabilities.Video, new(true, false, 1), [], null, null);
            Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(true, unavailable, out string? reason));
            Assert.AreEqual("Console_EnhancedGuestUnavailable", reason);
        }
        Assert.IsTrue(ConsoleBackendIds.CanSelectExtension(registered: true, snapshot, out string? readyKey));
        Assert.IsNull(readyKey);
    }

    [TestMethod]
    public void GpuFailureRequestsCpuOnThisDeliveryAndKeepsQueuedCpuFrame()
    {
        var queue = new Queue<Action>();
        var gpu = new Delivery();
        var other = new Delivery();
        int presented = 0, pathChanges = 0;
        using var presenter = new FramePresenter(work => { queue.Enqueue(work); return true; },
            (frame, damage) => { Assert.IsTrue(damage.Full); presented++; }, gpu, _ => false, () => pathChanges++);
        using var first = Frame(1, 0, ConsoleFrameUpdateKind.Full);
        presenter.Receive(first);
        gpu.Publish();
        Assert.IsEmpty(queue);
        presenter.Start();
        queue.Dequeue()();
        Assert.AreEqual((1, 1, 1, 0), (presented, pathChanges, gpu.CpuRequests, other.CpuRequests));
        Assert.IsTrue(gpu.Disposed);
        gpu.Publish();
        Assert.IsEmpty(queue);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GpuPresentFailurePermanentlyRequestsCpu(bool afterReopen)
    {
        using var session = new RecoverySession();
        if (afterReopen)
        {
            session.LoseDelivery();
            session.Retry();
        }
        session.AcceptGpu = false;
        session.SendGpuFrame();
        Assert.AreEqual(1, session.Current.CpuRequests);
        Assert.IsTrue(session.Current.Disposed);
        Assert.AreEqual(afterReopen ? 2 : 1, session.CpuNotifications);
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual(afterReopen ? 2 : 1, session.Opens);
        Assert.HasCount(afterReopen ? 1 : 0, session.Timers);
    }

    [TestMethod]
    public void GpuTransientPresentFailureRecoversAutomatically()
    {
        using var session = new RecoverySession { PresentResult = ConsoleGpuPresentResult.TransientFailure };
        session.SendGpuFrame();
        Assert.AreEqual(1, session.Current.CpuRequests);
        session.SendCpuFrame();
        session.Retry();
        session.PresentResult = ConsoleGpuPresentResult.Presented;
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
        session.LoseDelivery();
        CollectionAssert.AreEqual(new[] { 500, 1000 }, session.Delays);
    }

    [TestMethod]
    public void GpuTransientPresentFailureIsPermanentWhenRecoveryDisabled()
    {
        using var session = new RecoverySession(allowRecovery: false) { PresentResult = ConsoleGpuPresentResult.TransientFailure };
        session.SendGpuFrame();
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual((1, 1, 1), (session.Opens, session.Current.CpuRequests, session.CpuNotifications));
        Assert.IsEmpty(session.Timers);
    }

    [TestMethod]
    public void NotifyGpuTransientFailureReopensGpuDelivery()
    {
        using var session = new RecoverySession();
        session.SendGpuFrame();
        session.Presenter.NotifyGpuTransientFailure();
        session.Presenter.NotifyGpuTransientFailure();
        Assert.AreEqual(1, session.Current.CpuRequests);
        CollectionAssert.AreEqual(new[] { 500 }, session.Delays);
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual(1, session.Opens);
        session.Retry();
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual((2, 2, 0), (session.Opens, session.GpuFrames, session.CpuFrames));
    }

    [TestMethod]
    public void CpuFramesContinueUntilGpuPresentsAndRestartsItsRetryBudget()
    {
        using var session = new RecoverySession();
        session.SendGpuFrame();
        session.LoseDelivery();
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
        session.Retry();
        session.LoseDelivery();
        Assert.AreEqual(1, session.Current.CpuRequests);
        Assert.AreEqual(1, session.CpuNotifications);
        session.Retry();
        session.SendCpuFrame();
        Assert.AreEqual(2, session.CpuFrames);
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(2, session.GpuFrames);
        Assert.AreEqual(2, session.CpuFrames);
        for (int i = 1; i < 10; i++) session.SendGpuFrame();

        session.LoseDelivery();
        Assert.AreEqual(2, session.CpuNotifications);
        session.Retry();
        session.LoseDelivery();
        session.Retry();
        session.LoseDelivery();
        CollectionAssert.AreEqual(new[] { 500, 1000, 500, 1000, 2000 }, session.Delays);
    }

    [TestMethod]
    public void StrictGpuSessionRecoversWithoutCpuNotification()
    {
        using var session = new RecoverySession();
        session.SendGpuFrame();
        session.Current.RejectCpu = true;
        session.LoseDelivery();
        Assert.AreEqual(1, session.Current.CpuRequests);
        Assert.IsTrue(session.Current.Disposed);
        Assert.AreEqual(0, session.CpuNotifications);
        session.Retry();
        session.SendGpuFrame();
        Assert.AreEqual(2, session.GpuFrames);
        Assert.AreEqual(0, session.CpuNotifications);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CancelingRecoveryIgnoresQueuedAndLateTimerCallbacks(bool dispose)
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        var timer = session.Timers.Single();
        timer.Fire();
        if (dispose) session.Dispose();
        else session.Presenter.RequestCpu();
        session.Presenter.NotifyGpuAvailable();
        Assert.IsTrue(timer.Disposed);
        timer.Fire();
        session.Drain();
        Assert.AreEqual(1, session.Opens);
        Assert.AreEqual(1, session.CpuNotifications);
    }

    [TestMethod]
    public void DeliveriesLostBeforeFirstFrameExhaustAllRetries()
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        for (int i = 0; i < 4; i++)
        {
            session.Retry();
            session.LoseDelivery();
            Assert.AreEqual(1, session.Current.CpuRequests);
            Assert.IsTrue(session.Current.Disposed);
        }
        CollectionAssert.AreEqual(new[] { 500, 1000, 2000, 4000 }, session.Delays);
        Assert.AreEqual(5, session.Opens);
        Assert.AreEqual(1, session.CpuNotifications);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TransientOpenFailureRetriesThroughSteadyDelay(bool ioFailure)
    {
        using var session = new RecoverySession(steadyDelay: 5000);
        session.LoseDelivery();
        session.OpenFailure = ioFailure ? new IOException() : new InvalidOperationException();
        for (int i = 0; i < 5; i++) session.Retry();
        CollectionAssert.AreEqual(new[] { 500, 1000, 2000, 4000, 5000, 5000 }, session.Delays);
        session.SendCpuFrame();
        session.OpenFailure = null;
        session.Retry();
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
        Assert.AreEqual(1, session.GpuFrames);
        Assert.HasCount(6, session.Timers);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GpuNotificationUpgradesCpuStart(bool beforeStart)
    {
        using var session = new RecoverySession(start: !beforeStart, cpuStart: true);
        Assert.AreEqual(1, session.CpuNotifications);
        session.OpenFailure = null;
        session.Presenter.NotifyGpuAvailable();
        if (beforeStart)
        {
            session.Drain();
            Assert.AreEqual(1, session.Opens);
            session.Presenter.Start();
        }
        session.Drain();
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(2, session.Opens);
        Assert.AreEqual(1, session.GpuFrames);
        Assert.AreEqual(0, session.CpuFrames);
        Assert.IsEmpty(session.Timers);
    }

    [TestMethod]
    public void GpuNotificationPreservesSteadyDelay()
    {
        using var session = new RecoverySession(steadyDelay: 60000);
        session.LoseDelivery();
        for (int i = 0; i < 4; i++)
        {
            session.Retry();
            session.LoseDelivery();
        }
        var timer = session.Timers[^1];
        Assert.AreEqual(60000, timer.DelayMs);
        session.Presenter.NotifyGpuAvailable();
        Assert.IsFalse(timer.Disposed);
        session.Drain();
        Assert.AreEqual(5, session.Opens);
        session.Retry();
        session.Drain();
        Assert.AreEqual(6, session.Opens);
        session.LoseDelivery();
        Assert.AreEqual(60000, session.Delays[^1]);
    }

    [TestMethod]
    public void TwoSecondsOfGpuSuccessRestoreFastRetry()
    {
        using var session = new RecoverySession { PresentResult = ConsoleGpuPresentResult.TransientFailure };
        session.SendGpuFrame();
        session.Retry();
        session.PresentResult = ConsoleGpuPresentResult.Presented;
        session.SendGpuFrame();
        session.Now += 2000;
        session.SendGpuFrame();
        session.Presenter.NotifyGpuTransientFailure();
        CollectionAssert.AreEqual(new[] { 500, 500 }, session.Delays);
    }

    [TestMethod]
    public void CleanResizeCanWakeImmediately()
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual(2, session.Opens);
        Assert.IsTrue(session.Timers.Single().Disposed);
    }

    [TestMethod]
    public void UnresolvedReadKeepsCpuUntilCompletion()
    {
        using var session = new RecoverySession { PresentResult = ConsoleGpuPresentResult.UnresolvedReadTimeout };
        session.SendGpuFrame();
        session.Presenter.NotifyGpuAvailable();
        session.SendCpuFrame();
        Assert.AreEqual((1, 1, 1), (session.Opens, session.CpuFrames, session.Current.CpuRequests));
        Assert.IsEmpty(session.Timers);
        session.Presenter.NotifyStalledReadCompleted();
        session.Drain();
        Assert.AreEqual(2, session.Opens);
    }

    [TestMethod]
    public void FailureOpeningNewDeliveryEndsRecovery()
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        session.OpenFailure = new ObjectDisposedException("delivery");
        session.Retry();
        Assert.AreEqual(2, session.Opens);
        Assert.HasCount(1, session.Timers);
        Assert.AreEqual(1, session.CpuNotifications);
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
    }

    [TestMethod]
    public async Task CancellationAndFallbackWaitForBothDisconnectAndDisposal()
    {
        var lifetime = new ConsoleSessionLifetime();
        var old = new DelayedConnection();
        var closing = lifetime.CloseAsync(old);
        await old.Disconnecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        int opened = 0;
        Task<IConsoleConnection> Open(CancellationToken token)
        {
            opened++;
            return Task.FromResult<IConsoleConnection>(new DelayedConnection());
        }
        using var canceled = new CancellationTokenSource();
        var aborted = lifetime.OpenAsync(Open, canceled.Token);
        canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => aborted);
        var fallback = lifetime.OpenAsync(Open, default);
        Assert.AreEqual(0, opened);
        old.DisconnectedGate.SetResult();
        await old.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(fallback.IsCompleted);
        old.DisposedGate.SetResult();
        await closing;
        await fallback;
        Assert.AreEqual(1, opened);
    }

    [TestMethod]
    public void IntermediateResizeForcesAFullUploadEvenAfterResizingBack()
    {
        var merge = Begin();
        using var larger = new ConsoleFrame(16, 2, 64, new byte[128], 2, 1, ConsoleFrameUpdateKind.Delta,
            [new(15, 0, 1, 1)]);
        using var originalSize = Frame(3, 2, ConsoleFrameUpdateKind.Delta, [A]);
        merge.Add(larger);
        merge.Add(originalSize);
        Assert.IsTrue(merge.Take().Full);
    }

    [TestMethod]
    public void NativeMenuThemeFollowsAppThemeAndHighContrast()
    {
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceDark, true),
            NativeTheme.ResolvePreferredAppMode(2, highContrast: false, systemDark: false));
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceLight, false),
            NativeTheme.ResolvePreferredAppMode(1, highContrast: false, systemDark: true));
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceDark, true),
            NativeTheme.ResolvePreferredAppMode(0, highContrast: false, systemDark: true));
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceLight, false),
            NativeTheme.ResolvePreferredAppMode(0, highContrast: false, systemDark: false));
        Assert.AreEqual((NativeTheme.PreferredAppMode.Default, false),
            NativeTheme.ResolvePreferredAppMode(2, highContrast: true, systemDark: true));
        NativeTheme.SyncResolved(0, 0, highContrast: true, systemDark: false);
    }

    [TestMethod]
    public void EnhancedLegacyScaleFitsViewportWithoutScalingTheGuestTwice()
    {
        Assert.AreEqual((1440, 960, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(2880, 1920, 200, true));
        Assert.AreEqual((1024, 766, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(2048, 1532, 200, true));
        Assert.AreEqual((1280, 720, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(1920, 1080, 150, true));
        Assert.AreEqual((2880, 1920, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(2880, 1920, 100, true));
        Assert.AreEqual((2880, 1920, 200u), ConsoleDisplayPolicy.GuestDisplayTarget(2880, 1920, 200, false));
        Assert.AreEqual((320, 200, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(640, 400, 300, true));
        Assert.AreEqual((1440.0, 960.0),
            ConsoleDisplayPolicy.ComputeSurfaceDipSize(1440, 960, 1440, 960, 2, 0, true, preferExactPixelMatch: true));
    }

    [TestMethod]
    public void EnhancedAutoHiDpiAlignsPixelsAndScaleFromHostMonitor()
    {
        Assert.AreEqual((2048, 1152), ConsoleDisplayPolicy.ComputeDefaultAutoSize(2.0, (1280, 720)));
        Assert.AreEqual((1536, 864), ConsoleDisplayPolicy.ComputeDefaultAutoSize(1.5, (1280, 720)));
        Assert.AreEqual(200u, ConsoleDisplayPolicy.ResolveDesktopScale(2048, 0, 2.0));
        Assert.AreEqual(200u, ConsoleDisplayPolicy.ResolveDesktopScale(1920, 0, 2.0));
        Assert.AreEqual(125u, ConsoleDisplayPolicy.ResolveDesktopScale(1280, 0, 2.0));
        Assert.AreEqual(150u, ConsoleDisplayPolicy.ResolveDesktopScale(2560, 0, 1.5));
        Assert.AreEqual(175u, ConsoleDisplayPolicy.ResolveDesktopScale(1280, 175, 2.0));

        Assert.IsTrue(ConsoleDisplayPolicy.TryComputeViewportPixelSize(1024.0, 576.5, 2.0, out int vpW, out int vpH));
        Assert.AreEqual((2048, 1152), (vpW, vpH));

        // Exact 1:1 physical pixel size stays unstretched even when viewport has sub-pixel remainder.
        var (dipW, dipH) = ConsoleDisplayPolicy.ComputeSurfaceDipSize(2048, 1152, 1024.0, 576.5, 2.0, 0, true, true);
        Assert.AreEqual(1024.0, dipW, 1e-6);
        Assert.AreEqual(576.0, dipH, 1e-6);

        // Fixed preset fits Restored viewport 1:1 by physical pixels while Auto targets 1024 * hostScale.
        Assert.AreEqual((1920, 1080),
            ConsoleDisplayPolicy.ComputeRestoredViewportSize(1920, 1080, 2.0, true, 1488, 2848, 800, 1800));
        Assert.AreEqual((2048, 1152),
            ConsoleDisplayPolicy.ComputeRestoredViewportSize(1280, 720, 2.0, false, 1488, 2848, 800, 1800));
    }

    [TestMethod]
    public void CursorSizeNormalizesToHostMetricsWithoutDarkEdgeHalo()
    {
        double hostFactorDefault = ConsoleDisplayPolicy.ComputeHostCursorFactor(2.0, 64, 32);
        var from100Guest = ConsoleDisplayPolicy.ComputeCursorMetrics(32, 32, 6, 4, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((64, 64, 12, 8), (from100Guest.Width, from100Guest.Height, from100Guest.HotX, from100Guest.HotY));
        Assert.AreEqual(32.0, from100Guest.DipWidth, 1e-6);

        var from200Guest = ConsoleDisplayPolicy.ComputeCursorMetrics(64, 64, 12, 8, 2.0, hostFactorDefault, 2.0);
        Assert.AreEqual((64, 64, 12, 8), (from200Guest.Width, from200Guest.Height, from200Guest.HotX, from200Guest.HotY));

        var from200GuestOn100Host = ConsoleDisplayPolicy.ComputeCursorMetrics(64, 64, 12, 8, 1.0, 1.0, 2.0);
        Assert.AreEqual((32, 32, 6, 4), (from200GuestOn100Host.Width, from200GuestOn100Host.Height, from200GuestOn100Host.HotX, from200GuestOn100Host.HotY));

        var fromTightBasic = ConsoleDisplayPolicy.ComputeCursorMetrics(16, 20, 0, 0, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((32, 40), (fromTightBasic.Width, fromTightBasic.Height));

        // Windows shadowed cursors (+9,+7 and +6,+6) in Basic session (fallbackGuestScale=1.0) must not double-scale.
        var fromShadow150Basic = ConsoleDisplayPolicy.ComputeCursorMetrics(57, 55, 6, 4, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((76, 73), (fromShadow150Basic.Width, fromShadow150Basic.Height));

        var fromShadow200Basic = ConsoleDisplayPolicy.ComputeCursorMetrics(73, 71, 8, 6, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((73, 71), (fromShadow200Basic.Width, fromShadow200Basic.Height));

        var fromShadow100Enhanced = ConsoleDisplayPolicy.ComputeCursorMetrics(41, 39, 4, 2, 2.0, hostFactorDefault, 2.0);
        Assert.AreEqual((82, 78), (fromShadow100Enhanced.Width, fromShadow100Enhanced.Height));

        var fromSymmetricShadow200Basic = ConsoleDisplayPolicy.ComputeCursorMetrics(70, 70, 35, 35, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((70, 70), (fromSymmetricShadow200Basic.Width, fromSymmetricShadow200Basic.Height));

        var fromUnknownLargeBasic = ConsoleDisplayPolicy.ComputeCursorMetrics(60, 58, 6, 4, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((80, 77), (fromUnknownLargeBasic.Width, fromUnknownLargeBasic.Height));

        double hostFactorAccessibility = ConsoleDisplayPolicy.ComputeHostCursorFactor(2.0, 64, 48);
        var accessible = ConsoleDisplayPolicy.ComputeCursorMetrics(32, 32, 0, 0, 2.0, hostFactorAccessibility, 1.0);
        Assert.AreEqual((96, 96), (accessible.Width, accessible.Height));

        // 2x2 white-and-transparent straight BGRA upscaled to 4x4 must preserve pure white RGB at blended edges.
        byte[] src =
        [
            255, 255, 255, 255,   0, 0, 0, 0,
            255, 255, 255, 255,   0, 0, 0, 0
        ];
        byte[] scaled = ConsoleDisplayPolicy.ScaleBgraCursor(2, 2, src, 4, 4);
        for (int i = 0; i < scaled.Length; i += 4)
        {
            if (scaled[i + 3] > 0)
            {
                Assert.AreEqual(255, scaled[i]);
                Assert.AreEqual(255, scaled[i + 1]);
                Assert.AreEqual(255, scaled[i + 2]);
            }
        }
    }

    [TestMethod]
    public void TouchGesturesMapTapLongPressDragAndCancelCleanly()
    {
        var tracker = new ConsoleTouchTracker();

        // 1. Quick tap with minor jitter emits a left click at initial coordinates.
        Assert.IsTrue(tracker.Begin(1, 100, 200, 320, 480));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(1, 104, 203, 324, 483));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.EmitLeftClick, 320, 480),
            tracker.End(1, 325, 484, canceled: false));
        Assert.IsFalse(tracker.IsActive);

        // 2. Long-press within drag threshold triggers right-click and ignores trailing finger lift.
        Assert.IsTrue(tracker.Begin(2, 150, 150, 400, 300));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(2, 155, 152, 406, 302));
        Assert.IsTrue(tracker.IsOtherTouchBlocked(99));
        Assert.IsFalse(tracker.Begin(99, 10, 10, 20, 20));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(99, 50, 50, 60, 60));
        Assert.IsTrue(tracker.TryTriggerHold(out ushort holdX, out ushort holdY));
        Assert.AreEqual((400, 300), (holdX, holdY));
        Assert.IsFalse(tracker.TryTriggerHold(out _, out _));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(2, 175, 175, 450, 350));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.CompleteRightHold, 400, 300),
            tracker.End(2, 450, 350, canceled: false));
        Assert.IsFalse(tracker.IsActive);

        // 3. Moving past drag threshold promotes to left drag and blocks hold timeout.
        Assert.IsTrue(tracker.Begin(3, 50, 50, 100, 100));
        Assert.AreEqual(ConsoleTouchMoveAction.StartLeftDrag, tracker.Move(3, 62, 50, 124, 100));
        Assert.IsFalse(tracker.TryTriggerHold(out _, out _));
        Assert.AreEqual(ConsoleTouchMoveAction.ContinueLeftDrag, tracker.Move(3, 80, 70, 160, 140));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.ReleaseLeftDrag, 160, 140),
            tracker.End(3, 160, 140, canceled: false));

        // 4. Canceling while dragging still releases the left button; canceling pending tap emits nothing.
        Assert.IsTrue(tracker.Begin(4, 20, 20, 40, 40));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.Cancel, 40, 40),
            tracker.End(4, null, null, canceled: true));
        Assert.IsTrue(tracker.Begin(5, 20, 20, 40, 40));
        Assert.AreEqual(ConsoleTouchMoveAction.StartLeftDrag, tracker.Move(5, 40, 20, 80, 40));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.ReleaseLeftDrag, 80, 40),
            tracker.End(5, null, null, canceled: true));
    }

    [TestMethod]
    public void CompositorBoostRefCountsActiveConsolesAndHandlesFailures()
    {
        List<bool> calls = [];
        List<string> logs = [];
        int count = 0;
        bool boosted = false;
        int Invoke(bool enable) { calls.Add(enable); return 0; }

        Assert.IsTrue(ConsoleCompositorBoost.AcquireCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}")));
        Assert.IsTrue(ConsoleCompositorBoost.AcquireCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}")));
        Assert.AreEqual(2, count);
        Assert.IsTrue(boosted);
        CollectionAssert.AreEqual(new[] { true }, calls);

        ConsoleCompositorBoost.ReleaseCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}"));
        Assert.AreEqual(1, count);
        Assert.IsTrue(boosted);
        CollectionAssert.AreEqual(new[] { true }, calls);

        ConsoleCompositorBoost.ReleaseCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}"));
        ConsoleCompositorBoost.ReleaseCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}"));
        Assert.AreEqual(0, count);
        Assert.IsFalse(boosted);
        CollectionAssert.AreEqual(new[] { true, false }, calls);

        // Failure on native boost must leave state unboosted and count zero so later acquires retry cleanly.
        int failCount = 0;
        bool failBoosted = false;
        Assert.IsFalse(ConsoleCompositorBoost.AcquireCore(_ => unchecked((int)0x80004005), ref failCount, ref failBoosted));
        Assert.AreEqual(0, failCount);
        Assert.IsFalse(failBoosted);

        // Unsupported OS (null delegate) cleanly no-ops.
        Assert.IsFalse(ConsoleCompositorBoost.AcquireCore(null, ref failCount, ref failBoosted));
        ConsoleCompositorBoost.ReleaseCore(null, ref failCount, ref failBoosted);
        Assert.AreEqual(0, failCount);
        Assert.IsFalse(failBoosted);

        // Host timer period boost (timeBeginPeriod/timeEndPeriod) ref-counts cleanly and handles failure.
        List<bool> timerCalls = [];
        int timerCount = 0;
        bool timerBoosted = false;
        bool InvokeTimer(bool enable) { timerCalls.Add(enable); return true; }

        Assert.IsTrue(ConsoleCompositorBoost.AcquireTimerCore(InvokeTimer, ref timerCount, ref timerBoosted));
        Assert.IsTrue(ConsoleCompositorBoost.AcquireTimerCore(InvokeTimer, ref timerCount, ref timerBoosted));
        Assert.AreEqual(2, timerCount);
        Assert.IsTrue(timerBoosted);
        CollectionAssert.AreEqual(new[] { true }, timerCalls);

        ConsoleCompositorBoost.ReleaseTimerCore(InvokeTimer, ref timerCount, ref timerBoosted);
        Assert.AreEqual(1, timerCount);
        Assert.IsTrue(timerBoosted);
        CollectionAssert.AreEqual(new[] { true }, timerCalls);

        ConsoleCompositorBoost.ReleaseTimerCore(InvokeTimer, ref timerCount, ref timerBoosted);
        ConsoleCompositorBoost.ReleaseTimerCore(InvokeTimer, ref timerCount, ref timerBoosted);
        Assert.AreEqual(0, timerCount);
        Assert.IsFalse(timerBoosted);
        CollectionAssert.AreEqual(new[] { true, false }, timerCalls);

        int timerFailCount = 0;
        bool timerFailBoosted = false;
        Assert.IsFalse(ConsoleCompositorBoost.AcquireTimerCore(_ => false, ref timerFailCount, ref timerFailBoosted));
        Assert.AreEqual(0, timerFailCount);
        Assert.IsFalse(timerFailBoosted);
    }

    private sealed class DelayedConnection : IConsoleConnection
    {
        internal readonly TaskCompletionSource Disconnecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource DisconnectedGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Disposing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource DisposedGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string BackendId => "External";
        public ConsoleConnectionState State => ConsoleConnectionState.Disconnecting;
        public IConsoleVideoSource? Video => null;
        public IConsoleInput? Input => null;
        public IConsoleClipboard? Clipboard => null;
        public IConsoleAudioOutput? AudioOutput => null;
        public IConsoleAudioInput? AudioInput => null;
        public event Action? Connected { add { } remove { } }
        public event Action? LoginCompleted { add { } remove { } }
        public event Action<ConsoleDisconnectInfo>? Disconnected { add { } remove { } }
        public void Start() => throw new NotSupportedException();
        public Task DisconnectAsync() { Disconnecting.SetResult(); return DisconnectedGate.Task; }
        public ValueTask DisposeAsync() { Disposing.SetResult(); return new(DisposedGate.Task); }
        public void Dispose() => throw new NotSupportedException();
    }

    private sealed class RecoverySession : IConsoleGpuSource, IDisposable
    {
        private readonly Queue<Action> queue = new();
        internal readonly List<ManualTimer> Timers = [];
        internal int[] Delays => Timers.Select(timer => timer.DelayMs).ToArray();
        internal readonly FramePresenter Presenter;
        internal Delivery Current = null!;
        internal long Now;
        internal int Opens, CpuNotifications, CpuFrames, GpuFrames;
        internal Exception? OpenFailure;
        internal bool AcceptGpu = true;
        internal ConsoleGpuPresentResult PresentResult = ConsoleGpuPresentResult.Presented;

        internal RecoverySession(bool start = true, bool cpuStart = false, int? steadyDelay = null, bool allowRecovery = true)
        {
            if (cpuStart) OpenFailure = new InvalidOperationException();
            Presenter = new(work => { queue.Enqueue(work); return true; }, (_, _) => CpuFrames++, this,
                _ => { GpuFrames++; return AcceptGpu ? PresentResult : ConsoleGpuPresentResult.PermanentFailure; }, () => CpuNotifications++, allowGpuRecovery: allowRecovery,
                gpuRecoveryDelaysMs: [500, 1000, 2000, 4000], steadyGpuRecoveryDelayMs: steadyDelay,
                clockMs: () => Now, scheduleRetry: (delay, callback) =>
                {
                    var timer = new ManualTimer(delay, callback);
                    Timers.Add(timer);
                    return timer;
                });
            if (start) Presenter.Start();
            Drain();
        }

        public IConsoleGpuDelivery OpenDelivery()
        {
            Opens++;
            if (OpenFailure != null) throw OpenFailure;
            return Current = new Delivery { HasFrame = false };
        }

        internal void Drain()
        {
            while (queue.TryDequeue(out var work)) work();
        }

        internal void Retry()
        {
            var timer = Timers[^1];
            Assert.IsFalse(timer.Disposed);
            Now += timer.DelayMs;
            timer.Fire();
            Drain();
            Assert.IsTrue(timer.Disposed);
        }

        internal void LoseDelivery()
        {
            Current.Ended = true;
            Current.Publish();
            Drain();
        }

        internal void SendGpuFrame()
        {
            Current.HasFrame = true;
            Current.Publish();
            Drain();
        }

        internal void SendCpuFrame()
        {
            using var frame = Frame(CpuFrames + 1, 0, ConsoleFrameUpdateKind.Full);
            Presenter.Receive(frame);
            Drain();
        }

        public void Dispose() => Presenter.Dispose();
    }

    private sealed class ManualTimer(int delayMs, Action callback) : IDisposable
    {
        internal int DelayMs => delayMs;
        internal bool Disposed;
        internal void Fire() => callback();
        public void Dispose() => Disposed = true;
    }

    private sealed class Delivery : IConsoleGpuSource, IConsoleGpuDelivery
    {
        internal int CpuRequests;
        internal bool Disposed;
        internal bool HasFrame = true, Ended, RejectCpu;
        public IConsoleGpuDelivery OpenDelivery() => this;
        public event Action? Available;
        internal void Publish() => Available?.Invoke();
        public ulong RequestCpu()
        {
            CpuRequests++;
            if (RejectCpu) throw new IOException();
            return 2;
        }
        public ConsoleGpuFrame? TakeLatest()
        {
            if (Ended) throw new IOException("EXT-GPU");
            if (!HasFrame) return null;
            HasFrame = false;
            return new(33, 1, 0, 1, 4, 2, new(0, false), 0, 1);
        }
        public void Dispose() => Disposed = true;
    }

    [TestMethod]
    public void PointerMovePacerCoalescesHighPollingBurstAndFlushesFinalCoordinate()
    {
        const long ticksPerMs = 1_000;
        var pacer = new ConsolePointerMovePacer(TimeSpan.FromMilliseconds(8), ticksPerMs * 1_000);
        var sent = new List<(ushort X, ushort Y, long Ms)>();

        // Simulate a 1000 Hz mouse moving continuously for 20 ms (21 samples).
        for (int ms = 0; ms <= 20; ms++)
        {
            ushort x = (ushort)(100 + ms * 3);
            ushort y = (ushort)(200 + ms);
            var action = pacer.Submit(x, y, ms * ticksPerMs, out ushort sx, out ushort sy);
            if (action == ConsolePointerMoveAction.SendNow)
                sent.Add((sx, sy, ms));
            else
                Assert.AreEqual(ConsolePointerMoveAction.Defer, action);
        }

        // Leading edge at 0 ms, then steady 8 ms cadence (8 ms, 16 ms); 17..20 ms coalesced.
        CollectionAssert.AreEqual(
            new[] { ((ushort)100, (ushort)200, 0L), ((ushort)124, (ushort)208, 8L), ((ushort)148, (ushort)216, 16L) },
            sent);
        Assert.IsTrue(pacer.HasPending);
        Assert.AreEqual(TimeSpan.FromMilliseconds(4), pacer.RemainingDelay(20 * ticksPerMs));

        // Trailing flush delivers the exact resting pixel (160, 220) once the interval finishes.
        Assert.IsTrue(pacer.TryFlush(24 * ticksPerMs, out ushort fx, out ushort fy));
        Assert.AreEqual(((ushort)160, (ushort)220), (fx, fy));
        Assert.IsFalse(pacer.HasPending);
        Assert.IsFalse(pacer.TryFlush(25 * ticksPerMs, out _, out _));
    }

    [TestMethod]
    public void PointerMovePacerSuppressesDuplicatesAndFlushesBeforeDiscreteEvent()
    {
        const long ticksPerMs = 1_000;
        var pacer = new ConsolePointerMovePacer(TimeSpan.FromMilliseconds(8), ticksPerMs * 1_000);

        Assert.AreEqual(ConsolePointerMoveAction.SendNow, pacer.Submit(300, 400, 0, out ushort sx, out ushort sy));
        Assert.AreEqual(((ushort)300, (ushort)400), (sx, sy));

        // Duplicate coordinates are dropped even after the interval expires.
        Assert.AreEqual(ConsolePointerMoveAction.Drop, pacer.Submit(300, 400, 2 * ticksPerMs, out _, out _));
        Assert.AreEqual(ConsolePointerMoveAction.Drop, pacer.Submit(300, 400, 20 * ticksPerMs, out _, out _));

        // Moving away and back to the last sent coordinate within the window clears pending.
        Assert.AreEqual(ConsolePointerMoveAction.Defer, pacer.Submit(305, 400, 2 * ticksPerMs, out _, out _));
        Assert.IsTrue(pacer.HasPending);
        Assert.AreEqual(ConsolePointerMoveAction.Drop, pacer.Submit(300, 400, 3 * ticksPerMs, out _, out _));
        Assert.IsFalse(pacer.HasPending);

        // Pending drag move flushes to the exact button release coordinate before the button event.
        Assert.AreEqual(ConsolePointerMoveAction.Defer, pacer.Submit(320, 410, 4 * ticksPerMs, out _, out _));
        Assert.IsTrue(pacer.TryFlushForDiscreteEvent(325, 412, 5 * ticksPerMs, out ushort dx, out ushort dy));
        Assert.AreEqual(((ushort)325, (ushort)412), (dx, dy));
        Assert.IsFalse(pacer.HasPending);

        // Without a pending move, a discrete event does not emit a redundant pure-move packet.
        Assert.IsFalse(pacer.TryFlushForDiscreteEvent(325, 412, 6 * ticksPerMs, out _, out _));
        Assert.IsFalse(pacer.TryFlushForDiscreteEvent(330, 415, 7 * ticksPerMs, out _, out _));

        // Reset clears both pending and last-sent state so a new session delivers immediately.
        pacer.Reset();
        Assert.AreEqual(ConsolePointerMoveAction.SendNow, pacer.Submit(330, 415, 8 * ticksPerMs, out sx, out sy));
        Assert.AreEqual(((ushort)330, (ushort)415), (sx, sy));
    }

    [TestMethod]
    public void RelativePointerPacerAccumulatesHighPollingDeltasWithoutCountLoss()
    {
        const long ticksPerMs = 1_000;
        var pacer = new ConsoleRelativePointerPacer(TimeSpan.FromMilliseconds(4), ticksPerMs * 1_000);
        int totalDx = 0, totalDy = 0, packets = 0;

        // Simulate an 8000 Hz mouse (8 samples per ms) for 8 ms (64 raw input packets).
        for (int i = 0; i < 64; i++)
        {
            long ticks = i * (ticksPerMs / 8);
            var action = pacer.Submit(2, -1, ticks, out short sdx, out short sdy);
            if (action == ConsolePointerMoveAction.SendNow)
            {
                packets++;
                totalDx += sdx;
                totalDy += sdy;
            }
        }

        while (pacer.TryFlush(12 * ticksPerMs, out short fdx, out short fdy))
        {
            packets++;
            totalDx += fdx;
            totalDy += fdy;
        }

        Assert.AreEqual(64 * 2, totalDx, "Accumulated relative X counts must be preserved without loss.");
        Assert.AreEqual(64 * -1, totalDy, "Accumulated relative Y counts must be preserved without loss.");
        Assert.IsTrue(packets <= 4, $"Expected 64 high-rate samples to coalesce to <= 4 packets, got {packets}.");
        Assert.IsFalse(pacer.HasPending);
    }

    [TestMethod]
    public void WindowResizeTrackerAbsorbsFullscreenExitTransitionsAndDetectsUserDrag()
    {
        var tracker = new ConsoleWindowResizeTracker();

        // Fullscreen exit restores 2880x1920 -> 1600x1280; intermediate and duplicate trailing events must stay programmatic.
        tracker.Track(2880, 1920, 1600, 1280, expiresAt: 600);
        Assert.IsTrue(tracker.TryConsume(2100, 1500, now: 50), "In-flight intermediate size must not clear the pending target.");
        Assert.IsTrue(tracker.TryConsume(1600, 1280, now: 100), "Final restored target must still match after an intermediate event.");
        Assert.IsTrue(tracker.TryConsume(1604, 1280, now: 150), "Duplicate trailing frame-settle event within grace must match.");

        // A genuine user drag away from the settled target fails immediately even inside the grace window.
        Assert.IsFalse(tracker.TryConsume(1720, 1280, now: 200), "User drag away from settled target must immediately exit fixed mode.");

        // After grace expires on a settled resize, even a small user nudge must be detected as manual.
        tracker.Track(1600, 1280, 1936, 1176, expiresAt: 1000);
        Assert.IsTrue(tracker.TryConsume(1936, 1176, now: 700));
        Assert.IsFalse(tracker.TryConsume(1940, 1176, now: 1001), "Expired settled entry must not swallow a later small drag.");

        // Chained transitions (SetPresenter restore -> FitWindowToAspect) must both resolve cleanly.
        tracker.Track(2880, 1920, 1600, 1280, expiresAt: 2000);
        tracker.Track(1600, 1280, 1936, 1176, expiresAt: 2000);
        Assert.IsTrue(tracker.TryConsume(1600, 1280, now: 1500));
        Assert.IsTrue(tracker.TryConsume(1936, 1176, now: 1550));
        Assert.IsTrue(tracker.TryConsume(1936, 1176, now: 1600));
        Assert.IsFalse(tracker.TryConsume(1500, 1000, now: 1650));
    }

    [TestMethod]
    public void MemoryPairFormattingNeverRoundsSubFullUsageUpToCapacity()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            // 99% of 4096 MiB = 4055.04 MiB (3.96 GB): must display 3.9/4.0 GB rather than contradicting 99% with 4.0/4.0 GB.
            Assert.AreEqual("3.9/4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(4096 * 0.99, 4096, slashSpaced: false));
            Assert.AreEqual("3.9 / 4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(4096 * 0.99, 4096, slashSpaced: true));
            Assert.AreEqual("4.0/4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(4096, 4096, slashSpaced: false));
            Assert.AreEqual("0.9/1.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(1024 * 0.99, 1024, slashSpaced: false));
            Assert.AreEqual("511/512 MB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(511.8, 512, slashSpaced: false));
            Assert.AreEqual("3.9 / 4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatPairFromGiB(3.96, 4.0));
            Assert.AreEqual("4.0 / 4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatPairFromGiB(4.0, 4.0));
            Assert.AreEqual(99, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(99.6));
            Assert.AreEqual(100, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(100.0));
            Assert.AreEqual(1, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(0.2));
            Assert.AreEqual(0, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(0.0));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void TransitionalBlankFrameClassifierHoldsInitialEnhancedBlackAndFlatDarkBackdrops()
    {
        const int w = 640, h = 360, stride = w * 4;
        byte[] pixels = new byte[stride * h];

        // Pure black (0,0,0) frame emitted by RDPIDD during Enhanced attach must be held.
        Assert.IsTrue(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Near-black codec noise (1,1,1) must still be treated as transitional black.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 1;
            pixels[i + 1] = 1;
            pixels[i + 2] = 1;
            pixels[i + 3] = 255;
        }
        Assert.IsTrue(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Uniform dark Windows LogonUI pre-wallpaper backdrop (#0C0C0C) must be held.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 12;
            pixels[i + 1] = 12;
            pixels[i + 2] = 12;
            pixels[i + 3] = 255;
        }
        Assert.IsTrue(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Pure black wallpaper with a dark Windows taskbar (#202020) along the bottom edge must reveal immediately.
        Array.Clear(pixels);
        int taskbarStart = h - 24;
        for (int y = taskbarStart; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * stride + x * 4;
                pixels[idx] = 32;
                pixels[idx + 1] = 32;
                pixels[idx + 2] = 32;
                pixels[idx + 3] = 255;
            }
        }
        Assert.IsFalse(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Bright solid color (e.g., Windows accent blue #0078D7) is real content and must reveal immediately.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xD7;
            pixels[i + 1] = 0x78;
            pixels[i + 2] = 0x00;
            pixels[i + 3] = 255;
        }
        Assert.IsFalse(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));
    }

    [TestMethod]
    public void AppShortcutLaunchArgumentsRoundTripAndValidateIds()
    {
        var vmId = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        const string appId = "Microsoft.Paint_8wekyb3d8bbwe!App";
        const string name = "画图";

        string cmdLine = ConsoleAppShortcutService.BuildLaunchArguments(vmId, appId, name);
        Assert.IsTrue(ConsoleAppShortcutService.TryParseLaunchCommandLine(cmdLine, out var parsed));
        Assert.AreEqual(vmId, parsed.VmId);
        Assert.AreEqual(appId, parsed.AppId);
        Assert.AreEqual(name, parsed.DisplayName);

        string aumid1 = ConsoleAppShortcutService.BuildAppUserModelId(vmId, appId);
        string aumid2 = ConsoleAppShortcutService.BuildAppUserModelId(vmId, appId.ToUpperInvariant());
        Assert.AreEqual(aumid1, aumid2);
        Assert.IsTrue(aumid1.Length <= 128);
        Assert.AreEqual("Microsoft Edge (test)", ConsoleAppShortcutService.BuildDefaultShortcutName("Microsoft Edge", "test"));
        Assert.AreEqual("画图", ConsoleAppShortcutService.BuildDefaultShortcutName("画图", ""));

        Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine("--launch-app --vm 3b92533f-bb6a-42a1-abb2-52ed18fd7974 --app \"..\\evil.exe\"", out _));
        Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine("--launch-app --vm 3b92533f-bb6a-42a1-abb2-52ed18fd7974 --app \"foo;calc.exe\"", out _));
        Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine("--launch-app --vm not-a-guid --app \"Microsoft.Paint_8wekyb3d8bbwe!App\"", out _));
    }

    [TestMethod]
    public void AppShortcutExportsLosslessIcoAndCreatesShellLink()
    {
        var vmId = Guid.NewGuid();
        byte[] png;
        using (var bmp = new System.Drawing.Bitmap(48, 48, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.FromArgb(255, 0, 120, 215));
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            png = ms.ToArray();
        }

        Assert.IsTrue(ConsoleAppShortcutService.TryBuildIcoFromPng(png, out byte[] ico));
        Assert.AreEqual(22 + png.Length, ico.Length);
        Assert.AreEqual(1, ico[2]); // ICON type
        Assert.AreEqual(48, ico[6]);
        Assert.AreEqual(48, ico[7]);

        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.ShortcutTests." + Guid.NewGuid().ToString("N"));
        try
        {
            string iconDir = Path.Combine(tempRoot, "icons");
            string lnkPath = Path.Combine(tempRoot, "Paint.lnk");
            var app = new ExHyperV.App.Backend.ConsoleGuestApp("Microsoft.Paint_8wekyb3d8bbwe!App", "画图", png);
            string created = ConsoleAppShortcutService.CreateShortcut(
                lnkPath, vmId, "test", app, iconRootDirectory: iconDir, targetExePath: Environment.ProcessPath);
            Assert.AreEqual(lnkPath, created);
            Assert.IsTrue(File.Exists(lnkPath), "ShellLink .lnk file must be written.");
            Assert.IsTrue(new FileInfo(lnkPath).Length > 100);
            string expectedIcon = ConsoleAppShortcutService.EnsureIconFile(vmId, app, iconDir);
            Assert.IsTrue(File.Exists(expectedIcon), "Cached .ico file must be written.");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ConsoleShortcutLaunchArgumentsRoundTripAndPerVmAumid()
    {
        var vmA = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        var vmB = Guid.Parse("911f5d4d-b477-445b-bf5f-28e17cdecab4");

        string cmdLine = ConsoleAppShortcutService.BuildConsoleLaunchArguments(vmA, "Windows 11 测试机");
        Assert.IsTrue(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine(cmdLine, out var parsed));
        Assert.AreEqual(vmA, parsed.VmId);
        Assert.AreEqual("Windows 11 测试机", parsed.DisplayName);
        Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine(cmdLine, out _));

        string appCmdLine = ConsoleAppShortcutService.BuildLaunchArguments(vmA, "Microsoft.Paint_8wekyb3d8bbwe!App", "画图");
        Assert.IsFalse(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine(appCmdLine, out _));

        Assert.IsFalse(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine("--launch-console --vm not-a-guid", out _));
        Assert.IsFalse(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine("--launch-console --vm 00000000-0000-0000-0000-000000000000", out _));

        string aumidA = ConsoleAppShortcutService.BuildConsoleAppUserModelId(vmA);
        string aumidB = ConsoleAppShortcutService.BuildConsoleAppUserModelId(vmB);
        string guestAumid = ConsoleAppShortcutService.BuildAppUserModelId(vmA, "Microsoft.Paint_8wekyb3d8bbwe!App");
        Assert.AreNotEqual(aumidA, aumidB);
        Assert.AreNotEqual(aumidA, guestAumid);
        Assert.IsTrue(aumidA.Length <= 128);
        Assert.AreEqual("Windows 11", ConsoleAppShortcutService.BuildDefaultConsoleShortcutName("Windows 11"));
        Assert.AreEqual("VM", ConsoleAppShortcutService.BuildDefaultConsoleShortcutName("   "));
    }

    [TestMethod]
    public void ConsoleShortcutRasterizesOsSvgToIcoAndCreatesShellLink()
    {
        string? dir = AppContext.BaseDirectory;
        string? appRoot = null;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "src", "ExHyperV.App");
            if (Directory.Exists(Path.Combine(candidate, "Assets", "OperatingSystems")))
            {
                appRoot = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.IsNotNull(appRoot, $"Could not locate src/ExHyperV.App from {AppContext.BaseDirectory}");
        string osDir = Path.Combine(appRoot, "Assets", "OperatingSystems");
        string[] svgs = Directory.GetFiles(osDir, "*.svg");
        Assert.IsTrue(svgs.Length >= 20, $"Expected OS SVG catalog in {osDir}, found {svgs.Length}");

        foreach (string svg in svgs)
        {
            Assert.IsTrue(ConsoleAppShortcutService.TryRasterizeSvgToPng(svg, 256, out byte[] png), $"SVG rasterization failed for {svg}");
            using var ms = new MemoryStream(png);
            using var bmp = new System.Drawing.Bitmap(ms);
            Assert.AreEqual(256, bmp.Width);
            Assert.AreEqual(256, bmp.Height);
            int opaqueColored = 0;
            for (int y = 0; y < 256; y += 4)
            {
                for (int x = 0; x < 256; x += 4)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.A > 180 && (px.R > 10 || px.G > 10 || px.B > 10)) opaqueColored++;
                }
            }
            Assert.IsTrue(opaqueColored > 40, $"Expected visible colored pixels in rasterized SVG: {svg}");

            Assert.IsTrue(ConsoleAppShortcutService.TryRasterizeConsoleOsIconToPng(svg, 256, out byte[] badgedPng), $"Console badged SVG rasterization failed for {svg}");
            using var badgedMs = new MemoryStream(badgedPng);
            using var badgedBmp = new System.Drawing.Bitmap(badgedMs);
            Assert.AreEqual(256, badgedBmp.Width);
            Assert.AreEqual(256, badgedBmp.Height);
            var badgeCenter = badgedBmp.GetPixel(190, 185);
            Assert.IsTrue(badgeCenter.A > 220 && badgeCenter.R < 80 && badgeCenter.G < 90 && badgeCenter.B < 110,
                $"Expected dark circular monitor badge interior at (190,185) for {svg}, got {badgeCenter}");
            var monitorStroke = badgedBmp.GetPixel(190, 164);
            Assert.IsTrue(monitorStroke.A > 220 && monitorStroke.R > 210 && monitorStroke.G > 210 && monitorStroke.B > 210,
                $"Expected bright white mini-monitor bezel at (190,164) for {svg}, got {monitorStroke}");
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.ConsoleShortcutTests." + Guid.NewGuid().ToString("N"));
        try
        {
            var vmId = Guid.NewGuid();
            string iconDir = Path.Combine(tempRoot, "os-icons");
            Directory.CreateDirectory(iconDir);
            string legacyIcoPath = Path.Combine(iconDir, "Ubuntu.ico");
            // Seed a stale unbadged legacy ICO with a newer timestamp to ensure style-tag + content-hash caching bypasses old caches.
            Assert.IsTrue(ConsoleAppShortcutService.TryRasterizeSvgToPng(Path.Combine(osDir, "Ubuntu.svg"), 256, out byte[] legacyPng));
            Assert.IsTrue(ConsoleAppShortcutService.TryBuildIcoFromPng(legacyPng, out byte[] legacyIco));
            File.WriteAllBytes(legacyIcoPath, legacyIco);
            File.SetLastWriteTimeUtc(legacyIcoPath, DateTime.UtcNow.AddDays(1));

            string lnkPath = Path.Combine(tempRoot, "UbuntuDev.lnk");
            string created = ConsoleAppShortcutService.CreateConsoleShortcut(
                lnkPath, vmId, "UbuntuDev", "Ubuntu",
                iconRootDirectory: iconDir,
                assetsRootDirectory: appRoot,
                targetExePath: Environment.ProcessPath);
            Assert.AreEqual(lnkPath, created);
            Assert.IsTrue(File.Exists(lnkPath), "Console .lnk file must be written.");
            Assert.IsTrue(new FileInfo(lnkPath).Length > 100);

            string expectedIco = ConsoleAppShortcutService.EnsureOsIconFile("Ubuntu", iconDir, appRoot);
            Assert.IsTrue(File.Exists(expectedIco), "Rasterized OS .ico file must be cached.");
            Assert.AreNotEqual(legacyIcoPath, expectedIco, "Versioned content-hashed .ico path must differ from legacy path to bust Explorer cache.");
            byte[] icoBytes = File.ReadAllBytes(expectedIco);
            Assert.IsTrue(icoBytes.Length > 100);
            Assert.AreEqual(1, icoBytes[2]); // ICON type
            Assert.AreEqual(0, icoBytes[6]); // 256 encoded as 0 in ICO header
            Assert.AreEqual(0, icoBytes[7]);
            Assert.IsFalse(icoBytes.AsSpan().SequenceEqual(legacyIco), "Stale unbadged cached .ico must be regenerated with the mini-monitor badge.");
            Assert.IsTrue(File.ReadAllBytes(legacyIcoPath).AsSpan().SequenceEqual(icoBytes), "Existing legacy .ico must also be updated in-place for older shortcuts.");
            using var icoPngStream = new MemoryStream(icoBytes, 22, icoBytes.Length - 22);
            using var icoBmp = new System.Drawing.Bitmap(icoPngStream);
            var cachedMonitorStroke = icoBmp.GetPixel(190, 164);
            Assert.IsTrue(cachedMonitorStroke.A > 220 && cachedMonitorStroke.R > 210 && cachedMonitorStroke.G > 210 && cachedMonitorStroke.B > 210,
                $"Expected regenerated cached .ico to include mini-monitor badge stroke, got {cachedMonitorStroke}");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ShortcutLaunchTargetAndFallbackIconPreferPortableLauncherOverTransientExtractDir()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.PortableShortcutTests." + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            string portableExe = Path.Combine(tempRoot, "ExHyperV.exe");
            string transientDir = Path.Combine(tempRoot, "ExHyperV-8241782b7a224549b484f1dc5a5927bd");
            string transientExe = Path.Combine(transientDir, "ExHyperV.exe");
            string assetsDir = Path.Combine(transientDir, "Assets");
            string bundledIco = Path.Combine(assetsDir, "AppIcon.ico");
            Directory.CreateDirectory(assetsDir);
            File.WriteAllBytes(portableExe, [0x4D, 0x5A]);
            File.WriteAllBytes(transientExe, [0x4D, 0x5A]);
            File.WriteAllBytes(bundledIco, [0x00, 0x00, 0x01, 0x00]);

            Assert.AreEqual(portableExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, portableExe, transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, null, transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, Path.Combine(tempRoot, "Missing.exe"), transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, "relative\\ExHyperV.exe", transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, Path.Combine(tempRoot, "NotExe.txt"), transientExe));
            Assert.AreEqual(@"C:\Custom\ExHyperV.exe",
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(@"C:\Custom\ExHyperV.exe", portableExe, transientExe));

            // Portable mode must not point Explorer to the admin-only transient Assets\AppIcon.ico.
            Assert.AreEqual(portableExe,
                ConsoleAppShortcutService.ResolveFallbackAppIconFile(null, portableExe, transientExe));
            Assert.AreEqual(bundledIco,
                ConsoleAppShortcutService.ResolveFallbackAppIconFile(transientDir, null, transientExe));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void RailAppIconCacheWritesCleanContentHashedIcoAndCleansStaleVersions()
    {
        static byte[] MakePng(System.Drawing.Color color)
        {
            using var bmp = new System.Drawing.Bitmap(48, 48, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(color);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }

        byte[] yellowPng = MakePng(System.Drawing.Color.FromArgb(255, 250, 200, 60));
        byte[] bluePng = MakePng(System.Drawing.Color.FromArgb(255, 40, 140, 240));
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.RailIconCacheTests." + Guid.NewGuid().ToString("N"));
        try
        {
            var vmId = Guid.NewGuid();
            const string appId = "Microsoft.Windows.Photos_8wekyb3d8bbwe!App";
            string vmDir = Path.Combine(tempRoot, vmId.ToString("N"));
            Directory.CreateDirectory(vmDir);
            string appHash = ConsoleAppShortcutService.BuildAppUserModelId(vmId, appId).Split('.')[^1];
            string legacyPath = Path.Combine(vmDir, appHash + ".ico");
            File.WriteAllBytes(legacyPath, [1, 2, 3]);

            string firstIcoPath = ConsoleAppShortcutService.EnsureIconFile(vmId, new ExHyperV.App.Backend.ConsoleGuestApp(appId, "照片", yellowPng), tempRoot);
            byte[] firstIco = File.ReadAllBytes(firstIcoPath);
            Assert.IsTrue(firstIco.AsSpan(22).SequenceEqual(yellowPng), "App icon .ico must preserve the original unbadged PNG losslessly.");
            Assert.IsTrue(File.ReadAllBytes(legacyPath).AsSpan().SequenceEqual(firstIco), "Existing legacy .ico should be refreshed in place.");

            string secondIcoPath = ConsoleAppShortcutService.EnsureIconFile(vmId, new ExHyperV.App.Backend.ConsoleGuestApp(appId, "照片", bluePng), tempRoot);
            Assert.AreNotEqual(firstIcoPath, secondIcoPath, "Updated app icon must produce a new content-hashed filename to bust Windows Taskbar cache.");
            Assert.IsFalse(File.Exists(firstIcoPath), "Stale versioned .ico file should be cleaned up.");
            byte[] secondIco = File.ReadAllBytes(secondIcoPath);
            Assert.IsTrue(secondIco.AsSpan(22).SequenceEqual(bluePng));
            Assert.AreEqual(secondIcoPath, ConsoleAppShortcutService.ResolveExistingOrFallbackIconFile(vmId, appId, tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void RailProxyWindowStyleEnablesTaskbarMinimizeWithoutAddingFrame()
    {
        const uint wsPopup = 0x80000000;
        const uint wsClipChildren = 0x02000000;
        const uint wsSysMenu = 0x00080000;
        const uint wsMinimizeBox = 0x00020000;
        const uint wsCaption = 0x00C00000;
        const uint wsThickFrame = 0x00040000;

        uint topLevel = ConsoleRailWindowPolicy.ComputeProxyWindowStyle(isPopup: false, hasStyleField: true, remoteStyle: 0x000F0000);
        Assert.AreEqual(wsPopup | wsClipChildren | wsSysMenu | wsMinimizeBox, topLevel);
        Assert.AreEqual(0u, topLevel & (wsCaption | wsThickFrame));

        uint popup = ConsoleRailWindowPolicy.ComputeProxyWindowStyle(isPopup: true, hasStyleField: true, remoteStyle: 0x000F0000);
        Assert.AreEqual(wsPopup | wsClipChildren, popup);

        uint nonMinimizable = ConsoleRailWindowPolicy.ComputeProxyWindowStyle(isPopup: false, hasStyleField: true, remoteStyle: wsSysMenu);
        Assert.AreEqual(wsPopup | wsClipChildren | wsSysMenu, nonMinimizable);
    }

    [TestMethod]
    public void RailHostShowTransitionSuppressesStaleBounceDuringTaskbarMinimizeAndRestore()
    {
        var transition = new ConsoleRailHostShowTransition();

        // Host taskbar restore: stale SwShowMinimized(2) arriving 19ms later must not re-minimize.
        transition.BeginRestore(1000);
        Assert.IsTrue(transition.IsRestoring(1019));
        transition.OnGuestShowState(2);
        Assert.IsTrue(transition.IsRestoring(1020), "Stale minimized state must not clear pending host restore.");
        transition.OnGuestShowState(5);
        Assert.IsFalse(transition.IsRestoring(1021), "Guest normal show state must settle pending host restore.");

        // Host taskbar minimize: stale ShowState(5) arriving before guest confirms must not bounce back up.
        transition.BeginMinimize(2000);
        Assert.IsTrue(transition.IsMinimizing(2015));
        transition.OnGuestShowState(5);
        Assert.IsTrue(transition.IsMinimizing(2020), "Stale visible state must not clear pending host minimize.");
        transition.OnGuestShowState(2);
        Assert.IsFalse(transition.IsMinimizing(2025), "Guest minimized state must settle pending host minimize.");

        // Safety expiry prevents getting stuck if guest rejects SC_MINIMIZE / SC_RESTORE.
        transition.BeginRestore(5000);
        Assert.IsFalse(transition.IsRestoring(6500));

        // SwHide(0) always clears any pending host transition.
        transition.BeginMinimize(7000);
        transition.OnGuestShowState(0);
        Assert.IsFalse(transition.IsMinimizing(7010));
    }

    [TestMethod]
    public void RailImeSuppressorSkipsTranslateMessageForKeyboardEventsOnly()
    {
        Assert.IsFalse(ConsoleRailImeSuppressor.ShouldTranslateMessage(0x0100)); // WM_KEYDOWN
        Assert.IsFalse(ConsoleRailImeSuppressor.ShouldTranslateMessage(0x0101)); // WM_KEYUP
        Assert.IsFalse(ConsoleRailImeSuppressor.ShouldTranslateMessage(0x0104)); // WM_SYSKEYDOWN
        Assert.IsFalse(ConsoleRailImeSuppressor.ShouldTranslateMessage(0x0105)); // WM_SYSKEYUP
        Assert.IsTrue(ConsoleRailImeSuppressor.ShouldTranslateMessage(0x0200));  // WM_MOUSEMOVE
        Assert.IsTrue(ConsoleRailImeSuppressor.ShouldTranslateMessage(0x0201));  // WM_LBUTTONDOWN
    }

    [TestMethod]
    public void RailImeSuppressorDisablesHostImmAndTsfOnDedicatedThread()
    {
        if (!OperatingSystem.IsWindows()) return;

        Exception? threadError = null;
        nint himcAfterAttach = -1;
        bool tsfActive = false;
        bool readCompartments = false;
        int keyboardDisabled = 0;
        int emptyContext = 0;

        var thread = new Thread(() =>
        {
            try
            {
                using var suppressor = ConsoleRailImeSuppressor.CreateForCurrentThread();
                tsfActive = suppressor.IsTsfActive;
                readCompartments = suppressor.TryReadDisabledCompartments(out keyboardDisabled, out emptyContext);

                nint hwnd = CreateWindowExW(0, "STATIC", "", 0x80000000u, 0, 0, 10, 10, 0, 0, 0, 0);
                Assert.AreNotEqual(0, hwnd, "Test Win32 HWND creation should succeed.");
                try
                {
                    suppressor.AttachWindow(hwnd);
                    suppressor.EnsureFocus();
                    himcAfterAttach = ImmGetContext(hwnd);
                    if (himcAfterAttach != 0) ImmReleaseContext(hwnd, himcAfterAttach);
                    suppressor.DetachWindow(hwnd);
                }
                finally
                {
                    DestroyWindow(hwnd);
                }
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(10)), "IME suppressor STA test thread timed out.");
        if (threadError != null) throw new AssertFailedException("IME suppressor thread threw.", threadError);

        Assert.AreEqual(0, himcAfterAttach, "Host IMM32 input context must be detached from RAIL proxy windows.");
        Assert.IsTrue(tsfActive, "TSF disabled document manager must be active on Windows.");
        Assert.IsTrue(readCompartments, "TSF disabled context compartments must be readable.");
        Assert.AreEqual(1, keyboardDisabled, "GUID_COMPARTMENT_KEYBOARD_DISABLED must be set to 1.");
        Assert.AreEqual(1, emptyContext, "GUID_COMPARTMENT_EMPTYCONTEXT must be set to 1.");
    }

    [TestMethod]
    public void RailGpuProxySizeClampsStaleFullscreenSurfaceAfterUnmaximize()
    {
        // Normal window during interactive resize keeps decoded surface dimensions to avoid stretching.
        Assert.AreEqual((1600, 1000),
            ConsoleRailWindowPolicy.ResolveGpuProxyWindowSize(5, 1620, 1010, 1600, 1000, 2880, 1920));

        // Maximized window keeps full desktop surface.
        Assert.AreEqual((2880, 1920),
            ConsoleRailWindowPolicy.ResolveGpuProxyWindowSize(3, 2880, 1920, 2880, 1920, 2880, 1920));

        // Unmaximized window with stale fullscreen surface (e.g. guest app stalled after restore)
        // must clamp back to guest order bounds so an oversized HWND cannot cover the host desktop.
        Assert.AreEqual((2404, 1867),
            ConsoleRailWindowPolicy.ResolveGpuProxyWindowSize(5, 2404, 1867, 2880, 1920, 2880, 1920));

        // Missing or zero guest order dimensions fall back safely to surface dimensions.
        Assert.AreEqual((2880, 1920),
            ConsoleRailWindowPolicy.ResolveGpuProxyWindowSize(5, 0, 0, 2880, 1920, 2880, 1920));
    }

    [TestMethod]
    public void AppSessionAudioAndRailDispatchAvoidUiThreadBlockingAndModalMessageLoss()
    {
        string? dir = AppContext.BaseDirectory;
        string? appRoot = null;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "src", "ExHyperV.App");
            if (Directory.Exists(candidate))
            {
                appRoot = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.IsNotNull(appRoot, $"Could not locate src/ExHyperV.App from {AppContext.BaseDirectory}");
        string consoleDir = Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Console");

        string playbackSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsolePlayback.cs"));
        Assert.IsTrue(playbackSrc.Contains("ExHyperV Console Audio Out", StringComparison.Ordinal),
            "ConsolePlayback must run WinMM waveOut calls on a dedicated background worker thread.");
        Assert.IsTrue(playbackSrc.Contains("private void RunLoop()", StringComparison.Ordinal),
            "ConsolePlayback must pump audio packets on its worker loop.");
        Assert.IsFalse(playbackSrc.Contains("postUi(() => Play(", StringComparison.Ordinal) ||
                       playbackSrc.Contains("TryEnqueue(() =>\r\n", StringComparison.Ordinal) ||
                       playbackSrc.Contains("TryEnqueue(() =>\n", StringComparison.Ordinal),
            "ConsolePlayback must not enqueue WinMM Play/Reset calls onto the WinUI dispatcher thread.");

        string captureSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleCapture.cs"));
        Assert.IsTrue(captureSrc.Contains("ScheduleReconcile()", StringComparison.Ordinal),
            "ConsoleCapture must reconcile WinMM waveIn state off the UI thread.");

        string railSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleRailWindowManager.cs"));
        Assert.IsFalse(railSrc.Contains("PostThreadMessageW(uiThreadId, WmAppDispatch", StringComparison.Ordinal),
            "RAIL dispatch must use a message-only HWND instead of PostThreadMessageW so modal loops cannot drop updates.");
        Assert.IsTrue(railSrc.Contains("PostMessageW(target, WmAppDispatch", StringComparison.Ordinal),
            "RAIL dispatch must post WmAppDispatch to its message-only HWND.");
        Assert.IsTrue(railSrc.Contains("PostMessageW(target, WmAppShutdown", StringComparison.Ordinal),
            "RAIL shutdown must route through the message-only HWND and cancel modal loops.");
        Assert.IsFalse(railSrc.Contains("ScMove", StringComparison.Ordinal),
            "HandleLocalMoveSize must not start a host SC_MOVE modal loop on guest move/size events.");
        Assert.IsTrue(railSrc.Contains("ConsoleRailLocalMoveSizeSession", StringComparison.Ordinal),
            "RAIL window manager must drive host-local non-modal move/resize without guest per-pixel storms.");
        Assert.IsTrue(railSrc.Contains("ConsolePointerMovePacer", StringComparison.Ordinal),
            "RAIL window manager must pace raw mouse moves so high-polling mice do not flood VMBus.");
        Assert.IsTrue(railSrc.Contains("RefreshWindowTaskbarButtonAsync", StringComparison.Ordinal),
            "Taskbar COM refresh must not block ExHyperV.RailWindows on explorer.exe.");

        string serviceSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleAppSessionService.cs"));
        Assert.IsTrue(serviceSrc.Contains("DetachEventsAndTakeResources()", StringComparison.Ordinal),
            "DisconnectAndDisposeAsync must offload blocking teardown off the UI thread.");
    }

    [TestMethod]
    public void GuestAppCatalogExcludesRailIncompatibleSystemApps()
    {
        string[] excludedIds =
        [
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\magnify.exe",
            @"{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}\Magnify.exe",
            "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App",
            "MicrosoftWindows.Client.CoreAI_cw5n1h2txyewy!ClickToDoApp",
            "Microsoft.Windows.Shell.RunDialog",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\narrator.exe",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\LiveCaptions.exe",
            "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\SnippingTool.exe",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\voiceaccess.exe",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\osk.exe",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\psr.exe",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\RecoveryDrive.exe",
        ];
        foreach (string id in excludedIds)
            Assert.IsTrue(ConsoleGuestApp.IsUnsupportedInAppSession(id), $"Expected '{id}' to be excluded.");

        string[] allowedIds =
        [
            "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            "Microsoft.Windows.Explorer",
            "Microsoft.Windows.ControlPanel",
            "Microsoft.SkyDrive.Desktop",
            "MSEdge",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\charmap.exe",
            @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe",
            @"{6D809377-6AF0-444B-8957-A3773F02200E}\CustomVendor\osk.exe",
            "MicrosoftWindows.Client.CoreAI_cw5n1h2txyewy!OtherApp",
        ];
        foreach (string id in allowedIds)
            Assert.IsFalse(ConsoleGuestApp.IsUnsupportedInAppSession(id), $"Expected '{id}' to remain allowed.");

        const string json = """
            [
                {"Name":"放大镜","Id":"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\magnify.exe","Category":2},
                {"Name":"Game Bar","Id":"Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App","Category":1},
                {"Name":"单击以执行","Id":"MicrosoftWindows.Client.CoreAI_cw5n1h2txyewy!ClickToDoApp","Category":1},
                {"Name":"运行","Id":"Microsoft.Windows.Shell.RunDialog","Category":2},
                {"Name":"截图工具","Id":"Microsoft.ScreenSketch_8wekyb3d8bbwe!App","Category":1},
                {"Name":"计算器","Id":"Microsoft.WindowsCalculator_8wekyb3d8bbwe!App","Category":1},
                {"Name":"记事本","Id":"Microsoft.WindowsNotepad_8wekyb3d8bbwe!App","Category":1}
            ]
            """;
        var parsed = ConsoleGuestApp.Parse(json);
        Assert.HasCount(2, parsed);
        Assert.IsTrue(parsed.Any(a => a.Id == "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
        Assert.IsTrue(parsed.Any(a => a.Id == "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"));
    }

    [TestMethod]
    public void RailFullscreenToolOverlaySuppressesGuestDesktopBlockersWithoutBlockingRealApps()
    {
        // Magnifier fullscreen layered topmost tool overlay (ex=0x80088).
        Assert.IsTrue(ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            ownerWindowId: 0, style: 0x80000000, extendedStyle: 0x00080088, title: "",
            x: 0, y: 0, width: 2880, height: 1920, desktopWidth: 2880, desktopHeight: 1920));

        // Xbox Game Bar fullscreen topmost no-activate tool overlay (ex=0x08000088).
        Assert.IsTrue(ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            ownerWindowId: 0, style: 0x800B0000, extendedStyle: 0x08000088, title: null,
            x: 0, y: 0, width: 1920, height: 1080, desktopWidth: 1920, desktopHeight: 1080));

        // Normal maximized or borderless fullscreen apps must never be suppressed.
        Assert.IsFalse(ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            ownerWindowId: 0, style: 0x000F0000, extendedStyle: 0x00000000, title: "Solitaire & Casual Games",
            x: 0, y: 0, width: 2880, height: 1920, desktopWidth: 2880, desktopHeight: 1920));
        Assert.IsFalse(ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            ownerWindowId: 0, style: 0x80000000, extendedStyle: 0x00040000, title: "",
            x: 0, y: 0, width: 1920, height: 1080, desktopWidth: 1920, desktopHeight: 1080));

        // Small floating tooltips/menus and owned overlays must not be suppressed.
        Assert.IsFalse(ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            ownerWindowId: 0, style: 0x80000000, extendedStyle: 0x08080088, title: "",
            x: 100, y: 100, width: 320, height: 80, desktopWidth: 1920, desktopHeight: 1080));
        Assert.IsFalse(ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            ownerWindowId: 0x1234, style: 0x80000000, extendedStyle: 0x00080088, title: "",
            x: 0, y: 0, width: 1920, height: 1080, desktopWidth: 1920, desktopHeight: 1080));
    }

    [TestMethod]
    public void LongRelaunchCommandUsesShortAppRefUnderMaxPathAndRoundTrips()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.AppRefTests." + Guid.NewGuid().ToString("N"));
        try
        {
            var vmId = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
            const string longExe = @"C:\Workspace\GitHub\ExHyperV\src\ExHyperV.App\bin\ARM64\Debug\net11.0-windows10.0.26100.0\win-arm64\ExHyperV.exe";
            const string shortExe = @"C:\Program Files\ExHyperV\ExHyperV.exe";
            const string psAppId = @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe";
            const string psName = "Windows PowerShell";

            // Short path stays inline --launch-app.
            string? shortCmd = ConsoleAppShortcutService.BuildRelaunchCommand(vmId, "MSEdge", "Microsoft Edge", shortExe, tempRoot);
            Assert.IsNotNull(shortCmd);
            Assert.IsTrue(shortCmd.Contains("--launch-app", StringComparison.Ordinal));
            Assert.IsTrue(shortCmd.Length < 260);

            // Long exe + long KnownFolder AUMID (295 chars inline) switches to --app-ref strictly under MAX_PATH (260).
            string? relaunchCmd = ConsoleAppShortcutService.BuildRelaunchCommand(vmId, psAppId, psName, longExe, tempRoot);
            Assert.IsNotNull(relaunchCmd);
            Assert.IsTrue(relaunchCmd.Contains(ConsoleAppShortcutService.LaunchAppRefArg, StringComparison.Ordinal),
                $"Expected short --app-ref command, got: {relaunchCmd}");
            Assert.IsTrue(relaunchCmd.Length < 260, $"RelaunchCommand must stay under MAX_PATH (260), got {relaunchCmd.Length}: {relaunchCmd}");

            // Round-trips cleanly back to the exact VM, guest app ID, and display name.
            Assert.IsTrue(ConsoleAppShortcutService.TryParseLaunchCommandLine(relaunchCmd, out var parsed, tempRoot));
            Assert.AreEqual(vmId, parsed.VmId);
            Assert.AreEqual(psAppId, parsed.AppId);
            Assert.AreEqual(psName, parsed.DisplayName);

            // Console parser rejects --app-ref even if --launch-console is present.
            Assert.IsFalse(ConsoleAppShortcutService.TryParseConsoleLaunchArguments(
                ["--launch-console", "--vm", vmId.ToString("D"), "--app-ref", $"{vmId:N}.1ACB4EE3A4A6EA56"], out _));

            // Malformed tokens and tampered ref files are strictly rejected.
            Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine("--app-ref ../evil", out _, tempRoot));
            Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine($"--app-ref {vmId:N}.ZZZZZZZZZZZZZZZZ", out _, tempRoot));
            string refFile = Directory.GetFiles(Path.Combine(tempRoot, vmId.ToString("N")), "*.ref").Single();
            File.WriteAllText(refFile, $"v1\n{vmId:D}\nMSEdge\nTampered\n");
            Assert.IsFalse(ConsoleAppShortcutService.TryParseLaunchCommandLine(relaunchCmd, out _, tempRoot),
                "Tampered .ref file whose appId no longer matches the token hash must be rejected.");

            // Very long console VM name drops --name to stay under MAX_PATH.
            string? consoleCmd = ConsoleAppShortcutService.BuildConsoleRelaunchCommand(vmId, new string('A', 120), longExe);
            Assert.IsNotNull(consoleCmd);
            Assert.IsTrue(consoleCmd.Length < 260, $"Console relaunch command must stay under MAX_PATH, got {consoleCmd.Length}");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void RailFrameInsetMatchesWindowsDpiFormulaAndSelfCalibrates()
    {
        const uint normalStyle = 0x000F0000;
        const uint dialogStyle = 0x800A0000;

        // Verified Windows 10/11 DWM extended-frame insets across standard DPI stops.
        Assert.AreEqual(new ConsoleRailFrameInset(7, 0, 7, 7), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 96));
        Assert.AreEqual(new ConsoleRailFrameInset(8, 0, 8, 8), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 120));
        Assert.AreEqual(new ConsoleRailFrameInset(9, 0, 9, 9), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 144));
        Assert.AreEqual(new ConsoleRailFrameInset(10, 0, 10, 10), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 168));
        Assert.AreEqual(new ConsoleRailFrameInset(11, 0, 11, 11), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 192));
        Assert.AreEqual(new ConsoleRailFrameInset(13, 0, 13, 13), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 240));
        Assert.AreEqual(new ConsoleRailFrameInset(15, 0, 15, 15), ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0, 288));
        Assert.AreEqual(new ConsoleRailFrameInset(9, 0, 9, 9), ConsoleRailFrameInset.EstimateForWindow(dialogStyle, 0, 144));

        // Tool windows, children, and frameless popups have zero outer DWM inset.
        Assert.AreEqual(ConsoleRailFrameInset.Zero, ConsoleRailFrameInset.EstimateForWindow(normalStyle, 0x00000080, 144));
        Assert.AreEqual(ConsoleRailFrameInset.Zero, ConsoleRailFrameInset.EstimateForWindow(0x40000000 | normalStyle, 0, 144));
        Assert.AreEqual(ConsoleRailFrameInset.Zero, ConsoleRailFrameInset.EstimateForWindow(0x80000000, 0, 144));

        // InflateForMoveWindow expands visible bounds outward so guest DWMWA_EXTENDED_FRAME_BOUNDS lands exact.
        var inset150 = new ConsoleRailFrameInset(9, 0, 9, 9);
        var wire = inset150.InflateForMoveWindow(ConsoleRailBounds.FromSize(300, 200, 1000, 700));
        Assert.AreEqual(((short)291, (short)200, (short)1309, (short)909), wire);

        // Self-calibration measures exact 9px, borderless 0px, or future 12px insets, and rejects asymmetric clamps.
        Assert.IsTrue(ConsoleRailFrameInset.TryCalibrate(
            new ConsoleRailBounds(291, 200, 1309, 909),
            new ConsoleRailBounds(300, 200, 1300, 900),
            out var cal9));
        Assert.AreEqual(new ConsoleRailFrameInset(9, 0, 9, 9), cal9);

        Assert.IsTrue(ConsoleRailFrameInset.TryCalibrate(
            new ConsoleRailBounds(300, 200, 1300, 900),
            new ConsoleRailBounds(300, 200, 1300, 900),
            out var cal0));
        Assert.AreEqual(ConsoleRailFrameInset.Zero, cal0);

        Assert.IsFalse(ConsoleRailFrameInset.TryCalibrate(
            new ConsoleRailBounds(291, 200, 500, 909),
            new ConsoleRailBounds(300, 200, 621, 900),
            out _), "Min-size clamped response must not poison frame inset calibration.");
    }

    [TestMethod]
    public void RailMoveSizeGeometryMapsAllEdgesPinsOppositeBordersAndClampsSafely()
    {
        // Protocol MS-RDPERP RAIL_WMSZ mapping (1..8 resize, 9 move, 10/11 keyboard ignored).
        Assert.AreEqual(ConsoleRailMoveSizeMode.Left, ConsoleRailMoveSizeGeometry.FromProtocolType(1));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Right, ConsoleRailMoveSizeGeometry.FromProtocolType(2));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Top, ConsoleRailMoveSizeGeometry.FromProtocolType(3));
        Assert.AreEqual(ConsoleRailMoveSizeMode.TopLeft, ConsoleRailMoveSizeGeometry.FromProtocolType(4));
        Assert.AreEqual(ConsoleRailMoveSizeMode.TopRight, ConsoleRailMoveSizeGeometry.FromProtocolType(5));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Bottom, ConsoleRailMoveSizeGeometry.FromProtocolType(6));
        Assert.AreEqual(ConsoleRailMoveSizeMode.BottomLeft, ConsoleRailMoveSizeGeometry.FromProtocolType(7));
        Assert.AreEqual(ConsoleRailMoveSizeMode.BottomRight, ConsoleRailMoveSizeGeometry.FromProtocolType(8));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Move, ConsoleRailMoveSizeGeometry.FromProtocolType(9));
        Assert.AreEqual(ConsoleRailMoveSizeMode.None, ConsoleRailMoveSizeGeometry.FromProtocolType(10));
        Assert.AreEqual(ConsoleRailMoveSizeMode.None, ConsoleRailMoveSizeGeometry.FromProtocolType(11));

        // Halo hit-testing classifies all 8 outer strips/corners and returns None inside window bounds.
        Assert.AreEqual(ConsoleRailMoveSizeMode.TopLeft, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(196, 98, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.TopRight, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(1002, 102, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.BottomLeft, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(196, 698, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.BottomRight, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(1004, 704, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Left, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(196, 400, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Right, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(1004, 400, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Top, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(600, 97, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.Bottom, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(600, 704, 200, 100, 800, 600, 11));
        Assert.AreEqual(ConsoleRailMoveSizeMode.None, ConsoleRailMoveSizeGeometry.HitTestHaloEdge(600, 400, 200, 100, 800, 600, 11));

        // Shrinking Left/Top past minimum pins Right/Bottom strictly and stops at minWidth/minHeight.
        var origin = ConsoleRailBounds.FromSize(300, 200, 600, 500);
        var shrunkTopLeft = ConsoleRailMoveSizeGeometry.ComputeUpdatedBounds(
            ConsoleRailMoveSizeMode.TopLeft, origin, dx: 900, dy: 900,
            minWidth: 320, minHeight: 240, desktopWidth: 2560, desktopHeight: 1600);
        Assert.AreEqual(new ConsoleRailBounds(580, 460, 900, 700), shrunkTopLeft);

        // Growing BottomRight clamps cleanly to desktop bounds while pinning Left/Top.
        var grownBottomRight = ConsoleRailMoveSizeGeometry.ComputeUpdatedBounds(
            ConsoleRailMoveSizeMode.BottomRight, origin, dx: 3000, dy: 3000,
            minWidth: 180, minHeight: 144, desktopWidth: 2560, desktopHeight: 1600);
        Assert.AreEqual(new ConsoleRailBounds(300, 200, 2560, 1600), grownBottomRight);

        // Move keeps titlebar reachable inside desktop bounds (top >= 0, bottom <= desktopH - 40).
        var movedHigh = ConsoleRailMoveSizeGeometry.ComputeUpdatedBounds(
            ConsoleRailMoveSizeMode.Move, origin, dx: 0, dy: -500,
            minWidth: 600, minHeight: 500, desktopWidth: 2560, desktopHeight: 1600);
        Assert.AreEqual(new ConsoleRailBounds(300, 0, 900, 500), movedHigh);

        var movedLow = ConsoleRailMoveSizeGeometry.ComputeUpdatedBounds(
            ConsoleRailMoveSizeMode.Move, origin, dx: 0, dy: 2000,
            minWidth: 600, minHeight: 500, desktopWidth: 2560, desktopHeight: 1600);
        Assert.AreEqual(new ConsoleRailBounds(300, 1560, 900, 2060), movedLow);
    }

    [TestMethod]
    public void RailLocalMoveSizeSessionHandlesCommitPauseSettleAndEscapeCancelCleanly()
    {
        var session = new ConsoleRailLocalMoveSizeSession();
        var preNudge = ConsoleRailBounds.FromSize(200, 150, 800, 600);
        var nudgedOrigin = ConsoleRailBounds.FromSize(212, 162, 800, 600);

        // 1. Move commit sends final dropped position and resets cleanly.
        session.BeginMove(0x101, nudgedOrigin, cursorX: 400, cursorY: 180, desktopW: 2560, desktopH: 1600,
            guestNudgedBeforeTakeover: true, cancelBounds: preNudge);
        Assert.IsTrue(session.IsMoving(0x101));
        Assert.IsTrue(session.UpdateCursor(700, 380, out var moved));
        Assert.AreEqual(ConsoleRailBounds.FromSize(512, 362, 800, 600), moved);
        Assert.IsTrue(session.TryCompleteCommit(out uint wid, out var mode, out var finalRect, out bool needsSend));
        Assert.AreEqual((0x101u, ConsoleRailMoveSizeMode.Move, moved, true), (wid, mode, finalRect, needsSend));
        Assert.IsFalse(session.IsActive);

        // 2. Move Escape cancel restores exact pre-nudge origin and requests guest restore.
        session.BeginMove(0x101, nudgedOrigin, cursorX: 400, cursorY: 180, desktopW: 2560, desktopH: 1600,
            guestNudgedBeforeTakeover: true, cancelBounds: preNudge);
        session.UpdateCursor(900, 500, out _);
        Assert.IsTrue(session.TryCancel(out wid, out mode, out var restored, out bool needsRestore));
        Assert.AreEqual((0x101u, ConsoleRailMoveSizeMode.Move, preNudge, true), (wid, mode, restored, needsRestore));

        // 3. Halo resize zero-delta click emits NO MoveWindow.
        session.BeginResize(0x202, ConsoleRailMoveSizeMode.Right, preNudge, cursorX: 1002, cursorY: 400,
            learnedMinWidth: 0, learnedMinHeight: 0, desktopW: 2560, desktopH: 1600, guestNudgedBeforeTakeover: false);
        Assert.IsFalse(session.TryTakePauseSettleTarget(out _));
        Assert.IsTrue(session.TryCompleteCommit(out wid, out mode, out finalRect, out needsSend));
        Assert.IsFalse(needsSend);

        // 4. Halo resize pause-settle commits once mid-drag; releasing without further motion skips duplicate send.
        session.BeginResize(0x202, ConsoleRailMoveSizeMode.BottomRight, preNudge, cursorX: 1002, cursorY: 752,
            learnedMinWidth: 320, learnedMinHeight: 470, desktopW: 2560, desktopH: 1600, guestNudgedBeforeTakeover: false);
        Assert.IsTrue(session.UpdateCursor(1202, 952, out var resized));
        Assert.AreEqual(ConsoleRailBounds.FromSize(200, 150, 1000, 800), resized);
        Assert.IsTrue(session.TryTakePauseSettleTarget(out var settledTarget));
        Assert.AreEqual(resized, settledTarget);
        Assert.IsFalse(session.TryTakePauseSettleTarget(out _), "Unchanged target must not emit duplicate pause-settle.");
        Assert.IsTrue(session.TryCompleteCommit(out wid, out mode, out finalRect, out needsSend));
        Assert.AreEqual(resized, finalRect);
        Assert.IsFalse(needsSend, "Final release matching already-settled rect must not send redundant MoveWindow.");

        // 5. Halo resize Escape AFTER a pause-settle restores origin via MoveWindow; BEFORE pause-settle sends nothing.
        session.BeginResize(0x202, ConsoleRailMoveSizeMode.Right, preNudge, cursorX: 1002, cursorY: 400,
            learnedMinWidth: 0, learnedMinHeight: 0, desktopW: 2560, desktopH: 1600, guestNudgedBeforeTakeover: false);
        session.UpdateCursor(1302, 400, out _);
        Assert.IsTrue(session.TryCancel(out _, out _, out restored, out needsRestore));
        Assert.AreEqual(preNudge, restored);
        Assert.IsFalse(needsRestore, "Canceling a halo resize before any guest commit must send zero orders.");

        session.BeginResize(0x202, ConsoleRailMoveSizeMode.Right, preNudge, cursorX: 1002, cursorY: 400,
            learnedMinWidth: 0, learnedMinHeight: 0, desktopW: 2560, desktopH: 1600, guestNudgedBeforeTakeover: false);
        session.UpdateCursor(1302, 400, out _);
        Assert.IsTrue(session.TryTakePauseSettleTarget(out _));
        Assert.IsTrue(session.TryCancel(out _, out _, out restored, out needsRestore));
        Assert.AreEqual(preNudge, restored);
        Assert.IsTrue(needsRestore, "Canceling after a pause-settle commit must restore original bounds in guest.");
    }

    [TestMethod]
    public void RailGeometryGuardSuppressesStaleBounceCalibratesInsetAndLearnsMinSize()
    {
        var guard = new ConsoleRailGeometryGuard();
        var target = ConsoleRailBounds.FromSize(520, 340, 1200, 800);
        var wire = new ConsoleRailBounds(511, 340, 1729, 1149);

        // 1. Stale pre-drag WindowUpdate must stay guarded without clearing.
        guard.Begin(target, wire, expectResize: false, nowTick: 1000);
        Assert.IsTrue(guard.IsHoldingPosition(1010));
        Assert.IsFalse(guard.IsHoldingSize(1010));
        Assert.IsFalse(guard.OnGuestBounds(ConsoleRailBounds.FromSize(120, 90, 1200, 800), 1015, out var inset, out _, out _));
        Assert.IsNull(inset);
        Assert.IsTrue(guard.IsHoldingPosition(1020));

        // 2. Matching guest echo settles immediately and self-calibrates DWM inset (9,0,9,9).
        Assert.IsTrue(guard.OnGuestBounds(target, 1030, out inset, out var minW, out var minH));
        Assert.AreEqual(new ConsoleRailFrameInset(9, 0, 9, 9), inset);
        Assert.IsNull(minW);
        Assert.IsNull(minH);
        Assert.IsFalse(guard.IsHoldingPosition(1031));

        // 3. Guest WM_GETMINMAXINFO clamp (e.g. Calculator 321x473) settles and teaches MinWidth/MinHeight.
        var shrinkTarget = ConsoleRailBounds.FromSize(300, 200, 200, 220);
        var shrinkWire = new ConsoleRailBounds(291, 200, 509, 429);
        guard.Begin(shrinkTarget, shrinkWire, expectResize: true, nowTick: 2000);
        Assert.IsTrue(guard.IsHoldingSize(2010));
        Assert.IsTrue(guard.OnGuestBounds(ConsoleRailBounds.FromSize(300, 200, 321, 473), 2035, out inset, out minW, out minH));
        Assert.IsNull(inset);
        Assert.AreEqual(321, minW);
        Assert.AreEqual(473, minH);
        Assert.IsFalse(guard.IsActive(2036));

        // 4. Safety expiry clears guard if guest rejects MoveWindow silently.
        guard.Begin(target, wire, expectResize: true, nowTick: 5000, guardMs: 700);
        Assert.IsTrue(guard.IsActive(5699));
        Assert.IsFalse(guard.IsActive(5700));
    }

    [System.Runtime.InteropServices.DllImport("imm32.dll", ExactSpelling = true)]
    private static extern nint ImmGetContext(nint hWnd);

    [System.Runtime.InteropServices.DllImport("imm32.dll", ExactSpelling = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint hWnd, nint hIMC);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint ex, string cls, string name, uint st, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    private sealed class Connector : IConsoleHostExtensionConnector
    {
        public string BackendId => "External";
        public event Action<Guid>? SnapshotChanged { add { } remove { } }
        public ConsoleExtensionSnapshot Inspect(Guid vmId)
        {
            var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
            return new(2, ready, ready, ready, ready, ConsoleTransportKind.GpuShared, 4,
                ConsoleCapabilities.Video, ConsoleCapabilities.Video, new(true, false, 1),
                [], null, "EXT-123");
        }
        public IReadOnlyList<ConsoleDisplayMode> GetModes(Guid vmId) => [];
        public IConsoleConnection Connect(ConsoleConnectionOptions options) => throw new NotSupportedException();
    }
}
