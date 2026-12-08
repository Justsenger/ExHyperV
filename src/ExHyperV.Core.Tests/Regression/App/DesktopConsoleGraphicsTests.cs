using System.Runtime.InteropServices;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("WindowsIntegration")]
public sealed class DesktopConsoleGraphicsTests
{
    [TestInitialize]
    public void RequireWindowsIntegration()
    {
        if (Environment.GetEnvironmentVariable("EXHYPERV_TEST_WINDOWS") != "1")
            Assert.Inconclusive("Windows graphics integration is disabled.");
    }

    private static ConsoleSwapChainRenderer Renderer() => new(_ => 0, () => (1, 1), (name, detail) =>
        System.Diagnostics.Trace.WriteLine($"{name} {detail}"));

    private static byte[] Pixels(params byte[] row) => row.SelectMany(b => new byte[] { b, b, b, 255 }).ToArray();

    internal static byte[] Readback(ConsoleSwapChainRenderer renderer)
    {
        using var copy = renderer.BeginReadback();
        Assert.IsNotNull(copy);
        for (int i = 0; i < 200; i++)
        {
            using var ready = copy.Read();
            if (ready != null) return ready.CopyPixels();
            Thread.Sleep(5);
        }
        throw new TimeoutException("GPU readback did not complete.");
    }

