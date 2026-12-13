using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Api;

[TestClass]
public sealed class RuntimeTests
{
    private static (ApiObjects Objects, ApiCodec Codec, ApiExecution Execution) Runtime()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        return (objects, codec, new(catalog, objects, codec, NullLogger<ApiExecution>.Instance));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConcurrentBinaryCreateRespectsCapacityAndFailedDecodeReleasesReservation(bool limitByObjectCount)
    {
        const int payloadBytes = 3 * 1024 * 1024;
        const long binaryBudget = 128L * 1024 * 1024;
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance);
        var tools = new ApiTools(catalog, objects, codec, execution, new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"])));
        using var retained = new SizedMemoryStream(binaryBudget - payloadBytes);
        if (limitByObjectCount)
        {
            for (int i = 0; i < 4095; i++) objects.Add(new object());
        }
        else
        {
            objects.Add(retained, owned: false);
        }

        string limitError = L.Get(limitByObjectCount ? "Obj_MaxObjects" : "Obj_MaxBinaryBuffer");
        string base64 = new('A', payloadBytes / 3 * 4);
        using (objects.ReserveCapacity(payloadBytes))
        {
            var blocked = ToolReply.Normalize(await tools.BinaryCreate(base64));
            Assert.AreEqual(limitError, blocked.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString());
        }

        var malformed = await tools.BinaryCreate(new string('!', base64.Length));
        Assert.IsTrue(malformed.IsError == true);

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<CallToolResult> CreateAsync(bool stream) => Task.Run(async () =>
        {
            await start.Task;
            return ToolReply.Normalize(await tools.BinaryCreate(base64, stream));
        });
        var first = CreateAsync(stream: false);
        var second = CreateAsync(stream: true);
        start.SetResult();
        var results = await Task.WhenAll(first, second);
        var admitted = results.Single(result => result.IsError != true);
        var denied = results.Single(result => result.IsError == true);
        Assert.AreEqual(payloadBytes, admitted.StructuredContent!.Value.GetProperty("data").GetProperty("length").GetInt32());
        Assert.AreEqual(limitError, denied.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString());
        Assert.AreEqual(limitByObjectCount ? 4096 : 2, objects.Count);
    }

    private sealed class SizedMemoryStream(long length) : MemoryStream
    {
        public override long Length => length;
    }

