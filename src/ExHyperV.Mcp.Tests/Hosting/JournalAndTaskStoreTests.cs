using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Tools;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class JournalAndTaskStoreTests
{
    private string directory = null!;

    [TestInitialize]
    public void Initialize() => directory = TestStorage.CreatePath();

    [TestCleanup]
    public void Cleanup() => TestStorage.Delete(directory);

    [TestMethod]
    public async Task AnonymousResizePersistsResolvedIdentityBeforeDispatch()
    {
        using var writer = new InvocationJournal(directory);
        using var reader = new InvocationJournal(directory);
        Guid vmId = Guid.NewGuid(), other = Guid.NewGuid();
        var response = await writer.RunAsync(null, "vm_resize",
            JsonSerializer.SerializeToElement(new { name = "not-persisted", vmId = other }), async () =>
            {
                await Task.Yield();
                writer.BindTarget(vmId, "cpuCount");
                var pending = reader.LatestResize(vmId);
                Assert.AreEqual("Running", pending?.State);
                Assert.AreEqual("cpuCount", pending?.ResizeField);
                Assert.IsNull(reader.LatestResize(other));
                return ToolReply.Result(new { vmId, verified = true });
            });
        Assert.IsFalse(response.IsError == true);
        var saved = reader.LatestResize(vmId);
        Assert.AreEqual("Completed", saved?.State);
        Assert.AreEqual(32, saved?.Id.Length);
        Assert.IsNull(reader.LatestResize(other));
        Assert.IsFalse(File.ReadAllText(Directory.GetFiles(directory, "*.json").Single()).Contains("not-persisted"));
        Assert.Throws<InvalidOperationException>(() => writer.BindTarget(vmId, "cpuCount"));
    }

    [TestMethod]
    public async Task LatestResizeSeparatesMachinesAndDoesNotMistakeAnOlderCompletionForThePendingWrite()
    {
        using var writer = new InvocationJournal(directory);
        using var reader = new InvocationJournal(directory);
        Guid one = Guid.NewGuid(), two = Guid.NewGuid();
        var input = JsonSerializer.SerializeToElement(new { });
        Task<CallToolResult> Submit(Guid id, string field, Task<CallToolResult> response) =>
            writer.RunAsync(null, field == "cpuCount" ? "vm_set_cpu" : "vm_set_memory", input, () =>
            {
                writer.BindTarget(id, field);
                return response;
            });
        var success = Task.FromResult(ToolReply.Result(new { verified = true }));
        await Submit(one, "cpuCount", success);
        var older = reader.LatestResize(one);
        Assert.AreEqual("Completed", older?.State);
        await Task.Delay(20);
        var pending = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = Submit(one, "startupMiB", pending.Task);
        try
        {
            await Submit(two, "cpuCount", success);
            Assert.AreEqual("cpuCount", reader.LatestResize(two)?.ResizeField);
            var current = reader.LatestResize(one);
            Assert.AreNotEqual(older?.Id, current?.Id);
            Assert.AreEqual("Running", current?.State);
            Assert.AreEqual("startupMiB", current?.ResizeField);
        }
        finally
        {
            pending.SetResult(ToolReply.Result(new { writeApplied = true, verified = false }));
            await next;
        }
        Assert.AreEqual("RequiresVerification", reader.LatestResize(one)?.State);
        Assert.AreEqual("Completed", reader.LatestResize(two)?.State);
    }

    [TestMethod]
    public void StateReadersRejectDirectoryWritableByBuiltinUsers()
    {
        var acl = LocalFilePaths.CreatePrivateDirectorySecurity();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Write, AccessControlType.Allow));
        FileSystemAclExtensions.CreateDirectory(acl, directory);

        using var journal = new InvocationJournal(directory);
        string message = L.Get("Local_StateInsecureOwnerOrAcl");
        Assert.AreEqual(message, Assert.Throws<UnauthorizedAccessException>(() => journal.List()).Message);
        Assert.AreEqual(message, Assert.Throws<UnauthorizedAccessException>(() => journal.Forget(Guid.NewGuid().ToString("N"), verified: true)).Message);
        Assert.AreEqual(message, Assert.Throws<UnauthorizedAccessException>(() => new PersistentTaskStore(directory).Dispose()).Message);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UppercaseReceiptIdCannotForgetRunningRequest(bool keyed)
    {
        using var journal = new InvocationJournal(directory);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = journal.RunAsync(keyed ? "explicit-key" : null, "test", JsonSerializer.SerializeToElement(new { }), () =>
        {
            entered.SetResult();
            return resume.Task;
        });

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            string file = Directory.GetFiles(directory, "*.json").Single();
            string id = Path.GetFileNameWithoutExtension(file);
            var error = Assert.Throws<InvalidOperationException>(() => journal.Forget(id.ToUpperInvariant(), verified: true));
            Assert.AreEqual(L.Get("Journal_StillRunning"), error.Message);
            Assert.IsTrue(File.Exists(file));
        }
        finally
        {
            resume.SetResult(ToolReply.Result(new { success = true }));
            await run;
        }
    }

    [TestMethod]
    public async Task RestartAtDiskLimitPreservesActiveReceiptsAndEvictsOldestCompleted()
    {
        McpTaskInfo finished;
        using (var first = new PersistentTaskStore(directory))
        {
            var task = await first.CreateTaskAsync();
            await first.SetCompletedAsync(task.TaskId, JsonSerializer.SerializeToElement(true));
            finished = (await first.GetTaskAsync(task.TaskId))!;
        }

        var newer = finished with { TaskId = finished.TaskId[..33] + Guid.NewGuid().ToString("N") };
        File.WriteAllText(Path.Combine(directory, newer.TaskId + ".json"), JsonSerializer.Serialize(newer));
        File.SetLastWriteTimeUtc(Path.Combine(directory, finished.TaskId + ".json"), DateTime.UtcNow.AddHours(-1));

        // Seed persisted receipts without starting hundreds of protocol operations.
        for (int i = 2; i < PersistentTaskStore.MaxDiskTasks; i++)
        {
            var info = finished with { TaskId = finished.TaskId[..33] + Guid.NewGuid().ToString("N"), Status = McpTaskStatus.Working };
            File.WriteAllText(Path.Combine(directory, info.TaskId + ".json"), JsonSerializer.Serialize(info));
        }
        using var restarted = new PersistentTaskStore(directory);
        await restarted.CreateTaskAsync();
        Assert.IsNull(await restarted.GetTaskAsync(finished.TaskId));
        Assert.HasCount(PersistentTaskStore.MaxDiskTasks, Directory.GetFiles(directory, "*.json"));
        Assert.IsNotNull(await restarted.GetTaskAsync(newer.TaskId));
        await restarted.CreateTaskAsync();
        Assert.IsNull(await restarted.GetTaskAsync(newer.TaskId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.CreateTaskAsync());
    }

    [TestMethod]
    public async Task BriefReceiptReadLockDoesNotReplayCompletedMutation()
    {
        using var journal = new InvocationJournal(directory);
        int calls = 0;
        Task release = Task.CompletedTask;
        Task<CallToolResult> Action()
        {
            calls++;
            var reader = File.OpenRead(Directory.GetFiles(directory, "*.json").Single());
            release = Task.Run(async () => { await Task.Delay(100); reader.Dispose(); });
            return Task.FromResult(ToolReply.Result(new { success = true }));
        }
        await journal.RunAsync("locked", "test", JsonSerializer.SerializeToElement(new { }), Action);
        await release;
        Assert.AreEqual(1, calls);
        var receipt = JsonSerializer.SerializeToElement(journal.List(lookupKey: "locked")).GetProperty("entries")[0];
        Assert.AreEqual("Completed", receipt.GetProperty("State").GetString());
    }

    [TestMethod]
    public async Task ReconnectedClientCanReconcileOnlyItsAllowedVmByKey()
    {
        var allowed = Guid.NewGuid();
        using (var writer = new InvocationJournal(Path.Combine(directory, "requests")))
        {
            foreach (var (key, vmId) in new[] { ("allowed", allowed), ("blocked", Guid.NewGuid()) })
                await writer.RunAsync(key, "vm_checkpoint_create", JsonSerializer.SerializeToElement(new { vmId }),
                    () => Task.FromResult(ToolReply.Result(new { success = true })));
        }
        using var reader = new InvocationJournal(Path.Combine(directory, "requests"));
        using var tasks = new PersistentTaskStore(Path.Combine(directory, "tasks"));
        var launch = McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--vm-allowlist", allowed.ToString()]);
        var tools = new ExHyperV.Mcp.Tools.ServerAndHostTools(launch, reader, tasks, new VmScopeGuard(launch.VmAllowlist));
        foreach (var (key, count) in new[] { ("allowed", 1), ("blocked", 0), ("missing", 0) })
        {
            var result = ToolReply.Normalize(await tools.Requests(lookupKey: key));
            Assert.AreEqual(count, result.StructuredContent!.Value.GetProperty("data").GetProperty("total").GetInt32());
        }
    }

    [TestMethod]
    public async Task ConcurrentRetriesExecuteOnceAndArgumentsStayPrivate()
    {
        var journal = new InvocationJournal(directory);
        int calls = 0;
        var args = JsonSerializer.SerializeToElement(new { apiId = "query-target", arguments = new { vmId = "target-vm", password = "private-test-value" } });
        async Task<CallToolResult> Execute()
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(30);
            return ToolReply.Result(new { success = true });
        }
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => journal.RunAsync("same-request", "test", args, Execute)));
        Assert.AreEqual(1, calls);
        foreach (var file in Directory.GetFiles(directory))
            Assert.IsFalse(File.ReadAllText(file).Contains("private-test-value", StringComparison.Ordinal));
        var row = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries")[0];
        Assert.AreEqual("query-target", row.GetProperty("ApiId").GetString());
        Assert.AreEqual("target-vm", row.GetProperty("ResourceIds").GetProperty("vmId").GetString());
        using var restarted = new InvocationJournal(directory);
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.RunAsync("same-request", "test", args, Execute));
        var recovered = JsonSerializer.SerializeToElement(restarted.List(lookupKey: "same-request"));
        Assert.AreEqual("Completed", recovered.GetProperty("entries")[0].GetProperty("State").GetString());
        Assert.AreEqual(0, JsonSerializer.SerializeToElement(restarted.List(lookupKey: "unrelated")).GetProperty("total").GetInt32());
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task ReusingKeyWithDifferentArgumentsIsRejected()
    {
        var journal = new InvocationJournal(directory);
        Task<CallToolResult> Execute() => Task.FromResult(ToolReply.Result(new { success = true }));
        await journal.RunAsync("key", "test", JsonSerializer.SerializeToElement(new { value = 1 }), Execute);
        await Assert.ThrowsAsync<ArgumentException>(() => journal.RunAsync("key", "test", JsonSerializer.SerializeToElement(new { value = 2 }), Execute));
    }

    [TestMethod]
    public async Task AcceptedWithoutOperationIdCompletesAndInvalidArgumentFailsCleanly()
    {
        var journal = new InvocationJournal(directory);
        var emptyArgs = JsonDocument.Parse("{}").RootElement;
        await journal.RunAsync("k-acc", "fake_tool", emptyArgs, () => Task.FromResult(ToolReply.Result(new { accepted = true })));
        await journal.RunAsync("k-err", "fake_tool", emptyArgs, () => Task.FromResult(ToolReply.Error("bad arg", ApiErrorKind.InvalidArgument)));

        var entries = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries").EnumerateArray().ToList();
        Assert.IsTrue(entries.Any(r => r.GetProperty("State").GetString() == "Completed"), "无 operationId 的 accepted 结果必须标记为 Completed。");
        Assert.IsTrue(entries.Any(r => r.GetProperty("State").GetString() == "Failed"), "InvalidArgument 错误必须标记为 Failed 而非永久 RequiresVerification。");
    }

    [TestMethod]
    public async Task ProtocolTasksSurviveRestartWithoutReplayingWork()
    {
        string taskId;
        string staleTaskId;
        using (var store = new PersistentTaskStore(directory))
        {
            taskId = (await store.CreateTaskAsync()).TaskId;
            staleTaskId = (await store.CreateTaskAsync()).TaskId;
        }
        File.SetLastWriteTimeUtc(Path.Combine(directory, staleTaskId + ".json"), DateTime.UtcNow.AddDays(-8));

        using var restarted = new PersistentTaskStore(directory);
        var status = await restarted.GetTaskAsync(taskId);
        Assert.AreEqual(McpTaskStatus.Failed, status!.Status);
        Assert.AreEqual(ExHyperV.Mcp.Localization.L.Get("Task_OwnerExited"), status.Error!.Value.GetProperty("message").GetString());

        Assert.Throws<InvalidOperationException>(() => restarted.Release(taskId));
        restarted.Release(taskId, verified: true);
        Assert.IsNull(await restarted.GetTaskAsync(taskId));

        _ = await restarted.CreateTaskAsync();
        Assert.IsNull(await restarted.GetTaskAsync(staleTaskId));
    }

    [TestMethod]
    public async Task LateCancellationPreservesCompletedResult()
    {
        using var store = new PersistentTaskStore(directory);
        var task = await store.CreateTaskAsync();
        await store.SetCompletedAsync(task.TaskId, JsonSerializer.SerializeToElement(new { done = true }));
        Assert.IsFalse(await store.SetCancelledAsync(task.TaskId));
        Assert.AreEqual(McpTaskStatus.Completed, (await store.GetTaskAsync(task.TaskId))!.Status);
    }

    [TestMethod]
    public async Task ProtocolTaskRecordsCanBeReleasedAfterCompletion()
    {
        using var store = new PersistentTaskStore(directory);
        var task = await store.CreateTaskAsync();
        Assert.Throws<InvalidOperationException>(() => store.Release(task.TaskId));
        await store.SetCompletedAsync(task.TaskId, JsonSerializer.SerializeToElement(new { done = true }));
        store.Release(task.TaskId);
        Assert.IsNull(await store.GetTaskAsync(task.TaskId));
    }

    [TestMethod]
    public async Task UntrackedAcceptanceNeverPromisesAnUpdate()
    {
        using var journal = new InvocationJournal(directory);
        await journal.RunAsync("untracked", "test", JsonSerializer.SerializeToElement(new { }),
            () => Task.FromResult(ToolReply.Result(new { accepted = true, operationId = Guid.NewGuid() })));
        var row = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries")[0];
        Assert.AreEqual("RequiresVerification", row.GetProperty("State").GetString());
        Assert.AreEqual("verifyBeforeAnyNewRequest", row.GetProperty("nextAction").GetString());
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("{}")]
    [DataRow("null")]
    public async Task UnreadableKeyCannotLookLikeNoWrite(string invalid)
    {
        using (var journal = new InvocationJournal(directory))
        {
            await journal.RunAsync("damaged", "test", JsonSerializer.SerializeToElement(new { }),
                () => Task.FromResult(ToolReply.Result(new { })));
        }
        var file = Directory.GetFiles(directory, "*.json").Single();
        File.WriteAllText(file, invalid);
        using var reader = new InvocationJournal(directory);
        var error = Assert.Throws<CoreOperationException>(() => reader.List(lookupKey: "damaged"));
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, error.Result.ErrorKind);
        Assert.Throws<InvalidOperationException>(() => reader.Forget(Path.GetFileNameWithoutExtension(file)));
        Assert.AreEqual(invalid, File.ReadAllText(file));
    }

    [TestMethod]
    public async Task BackgroundReceiptTracksCompletionAndKeepsActiveWork()
    {
        var journal = new InvocationJournal(directory);
        var finish = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid operationId = Guid.NewGuid();
        await journal.RunAsync("background", "test", JsonSerializer.SerializeToElement(new { value = 1 }),
            () => Task.FromResult(ToolReply.Result(new { accepted = true, operationId })), _ => finish.Task);
        var row = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries")[0];
        string id = row.GetProperty("Id").GetString()!;
        Assert.Throws<InvalidOperationException>(() => journal.Forget(id, verified: true));
        finish.SetResult(ToolReply.Result(new { success = true }));
        for (int i = 0; i < 100; i++)
        {
            row = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries")[0];
            if (row.GetProperty("State").GetString() == "Completed") break;
            await Task.Delay(10);
        }
        Assert.AreEqual("Completed", row.GetProperty("State").GetString());
        Assert.AreEqual("none", row.GetProperty("nextAction").GetString());
        Assert.IsFalse(row.GetProperty("needsVerification").GetBoolean());
        journal.Forget(id);
    }

    [TestMethod]
    public async Task SharedJournalRejectsVerifiedForgetWhileReceiptOwnerIsAlive()
    {
        using var owner = new InvocationJournal(directory);
        using var other = new InvocationJournal(directory);
        var finish = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var args = JsonSerializer.SerializeToElement(new { value = 1 });
        var invocation = owner.RunAsync("live-owner", "test", args, () => finish.Task);
        try
        {
            string file = Directory.GetFiles(directory, "*.json").Single();
            string id = Path.GetFileNameWithoutExtension(file);
            string original = File.ReadAllText(file);
            var receipt = JsonSerializer.Deserialize<InvocationJournal.Receipt>(original)!;
            Assert.AreEqual("Running", receipt.State);
            Assert.Throws<InvalidOperationException>(() => other.Forget(id, verified: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => other.RunAsync("live-owner", "test", args,
                () => throw new AssertFailedException("The other journal replayed the request")));
            Assert.AreEqual(original, File.ReadAllText(file));
            Assert.AreEqual(ProcessSignature.Current, receipt.OwnerProcess);
            var active = JsonSerializer.SerializeToElement(other.List()).GetProperty("entries")[0];
            Assert.AreEqual("waitAndCheckReceipt", active.GetProperty("nextAction").GetString());
        }
        finally
        {
            finish.TrySetResult(ToolReply.Result(new { success = true }));
            await invocation.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SharedJournalCanForgetVerifiedReceiptWithExitedOrLegacyOwner(bool legacy)
    {
        using var journal = new InvocationJournal(directory);
        Directory.CreateDirectory(directory);
        string id = Guid.NewGuid().ToString("N");
        string file = Path.Combine(directory, id + ".json");
        // A different creation time models an exited owner whose PID was reused.
        var receipt = new InvocationJournal.Receipt(id, "fingerprint", "test", "Running", DateTimeOffset.UtcNow,
            OwnerProcess: legacy ? null : $"{Environment.ProcessId}:1");
        var json = new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        File.WriteAllText(file, JsonSerializer.Serialize(receipt, json));
        var orphan = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries")[0];
        Assert.AreEqual("RequiresVerification", orphan.GetProperty("State").GetString());
        Assert.AreEqual("verifyBeforeAnyNewRequest", orphan.GetProperty("nextAction").GetString());
        Assert.IsTrue(orphan.GetProperty("needsVerification").GetBoolean());
        Assert.IsFalse(orphan.GetProperty("retryAllowed").GetBoolean());
        Assert.AreEqual(JsonSerializer.Serialize(receipt, json), File.ReadAllText(file));
        Assert.Throws<InvalidOperationException>(() => journal.Forget(id));
        journal.Forget(id, verified: true);
        Assert.IsFalse(File.Exists(file));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InvocationCannotOverwriteReplacementRunningReceipt(bool actionFailed)
    {
        using var journal = new InvocationJournal(directory);
        var finish = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var invocation = journal.RunAsync("replaced", "test", default, () => finish.Task);
        try
        {
            string file = Directory.GetFiles(directory, "*.json").Single();
            var original = JsonSerializer.Deserialize<InvocationJournal.Receipt>(File.ReadAllText(file))!;
            string replacement = JsonSerializer.Serialize(original with { OwnerProcess = "4" });
            File.WriteAllText(file, replacement);
            if (actionFailed) finish.SetException(new InvalidOperationException("Invocation failed"));
            else finish.SetResult(ToolReply.Result(new { success = true }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => invocation.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(replacement, File.ReadAllText(file));
        }
        finally
        {
            finish.TrySetResult(ToolReply.Result(new { success = true }));
            await journal.DrainAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task JournalDrainWaitsForRunningInvocationAndAcceptedOperationReceipt()
    {
        using var journal = new InvocationJournal(directory);
        var accept = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = ToolReply.Result(new { accepted = true, operationId = Guid.NewGuid() });
        var completed = ToolReply.Result(new { success = true });
        var deadline = TimeSpan.FromSeconds(5);
        var invocation = journal.RunAsync("drain", "test", default, () => accept.Task, _ => finish.Task);
        var drain = journal.DrainAsync(CancellationToken.None);
        try
        {
            Assert.IsFalse(drain.IsCompleted);
            accept.SetResult(accepted);
            await invocation.WaitAsync(deadline);
            string file = Directory.GetFiles(directory, "*.json").Single();
            Assert.AreEqual("Accepted", JsonSerializer.Deserialize<InvocationJournal.Receipt>(File.ReadAllText(file))!.State);
            await Assert.ThrowsAsync<TimeoutException>(() => drain.WaitAsync(TimeSpan.FromMilliseconds(100)));

            finish.SetResult(completed);
            await drain.WaitAsync(deadline);
            Assert.AreEqual("Completed", JsonSerializer.Deserialize<InvocationJournal.Receipt>(File.ReadAllText(file))!.State);
        }
        finally
        {
            accept.TrySetResult(accepted);
            finish.TrySetResult(completed);
            await drain.WaitAsync(deadline);
        }
    }

    [TestMethod]
    public async Task JournalDisposalAfterShutdownDeadlineAllowsAdmittedReceiptToFinish()
    {
        using var journal = new InvocationJournal(directory);
        using var other = new InvocationJournal(directory);
        var finish = new TaskCompletionSource<CallToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = ToolReply.Result(new { success = true });
        var deadline = TimeSpan.FromSeconds(5);
        var invocation = journal.RunAsync("late-stop", "test", default, () => finish.Task);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await journal.StopAsync(timeout.Token).WaitAsync(deadline);
            Assert.IsFalse(invocation.IsCompleted);
            journal.Dispose();
            finish.SetResult(completed);
            await invocation.WaitAsync(deadline);
            var row = JsonSerializer.SerializeToElement(other.List()).GetProperty("entries")[0];
            Assert.AreEqual("Completed", row.GetProperty("State").GetString());
        }
        finally
        {
            finish.TrySetResult(completed);
            await journal.DrainAsync(CancellationToken.None).WaitAsync(deadline);
        }
    }

    [TestMethod]
    public async Task TaskStoreTrimsOversizedInlineMediaOnDiskWhilePreservingMemoryCopy()
    {
        using var store = new PersistentTaskStore(directory);
        var task = await store.CreateTaskAsync();
        string largeBase64 = new('A', PersistentTaskStore.MaxPersistedInlineMediaChars + 1024);
        var fullPayload = JsonSerializer.SerializeToElement(new
        {
            content = new object[]
            {
                new { type = "image", mimeType = "image/png", data = largeBase64 },
                new { type = "text", text = "summary" }
            }
        });
        await store.SetCompletedAsync(task.TaskId, fullPayload);

        // In-memory task keeps full inline image block for the active process.
        var inMemory = (await store.GetTaskAsync(task.TaskId))!;
        Assert.AreEqual("image", inMemory.Result!.Value.GetProperty("content")[0].GetProperty("type").GetString());
        Assert.AreEqual(largeBase64.Length, inMemory.Result!.Value.GetProperty("content")[0].GetProperty("data").GetString()!.Length);

        // On-disk JSON replaces oversized inline base64 with compact localized placeholder text.
        string diskText = File.ReadAllText(Path.Combine(directory, task.TaskId + ".json"));
        Assert.IsFalse(diskText.Contains(largeBase64, StringComparison.Ordinal));
        string expectedPlaceholder = ExHyperV.Mcp.Localization.L.Format("Task_OmittedInlineMedia", "image", largeBase64.Length);
        Assert.Contains(expectedPlaceholder, diskText);
    }

    [TestMethod]
    public async Task JournalEvictsAnonymousVerificationReceiptsAtCapWhilePreservingKeyedReceipts()
    {
        var journal = new InvocationJournal(directory);
        var emptyArgs = JsonDocument.Parse("{}").RootElement;

        // 1 explicit keyed receipt with RequiresVerification must survive eviction.
        await journal.RunAsync("explicit-key-1", "test_tool", emptyArgs,
            () => Task.FromResult(ToolReply.Error("uncertain", ApiErrorKind.OutcomeUnknown)));

        // Fill remaining 1023 slots with anonymous RequiresVerification receipts, then add 1 more anonymous call.
        for (int i = 0; i < 1024; i++)
        {
            await journal.RunAsync(null, "anon_tool", emptyArgs,
                () => Task.FromResult(ToolReply.Error("anon uncertain", ApiErrorKind.OutcomeUnknown)));
        }

        var firstPage = JsonSerializer.SerializeToElement(journal.List(offset: 0, limit: 100));
        int total = firstPage.GetProperty("total").GetInt32();
        Assert.IsTrue(total < 1024 && total >= 960, $"Expected batch eviction below 1024, got {total}.");
        var tailPage = JsonSerializer.SerializeToElement(journal.List(offset: Math.Max(0, total - 50), limit: 100));
        var entries = tailPage.GetProperty("entries").EnumerateArray().ToList();
        Assert.IsTrue(entries.Any(e => e.GetProperty("Tool").GetString() == "test_tool"));
    }

    [TestMethod]
    public async Task CorruptedReceiptsAndOutcomeUnknownRequireVerifiedTrueToForgetOrRelease()
    {
        // 1. InvocationJournal: 0-byte, truncated JSON, and OutcomeUnknown receipts all require verified=true.
        using var journal = new InvocationJournal(directory);
        LocalFilePaths.EnsurePrivateDirectory(directory);

        string zeroId = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(directory, zeroId + ".json"), string.Empty);
        Assert.Throws<InvalidOperationException>(() => journal.Forget(zeroId, verified: false));
        journal.Forget(zeroId, verified: true);
        Assert.IsFalse(File.Exists(Path.Combine(directory, zeroId + ".json")));

        string truncId = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(directory, truncId + ".json"), "{\"Id\":\"broken");
        Assert.Throws<InvalidOperationException>(() => journal.Forget(truncId, verified: false));
        journal.Forget(truncId, verified: true);
        Assert.IsFalse(File.Exists(Path.Combine(directory, truncId + ".json")));

        await journal.RunAsync("unk-key", "test_tool", JsonDocument.Parse("{}").RootElement,
            () => Task.FromResult(ToolReply.Error("uncertain", ApiErrorKind.OutcomeUnknown)));
        var unkEntry = JsonSerializer.SerializeToElement(journal.List()).GetProperty("entries")[0];
        string unkId = unkEntry.GetProperty("Id").GetString()!;
        Assert.AreEqual("RequiresVerification", unkEntry.GetProperty("State").GetString());
        Assert.Throws<InvalidOperationException>(() => journal.Forget(unkId, verified: false));
        journal.Forget(unkId, verified: true);

        // 2. PersistentTaskStore: 0-byte and truncated .json task files require verified=true.
        string taskDir = Path.Combine(directory, "tasks");
        using var store = new PersistentTaskStore(taskDir);
        string fakeOwner = Guid.NewGuid().ToString("N");

        string zeroTaskId = $"{fakeOwner}-{Guid.NewGuid():N}";
        File.WriteAllText(Path.Combine(taskDir, zeroTaskId + ".json"), string.Empty);
        Assert.Throws<InvalidOperationException>(() => store.Release(zeroTaskId, verified: false));
        store.Release(zeroTaskId, verified: true);
        Assert.IsFalse(File.Exists(Path.Combine(taskDir, zeroTaskId + ".json")));

        string truncTaskId = $"{fakeOwner}-{Guid.NewGuid():N}";
        File.WriteAllText(Path.Combine(taskDir, truncTaskId + ".json"), "{\"TaskId\":\"truncated");
        Assert.Throws<InvalidOperationException>(() => store.Release(truncTaskId, verified: false));
        store.Release(truncTaskId, verified: true);
        Assert.IsFalse(File.Exists(Path.Combine(taskDir, truncTaskId + ".json")));
    }

    [TestMethod]
    public async Task TaskStoreUsesLocalizedChineseOmittedMediaPlaceholderUnderZhCn()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            using var store = new PersistentTaskStore(directory);
            var task = await store.CreateTaskAsync();
            string largeBase64 = new('B', PersistentTaskStore.MaxPersistedInlineMediaChars + 512);
            var payload = JsonSerializer.SerializeToElement(new
            {
                content = new object[]
                {
                    new { type = "image", mimeType = "image/png", data = largeBase64 }
                }
            });
            await store.SetCompletedAsync(task.TaskId, payload);

            string diskText = File.ReadAllText(Path.Combine(directory, task.TaskId + ".json"));
            Assert.IsFalse(diskText.Contains("omitted image payload", StringComparison.OrdinalIgnoreCase), diskText);
            Assert.IsTrue(Regex.IsMatch(diskText, @"[\u4E00-\u9FFF]"), $"Expected Chinese placeholder on disk: {diskText}");
            Assert.IsFalse(Regex.IsMatch(diskText, @"\\u[4-9a-fA-F][0-9a-fA-F]{3}"), $"Disk JSON must keep UTF-8 Chinese unescaped: {diskText}");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
