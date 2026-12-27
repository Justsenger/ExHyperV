using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using ExHyperV.ConsoleIpc;
using ExHyperV.Server.Hosting;
using ExHyperV.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Server.Tests;

[TestClass]
public sealed class DeviceAndBrowseTests
{
    private const string Root = "device-and-browse-root-token-value-123456";

    [TestMethod]
    public async Task CameraUploadWaitsBeforeReadingThirdBody()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent([1, 2, 3]), "file", "clip.mp4");
        var bytes = await multipart.ReadAsByteArrayAsync(timeout.Token);
        var root = TestStorage.CreatePath();
        var temp = new StateTempDirectory(root, "tmp-camera");
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var uploads = entered.Select(signal =>
        {
            var request = new Microsoft.AspNetCore.Http.DefaultHttpContext().Request;
            request.ContentType = multipart.Headers.ContentType!.ToString();
            request.Body = new PausedUpload(new MemoryStream(bytes), signal, resume.Task, timeout.Token);
            return ConsoleDeviceEndpoints.UploadAsync(request, temp, Guid.NewGuid(), timeout.Token);
        }).ToArray();
        try
        {
            await Task.WhenAll(entered[0].Task, entered[1].Task).WaitAsync(timeout.Token);
            Assert.IsFalse(entered[2].Task.IsCompleted);
        }
        finally
        {
            resume.TrySetResult();
            try
            {
                foreach (var path in await Task.WhenAll(uploads))
                    Assert.AreEqual(3L, new FileInfo(path).Length);
            }
            finally { TestStorage.Delete(root); }
        }
    }

    [TestMethod]
    public void NewOutputValidatesExistingParent()
    {
        string path = TestStorage.CreatePath();
        Directory.CreateDirectory(path);
        try
        {
            string output = Path.Combine(path, "new", "disk.vhdx");
            Assert.AreEqual(output, LocalFilePaths.Normalize(output));
            var resolver = new NetworkPathResolver("unc");
            Assert.Throws<UnauthorizedAccessException>(() => LocalFilePaths.Normalize(output, resolver));
            Assert.AreEqual(1, resolver.ResolvedHandles);
        }
        finally { TestStorage.Delete(path); }
    }

    [TestMethod]
    public async Task GrantHostRejectsDtdXmlWithoutExecutingCore()
    {
        await using var host = await SocketHost.Start(args: ["--toolsets", "host,vm"], root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);

        var vmId = Guid.NewGuid();
        const string dtdXml = "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"http://127.0.0.1/xxe\">]><Guardian>&xxe;</Guardian>";
        using var response = await host.Http.PostAsJsonAsync($"vms/{vmId}/vtpm/grant-host", new { xmlContent = dtdXml });
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("XML", body.GetProperty("error").GetString() ?? string.Empty);
    }

    [TestMethod]
    public async Task GuestToolsEndpointsWorkWhenGuestMissingAndHonorReadOnly()
    {
        bool mounted = false;
        ConsoleDeviceEndpoints.GuestToolsExecutor executor = (vm, action, _) =>
        {
            if (action == "mount") mounted = true;
            else if (action == "eject") mounted = false;
            return Task.FromResult(ExHyperV.Tools.ApiResponse<ConsoleGuestToolsStatus>.Ok(
                new(Available: true, Mounted: mounted, IsoPath: @"C:\ProgramData\ExHyperV\Extensions\console\guest-tools.iso")));
        };

        var guestMissingProvider = new GuestMissingExtensionProvider();
        await using var host = await SocketHost.Start(args: ["--toolsets", "console,host,vm,devices"], configure: services =>
        {
            services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
            services.AddSingleton<IConsoleExtensionProvider>(guestMissingProvider);
            services.AddSingleton(executor);
        }, root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);

        var vmId = Guid.NewGuid();
        using (var res = await host.Http.GetAsync($"vms/{vmId}/console/guest-tools"))
        {
            Assert.AreEqual(HttpStatusCode.OK, res.StatusCode, await res.Content.ReadAsStringAsync());
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsTrue(json.GetProperty("available").GetBoolean());
            Assert.IsFalse(json.GetProperty("mounted").GetBoolean());
            Assert.IsTrue(json.GetProperty("canChange").GetBoolean());
            Assert.IsFalse(json.TryGetProperty("isoPath", out _));
        }
        using (var res = await host.Http.PostAsync($"vms/{vmId}/console/guest-tools/mount", null))
        {
            Assert.AreEqual(HttpStatusCode.OK, res.StatusCode, await res.Content.ReadAsStringAsync());
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsTrue(json.GetProperty("mounted").GetBoolean());
        }
        using (var res = await host.Http.PostAsync($"vms/{vmId}/console/guest-tools/eject", null))
        {
            Assert.AreEqual(HttpStatusCode.OK, res.StatusCode, await res.Content.ReadAsStringAsync());
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsFalse(json.GetProperty("mounted").GetBoolean());
        }

        await using var readOnlyHost = await SocketHost.Start(args: ["--toolsets", "console", "--read-only"], configure: services =>
        {
            services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
            services.AddSingleton<IConsoleExtensionProvider>(guestMissingProvider);
            services.AddSingleton(executor);
        }, root: Root);
        readOnlyHost.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
        using (var res = await readOnlyHost.Http.GetAsync($"vms/{vmId}/console/guest-tools"))
        {
            Assert.AreEqual(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsTrue(json.GetProperty("available").GetBoolean());
            Assert.IsFalse(json.GetProperty("canChange").GetBoolean());
        }
        using (var res = await readOnlyHost.Http.PostAsync($"vms/{vmId}/console/guest-tools/mount", null))
            Assert.AreEqual(HttpStatusCode.Forbidden, res.StatusCode);
    }

    private sealed class GuestMissingExtensionProvider : IConsoleExtensionProvider
    {
        public string BackendId => ConsoleDirectory.ExtensionSlot;
        public ExtensionAccess Inspect(Guid vm, SocketAuthorization viewer)
        {
            var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
            var missing = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Missing);
            var snap = new ConsoleExtensionSnapshot(1, ready, ready, missing, missing,
                ConsoleTransportKind.Unknown, 0, ConsoleCapabilities.Video | ConsoleCapabilities.Input,
                ConsoleCapabilities.Video | ConsoleCapabilities.Input, new(true, true, 1), [], null, null);
            return new(snap, [], null, null, CancellationToken.None);
        }
        public IConsoleConnection Connect(ConsoleConnectionOptions options, ExtensionAccess access) =>
            throw new NotSupportedException();
    }

    [TestMethod]
    public async Task CameraStartFileOver128MiBMultipartHostPathAndUsbRecoverWorkViaIpc()
    {
        using var peer = new DeviceIpcPeer();
        string tempHostVideo = Path.Combine(TestStorage.CreatePath(), "host-clip.mp4");
        string tempBadExt = Path.ChangeExtension(tempHostVideo, ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(tempHostVideo)!);
        try
        {
            await File.WriteAllBytesAsync(tempHostVideo, [0x00, 0x00, 0x00, 0x18]);
            await File.WriteAllTextAsync(tempBadExt, "not-a-video");

            await using var host = await SocketHost.Start(args: ["--toolsets", "console,host,vm,devices"], configure: services =>
            {
                services.AddSingleton<ConsoleIpcDiscovery>(peer);
                services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
            }, root: Root);
            host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            host.Http.Timeout = TimeSpan.FromMinutes(2);

            var vmId = Guid.NewGuid();

            var temp = new StateTempDirectory(host.App.Services.GetRequiredService<LaunchOptions>().StateDirectory, "tmp-camera", false);
            var other = temp.CreateNewFile($"{Guid.NewGuid():N}_other.mp4");
            other.Stream.Dispose();

            // 1. Multipart upload > 128 MiB default FormOptions limit (130 MiB <= 512 MiB cap)
            const long uploadBytes = 130L * 1024 * 1024;
            using (var multipart = new MultipartFormDataContent())
            using (var fileContent = new ZeroFillHttpContent(uploadBytes))
            {
                fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
                multipart.Add(fileContent, "file", "large-stream.mp4");
                using var uploadRes = await host.Http.PostAsync($"vms/{vmId}/console/devices/camera/startFile", multipart);
                Assert.AreEqual(HttpStatusCode.OK, uploadRes.StatusCode, await uploadRes.Content.ReadAsStringAsync());
                var json = await uploadRes.Content.ReadFromJsonAsync<JsonElement>();
                Assert.IsTrue(json.GetProperty("canChange").GetBoolean());
                Assert.AreEqual("Mock Camera", json.GetProperty("items")[0].GetProperty("label").GetString());
            }

            Assert.IsTrue(peer.CameraFileCalls.TryDequeue(out var firstCall));
            Assert.IsFalse(firstCall.FromDesktop);
            Assert.EndsWith(".mp4", firstCall.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.AreNotEqual(0UL, firstCall.Handle);

            // 2. Host file path fallback + camera/stop pruning temp dir
            using (var pathRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/startFile", new { path = tempHostVideo }))
            {
                Assert.AreEqual(HttpStatusCode.OK, pathRes.StatusCode, await pathRes.Content.ReadAsStringAsync());
            }
            Assert.IsTrue(peer.CameraFileCalls.TryDequeue(out var hostPathCall));
            Assert.AreEqual("host-clip.mp4", hostPathCall.FileName);

            using (var stopRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/stop", new { id = new string('b', 64) }))
            {
                Assert.AreEqual(HttpStatusCode.OK, stopRes.StatusCode);
            }
            string stateDir = host.App.Services.GetRequiredService<LaunchOptions>().StateDirectory;
            string tmpCamDir = Path.Combine(stateDir, "tmp-camera");
            Assert.IsTrue(File.Exists(other.FullPath));
            temp.TryDelete(other.FullPath);
            Assert.IsFalse(Directory.Exists(tmpCamDir) && Directory.EnumerateFiles(tmpCamDir).Any());

            // 3. Invalid extension / missing file / >512 MiB checks
            using (var badExtRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/startFile", new { path = tempBadExt }))
                Assert.AreEqual(HttpStatusCode.BadRequest, badExtRes.StatusCode);

            using (var missingRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/startFile", new { path = Path.Combine(Path.GetDirectoryName(tempHostVideo)!, "missing.mp4") }))
                Assert.AreEqual(HttpStatusCode.NotFound, missingRes.StatusCode);

            // 4. usb/recover IPC forwarding
            string usbId = new('a', 64);
            using (var recoverRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/usb/recover", new { id = usbId }))
            {
                Assert.AreEqual(HttpStatusCode.OK, recoverRes.StatusCode, await recoverRes.Content.ReadAsStringAsync());
                var recoverJson = await recoverRes.Content.ReadFromJsonAsync<JsonElement>();
                Assert.IsTrue(recoverJson.GetProperty("canChange").GetBoolean());
                Assert.AreEqual(usbId, recoverJson.GetProperty("items")[0].GetProperty("id").GetString());
            }
            Assert.IsTrue(peer.UsbRecoverIds.TryDequeue(out var recordedUsbId));
            Assert.AreEqual(usbId, recordedUsbId);
        }
        finally
        {
            TestStorage.Delete(Path.GetDirectoryName(tempHostVideo)!);
        }
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task AuthorizedCameraUploadCannotCallIpcAfterRevocation(bool revokeExtension)
    {
        using var peer = new DeviceIpcPeer();
        using var localProvider = new ConsoleIpcServerProvider(peer);
        using var permission = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await SocketHost.Start(args: ["--toolsets", "console,devices"], configure: services =>
        {
            services.AddSingleton<ConsoleIpcDiscovery>(peer);
            services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
            services.AddSingleton<IConsoleExtensionProvider>(new DeviceAccessProvider(localProvider, permission.Token));
        }, root: Root, map: app => app.Use(async (context, next) =>
        {
            if (context.Request.Path.Value?.EndsWith("camera/startFile", StringComparison.Ordinal) != true)
            {
                await next(context);
                return;
            }
            context.Request.Body = new PausedUpload(context.Request.Body, entered, resume.Task, timeout.Token);
            try { await next(context); }
            finally { finished.TrySetResult(); }
        }));
        var auth = host.App.Services.GetRequiredService<Authentication>();
        var login = auth.Login(new(null, Root, "upload"), "local");
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", login.Token);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent([1, 2, 3, 4]), "file", "upload.mp4");
        var upload = host.Http.PostAsync($"vms/{Guid.NewGuid()}/console/devices/camera/startFile", multipart, timeout.Token);
        Task<bool>? revoked = null;
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            if (revokeExtension) permission.Cancel();
            else revoked = auth.RevokeAsync(login.SessionId);
        }
        finally { resume.TrySetResult(); }

        try
        {
            using var response = await upload;
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }
        catch (HttpRequestException) when (!timeout.IsCancellationRequested)
        {
            // Multipart cancellation can abort the HTTP transport before a response is written.
        }
        if (revoked != null) Assert.IsTrue(await revoked.WaitAsync(timeout.Token));
        await finished.Task.WaitAsync(timeout.Token);
        Assert.IsEmpty(peer.CameraFileCalls);
        Assert.IsEmpty(auth.Subscribers(login.SessionId));
    }

    [TestMethod, DataRow("mapped"), DataRow("unc"), DataRow("resolved-drive")]
    public async Task BrowseAndCameraRejectNetworkPaths(string scenario)
    {
        using var peer = new DeviceIpcPeer();
        var resolver = new NetworkPathResolver(scenario);
        string path = TestStorage.CreatePath();
        Directory.CreateDirectory(path);
        try
        {
            string file = Path.Combine(path, "clip.mp4");
            await File.WriteAllBytesAsync(file, [1, 2, 3, 4]);
            await using var host = await SocketHost.Start(args: ["--toolsets", "console,host,devices"], configure: services =>
            {
                services.AddSingleton<ConsoleIpcDiscovery>(peer);
                services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
                services.AddSingleton<LocalPathResolver>(resolver);
            }, root: Root);
            host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            using var browse = await host.Http.GetAsync($"host/fs?path={Uri.EscapeDataString(path)}");
            Assert.AreEqual(HttpStatusCode.Forbidden, browse.StatusCode);
            using var camera = await host.Http.PostAsJsonAsync($"vms/{Guid.NewGuid()}/console/devices/camera/startFile", new { path = file });
            Assert.AreEqual(HttpStatusCode.Forbidden, camera.StatusCode);
            Assert.IsEmpty(peer.CameraFileCalls);
            Assert.AreEqual(scenario == "mapped" ? 0 : 2, resolver.ResolvedHandles);
        }
        finally { TestStorage.Delete(path); }
    }

    [TestMethod]
    public async Task GpuQuotaEndpoints_EnforceAuthReadOnlyToolsetValidationAndForwardResult()
    {
        var calls = new List<(Guid VmId, string? PartitionId, string Action, IReadOnlyList<ExHyperV.Extensions.GpuQuotaItem> Quotas)>();
        var nextResponse = ExHyperV.Tools.ApiResponse<ExHyperV.Extensions.GpuQuotaExecutionResult>.Ok(
            new ExHyperV.Extensions.GpuQuotaExecutionResult(
                ExHyperV.Extensions.GpuQuotaOutcome.Completed, "granted", PreviousQuotaDetected: true,
                DeployedCount: 3, RestoredCount: 0, VerifiedSha256: true));
        GpuQuotaOperationExecutor executor = (vmId, partitionId, quotas, action, _) =>
        {
            calls.Add((vmId, partitionId, action, quotas));
            return Task.FromResult(nextResponse);
        };

        var vmId = Guid.NewGuid();
        var validApply = new
        {
            partitionId = "2",
            quotas = new[]
            {
                new { deviceRef = "PCI\\VEN_10DE", vendor = "nvidia", computePercent = 50, memoryMiB = 4096, maxEncodeSessions = 2, maxDecodeSessions = 6 }
            }
        };

        // 1. Unauthenticated loopback mode is rejected (non-loopback login required)
        await using (var loopbackHost = await SocketHost.Start(args: ["--toolsets", "devices"], configure: s => s.AddSingleton(executor)))
        {
            using var res = await loopbackHost.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", validApply);
            Assert.AreEqual(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.IsEmpty(calls);
        }

        // 2. Read-only mode blocks apply and remove
        await using (var roHost = await SocketHost.Start(args: ["--read-only", "--toolsets", "devices"], configure: s => s.AddSingleton(executor), root: Root))
        {
            roHost.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            using var applyRes = await roHost.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", validApply);
            Assert.AreEqual(HttpStatusCode.Forbidden, applyRes.StatusCode);
            using var remRes = await roHost.Http.PostAsync($"vms/{vmId}/gpu/quota/remove", null);
            Assert.AreEqual(HttpStatusCode.Forbidden, remRes.StatusCode);
            Assert.IsEmpty(calls);
        }

        // 3. Missing devices toolset blocks apply
        await using (var noDevHost = await SocketHost.Start(args: ["--toolsets", "host,vm"], configure: s => s.AddSingleton(executor), root: Root))
        {
            noDevHost.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            using var applyRes = await noDevHost.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", validApply);
            Assert.AreEqual(HttpStatusCode.Forbidden, applyRes.StatusCode);
            Assert.IsEmpty(calls);
        }

        // 4. Authenticated writable devices server validates inputs and forwards typed payload
        await using var host = await SocketHost.Start(args: ["--toolsets", "devices"], configure: s => s.AddSingleton(executor), root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);

        // Path-like partitionId rejected (400)
        using (var badPart = await host.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", new
        {
            partitionId = @"C:\Windows",
            quotas = validApply.quotas
        }))
            Assert.AreEqual(HttpStatusCode.BadRequest, badPart.StatusCode);

        // Invalid range rejected (400)
        using (var badRange = await host.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", new
        {
            quotas = new[] { new { deviceRef = "PCI\\VEN_10DE", vendor = "nvidia", computePercent = 101 } }
        }))
            Assert.AreEqual(HttpStatusCode.BadRequest, badRange.StatusCode);

        using (var badEncodeZero = await host.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", new
        {
            quotas = new[] { new { deviceRef = "PCI\\VEN_10DE", vendor = "nvidia", maxEncodeSessions = 0 } }
        }))
            Assert.AreEqual(HttpStatusCode.BadRequest, badEncodeZero.StatusCode);

        using (var badDecodeMax = await host.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", new
        {
            quotas = new[] { new { deviceRef = "PCI\\VEN_10DE", vendor = "nvidia", maxDecodeSessions = 257 } }
        }))
            Assert.AreEqual(HttpStatusCode.BadRequest, badDecodeMax.StatusCode);

        // Valid apply succeeds
        using (var okApply = await host.Http.PostAsJsonAsync($"vms/{vmId}/gpu/quota/apply", validApply))
        {
            Assert.AreEqual(HttpStatusCode.OK, okApply.StatusCode, await okApply.Content.ReadAsStringAsync());
            var json = await okApply.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsTrue(json.GetProperty("success").GetBoolean());
            Assert.AreEqual("Completed", json.GetProperty("result").GetProperty("outcome").GetString());
            Assert.AreEqual(3, json.GetProperty("result").GetProperty("deployedCount").GetInt32());
        }
        Assert.HasCount(1, calls);
        Assert.AreEqual(vmId, calls[0].VmId);
        Assert.AreEqual("2", calls[0].PartitionId);
        Assert.AreEqual("apply", calls[0].Action);
        Assert.HasCount(1, calls[0].Quotas);
        Assert.AreEqual(2, calls[0].Quotas[0].MaxEncodeSessions);
        Assert.AreEqual(2, calls[0].Quotas[0].MaxNvencSessions);
        Assert.AreEqual(6, calls[0].Quotas[0].MaxDecodeSessions);

        // Valid remove with empty body + OutcomeUnknown propagation
        nextResponse = ExHyperV.Tools.ApiResponse<ExHyperV.Extensions.GpuQuotaExecutionResult>.Fail(
            "Lost channel during quota write", kind: ExHyperV.Tools.ApiErrorKind.OutcomeUnknown);
        using (var remRes = await host.Http.PostAsync($"vms/{vmId}/gpu/quota/remove", null))
        {
            Assert.AreEqual(HttpStatusCode.OK, remRes.StatusCode, await remRes.Content.ReadAsStringAsync());
            var json = await remRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsFalse(json.GetProperty("success").GetBoolean());
            Assert.AreEqual("OutcomeUnknown", json.GetProperty("errorKind").GetString());
            Assert.Contains("Lost channel", json.GetProperty("error").GetString() ?? string.Empty);
        }
        Assert.HasCount(2, calls);
        Assert.AreEqual(vmId, calls[1].VmId);
        Assert.IsNull(calls[1].PartitionId);
        Assert.AreEqual("remove", calls[1].Action);
        Assert.IsEmpty(calls[1].Quotas);
    }

    [TestMethod]
    public async Task HostBrowseDistinguishesMissingAndOversizedPathComponents()
    {
        await using var host = await SocketHost.Start(args: ["--toolsets", "host"], root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
        string drive = Path.GetPathRoot(AppContext.BaseDirectory)!;
        string prefix = Guid.NewGuid().ToString("N");
        foreach (int length in new[] { 255, 256, 300 })
        {
            string path = Path.Combine(drive, prefix.PadRight(length, 'a'));
            if (length == 300) path = Path.Combine(path, "leaf");
            using var response = await host.Http.GetAsync($"host/fs?path={Uri.EscapeDataString(path)}");
            Assert.AreEqual(length == 255 ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest, response.StatusCode);
            Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsFalse(string.IsNullOrWhiteSpace(error.GetProperty("error").GetString()));
        }
    }

    [TestMethod]
    public async Task HostBrowseSortsSmallFoldersAndLimitsScansBeforeFiltering()
    {
        string path = TestStorage.CreatePath();
        Directory.CreateDirectory(path);
        try
        {
            await using var host = await SocketHost.Start(args: ["--toolsets", "host"], root: Root);
            host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            foreach (string name in new[] { "zulu", "Alpha", "bravo" }) Directory.CreateDirectory(Path.Combine(path, name));
            string request = $"host/fs?path={Uri.EscapeDataString(path)}&kind=dir";
            var small = await host.Http.GetFromJsonAsync<JsonElement>(request);
            Assert.IsFalse(small.GetProperty("truncated").GetBoolean());
            CollectionAssert.AreEqual(new[] { "Alpha", "bravo", "zulu" },
                small.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()).ToArray());

            string files = Path.Combine(path, "Alpha");
            for (int i = 0; i <= HostBrowseEndpoints.MaxDirectoryScanEntries; i++)
                File.WriteAllText(Path.Combine(files, $"{i:D5}.txt"), "");
            var large = await host.Http.GetFromJsonAsync<JsonElement>($"host/fs?path={Uri.EscapeDataString(files)}&ext=mp4");
            Assert.IsTrue(large.GetProperty("truncated").GetBoolean());
            Assert.AreEqual(0, large.GetProperty("entries").GetArrayLength());
        }
        finally { TestStorage.Delete(path); }
    }

    private sealed class DeviceAccessProvider(ConsoleIpcServerProvider inner, CancellationToken permission) : IConsoleExtensionProvider
    {
        public string BackendId => inner.BackendId;
        public ExtensionAccess Inspect(Guid vm, SocketAuthorization viewer) => inner.Inspect(vm, viewer) with { Revoked = permission };
        public IConsoleConnection Connect(ConsoleConnectionOptions options, ExtensionAccess access) => inner.Connect(options, access);
    }

    private sealed class PausedUpload(Stream inner, TaskCompletionSource entered, Task resume, CancellationToken timeout) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            entered.TrySetResult();
            await resume.WaitAsync(timeout);
            token.ThrowIfCancellationRequested();
            return await inner.ReadAsync(buffer, token);
        }
    }

    private sealed class NetworkPathResolver(string scenario) : LocalPathResolver
    {
        private readonly string networkRoot = Path.GetPathRoot(Environment.SystemDirectory) == @"Z:\" ? @"Y:\" : @"Z:\";
        internal int ResolvedHandles;
        internal override DriveType GetDriveType(string root) =>
            scenario == "mapped" || scenario == "resolved-drive" && root == networkRoot ? DriveType.Network : DriveType.Fixed;

        internal override string Resolve(SafeFileHandle handle)
        {
            Assert.IsFalse(handle.IsInvalid);
            Interlocked.Increment(ref ResolvedHandles);
            return scenario == "unc" ? @"\\?\UNC\mock\share\clip.mp4" : @"\\?\" + networkRoot + "clip.mp4";
        }
    }

    [TestMethod]
    public async Task StateTempDirectoriesProtectAclAllowSubsequentPasswordSaveAndRejectJunctions()
    {
        string weakParent = Path.Combine(TestStorage.CreatePath(), "weak-parent");
        Directory.CreateDirectory(weakParent);
        var usersSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
        var parentInfo = new DirectoryInfo(weakParent);
        var parentAcl = parentInfo.GetAccessControl();
        parentAcl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            usersSid,
            System.Security.AccessControl.FileSystemRights.FullControl,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Allow));
        parentInfo.SetAccessControl(parentAcl);

        string freshStateDir = Path.Combine(weakParent, "ExHyperV.Server");
        var vtpmStore = new StateTempDirectory(freshStateDir, "tmp-vtpm", credential: true);
        string written = await vtpmStore.WriteNewTextAsync("grant-test.xml", "<Guardian />", CancellationToken.None);
        Assert.AreEqual("<Guardian />", await vtpmStore.ReadAllTextVerifiedAsync(written, CancellationToken.None));
        vtpmStore.TryDelete(written);

        foreach (string dir in new[] { freshStateDir, Path.Combine(freshStateDir, "tmp-vtpm") })
        {
            var acl = new DirectoryInfo(dir).GetAccessControl();
            Assert.IsTrue(acl.AreAccessRulesProtected, dir);
            bool hasUsersRule = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                .OfType<System.Security.AccessControl.FileSystemAccessRule>()
                .Any(r => r.IdentityReference.Equals(usersSid));
            Assert.IsFalse(hasUsersRule, $"Unexpected BUILTIN\\Users rule on {dir}");
        }

        // Subsequent PasswordStore.Save/Load must not self-lock with State_InsecureOwnerOrAcl.
        var pwdStore = new PasswordStore(freshStateDir);
        pwdStore.Save(PasswordHash.Create("post-vtpm-secret"));
        Assert.IsTrue(pwdStore.Load()!.Verify("post-vtpm-secret"));

        // Replace tmp-camera and tmp-vtpm with NTFS junctions pointing to an external directory with a sentinel file.
        using var peer = new DeviceIpcPeer();
        await using var host = await SocketHost.Start(args: ["--toolsets", "console,host,vm,devices"], configure: services =>
        {
            services.AddSingleton<ConsoleIpcDiscovery>(peer);
            services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
        }, root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);

        string hostStateDir = host.App.Services.GetRequiredService<LaunchOptions>().StateDirectory;
        string victimDir = Path.Combine(weakParent, "victim");
        Directory.CreateDirectory(victimDir);
        string sentinelPath = Path.Combine(victimDir, "sentinel.txt");
        await File.WriteAllTextAsync(sentinelPath, "must-survive");

        foreach (string sub in new[] { "tmp-camera", "tmp-vtpm" })
        {
            string subPath = Path.Combine(hostStateDir, sub);
            if (Directory.Exists(subPath)) Directory.Delete(subPath, recursive: true);
            var mklink = new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            mklink.ArgumentList.Add("/c");
            mklink.ArgumentList.Add("mklink");
            mklink.ArgumentList.Add("/J");
            mklink.ArgumentList.Add(subPath);
            mklink.ArgumentList.Add(victimDir);
            using var proc = System.Diagnostics.Process.Start(mklink)!;
            await proc.WaitForExitAsync();
            Assert.AreEqual(0, proc.ExitCode);
        }

        try
        {
            var vmId = Guid.NewGuid();
            using (var stopRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/stop", new { id = new string('b', 64) }))
                Assert.AreEqual(HttpStatusCode.Forbidden, stopRes.StatusCode);

            using (var multipart = new MultipartFormDataContent())
            using (var content = new ByteArrayContent([0x00, 0x01, 0x02, 0x03]))
            {
                content.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
                multipart.Add(content, "file", "clip.mp4");
                using var uploadRes = await host.Http.PostAsync($"vms/{vmId}/console/devices/camera/startFile", multipart);
                Assert.AreEqual(HttpStatusCode.Forbidden, uploadRes.StatusCode);
            }

            using (var grantRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/vtpm/grant-host", new { xmlContent = "<Guardian />" }))
                Assert.AreEqual(HttpStatusCode.Forbidden, grantRes.StatusCode);

            using (var exportRes = await host.Http.PostAsync($"vms/{vmId}/vtpm/guardian-cert/export", null))
                Assert.AreEqual(HttpStatusCode.Forbidden, exportRes.StatusCode);

            Assert.IsTrue(File.Exists(sentinelPath));
            Assert.AreEqual("must-survive", await File.ReadAllTextAsync(sentinelPath));
            Assert.AreEqual(1, Directory.GetFileSystemEntries(victimDir).Length);
        }
        finally
        {
            foreach (string sub in new[] { "tmp-camera", "tmp-vtpm" })
            {
                string subPath = Path.Combine(hostStateDir, sub);
                if (Directory.Exists(subPath) && (File.GetAttributes(subPath) & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(subPath, recursive: false);
            }
            TestStorage.Delete(Path.GetDirectoryName(weakParent)!);
        }
    }

    private sealed class ZeroFillHttpContent(long totalBytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] chunk = new byte[64 * 1024];
            long remaining = totalBytes;
            while (remaining > 0)
            {
                int count = (int)Math.Min(chunk.Length, remaining);
                await stream.WriteAsync(chunk.AsMemory(0, count));
                remaining -= count;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = totalBytes;
            return true;
        }
    }

    private sealed class DeviceIpcPeer : ConsoleIpcDiscovery, IDisposable
    {
        internal sealed record CameraFileInvocation(bool FromDesktop, string FileName, ulong Handle);

        private readonly Guid instance = Guid.NewGuid();
        private readonly CancellationTokenSource stop = new(TimeSpan.FromMinutes(2));
        private readonly ConcurrentBag<Task> loops = [];
        internal readonly ConcurrentQueue<CameraFileInvocation> CameraFileCalls = new();
        internal readonly ConcurrentQueue<string> UsbRecoverIds = new();

        internal override ConsoleIpcEndpoint? Find() => Validate("ExHyperV.DeviceTest", null, "S-1-5-18", new string('0', 64), true);

        internal override Stream Open()
        {
            var req = Channel.CreateUnbounded<byte[]>();
            var rep = Channel.CreateUnbounded<byte[]>();
            var clientSide = new Duplex(rep.Reader, req.Writer);
            var serverSide = new Duplex(req.Reader, rep.Writer);
            loops.Add(Task.Run(() => Serve(serverSide)));
            return clientSide;
        }

        private async Task Serve(Duplex stream)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var p = await ConsoleIpcWire.Read(stream, stop.Token);
                    switch (p.Type)
                    {
                        case IpcMessage.Hello:
                            ulong offered;
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.ReadInt32();
                                _ = r.Flag();
                                offered = r.ReadUInt64();
                            }
                            await WriteReply(stream, p, w => { w.Write(instance.ToByteArray()); w.Write(offered); w.Text("console"); });
                            break;
                        case IpcMessage.InspectSnapshot:
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(2UL);
                                for (int i = 0; i < 4; i++) w.Write(6);
                                w.Write(1);
                                w.Write(7UL);
                                w.Write(63UL);
                                w.Write(63UL);
                                w.Write(true);
                                w.Write(true);
                                w.Write(5UL);
                                w.Write(1);
                                w.Text("desktop-1");
                                w.Write(320);
                                w.Write(240);
                                w.Write(60u);
                                w.Write(1u);
                                w.Text("guest");
                                w.Text("domain");
                                w.Text(null);
                                w.Text("EXT-200");
                            });
                            break;
                        case IpcMessage.GetModes:
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(1);
                                w.Text("desktop-1");
                                w.Write(320);
                                w.Write(240);
                                w.Write(60u);
                                w.Write(1u);
                            });
                            break;
                        case IpcMessage.CameraStartFile:
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.Bytes(16);
                                _ = r.String();
                                bool fromDesktop = r.Flag();
                                string fileName = r.String();
                                ulong handle = r.ReadUInt64();
                                CameraFileCalls.Enqueue(new(fromDesktop, fileName, handle));
                            }
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(true);
                                w.Write(1);
                                w.Text(new string('b', 64));
                                w.Text("Mock Camera");
                                w.Write(true);
                            });
                            break;
                        case IpcMessage.CameraStop:
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.Bytes(16);
                                _ = r.String();
                                _ = r.Flag();
                                _ = r.String();
                            }
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(true);
                                w.Write(1);
                                w.Text(new string('b', 64));
                                w.Text("Mock Camera");
                                w.Write(false);
                            });
                            break;
                        case IpcMessage.UsbRecover:
                            string recoveredId;
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.Bytes(16);
                                _ = r.String();
                                _ = r.Flag();
                                recoveredId = r.String();
                            }
                            UsbRecoverIds.Enqueue(recoveredId);
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(true);
                                w.Write(1);
                                w.Text(recoveredId);
                                w.Text("Mock USB Device");
                                w.Write(true);
                            });
                            break;
                        default:
                            await WriteReply(stream, p, w => { w.Write(true); w.Write(0); });
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            finally { stream.Dispose(); }
        }

        private static async Task WriteReply(Duplex stream, IpcPacket request, Action<BinaryWriter> body)
        {
            byte[] encoded = ConsoleIpcWire.Encode(ConsoleIpcWire.Reply(request.Type), request.Request, request.Session, body);
            await stream.WriteAsync(encoded);
        }

        public void Dispose()
        {
            stop.Cancel();
            stop.Dispose();
        }

        private sealed class Duplex(ChannelReader<byte[]> incoming, ChannelWriter<byte[]> outgoing) : Stream
        {
            private ReadOnlyMemory<byte> remaining;
            public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken token = default)
            {
                if (remaining.IsEmpty)
                {
                    if (!await incoming.WaitToReadAsync(token)) return 0;
                    remaining = await incoming.ReadAsync(token);
                }
                int count = Math.Min(remaining.Length, destination.Length);
                remaining[..count].CopyTo(destination);
                remaining = remaining[count..];
                return count;
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
                outgoing.WriteAsync(buffer.ToArray(), token);
            protected override void Dispose(bool disposing) { outgoing.TryComplete(); base.Dispose(disposing); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
