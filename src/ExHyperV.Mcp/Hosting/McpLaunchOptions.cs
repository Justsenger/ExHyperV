using System.Net;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Mcp.Localization;

namespace ExHyperV.Mcp.Hosting;

public sealed class McpLaunchOptions
{
    private readonly Lazy<IReadOnlyList<ToolRegistry.Definition>> definitions;
    internal IReadOnlyList<ToolRegistry.Definition> Definitions => definitions.Value;
    internal bool SchemasLoaded => definitions.IsValueCreated && Definitions.Any(t => t.IsCreated);
    private readonly Lazy<IReadOnlyList<ModelContextProtocol.Server.McpServerTool>> targets;
    private readonly Lazy<IReadOnlyList<ModelContextProtocol.Server.McpServerTool>> surface;
    internal IReadOnlyList<ModelContextProtocol.Server.McpServerTool> Surface => surface.Value;

    public McpLaunchOptions()
    {
        definitions = new(() => ToolRegistry.Select(this));
        targets = new(() => ToolRegistry.BuildTargets(this));
        surface = new(() => Discover ? CapabilityCatalog.Expose(this) : Targets);
    }
    internal IReadOnlyList<ModelContextProtocol.Server.McpServerTool> Targets => targets.Value;

    public string Transport { get; private init; } = "stdio";
    public Uri? Url { get; private init; }
    public bool LoopbackOnly { get; private init; }
    public bool ReadOnly => Access == "read";
    internal ToolProfile Preset { get; private init; } = ToolProfile.Parse("full");
    public string Profile => Preset.Name;
    public IReadOnlySet<string>? Tools { get; private init; }
    public string Access { get; private init; } = "read";
    public string Loading { get; private init; } = "auto";
    internal bool IncludeQueries => Tools?.Contains("@read") == true;
    internal bool Discover => Loading == "auto";
    public bool TextOnlyVision { get; private init; }
    public string Language { get; private init; } = "auto";
    public IReadOnlySet<string> Toolsets { get; private init; } = new HashSet<string>(["core", "host", "vm", "devices", "console", "utilities", "guest"], StringComparer.Ordinal);
    public IReadOnlyList<string>? AllowedIsoPaths { get; private init; }
    public IReadOnlyList<string>? VmAllowlist { get; private init; }
    public IReadOnlyList<string>? VmWriteAllowlist { get; private init; }
    public IReadOnlyList<string>? AllowedVhdPaths { get; private init; }
    public bool HasVmWriteAllowlist => VmWriteAllowlist is { Count: > 0 };
    public bool HasVmAllowlist => VmAllowlist is { Count: > 0 };
    internal byte[]? TokenHash { get; private init; }
    public string Authentication => Transport == "stdio" ? "process" : TokenHash is null ? "loopback" : "bearer";

