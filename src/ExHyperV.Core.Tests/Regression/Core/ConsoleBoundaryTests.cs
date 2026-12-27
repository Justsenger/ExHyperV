using ExHyperV.ConsoleIpc;
using ExHyperV.ConsoleIpc.Tests;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class ConsoleBoundaryTests
{
    [TestMethod]
    public void OrphanedReleasesDoNotDelayRegularInput()
    {
        var sent = new List<uint>();
        var input = new ConsoleInputBuffer((kind, bytes) =>
        {
            if (kind == 9 && bytes[2] == 0 || kind == 2 && (bytes[4] & 8) == 0) return false;
            sent.Add(kind);
            return true;
        }) { Width = 640, Height = 480 };
        Assert.IsFalse(input.UnicodeKey('A', false));
        Assert.IsFalse(input.Pointer(5, 6, ConsolePointerButton.XButton1, false, 0));
        Assert.IsFalse(input.HasPending);
        Assert.IsTrue(input.Key(30, false, true));
        Assert.IsTrue(input.Pointer(5, 6, ConsolePointerButton.Left, true, 0));
        CollectionAssert.AreEqual(new uint[] { 1, 2 }, sent);
    }

    [TestMethod]
    public void RejectedReleaseStopsRetryingAndForgetsTheButton()
    {
        int attempts = 0;
        var input = new ConsoleInputBuffer((kind, bytes) =>
        {
            if (kind != 10 || (bytes[4] & 8) != 0) return true;
            attempts++;
            return false;
        }) { Width = 640, Height = 480 };
        Assert.IsTrue(input.RelativePointer(0, 0, ConsolePointerButton.XButton1, true, 0));
        Assert.IsTrue(input.RelativePointer(0, 0, ConsolePointerButton.XButton1, false, 0));
        for (int i = 0; i < ConsoleInputBuffer.MaxHeadRetries; i++)
        {
            Assert.IsTrue(input.HasPending);
            input.Flush();
        }
        Assert.IsFalse(input.HasPending);
        input.ReleaseAll();
        Assert.AreEqual(1 + ConsoleInputBuffer.MaxHeadRetries, attempts);
        Assert.IsTrue(input.Key(30, false, true));
    }

    [TestMethod]
    public unsafe void SpeakerRingSkipsTornSlotAndDeliversNextSequence()
    {
        const int stride = 256;
        byte* head = stackalloc byte[64 + 2 * stride];
        new Span<byte>(head, 64 + 2 * stride).Clear();
        *(long*)head = 2;
        *(long*)(head + 64) = 3;
        byte* second = head + 64 + stride;
        *(long*)second = 4;
        *(int*)(second + 8) = 48000;
        *(int*)(second + 12) = 2;
        *(int*)(second + 20) = 4;
        long cursor = 0;
        var received = new List<long>();
        Assert.IsTrue(ConsoleIpcSession.ConsumeSpeakerFrames(head, 2, stride, ref cursor,
            packet => { received.Add(packet.Sequence); return true; }));
        CollectionAssert.AreEqual(new long[] { 2 }, received);
        Assert.AreEqual(2L, cursor);
        Assert.IsTrue(ConsoleIpcSession.ConsumeSpeakerFrames(head, 2, stride, ref cursor, _ => false));
    }

    [TestMethod]
    [DataRow(1, 1, 1)]
    [DataRow(3, 0, 1)]
    [DataRow(1, 0, 2)]
    [DataRow(-1, 0, 0)]
    public unsafe void SpeakerRingStopsOnStopOverrunOrStableCorruption(int published, int stopped, int commit)
    {
        byte* head = stackalloc byte[576];
        new Span<byte>(head, 576).Clear();
        *(long*)head = published;
        *(long*)(head + 8) = stopped;
        *(long*)(head + 64) = commit;
        long cursor = 0;
        Assert.IsFalse(ConsoleIpcSession.ConsumeSpeakerFrames(head, 2, 256, ref cursor, _ => true));
        Assert.AreEqual(0L, cursor);
    }

    [TestMethod]
    public void ClipboardTimesRespectFileTimeEpoch()
    {
        Assert.IsNull(HvRdpTransport.TryToFileTime(null));
        Assert.IsNull(HvRdpTransport.TryToFileTime(DateTimeOffset.MinValue));
        Assert.AreEqual(0L, HvRdpTransport.TryToFileTime(DateTimeOffset.FromFileTime(0)));
        var date = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.AreEqual(date.ToFileTime(), HvRdpTransport.TryToFileTime(date));
    }

    [TestMethod]
    public async Task ResetClipboardImmediatelyRejectsPendingAnnouncement()
    {
        foreach (var error in new InvalidOperationException[] { new(), new ObjectDisposedException("clipboard") })
        {
            var replies = new List<(uint, int, uint, uint)>();
            await HvRdpTransport.RelayAcknowledgementAsync(Task.FromException<bool>(error), 42,
                (kind, body, version, accepted) => replies.Add((kind, body.Length, version, accepted)))
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual((15u, 0, 42u, 0u), replies.Single());
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task ShortErrorIsAnIncompatibleReply(int length)
    {
        using var peer = new ConsoleIpcTestPeer(false) { HelloErrorBytes = length };
        var failure = await Assert.ThrowsExactlyAsync<IpcFailure>(() => ConsoleIpcChannel.Open(peer, 1, false, _ => { }, default));
        Assert.AreEqual(IpcFailure.Incompatible, failure.Code);
    }

    [TestMethod]
    [DataRow("CONSOLE")]
    [DataRow("CoNsOle")]
    public async Task HelloMatchesSlotCaseInsensitively(string slot)
    {
        using var peer = new ConsoleIpcTestPeer(false) { HelloSlot = slot };
        using var channel = await ConsoleIpcChannel.Open(peer, 1, false, _ => { }, default);
        Assert.AreNotEqual(Guid.Empty, channel.Instance);
        Assert.AreEqual(3UL, channel.Features);
    }

    [TestMethod]
    [DataRow(1920, 1024, 768, 2)]
    [DataRow(1920, 1920, 1080, 1)]
    [DataRow(1921, 1920, 1080, 1)]
    [DataRow(1920, 1920, 900, 2)]
    public void FirstDesktopFrameDetectsSilentlyIgnoredLayout(int requested, int width, int height, int count)
    {
        var sends = new List<(int, int, uint)>();
        var display = new LoginDisplayRetry((w, h, scale) => { sends.Add((w, h, scale)); return true; }, true);
        display.LoggedIn();
        Assert.IsTrue(display.Request(requested, 1080, 125));
        display.FrameReceived(width, height);
        Assert.HasCount(1, sends);
        display.ClipboardChanged(true);
        display.FrameReceived(800, 600);
        display.ClipboardChanged(true);
        Assert.HasCount(count, sends);
        Assert.AreEqual((requested, 1080, 125u), sends[^1]);
    }

    [TestMethod]
    public async Task InboundFileLimitRejectsThe33rdAndReadmitsAfterRelease()
    {
        var gate = new InboundFileRequestGate();
        for (int n = 0; n < 32; n++) Assert.IsTrue(gate.TryEnter());
        var refused = gate.ReadAsync(() => throw new AssertFailedException(), default);
        Assert.IsTrue(refused.IsCompletedSuccessfully);
        Assert.IsNull(await refused);
        gate.Exit();
        CollectionAssert.AreEqual(new byte[] { 1 }, await gate.ReadAsync(() => [1], default));
        Assert.IsTrue(gate.TryEnter());
        Assert.IsFalse(gate.TryEnter());
    }

    [TestMethod]
    public void ExtendedClipboardLimitsAllMessagesAndReservesWholeBatches()
    {
        var queue = new ConsoleIpcSession.ExtOutboundBuffer();
        var item = new ConsoleIpcSession.ExtOutboundItem(IpcMessage.ClipboardFileResponse, 1, 0, _ => { });
        for (int n = 0; n < 31; n++) Assert.IsTrue(queue.TryEnqueueExtOutboundLocked(item));
        Assert.IsTrue(queue.CanFit(33));
        Assert.IsFalse(queue.CanFit(34));
        for (int n = 31; n < 64; n++) Assert.IsTrue(queue.TryEnqueueExtOutboundLocked(item));
        Assert.IsFalse(queue.TryEnqueueExtOutboundLocked(item with { Type = IpcMessage.ClipboardFileRequest }));
        Assert.AreEqual(64, queue.Count);
        Assert.IsTrue(queue.TryDequeue(out _));
        Assert.IsTrue(queue.TryEnqueueExtOutboundLocked(item));
    }
}
