using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Server.Hosting;

// Each encoder opens a private delivery. Handles are authenticated by the local connector.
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

internal sealed record ConsoleGpuFrame(long AdapterLuid, ulong Epoch, int Slot, long Sequence, int Width, int Height,
    SafeFileHandle Texture, ulong ReadKey, ulong ReturnKey) : IDisposable
{
    private Action? completed;
    internal bool IsLeased { get; private set; }
    internal void SetLease(Action release) { IsLeased = true; completed = release; }
    internal void CompleteRead() => Interlocked.Exchange(ref completed, null)?.Invoke();
    public void Dispose() => Texture.Dispose();
}
