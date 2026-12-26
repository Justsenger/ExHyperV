using System.Runtime.InteropServices;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed partial class ConsoleFrameContractTests
{
    [TestMethod]
    public void MovesReadFromTheSameBaselineBeforeDirtyPixelsOverwriteTheirDestinations()
    {
        byte[] baseline = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        int[] sourcePixels = [0, 1, 0, 7, 2, 3, 0, 7];
        byte[] expected = sourcePixels.SelectMany(x => baseline.Skip(x * 4).Take(4)).ToArray();
        ConsoleFrameMove[] moves = [new(0, 0, new(2, 0, 3, 1)), new(2, 0, new(4, 0, 2, 1))];
        ConsoleFrameRegion[] dirty = [new(3, 0, 1, 1), new(6, 0, 1, 1)];
        using var frame = new ConsoleFrame(8, 1, 32, expected, 2, 1, ConsoleFrameUpdateKind.Delta, dirty, moves);
        Array.Clear(moves);
        Array.Clear(dirty);
        Assert.AreEqual(new ConsoleFrameRegion(2, 0, 5, 1), frame.Damage);
        Assert.IsTrue(frame.HasChanges);
        Assert.IsFalse(frame.HasFullDamage);
        byte[] rebuilt = baseline.ToArray();
        foreach (var move in frame.MoveRegions)
            baseline.AsSpan(move.SourceX * 4, move.Destination.Width * 4).CopyTo(rebuilt.AsSpan(move.Destination.X * 4));
        foreach (var rect in frame.DirtyRegions)
            frame.Pixels.Slice(rect.X * 4, rect.Width * 4).CopyTo(rebuilt.AsSpan(rect.X * 4));
        CollectionAssert.AreEqual(expected, rebuilt);
    }

    [TestMethod]
    public void ZeroUpdateKeepsTheWholeSnapshotAndRejectsInconsistentRegionsOrBaselines()
    {
        byte[] pixels = [1, 2, 3, 255];
        ConsoleFrameRegion screen = new(0, 0, 1, 1);
        ConsoleFrame Make(ConsoleFrameUpdateKind kind, long baseline = 1, ConsoleFrameRegion[]? dirty = null,
            ConsoleFrameMove[]? moves = null) => new(1, 1, 4, pixels, 2, baseline, kind, dirty, moves);
        using var idle = Make(ConsoleFrameUpdateKind.Unchanged);
        Assert.AreEqual(default(ConsoleFrameRegion), idle.Damage);
        Assert.AreEqual(0, idle.DirtyRegions.Count);
        Assert.AreEqual(0, idle.MoveRegions.Count);
        Assert.IsFalse(idle.HasChanges);
        CollectionAssert.AreEqual(pixels, idle.CopyPixels());
        Assert.Throws<ArgumentException>(() => Make(ConsoleFrameUpdateKind.Unchanged, dirty: [screen]));
        Assert.Throws<ArgumentException>(() => Make(ConsoleFrameUpdateKind.Full, moves: [new(0, 0, screen)]));
        Assert.Throws<ArgumentException>(() => Make(ConsoleFrameUpdateKind.Delta));
        Assert.Throws<ArgumentException>(() => Make((ConsoleFrameUpdateKind)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(ConsoleFrameUpdateKind.Unchanged, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(ConsoleFrameUpdateKind.Full, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(ConsoleFrameUpdateKind.Delta, dirty: [default]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(ConsoleFrameUpdateKind.Delta, moves: [new(int.MaxValue, 0, screen)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(ConsoleFrameUpdateKind.Delta, moves: [new(0, 0, screen with { Y = -1 })]));
        using var moved = Make(ConsoleFrameUpdateKind.Delta, moves: [new(0, 0, screen)]);
        Assert.AreEqual(screen, moved.Damage);
        Assert.IsFalse(moved.HasFullDamage);
    }

    [TestMethod]
    public unsafe void ConsoleCoreGpuSourceKeyedMutexGuardFallsBackOnlyWhenSlotUnreturned()
    {
        nint dev = 0, ctx = 0, dxgi = 0, adapter = 0, tex = 0, res = 0, mutex = 0;
        nint dev2 = 0, ctx2 = 0, dev2Ex = 0, tex2 = 0, mutex2 = 0;
        try
        {
            uint driverType = 1;
            int hr = D3D11CreateDevice(0, driverType, 0, 0x20, 0, 0, 7, &dev, 0, &ctx);
            if (hr < 0)
            {
                driverType = 5;
                hr = D3D11CreateDevice(0, driverType, 0, 0x20, 0, 0, 7, &dev, 0, &ctx);
            }
            Marshal.ThrowExceptionForHR(hr);
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, driverType, 0, 0x20, 0, 0, 7, &dev2, 0, &ctx2));

            dxgi = Interface(dev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(dxgi, 7))(dxgi, &adapter));
            byte* adesc = stackalloc byte[304];
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(adapter, 8))(adapter, adesc));
            long luid = *(long*)(adesc + 272 + 3 * sizeof(nint));

            uint* td = stackalloc uint[] { 4, 4, 1, 1, 87, 1, 0, 0, 8, 0, 0x900 }; // SHARED_NTHANDLE | SHARED_KEYEDMUTEX
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)Slot(dev, 5))(dev, td, 0, &tex));
            res = Interface(tex, "30961379-4609-4a41-998e-54fe567ee0c1");
            mutex = Interface(tex, "9d8e1289-d7b3-465f-8126-250e349af85d");
            nint rawHandle = 0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint*, int>)Slot(res, 13))(
                res, 0, 0x80000000, 0, &rawHandle));
            using var masterHandle = new SafeFileHandle(rawHandle, true);
            nint capturedHandle = rawHandle;

            dev2Ex = Interface(dev2, "a04bfb29-08ef-43d6-a49c-a9bdbdcbe686"); // ID3D11Device1
            Guid iidTex = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(dev2Ex, 48))(
                dev2Ex, rawHandle, &iidTex, &tex2));
            mutex2 = Interface(tex2, "9d8e1289-d7b3-465f-8126-250e349af85d");

            int requestCpuCalls = 0;
            long seq = 0;
            Func<Action, (Func<(long, ulong, long, ulong, SafeFileHandle, ulong, ulong)?> TakeLatest, Func<ulong> RequestCpu, Action Dispose)> binder =
                _ => (
                    TakeLatest: () =>
                    {
                        nint dupHandle = 0;
                        bool ok = DuplicateHandle(GetCurrentProcess(), capturedHandle, GetCurrentProcess(), &dupHandle, 0, false, 2);
                        Assert.IsTrue(ok);
                        ulong dims = 0 | (4UL << 16) | (4UL << 32);
                        return (luid, 1UL, ++seq, dims, new SafeFileHandle(dupHandle, true), 1UL, 0UL);
                    },
                    RequestCpu: () => (ulong)Interlocked.Increment(ref requestCpuCalls),
                    Dispose: () => { }
                );

            var source = ConsoleCoreGpuSource.Wrap(new BinderServiceProvider(binder));
            Assert.IsNotNull(source);
            using var delivery = source.OpenDelivery();

            // Case A: Consumer holds ReadKey=1 and disposes frame without returning key or marking returned -> 16ms timeout triggers RequestCpu fallback.
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, 0, 1000));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, 1));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex2, 8))(mutex2, 1, 1000));
            var unreturnedFrame = delivery.TakeLatest();
            Assert.IsNotNull(unreturnedFrame);
            unreturnedFrame.Dispose();
            Assert.AreEqual(1, requestCpuCalls);
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex2, 9))(mutex2, 0));

            // Case B: Consumer returns key=0 and calls MarkSlotReturned() -> Dispose skips wait and RequestCpu is NOT triggered.
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, 0, 1000));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, 1));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex2, 8))(mutex2, 1, 1000));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex2, 9))(mutex2, 0));
            var returnedFrame = delivery.TakeLatest();
            Assert.IsNotNull(returnedFrame);
            returnedFrame.MarkSlotReturned();
            returnedFrame.Dispose();
            Assert.AreEqual(1, requestCpuCalls);

            // Case C: Consumer drops unused frame before acquiring key=1 -> Guard cleanly acquires 1 & releases 0 without RequestCpu fallback.
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, 0, 1000));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, 1));
            var unusedFrame = delivery.TakeLatest();
            Assert.IsNotNull(unusedFrame);
            unusedFrame.Dispose();
            Assert.AreEqual(1, requestCpuCalls);
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, 0, 100));
            Assert.AreEqual(0, ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, 0));

            // Static contract: both GPU consumers mark slot returned on ReleaseSync(ReturnKey).
            string srcRoot = FindSrcRoot();
            string rendererSrc = File.ReadAllText(Path.Combine(srcRoot, "ExHyperV.App", "UI", "Pages", "VirtualMachines", "Console", "ConsoleSwapChainRenderer.Shared.cs"));
            string encoderSrc = File.ReadAllText(Path.Combine(srcRoot, "ExHyperV.Server", "Hosting", "ConsoleH264Encoder.VideoProcessor.cs"));
            Assert.Contains("frame.MarkSlotReturned();", rendererSrc);
            Assert.Contains("sharedInput.MarkSlotReturned();", encoderSrc);
        }
        finally
        {
            foreach (var obj in new[] { mutex2, tex2, dev2Ex, ctx2, dev2, mutex, res, tex, adapter, dxgi, ctx, dev })
                if (obj != 0) Marshal.Release(obj);
        }

        static unsafe nint Slot(nint obj, int index) => (*(nint**)obj)[index];
        static nint Interface(nint parent, string id)
        {
            Guid iid = new(id);
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(parent, in iid, out var result));
            return result;
        }
        static string FindSrcRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "src");
                if (Directory.Exists(Path.Combine(candidate, "ExHyperV.Core"))) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("src directory not found.");
        }
    }

    private sealed class BinderServiceProvider(object value) : IServiceProvider
    {
        public object? GetService(Type serviceType) => value.GetType().IsAssignableTo(serviceType) ? value : null;
    }

    [LibraryImport("d3d11.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int D3D11CreateDevice(nint adapter, uint type, nint software, uint flags, nint levels,
        uint count, uint sdkVersion, nint* device, nint level, nint* context);

    [LibraryImport("kernel32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DuplicateHandle(nint hSourceProcessHandle, nint hSourceHandle, nint hTargetProcessHandle,
        nint* lpTargetHandle, uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwOptions);

    [LibraryImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();
}
