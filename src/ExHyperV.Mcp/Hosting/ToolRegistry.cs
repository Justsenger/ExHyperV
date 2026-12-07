using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Tools.Console;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Hosting;

// The same registered tools serve listing, authorization, execution and contract verification.
public static class ToolRegistry
{
    public static IReadOnlyList<McpServerTool> Create(McpLaunchOptions launch)
    {
        Type[] types =
        [
            typeof(ServerAndHostTools),
            typeof(VmTools),
            typeof(VmIsoTools),
            typeof(VmCheckpointTools),
            typeof(VmKvpTools),
            typeof(GpuTools),
            typeof(ConsoleSessionTools),
            typeof(ConsoleVisionTools),
            typeof(ConsoleInputTools),
            typeof(ConsoleMediaTools),
            typeof(ConsoleSerialTools),
            typeof(ApiTools)
        ];
        return types.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
            .Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null)
            .Select(method => Create(method, launch)).Where(tool => tool != null).Cast<McpServerTool>()
            .OrderBy(tool => tool.ProtocolTool.Name, StringComparer.Ordinal).ToArray();
    }

    private static McpServerTool? Create(MethodInfo method, McpLaunchOptions launch)
    {
        var attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;
        string name = attribute.Name ?? method.Name;
        string group = Group(name);
        if (!launch.Toolsets.Contains(group) || !MatchesProfile(name, group, launch.Profile) || launch.ReadOnly && !attribute.ReadOnly && !IsCleanup(name)) return null;
        var inner = method.IsStatic ? McpServerTool.Create(method, (object?)null) : McpServerTool.Create(method,
            context => context.Services!.GetRequiredService(method.DeclaringType!));
        var protocol = inner.ProtocolTool;
        protocol.Title = L.ToolTitle(name, protocol.Title);
        protocol.Description = launch.IsLite
            ? L.LiteToolDescription(name, protocol.Description)
            : L.ToolDescription(name, protocol.Description);
        protocol.OutputSchema = JsonSerializer.SerializeToElement(OutputSchema(name));

        HashSet<string>? liteAllowed = launch.IsLite ? LiteAllowedParameters(name) : null;
        var input = JsonNode.Parse(protocol.InputSchema.GetRawText())!.AsObject();
        if (liteAllowed is not null && input["required"] is JsonArray requiredArray)
        {
            for (int i = requiredArray.Count - 1; i >= 0; i--)
            {
                string? reqName = requiredArray[i]?.GetValue<string>();
                if (reqName is null || !liteAllowed.Contains(reqName))
                    requiredArray.RemoveAt(i);
            }
        }
        if (input["properties"] is JsonObject properties)
        {
            foreach (var pair in properties.ToArray())
            {
                if (liteAllowed is not null && !liteAllowed.Contains(pair.Key))
                {
                    properties.Remove(pair.Key);
                    continue;
                }

                if (pair.Key == "arguments")
                {
                    properties["arguments"] = new JsonObject
                    {
                        ["type"] = new JsonArray("object", "null"),
                        ["description"] = L.Get("Schema_ArgumentsDesc"),
                        ["default"] = null
                    };
                    continue;
                }

                if (pair.Value is JsonObject propObj)
                {
                    string? fallback = propObj["description"]?.GetValue<string>();
                    string? localized = launch.IsLite
                        ? L.LiteParamDescription(name, pair.Key, fallback)
                        : L.ParamDescription(name, pair.Key, fallback);
                    if (localized is not null)
                        propObj["description"] = localized;

                    if (name == "console_batch" && pair.Key == "steps"
                        && propObj["items"] is JsonObject itemsObj
                        && itemsObj["properties"] is JsonObject stepProps)
                    {
                        foreach (var stepPair in stepProps)
                        {
                            if (stepPair.Value is JsonObject stepField)
                            {
                                string? stepFallback = stepField["description"]?.GetValue<string>();
                                if (L.BatchStepFieldDescription(stepPair.Key, stepFallback) is { } localizedStep)
                                    stepField["description"] = localizedStep;
                            }
                        }
                        if (stepProps["op"] is JsonObject opField)
                            opField["enum"] = new JsonArray("move", "click", "double_click", "down", "up", "drag", "wheel", "key", "type", "clipboard_set", "wait", "wait_idle", "wait_change", "wait_text", "click_text", "screenshot");
                        if (stepProps["button"] is JsonObject batchButtonField)
                            batchButtonField["enum"] = new JsonArray("Left", "Right", "Middle", null);
                    }
                    ConstrainToolProperty(name, pair.Key, propObj);
                }
                else
                {
                    string? localizedAny = launch.IsLite
                        ? L.LiteParamDescription(name, pair.Key, null)
                        : L.ParamDescription(name, pair.Key, null);
                    if (localizedAny is not null)
                        properties[pair.Key] = new JsonObject { ["description"] = localizedAny };
                }
            }
        }

        bool journaled = !launch.IsLite && !attribute.ReadOnly && !IsCleanup(name) && !IsInteractiveIo(name) && name != "server_request_release";
        if (journaled && input["properties"] is JsonObject inputs)
        {
            inputs["requestKey"] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = 128,
                ["description"] = L.Get("Schema_RequestKeyDesc")
            };
        }
        bool hasConsoleSessionId = name.StartsWith("console_", StringComparison.Ordinal)
            && input["properties"] is JsonObject propsObj && propsObj.ContainsKey("sessionId");
        protocol.InputSchema = JsonSerializer.SerializeToElement(input);
        return new RegisteredTool(inner, protocol, journaled, launch.IsLite, hasConsoleSessionId, liteAllowed);
    }

    private static void ConstrainToolProperty(string toolName, string propertyName, JsonObject propObj)
    {
        if (toolName == "console_mouse" && propertyName == "action")
        {
            propObj["enum"] = new JsonArray("move", "click", "double_click", "down", "up", "drag", "wheel");
        }
        else if (toolName is "console_mouse" or "console_click_text" && propertyName == "button")
        {
            propObj["enum"] = new JsonArray("Left", "Right", "Middle");
        }
        else if (toolName == "core_api_list" && propertyName == "kind")
        {
            propObj["enum"] = new JsonArray("Method", "All", "Type", "Constructor", "Property", "Field", "Event");
        }
        else if (toolName == "core_api_list" && propertyName == "group")
        {
            propObj["enum"] = new JsonArray("host", "vm", "devices", "console", "utilities", "core");
        }
    }

    private static bool MatchesProfile(string name, string group, string profile) => profile switch
    {
        "computer-use" => group == "console" || name is
            "server_info" or "host_hyperv_status" or "vm_query" or "vm_query_fields" or "vm_power" or
            "vm_iso_mount_files" or "vm_iso_eject_files" or
            "vm_kvp_read" or "vm_kvp_set" or "vm_kvp_remove" or
            "vm_checkpoint_list" or "vm_checkpoint_create" or "vm_checkpoint_apply" or "vm_checkpoint_delete",
        "lite" => name is
            "vm_query" or "vm_power" or
            "console_connect" or "console_screenshot" or "console_mouse" or "console_click_text" or
            "console_key" or "console_type" or "console_wait" or "console_rollback" or "console_disconnect",
        "vm-ops" => group != "console",
        _ => true
    };

    internal static HashSet<string>? LiteAllowedParameters(string name) => name switch
    {
        "vm_query" => new(["names", "vmIds"], StringComparer.Ordinal),
        "vm_power" => new(["vmId", "action"], StringComparer.Ordinal),
        "console_connect" => new(["vmId", "checkpointName", "showMarks"], StringComparer.Ordinal),
        "console_screenshot" => new(["sessionId", "showMarks", "cropToChanged"], StringComparer.Ordinal),
        "console_mouse" => new(["sessionId", "action", "x", "y", "button", "toX", "toY", "wheelDelta", "markId"], StringComparer.Ordinal),
        "console_click_text" => new(["sessionId", "text", "doubleClick", "button"], StringComparer.Ordinal),
        "console_key" => new(["sessionId", "keys"], StringComparer.Ordinal),
        "console_type" => new(["sessionId", "text", "submitEnter", "x", "y", "markId"], StringComparer.Ordinal),
        "console_wait" => new(["sessionId", "timeoutMs", "untilIdle", "untilTextContains"], StringComparer.Ordinal),
        "console_rollback" => new(["sessionId"], StringComparer.Ordinal),
        "console_disconnect" => new(["sessionId"], StringComparer.Ordinal),
        _ => null
    };

    private static string Group(string name) => name.StartsWith("core_", StringComparison.Ordinal) || name.StartsWith("server_", StringComparison.Ordinal) ? "core"
        : name.StartsWith("console_", StringComparison.Ordinal) ? "console"
        : name.Contains("gpu", StringComparison.Ordinal) ? "devices"
        : name.StartsWith("vm_", StringComparison.Ordinal) ? "vm" : "host";

    // A read-only server still needs to cancel its queries and release their records/resources.
    internal static bool IsCleanup(string name) => name is "core_operation_release" or "core_object_release" or "core_operation_cancel" or "server_task_release" or "console_disconnect" or "console_serial_disconnect" or "vm_iso_eject_files";

    // High-frequency interactive console I/O bypasses disk-fsync InvocationJournal to avoid 1024-entry lockup and latency amplification.
    internal static bool IsInteractiveIo(string name) => name.StartsWith("console_", StringComparison.Ordinal);

    public static JsonObject OutputSchema(string name)
    {
        var data = new JsonObject { ["type"] = "object" };
        if (CoreResultType(name) is { } resultType)
        {
            data = ApiSchema.Type(resultType, input: false, depth: 3);
            CamelCaseProperties(data);
        }
        else if (name == "core_api_describe") data = Shape(("apiId", "string"), ("description", "string"), ("category", "string"),
            ("group", "string"), ("readOnly", "boolean"), ("inputSchema", "object"), ("valueSchema", "object"));
        else if (name == "core_api_list") data = Shape(("total", "integer"), ("offset", "integer"), ("limit", "integer"), ("entries", "array"));
        else if (name == "core_operation_status") data = Shape(("operationId", "string"), ("state", "string"),
            ("cancellationRequested", "boolean"), ("events", "object"), ("pendingCallbacks", "array"));
        else if (name == "core_objects") data = Shape(("objects", "array"));
        else if (name == "core_operations") data = Shape(("operations", "array"));
        else if (name == "core_image_read") data = new() { ["type"] = "null" };
        else if (name is "core_api_call" or "core_api_query") data = Shape(("operationId", "string"), ("accepted", "boolean"), ("response", "object"));
        else if (name == "core_api_get") data = Shape(("success", "boolean"));
        else if (name == "core_api_coverage") data = Shape(("coreVersion", "string"), ("coreModuleId", "string"), ("contractReviewed", "boolean"),
            ("contractFingerprint", "string"), ("types", "integer"), ("members", "integer"), ("transportGaps", "array"));
        else if (name == "core_event_read") data = Shape(("events", "array"), ("dropped", "integer"), ("remaining", "integer"), ("resourceLimitReached", "boolean"));
        else if (name == "core_event_subscribe") data = Shape(("subscriptionId", "string"));
        else if (name == "core_binary_create") data = Shape(("handle", "string"), ("length", "integer"));
        else if (name == "core_binary_read") data = Shape(("offset", "integer"), ("length", "integer"), ("count", "integer"), ("base64", "string"), ("end", "boolean"));
        else if (name == "core_api_guide") data = Shape(("totalLines", "integer"), ("startLine", "integer"), ("text", "string"), ("matches", "array"));
        else if (name == "core_callback_prompt") data = Shape(("operationId", "string"), ("requestId", "string"), ("action", "string"), ("state", "string"), ("replyWith", "string"));
        else if (name == "core_operation_cancel") data = Shape(("operationId", "string"), ("cancellationRequested", "boolean"));
        else if (name == "server_info") data = Shape(("success", "boolean"), ("transport", "string"), ("authentication", "string"), ("language", "string"), ("readOnly", "boolean"), ("profile", "string"), ("vmScopeRestricted", "boolean"),
            ("toolsets", "array"), ("processId", "integer"), ("coreModuleId", "string"), ("responseContract", "integer"));
        else if (name == "server_requests") data = Shape(("total", "integer"), ("offset", "integer"), ("entries", "array"));
        else if (name == "host_hyperv_status") data = Shape(("success", "boolean"), ("isReady", "boolean"), ("statusText", "string"), ("diagnostics", "object"));
        else if (name == "host_system_info") data = Shape(("success", "boolean"));
        else if (name == "vm_query_fields") data = Shape(("success", "boolean"), ("total", "integer"), ("offset", "integer"), ("limit", "integer"), ("fields", "array"));
        else if (name == "console_sessions") data = Shape(("sessions", "array"), ("serialSessions", "array"), ("isoDeliveries", "array"));
        else if (name == "console_trace") data = Shape(("session", "object"), ("entries", "array"));
        else if (name == "console_connect") data = ShapeWithNullable([("image", "object"), ("marks", "array"), ("fallbackReason", "string"), ("checkpointId", "string"), ("checkpointName", "string"), ("capabilities", "object"), ("guidance", "string")], ("session", "object"), ("requestedBackend", "string"), ("fallbackUsed", "boolean"), ("textOnlyVision", "boolean"), ("hasImage", "boolean"));
        else if (name == "console_reconnect") data = ShapeWithNullable([("image", "object"), ("marks", "array")], ("session", "object"), ("hasImage", "boolean"));
        else if (name == "console_rollback") data = ShapeWithNullable([("image", "object"), ("marks", "array")], ("success", "boolean"), ("checkpointId", "string"), ("checkpointName", "string"), ("session", "object"), ("hasImage", "boolean"));
        else if (name == "console_screenshot") data = ShapeWithNullable([("image", "object"), ("changedRegion", "object"), ("marks", "array")], ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"), ("skippedUnchanged", "boolean"));
        else if (name == "console_ocr") data = Shape(("usedLanguage", "string"), ("availableLanguages", "array"), ("guestWidth", "integer"), ("guestHeight", "integer"), ("cropX", "integer"), ("cropY", "integer"), ("cropWidth", "integer"), ("cropHeight", "integer"), ("frameSequence", "integer"), ("fullText", "string"), ("lineCount", "integer"), ("lines", "array"));
        else if (name == "console_wait") data = ShapeWithNullable([("ocrText", "string"), ("hostDiagnostic", "object"), ("changedRegion", "object"), ("marks", "array"), ("image", "object")], ("matched", "boolean"), ("timedOut", "boolean"), ("elapsedMs", "integer"), ("reason", "string"), ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"));
        else if (name == "console_batch") data = ShapeWithNullable([("failedStepIndex", "integer"), ("failedStepOp", "string"), ("failedError", "string"), ("completedStepsSummary", "string"), ("error", "string"), ("changedText", "string"), ("warning", "string"), ("changedRegion", "object"), ("marks", "array"), ("image", "object")], ("completedSteps", "integer"), ("totalSteps", "integer"), ("results", "array"), ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"));
        else if (name == "console_capture_scroll") data = ShapeWithNullable([("image", "object")], ("screensCaptured", "integer"), ("reachedEnd", "boolean"), ("lineCount", "integer"), ("lines", "array"), ("combinedText", "string"), ("session", "object"), ("hasImage", "boolean"));
        else if (name == "console_resize") data = NullableObjectShape(["image"], ("session", "object"), ("accepted", "boolean"), ("applied", "boolean"), ("hasImage", "boolean"));
        else if (name == "console_mouse") data = ShapeWithNullable([("image", "object"), ("changedRegion", "object"), ("marks", "array"), ("markId", "integer"), ("changedText", "string"), ("hint", "string"), ("warning", "string"), ("error", "string")], ("accepted", "boolean"), ("action", "string"), ("guestX", "integer"), ("guestY", "integer"), ("normalizedX", "integer"), ("normalizedY", "integer"), ("cursorChanged", "boolean"), ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"));
        else if (name == "console_click_text") data = ShapeWithNullable([("image", "object"), ("changedRegion", "object"), ("marks", "array"), ("changedText", "string"), ("hint", "string"), ("warning", "string"), ("error", "string")], ("accepted", "boolean"), ("matchedText", "string"), ("matchCount", "integer"), ("selectedOccurrence", "integer"), ("guestX", "integer"), ("guestY", "integer"), ("normalizedX", "integer"), ("normalizedY", "integer"), ("cursorChanged", "boolean"), ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"));
        else if (name == "console_key") data = ShapeWithNullable([("image", "object"), ("changedRegion", "object"), ("changedText", "string"), ("warning", "string"), ("error", "string")], ("accepted", "boolean"), ("sentCount", "integer"), ("releasedAll", "boolean"), ("syncedLocks", "boolean"), ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"));
        else if (name == "console_type") data = ShapeWithNullable([("image", "object"), ("changedRegion", "object"), ("marks", "array"), ("markId", "integer"), ("guestX", "integer"), ("guestY", "integer"), ("normalizedX", "integer"), ("normalizedY", "integer"), ("changedText", "string"), ("warning", "string"), ("error", "string")], ("accepted", "boolean"), ("method", "string"), ("length", "integer"), ("batchesSent", "integer"), ("submittedEnter", "boolean"), ("session", "object"), ("hasImage", "boolean"), ("changed", "boolean"));
        else if (name == "console_clipboard_get") data = ShapeWithNullable([("text", "string"), ("html", "string"), ("updatedAt", "string")], ("available", "boolean"), ("hasText", "boolean"), ("hasHtml", "boolean"), ("hasImage", "boolean"), ("imageByteLength", "integer"), ("truncated", "boolean"), ("totalLength", "integer"), ("updateCount", "integer"), ("updated", "boolean"));
        else if (name == "console_clipboard_set") data = Shape(("accepted", "boolean"), ("length", "integer"));
        else if (name == "console_audio_capture") data = Shape(("hasAudio", "boolean"), ("hasSound", "boolean"), ("peakDb", "number"), ("rmsDb", "number"), ("durationMs", "integer"), ("requestedDurationMs", "integer"), ("packetCount", "integer"), ("sampleRate", "integer"), ("channels", "integer"), ("wavByteLength", "integer"), ("session", "object"));
        else if (name == "console_audio_send") data = Shape(("accepted", "boolean"), ("sentPackets", "integer"), ("sentBytes", "integer"), ("sampleRate", "integer"), ("channels", "integer"));
        else if (name == "console_serial_connect") data = Shape(("session", "object"), ("initialText", "string"));
        else if (name == "console_serial_send") data = Shape(("accepted", "boolean"), ("matched", "boolean"), ("output", "string"), ("session", "object"));
        else if (name == "console_serial_read") data = Shape(("text", "string"), ("session", "object"));
        else if (name == "console_serial_wait") data = Shape(("matched", "boolean"), ("timedOut", "boolean"), ("text", "string"), ("session", "object"));
        else if (name == "vm_iso_mount_files") data = Shape(("deliveryId", "string"), ("vmId", "string"), ("isoPath", "string"), ("volumeLabel", "string"), ("controllerType", "string"), ("controllerNumber", "integer"), ("controllerLocation", "integer"), ("addedDrive", "boolean"), ("fileCount", "integer"), ("totalBytes", "integer"), ("createdAt", "string"));
        else if (name == "vm_checkpoint_list") data = Shape(("vmId", "string"), ("checkpointsEnabled", "boolean"), ("snapshotCount", "integer"), ("nodes", "array"));
        else if (name == "vm_checkpoint_create") data = ShapeWithNullable([("checkpointId", "string"), ("name", "string"), ("createdDate", "string"), ("renameError", "string")], ("success", "boolean"), ("vmId", "string"), ("renamed", "boolean"));
        else if (name is "vm_checkpoint_apply" or "vm_checkpoint_delete") data = Shape(("success", "boolean"), ("vmId", "string"), ("checkpointId", "string"), ("name", "string"));
        else if (name == "vm_kvp_read") data = ShapeWithNullable([("intrinsic", "object"), ("guest", "object"), ("host", "object")], ("vmId", "string"), ("enabled", "boolean"));
        else if (name == "vm_kvp_set") data = Shape(("success", "boolean"), ("vmId", "string"), ("updatedCount", "integer"), ("keys", "array"));
        else if (name == "vm_kvp_remove") data = Shape(("success", "boolean"), ("vmId", "string"), ("removedCount", "integer"));
        else if (name is "server_request_release" or "server_task_release" or "core_api_set" or "core_callback_reply" or "core_operation_release" or "core_object_release" or "core_event_unsubscribe" or "gpu_deployment_release" or "console_disconnect" or "console_serial_disconnect" or "vm_iso_eject_files")
            data = Shape(("success", "boolean"));
        else throw new InvalidOperationException(L.Format("Schema_MissingToolOutput", name));
        return new()
        {
            ["type"] = "object", ["required"] = new JsonArray("success", "data", "error"),
            ["properties"] = new JsonObject
            {
                ["success"] = new JsonObject { ["type"] = "boolean" },
                ["data"] = new JsonObject { ["description"] = L.Get("Schema_DataDesc") },
                ["error"] = new JsonObject { ["type"] = new JsonArray("object", "null"), ["properties"] = new JsonObject
                    { ["kind"] = new JsonObject { ["type"] = "string" }, ["message"] = new JsonObject { ["type"] = "string" } } }
            },
            ["allOf"] = new JsonArray(new JsonObject { ["if"] = new JsonObject { ["properties"] = new JsonObject { ["success"] = new JsonObject { ["const"] = true } } },
                ["then"] = new JsonObject { ["properties"] = new JsonObject { ["data"] = data, ["error"] = new JsonObject { ["type"] = "null" } } } })
        };
    }

    private static Type? CoreResultType(string name)
    {
        if (name.StartsWith("gpu_deployment_", StringComparison.Ordinal) && name != "gpu_deployment_release")
            return typeof(ExHyperV.Models.GpuDeploymentSnapshot);
        var source = name switch
        {
            "vm_memory_get" => ("VmMemoryService", "GetVmMemorySettingsAsync"),
            "vm_memory_set" => ("VmMemoryService", "SetVmMemorySettingsAsync"),
            "vm_processor_get" => ("VmProcessorService", "GetVmProcessorAsync"),
            "vm_processor_set" => ("VmProcessorService", "SetVmProcessorAsync"),
            "vm_power" => ("VmPowerService", "ExecuteControlActionAsync"),
            "vm_rename" => ("VmEditService", "RenameVmAsync"),
            "vm_create" => ("VmCreateService", "CreateVirtualMachineAsync"),
            "vm_creation_options" => ("VmCreateService", "GetCreationOptionsAsync"),
            "vm_delete_preview" => ("VmDeleteService", "PreviewPurgeAsync"),
            "vm_unregister" => ("VmDeleteService", "DeleteVmAsync"),
            "vm_purge" => ("VmDeleteService", "PurgeVmAsync"),
            "vm_network_adapters" => ("VmNetworkService", "GetNetworkAdaptersAsync"),
            "vm_checkpoints" => ("VmCheckpointService", "GetCheckpointNodesAsync"),
            "vm_query" => ("VmQueryService", "QueryAsync"),
            "vm_gpu_assignments" => ("VmGpuService", "GetVmGpuAssignmentsAsync"),
            "vm_gpu_remove" => ("VmGpuService", "RemoveGpuPartitionAsync"),
            "gpu_linux_bundle_inspect" => ("VmGpuService", "InspectLinuxGpuPvBundleAsync"),
            "host_disks" => ("HostDiskService", "GetHostDisksAsync"),
            "host_optical_drives" => ("HostDiskService", "GetHostOpticalDrivesAsync"),
            "host_gpus" => ("HostGpuService", "GetHostGpusAsync"),
            "host_switches" => ("VmNetworkService", "GetAvailableSwitchesAsync"),
            _ => default
        };
        return source.Item1 == null
            ? null
            : ApiCatalog.Core.GetType("ExHyperV.Services." + source.Item1)!
                .GetMethods().First(method => method.Name == source.Item2).ReturnType;
    }

    private static JsonObject Shape(params (string Name, string Type)[] properties) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(properties.Select(pair => KeyValuePair.Create<string, JsonNode?>(pair.Name, new JsonObject { ["type"] = pair.Type })))
    };

    private static JsonObject NullableObjectShape(string[] nullableObjectProperties, params (string Name, string Type)[] requiredProperties)
    {
        var obj = Shape(requiredProperties);
        var fields = obj["properties"]!.AsObject();
        foreach (string name in nullableObjectProperties)
            fields[name] = new JsonObject { ["type"] = new JsonArray("object", "null") };
        return obj;
    }

    private static JsonObject ShapeWithNullable((string Name, string Type)[] nullableProperties, params (string Name, string Type)[] requiredProperties)
    {
        var obj = Shape(requiredProperties);
        var fields = obj["properties"]!.AsObject();
        foreach (var (name, type) in nullableProperties)
            fields[name] = new JsonObject { ["type"] = new JsonArray(type, "null") };
        return obj;
    }

    private static void CamelCaseProperties(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj["properties"] is JsonObject properties)
            {
                foreach (var pair in properties.ToArray())
                {
                    properties.Remove(pair.Key);
                    properties[pair.Key.StartsWith('$') ? pair.Key : JsonNamingPolicy.CamelCase.ConvertName(pair.Key)] = pair.Value;
                }
            }
            foreach (var pair in obj) if (pair.Value != null) CamelCaseProperties(pair.Value);
        }
        else if (node is JsonArray array) foreach (var child in array) if (child != null) CamelCaseProperties(child);
    }

    private sealed class RegisteredTool(
        McpServerTool inner,
        Tool protocol,
        bool journaled,
        bool isLite,
        bool hasConsoleSessionId,
        HashSet<string>? liteAllowed) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => inner.Metadata;
        public override Tool ProtocolTool => protocol;
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            var result = await ToolReply.Run(async () =>
            {
                if (FilterLiteArguments(request.Params?.Arguments, isLite, liteAllowed) is { } filteredArgs)
                    request.Params!.Arguments = filteredArgs;

                if (hasConsoleSessionId)
                {
                    if (PrepareConsoleSessionArguments(request.Params?.Arguments, request.Services?.GetService<ConsoleSessions>(), isLite) is { } updatedArgs)
                    {
                        request.Params ??= new CallToolRequestParams { Name = protocol.Name };
                        request.Params.Arguments = updatedArgs;
                    }
                }

                try
                {
                    if (!journaled) return await inner.InvokeAsync(request, cancellationToken);
                    var args = request.Params!.Arguments?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
                    string? key = args.Remove("requestKey", out var value) ? value.GetString() : null;
                    request.Params.Arguments = args;
                    return await request.Services!.GetRequiredService<InvocationJournal>().RunAsync(key, protocol.Name,
                        JsonSerializer.SerializeToElement(args), async () => await inner.InvokeAsync(request, cancellationToken),
                        id => request.Services!.GetRequiredService<ApiExecution>().Get(id).Task);
                }
                catch (Exception ex) when (TryBuildFriendlyBindingException(ex) is { } friendly)
                {
                    throw friendly;
                }
            });
            return ToolReply.Normalize(result);
        }
    }

    internal static Dictionary<string, JsonElement>? FilterLiteArguments(
        IDictionary<string, JsonElement>? rawArgs,
        bool isLite,
        HashSet<string>? liteAllowed)
    {
        if (!isLite || liteAllowed is null || rawArgs is not { Count: > 0 })
            return null;
        var filtered = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var pair in rawArgs)
        {
            if (liteAllowed.Contains(pair.Key))
                filtered[pair.Key] = pair.Value;
        }
        return filtered;
    }

    internal static Dictionary<string, JsonElement>? PrepareConsoleSessionArguments(
        IDictionary<string, JsonElement>? rawArgs,
        ConsoleSessions? sessions,
        bool isLite)
    {
        bool missingSessionId = rawArgs is null
            || !rawArgs.TryGetValue("sessionId", out var sidEl)
            || sidEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || (sidEl.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(sidEl.GetString()));
        if (!missingSessionId) return null;

        var active = sessions?.List() ?? [];
        if (isLite && active.Length == 1)
        {
            var updated = rawArgs is null
                ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                : new Dictionary<string, JsonElement>(rawArgs, StringComparer.Ordinal);
            updated["sessionId"] = JsonSerializer.SerializeToElement(active[0].SessionId);
            return updated;
        }
        if (active.Length > 0)
        {
            string activeList = string.Join(", ", active.Select(s => s.SessionId.ToString("D")));
            throw new ArgumentException(L.Format("Con_MissingSessionIdWithActive", activeList));
        }
        throw new ArgumentException(L.Get("Con_MissingSessionIdNoActive"));
    }

    internal static ArgumentException? TryBuildFriendlyBindingException(Exception error)
    {
        for (Exception? cur = error; cur is not null; cur = cur.InnerException)
        {
            if (cur is JsonException jsonEx
                && (jsonEx.Message.Contains("System.Guid", StringComparison.Ordinal)
                    || error.Message.Contains("System.Guid", StringComparison.Ordinal)))
            {
                string paramHint = ExtractJsonParameterName(jsonEx.Path) ?? "GUID";
                return new ArgumentException(L.Format("Err_InvalidGuidArgument", paramHint), error);
            }
        }
        return null;
    }

    private static string? ExtractJsonParameterName(string? jsonPath)
    {
        if (string.IsNullOrWhiteSpace(jsonPath)) return null;
        string cleaned = jsonPath.TrimStart('$', '.');
        int bracket = cleaned.IndexOf('[');
        if (bracket >= 0) cleaned = cleaned[..bracket];
        int dot = cleaned.IndexOf('.');
        if (dot >= 0) cleaned = cleaned[..dot];
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }
}
