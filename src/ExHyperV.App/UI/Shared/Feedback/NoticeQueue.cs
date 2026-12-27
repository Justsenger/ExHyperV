namespace ExHyperV.App.UI.Shared.Feedback;

internal enum NoticePriority { Success, Information, Warning, Error }

/// <summary>One queue per window. All calls run on the owning UI thread.</summary>
internal sealed class NoticeQueue<T> where T : class
{
    internal sealed class Item(T source, NoticePriority priority, string text, string detail)
    {
        internal T Source { get; } = source;
        internal NoticePriority Priority { get; } = priority;
        internal string Text { get; } = text;
        internal string Detail { get; } = detail;
        internal long? Remaining { get; set; } = priority switch
        {
            NoticePriority.Success => 1500,
            NoticePriority.Information => 3000,
            _ => null
        };
    }

    private const int Capacity = 32;
    private readonly List<Item> items = [];
    private long? started;
    internal Item? Current => items.Count == 0 ? null : items[0];
    internal Item? FirstFor(T source) => items.Find(i => i.Source == source);
    internal int Count => items.Count;

    internal void Enqueue(T source, NoticePriority priority, string text, string detail)
    {
        if (items.Exists(i => i.Source == source && i.Priority == priority && i.Text == text && i.Detail == detail))
            return;
        // Inline validation has no timeout. Keep its place, without dropping detailed failures or other sources.
        if (priority == NoticePriority.Warning && detail.Length == 0)
        {
            int previous = items.FindIndex(i => i.Source == source && i.Priority == priority && i.Detail.Length == 0);
            if (previous >= 0)
            {
                items[previous] = new Item(source, priority, text, detail);
                return;
            }
        }
        int index = items.FindIndex(i => i.Priority < priority);
        if (index < 0) index = items.Count;
        if (index >= Capacity) return;
        items.Insert(index, new Item(source, priority, text, detail));
        if (items.Count > Capacity) items.RemoveAt(Capacity);
    }

    internal void Clear(T source, NoticePriority? priority = null) =>
        items.RemoveAll(i => i.Source == source && (priority == null || i.Priority == priority));

    internal void Remove(Item item) => items.Remove(item);

    // Charge only time spent on screen. A preempted item keeps its remaining budget.
    private Item? running;
    internal long? Schedule(long now, bool visible)
    {
        if (running?.Remaining is long remaining && started is long since)
        {
            running.Remaining = Math.Max(0, remaining - (now - since));
            if (running.Remaining == 0) items.Remove(running);
        }
        running = visible ? Current : null;
        started = running?.Remaining == null ? null : now;
        return running?.Remaining;
    }
}
