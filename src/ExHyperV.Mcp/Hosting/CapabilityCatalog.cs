using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Hosting;

// Only project already authorized tools. A route never resolves a method or constructs
// a second server. The original tool owns validation, receipts, media and cancellation.
internal sealed class CapabilityCatalog
{
    private const string Search = "capability_search";
    private const string Query = "capability_query";
    private const string Cleanup = "capability_cleanup";
    private const string Execute = "capability_execute";
    private readonly Dictionary<string, Entry> entries;

    private sealed record Entry(ToolRegistry.Definition Source, string Route)
    {
        internal McpServerTool Tool => Source.Tool;
        internal Tool Definition => Tool.ProtocolTool;
        internal string Name => Source.Name;
        internal string? Title => L.ToolTitle(Name, Source.Title);
        private readonly Lazy<string> searchText = new(() => L.SearchText(Source.Name, CultureInfo.InvariantCulture)
            + " " + L.SearchText(Source.Name, CultureInfo.GetCultureInfo("zh-CN")));
        internal string SearchText => searchText.Value;
        // Keep generic Core calls nested because "arguments" is also a Core parameter.
        internal string Layout => Route == Name ? "direct" :
            Route == Execute && !Definition.InputSchema.GetProperty("properties").TryGetProperty("arguments", out _)
                && !Definition.InputSchema.GetProperty("properties").TryGetProperty("tool", out _)
                && !Definition.InputSchema.GetProperty("properties").TryGetProperty("writeKey", out _) ? "flat" : "nested";
    }

    private static bool FrequentQuery(string name) => name is
        "vm_query" or "vm_memory_get" or "vm_processor_get" or "vm_checkpoint_list" or "host_system_info";

    private CapabilityCatalog(McpLaunchOptions launch)
    {
        entries = launch.Definitions.Select(tool =>
        {
            string name = tool.Name;
            bool direct = name is "vm_inspect" or "host_hyperv_status" or "server_info" or "server_requests"
                || FrequentQuery(name)
                || launch.Tools != null && !tool.ReadOnly;
            string route = direct ? name : ToolRegistry.IsCleanup(name) ? Cleanup : tool.ReadOnly ? Query : Execute;
            if ((launch.ReadOnly || launch.Tools != null) && route == Execute) throw new InvalidOperationException(L.Get("Access_Denied"));
            return new Entry(tool, route);
        }).ToDictionary(e => e.Name, StringComparer.Ordinal);
    }

    internal static IReadOnlyList<McpServerTool> Expose(McpLaunchOptions launch)
    {
        var catalog = new CapabilityCatalog(launch);
        var list = catalog.entries.Values.Where(e => e.Route == e.Name).Select(e => e.Tool).ToList();
        list.Add(new Gateway(catalog, Search));
        foreach (string route in new[] { Query, Cleanup, Execute })
            if (catalog.entries.Values.Any(e => e.Route == route)) list.Add(new Gateway(catalog, route));
        return list.OrderBy(t => t.ProtocolTool.Name, StringComparer.Ordinal).ToArray();
    }

    private static JsonObject Field(string key, string type = "string") => new()
    {
        ["type"] = type, ["description"] = L.Get("Access_" + key)
    };

    private static Tool Describe(string route)
    {
        bool search = route == Search;
        var fields = search ? new JsonObject
        {
            ["query"] = Field("Query"),
            ["group"] = Field("Group"),
            ["offset"] = Field("Offset", "integer")
        } : new JsonObject
        {
            ["tool"] = Field("Tool"),
            ["arguments"] = Field(route == Execute ? "WriteArguments" : "Arguments", "object")
        };
        if (route == Execute)
        {
            fields["writeKey"] = Field("WriteKey");
            fields["writeKey"]!["maxLength"] = 128;
        }
        if (search)
        {
            fields["group"]!["enum"] = new JsonArray("vm", "host", "devices", "console", "core", "server", "guest", "api");
            fields["offset"]!["minimum"] = 0;
            fields["query"]!["maxLength"] = 160;
        }
        var input = new JsonObject
        {
            ["type"] = "object", ["properties"] = fields, ["additionalProperties"] = route == Execute,
            ["required"] = search ? new JsonArray() : new JsonArray("tool")
        };
        return new Tool
        {
            Name = route, Title = L.Get($"Tool_{route}_Title"), Description = L.Get($"Tool_{route}_Desc"),
            Annotations = new() { ReadOnlyHint = route is Search or Query, DestructiveHint = route is Execute or Cleanup, OpenWorldHint = !search },
            InputSchema = McpJson.Element(input), OutputSchema = McpJson.Element(ToolRegistry.OutputSchema(route))
        };
    }

