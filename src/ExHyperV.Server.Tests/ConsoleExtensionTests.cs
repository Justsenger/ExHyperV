using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using ExHyperV.ConsoleIpc;
using ExHyperV.ConsoleIpc.Tests;
using ExHyperV.Server.Hosting;
using ExHyperV.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Server.Tests;

public sealed partial class ConsoleFanoutTests
{
    private sealed class ExtensionConsole : FakeConsole, IConsoleCursorStateSource, IConsoleDisplayModes, IConsoleGpuSource
    {
        internal readonly List<GpuPath> Paths = [];
        internal readonly ConsoleDisplayMode Mode = new("desktop-1", 320, 240, 60000, 1001);
        internal string? Applied;
        public ConsoleCursorState? CursorState => null;
        public event Action<ConsoleCursorState>? CursorStateChanged;
        internal void Position() => CursorStateChanged?.Invoke(new(17, 23, true, false, ConsoleCoordinateSpace.DesktopPixels, 2));
        public IReadOnlyList<ConsoleDisplayMode> GetModes() => [Mode];
        public ConsoleDisplayModeResult SetMode(string id)
        {
            Applied = id;
            return new(id == Mode.Id, Mode);
        }
        internal bool FrameBeforeSubscription;
        public IConsoleGpuDelivery OpenDelivery()
        {
            var path = new GpuPath();
            if (FrameBeforeSubscription) path.Publish();
            Paths.Add(path);
            return path;
        }
    }

    private sealed class GpuPath : IConsoleGpuDelivery
    {
        internal int CpuRequests;
        public event Action? Available;
        private int ready;
        public void Publish() { Interlocked.Exchange(ref ready, 1); Available?.Invoke(); }
        public ConsoleGpuFrame? TakeLatest() => Interlocked.Exchange(ref ready, 0) != 0
            ? new(-1, 7, 0, 5, 320, 240, new SafeFileHandle(0, false), 0, 1) : null;
        public ulong RequestCpu() { CpuRequests++; return 8; }
        public void Dispose() { }
    }

    private sealed class Provider(ExtensionConsole console) : IConsoleExtensionProvider
    {
        public string BackendId => "External";
        internal readonly CancellationTokenSource Permission = new();
        internal ulong Version = 1;
        internal ConsoleExtensionStateCode Transport = ConsoleExtensionStateCode.Ready;
        internal string? ViewerContext;
        public ExtensionAccess Inspect(Guid vm, SocketAuthorization viewer)
        {
            var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
            var caps = ConsoleCapabilities.Video | ConsoleCapabilities.Input | ConsoleCapabilities.DisplayResize;
            return new(new(Version, ready, ready, ready, new((int)Transport), ConsoleTransportKind.GpuShared, 7, caps, caps,
                new(true, false, 0), [ConsoleExtensionActionId.MaintainHost], "private provider text", "EXT-700"), [console.Mode],
                "guest-session-1", "web-distribution", Permission.Token);
        }
        public IConsoleConnection Connect(ConsoleConnectionOptions options, ExtensionAccess access)
        {
            ViewerContext = options.ViewerContextId;
            return console.Create(options, BackendId);
        }
    }

