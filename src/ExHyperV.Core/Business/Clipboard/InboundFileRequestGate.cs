namespace ExHyperV.Services;

// Per connection. Reject before scheduling disk I/O, including when the peer ignores flow control.
internal sealed class InboundFileRequestGate
{
    internal const int MaxInboundFileRequests = 32;
    private int active;

    internal bool TryEnter()
    {
        if (Interlocked.Increment(ref active) <= MaxInboundFileRequests) return true;
        Exit();
        return false;
    }

    internal void Exit() => Interlocked.Decrement(ref active);

    internal async Task<byte[]?> ReadAsync(Func<byte[]> read, CancellationToken token)
    {
        if (!TryEnter()) return null;
        try { return await Task.Run(read, token).ConfigureAwait(false); }
        finally { Exit(); }
    }
}
