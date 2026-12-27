using ExHyperV.Services;
using HvRDP;
using HvRDP.Graphics;
using HvRDP.Memory;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

internal static class HvRdpFrameChecks
{
    internal static async Task RunAsync()
    {
        var backend = new ConsoleConnectionChecks.FakeBackend { ConnectOnRun = true };
        await using var connection = new HvRdpConsoleConnection(new() { VmId = Guid.NewGuid() }, true, backend);
        connection.Start();
        await backend.Native.RunEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        byte[] reconstructed;
        var retained = new List<ConsoleFrame>();
        connection.FrameReceived += frame => frame.Dispose();
        connection.FrameReceived += frame => retained.Add(frame.Retain());
        try
        {
            using (var compositor = new FrameCompositor())
            {
                byte[] pixels = new byte[64];
                Assert.IsTrue(compositor.SubmitFrame(pixels, 4, 4, 16, false));
                Deliver();
                reconstructed = retained[0].CopyPixels();
                retained[0].Dispose();
                pixels[0] = 11;
                pixels[60] = 29;
                Assert.IsTrue(compositor.SubmitFrameRegions(pixels, 4, 4, 16, false,
                    [new(0, 0, 1, 1), new(3, 3, 4, 4)], false));
                Deliver();
                Assert.IsTrue(compositor.SubmitFrame(new byte[32], 2, 4, 8, false));
                Deliver();
                Assert.IsTrue(compositor.SubmitFrame(pixels, 4, 4, 16, false));
                Deliver();

                void Deliver()
                {
                    using var source = compositor.ProduceNextFrame();
                    Assert.IsNotNull(source);
                    using var mapped = HvRdpTransport.Wrap(source);
                    Assert.IsTrue(source.Pixels.Overlaps(mapped.Pixels));
                    backend.Deliver(mapped);
                }
            }
            await connection.DisconnectAsync();
            Assert.AreEqual(4, retained.Count);
            var delta = retained[1];
            Assert.AreEqual(ConsoleFrameUpdateKind.Delta, delta.UpdateKind);
            Assert.AreEqual(retained[0].Sequence, delta.BaseSequence);
            Assert.AreEqual(new ConsoleFrameRegion(0, 0, 4, 4), delta.Damage);
            Assert.AreEqual(2, delta.DirtyRegions.Count);
            foreach (var r in delta.DirtyRegions)
                for (int y = r.Y; y < r.Y + r.Height; y++)
                {
                    int offset = y * delta.Stride + r.X * 4;
                    delta.Pixels.Slice(offset, r.Width * 4).CopyTo(reconstructed.AsSpan(offset));
                }
            Assert.AreEqual((byte)11, reconstructed[0]);
            Assert.AreEqual((byte)29, reconstructed[60]);
            CollectionAssert.AreEqual(delta.CopyPixels(), reconstructed);
            Assert.AreEqual(2, retained[2].Width);
            Assert.IsTrue(retained[2].HasFullDamage && retained[3].HasFullDamage);
            CollectionAssert.AreEqual(retained[3].CopyPixels(), reconstructed);
        }
        finally { foreach (var frame in retained) frame.Dispose(); }
    }

    internal static void MoveAndIdle()
    {
        var pool = new FrameLeasePool();
        try
        {
            var slot = pool.TryTakeSlot()!;
            Assert.IsTrue(slot.EnsureCapacity(64));
            HvRdpRect destination = new(2, 2, 4, 4);
            using var source = new HvRdpFrame(slot, 4, 4, 16, 64, 2, 1, destination,
                HvRdpFrameUpdateKind.Delta, [], [new(0, 0, destination)]);
            using var move = HvRdpTransport.Wrap(source);
            Assert.AreEqual(new ConsoleFrameMove(0, 0, new(2, 2, 2, 2)), move.MoveRegions.Single());
            Assert.IsTrue(slot.TryRetain());
            using var idleSource = new HvRdpFrame(slot, 4, 4, 16, 64, 3, 2, default,
                HvRdpFrameUpdateKind.Unchanged, [], []);
            using var idle = HvRdpTransport.Wrap(idleSource);
            Assert.IsFalse(idle.HasChanges);
            Assert.IsTrue(idle.Damage.IsEmpty);
        }
        finally { pool.Close(); }
    }

    internal static void SharedTexture()
    {
        RunPipelineCheck(forceSoftware: false);
        RunPipelineCheck(forceSoftware: true);
    }

    private static void RunPipelineCheck(bool forceSoftware)
    {
        using var compositor = new FrameCompositor();
        using var pipeline = new GfxSurfacePipeline(compositor, () => { }, _ => { }, forceSoftwareRendering: forceSoftware);
        if (forceSoftware) Assert.IsFalse(pipeline.IsHardwareD3D11);
        int signals = 0;
        using var subscription = pipeline.SubscribeGpuFrames(() => Interlocked.Increment(ref signals), out var reader);
        Assert.IsTrue(pipeline.ResetGraphics(320, 240, 100));
        Assert.IsTrue(pipeline.CreateSurface(0, 320, 240, GfxSurfacePixelFormat.Xrgb8888));
        pipeline.MapSurfaceToOutput(0, 0, 0, 100);
        pipeline.StartFrame(1, 1);
        pipeline.SolidFill(0, 11, 22, 33, [new(0, 0, 320, 240)]);
        pipeline.SurfaceToSurface(0, 0, new(0, 0, 64, 64), [(72, 72)]);
        pipeline.EndFrame(1, 110);
        if (pipeline.IsHardwareD3D11)
        {
            Assert.IsTrue(signals > 0);
            using var texture = reader.TakeLatest();
            Assert.IsNotNull(texture);
            Assert.IsFalse(texture.TextureHandle.IsInvalid);
            Assert.AreEqual(320UL, texture.PackedSlotDims >> 16 & 0xffff);
            Assert.AreEqual(240UL, texture.PackedSlotDims >> 32 & 0xffff);
            Assert.IsTrue(pipeline.SyncGpuToCpuIfNeeded(120));
            using var source = compositor.CaptureLatestFrame();
            Assert.IsNotNull(source);
            using var frame = HvRdpTransport.Wrap(source);
            CollectionAssert.AreEqual(new byte[] { 11, 22, 33, 255 }, frame.Pixels.Slice(80 * frame.Stride + 320, 4).ToArray());
            Assert.IsTrue(reader.RequestCpu() > texture.Epoch);
            using var cpu = compositor.ProduceNextFrame();
            Assert.IsTrue(cpu?.IsFullFrame == true);
        }
        else
        {
            Assert.AreEqual(0, signals);
            Assert.IsNull(reader.TakeLatest());
            using var cpu = compositor.ProduceNextFrame();
            Assert.IsNotNull(cpu);
            Assert.IsTrue(cpu.IsFullFrame);
            using var frame = HvRdpTransport.Wrap(cpu);
            CollectionAssert.AreEqual(new byte[] { 11, 22, 33, 255 }, frame.Pixels.Slice(80 * frame.Stride + 320, 4).ToArray());
        }
    }
}
