using System.Management;

namespace ExHyperV.Tools;

// Opt-in, per async flow. Only workflows that retain this capture pay for receipts.
// A receipt already started can finish after the scope exits; a detached child
// cannot add new operations after the scope has been closed.
internal sealed class WmiOperationCapture : IDisposable
{
    private static readonly AsyncLocal<WmiOperationCapture?> current = new();
    private readonly WmiOperationCapture? previous;
    private readonly Action<WmiOperationReceipt> record;
    private readonly Action<WmiOperationReceipt>? changed;
    private bool active = true;
    internal WmiOperationCapture(Action<WmiOperationReceipt> record, Action<WmiOperationReceipt>? changed = null)
    { this.changed = changed; this.record = record; previous = current.Value; current.Value = this; }
    internal static WmiOperationReceipt? Start(string method, string target, string scope, WmiContext? context)
    {
        var capture = current.Value;
        if (capture is null) return null;
        lock (capture)
        {
            if (!capture.active) return null;
            var receipt = new WmiOperationReceipt(method, target, scope, context ?? WmiContext.Local, capture.changed == null ? null : capture.OnChanged);
            capture.record(receipt);
            return receipt;
        }
    }
    private void OnChanged(WmiOperationReceipt receipt)
    {
        lock (this) { if (active) changed?.Invoke(receipt); }
    }

    public void Dispose() { lock (this) active = false; current.Value = previous; }
}

internal sealed class WmiOperationReceipt(string method, string target, string scope, WmiContext context,
    Action<WmiOperationReceipt>? changed = null)
{
    internal Guid Id { get; } = Guid.NewGuid();
    internal DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
    internal string Method { get; } = method;
    internal string Target { get; } = target;
    private string? job;
    private ApiResponse? result;
    internal string? Job { get { lock (this) return job; } set { lock (this) job = value; changed?.Invoke(this); } }
    internal ApiResponse? Result { get { lock (this) return result; } }
    internal bool IsSettled => Result is { ErrorKind: not ApiErrorKind.OutcomeUnknown };
    internal void Complete(ApiResponse value)
    {
        lock (this)
        {
            // A late waiter timeout must not overwrite an independently observed terminal result.
            if (IsSettled) return;
            result = value;
        }
        changed?.Invoke(this);
    }
    internal async Task<ApiResponse> ObserveAsync(Func<Task<ApiResponse>>? read = null)
    {
        if (IsSettled) return Result!;
        if (read is null && string.IsNullOrWhiteSpace(Job))
            return WmiJobWaiter.Unknown(SR.Wmi_OriginalCallUnfinishedNoJobReference);
        try
        {
            var observed = read is null ? await Task.Run(() =>
            {
                var connection = WmiConnectionCache.GetManagementScope(scope, context);
                using var nativeJob = new ManagementObject(connection, new ManagementPath(Job!), null);
                nativeJob.Get();
                return WmiJobWaiter.Evaluate(WmiJobWaiter.Read(nativeJob), scope == WmiScope.HyperV)
                    ?? WmiJobWaiter.Unknown(SR.Wmi_OriginalJobStillRunning);
            }).ConfigureAwait(false) : await read().ConfigureAwait(false);
            Complete(observed);
            return Result!;
        }
        catch (Exception ex) { return WmiJobWaiter.FromException(ex, submitted: true); }
    }
}
