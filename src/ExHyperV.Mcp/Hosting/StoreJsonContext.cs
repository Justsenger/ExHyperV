using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModelContextProtocol.Extensions.Tasks;

namespace ExHyperV.Mcp.Hosting;

internal sealed record AccessError(string error);

[JsonSerializable(typeof(AccessError))]
[JsonSerializable(typeof(InvocationJournal.Receipt))]
[JsonSerializable(typeof(McpTaskInfo))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(string))]
internal partial class StoreJsonContext : JsonSerializerContext;
