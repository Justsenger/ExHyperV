using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Api;

public sealed class ApiObjects
{
    internal sealed class Entry(object value, bool owned, long sequence)
    {
        public object Value { get; } = value;
        public bool Owned { get; set; } = owned;
        public long Sequence { get; } = sequence;
        public int Uses;
        public bool Releasing;
        public HashSet<Guid> Parents { get; } = [];
        public SemaphoreSlim Calls { get; } = new(1, 1);
    }

    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];
    private readonly Dictionary<object, Guid> identities = new(ReferenceEqualityComparer.Instance);
    private const int MaxObjects = 4096;
    private const long MaxBinaryBytes = 128L * 1024 * 1024;
    private int reservedObjects;
    private long reservedBytes;
    private long sequence;
    private bool stopping;

    public int Count { get { lock (gate) return entries.Count; } }
    internal bool IsStopping { get { lock (gate) return stopping; } }
    internal int CountOf<T>() { lock (gate) return entries.Values.Count(entry => entry.Value is T); }
    internal T[] ValuesOf<T>() { lock (gate) return entries.Values.Where(entry => !entry.Releasing).Select(entry => entry.Value).OfType<T>().ToArray(); }

    // Stop admitting new work at the budget; always register resources already returned by Core
    // so cleanup receipts remain reachable even when a single result exceeds the budget.
    public void RequireCapacity(long additionalBytes = 0)
    {
        lock (gate) RequireCapacityLocked(additionalBytes);
    }

    private void RequireCapacityLocked(long additionalBytes)
    {
        if (stopping) throw new InvalidOperationException(L.Get("Exec_Stopping"));
        if (entries.Count + reservedObjects >= MaxObjects) throw new InvalidOperationException(L.Get("Obj_MaxObjects"));
        long bytes = entries.Values.Sum(entry => RetainedBytes(entry.Value));
        if (bytes + reservedBytes + additionalBytes > MaxBinaryBytes) throw new InvalidOperationException(L.Get("Obj_MaxBinaryBuffer"));
    }

    internal CapacityReservation ReserveCapacity(long bytes)
    {
        lock (gate)
        {
            RequireCapacityLocked(bytes);
            var reservation = new CapacityReservation(this, bytes);
            reservedObjects++;
            reservedBytes += bytes;
            return reservation;
        }
    }

    internal sealed class CapacityReservation(ApiObjects owner, long bytes) : IDisposable
    {
        private bool active = true;

        internal Guid Commit(object value, CancellationToken cancellationToken)
        {
            lock (owner.gate)
            {
                if (!active) throw new ObjectDisposedException(nameof(CapacityReservation));
                ReleaseLocked();
                cancellationToken.ThrowIfCancellationRequested();
                // Core results may have been registered since reservation, so check again at insertion.
                owner.RequireCapacityLocked(RetainedBytes(value));
                return owner.Add(value);
            }
        }

        public void Dispose()
        {
            lock (owner.gate)
                if (active) ReleaseLocked();
        }

        private void ReleaseLocked()
        {
            active = false;
            owner.reservedObjects--;
            owner.reservedBytes -= bytes;
        }
    }

    // Frame callbacks transfer existing leases. Admit the entire packet atomically or leave it in the queue.
    internal bool TryAddFrames(ConsoleFrame[] frames, out Guid[] ids)
    {
        lock (gate)
        {
            ids = [];
            if (stopping || entries.Count + reservedObjects + frames.Length > MaxObjects ||
                entries.Values.Sum(e => RetainedBytes(e.Value)) + reservedBytes + frames.Sum(f => (long)f.ByteLength) > MaxBinaryBytes)
                return false;
            ids = frames.Select(frame => Add(frame)).ToArray();
            return true;
        }
    }

    private static long RetainedBytes(object value)
    {
        try
        {
            return value switch
            {
                byte[] buffer => buffer.LongLength,
                MemoryStream stream => stream.Length,
                ConsoleFrame frame => frame.ByteLength,
                ExHyperV.Models.VmScreenshotImage image => image.Stride > 0
                    ? (long)image.Stride * image.Height
                    : (long)image.Width * image.Height * 2L,
                _ => 0L
            };
        }
        catch (ObjectDisposedException) { return 0; }
    }

    internal void RequestStop()
    {
        GpuDeploymentSession[] gpu;
        lock (gate) { stopping = true; gpu = entries.Values.Select(entry => entry.Value).OfType<GpuDeploymentSession>().ToArray(); }
        foreach (var session in gpu) session.RequestCancellation();
    }

    internal async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (gate) if (entries.Values.All(entry => entry.Uses == 0)) return;
            await Task.Delay(20, cancellationToken);
        }
    }

    public Guid Add(object value, bool owned = true, Guid? parent = null)
    {
        lock (gate)
        {
            if (identities.TryGetValue(value, out var existing))
            {
                // Borrowing an existing object never transfers ownership to the caller.
                if (parent.HasValue && parent != existing) entries[existing].Parents.Add(parent.Value);
                return existing;
            }
            Guid id = value is GpuDeploymentSession gpu ? gpu.GetStatus().SessionId : Guid.NewGuid();
            var entry = new Entry(value, owned, ++sequence);
            if (parent.HasValue) entry.Parents.Add(parent.Value);
            entries.Add(id, entry);
            identities.Add(value, id);
            return id;
        }
    }

    public object Get(Guid id)
    {
        lock (gate)
            return entries.TryGetValue(id, out var entry) && !entry.Releasing ? entry.Value
                : throw new ArgumentException(L.Get("Obj_InvalidHandle"));
    }

    internal void Acquire(Guid id, HashSet<Guid> held)
    {
        lock (gate)
        {
            _ = Get(id);
            var previous = held.ToHashSet();
            try { AcquireTree(id, held); }
            catch
            {
                foreach (Guid added in held.Except(previous).ToArray()) { entries[added].Uses--; held.Remove(added); }
                throw;
            }
        }
    }

    private void AcquireTree(Guid id, HashSet<Guid> held)
    {
        _ = Get(id);
        if (!held.Add(id)) return;
        entries[id].Uses++;
        foreach (Guid parent in entries[id].Parents) AcquireTree(parent, held);
    }

    internal void Return(HashSet<Guid> held)
    {
        lock (gate)
        {
            foreach (Guid id in held) if (entries.TryGetValue(id, out var entry)) entry.Uses--;
            held.Clear();
        }
    }

    public sealed class Lease : IDisposable
    {
        private readonly ApiObjects owner;
        private readonly HashSet<Guid> held = [];
        public object Value { get; }
        internal Lease(ApiObjects owner, Guid id) { this.owner = owner; owner.Acquire(id, held); Value = owner.Get(id); }
        public void Dispose() { owner.Return(held); held.Clear(); }
    }
    public Lease Use(Guid id) => new(this, id);

    internal SemaphoreSlim Calls(Guid id) { lock (gate) return entries[id].Calls; }
    internal void RequireSoleUse(Guid id)
    {
        lock (gate) if (entries[id].Uses > 1) throw new InvalidOperationException(L.Get("Obj_SoleUseRequired"));
    }

    public object[] List()
    {
        lock (gate) return entries.Select(pair => (object)new
        { handle = pair.Key, type = ApiCatalog.TypeName(pair.Value.Value.GetType()), owned = pair.Value.Owned, activeCalls = pair.Value.Uses }).ToArray();
    }

    public async Task<object> ReleaseAsync(Guid handle, bool allowManagedCoordinators = true)
    {
        Entry entry;
        lock (gate)
        {
            _ = Get(handle);
            entry = entries[handle];
            if (!allowManagedCoordinators && GetDedicatedReleaseTool(entry.Value) is { } dedicatedToolName)
                throw new InvalidOperationException(L.Format("Obj_ManagedHandleUseDedicatedTool", handle, dedicatedToolName));
            if (entry.Uses != 0) throw new InvalidOperationException(L.Get("Obj_BusyActiveCalls"));
            entry.Releasing = true;
        }
        try
        {
            if (entry.Owned)
            {
                if (entry.Value is GpuDeploymentSession gpu)
                {
                    var result = await gpu.CancelAsync();
                    if (result.HasPendingCleanup
                        || result.OutcomeUnknown
                        || result.State == GpuDeploymentState.CleanupRequired
                        || !string.IsNullOrEmpty(result.CleanupError))
                        throw new InvalidOperationException(L.Format("Obj_GpuCleanupPending", result.CleanupError ?? result.Error));
                }
                if (entry.Value is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
                else if (entry.Value is IDisposable disposable) disposable.Dispose();
                if (entry.Value is VmImportSession import && import.CleanupState.ToString() is "Failed" or "Deferred")
                    throw new InvalidOperationException(L.Format("Obj_ImportCleanupPending", import.CleanupError));
            }
            lock (gate)
            {
                entries.Remove(handle); identities.Remove(entry.Value);
                // Borrowed children are invalid once their owning parent has been released.
                InvalidateChildren(handle);
            }
            return new { handle };
        }
        catch { lock (gate) entry.Releasing = false; throw; }
    }

    private static string? GetDedicatedReleaseTool(object value) => value switch
    {
        ManagedConsoleSession => "console_disconnect",
        ManagedSerialSession => "console_serial_disconnect",
        ManagedTempIsoDelivery => "vm_iso_eject_files",
        GpuDeploymentSession => "gpu_deployment_release",
        _ => null
    };

    private void InvalidateChildren(Guid parent)
    {
        foreach (var pair in entries.Where(pair => !pair.Value.Owned && pair.Value.Parents.Contains(parent)).ToArray())
        {
            entries.Remove(pair.Key); identities.Remove(pair.Value.Value);
            InvalidateChildren(pair.Key);
        }
        foreach (var entry in entries.Values) entry.Parents.Remove(parent);
    }

    internal Guid[] ReverseOrder()
    {
        lock (gate) return entries.OrderByDescending(pair => pair.Value.Sequence).Select(pair => pair.Key).ToArray();
    }
}
