using System.IO.Pipes;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Tools.Console;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class SecurityAndRecognitionTests
{
    [TestMethod]
    [DataRow("--allowed-iso-paths")]
    [DataRow("--vm-allowlist")]
    public void ValueOptionsDoNotConsumeReadOnlySwitch(string option)
    {
        var error = Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse([option, "--access"]));
        Assert.AreEqual(L.Format("Err_MissingArgValue", option), error.Message);

        var launch = McpLaunchOptions.Parse(["--allowed-iso-paths", @".\iso-share", "--vm-allowlist", "lab-*", "--access", "read"]);
        Assert.IsTrue(launch.ReadOnly);
        Assert.AreEqual(Path.GetFullPath(@".\iso-share"), launch.AllowedIsoPaths!.Single());
        Assert.AreEqual("lab-*", launch.VmAllowlist!.Single());
    }

    [TestMethod]
    public async Task ExistingConsoleSerialAndIsoHandlesAreDeniedAfterVmRename()
    {
        var vmId = Guid.NewGuid();
        string vmName = "lab-guest";
        var guard = new VmScopeGuard(["lab-*"], (id, _) => Task.FromResult<string?>(id == vmId ? vmName : null));
        var objects = new ApiObjects();
        var connection = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, true, true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(16, 8, 1); }
        };
        var video = new ConsoleSessions(objects, (_, _) => connection, guard);
        var (host, guest) = LoopbackDuplexStream.CreatePair();
        await using var hostPipe = host;
        await using var guestPipe = guest;
        var serial = new SerialConsoleSessions(objects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new() { PortNumber = 1, PipePath = @"\\.\pipe\scope-test" }])),
            (_, _, _) => Task.FromResult<Stream>(hostPipe));
        var serialTools = new ConsoleSerialTools(serial, static () => { }, guard);
        string directory = TestStorage.CreatePath();
        Guid? sessionId = null, serialId = null, deliveryId = null;
        try
        {
            var deliveries = new TempIsoDeliveries(objects, directory,
                (_, _, _) => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException());
            var isoTools = new VmIsoTools(deliveries, static () => { }, guard);
            var suite = new ConsoleToolSuite(video, serialSessions: serial, isoDeliveries: deliveries);

            var videoSession = await video.ConnectAsync(new ConsoleConnectionOptions { VmId = vmId },
                ConsoleService.RdpEnhancedBackendId, 1000, CancellationToken.None);
            sessionId = videoSession.SessionId;
            var serialSession = await serial.ConnectAsync(vmId, 1, null, 1000, CancellationToken.None);
            serialId = serialSession.SerialSessionId;
            int ejections = 0;
            var delivery = new ManagedTempIsoDelivery(vmId, Path.Combine(directory, "test.iso"), "TEST", "SCSI",
                0, 1, false, 1, 1, _ => { ejections++; return Task.CompletedTask; });
            delivery.DeliveryId = objects.Add(delivery);
            deliveryId = delivery.DeliveryId;

            static JsonElement Data(CallToolResult reply) => ToolReply.Normalize(reply).StructuredContent!.Value.GetProperty("data");
            var listed = Data(await suite.Session.ListSessions());
            foreach (string list in new[] { "sessions", "serialSessions", "isoDeliveries" })
                Assert.AreEqual(1, listed.GetProperty(list).GetArrayLength());
            Assert.IsFalse((await suite.Session.Trace(sessionId.Value)).IsError == true);
            Assert.IsFalse((await serialTools.Read(serialId.Value)).IsError == true);

            vmName = "renamed-guest";
            foreach (var reply in new[]
            {
                await suite.Session.Trace(sessionId.Value),
                await suite.Vision.Screenshot(sessionId.Value),
                await suite.Media.ClipboardGet(sessionId.Value),
                await suite.Input.Key(sessionId.Value, ["Enter"]),
                await suite.Session.Disconnect(sessionId.Value),
                await serialTools.Read(serialId.Value),
                await serialTools.Send(serialId.Value, "test", waitMs: 0),
                await serialTools.Disconnect(serialId.Value),
                await isoTools.EjectFiles(deliveryId.Value)
            })
            {
                var error = ToolReply.Normalize(reply).StructuredContent!.Value.GetProperty("error");
                Assert.AreEqual("AccessDenied", error.GetProperty("kind").GetString());
                Assert.AreEqual(L.Get("Scope_VmNotAllowed"), error.GetProperty("message").GetString());
            }

            listed = Data(await suite.Session.ListSessions());
            foreach (string list in new[] { "sessions", "serialSessions", "isoDeliveries" })
                Assert.AreEqual(0, listed.GetProperty(list).GetArrayLength());
            Assert.AreEqual(0, Data(await isoTools.ListDeliveries()).GetProperty("total").GetInt32());
            Assert.AreEqual(0, ejections);
            Assert.AreEqual(3, objects.Count);
        }
        finally
        {
            if (deliveryId.HasValue) await objects.ReleaseAsync(deliveryId.Value);
            if (serialId.HasValue) await serial.DisconnectAsync(serialId.Value);
            if (sessionId.HasValue) await objects.ReleaseAsync(sessionId.Value);
            TestStorage.Delete(directory);
        }
    }

    [TestMethod]
    public async Task HttpAccessBlocksNetworkAttacksEnforcesSecurityHeadersAndRateLimits()
    {
        string? previousToken = Environment.GetEnvironmentVariable("EXHYPERV_MCP_TOKEN");
        try
        {
            // Weak repetitive token must be rejected at parse time.
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", new string('a', 40));
            Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--transport", "http", "--url", "http://127.0.0.1:5188"]));

            string strongToken = "ExHV_SecTest_2026_9f8e7d6c5b4a3210_Token!";
            // Keep only allowed token charset.
            strongToken = "ExHV_SecTest_2026_9f8e7d6c5b4a3210_TokenA";
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", strongToken);
            var options = McpLaunchOptions.Parse(["--transport", "http", "--url", "http://127.0.0.1:5188"]);
            HttpAccess.ResetRateLimitsForTests();

            static DefaultHttpContext MakeContext(string path = "/mcp", string host = "127.0.0.1:5188", IPAddress? remoteIp = null)
            {
                var ctx = new DefaultHttpContext();
                ctx.Request.Scheme = "http";
                ctx.Request.Host = HostString.FromUriComponent(host);
                ctx.Request.Path = path;
                ctx.Connection.RemoteIpAddress = remoteIp ?? IPAddress.Loopback;
                ctx.Response.Body = new MemoryStream();
                return ctx;
            }

            // 1. Unknown path -> 404 + security headers.
            var unknownPath = MakeContext(path: "/admin");
            await HttpAccess.InvokeAsync(unknownPath, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status404NotFound, unknownPath.Response.StatusCode);
            AssertSecurityHeaders(unknownPath.Response);

            // 2. DNS Rebinding host mismatch -> 403.
            var rebind = MakeContext(host: "evil.attacker.example:5188");
            await HttpAccess.InvokeAsync(rebind, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status403Forbidden, rebind.Response.StatusCode);
            AssertSecurityHeaders(rebind.Response);

            // 3. Cross-site Sec-Fetch-Site -> 403.
            var crossSite = MakeContext();
            crossSite.Request.Headers["Sec-Fetch-Site"] = "cross-site";
            await HttpAccess.InvokeAsync(crossSite, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status403Forbidden, crossSite.Response.StatusCode);

            // 4. Malicious Origin and null Origin -> 403.
            var badOrigin = MakeContext();
            badOrigin.Request.Headers["Origin"] = "http://evil.com";
            await HttpAccess.InvokeAsync(badOrigin, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status403Forbidden, badOrigin.Response.StatusCode);

            var nullOrigin = MakeContext();
            nullOrigin.Request.Headers["Origin"] = "null";
            await HttpAccess.InvokeAsync(nullOrigin, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status403Forbidden, nullOrigin.Response.StatusCode);

            // 5. Multiple Authorization headers (smuggling) -> 401.
            var smuggled = MakeContext();
            smuggled.Request.Headers.Append("Authorization", "Bearer " + strongToken);
            smuggled.Request.Headers.Append("Authorization", "Bearer extra");
            await HttpAccess.InvokeAsync(smuggled, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status401Unauthorized, smuggled.Response.StatusCode);

            // 6. Valid Bearer passes through with security headers.
            bool passed = false;
            var ok = MakeContext();
            ok.Request.Headers.Authorization = "Bearer " + strongToken;
            await HttpAccess.InvokeAsync(ok, _ => { passed = true; return Task.CompletedTask; }, options);
            Assert.IsTrue(passed);
            AssertSecurityHeaders(ok.Response);

            // 7. Brute-force auth failure rate limiting -> 429 after 20 failures from same IP.
            HttpAccess.ResetRateLimitsForTests();
            var attackerIp = IPAddress.Parse("127.0.0.2");
            for (int i = 0; i < 20; i++)
            {
                var failCtx = MakeContext(remoteIp: attackerIp);
                failCtx.Request.Headers.Authorization = "Bearer WrongTokenValue_0123456789abcdef012345";
                await HttpAccess.InvokeAsync(failCtx, _ => Task.CompletedTask, options);
                Assert.AreEqual(StatusCodes.Status401Unauthorized, failCtx.Response.StatusCode);
            }
            var throttled = MakeContext(remoteIp: attackerIp);
            throttled.Request.Headers.Authorization = "Bearer " + strongToken;
            await HttpAccess.InvokeAsync(throttled, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status429TooManyRequests, throttled.Response.StatusCode);
            Assert.IsFalse(string.IsNullOrEmpty(throttled.Response.Headers.RetryAfter.ToString()));

            // 8. Spraying >1024 distinct IPs with single failures must evict unlocked buckets first, keeping locked-out IP throttled.
            for (int i = 0; i < 1100; i++)
            {
                var sprayIp = IPAddress.Parse($"10.250.{(i >> 8) & 0xFF}.{i & 0xFF}");
                var sprayCtx = MakeContext(remoteIp: sprayIp);
                sprayCtx.Request.Headers.Authorization = "Bearer WrongTokenValue_0123456789abcdef012345";
                await HttpAccess.InvokeAsync(sprayCtx, _ => Task.CompletedTask, options);
                Assert.AreEqual(StatusCodes.Status401Unauthorized, sprayCtx.Response.StatusCode);
            }
            var stillThrottled = MakeContext(remoteIp: attackerIp);
            stillThrottled.Request.Headers.Authorization = "Bearer " + strongToken;
            await HttpAccess.InvokeAsync(stillThrottled, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status429TooManyRequests, stillThrottled.Response.StatusCode);
        }
        finally
        {
            HttpAccess.ResetRateLimitsForTests();
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", previousToken);
        }
    }

    private static void AssertSecurityHeaders(HttpResponse response)
    {
        Assert.AreEqual("no-store", response.Headers.CacheControl.ToString());
        Assert.AreEqual("nosniff", response.Headers.XContentTypeOptions.ToString());
        Assert.AreEqual("DENY", response.Headers.XFrameOptions.ToString());
        Assert.AreEqual("no-referrer", response.Headers["Referrer-Policy"].ToString());
        Assert.AreEqual("same-origin", response.Headers["Cross-Origin-Resource-Policy"].ToString());
        Assert.Contains("frame-ancestors 'none'", response.Headers.ContentSecurityPolicy.ToString());
    }

    [TestMethod]
    public void ApiCodecBlocksInternalTokenEnvLeakEnforcesDepthAndRedactsSecrets()
    {
        string? prevToken = Environment.GetEnvironmentVariable("EXHYPERV_MCP_TOKEN");
        string? prevArchive = Environment.GetEnvironmentVariable("EXHYPERV_TEST_ARCHIVE_PWD");
        try
        {
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", "SuperSecret_Token_Value_1234567890abcd");
            Environment.SetEnvironmentVariable("EXHYPERV_TEST_ARCHIVE_PWD", "ArchivePwd#2026");

            var codec = new ApiCodec(new ApiCatalog(), new ApiObjects());

            // Internal EXHYPERV_MCP_* / EXHYPERV_SERVER_* variables cannot be read through $environment.
            var tokenProbe = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["$environment"] = "EXHYPERV_MCP_TOKEN" });
            Assert.Throws<ArgumentException>(() => codec.Decode(tokenProbe, typeof(string)));

            var stateProbe = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["$environment"] = "exhyperv_mcp_state_directory" });
            Assert.Throws<ArgumentException>(() => codec.Decode(stateProbe, typeof(string)));

            // Non-reserved EXHYPERV_* secret still works for archive passwords.
            var okSecret = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["$environment"] = "EXHYPERV_TEST_ARCHIVE_PWD" });
            Assert.AreEqual("ArchivePwd#2026", codec.Decode(okSecret, typeof(string)));
            Assert.AreEqual("ArchivePwd#2026", codec.Decode(okSecret, typeof(string), memberName: "password"));
            Assert.Throws<UnauthorizedAccessException>(() => codec.Decode(okSecret, typeof(string), memberName: "label"));
            var collection = JsonSerializer.SerializeToElement(new[] { okSecret });
            Assert.Throws<UnauthorizedAccessException>(() => codec.Decode(collection, typeof(string[]), memberName: "password"));

            // Deeply nested JSON is rejected safely instead of overflowing stack.
            string deepJson = new string('[', 40) + "1" + new string(']', 40);
            using var doc = JsonDocument.Parse(deepJson);
            Assert.Throws<ArgumentException>(() => codec.Decode(doc.RootElement, typeof(object)));

            // Pack redacts secret fields while preserving legitimate SelectionToken.
            var sample = new SecretBearingSample
            {
                Password = "p1",
                AccessToken = "t1",
                PrivateKey = "k1",
                SelectionToken = "slot-token-visible"
            };
            var packed = JsonSerializer.SerializeToElement(codec.Pack(sample));
            Assert.AreNotEqual("p1", packed.GetProperty("Password").GetString());
            Assert.AreNotEqual("t1", packed.GetProperty("AccessToken").GetString());
            Assert.AreNotEqual("k1", packed.GetProperty("PrivateKey").GetString());
            Assert.AreEqual("slot-token-visible", packed.GetProperty("SelectionToken").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", prevToken);
            Environment.SetEnvironmentVariable("EXHYPERV_TEST_ARCHIVE_PWD", prevArchive);
        }
    }

    [TestMethod]
    public async Task PasswordHandlesAndDictionaryEntriesAreRedacted()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var api = new ApiTools(catalog, objects, codec,
            new ApiExecution(catalog, objects, codec, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApiExecution>.Instance),
            new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"])));
        var property = typeof(VmImportArchiveOptions).GetProperty(nameof(VmImportArchiveOptions.Password))!;
        var reply = ToolReply.Normalize(await api.Get(ApiCatalog.Id(property), objects.Add(new VmImportArchiveOptions { Password = "private" })));
        string redacted = ExHyperV.Mcp.Localization.L.Get("Codec_RedactedSecret");
        Assert.AreEqual(redacted, reply.StructuredContent!.Value.GetProperty("data").GetProperty("value").GetString());
        var packed = JsonSerializer.SerializeToElement(codec.Pack(new Dictionary<string, string> { ["accessToken"] = "private", ["label"] = "ok" }));
        Assert.AreEqual(redacted, packed.GetProperty("accessToken").GetString());
        Assert.AreEqual("ok", packed.GetProperty("label").GetString());
    }

    [TestMethod]
    public void IsoPathsAndReflectionRespectConfiguredRoots()
    {
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--allowed-iso-paths", ","]));
        string root = Path.Combine(Path.GetTempPath(), "iso-share");
        string allowed = Path.Combine(root, "install.iso");
        Assert.AreEqual(allowed, LocalFilePaths.ValidateIsoSource(allowed, [root]));
        foreach (string path in new[] { @"\\server\share\x", "//server/share/x", @"\\?\C:\x", @"\\.\C:\x", allowed + ":stream",
            @"C:relative", @"\relative", Path.Combine(root + "-other", "x"), Path.Combine(root, "..", "x") })
            Assert.Throws<UnauthorizedAccessException>(() => LocalFilePaths.ValidateIsoSource(path, [root]));
        var catalog = new ApiCatalog();
        var policy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--allowed-iso-paths", root]));
        var unrestricted = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        foreach (var method in new System.Reflection.MethodInfo[] { typeof(VmStorageService).GetMethod(nameof(VmStorageService.ModifyDvdDrivePathAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.AddDriveAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.ModifyHardDrivePathAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.PrepareAddRequest))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.ReconnectParentDiskAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.InspectDifferencingChainAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.ExportDifferencingDiskAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.MergeDifferencingDiskAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.GetVirtualDiskSizesAsync))!,
            typeof(VmStorageService).GetMethod(nameof(VmStorageService.GetMediaPathError))!,
            typeof(VmStorageService).GetMethods().First(m => m.Name == nameof(VmStorageService.CompactDiskAsync) && m.GetParameters()[0].ParameterType == typeof(string)),
            typeof(HostDiskService).GetMethod(nameof(HostDiskService.MountDiskImageAsync))!,
            typeof(HostDiskService).GetMethod(nameof(HostDiskService.MountVhdxAsync))!,
            typeof(HostDiskService).GetMethod(nameof(HostDiskService.DismountVhdxAsync))!,
            typeof(HostDiskService).GetMethod(nameof(HostDiskService.SetDefaultVirtualHardDiskPathAsync))!,
            typeof(HyperVHostSettingsService).GetMethod(nameof(HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync))!,
            typeof(VmExportService).GetMethod(nameof(VmExportService.ExportAsync))!,
            typeof(VmExportPackagingService).GetMethods().First(m => m.Name == nameof(VmExportPackagingService.CreatePackageAsync)),
            typeof(VmExportPackagingService).GetMethods().Last(m => m.Name == nameof(VmExportPackagingService.CreatePackageAsync)),
            typeof(VmSecurityService).GetMethod(nameof(VmSecurityService.ExportLocalGuardianAsync))!,
            typeof(VmSecurityService).GetMethod(nameof(VmSecurityService.GrantHostAccessAsync))!,
            typeof(VmImportService).GetMethods().First(m => m.Name == nameof(VmImportService.PreparePreviewsAsync)),
            typeof(ExHyperV.Vmcx.VmcxDocument).GetMethod(nameof(ExHyperV.Vmcx.VmcxDocument.Read))!,
            typeof(ExHyperV.Vmcx.VmcxEditSession).GetMethod(nameof(ExHyperV.Vmcx.VmcxEditSession.AddScsiDrive))!,
            typeof(WindowsInstallationMedia).GetMethod(nameof(WindowsInstallationMedia.ProbeAsync))! })
        {
            Assert.IsFalse(policy.Visible(method), method.Name);
            Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(method), method.Name);
            unrestricted.Demand(method);
        }

        // Non-loopback HTTP default sandbox and explicit --allowed-iso-paths must block every catalog member taking arbitrary host paths.
        Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", new string('T', 32) + "1234abcd");
        PolicyCheckNonLoopbackAndCatalog();
        void PolicyCheckNonLoopbackAndCatalog()
        {
            try
            {
                var nonLoopbackPolicy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--transport", "http", "--url", "http://0.0.0.0:5188"]));
                foreach (var member in catalog.Members.Values)
                {
                    if (member is not System.Reflection.MethodBase callable) continue;
                    if (!callable.GetParameters().Any(LocalFilePaths.IsUnrestrictedHostPathParameter)) continue;
                    Assert.IsFalse(policy.Visible(member), $"{member.DeclaringType?.Name}.{member.Name}");
                    Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(member), $"{member.DeclaringType?.Name}.{member.Name}");
                    Assert.IsFalse(nonLoopbackPolicy.Visible(member), $"NonLoopback: {member.DeclaringType?.Name}.{member.Name}");
                    Assert.Throws<UnauthorizedAccessException>(() => nonLoopbackPolicy.Demand(member), $"NonLoopback: {member.DeclaringType?.Name}.{member.Name}");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", null);
            }
        }

        // VmCreationParameters with existing disk, custom VM folder, or differencing parent outside allowed ISO roots must be rejected.
        Assert.Throws<UnauthorizedAccessException>(() =>
            LocalFilePaths.NormalizeModel(new VmCreationParameters { Path = @"C:\outside\vm-root" }, [root]));
        Assert.Throws<UnauthorizedAccessException>(() =>
            LocalFilePaths.NormalizeModel(new VmCreationParameters { DiskMode = 0, VhdPath = @"C:\outside\new.vhdx" }, [root]));
        Assert.Throws<UnauthorizedAccessException>(() =>
            LocalFilePaths.NormalizeModel(new VmCreationParameters { DiskMode = 1, VhdPath = @"C:\outside\boot.vhdx" }, [root]));
        Assert.Throws<UnauthorizedAccessException>(() =>
            LocalFilePaths.NormalizeModel(new VmCreationParameters { CreateDifferencingDisk = true, DifferencingDiskRoot = @"C:\outside\base.vhdx" }, [root]));

        // VmCreationParameters.Name must reject traversal, path separators, drive prefixes, and trailing dot/space.
        string validVmRoot = Path.Combine(root, "vms");
        foreach (string badName in new[] { @"..\escape", @"sub\escape", "sub/escape", "C:escape", ".", "..", "name.", "name " })
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                LocalFilePaths.NormalizeModel(new VmCreationParameters { Path = validVmRoot, Name = badName }, [root]), badName);
            Assert.Throws<UnauthorizedAccessException>(() =>
                LocalFilePaths.NormalizeModel(new VmCreationParameters { Name = badName }, null), badName);
        }
        var okCreation = (VmCreationParameters)LocalFilePaths.NormalizeModel(
            new VmCreationParameters { Path = validVmRoot, Name = "Sandbox-01" }, [root])!;
        Assert.AreEqual("Sandbox-01", okCreation.Name);
        Assert.AreEqual(validVmRoot, okCreation.Path);
    }

    [TestMethod]
    public async Task GpuBundleInspectionRejectsAlternateDataStream()
    {
        var query = new VmQueryService();
        var tools = new GpuTools(new GpuSessions(new ApiObjects()), new VmGpuService(query), query);
        var reply = ToolReply.Normalize(await tools.InspectLinuxBundle(@"C:\bundle.zip:payload"));
        Assert.AreEqual("AccessDenied", reply.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
    }

    [TestMethod]
    public async Task FileInspectionValidatesEveryDecodedPathBeforeCallingCore()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApiExecution>.Instance);
        using var feed = new ApiFeed(codec);
        var op = new ApiOperation { Feed = feed };
        var method = typeof(VmStorageService).GetMethod(nameof(VmStorageService.GetVirtualDiskSizesAsync))!;
        var args = JsonSerializer.SerializeToElement(new { paths = new[] { @"C:\local.vhdx", @"C:\local.vhdx:other" } });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => execution.InvokeAsync(ApiCatalog.Id(method), args, null, null, null, op));

        // Non-read-only disk/host path methods also reject UNC and ADS before calling Core, while preserving empty eject and serial pipe syntax.
        var mountVhdx = typeof(HostDiskService).GetMethod(nameof(HostDiskService.MountVhdxAsync))!;
        var uncMount = JsonSerializer.SerializeToElement(new { imagePath = @"\\127.0.0.1\share\disk.vhdx", readOnly = true });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => execution.InvokeAsync(ApiCatalog.Id(mountVhdx), uncMount, null, null, null, op));

        var compact = typeof(VmStorageService).GetMethods().First(
            m => m.Name == nameof(VmStorageService.CompactDiskAsync) && m.GetParameters()[0].ParameterType == typeof(string));
        var adsCompact = JsonSerializer.SerializeToElement(new { vhdPath = @"C:\vm\disk.vhdx:hidden" });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => execution.InvokeAsync(ApiCatalog.Id(compact), adsCompact, null, null, null, op));

        var pipeParam = typeof(VmSerialPortService).GetMethod(nameof(VmSerialPortService.GetPipePathError))!.GetParameters()[0];
        Assert.AreEqual(@"\\.\pipe\com1", LocalFilePaths.NormalizeArgument(pipeParam, @"\\.\pipe\com1"));

        var ejectParam = typeof(VmStorageService).GetMethod(nameof(VmStorageService.ModifyHardDrivePathAsync))!.GetParameters()[2];
        Assert.AreEqual(string.Empty, LocalFilePaths.NormalizeArgument(ejectParam, string.Empty));
        Assert.Throws<UnauthorizedAccessException>(() => LocalFilePaths.NormalizeArgument(ejectParam, @"\\attacker\share\disk.vhdx"));
    }

    [TestMethod]
    public async Task SerialPipeRejectsNonWorkerServer()
    {
        var vmId = Guid.NewGuid();
        string name = "exhyperv-test-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accepted = pipe.WaitForConnectionAsync(timeout.Token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SerialConsoleSessions.OpenNamedPipeAsync(vmId, @"\\.\pipe\" + name, 3000, timeout.Token));
        await accepted;
    }

    [TestMethod]
    public void SerialPipeBindsVmwpWorkerIdentityToTargetVmId()
    {
        var targetVmId = Guid.NewGuid();
        var otherVmId = Guid.NewGuid();
        const string sysDir = @"C:\Windows\System32";
        string vmwp = Path.Combine(sysDir, "vmwp.exe");

        // Positive cases: System32\vmwp.exe with matching target VM GUID (plain or braced/quoted).
        SerialConsoleSessions.VerifyWorkerIdentity(vmwp, $"{vmwp} {targetVmId:D}", targetVmId, sysDir);
        SerialConsoleSessions.VerifyWorkerIdentity(vmwp, $"\"{vmwp}\" {{{targetVmId:D}}}", targetVmId, sysDir);
        Assert.IsTrue(SerialConsoleSessions.IsWorkerCommandLineForVm($"{vmwp} {targetVmId:D}", targetVmId));

        // Negative cases: vmwp.exe belonging to a different VM, missing GUID, conflicting GUIDs, or non-System32 binary.
        var mismatch = Assert.Throws<UnauthorizedAccessException>(() =>
            SerialConsoleSessions.VerifyWorkerIdentity(vmwp, $"{vmwp} {otherVmId:D}", targetVmId, sysDir));
        Assert.AreEqual(L.Get("Ser_WorkerPipeVmMismatch"), mismatch.Message);

        Assert.Throws<UnauthorizedAccessException>(() =>
            SerialConsoleSessions.VerifyWorkerIdentity(vmwp, vmwp, targetVmId, sysDir));
        Assert.Throws<UnauthorizedAccessException>(() =>
            SerialConsoleSessions.VerifyWorkerIdentity(vmwp, null, targetVmId, sysDir));
        Assert.Throws<UnauthorizedAccessException>(() =>
            SerialConsoleSessions.VerifyWorkerIdentity(vmwp, $"{vmwp} {targetVmId:D} {otherVmId:D}", targetVmId, sysDir));
        Assert.Throws<UnauthorizedAccessException>(() =>
            SerialConsoleSessions.VerifyWorkerIdentity(vmwp, $"{vmwp} {targetVmId:D}", Guid.Empty, sysDir));

        var fakeBinary = Assert.Throws<UnauthorizedAccessException>(() =>
            SerialConsoleSessions.VerifyWorkerIdentity(@"C:\Temp\vmwp.exe", $@"C:\Temp\vmwp.exe {targetVmId:D}", targetVmId, sysDir));
        Assert.AreEqual(L.Get("Ser_NotWorkerPipe"), fakeBinary.Message);
    }

    [TestMethod]
    public void AudioRejectsInvalidRateAndExcessivePcmBeforeResampling()
    {
        byte[] header = Convert.FromHexString("524946462400000057415645666D742010000000010001000100000002000000020010006461746100000000");
        Assert.Throws<ArgumentException>(() => ConsoleAudioEncoder.DecodePcm16Wav(header));
        Assert.Throws<ArgumentException>(() => ConsoleAudioEncoder.ConvertPcm16Format(new byte[400000], 8000, 1, 192000, 2));
        Assert.HasCount(16, ConsoleAudioEncoder.ConvertPcm16Format(new byte[2], 48000, 1, 48000, 8));
        Assert.HasCount(96, ConsoleAudioEncoder.ConvertPcm16Format(new byte[2], 8000, 1, 192000, 2));
    }

    [TestMethod]
    public void Ipv6RateLimitGroupsOnlyNonLoopbackPrefixes()
    {
        string Key(string ip) => HttpAccess.NormalizeClientKey(IPAddress.Parse(ip));
        Assert.AreEqual(Key("2001:db8:1:2::1"), Key("2001:db8:1:2::ffff"));
        Assert.AreNotEqual(Key("2001:db8:1:2::1"), Key("2001:db8:1:3::1"));
        Assert.AreNotEqual(Key("::1"), Key("::2"));
        Assert.AreEqual(Key("::ffff:127.0.0.1"), Key("127.0.0.1"));
    }

    private sealed class SecretBearingSample
    {
        public string Password { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
        public string PrivateKey { get; set; } = string.Empty;
        public string SelectionToken { get; set; } = string.Empty;
    }

    [TestMethod]
    public async Task SerialConsoleBlocksRemotePipesAndUnboundLocalPipes()
    {
        Assert.Throws<UnauthorizedAccessException>(() => SerialConsoleSessions.ValidateLocalPipePath(@"\\attacker.local\pipe\steal_ntlm"));
        Assert.Throws<ArgumentException>(() => SerialConsoleSessions.ValidateLocalPipePath(@"\\.\pipe\..\docker_engine"));
        Assert.AreEqual("vm-com1", SerialConsoleSessions.ValidateLocalPipePath(@"\\.\pipe\vm-com1"));

        var objects = new ApiObjects();
        var (clientStream, vmStream) = LoopbackDuplexStream.CreatePair();
        Guid vmId = Guid.NewGuid();
        var serialSessions = new SerialConsoleSessions(
            objects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new VmSerialPort { PortNumber = 1, Name = "COM 1", PipePath = @"\\.\pipe\vm-bound-com1" }])),
            (_, _, _) => Task.FromResult<Stream>(clientStream));
        var tools = new ConsoleSerialTools(serialSessions, static () => { });

        // Rejects explicit pipe that is not bound to target VM (prevents arbitrary privileged local pipe access).
        var unbound = ToolReply.Normalize(await tools.Connect(vmId, portNumber: 1, pipePath: @"\\.\pipe\docker_engine"));
        Assert.IsTrue(unbound.IsError);
        Assert.AreEqual("AccessDenied", unbound.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

        // Accepts explicit pipe matching VM's configured COM pipe.
        var ok = ToolReply.Normalize(await tools.Connect(vmId, portNumber: 1, pipePath: "vm-bound-com1"));
        Assert.IsFalse(ok.IsError == true);
        Guid sessionId = ok.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("serialSessionId").GetGuid();
        var longSend = ToolReply.Normalize(await tools.Send(sessionId, new string('a', 65537)));
        Assert.AreEqual("InvalidArgument", longSend.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        await tools.Disconnect(sessionId);
        await vmStream.DisposeAsync();
    }

    [TestMethod]
    public async Task TempIsoBlocksUncAdsInvalidLabelsAndReflectionBypass()
    {
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            string shareDir = Path.Combine(tempRoot, "share");
            Directory.CreateDirectory(shareDir);
            string okFile = Path.Combine(shareDir, "note.txt");
            File.WriteAllText(okFile, "ok");

            var objects = new ApiObjects();
            var deliveries = new TempIsoDeliveries(
                objects,
                Path.Combine(tempRoot, "isos"),
                (_, isoPath, _) => File.WriteAllBytes(isoPath, [1, 2, 3]),
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok([new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }])),
                (_, _, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)),
                allowedSourceRoots: [shareDir]);
            var isoTools = new VmIsoTools(deliveries, static () => { });
            Guid vmId = Guid.NewGuid();

            // UNC path -> blocked (prevents SMB NTLM leak).
            var unc = ToolReply.Normalize(await isoTools.MountFiles(vmId, [@"\\10.0.0.1\share\evil.txt"]));
            Assert.IsTrue(unc.IsError);
            Assert.AreEqual("AccessDenied", unc.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

            // NTFS Alternate Data Stream -> blocked.
            var ads = ToolReply.Normalize(await isoTools.MountFiles(vmId, [okFile + ":hidden"]));
            Assert.IsTrue(ads.IsError);
            Assert.AreEqual("AccessDenied", ads.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

            // Invalid volume label -> blocked.
            var badLabel = ToolReply.Normalize(await isoTools.MountFiles(vmId, [okFile], "BAD LABEL;DROP"));
            Assert.IsTrue(badLabel.IsError);
            Assert.AreEqual("InvalidArgument", badLabel.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

            // Protected system process (PID 4) is treated as alive even when non-admin OpenProcess returns Access Denied (Win32 error 5).
            Assert.IsTrue(TempIsoDeliveries.IsProcessSignatureAlive("4"));

            // PID marker file must be pre-written atomically before buildIso runs so concurrent sweeps never delete an in-flight ISO.
            bool pidExistedDuringBuild = false;
            var prePidDeliveries = new TempIsoDeliveries(
                objects,
                Path.Combine(tempRoot, "isos-prepid"),
                (_, isoPath, _) =>
                {
                    pidExistedDuringBuild = File.Exists(isoPath + ".pid");
                    File.WriteAllBytes(isoPath, [1, 2, 3]);
                },
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok([new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }])),
                (_, _, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)),
                allowedSourceRoots: [shareDir]);
            var mounted = await prePidDeliveries.MountFilesAsync(vmId, [okFile], "PREPID", CancellationToken.None);
            Assert.IsTrue(pidExistedDuringBuild);
            await prePidDeliveries.EjectAsync(mounted.DeliveryId);

            // IsoBuilderService direct Core reflection must be blocked when ISO sandbox is configured.
            var catalog = new ApiCatalog();
            var sandboxLaunch = McpLaunchOptions.Parse(["--allowed-iso-paths", shareDir]);
            var policy = new ApiPolicy(catalog, sandboxLaunch);
            var buildIsoMethod = typeof(IsoBuilderService).GetMethod(nameof(IsoBuilderService.BuildUdfIso))!;
            Assert.IsFalse(policy.Visible(buildIsoMethod));
            Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(buildIsoMethod));
        }
        finally
        {
            TestStorage.Delete(tempRoot);
        }
    }

    [TestMethod]
    public async Task VmAllowlistEnforcesScopeBlocksReflectionBypassAndPreventsReDoS()
    {
        Guid allowedVm = Guid.NewGuid();
        Guid namedSandboxVm = Guid.NewGuid();
        Guid prodVm = Guid.NewGuid();

        var names = new Dictionary<Guid, string>
        {
            [allowedVm] = "Special-Allowed",
            [namedSandboxVm] = "Sandbox-Win11-01",
            [prodVm] = "Prod-Database-01"
        };

        // ReDoS protection on wildcard patterns.
        Assert.Throws<ArgumentException>(() => VmScopeGuard.ValidateWildcardPattern("a*b*c*d*e*f*g*h*i*j"));
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--vm-allowlist", new string('a', 140)]));

        var launch = McpLaunchOptions.Parse(["--vm-allowlist", $"{allowedVm:D},Sandbox-*"]);
        Assert.IsTrue(launch.HasVmAllowlist);

        var guard = new VmScopeGuard(launch.VmAllowlist, (id, _) => Task.FromResult(names.TryGetValue(id, out string? n) ? n : null));
        await guard.DemandVmIdAsync(allowedVm);
        await guard.DemandVmIdAsync(namedSandboxVm);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => guard.DemandVmIdAsync(prodVm));

        guard.DemandVmName("Sandbox-New-02");
        Assert.Throws<UnauthorizedAccessException>(() => guard.DemandVmName("Prod-New-02"));

        // Scoped KVP tool rejects non-allowlisted VM.
        var kvp = new VmKvpTools(new FakeKvpBridge(prodVm, [], [], []), static () => { }, guard);
        var deniedKvp = ToolReply.Normalize(await kvp.Read(prodVm));
        Assert.IsTrue(deniedKvp.IsError);
        Assert.AreEqual("AccessDenied", deniedKvp.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

        // ApiPolicy blocks VM/Device/Console/Utility reflection (including VmcxEditSession) and host writes under --vm-allowlist,
        // while keeping read-only host diagnostics accessible.
        var catalog = new ApiCatalog();
        var policy = new ApiPolicy(catalog, launch);
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(VmPowerService).GetMethods().First(m => m.Name == nameof(VmPowerService.ExecuteControlActionAsync))));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(ExHyperV.Vmcx.VmcxDocument).GetMethod(nameof(ExHyperV.Vmcx.VmcxDocument.Read))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(ArpSnoopService).GetMethod(nameof(ArpSnoopService.Start))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(VmGroupService).GetMethod(nameof(VmGroupService.ReadAsync))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HostSystemInfoService).GetMethod(nameof(HostSystemInfoService.TryReadVmMemoryNodePlacements))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HyperVSwitchService).GetMethod(nameof(HyperVSwitchService.GetNetworkInfoAsync))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HyperVSwitchService).GetMethod(nameof(HyperVSwitchService.GetFullSwitchNetworkStateAsync))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HostCpuGroupService).GetMethod(nameof(HostCpuGroupService.GetAllAsync))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HostCpuGroupService).GetMethod(nameof(HostCpuGroupService.GetAsync))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HostCpuThreadMonitorService).GetMethod(nameof(HostCpuThreadMonitorService.SampleAsync))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HostCpuThreadMonitorService).GetConstructor(Type.EmptyTypes)!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HyperVCpuMonitorService).GetMethod(nameof(HyperVCpuMonitorService.GetCpuUsage))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HyperVCpuMonitorService).GetConstructor(Type.EmptyTypes)!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(HostDiskService).GetMethod(nameof(HostDiskService.GetHostDisksAsync))!));
        policy.Demand(typeof(HyperVCpuMonitorService).GetMethod(nameof(HyperVCpuMonitorService.GetCoreType))!);
        policy.Demand(typeof(HostSystemInfoService).GetMethod(nameof(HostSystemInfoService.GetSystemInfoAsync))!);
    }

    [TestMethod]
    public async Task HostDisksRedactsForeignVmNamesUnderVmAllowlistAsync()
    {
        Guid allowedVm = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [allowedVm] = "Special-Allowed" };
        var launch = McpLaunchOptions.Parse(["--vm-allowlist", $"{allowedVm:D},Sandbox-*"]);
        var guard = new VmScopeGuard(launch.VmAllowlist, (id, _) => Task.FromResult(names.TryGetValue(id, out string? n) ? n : null));

        string assignedTemplate = ExHyperV.Properties.Resources.Storage_DiskStatus_Assigned;
        string systemStatus = ExHyperV.Properties.Resources.Storage_DiskStatus_System;
        HostDiskInfo MakeDisk(int number, string status, bool passthrough = false) => new()
        {
            Number = number,
            FriendlyName = $"Disk {number}",
            SizeGiB = 100,
            SizeBytes = 100L * 1024 * 1024 * 1024,
            UniqueId = $"id-{number}",
            SerialNumber = $"ser-{number}",
            Status = status,
            IsOffline = false,
            UsedBytes = 0,
            VolumePaths = [],
            CanPassthrough = passthrough
        };

        var disks = new[]
        {
            MakeDisk(0, systemStatus),
            MakeDisk(1, string.Format(assignedTemplate, "Special-Allowed")),
            MakeDisk(2, string.Format(assignedTemplate, "Sandbox-01")),
            MakeDisk(3, string.Format(assignedTemplate, "Prod-Database-01")),
            MakeDisk(4, "Ready", passthrough: true)
        };

        var scoped = await ServerAndHostTools.RedactAssignedDiskStatusesAsync(disks, guard);
        Assert.AreEqual(5, scoped.Count);
        Assert.AreEqual(systemStatus, scoped[0].Status);
        StringAssert.Contains(scoped[1].Status, "Special-Allowed");
        StringAssert.Contains(scoped[2].Status, "Sandbox-01");
        Assert.IsFalse(scoped[3].Status.Contains("Prod-Database-01", StringComparison.Ordinal));
        Assert.AreEqual(string.Format(assignedTemplate, ExHyperV.Mcp.Localization.L.Get("Scope_RestrictedVmName")), scoped[3].Status);
        Assert.AreEqual("Ready", scoped[4].Status);
    }

    [TestMethod]
    public async Task OcrCjkJoiningCompatibilityMatchingAndMultiSlotFrameCachingWork()
    {
        // 1. CJK words join cleanly without artificial spaces while Latin words keep spaces.
        ConsoleOcrWord[] cjkWords =
        [
            new("回", 10, 10, 12, 16, 10, 10, 12, 16, 16, 18),
            new("收", 23, 10, 12, 16, 23, 10, 12, 16, 29, 18),
            new("站", 36, 10, 12, 16, 36, 10, 12, 16, 42, 18)
        ];
        Assert.AreEqual("回收站", ConsoleVisualDetector.JoinOcrWords(cjkWords, 16));

        ConsoleOcrWord[] latinWords =
        [
            new("Run", 10, 10, 26, 16, 10, 10, 26, 16, 23, 18),
            new("Dialog", 42, 10, 44, 16, 42, 10, 44, 16, 64, 18)
        ];
        Assert.AreEqual("Run Dialog", ConsoleVisualDetector.JoinOcrWords(latinWords, 16));

        // 2. Fullwidth/halfwidth compatibility normalization matches cleanly.
        Assert.IsTrue(ConsoleVisualDetector.MatchesLiteralText("打开（O）：", "打开(O):", exact: true, ignoreSpaces: true));
        Assert.IsTrue(ConsoleVisualDetector.ContainsLiteralText("设置　选项：", "选项:", ignoreSpaces: true));

        // 3. Multi-slot per-frame OCR cache avoids re-running OCR across alternating crops on the same frame.
        int calls = 0;
        var countingEngine = new CountingFakeOcrEngine(() => Interlocked.Increment(ref calls));
        var conn = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(1024, 768, 1); }
        };
        var objects = new ApiObjects();
        var sessions = new ConsoleSessions(objects, (_, _) => conn);
        var session = await sessions.ConnectAsync(new ConsoleConnectionOptions { VmId = Guid.NewGuid() }, ConsoleService.RdpBasicBackendId, 1000, CancellationToken.None);

        var cropA = new ConsoleCropRect(0, 0, 200, 100);
        var cropB = new ConsoleCropRect(700, 700, 300, 68);
        await session.RecognizeOcrAsync(countingEngine, null, null, includeWords: true);
        await session.RecognizeOcrAsync(countingEngine, cropA, null, includeWords: true);
        await session.RecognizeOcrAsync(countingEngine, cropB, null, includeWords: true);
        Assert.AreEqual(3, calls);

        // Re-querying all three on the exact same frame sequence must hit cache with zero extra calls.
        await session.RecognizeOcrAsync(countingEngine, null, null, includeWords: false);
        await session.RecognizeOcrAsync(countingEngine, cropA, null, includeWords: true);
        await session.RecognizeOcrAsync(countingEngine, cropB, null, includeWords: true);
        Assert.AreEqual(3, calls);

        // Advancing frame sequence invalidates old frame cache.
        conn.EmitPatternFrame(1024, 768, 2);
        await session.RecognizeOcrAsync(countingEngine, null, null, includeWords: false);
        Assert.AreEqual(4, calls);

        await sessions.DisconnectAsync(session.SessionId);
    }

    private sealed class CountingFakeOcrEngine(Action onCall) : IConsoleOcrEngine
    {
        public Task<ConsoleOcrResult> RecognizeAsync(
            ConsoleFrame frame,
            ConsoleCropRect? crop = null,
            string? languageTag = null,
            bool includeWords = true,
            CancellationToken cancellationToken = default)
        {
            onCall();
            int cx = crop?.X ?? 0;
            int cy = crop?.Y ?? 0;
            int cw = crop?.Width ?? frame.Width;
            int ch = crop?.Height ?? frame.Height;
            return Task.FromResult(new ConsoleOcrResult("en-US", ["en-US"], frame.Width, frame.Height, cx, cy, cw, ch, frame.Sequence, "OK", []));
        }
    }

    [TestMethod]
    public async Task VmAllowlistFailClosedAndBlocksAllCrossVmToolsAndCoreApis()
    {
        // Fail-closed CLI validation.
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--vm-allowlist", ""]));
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--vm-allowlist", " , ; "]));
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--vm-allowlist", Guid.Empty.ToString("D")]));

        Guid allowedVm = Guid.NewGuid();
        Guid blockedVm = Guid.NewGuid();
        var launch = McpLaunchOptions.Parse(["--vm-allowlist", allowedVm.ToString("D")]);

        // Core API reflection blocks for HostCpuGroupService, CoreDiagnostics, SharedBackgroundServices.
        var catalog = new ApiCatalog();
        var policy = new ApiPolicy(catalog, launch);
        foreach (MemberInfo member in new MemberInfo[]
        {
            typeof(HostCpuGroupService).GetMethod(nameof(HostCpuGroupService.GetAllAsync))!,
            typeof(HostCpuGroupService).GetMethod(nameof(HostCpuGroupService.GetAsync))!,
            typeof(CoreDiagnostics).GetEvent(nameof(CoreDiagnostics.Reported))!,
            typeof(SharedBackgroundServices).GetMethod(nameof(SharedBackgroundServices.ShutdownAsync))!
        })
        {
            Assert.IsFalse(policy.Visible(member), $"{member.DeclaringType?.Name}.{member.Name}");
            Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(member), $"{member.DeclaringType?.Name}.{member.Name}");
        }

        var guard = new VmScopeGuard(launch.VmAllowlist);
        string scopeErr = L.Get("Scope_VmNotAllowed");

        // ConsoleSessionTools.Connect
        var consoleObjects = new ApiObjects();
        var consoleSessions = new ConsoleSessions(consoleObjects, (_, _) => new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, false, false));
        var suite = new ConsoleToolSuite(consoleSessions, scopeGuard: guard);
        var deniedConsole = ToolReply.Normalize(await suite.Session.Connect(blockedVm, includeScreenshot: false));
        Assert.AreEqual("AccessDenied", deniedConsole.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        Assert.AreEqual(scopeErr, deniedConsole.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());

        // ConsoleSerialTools.Connect
        var serialSessions = new SerialConsoleSessions(
            consoleObjects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([])),
            (_, _, _) => throw new InvalidOperationException("should not connect"));
        var serialTools = new ConsoleSerialTools(serialSessions, static () => { }, guard);
        var deniedSerial = ToolReply.Normalize(await serialTools.Connect(blockedVm));
        Assert.AreEqual("AccessDenied", deniedSerial.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        Assert.AreEqual(scopeErr, deniedSerial.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());

        // VmIsoTools.MountFiles
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            var deliveries = new TempIsoDeliveries(
                consoleObjects,
                Path.Combine(tempRoot, "iso"),
                (_, _, _) => { },
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok([])),
                (_, _, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)));
            var isoTools = new VmIsoTools(deliveries, static () => { }, guard);
            var deniedIso = ToolReply.Normalize(await isoTools.MountFiles(blockedVm, [Path.Combine(tempRoot, "a.txt")]));
            Assert.AreEqual("AccessDenied", deniedIso.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
            Assert.AreEqual(scopeErr, deniedIso.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());
        }
        finally
        {
            TestStorage.Delete(tempRoot);
        }

        // VmCheckpointTools
        var cpCoord = new VmCheckpointCoordinator(
            _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
            _ => Task.FromResult(ApiResponse<List<CheckpointNode>>.Ok([])),
            _ => Task.FromResult(ApiResponse.Ok()),
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _) => Task.FromResult(ApiResponse.Ok()));
        var cpTools = new VmCheckpointTools(cpCoord, static () => { }, guard);
        foreach (var reply in new[]
        {
            ToolReply.Normalize(await cpTools.List(blockedVm)),
            ToolReply.Normalize(await cpTools.Create(blockedVm, "cp")),
            ToolReply.Normalize(await cpTools.Apply(blockedVm, "cp-1")),
            ToolReply.Normalize(await cpTools.Delete(blockedVm, "cp-1"))
        })
        {
            Assert.AreEqual("AccessDenied", reply.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
            Assert.AreEqual(scopeErr, reply.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());
        }

        // VmKvpTools
        var kvpTools = new VmKvpTools(new FakeKvpBridge(blockedVm, [], [], []), static () => { }, guard);
        foreach (var reply in new[]
        {
            ToolReply.Normalize(await kvpTools.Read(blockedVm)),
            ToolReply.Normalize(await kvpTools.Set(blockedVm, new() { ["k"] = "v" })),
            ToolReply.Normalize(await kvpTools.Remove(blockedVm, ["k"]))
        })
        {
            Assert.AreEqual("AccessDenied", reply.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
            Assert.AreEqual(scopeErr, reply.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());
        }

        // GpuTools (Assignments & session Status scoped by VmScopeGuard)
        using var query = new VmQueryService();
        var gpuService = new VmGpuService(query);
        var gpuSessions = new GpuSessions(new ApiObjects());
        var gpuTools = new GpuTools(gpuSessions, gpuService, query, guard);
        var deniedGpuAssign = ToolReply.Normalize(await gpuTools.Assignments(blockedVm));
        Assert.AreEqual("AccessDenied", deniedGpuAssign.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

        var dummyGpu = (HostGpuInfo)RuntimeHelpers.GetUninitializedObject(typeof(HostGpuInfo));
        var gpuSession = new GpuDeploymentSession(blockedVm, "BlockedVM", dummyGpu, gpuService, query, GpuDeploymentMode.AddWithoutDrivers);
        var snap = gpuSessions.Add(gpuSession);
        var deniedGpuStatus = ToolReply.Normalize(await gpuTools.Status(snap.SessionId));
        Assert.AreEqual("AccessDenied", deniedGpuStatus.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        Assert.AreEqual(scopeErr, deniedGpuStatus.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());
    }

    [TestMethod]
    public void EveryToolClassAcceptingVmIdDeclaresVmScopeGuardConstructorParameter()
    {
        var toolTypes = typeof(ToolRegistry).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .ToArray();
        Assert.IsTrue(toolTypes.Length > 0);

        foreach (Type toolType in toolTypes)
        {
            bool acceptsVmId = toolType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
                .Any(m => m.GetParameters().Any(p =>
                    string.Equals(p.Name, "vmId", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Name, "vmIds", StringComparison.OrdinalIgnoreCase)));
            if (!acceptsVmId) continue;

            bool hasScopeGuardCtor = toolType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(VmScopeGuard)));
            Assert.IsTrue(hasScopeGuardCtor, $"{toolType.Name} exposes vmId/vmIds tool parameters and must accept VmScopeGuard in its public constructor.");
        }
    }

    [TestMethod]
    public async Task AllowedIsoPathsBlocksEmptyPathsTrailingDotsCompactPrefixesNestedJunctionDirsAndGpuBundle()
    {
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            string shareDir = Path.Combine(tempRoot, "iso");
            string secretDir = Path.Combine(tempRoot, "secret");
            Directory.CreateDirectory(shareDir);
            Directory.CreateDirectory(secretDir);
            File.WriteAllText(Path.Combine(shareDir, "allowed.txt"), "ok");
            File.WriteAllText(Path.Combine(secretDir, "id_rsa"), "TOP_SECRET");

            // Empty and whitespace Path in VmCreationParameters must throw UnauthorizedAccessException under sandbox.
            Assert.Throws<UnauthorizedAccessException>(() =>
                LocalFilePaths.NormalizeModel(new VmCreationParameters { Path = "" }, [shareDir]));
            Assert.Throws<UnauthorizedAccessException>(() =>
                LocalFilePaths.NormalizeModel(new VmCreationParameters { Path = "   " }, [shareDir]));

            // Trailing dot under non-existent parent directory must throw UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() =>
                LocalFilePaths.ValidateIsoSource(Path.Combine(shareDir, "newdir", "bad."), [shareDir]));

            // Compact prefix sibling directory (C:\iso2\a.iso vs C:\iso) must throw UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() =>
                LocalFilePaths.ValidateIsoSource(@"C:\iso2\a.iso", [@"C:\iso"]));

            // Directory source containing nested mklink /J junction must NOT stage or leak secret files.
            string nestedJunction = Path.Combine(shareDir, "nested-link");
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{nestedJunction}\" \"{secretDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!)
            {
                await mklink.WaitForExitAsync();
                Assert.AreEqual(0, mklink.ExitCode);
            }

            try
            {
                bool leakedSecret = false;
                var objects = new ApiObjects();
                var drives = new List<VmStorageAttachment>
                {
                    new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }
                };
                var deliveries = new TempIsoDeliveries(
                    objects,
                    Path.Combine(tempRoot, "out-isos"),
                    (stage, isoPath, _) =>
                    {
                        if (Directory.EnumerateFiles(stage, "id_rsa", SearchOption.AllDirectories).Any())
                            leakedSecret = true;
                        File.WriteAllBytes(isoPath, [1, 2, 3]);
                    },
                    _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(drives.ToList())),
                    (_, drive, path) => { drive.PathOrDiskNumber = path; drive.DiskType = string.IsNullOrEmpty(path) ? "Empty" : "Virtual"; return Task.FromResult(ApiResponse.Ok()); },
                    (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                    (_, _) => Task.FromResult(ApiResponse.Ok()),
                    (_, _) => Task.FromResult((2, true)),
                    allowedSourceRoots: [shareDir]);

                var mounted = await deliveries.MountFilesAsync(Guid.NewGuid(), [shareDir], "DIRTEST", CancellationToken.None);
                Assert.IsFalse(leakedSecret, "Nested junction inside a packaged directory must never leak files outside allowed roots.");
                Assert.AreEqual(1, mounted.FileCount);
                await deliveries.EjectAsync(mounted.DeliveryId);
            }
            finally
            {
                if (Directory.Exists(nestedJunction)) Directory.Delete(nestedJunction, recursive: false);
            }

            // GpuTools.InspectLinuxBundle rejects paths outside --allowed-iso-paths with AccessDenied.
            using var query = new VmQueryService();
            var gpuTools = new GpuTools(new GpuSessions(new ApiObjects()), new VmGpuService(query), query, launch: McpLaunchOptions.Parse(["--allowed-iso-paths", shareDir]));
            var deniedBundle = ToolReply.Normalize(await gpuTools.InspectLinuxBundle(Path.Combine(secretDir, "bundle.zip")));
            Assert.IsTrue(deniedBundle.IsError == true);
            Assert.AreEqual("AccessDenied", deniedBundle.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        }
        finally
        {
            TestStorage.Delete(tempRoot);
        }
    }

    [TestMethod]
    public async Task ReadOnlyGuardsBlockCrossProcessTaskReleaseSerialClearAndDirectManagedHandleRelease()
    {
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. --access read server_task_release refuses to delete another exited process's task file.
            string tasksDir = Path.Combine(tempRoot, "tasks");
            string otherTaskId;
            using (var exitedProcessStore = new PersistentTaskStore(tasksDir))
            {
                var task = await exitedProcessStore.CreateTaskAsync();
                await exitedProcessStore.SetCompletedAsync(task.TaskId, JsonSerializer.SerializeToElement(new { ok = true }));
                otherTaskId = task.TaskId;
            }

            using var journal = new InvocationJournal(Path.Combine(tempRoot, "journal"));
            using var readOnlyStore = new PersistentTaskStore(tasksDir);
            var serverTools = new ServerAndHostTools(McpLaunchOptions.Parse(["--access", "read"]), journal, readOnlyStore);
            Assert.Throws<UnauthorizedAccessException>(() => serverTools.ReleaseTask(otherTaskId, verified: true));
            Assert.IsTrue(File.Exists(Path.Combine(tasksDir, otherTaskId + ".json")));

            // 2. console_serial_read(clear: true) is blocked in --access read mode while clear: false succeeds.
            var objects = new ApiObjects();
            var (clientStream, vmStream) = LoopbackDuplexStream.CreatePair();
            var serialSessions = new SerialConsoleSessions(
                objects,
                _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new VmSerialPort { PortNumber = 1, Name = "COM 1", PipePath = @"\\.\pipe\ro-com1" }])),
                (_, _, _) => Task.FromResult<Stream>(clientStream));
            var serialSession = await serialSessions.ConnectAsync(Guid.NewGuid(), 1, null, 1000, CancellationToken.None);
            var roSerialTools = new ConsoleSerialTools(serialSessions, static () => { }, launch: McpLaunchOptions.Parse(["--access", "read"]));
            var blockedClear = ToolReply.Normalize(await roSerialTools.Read(serialSession.SerialSessionId, clear: true));
            Assert.IsTrue(blockedClear.IsError == true);
            Assert.AreEqual("AccessDenied", blockedClear.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
            Assert.AreEqual(L.Get("Con_SerialClearReadOnlyBlocked"), blockedClear.StructuredContent.Value.GetProperty("error").GetProperty("message").GetString());

            var allowedRead = ToolReply.Normalize(await roSerialTools.Read(serialSession.SerialSessionId, clear: false));
            Assert.IsFalse(allowedRead.IsError == true);

            // 3. core_object_release refuses to directly release ManagedConsoleSession and ManagedTempIsoDelivery handles.
            var fakeConn = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, false, false)
            {
                OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(640, 480, 1); }
            };
            var consoleSessions = new ConsoleSessions(objects, (_, _) => fakeConn);
            var consoleSession = await consoleSessions.ConnectAsync(new ConsoleConnectionOptions { VmId = Guid.NewGuid() }, ConsoleService.RdpBasicBackendId, 1000, CancellationToken.None);

            string isoSrc = Path.Combine(tempRoot, "f.txt");
            File.WriteAllText(isoSrc, "data");
            var drives = new List<VmStorageAttachment>
            {
                new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }
            };
            var deliveries = new TempIsoDeliveries(
                objects,
                Path.Combine(tempRoot, "isos"),
                (_, isoPath, _) => File.WriteAllBytes(isoPath, [1, 2, 3]),
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(drives.ToList())),
                (_, drive, path) => { drive.PathOrDiskNumber = path; drive.DiskType = string.IsNullOrEmpty(path) ? "Empty" : "Virtual"; return Task.FromResult(ApiResponse.Ok()); },
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)));
            var delivery = await deliveries.MountFilesAsync(Guid.NewGuid(), [isoSrc], "ROTEST", CancellationToken.None);

            var catalog = new ApiCatalog();
            var codec = new ApiCodec(catalog, objects);
            var apiTools = new ApiTools(catalog, objects, codec, new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance), new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"])));

            var releaseConsole = ToolReply.Normalize(await apiTools.Release(consoleSession.SessionId));
            Assert.IsTrue(releaseConsole.IsError == true);
            Assert.Contains("console_disconnect", releaseConsole.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);

            var releaseIso = ToolReply.Normalize(await apiTools.Release(delivery.DeliveryId));
            Assert.IsTrue(releaseIso.IsError == true);
            Assert.Contains("vm_iso_eject_files", releaseIso.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);

            // Cleanup via dedicated coordinators succeeds.
            await deliveries.EjectAsync(delivery.DeliveryId);
            await consoleSessions.DisconnectAsync(consoleSession.SessionId);
            await serialSessions.DisconnectAsync(serialSession.SerialSessionId);
            await vmStream.DisposeAsync();
        }
        finally
        {
            TestStorage.Delete(tempRoot);
        }
    }
}
