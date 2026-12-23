using ExHyperV.Mcp.Hosting;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestNestedTests
{
    [TestMethod]
    public void NestedSettingsHaveExplicitTargetsAndNoReadOnlyWriteParameters()
    {
        foreach (string access in new[] { "read", "manage" })
        {
            var tools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", access, "--loading", "all"]));
            var network = tools.Single(t => t.ProtocolTool.Name == "vm_network_adapters").ProtocolTool;
            var fields = network.InputSchema.GetProperty("properties");
            foreach (string key in new[] { "requestKey", "adapterId", "macSpoofingAllowed" })
                Assert.AreEqual(access == "manage", fields.TryGetProperty(key, out _));
            if (access == "manage")
                Assert.IsTrue(tools.Single(t => t.ProtocolTool.Name == "vm_processor_set").ProtocolTool
                    .InputSchema.GetProperty("properties").TryGetProperty("exposeVirtualizationExtensions", out _));
        }
    }
}
