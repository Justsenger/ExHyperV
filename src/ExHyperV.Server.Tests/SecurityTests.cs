using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using ExHyperV.ConsoleIpc;
using ExHyperV.Server.Api;
using ExHyperV.Server.Hosting;
using ExHyperV.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Http;

namespace ExHyperV.Server.Tests;

[TestClass]
public sealed class SecurityTests
{
    private static readonly string Root = new('X', 32);
    private string directory = null!;
    [TestInitialize] public void Setup() => directory = TestStorage.CreatePath();
    [TestCleanup] public void Cleanup() => TestStorage.Delete(directory);

    private Authentication Create(Clock clock, params string[] args) =>
        new(LaunchOptions.Parse(["--state-dir", directory, ..args]), null, clock);

    [TestMethod]
    public void LaunchValidationRejectsAmbiguousUrlsAndOrigins()
    {
        Assert.AreEqual(5191, LaunchOptions.Parse([]).Url.Port);
        foreach (var url in new[] { "ftp://127.0.0.1", "http://dns.test:51", "http://127.0.0.1:0", "http://localhost/path" })
            Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--url", url]), url);
        foreach (var origin in new[] { "null", "*", "https://good.test/", "https://good.test/a/..", "https://@good.test",
            "https://good.test?", "https://good.test#", "https://good.test, ", "https://good.test:bad", "https://good.test\\a" })
            Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--cors-origins", origin]), origin);
        Assert.AreEqual(2, LaunchOptions.Parse(["--cors-origins", "https://one.test, http://[::1]:51"]).Origins.Count);
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--url"]));
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--toolsets", "unknown"]));
        Assert.AreEqual(Command.ClearPassword, LaunchOptions.Parse(["--set-password", "--clear-password"]).Command);
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--clear-password", "--password", "pwd"]));
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--unknown"]));
    }

    [TestMethod]
    public void RemoteListenersRequireAValidRootOrPersistedPassword()
    {
        foreach (string url in new[] { "http://0.0.0.0:5191", "http://[::]:5191", "http://192.0.2.1:5191" })
            Assert.Throws<ArgumentException>(() => Create(new(), "--url", url));
        var options = LaunchOptions.Parse(["--state-dir", directory, "--url", "http://[::]:5191"]);
        foreach (string token in new[] { "short", new string('a', 513), Root + " " })
            Assert.Throws<ArgumentException>(() => new Authentication(options, token, TimeProvider.System));
        var auth = new Authentication(options, Root, TimeProvider.System);
        Assert.IsTrue(auth.Authenticate(Root, out var id));
        Assert.IsNull(id);
        Assert.IsFalse(auth.Authenticate(new string('x', 32), out _));
    }

    [TestMethod]
    public void PasswordUsesRandomSaltAndFailsClosedOnCorruptState()
    {
        var store = new PasswordStore(directory);
        const string password = "persistent secret";
        store.Save(PasswordHash.Create(password));
        byte[] salt = store.Load()!.Salt;
        store.Save(PasswordHash.Create(password));
        Assert.IsFalse(salt.SequenceEqual(store.Load()!.Salt));
        string path = Path.Combine(directory, "auth.json");
        Assert.IsFalse(File.ReadAllText(path).Contains(password));
        var restarted = Create(new Clock(), "--url", "http://0.0.0.0:5191");
        var login = restarted.Login(new(password, null, "client"), "local");
        Assert.IsTrue(restarted.Authenticate(login.Token, out _));
        File.WriteAllText(path, "{}");
        Assert.Throws<InvalidDataException>(() => Create(new()));
        store.Clear();
        Assert.IsFalse(Create(new()).Required);
    }

