using ExHyperV.App.Backend;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public abstract class VmSidebarEntry : ObservableObject;

public sealed class VmGroupSidebarEntry : VmSidebarEntry
{
    private string name;
    private bool isCollapsed;
    private int memberCount;
    private bool showCount;

    public Guid Id { get; }
    public string Name { get => name; set => SetProperty(ref name, value); }
    public bool IsCollapsed
    {
        get => isCollapsed;
        set
        {
            if (SetProperty(ref isCollapsed, value))
                OnPropertyChanged(nameof(IsExpanded));
        }
    }
    public bool IsExpanded => !IsCollapsed;
    public int MemberCount { get => memberCount; set => SetProperty(ref memberCount, value); }
    public bool ShowCount { get => showCount; set => SetProperty(ref showCount, value); }

    public VmGroupSidebarEntry(Guid id, string name, bool isCollapsed, int memberCount, bool showCount)
    {
        Id = id;
        this.name = name;
        this.isCollapsed = isCollapsed;
        this.memberCount = memberCount;
        this.showCount = showCount;
    }
}

public sealed class VmItemSidebarEntry : VmSidebarEntry
{
    private Guid? groupId;

    public VmListItem Vm { get; }
    public Guid? GroupId
    {
        get => groupId;
        set
        {
            if (SetProperty(ref groupId, value))
                OnPropertyChanged(nameof(InGroup));
        }
    }
    public bool InGroup => GroupId.HasValue;

    public VmItemSidebarEntry(VmListItem vm, Guid? groupId)
    {
        Vm = vm;
        this.groupId = groupId;
    }
}

public sealed partial class VirtualMachinesPageViewModel : ObservableObject, IAsyncDisposable
{
    private IReadOnlyList<VmListItem> all = [];
    private VmListItem[] currentVisible = [];
    private IReadOnlyList<VmGroup> groups = [];
    private readonly HashSet<Guid> collapsedGroupIds = [];
    private readonly HashSet<Guid> suppressedRemovedIds = [];
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private IVmQueryScope? sharedQuery;
    private bool disposed;
    private bool deferSidebarRebuild;
    private bool pendingSidebarRebuild;
    private bool hasLoadedOnce, lastLoadSucceeded;
    private VmListItem? selected;
    private string filter = "";

    public VirtualMachinesPageViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        SidebarEntries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsSearchEmpty));
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public VmInfoCache Cache { get; } = new();
    public ObservableCollection<VmListItem> Items { get; } = [];
    public ObservableCollection<VmSidebarEntry> SidebarEntries { get; } = [];
    public IReadOnlyList<VmGroup> Groups => groups;
    public bool HasGroups => groups.Count > 0;
    public bool IsEmptyHost => VmSidebarSyncRules.ComputeIsEmptyHost(hasLoadedOnce, lastLoadSucceeded, all.Count);
    internal bool HasLoadedOnce => hasLoadedOnce;
    internal string? ListIssue { get; private set; }
    internal event Action<VmListItem>? SelectedVmMissing;
    internal event Action<string>? ErrorOccurred;
    public VmListItem? Selected { get => selected; set => SetProperty(ref selected, value); }
    public bool IsFilterEmpty => Filter.Length == 0;
    public bool IsSearchEmpty => ListIssue == null && !string.IsNullOrWhiteSpace(Filter) && SidebarEntries.Count == 0;
    public event Action? SearchCleared;
    public string Filter
    {
        get => filter;
        set
        {
            bool cleared = !string.IsNullOrWhiteSpace(filter) && string.IsNullOrWhiteSpace(value);
            if (!SetProperty(ref filter, value)) return;
            OnPropertyChanged(nameof(IsFilterEmpty));
            ApplyFilter();
            OnPropertyChanged(nameof(IsSearchEmpty));
            if (cleared) SearchCleared?.Invoke();
        }
    }

    public void Cancel() => RefreshCommand.Cancel();

