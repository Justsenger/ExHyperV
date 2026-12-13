using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol;

namespace ExHyperV.Mcp;

// Tools return Core DTOs and compiler-generated projections from the rooted MCP assembly.
// Only this protocol boundary uses reflection. Persistence and HTTP errors use generated metadata.
internal static class McpJson
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Core and MCP result models are preserved by the publish roots. The SDK supplies protocol metadata.")]
    private static IJsonTypeInfoResolver CreateResolver() => new DefaultJsonTypeInfoResolver();

    internal static IJsonTypeInfoResolver ModelResolver { get; } = CreateResolver();

    internal static readonly JsonSerializerOptions Default = new() { TypeInfoResolver = ModelResolver };
    internal static readonly JsonSerializerOptions Protocol = CreateProtocolOptions();

    private static JsonSerializerOptions CreateProtocolOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        options.TypeInfoResolverChain.Add(ModelResolver);
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return options;
    }

    private static JsonTypeInfo Info(object? value, JsonSerializerOptions options) =>
        options.GetTypeInfo(value?.GetType() ?? typeof(object));

    internal static string Serialize(object? value, JsonSerializerOptions? options = null) =>
        JsonSerializer.Serialize(value, Info(value, options ?? Default));

    internal static JsonElement Element(object? value, JsonSerializerOptions? options = null) =>
        JsonSerializer.SerializeToElement(value, Info(value, options ?? Default));

    internal static JsonNode? Node(object? value, JsonSerializerOptions options) =>
        JsonSerializer.SerializeToNode(value, Info(value, options));
}
