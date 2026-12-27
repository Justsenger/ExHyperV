using System.Buffers;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ExHyperV.Server.Api;
using ExHyperV.Server.Hosting;
using ExHyperV.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Server.Tests;

[TestClass]
public sealed class GatewayTests
{
    private string directory = null!;
    [TestInitialize] public void Setup() => directory = TestStorage.CreatePath();
    [TestCleanup] public void Cleanup() => TestStorage.Delete(directory);

    [TestMethod]
    public async Task CancelledSynchronousCallDisposesOnlyItsUndeliveredResults()
    {
        await using var host = await SocketHost.Start();
        var objects = host.App.Services.GetRequiredService<ApiObjects>();
        var execution = host.App.Services.GetRequiredService<ApiExecution>();
        var gateway = host.App.Services.GetRequiredService<CoreGateway>();
        var existing = new RuntimeTests.Resource();
        Guid original = objects.Add(existing);
        using var abort = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fresh = new RuntimeTests.Resource();
        var operation = execution.Start(async _ =>
        {
            started.SetResult();
            await finish.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return new { existing, fresh, bytes = new byte[65537] };
        }, retainResult: true, transient: true);
        var delivery = gateway.CompleteCallAsync(operation, abort.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        abort.Cancel();
        finish.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => delivery);
        Assert.AreEqual(1, fresh.DisposeCount);
        Assert.AreEqual(0, existing.DisposeCount);
        Assert.AreEqual(1, objects.Count);
        Assert.AreSame(existing, objects.Get(original));
        Assert.Throws<ArgumentException>(() => execution.Get(operation.Id));
    }

