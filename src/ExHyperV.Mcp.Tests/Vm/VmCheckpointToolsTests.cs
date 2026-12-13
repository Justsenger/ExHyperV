using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class VmCheckpointToolsTests
{
    [TestMethod]
    [DataRow("rename-exception")]
    [DataRow("unchanged")]
    [DataRow("unavailable")]
    [DataRow("different-id")]
    public async Task AcknowledgedRenameNeedsMatchingCheckpointReadback(string mode)
    {
        int reads = 0, creates = 0;
        var coordinator = new VmCheckpointCoordinator(
            _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
            _ =>
            {
                reads++;
                if (reads == 3 && mode == "unavailable") throw new IOException();
                var wrong = reads == 3 && mode == "different-id";
                return Task.FromResult(ApiResponse<List<CheckpointNode>>.Ok(reads == 1 ? [] :
                    [new CheckpointNode { Id = wrong ? "other" : "created", Name = wrong ? "Before" : "Default",
                        NodeType = CheckpointNodeType.Snapshot }]));
            },
            _ => { creates++; return Task.FromResult(ApiResponse.Ok()); },
            (_, _, _) => mode == "rename-exception" ? throw new IOException() : Task.FromResult(ApiResponse.Ok()),
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _) => Task.FromResult(ApiResponse.Ok()));
        var reply = await new VmCheckpointTools(coordinator, static () => { }).Create(Guid.NewGuid(), "Before");
        var data = reply.StructuredContent!.Value;
        Assert.AreEqual(1, creates);
        Assert.AreEqual(mode == "rename-exception" ? 2 : 3, reads);
        Assert.AreEqual("created", data.GetProperty("checkpointId").GetString());
        Assert.IsTrue(data.GetProperty("writeApplied").GetBoolean());
        Assert.IsFalse(data.GetProperty("verified").GetBoolean());
        Assert.IsFalse(data.GetProperty("renamed").GetBoolean());
        Assert.AreNotEqual("Before", data.GetProperty("checkpointName").GetString());
    }

    [TestMethod]
    public async Task VmCheckpointCoordinatorAndToolsSupportListCreateRenameApplyAndDelete()
    {
        Guid vmId = Guid.NewGuid();
        var nodes = new List<CheckpointNode>
        {
            new() { Id = CheckpointNode.OriginId, Name = "Origin", NodeType = CheckpointNodeType.Origin },
            new() { Id = CheckpointNode.CurrentId, Name = "Current", NodeType = CheckpointNodeType.Current, IsCurrent = true }
        };
        string? appliedId = null;
        string? deletedId = null;

        var coordinator = new VmCheckpointCoordinator(
            _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
            _ => Task.FromResult(ApiResponse<List<CheckpointNode>>.Ok(nodes.ToList())),
            _ =>
            {
                nodes.Add(new CheckpointNode
                {
                    Id = "cp-001",
                    Name = "Default Snapshot",
                    NodeType = CheckpointNodeType.Snapshot,
                    CreatedDate = DateTime.Now
                });
                return Task.FromResult(ApiResponse.Ok());
            },
            (_, node, newName) =>
            {
                node.Name = newName;
                return Task.FromResult(ApiResponse.Ok());
            },
            (node, _, _) =>
            {
                appliedId = node.Id;
                return Task.FromResult(ApiResponse.Ok());
            },
            (_, node) =>
            {
                deletedId = node.Id;
                nodes.RemoveAll(n => n.Id == node.Id);
                return Task.FromResult(ApiResponse.Ok());
            });
        var cpTools = new VmCheckpointTools(coordinator, static () => { });

        var list1 = ToolReply.Normalize(await cpTools.List(vmId));
        Assert.AreEqual(2, list1.StructuredContent!.Value.GetProperty("data").GetProperty("nodes").GetArrayLength());
        Assert.AreEqual(0, list1.StructuredContent!.Value.GetProperty("data").GetProperty("snapshotCount").GetInt32());

        var created = ToolReply.Normalize(await cpTools.Create(vmId, "BeforeRegistryEdit"));
        Assert.IsFalse(created.IsError == true);
        var crData = created.StructuredContent!.Value.GetProperty("data");
        Assert.AreEqual("cp-001", crData.GetProperty("checkpointId").GetString());
        Assert.AreEqual("BeforeRegistryEdit", crData.GetProperty("name").GetString());
        Assert.IsTrue(crData.GetProperty("renamed").GetBoolean());
        Assert.IsTrue(crData.GetProperty("verified").GetBoolean());
        Assert.AreEqual("BeforeRegistryEdit", crData.GetProperty("checkpointName").GetString());
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.CreateAsync(vmId, "beforeregistryedit", requireUniqueName: true));
        var snapshots = ToolReply.Normalize(await cpTools.List(vmId)).StructuredContent!.Value.GetProperty("data").GetProperty("nodes");
        Assert.AreEqual(3, snapshots.GetArrayLength());
        Assert.AreEqual("cp-001", snapshots.EnumerateArray().Single(n => !n.GetProperty("isLogicalNode").GetBoolean()).GetProperty("id").GetString());

        Assert.IsFalse(ToolReply.Normalize(await cpTools.Apply(vmId, "cp-001")).IsError == true);
        Assert.AreEqual("cp-001", appliedId);

        Assert.IsFalse(ToolReply.Normalize(await cpTools.Delete(vmId, "cp-001")).IsError == true);
        Assert.AreEqual("cp-001", deletedId);

        // Orphan cleanup tolerates already-missing snapshot IDs without throwing.
        await coordinator.DeleteOrphanAsync(vmId, "cp-missing");
    }

    [TestMethod]
    public async Task VmCheckpointCoordinatorHandlesBeforeQueryFailureNoNewNodeSafetyAndOutcomeUnknown()
    {
        Guid vmId = Guid.NewGuid();

        // 1. beforeReply failure aborts immediately without invoking createSnapshot.
        bool createCalled = false;
        var beforeFailCoord = new VmCheckpointCoordinator(
            _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
            _ => Task.FromResult(ApiResponse<List<CheckpointNode>>.Fail("WMI unavailable", kind: ApiErrorKind.InvalidState)),
            _ => { createCalled = true; return Task.FromResult(ApiResponse.Ok()); },
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _) => Task.FromResult(ApiResponse.Ok()));
        var beforeRes = await beforeFailCoord.CreateAsync(vmId, "NewSnap");
        Assert.IsFalse(beforeRes.Success);
        Assert.AreEqual(ApiErrorKind.InvalidState, beforeRes.ErrorKind);
        Assert.IsFalse(createCalled, "beforeReply failure must abort before creating snapshot.");

        // 2. Existing cp-old with zero new nodes after createSnapshot -> OutcomeUnknown, NEVER rename or delete cp-old!
        var oldNode = new CheckpointNode { Id = "cp-old", Name = "KeepOriginal", NodeType = CheckpointNodeType.Snapshot, CreatedDate = DateTime.Now.AddHours(-1) };
        bool renameCalled = false;
        bool deleteCalled = false;
        var missingNewNodeCoord = new VmCheckpointCoordinator(
            _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
            _ => Task.FromResult(ApiResponse<List<CheckpointNode>>.Ok([oldNode])),
            _ => Task.FromResult(ApiResponse.Ok()),
            (_, _, _) => { renameCalled = true; return Task.FromResult(ApiResponse.Ok()); },
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _) => { deleteCalled = true; return Task.FromResult(ApiResponse.Ok()); });
        var uncertainRes = await missingNewNodeCoord.CreateAsync(vmId, "RenamedTarget");
        Assert.IsFalse(uncertainRes.Success);
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, uncertainRes.ErrorKind);
        Assert.IsFalse(renameCalled, "Must never rename historical snapshot cp-old.");
        Assert.IsFalse(deleteCalled, "Must never delete historical snapshot cp-old.");
        Assert.AreEqual("KeepOriginal", oldNode.Name);

        // 3. OutcomeUnknown propagates cleanly through Coordinator and VmCheckpointTools.
        var unknownCoord = new VmCheckpointCoordinator(
            _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
            _ => Task.FromResult(ApiResponse<List<CheckpointNode>>.Ok([oldNode])),
            _ => Task.FromResult(ApiResponse.Fail("Create job status unknown", kind: ApiErrorKind.OutcomeUnknown)),
            (_, _, _) => Task.FromResult(ApiResponse.Ok()),
            (_, _, _) => Task.FromResult(ApiResponse.Fail("Apply job status unknown", kind: ApiErrorKind.OutcomeUnknown)),
            (_, _) => Task.FromResult(ApiResponse.Fail("Delete job status unknown", kind: ApiErrorKind.OutcomeUnknown)));
        var tools = new VmCheckpointTools(unknownCoord, static () => { });

        foreach (var reply in new[]
        {
            ToolReply.Normalize(await tools.Create(vmId, "Any")),
            ToolReply.Normalize(await tools.Apply(vmId, "cp-old")),
            ToolReply.Normalize(await tools.Delete(vmId, "cp-old"))
        })
        {
            Assert.IsTrue(reply.IsError == true);
            Assert.AreEqual("OutcomeUnknown", reply.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        }
    }
}
