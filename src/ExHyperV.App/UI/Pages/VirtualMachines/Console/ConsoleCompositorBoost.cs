using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

/// <summary>
/// Process-wide reference-counted wrapper around Windows 11 <c>DCompositionBoostCompositorClock</c>.
/// Keeps Dynamic Refresh Rate (DRR) displays boosted to their peak refresh rate while at least one
/// visible console window is connected, and cleanly releases the boost when all consoles minimize,
/// disconnect, or close.
/// </summary>
internal static unsafe class ConsoleCompositorBoost
{
    private static readonly Lock Gate = new();
    private static readonly Func<bool, int>? NativeBoost = CreateNativeBoost();
    private static int activeCount;
    private static bool boosted;

    internal static bool IsSupported => NativeBoost != null;

    internal static bool Acquire(Action<string, string>? log = null)
    {
        lock (Gate)
            return AcquireCore(NativeBoost, ref activeCount, ref boosted, log);
    }

    internal static void Release(Action<string, string>? log = null)
    {
        lock (Gate)
            ReleaseCore(NativeBoost, ref activeCount, ref boosted, log);
    }

    internal static bool AcquireCore(Func<bool, int>? invokeBoost, ref int count, ref bool isBoosted, Action<string, string>? log = null)
    {
        if (invokeBoost == null) return false;
        if (count == 0)
        {
            int hr = invokeBoost(true);
            if (hr < 0)
            {
                log?.Invoke("CompositorBoostFailed", $"enable=True hr=0x{hr:X8}");
                return false;
            }
            isBoosted = true;
            log?.Invoke("CompositorBoostChanged", "enable=True");
        }
        count++;
        return true;
    }

    internal static void ReleaseCore(Func<bool, int>? invokeBoost, ref int count, ref bool isBoosted, Action<string, string>? log = null)
    {
        if (count <= 0) return;
        count--;
        if (count == 0 && isBoosted)
        {
            isBoosted = false;
            if (invokeBoost != null)
            {
                int hr = invokeBoost(false);
                if (hr < 0)
                    log?.Invoke("CompositorBoostFailed", $"enable=False hr=0x{hr:X8}");
                else
                    log?.Invoke("CompositorBoostChanged", "enable=False");
            }
        }
    }

    private static Func<bool, int>? CreateNativeBoost()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return null;

        try
        {
            if (!NativeLibrary.TryLoad("dcomp.dll", typeof(ConsoleCompositorBoost).Assembly, DllImportSearchPath.System32, out nint module))
                return null;
            if (!NativeLibrary.TryGetExport(module, "DCompositionBoostCompositorClock", out nint export) || export == 0)
            {
                NativeLibrary.Free(module);
                return null;
            }

            var fn = (delegate* unmanaged[Stdcall]<int, int>)export;
            return enable => fn(enable ? 1 : 0);
        }
        catch
        {
            return null;
        }
    }
}
