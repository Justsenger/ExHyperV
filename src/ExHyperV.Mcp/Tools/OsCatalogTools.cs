using System.ComponentModel;
using ExHyperV.Mcp.Catalog;
using ExHyperV.Mcp.Hosting;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class OsCatalogTools(OsCatalogService catalog)
{
    [McpServerTool(Name = "os_catalog_search", Title = "Search OS Image Catalog", ReadOnly = true, OpenWorld = true)]
    [Description("Search or browse the ExHyperV OS image catalog on exhyperv.com by keyword, category, or architecture, returning version IDs, supported architectures, and recommended Hyper-V VM defaults.")]
    public Task<CallToolResult> Search(
        [Description("Optional keyword or version alias such as ubuntu 24.04, windows 11, or debian.")] string? query = null,
        [Description("Optional OS category ID or name such as windows, ubuntu, debian, or fedora.")] string? category = null,
        [Description("Optional CPU architecture filter such as x64, arm64, or x86.")] string? architecture = null,
        [Description("Zero-based pagination offset.")] int offset = 0,
        [Description("Items per page, 1 to 100.")] int limit = 20,
        [Description("Bypass the in-memory cache and fetch fresh catalog data.")] bool refresh = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
            ToolReply.Result(await catalog.SearchAsync(query, category, architecture, offset, limit, refresh, cancellationToken)));

    [McpServerTool(Name = "os_catalog_get", Title = "Get OS Image Details", ReadOnly = true, OpenWorld = true)]
    [Description("Get full details and verified download links for an OS version ID or alias from exhyperv.com, including official and mirror URLs, SHA-256 hashes, file names, and recommended Hyper-V VM settings.")]
    public Task<CallToolResult> Get(
        [Description("OS version ID or alias returned by os_catalog_search, such as ubuntu-24.04-lts or windows-11-24h2.")] string id,
        [Description("Optional target architecture such as x64, arm64, or x86. Defaults to the version default architecture.")] string? architecture = null,
        [Description("Optional preferred image language such as zh-CN or en-US when multiple language variants exist.")] string? language = null,
        [Description("Bypass the in-memory cache and fetch fresh catalog data.")] bool refresh = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
            ToolReply.Result(await catalog.GetVersionAsync(id, architecture, language, refresh, cancellationToken)));
}
