using ExHyperV.App.UI.Pages.VirtualMachines;
using ExHyperV.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class DeviceCacheTests
{
    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
    }

    private static HostInventoryCache Host(Clock clock, Func<Task<IReadOnlyList<HostGpuInfo>>> gpus) =>
        new(clock, () => Task.FromResult(new PcieInventory(new([], []),
            new Dictionary<Guid, VmState>(), new Dictionary<string, string?>())), gpus,
            () => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>()),
            () => Task.FromResult<IReadOnlyDictionary<Guid, uint>>(new Dictionary<Guid, uint>()));

    [TestMethod]
    public async Task HostPreloadServesFreshHitsAndExpiresAtThirtySeconds()
    {
        var clock = new Clock();
        int reads = 0;
        var host = Host(clock, () =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<IReadOnlyList<HostGpuInfo>>(new List<HostGpuInfo>());
        });

        await Task.WhenAll(host.PreloadGpus(), host.PreloadSwitches(), host.PreloadPcie(), host.PreloadSwitchIovCapacities());
        var first = host.TryGetGpus()!;
        clock.Advance(TimeSpan.FromMilliseconds(29999));
        var hit = host.GetGpusAsync(false, default);
        Assert.IsTrue(hit.IsCompletedSuccessfully);
        Assert.AreSame(first.Value, await hit);
        Assert.AreEqual(1, reads);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.IsFalse(host.TryGetGpus()!.IsFresh);
        Assert.AreSame(first.Value, host.TryGetGpus()!.Value);
        Assert.AreNotSame(first.Value, await host.GetGpusAsync(false, default));
        await host.GetGpusAsync(true, default);
        Assert.AreEqual(3, reads);

        host.InvalidateGpus();
        Assert.IsNull(host.TryGetGpus());
        Assert.IsNotNull(host.TryGetPcie());
        Assert.IsNotNull(host.TryGetSwitches());
        Assert.IsNotNull(host.TryGetSwitchIovCapacities());
        host.InvalidateSwitches();
        host.InvalidatePcie();
        host.InvalidateSwitchIovCapacities();
        Assert.IsNull(host.TryGetSwitches());
        Assert.IsNull(host.TryGetPcie());
        Assert.IsNull(host.TryGetSwitchIovCapacities());
    }

    [TestMethod]
    public async Task HostDeduplicatesWaitersAndRejectsAnInvalidatedPreload()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new TaskCompletionSource<IReadOnlyList<HostGpuInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<HostGpuInfo> replacement = new List<HostGpuInfo>();
        int reads = 0;
        var cache = Host(new(), () =>
        {
            if (Interlocked.Increment(ref reads) > 1) return Task.FromResult(replacement);
            started.SetResult();
            return old.Task;
        });
        var preload = cache.PreloadGpus();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var leave = new CancellationTokenSource();
        var cancelled = cache.GetGpusAsync(false, leave.Token);
        var joined = cache.GetGpusAsync(true, default);
        leave.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        Assert.AreEqual(1, reads);

        cache.InvalidateGpus();
        Assert.AreSame(replacement, await cache.GetGpusAsync(false, default));
        old.SetResult(new List<HostGpuInfo>());
        await Assert.ThrowsAsync<CacheInvalidatedException>(() => preload);
        await Assert.ThrowsAsync<CacheInvalidatedException>(() => joined);
        Assert.AreSame(replacement, cache.TryGetGpus()!.Value);
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task VmHitsExpireAndInvalidationIsScopedToVmAndDomain()
    {
        var clock = new Clock();
        var cache = new VmSettingsCache(clock);
        int reads = 0;
        var domain = new SettingsDomain<int>(_ => Task.FromResult(Interlocked.Increment(ref reads)));
        var other = new SettingsDomain<int>(_ => Task.FromResult(123));
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        Assert.AreEqual(1, await cache.LoadAsync(a, domain, default));
        await cache.LoadAsync(a, other, default);
        Assert.AreEqual(2, await cache.LoadAsync(b, domain, default));
        var hit = cache.LoadAsync(a, domain, default);
        Assert.IsTrue(hit.IsCompletedSuccessfully);
        Assert.AreEqual(1, await hit);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.IsFalse(cache.TryGet(a, domain)!.IsFresh);
        Assert.AreEqual(1, cache.TryGet(a, domain)!.Value);
        Assert.AreEqual(3, await cache.LoadAsync(a, domain, default));
        cache.Invalidate(a, domain);
        Assert.IsNull(cache.TryGet(a, domain));
        Assert.AreEqual(123, cache.TryGet(a, other)!.Value);
        Assert.AreEqual(2, cache.TryGet(b, domain)!.Value);
        cache.InvalidateVm(a);
        Assert.IsNull(cache.TryGet(a, other));
        await cache.LoadAsync(a, other, default);
        cache.Retain(new HashSet<Guid> { b });
        Assert.IsNull(cache.TryGet(a, other));
        Assert.AreEqual(2, cache.TryGet(b, domain)!.Value);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task VmSharesColdReadsAndNeverRepublishesEvictedData(bool retain)
    {
        var cache = new VmSettingsCache();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        var domain = new SettingsDomain<int>(_ =>
        {
            if (Interlocked.Increment(ref reads) > 1) return Task.FromResult(2);
            started.SetResult();
            return old.Task;
        });
        var id = Guid.NewGuid();
        var first = cache.LoadAsync(id, domain, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var joined = cache.LoadAsync(id, domain, default);
        Assert.AreSame(first, joined);
        if (retain) cache.Retain(new HashSet<Guid>());
        else cache.Invalidate(id, domain);
        if (!retain) Assert.AreEqual(2, await cache.LoadAsync(id, domain, default));
        old.SetResult(1);
        await Assert.ThrowsAsync<CacheInvalidatedException>(() => first);
        if (retain) Assert.IsNull(cache.TryGet(id, domain));
        else Assert.AreEqual(2, cache.TryGet(id, domain)!.Value);
    }

    [TestMethod]
    public async Task FailedRevalidationKeepsStaleDataAndCanBeRetried()
    {
        var clock = new Clock();
        var cache = new VmSettingsCache(clock);
        int reads = 0;
        var domain = new SettingsDomain<int>(_ => ++reads == 2
            ? Task.FromException<int>(new IOException()) : Task.FromResult(reads));
        var id = Guid.NewGuid();
        await cache.LoadAsync(id, domain, default);
        clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<IOException>(() => cache.LoadAsync(id, domain, default));
        Assert.AreEqual(1, cache.TryGet(id, domain)!.Value);
        Assert.IsFalse(cache.TryGet(id, domain)!.IsFresh);
        Assert.AreEqual(3, await cache.LoadAsync(id, domain, default));
    }

    [TestMethod]
    public async Task SizeBudgetEvictsOlderMachinesBeforeCountLimit()
    {
        var clock = new Clock();
        var cache = new VmSettingsCache(clock);
        var domain = new SettingsDomain<IReadOnlyList<VmGpuAssignment>>(_ =>
            Task.FromResult<IReadOnlyList<VmGpuAssignment>>(new VmGpuAssignment[2100]));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await cache.LoadAsync(first, domain, default);
        clock.Advance(TimeSpan.FromSeconds(1));
        await cache.LoadAsync(second, domain, default);
        Assert.IsNull(cache.TryGet(first, domain));
        Assert.AreEqual(2100, cache.TryGet(second, domain)!.Value.Count);
    }

    [TestMethod]
    public async Task ReadAgeIsIndependentOfNavigation()
    {
        var clock = new Clock();
        var cache = new VmSettingsCache(clock);
        var id = Guid.NewGuid();
        int calls = 0;
        var domain = new SettingsDomain<int>(_ => Task.FromResult(++calls));
        await cache.LoadAsync(id, domain, default);
        clock.Advance(TimeSpan.FromSeconds(29));
        cache.Touch(id);
        Assert.AreEqual(1, await cache.LoadAsync(id, domain, default));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsFalse(cache.TryGet(id, domain)!.IsFresh);
        clock.Advance(TimeSpan.FromSeconds(89));
        Assert.AreEqual(1, cache.TryGet(id, domain)!.Value);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsNull(cache.TryGet(id, domain));
        Assert.AreEqual(2, await cache.LoadAsync(id, domain, default));
    }

    [TestMethod]
    public async Task RecentlyVisitedMachinesSurviveBoundedCacheChurn()
    {
        var clock = new Clock();
        var cache = new VmSettingsCache(clock);
        var ids = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray();
        var domain = new SettingsDomain<Guid>(id => Task.FromResult(id));
        for (int round = 0; round < 10; round++)
        foreach (var id in ids)
        {
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.AreEqual(id, await cache.LoadAsync(id, domain, default));
        }
        Assert.AreEqual(8, ids.Count(id => cache.TryGet(id, domain) != null));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        cache.Touch(ids[^8]);
        await cache.LoadAsync(ids[0], domain, default);
        Assert.IsNull(cache.TryGet(ids[^7], domain));
        Assert.AreEqual(ids[^8], cache.TryGet(ids[^8], domain)!.Value);
    }

    [TestMethod]
    public async Task IdleExpiryRejectsLateResultsEvenForRecreatedKeys()
    {
        var clock = new Clock();
        var cache = new VmSettingsCache(clock);
        var id = Guid.NewGuid();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var domain = new SettingsDomain<int>(_ => started.TrySetResult() ? old.Task : Task.FromResult(2));
        var pending = cache.LoadAsync(id, domain, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.AreEqual(2, await cache.LoadAsync(id, domain, default));
        old.SetResult(1);
        await Assert.ThrowsAsync<CacheInvalidatedException>(() => pending);
        Assert.AreEqual(2, cache.TryGet(id, domain)!.Value);
    }

    [TestMethod]
    public async Task HostAndAffinityHaveIndependentFreshness()
    {
        var clock = new Clock();
        int reads = 0;
        var host = new QueryCacheEntry<int>(() => Task.FromResult(++reads), clock, TimeSpan.FromMinutes(5));
        var affinity = new QueryCacheEntry<int>(() => Task.FromResult(++reads), clock, VmSettingsCache.Affinity.Freshness);
        Assert.AreEqual(1, await host.GetAsync(false, default));
        Assert.AreEqual(2, await affinity.GetAsync(false, default));
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.AreEqual(3, await affinity.GetAsync(false, default));
        clock.Advance(TimeSpan.FromSeconds(284));
        Assert.AreEqual(1, await host.GetAsync(false, default));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(4, await host.GetAsync(false, default));
    }
}
