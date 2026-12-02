using System.ComponentModel;
using System.Text;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class VmKvpTools
{
    private readonly IHyperVKvpBridge bridge;
    private readonly Action requireAdministrator;
    private readonly VmScopeGuard scopeGuard;

    public VmKvpTools(IHyperVKvpBridge bridge, VmScopeGuard scopeGuard)
        : this(bridge, ToolReply.RequireAdministrator, scopeGuard)
    { }

    internal VmKvpTools(IHyperVKvpBridge bridge, Action requireAdministrator, VmScopeGuard? scopeGuard = null)
    {
        this.bridge = bridge;
        this.requireAdministrator = requireAdministrator;
        this.scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
    }

    [McpServerTool(Name = "vm_kvp_read", Title = "Read VM KVP Exchange Pools", ReadOnly = true, OpenWorld = false)]
    [Description("Read Hyper-V Data Exchange (KVP) pools without networking: intrinsic (guest OS version, hostname, IPs), guest (HKLM\\SOFTWARE\\Microsoft\\Virtual Machine\\Guest or Linux .kvp_pool_1), and host (host-written items).")]
    public Task<CallToolResult> Read(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Pool to read: all (default), intrinsic, guest, or host.")] string pool = "all",
        [Description("Optional case-insensitive key prefix filter.")] string? keyPrefix = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        string normalizedPool = (pool ?? "all").Trim().ToLowerInvariant();
        if (normalizedPool is not ("all" or "intrinsic" or "guest" or "host"))
            throw new ArgumentException(L.Get("Kvp_InvalidPool"));
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);

        var snap = await bridge.ReadAsync(vmId, cancellationToken);
        Dictionary<string, string>? Filter(Dictionary<string, string> src, bool include)
        {
            if (!include) return null;
            if (string.IsNullOrEmpty(keyPrefix)) return src;
            return src
                .Where(kv => kv.Key.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        }

        return ToolReply.Result(new
        {
            vmId = snap.VmId,
            enabled = snap.Enabled,
            intrinsic = Filter(snap.Intrinsic, normalizedPool is "all" or "intrinsic"),
            guest = Filter(snap.Guest, normalizedPool is "all" or "guest"),
            host = Filter(snap.Host, normalizedPool is "all" or "host")
        });
    });

    [McpServerTool(Name = "vm_kvp_set", Title = "Write VM KVP Host Items", Destructive = true, OpenWorld = false)]
    [Description("Create or update host-to-guest KVP entries without networking (readable in Windows at HKLM\\SOFTWARE\\Microsoft\\Virtual Machine\\External and in Linux at /var/lib/hyperv/.kvp_pool_0).")]
    public Task<CallToolResult> Set(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Dictionary of key-value pairs to write (1 to 32 entries, key <= 512 UTF-8 bytes, value <= 2048 UTF-8 bytes).")] Dictionary<string, string> items,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        if (items is null || items.Count == 0) throw new ArgumentException(L.Get("Kvp_EmptyItems"));
        if (items.Count > 32) throw new ArgumentException(L.Get("Kvp_MaxItems32"));
        foreach (var (k, v) in items)
        {
            if (string.IsNullOrWhiteSpace(k) || Encoding.UTF8.GetByteCount(k) > 512)
                throw new ArgumentException(L.Get("Kvp_InvalidKeyLength"));
            if (v is null || Encoding.UTF8.GetByteCount(v) > 2048)
                throw new ArgumentException(L.Format("Kvp_InvalidValueLength", k));
        }
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);

        int updatedCount = await bridge.SetHostItemsAsync(vmId, items, cancellationToken);
        return ToolReply.Result(new
        {
            success = true,
            vmId,
            updatedCount,
            keys = items.Keys.ToArray()
        });
    });

    [McpServerTool(Name = "vm_kvp_remove", Title = "Remove VM KVP Host Items", Destructive = false, OpenWorld = false)]
    [Description("Remove host-side KVP entries previously written to the VM via vm_kvp_set.")]
    public Task<CallToolResult> Remove(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Key names to delete (1 to 64 items).")] string[] keys,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        if (keys is null || keys.Length == 0) throw new ArgumentException(L.Get("Kvp_EmptyKeys"));
        if (keys.Length > 64) throw new ArgumentException(L.Get("Kvp_MaxKeys64"));
        foreach (string key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException(L.Get("Kvp_BlankKey"));
        }
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);

        int removedCount = await bridge.RemoveHostItemsAsync(vmId, keys, cancellationToken);
        return ToolReply.Result(new
        {
            success = true,
            vmId,
            removedCount
        });
    });
}
