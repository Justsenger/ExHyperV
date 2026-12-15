using System.Runtime.InteropServices;
using System.Text;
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

    [TestMethod]
    public void PortableNativeWin32PipeClientMatchesTokenOwnerAndDeliversCommand()
    {
        var (mutexName, eventName) = UniqueNames();
        string pipeName = "ExHyperV.Tests.PortablePipe." + Guid.NewGuid().ToString("N");
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: false, TimeSpan.FromMilliseconds(500));
        Assert.IsNotNull(primary.Coordinator);

        using var coordinator = primary.Coordinator;
        using var received = new ManualResetEventSlim(false);
        string? receivedCommand = null;
        coordinator.StartCommandListening(cmd =>
        {
            receivedCommand = cmd;
            received.Set();
        }, pipeName: pipeName);

        const uint GenericWrite = 0x40000000;
        const uint ReadControl = 0x00020000;
        const uint OpenExisting = 3;
        const uint SecuritySqosPresent = 0x00100000;
        const uint SecurityIdentification = 0x00010000;
        const int SeKernelObject = 6;
        const uint OwnerSecurityInformation = 0x00000001;
        const int TokenOwnerClass = 4;

        string fullPipePath = @"\\.\pipe\" + pipeName;
        nint pipe = -1;
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            pipe = CreateFileW(fullPipePath, GenericWrite | ReadControl, 0, 0, OpenExisting, SecuritySqosPresent | SecurityIdentification, 0);
            if (pipe != -1 && pipe != 0) break;
            Thread.Sleep(20);
        }
        Assert.IsTrue(pipe != -1 && pipe != 0, $"CreateFileW failed with Win32 error {Marshal.GetLastWin32Error()}.");

        try
        {
            // Verify pipe owner SID matches current process TokenOwner (works both elevated and non-elevated).
            nint tokenHandle = new(-4); // GetCurrentProcessToken() pseudo-handle
            GetTokenInformation(tokenHandle, TokenOwnerClass, 0, 0, out uint tokenLen);
            Assert.IsTrue(tokenLen > 0, "Expected non-empty TokenOwner buffer.");
            nint tokenBuf = Marshal.AllocHGlobal((int)tokenLen);
            nint sd = 0;
            try
            {
                Assert.IsTrue(GetTokenInformation(tokenHandle, TokenOwnerClass, tokenBuf, tokenLen, out _), "GetTokenInformation(TokenOwner) failed.");
                nint currentOwnerSid = Marshal.ReadIntPtr(tokenBuf);
                Assert.AreNotEqual(0, currentOwnerSid);

                uint secStatus = GetSecurityInfo(pipe, SeKernelObject, OwnerSecurityInformation, out nint pipeOwnerSid, out _, out _, out _, out sd);
                Assert.AreEqual(0u, secStatus, $"GetSecurityInfo failed with status {secStatus}.");
                Assert.IsTrue(pipeOwnerSid != 0 && EqualSid(pipeOwnerSid, currentOwnerSid),
                    "Pipe owner SID must match current process TokenOwner SID (matching Portable.cpp check).");
            }
            finally
            {
                if (sd != 0) LocalFree(sd);
                Marshal.FreeHGlobal(tokenBuf);
            }

            string sent = "--launch-app --vm 3b92533f-bb6a-42a1-abb2-52ed18fd7974 --app \"MSEdge\" --name \"Microsoft Edge\"";
            byte[] payload = Encoding.UTF8.GetBytes(sent + "\n");
            Assert.IsTrue(WriteFile(pipe, payload, (uint)payload.Length, out uint written, 0) && written == payload.Length,
                "WriteFile over single-instance pipe failed.");
            Assert.IsTrue(FlushFileBuffers(pipe), "FlushFileBuffers failed.");
        }
        finally
        {
            CloseHandle(pipe);
        }

        Assert.IsTrue(received.Wait(TimeSpan.FromSeconds(2)), "Primary listener did not receive command from native Win32 client.");
        Assert.AreEqual("--launch-app --vm 3b92533f-bb6a-42a1-abb2-52ed18fd7974 --app \"MSEdge\" --name \"Microsoft Edge\"", receivedCommand);
    }

    [TestMethod]
    public void ElevatedSddlEnforcesHighIntegrityAndExcludesPlainUserSid()
    {
        const string fakeUserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        string syncElevated = SingleInstanceCoordinator.BuildSyncObjectSddl(fakeUserSid, elevated: true);
        string pipeElevated = SingleInstanceCoordinator.BuildPipeSddl(fakeUserSid, elevated: true);
        Assert.Contains("S:(ML;;NW;;;HI)", syncElevated);
        Assert.Contains("S:(ML;;NW;;;HI)", pipeElevated);
        Assert.DoesNotContain(fakeUserSid, syncElevated);
        Assert.DoesNotContain(fakeUserSid, pipeElevated);

        string pipeStandard = SingleInstanceCoordinator.BuildPipeSddl(fakeUserSid, elevated: false);
        Assert.Contains(fakeUserSid, pipeStandard);
    }

    [TestMethod]
    public void StalledPipeClientTimesOutWithoutBlockingSubsequentValidCommand()
    {
        var (mutexName, eventName) = UniqueNames();
        string pipeName = $"ExHyperV.Test.PipeTimeout.{Guid.NewGuid():N}";
        var primary = SingleInstanceCoordinator.TryAcquire(mutexName, eventName, activateExisting: false, TimeSpan.FromMilliseconds(200));
        Assert.IsNotNull(primary.Coordinator);

        using var coordinator = primary.Coordinator;
        using var received = new ManualResetEventSlim(false);
        string? captured = null;
        coordinator.StartCommandListening(
            line =>
            {
                captured = line;
                received.Set();
            },
            pipeName: pipeName,
            readTimeout: TimeSpan.FromMilliseconds(250));

        // Connect a stalled client that never sends '\n' and keeps the pipe open.
        using (var stalled = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.Out))
        {
            stalled.Connect(2000);
            // Wait past the 250ms readTimeout so the server disconnects and re-listens.
            Thread.Sleep(500);
            bool sent = SingleInstanceCoordinator.TrySendCommand("--launch-console --vm 11111111-1111-1111-1111-111111111111", TimeSpan.FromSeconds(2), pipeName);
            Assert.IsTrue(sent, "Valid command should succeed after stalled client times out.");
        }

        Assert.IsTrue(received.Wait(TimeSpan.FromSeconds(2)), "Server did not deliver subsequent valid command.");
        Assert.AreEqual("--launch-console --vm 11111111-1111-1111-1111-111111111111", captured);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(nint handle, byte[] buffer, uint bytesToWrite, out uint bytesWritten, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint tokenHandle, int tokenInformationClass, nint tokenInformation, uint tokenInformationLength, out uint returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint GetSecurityInfo(nint handle, int objectType, uint securityInfo, out nint sidOwner, out nint sidGroup, out nint dacl, out nint sacl, out nint securityDescriptor);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EqualSid(nint sid1, nint sid2);
}
