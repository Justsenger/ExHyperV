using System.Text.Json;
using ExHyperV.ConsoleIpc;
using ExHyperV.Server.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Server.Hosting;

internal static class ConsoleDeviceEndpoints
{
    private const long MaxCameraFileBytes = 512L * 1024 * 1024;
    private static readonly HashSet<string> AllowedCameraExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v" };

    internal sealed record Selection(string Id);
    internal sealed record CameraFilePathRequest(string? Path);

    internal static ConsoleRights ChangeRight(IpcMessage operation) =>
        operation is IpcMessage.DisplayApply or IpcMessage.DisplayModes or IpcMessage.TransportApply or IpcMessage.TransportModes or IpcMessage.DisplayRefresh
            ? ConsoleRights.DisplayMode
            : ConsoleRights.Control;

    private static StateTempDirectory CameraTemp(LaunchOptions options) => new(options.StateDirectory, "tmp-camera", credential: false);

    private sealed class DeviceRequest : IDisposable
    {
        private readonly Authentication auth;
        private readonly SocketAuthorization grant;
        private readonly CancellationToken requestAborted, accessRevoked;
        private readonly CancellationTokenSource stop;
        private readonly ActiveSocket active;
        internal bool CanChange { get; }
        internal CancellationToken Token => stop.Token;

        internal DeviceRequest(Authentication auth, SocketAuthorization grant, bool canChange,
            CancellationToken requestAborted, CancellationToken accessRevoked)
        {
            this.auth = auth;
            this.grant = grant;
            this.requestAborted = requestAborted;
            this.accessRevoked = accessRevoked;
            CanChange = canChange;
            stop = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, accessRevoked);
            active = new(() =>
            {
                try { stop.Cancel(false); }
                catch (ObjectDisposedException) { }
            });
            if (grant.LoginExpiresAt is { } expiry)
                stop.CancelAfter(TimeSpan.FromTicks(Math.Max(0, auth.Remaining(expiry).Ticks)));
            try { auth.Register(grant, active); }
            catch { stop.Dispose(); throw; }
        }

        internal async Task<ConsoleDeviceList> Call(Guid vm, IpcMessage operation, string? id,
            ConsoleIpcDiscovery? discovery, FileStream? file = null)
        {
            Token.ThrowIfCancellationRequested();
            var result = await ConsoleDeviceClient.Call(vm, grant.Subject, 2, operation, id, Token, file, discovery, AdmitWrite);
            return result with { CanChange = result.CanChange && CanChange };
        }

        private ValueTask AdmitWrite(Func<ValueTask> write) => auth.Deliver(grant, Token, () =>
        {
            requestAborted.ThrowIfCancellationRequested();
            accessRevoked.ThrowIfCancellationRequested();
            return write();
        });

