using System.Runtime.InteropServices;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.Win32.SafeHandles;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Vm;

public sealed record DiskOwnership(string Path, string Identity, string Parent, string ParentIdentity);

internal sealed partial class GuestDisks(McpLaunchOptions launch, InvocationJournal journal, VmScopeGuard scope)
{
    private readonly SemaphoreSlim changes = new(1, 1);
    private readonly Action requireInspectionAccess = ToolReply.RequireAdministrator;

    internal GuestDisks(McpLaunchOptions launch, InvocationJournal journal, VmScopeGuard scope, Action requireInspectionAccess)
        : this(launch, journal, scope) => this.requireInspectionAccess = requireInspectionAccess;

    internal static string AuthorizedPath(string path, IReadOnlyList<string>? roots)
    {
        if (roots is not { Count: > 0 } || !string.Equals(Path.GetExtension(path), ".vhdx", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(L.Get("Scope_VhdRoots"));
        return LocalFilePaths.ValidateVhdSource(path, roots);
    }

    internal string PathForWrite(string path) => AuthorizedPath(path, launch.AllowedVhdPaths);

    internal async Task<CallToolResult> ChangeAsync(Func<Task<CallToolResult>> work, CancellationToken token)
    {
        ToolReply.RequireAdministrator();
        await changes.WaitAsync(token);
        try { return await work(); }
        finally { changes.Release(); }
    }

    internal async Task<CallToolResult> CreateAsync(string childPath, string parentPath, CancellationToken token)
    {
        string child = PathForWrite(childPath);
        string parent = LocalFilePaths.ValidateVhdSource(parentPath, null);
        using var directory = LocalFilePaths.OpenVhdDirectory(Path.GetDirectoryName(child)!, launch.AllowedVhdPaths);
        using var pin = HostDiskResource.PinImage(parent);
        string identity = HostDiskResource.Image(pin);
        var created = await VmStorageService.CreateDifferencingDiskAsync(child, parent, token);
        if (!created.Success) return ToolReply.From(created);
        using var reader = new VirtualDiskMetadataReader();
        if (reader.ReadGeometry(child).Type != "Differencing" || HostDiskResource.Image(reader.ReadParentLocator(child)) != identity)
            throw new InvalidOperationException(L.Get("Disk_Unsafe"));
        return ToolReply.Result(new { ownership = new DiskOwnership(child, HostDiskResource.Image(child), parent, identity) });
    }

    // Only read the Hyper-V media registration table. No connection to a guest is needed.
    private static async Task<List<(string Id, string Path)>> Registered(CancellationToken token)
    {
        var rows = await WmiApi.QueryAsync(
            "SELECT InstanceID,HostResource FROM Msvm_StorageAllocationSettingData WHERE ResourceSubType='Microsoft:Hyper-V:Virtual Hard Disk'",
            row => (Id: row["InstanceID"] as string ?? throw new InvalidDataException(L.Get("Disk_Unsafe")), Paths: row["HostResource"] as string[])).WaitAsync(token);
        if (!rows.HasData) throw new InvalidOperationException(L.Get("Disk_Unsafe"));
        return rows.Data.SelectMany(r => (r.Paths ?? []).Select(p => (r.Id, p.Trim('"')))).ToList();
    }

    private static Guid? Owner(string instance)
    {
        foreach (string part in instance.Split([':', '\\', '/']))
            if (Guid.TryParse(part, out var vm)) return vm;
        return null;
    }

    internal async Task<CallToolResult> InspectAsync(string path, CancellationToken token)
    {
        requireInspectionAccess();
        path = LocalFilePaths.ValidateVhdSource(path, launch.AllowedVhdPaths);
        var chain = await VmStorageService.InspectDifferencingChainAsync(path).WaitAsync(token);
        var users = new HashSet<Guid>();
        bool referenced = false;
        foreach (var row in await Registered(token))
        {
            if (!string.Equals(path, row.Path, StringComparison.OrdinalIgnoreCase)) continue;
            referenced = true;
            if (Owner(row.Id) is Guid vm && await scope.IsVmAllowedAsync(vm, token)) users.Add(vm);
        }
        using var reader = new VirtualDiskMetadataReader();
        var geometry = reader.ReadGeometry(path);
        return ToolReply.Result(new { path, geometry.Format, geometry.Type, geometry.Capacity,
            readOnly = new FileInfo(path).IsReadOnly, referenced, vmIds = users, chain = chain.Data, chain.Error });
    }

    internal static void DemandOwned(DiskOwnership[] receipts, string path, string identity, string parentIdentity)
    {
        if (identity == parentIdentity || !receipts.Any(r => r.Identity == identity && r.ParentIdentity == parentIdentity &&
            string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) ||
            receipts.Any(r => r.ParentIdentity == identity && File.Exists(r.Path)))
            throw new UnauthorizedAccessException(L.Get("Disk_Unsafe"));
    }

    private void DemandNoChildren(string identity, CancellationToken token)
    {
        using var reader = new VirtualDiskMetadataReader();
        foreach (var root in launch.AllowedVhdPaths!)
        {
            var folders = new Stack<string>();
            folders.Push(root);
            while (folders.TryPop(out string? folder))
            {
                LocalFilePaths.ValidateVhdSource(folder, [root]);
                foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new UnauthorizedAccessException(L.Get("Disk_Unsafe"));
                    if (item is DirectoryInfo) { folders.Push(item.FullName); continue; }
                    if (item.Extension.ToLowerInvariant() is not (".vhdx" or ".avhdx")) continue;
                    if (HostDiskResource.Image(item.FullName) == identity) continue;
                    if (reader.ReadGeometry(item.FullName).Type == "Differencing" &&
                        HostDiskResource.Image(reader.ReadParentLocator(item.FullName)) == identity)
                        throw new UnauthorizedAccessException(L.Get("Disk_Unsafe"));
                }
            }
        }
    }

    internal static void DemandNoRegisteredReference(string path, string identity, IEnumerable<string> registered,
        Func<string, string> identify, Func<string, string?> parent, CancellationToken token)
    {
        var checkedDisks = new HashSet<string>(StringComparer.Ordinal);
        foreach (string start in registered)
        {
            if (Path.GetExtension(start).ToLowerInvariant() is not (".vhdx" or ".avhdx" or ".vhds")) continue;
            var ancestors = new HashSet<string>(StringComparer.Ordinal);
            for (string? current = start; current != null; current = parent(current))
            {
                token.ThrowIfCancellationRequested();
                string key = identify(current);
                if (current.Equals(path, StringComparison.OrdinalIgnoreCase) || key == identity ||
                    !ancestors.Add(key) || ancestors.Count > 256)
                    throw new UnauthorizedAccessException(L.Get("Disk_Unsafe"));
                if (!checkedDisks.Add(key)) break;
            }
        }
    }

    internal async Task DemandUnusedLeafAsync(string path, CancellationToken token)
    {
        var chain = await VmStorageService.InspectDifferencingChainAsync(path).WaitAsync(token);
        if (!chain.HasData || !chain.Data.IsComplete || chain.Data.Nodes.Count < 2 || chain.Data.Nodes[0].VhdType != "Differencing")
            throw new UnauthorizedAccessException(L.Get("Disk_Unsafe"));
        string identity = HostDiskResource.Image(path);
        DemandOwned(journal.DiskReceipts(), path, identity, HostDiskResource.Image(chain.Data.Nodes[1].Path));
        DemandNoChildren(identity, token);
        using var reader = new VirtualDiskMetadataReader();
        DemandNoRegisteredReference(path, identity, (await Registered(token)).Select(row => row.Path),
            file => HostDiskResource.Image(LocalFilePaths.Normalize(file)), file => reader.ReadGeometry(file).Type == "Differencing"
                ? reader.ReadParentLocator(file) : null, token);
        token.ThrowIfCancellationRequested();
    }

    internal async Task<CallToolResult> DeleteAsync(string path, CancellationToken token)
    {
        path = PathForWrite(path);
        using var folder = LocalFilePaths.OpenVhdDirectory(Path.GetDirectoryName(path)!, launch.AllowedVhdPaths);
        string identity = HostDiskResource.Image(path);
        await DemandUnusedLeafAsync(path, token);
        // Check and delete through the same exclusive handle, without following a replaced link.
        using var file = CreateFileW(path, 0x10080, 0, 0, 3, 0x00200000, 0);
        byte delete = 1;
        if (file.IsInvalid || HostDiskResource.Image(file) != identity ||
            !SetFileInformationByHandle(file, 4, ref delete, 1))
            throw new UnauthorizedAccessException(L.Get("Disk_Unsafe"));
        return ToolReply.Result(new { path, deleted = true });
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref byte info, uint size);
}
