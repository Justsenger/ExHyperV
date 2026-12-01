using System.Threading.Channels;

namespace ExHyperV.Mcp.Tests.Fakes;

internal sealed class LoopbackDuplexStream : Stream
{
    private readonly Channel<byte[]> inbox;
    private readonly Channel<byte[]> outbox;
    private byte[]? current;
    private int offset;

    private LoopbackDuplexStream(Channel<byte[]> inbox, Channel<byte[]> outbox)
    {
        this.inbox = inbox;
        this.outbox = outbox;
    }

    public static (LoopbackDuplexStream A, LoopbackDuplexStream B) CreatePair()
    {
        var c1 = Channel.CreateUnbounded<byte[]>();
        var c2 = Channel.CreateUnbounded<byte[]>();
        return (new LoopbackDuplexStream(c1, c2), new LoopbackDuplexStream(c2, c1));
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (current is null || offset >= current.Length)
        {
            if (!await inbox.Reader.WaitToReadAsync(cancellationToken)) return 0;
            if (inbox.Reader.TryRead(out current)) offset = 0;
        }
        int take = Math.Min(buffer.Length, current.Length - offset);
        current.AsMemory(offset, take).CopyTo(buffer);
        offset += take;
        return take;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => await ReadAsync(buffer.AsMemory(offset, count), cancellationToken);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        outbox.Writer.TryWrite(buffer.ToArray());
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        outbox.Writer.TryWrite(buffer.AsSpan(offset, count).ToArray());
        return Task.CompletedTask;
    }

    protected override void Dispose(bool disposing)
    {
        outbox.Writer.TryComplete();
        base.Dispose(disposing);
    }
}
