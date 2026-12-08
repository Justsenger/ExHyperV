using System.Diagnostics;
using System.Runtime.CompilerServices;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;

namespace ExHyperV.App.UI.Shared.Feedback;

internal static class UiEvent
{
    internal static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(2);

    // WinUI cannot observe a Task returned by an event handler.
    internal static async Task RunAsync(Func<Task> action, Action<string>? reportError = null,
        [CallerMemberName] string caller = "")
    {
        try
        {
            AppDiagnostics.Write("UI", "ActionStarted", $"caller={caller}", TraceEventType.Verbose);
            await action();
        }
        catch (OperationCanceledException error)
        {
            Trace.TraceInformation("UI operation canceled: {0}", error);
        }
        catch (Exception error)
        {
            Trace.TraceError("UI event failed: {0}", error);
            try { reportError?.Invoke(CoreMessageResolver.ResolveException(error)); }
            catch (Exception feedbackError)
            {
                // The window may have closed while the operation was awaiting completion.
                Trace.TraceError("Could not display UI event failure: {0}", feedbackError);
            }
        }
    }

    internal static async Task WaitBoundedAsync(Task? task, TimeSpan timeout, string operation = "")
    {
        if (task == null) return;
        if (task.IsCompleted)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                Trace.TraceWarning("Shutdown task faulted ({0}): {1}", operation, error);
            }
            return;
        }

        try
        {
            await task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            AppDiagnostics.Write("UI", "ShutdownDrainTimeout", $"op={operation}", TraceEventType.Warning);
            ObserveFault(task, operation);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Trace.TraceWarning("Shutdown task faulted ({0}): {1}", operation, error);
        }
    }

    internal static ValueTask DisposeAsyncBounded(IAsyncDisposable? resource, string operation = "") =>
        resource == null ? ValueTask.CompletedTask : new ValueTask(WaitBoundedAsync(resource.DisposeAsync().AsTask(), TimeSpan.FromSeconds(1), operation));

    internal static void DisposeAfter(Task? waitFor, params object?[] disposables)
    {
        if (waitFor == null || waitFor.IsCompleted)
        {
            if (waitFor != null) ObserveFault(waitFor, "DisposeAfter");
            DisposeAll(disposables);
            return;
        }

        ObserveFault(waitFor, "DisposeAfter");
        waitFor.ContinueWith(
            _ => DisposeAll(disposables),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal static void DisposeResultAfter<T>(Task<T> task) where T : class, IAsyncDisposable
    {
        if (task.IsCompleted)
        {
            if (task.IsCompletedSuccessfully) DisposeSingle(task.Result);
            else ObserveFault(task, typeof(T).Name);
            return;
        }

        task.ContinueWith(
            completed =>
            {
                if (completed.IsCompletedSuccessfully) DisposeSingle(completed.Result);
                else ObserveFault(completed, typeof(T).Name);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal static void ObserveAll(IEnumerable<Task> tasks, string operation = "")
    {
        foreach (var task in tasks)
            ObserveFault(task, operation);
    }

    internal static void ObserveFault(Task task, string operation = "")
    {
        if (task.IsCompleted)
        {
            if (task.IsFaulted && task.Exception is { } ex)
                Trace.TraceWarning("Background task faulted ({0}): {1}", operation, ex.GetBaseException());
            return;
        }

        task.ContinueWith(
            t =>
            {
                if (t.Exception is { } ex)
                    Trace.TraceWarning("Background task faulted ({0}): {1}", operation, ex.GetBaseException());
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void DisposeAll(object?[] disposables)
    {
        foreach (var item in disposables)
            DisposeSingle(item);
    }

    private static void DisposeSingle(object? item)
    {
        try
        {
            switch (item)
            {
                case null:
                    break;
                case IAsyncDisposable asyncDisposable:
                    asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Deferred resource dispose failed: {0}", error);
        }
    }
}
