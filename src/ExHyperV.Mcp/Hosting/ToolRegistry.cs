using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Tools.Console;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Hosting;

// The same registered tools serve listing, authorization, execution and contract verification.
public static class ToolRegistry
{
    private static readonly JsonSerializerOptions SchemaJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static IReadOnlyList<McpServerTool> Create(McpLaunchOptions launch)
    {
        Type[] types =
        [
            typeof(ServerAndHostTools),
            typeof(OsCatalogTools),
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
        bool allowedByToolset = group == "server" || launch.Toolsets.Contains(group);
        if (!allowedByToolset || !MatchesProfile(name, group, launch.Profile) || launch.ReadOnly && !attribute.ReadOnly && !IsCleanup(name)) return null;
        var inner = method.IsStatic ? McpServerTool.Create(method, (object?)null) : McpServerTool.Create(method,
            context => context.Services!.GetRequiredService(method.DeclaringType!));
        var protocol = inner.ProtocolTool;
        protocol.Title = L.ToolTitle(name, protocol.Title);
        if (protocol.Annotations is not null)
            protocol.Annotations.Title = null;
        protocol.Description = launch.IsLite
            ? L.LiteToolDescription(name, protocol.Description)
            : L.ToolDescription(name, protocol.Description);
        protocol.OutputSchema = JsonSerializer.SerializeToElement(OutputSchema(name), SchemaJson);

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

        bool journaled = !launch.IsLite && !attribute.ReadOnly && !IsCleanup(name) && !IsInteractiveIo(name)
            && name is not ("server_request_release" or "vm_iso_eject_files" or "console_disconnect" or "console_serial_disconnect");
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
        protocol.InputSchema = JsonSerializer.SerializeToElement(input, SchemaJson);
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

    private static string Group(string name) => name.StartsWith("server_", StringComparison.Ordinal) ? "server"
        : name.StartsWith("core_", StringComparison.Ordinal) ? "core"
        : name.StartsWith("console_", StringComparison.Ordinal) ? "console"
        : name.Contains("gpu", StringComparison.Ordinal) ? "devices"
        : name.StartsWith("vm_", StringComparison.Ordinal) || name.StartsWith("os_catalog_", StringComparison.Ordinal) ? "vm" : "host";

    // A read-only server still needs to cancel its queries and release their records/resources.
    internal static bool IsCleanup(string name) => name is "core_operation_release" or "core_object_release" or "core_operation_cancel" or "server_task_release";

    // High-frequency interactive console I/O bypasses disk-fsync InvocationJournal to avoid 1024-entry lockup and latency amplification.
    internal static bool IsInteractiveIo(string name) => name.StartsWith("console_", StringComparison.Ordinal);

    // Keep a compact uniform v2 envelope schema so tools/list stays token-efficient across all profiles.
    public static JsonObject OutputSchema(string name) => new()
    {
        ["type"] = "object",
        ["required"] = new JsonArray("success", "data", "error"),
        ["properties"] = new JsonObject
        {
            ["success"] = new JsonObject { ["type"] = "boolean" },
            ["data"] = new JsonObject(),
            ["error"] = new JsonObject { ["type"] = new JsonArray("object", "null") }
        }
    };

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
                    bool hasExplicitKey = !string.IsNullOrWhiteSpace(key);
                    CancellationToken innerToken = hasExplicitKey
                        ? request.Services?.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None
                        : cancellationToken;
                    var execution = request.Services?.GetService<ApiExecution>();
                    var runTask = request.Services!.GetRequiredService<InvocationJournal>().RunAsync(key, protocol.Name,
                        JsonSerializer.SerializeToElement(args), async () => await inner.InvokeAsync(request, innerToken),
                        execution == null ? null : id => execution.Get(id).Task);
                    return hasExplicitKey ? await runTask.WaitAsync(cancellationToken) : await runTask;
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