    [TestMethod]
    public unsafe void LeasedGpuFramesFitHostPixelsAndKeepOriginalScreenshotAcrossResize()
    {
        const int width = 80, height = 48;
        using var source = new ExHyperV.ConsoleIpc.Tests.ConsoleIpcTestTexture(width, height, leased: true);
        nint chain = 0;
        using var renderer = new ConsoleSwapChainRenderer(value => { chain = value; return 0; }, () => (2f, 2f),
            (name, detail) => System.Diagnostics.Trace.WriteLine($"{name} {detail}"));
        int completed = 0;
        uint* desc = stackalloc uint[12];
        foreach (int dipWidth in new[] { 20, 40, 25 })
        {
            using var frame = new ConsoleGpuFrame(source.Adapter, 1, 0, completed + 1, width, height,
                new SafeFileHandle(source.Shared.DangerousGetHandle(), false), 0, 0);
            frame.SetLease(() => completed++);
            Assert.AreEqual(ConsoleGpuPresentResult.Presented, renderer.TryPresent(frame, dipWidth, dipWidth * .6));
            Assert.AreNotEqual(0, chain);
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(chain, 18))(chain, desc));
            Assert.AreEqual((uint)(dipWidth * 2), desc[0]);
            Assert.AreEqual((uint)Math.Round(dipWidth * 1.2), desc[1]);
            CollectionAssert.AreEqual(source.Pixels, Readback(renderer));
        }
        Assert.AreEqual(3, completed);
        using var cpu = new ConsoleFrame(width, height, width * 4, source.Pixels, 1);
        Assert.IsTrue(renderer.TryPresent(cpu, ConsoleFrameDamage.FullFrame, 20, 12));
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(chain, 18))(chain, desc));
        Assert.AreEqual((uint)width, desc[0]);
        CollectionAssert.AreEqual(source.Pixels, Readback(renderer));
    }

    [TestMethod]
    public unsafe void SharedInputTransitionsKeepOneBoundSwapChain()
    {
        const int width = 80, height = 48;
        using var source = new ExHyperV.ConsoleIpc.Tests.ConsoleIpcTestTexture(width, height, leased: true);
        List<nint> bindings = [];
        using var renderer = new ConsoleSwapChainRenderer(chain => { bindings.Add(chain); return 0; },
            () => (1f, 1f), (name, detail) => System.Diagnostics.Trace.WriteLine($"{name} {detail}"));

        void PresentGpu(int outputWidth, int outputHeight)
        {
            using var frame = new ConsoleGpuFrame(source.Adapter, 1, 0, 1, width, height,
                new SafeFileHandle(source.Shared.DangerousGetHandle(), false), 0, 0);
            frame.SetLease(() => { });
            Assert.AreEqual(ConsoleGpuPresentResult.Presented, renderer.TryPresent(frame, outputWidth, outputHeight));
        }

        void PresentCpu(int w, int h)
        {
            using var cpu = new ConsoleFrame(w, h, w * 4, new byte[w * h * 4], 1);
            Assert.IsTrue(renderer.TryPresent(cpu, ConsoleFrameDamage.FullFrame, w, h));
            CollectionAssert.AreEqual(cpu.CopyPixels(), Readback(renderer));
        }

        PresentGpu(width - 4, height - 1);
        nint chain = bindings.Single();
        Assert.AreNotEqual((nint)0, chain);
        uint* desc = stackalloc uint[12];
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(chain, 18))(chain, desc));
        Assert.AreEqual((uint)width, desc[0]);
        Assert.AreEqual((uint)height, desc[1]);
        renderer.DetachSharedInputs();
        PresentGpu(width / 2, height / 2);
        renderer.DetachSharedInputs();
        PresentCpu(width, height);
        PresentCpu(width + 8, height + 8);
        PresentGpu(width, height);
        CollectionAssert.AreEqual(source.Pixels, Readback(renderer));
        CollectionAssert.AreEqual(new nint[] { chain }, bindings);
        renderer.Clear();
        CollectionAssert.AreEqual(new nint[] { chain, 0 }, bindings);
    }

    [TestMethod]
    public void FailedPanelBindIsRetriedOnTheNextGpuFrame()
    {
        using var source = new ExHyperV.ConsoleIpc.Tests.ConsoleIpcTestTexture(80, 48, leased: true);
        int binds = 0;
        using var renderer = new ConsoleSwapChainRenderer(
            chain => chain != 0 && ++binds == 1 ? unchecked((int)0x800705B4) : 0,
            () => (1f, 1f), (_, _) => { });
        ConsoleGpuPresentResult Present(int sequence)
        {
            using var frame = new ConsoleGpuFrame(source.Adapter, 1, 0, sequence, 80, 48,
                new SafeFileHandle(source.Shared.DangerousGetHandle(), false), 0, 0);
            frame.SetLease(() => { });
            return renderer.TryPresent(frame, 80, 48);
        }

        Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure, Present(1));
        Assert.AreEqual(ConsoleGpuPresentResult.Presented, Present(2));
        Assert.AreEqual(2, binds);
    }

    [TestMethod]
    public unsafe void SwapChainBufferOrderStaysStrictlyMonotonicAcrossScalingResizeAndCpuTransitions()
    {
        const int width = 64, height = 64;
        nint chain = 0;
        List<string> logs = [];
        using var renderer = new ConsoleSwapChainRenderer(value => { chain = value; return 0; }, () => (1f, 1f),
            (name, detail) => logs.Add($"{name}:{detail}"));
        nint srcDev = 0, srcCtx = 0, srcTex = 0, dxgi = 0, adapter = 0, res = 0, staging = 0;
        nint scDev = 0, scCtx = 0;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, &srcDev, 0, &srcCtx));
            dxgi = Interface(srcDev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(dxgi, 7))(dxgi, &adapter));
            byte* adesc = stackalloc byte[304];
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(adapter, 8))(adapter, adesc));
            long luid = *(long*)(adesc + 272 + 3 * sizeof(nint));
            uint* td = stackalloc uint[] { width, height, 1, 1, 87, 1, 0, 0, 0x28, 0, 0x802 }; // SHARED | SHARED_NTHANDLE
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)Slot(srcDev, 5))(
                srcDev, td, 0, &srcTex));
            res = Interface(srcTex, "30961379-4609-4a41-998e-54fe567ee0c1");
            nint rawHandle = 0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint*, int>)Slot(res, 13))(
                res, 0, 0x80000000, 0, &rawHandle));
            using var shared = new SafeFileHandle(rawHandle, true);

            byte ReadPresentedFrontByte()
            {
                Guid iidTex = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                Guid iidDev = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
                nint back = 0;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(chain, 9))(
                    chain, 2 /* BufferCount - 1 */, &iidTex, &back));
                try
                {
                    if (scDev == 0)
                    {
                        nint localDev = 0, localCtx = 0;
                        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(chain, 7))(
                            chain, &iidDev, &localDev));
                        ((delegate* unmanaged[Stdcall]<nint, nint*, void>)Slot(localDev, 40))(localDev, &localCtx);
                        scDev = localDev;
                        scCtx = localCtx;
                    }
                    uint* bdesc = stackalloc uint[11];
                    ((delegate* unmanaged[Stdcall]<nint, uint*, void>)Slot(back, 10))(back, bdesc);
                    if (staging != 0) { Marshal.Release(staging); staging = 0; }
                    nint localStaging = 0;
                    uint* sd = stackalloc uint[] { bdesc[0], bdesc[1], 1, 1, 87, 1, 0, 3, 0, 0x20000, 0 };
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)Slot(scDev, 5))(
                        scDev, sd, 0, &localStaging));
                    staging = localStaging;
                    ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(scCtx, 47))(scCtx, staging, back);
                    nint* mapped = stackalloc nint[2];
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint*, int>)Slot(scCtx, 14))(
                        scCtx, staging, 0, 1, 0, mapped));
                    byte value = *(byte*)mapped[0];
                    ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(scCtx, 15))(scCtx, staging, 0);
                    return value;
                }
                finally { if (back != 0) Marshal.Release(back); }
            }

            byte[] fill = new byte[width * height * 4];
            void FillSolid(byte v)
            {
                for (int i = 0; i < fill.Length; i += 4)
                { fill[i] = v; fill[i + 1] = v; fill[i + 2] = v; fill[i + 3] = 255; }
            }

            using var srcFence = new ConsoleGpuReadFence();
            int last = 0;
            // 1..6 unscaled GPU, 7..12 D2D1-scaled GPU (32x32), 13..15 CPU fallback, 16..18 scaled GPU (48x48)
            for (int step = 1; step <= 18; step++)
            {
                byte expected = (byte)(step * 12);
                FillSolid(expected);
                int presentDim = step <= 6 || step is >= 13 and <= 15 ? width : step <= 12 ? 32 : 48;
                if (step is >= 13 and <= 15)
                {
                    if (step == 13) renderer.DetachSharedInputs();
                    using var cpu = new ConsoleFrame(width, height, width * 4, fill, step);
                    Assert.IsTrue(renderer.TryPresent(cpu, ConsoleFrameDamage.FullFrame, width, height));
                }
                else
                {
                    fixed (byte* p = fill)
                        ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, byte*, uint, uint, void>)Slot(srcCtx, 48))(
                            srcCtx, srcTex, 0, 0, p, width * 4, 0);
                    Assert.IsTrue(srcFence.Wait(srcDev, srcCtx), $"Producer fence timed out at step {step}.");
                    ulong epoch = step >= 16 ? 2UL : 1UL;
                    using var gpu = new ConsoleGpuFrame(luid, epoch, 0, step, width, height, new(rawHandle, false), 0, 0);
                    gpu.SetLease(() => { });
                    Assert.AreEqual(ConsoleGpuPresentResult.Presented, renderer.TryPresent(gpu, presentDim, presentDim));
                }
                byte backingByte = Readback(renderer)[0];
                Assert.AreEqual(expected, backingByte, $"Step {step} backing texture mismatch.");
                // On 60Hz or headless software-DWM runners, WaitForPresent's 16ms budget can defer Present1
                // (leaving the previous frame in GetBuffer(2) until the waitable latency object signals).
                if (renderer.IsPresentPending)
                {
                    long deadline = Environment.TickCount64 + 1000;
                    while (renderer.IsPresentPending && Environment.TickCount64 < deadline)
                        Assert.IsTrue(renderer.UpdateDisplaySize(presentDim, presentDim), $"Step {step} deferred present failed.");
                }
                byte got = ReadPresentedFrontByte();
                if (renderer.IsPresentPending)
                {
                    Assert.AreEqual((byte)last, got, $"Step {step} deferred present corrupted front buffer (backing={backingByte}, logs=[{string.Join(", ", logs.TakeLast(4))}]).");
                    Assert.Inconclusive($"Step {step} unbound swap chain latency handle stayed unsignaled for >1000ms (logs=[{string.Join(", ", logs.TakeLast(4))}]).");
                }
                Assert.AreEqual(expected, got, $"Step {step} presented out-of-order pixel value (backing={backingByte}, logs=[{string.Join(", ", logs.TakeLast(4))}]).");
                Assert.IsGreaterThan(last, got, $"Step {step} regressed below {last}.");
                last = got;
            }
        }
        finally
        {
            foreach (var obj in new[] { staging, scCtx, scDev, res, adapter, dxgi, srcTex, srcCtx, srcDev })
                if (obj != 0) Marshal.Release(obj);
        }
    }

    [TestMethod]
    public void CpuMovesUseOneBaseAndScreenshotPreservesEveryDirtyRectangle()
    {
        using var renderer = Renderer();
        byte[] initial = Pixels(1, 2, 3, 4, 5), expected = Pixels(9, 3, 4, 2, 8);
        using var first = new ConsoleFrame(5, 1, 20, initial, 1);
        Assert.IsTrue(renderer.TryPresent(first, ConsoleFrameDamage.FullFrame, 5, 1));
        ConsoleFrameRegion[] dirty = [new(0, 0, 1, 1), new(4, 0, 1, 1)];
        ConsoleFrameMove[] moves = [new(2, 0, new(1, 0, 2, 1)), new(1, 0, new(3, 0, 1, 1))];
        using var delta = new ConsoleFrame(5, 1, 20, expected, 2, 1, ConsoleFrameUpdateKind.Delta, dirty, moves);
        Assert.IsTrue(renderer.TryPresent(delta, new(1, false, dirty, moves), 5, 1));
        CollectionAssert.AreEqual(expected, Readback(renderer));
    }

    [DllImport("d3d11.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern unsafe int D3D11CreateDevice(nint adapter, uint type, nint software, uint flags, nint levels,
        uint count, uint sdkVersion, nint* device, nint level, nint* context);

    private static unsafe nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    private static nint Interface(nint parent, string id)
    {
        Guid iid = new(id);
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(parent, in iid, out var result));
        return result;
    }

    [TestMethod]
    public unsafe void SharedTextureReturnsKeyAndScreenshotsPrivatePixelsAcrossEpochs()
    {
        using var renderer = Renderer();
        nint device = 0, context = 0, texture = 0, dxgi = 0, adapter = 0, resource = 0, mutex = 0;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, &device, 0, &context));
            dxgi = Interface(device, "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(dxgi, 7))(dxgi, &adapter));
            byte* desc = stackalloc byte[304];
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(adapter, 8))(adapter, desc));
            long luid = *(long*)(desc + 272 + 3 * sizeof(nint));
            uint* description = stackalloc uint[] { 4, 1, 1, 1, 87, 1, 0, 0, 8, 0, 0x900 };
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)Slot(device, 5))(
                device, description, 0, &texture));
            resource = Interface(texture, "30961379-4609-4a41-998e-54fe567ee0c1");
            mutex = Interface(texture, "9d8e1289-d7b3-465f-8126-250e349af85d");
            nint handle = 0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint*, int>)Slot(resource, 13))(
                resource, 0, 0x80000000, 0, &handle));
            using var shared = new SafeFileHandle(handle, true);
            for (int i = 1; i <= 4; i++)
            {
                Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, 0, 1000));
                byte[] pixels = Pixels(4, 5, (byte)i, 7);
                fixed (byte* src = pixels)
                    ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, byte*, uint, uint, void>)Slot(context, 48))(
                        context, texture, 0, 0, src, 16, 0);
                Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, 1));
                using var frame = new ConsoleGpuFrame(luid, (ulong)((i + 1) / 2), 0, i, 4, 1, new(handle, false), 1, 0);
                Assert.AreEqual(ConsoleGpuPresentResult.Presented, renderer.TryPresent(frame, 4, 1));
                CollectionAssert.AreEqual(pixels, Readback(renderer));
            }
            using var mismatch = new ConsoleGpuFrame(~luid, 3, 0, 5, 4, 1, new(handle, false), 1, 0);
            Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure, renderer.TryPresent(mismatch, 4, 1));
            using var wrongKey = new ConsoleGpuFrame(luid, 3, 0, 6, 4, 1, new(handle, false), 7, 0);
            Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure, renderer.TryPresent(wrongKey, 4, 1));
            using var cpu = new ConsoleFrame(4, 1, 16, Pixels(1, 2, 3, 4), 1);
            Assert.IsTrue(renderer.TryPresent(cpu, ConsoleFrameDamage.FullFrame, 4, 1));
            CollectionAssert.AreEqual(cpu.CopyPixels(), Readback(renderer));
        }
        finally
        {
            foreach (var obj in new[] { mutex, resource, adapter, dxgi, texture, context, device })
                if (obj != 0) Marshal.Release(obj);
        }
    }

    [TestMethod]
    public unsafe void WaitableCompositionSwapChainAllowsTwoInFlightFramesForDrrBoost()
    {
        uint maxLatency = 0;
        using var renderer = new ConsoleSwapChainRenderer(chain =>
        {
            if (chain != 0)
            {
                nint sc2 = Interface(chain, "a8be2ac4-199f-4946-b331-79599fb98de7");
                try
                {
                    uint value = 0;
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(sc2, 32))(sc2, &value));
                    maxLatency = value;
                }
                finally { Marshal.Release(sc2); }
            }
            return 0;
        }, () => (1f, 1f), (_, _) => { });

        using var frame = new ConsoleFrame(8, 8, 32, new byte[8 * 8 * 4], 1);
        Assert.IsTrue(renderer.TryPresent(frame, ConsoleFrameDamage.FullFrame, 8, 8));
        Assert.AreEqual(2u, maxLatency, "Waitable triple-buffered swap chain must use MaximumFrameLatency=2 so Win11 DRR foreground MPO is not capped to virtual 60Hz.");
    }
}
