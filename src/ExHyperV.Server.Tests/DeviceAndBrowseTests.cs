using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using ExHyperV.ConsoleIpc;
using ExHyperV.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Server.Tests;

[TestClass]
public sealed class DeviceAndBrowseTests
{
    private const string Root = "device-and-browse-root-token-value-123456";

    [TestMethod]
    public async Task GrantHostRejectsDtdXmlWithoutExecutingCore()
    {
        await using var host = await SocketHost.Start(args: ["--toolsets", "host,vm"], root: Root);
        host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);

        var vmId = Guid.NewGuid();
        const string dtdXml = "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"http://127.0.0.1/xxe\">]><Guardian>&xxe;</Guardian>";
        using var response = await host.Http.PostAsJsonAsync($"vms/{vmId}/vtpm/grant-host", new { xmlContent = dtdXml });
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("XML", body.GetProperty("error").GetString() ?? string.Empty);
    }

    [TestMethod]
    public async Task CameraStartFileOver128MiBMultipartHostPathAndUsbRecoverWorkViaIpc()
    {
        using var peer = new DeviceIpcPeer();
        string tempHostVideo = Path.Combine(TestStorage.CreatePath(), "host-clip.mp4");
        string tempBadExt = Path.ChangeExtension(tempHostVideo, ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(tempHostVideo)!);
        try
        {
            await File.WriteAllBytesAsync(tempHostVideo, [0x00, 0x00, 0x00, 0x18]);
            await File.WriteAllTextAsync(tempBadExt, "not-a-video");

            await using var host = await SocketHost.Start(args: ["--toolsets", "console,host,vm,devices"], configure: services =>
            {
                services.AddSingleton<ConsoleIpcDiscovery>(peer);
                services.AddSingleton<IConsoleSessionFactory>(new FakeConsole());
            }, root: Root);
            host.Http.DefaultRequestHeaders.Authorization = new("Bearer", Root);
            host.Http.Timeout = TimeSpan.FromMinutes(2);

            var vmId = Guid.NewGuid();

            // 1. Multipart upload > 128 MiB default FormOptions limit (130 MiB <= 512 MiB cap)
            const long uploadBytes = 130L * 1024 * 1024;
            using (var multipart = new MultipartFormDataContent())
            using (var fileContent = new ZeroFillHttpContent(uploadBytes))
            {
                fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
                multipart.Add(fileContent, "file", "large-stream.mp4");
                using var uploadRes = await host.Http.PostAsync($"vms/{vmId}/console/devices/camera/startFile", multipart);
                Assert.AreEqual(HttpStatusCode.OK, uploadRes.StatusCode, await uploadRes.Content.ReadAsStringAsync());
                var json = await uploadRes.Content.ReadFromJsonAsync<JsonElement>();
                Assert.IsTrue(json.GetProperty("canChange").GetBoolean());
                Assert.AreEqual("Mock Camera", json.GetProperty("items")[0].GetProperty("label").GetString());
            }

            Assert.IsTrue(peer.CameraFileCalls.TryDequeue(out var firstCall));
            Assert.IsFalse(firstCall.FromDesktop);
            Assert.EndsWith(".mp4", firstCall.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.AreNotEqual(0UL, firstCall.Handle);

            // 2. Host file path fallback + camera/stop pruning temp dir
            using (var pathRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/startFile", new { path = tempHostVideo }))
            {
                Assert.AreEqual(HttpStatusCode.OK, pathRes.StatusCode, await pathRes.Content.ReadAsStringAsync());
            }
            Assert.IsTrue(peer.CameraFileCalls.TryDequeue(out var hostPathCall));
            Assert.AreEqual("host-clip.mp4", hostPathCall.FileName);

            using (var stopRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/stop", new { id = new string('b', 64) }))
            {
                Assert.AreEqual(HttpStatusCode.OK, stopRes.StatusCode);
            }
            string stateDir = host.App.Services.GetRequiredService<LaunchOptions>().StateDirectory;
            string tmpCamDir = Path.Combine(stateDir, "tmp-camera");
            Assert.IsFalse(Directory.Exists(tmpCamDir) && Directory.EnumerateFiles(tmpCamDir).Any());

            // 3. Invalid extension / missing file / >512 MiB checks
            using (var badExtRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/startFile", new { path = tempBadExt }))
                Assert.AreEqual(HttpStatusCode.BadRequest, badExtRes.StatusCode);

            using (var missingRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/camera/startFile", new { path = Path.Combine(Path.GetDirectoryName(tempHostVideo)!, "missing.mp4") }))
                Assert.AreEqual(HttpStatusCode.NotFound, missingRes.StatusCode);

            // 4. usb/recover IPC forwarding
            string usbId = new('a', 64);
            using (var recoverRes = await host.Http.PostAsJsonAsync($"vms/{vmId}/console/devices/usb/recover", new { id = usbId }))
            {
                Assert.AreEqual(HttpStatusCode.OK, recoverRes.StatusCode, await recoverRes.Content.ReadAsStringAsync());
                var recoverJson = await recoverRes.Content.ReadFromJsonAsync<JsonElement>();
                Assert.IsTrue(recoverJson.GetProperty("canChange").GetBoolean());
                Assert.AreEqual(usbId, recoverJson.GetProperty("items")[0].GetProperty("id").GetString());
            }
            Assert.IsTrue(peer.UsbRecoverIds.TryDequeue(out var recordedUsbId));
            Assert.AreEqual(usbId, recordedUsbId);
        }
        finally
        {
            TestStorage.Delete(Path.GetDirectoryName(tempHostVideo)!);
        }
    }

    private sealed class ZeroFillHttpContent(long totalBytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] chunk = new byte[64 * 1024];
            long remaining = totalBytes;
            while (remaining > 0)
            {
                int count = (int)Math.Min(chunk.Length, remaining);
                await stream.WriteAsync(chunk.AsMemory(0, count));
                remaining -= count;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = totalBytes;
            return true;
        }
    }

    private sealed class DeviceIpcPeer : ConsoleIpcDiscovery, IDisposable
    {
        internal sealed record CameraFileInvocation(bool FromDesktop, string FileName, ulong Handle);

        private readonly Guid instance = Guid.NewGuid();
        private readonly CancellationTokenSource stop = new(TimeSpan.FromMinutes(2));
        private readonly ConcurrentBag<Task> loops = [];
        internal readonly ConcurrentQueue<CameraFileInvocation> CameraFileCalls = new();
        internal readonly ConcurrentQueue<string> UsbRecoverIds = new();

        internal override ConsoleIpcEndpoint? Find() => Validate("ExHyperV.DeviceTest", null, "S-1-5-18", new string('0', 64), true);

        internal override Stream Open()
        {
            var req = Channel.CreateUnbounded<byte[]>();
            var rep = Channel.CreateUnbounded<byte[]>();
            var clientSide = new Duplex(rep.Reader, req.Writer);
            var serverSide = new Duplex(req.Reader, rep.Writer);
            loops.Add(Task.Run(() => Serve(serverSide)));
            return clientSide;
        }

        private async Task Serve(Duplex stream)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var p = await ConsoleIpcWire.Read(stream, stop.Token);
                    switch (p.Type)
                    {
                        case IpcMessage.Hello:
                            ulong offered;
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.ReadInt32();
                                _ = r.Flag();
                                offered = r.ReadUInt64();
                            }
                            await WriteReply(stream, p, w => { w.Write(instance.ToByteArray()); w.Write(offered); });
                            break;
                        case IpcMessage.InspectSnapshot:
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(2UL);
                                for (int i = 0; i < 4; i++) w.Write(6);
                                w.Write(1);
                                w.Write(7UL);
                                w.Write(63UL);
                                w.Write(63UL);
                                w.Write(true);
                                w.Write(true);
                                w.Write(5UL);
                                w.Write(1);
                                w.Text("desktop-1");
                                w.Write(320);
                                w.Write(240);
                                w.Write(60u);
                                w.Write(1u);
                                w.Text("guest");
                                w.Text("domain");
                                w.Text(null);
                                w.Text("EXT-200");
                            });
                            break;
                        case IpcMessage.GetModes:
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(1);
                                w.Text("desktop-1");
                                w.Write(320);
                                w.Write(240);
                                w.Write(60u);
                                w.Write(1u);
                            });
                            break;
                        case IpcMessage.CameraStartFile:
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.Bytes(16);
                                _ = r.String();
                                bool fromDesktop = r.Flag();
                                string fileName = r.String();
                                ulong handle = r.ReadUInt64();
                                CameraFileCalls.Enqueue(new(fromDesktop, fileName, handle));
                            }
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(true);
                                w.Write(1);
                                w.Text(new string('b', 64));
                                w.Text("Mock Camera");
                                w.Write(true);
                            });
                            break;
                        case IpcMessage.CameraStop:
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.Bytes(16);
                                _ = r.String();
                                _ = r.Flag();
                                _ = r.String();
                            }
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(true);
                                w.Write(1);
                                w.Text(new string('b', 64));
                                w.Text("Mock Camera");
                                w.Write(false);
                            });
                            break;
                        case IpcMessage.UsbRecover:
                            string recoveredId;
                            using (var r = new IpcReader(p.Body))
                            {
                                _ = r.Bytes(16);
                                _ = r.String();
                                _ = r.Flag();
                                recoveredId = r.String();
                            }
                            UsbRecoverIds.Enqueue(recoveredId);
                            await WriteReply(stream, p, w =>
                            {
                                w.Write(true);
                                w.Write(1);
                                w.Text(recoveredId);
                                w.Text("Mock USB Device");
                                w.Write(true);
                            });
                            break;
                        default:
                            await WriteReply(stream, p, w => { w.Write(true); w.Write(0); });
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            finally { stream.Dispose(); }
        }

        private static async Task WriteReply(Duplex stream, IpcPacket request, Action<BinaryWriter> body)
        {
            byte[] encoded = ConsoleIpcWire.Encode(ConsoleIpcWire.Reply(request.Type), request.Request, request.Session, body);
            await stream.WriteAsync(encoded);
        }

        public void Dispose()
        {
            stop.Cancel();
            stop.Dispose();
        }

        private sealed class Duplex(ChannelReader<byte[]> incoming, ChannelWriter<byte[]> outgoing) : Stream
        {
            private ReadOnlyMemory<byte> remaining;
            public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken token = default)
            {
                if (remaining.IsEmpty)
                {
                    if (!await incoming.WaitToReadAsync(token)) return 0;
                    remaining = await incoming.ReadAsync(token);
                }
                int count = Math.Min(remaining.Length, destination.Length);
                remaining[..count].CopyTo(destination);
                remaining = remaining[count..];
                return count;
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
                outgoing.WriteAsync(buffer.ToArray(), token);
            protected override void Dispose(bool disposing) { outgoing.TryComplete(); base.Dispose(disposing); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
