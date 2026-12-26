using System.Collections.Concurrent;
using System.Text.Json;
using ExHyperV.Server.Localization;

namespace ExHyperV.Server.Hosting;

internal static class OpenApiDocument
{
    private static readonly object Text = new { type = "string" };
    private static readonly object Id = new { type = "string", format = "uuid" };
    private static readonly object Time = new { type = "string", format = "date-time" };
    private static readonly object Flag = new { type = "boolean" };
    private static readonly object Number = new { type = "integer" };
    private static readonly object Any = new Dictionary<string, object>();
    private static readonly object Map = new { type = "object", additionalProperties = true };

    private static object ArrayOf(object items) => new { type = "array", items };
    private static object Ref(string name) => new Dictionary<string, string> { ["$ref"] = "#/components/schemas/" + name };
    private static object Shape(params (string Key, object Schema)[] fields)
    {
        var shape = new Dictionary<string, object> { ["type"] = "object",
            ["properties"] = fields.ToDictionary(f => f.Key.TrimEnd('?'), f => f.Schema) };
        var required = fields.Where(f => !f.Key.EndsWith('?')).Select(f => f.Key).ToArray();
        if (required.Length > 0) shape["required"] = required;
        return shape;
    }

    private static object Query(string name, object schema, bool required = false) => new { name, @in = "query", required, schema };
    private static object Content(string media, object schema) => new Dictionary<string, object> { [media] = new { schema } };

