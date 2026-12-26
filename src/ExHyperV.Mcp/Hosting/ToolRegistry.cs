using System.Diagnostics.CodeAnalysis;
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

[AttributeUsage(AttributeTargets.Method)]
internal sealed class CoreBindingAttribute(Type service, string method, params Type[] signature) : Attribute
{
    internal (Type Service, string Method) Key => (service, method);

    // A new overload must never inherit the recommendation of an existing signature.
    internal bool Matches(MethodInfo candidate) =>
        candidate.DeclaringType == service && candidate.Name == method && !candidate.IsGenericMethod &&
        candidate.GetParameters().Select(p => p.ParameterType).SequenceEqual(signature);
}

// The same registered tools serve listing, authorization, execution and contract verification.
public static class ToolRegistry
{
    private static readonly JsonSerializerOptions SchemaJson = new()
    {
        TypeInfoResolver = McpJson.ModelResolver,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static IReadOnlyList<McpServerTool> Create(McpLaunchOptions launch) =>
        launch.Surface;

    internal sealed class Definition
    {
        private readonly Lazy<McpServerTool> tool;
        internal MethodInfo Method { get; }
        internal string Name { get; }
        internal bool ReadOnly { get; }
        internal string? Title { get; }
        internal bool IsCreated => tool.IsValueCreated;
        internal McpServerTool Tool => tool.Value;

        internal Definition(MethodInfo method, McpServerToolAttribute attribute)
        {
            Method = method;
            Name = attribute.Name ?? method.Name;
            ReadOnly = attribute.ReadOnly;
            Title = attribute.Title;
            // One instance per authorized definition, shared by search, execution and native listing.
            tool = new(() => Create(this));
        }

        internal bool Journaled => !ReadOnly && !IsCleanup(Name) && !IsInteractiveIo(Name)
            && Name != "server_request_release";
    }

    internal static IReadOnlyList<McpServerTool> BuildTargets(McpLaunchOptions launch) =>
        launch.Definitions.Select(definition => definition.Tool).ToArray();

    internal static IReadOnlyList<Definition> Select(McpLaunchOptions launch)
    {
        IEnumerable<MethodInfo>[] methods =
        [
            PublicMethods<ServerAndHostTools>(),
            PublicMethods<OsCatalogTools>(),
            PublicMethods<GuestCredentialTools>(),
            PublicMethods<GuestExecutionTools>(),
            PublicMethods<GuestFileTools>(),
            PublicMethods<GuestStatusTools>(),
            PublicMethods<GuestDiskTools>(),
            PublicMethods<ConsoleRecordTools>(),
            PublicMethods<GuestOfflineTools>(),
            PublicMethods<VmTools>(),
            PublicMethods<CompactVmTools>(),
            PublicMethods<VmIsoTools>(),
            PublicMethods<VmCheckpointTools>(),
            PublicMethods<VmKvpTools>(),
            PublicMethods<GpuTools>(),
            PublicMethods<ConsoleSessionTools>(),
            PublicMethods<ConsoleVisionTools>(),
            PublicMethods<ConsoleInputTools>(),
            PublicMethods<ConsoleMediaTools>(),
            PublicMethods<ConsoleSerialTools>(),
            PublicMethods<ApiTools>()
        ];
        bool Allowed(Definition definition)
        {
            string group = Group(definition.Name);
            if (definition.Name == "vm_network_adapters")
            {
                bool canEdit = !launch.ReadOnly && (launch.Tools == null || launch.Tools.Contains(definition.Name));
                if (definition.ReadOnly == canEdit) return false;
            }
            return (group == "server" || launch.Toolsets.Contains(group)
                    || launch.Toolsets.Contains("guest") && IsOperationTool(definition.Name))
                && launch.Preset.Allows(definition.Name, group)
                && !(launch.Preset.ExcludesConsole && definition.Name == "console_record")
                && (!launch.ReadOnly || definition.ReadOnly || IsCleanup(definition.Name));
        }
        var available = methods.SelectMany(group => group)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>() is { } attr
                ? new Definition(method, attr) : null)
            .OfType<Definition>().Where(Allowed).OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
        if (launch.Tools is not { } selected) return available;
        var names = selected.ToHashSet(StringComparer.Ordinal);
        if (launch.IncludeQueries)
        {
            names.Remove("@read");
            names.UnionWith(available.Where(t => t.ReadOnly ||
                IsCleanup(t.Name)).Select(t => t.Name));
        }
        var invalid = names.Except(available.Select(t => t.Name)).ToArray();
        if (invalid.Length > 0) throw new ArgumentException(L.Format("Err_InvalidTools", string.Join(", ", invalid)));
        // Keep the inspection and recovery paths for explicitly selected operations.
        if (available.Any(t => names.Contains(t.Name) && t.Journaled))
            names.Add("server_requests");
        if (names.Overlaps(["core_api_call", "core_api_query", "core_api_get", "core_api_set"]))
            names.UnionWith(["core_operation_status", "core_operation_release", "core_object_release"]);
        if (names.Overlaps(["vm_resize", "vm_set_memory", "vm_set_cpu", "vm_start", "vm_create_checkpoint"])) names.Add("vm_inspect");
        if (names.Any(name => Group(name) == "guest"))
            names.UnionWith(available.Where(t => IsOperationTool(t.Name)).Select(t => t.Name));
        if (names.Contains("console_connect")) names.Add("console_disconnect");
        if (names.Contains("console_serial_connect")) names.Add("console_serial_disconnect");
        return available.Where(t => names.Contains(t.Name)).ToArray();
    }

