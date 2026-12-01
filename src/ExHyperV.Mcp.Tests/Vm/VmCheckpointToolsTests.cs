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
        Assert.AreEqual(0, list1.StructuredContent!.Value.GetProperty("data").GetProperty("snapshotCount").GetInt32());

        var created = ToolReply.Normalize(await cpTools.Create(vmId, "BeforeRegistryEdit"));
        Assert.IsFalse(created.IsError == true);
        var crData = created.StructuredContent!.Value.GetProperty("data");
        Assert.AreEqual("cp-001", crData.GetProperty("checkpointId").GetString());
        Assert.AreEqual("BeforeRegistryEdit", crData.GetProperty("name").GetString());
        Assert.IsTrue(crData.GetProperty("renamed").GetBoolean());

        Assert.IsFalse(ToolReply.Normalize(await cpTools.Apply(vmId, "cp-001")).IsError == true);
        Assert.AreEqual("cp-001", appliedId);

        Assert.IsFalse(ToolReply.Normalize(await cpTools.Delete(vmId, "cp-001")).IsError == true);
        Assert.AreEqual("cp-001", deletedId);

        // Orphan cleanup tolerates already-missing snapshot IDs without throwing.
        await coordinator.DeleteOrphanAsync(vmId, "cp-missing");
    }
}
