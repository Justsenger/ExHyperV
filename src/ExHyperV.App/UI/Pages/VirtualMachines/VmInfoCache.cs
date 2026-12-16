using ExHyperV.App.Backend;
using System.Runtime.CompilerServices;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed class VmRemovedFromHostException(Guid vmId, string message) : InvalidOperationException(message)
{
    internal Guid VmId { get; } = vmId;
}

public sealed class VmInfoCache
{
    internal VmSettingsCache Settings { get; } = new();

    private sealed class Slot(int revision)
    {
        public readonly int Revision = revision;
        public VmQueryRow? Row;
        public long ReadAt;
        public long Access = TimeProvider.System.GetTimestamp();
    }

    private readonly ConditionalWeakTable<IHyperVBackend, Dictionary<Guid, Slot>> sessions = new();
    private Dictionary<Guid, Slot> Current => sessions.GetValue(AppBackend.Current, static _ => []);
    private readonly SemaphoreSlim reader = new(1, 1);
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(30);
    private int nextRevision;

    // Each recreated slot gets a new identity. No tombstones for deleted machines.
    private Slot GetSlot(Dictionary<Guid, Slot> slots, Guid id)
    {
        if (slots.TryGetValue(id, out var existing)) return existing;
        if (slots.Count >= 8) slots.Remove(slots.MinBy(p => p.Value.Access).Key);
        return slots[id] = new Slot(Interlocked.Increment(ref nextRevision));
    }

    public VmQueryRow? GetSnapshot(Guid id)
    {
        var slots = Current;
        lock (slots)
        {
            var slot = GetSlot(slots, id);
            slot.Access = TimeProvider.System.GetTimestamp();
            return TimeProvider.System.GetElapsedTime(slot.ReadAt) < TimeSpan.FromMinutes(2) ? slot.Row : null;
        }
    }

    public void Invalidate(Guid id)
    {
        var slots = Current;
        lock (slots) slots.Remove(id);
    }

    internal int GetRevision(Guid id)
    {
        var slots = Current;
        lock (slots) return GetSlot(slots, id).Revision;
    }

    internal bool UpdateDetailsIfUnchanged(Guid id, int expectedRevision, VmQueryRow row)
    {
        var slots = Current;
        lock (slots)
        {
            if (!slots.TryGetValue(id, out var slot) || slot.Revision != expectedRevision) return false;
            slot.Row = row;
            slot.ReadAt = TimeProvider.System.GetTimestamp();
            return true;
        }
    }

    public void Retain(IReadOnlySet<Guid> ids)
    {
        Settings.Retain(ids);
        var slots = Current;
        lock (slots)
        {
            foreach (var pair in slots.ToArray())
                if (!ids.Contains(pair.Key) || TimeProvider.System.GetElapsedTime(pair.Value.Access) >= TimeSpan.FromMinutes(10))
                    slots.Remove(pair.Key);
        }
    }

    public async Task<VmQueryRow> LoadDetailsAsync(Guid id, CancellationToken token)
    {
        await reader.WaitAsync(token).ConfigureAwait(false);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var backend = AppBackend.Current;
                var slots = sessions.GetValue(backend, static _ => []);
                int revision;
                lock (slots)
                {
                    var slot = GetSlot(slots, id);
                    revision = slot.Revision;
                    if (slot.Row != null && TimeProvider.System.GetElapsedTime(slot.ReadAt) < Freshness) return slot.Row;
                }
                var query = backend.Query.CreateScope();
                var queryTask = Task.Run(() => query.QueryAsync(new VmQueryRequest(VmDashboardView.ConfigurationFields, (Guid[])[id]), token), token);
                BackendResult<VmQueryResult> result;
                try
                {
                    result = await queryTask.WaitAsync(token).ConfigureAwait(false);
                }
                finally
                {
                    UiEvent.DisposeAfter(queryTask, query);
                }
                token.ThrowIfCancellationRequested();
                if (!result.HasData) throw new InvalidOperationException(CoreMessageResolver.ResolveError(result));
                var row = result.Data!.VirtualMachines.FirstOrDefault()
                    ?? throw new VmRemovedFromHostException(id, L10n.Get("Dash_VmNotInHost"));
                if (!ReferenceEquals(backend, AppBackend.Current)) throw new CacheInvalidatedException();
                if (!UpdateDetailsIfUnchanged(id, revision, row)) continue;
                return row;
            }
        }
        finally { reader.Release(); }
    }
}