#if DEBUG
    internal void ApplyDebugSnapshotFixture(
        IReadOnlyList<VmListItem> fixtureVms,
        IReadOnlyList<VmGroup> fixtureGroups,
        Guid primaryVmId)
    {
        Cancel();
        foreach (var vm in all) vm.PropertyChanged -= OnVmPropertyChanged;
        all = fixtureVms.ToArray();
        groups = fixtureGroups.ToArray();
        collapsedGroupIds.Clear();
        hasLoadedOnce = true;
        lastLoadSucceeded = true;
        foreach (var vm in all) vm.PropertyChanged += OnVmPropertyChanged;

        if (filter.Length > 0)
        {
            filter = "";
            OnPropertyChanged(nameof(Filter));
            OnPropertyChanged(nameof(IsFilterEmpty));
        }

        SidebarEntries.Clear();
        Items.Clear();
        ApplyFilter();
        Selected = Items.FirstOrDefault(vm => vm.Id == primaryVmId) ?? Items.FirstOrDefault();
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(IsEmptyHost));
        OnPropertyChanged(nameof(IsSearchEmpty));
    }
#endif

    internal bool ContainsVm(Guid vmId) => all.Any(vm => vm.Id == vmId);

    internal void MarkUnregistered(Guid vmId) => suppressedRemovedIds.Add(vmId);

    internal void ClearUnregisteredSuppression(Guid vmId) => suppressedRemovedIds.Remove(vmId);

    internal bool RemoveVm(Guid vmId)
    {
        var target = all.FirstOrDefault(vm => vm.Id == vmId);
        if (target == null) return false;

        int previousVisibleIndex = Array.FindIndex(currentVisible, vm => vm.Id == vmId);
        target.PropertyChanged -= OnVmPropertyChanged;
        all = all.Where(vm => vm.Id != vmId).ToArray();
        Cache.Invalidate(vmId);
        Cache.Retain(all.Select(vm => vm.Id).ToHashSet());
        ApplyFilter(preferredFallbackIndex: previousVisibleIndex);
        OnPropertyChanged(nameof(IsEmptyHost));
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        Cancel();
        var queryToDispose = Interlocked.Exchange(ref sharedQuery, null);
        if (queryToDispose != null)
            await UiEvent.DisposeAsyncBounded(queryToDispose, nameof(VirtualMachinesPageViewModel));
        if (!RefreshCommand.IsRunning)
            refreshGate.Dispose();
    }

    internal void SetSidebarRebuildDeferred(bool defer)
    {
        if (deferSidebarRebuild == defer) return;
        deferSidebarRebuild = defer;
        if (!defer && pendingSidebarRebuild)
        {
            pendingSidebarRebuild = false;
            ApplyFilter();
            OnPropertyChanged(nameof(HasGroups));
            OnPropertyChanged(nameof(IsEmptyHost));
        }
    }

    internal Task<bool> SilentRefreshAsync(CancellationToken cancellationToken) =>
        ExecuteRefreshAsync(silent: true, cancellationToken);

    private Task RefreshAsync(CancellationToken cancellationToken) =>
        ExecuteRefreshAsync(silent: false, cancellationToken);

    private static async Task<string?> ReadHostIssueAsync(CancellationToken token)
    {
        try
        {
            var status = await AppBackend.Current.Host.GetHyperVDiagnosticsAsync().WaitAsync(token);
            return VmSidebarSyncRules.HostIssue(status);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return L10n.Get("Host_Env_HvInfo_Unknown");
        }
    }

    private void SetListIssue(string message)
    {
        lastLoadSucceeded = false;
        ListIssue = message;
        OnPropertyChanged(nameof(IsEmptyHost));
        OnPropertyChanged(nameof(IsSearchEmpty));
    }

    private async Task<bool> ExecuteRefreshAsync(bool silent, CancellationToken cancellationToken)
    {
        if (disposed || cancellationToken.IsCancellationRequested) return false;
        bool gateAcquired = false;
        try
        {
            if (silent)
            {
                if (!await refreshGate.WaitAsync(0, cancellationToken)) return false;
            }
            else
            {
                await refreshGate.WaitAsync(cancellationToken);
            }
            gateAcquired = true;
            if (disposed) return false;

            // Read only the list's fields. Hardware, disks and performance are loaded by their own pages later.
            Task<BackendResult<VmQueryResult>> ReadListAsync() => Task.Run(async () =>
            {
                var query = sharedQuery ??= AppBackend.Current.Query.CreateScope();
                try
                {
                    return await query.QueryAsync(new VmQueryRequest(
                        (VmQueryField[])[VmIdentityFields.Name, VmIdentityFields.State, VmIdentityFields.Uptime,
                        VmMetadataFields.Key, VmMetadataFields.Value]), cancellationToken).ConfigureAwait(false);
                }
                catch when (!cancellationToken.IsCancellationRequested)
                {
                    if (ReferenceEquals(sharedQuery, query))
                    {
                        sharedQuery = null;
                        try { await query.DisposeAsync().ConfigureAwait(false); }
                        catch (Exception) { }
                    }
                    throw;
                }
            }, cancellationToken);
            var responseTask = ReadListAsync();
            var groupTask = SafeReadGroupsAsync();
            try
            {
                await Task.WhenAll(responseTask, groupTask).WaitAsync(cancellationToken);
                // VMMS may have restarted between the first inventory and diagnostics.
                // Confirm lost rows once against the now healthy host before evicting anything.
                for (int attempt = 0; ; attempt++)
                {
                    var snapshot = await responseTask;
                    cancellationToken.ThrowIfCancellationRequested();
                    var ids = snapshot.HasData
                        ? snapshot.Data.VirtualMachines.Select(row => Guid.Parse(row.Key)).ToHashSet()
                        : null;
                    bool missing = ids != null && all.Any(vm => !ids.Contains(vm.Id));
                    if (ids is { Count: > 0 } && !missing && ListIssue == null) break;
                    string? issue = await ReadHostIssueAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (issue != null || !snapshot.HasData)
                    {
                        SetListIssue(issue ?? (snapshot.Success ? L10n.Get("VmList_ReadFailed") : CoreMessageResolver.ResolveError(snapshot)));
                        return false;
                    }
                    if (!missing || attempt != 0) break;
                    responseTask = ReadListAsync();
                    await responseTask.WaitAsync(cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                UiEvent.ObserveFault(responseTask, nameof(VirtualMachinesPageViewModel));
                UiEvent.ObserveFault(groupTask, nameof(VirtualMachinesPageViewModel));
                throw;
            }
            catch (Exception error)
            {
                string? issue = await ReadHostIssueAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                SetListIssue(issue ?? CoreMessageResolver.ResolveException(error));
                return false;
            }
            var response = await responseTask;
            var groupSnapshot = await groupTask;
            cancellationToken.ThrowIfCancellationRequested();
            var previous = all.ToDictionary(vm => vm.Id);
            var updated = new List<VmListItem>();
            int missingFields = 0;
            foreach (var row in response.Data!.VirtualMachines)
            {
                var id = Guid.Parse(row.Key);
                if (suppressedRemovedIds.Contains(id)) continue;
                previous.TryGetValue(id, out var old);
                var name = row.Get(VmIdentityFields.Name);
                var state = row.Get(VmIdentityFields.State);
                var uptime = row.Get(VmIdentityFields.Uptime);
                if (!name.HasValue || !state.HasValue || !uptime.HasValue) missingFields++;
                // 同一虚拟机沿用原列表对象，刷新不应被视为切换虚拟机并结束设置流程。
                var item = old ?? new VmListItem(id, id.ToString(), null, L10n.Get("VmList_UptimeUnavailable"));
                if (name.HasValue) item.Name = name.Value!;
                // The dashboard only monitors the selected VM. Also retire snapshots for off-screen restarts.
                if (old != null && ((state.HasValue && old.PowerState != state.Value) ||
                    (uptime.HasValue && TimeSpan.TryParseExact(old.Uptime, @"d\.hh\:mm\:ss",
                        System.Globalization.CultureInfo.InvariantCulture, out var previousUptime) &&
                     uptime.Value < previousUptime)))
                {
                    Cache.Invalidate(id);
                    Cache.Settings.InvalidateVm(id);
                }
                if (state.HasValue) item.PowerState = state.Value;
                if (uptime.HasValue) item.Uptime = uptime.Value.ToString(@"d\.hh\:mm\:ss");
                if (OsIconSource.ReadName(row) is { } iconName) item.OsIconName = iconName;
                updated.Add(item);
            }
            foreach (var vm in all) vm.PropertyChanged -= OnVmPropertyChanged;
            all = updated;
            if (groupSnapshot != null) groups = groupSnapshot.Groups;
            hasLoadedOnce = true;
            lastLoadSucceeded = true;
            ListIssue = null;
            if (Selected is { } selectedVm && previous.ContainsKey(selectedVm.Id) && !ContainsVm(selectedVm.Id))
                SelectedVmMissing?.Invoke(selectedVm);
            foreach (var vm in all) vm.PropertyChanged += OnVmPropertyChanged;
            Cache.Retain(all.Select(vm => vm.Id).ToHashSet());
            if (deferSidebarRebuild)
                pendingSidebarRebuild = true;
            else
                ApplyFilter();
            OnPropertyChanged(nameof(HasGroups));
            OnPropertyChanged(nameof(IsEmptyHost));
            OnPropertyChanged(nameof(IsSearchEmpty));
            if (!silent && missingFields > 0) ErrorOccurred?.Invoke(L10n.Format("VmList_MissingFields", missingFields));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            SetListIssue(CoreMessageResolver.ResolveException(exception));
            return false;
        }
        finally
        {
            if (gateAcquired) refreshGate.Release();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(VmListItem.IsRunning)) return;
        if (deferSidebarRebuild)
        {
            pendingSidebarRebuild = true;
            return;
        }
        ApplyFilter();
    }

    private void ApplyFilter(int preferredFallbackIndex = -1)
    {
        var selectedId = Selected?.Id;
        var visible = all.Where(vm => VmSidebarSyncRules.MatchesSearch(vm.Name, vm.Id, Filter))
            .OrderByDescending(vm => vm.IsRunning)
            .ThenBy(vm => vm.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        VmSidebarSyncRules.ReconcileOrderedCollection(Items, visible, Items.Move);

        currentVisible = visible;
        RebuildSidebarEntries(visible);
        var nextSelectedId = VmSidebarSyncRules.ResolveSelectedId(
            visible.Select(vm => vm.Id).ToArray(), selectedId, preferredFallbackIndex);
        Selected = nextSelectedId.HasValue ? Items.FirstOrDefault(vm => vm.Id == nextSelectedId.Value) : null;
    }

    private void RebuildSidebarEntries(VmListItem[] visible)
    {
        var existingGroups = new Dictionary<Guid, VmGroupSidebarEntry>();
        var existingItems = new Dictionary<(Guid? GroupId, Guid VmId), VmItemSidebarEntry>();
        foreach (var entry in SidebarEntries)
        {
            if (entry is VmGroupSidebarEntry groupEntry)
                existingGroups.TryAdd(groupEntry.Id, groupEntry);
            else if (entry is VmItemSidebarEntry itemEntry)
                existingItems.TryAdd((itemEntry.GroupId, itemEntry.Vm.Id), itemEntry);
        }
        var desired = new List<VmSidebarEntry>(visible.Length + groups.Count);

        var visibleById = visible.ToDictionary(v => v.Id);
        var groupedIds = new HashSet<Guid>();
        bool hasFilter = !string.IsNullOrWhiteSpace(Filter);

        foreach (var group in groups)
        {
            if (group.Kind != VmGroupKind.VirtualMachines) continue;
            var members = group.VmIds
                .Distinct()
                .Where(visibleById.ContainsKey)
                .Select(id => visibleById[id])
                .OrderByDescending(v => v.IsRunning)
                .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            foreach (var member in members)
                groupedIds.Add(member.Id);

            if (hasFilter && members.Length == 0) continue;

            bool collapsed = !hasFilter && collapsedGroupIds.Contains(group.Id);
            if (existingGroups.TryGetValue(group.Id, out var groupEntry))
            {
                groupEntry.Name = group.Name;
                groupEntry.IsCollapsed = collapsed;
                groupEntry.MemberCount = members.Length;
                groupEntry.ShowCount = collapsed;
            }
            else
            {
                groupEntry = new VmGroupSidebarEntry(group.Id, group.Name, collapsed, members.Length, showCount: collapsed);
            }
            desired.Add(groupEntry);

            if (!collapsed)
            {
                foreach (var member in members)
                {
                    if (!existingItems.TryGetValue((group.Id, member.Id), out var itemEntry))
                        itemEntry = new VmItemSidebarEntry(member, group.Id);
                    desired.Add(itemEntry);
                }
            }
        }

        foreach (var vm in visible)
        {
            if (!groupedIds.Contains(vm.Id))
            {
                if (!existingItems.TryGetValue((null, vm.Id), out var itemEntry))
                    itemEntry = new VmItemSidebarEntry(vm, null);
                desired.Add(itemEntry);
            }
        }

        VmSidebarSyncRules.ReconcileOrderedCollection(SidebarEntries, desired, SidebarEntries.Move);
    }

    private static async Task<VmGroupSnapshot?> SafeReadGroupsAsync()
    {
        try { return await AppBackend.Current.Lifecycle.ReadGroupsAsync().ConfigureAwait(false); }
        catch { return null; }
    }

    public VmGroup? FindGroupForVm(Guid vmId) =>
        groups.FirstOrDefault(g => g.Kind == VmGroupKind.VirtualMachines && g.VmIds.Contains(vmId));

    public void ToggleGroupCollapsed(Guid groupId)
    {
        if (!collapsedGroupIds.Add(groupId))
            collapsedGroupIds.Remove(groupId);
        RebuildSidebarEntries(currentVisible);
    }

    public void ExpandAllGroups()
    {
        collapsedGroupIds.Clear();
        RebuildSidebarEntries(currentVisible);
    }

    public void CollapseAllGroups()
    {
        foreach (var group in groups)
            collapsedGroupIds.Add(group.Id);
        RebuildSidebarEntries(currentVisible);
    }

    public async Task ReloadGroupsAsync()
    {
        var snapshot = await SafeReadGroupsAsync();
        if (snapshot != null)
        {
            groups = snapshot.Groups;
            ApplyFilter();
            OnPropertyChanged(nameof(HasGroups));
        }
    }

    public async Task<Guid> CreateGroupAsync(string name, Guid? initialVmId = null, Guid? initialVmSourceGroupId = null)
    {
        string finalName = string.IsNullOrWhiteSpace(name) ? L10n.Format("VmList_DefaultGroup", groups.Count + 1) : name.Trim();
        var groupId = await AppBackend.Current.Lifecycle.CreateGroupAsync(finalName, VmGroupKind.VirtualMachines, null);
        if (initialVmId is { } vmId)
            await AppBackend.Current.Lifecycle.MoveGroupMembersAsync((VmGroupMove[])[new VmGroupMove(vmId, IsGroup: false, initialVmSourceGroupId)], groupId);
        collapsedGroupIds.Remove(groupId);
        await ReloadGroupsAsync();
        return groupId;
    }

    public async Task RenameGroupAsync(Guid groupId, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        await AppBackend.Current.Lifecycle.RenameGroupAsync(groupId, newName.Trim());
        await ReloadGroupsAsync();
    }

    public async Task DeleteGroupAsync(Guid groupId)
    {
        await AppBackend.Current.Lifecycle.DeleteGroupAsync(groupId);
        collapsedGroupIds.Remove(groupId);
        await ReloadGroupsAsync();
    }

    public async Task MoveVmToGroupAsync(Guid vmId, Guid? sourceGroupId, Guid? targetGroupId)
    {
        if (sourceGroupId == targetGroupId) return;
        await AppBackend.Current.Lifecycle.MoveGroupMembersAsync((VmGroupMove[])[new VmGroupMove(vmId, IsGroup: false, sourceGroupId)], targetGroupId);
        if (targetGroupId is { } target) collapsedGroupIds.Remove(target);
        await ReloadGroupsAsync();
    }

    public async Task RenameVmAsync(Guid vmId, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        var res = await AppBackend.Current.Lifecycle.RenameVmAsync(vmId, newName.Trim());
        if (!res.Success) throw new InvalidOperationException(CoreMessageResolver.ResolveError(res));
        var item = all.FirstOrDefault(v => v.Id == vmId);
        if (item != null) item.Name = newName.Trim();
        ApplyFilter();
    }

    internal static string StateText(VmState state) => L10n.Get(state switch
    {
        VmState.Running => "VmState_Running",
        VmState.PoweredOff => "VmState_PoweredOff",
        VmState.Saved => "VmState_Saved",
        VmState.Suspended => "VmState_Suspended",
        VmState.Starting => "VmState_Starting",
        VmState.ShuttingDown => "VmState_ShuttingDown",
        VmState.Saving => "VmState_Saving",
        VmState.Stopping => "VmState_Stopping",
        VmState.Resuming => "VmState_Resuming",
        VmState.Suspending => "VmState_Suspending",
        VmState.MergingDisks => "VmState_MergingDisks",
        VmState.Processing => "VmState_Processing",
        VmState.WaitingToStart => "VmState_WaitingToStart",
        VmState.FastSaved => "VmState_FastSaved",
        VmState.FastSaving => "VmState_FastSaving",
        VmState.ForceShuttingDown => "VmState_ForceShuttingDown",
        VmState.ForceRestarting => "VmState_ForceRestarting",
        VmState.Hibernated => "VmState_Hibernated",
        VmState.InTest => "VmState_InTest",
        VmState.Deferred => "VmState_Deferred",
        VmState.NotApplicable => "VmState_NotApplicable",
        VmState.Other => "VmState_Other",
        _ => "VmState_Unknown"
    });
}
