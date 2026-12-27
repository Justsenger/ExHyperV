using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

internal interface IConsoleRdpSession : IDisposable, IAsyncDisposable
{
    ValueTask IAsyncDisposable.DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
    uint Run();
    Task<uint> RunAsync() => Task.FromResult(Run());
    bool SetEnhancedQuality(ConsoleEnhancedQuality quality) => false;
    void Stop();
    bool Send(uint kind, ReadOnlySpan<byte> payload);
    bool SetClipboard(byte[] packet) => Send(4, packet);
    bool AnnounceFiles(ConsoleLocalFiles files, uint revision, CancellationToken token) => Send(11, files.Descriptor);
    bool RequestFile(ReadOnlySpan<byte> request, CancellationToken token) => Send(13, request);
    bool SupportsStreamingFiles => true;
    string? DisconnectMessage => null;
    // Optional for test sessions without a display; production HvRDP acquires its current frame on demand.
    ConsoleFrame? CaptureFrame() => null;
    bool SupportsGpu => false;
    bool OpenGpu(Action available) => false;
    void CloseGpu() { }
    (long AdapterLuid, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Texture, ulong ReadKey, ulong ReturnKey)? TakeGpuLatest() => null;
    ulong RequestGpuCpu() => 0;
    uint GfxCodecMask => 0;
}