    private static MethodInfo[] PublicMethods<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T>() =>
        typeof(T).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance);

    internal static string Instructions(McpLaunchOptions launch)
    {
        var selected = launch.Definitions;
        if (launch.Discover)
            return DiscoveryInstructions(selected.Any(t => !t.ReadOnly && !IsCleanup(t.Name)), launch.Tools != null);
        return NativeInstructions(selected.Select(t => t.Name).ToHashSet(StringComparer.Ordinal),
            launch.ReadOnly, selected.Any(t => t.Journaled));
    }

    private static string DiscoveryInstructions(bool writes, bool scoped) =>
        L.Get(!writes ? "Access_Read" : scoped ? "Access_Scoped" : "Access_Manage");

    private static string NativeInstructions(HashSet<string> names, bool readOnly, bool journaled)
    {
        bool namedWrites = !readOnly && names.Contains("vm_inspect") && !names.Contains("vm_query") &&
            names.Overlaps(["vm_set_cpu", "vm_set_memory", "vm_start", "vm_create_checkpoint"]);
        var lines = new List<string> { L.Get(namedWrites ? "Flow_First" : readOnly ? "Guide_Read" : "Guide_Base") };
        foreach (string name in new[] { "vm_inspect", "vm_start", "vm_create_checkpoint", "vm_set_cpu", "vm_set_memory", "vm_resize", "vm_checkpoint_list", "vm_query", "server_info", "host_hyperv_status",
            "server_requests", "vm_memory_get", "vm_processor_get", "core_api_list", "core_api_describe",
            "core_operation_status", "console_connect", "console_screenshot", "console_disconnect" })
        {
            if (name == "vm_resize" && names.Contains("vm_set_memory") && names.Contains("vm_set_cpu")) continue;
            if (names.Contains(name)) lines.Add(L.Get("Guide_" + name));
        }
        if (namedWrites) lines.Add(L.Get("Flow_Stop"));
        else if ((!names.Contains("vm_resize") || names.Contains("vm_query")) && journaled)
            lines.Add(L.Get("Guide_Write"));
        return string.Join("\n", lines);
    }

    private static McpServerTool Create(Definition definition)
    {
        var method = definition.Method;
        string name = definition.Name;
        var inner = method.IsStatic ? McpServerTool.Create(method, (object?)null, new() { SerializerOptions = McpJson.Protocol }) : McpServerTool.Create(method,
            context => context.Services!.GetRequiredService(method.DeclaringType!), new() { SerializerOptions = McpJson.Protocol });
        var protocol = inner.ProtocolTool;
        protocol.Title = L.ToolTitle(name, protocol.Title);
        if (protocol.Annotations is not null)
            protocol.Annotations.Title = null;
        protocol.Description = L.ToolDescription(name, protocol.Description);
        protocol.OutputSchema = McpJson.Element(OutputSchema(name), SchemaJson);

        var input = JsonNode.Parse(protocol.InputSchema.GetRawText())!.AsObject();
        if (input["properties"] is JsonObject properties)
        {
            foreach (var pair in properties.ToArray())
            {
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
                    string? localized = L.ParamDescription(name, pair.Key, fallback);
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
                    string? localizedAny = L.ParamDescription(name, pair.Key, null);
                    if (localizedAny is not null)
                        properties[pair.Key] = new JsonObject { ["description"] = localizedAny };
                }
            }
        }

        if (name is "vm_memory_set" or "vm_processor_set" && input["properties"] is JsonObject fields)
            input["anyOf"] = new JsonArray(fields.Where(p => p.Key != "vmId")
                .Select(p => (JsonNode?)new JsonObject { ["required"] = new JsonArray(p.Key) }).ToArray());
        bool journaled = definition.Journaled;
        if (journaled && input["properties"] is JsonObject inputs)
        {
            inputs["requestKey"] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = 128,
                ["description"] = L.Get("Schema_RequestKeyDesc")
            };
        }
        bool hasConsoleSessionId = name != "console_record" && name.StartsWith("console_", StringComparison.Ordinal)
            && input["properties"] is JsonObject propsObj && propsObj.ContainsKey("sessionId");
        protocol.InputSchema = McpJson.Element(input, SchemaJson);
        return new RegisteredTool(inner, protocol, journaled, hasConsoleSessionId,
            method.GetCustomAttribute<CoreBindingAttribute>());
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

    internal static string Group(string name) => name.StartsWith("server_", StringComparison.Ordinal) ? "server"
        : name.StartsWith("core_", StringComparison.Ordinal) ? "core"
        : name.StartsWith("guest_", StringComparison.Ordinal) || name.StartsWith("vm_guest_", StringComparison.Ordinal)
            || name is "vm_wait" or "console_record" || name.StartsWith("vhd_", StringComparison.Ordinal)
            || name.StartsWith("vm_disk_", StringComparison.Ordinal) ? "guest"
        : name.StartsWith("console_", StringComparison.Ordinal) ? "console"
        : name.Contains("gpu", StringComparison.Ordinal) ? "devices"
        : name.StartsWith("vm_", StringComparison.Ordinal) || name.StartsWith("os_catalog_", StringComparison.Ordinal) ? "vm" : "host";

    // A read-only server still needs to cancel its queries and release their records/resources.
    private static bool IsOperationTool(string name) =>
        name is "core_operation_status" or "core_operation_cancel" or "core_operation_release";

    internal static bool IsCleanup(string name) => name is "core_operation_release" or "core_object_release" or "core_operation_cancel" or "server_task_release";

    // High-frequency interactive console I/O bypasses disk-fsync InvocationJournal to avoid 1024-entry lockup and latency amplification.
    internal static bool IsInteractiveIo(string name) => name.StartsWith("console_", StringComparison.Ordinal)
        && name is not ("console_connect" or "console_rollback" or "console_record");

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

    // The GUID-based tool originally used "name" for the checkpoint, while the
    // name-based tool uses it for the VM. Keep the old wire spelling input-only.
    internal static string CanonicalField(string tool, string field) =>
        tool == "vm_checkpoint_create" && field == "name" ? "checkpointName" : field;

    private sealed class RegisteredTool(
        McpServerTool inner,
        Tool protocol,
        bool journaled,
        bool hasConsoleSessionId,
        CoreBindingAttribute? binding) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata { get; } = binding == null ? inner.Metadata :
            [.. inner.Metadata.Where(item => item is not CoreBindingAttribute), binding];
        public override Tool ProtocolTool => protocol;
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            var result = await ToolReply.Run(async () =>
            {

                if (protocol.Name == "vm_checkpoint_create" && request.Params?.Arguments is { } checkpoint)
                {
                    var canonical = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    foreach (var field in checkpoint)
                    {
                        string key = CanonicalField(protocol.Name, field.Key);
                        if (!protocol.InputSchema.GetProperty("properties").TryGetProperty(key, out _) ||
                            !canonical.TryAdd(key, field.Value))
                            throw new ArgumentException(L.Get("Access_InvalidArgs"));
                    }
                    request.Params.Arguments = canonical;
                }

                if (protocol.Name == "server_requests" && request.Params?.Arguments is { } lookup &&
                    lookup.TryGetValue("requestKey", out var original))
                {
                    if (lookup.ContainsKey("lookupKey")) throw new ArgumentException(L.Get("Err_DuplicateLookupKey"));
                    var normalized = new Dictionary<string, JsonElement>(lookup) { ["lookupKey"] = original };
                    normalized.Remove("requestKey");
                    request.Params.Arguments = normalized;
                }

                if (protocol.Name is "vm_inspect" or "vm_set_cpu" or "vm_set_memory" or "vm_start" or "vm_create_checkpoint" && request.Params?.Arguments is { } supplied &&
                    supplied.Keys.Any(k => !protocol.InputSchema.GetProperty("properties").TryGetProperty(k, out _)))
                    throw new ArgumentException(L.Get("Resize_One"));
                if ((Group(protocol.Name) == "guest" || protocol.Name == "vm_network_adapters") && request.Params?.Arguments is { } fields &&
                    fields.Keys.Any(k => !protocol.InputSchema.GetProperty("properties").TryGetProperty(k, out _)))
                    throw new ArgumentException(L.Get("Access_InvalidArgs"));
                ValidateArrayArguments(protocol.InputSchema, request.Params?.Arguments);

                if (hasConsoleSessionId)
                {
                    ValidateConsoleSession(request.Params?.Arguments, request.Services?.GetService<ConsoleSessions>());
                }

                try
                {
                    if (!journaled) return await inner.InvokeAsync(request, cancellationToken);
                    var args = request.Params!.Arguments?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
                    string? key = args.Remove("requestKey", out var value) ? value.GetString() : null;
                    request.Params.Arguments = args;
                    if (protocol.Name == "console_connect" && string.IsNullOrWhiteSpace(key) &&
                        (!args.TryGetValue("checkpointName", out var cp) || string.IsNullOrWhiteSpace(cp.GetString())))
                        return await inner.InvokeAsync(request, cancellationToken);
                    bool hasExplicitKey = !string.IsNullOrWhiteSpace(key);
                    CancellationToken innerToken = hasExplicitKey
                        ? request.Services?.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None
                        : cancellationToken;
                    var execution = request.Services?.GetService<ApiExecution>();
                    var runTask = request.Services!.GetRequiredService<InvocationJournal>().RunAsync(key, protocol.Name,
                        McpJson.Element(args), async () => await inner.InvokeAsync(request, innerToken),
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

    internal static void ValidateArrayArguments(JsonElement schema, IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is not { Count: > 0 } || !schema.TryGetProperty("properties", out var properties)) return;
        foreach (var (key, value) in arguments)
        {
            if (value.ValueKind is JsonValueKind.Array or JsonValueKind.Null ||
                !properties.TryGetProperty(key, out var property) || !property.TryGetProperty("type", out var type)) continue;
            bool arrayOnly = type.ValueKind == JsonValueKind.String ? type.ValueEquals("array")
                : type.ValueKind == JsonValueKind.Array && type.EnumerateArray().Any(t => t.ValueEquals("array"))
                    && type.EnumerateArray().All(t => t.ValueEquals("array") || t.ValueEquals("null"));
            if (!arrayOnly) continue;
            string hint = property.TryGetProperty("description", out var description) ? description.GetString() ?? "" : "";
            throw new ArgumentException(L.Format("Err_ArrayArgument", key, hint));
        }
    }

    internal static void ValidateConsoleSession(IDictionary<string, JsonElement>? rawArgs, ConsoleSessions? sessions)
    {
        bool missingSessionId = rawArgs is null
            || !rawArgs.TryGetValue("sessionId", out var sidEl)
            || sidEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || (sidEl.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(sidEl.GetString()));
        if (!missingSessionId) return;

        var active = sessions?.List() ?? [];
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
