using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Api;

[TestClass]
public sealed class ErrorPresentationTests
{
    private const string TriggerBatteryWmiError =
        "\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d: %%2147749889 (0x80041001)\n" +
        "\u3002(\u865a\u62df\u673a ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)\n" +
        "\u5f53\u865a\u62df\u673a\u6b63\u5728\u8fd0\u884c\u65f6\uff0c\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d\u3002(\u865a\u62df\u673a ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)";

    [TestMethod]
    public void ToolReply_FromAlwaysCleansRawWmiErrorViaPresenter()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var failure = ApiResponse.Fail(TriggerBatteryWmiError, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
                .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);

            var reply = ToolReply.From(failure);
            Assert.IsTrue(reply.IsError == true);
            var normalized = ToolReply.Normalize(reply);
            var errorObj = normalized.StructuredContent!.Value.GetProperty("error");

            Assert.AreEqual("OperationFailed", errorObj.GetProperty("kind").GetString());
            Assert.AreEqual("MethodFailed", errorObj.GetProperty("diagnosticCode").GetString());
            Assert.AreEqual("\u5f53\u865a\u62df\u673a\u6b63\u5728\u8fd0\u884c\u65f6\uff0c\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d\u3002", errorObj.GetProperty("message").GetString());
            string detail = errorObj.GetProperty("detail").GetString() ?? string.Empty;
            Assert.IsFalse(detail.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("\n\u3002", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("3B92533F-BB6A-42A1-ABB2-52ED18FD7974", StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(System.Text.Json.JsonValueKind.Null, normalized.StructuredContent!.Value.GetProperty("data").ValueKind);
            string text = ((ModelContextProtocol.Protocol.TextContentBlock)normalized.Content[0]).Text;
            Assert.IsFalse(text.Contains("\\u", StringComparison.Ordinal), $"JSON text should keep UTF-8 Chinese unescaped: {text}");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public void ToolReply_FromUnwrapsSuccessApiResponseWithoutDoubleNesting()
    {
        var normalized = ToolReply.Normalize(ToolReply.From(ApiResponse<object>.Ok(new { hostName = "测试主机" })));
        Assert.IsTrue(normalized.StructuredContent!.Value.GetProperty("success").GetBoolean());
        var data = normalized.StructuredContent.Value.GetProperty("data");
        Assert.AreEqual("测试主机", data.GetProperty("hostName").GetString());
        Assert.IsFalse(data.TryGetProperty("data", out _));
        Assert.IsFalse(data.TryGetProperty("success", out _));
        string text = ((ModelContextProtocol.Protocol.TextContentBlock)normalized.Content[0]).Text;
        Assert.Contains("测试主机", text);
        Assert.IsFalse(text.Contains("\\u", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ApiExceptionDetails_CaptureUsesCoreErrorPresenter()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var ex = new InvalidOperationException(TriggerBatteryWmiError);
            var captured = ApiExceptionDetails.Capture(ex);

            string msg = captured["message"] as string ?? string.Empty;
            string detail = captured["detail"] as string ?? string.Empty;
            Assert.IsFalse(msg.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("3B92533F-BB6A-42A1-ABB2-52ED18FD7974", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public async Task ToolReply_PreservesPolicyUnauthorizedMessagesWithoutOverwritingWithAdminMessage()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            string adminMsg = L.Get("Reply_RequireAdmin");
            string[] policyMessages =
            [
                L.Get("Api_NotReadOnly"),
                L.Get("Scope_VmNotAllowed"),
                L.Format("Iso_PathNotAllowed", @"C:\outside\evil.iso"),
                L.Get("Policy_ReadOnlyBlocked")
            ];

            foreach (string expected in policyMessages)
            {
                var reply = ToolReply.Normalize(await ToolReply.Run(() => throw new UnauthorizedAccessException(expected)));
                Assert.IsTrue(reply.IsError == true);
                var err = reply.StructuredContent!.Value.GetProperty("error");
                Assert.AreEqual("AccessDenied", err.GetProperty("kind").GetString());
                Assert.AreEqual(expected, err.GetProperty("message").GetString());
                Assert.AreNotEqual(adminMsg, err.GetProperty("message").GetString());
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public async Task ToolReply_EnvelopesNeverLeakMcpErrorOnlyNeverNestSuccessAndKeepChineseUnescaped()
    {
        var previous = CultureInfo.CurrentUICulture;
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var cjkUnicodeEscape = new Regex(@"\\u[4-9a-fA-F][0-9a-fA-F]{3}", RegexOptions.CultureInvariant);

            static void AssertNoMcpErrorOnlyRecursive(JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in element.EnumerateObject())
                    {
                        Assert.AreNotEqual("$mcpErrorOnly", prop.Name, "Response JSON must never leak $mcpErrorOnly.");
                        AssertNoMcpErrorOnlyRecursive(prop.Value);
                    }
                }
                else if (element.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in element.EnumerateArray())
                        AssertNoMcpErrorOnlyRecursive(item);
                }
            }

            void AssertCleanEnvelope(CallToolResult raw, bool expectSuccess, bool forbidDataSuccess = true)
            {
                var normalized = ToolReply.Normalize(raw);
                Assert.AreEqual(expectSuccess, normalized.StructuredContent!.Value.GetProperty("success").GetBoolean());
                AssertNoMcpErrorOnlyRecursive(normalized.StructuredContent.Value);
                if (forbidDataSuccess && normalized.StructuredContent.Value.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    Assert.IsFalse(data.TryGetProperty("success", out _), $"Response data must not contain nested 'success': {data.GetRawText()}");
                string text = ((TextContentBlock)normalized.Content[0]).Text;
                Assert.IsFalse(text.Contains("$mcpErrorOnly", StringComparison.Ordinal));
                Assert.IsFalse(cjkUnicodeEscape.IsMatch(text), $"Chinese JSON text must not escape CJK characters: {text}");
            }

            // Failure & success baseline
            AssertCleanEnvelope(ToolReply.Error("中文错误信息", ApiErrorKind.InvalidArgument), expectSuccess: false);
            AssertCleanEnvelope(ToolReply.Result(new { label = "中文载荷" }), expectSuccess: true);

            // server_info & vm_query_fields
            using var journal = new InvocationJournal(Path.Combine(tempRoot, "req"));
            using var tasks = new PersistentTaskStore(Path.Combine(tempRoot, "tasks"));
            var serverTools = new ServerAndHostTools(McpLaunchOptions.Parse([]), journal, tasks);
            AssertCleanEnvelope(serverTools.Info(), expectSuccess: true);
            AssertCleanEnvelope(VmTools.QueryFields(limit: 5), expectSuccess: true);

            // vm_checkpoint_*
            Guid vmId = Guid.NewGuid();
            var cpNodes = new List<CheckpointNode>
            {
                new() { Id = CheckpointNode.OriginId, Name = "Origin", NodeType = CheckpointNodeType.Origin }
            };
            var cpCoordinator = new VmCheckpointCoordinator(
                _ => Task.FromResult(ApiResponse<bool>.Ok(true)),
                _ => Task.FromResult(ApiResponse<List<CheckpointNode>>.Ok(cpNodes.ToList())),
                _ =>
                {
                    cpNodes.Add(new CheckpointNode { Id = "cp-1", Name = "Snap", NodeType = CheckpointNodeType.Snapshot, CreatedDate = DateTime.Now });
                    return Task.FromResult(ApiResponse.Ok());
                },
                (_, node, newName) => { node.Name = newName; return Task.FromResult(ApiResponse.Ok()); },
                (_, _, _) => Task.FromResult(ApiResponse.Ok()),
                (_, node) => { cpNodes.RemoveAll(n => n.Id == node.Id); return Task.FromResult(ApiResponse.Ok()); });
            var cpTools = new VmCheckpointTools(cpCoordinator, static () => { });
            AssertCleanEnvelope(await cpTools.List(vmId), expectSuccess: true);
            AssertCleanEnvelope(await cpTools.Create(vmId, "测试检查点"), expectSuccess: true);
            AssertCleanEnvelope(await cpTools.Apply(vmId, "cp-1"), expectSuccess: true);
            AssertCleanEnvelope(await cpTools.Delete(vmId, "cp-1"), expectSuccess: true);

            // vm_kvp_*
            var kvpTools = new VmKvpTools(new FakeKvpBridge(vmId, [], [], []), static () => { });
            AssertCleanEnvelope(await kvpTools.Set(vmId, new() { ["k"] = "中文值" }), expectSuccess: true);
            AssertCleanEnvelope(await kvpTools.Read(vmId), expectSuccess: true);
            AssertCleanEnvelope(await kvpTools.Remove(vmId, ["k"]), expectSuccess: true);

            // vm_iso_eject_files
            string srcFile = Path.Combine(tempRoot, "a.txt");
            File.WriteAllText(srcFile, "hi");
            var drives = new List<VmStorageAttachment>
            {
                new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }
            };
            var deliveries = new TempIsoDeliveries(
                new ApiObjects(),
                Path.Combine(tempRoot, "isos"),
                (_, isoPath, _) => File.WriteAllBytes(isoPath, [1, 2, 3]),
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(drives.ToList())),
                (_, drive, p) => { drive.PathOrDiskNumber = p; drive.DiskType = string.IsNullOrEmpty(p) ? "Empty" : "Virtual"; return Task.FromResult(ApiResponse.Ok()); },
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)));
            var isoTools = new VmIsoTools(deliveries, static () => { });
            var mounted = ToolReply.Normalize(await isoTools.MountFiles(vmId, [srcFile]));
            Guid deliveryId = mounted.StructuredContent!.Value.GetProperty("data").GetProperty("deliveryId").GetGuid();
            AssertCleanEnvelope(await isoTools.EjectFiles(deliveryId), expectSuccess: true);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
            TestStorage.Delete(tempRoot);
        }
    }

    [TestMethod]
    public async Task HttpAccess_401And403KeepChineseUnescaped()
    {
        string? prevToken = Environment.GetEnvironmentVariable("EXHYPERV_MCP_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", "ExHV_Utf8Test_2026_9f8e7d6c5b4a3210");
            var options = McpLaunchOptions.Parse(["--transport", "http", "--url", "http://127.0.0.1:5188"]);
            HttpAccess.ResetRateLimitsForTests();

            static DefaultHttpContext MakeZhContext(string host = "127.0.0.1:5188")
            {
                var ctx = new DefaultHttpContext();
                ctx.Request.Scheme = "http";
                ctx.Request.Host = HostString.FromUriComponent(host);
                ctx.Request.Path = "/mcp";
                ctx.Request.Headers["Accept-Language"] = "zh-CN";
                ctx.Connection.RemoteIpAddress = IPAddress.Loopback;
                ctx.Response.Body = new MemoryStream();
                return ctx;
            }

            var ctx401 = MakeZhContext();
            await HttpAccess.InvokeAsync(ctx401, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status401Unauthorized, ctx401.Response.StatusCode);
            string body401 = Encoding.UTF8.GetString(((MemoryStream)ctx401.Response.Body).ToArray());
            Assert.IsTrue(Regex.IsMatch(body401, @"[\u4E00-\u9FFF]"), body401);
            Assert.IsFalse(body401.Contains("\\u", StringComparison.Ordinal), $"401 body must not escape Chinese: {body401}");

            var ctx403 = MakeZhContext(host: "evil.example:5188");
            await HttpAccess.InvokeAsync(ctx403, _ => Task.CompletedTask, options);
            Assert.AreEqual(StatusCodes.Status403Forbidden, ctx403.Response.StatusCode);
            string body403 = Encoding.UTF8.GetString(((MemoryStream)ctx403.Response.Body).ToArray());
            Assert.IsTrue(Regex.IsMatch(body403, @"[\u4E00-\u9FFF]"), body403);
            Assert.IsFalse(body403.Contains("\\u", StringComparison.Ordinal), $"403 body must not escape Chinese: {body403}");
        }
        finally
        {
            HttpAccess.ResetRateLimitsForTests();
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", prevToken);
        }
    }

    [TestMethod]
    public void ToolReply_NormalizesOutcomeUnknownFromGpuDeploymentSnapshotAndVmDeletionResult()
    {
        var gpuSnap = new GpuDeploymentSnapshot(
            Guid.NewGuid(), 1, GpuDeploymentState.Failed, [], null, [GpuDeploymentAction.Reconcile],
            HasAddedAdapter: false, HasPendingCleanup: false, Error: "GPU assignment timed out")
        {
            OutcomeUnknown = true
        };
        var gpuNormalized = ToolReply.Normalize(ToolReply.Result(gpuSnap, failed: true));
        Assert.IsTrue(gpuNormalized.IsError == true);
        Assert.AreEqual("OutcomeUnknown", gpuNormalized.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());

        var delResult = new VmDeletionResult(
            Success: false,
            RegistrationState: VmRegistrationState.Unknown,
            RecoveryPath: null,
            RetainedPaths: [],
            Error: "Delete status uncertain")
        {
            Failure = new ApiFailure(ApiErrorKind.OutcomeUnknown, -1, ApiErrorSource.Wmi, "Delete status uncertain")
        };
        var delNormalized = ToolReply.Normalize(ToolReply.FromDeletion(delResult));
        Assert.IsTrue(delNormalized.IsError == true);
        Assert.AreEqual("OutcomeUnknown", delNormalized.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
    }
}