    private static (int Matched, int Score) Rank(Entry e, string[] terms)
    {
        int matched = 0, score = 0;
        foreach (string term in terms)
        {
            if (e.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) { matched++; score += 10; }
            else if (term.Contains('_')) return (-1, -1);
            else if (e.Title?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) { matched++; score += 6; }
            else if (e.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase)) { matched++; score += 2; }
        }
        return (matched, score);
    }

    // Keep both search paths bounded. Exact lookups always return the entire schema.
    private const int SchemaBudget = 6144;
    private static JsonElement? TakeSchema(Entry entry, ref int remaining)
    {
        if (remaining == 0) return null;
        var schema = entry.Definition.InputSchema;
        int size = System.Text.Encoding.UTF8.GetByteCount(schema.GetRawText());
        if (size > remaining) return null;
        remaining -= size;
        return schema;
    }

    private CallToolResult Find(string query, string? group, int offset, IServiceProvider? services)
    {
        if (query.Length > 160 || offset < 0 || group is not (null or "vm" or "host" or "devices" or "console" or "core" or "server" or "guest" or "api"))
            return ToolReply.Error(L.Get("Access_InvalidSearch"));
        const int limit = 6;
        (CallToolResult Reply, int Total, int BestMatched) BuildApiPage()
        {
            if (!entries.ContainsKey("core_api_list")) return (ToolReply.Error(L.Get("Access_Denied")), 0, 0);
            var (page, total, bestMatched) = services!.GetRequiredService<ApiTools>().SearchForCatalog(query, offset: offset, limit: limit);
            if (page.IsError == true || page.StructuredContent is not { } data) return (page, 0, 0);
            var methods = JsonNode.Parse(data.GetRawText())!.AsObject();
            int budget = SchemaBudget;
            foreach (var item in methods["entries"]!.AsArray())
            {
                var method = item!.AsObject();
                string? selected = (method["recommendedTool"] ?? method["invokeTool"])?.GetValue<string>();
                if (selected == null || !entries.TryGetValue(selected, out var target)) continue;
                method["tool"] = selected;
                method["via"] = target.Route;
                method["layout"] = target.Layout;
                if (method["recommendedTool"] != null && TakeSchema(target, ref budget) is { } schema)
                    method["inputSchema"] = JsonNode.Parse(schema.GetRawText());
            }
            return (ToolReply.Result(new { group = "api", page = methods, hint = L.Get("Access_ApiHint") }), total, bestMatched);
        }
        if (group == "api") return BuildApiPage().Reply;
        if (entries.TryGetValue(query, out var exact) && (group == null || group == ToolRegistry.Group(query)))
            return ToolReply.Result(new
            {
                tool = exact.Name, via = exact.Route, layout = exact.Layout, exact.Definition.Description, exact.Definition.InputSchema,
                readOnly = exact.Definition.Annotations?.ReadOnlyHint == true
            });
        string[] terms = query.Split([' ', '\t', '-', '.', '/', ','], StringSplitOptions.RemoveEmptyEntries);
        var preferred = CapabilityIntent.Preferred(query);
        var scored = entries.Values.Where(e => group == null || ToolRegistry.Group(e.Name) == group)
            .Select(e =>
            {
                if (e.Name == preferred) return (entry: e, matched: terms.Length + 1, score: int.MaxValue);
                var (matched, score) = Rank(e, terms);
                return (entry: e, matched, score);
            })
            .ToArray();

        Entry[] hits;
        if (terms.Length == 0)
        {
            hits = scored.OrderBy(x => x.entry.Name, StringComparer.Ordinal).Select(x => x.entry).ToArray();
        }
        else
        {
            var fullHits = scored.Where(x => x.matched >= terms.Length && x.score >= 0)
                .OrderByDescending(x => x.score).ThenBy(x => x.entry.Name, StringComparer.Ordinal)
                .Select(x => x.entry).ToArray();
            var partialToolHits = terms.Length > 1
                ? scored.Where(x => x.matched > 0 && x.score >= 0 && x.entry.Name != "core_api_list")
                    .OrderByDescending(x => x.matched).ThenByDescending(x => x.score).ThenBy(x => x.entry.Name, StringComparer.Ordinal)
                    .ToArray()
                : [];
            bool onlyMetaOrEmpty = fullHits.Length == 0 || (fullHits.Length == 1 && fullHits[0].Name == "core_api_list");
            if (onlyMetaOrEmpty && group == null && query.Length > 0 && !query.Contains('_')
                && entries.ContainsKey("core_api_list"))
            {
                var (apiReply, apiTotal, apiBestMatched) = BuildApiPage();
                int bestToolMatched = partialToolHits.Length > 0 ? partialToolHits[0].matched : 0;
                if (apiTotal > 0 && apiBestMatched >= bestToolMatched) return apiReply;
                if (partialToolHits.Length > 0) hits = partialToolHits.Select(x => x.entry).ToArray();
                else if (fullHits.Length > 0) hits = fullHits;
                else return apiReply;
            }
            else if (fullHits.Length > 0)
            {
                hits = fullHits;
            }
            else
            {
                hits = partialToolHits.Select(x => x.entry).ToArray();
            }
        }

        // Include complete schemas for focused searches without flooding broad directory pages.
        int remaining = query.Length == 0 ? 0 : SchemaBudget;
        var matches = new List<object>();
        foreach (var hit in hits.Skip(offset).Take(limit))
        {
            bool readOnly = hit.Source.ReadOnly;
            if (TakeSchema(hit, ref remaining) is { } schema)
            {
                matches.Add(new { tool = hit.Name, via = hit.Route, layout = hit.Layout, title = hit.Title, readOnly, inputSchema = schema });
            }
            else matches.Add(new { tool = hit.Name, via = hit.Route, layout = hit.Layout, title = hit.Title, readOnly });
        }
        return ToolReply.Result(new
        {
            total = hits.Length, offset, limit,
            entries = matches,
            hint = hits.Length == 0 && entries.ContainsKey("core_api_list") ? L.Get("Access_TryApi") : L.Get("Access_Exact")
        });
    }

    private sealed class Gateway(CapabilityCatalog catalog, string route) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => Array.Empty<object>();
        public override Tool ProtocolTool { get; } = Describe(route);

        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            var original = request.Params;
            if (original is null) return Fail("Access_InvalidArgs");
            IDictionary<string, JsonElement> args = original.Arguments ?? new Dictionary<string, JsonElement>();
            CallToolResult Fail(string key) => ToolReply.Normalize(ToolReply.Error(L.Get(key)));
            if (route != Execute && args.Keys.Any(k => !ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty(k, out _)))
                return Fail("Access_InvalidArgs");
            if (route == Search)
            {
                if (args.TryGetValue("query", out var q) && (q.ValueKind != JsonValueKind.String || q.GetString()!.Length > 160) ||
                    args.TryGetValue("group", out var g) && g.ValueKind != JsonValueKind.String ||
                    args.TryGetValue("offset", out var o) && (o.ValueKind != JsonValueKind.Number || !o.TryGetInt32(out _)))
                    return Fail("Access_InvalidSearch");
                var result = await ToolReply.Run(() => Task.FromResult(catalog.Find(
                    args.TryGetValue("query", out var query) ? query.GetString()!.Trim() : "",
                    args.TryGetValue("group", out var group) ? group.GetString() : null,
                    args.TryGetValue("offset", out var offset) ? offset.GetInt32() : 0, request.Services)));
                return ToolReply.Normalize(result);
            }

            if (!args.TryGetValue("tool", out var t) || t.ValueKind != JsonValueKind.String ||
                !catalog.entries.TryGetValue(t.GetString()!, out var target) || target.Route != route)
                return Fail("Access_Denied");
            var supplied = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var fields = target.Definition.InputSchema.GetProperty("properties");
            if (args.TryGetValue("arguments", out var input))
            {
                // Reject conflicting envelope and top-level values before journaling.
                if (args.Count != 2 || input.ValueKind != JsonValueKind.Object) return Fail("Access_InvalidArgs");
                foreach (var pair in input.EnumerateObject())
                {
                    string key = ToolRegistry.CanonicalField(target.Name, pair.Name);
                    if (!fields.TryGetProperty(key, out _) || !supplied.TryAdd(key, pair.Value.Clone()))
                        return Fail("Access_InvalidArgs");
                }
            }
            else if (args.Count > 1)
            {
                if (target.Layout != "flat") return Fail("Access_InvalidArgs");
                foreach (var pair in args)
                {
                    if (pair.Key == "tool") continue;
                    // Keep the retry key after the operation and VM in sorted approval previews.
                    // Canonicalize before dispatch so old and new clients share the same receipt.
                    string key = pair.Key == "writeKey" ? "requestKey" : ToolRegistry.CanonicalField(target.Name, pair.Key);
                    if (!fields.TryGetProperty(key, out _) || !supplied.TryAdd(key, pair.Value.Clone()))
                        return Fail("Access_InvalidArgs");
                }
            }
            if (target.Definition.InputSchema.TryGetProperty("required", out var required) &&
                required.EnumerateArray().Any(p => !supplied.ContainsKey(p.GetString()!))) return Fail("Access_InvalidArgs");
            // A journaled operation can outlive the caller. Give it its own bound parameters.
            var nested = new RequestContext<CallToolRequestParams>(request.Server, request.JsonRpcRequest,
                new CallToolRequestParams
                {
                    Name = target.Name, Arguments = supplied, Meta = original.Meta,
                    InputResponses = original.InputResponses, RequestState = original.RequestState
                })
            {
                MatchedPrimitive = target.Tool, Services = request.Services, User = request.User, Items = request.Items
            };
            return await target.Tool.InvokeAsync(nested, cancellationToken);
        }
    }
}
