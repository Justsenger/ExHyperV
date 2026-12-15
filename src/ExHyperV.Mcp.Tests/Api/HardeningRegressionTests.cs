using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tools;
using ExHyperV.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExHyperV.Mcp.Tests.Api;

[TestClass]
public sealed class HardeningRegressionTests
{
    private sealed class ThrowingUnsubscribeEventSource
    {
        public event EventHandler? Changed
        {
            add { }
            remove => throw new ObjectDisposedException(nameof(ThrowingUnsubscribeEventSource));
        }
    }

    [TestMethod]
    public async Task CompletedOperationsAreEvictedBeforeHitting256Cap()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance);

        Guid lastId = Guid.Empty;
        for (int i = 0; i < 300; i++)
        {
            var op = execution.Start(_ => Task.FromResult<object?>(i), retainResult: false, apiId: "test");
            await op.Task;
            lastId = op.Id;
        }

        // Most recent completed operation remains inspectable while old completed records were evicted.
        var status = execution.Status(lastId, 10);
        Assert.IsNotNull(status);
        var list = (object[])execution.List();
        Assert.IsLessThanOrEqualTo(129, list.Length, $"Expected bounded completed operations, got {list.Length}.");
    }

    [TestMethod]
    public async Task UnsubscribeReleasesLeaseEvenWhenRemoveEventHandlerThrows()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);
        var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance);

        var source = new ThrowingUnsubscribeEventSource();
        Guid handle = objects.Add(source, owned: false);
        var evt = typeof(ThrowingUnsubscribeEventSource).GetEvent(nameof(ThrowingUnsubscribeEventSource.Changed))!;

        Guid subId = execution.Subscribe(evt, handle);
        var thrown = Assert.ThrowsExactly<System.Reflection.TargetInvocationException>(() => execution.Unsubscribe(subId));
        Assert.IsInstanceOfType<ObjectDisposedException>(thrown.InnerException);

        // Lease must be released so WaitForIdleAsync completes immediately instead of hanging until shutdown timeout.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await objects.WaitForIdleAsync(cts.Token);
    }

    [TestMethod]
    public void ApiPolicyReadOnlyIsTrueForScopedManageToolsWithoutMutatingCoreTools()
    {
        var catalog = new ApiCatalog();
        var launch = McpLaunchOptions.Parse(["--access", "manage", "--tools", "vm_power,core_api_query"]);
        var policy = new ApiPolicy(catalog, launch);

        Assert.IsTrue(policy.ReadOnly, "Scoped --tools without core_api_call/core_api_set/core_event_subscribe must enforce ReadOnly policy.");
    }

    [TestMethod]
    public async Task CoreApiSetRejectsUncAndOutOfSandboxPathsAndRollsBackValue()
    {
        string allowedRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.Mcp.IsoSandbox." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(allowedRoot);
        try
        {
            var catalog = new ApiCatalog();
            var objects = new ApiObjects();
            var launch = McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full", "--allowed-iso-paths", allowedRoot]);
            var policy = new ApiPolicy(catalog, launch);
            var codec = new ApiCodec(catalog, objects, policy);
            var execution = new ApiExecution(catalog, objects, codec, NullLogger<ApiExecution>.Instance, launch);
            var tools = new ApiTools(catalog, objects, codec, execution, policy, () => { });

            string initialPath = Path.Combine(allowedRoot, "valid.iso");
            var model = new VmCreationParameters { IsoPath = initialPath };
            Guid handle = objects.Add(model, owned: false);

            var isoProp = typeof(VmCreationParameters).GetProperty(nameof(VmCreationParameters.IsoPath))!;
            string apiId = catalog.MemberId(isoProp);

            var uncReply = await tools.Set(apiId, JsonSerializer.SerializeToElement(@"\\attacker\share\evil.iso"), handle);
            Assert.IsTrue(uncReply.IsError == true, "UNC path must be rejected by core_api_set.");
            Assert.AreEqual(initialPath, model.IsoPath, "Rejected UNC mutation must roll back previous value.");

            string outsidePath = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".iso");
            var outsideReply = await tools.Set(apiId, JsonSerializer.SerializeToElement(outsidePath), handle);
            Assert.IsTrue(outsideReply.IsError == true, "Out-of-sandbox ISO path must be rejected by core_api_set.");
            Assert.AreEqual(initialPath, model.IsoPath, "Rejected sandbox escape must roll back previous value.");
        }
        finally
        {
            try { Directory.Delete(allowedRoot, recursive: true); } catch { }
        }
    }
}
