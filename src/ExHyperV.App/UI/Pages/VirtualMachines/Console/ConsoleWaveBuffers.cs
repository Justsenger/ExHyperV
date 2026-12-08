using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal static class ConsoleWaveBuffers
{
    private const uint WaverrStillPlaying = 33;

    // WinMM reports WAVERR_STILLPLAYING (33) while the driver still holds the buffer or device.
    // All other results (0, MMSYSERR_INVALHANDLE, MMSYSERR_NODRIVER on unplug) end driver ownership.
    internal static bool DriverReleased(uint result) => result != WaverrStillPlaying;

    internal static unsafe bool TryReleaseHeader(ref nint address, uint unprepareResult)
    {
        if (!DriverReleased(unprepareResult)) return false;
        NativeMemory.Free((void*)address);
        address = 0;
        return true;
    }

    internal static void FinishCleanup(Func<bool> tryClose)
    {
        // If reset did not drain the device, the retry owns the handle, buffers and
        // any callback event until WinMM returns them. Keep retries off the UI thread.
        if (!tryClose()) _ = RetryCleanupAsync(tryClose);
    }

    private static async Task RetryCleanupAsync(Func<bool> tryClose)
    {
        int delay = 20;
        do
        {
            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 1000);
        }
        while (!tryClose());
    }
}