    [TestMethod]
    public async Task TicketsExpireAtThirtySecondsAndRevokeWithTheSession()
    {
        var clock = new Clock();
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, clock);
        var login = auth.Login(new(null, Root, "client"), "local");
        var ticket = auth.IssueTicket(login.SessionId);
        Assert.AreEqual(clock.GetUtcNow().AddSeconds(30), ticket.ExpiresAt);
        Assert.IsNotNull(auth.ConsumeTicket(ticket.Ticket));
        Assert.IsNull(auth.ConsumeTicket(ticket.Ticket));
        ticket = auth.IssueTicket(login.SessionId);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.IsNull(auth.ConsumeTicket(ticket.Ticket));
        ticket = auth.IssueTicket(login.SessionId);
        Assert.IsTrue(await auth.RevokeAsync(login.SessionId));
        Assert.IsNull(auth.ConsumeTicket(ticket.Ticket));
        Assert.IsFalse(auth.Authenticate(login.Token, out _));
        login = auth.Login(new(null, Root, "client"), "local");
        clock.Advance(TimeSpan.FromHours(24));
        Assert.IsFalse(auth.Authenticate(login.Token, out _));
        Assert.IsEmpty(auth.List());
    }

    [TestMethod]
    public async Task RemoteIpAndHostValidationPrecedeAnonymousAccess()
    {
        async Task<int> Check(string url, string host, string remote, string? token = null)
        {
            var options = LaunchOptions.Parse(["--url", url, "--state-dir", directory]);
            var auth = new Authentication(options, token, TimeProvider.System);
            var context = new DefaultHttpContext();
            context.Request.Host = new(host);
            context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            await HttpAccess.Invoke(context, _ => Task.CompletedTask, options, auth);
            Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
            return context.Response.StatusCode;
        }
        Assert.AreEqual(200, await Check("http://localhost:5191", "localhost", "::ffff:127.0.0.1"));
        Assert.AreEqual(403, await Check("http://localhost:5191", "localhost", "192.0.2.2"));
        Assert.AreEqual(403, await Check("http://localhost:5191", "dns.test", "::1"));
        Assert.AreEqual(403, await Check("http://192.0.2.1:5191", "192.0.2.2", "192.0.2.3", Root));
        Assert.AreEqual(401, await Check("http://[::]:5191", "[::1]", "::1", Root));
        Assert.AreEqual(403, await Check("http://[::]:5191", "dns.test", "::1", Root));
    }

    [TestMethod]
    public void LockoutExpiresWithoutSleeping()
    {
        var clock = new Clock();
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, clock);
        for (int i = 0; i < 4; i++) Assert.Throws<InvalidCredentialException>(() => auth.Login(new("wrong", null, null), "local"));
        Assert.Throws<LoginLimitedException>(() => auth.Login(new("wrong", null, null), "local"));
        Assert.Throws<LoginLimitedException>(() => auth.Login(new(null, Root, null), "local"));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.IsNotNull(auth.Login(new(null, Root, null), "local"));
    }

    [TestMethod]
    public async Task CrossSiteFetchMetadataIsRejectedAndSecurityHeadersArePresent()
    {
        var options = LaunchOptions.Parse(["--url", "http://127.0.0.1:5191", "--state-dir", directory]);
        var auth = new Authentication(options, null, TimeProvider.System);

        var safeCtx = new DefaultHttpContext();
        safeCtx.Request.Path = "/api/v1/health";
        safeCtx.Request.Host = new("127.0.0.1:5191");
        safeCtx.Connection.RemoteIpAddress = IPAddress.Loopback;
        await HttpAccess.Invoke(safeCtx, _ => Task.CompletedTask, options, auth);
        Assert.AreEqual(200, safeCtx.Response.StatusCode);
        Assert.AreEqual("nosniff", safeCtx.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.AreEqual("DENY", safeCtx.Response.Headers["X-Frame-Options"].ToString());

        Assert.AreEqual("no-referrer", safeCtx.Response.Headers["Referrer-Policy"].ToString());
        Assert.AreEqual("default-src 'none'; frame-ancestors 'none'", safeCtx.Response.Headers["Content-Security-Policy"].ToString());

        foreach (string fetchSite in new[] { "cross-site", "same-site" })
        {
            var crossCtx = new DefaultHttpContext();
            crossCtx.Request.Host = new("127.0.0.1:5191");
            crossCtx.Connection.RemoteIpAddress = IPAddress.Loopback;
            crossCtx.Request.Headers["Sec-Fetch-Site"] = fetchSite;
            await HttpAccess.Invoke(crossCtx, _ => Task.CompletedTask, options, auth);
            Assert.AreEqual(403, crossCtx.Response.StatusCode, $"Expected 403 for Sec-Fetch-Site: {fetchSite}");
        }
    }

    [TestMethod]
    public void LoginSprayAcrossManyIpsCannotStarveLegitimateClientAndIpv6SharesSubnet()
    {
        var clock = new Clock();
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, clock);

        for (int i = 0; i < 1100; i++)
        {
            string attackerIp = $"{10 + (i / 65025)}.{(i / 255) % 255}.{i % 255}.1";
            Assert.Throws<InvalidCredentialException>(() => auth.Login(new("wrong", null, null), attackerIp));
        }

        var legitimate = auth.Login(new(null, Root, "admin"), "192.0.2.99");
        Assert.IsNotNull(legitimate);

        for (int i = 1; i <= 4; i++)
            Assert.Throws<InvalidCredentialException>(() => auth.Login(new("wrong", null, null), $"2001:db8:abcd:1234::{i:x}"));
        Assert.Throws<LoginLimitedException>(() => auth.Login(new("wrong", null, null), "2001:db8:abcd:1234::9999"));
    }

    [TestMethod]
    public async Task PasswordChangeRejectsAnonymousLoopbackAndRequiresCurrentSecret()
    {
        var anonUrl = TransportTests.Loopback();
        await using (var anonApp = Program.Build(LaunchOptions.Parse(["--url", anonUrl.ToString(), "--state-dir", directory]), null))
        {
            await anonApp.StartAsync();
            try
            {
                using var anonHttp = TransportTests.Client(anonUrl);
                using var anonRes = await anonHttp.PostAsJsonAsync("auth/password", new { password = "hijacked-password" });
                Assert.AreEqual(HttpStatusCode.Forbidden, anonRes.StatusCode);
            }
            finally { await anonApp.StopAsync(); }
        }

        var authUrl = TransportTests.Loopback();
        await using var authedApp = Program.Build(LaunchOptions.Parse(["--url", authUrl.ToString(), "--state-dir", directory]), Root);
        await authedApp.StartAsync();
        try
        {
            using var http = TransportTests.Client(authUrl);
            var loginJson = await TransportTests.Json(await http.PostAsJsonAsync("auth/login", new { token = Root, clientName = "test" }));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginJson.GetProperty("token").GetString());

            using var noVerifyRes = await http.PostAsJsonAsync("auth/password", new { password = "new-password-123" });
            Assert.AreEqual(HttpStatusCode.Unauthorized, noVerifyRes.StatusCode);

            using var badVerifyRes = await http.PostAsJsonAsync("auth/password", new { password = "new-password-123", currentPassword = "wrong" });
            Assert.AreEqual(HttpStatusCode.Unauthorized, badVerifyRes.StatusCode);

            using var rootVerifyRes = await http.PostAsJsonAsync("auth/password", new { password = "new-password-123", token = Root });
            Assert.AreEqual(HttpStatusCode.NoContent, rootVerifyRes.StatusCode);

            http.DefaultRequestHeaders.Authorization = null;
            var reloginJson = await TransportTests.Json(await http.PostAsJsonAsync("auth/login", new { password = "new-password-123", clientName = "test2" }));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reloginJson.GetProperty("token").GetString());

            using var curPwdVerifyRes = await http.PostAsJsonAsync("auth/password", new { password = "next-password-456", currentPassword = "new-password-123" });
            Assert.AreEqual(HttpStatusCode.NoContent, curPwdVerifyRes.StatusCode);
        }
        finally { await authedApp.StopAsync(); }
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task PasswordChangeCannotCommitAfterCallerIsRevokedOrExpires(bool expires)
    {
        const string original = "current password";
        var store = new PasswordStore(directory);
        store.Save(PasswordHash.Create(original));
        var clock = new Clock();
        var verified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, clock, (hash, supplied) =>
        {
            bool valid = hash.Verify(supplied);
            verified.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return valid;
        });
        var login = auth.Login(new(null, Root, "client"), "local");
        var caller = auth.Principal(login.SessionId);
        string path = Path.Combine(directory, "auth.json");
        byte[] saved = File.ReadAllBytes(path);
        var change = Task.Run(() => auth.ChangePasswordAsync(caller, new("replacement password", original), "local"));
        try
        {
            await verified.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (expires) clock.Advance(TimeSpan.FromHours(24));
            else Assert.IsTrue(await auth.RevokeAsync(login.SessionId));
        }
        finally { resume.Set(); }
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => change);
        CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task PasswordChangeRejectsStaleRootVersionBeforeSaving()
    {
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, new Clock());
        var caller = auth.Principal(null);
        await auth.SetPasswordAsync("current password");
        string path = Path.Combine(directory, "auth.json");
        byte[] saved = File.ReadAllBytes(path);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            auth.ChangePasswordAsync(caller, new("replacement password"), "local"));
        CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void UnclassifiedCatalogMembersFailClosedAcrossToolsets()
    {
        var catalog = new ExHyperV.Server.Api.ApiCatalog("""{"schemaVersion":1,"source":{"contentSha256":"test"},"types":[]}""");
        var policy = new ExHyperV.Server.Api.ApiPolicy(catalog, LaunchOptions.Parse([]));
        var unclassified = typeof(ExHyperV.Services.VmQueryService);
        Assert.IsFalse(policy.Visible(unclassified));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(unclassified));
    }

    [TestMethod]
    public void ApiCodecRejectsDeepRecursionOversizedCollectionsAndDisabledStructToolsets()
    {
        var catalog = new ExHyperV.Server.Api.ApiCatalog();
        var objects = new ExHyperV.Server.Api.ApiObjects();
        var coreOnlyPolicy = new ExHyperV.Server.Api.ApiPolicy(catalog, LaunchOptions.Parse(["--toolsets", "core"]));
        var codec = new ExHyperV.Server.Api.ApiCodec(catalog, objects, coreOnlyPolicy);

        string deepJson = string.Concat(Enumerable.Repeat("[", 30)) + "1" + string.Concat(Enumerable.Repeat("]", 30));
        using var deepDoc = JsonDocument.Parse(deepJson);
        Assert.Throws<ArgumentException>(() => codec.Decode(deepDoc.RootElement, typeof(object)));

        var hugeArray = JsonSerializer.SerializeToElement(Enumerable.Range(0, 5000).ToArray());
        Assert.Throws<ArgumentException>(() => codec.Decode(hugeArray, typeof(int[])));
        Assert.Throws<ArgumentException>(() => codec.Decode(hugeArray, typeof(List<int>)));

        var emptyObj = JsonSerializer.SerializeToElement(new { });
        Assert.Throws<UnauthorizedAccessException>(() => codec.Decode(emptyObj, typeof(ExHyperV.Services.ConsoleFrameRegion)));
    }

    [TestMethod]
    public async Task ConsoleDisabledClipboardRejectsOversizedTextFramesBeforeLoh()
    {
        var console = new FakeConsole();
        await using var host = await SocketHost.Start([], services =>
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IConsoleSessionFactory>(services, console));
        using var ws = await host.Connect("console/" + Guid.NewGuid() + "?backend=RdpEnhanced&clipboard=false");
        await ws.Json("capabilities");

        string oversized = "{\"type\":\"ping\",\"pad\":\"" + new string('A', 70000) + "\"}";
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(oversized);
        await ws.Socket.SendAsync(payload, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);

        byte[] buffer = new byte[4096];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        System.Net.WebSockets.WebSocketReceiveResult closeResult;
        do
        {
            closeResult = await ws.Socket.ReceiveAsync(buffer, cts.Token);
        } while (closeResult.MessageType != System.Net.WebSockets.WebSocketMessageType.Close);
        Assert.AreEqual(System.Net.WebSockets.WebSocketCloseStatus.MessageTooBig, ws.Socket.CloseStatus);
    }

    [TestMethod]
    public void ConsoleIpcCpuRingRejectsFileBackedSectionToPreventInPageCrash()
    {
        Directory.CreateDirectory(directory);
        string backingFile = Path.Combine(directory, "sparse-ring.bin");
        File.WriteAllBytes(backingFile, new byte[4096]);
        using var fileStream = new FileStream(backingFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        using var fileMapped = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
            fileStream, null, 4096, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);

        using var wrappedHandle = new Microsoft.Win32.SafeHandles.SafeFileHandle(fileMapped.SafeMemoryMappedFileHandle.DangerousGetHandle(), ownsHandle: false);
        Assert.Throws<ExHyperV.ConsoleIpc.IpcFailure>(() =>
            new ExHyperV.ConsoleIpc.ConsoleIpcCpuRing(wrappedHandle, epoch: 1, bytes: 4096, slots: 1, stride: 4096));
    }

    [TestMethod]
    public async Task ConsoleIpcWireAndSafeReasonRejectMalformedFramesBidiAndPunctuation()
    {
        byte[][] invalidFrames =
        [
            new byte[40], // wrong magic
            ExHyperV.ConsoleIpc.ConsoleIpcWire.Encode(ExHyperV.ConsoleIpc.IpcMessage.Hello, 1, 0, null).Also(b => b[4] = 2), // wrong major
            ExHyperV.ConsoleIpc.ConsoleIpcWire.Encode(ExHyperV.ConsoleIpc.IpcMessage.Hello, 1, 0, null).Also(b => b[12] = 39), // total < 40
            ExHyperV.ConsoleIpc.ConsoleIpcWire.Encode(ExHyperV.ConsoleIpc.IpcMessage.Hello, 1, 0, null).Also(b => b[32] = 1), // unknown required flags
        ];
        foreach (var frame in invalidFrames)
        {
            using var ms = new MemoryStream(frame);
            await Assert.ThrowsAsync<ExHyperV.ConsoleIpc.IpcFailure>(() =>
                ExHyperV.ConsoleIpc.ConsoleIpcWire.Read(ms, CancellationToken.None));
        }

        byte[] BuildText(string? s)
        {
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms, ExHyperV.ConsoleIpc.ConsoleIpcWire.Utf8, true);
            ExHyperV.ConsoleIpc.ConsoleIpcWire.Text(bw, s);
            return ms.ToArray();
        }

        Assert.IsNull(new ExHyperV.ConsoleIpc.IpcReader(BuildText("evil\u202Etxt")).SafeReason());
        Assert.IsNull(new ExHyperV.ConsoleIpc.IpcReader(BuildText("line1\nline2")).SafeReason());
        string? cleaned = new ExHyperV.ConsoleIpc.IpcReader(BuildText("状态A；状态B;状态C·详情")).SafeReason();
        Assert.AreEqual("状态A，状态B,状态C/详情", cleaned);
    }

    [TestMethod]
    public async Task LoginLimitsApplyBeforeJsonBinding()
    {
        await using var host = await SocketHost.Start(root: Root);
        string json = JsonSerializer.Serialize(new { token = Root });
        using var boundary = new StringContent(json.PadRight(4096), System.Text.Encoding.UTF8, "application/json");
        using var accepted = await host.Http.PostAsync("auth/login", boundary);
        Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode);
        foreach (bool chunked in new[] { false, true })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "auth/login")
                { Content = new StringContent(json.PadRight(4097), System.Text.Encoding.UTF8, "application/json") };
            request.Headers.TransferEncodingChunked = chunked;
            using var rejected = await host.Http.SendAsync(request);
            Assert.IsTrue((int)rejected.StatusCode is 400 or 413);
        }
        for (int i = 1; i <= 5; i++)
        {
            using var failure = await host.Http.PostAsJsonAsync("auth/login", new { token = "wrong" });
            Assert.AreEqual(i == 5 ? HttpStatusCode.TooManyRequests : HttpStatusCode.Unauthorized, failure.StatusCode);
        }
        using var oversized = new StringContent(new string('?', 4097), System.Text.Encoding.UTF8, "application/json");
        using var locked = await host.Http.PostAsync("auth/login", oversized);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, locked.StatusCode);
    }

    [TestMethod]
    public async Task InFlightVerificationConsumesTheLastAttempt()
    {
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        int checks = 0;
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, new Clock(), (_, _) =>
        {
            if (Interlocked.Increment(ref checks) == 5)
            {
                started.Set();
                Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(10)));
            }
            return false;
        });
        await auth.SetPasswordAsync("test password");
        LoginReply Attempt() => auth.Login(new("wrong", null, null), "local");
        for (int i = 0; i < 4; i++) Assert.Throws<InvalidCredentialException>(() => Attempt());
        var fifth = Task.Run(() => Assert.Throws<LoginLimitedException>(() => Attempt()));
        try
        {
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Assert.Throws<LoginLimitedException>(() => Attempt()))));
            Assert.AreEqual(5, checks);
            Assert.IsNotNull(auth.Login(new(null, Root, null), "other"));
        }
        finally { resume.Set(); await fifth; }
    }

    [TestMethod]
    public async Task CoreGetRedactsPasswordAndDictionaryKeepsSelectionToken()
    {
        await using var host = await SocketHost.Start();
        var objects = host.App.Services.GetRequiredService<ApiObjects>();
        var options = new VmExportPackageOptions { Password = "private" };
        Guid id = objects.Add(options);
        var member = typeof(VmExportPackageOptions).GetProperty(nameof(options.Password))!;
        var json = await TransportTests.Json(await host.Http.PostAsJsonAsync("core/get",
            new { apiId = ApiCatalog.Id(member), targetObjectId = id }));
        Assert.AreEqual(ApiCodec.Redacted, json.GetProperty("value").GetString());
        var codec = host.App.Services.GetRequiredService<ApiCodec>();
        var packed = JsonSerializer.SerializeToElement(codec.Pack(new Dictionary<string, string>
            { ["accessToken"] = "private", ["SelectionToken"] = "selection" }));
        Assert.AreEqual(ApiCodec.Redacted, packed.GetProperty("accessToken").GetString());
        Assert.AreEqual("selection", packed.GetProperty("SelectionToken").GetString());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WatchTicketDisablesRdpRedirection(bool readOnly)
    {
        var fake = new FakeConsole();
        await using var host = await SocketHost.Start(readOnly ? ["--read-only"] : [],
            s => s.AddSingleton<IConsoleSessionFactory>(fake), Root);
        var vm = Guid.NewGuid();
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
        var ticket = await TransportTests.Json(await host.Http.PostAsJsonAsync("auth/ws-ticket", new
            { vmId = vm, channel = "console", backendId = "RdpEnhanced", requestedRights = new[] { "Watch" } }));
        using var ws = await host.Connect($"v2/console/{vm}?backend=RdpEnhanced&ticket={ticket.GetProperty("ticket").GetString()}");
        await ws.Json("capabilities");
        Assert.IsFalse(fake.Options!.RedirectClipboard);
        Assert.IsFalse(fake.Options.RedirectAudioInput);
        Assert.IsFalse(fake.Options.RedirectAudioOutput);
    }

    [TestMethod]
    public void DeviceChangesRequireTheirSpecificRight()
    {
        Assert.AreEqual(ConsoleRights.DisplayMode, ConsoleDeviceEndpoints.ChangeRight(IpcMessage.DisplayApply));
        Assert.AreEqual(ConsoleRights.DisplayMode, ConsoleDeviceEndpoints.ChangeRight(IpcMessage.TransportModes));
        Assert.AreEqual(ConsoleRights.DisplayMode, ConsoleDeviceEndpoints.ChangeRight(IpcMessage.TransportApply));
        foreach (var operation in new[] { IpcMessage.CameraStart, IpcMessage.CameraStop, IpcMessage.CameraStartFile, IpcMessage.UsbAssign, IpcMessage.UsbReturn, IpcMessage.UsbRecover })
            Assert.AreEqual(ConsoleRights.Control, ConsoleDeviceEndpoints.ChangeRight(operation));
    }

    private sealed class ViewOnlyDevices : IConsoleExtensionProvider
    {
        public string BackendId => ConsoleDirectory.ExtensionSlot;
        public ExtensionAccess Inspect(Guid vm, SocketAuthorization viewer)
        {
            var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
            var snapshot = new ConsoleExtensionSnapshot(1, ready, ready, ready, ready, ConsoleTransportKind.Unknown, 0,
                ConsoleCapabilities.Video, ConsoleCapabilities.Video, new(true, false, 0), [], null, null);
            return new(snapshot, [], null, null, default) { Ipc = IpcAccess.Offline() };
        }

        public IConsoleConnection Connect(ConsoleConnectionOptions options, ExtensionAccess access) => throw new AssertFailedException();
    }

    [TestMethod]
    public async Task WatchOnlyDeviceEndpointsDenyMutations()
    {
        await using var host = await SocketHost.Start(configure: services =>
        {
            services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
            services.RemoveAll<IConsoleExtensionProvider>();
            services.AddSingleton<IConsoleExtensionProvider>(new ViewOnlyDevices());
        }, root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
        var vm = Guid.NewGuid();
        foreach (string route in new[] { "display/apply", "transport/apply", "camera/start", "camera/stop", "camera/startFile", "usb/assign", "usb/return", "usb/recover" })
        {
            using var response = await host.Http.PostAsJsonAsync($"vms/{vm}/console/devices/{route}", new { id = "device" });
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, route);
        }
    }

    [TestMethod]
    public void CredentialAclRejectsUntrustedReaders()
    {
        var store = new PasswordStore(directory);
        store.Save(PasswordHash.Create("test password"));
        var file = new FileInfo(Path.Combine(directory, "auth.json"));
        var security = file.GetAccessControl();
        Assert.IsTrue(security.AreAccessRulesProtected);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ReadData, AccessControlType.Allow));
        file.SetAccessControl(security);
        Assert.Throws<UnauthorizedAccessException>(() => store.Load());
    }

    [TestMethod]
    public void CustomStateDirAndServerConfigEnforceProtectedAclAndRejectUntrustedWriters()
    {
        var cfgStore = new ServerConfigStore(directory);
        var opts = LaunchOptions.Parse(["--state-dir", directory, "--read-only"]);
        cfgStore.Save(opts);

        var dirSec = new DirectoryInfo(directory).GetAccessControl();
        Assert.IsTrue(dirSec.AreAccessRulesProtected);
        var cfgFile = new FileInfo(Path.Combine(directory, "server.json"));
        var cfgSec = cfgFile.GetAccessControl();
        Assert.IsTrue(cfgSec.AreAccessRulesProtected);
        Assert.IsTrue(cfgStore.Load()!.ReadOnly);

        cfgSec.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Write, AccessControlType.Allow));
        cfgFile.SetAccessControl(cfgSec);
        Assert.Throws<UnauthorizedAccessException>(() => cfgStore.Load());
    }

    [TestMethod]
    public async Task ServerLocalFilePathsBlocksUncAdsAndDevicePathsWhileKeepingSerialPipes()
    {
        var catalog = new ExHyperV.Server.Api.ApiCatalog();
        var objects = new ExHyperV.Server.Api.ApiObjects();
        var codec = new ExHyperV.Server.Api.ApiCodec(catalog, objects);
        var execution = new ExHyperV.Server.Api.ApiExecution(catalog, objects, codec, Microsoft.Extensions.Logging.Abstractions.NullLogger<ExHyperV.Server.Api.ApiExecution>.Instance);
        using var feed = new ExHyperV.Server.Api.ApiFeed(codec);
        var op = new ExHyperV.Server.Api.ApiOperation { Feed = feed };

        var probeMethod = typeof(WindowsInstallationMedia).GetMethod(nameof(WindowsInstallationMedia.ProbeAsync))!;
        foreach (string bad in new[] { @"\\10.0.0.1\share\win.iso", @"//127.0.0.1/share/win.iso", @"\\?\C:\win.iso", @"\\.\C:\win.iso", @"C:\win.iso:ads", @"C:relative.iso" })
        {
            var args = JsonSerializer.SerializeToElement(new { isoPath = bad, generation = 2 });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                execution.InvokeAsync(ExHyperV.Server.Api.ApiCatalog.Id(probeMethod), args, null, null, null, op));
        }

        // Named pipe helper on VmSerialPortService must still accept \\.\pipe\ paths without being treated as a disk file.
        var pipeCheck = typeof(VmSerialPortService).GetMethod(nameof(VmSerialPortService.GetPipePathError))!;
        var pipeArgs = JsonSerializer.SerializeToElement(new { pipePath = @"\\.\pipe\exhyperv-com1" });
        object? pipeErr = await execution.InvokeAsync(ExHyperV.Server.Api.ApiCatalog.Id(pipeCheck), pipeArgs, null, null, null, op);
        Assert.IsNull(pipeErr);
    }

    [TestMethod]
    public async Task ChangePasswordReleasesLoginSlotsBeforeAwaitingSlowSocketRevocation()
    {
        var auth = new Authentication(LaunchOptions.Parse(["--state-dir", directory]), Root, TimeProvider.System);
        await auth.SetPasswordAsync("old-password-123");
        var session = auth.Login(new("old-password-123", null, "viewer"), "127.0.0.1");
        var grant = auth.Principal(session.SessionId);

        var unblockDrain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var abortEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ActiveSocket slowSocket = null!;
        slowSocket = new ActiveSocket(() =>
        {
            abortEntered.TrySetResult();
            _ = Task.Run(async () =>
            {
                await unblockDrain.Task;
                auth.Unregister(slowSocket);
            });
        });
        auth.Register(grant, slowSocket);

        // Start 4 concurrent password rotations? No, 1 slow drain + verify all 4 loginSlots remain available!
        var changeTask = auth.ChangePasswordAsync(grant, new("new-password-456", CurrentPassword: "old-password-123"), "127.0.0.1");
        await abortEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Old session must already be rejected and zero frames deliverable, AND all 4 loginSlots must be free!
        Assert.IsFalse(auth.Authenticate(session.Token, out _));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await slowSocket.Deliver(() => ValueTask.CompletedTask, video: true));

        var logins = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            Task.Run(() => auth.Login(new("new-password-456", null, $"client-{i}"), $"10.0.0.{i + 1}"))));
        Assert.HasCount(4, logins);

        unblockDrain.TrySetResult();
        await changeTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task HostBrowseAndVtpmGuardianEndpointsEnforceToolsetsPathsAndReadOnlyPolicy()
    {
        Directory.CreateDirectory(directory);
        var tempFile = Path.Combine(directory, "sample.vhdx");
        await File.WriteAllTextAsync(tempFile, "dummy");

        await using (var roHost = await SocketHost.Start(args: ["--read-only", "--toolsets", "host,vm"], root: Root))
        {
            roHost.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);

            var rootList = await roHost.Http.GetFromJsonAsync<JsonElement>("host/fs");
            Assert.IsGreaterThan(0, rootList.GetProperty("entries").GetArrayLength());

            var dirList = await roHost.Http.GetFromJsonAsync<JsonElement>($"host/fs?path={Uri.EscapeDataString(directory)}&kind=file&ext=.vhdx");
            Assert.AreEqual(directory, dirList.GetProperty("currentPath").GetString());
            Assert.AreEqual(1, dirList.GetProperty("entries").GetArrayLength());
            Assert.AreEqual("sample.vhdx", dirList.GetProperty("entries")[0].GetProperty("name").GetString());

            using var unc = await roHost.Http.GetAsync($"host/fs?path={Uri.EscapeDataString(@"\\10.0.0.1\share")}");
            Assert.AreEqual(HttpStatusCode.Forbidden, unc.StatusCode);

            var vmId = Guid.NewGuid();
            using var roExport = await roHost.Http.PostAsync($"vms/{vmId}/vtpm/guardian-cert/export", null);
            Assert.AreEqual(HttpStatusCode.Forbidden, roExport.StatusCode);

            using var roGrant = await roHost.Http.PostAsJsonAsync($"vms/{vmId}/vtpm/grant-host", new { xmlContent = "<Guardian />" });
            Assert.AreEqual(HttpStatusCode.Forbidden, roGrant.StatusCode);
        }

        await using (var vmOnlyHost = await SocketHost.Start(args: ["--toolsets", "vm"], root: Root))
        {
            vmOnlyHost.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            using var forbiddenFs = await vmOnlyHost.Http.GetAsync("host/fs");
            Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenFs.StatusCode);
        }
    }

    [TestMethod]
    public void ServiceModeAndInstallRequireCredentialsWhileInteractiveLoopbackRemainsOpen()
    {
        Assert.IsFalse(Create(new Clock()).Required);
        Assert.Throws<ArgumentException>(() => Create(new Clock(), "--service"));

        string? oldProcToken = Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN");
        string? machineToken = Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", EnvironmentVariableTarget.Machine);
        try
        {
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", null);
            var installOpts = LaunchOptions.Parse(["--install-service", "--state-dir", directory]);
            if (string.IsNullOrEmpty(machineToken))
            {
                Assert.Throws<ArgumentException>(() => ServiceCommandBuilder.ValidateInstall(installOpts, rootToken: null));
                Assert.IsTrue(new DirectoryInfo(directory).GetAccessControl().AreAccessRulesProtected);
            }

            ServiceCommandBuilder.ValidateInstall(installOpts, rootToken: Root);
            var withToken = new Authentication(LaunchOptions.Parse(["--state-dir", directory, "--service"]), Root, new Clock());
            Assert.IsTrue(withToken.Required);

            new PasswordStore(directory).Save(PasswordHash.Create("service-password"));
            if (string.IsNullOrEmpty(machineToken))
                ServiceCommandBuilder.ValidateInstall(installOpts, rootToken: null);
            var withPassword = Create(new Clock(), "--service");
            Assert.IsTrue(withPassword.Required);
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", oldProcToken);
        }
    }

    [TestMethod]
    public void ServiceInstallRejectsProcessOnlyTokenAndAcceptsMachineTokenOrPersistedPassword()
    {
        var installOpts = LaunchOptions.Parse(["--install-service", "--state-dir", directory]);

        // Process-only token must be rejected with an actionable error because LocalSystem cannot see it at boot.
        var processOnlyError = Assert.Throws<ArgumentException>(() =>
            ServiceCommandBuilder.ValidateInstallCore(installOpts, machineToken: null, processToken: Root));
        Assert.AreEqual(ExHyperV.Server.Localization.L.Get("Auth_ServiceProcessTokenNotVisible"), processOnlyError.Message);

        // Missing credentials altogether yields Auth_ServiceRequiresCredential.
        var missingError = Assert.Throws<ArgumentException>(() =>
            ServiceCommandBuilder.ValidateInstallCore(installOpts, machineToken: null, processToken: null));
        Assert.AreEqual(ExHyperV.Server.Localization.L.Get("Auth_ServiceRequiresCredential"), missingError.Message);

        // Invalid Machine-level token format is rejected.
        var badMachineError = Assert.Throws<ArgumentException>(() =>
            ServiceCommandBuilder.ValidateInstallCore(installOpts, machineToken: "too-short", processToken: null));
        Assert.AreEqual(ExHyperV.Server.Localization.L.Get("Auth_InvalidTokenFormat"), badMachineError.Message);

        // Valid Machine-level token is accepted without a persisted password.
        ServiceCommandBuilder.ValidateInstallCore(installOpts, machineToken: Root, processToken: null);

        // Process environment variable alone must also fail through ValidateInstall(options) when Machine token is absent.
        string? oldProcToken = Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", EnvironmentVariableTarget.Process);
        string? machineEnv = Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", EnvironmentVariableTarget.Machine);
        try
        {
            if (string.IsNullOrEmpty(machineEnv))
            {
                Environment.SetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", Root, EnvironmentVariableTarget.Process);
                var envError = Assert.Throws<ArgumentException>(() => ServiceCommandBuilder.ValidateInstall(installOpts));
                Assert.AreEqual(ExHyperV.Server.Localization.L.Get("Auth_ServiceProcessTokenNotVisible"), envError.Message);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", oldProcToken, EnvironmentVariableTarget.Process);
        }

        // Persisted password allows service installation even when a process-only token happens to be set.
        new PasswordStore(directory).Save(PasswordHash.Create("service-persisted-password"));
        ServiceCommandBuilder.ValidateInstallCore(installOpts, machineToken: null, processToken: Root);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan step) => now += step;
    }
}

file static class ByteArrayTestExtensions
{
    public static byte[] Also(this byte[] bytes, Action<byte[]> mutate)
    {
        mutate(bytes);
        return bytes;
    }
}
