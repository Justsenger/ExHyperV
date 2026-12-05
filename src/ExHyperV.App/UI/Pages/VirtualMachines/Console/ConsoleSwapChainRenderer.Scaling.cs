using System.Runtime.InteropServices;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.ConsoleIpc;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed unsafe partial class ConsoleSwapChainRenderer
{
    private static readonly Guid IidDxgiSurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    private int outputWidth, outputHeight;
    private nint scaleTarget, scaleBitmap;
    private bool scalingUnavailable;
    private bool IsOutputScaled => width != outputWidth || height != outputHeight;

    // Keep the desktop at its original resolution for input, captures and display modes.
    // Only the buffer offered to Windows for scanout follows the size on the host monitor.
    private (int Width, int Height) OutputSize(ConsoleGpuFrame frame, double dipWidth, double dipHeight)
    {
        if (!frame.IsLeased || scalingUnavailable) return (frame.Width, frame.Height);
        var (x, y) = compositionScale();
        double w = Math.Round(dipWidth * x), h = Math.Round(dipHeight * y);
        if (!(w >= 1 && w <= frame.Width && h >= 1 && h <= frame.Height) ||
            (Math.Abs(frame.Width - w) <= 4 && Math.Abs(frame.Height - h) <= 4))
            return (frame.Width, frame.Height);
        return ((int)w, (int)h);
    }

    private void ReleaseScaler()
    {
        bool hadTarget = scaleTarget != 0;
        Release(ref scaleBitmap);
        Release(ref scaleTarget);
        if (hadTarget) ClearContextState();
    }

    private struct BitmapProperties
    {
        internal uint Format, Alpha;
        internal float DpiX, DpiY;
    }

    private struct RenderTargetProperties
    {
        internal uint Type;
        internal BitmapProperties Bitmap;
        internal uint Usage, MinimumLevel;
    }

    private int CreateScaler(nint buffer)
    {
        Guid factoryId = new("06152247-6f50-465a-9245-118bfd3b6007");
        var surfaceId = IidDxgiSurface;
        nint factory2d = 0, output = 0, input = 0, target = 0, bitmap = 0;
        try
        {
            int hr = D2D1CreateFactory(1, &factoryId, 0, &factory2d);
            if (hr < 0) return hr;
            hr = QueryInterface(buffer, &surfaceId, &output);
            if (hr < 0) return hr;
            hr = QueryInterface(backingTexture, &surfaceId, &input);
            if (hr < 0) return hr;

            var properties = new BitmapProperties { Format = FormatBgra8Unorm, Alpha = AlphaModeIgnore, DpiX = 96, DpiY = 96 };
            var targetProperties = new RenderTargetProperties { Type = 2 /* hardware */, Bitmap = properties };
            hr = ((delegate* unmanaged[Stdcall]<nint, nint, RenderTargetProperties*, nint*, int>)Slot(factory2d, 15))(
                factory2d, output, &targetProperties, &target);
            if (hr < 0) return hr;
            hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint, BitmapProperties*, nint*, int>)Slot(target, 6))(
                target, &surfaceId, input, &properties, &bitmap);
            if (hr < 0) return hr;

            scaleTarget = target;
            scaleBitmap = bitmap;
            target = bitmap = 0;
            return 0;
        }
        finally
        {
            Release(ref bitmap);
            Release(ref target);
            Release(ref input);
            Release(ref output);
            Release(ref factory2d);
        }
    }

    private int DrawScaled(nint buffer)
    {
        if (scaleTarget == 0)
        {
            int hr = CreateScaler(buffer);
            if (hr < 0) return hr;
        }
        float* destination = stackalloc float[] { 0, 0, outputWidth, outputHeight };
        ((delegate* unmanaged[Stdcall]<nint, void>)Slot(scaleTarget, 48))(scaleTarget);
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, float, uint, float*, void>)Slot(scaleTarget, 26))(
            scaleTarget, scaleBitmap, destination, 1f, 1, null);
        return ((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)Slot(scaleTarget, 49))(scaleTarget, null, null);
    }

    [DllImport("d2d1.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D2D1CreateFactory(uint factoryType, Guid* interfaceId, nint options, nint* result);
}
