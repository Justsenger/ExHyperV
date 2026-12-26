using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed record ConsoleDeviceItem(string Id, string Label, bool Active, ConsoleUsbInfo? Usb = null, UsbAvailability Availability = UsbAvailability.Available);
internal sealed record ConsoleUsbInfo(string Hardware, int DeviceClass, int Hub, int Port, string Model, long Capacity, string Letters)
{
    internal static ConsoleUsbInfo Read(IpcReader r)
    {
        var info = new ConsoleUsbInfo(r.String(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.String(), r.ReadInt64(), r.String());
        if ((info.Hardware.Length != 0 && (info.Hardware.Length != 9 || info.Hardware[4] != ':' ||
            !info.Hardware[..4].All(char.IsAsciiHexDigit) || !info.Hardware[5..].All(char.IsAsciiHexDigit))) ||
            info.DeviceClass is < -1 or > 255 || info.Hub < 0 || info.Port < 0 || info.Model.Length > 120 ||
            info.Model.Any(char.IsControl) || info.Capacity < 0 || info.Letters.Length > 26 ||
            info.Letters.Any(c => c is < 'A' or > 'Z')) throw new InvalidDataException();
        return info;
    }
}
internal sealed record ConsoleDeviceList(bool CanChange, ConsoleDeviceItem[] Items, bool CanSelectFile = false);

internal static partial class ConsoleDeviceClient
{
    internal static string Capability(IpcMessage operation) => operation switch
    {
        IpcMessage.CameraSources or IpcMessage.CameraStart or IpcMessage.CameraStop or IpcMessage.CameraStartFile => Extensions.ExtensionFeatures.Camera,
        IpcMessage.UsbDevices or IpcMessage.UsbAssign or IpcMessage.UsbReturn or IpcMessage.UsbRecover => Extensions.ExtensionFeatures.Usb,
        _ => Extensions.ExtensionFeatures.Session
    };

    private const uint GenericRead = 0x80000000u;
    private const int MaxPooledChannelsPerDiscovery = 16;

    private readonly record struct ChannelKey(int Role, ulong OfferedFeatures);

    private sealed class PooledChannel(ConsoleIpcChannel channel, ConsoleIpcEndpoint? endpoint)
    {
        internal ConsoleIpcChannel Channel { get; } = channel;
        internal ConsoleIpcEndpoint? Endpoint { get; } = endpoint;
        internal long LastUsedTicks = Environment.TickCount64;
    }

    private sealed class DeviceChannelPool
    {
        private readonly object gate = new();
        private readonly SemaphoreSlim connectGate = new(1, 1);
        private readonly Dictionary<ChannelKey, PooledChannel> entries = [];

        internal async Task<(ConsoleIpcChannel Channel, bool Reused)> AcquireAsync(
            ConsoleIpcDiscovery discovery,
            int role,
            ulong offeredFeatures,
            CancellationToken openToken)
        {
            var key = new ChannelKey(role, offeredFeatures);
            ConsoleIpcEndpoint? currentEndpoint;
            bool hasCurrentEndpoint;
            try
            {
                currentEndpoint = ProbeCurrentEndpoint(discovery, out hasCurrentEndpoint);
            }
            catch
            {
                EvictKey(key);
                throw;
            }

            if (TryGetReusable(key, currentEndpoint, hasCurrentEndpoint, out var existing))
                return (existing, true);

            await connectGate.WaitAsync(openToken).ConfigureAwait(false);
            try
            {
                try
                {
                    currentEndpoint = ProbeCurrentEndpoint(discovery, out hasCurrentEndpoint);
                }
                catch
                {
                    EvictKey(key);
                    throw;
                }
                if (TryGetReusable(key, currentEndpoint, hasCurrentEndpoint, out existing))
                    return (existing, true);

                var opened = await ConsoleIpcChannel.Open(discovery, role, false, _ => { }, openToken, offeredFeatures)
                    .ConfigureAwait(false);
                var pooled = new PooledChannel(opened, currentEndpoint);
                PooledChannel? evicted = null;
                lock (gate)
                {
                    if (entries.TryGetValue(key, out var previous))
                        evicted = previous;
                    else if (entries.Count >= MaxPooledChannelsPerDiscovery)
                    {
                        var oldest = entries.MinBy(e => Volatile.Read(ref e.Value.LastUsedTicks));
                        evicted = oldest.Value;
                        entries.Remove(oldest.Key);
                    }
                    entries[key] = pooled;
                }
                evicted?.Channel.Dispose();
                return (opened, false);
            }
            finally
            {
                connectGate.Release();
            }
        }