    [TestMethod]
    public async Task ExtensionReportsModesCursorAndRevokesStaleVersions()
    {
        var fake = new ExtensionConsole();
        var provider = new Provider(fake);
        await using var host = await SocketHost.Start(configure: s => { s.AddSingleton<IConsoleExtensionProvider>(provider); s.AddSingleton<IConsoleSessionFactory>(fake); }, root: Root);
        var login = await Login(host);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", login.Token);
        provider.Transport = ConsoleExtensionStateCode.Unverified;
        var pending = await host.Http.GetFromJsonAsync<JsonElement>($"vms/{vm}/console/backends");
        var pendingEntry = pending.GetProperty("backends")[2];
        Assert.AreEqual(0, pendingEntry.GetProperty("rights").GetArrayLength());
        Assert.AreEqual(1, pendingEntry.GetProperty("extension").GetProperty("transport").GetProperty("rawCode").GetInt32());
        provider.Transport = ConsoleExtensionStateCode.Ready;
        string stale = await Ticket(host, login, "External", "Watch");
        provider.Version++;
        await host.Reject($"v2/console/{vm}?backend=External&ticket={stale}", HttpStatusCode.Forbidden);
        var json = await host.Http.GetFromJsonAsync<JsonElement>($"vms/{vm}/console/backends");
        var ext = json.GetProperty("backends")[2];
        Assert.AreEqual(60000, ext.GetProperty("modes")[0].GetProperty("refreshNumerator").GetInt32());
        Assert.AreEqual(0, ext.GetProperty("extension").GetProperty("availableActions").GetArrayLength());
        Assert.IsFalse(json.ToString().Contains("private provider text"));
        using var ws = await Connect(host, login, "External", "bgra", "Watch", "Control", "DisplayMode");
        var caps = await ws.Json("capabilities");
        Assert.AreEqual("desktop-1", caps.GetProperty("modes")[0].GetProperty("id").GetString());
        var control = await ws.Json("control");
        long generation = control.GetProperty("generation").GetInt64();
        Assert.AreEqual("display", provider.ViewerContext);
        await ws.Send(new { type = "setMode", id = fake.Mode.Id, generation, inputSequence = 1 });
        Assert.IsTrue((await ws.Json("displayMode")).GetProperty("result").GetProperty("accepted").GetBoolean());
        fake.Position();
        var cursor = (await ws.Json("cursorState")).GetProperty("state");
        Assert.IsFalse(cursor.GetProperty("composited").GetBoolean());
        Assert.AreEqual(23, cursor.GetProperty("y").GetInt32());
        provider.Permission.Cancel();
        await WaitUntil(() => fake.Disposals == 1);
        Assert.AreEqual(0, fake.LiveFrames);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task DedicatedTerminationDropsPoppedFrameAndFlushesDisconnected(bool controlRevoked)
    {
        using var ipc = new ConsoleIpcTestPeer(false);
        using var client = new ConsoleIpcClient(ipc, 2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var options = new ConsoleConnectionOptions { VmId = vm, HostCursor = true };
        var grant = new SocketAuthorization(null, "root", vm, "console", "External", ConsoleRights.Watch | ConsoleRights.AudioOutput, 1, null, null);
        await using var connection = client.Session(options, client.Inspect(vm, grant.Subject, wait: true));
        var source = new ConsoleSource(connection, new());
        var cursorQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cursorBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<ConsoleDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminal = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        int binaryWrites = 0;
        using var webSocket = new WaitingSocket();
        using var active = new ActiveSocket(timeout.Cancel);
        var peer = new SocketPeer(webSocket, timeout, active, async (data, type, token) =>
        {
            if (type == WebSocketMessageType.Binary)
            {
                Interlocked.Increment(ref binaryWrites);
                return;
            }
            using var json = JsonDocument.Parse(data);
            var msg = json.RootElement;
            if (msg.GetProperty("type").GetString() == "cursor")
            {
                cursorBlocked.TrySetResult();
                await resume.Task.WaitAsync(token);
            }
            if (msg.TryGetProperty("state", out var state) && state.GetString() == "Disconnected")
                terminal.TrySetResult(msg.GetProperty("errorCode").GetUInt32());
        });
        var viewer = new ConsoleSocket(peer, source, new(options, "External", "bgra"), grant);
        viewer.Attach();
        var group = source.Subscribe(viewer, "bgra");
        connection.Video!.CursorChanged += _ => cursorQueued.TrySetResult();
        connection.Disconnected += info => disconnected.TrySetResult(info);
        source.Start();

        var survivorConsole = new FakeConsole();
        var survivorSource = new ConsoleSource(survivorConsole, new());
        using var survivorSocket = new WaitingSocket();
        using var survivorStop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var survivorActive = new ActiveSocket(survivorStop.Cancel);
        var survivorPeer = new SocketPeer(survivorSocket, survivorStop, survivorActive, (_, _, _) => ValueTask.CompletedTask);
        var survivor = new ConsoleSocket(survivorPeer, survivorSource, new(options, "RdpBasic", "bgra"), grant);
        survivor.Attach();
        survivorSource.Start();
        var keepReceiving = survivor.Run();
        Task? run = null;
        try
        {
            survivorConsole.Emit(1);
            await WaitUntil(() => survivorActive.DeliveredFrames == 1);
            await ipc.Started.Task.WaitAsync(timeout.Token);
            await ipc.Push(IpcMessage.AudioAvailability, w => { w.Write(false); w.Write(true); });
            await ipc.Push(IpcMessage.AudioOutput, w =>
            {
                w.Write(48000); w.Write(1); w.Write((int)ConsoleAudioSampleFormat.Signed16LittleEndian);
                w.Write(1L); w.Write(0L); w.Write(2); w.Write((ushort)0);
            });
            await ipc.Push(IpcMessage.CursorShape, w => w.Write(false));
            await cursorQueued.Task.WaitAsync(timeout.Token);
            using var frame = new ConsoleFrame(1, 1, 4, new byte[4], 1);
            using var packet = ConsoleWire.Regions(frame, true);
            viewer.Offer(group, packet, 1, standalone: true, h264: false);
            run = viewer.Run();
            await cursorBlocked.Task.WaitAsync(timeout.Token);

            if (controlRevoked)
                await ipc.Push(IpcMessage.ControlChanged, w => { w.Write(false); w.Write(false); w.Write(6UL); });
            else
                await ipc.Push(IpcMessage.SessionDisconnected, w => { w.Write(77u); w.Text(null); });
            var info = await disconnected.Task.WaitAsync(timeout.Token);
            Assert.AreEqual(controlRevoked ? IpcFailure.Denied : 77u, info.ErrorCode);
            resume.SetResult();
            Assert.AreEqual(info.ErrorCode, await terminal.Task.WaitAsync(timeout.Token));
            await run.WaitAsync(timeout.Token);
            Assert.AreEqual(0L, active.DeliveredFrames);
            Assert.AreEqual(0, binaryWrites);

            survivorConsole.Emit(2);
            await WaitUntil(() => survivorActive.DeliveredFrames == 2);
        }
        finally
        {
            resume.TrySetResult();
            webSocket.Abort();
            survivorSocket.Abort();
            try { await Task.WhenAll(run ?? Task.CompletedTask, keepReceiving).WaitAsync(TimeSpan.FromSeconds(5)); }
            finally
            {
                await viewer.Detach();
                await survivor.Detach();
                source.Close();
                survivorSource.Close();
            }
        }
    }

    private sealed class WaitingSocket : WebSocket
    {
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => closed.Task.IsCompleted ? WebSocketState.Closed : WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() => closed.TrySetResult();
        public override void Dispose() => Abort();
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken token) => CloseOutputAsync(status, description, token);
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken token)
        {
            Abort();
            return Task.CompletedTask;
        }
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
        {
            await closed.Task.WaitAsync(token);
            return new(0, WebSocketMessageType.Close, true);
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class SplitIpcProvider(ConsoleIpcServerProvider owner, ConsoleIpcServerProvider spectator) : IConsoleExtensionProvider
    {
        internal string? SpectatorSubject;
        public string BackendId => "External";
        public ExtensionAccess Inspect(Guid vm, SocketAuthorization viewer) =>
            (viewer.Subject == SpectatorSubject ? spectator : owner).Inspect(vm, viewer);
        public IConsoleConnection Connect(ConsoleConnectionOptions options, ExtensionAccess access) =>
            (access.Ipc!.Subject == SpectatorSubject ? spectator : owner).Connect(options, access);
    }

    [TestMethod]
    public async Task ReadOnlyUpstreamConnectionCannotRelinquishAnotherConnectionsHolder()
    {
        using var holderPeer = new ConsoleIpcTestPeer(false);
        using var watcherPeer = new ConsoleIpcTestPeer(false) { Control = new(true, false, 5) };
        using var holderProvider = new ConsoleIpcServerProvider(holderPeer);
        using var watcherProvider = new ConsoleIpcServerProvider(watcherPeer);
        var provider = new SplitIpcProvider(holderProvider, watcherProvider);
        await using var host = await SocketHost.Start(configure: services =>
        {
            services.AddSingleton<IConsoleExtensionProvider>(provider);
            services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
        }, root: Root);
        var owner = await Login(host);
        var watcher = await Login(host);
        provider.SpectatorSubject = watcher.SessionId.ToString("N");
        using var a = await Connect(host, owner, "External", "bgra", "Watch", "Control");
        JsonElement control;
        do { control = await a.Json("control"); } while (!control.GetProperty("hasControl").GetBoolean());
        long generation = control.GetProperty("generation").GetInt64();
        await a.Send(new { type = "key", generation, inputSequence = 1, scanCode = 30, down = true });
        Assert.AreEqual((ushort)30, await ReadKey(true));

        string ticket = await Ticket(host, watcher, "External", "Watch");
        using var b = await host.Connect($"v2/console/{vm}?backend=External&hostCursor=true&frameEncoding=bgra&ticket={ticket}");
        do { control = await b.Json("state"); } while (control.GetProperty("state").GetString() != "Connected");
        control = await b.Json("control");
        Assert.IsFalse(control.GetProperty("hasControl").GetBoolean());
        Assert.AreEqual(generation, control.GetProperty("generation").GetInt64());

        await a.Send(new { type = "key", generation, inputSequence = 2, scanCode = 31, down = true });
        Assert.AreEqual((ushort)31, await ReadKey(true));
        await a.Close();
        CollectionAssert.AreEquivalent(new ushort[] { 30, 31 }, new[] { await ReadKey(false), await ReadKey(false) });
        await b.Close();

        async Task<ushort> ReadKey(bool down)
        {
            using var key = await holderPeer.Receive(IpcMessage.InputKey).WaitAsync(a.Timeout);
            Assert.AreEqual(5UL, key.ReadUInt64());
            _ = key.ReadUInt64();
            ushort scan = key.ReadUInt16();
            Assert.IsFalse(key.Flag());
            Assert.AreEqual(down, key.Flag());
            return scan;
        }
    }

    [TestMethod]
    [DataRow(false, "notified")]
    [DataRow(true, "notified")]
    [DataRow(true, "before-subscription")]
    [DataRow(true, "silent")]
    public async Task UnopenableGpuSurfaceFallsBackOnlyForItsEncoder(bool service, string firstFrame)
    {
        if (!ConsoleH264Encoder.HardwareAvailable) Assert.Inconclusive("Hardware H.264 encoding is unavailable.");
        var fake = new ExtensionConsole { FrameBeforeSubscription = firstFrame == "before-subscription" };
        var provider = new Provider(fake);
        var independent = (GpuPath)fake.OpenDelivery();
        fake.Capture = () => fake.DesktopFrame(320, 240, 1280, new byte[320 * 240 * 4], 6, 5, new(8, 2, 4, 2), false);
        await using var host = await SocketHost.Start(service ? ["--service"] : [], s => { s.AddSingleton<IConsoleExtensionProvider>(provider); s.AddSingleton<IConsoleSessionFactory>(fake); }, Root);
        var login = await Login(host);
        using var ws = await Connect(host, login, "External", "h264", "Watch", "Control");
        var holder = await ws.Json("control");
        Assert.IsTrue(holder.GetProperty("hasControl").GetBoolean());
        Assert.AreEqual(2, fake.Paths.Count);
        if (firstFrame == "notified") fake.Paths[1].Publish();
        var path = await ws.Json("transport");
        Assert.AreEqual("CpuShared", path.GetProperty("transportKind").GetString());
        Assert.AreEqual(8, path.GetProperty("surfaceEpoch").GetInt32());
        byte[] video = await ws.Binary();
        Assert.AreEqual(1, video[3] & 1);
        Assert.AreEqual(1, fake.Paths[1].CpuRequests);
        Assert.AreEqual(0, independent.CpuRequests);
        Assert.AreEqual(1, fake.Created);
        await ws.Send(new { type = "key", generation = holder.GetProperty("generation").GetInt64(), inputSequence = 1, scanCode = 18, down = true });
        await ws.Send(new { type = "ping" }); await Message(ws, "pong");
        CollectionAssert.Contains(fake.Inputs, "key 18 False True");
        await ws.Close();
        Assert.AreEqual(0, fake.LiveFrames);
    }

    [TestMethod]
    public async Task LateH264ViewerReceivesParameterSetsAndIdrFromSameGroupBeforeDeltas()
    {
        var fake = new FakeConsole();
        byte[] pixels = new byte[128 * 128 * 4];
        long sequence = 1;
        fake.Capture = () => fake.DesktopFrame(128, 128, 512, pixels, sequence, sequence - 1, new(0, 0, 8, 8), false);
        await using var host = await SocketHost.Start(configure: s => s.AddSingleton<IConsoleSessionFactory>(fake), root: Root);
        var a = await Login(host); var b = await Login(host);
        using var first = await Connect(host, a, "RdpBasic", "h264", "Watch");
        await first.Json("control");
        using (var frame = fake.Capture()) fake.Publish(frame);
        Assert.AreEqual(3, (await first.Binary())[2]);
        sequence++;
        using var late = await Connect(host, b, "RdpBasic", "h264", "Watch");
        var idr = await late.Binary();
        Assert.AreEqual(3, idr[2]); Assert.AreEqual(1, idr[3] & 1);
        HashSet<int> nals = [];
        for (int i = 34; i + 3 < idr.Length; i++)
            if (idr[i] == 0 && idr[i + 1] == 0 && idr[i + 2] == 1) nals.Add(idr[i + 3] & 31);
        Assert.IsTrue(nals.IsSupersetOf([5, 7, 8]));
        Assert.AreEqual(1, fake.FrameListeners);
        byte[] same;
        do { same = await first.Binary(); } while (same[2] != 3);
        CollectionAssert.AreEqual(idr, same);
        var auth = host.App.Services.GetRequiredService<Authentication>();
        var subscription = auth.Subscribers(b.SessionId).Single();
        Assert.IsTrue(await auth.RevokeAsync(b.SessionId));
        long delivered = subscription.DeliveredFrames;
        var idle = await first.Binary();
        Assert.AreEqual(1, idle[2]); Assert.AreEqual(1, idle[3]);
        Assert.AreEqual(delivered, subscription.DeliveredFrames);
        await first.Close();
        Assert.AreEqual(0, fake.LiveFrames);
    }

    [TestMethod]
    public async Task SlowH264ViewerRecoversWithIdrAfterMissingDependencies()
    {
        var fake = new FakeConsole();
        var writer = new DelayedTransport();
        byte[] pixels = new byte[128 * 128 * 4];
        long seq = 1;
        fake.Capture = () => fake.DesktopFrame(128, 128, 512, pixels, seq, seq - 1, new(0, 0, 4, 4), false);
        await using var host = await SocketHost.Start(configure: s =>
        { s.AddSingleton<IConsoleSessionFactory>(fake); s.AddSingleton<ConsoleTransport>(writer); }, root: Root);
        var a = await Login(host); var b = await Login(host);
        using var fast = await Connect(host, a, "RdpBasic", "h264", "Watch");
        await fast.Json("control");
        writer.Delay = b.SessionId;
        using var slow = await Connect(host, b, "RdpBasic", "h264", "Watch");
        await writer.Blocked.Task.WaitAsync(fast.Timeout);
        await fast.Binary();
        for (seq = 2; seq <= 4; seq++)
        {
            using (var frame = fake.Capture()) fake.Publish(frame);
            byte[] received;
            do { received = await fast.Binary(); } while (received[2] != 3);
            Assert.AreEqual(seq, BinaryPrimitives.ReadInt64LittleEndian(received.AsSpan(6)));
        }
        writer.Delay = null;
        writer.Resume.SetResult();
        byte[] first = await slow.Binary(), recovered = await slow.Binary();
        Assert.AreEqual(1, first[3] & 1);
        Assert.AreEqual(4L, BinaryPrimitives.ReadInt64LittleEndian(recovered.AsSpan(6)));
        Assert.AreEqual(1, recovered[3] & 1);
        Assert.AreEqual(1, fake.FrameListeners);
        await fast.Close(); await slow.Close();
        Assert.AreEqual(0, fake.LiveFrames);
    }

    [TestMethod]
    public void WarmLosslessEncodersKeepPerPacketManagedAllocationBelowLohThreshold()
    {
        const int width = 1920, height = 1080;
        using var frame = new ConsoleFrame(width, height, width * 4, new byte[width * height * 4], 1);
        foreach (string encoding in new[] { "bgra", "deflate", "png", "regions" })
        {
            ConsolePacket Build() => encoding == "regions" ? ConsoleWire.Regions(frame, true)
                : ConsoleWire.Video(frame, encoding, 0, 0, 0);
            using (Build()) { }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4; i++)
            {
                using var packet = Build();
                Assert.AreEqual(packet.Length, (long)packet.Data.Length);
            }
            long perPacket = (GC.GetAllocatedBytesForCurrentThread() - before) / 4;
            Assert.IsLessThan(85_000L, perPacket, encoding + " " + perPacket);
        }
    }

    [TestMethod]
    public async Task LoginFrameHandlesAreIsolatedAndRevocationReleasesRetainedPixels()
    {
        await using var host = await SocketHost.Start(root: Root);
        var auth = host.App.Services.GetRequiredService<Authentication>();
        var login = await Login(host); var other = await Login(host);
        var resources = host.App.Services.GetRequiredService<LoginResources>().For(auth.Principal(login.SessionId));
        var fake = new FakeConsole();
        Guid frame = resources.Objects.Add(fake.CaptureFrame());
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", login.Token);
        Assert.AreEqual(HttpStatusCode.OK, (await host.Http.GetAsync("binaries/" + frame)).StatusCode);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", other.Token);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await host.Http.GetAsync("binaries/" + frame)).StatusCode);
        var list = await host.Http.GetFromJsonAsync<JsonElement>("objects");
        Assert.AreEqual(0, list.GetProperty("objects").GetArrayLength());
        Assert.IsTrue(await auth.RevokeAsync(login.SessionId));
        Assert.AreEqual(0, fake.LiveFrames);
    }

    [TestMethod]
    public void RegionPacketRestoresOverlappingMovesBeforeTwoDirtyUpdates()
    {
        ConsoleFrameRegion[] dirty = [new(0, 0, 1, 1), new(4, 0, 1, 1)];
        ConsoleFrameMove[] moves = [new(2, 0, new(1, 0, 2, 1)), new(1, 0, new(3, 0, 1, 1))];
        byte[] original = [1, 2, 3, 4, 5], expected = [9, 3, 4, 2, 8];
        using var frame = new ConsoleFrame(5, 1, 20, expected.SelectMany(b => new byte[] { b, b, b, 255 }).ToArray(),
            11, 10, ConsoleFrameUpdateKind.Delta, dirty, moves);
        using var packet = ConsoleWire.Regions(frame, false);
        var p = packet.Data.ToArray();
        Assert.AreEqual(p.Length, BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(6)));
        int meta = 40, data = BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(34));
        int U16(int i) => BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(i));
        byte[] reconstructed = original.ToArray();
        for (int i = 0; i < U16(32); i++)
        {
            int offset = meta + U16(30) * 8 + i * 12;
            original.AsSpan(U16(offset), U16(offset + 8)).CopyTo(reconstructed.AsSpan(U16(offset + 4)));
        }
        for (int i = 0; i < U16(30); i++, meta += 8)
            for (int x = 0; x < U16(meta + 4); x++, data += 4) reconstructed[U16(meta) + x] = p[data];
        Assert.AreEqual(data, p.Length);
        CollectionAssert.AreEqual(expected, reconstructed);
    }
}