    private static JsonElement Build()
    {
        var schemas = new Dictionary<string, object>
        {
            ["Health"] = Shape(("status", Text), ("version", Text), ("authRequired", Flag)),
            ["ServerInfo"] = Shape(("version", Text), ("isAdministrator", Flag), ("authenticationMode", Text), ("readOnly", Flag),
                ("toolsets", ArrayOf(Text)), ("url", Text), ("contractFingerprint", Text), ("contractReviewed", Flag), ("osArchitecture", Text), ("processId", Number),
                ("supportedConsoleEncodings", ArrayOf(Text)), ("h264HardwareAvailable", Flag), ("h264VideoProcessorAvailable", Flag), ("h264VideoProcessorStatus", Text), ("consoleBackends", ArrayOf(Text)),
                ("consoleProtocolVersions", ArrayOf(Number)),
                ("consoleCapabilities", Shape(("scopedTickets", Flag), ("viewOnly", Flag), ("dirtyRegions", Flag), ("moveRegions", Flag),
                    ("independentCursor", Flag), ("displayModes", Flag)))),
            ["ExtensionModule"] = Shape(("slotId", Text), ("name", Text), ("description", Text), ("version", Text),
                ("service", Text), ("authorization", Text), ("capabilities", ArrayOf(Text)), ("restricted", ArrayOf(Text)),
                ("diagnosticId?", Text), ("iconHash?", Text)),
            ["Login"] = new { oneOf = new[] { Shape(("password", Text), ("clientName?", Text)), Shape(("token", Text), ("clientName?", Text)) } },
            ["Session"] = Shape(("sessionId", Id), ("expiresAt", Time), ("clientName", Text)),
            ["LoginReply"] = Shape(("sessionId", Id), ("expiresAt", Time), ("clientName", Text), ("token", Text)),
            ["Rights"] = ArrayOf(new { type = "string", @enum = new[] { "Watch", "Control", "AudioOutput", "AudioInput", "Clipboard", "DisplayMode" } }),
            ["ScopedTicket"] = Shape(("vmId", Id), ("channel", new { type = "string", @enum = new[] { "console" } }),
                ("backendId", Text), ("requestedRights", Ref("Rights")), ("viewerContextId?", Text)),
            ["Mode"] = Shape(("id", Text), ("width", Number), ("height", Number), ("refreshNumerator", Number), ("refreshDenominator", Number)),
            ["Stage"] = Shape(("rawCode", Number), ("code", Number)),
            ["Extension"] = Shape(("version", Number), ("host", Ref("Stage")), ("authorization", Ref("Stage")),
                ("guest", Ref("Stage")), ("transport", Ref("Stage")), ("transportKind", Number), ("surfaceEpoch", Number),
                ("supported", Number), ("granted", Number), ("control", Shape(("canView", Flag), ("hasControl", Flag), ("generation", Number))),
                ("availableActions", ArrayOf(Number)), ("reason?", Text), ("diagnosticId?", Text)),
            ["Ticket"] = Shape(("ticket", Text), ("expiresAt", Time)),
            ["Call"] = Shape(("apiId", Text), ("targetObjectId?", Id), ("arguments?", Map), ("background?", Flag), ("retainResult?", Flag),
                ("typeArguments?", ArrayOf(Text)), ("methodArguments?", ArrayOf(Text))),
            ["Get"] = Shape(("apiId", Text), ("targetObjectId?", Id), ("arguments?", Map), ("typeArguments?", ArrayOf(Text))),
            ["Set"] = Shape(("apiId", Text), ("targetObjectId?", Id), ("arguments?", Map), ("typeArguments?", ArrayOf(Text)), ("value", Any)),
            ["Summary"] = Shape(("apiId", Text), ("name", Text), ("type", Text), ("kind", Text), ("description", Text),
                ("category", Text), ("group", Text), ("readOnly", Flag), ("auxiliary", Flag)),
            ["Description"] = new { allOf = new[] { Ref("Summary"), Shape(("parameters", ArrayOf(Map)), ("inputSchema", Map), ("valueSchema", Map),
                ("fieldModification", new { type = "object", nullable = true }), ("exceptions", new { type = "array", items = Map, nullable = true })) } },
            ["Result"] = Shape(("success", Flag), ("result", Any), ("errorKind", new { type = "string", nullable = true }), ("error", new { type = "string", nullable = true })),
            ["EventBatch"] = Shape(("events", ArrayOf(Shape(("sequence", Number), ("time", Time), ("name", Text),
                ("requestId", new { type = "string", format = "uuid", nullable = true }), ("arguments", ArrayOf(Any))))),
                ("dropped", Number), ("remaining", Number), ("resourceLimitReached", Flag)),
            ["Operation"] = Shape(("operationId", Id), ("state", Text), ("createdAt", Time),
                ("completedAt", new { type = "string", format = "date-time", nullable = true }), ("cancellationRequested", Flag)),
            ["Error"] = Shape(("error", Text))
        };
        var paths = new Dictionary<string, Dictionary<string, object>>();
        void Route(string verb, string path, string summary, object? result = null, object? input = null,
            object[]? queries = null, bool anonymous = false, string media = "application/json", bool background = false, bool optionalBody = false)
        {
            List<object> parameters = [..queries ?? []];
            foreach (var segment in path.Split('/').Where(part => part.StartsWith('{')))
                parameters.Add(new { name = segment.Trim('{', '}'), @in = "path", required = true, schema = segment is "{slot}" or "{hash}" ? Text : Id });
            var responses = new Dictionary<string, object>();
            if (result == null) responses["204"] = new { description = L.Get("OpenApi_Resp_Completed") };
            else responses["200"] = new { description = L.Get("OpenApi_Resp_Completed"), content = Content(media, result) };
            if (background) responses["202"] = new { description = L.Get("OpenApi_Resp_Queued"), content = Content("application/json", Shape(("operationId", Id))) };
            if (path.StartsWith("/binaries/"))
            {
                var file = new { schema = new { type = "string", format = "binary" } };
                responses["200"] = new { description = L.Get("OpenApi_Resp_Binary"), content = new Dictionary<string, object>
                    { ["application/octet-stream"] = file, ["image/png"] = file, ["image/jpeg"] = file } };
            }
            if (path == "/auth/login") responses["429"] = new { description = L.Get("OpenApi_Resp_LoginLimited") };
            responses["default"] = new { description = L.Get("OpenApi_Resp_DefaultError"), content = Content("application/json", Ref("Error")) };
            var operation = new Dictionary<string, object> { ["summary"] = summary, ["parameters"] = parameters, ["responses"] = responses };
            if (input != null) operation["requestBody"] = new { required = !optionalBody, content = Content("application/json", input) };
            if (anonymous) operation["security"] = Array.Empty<object>();
            bool socket = path.StartsWith("/ws/", StringComparison.Ordinal);
            if (socket)
            {
                responses.Remove("204");
                responses["101"] = new { description = L.Get("OpenApi_Resp_WsUpgraded") };
                parameters.Add(Query("ticket", Text));
                operation["security"] = new object[] { new { bearer = Array.Empty<string>() }, new { wsTicket = Array.Empty<string>() } };
            }
            string full = socket ? path : "/api/v1" + path;
            if (!paths.TryGetValue(full, out var methods)) paths[full] = methods = [];
            methods.Add(verb, operation);
        }
        Route("get", "/health", L.Get("OpenApi_GetHealth"), Ref("Health"), anonymous: true);
        Route("get", "/server/info", L.Get("OpenApi_GetServerInfo"), Ref("ServerInfo"));
        Route("get", "/extensions", L.Get("OpenApi_GetExtensions"),
            Shape(("revision", Number), ("modules", ArrayOf(Ref("ExtensionModule")))), queries: [Query("language", Text)]);
        Route("get", "/extensions/{slot}/icon/{hash}", L.Get("OpenApi_GetExtensionIcon"), new { type = "string", format = "binary" }, media: "image/png");
        Route("get", "/openapi.json", L.Get("OpenApi_GetOpenApi"), Map);
        Route("get", "/meta/guide", L.Get("OpenApi_GetMetaGuide"), Text, media: "text/markdown");
        Route("get", "/meta/field-help", L.Get("OpenApi_GetMetaFieldHelp"), Map);
        Route("post", "/auth/login", L.Get("OpenApi_PostLogin"), Ref("LoginReply"), Ref("Login"), anonymous: true);
        Route("get", "/auth/sessions", L.Get("OpenApi_GetSessions"), Shape(("sessions", ArrayOf(Ref("Session")))));
        Route("delete", "/auth/sessions/{sessionId}", L.Get("OpenApi_DeleteSession"));
        Route("post", "/auth/logout", L.Get("OpenApi_PostLogout"));
        Route("post", "/auth/password", L.Get("OpenApi_PostPassword"), input: Shape(("password", Text), ("currentPassword?", Text), ("token?", Text)));
        Route("post", "/auth/ws-ticket", L.Get("OpenApi_PostWsTicket"), Ref("Ticket"),
            new { oneOf = new object[] { new { type = "object", maxProperties = 0 }, Ref("ScopedTicket") } }, optionalBody: true);
        Route("get", "/vms/{vmId}/console/backends", L.Get("OpenApi_GetConsoleBackends"), Shape(("vmId", Id),
            ("backends", ArrayOf(Shape(("backendId", Text), ("rights", Ref("Rights")), ("extension?", Ref("Extension")), ("modes", ArrayOf(Ref("Mode"))))))));
        const string devicePath = "/vms/{vmId}/console/devices/";
        var deviceId = new { type = "string", pattern = "^[A-Fa-f0-9]{64}$" };
        var devices = Shape(("canChange", Flag), ("items", ArrayOf(Shape(("id", deviceId), ("label", Text), ("active", Flag)))));
        var selection = Shape(("id", deviceId));
        Route("get", devicePath + "display", L.Get("OpenApi_GetDeviceDisplay"), devices);
        Route("post", devicePath + "display/apply", L.Get("OpenApi_PostDeviceDisplayApply"), devices, selection);
        Route("get", devicePath + "transport", L.Get("OpenApi_GetDeviceTransport"), devices);
        Route("post", devicePath + "transport/apply", L.Get("OpenApi_PostDeviceTransportApply"), devices, selection);
        Route("get", devicePath + "camera", L.Get("OpenApi_GetDeviceCamera"), devices);
        Route("post", devicePath + "camera/start", L.Get("OpenApi_PostDeviceCameraStart"), devices, selection);
        Route("post", devicePath + "camera/startFile", L.Get("OpenApi_PostDeviceCameraStartFile"), devices, Shape(("path?", Text)));
        Route("post", devicePath + "camera/stop", L.Get("OpenApi_PostDeviceCameraStop"), devices, selection);
        Route("get", devicePath + "usb", L.Get("OpenApi_GetDeviceUsb"), devices);
        Route("post", devicePath + "usb/assign", L.Get("OpenApi_PostDeviceUsbAssign"), devices, selection);
        Route("post", devicePath + "usb/return", L.Get("OpenApi_PostDeviceUsbReturn"), devices, selection);
        Route("post", devicePath + "usb/recover", L.Get("OpenApi_PostDeviceUsbRecover"), devices, selection);
        var guestTools = Shape(("available", Flag), ("mounted", Flag), ("canChange", Flag));
        Route("get", "/vms/{vmId}/console/guest-tools", L.Get("OpenApi_GetConsoleGuestTools"), guestTools);
        Route("post", "/vms/{vmId}/console/guest-tools/mount", L.Get("OpenApi_PostConsoleGuestToolsMount"), guestTools);
        Route("post", "/vms/{vmId}/console/guest-tools/eject", L.Get("OpenApi_PostConsoleGuestToolsEject"), guestTools);
        Route("get", "/host/fs", L.Get("OpenApi_GetHostFs"),
            Shape(("currentPath", Text), ("parentPath", Text), ("truncated", Flag), ("entries", ArrayOf(Shape(("name", Text), ("fullPath", Text), ("isDirectory", Flag), ("kind", Text))))),
            queries: [Query("path", Text), Query("kind", Text), Query("ext", Text)]);
        Route("post", "/vms/{vmId}/vtpm/guardian-cert/export", L.Get("OpenApi_PostVtpmExportCert"),
            Shape(("fileName", Text), ("xmlContent", Text)));
        Route("post", "/vms/{vmId}/vtpm/grant-host", L.Get("OpenApi_PostVtpmGrantHost"),
            Shape(("success", Flag)), Shape(("xmlContent?", Text), ("hostPath?", Text), ("password?", Text), ("metadataPath?", Text)));
        var gpuQuotaItem = Shape(("deviceRef", Text), ("vendor?", Text), ("computePercent?", Number), ("memoryMiB?", Number),
            ("sharedMemoryMiB?", Number), ("maxEncodeSessions?", Number), ("maxDecodeSessions?", Number),
            ("maxNvencSessions?", Number), ("utilDisplayMode?", Text));
        var gpuQuotaOutcome = Shape(("outcome", Text), ("authorization", Text), ("previousQuotaDetected", Flag),
            ("deployedCount", Number), ("restoredCount", Number), ("verifiedSha256", Flag),
            ("diagnosticId?", Text), ("message?", Text));
        var gpuQuotaResult = Shape(("success", Flag), ("errorKind", new { type = "string", nullable = true }),
            ("error", new { type = "string", nullable = true }), ("result", new { allOf = new[] { gpuQuotaOutcome }, nullable = true }));
        Route("post", "/vms/{vmId}/gpu/quota/apply", L.Get("OpenApi_PostGpuQuotaApply"),
            gpuQuotaResult, Shape(("partitionId?", Text), ("quotas", ArrayOf(gpuQuotaItem))));
        Route("post", "/vms/{vmId}/gpu/quota/remove", L.Get("OpenApi_PostGpuQuotaRemove"),
            gpuQuotaResult, Shape(("partitionId?", Text)));
        var gpuCountersRequest = Shape(("partitionId?", new { type = "string", maxLength = 64, nullable = true }));
        var gpuCountersOutcome = Shape(("outcome", Text), ("authorization", Text), ("guestBuild", Number),
            ("guestArch", Text), ("installed", Flag), ("originalBackedUp", Flag), ("diagnosticId?", Text), ("message?", Text));
        var gpuCountersResult = Shape(("success", Flag), ("errorKind", new { type = "string", nullable = true }),
            ("error", new { type = "string", nullable = true }), ("result", new { allOf = new[] { gpuCountersOutcome }, nullable = true }));
        Route("post", "/vms/{vmId}/gpu/counters/apply", L.Get("OpenApi_PostGpuCountersApply"),
            gpuCountersResult, gpuCountersRequest, optionalBody: true);
        Route("post", "/vms/{vmId}/gpu/counters/remove", L.Get("OpenApi_PostGpuCountersRemove"),
            gpuCountersResult, gpuCountersRequest, optionalBody: true);
        Route("post", "/vms/{vmId}/gpu/counters/inspect", L.Get("OpenApi_PostGpuCountersInspect"),
            gpuCountersResult, gpuCountersRequest, optionalBody: true);
        Route("get", "/core/catalog", L.Get("OpenApi_GetCoreCatalog"), Shape(("total", Number), ("offset", Number), ("limit", Number), ("entries", ArrayOf(Ref("Summary")))),
            queries: [Query("search", Text), Query("group", Text), Query("kind", Text), Query("includeAuxiliary", Flag), Query("readOnlyOnly", Flag),
                Query("limit", new { type = "integer", minimum = 1, maximum = 100, @default = 30 }), Query("offset", new { type = "integer", minimum = 0, @default = 0 })]);
        Route("get", "/core/describe", L.Get("OpenApi_GetCoreDescribe"), Ref("Description"), queries: [Query("apiId", Text, true)]);
        Route("post", "/core/call", L.Get("OpenApi_PostCoreCall"), new { allOf = new[] { Ref("Result"), Shape(("operationId", Id)) } }, Ref("Call"), background: true);
        Route("post", "/core/get", L.Get("OpenApi_PostCoreGet"), Shape(("value", Any)), Ref("Get"));
        Route("post", "/core/set", L.Get("OpenApi_PostCoreSet"), Shape(("success", Flag)), Ref("Set"));
        Route("get", "/objects", L.Get("OpenApi_GetObjects"), Shape(("objects", ArrayOf(Shape(("handle", Id), ("type", Text), ("owned", Flag), ("activeCalls", Number))))));
        Route("delete", "/objects/{objectId}", L.Get("OpenApi_DeleteObject"), Shape(("handle", Id), ("success", Flag)));
        Route("get", "/operations", L.Get("OpenApi_GetOperations"), Shape(("operations", ArrayOf(Ref("Operation")))));
        Route("get", "/operations/{operationId}", L.Get("OpenApi_GetOperation"), new { allOf = new[] { Ref("Operation"),
            Shape(("result", Any), ("events", Ref("EventBatch")), ("pendingCallbacks", ArrayOf(Shape(("requestId", Id), ("name", Text), ("arguments", ArrayOf(Any)), ("returnType", Text))))) } },
            queries: [Query("eventLimit", Number)]);
        Route("post", "/operations/{operationId}/cancel", L.Get("OpenApi_PostOperationCancel"), Shape(("operationId", Id), ("cancellationRequested", Flag)));
        Route("post", "/operations/{operationId}/reply", L.Get("OpenApi_PostOperationReply"), input: Shape(("requestId", Id), ("value", Any)));
        Route("delete", "/operations/{operationId}", L.Get("OpenApi_DeleteOperation"));
        Route("post", "/events/subscribe", L.Get("OpenApi_PostEventsSubscribe"), Shape(("subscriptionId", Id)), Shape(("apiId", Text), ("targetObjectId?", Id)));
        Route("get", "/events/{subscriptionId}", L.Get("OpenApi_GetEvents"), Ref("EventBatch"), queries: [Query("limit", Number)]);
        Route("delete", "/events/{subscriptionId}", L.Get("OpenApi_DeleteEvents"));
        Route("get", "/binaries/{objectId}", L.Get("OpenApi_GetBinary"), Any);
        Route("get", "/ws/v1/events", L.Get("OpenApi_WsEvents"));
        Route("get", "/ws/v1/telemetry", L.Get("OpenApi_WsTelemetry"));
        Route("get", "/ws/v1/console/{vmId}", L.Get("OpenApi_WsConsoleV1"),
            queries: [Query("backend", Text), Query("width", Number), Query("height", Number), Query("desktopScale", Number),
                Query("connectTimeoutMs", Number), Query("frameEncoding", Text), Query("hostCursor", Flag),
                Query("clipboard", Flag), Query("audioOutput", Flag), Query("audioInput", Flag)]);
        Route("get", "/ws/v2/console/{vmId}", L.Get("OpenApi_WsConsoleV2"), queries: [Query("backend", Text),
            Query("requiredFeatures", Number), Query("frameEncoding", Text), Query("hostCursor", Flag), Query("width", Number),
            Query("height", Number), Query("desktopScale", Number), Query("connectTimeoutMs", Number), Query("audioInput", Flag),
            Query("audioOutput", Flag), Query("clipboard", Flag)]);
        var v2 = (Dictionary<string, object>)paths["/ws/v2/console/{vmId}"]["get"];
        v2["security"] = new[] { new { wsTicket = Array.Empty<string>() } };
        v2["x-console-wire"] = new {
            extension = "Discrete backends accept setMode(id). RDP desktop dimensions and scale are restricted to built-in backends.",
            byteOrder = "little-endian", requiredFeatures = 0, legacyVideoHeader = 34, audioHeader = 18,
            regions = "EX type=4 flags:u8 format=0 version=2 total:u32 seq:i64 base:i64 w:u16 h:u16 dirty:u16 moves:u16 header:u32 required:u16",
            records = "Dirty x,y,w,h and move sx,sy,x,y,w,h are u16. Copy all move sources from the base before applying dirty BGRA rows.",
            commands = new[] { "displayed(sequence)", "takeControl(generation)", "setMode(id)", "setQuality(quality)", "setEncoding(encoding)", "captureFrame",
                "key", "keys", "pause", "releaseAllInputs", "syncKeyboard", "pointer", "click", "resize", "clipboard" },
            input = "Mutating commands require generation and increasing inputSequence. Microphone packets prefix the v1 packet with two i64 values in that order.",
            messages = new[] { "state", "control(hasControl,canTake,generation)", "capabilities(modes)", "cursor", "cursorState(state)",
                "displayMode(result)", "transport(transportKind,surfaceEpoch)", "clipboard", "resizeRejected", "encodingChanged", "error" }
        };
        return ServerJson.SerializeToElement(new { openapi = "3.0.3", info = new { title = "ExHyperV.Server", version = Program.Version }, paths,
            security = new[] { new { bearer = Array.Empty<string>() } },
            components = new { schemas, securitySchemes = new { wsTicket = new { type = "apiKey", @in = "query", name = "ticket" }, bearer = new { type = "http", scheme = "bearer",
                description = L.Get("OpenApi_BearerDescription") } } } });
    }

    private static readonly ConcurrentDictionary<string, JsonElement> Cache = new(StringComparer.Ordinal);
    internal static JsonElement GetDocument() => Cache.GetOrAdd(L.CurrentLanguageCode, _ => Build());
    internal static JsonElement Document => GetDocument();
}
