using System.ComponentModel;
using System.Reflection;
using ExHyperV.Mcp.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class ToolRegistryTests
{
    [TestMethod]
    public void ToolsetAndReadOnlyPoliciesFilterConsoleAndVmToolsCorrectly()
    {
        var consoleOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--toolsets", "console"]));
        string[] expectedConsole =
        [
            "console_audio_capture", "console_audio_send", "console_batch", "console_capture_scroll",
            "console_click_text", "console_clipboard_get", "console_clipboard_set", "console_connect",
            "console_disconnect", "console_key", "console_mouse", "console_ocr", "console_reconnect",
            "console_resize", "console_rollback", "console_screenshot", "console_serial_connect",
            "console_serial_disconnect", "console_serial_read", "console_serial_send", "console_serial_wait",
            "console_sessions", "console_trace", "console_type", "console_wait"
        ];
        foreach (string name in expectedConsole)
            Assert.IsTrue(consoleOnly.Any(tool => tool.ProtocolTool.Name == name), name);
        Assert.IsFalse(consoleOnly.Any(tool => tool.ProtocolTool.Name is "vm_power" or "host_gpus" or "vm_iso_mount_files" or "vm_kvp_read" or "vm_checkpoint_create"));

        var readOnlyConsole = ToolRegistry.Create(McpLaunchOptions.Parse(["--read-only", "--toolsets", "console"]));
        foreach (string allowed in new[] { "console_sessions", "console_trace", "console_screenshot", "console_ocr", "console_wait", "console_clipboard_get", "console_audio_capture", "console_serial_read", "console_serial_wait" })
            Assert.IsTrue(readOnlyConsole.Any(tool => tool.ProtocolTool.Name == allowed), allowed);
        foreach (string blocked in new[] { "console_connect", "console_disconnect", "console_reconnect", "console_rollback", "console_batch", "console_capture_scroll", "console_click_text", "console_resize", "console_mouse", "console_key", "console_type", "console_clipboard_set", "console_audio_send", "console_serial_connect", "console_serial_disconnect", "console_serial_send" })
            Assert.IsFalse(readOnlyConsole.Any(tool => tool.ProtocolTool.Name == blocked), blocked);

        var vmOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--toolsets", "vm"]));
        foreach (string name in new[] { "vm_iso_mount_files", "vm_iso_list", "vm_iso_eject_files", "vm_checkpoint_list", "vm_checkpoint_create", "vm_checkpoint_apply", "vm_checkpoint_delete", "vm_kvp_read", "vm_kvp_set", "vm_kvp_remove" })
            Assert.IsTrue(vmOnly.Any(tool => tool.ProtocolTool.Name == name), name);

        var readOnlyVm = ToolRegistry.Create(McpLaunchOptions.Parse(["--read-only", "--toolsets", "vm"]));
        foreach (string allowed in new[] { "vm_iso_list", "vm_checkpoint_list", "vm_kvp_read" })
            Assert.IsTrue(readOnlyVm.Any(tool => tool.ProtocolTool.Name == allowed), allowed);
        foreach (string blocked in new[] { "vm_iso_mount_files", "vm_iso_eject_files", "vm_checkpoint_create", "vm_checkpoint_apply", "vm_checkpoint_delete", "vm_kvp_set", "vm_kvp_remove" })
            Assert.IsFalse(readOnlyVm.Any(tool => tool.ProtocolTool.Name == blocked), blocked);
    }

    [TestMethod]
    public void ProfilesAndInteractiveJournalBypassBehaveCorrectly()
    {
        var cuProfile = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "computer-use"]));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "console_connect"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "console_rollback"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_query"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_query_fields"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_checkpoint_create"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_kvp_read"));
        Assert.IsFalse(cuProfile.Any(t => t.ProtocolTool.Name is "core_api_call" or "gpu_deployment_create" or "host_usb_devices"));

        var vmOpsProfile = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "vm-ops"]));
        Assert.IsTrue(vmOpsProfile.Any(t => t.ProtocolTool.Name == "vm_query"));
        Assert.IsTrue(vmOpsProfile.Any(t => t.ProtocolTool.Name == "host_gpus"));
        Assert.IsFalse(vmOpsProfile.Any(t => t.ProtocolTool.Name.StartsWith("console_", StringComparison.Ordinal)));

        Assert.IsTrue(ToolRegistry.IsInteractiveIo("console_mouse"));
        Assert.IsFalse(ToolRegistry.IsInteractiveIo("vm_power"));

        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse([]));
        var mouseTool = allTools.Single(t => t.ProtocolTool.Name == "console_mouse");
        Assert.IsFalse(mouseTool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));
        var powerTool = allTools.Single(t => t.ProtocolTool.Name == "vm_power");
        Assert.IsTrue(powerTool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));

        // Lite profile exposes only 11 core Computer-Use tools with pruned schemas and zero requestKey noise.
        var liteLaunch = McpLaunchOptions.Parse(["--profile", "lite"]);
        Assert.IsTrue(liteLaunch.IsLite);
        var liteTools = ToolRegistry.Create(liteLaunch);
        string[] expectedLite =
        [
            "console_click_text", "console_connect", "console_disconnect", "console_key",
            "console_mouse", "console_rollback", "console_screenshot", "console_type",
            "console_wait", "vm_power", "vm_query"
        ];
        CollectionAssert.AreEqual(expectedLite, liteTools.Select(t => t.ProtocolTool.Name).ToArray());

        var litePower = liteTools.Single(t => t.ProtocolTool.Name == "vm_power");
        Assert.IsFalse(litePower.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _), "lite 档位不应注入 requestKey。");

        var liteTypeProps = liteTools.Single(t => t.ProtocolTool.Name == "console_type").ProtocolTool.InputSchema.GetProperty("properties");
        CollectionAssert.AreEquivalent(
            new[] { "sessionId", "text", "submitEnter", "x", "y", "markId" },
            liteTypeProps.EnumerateObject().Select(p => p.Name).ToArray());

        int fullInputSchemaBytes = allTools.Sum(t => t.ProtocolTool.InputSchema.GetRawText().Length + (t.ProtocolTool.Description?.Length ?? 0));
        int liteInputSchemaBytes = liteTools.Sum(t => t.ProtocolTool.InputSchema.GetRawText().Length + (t.ProtocolTool.Description?.Length ?? 0));
        Assert.IsTrue(liteInputSchemaBytes < fullInputSchemaBytes / 5, $"lite 档位 Schema 体积 ({liteInputSchemaBytes}) 应显著小于完整档位 ({fullInputSchemaBytes})。");

        var liteMouseProps = liteTools.Single(t => t.ProtocolTool.Name == "console_mouse").ProtocolTool.InputSchema.GetProperty("properties");
        var actionEnum = liteMouseProps.GetProperty("action").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(actionEnum, "click");
        CollectionAssert.Contains(actionEnum, "wheel");
        var btnEnum = liteMouseProps.GetProperty("button").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.DoesNotContain(btnEnum, "None");
        Assert.IsFalse(liteMouseProps.GetProperty("sessionId").GetProperty("description").GetString()!.Contains("gpu_deployment_create", StringComparison.Ordinal));

        var batchStepProps = allTools.Single(t => t.ProtocolTool.Name == "console_batch").ProtocolTool.InputSchema
            .GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties");
        var batchOpEnum = batchStepProps.GetProperty("op").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(batchOpEnum, "click_text");
        var batchBtnEnum = batchStepProps.GetProperty("button").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.DoesNotContain(batchBtnEnum, "None");

        var liteVmQueryProps = liteTools.Single(t => t.ProtocolTool.Name == "vm_query").ProtocolTool.InputSchema.GetProperty("properties");
        CollectionAssert.AreEquivalent(new[] { "names", "vmIds" }, liteVmQueryProps.EnumerateObject().Select(p => p.Name).ToArray());

        var apiListProps = allTools.Single(t => t.ProtocolTool.Name == "core_api_list").ProtocolTool.InputSchema.GetProperty("properties");
        var kindEnum = apiListProps.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        var groupEnum = apiListProps.GetProperty("group").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(kindEnum, "Method");
        CollectionAssert.Contains(groupEnum, "host");
    }

    [TestMethod]
    public async Task LiteProfileRuntimeStripsHiddenParametersBeforeInvokingTool()
    {
        var liteTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "lite"]));
        var liteWait = liteTools.Single(t => t.ProtocolTool.Name == "console_wait");

        var objects = new ExHyperV.Mcp.Api.ApiObjects();
        var fake = new ExHyperV.Mcp.Tests.Fakes.FakeConsoleConnection(ExHyperV.Services.ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(800, 600, 1); }
        };
        var sessions = new ExHyperV.Mcp.Console.ConsoleSessions(objects, (_, _) => fake);
        var suite = new ExHyperV.Mcp.Tests.Fakes.ConsoleToolSuite(sessions, launch: McpLaunchOptions.Parse(["--profile", "lite"]));

        var session = await sessions.ConnectAsync(new ExHyperV.Services.ConsoleConnectionOptions { VmId = Guid.NewGuid() }, ExHyperV.Services.ConsoleService.RdpBasicBackendId, 1000, CancellationToken.None);
        var services = new ServiceCollection()
            .AddSingleton(sessions)
            .AddSingleton(suite.Vision)
            .BuildServiceProvider();

        // Pass hidden non-lite parameter settleMs=-999 alongside allowed timeoutMs=250 & untilIdle=true:
        // without runtime filtering settleMs=-999 would fail Geom_SettleRange, with runtime filtering it is stripped!
        var args = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["sessionId"] = System.Text.Json.JsonSerializer.SerializeToElement(session.SessionId),
            ["timeoutMs"] = System.Text.Json.JsonSerializer.SerializeToElement(250),
            ["untilIdle"] = System.Text.Json.JsonSerializer.SerializeToElement(true),
            ["settleMs"] = System.Text.Json.JsonSerializer.SerializeToElement(-999)
        };
        var (s1, s2) = ExHyperV.Mcp.Tests.Fakes.LoopbackDuplexStream.CreatePair();
        await using var server = ModelContextProtocol.Server.McpServer.Create(
            new ModelContextProtocol.Server.StreamServerTransport(s1, s1),
            new ModelContextProtocol.Server.McpServerOptions(),
            loggerFactory: null,
            serviceProvider: services);
        var callParams = new ModelContextProtocol.Protocol.CallToolRequestParams { Name = "console_wait", Arguments = args };
        var ctx = new ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams>(
            server,
            new ModelContextProtocol.Protocol.JsonRpcRequest { Method = "tools/call" },
            callParams)
        {
            Services = services
        };
        var reply = await liteWait.InvokeAsync(ctx, CancellationToken.None);
        Assert.IsFalse(reply.IsError == true);
        Assert.IsFalse(ctx.Params!.Arguments!.ContainsKey("settleMs"));

        await sessions.DisconnectAsync(session.SessionId);
        await s1.DisposeAsync();
        await s2.DisposeAsync();
    }

    [TestMethod]
    public async Task VmQueryNameFilterLiteAutoSessionBindAndGuidErrorTranslationWork()
    {
        static ExHyperV.Services.VmQueryValue MakeCell<T>(T value) =>
            (ExHyperV.Services.VmQueryValue)Activator.CreateInstance(
                typeof(ExHyperV.Services.VmQueryValue<T>),
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [ExHyperV.Services.VmQueryValueState.Available, value, DateTimeOffset.UtcNow, null],
                null)!;

        static ExHyperV.Services.VmQueryRow MakeRow(string key, string name, ExHyperV.Models.VmState state, int gen)
        {
            var ctor = typeof(ExHyperV.Services.VmQueryRow).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [typeof(string), typeof(IDictionary<string, ExHyperV.Services.VmQueryValue>), typeof(IDictionary<ExHyperV.Services.VmQueryCollection, ExHyperV.Services.VmQueryCollectionResult>)],
                null)!;
            var values = new Dictionary<string, ExHyperV.Services.VmQueryValue>(StringComparer.Ordinal)
            {
                ["Identity.Name"] = MakeCell(name),
                ["Identity.State"] = MakeCell(state),
                ["Identity.Generation"] = MakeCell(gen)
            };
            return (ExHyperV.Services.VmQueryRow)ctor.Invoke([key, values, null]);
        }

        Guid vm1 = Guid.NewGuid();
        Guid vm2 = Guid.NewGuid();
        var rows = new[]
        {
            MakeRow(vm1.ToString("D"), "MOBAN11", ExHyperV.Models.VmState.PoweredOff, 2),
            MakeRow(vm2.ToString("D"), "ExHV-Bench-Win11", ExHyperV.Models.VmState.Running, 2)
        };
        var filtered = ExHyperV.Mcp.Tools.VmTools.FilterRowsByName(rows, ["*Bench*"]);
        Assert.AreEqual(1, filtered.Count);
        Assert.AreEqual(vm2.ToString("D"), filtered[0].Key);

        var liteJson = System.Text.Json.JsonSerializer.SerializeToElement(ExHyperV.Mcp.Tools.VmTools.ProjectLiteResult(filtered));
        Assert.AreEqual(1, liteJson.GetProperty("total").GetInt32());
        Assert.AreEqual("ExHV-Bench-Win11", liteJson.GetProperty("vms")[0].GetProperty("name").GetString());

        // Single active console session auto-binds omitted sessionId in lite profile.
        var objects = new ExHyperV.Mcp.Api.ApiObjects();
        var fake = new ExHyperV.Mcp.Tests.Fakes.FakeConsoleConnection(ExHyperV.Services.ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(800, 600, 1); }
        };
        var sessions = new ExHyperV.Mcp.Console.ConsoleSessions(objects, (_, _) => fake);
        var suite = new ExHyperV.Mcp.Tests.Fakes.ConsoleToolSuite(sessions);
        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ExHyperV.Services.ConsoleService.RdpBasicBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var bound = ToolRegistry.PrepareConsoleSessionArguments(null, sessions, isLite: true);
        Assert.IsNotNull(bound);
        Assert.AreEqual(sessionId, bound["sessionId"].GetGuid());

        Assert.Throws<ArgumentException>(() => ToolRegistry.PrepareConsoleSessionArguments(null, sessions, isLite: false));
        await suite.Session.Disconnect(sessionId);
        Assert.Throws<ArgumentException>(() => ToolRegistry.PrepareConsoleSessionArguments(null, sessions, isLite: true));

        var guidEx = new System.Text.Json.JsonException("The JSON value could not be converted to System.Guid[].", "$.vmIds[0]", null, null);
        var friendly = ToolRegistry.TryBuildFriendlyBindingException(guidEx);
        Assert.IsNotNull(friendly);
        Assert.Contains("vmIds", friendly.Message);
    }

    [TestMethod]
    public void AllRegisteredToolSchemasAndPromptsContainZeroForbiddenPunctuation()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse([]));
        foreach (var tool in allTools)
        {
            string desc = tool.ProtocolTool.Description ?? string.Empty;
            string input = tool.ProtocolTool.InputSchema.GetRawText();
            Assert.IsFalse(desc.Contains('；') || desc.Contains('·'), $"工具 {tool.ProtocolTool.Name} 描述包含禁用标点：{desc}");
            Assert.IsFalse(input.Contains('；') || input.Contains('·'), $"工具 {tool.ProtocolTool.Name} 参数 Schema 包含禁用标点。");
        }

        foreach (var method in typeof(McpPrompts).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            string? desc = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
            if (desc is not null)
                Assert.IsFalse(desc.Contains('；') || desc.Contains('·'), $"Prompt {method.Name} 描述包含禁用标点：{desc}");
        }

        var batchTool = allTools.Single(t => t.ProtocolTool.Name == "console_batch");
        var opEnum = batchTool.ProtocolTool.InputSchema.GetProperty("properties")
            .GetProperty("steps").GetProperty("items").GetProperty("properties").GetProperty("op").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.IsTrue(opEnum.Contains("screenshot", StringComparer.Ordinal), "console_batch op enum must include screenshot.");
    }

    private static readonly HashSet<string> IndependentReadOnlyCleanupWhitelist = new(StringComparer.Ordinal)
    {
        "core_operation_release",
        "core_object_release",
        "core_operation_cancel",
        "server_task_release"
    };

    [TestMethod]
    public void ReadOnlyMatrixGateExcludesAllMutationsExceptIndependentCleanupWhitelist()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse([]));
        var readOnlyTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--read-only"]));
        var readOnlyNames = readOnlyTools.Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);

        foreach (string blocked in new[] { "vm_iso_eject_files", "console_disconnect", "console_serial_disconnect" })
            Assert.IsFalse(readOnlyNames.Contains(blocked), $"--read-only must block {blocked}.");

        foreach (var tool in readOnlyTools)
        {
            string name = tool.ProtocolTool.Name;
            bool isReadOnly = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
            Assert.IsTrue(isReadOnly || IndependentReadOnlyCleanupWhitelist.Contains(name),
                $"--read-only exposed non-read-only tool outside minimal cleanup whitelist: {name}");
        }

        foreach (var tool in allTools)
        {
            string name = tool.ProtocolTool.Name;
            bool isReadOnly = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
            if (!isReadOnly && !IndependentReadOnlyCleanupWhitelist.Contains(name))
                Assert.IsFalse(readOnlyNames.Contains(name), $"Non-read-only tool {name} leaked into --read-only.");
        }
    }

    [TestMethod]
    public void DomainToolsetsWithoutReadOnlyNeverExposeCoreWriteTools()
    {
        string[] forbiddenCoreTools = ["core_api_call", "core_api_set", "core_event_subscribe", "core_callback_reply"];
        foreach (string toolset in new[] { "host", "vm", "console", "devices" })
        {
            var tools = ToolRegistry.Create(McpLaunchOptions.Parse(["--toolsets", toolset]));
            var names = tools.Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string forbidden in forbiddenCoreTools)
                Assert.IsFalse(names.Contains(forbidden), $"--toolsets {toolset} must never expose {forbidden}.");
            Assert.IsFalse(names.Any(n => n.StartsWith("core_", StringComparison.Ordinal)),
                $"--toolsets {toolset} must not implicitly include core_* tools.");
        }
    }

    [TestMethod]
    public void ToolAnnotationsOutputSchemaAndListSizeBudgetAreEnforced()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse([]));
        var byName = allTools.ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal);

        Assert.AreEqual(true, byName["vm_kvp_remove"].ProtocolTool.Annotations?.DestructiveHint);
        Assert.AreEqual(true, byName["gpu_deployment_linux_bundle"].ProtocolTool.Annotations?.OpenWorldHint);
        Assert.AreEqual(false, byName["console_connect"].ProtocolTool.Annotations?.DestructiveHint);

        foreach (var tool in allTools)
        {
            string name = tool.ProtocolTool.Name;
            Assert.IsNull(tool.ProtocolTool.Annotations?.Title, $"{name}.Annotations.Title must be null to avoid duplicate title metadata.");
            Assert.IsTrue(tool.ProtocolTool.OutputSchema.HasValue, $"{name} missing OutputSchema.");
            var schema = tool.ProtocolTool.OutputSchema.Value;
            Assert.AreEqual("object", schema.GetProperty("type").GetString(), name);
            var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
            CollectionAssert.AreEquivalent(new[] { "success", "data", "error" }, required, name);
            var props = schema.GetProperty("properties");
            Assert.IsTrue(props.TryGetProperty("success", out _), name);
            Assert.IsTrue(props.TryGetProperty("data", out _), name);
            Assert.IsTrue(props.TryGetProperty("error", out _), name);
        }

        int fullToolsBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(allTools.Select(t => t.ProtocolTool)).Length;
        var liteTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "lite"]));
        int liteToolsBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(liteTools.Select(t => t.ProtocolTool)).Length;
        Assert.IsTrue(fullToolsBytes < 220_000, $"Full tools/list payload exceeded budget: {fullToolsBytes} bytes.");
        Assert.IsTrue(liteToolsBytes < 28_000, $"Lite tools/list payload exceeded budget: {liteToolsBytes} bytes.");
    }
}
