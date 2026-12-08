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

internal static class ConsoleDeviceClient
{
    private const uint GenericRead = 0x80000000u;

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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var pipe = await ConsoleIpcChannel.Open(discovery ?? new ConsoleIpcDiscovery(), role, false,
                _ => { }, deadline.Token, operation switch {
                    IpcMessage.UsbDevices => 253UL, IpcMessage.UsbRecover => 197UL,
                    IpcMessage.UsbAssign or IpcMessage.UsbReturn => 93UL, _ => 29UL
                }).ConfigureAwait(false);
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
            bool editable = result.Flag();
            var items = new ConsoleDeviceItem[result.Count(256)];
            for (int i = 0; i < items.Length; i++)
            {
                string id = result.String(), label = result.String();
                if (!ValidId(id) || label.Length is < 1 or > 160 || label.Any(char.IsControl))
                    throw new InvalidDataException();
                bool active = result.Flag();
                var usb = operation == IpcMessage.UsbDevices && (pipe.Features & 32) != 0 ? ConsoleUsbInfo.Read(result) : null;
                var availability = operation == IpcMessage.UsbDevices && (pipe.Features & 64) != 0
                    ? (UsbAvailability)result.ReadInt32() : active ? UsbAvailability.AttachedHere : UsbAvailability.Available;
                if (!Enum.IsDefined(availability)) availability = UsbAvailability.Unknown;
                if (availability == UsbAvailability.RecoverHere && (pipe.Features & 128) == 0) availability = UsbAvailability.Recovery;
                items[i] = new(id, label, active, usb, availability);
            }
            return new(editable, items, (pipe.Features & 16) != 0);
        }
        catch (IpcFailure e) when (e.Code == IpcFailure.Denied) { throw new UnauthorizedAccessException(SR.Console_DeviceOperationsUnauthorized); }
        catch (IpcFailure e) when (e.Code == IpcFailure.Incompatible) { throw new InvalidOperationException(SR.Console_DeviceOperationsUnsupported); }
        catch (IOException) { throw new InvalidOperationException(SR.Console_DeviceStateUnconfirmed); }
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
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool DuplicateHandle(
        nint sourceProcessHandle,
        SafeFileHandle sourceHandle,
        nint targetProcessHandle,
        out SafeFileHandle targetHandle,
        uint desiredAccess,
        bool inheritHandle,
        uint options);
}
