using ExHyperV.App.UI.Shared.Feedback;
using static ExHyperV.App.UI.Shared.Feedback.NoticePriority;

namespace ExHyperV.Core.Tests.Regression.App;

[TestClass]
[TestCategory("Regression")]
public sealed class NoticeQueueTests
{
    private readonly NoticeQueue<object> queue = new();
    private readonly object page = new(), shell = new();

    [TestMethod]
    public void PriorityThenArrivalOrderAndSourceScopedRemoval()
    {
        queue.Enqueue(shell, Information, "update", "");
        queue.Enqueue(page, Success, "done", "");
        queue.Enqueue(page, Warning, "slow", "");
        queue.Enqueue(page, Error, "failed", "1");
        queue.Enqueue(page, Error, "failed", "2");
        queue.Enqueue(shell, Error, "offline", "");
        Assert.AreEqual("1", queue.Current!.Detail);
        queue.Remove(queue.Current);
        Assert.AreEqual("2", queue.Current!.Detail);
        Assert.AreEqual(Error, queue.FirstFor(shell)!.Priority);
        queue.Clear(shell, Error);
        queue.Clear(page, Error);
        Assert.AreEqual(Warning, queue.Current!.Priority);
        queue.Clear(page);
        Assert.AreEqual("update", queue.Current!.Text);
        Assert.AreEqual(1, queue.Count);
    }

    [TestMethod]
    public void DuplicateDoesNotResetVisibleTimeOrMergeDifferentSources()
    {
        queue.Enqueue(shell, Information, "update", "");
        queue.Schedule(0, true);
        queue.Enqueue(shell, Information, "update", "");
        queue.Enqueue(page, Information, "update", "");
        Assert.AreEqual(2, queue.Count);
        Assert.AreEqual(100L, queue.Schedule(2900, true));
        Assert.AreEqual(3000L, queue.Schedule(3000, true));
        Assert.AreSame(page, queue.Current!.Source);
    }

    [TestMethod]
    public void HiddenHoveredAndPreemptedTimeAreNotCharged()
    {
        queue.Enqueue(shell, Success, "done", "");
        Assert.IsNull(queue.Schedule(0, false));
        Assert.AreEqual(1500L, queue.Schedule(8000, true));
        queue.Schedule(8500, false);
        Assert.AreEqual(1000L, queue.Schedule(32000, true));
        queue.Enqueue(page, Error, "blocking", "");
        Assert.IsNull(queue.Schedule(32400, true));
        Assert.IsNull(queue.Schedule(100000, true));
        queue.Clear(page);
        Assert.AreEqual(600L, queue.Schedule(100001, true));
        Assert.IsNull(queue.Schedule(100601, true));
        Assert.AreEqual(0, queue.Count);
    }

    [TestMethod]
    public void FloodIsBoundedAndCannotDisplaceHigherPriority()
    {
        for (int i = 0; i < 200; i++) queue.Enqueue(page, Success, i.ToString(), "");
        queue.Enqueue(shell, Error, "keep", "");
        for (int i = 0; i < 200; i++) queue.Enqueue(page, Success, "later", "");
        Assert.AreEqual(32, queue.Count);
        Assert.AreEqual("keep", queue.Current!.Text);
        queue.Clear(page);
        Assert.AreEqual(1, queue.Count);
    }

    [TestMethod]
    public void ClosingOneWindowDoesNotAffectAnother()
    {
        var other = new NoticeQueue<object>();
        queue.Enqueue(page, Warning, "offline", "");
        other.Enqueue(page, Warning, "offline", "");
        queue.Clear(page);
        Assert.IsNull(queue.Current);
        Assert.AreEqual("offline", other.Current!.Text);
    }
}
