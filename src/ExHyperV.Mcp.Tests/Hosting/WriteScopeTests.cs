using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class WriteScopeTests
{
    [TestMethod]
    public async Task OnlyMatchingVmCanBeChangedByShortcutsOrReflection()
    {
        var allowed = Guid.NewGuid();
        var other = Guid.NewGuid();
        var launch = McpLaunchOptions.Parse(["--access", "manage", "--vm-write-allowlist", "Lab-*"]);
        var scope = new VmScopeGuard(null, (id, _) => Task.FromResult<string?>(id == allowed ? "Lab-1" : "Other"), launch.VmWriteAllowlist);
        var policy = new ApiPolicy(new ApiCatalog(), launch, scope);
        var method = typeof(VmPowerService).GetMethod(nameof(VmPowerService.ExecuteControlActionAsync), [typeof(Guid), typeof(VmPowerAction)])!;
        await scope.DemandVmIdAsync(other);
        await scope.DemandWriteAsync(allowed);
        await policy.DemandCallAsync(method, JsonSerializer.SerializeToElement(new { vmId = allowed }), default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.DemandWriteAsync(other));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => policy.DemandCallAsync(method, JsonSerializer.SerializeToElement(new { vmId = other }), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => policy.DemandCallAsync(method, default, default));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(VmPowerService).GetMethod(method.Name, [typeof(string), typeof(VmPowerAction)])!));
    }

    [TestMethod]
    public async Task ReadAndWriteScopesIntersectAndRejectInvalidRoots()
    {
        var id = Guid.NewGuid();
        var scope = new VmScopeGuard([id.ToString()], writeRules: ["Other*"]);
        await scope.DemandVmIdAsync(id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.DemandWriteAsync(id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.DemandVmIdAsync(Guid.NewGuid()));
        Assert.Throws<UnauthorizedAccessException>(() => scope.DemandWriteName("Other-1"));
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--vm-write-allowlist", ","]));
        Assert.Throws<UnauthorizedAccessException>(() => McpLaunchOptions.Parse(["--allowed-vhd-paths", "relative"]));
    }
}
