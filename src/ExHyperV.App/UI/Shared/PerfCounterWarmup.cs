using System.Diagnostics;
using ExHyperV.App.Diagnostics;

namespace ExHyperV.App.UI.Shared;

internal static class PerfCounterWarmup
{
    private static readonly object Gate = new();
    private static Action? readyHandlers;
    private static int started;
    private static volatile bool ready;

    internal static bool IsReady => ready;

    internal static void Start()
    {
        if (ready || Interlocked.Exchange(ref started, 1) != 0) return;
        _ = Task.Run(() =>
        {
            long timestamp = Stopwatch.GetTimestamp();
            try
            {
                _ = PerformanceCounterCategory.Exists("GPU Engine");
            }
            catch (Exception error)
            {
                AppDiagnostics.Failure("PerfCounterWarmup", "WarmupFailed", error);
            }
            finally
            {
                Action? handlers;
                lock (Gate)
                {
                    ready = true;
                    handlers = readyHandlers;
                    readyHandlers = null;
                }
                AppDiagnostics.Write("PerfCounterWarmup", "Ready", $"elapsedMs={Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds:F0}");
                if (handlers != null)
                {
                    foreach (Action handler in handlers.GetInvocationList())
                    {
                        try { handler(); }
                        catch (Exception error) { AppDiagnostics.Failure("PerfCounterWarmup", "ReadyCallbackFailed", error); }
                    }
                }
            }
        });
    }

    internal static IDisposable? SubscribeReady(Action callback)
    {
        if (ready) return null;
        lock (Gate)
        {
            if (ready) return null;
            readyHandlers += callback;
        }
        return new Subscription(callback);
    }

    private sealed class Subscription(Action callback) : IDisposable
    {
        private Action? target = callback;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref target, null);
            if (current == null) return;
            lock (Gate) readyHandlers -= current;
        }
    }
}
