using System.ComponentModel;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Localization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Hosting;

[McpServerResourceType]
public sealed class CoreResources(ApiCatalog catalog)
{
    [McpServerResource(UriTemplate = "exhyperv://core/api", Name = "core_api", Title = "Core API Reference", MimeType = "text/markdown")]
    [Description("Core API usage guide, field descriptions, and examples for this build.")]
    public string Guide() => catalog.Guide;

    private static readonly JsonSerializerOptions CoverageJson = new()
    {
        TypeInfoResolver = McpJson.ModelResolver,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [McpServerResource(UriTemplate = "exhyperv://core/coverage", Name = "core_coverage", Title = "Core API Coverage", MimeType = "application/json")]
    [Description("Core version, public type and member counts, and transport signature coverage.")]
    public string Coverage() => McpJson.Serialize(catalog.Coverage(), CoverageJson);

    public static IReadOnlyList<McpServerResource> Create()
    {
        return typeof(CoreResources)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<McpServerResourceAttribute>() is not null)
            .Select(method =>
            {
                var attr = method.GetCustomAttribute<McpServerResourceAttribute>()!;
                string keyName = attr.Name ?? method.Name;
                var resource = McpServerResource.Create(method, ctx => ctx.Services!.GetRequiredService<CoreResources>(), new() { SerializerOptions = McpJson.Protocol });
                if (resource.ProtocolResource is { } proto)
                {
                    proto.Title = L.TryGet($"Res_{keyName}_Title") ?? proto.Title;
                    proto.Description = L.TryGet($"Res_{keyName}_Desc") ?? proto.Description;
                }
                return resource;
            })
            .ToArray();
    }
}