        internal void Evict(int role, ulong offeredFeatures, ConsoleIpcChannel channel)
        {
            var key = new ChannelKey(role, offeredFeatures);
            PooledChannel? removed = null;
            lock (gate)
            {
                if (entries.TryGetValue(key, out var current) && ReferenceEquals(current.Channel, channel))
                {
                    removed = current;
                    entries.Remove(key);
                }
            }
            removed?.Channel.Dispose();
            channel.Dispose();
        }

        private void EvictKey(ChannelKey key)
        {
            PooledChannel? removed = null;
            lock (gate)
            {
                if (entries.TryGetValue(key, out var current))
                {
                    removed = current;
                    entries.Remove(key);
                }
            }
            removed?.Channel.Dispose();
        }

        internal void Clear()
        {
            PooledChannel[] toDispose;
            lock (gate)
            {
                toDispose = entries.Values.ToArray();
                entries.Clear();
            }
            foreach (var item in toDispose)
                item.Channel.Dispose();
        }

        private bool TryGetReusable(
            ChannelKey key,
            ConsoleIpcEndpoint? currentEndpoint,
            bool hasCurrentEndpoint,
            out ConsoleIpcChannel channel)
        {
            PooledChannel? stale = null;
            lock (gate)
            {
                if (!entries.TryGetValue(key, out var pooled))
                {
                    channel = null!;
                    return false;
                }
                bool endpointChanged = hasCurrentEndpoint
                    ? !EndpointsEqual(pooled.Endpoint, currentEndpoint)
                    : pooled.Endpoint != null;
                if (pooled.Channel.Closed || endpointChanged)
                {
                    stale = pooled;
                    entries.Remove(key);
                    channel = null!;
                }
                else
                {
                    Volatile.Write(ref pooled.LastUsedTicks, Environment.TickCount64);
                    channel = pooled.Channel;
                    return true;
                }
            }
            stale?.Channel.Dispose();
            return false;
        }

        private static ConsoleIpcEndpoint? ProbeCurrentEndpoint(ConsoleIpcDiscovery discovery, out bool found)
        {
            var endpoint = discovery.Find();
            found = endpoint != null;
            return endpoint;
        }

        private static bool EndpointsEqual(ConsoleIpcEndpoint? left, ConsoleIpcEndpoint? right)
        {
            if (left == null || right == null) return left == null && right == null;
            return StringComparer.OrdinalIgnoreCase.Equals(left.Pipe, right.Pipe)
                && left.Sid.Equals(right.Sid)
                && StringComparer.OrdinalIgnoreCase.Equals(left.Thumbprint, right.Thumbprint)
                && left.ProtectedPath == right.ProtectedPath;
        }
    }

    private static readonly ConsoleIpcDiscovery DefaultDiscovery = new();
    private static readonly ConditionalWeakTable<ConsoleIpcDiscovery, DeviceChannelPool> Pools = new();

    internal static void ResetPool(ConsoleIpcDiscovery? discovery = null)
    {
        if (discovery != null)
        {
            if (Pools.TryGetValue(discovery, out var pool))
                pool.Clear();
            return;
        }
        if (Pools.TryGetValue(DefaultDiscovery, out var defaultPool))
            defaultPool.Clear();
    }