    [TestMethod]
    public async Task CancelledRetainedCallKeepsVerificationDetailsWithoutObjectHandles()
    {
        await using var host = await SocketHost.Start();
        var objects = host.App.Services.GetRequiredService<ApiObjects>();
        var execution = host.App.Services.GetRequiredService<ApiExecution>();
        var gateway = host.App.Services.GetRequiredService<CoreGateway>();
        using var abort = new CancellationTokenSource();
        var failure = ExHyperV.Tools.ApiResponse.Fail(ExHyperV.Server.Localization.L.Get("Common_VerifyResourceState"),
            kind: ExHyperV.Tools.ApiErrorKind.OutcomeUnknown);
        var operation = execution.Start(_ => Task.FromResult<object?>(failure), retainResult: true, transient: true);
        var reply = await gateway.CompleteCallAsync(operation, abort.Token);
        Assert.AreEqual(1, objects.Count);
        abort.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => reply.ExecuteAsync(new DefaultHttpContext()));
        Assert.AreEqual(0, objects.Count);
        var status = JsonSerializer.SerializeToElement(execution.Status(operation.Id, 1));
        Assert.AreEqual("RequiresVerification", status.GetProperty("state").GetString());
        var receipt = status.GetProperty("result");
        Assert.AreEqual("OutcomeUnknown", receipt.GetProperty("ErrorKind").GetString());
        var details = receipt.GetProperty("Result");
        Assert.IsFalse(details.TryGetProperty("$handle", out _));
        Assert.IsFalse(string.IsNullOrWhiteSpace(details.GetProperty("Error").GetString()));
    }

    [TestMethod]
    public async Task CancelledReplyKeepsAnIdentityAlsoReturnedByABackgroundOperation()
    {
        await using var host = await SocketHost.Start();
        var objects = host.App.Services.GetRequiredService<ApiObjects>();
        var execution = host.App.Services.GetRequiredService<ApiExecution>();
        var gateway = host.App.Services.GetRequiredService<CoreGateway>();
        using var abort = new CancellationTokenSource();
        var shared = new RuntimeTests.Resource();
        var sync = execution.Start(_ => Task.FromResult<object?>(shared), retainResult: true, transient: true);
        var reply = await gateway.CompleteCallAsync(sync, abort.Token);
        var background = execution.Start(_ => Task.FromResult<object?>(shared), retainResult: true);
        var result = await background.Task;
        Guid handle = JsonSerializer.SerializeToElement(result.Result).GetProperty("$handle").GetGuid();
        abort.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => reply.ExecuteAsync(new DefaultHttpContext()));
        Assert.AreSame(shared, objects.Get(handle));
        Assert.AreEqual(0, shared.DisposeCount);
        await objects.ReleaseAsync(handle);
        Assert.AreEqual(1, shared.DisposeCount);
    }

    [TestMethod]
    public async Task RetainedResultBelongsToClientOnlyAfterResponseWrite()
    {
        await using var host = await SocketHost.Start();
        var objects = host.App.Services.GetRequiredService<ApiObjects>();
        var gateway = host.App.Services.GetRequiredService<CoreGateway>();
        var request = new CallRequest("M:ExHyperV.Services.VmQueryService.#ctor", null, default, RetainResult: true);
        using var abort = new CancellationTokenSource();
        var reply = await gateway.Call(request, abort.Token);
        Assert.AreEqual(1, objects.Count);
        abort.Cancel();
        var context = new DefaultHttpContext { RequestServices = host.App.Services, RequestAborted = abort.Token };
        await Assert.ThrowsAsync<OperationCanceledException>(() => reply.ExecuteAsync(context));
        Assert.AreEqual(0, objects.Count);

        using var delivered = new CancellationTokenSource();
        using var body = new MemoryStream();
        context.RequestAborted = delivered.Token;
        context.Response.Body = body;
        await (await gateway.Call(request, delivered.Token)).ExecuteAsync(context);
        delivered.Cancel();
        Guid handle = JsonSerializer.Deserialize<JsonElement>(body.ToArray()).GetProperty("result").GetProperty("$handle").GetGuid();
        Assert.IsInstanceOfType<VmQueryService>(objects.Get(handle));
        await objects.ReleaseAsync(handle);
    }

    [TestMethod]
    public async Task SynchronousCallsReleaseSlotsAndPreserveBackgroundResult()
    {
        await using var host = await SocketHost.Start(args: ["--toolsets", "console"]);
        var http = host.Http;
        var catalog = await http.GetFromJsonAsync<JsonElement>("core/catalog?group=console&kind=Method&search=GetBackends&limit=1");
        var apiId = catalog.GetProperty("entries")[0].GetProperty("apiId").GetString();
        var op = await TransportTests.Json(await http.PostAsJsonAsync("core/call", new { apiId, background = true }), HttpStatusCode.Accepted);
        for (int i = 0; i < 257; i++)
        {
            using var response = await http.PostAsJsonAsync("core/call", new { apiId });
            Assert.IsTrue((await TransportTests.Json(response)).GetProperty("success").GetBoolean());
        }
        var operations = await http.GetFromJsonAsync<JsonElement>("operations");
        Assert.AreEqual(1, operations.GetProperty("operations").GetArrayLength());
        using var status = await http.GetAsync($"operations/{op.GetProperty("operationId").GetGuid()}");
        Assert.AreEqual(HttpStatusCode.OK, status.StatusCode);
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task SessionManagementRespectsOwnerAndReadOnly(bool readOnly)
    {
        const string root = "test-session-management-0123456789abcdef";
        await using var host = await SocketHost.Start(args: readOnly ? ["--read-only"] : [], root: root);
        var http = host.Http;
        async Task<LoginReply> Login() =>
            (await (await http.PostAsJsonAsync("auth/login", new { token = root })).Content.ReadFromJsonAsync<LoginReply>())!;
        var first = await Login();
        var second = await Login();
        http.DefaultRequestHeaders.Authorization = new("Bearer", first.Token);
        var list = await http.GetFromJsonAsync<SessionsReply>("auth/sessions");
        Assert.AreEqual(first.SessionId, list!.Sessions.Single().SessionId);
        string target = $"auth/sessions/{second.SessionId}";
        Assert.AreEqual(HttpStatusCode.Forbidden, (await http.DeleteAsync(target)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await http.PostAsync("auth/logout", null)).StatusCode);
        http.DefaultRequestHeaders.Authorization = new("Bearer", root);
        Assert.AreEqual(readOnly ? HttpStatusCode.Forbidden : HttpStatusCode.NoContent, (await http.DeleteAsync(target)).StatusCode);
    }

    [TestMethod]
    public async Task RootTokenCanBootstrapPasswordAndSessionRotationRequiresCurrentPassword()
    {
        const string rootToken = "RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";
        var url = TransportTests.Loopback();
        await using var app = Program.Build(LaunchOptions.Parse(["--url", url.ToString(), "--state-dir", directory]), rootToken);
        await app.StartAsync();
        try
        {
            using var http = TransportTests.Client(url);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.GetAsync("server/info")).StatusCode);
            http.DefaultRequestHeaders.Authorization = new("Bearer", rootToken);
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("server/info")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("auth/password", new { password = "local password" })).StatusCode);
            http.DefaultRequestHeaders.Authorization = null;
            var session = await TransportTests.Json(await http.PostAsJsonAsync("auth/login", new { password = "local password" }));
            http.DefaultRequestHeaders.Authorization = new("Bearer", session.GetProperty("token").GetString());
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("auth/password", new { password = "new password" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("auth/password", new { password = "new password", currentPassword = "local password" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.GetAsync("server/info")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("auth/login", new { password = "local password" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("auth/login", new { password = "new password" })).StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    public async Task RoutesMatchOpenApiAndCallbacksResumeOrCancelOverHttp()
    {
        var url = TransportTests.Loopback();
        await using var app = Program.Build(LaunchOptions.Parse(["--url", url.ToString(), "--state-dir", directory]), null);
        await app.StartAsync();
        try
        {
            using var client = TransportTests.Client(url);
            var spec = await client.GetFromJsonAsync<JsonElement>("openapi.json");
            var documented = spec.GetProperty("paths").EnumerateObject()
                .SelectMany(path => path.Value.EnumerateObject().Select(verb => verb.Name.ToUpperInvariant() + " " + path.Name)).ToArray();
            var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints.OfType<RouteEndpoint>())
                .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(verb => verb + " " +
                    endpoint.RoutePattern.RawText!.Replace(":guid", ""))).ToArray();
            CollectionAssert.AreEquivalent(routes, documented);
            foreach (var (path, resource, mediaType) in new[] { ("meta/guide", "Core.API.md", "text/markdown"), ("meta/field-help", "Core.FieldHelp.json", "application/json") })
            {
                using var stream = ApiCatalog.OpenResource(resource);
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                using var response = await client.GetAsync(path);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.AreEqual(mediaType, response.Content.Headers.ContentType?.MediaType);
                byte[] actual = await response.Content.ReadAsByteArrayAsync();
                CollectionAssert.AreEqual(memory.ToArray(), actual);
                if (mediaType == "application/json")
                {
                    using var doc = JsonDocument.Parse(actual);
                    Assert.AreEqual(JsonValueKind.Object, doc.RootElement.ValueKind);
                }
            }

            var execution = app.Services.GetRequiredService<ApiExecution>();
            foreach (bool cancel in new[] { false, true })
            {
                var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var operation = execution.Start(async current =>
                {
                    var answer = (Task<bool>)execution.Callback(current, "confirm", typeof(Task<bool>), ["continue?"])!;
                    waiting.SetResult();
                    return await answer;
                });
                await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
                string path = $"operations/{operation.Id}";
                var status = await client.GetFromJsonAsync<JsonElement>(path);
                Assert.AreEqual("AwaitingInput", status.GetProperty("state").GetString());
                var requestId = status.GetProperty("pendingCallbacks")[0].GetProperty("requestId").GetGuid();
                if (cancel) Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(path + "/cancel", null)).StatusCode);
                else Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(path + "/reply", new { requestId, value = true })).StatusCode);
                var result = await operation.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.AreEqual(!cancel, result.Success);
                if (!cancel) Assert.AreEqual(true, result.Result);
                status = await client.GetFromJsonAsync<JsonElement>(path);
                Assert.AreEqual(cancel ? "Cancelled" : "Completed", status.GetProperty("state").GetString());
                Assert.AreEqual(HttpStatusCode.NoContent, (await client.DeleteAsync(path)).StatusCode);
            }
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    public async Task RetainedModelsEventsAndBinaryFramesRoundTrip()
    {
        var url = TransportTests.Loopback();
        await using var app = Program.Build(LaunchOptions.Parse(["--url", url.ToString(), "--state-dir", directory]), null);
        await app.StartAsync();
        try
        {
            using var client = TransportTests.Client(url);
            var created = await TransportTests.Json(await client.PostAsJsonAsync("core/call", new { apiId = "M:ExHyperV.Models.VmMemorySettings.#ctor" }));
            var targetObjectId = created.GetProperty("result").GetProperty("$handle").GetGuid();
            const string apiId = "P:ExHyperV.Models.VmMemorySettings.Startup";
            await TransportTests.Json(await client.PostAsJsonAsync("core/set", new { apiId, targetObjectId, value = 2048 }));
            var got = await TransportTests.Json(await client.PostAsJsonAsync("core/get", new { apiId, targetObjectId }));
            Assert.AreEqual(2048, got.GetProperty("value").GetInt32());
            await TransportTests.Json(await client.DeleteAsync($"objects/{targetObjectId}"));

            var objects = app.Services.GetRequiredService<ApiObjects>();
            var video = new VideoSource();
            var videoId = objects.Add(video);
            var subscribed = await TransportTests.Json(await client.PostAsJsonAsync("events/subscribe", new
                { apiId = ApiCatalog.Id(typeof(IConsoleVideoSource).GetEvent("FrameReceived")!), targetObjectId = videoId }));
            var sub = subscribed.GetProperty("subscriptionId").GetGuid();
            for (int i = 1; i <= 3; i++)
            {
                using var frame = new ConsoleFrame(1, 1, 4, new byte[] { 1, 2, (byte)i, 255 }, i);
                video.Raise(frame);
            }
            var batch = await client.GetFromJsonAsync<JsonElement>($"events/{sub}?limit=1");
            Assert.AreEqual(2, batch.GetProperty("dropped").GetInt32());
            var frameId = batch.GetProperty("events")[0].GetProperty("arguments")[0].GetProperty("$handle").GetGuid();
            using var image = await client.GetAsync($"binaries/{frameId}");
            Assert.AreEqual("image/png", image.Content.Headers.ContentType!.MediaType);
            using var stream = await image.Content.ReadAsStreamAsync();
            using var bitmap = new System.Drawing.Bitmap(stream);
            Assert.AreEqual(System.Drawing.Color.FromArgb(255, 3, 2, 1).ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
            Assert.AreEqual(HttpStatusCode.Conflict, (await client.DeleteAsync($"objects/{videoId}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await client.DeleteAsync($"events/{sub}")).StatusCode);
            await TransportTests.Json(await client.DeleteAsync($"objects/{frameId}"));
            await TransportTests.Json(await client.DeleteAsync($"objects/{videoId}"));
            Assert.AreEqual(0, objects.Count);
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    public async Task AudioPacketSpanConstructorUsesRealCoreContract()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApiExecution>.Instance);
        var constructor = typeof(ConsoleAudioPacket).GetConstructors().Single();
        var arguments = JsonSerializer.SerializeToElement(new
        {
            format = new { sampleRate = 48000, channels = 1, sampleFormat = "Signed16LittleEndian" },
            samples = "AQI=", sequence = 1, timestamp = "00:00:00"
        });
        var result = await execution.Start(op => execution.InvokeAsync(ApiCatalog.Id(constructor), arguments, null, null, null, op), true).Task;
        Assert.IsTrue(result.Success, result.Error);
        var handle = JsonSerializer.SerializeToElement(result.Result).GetProperty("$handle").GetGuid();
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, ((ConsoleAudioPacket)objects.Get(handle)).CopySamples());
        await execution.StopAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task ClosingFrameScopeRejectsNewBinaryGetsAndCancelsBlockedReads()
    {
        await using var host = await SocketHost.Start();
        var objects = host.App.Services.GetRequiredService<ApiObjects>();
        var gateway = host.App.Services.GetRequiredService<CoreGateway>();
        var scope = new FrameScope();
        var frame = new ConsoleFrame(256, 256, 1024, new byte[256 * 1024], 1);
        Assert.IsTrue(objects.TryAddFrames([frame], out var frames, scope));
        var raw = await gateway.Access(Pixels(frames[0]), false, CancellationToken.None);
        Guid id = JsonSerializer.SerializeToElement(raw).GetProperty("value").GetProperty("$handle").GetGuid();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var output = new BlockedOutput();
        var writing = new DefaultHttpContext { RequestAborted = timeout.Token };
        writing.Response.Body = output;
        var queued = new DefaultHttpContext { RequestAborted = timeout.Token };
        using (var retained = objects.Use(id))
        {
            var send = gateway.SendBinary(id, writing);
            await output.Entered.Task.WaitAsync(timeout.Token);
            var waiting = gateway.SendBinary(id, queued);
            Assert.IsFalse(waiting.IsCompleted);
            objects.CloseFrameScope(scope);

            using var response = await host.Http.GetAsync($"binaries/{id}", timeout.Token);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Throws<ArgumentException>(() => objects.Get(frames[0]));
            await Task.WhenAll(send, waiting).WaitAsync(timeout.Token);
            Assert.AreEqual(StatusCodes.Status404NotFound, writing.Response.StatusCode);
            Assert.AreEqual(StatusCodes.Status404NotFound, queued.Response.StatusCode);
            Assert.AreEqual(0L, output.Length);
            Assert.AreEqual(256 * 1024, ((byte[])retained.Value).Length);
        }
        Assert.AreEqual(0, objects.Count);
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task ConcurrentPixelCopiesReserveCapacityBeforeReadingPixels(bool exhaustSlots)
    {
        var catalog = new ApiCatalog();
        var policy = new ApiPolicy(catalog, LaunchOptions.Parse(["--toolsets", "console"]));
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects, policy);
        var execution = new ApiExecution(catalog, objects, codec, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApiExecution>.Instance);
        var gateway = new CoreGateway(catalog, policy, objects, codec, execution);
        const int length = 128 * 1024;
        using var slowPixels = new BlockedPixels(length);
        using var first = new ConsoleFrame(256, 128, 1024, slowPixels.Pixels, 1);
        using var second = new ConsoleFrame(256, 128, 1024, new byte[length], 2);
        Guid a = objects.Add(first, owned: false), b = objects.Add(second, owned: false);
        if (exhaustSlots)
        {
            while (objects.Count < 4095) objects.Add(new object());
        }
        else
        {
            // Two source frames and one copy fit in the byte budget.
            objects.Add(new SizedBuffer(128L * 1024 * 1024 - 3 * length));
        }

        var copy = Task.Run(() => gateway.Access(Pixels(a), false, CancellationToken.None));
        try
        {
            await slowPixels.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.Access(Pixels(b), false, CancellationToken.None));
        }
        finally { slowPixels.Resume.Set(); }
        var result = await copy.WaitAsync(TimeSpan.FromSeconds(5));
        var value = JsonSerializer.SerializeToElement(result).GetProperty("value");
        Assert.AreEqual(length, value.GetProperty("length").GetInt32());
        if (exhaustSlots) Assert.AreEqual(4096, objects.Count);
        else objects.RequireCapacity();
        await objects.ReleaseAsync(value.GetProperty("$handle").GetGuid());
        var recovered = await gateway.Access(Pixels(b), false, CancellationToken.None);
        Assert.AreEqual(length, JsonSerializer.SerializeToElement(recovered).GetProperty("value").GetProperty("length").GetInt32());
    }

    private static AccessRequest Pixels(Guid id) =>
        new(ApiCatalog.Id(typeof(ConsoleFrame).GetProperty(nameof(ConsoleFrame.Pixels))!), id, default, default, null);

    private sealed class SizedBuffer(long length) : MemoryStream
    {
        public override long Length => length;
    }

    private sealed class BlockedPixels(int length) : MemoryManager<byte>
    {
        private readonly byte[] data = new byte[length];
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ManualResetEventSlim Resume = new();
        internal ReadOnlyMemory<byte> Pixels => CreateMemory(length);
        public override Span<byte> GetSpan()
        {
            Entered.TrySetResult();
            if (!Resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return data;
        }
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { if (disposing) Resume.Dispose(); }
    }

    private sealed class BlockedOutput : MemoryStream
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class VideoSource : IConsoleVideoSource
    {
        public ConsoleFrame? CaptureFrame() => null;
        public bool SupportsResize => false;
        public event Action<ConsoleFrame>? FrameReceived;
        public event Action<ConsoleCursor?>? CursorChanged { add { } remove { } }
        public event Action<uint>? ResizeRejected { add { } remove { } }
        public bool Resize(int width, int height, uint desktopScale = 100) => false;
        public void Raise(ConsoleFrame frame) => FrameReceived?.Invoke(frame);
    }
}