    [TestMethod]
    public async Task ConsoleImagePreservesBgraAlphaAndSkipsRowPadding()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var tools = new ApiTools(
            catalog,
            objects,
            codec,
            new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance),
            new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "read"])));
        byte[] pixels = [0, 0, 255, 255, 0, 255, 0, 128, 99, 99, 99, 99,
                         255, 0, 0, 255, 31, 42, 53, 200, 99, 99, 99, 99];
        using var frame = new ConsoleFrame(2, 2, 12, pixels, 1);
        var reply = await tools.Image(objects.Add(frame, owned: false));
        var image = (ImageContentBlock)reply.Content.Single();
        Assert.AreEqual("image/png", image.MimeType);
        using var reference = new System.Drawing.Bitmap(2, 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bits = reference.LockBits(new(0, 0, 2, 2), System.Drawing.Imaging.ImageLockMode.WriteOnly, reference.PixelFormat);
        try
        {
            for (int y = 0; y < 2; y++)
                System.Runtime.InteropServices.Marshal.Copy(pixels, y * 12, bits.Scan0 + y * bits.Stride, 8);
        }
        finally { reference.UnlockBits(bits); }
        using var expectedPng = new MemoryStream();
        reference.Save(expectedPng, System.Drawing.Imaging.ImageFormat.Png);
        CollectionAssert.AreEqual(expectedPng.ToArray(), image.DecodedData.ToArray());
        using var stream = new MemoryStream(image.DecodedData.ToArray());
        using var bitmap = new System.Drawing.Bitmap(stream);
        Assert.AreEqual(2, bitmap.Width);
        Assert.AreEqual(2, bitmap.Height);
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 2; x++)
        {
            int offset = y * 12 + x * 4;
            var expected = System.Drawing.Color.FromArgb(pixels[offset + 3], pixels[offset + 2], pixels[offset + 1], pixels[offset]);
            Assert.AreEqual(expected.ToArgb(), bitmap.GetPixel(x, y).ToArgb());
        }
    }

    [TestMethod]
    public void RepeatedSnapshotsAndDroppedEventsKeepNoHandles()
    {
        var (objects, codec, _) = Runtime();
        using var feed = new ApiFeed(codec);
        for (int i = 0; i < 10000; i++)
        {
            codec.Pack(new { Name = "测试", Value = i });
            feed.Publish("Progress", [new { Value = i }]);
        }
        Assert.AreEqual(0, objects.Count);
        JsonElement result = JsonSerializer.SerializeToElement(feed.Read(128));
        Assert.AreEqual(9872, result.GetProperty("dropped").GetInt32());
        Assert.AreEqual(128, result.GetProperty("events").GetArrayLength());
        Assert.AreEqual(9999, result.GetProperty("events")[127].GetProperty("arguments")[0].GetProperty("Value").GetInt32());
    }

    [TestMethod]
    public async Task BorrowedChildKeepsOwnerAliveAndNeverTakesOwnership()
    {
        var (objects, _, _) = Runtime();
        var parent = new Resource();
        var child = new Resource();
        Guid parentId = objects.Add(parent);
        Guid childId = objects.Add(child, owned: false, parent: parentId);
        using (objects.Use(childId))
            await Assert.ThrowsAsync<InvalidOperationException>(() => objects.ReleaseAsync(parentId));
        await objects.ReleaseAsync(childId);
        Assert.AreEqual(0, child.DisposeCount);
        await objects.ReleaseAsync(parentId);
        Assert.AreEqual(1, parent.DisposeCount);
    }

    [TestMethod]
    public async Task OwnerReleaseInvalidatesBorrowedChildren()
    {
        var (objects, _, _) = Runtime();
        Guid parent = objects.Add(new Resource());
        Guid child = objects.Add(new Resource(), owned: false, parent: parent);
        await objects.ReleaseAsync(parent);
        Assert.AreEqual(0, objects.Count);
        Assert.Throws<ArgumentException>(() => objects.Get(child));
    }

    [TestMethod]
    public async Task FailedCleanupKeepsTheSameHandleForRetry()
    {
        var (objects, _, _) = Runtime();
        var resource = new Resource { Fail = true };
        Guid handle = objects.Add(resource);
        await Assert.ThrowsAsync<InvalidOperationException>(() => objects.ReleaseAsync(handle));
        Assert.AreSame(resource, objects.Get(handle));
        resource.Fail = false;
        await objects.ReleaseAsync(handle);
        Assert.AreEqual(0, objects.Count);
    }

    [TestMethod]
    public async Task ShutdownDeadlinePreservesResourcesStillInUse()
    {
        var (objects, _, execution) = Runtime();
        var resource = new Resource();
        Guid handle = objects.Add(resource);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = execution.Start(async _ =>
        {
            using var lease = objects.Use(handle);
            started.SetResult();
            await finish.Task;
            return null;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await execution.StopAsync(timeout.Token).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(0, resource.DisposeCount);
        finish.SetResult();
        await operation.Task;
        await execution.StopAsync(CancellationToken.None);
        Assert.AreEqual(1, resource.DisposeCount);
    }

    [TestMethod]
    public async Task CancellationHasItsOwnTerminalState()
    {
        var (_, _, execution) = Runtime();
        var operation = execution.Start(async current => { await Task.Delay(Timeout.Infinite, current.Cancellation.Token); return null; });
        operation.Cancellation.Cancel();
        await operation.Task;
        var status = JsonSerializer.SerializeToElement(execution.Status(operation.Id, 1));
        Assert.AreEqual("Cancelled", status.GetProperty("state").GetString());
        Assert.IsTrue(status.GetProperty("completed").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, status.GetProperty("nextTool").ValueKind);
        execution.Forget(operation.Id);
    }

    [TestMethod]
    public async Task LatestFrameSurvivesCallbackAndReleasesItsLease()
    {
        var (objects, codec, _) = Runtime();
        using var feed = new ApiFeed(codec);
        for (int i = 1; i <= 100; i++)
        {
            using var original = new ConsoleFrame(1, 1, 4, new byte[] { (byte)i, 0, 0, 255 }, i);
            feed.Publish("FrameReceived", [original]);
        }
        Assert.AreEqual(0, objects.Count);
        var result = JsonSerializer.SerializeToElement(feed.Read(1));
        Assert.AreEqual(99, result.GetProperty("dropped").GetInt32());
        Guid handle = result.GetProperty("events")[0].GetProperty("arguments")[0].GetProperty("$handle").GetGuid();
        var frame = (ConsoleFrame)objects.Get(handle);
        Assert.AreEqual(100L, frame.Sequence);
        Assert.AreEqual((byte)100, frame.CopyPixels()[0]);
        await objects.ReleaseAsync(handle);
        Assert.Throws<ObjectDisposedException>(() => frame.CopyPixels());
    }

    [TestMethod]
    public async Task CoreUnknownOutcomeRemainsExplicitAtBothLevels()
    {
        var (_, _, execution) = Runtime();
        var operation = execution.Start(_ => Task.FromResult<object?>(ApiResponse.Fail("核对资源", kind: ApiErrorKind.OutcomeUnknown)));
        var reply = await operation.Task;
        var normalized = ToolReply.Normalize(reply);
        Assert.AreEqual("OutcomeUnknown", normalized.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        Assert.AreEqual("RequiresVerification", JsonSerializer.SerializeToElement(execution.Status(operation.Id, 1)).GetProperty("state").GetString());
        execution.Forget(operation.Id);
    }

    [TestMethod]
    public async Task OperationQueueHasAnAdmissionLimitAndCanBeDrained()
    {
        var (_, _, execution) = Runtime();
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = Enumerable.Range(0, 256).Select(_ => execution.Start(async operation => { await stop.Task.WaitAsync(operation.Cancellation.Token); return null; })).ToArray();
        var active = JsonSerializer.SerializeToElement(execution.Status(accepted[0].Id, 1));
        Assert.IsFalse(active.GetProperty("completed").GetBoolean());
        Assert.AreEqual("core_operation_status", active.GetProperty("nextTool").GetString());
        Assert.Throws<InvalidOperationException>(() => execution.Start(_ => Task.FromResult<object?>(null)));
        stop.SetResult();
        await Task.WhenAll(accepted.Select(operation => operation.Task));
        var finished = JsonSerializer.SerializeToElement(execution.Status(accepted[0].Id, 1));
        Assert.IsTrue(finished.GetProperty("completed").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, finished.GetProperty("nextTool").ValueKind);
        foreach (var operation in accepted) execution.Forget(operation.Id);
        var next = execution.Start(_ => Task.FromResult<object?>(null));
        await next.Task;
        execution.Forget(next.Id);
    }

    [TestMethod]
    public async Task ReflectedCancellationKeepsAReadableFinalState()
    {
        var (_, _, execution) = Runtime();
        var operation = execution.Start(_ => throw new TargetInvocationException(new OperationCanceledException()));
        var reply = await operation.Task;
        Assert.IsTrue(reply.IsError);
        Assert.AreEqual("Cancelled", JsonSerializer.SerializeToElement(execution.Status(operation.Id, 1)).GetProperty("state").GetString());
        execution.Forget(operation.Id);
    }

    [TestMethod]
    public async Task McpCodecBlocksHostDaemonSecretsReadOnlyEnvDeepRecursionAndHiddenDescribe()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var coreOnlyPolicy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--toolsets", "core"]));
        var rwCodec = new ApiCodec(catalog, objects, coreOnlyPolicy);
        var roPolicy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "core"]));
        var roCodec = new ApiCodec(catalog, objects, roPolicy);

        string prevMcp = Environment.GetEnvironmentVariable("EXHYPERV_MCP_TOKEN") ?? "";
        string prevSrv = Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN") ?? "";
        string prevGuest = Environment.GetEnvironmentVariable("EXHYPERV_GUEST_TEST_SECRET") ?? "";
        try
        {
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", "mcp-secret-token-value-1234567890123456");
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", "srv-secret-token-value-1234567890123456");
            Environment.SetEnvironmentVariable("EXHYPERV_GUEST_TEST_SECRET", "guest-secret-ok");

            foreach (string forbidden in new[] { "EXHYPERV_MCP_TOKEN", "EXHYPERV_SERVER_TOKEN", "EXHYPERV_MCP_STATE_DIRECTORY" })
            {
                var envElem = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["$environment"] = forbidden });
                Assert.Throws<ArgumentException>(() => rwCodec.Decode(envElem, typeof(string)), forbidden);
            }

            var guestEnv = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["$environment"] = "EXHYPERV_GUEST_TEST_SECRET" });
            Assert.AreEqual("guest-secret-ok", rwCodec.Decode(guestEnv, typeof(string)));
            Assert.Throws<UnauthorizedAccessException>(() => roCodec.Decode(guestEnv, typeof(string)));

            string deepJson = string.Concat(Enumerable.Repeat("[", 30)) + "1" + string.Concat(Enumerable.Repeat("]", 30));
            using var deepDoc = JsonDocument.Parse(deepJson);
            Assert.Throws<ArgumentException>(() => rwCodec.Decode(deepDoc.RootElement, typeof(object)));

            var hugeArray = JsonSerializer.SerializeToElement(Enumerable.Range(0, 5000).ToArray());
            Assert.Throws<ArgumentException>(() => rwCodec.Decode(hugeArray, typeof(int[])));

            var emptyObj = JsonSerializer.SerializeToElement(new { });
            Assert.Throws<UnauthorizedAccessException>(() => rwCodec.Decode(emptyObj, typeof(ConsoleFrameRegion)));

            var tools = new ApiTools(catalog, objects, rwCodec, new ApiExecution(catalog, objects, rwCodec, NullLogger<ApiExecution>.Instance), coreOnlyPolicy);
            var vmDesc = await tools.Describe("M:ExHyperV.Services.VmMemoryService.GetVmMemorySettingsAsync(System.Guid)");
            Assert.IsTrue(vmDesc.IsError == true, "core_api_describe must block disabled toolsets");
            var unclassifiedDesc = await tools.Describe("T:ExHyperV.Services.VmFeatureDiagnostics");
            Assert.IsTrue(unclassifiedDesc.IsError == true, "core_api_describe must block unclassified types");
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", string.IsNullOrEmpty(prevMcp) ? null : prevMcp);
            Environment.SetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", string.IsNullOrEmpty(prevSrv) ? null : prevSrv);
            Environment.SetEnvironmentVariable("EXHYPERV_GUEST_TEST_SECRET", string.IsNullOrEmpty(prevGuest) ? null : prevGuest);
        }
    }

    [TestMethod]
    public async Task ScreenshotByteBudgetParameterlessDisposeAndFailedReplyRollbackWork()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance);

        // 1. ConsoleFrame pixel bytes count toward the 128 MiB retained byte budget.
        byte[] bigPixels = new byte[64 * 1024 * 1024];
        using var f1 = new ConsoleFrame(4096, 4096, 4096 * 4, bigPixels, 1);
        using var f2 = new ConsoleFrame(4096, 4096, 4096 * 4, bigPixels, 2);
        Guid s1 = objects.Add(f1, owned: false);
        Guid s2 = objects.Add(f2, owned: false);
        Assert.Throws<InvalidOperationException>(() => objects.RequireCapacity(4));
        await objects.ReleaseAsync(s1);
        await objects.ReleaseAsync(s2);
        objects.RequireCapacity(4);
        Assert.AreEqual(0, objects.Count);

        // 2. Parameterless Dispose invoked via ApiExecution releases the handle cleanly instead of leaving a dead object registered.
        using var frame = new ConsoleFrame(1, 1, 4, new byte[] { 1, 2, 3, 255 }, 1);
        Guid frameHandle = objects.Add(frame, owned: false);
        var disposeMethod = typeof(ConsoleFrame).GetMethod(nameof(ConsoleFrame.Dispose))!;
        using var feed = new ApiFeed(codec);
        var op = new ApiOperation { Feed = feed };
        await execution.InvokeAsync(ApiCatalog.Id(disposeMethod), default, frameHandle, null, null, op);
        Assert.AreEqual(0, objects.Count);
    }

    [TestMethod]
    public async Task FailedCallbackReplyRollsBackAcquiredHandleLeases()
    {
        var (objects, _, execution) = Runtime();
        var resource = new Resource();
        Guid handle = objects.Add(resource);

        var callbackReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid requestId = Guid.NewGuid();
        var operation = execution.Start(async op =>
        {
            op.Decisions[requestId] = new ApiCallback(typeof(object[]), new(TaskCreationOptions.RunContinuationsAsynchronously), "Confirm", []);
            callbackReady.SetResult();
            await finish.Task;
            return null;
        });

        await callbackReady.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Element 0 acquires handle into operation.Held; element 1 fails to resolve $type -> Reply must roll back handle lease!
        var badReplyPayload = JsonSerializer.SerializeToElement(new object[]
        {
            new Dictionary<string, Guid> { ["$handle"] = handle },
            new Dictionary<string, string> { ["$type"] = "ExHyperV.NonExistentType" }
        });
        Assert.Throws<ArgumentException>(() => execution.Reply(operation.Id, requestId, badReplyPayload));

        // If the acquired lease leaked, ReleaseAsync would fail with Obj_BusyActiveCalls.
        await objects.ReleaseAsync(handle);
        Assert.AreEqual(1, resource.DisposeCount);

        finish.SetResult();
        await operation.Task;
        execution.Forget(operation.Id);
    }

    [TestMethod]
    public async Task CodecAndCatalogRejectInvalidCallbackFlagOverlongTypeNameAndOversizedBase64()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance);

        // 1. Illegal {"$callback": false} must throw ArgumentException.
        var createVm = typeof(VmCreateService).GetMethod(nameof(VmCreateService.CreateVirtualMachineAsync))!;
        using var feed = new ApiFeed(codec);
        var op = new ApiOperation { Feed = feed };
        var badCallbackArgs = JsonSerializer.SerializeToElement(new
        {
            parameters = new { Name = "TestVM" },
            progress = new Dictionary<string, bool> { ["$callback"] = false }
        });
        await Assert.ThrowsAsync<ArgumentException>(() => execution.InvokeAsync(ApiCatalog.Id(createVm), badCallbackArgs, null, null, null, op));

        // 2. Type name longer than 1024 characters must throw ArgumentException.
        Assert.Throws<ArgumentException>(() => catalog.ResolveType(new string('A', 1025)));

        // 3. 5 MiB Base64 inline payload must fail citing 4 MiB, NOT 16 MiB.
        var fiveMiB = JsonSerializer.SerializeToElement(Convert.ToBase64String(new byte[5 * 1024 * 1024]));
        var ex = Assert.Throws<ArgumentException>(() => codec.Decode(fiveMiB, typeof(byte[])));
        Assert.Contains("4 MiB", ex.Message);
        Assert.IsFalse(ex.Message.Contains("16 MiB", StringComparison.Ordinal), ex.Message);
    }

    [TestMethod]
    public async Task ConcurrentCancelAndForgetNeverThrowsObjectDisposedException()
    {
        var (_, _, execution) = Runtime();
        for (int i = 0; i < 40; i++)
        {
            var op = execution.Start(_ => Task.FromResult<object?>("done"));
            await op.Task;
            var t1 = Task.Run(() =>
            {
                try { execution.Cancel(op.Id); }
                catch (ArgumentException) { }
            });
            var t2 = Task.Run(() =>
            {
                try { execution.Forget(op.Id); }
                catch (ArgumentException) { }
            });
            await Task.WhenAll(t1, t2);
        }
    }

    [TestMethod]
    public async Task ApiObjectsRefusesReleaseOfGpuDeploymentSessionInCleanupRequiredState()
    {
        var objects = new ApiObjects();
        var dummyGpu = (HostGpuInfo)RuntimeHelpers.GetUninitializedObject(typeof(HostGpuInfo));
        using var query = new VmQueryService();
        var gpuService = new VmGpuService(query);
        var session = new GpuDeploymentSession(Guid.NewGuid(), "TestVM", dummyGpu, gpuService, query, GpuDeploymentMode.AddWithoutDrivers);

        typeof(GpuDeploymentSession).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, GpuDeploymentState.CleanupRequired);
        typeof(GpuDeploymentSession).GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, [null]);
        Assert.AreEqual(GpuDeploymentState.CleanupRequired, session.GetStatus().State);

        Guid handle = objects.Add(session);
        await Assert.ThrowsAsync<InvalidOperationException>(() => objects.ReleaseAsync(handle));
        Assert.AreSame(session, objects.Get(handle));
    }

    [TestMethod]
    public async Task ApiToolsNonAdminBlocksPrivilegedConstructorAndAllowsUnprivilegedReadOnlyQuery()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance);
        var policy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        var nonAdminTools = new ApiTools(
            catalog,
            objects,
            codec,
            execution,
            policy,
            () => throw new UnauthorizedAccessException(L.Get("Reply_RequireAdmin")));

        var gpuCtor = typeof(GpuDeploymentSession).GetConstructors()[0];
        var denied = ToolReply.Normalize(await nonAdminTools.Call(ApiCatalog.Id(gpuCtor), background: false));
        Assert.IsTrue(denied.IsError == true);
        Assert.AreEqual("AccessDenied", denied.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

        var getBackends = typeof(ConsoleService).GetMethod(nameof(ConsoleService.GetBackends))!;
        var allowed = ToolReply.Normalize(await nonAdminTools.Query(ApiCatalog.Id(getBackends), background: false));
        Assert.IsFalse(allowed.IsError == true, allowed.StructuredContent?.GetRawText());
        Assert.IsTrue(allowed.StructuredContent!.Value.GetProperty("success").GetBoolean());
    }

    public sealed class Resource : IDisposable
    {
        public bool Fail { get; set; }
        public int DisposeCount { get; private set; }
        public void Dispose()
        {
            if (Fail) throw new InvalidOperationException("cleanup");
            DisposeCount++;
        }
    }
}
