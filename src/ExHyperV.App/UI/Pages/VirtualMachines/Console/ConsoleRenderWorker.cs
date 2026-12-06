using System.Collections.Concurrent;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

/// <summary>Runs D3D11 console frame presentation off the WinUI 3 UI thread.</summary>
internal sealed class ConsoleRenderWorker : IDisposable
{
    private readonly ConcurrentQueue<Action> queue = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Lock enqueueGate = new();
    private readonly Thread thread;
    private volatile bool disposed;

    private readonly Action<Exception> logError;

    internal ConsoleRenderWorker(Action<Exception>? logError = null)
    {
        this.logError = logError ?? (ex => System.Diagnostics.Trace.TraceError(ex.ToString()));
        thread = new(Loop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "ExHyperV Console Render"
        };
        thread.Start();
    }

    internal bool IsCurrentThread => Thread.CurrentThread == thread;

    internal bool Enqueue(Action work)
    {
        lock (enqueueGate)
        {
            if (disposed) return false;
            queue.Enqueue(work);
            wake.Set();
            return true;
        }
    }

    internal bool InvokeSync(Action work, int timeoutMs = 25)
    {
        if (disposed) return false;
        if (Thread.CurrentThread == thread) { work(); return true; }
        using var done = new ManualResetEventSlim(false);
        if (!Enqueue(() =>
        {
            try { if (!disposed) work(); }
            finally { done.Set(); }
        }))
            return false;
        return done.Wait(timeoutMs);
    }

    internal Task<T?> InvokeAsync<T>(Func<T?> work)
    {
        if (disposed) return Task.FromResult(default(T));
        var tcs = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Enqueue(() =>
        {
            if (disposed) { tcs.TrySetResult(default); return; }
            try { tcs.TrySetResult(work()); }
            catch (Exception error) { tcs.TrySetException(error); }
        }))
            tcs.TrySetResult(default);
        return tcs.Task;
    }

    private void Loop()
    {
        while (true)
        {
            while (queue.TryDequeue(out var work))
            {
                try { work(); }
                catch (Exception ex) { logError(ex); }
            }
            if (disposed && queue.IsEmpty)
            {
                // Wait for the final producer to finish signalling before closing the event.
                lock (enqueueGate) wake.Dispose();
                return;
            }
            wake.WaitOne();
        }
    }

    internal void DisposeWith(Action? cleanup)
    {
        lock (enqueueGate)
        {
            if (disposed) return;
            if (cleanup != null) queue.Enqueue(cleanup);
            disposed = true;
            wake.Set();
        }
        // On timeout the render thread still owns cleanup and the event.
        if (Thread.CurrentThread != thread && !thread.Join(1000))
            System.Diagnostics.Debug.WriteLine("Console render cleanup is still running.");
    }

    public void Dispose() => DisposeWith(null);
}
