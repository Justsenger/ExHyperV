using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

// Each consumer opens a private delivery. TakeLatest transfers ownership of the frame handle.
// Each slot stays immutable until the renderer completes its agreed synchronization.
internal interface IConsoleGpuSource
{
    IConsoleGpuDelivery OpenDelivery();
}

internal interface IConsoleGpuDelivery : IDisposable
{
    event Action? Available;
    ConsoleGpuFrame? TakeLatest();
    ulong RequestCpu();
}

internal interface IConsoleGpuLeaseToken : IDisposable
{
    void Complete();
}

internal sealed record ConsoleGpuFrame(long AdapterLuid, ulong Epoch, int Slot, long Sequence, int Width, int Height,
    SafeFileHandle Texture, ulong ReadKey, ulong ReturnKey, bool IsRefinement = false) : IDisposable
{
    private sealed class CallbackLease(Action callback) : IConsoleGpuLeaseToken
    {
        private Action? pending = callback;
        public void Complete() => Interlocked.Exchange(ref pending, null)?.Invoke();
        public void Dispose() => Interlocked.Exchange(ref pending, null);
    }

    internal void SetLease(Action release) { IsLeased = true; completion = new CallbackLease(release); }

    private ConsoleGpuMailbox? mailbox;
    private IConsoleGpuLeaseToken? completion;
    private Action? disposeFallback;
    internal bool IsLeased { get; private set; }
    internal bool IsSlotReturned { get; private set; }
    internal void SetLease(ConsoleGpuMailbox source)
    {
        completion = source.RetainCompletion(Sequence);
        mailbox = source;
        IsLeased = true;
    }

    internal void MarkSlotReturned() => IsSlotReturned = true;
    internal void SetDisposeFallback(Action fallback) => disposeFallback = fallback;

    internal bool MarkReadSubmitted() => mailbox == null || mailbox.MarkInFlight(Sequence);
    internal IConsoleGpuLeaseToken? DetachLeaseCompletion() => Interlocked.Exchange(ref completion, null);
    internal void CompleteRead() => DetachLeaseCompletion()?.Complete();

    public void Dispose()
    {
        DetachLeaseCompletion()?.Dispose();
        try { Interlocked.Exchange(ref disposeFallback, null)?.Invoke(); }
        finally { Texture.Dispose(); }
    }
}
