using ExHyperV.ConsoleIpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExHyperV.Server.Hosting;

internal static class ConsoleDeviceEndpoints
{
    internal sealed record Selection(string Id);
    internal static ConsoleRights ChangeRight(IpcMessage operation) =>
        operation is IpcMessage.DisplayApply or IpcMessage.DisplayModes ? ConsoleRights.DisplayMode : ConsoleRights.Control;

    internal static void Map(RouteGroupBuilder api, LaunchOptions options)
    {
        const string path = "/vms/{vmId:guid}/console/devices/";
        async Task<ConsoleDeviceList> Device(Guid vmId, HttpContext context, ConsoleDirectory directory,
            IpcMessage operation, string? id)
        {
            var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            bool query = operation is IpcMessage.CameraSources or IpcMessage.UsbDevices or IpcMessage.DisplayModes;
            if (grant.Subject == "loopback" || grant.Scoped || !options.Toolsets.Contains("console") ||
                !HttpAccess.SecureConsole(context) || !query && options.ReadOnly)
                throw new UnauthorizedAccessException("当前连接无权操作虚拟机设备。");
            var vm = await directory.InspectVm(vmId, context.RequestAborted);
            var rights = directory.Allowed(ConsoleDirectory.ExtensionSlot, vmId, grant, options, vm, true, out var access);
            rights &= grant.Rights;
            if (!rights.HasFlag(ConsoleRights.Watch) || access?.Ipc == null || access.Revoked.IsCancellationRequested)
                throw new UnauthorizedAccessException("当前虚拟机的扩展不可用。");
            var required = ChangeRight(operation);
            bool canChange = !options.ReadOnly && rights.HasFlag(required);
            if (!query && !canChange) throw new UnauthorizedAccessException();
            var result = await ConsoleDeviceClient.Call(vmId, grant.Subject, 2, operation, id, context.RequestAborted);
            return result with { CanChange = result.CanChange && canChange };
        }
        foreach (var (route, op) in new[] { ("camera", IpcMessage.CameraSources), ("usb", IpcMessage.UsbDevices), ("display", IpcMessage.DisplayModes) })
            api.MapGet(path + route, (Guid vmId, HttpContext ctx, ConsoleDirectory directory) =>
                Device(vmId, ctx, directory, op, null));
        foreach (var (route, op) in new[] { ("camera/start", IpcMessage.CameraStart), ("camera/stop", IpcMessage.CameraStop),
                ("display/apply", IpcMessage.DisplayApply), ("usb/assign", IpcMessage.UsbAssign), ("usb/return", IpcMessage.UsbReturn) })
            api.MapPost(path + route, (Guid vmId, Selection selection, HttpContext ctx, ConsoleDirectory directory) =>
                Device(vmId, ctx, directory, op, selection.Id));
    }
}
