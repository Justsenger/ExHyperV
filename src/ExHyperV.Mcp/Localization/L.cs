using System.Globalization;
using System.Resources;

namespace ExHyperV.Mcp.Localization;

internal static class L
{
    private static readonly ResourceManager Manager = new("ExHyperV.Mcp.Localization.Strings", typeof(L).Assembly);

    public static string NormalizePreference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "auto";
        string raw = value.Trim().Replace('_', '-').ToLowerInvariant();
        return raw switch
        {
            "auto" => "auto",
            "zh-cn" or "zh-hans" or "zh-sg" or "cn" or "sc" or "chs" or "zh" => "zh-CN",
            "zh-tw" or "zh-hant" or "zh-hk" or "zh-mo" or "tw" or "hk" or "cht" => "zh-TW",
            "en" or "en-us" or "en-gb" or "english" => "en",
            _ => throw new ArgumentException(Get("Err_InvalidLang"))
        };
    }

    public static CultureInfo ResolveCulture(string preference, CultureInfo? ambient = null)
    {
        string normalized = preference switch
        {
            "zh-CN" or "zh-TW" or "en" => preference,
            _ => "auto"
        };

        if (normalized == "zh-CN") return CultureInfo.GetCultureInfo("zh-CN");
        if (normalized == "zh-TW") return CultureInfo.GetCultureInfo("zh-TW");
        if (normalized == "en") return CultureInfo.GetCultureInfo("en-US");

        string tag = (ambient ?? CultureInfo.CurrentUICulture).Name.Replace('_', '-');
        if (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            bool isTraditional = tag.Contains("TW", StringComparison.OrdinalIgnoreCase)
                || tag.Contains("HK", StringComparison.OrdinalIgnoreCase)
                || tag.Contains("MO", StringComparison.OrdinalIgnoreCase)
                || tag.Contains("Hant", StringComparison.OrdinalIgnoreCase);
            return CultureInfo.GetCultureInfo(isTraditional ? "zh-TW" : "zh-CN");
        }

        return CultureInfo.GetCultureInfo("en-US");
    }

    public static CultureInfo EffectiveLookupCulture
    {
        get
        {
            var resolved = ResolveCulture("auto", CultureInfo.CurrentUICulture);
            return resolved.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? CultureInfo.InvariantCulture
                : resolved;
        }
    }

    public static string CurrentLanguageCode
    {
        get
        {
            var resolved = ResolveCulture("auto", CultureInfo.CurrentUICulture);
            return resolved.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : resolved.Name;
        }
    }

    public static CultureInfo Apply(string? preference)
    {
        string normalized = NormalizePreference(preference);
        var culture = ResolveCulture(normalized);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        ExHyperV.Properties.Resources.Culture = null!;
        return culture;
    }

    public static void TryApplyEarlyFromArgs(string[] args)
    {
        string? langArg = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--lang", StringComparison.Ordinal))
            {
                langArg = args[i + 1];
                break;
            }
        }
        langArg ??= Environment.GetEnvironmentVariable("EXHYPERV_MCP_LANG");
        try
        {
            Apply(langArg ?? "auto");
        }
        catch
        {
            Apply("auto");
        }
    }

    public static CultureInfo? TryResolveAcceptLanguage(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue)) return null;
        foreach (string part in headerValue.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int semi = part.IndexOf(';');
            string token = (semi >= 0 ? part[..semi] : part).Trim();
            if (token.Length == 0 || token == "*") continue;
            try
            {
                string pref = NormalizePreference(token);
                if (pref != "auto") return ResolveCulture(pref);
                var culture = CultureInfo.GetCultureInfo(token);
                return ResolveCulture("auto", culture);
            }
            catch
            {
                // Try next language range in Accept-Language.
            }
        }
        return null;
    }

    public static string Get(string key)
        => Manager.GetString(key, EffectiveLookupCulture)
            ?? Manager.GetString(key, CultureInfo.InvariantCulture)
            ?? key;

    public static string? TryGet(string key)
        => Manager.GetString(key, EffectiveLookupCulture)
            ?? Manager.GetString(key, CultureInfo.InvariantCulture);

    public static string Format(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentUICulture, Get(key), args);

    public static string? ToolTitle(string toolName, string? fallback)
        => TryGet($"Tool_{toolName}_Title") ?? fallback;

    public static string? ToolDescription(string toolName, string? fallback)
        => TryGet($"Tool_{toolName}_Desc") ?? fallback;

    public static string? LiteToolDescription(string toolName, string? fallback)
        => TryGet($"LiteTool_{toolName}_Desc") ?? ToolDescription(toolName, fallback);

    public static string? ParamDescription(string toolName, string paramName, string? fallback)
        => TryGet($"Tool_{toolName}_Param_{paramName}")
            ?? TryGet($"Param_{paramName}")
            ?? fallback;

    public static string? LiteParamDescription(string toolName, string paramName, string? fallback)
        => TryGet($"LiteTool_{toolName}_Param_{paramName}")
            ?? TryGet($"LiteParam_{paramName}")
            ?? ParamDescription(toolName, paramName, fallback);

    public static string? BatchStepFieldDescription(string fieldName, string? fallback)
        => TryGet($"BatchStep_{fieldName}") ?? fallback;
}
