using System.ComponentModel;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class ApiTools
{
    private readonly ApiCatalog catalog;
    private readonly ApiObjects objects;
    private readonly ApiCodec codec;
    private readonly ApiExecution execution;
    private readonly ApiPolicy policy;
    private readonly Action requireAdministrator;

    public ApiTools(ApiCatalog catalog, ApiObjects objects, ApiCodec codec, ApiExecution execution, ApiPolicy policy)
        : this(catalog, objects, codec, execution, policy, ToolReply.RequireAdministrator)
    { }

    internal ApiTools(ApiCatalog catalog, ApiObjects objects, ApiCodec codec, ApiExecution execution, ApiPolicy policy, Action requireAdministrator)
    {
        this.catalog = catalog;
        this.objects = objects;
        this.codec = codec;
        this.execution = execution;
        this.policy = policy;
        this.requireAdministrator = requireAdministrator;
    }
    private static readonly JsonSerializerOptions RelaxedJson = new()
    {
        TypeInfoResolver = McpJson.ModelResolver,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static bool IsUnprivilegedReadOnlyMethod(MemberInfo member) => member is MethodInfo { IsStatic: true } method && (
        (method.DeclaringType == typeof(ConsoleService) && method.Name == nameof(ConsoleService.GetBackends))
        || (method.DeclaringType == typeof(HostSystemInfoService) && method.Name == nameof(HostSystemInfoService.GetSystemInfoAsync))
        || (method.DeclaringType == typeof(VmMemoryService) && method.Name == nameof(VmMemoryService.GetModificationCondition))
        || (method.DeclaringType == typeof(VmStorageService) && method.Name == nameof(VmStorageService.GetBestSlot)));

    private bool RequiresAdministratorForGet(MemberInfo member)
    {
        if (catalog.Group(member) is not ("host" or "vm" or "devices" or "console" or "utilities"))
            return false;
        bool isStaticMember = member switch
        {
            PropertyInfo property => property.GetMethod?.IsStatic == true,
            FieldInfo field => field.IsStatic && !field.IsLiteral,
            _ => false
        };
        return isStaticMember || (member.DeclaringType != null && ApiValuePolicy.HasIdentity(member.DeclaringType));
    }

    [McpServerTool(Name = "core_api_coverage", Title = "Inspect Core API Coverage", ReadOnly = true, OpenWorld = false)]
    [Description("Return Core build identity, public type and member counts, and transport signature gaps.")]
    public CallToolResult Coverage() => ToolReply.Result(catalog.Coverage());

    [McpServerTool(Name = "core_api_list", Title = "Search Core API Catalog", ReadOnly = true, OpenWorld = false)]
    [Description("Search all public Core APIs by description, category, type name, or member name across host, VM, network, PCIe, GPU, import/export, console, monitoring, and utilities. Pass the returned apiId to core_api_describe.")]
    public CallToolResult List(string? search = null, string kind = "Method", int offset = 0, int limit = 30,
        [Description("Include compiler-generated equality/clone helper members.")] bool includeAuxiliary = false,
        [Description("Toolset filter: host, vm, devices, console, utilities, or core.")] string? group = null,
        bool includeUnavailable = false)
    {
        if (offset < 0 || limit is < 1 or > 100) return ToolReply.Error(L.Get("Api_OffsetLimit100"));
        if (!new[] { "All", "Type", "Method", "Constructor", "Property", "Field", "Event" }.Contains(kind, StringComparer.OrdinalIgnoreCase))
            return ToolReply.Error(L.Get("Api_InvalidListKind"));
        var terms = SearchTerms(search);
        var (items, _) = MatchMembers(terms, kind, includeAuxiliary, group, includeUnavailable);
        return ToolReply.Result(new
        {
            total = items.Length,
            offset,
            limit,
            coreModuleId = ApiCatalog.Core.ManifestModule.ModuleVersionId,
            hint = items.Length == 0 ? L.Get("Api_SearchHint") : null,
            entries = items.Skip(offset).Take(limit).Select(item => SearchEntry(item.member))
        });
    }

    internal (CallToolResult Page, int Total, int BestMatchedTerms) SearchForCatalog(string query, int offset, int limit)
    {
        var terms = SearchTerms(query);
        var (items, bestMatched) = MatchMembers(terms, "Method", includeAuxiliary: false, group: null, includeUnavailable: false);
        var result = ToolReply.Result(new
        {
            total = items.Length,
            offset,
            limit,
            coreModuleId = ApiCatalog.Core.ManifestModule.ModuleVersionId,
            hint = items.Length == 0 ? L.Get("Api_SearchHint") : null,
            entries = items.Skip(offset).Take(limit).Select(item => SearchEntry(item.member))
        });
        return (result, items.Length, bestMatched);
    }

    private ((MemberInfo member, int matched, int score)[] Items, int BestMatched) MatchMembers(
        string[] terms, string kind, bool includeAuxiliary, string? group, bool includeUnavailable)
    {
        var candidates = catalog.Members.Values.Where(member => policy.Visible(member) && (includeAuxiliary || !ApiValuePolicy.IsHelper(member))
            && (group == null || catalog.Group(member) == group)).Where(member => kind.Equals("All", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("Type", StringComparison.OrdinalIgnoreCase) && member is Type
            || kind.Equals("Method", StringComparison.OrdinalIgnoreCase) && member is MethodBase
            || member.MemberType.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase))
            .Where(member => includeUnavailable || !policy.ReadOnly || member is Type ||
                catalog.ContractReviewed && catalog.IsReadOnly(member));

        if (terms.Length == 0)
        {
            var all = candidates
                .OrderBy(member => member.Name, StringComparer.Ordinal)
                .Select(member => (member, matched: 0, score: 0))
                .ToArray();
            return (all, 0);
        }

        var scored = candidates
            .Select(member =>
            {
                var (matched, score) = Rank(member, terms);
                return (member, matched, score);
            })
            .Where(item => item.matched > 0)
            .ToArray();

        if (scored.Length == 0)
            return ([], 0);

        int bestMatched = scored.Max(item => item.matched);
        var exact = scored.Where(item => item.matched == terms.Length).ToArray();
        var chosen = exact.Length > 0 ? exact : scored;
        var ordered = chosen
            .OrderByDescending(item => item.matched)
            .ThenByDescending(item => item.score)
            .ThenBy(item => item.member.Name, StringComparer.Ordinal)
            .ToArray();
        return (ordered, bestMatched);
    }

    private static string[] SearchTerms(string? search)
    {
        string query = (search ?? "").Trim();
        string[] tokens = ["vm", "memory", "processor", "checkpoint", "checkpoint", "partition",
            "gpu", "adapter", "switch", "get", "get", "settings", "pcie"];
        foreach (var (key, value) in L.SearchAliases.Zip(tokens))
            query = query.Replace(key, " " + value + " ", StringComparison.Ordinal);
        return query.Split([' ', '\t', '\r', '\n', '/', ',', '+'], StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeToken)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizeToken(string token)
    {
        if (token.Equals("cpu", StringComparison.OrdinalIgnoreCase)) return "processor";
        if (token.Equals("dda", StringComparison.OrdinalIgnoreCase)
            || token.Equals("passthrough", StringComparison.OrdinalIgnoreCase)) return "pcie";
        return token;
    }

    private (int Matched, int Score) Rank(MemberInfo member, string[] terms)
    {
        int matched = 0, score = 0;
        string? summary = null;
        foreach (var term in terms)
        {
            if (member.Name.Equals(term, StringComparison.OrdinalIgnoreCase)) { matched++; score += 100; }
            else if (member.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) { matched++; score += 10; }
            else if (catalog.MemberId(member).Contains(term, StringComparison.OrdinalIgnoreCase)) { matched++; score += 4; }
            else
            {
                summary ??= catalog.SearchText(member);
                if (summary.Contains(term, StringComparison.OrdinalIgnoreCase)) { matched++; score++; }
            }
        }
        return (matched, score);
    }

    private JsonObject SearchEntry(MemberInfo member)
    {
        var entry = DescribeMember(member, detail: false);
        bool read = catalog.ContractReviewed && catalog.IsReadOnly(member);
        string? invoke = member switch
        {
            MethodBase => read && policy.HasTool("core_api_query") ? "core_api_query" : "core_api_call",
            PropertyInfo or FieldInfo when entry["canRead"]?.GetValue<bool>() == true => "core_api_get",
            _ => null
        };
        if (policy.ReadOnly && !read || invoke == null || !policy.HasTool(invoke))
            entry["unavailableReason"] = L.Get(policy.ReadOnly && !read ? "Policy_ReadOnlyBlocked" : "Api_DisabledTool");
        else entry["invokeTool"] = invoke;
        if (member is MethodBase method)
        {
            entry["requiresTarget"] = !method.IsStatic && !method.IsConstructor;
            entry["requiredArguments"] = new JsonArray(method.GetParameters().Where(p => !p.HasDefaultValue && !p.IsOut &&
                p.ParameterType != typeof(CancellationToken) && !ApiCatalog.IsCallback(p.ParameterType))
                .Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray());
        }
        string? shortcut = policy.PreferredTool(member);
        if (shortcut != null) entry["recommendedTool"] = shortcut;
        return entry;
    }

    private JsonObject DescribeMember(MemberInfo member, bool detail)
    {
        var obj = McpJson.Node(catalog.Describe(member, detail), McpJson.Default)!.AsObject();
        // Property accessors do not describe whether a method is safe to invoke.
        if (member is not (PropertyInfo or FieldInfo))
        {
            obj.Remove("canRead");
            obj.Remove("canWrite");
        }
        if (detail) return obj;
        foreach (var pair in obj.ToArray())
        {
            if (pair.Value is null || (pair.Value is JsonArray arr && arr.Count == 0))
                obj.Remove(pair.Key);
        }
        return obj;
    }

    [McpServerTool(Name = "core_api_describe", Title = "Describe Core API Signature", ReadOnly = true, OpenWorld = false)]
    [Description("Read exact signature, documentation, parameters, return schema, generic parameters, and read/write capabilities for an apiId.")]
    public Task<CallToolResult> Describe(string apiId) => ToolReply.Run(() =>
    {
        var member = catalog.Find(apiId);
        if (!policy.Visible(member))
            throw new UnauthorizedAccessException(L.Format("Policy_GroupDisabled", catalog.Group(member)));
        return Task.FromResult(ToolReply.Result(DescribeMember(member, detail: true)));
    });

    [McpServerTool(Name = "core_api_call", Title = "Invoke Core API or Constructor", Destructive = true, OpenWorld = true)]
    [Description("Invoke any public Core method or constructor. Pass named arguments, provide target handle for instance calls, and inspect async progress via core_operation_status.")]
    public Task<CallToolResult> Call(string apiId, JsonElement? arguments = null, Guid? target = null,
        string[]? typeArguments = null, string[]? methodArguments = null, bool background = true,
        [Description("Retain the returned object in the handle table for subsequent instance calls or property edits.")] bool retainResult = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        var member = catalog.Find(apiId);
        await policy.DemandCallAsync(member, arguments ?? default, cancellationToken);
        if (member is MethodBase && catalog.Group(member) is "host" or "vm" or "devices" or "console" or "utilities"
            && !IsUnprivilegedReadOnlyMethod(member))
            requireAdministrator();
        JsonElement inputs = (arguments ?? default).CloneOrDefault();
        var operation = execution.Start(current => execution.InvokeAsync(apiId, inputs, target, typeArguments, methodArguments, current), retainResult || member is ConstructorInfo, apiId);
        if (background) return ToolReply.Result(new { accepted = true, operationId = operation.Id,
            status = "accepted", completed = false, nextTool = "core_operation_status", message = L.Get("Api_AcceptedPending") });
        using var cancellation = cancellationToken.Register(() => execution.CancelIfRunning(operation.Id));
        CallToolResult result = await operation.Task;
        // Keep the operation ID even for a synchronous call: progress and callbacks remain inspectable.
        return ToolReply.Result(new { operationId = operation.Id, response = result.StructuredContent }, result.IsError == true);
    });

    [McpServerTool(Name = "core_api_query", Title = "Invoke Read-Only Core API", ReadOnly = true, OpenWorld = true)]
    [Description("Invoke a Core method verified as readOnly in the catalog. Waits synchronously by default unless background=true.")]
    public Task<CallToolResult> Query(string apiId, JsonElement? arguments = null, Guid? target = null,
        string[]? typeArguments = null, string[]? methodArguments = null, bool background = false, CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (!catalog.ContractReviewed || !catalog.IsReadOnly(catalog.Find(apiId))) throw new UnauthorizedAccessException(L.Get("Api_NotReadOnly"));
        return await Call(apiId, arguments, target, typeArguments, methodArguments, background, cancellationToken: cancellationToken);
    });

    [McpServerTool(Name = "core_api_get", Title = "Read Core Property or Field", ReadOnly = true, OpenWorld = true)]
    [Description("Read a public property, indexer, constant, or field. Binary payloads are returned as Base64 or chunked handles.")]
    public Task<CallToolResult> Get(string apiId, Guid? target = null, JsonElement? arguments = null, string[]? typeArguments = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        var definition = catalog.Find(apiId);
        policy.Demand(definition);
        if (RequiresAdministratorForGet(definition))
            requireAdministrator();
        objects.RequireCapacity();
        using var lease = target.HasValue ? objects.Use(target.Value) : null;
        object? instance = lease?.Value;
        MemberInfo member = catalog.Close(definition, typeArguments, null, instance);
        var callGate = target.HasValue ? objects.Calls(target.Value) : null;
        if (callGate != null) await callGate.WaitAsync(cancellationToken);
        var tempOp = new ApiOperation { Feed = new(codec) };
        try
        {
            object? result = member switch
            {
                PropertyInfo { GetMethod.IsPublic: true } or FieldInfo when ApiCodec.IsSecretMemberName(member.Name) => L.Get("Codec_RedactedSecret"),
                PropertyInfo property when instance is ConsoleFrame frame && property.Name == "Pixels" => frame.CopyPixels(),
                PropertyInfo property when instance is ConsoleAudioPacket packet && property.Name == "Samples" => packet.CopySamples(),
                PropertyInfo { GetMethod.IsPublic: true } property => property.GetValue(instance, IndexArguments(property, arguments ?? default, tempOp)),
                FieldInfo field => field.GetValue(instance),
                _ => throw new ArgumentException(L.Get("Api_NotReadableMember"))
            };
            return ToolReply.Result(new { value = codec.Pack(result, owned: false, parent: target) });
        }
        finally
        {
            objects.Return(tempOp.Held);
            tempOp.Feed.Dispose();
            tempOp.Cancellation.Dispose();
            callGate?.Release();
        }
    });

    [McpServerTool(Name = "core_api_set", Title = "Write Core Property or Field", Destructive = true, OpenWorld = true)]
    [Description("Assign a writable public property or field. Model edits still require calling the corresponding Core save method to take effect on the host.")]
    public Task<CallToolResult> Set(string apiId, JsonElement value, Guid? target = null, JsonElement? arguments = null, string[]? typeArguments = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        var definition = catalog.Find(apiId);
        policy.Demand(definition, write: true);
        objects.RequireCapacity();
        using var lease = target.HasValue ? objects.Use(target.Value) : null;
        object? instance = lease?.Value;
        MemberInfo member = catalog.Close(definition, typeArguments, null, instance);
        var callGate = target.HasValue ? objects.Calls(target.Value) : null;
        if (callGate != null) await callGate.WaitAsync(cancellationToken);
        var tempOp = new ApiOperation { Feed = new(codec) };
        try
        {
            switch (member)
            {
                case PropertyInfo property when ApiCatalog.Writable(property):
                {
                    var indexArgs = IndexArguments(property, arguments ?? default, tempOp);
                    bool canRestore = property.GetMethod is { IsPublic: true };
                    object? previous = canRestore ? property.GetValue(instance, indexArgs) : null;
                    object? decoded = LocalFilePaths.NormalizeModel(
                        codec.Decode(value, property.PropertyType, tempOp, memberName: property.Name),
                        execution.AllowedIsoPaths);
                    property.SetValue(instance, decoded, indexArgs);
                    try
                    {
                        if (instance != null)
                            LocalFilePaths.NormalizeModel(instance, execution.AllowedIsoPaths);
                    }
                    catch
                    {
                        if (canRestore)
                        {
                            try { property.SetValue(instance, previous, indexArgs); }
                            catch { }
                        }
                        throw;
                    }
                    break;
                }
                case FieldInfo { IsLiteral: false, IsInitOnly: false } field:
                {
                    object? previous = field.GetValue(instance);
                    object? decoded = LocalFilePaths.NormalizeModel(
                        codec.Decode(value, field.FieldType, tempOp, memberName: field.Name),
                        execution.AllowedIsoPaths);
                    field.SetValue(instance, decoded);
                    try
                    {
                        if (instance != null)
                            LocalFilePaths.NormalizeModel(instance, execution.AllowedIsoPaths);
                    }
                    catch
                    {
                        try { field.SetValue(instance, previous); }
                        catch { }
                        throw;
                    }
                    break;
                }
                default: throw new ArgumentException(L.Get("Api_ReadOnlyMember"));
            }
            return ToolReply.Result(null);
        }
        finally
        {
            objects.Return(tempOp.Held);
            tempOp.Feed.Dispose();
            tempOp.Cancellation.Dispose();
            callGate?.Release();
        }
    });

    private object?[] IndexArguments(PropertyInfo property, JsonElement arguments, ApiOperation operation) => property.GetIndexParameters().Select(parameter =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(parameter.Name!, out var input)
            ? codec.Decode(input, parameter.ParameterType, operation, memberName: parameter.Name) : parameter.HasDefaultValue ? parameter.DefaultValue : throw new ArgumentException(L.Format("Api_MissingIndexerArg", parameter.Name))).ToArray();

    [McpServerTool(Name = "core_operation_status", Title = "Get Core Operation Status", ReadOnly = true, OpenWorld = false)]
    [Description("Read background operation state, final result, progress events, and pending callbacks.")]
    public Task<CallToolResult> Status(Guid operationId, int eventLimit = 30) => ToolReply.Run(() => Task.FromResult(ToolReply.Result(execution.Status(operationId, eventLimit))));

    [McpServerTool(Name = "core_operations", Title = "List Core Operations", ReadOnly = true, OpenWorld = false)]
    [Description("List active and completed Core operations in this MCP process.")]
    public CallToolResult Operations() => ToolReply.Result(new { operations = execution.List() });

    [McpServerTool(Name = "core_operation_cancel", Title = "Cancel Core Operation", Destructive = true, OpenWorld = false)]
    [Description("Signal the operation CancellationToken and pending callbacks, then check core_operation_status for final outcome.")]
    public Task<CallToolResult> Cancel(Guid operationId) => ToolReply.Run(() =>
    { execution.Cancel(operationId); return Task.FromResult(ToolReply.Result(new { cancellationRequested = true, operationId })); });

    [McpServerTool(Name = "core_callback_reply", Title = "Reply to Core Callback", Destructive = true, OpenWorld = true)]
    [Description("Submit a response value matching pendingCallbacks.returnType after consulting the user.")]
    public Task<CallToolResult> Reply(Guid operationId, Guid requestId, JsonElement value) => ToolReply.Run(() =>
    { execution.Reply(operationId, requestId, value); return Task.FromResult(ToolReply.Result(new { operationId, requestId })); });

    [McpServerTool(Name = "core_callback_prompt", Title = "Elicit User Confirmation for Core Callback", Destructive = true, OpenWorld = true)]
    [Description("Forward a pending boolean Core callback to MCP clients supporting form elicitation.")]
    public Task<CallToolResult> Prompt(Guid operationId, Guid requestId, McpServer server, CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (!execution.Get(operationId).Decisions.TryGetValue(requestId, out var decision)) throw new ArgumentException(L.Get("Exec_CallbackExpired"));
        if (decision.ReturnType != typeof(bool) || server.ClientCapabilities?.Elicitation?.Form == null)
            return ToolReply.Result(new { operationId, requestId, state = "AwaitingInput", replyWith = "core_callback_reply", decision.Arguments });
        var answer = await server.ElicitAsync(new ElicitRequestParams
        {
            Message = decision.Name + "\n" + McpJson.Serialize(decision.Arguments, RelaxedJson),
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                { ["accepted"] = new ElicitRequestParams.BooleanSchema { Description = L.Get("Exec_ElicitAcceptedDesc") } },
                Required = ["accepted"]
            }
        }, cancellationToken);
        if (answer.Action == "accept" && answer.Content?.TryGetValue("accepted", out var accepted) == true)
            execution.Reply(operationId, requestId, accepted);
        else if (answer.Action == "decline") execution.Reply(operationId, requestId, McpJson.Element(false));
        return ToolReply.Result(new { operationId, requestId, action = answer.Action });
    });

    [McpServerTool(Name = "core_operation_release", Title = "Release Finished Operation Record", Destructive = false, OpenWorld = false)]
    [Description("Remove a finished operation record. Retained Core object handles are still released separately via core_object_release.")]
    public Task<CallToolResult> Forget(Guid operationId) => ToolReply.Run(() =>
    { execution.Forget(operationId); return Task.FromResult(ToolReply.Result(new { operationId })); });

    [McpServerTool(Name = "core_objects", Title = "List Retained Core Objects", ReadOnly = true, OpenWorld = false)]
    [Description("List retained object handles, CLR types, ownership flags, and active call counts in this process.")]
    public CallToolResult Objects() => ToolReply.Result(new { objects = objects.List() });

    [McpServerTool(Name = "core_object_release", Title = "Release Core Object Handle", Destructive = true, OpenWorld = true)]
    [Description("Dispose an owned Core object handle and invalidate borrowed child handles once active calls finish.")]
    public Task<CallToolResult> Release(Guid handle) => ToolReply.Run(async () => ToolReply.Result(await objects.ReleaseAsync(handle, allowManagedCoordinators: false)));

    [McpServerTool(Name = "core_event_subscribe", Title = "Subscribe to Core Event", Destructive = false, OpenWorld = false)]
    [Description("Subscribe to a public Core event and return subscriptionId.")]
    public Task<CallToolResult> Subscribe(string apiId, Guid? target = null) => ToolReply.Run(() =>
    {
        if (catalog.Find(apiId) is not EventInfo evt) throw new ArgumentException(L.Get("Api_EventExpected"));
        policy.Demand(evt);
        requireAdministrator();
        Guid id = execution.Subscribe(evt, target);
        return Task.FromResult(ToolReply.Result(new { subscriptionId = id }));
    });

    [McpServerTool(Name = "core_event_read", Title = "Read Subscribed Core Events", ReadOnly = true, OpenWorld = false)]
    [Description("Dequeue buffered events from subscriptionId. Video subscriptions retain only the latest frame handle.")]
    public Task<CallToolResult> Events(Guid subscriptionId, int limit = 30) => ToolReply.Run(() => Task.FromResult(ToolReply.Result(execution.Events(subscriptionId, limit))));

    [McpServerTool(Name = "core_event_unsubscribe", Title = "Unsubscribe Core Event", Destructive = false, OpenWorld = false)]
    [Description("Detach the event handler and dispose any unconsumed frame leases in the subscription queue.")]
    public Task<CallToolResult> Unsubscribe(Guid subscriptionId) => ToolReply.Run(() =>
    { execution.Unsubscribe(subscriptionId); return Task.FromResult(ToolReply.Result(new { subscriptionId })); });

    [McpServerTool(Name = "core_binary_create", Title = "Create Binary Buffer Handle", Destructive = false, OpenWorld = false)]
    [Description("Store Base64 bytes in-process and return a byte[] or MemoryStream handle for binary API parameters.")]
    public Task<CallToolResult> BinaryCreate(string base64, bool stream = false, CancellationToken cancellationToken = default) => ToolReply.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (base64.Length > 16 * 1024 * 1024) throw new ArgumentException(L.Get("Api_MaxBinaryBase64"));
        using var reservation = objects.ReserveCapacity((long)base64.Length * 3 / 4);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = Convert.FromBase64String(base64);
        object value = bytes;
        if (stream) { var buffer = new MemoryStream(bytes.Length); buffer.Write(bytes); buffer.Position = 0; value = buffer; }
        return Task.FromResult(ToolReply.Result(new { handle = reservation.Commit(value, cancellationToken), length = bytes.Length }));
    });

    [McpServerTool(Name = "core_binary_read", Title = "Read Binary Handle Chunk", ReadOnly = true, OpenWorld = false)]
    [Description("Read a byte slice from a retained byte[] or seekable Stream handle as Base64.")]
    public Task<CallToolResult> BinaryRead(Guid handle, long offset = 0, int count = 65536) => ToolReply.Run(() =>
    {
        if (offset < 0 || count is < 1 or > 1048576) throw new ArgumentException(L.Get("Api_BinaryReadRange"));
        using var lease = objects.Use(handle);
        object value = lease.Value;
        byte[] output;
        long length;
        if (value is byte[] bytes)
        { length = bytes.Length; if (offset > length) throw new ArgumentException(L.Get("Api_OffsetOutOfBounds")); output = bytes.AsSpan((int)offset, (int)Math.Min(count, length - offset)).ToArray(); }
        else if (value is Stream stream && stream.CanSeek)
        {
            lock (stream)
            {
                length = stream.Length; if (offset > length) throw new ArgumentException(L.Get("Api_OffsetOutOfBounds"));
                long previous = stream.Position;
                try { stream.Position = offset; output = new byte[Math.Min((long)count, length - offset)]; stream.ReadExactly(output); }
                finally { stream.Position = previous; }
            }
        }
        else throw new ArgumentException(L.Get("Api_ByteArrayOrStreamExpected"));
        return Task.FromResult(ToolReply.Result(new { offset, length, count = output.Length, base64 = Convert.ToBase64String(output), end = offset + output.Length == length }));
    });

    [McpServerTool(Name = "core_image_read", Title = "Render Core Frame or Screenshot", ReadOnly = true, OpenWorld = false)]
    [Description("Encode a retained ConsoleFrame or VmScreenshotImage handle into an MCP image block.")]
    public Task<CallToolResult> Image(Guid handle) => ToolReply.Run(() =>
    {
        using var lease = objects.Use(handle);
        object value = lease.Value;
        byte[] encoded;
        string mime;
        if (value is VmScreenshotImage screenshot) { encoded = screenshot.EncodeJpeg(); mime = "image/jpeg"; }
        else if (value is ConsoleFrame frame)
        {
            encoded = ExHyperV.Infrastructure.Interop.WindowsImageCodec.PngFromBgra32(frame.CopyPixels(), frame.Width, frame.Height, frame.Stride);
            mime = "image/png";
        }
        else throw new ArgumentException(L.Get("Api_ImageHandleExpected"));
        return Task.FromResult(new CallToolResult { Content = [ImageContentBlock.FromBytes(encoded, mime)] });
    });

    [McpServerTool(Name = "core_api_guide", Title = "Read Core API Guide", ReadOnly = true, OpenWorld = false)]
    [Description("Read or search the embedded Core API Markdown reference by line range.")]
    public CallToolResult Guide(string? search = null, int startLine = 1, int lineCount = 100)
    {
        if (startLine < 1 || lineCount is < 1 or > 300) return ToolReply.Error(L.Get("Api_GuideRange"));
        var lines = catalog.Guide.Split('\n');
        if (!string.IsNullOrWhiteSpace(search)) return ToolReply.Result(new { totalLines = lines.Length, matches = lines.Select((line, index) => new { line = index + 1, text = line.TrimEnd('\r') }).Where(item => item.line >= startLine && item.text.Contains(search, StringComparison.OrdinalIgnoreCase)).Take(lineCount) });
        return ToolReply.Result(new { totalLines = lines.Length, startLine, text = string.Join('\n', lines.Skip(startLine - 1).Take(lineCount)) });
    }
}

internal static class JsonElementExtensions
{
    internal static JsonElement CloneOrDefault(this JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? default : value.Clone();
}
