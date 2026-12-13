using ExHyperV.App.UI.Shell;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class SingleInstanceCoordinatorTests
{
    private static (string MutexName, string EventName) UniqueNames()
    {
        string id = Guid.NewGuid().ToString("N");
        return ($@"Local\ExHyperV.Test.SingleInstance.{id}", $@"Local\ExHyperV.Test.SingleInstance.{id}.Activate");
    }

    private static T RunOnThread<T>(Func<T> action)
    {
        T? result = default;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception error) { failure = error; }
        })
        {
            IsBackground = true
        };
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(10)), "Worker thread timed out.");
        if (failure != null) throw new AssertFailedException("Worker thread threw an exception.", failure);
        return result!;
    }

    [TestMethod]
    public void SecondaryLaunchSignalsPrimaryAndRunsBeforeSignalHook()
    {
        var (mutexName, eventName) = UniqueNames();
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: true, TimeSpan.FromMilliseconds(500));
        Assert.IsNotNull(primary.Coordinator);
        Assert.IsFalse(primary.SignaledExisting);

        using var coordinator = primary.Coordinator;
        using var activated = new ManualResetEventSlim(false);
        var order = new List<string>();
        var gate = new object();
        coordinator.StartListening(() =>
        {
            lock (gate) order.Add("activated");
            activated.Set();
        });

        var secondary = RunOnThread(() => SingleInstanceCoordinator.TryAcquire(
            mutexName,
            eventName,
            activateExisting: true,
            TimeSpan.FromMilliseconds(500),
            beforeSignal: () => { lock (gate) order.Add("beforeSignal"); }));

        Assert.IsNull(secondary.Coordinator);
        Assert.IsTrue(secondary.SignaledExisting);
        Assert.IsTrue(activated.Wait(TimeSpan.FromSeconds(2)), "Primary listener was not woken.");
        lock (gate) CollectionAssert.AreEqual(new[] { "beforeSignal", "activated" }, order);
    }

    [TestMethod]
    public void SilentSecondaryLaunchDoesNotWakePrimary()
    {
        var (mutexName, eventName) = UniqueNames();
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: true, TimeSpan.FromMilliseconds(500));
        Assert.IsNotNull(primary.Coordinator);

        using var coordinator = primary.Coordinator;
        using var activated = new ManualResetEventSlim(false);
        coordinator.StartListening(activated.Set);

        var secondary = RunOnThread(() => SingleInstanceCoordinator.TryAcquire(
            mutexName,
            eventName,
            activateExisting: false,
            TimeSpan.FromMilliseconds(500)));

        Assert.IsNull(secondary.Coordinator);
        Assert.IsFalse(secondary.SignaledExisting);
        Assert.IsFalse(activated.Wait(TimeSpan.FromMilliseconds(150)), "Silent secondary launch must not wake primary.");
    }

    [TestMethod]
    public void EarlySignalBeforeStartListeningIsDeliveredOnceAttached()
    {
        var (mutexName, eventName) = UniqueNames();
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: true, TimeSpan.FromMilliseconds(500));
        Assert.IsNotNull(primary.Coordinator);

        using var coordinator = primary.Coordinator;
        var secondary = RunOnThread(() => SingleInstanceCoordinator.TryAcquire(
            mutexName,
            eventName,
            activateExisting: true,
            TimeSpan.FromMilliseconds(500)));
        Assert.IsNull(secondary.Coordinator);
        Assert.IsTrue(secondary.SignaledExisting);

        using var activated = new ManualResetEventSlim(false);
        coordinator.StartListening(activated.Set);
        Assert.IsTrue(activated.Wait(TimeSpan.FromSeconds(2)), "Latched early activation signal was lost.");
    }

    [TestMethod]
    public void MultipleSequentialLaunchesWakePrimaryAndDisposeTransfersOwnership()
    {
        var (mutexName, eventName) = UniqueNames();
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: true, TimeSpan.FromMilliseconds(500));
        Assert.IsNotNull(primary.Coordinator);

        int count = 0;
        using var twoSignals = new ManualResetEventSlim(false);
        using (var coordinator = primary.Coordinator)
        {
            coordinator.StartListening(() =>
            {
                if (Interlocked.Increment(ref count) == 2)
                    twoSignals.Set();
            });

            for (int i = 0; i < 2; i++)
            {
                int before = Volatile.Read(ref count);
                var secondary = RunOnThread(() => SingleInstanceCoordinator.TryAcquire(
                    mutexName,
                    eventName,
                    activateExisting: true,
                    TimeSpan.FromMilliseconds(500)));
                Assert.IsNull(secondary.Coordinator);
                Assert.IsTrue(secondary.SignaledExisting);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref count) > before, TimeSpan.FromSeconds(2)));
            }
            Assert.IsTrue(twoSignals.Wait(TimeSpan.FromSeconds(2)));
        }

        bool tookOver = RunOnThread(() =>
        {
            var next = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: true, TimeSpan.FromMilliseconds(500));
            using (next.Coordinator)
                return next.Coordinator != null && !next.SignaledExisting;
        });
        Assert.IsTrue(tookOver, "New instance should take over cleanly after primary disposal.");
    }

    [TestMethod]
    public void SecondaryTakesOverWhenDyingPrimaryReleasesMutexBeforeTimeout()
    {
        var (mutexName, eventName) = UniqueNames();
        using var ready = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var holder = new Thread(() =>
        {
            using var rawMutex = new Mutex(initiallyOwned: true, mutexName, out bool created);
            Assert.IsTrue(created);
            ready.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            rawMutex.ReleaseMutex();
        })
        {
            IsBackground = true
        };
        holder.Start();
        Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(2)));

        Task.Delay(120).ContinueWith(_ => release.Set());
        var acquisition = RunOnThread(() => SingleInstanceCoordinator.TryAcquire(
            mutexName,
            eventName,
            activateExisting: true,
            TimeSpan.FromSeconds(2)));

        using (acquisition.Coordinator)
        {
            Assert.IsNotNull(acquisition.Coordinator, "Secondary should become primary once mutex is released without a wake event.");
            Assert.IsFalse(acquisition.SignaledExisting);
        }
        Assert.IsTrue(holder.Join(TimeSpan.FromSeconds(2)));
    }

    [TestMethod]
    public void AbandonedMutexIsRecoveredCleanly()
    {
        var (mutexName, eventName) = UniqueNames();
        using var holderMutex = new Mutex(initiallyOwned: false, mutexName);
        var crashed = new Thread(() =>
        {
            Assert.IsTrue(holderMutex.WaitOne(TimeSpan.FromSeconds(2)));
            // Intentionally exit thread without ReleaseMutex to simulate process crash.
        })
        {
            IsBackground = true
        };
        crashed.Start();
        Assert.IsTrue(crashed.Join(TimeSpan.FromSeconds(2)));

        var recovered = RunOnThread(() =>
        {
            var result = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: true, TimeSpan.FromMilliseconds(500));
            using (result.Coordinator)
                return result.Coordinator != null && !result.SignaledExisting;
        });
        Assert.IsTrue(recovered, "Coordinator must recover abandoned mutexes after a crash.");
    }

    [TestMethod]
    public void CommandPipeDeliversLaunchCommandWithoutActivatingMainWindow()
    {
        var (mutexName, eventName) = UniqueNames();
        string pipeName = "ExHyperV.Tests.Command." + Guid.NewGuid().ToString("N");
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: false, TimeSpan.FromMilliseconds(500));
        Assert.IsNotNull(primary.Coordinator);

        using var coordinator = primary.Coordinator;
        using var activated = new ManualResetEventSlim(false);
        using var received = new ManualResetEventSlim(false);
        string? receivedCommand = null;

        coordinator.StartListening(activated.Set);
        coordinator.StartCommandListening(cmd =>
        {
            receivedCommand = cmd;
            received.Set();
        }, pipeName: pipeName);

        string sent = "--launch-app --vm 3b92533f-bb6a-42a1-abb2-52ed18fd7974 --app \"Microsoft.Paint_8wekyb3d8bbwe!App\" --name \"画图\"";
        bool ok = SingleInstanceCoordinator.TrySendCommand(sent, TimeSpan.FromSeconds(2), pipeName);
        Assert.IsTrue(ok, "TrySendCommand should connect to primary pipe listener.");
        Assert.IsTrue(received.Wait(TimeSpan.FromSeconds(2)), "Primary must receive the forwarded launch command.");
        Assert.AreEqual(sent, receivedCommand);
        Assert.IsFalse(activated.Wait(TimeSpan.FromMilliseconds(150)), "Command handoff must not fire normal window activation.");
    }
}
