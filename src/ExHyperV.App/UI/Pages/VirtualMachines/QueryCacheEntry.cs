using ExHyperV.App.Backend;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed record CacheSnapshot<T>(T Value, bool IsFresh);

internal interface IQueryCacheEntry
{
    void Retire();
}

internal sealed class QueryCacheEntry<T>(Func<Task<T>> read, TimeProvider clock, TimeSpan? freshness = null) : IQueryCacheEntry
{
    private readonly TimeSpan freshFor = freshness ?? TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxDisplayAge = TimeSpan.FromMinutes(2);
    private readonly object gate = new();
    private long revision;
    private long timestamp;
    private bool hasValue;
    private bool retired;
    private T value = default!;
    private Task<T>? pending;

    public CacheSnapshot<T>? TryGet()
    {
        lock (gate)
        {
            if (!hasValue) return null;
            var age = clock.GetElapsedTime(timestamp);
            return age < freshFor || age < MaxDisplayAge ? new(value, age < freshFor) : null;
        }
    }

    public Task<T> GetAsync(bool forceRefresh, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (retired) throw new CacheInvalidatedException();
            if (!forceRefresh && hasValue && IsFresh()) return Task.FromResult(value);
            long version = revision;
            // A caller can leave while the shared WMI read continues for the next view.
            pending ??= Task.Run(() => ReadAsync(version));
            return pending.WaitAsync(token);
        }
    }

    private bool IsFresh() => clock.GetElapsedTime(timestamp) < freshFor;

    private async Task<T> ReadAsync(long version)
    {
        try
        {
            T result = await read().ConfigureAwait(false);
            lock (gate)
            {
                if (revision != version) throw new CacheInvalidatedException();
                timestamp = clock.GetTimestamp();
                hasValue = true;
                return value = result;
            }
        }
        finally
        {
            lock (gate)
            {
                if (revision == version) pending = null;
            }
        }
    }

    public void Retire()
    {
        lock (gate)
        {
            retired = true;
            Invalidate();
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            revision++;
            hasValue = false;
            value = default!;
            pending = null;
        }
    }
}

internal sealed class CacheInvalidatedException : OperationCanceledException;

internal static class CacheRead
{
    public static async Task<T> DataAsync<T>(Task<BackendResult<T>> read)
    {
        var result = await read.ConfigureAwait(false);
        return result.HasData ? result.Data : throw new BackendOperationException(BackendResult.FromFailure(result));
    }
}