    public static McpLaunchOptions Parse(string[] args)
    {
        string transport = "stdio";
        string? url = null;
        string access = "read", loading = "auto";
        ToolProfile profile = ToolProfile.Parse("full");
        HashSet<string>? tools = null;
        bool textOnlyVision = IsTruthyEnv(Environment.GetEnvironmentVariable("EXHYPERV_MCP_TEXT_ONLY"));
        string? langArg = null;
        string? allowedIsoArg = null;
        string? vmAllowlistArg = null, writeArg = null, vhdArg = null;
        var toolsets = new HashSet<string>(["core", "host", "vm", "devices", "console", "utilities", "guest"], StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index++)
        {
            string name = args[index];
            if (name == "--text-only-vision") { textOnlyVision = true; continue; }
            if (name is not ("--transport" or "--url" or "--toolsets" or "--tools" or "--profile" or "--access" or "--loading" or "--allowed-iso-paths" or "--vm-allowlist" or "--vm-write-allowlist" or "--allowed-vhd-paths" or "--lang"))
                throw new ArgumentException(L.Format("Err_UnknownArg", name));
            if (!seen.Add(name))
                throw new ArgumentException(L.Format("Access_Duplicate", name));
            if (++index >= args.Length) throw new ArgumentException(L.Format("Err_MissingArgValue", name));
            if (args[index] is "--text-only-vision" or "--transport" or "--url" or "--toolsets" or "--tools"
                or "--profile" or "--access" or "--loading" or "--allowed-iso-paths" or "--vm-allowlist" or "--vm-write-allowlist" or "--allowed-vhd-paths" or "--lang" or "--verify-contracts"
                or "--contract-fingerprint" or "--api-catalog" or "--version" or "-v" or "--help" or "-h")
                throw new ArgumentException(L.Format("Err_MissingArgValue", name));
            if (name == "--transport") transport = args[index].ToLowerInvariant();
            else if (name == "--url") url = args[index];
            else if (name == "--allowed-iso-paths") allowedIsoArg = args[index];
            else if (name == "--vm-allowlist") vmAllowlistArg = args[index];
            else if (name == "--vm-write-allowlist") writeArg = args[index];
            else if (name == "--allowed-vhd-paths") vhdArg = args[index];
            else if (name == "--lang") langArg = args[index];
            else if (name == "--access")
            {
                if (args[index] is not ("read" or "manage"))
                    throw new ArgumentException(L.Get("Access_Invalid"));
                access = args[index];
            }
            else if (name == "--loading")
            {
                if (args[index] is not ("auto" or "all"))
                    throw new ArgumentException(L.Get("Loading_Invalid"));
                loading = args[index];
            }
            else if (name == "--profile")
            {
                profile = ToolProfile.Parse(args[index].Trim().ToLowerInvariant());
            }
            else if (name == "--tools")
            {
                tools = new(args[index].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                if (tools.Count == 0) throw new ArgumentException(L.Format("Err_InvalidTools", args[index]));
            }
            else
            {
                var selected = args[index].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (selected.Length == 0 || selected.Any(value => !new[] { "core", "host", "vm", "devices", "console", "utilities", "guest" }.Contains(value)))
                    throw new ArgumentException(L.Get("Err_InvalidToolsets"));
                toolsets = new(selected, StringComparer.Ordinal);
            }
        }

        if (profile.ExcludesConsole)
            toolsets.Remove("console");

        string normalizedLang = L.NormalizePreference(langArg ?? Environment.GetEnvironmentVariable("EXHYPERV_MCP_LANG"));
        if (langArg is not null || Environment.GetEnvironmentVariable("EXHYPERV_MCP_LANG") is not null)
            L.Apply(normalizedLang);

        string? rawIsoRoots = allowedIsoArg ?? Environment.GetEnvironmentVariable("EXHYPERV_MCP_ISO_ROOTS");
        string[]? explicitIsoRoots = string.IsNullOrWhiteSpace(rawIsoRoots)
            ? null
            : rawIsoRoots.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        if (explicitIsoRoots is { Length: 0 } || allowedIsoArg is not null && explicitIsoRoots is null)
            throw new ArgumentException(L.Get("Err_InvalidAllowedIsoPaths"));

        string? envVmAllowlist = Environment.GetEnvironmentVariable("EXHYPERV_MCP_VM_ALLOWLIST");
        bool hasExplicitVmAllowlist = vmAllowlistArg is not null || envVmAllowlist is { Length: > 0 };
        string? rawVmAllowlist = vmAllowlistArg ?? envVmAllowlist;
        string[]? vmAllowlist = ParseVmAllowlist(rawVmAllowlist);
        if (hasExplicitVmAllowlist && vmAllowlist is null)
            throw new ArgumentException(L.Get("Err_InvalidVmAllowlist"));

        string? writes = writeArg ?? Environment.GetEnvironmentVariable("EXHYPERV_MCP_VM_WRITE_ALLOWLIST");
        string[]? writeRules = ParseVmAllowlist(writes);
        if (writes is not null && writeRules is null)
            throw new ArgumentException(L.Get("Err_InvalidVmAllowlist"));
        string? roots = vhdArg ?? Environment.GetEnvironmentVariable("EXHYPERV_MCP_VHD_ROOTS");
        string[]? vhdRoots = roots?.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(path => LocalFilePaths.ValidateIsoSource(path, null)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (vhdRoots is { Length: 0 })
            throw new ArgumentException(L.Get("Scope_VhdRoots"));

        if (transport is not ("stdio" or "http")) throw new ArgumentException(L.Get("Err_InvalidTransport"));
        if (transport == "stdio")
        {
            if (url is not null) throw new ArgumentException(L.Get("Err_UrlRequiresHttp"));
            return new() { Loading = loading, Access = access, Preset = profile, Tools = tools, TextOnlyVision = textOnlyVision, Language = normalizedLang, Toolsets = toolsets, AllowedIsoPaths = explicitIsoRoots, VmAllowlist = vmAllowlist, VmWriteAllowlist = writeRules, AllowedVhdPaths = vhdRoots };
        }

        if (!Uri.TryCreate(url ?? "http://127.0.0.1:5188", UriKind.Absolute, out var address)
            || address.Scheme is not ("http" or "https") || address.AbsolutePath != "/"
            || address.Query.Length != 0 || address.Fragment.Length != 0 || address.UserInfo.Length != 0
            || address.Port is < 1 or > 65535)
            throw new ArgumentException(L.Get("Err_InvalidUrl"));

        string host = address.DnsSafeHost;
        bool localhost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        if (!IPAddress.TryParse(host, out var ip) && !localhost)
            throw new ArgumentException(L.Get("Err_InvalidListenHost"));
        bool loopback = localhost || ip is not null && IPAddress.IsLoopback(ip);
        string? token = Environment.GetEnvironmentVariable("EXHYPERV_MCP_TOKEN");
        if (string.IsNullOrEmpty(token)) token = null;
        if (token is not null && (token.Length < 32 || token.Length > 512
            || token.Any(c => !(char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c)))
            || token.Distinct().Count() < 8))
            throw new ArgumentException(L.Get("Err_InvalidTokenFormat"));
        if (!loopback && token is null)
            throw new ArgumentException(L.Get("Err_LanRequiresToken"));

        // Non-loopback HTTP mode defaults ISO delivery to a dedicated sandbox directory unless explicitly configured.
        IReadOnlyList<string>? effectiveIsoRoots = explicitIsoRoots
            ?? (!loopback ? [Path.Combine(InvocationJournal.StateDirectory, "iso-share")] : null);

        return new()
        {
            Transport = transport, Url = address, LoopbackOnly = loopback,
            Loading = loading, Access = access, Preset = profile, Tools = tools, TextOnlyVision = textOnlyVision, Language = normalizedLang, Toolsets = toolsets,
            AllowedIsoPaths = effectiveIsoRoots, VmAllowlist = vmAllowlist, VmWriteAllowlist = writeRules, AllowedVhdPaths = vhdRoots,
            TokenHash = token is null ? null : SHA256.HashData(Encoding.UTF8.GetBytes(token))
        };
    }

    private static string[]? ParseVmAllowlist(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string[] entries = raw.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (entries.Length == 0) return null;
        if (entries.Length > 256)
            throw new ArgumentException(L.Get("Scope_AllowlistTooMany"));
        foreach (string entry in entries)
        {
            if (Guid.TryParse(entry, out var parsed))
            {
                if (parsed == Guid.Empty)
                    throw new ArgumentException(L.Get("Err_InvalidVmAllowlistZeroGuid"));
            }
            else
            {
                VmScopeGuard.ValidateWildcardPattern(entry);
            }
        }
        return entries;
    }

    private static bool IsTruthyEnv(string? raw) =>
        string.Equals(raw?.Trim(), "1", StringComparison.Ordinal)
        || string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
}
