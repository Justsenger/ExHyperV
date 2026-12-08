using System.Net;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Mcp.Localization;

namespace ExHyperV.Mcp.Hosting;

public sealed class McpLaunchOptions
{
    public string Transport { get; private init; } = "stdio";
    public Uri? Url { get; private init; }
    public bool LoopbackOnly { get; private init; }
    public bool ReadOnly { get; private init; }
    public string Profile { get; private init; } = "full";
    public bool IsLite => Profile == "lite";
    public bool TextOnlyVision { get; private init; }
    public string Language { get; private init; } = "auto";
    public IReadOnlySet<string> Toolsets { get; private init; } = new HashSet<string>(["core", "host", "vm", "devices", "console", "utilities"], StringComparer.Ordinal);
    public IReadOnlyList<string>? AllowedIsoPaths { get; private init; }
    public IReadOnlyList<string>? VmAllowlist { get; private init; }
    public bool HasVmAllowlist => VmAllowlist is { Count: > 0 };
    internal byte[]? TokenHash { get; private init; }
    public string Authentication => Transport == "stdio" ? "process" : TokenHash is null ? "loopback" : "bearer";

    public static McpLaunchOptions Parse(string[] args)
    {
        string transport = "stdio";
        string? url = null;
        bool readOnly = false;
        string profile = "full";
        bool textOnlyVision = IsTruthyEnv(Environment.GetEnvironmentVariable("EXHYPERV_MCP_TEXT_ONLY"));
        string? langArg = null;
        string? allowedIsoArg = null;
        string? vmAllowlistArg = null;
        var toolsets = new HashSet<string>(["core", "host", "vm", "devices", "console", "utilities"], StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index++)
        {
            string name = args[index];
            if (name == "--read-only") { readOnly = true; continue; }
            if (name == "--text-only-vision") { textOnlyVision = true; continue; }
            if (name is not ("--transport" or "--url" or "--toolsets" or "--profile" or "--allowed-iso-paths" or "--vm-allowlist" or "--lang"))
                throw new ArgumentException(L.Format("Err_UnknownArg", name));
            if (++index >= args.Length) throw new ArgumentException(L.Format("Err_MissingArgValue", name));
            if (args[index] is "--read-only" or "--text-only-vision" or "--transport" or "--url" or "--toolsets"
                or "--profile" or "--allowed-iso-paths" or "--vm-allowlist" or "--lang" or "--verify-contracts"
                or "--contract-fingerprint" or "--api-catalog" or "--version" or "-v" or "--help" or "-h")
                throw new ArgumentException(L.Format("Err_MissingArgValue", name));
            if (name == "--transport") transport = args[index].ToLowerInvariant();
            else if (name == "--url") url = args[index];
            else if (name == "--allowed-iso-paths") allowedIsoArg = args[index];
            else if (name == "--vm-allowlist") vmAllowlistArg = args[index];
            else if (name == "--lang") langArg = args[index];
            else if (name == "--profile")
            {
                profile = args[index].Trim().ToLowerInvariant();
                if (profile is not ("full" or "computer-use" or "lite" or "vm-ops"))
                    throw new ArgumentException(L.Get("Err_InvalidProfile"));
            }
            else
            {
                var selected = args[index].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (selected.Length == 0 || selected.Any(value => !new[] { "core", "host", "vm", "devices", "console", "utilities" }.Contains(value)))
                    throw new ArgumentException(L.Get("Err_InvalidToolsets"));
                toolsets = new(selected, StringComparer.Ordinal);
            }
        }

        if (profile == "vm-ops")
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

        if (transport is not ("stdio" or "http")) throw new ArgumentException(L.Get("Err_InvalidTransport"));
        if (transport == "stdio")
        {
            if (url is not null) throw new ArgumentException(L.Get("Err_UrlRequiresHttp"));
            return new() { ReadOnly = readOnly, Profile = profile, TextOnlyVision = textOnlyVision, Language = normalizedLang, Toolsets = toolsets, AllowedIsoPaths = explicitIsoRoots, VmAllowlist = vmAllowlist };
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
            ReadOnly = readOnly, Profile = profile, TextOnlyVision = textOnlyVision, Language = normalizedLang, Toolsets = toolsets,
            AllowedIsoPaths = effectiveIsoRoots, VmAllowlist = vmAllowlist,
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
