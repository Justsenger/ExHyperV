using System.Text.Json;
using ExHyperV.Mcp.Hosting;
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => new InvocationJournal(directory).RunAsync("same-request", "test", args, Execute));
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
        journal.Forget(id);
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

        // On-disk JSON replaces oversized inline base64 with compact placeholder text.
        string diskText = File.ReadAllText(Path.Combine(directory, task.TaskId + ".json"));
        Assert.IsFalse(diskText.Contains(largeBase64, StringComparison.Ordinal));
        Assert.Contains("omitted image payload", diskText);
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
}
