using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace ExHyperV.ConsoleIpc;

internal sealed class ConsoleIpcChannel : IDisposable
{
    private static readonly TimeSpan AbortedHandleTransferGracePeriod = TimeSpan.FromSeconds(30);
    private sealed record Pending(IpcMessage Type, ulong Session, TaskCompletionSource<IpcPacket> Completion);
    private readonly Stream stream;
    private readonly SemaphoreSlim writer = new(1);
    private readonly ConcurrentDictionary<ulong, Pending> pending = new();
    private readonly CancellationTokenSource lifetime = new();
    private const ulong DefaultOfferedFeatures = 3ul | ConsoleIpcWire.DirectGpuLease;
    private readonly Action<IpcPacket> push;
    private readonly ulong offered;
    private readonly string slotId;
    private long serial;
    private int closed;
    private IpcFailure? protocolFailure;
    internal bool Closed => Volatile.Read(ref closed) != 0;
    internal Task Completion { get; }
    internal Guid Instance { get; private set; }
    internal ulong Features { get; private set; }

    private ConsoleIpcChannel(Stream stream, ulong offered, Action<IpcPacket> push, string slotId)
    {
        this.stream = stream;
        this.slotId = slotId;
        this.offered = offered;
        this.push = push;
        Completion = Pump();
    }

    internal static async Task<ConsoleIpcChannel> Open(ConsoleIpcDiscovery discovery, int role, bool session,
        Action<IpcPacket> push, CancellationToken token, ulong offeredFeatures = DefaultOfferedFeatures)
    {
        var open = Task.Run(discovery.Open, token);
        Stream stream;
        try { stream = await open.WaitAsync(token).ConfigureAwait(false); }
        catch
        {
            _ = open.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
            throw;
        }
        var channel = new ConsoleIpcChannel(stream, offeredFeatures, push, discovery.SlotId);
        try
        {
            using var hello = await channel.Call(IpcMessage.Hello, 0, w =>
                { w.Write(role); w.Write(session); w.Write(offeredFeatures); w.Text(discovery.SlotId); }, token).ConfigureAwait(false);
            return channel;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && channel.protocolFailure is { } failure)
        {
            channel.Dispose();
            throw failure;
        }
        catch { channel.Dispose(); throw; }
    }

    internal async Task<IpcReader> Call(
        IpcMessage type,
        ulong session,
        Action<BinaryWriter>? payload,
        CancellationToken token = default,
        SafeHandle? transferredLocalHandle = null,
        Func<Func<ValueTask>, ValueTask>? admitWrite = null)
    {
        ulong id = checked((ulong)Interlocked.Increment(ref serial));
        var request = new Pending(type, session, new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!pending.TryAdd(id, request))
        {
            transferredLocalHandle?.Dispose();
            throw new InvalidOperationException();
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(type is (>= IpcMessage.CameraSources and <= IpcMessage.UsbReturn) or IpcMessage.CameraStartFile or IpcMessage.UsbRecover ? 70 :
            type is IpcMessage.DisplayModes or IpcMessage.DisplayApply or IpcMessage.SetMode or IpcMessage.SetResolution or IpcMessage.DisplayRefresh or IpcMessage.ResizeDisplay ? 7 : 3));

        bool handlePinned = false;
        bool mayHaveSent = false;
        bool peerReplied = false;
        try
        {
            transferredLocalHandle?.DangerousAddRef(ref handlePinned);
            byte[] encoded = ConsoleIpcWire.Encode(type, id, session, payload);
            await writer.WaitAsync(deadline.Token).ConfigureAwait(false);
            try
            {
                await (admitWrite == null ? Send() : admitWrite(Send)).ConfigureAwait(false);

                ValueTask Send()
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    mayHaveSent = true;
                    return stream.WriteAsync(encoded, deadline.Token);
                }
            }
            catch
            {
                if (mayHaveSent) Dispose();
                throw;
            }
            finally
            {
                writer.Release();
            }

            var packet = await request.Completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            peerReplied = true;
            var reader = new IpcReader(packet.Body);
            if (packet.Type == IpcMessage.Error)
            {
                using (reader)
                {
                    if (packet.Body.Length < 4) throw new IpcFailure(IpcFailure.Incompatible);
                    throw new IpcFailure(reader.ReadUInt32());
                }
            }
            return reader;
        }
        catch (OperationCanceledException) { if (mayHaveSent || admitWrite == null) Dispose(); throw; }
        finally
        {
            if (handlePinned) transferredLocalHandle!.DangerousRelease();
            pending.TryRemove(id, out _);
            if (transferredLocalHandle is not null)
            {
                if (!mayHaveSent || peerReplied)
                {
                    transferredLocalHandle.Dispose();
                }
                else
                {
                    // Keep the restricted duplicate alive until the channel closes and the grace window elapses
                    // so the kernel cannot recycle the handle slot while the peer might still call DuplicateHandle.
                    Dispose();
                    _ = ReleaseTransferredHandleAfterDrainAsync(Completion, transferredLocalHandle);
                }
            }
        }
    }

    private static async Task ReleaseTransferredHandleAfterDrainAsync(Task channelCompletion, SafeHandle handle)
    {
        try
        {
            await channelCompletion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.Delay(AbortedHandleTransferGracePeriod).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            handle.Dispose();
        }
    }

    internal async Task Notify(IpcMessage type, ulong session, Action<BinaryWriter> payload)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        await Write(ConsoleIpcWire.Encode(type, 0, session, payload), deadline.Token).ConfigureAwait(false);
    }

    private async Task Write(byte[] bytes, CancellationToken token)
    {
        await writer.WaitAsync(token).ConfigureAwait(false);
        try { await stream.WriteAsync(bytes, token).ConfigureAwait(false); }
        catch { Dispose(); throw; }
        finally { writer.Release(); }
    }

    private async Task Pump()
    {
        Exception end = new IpcFailure(IpcFailure.Unavailable);
        try
        {
            while (true)
            {
                var packet = await ConsoleIpcWire.Read(stream, lifetime.Token).ConfigureAwait(false);
                if (packet.Request == 0)
                {
                    if (Instance == Guid.Empty) throw new IpcFailure(IpcFailure.Incompatible);
                    push(packet);
                    continue;
                }
                if (!pending.TryGetValue(packet.Request, out var request) || packet.Session != request.Session
                    || packet.Type != ConsoleIpcWire.Reply(request.Type) && packet.Type != IpcMessage.Error)
                    throw new IpcFailure(IpcFailure.Incompatible);
                if (packet.Type == ConsoleIpcWire.Reply(IpcMessage.Hello))
                {
                    using var hello = new IpcReader(packet.Body);
                    Instance = hello.Id();
                    Features = hello.ReadUInt64();
                    if (!string.Equals(hello.String(), slotId, StringComparison.OrdinalIgnoreCase) || Instance == Guid.Empty || (offered != 0 && (Features & 1ul) == 0) || (Features & ~offered) != 0)
                        throw new IpcFailure(IpcFailure.Incompatible);
                }
                if (!request.Completion.TrySetResult(packet)) throw new IpcFailure(IpcFailure.Incompatible);
            }
        }
        catch (Exception error) { end = error; protocolFailure = error as IpcFailure; }
        finally
        {
            foreach (var request in pending.Values) request.Completion.TrySetException(end);
            Dispose();
        }
        if (end is IpcFailure failure) throw failure;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        lifetime.Cancel();
        stream.Dispose();
    }
}
