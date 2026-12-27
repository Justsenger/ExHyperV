using ExHyperV.Models;
using ExHyperV.Server.Localization;
using ExHyperV.Services;

namespace ExHyperV.Server.Api;

internal sealed class FrameScope
{
    private readonly CancellationTokenSource stop = new();
    internal CancellationToken Token => stop.Token;
    internal void Cancel() => _ = stop.CancelAsync();
    internal Task? CapacityAvailable { get; set; }
}

internal sealed class ApiObjects
{
    internal sealed class Entry(object value, bool owned, long sequence)
    {
        public object Value { get; } = value;
        public bool Owned { get; set; } = owned;
        public long Sequence { get; } = sequence;
        public Guid? ResultOwner;
        public int Uses;
        public bool Releasing;
        public FrameScope? FrameScope;
        public bool ScopeClosed;
        public HashSet<Guid> Parents { get; } = [];
        public SemaphoreSlim Calls { get; } = new(1, 1);
    }

    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];
    private readonly Dictionary<object, Guid> identities = new(ReferenceEqualityComparer.Instance);
    private readonly AsyncLocal<Guid?> packingResult = new();
    private long sequence;
    private bool stopping;
    private int reservedSlots;
    private long reservedBytes;
    private const int MaxObjects = 4096;
    private const long MaxBinaryBytes = 128L * 1024 * 1024;
    private TaskCompletionSource? capacityChanged;

    public int Count { get { lock (gate) return entries.Count; } }

    // Stop admitting new work at the budget. Always register resources already returned by Core
    // so cleanup receipts remain reachable even when a single result exceeds the budget.
    public void RequireCapacity(long additionalBytes = 0)
    {
        lock (gate) CheckCapacity(1, additionalBytes);
    }

    private void CheckCapacity(int slots, long bytes)
    {
        if (stopping) throw new InvalidOperationException(L.Get("Common_ServerStopping"));
        if (entries.Count + reservedSlots + slots > MaxObjects) throw new InvalidOperationException(L.Get("Objects_MaxCount"));
        if (RetainedBytes() + reservedBytes + bytes > MaxBinaryBytes)
            throw new InvalidOperationException(L.Get("Objects_MaxBinaryBuffer"));
    }

    internal BinaryReservation ReserveBinary(long byteLength)
    {
        lock (gate)
        {
            CheckCapacity(1, byteLength);
            var reservation = new BinaryReservation(this, byteLength);
            reservedSlots++;
            reservedBytes += byteLength;
            return reservation;
        }
    }

    internal sealed class BinaryReservation(ApiObjects owner, long byteLength) : IDisposable
    {
        private bool released;

        internal Guid Commit(byte[] buffer, bool owned, Guid? parent, CancellationToken token)
        {
            lock (owner.gate)
            {
                token.ThrowIfCancellationRequested();
                if (released || buffer.LongLength != byteLength) throw new InvalidOperationException();
                // Calls that already returned from Core may register cleanup receipts while the copy runs.
                owner.CheckCapacity(0, 0);
                if (parent is Guid id) _ = owner.Get(id);
                var handle = owner.Add(buffer, owned, parent);
                if (parent is Guid parentId) owner.entries[handle].FrameScope = owner.entries[parentId].FrameScope;
                Release();
                return handle;
            }
        }

        public void Dispose() { lock (owner.gate) Release(); }

        private void Release()
        {
            if (released) return;
            released = true;
            owner.reservedSlots--;
            owner.reservedBytes -= byteLength;
            owner.SignalCapacity();
        }
    }

    // Frame callbacks transfer existing leases. Admit the entire packet atomically or leave it in the queue.
    internal bool TryAddFrames(ConsoleFrame[] frames, out Guid[] ids, FrameScope? scope = null)
    {
        lock (gate)
        {
            ids = [];
            if (scope?.Token.IsCancellationRequested == true) return false;
            if (stopping || entries.Count + reservedSlots + frames.Length > MaxObjects ||
                RetainedBytes() + reservedBytes + frames.Sum(f => (long)f.ByteLength) > MaxBinaryBytes)
            {
                if (scope != null) scope.CapacityAvailable = (capacityChanged ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                return false;
            }
            ids = frames.Select(frame => Add(frame)).ToArray();
            foreach (Guid id in ids) entries[id].FrameScope = scope;
            return true;
        }
    }

    internal void CloseFrameScope(FrameScope scope)
    {
        lock (gate)
        {
            scope.Cancel();
            foreach (var (id, entry) in entries.Where(pair => pair.Value.FrameScope == scope).ToArray())
            {
                entry.ScopeClosed = true;
                if (entries.ContainsKey(id) && entry.Uses == 0 && !entry.Releasing) ReleaseScoped(id, entry);
            }
        }
    }

    private void ReleaseScoped(Guid id, Entry entry)
    {
        entries.Remove(id);
        identities.Remove(entry.Value);
        if (entry.Value is ConsoleFrame frame) frame.Dispose();
        InvalidateChildren(id);
        SignalCapacity();
    }

    private void SignalCapacity()
    {
        capacityChanged?.TrySetResult();
        capacityChanged = null;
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
                ConsoleAudioPacket packet => packet.Samples.Length,
                ExHyperV.Models.VmScreenshotImage image => image.Stride > 0
                    ? (long)image.Stride * image.Height
                    : (long)image.Width * image.Height * 2L,
                _ => 0L
            };
        }
        catch (ObjectDisposedException) { return 0; }
    }

    private long RetainedBytes() => entries.Values.Sum(entry => RetainedBytes(entry.Value));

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

    // Pack may register nested resources and ref/out values. Only attribute new identities
    // to this call, never other requests sharing the same session.
    internal T TrackResult<T>(Guid operationId, Func<T> pack)
    {
        Guid? previous = packingResult.Value;
        packingResult.Value = operationId;
        try { return pack(); }
        finally { packingResult.Value = previous; }
    }

    public Guid Add(object value, bool owned = true, Guid? parent = null)
    {
        lock (gate)
        {
            if (identities.TryGetValue(value, out var existing))
            {
                // Borrowing an existing object never transfers ownership to the caller.
                if (entries[existing].ResultOwner != packingResult.Value) entries[existing].ResultOwner = null;
                if (parent.HasValue && parent != existing) entries[existing].Parents.Add(parent.Value);
                return existing;
            }
            Guid id = value is GpuDeploymentSession gpu ? gpu.GetStatus().SessionId : Guid.NewGuid();
            var entry = new Entry(value, owned, ++sequence) { ResultOwner = packingResult.Value };
            if (parent.HasValue) entry.Parents.Add(parent.Value);
            entries.Add(id, entry);
            identities.Add(value, id);
            return id;
        }
    }

    public object Get(Guid id)
    {
        lock (gate)
            return entries.TryGetValue(id, out var entry) && !entry.Releasing && !entry.ScopeClosed ? entry.Value
                : throw new ArgumentException(L.Get("Objects_InvalidHandle"));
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
        entries[id].ResultOwner = null;
        entries[id].Uses++;
        foreach (Guid parent in entries[id].Parents) AcquireTree(parent, held);
    }

    internal void Return(HashSet<Guid> held)
    {
        lock (gate)
        {
            foreach (Guid id in held)
                if (entries.TryGetValue(id, out var entry) && --entry.Uses == 0 && entry.ScopeClosed) ReleaseScoped(id, entry);
            held.Clear();
        }
    }

    internal sealed class Lease : IDisposable
    {
        private readonly ApiObjects owner;
        private readonly HashSet<Guid> held = [];
        public object Value { get; }
        internal CancellationToken ScopeToken { get; }
        internal Lease(ApiObjects owner, Guid id)
        {
            this.owner = owner;
            lock (owner.gate)
            {
                owner.Acquire(id, held);
                var entry = owner.entries[id];
                Value = entry.Value;
                ScopeToken = entry.FrameScope?.Token ?? default;
            }
        }
        public void Dispose() { owner.Return(held); }
    }
    public Lease Use(Guid id) => new(this, id);

    internal SemaphoreSlim Calls(Guid id) { lock (gate) return entries[id].Calls; }
    public object[] List()
    {
        lock (gate) return entries.Select(pair => (object)new
        { handle = pair.Key, type = ApiCatalog.TypeName(pair.Value.Value.GetType()), owned = pair.Value.Owned, activeCalls = pair.Value.Uses }).ToArray();
    }

    public async Task<object> ReleaseAsync(Guid id, Guid? undeliveredResult = null)
    {
        Entry entry;
        lock (gate)
        {
            if (undeliveredResult.HasValue && (!entries.TryGetValue(id, out var candidate)
                || candidate.ResultOwner != undeliveredResult || candidate.Releasing))
                return new { success = false, handle = id };
            _ = Get(id);
            entry = entries[id];
            if (entry.Uses != 0) throw new InvalidOperationException(L.Get("Objects_ActiveCalls"));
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
                        throw new InvalidOperationException(L.Format("Objects_GpuCleanupPending", result.CleanupError ?? result.Error ?? result.State.ToString()));
                }
                if (entry.Value is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
                else if (entry.Value is IDisposable disposable) disposable.Dispose();
                if (entry.Value is VmImportSession import && import.CleanupState.ToString() is "Failed" or "Deferred")
                    throw new InvalidOperationException(L.Format("Objects_ImportCleanupPending", import.CleanupError));
            }
            lock (gate)
            {
                entries.Remove(id); identities.Remove(entry.Value);
                // Borrowed children are invalid once their owning parent has been released.
                InvalidateChildren(id);
                SignalCapacity();
            }
            return new { success = true, handle = id };
        }
        catch { lock (gate) entry.Releasing = false; throw; }
    }

    private void InvalidateChildren(Guid parent)
    {
        foreach (var pair in entries.Where(pair => !pair.Value.Owned && pair.Value.Parents.Contains(parent)).ToArray())
        {
            entries.Remove(pair.Key); identities.Remove(pair.Value.Value);
            InvalidateChildren(pair.Key);
        }
        foreach (var entry in entries.Values) entry.Parents.Remove(parent);
    }

    internal Guid[] ReverseOrder(Guid? resultOwner = null)
    {
        lock (gate) return entries.Where(pair => !resultOwner.HasValue || pair.Value.ResultOwner == resultOwner)
            .OrderByDescending(pair => pair.Value.Sequence).Select(pair => pair.Key).ToArray();
    }
}
