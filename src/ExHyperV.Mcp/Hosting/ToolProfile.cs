using ExHyperV.Mcp.Localization;

namespace ExHyperV.Mcp.Hosting;

// Named tool sets for clients that register native tools.
internal sealed class ToolProfile
{
    private readonly Func<string, string, bool> includes;
    private ToolProfile(string name, Func<string, string, bool> includes)
    {
        Name = name;
        this.includes = includes;
    }

    internal string Name { get; }
    internal bool ExcludesConsole => Name == "vm-manage";

    internal static ToolProfile Parse(string name) => Profiles.TryGetValue(name, out var profile)
        ? profile : throw new ArgumentException(L.Get("Err_InvalidProfile"));

    internal bool Allows(string name, string group) => includes(name, group);

    private static readonly Dictionary<string, ToolProfile> Profiles = new ToolProfile[]
    {
        new("full", static (_, _) => true),
        new("computer-use", static (name, group) => group == "console" || name is
            "server_info" or "server_requests" or "host_hyperv_status" or "vm_query" or "vm_query_fields" or "vm_power" or "vm_iso_list" or
            "vm_iso_mount_files" or "vm_iso_eject_files" or
            "vm_kvp_read" or "vm_kvp_set" or "vm_kvp_remove" or
            "vm_checkpoint_list" or "vm_checkpoint_create" or "vm_checkpoint_apply" or "vm_checkpoint_delete"),
        new("vm-manage", static (_, group) => group != "console"),
    }.ToDictionary(p => p.Name, StringComparer.Ordinal);
}