        public void Dispose()
        {
            auth.Unregister(active);
            stop.Dispose();
        }
    }

    internal static void Map(RouteGroupBuilder api, LaunchOptions options)
    {
        const string path = "/vms/{vmId:guid}/console/devices/";

        async Task<DeviceRequest> AuthorizeAsync(Guid vmId, HttpContext context, ConsoleDirectory directory, IpcMessage operation)
        {
            var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            bool query = operation is IpcMessage.CameraSources or IpcMessage.UsbDevices or IpcMessage.DisplayModes or IpcMessage.TransportModes;
            if (grant.Subject == "loopback" || grant.Scoped || !options.Toolsets.Contains("console") ||
                !HttpAccess.SecureConsole(context) || !query && options.ReadOnly)
                throw new UnauthorizedAccessException(L.Get("Device_Unauthorized"));
            var vm = await directory.InspectVm(vmId, context.RequestAborted);
            var rights = directory.Allowed(directory.DeviceBackend(operation), vmId, grant, options, vm, true, out var access);
            rights &= grant.Rights;
            if (!rights.HasFlag(ConsoleRights.Watch) || access?.Ipc == null || access.Revoked.IsCancellationRequested)
                throw new UnauthorizedAccessException(L.Get("Device_ExtensionUnavailable"));
            var required = ChangeRight(operation);
            bool canChange = !options.ReadOnly && rights.HasFlag(required);
            if (!query && !canChange) throw new UnauthorizedAccessException();
            return new(context.RequestServices.GetRequiredService<Authentication>(), grant, canChange,
                context.RequestAborted, access.Revoked);
        }

        async Task<ConsoleDeviceList> Authorized(Guid vmId, HttpContext context, ConsoleDirectory directory,
            IpcMessage operation, Func<DeviceRequest, Task<ConsoleDeviceList>> run)
        {
            using var request = await AuthorizeAsync(vmId, context, directory, operation);
            try { return await run(request); }
            catch (OperationCanceledException) when (request.Token.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
            { throw new UnauthorizedAccessException(L.Get("Device_Unauthorized")); }
        }

        Task<ConsoleDeviceList> Device(Guid vmId, HttpContext context, ConsoleDirectory directory,
            IpcMessage operation, string? id) => Authorized(vmId, context, directory, operation, request =>
        {
            var cameraTemp = operation == IpcMessage.CameraStop ? CameraTemp(options) : null;
            cameraTemp?.Prune();
            var discovery = context.RequestServices.GetService<ConsoleIpcDiscovery>();
            return request.Call(vmId, operation, id, discovery);
        });

        async Task<ConsoleDeviceList> StartCameraFile(Guid vmId, HttpContext context, DeviceRequest request)
        {
            var resolver = context.RequestServices.GetService<LocalPathResolver>() ?? LocalPathResolver.Default;
            string mediaPath;
            bool uploadedTemp = false;
            if (context.Request.HasFormContentType)
            {
                // Reserve small envelope headroom for multipart boundaries while file.Length enforces the exact 512 MiB cap.
                const long maxMultipartBodyBytes = MaxCameraFileBytes + (1024L * 1024);
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
                    bodyLimit.MaxRequestBodySize = maxMultipartBodyBytes;
                context.Features.Set<IFormFeature>(new FormFeature(context.Request, new FormOptions
                {
                    MultipartBodyLengthLimit = maxMultipartBodyBytes
                }));
                var form = await context.Request.ReadFormAsync(request.Token);
                var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                if (file == null || file.Length <= 0 || file.Length > MaxCameraFileBytes)
                    throw new ArgumentException(L.Get("Device_CameraInvalidFile"));
                string ext = Path.GetExtension(file.FileName ?? string.Empty);
                if (!AllowedCameraExtensions.Contains(ext))
                    throw new ArgumentException(L.Get("Device_CameraUnsupportedExt"));
                var cameraTemp = CameraTemp(options);
                var created = cameraTemp.CreateNewFile($"{vmId:N}_{Guid.NewGuid():N}{ext}");
                mediaPath = created.FullPath;
                uploadedTemp = true;
                try
                {
                    await using (created.Stream)
                        await file.CopyToAsync(created.Stream, request.Token);
                }
                catch
                {
                    try { cameraTemp.TryDelete(mediaPath); } catch { }
                    throw;
                }
            }
            else
            {
                CameraFilePathRequest? body = null;
                try { body = await JsonSerializer.DeserializeAsync<CameraFilePathRequest>(context.Request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web), request.Token); }
                catch (JsonException) { throw new ArgumentException(L.Get("Device_CameraPathRequired")); }
                string rawPath = (body?.Path ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(rawPath))
                    throw new ArgumentException(L.Get("Device_CameraPathRequired"));
                mediaPath = LocalFilePaths.Normalize(rawPath, resolver);
                string ext = Path.GetExtension(mediaPath);
                if (!AllowedCameraExtensions.Contains(ext))
                    throw new ArgumentException(L.Get("Device_CameraUnsupportedExt"));
            }

            try
            {
                request.Token.ThrowIfCancellationRequested();
                using var stream = uploadedTemp
                    ? CameraTemp(options).OpenRead(mediaPath)
                    : new FileStream(mediaPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (!uploadedTemp) resolver.RequireLocal(stream.SafeFileHandle, mediaPath);
                var discovery = context.RequestServices.GetService<ConsoleIpcDiscovery>();
                var result = await request.Call(vmId, IpcMessage.CameraStartFile, null, discovery, stream);
                if (uploadedTemp) CameraTemp(options).Prune(mediaPath);
                return result;
            }
            catch (IOException error) when (!uploadedTemp && error is FileNotFoundException or DirectoryNotFoundException)
            { throw new KeyNotFoundException(L.Get("Device_CameraFileNotFound")); }
            catch
            {
                if (uploadedTemp) { try { CameraTemp(options).TryDelete(mediaPath); } catch { } }
                throw;
            }
        }

        foreach (var (route, op) in new[] { ("camera", IpcMessage.CameraSources), ("usb", IpcMessage.UsbDevices),
                ("display", IpcMessage.DisplayModes), ("transport", IpcMessage.TransportModes) })
            api.MapGet(path + route, (Guid vmId, HttpContext ctx, ConsoleDirectory directory) =>
                Device(vmId, ctx, directory, op, null));
        foreach (var (route, op) in new[] { ("camera/start", IpcMessage.CameraStart), ("camera/stop", IpcMessage.CameraStop),
                ("display/apply", IpcMessage.DisplayApply), ("transport/apply", IpcMessage.TransportApply),
                ("usb/assign", IpcMessage.UsbAssign), ("usb/return", IpcMessage.UsbReturn), ("usb/recover", IpcMessage.UsbRecover) })
            api.MapPost(path + route, (Guid vmId, Selection selection, HttpContext ctx, ConsoleDirectory directory) =>
                Device(vmId, ctx, directory, op, selection.Id));
        api.MapPost(path + "camera/startFile", (Guid vmId, HttpContext ctx, ConsoleDirectory directory) =>
            Authorized(vmId, ctx, directory, IpcMessage.CameraStartFile, request => StartCameraFile(vmId, ctx, request)));
    }
}