    internal static async Task<ConsoleDeviceList> Call(Guid vm, string subject, int role,
        IpcMessage operation, string? selection, CancellationToken token, FileStream? media = null,
        ConsoleIpcDiscovery? discovery = null, Func<Func<ValueTask>, ValueTask>? admitWrite = null)
    {
        bool query = operation is IpcMessage.CameraSources or IpcMessage.UsbDevices or IpcMessage.DisplayModes or IpcMessage.TransportModes;
        bool fromFile = operation == IpcMessage.CameraStartFile;
        if (fromFile && (media == null || !media.CanRead || !media.CanSeek) ||
            !fromFile && media != null) throw new ArgumentException("Invalid camera file");
        bool recover = operation == IpcMessage.UsbRecover;
        if (vm == Guid.Empty || !recover && !fromFile && operation is (< IpcMessage.CameraSources or > IpcMessage.DisplayRefresh) ||
            (!query && !fromFile && !ValidId(selection)) || (query && selection != null)) throw new ArgumentException(SR.Console_InvalidDeviceRequest);

        var targetDiscovery = discovery ?? DefaultDiscovery;
        if (targetDiscovery.SlotId != Extensions.ExtensionFeatures.Owner(Capability(operation)))
            throw new UnauthorizedAccessException();
        var pool = Pools.GetOrCreateValue(targetDiscovery);
        ulong offeredFeatures = operation switch
        {
            IpcMessage.UsbDevices => 253UL,
            IpcMessage.UsbRecover => 197UL,
            IpcMessage.UsbAssign or IpcMessage.UsbReturn => 93UL,
            _ => 29UL
        };

        for (int attempt = 0; attempt < 2; attempt++)
        {
            ConsoleIpcChannel? pipe = null;
            bool reused = false;
            try
            {
                using (var openDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    openDeadline.CancelAfter(TimeSpan.FromSeconds(3));
                    (pipe, reused) = await pool.AcquireAsync(targetDiscovery, role, offeredFeatures, openDeadline.Token)
                        .ConfigureAwait(false);
                }

                if ((pipe.Features & 4) == 0 || recover && (pipe.Features & 192) != 192 ||
                    fromFile && (pipe.Features & 16) == 0 || operation is >= IpcMessage.TransportModes and <= IpcMessage.DisplayRefresh && (pipe.Features & 8) == 0)
                    throw new InvalidOperationException(SR.Console_DeviceOperationsUnsupported);

                token.ThrowIfCancellationRequested();
                SafeFileHandle? transferredMedia = fromFile ? DuplicateReadOnlyFileHandle(media!.SafeFileHandle) : null;
                using var result = await pipe.Call(operation, 0, w =>
                {
                    w.Write(vm.ToByteArray());
                    w.Text(subject);
                    w.Write(role == 1);
                    if (fromFile)
                    {
                        w.Text(Path.GetFileName(media!.Name));
                        w.Write((ulong)transferredMedia!.DangerousGetHandle());
                    }
                    else if (!query) w.Text(selection);
                }, token, transferredMedia, admitWrite).ConfigureAwait(false);

                return ReadDeviceList(operation, pipe.Features, result);
            }
            catch (IpcFailure e) when (e.Code == IpcFailure.Denied) { throw new UnauthorizedAccessException(SR.Console_DeviceOperationsUnauthorized); }
            catch (IpcFailure e) when (e.Code == IpcFailure.Incompatible)
            {
                if (pipe != null) pool.Evict(role, offeredFeatures, pipe);
                throw new InvalidOperationException(SR.Console_DeviceOperationsUnsupported);
            }
            catch (IpcFailure e) when (e.Code == IpcFailure.Unavailable)
            {
                if (pipe != null) pool.Evict(role, offeredFeatures, pipe);
                if (reused && query && attempt == 0 && !token.IsCancellationRequested)
                    continue;
                throw new InvalidOperationException(SR.Console_DeviceStateUnconfirmed);
            }
            catch (IOException)
            {
                if (pipe != null) pool.Evict(role, offeredFeatures, pipe);
                if (reused && query && attempt == 0 && !token.IsCancellationRequested)
                    continue;
                throw new InvalidOperationException(SR.Console_DeviceStateUnconfirmed);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && pipe != null && pipe.Closed)
            {
                pool.Evict(role, offeredFeatures, pipe);
                if (reused && query && attempt == 0)
                    continue;
                throw new InvalidOperationException(SR.Console_DeviceStateUnconfirmed);
            }
            catch (OperationCanceledException) when (pipe != null && pipe.Closed)
            {
                pool.Evict(role, offeredFeatures, pipe);
                throw;
            }
        }

        throw new InvalidOperationException(SR.Console_DeviceStateUnconfirmed);
    }

    private static ConsoleDeviceList ReadDeviceList(IpcMessage operation, ulong features, IpcReader result)
    {
        bool editable = result.Flag();
        var items = new ConsoleDeviceItem[result.Count(256)];
        for (int i = 0; i < items.Length; i++)
        {
            string id = result.String(), label = result.String();
            if (!ValidId(id) || label.Length is < 1 or > 160 || label.Any(char.IsControl))
                throw new InvalidDataException();
            bool active = result.Flag();
            var usb = operation == IpcMessage.UsbDevices && (features & 32) != 0 ? ConsoleUsbInfo.Read(result) : null;
            var availability = operation == IpcMessage.UsbDevices && (features & 64) != 0
                ? (UsbAvailability)result.ReadInt32() : active ? UsbAvailability.AttachedHere : UsbAvailability.Available;
            if (!Enum.IsDefined(availability)) availability = UsbAvailability.Unknown;
            if (availability == UsbAvailability.RecoverHere && (features & 128) == 0) availability = UsbAvailability.Recovery;
            items[i] = new(id, label, active, usb, availability);
        }
        return new(editable, items, (features & 16) != 0);
    }

    internal static bool ValidId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigit);

    private static SafeFileHandle DuplicateReadOnlyFileHandle(SafeFileHandle source)
    {
        if (source is null || source.IsInvalid || source.IsClosed)
            throw new ArgumentException("Invalid camera file");
        if (!DuplicateHandle(-1, source, -1, out var restrictedCopy, GenericRead, false, 0))
            throw new IOException("EXT-HANDLE");
        return restrictedCopy;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(
        nint sourceProcessHandle,
        SafeFileHandle sourceHandle,
        nint targetProcessHandle,
        out SafeFileHandle targetHandle,
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint options);
}
