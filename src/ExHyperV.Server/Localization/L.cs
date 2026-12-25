using System.Diagnostics;
using ExHyperV.Tools;
using System.Globalization;
using System.Resources;

namespace ExHyperV.Server.Localization;

internal static class L
{
    private static readonly ResourceManager Manager = new("ExHyperV.Server.Localization.Strings", typeof(L).Assembly);

    public static bool TryNormalizePreference(string? value, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            normalized = "auto";
            return true;
        }

        string raw = value.Trim().Replace('_', '-').ToLowerInvariant();
        switch (raw)
        {
            case "auto":
                normalized = "auto";
                return true;
            case "zh-cn" or "zh-hans" or "zh-sg" or "cn" or "sc" or "chs" or "zh":
                normalized = "zh-CN";
                return true;
            case "en" or "en-us" or "en-gb" or "english":
                normalized = "en";
                return true;
            default:
                normalized = string.Empty;
                return false;
        }
    }

    public static string NormalizePreference(string? value)
        => TryNormalizePreference(value, out string normalized)
            ? normalized
            : throw new ArgumentException(Get("Err_InvalidLang"));

    public static CultureInfo ResolveCulture(string preference, CultureInfo? ambient = null)
    {
        string normalized = preference switch
        {
            "zh-CN" or "en" => preference,
            _ => "auto"
        };

        if (normalized == "zh-CN") return CultureInfo.GetCultureInfo("zh-CN");
        if (normalized == "en") return CultureInfo.GetCultureInfo("en-US");

        string tag = (ambient ?? CultureInfo.CurrentUICulture).Name.Replace('_', '-');
        if (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return CultureInfo.GetCultureInfo("zh-CN");

        return CultureInfo.GetCultureInfo("en-US");
    }

    private static CultureInfo LookupCultureFor(CultureInfo? culture)
    {
        var resolved = ResolveCulture("auto", culture ?? CultureInfo.CurrentUICulture);
        return resolved.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.InvariantCulture
            : resolved;
    }

    public static CultureInfo EffectiveLookupCulture => LookupCultureFor(null);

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
        ExHyperV.Properties.SR.Culture = null;
        return culture;
    }

    public static void TryApplyEarlyFromArgs(string[] args)
    {
        string? langArg = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--lang", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                langArg = args[i + 1];
                break;
            }
            if (args[i].StartsWith("--lang=", StringComparison.Ordinal))
            {
                langArg = args[i]["--lang=".Length..];
                break;
            }
        }
        langArg ??= Environment.GetEnvironmentVariable("EXHYPERV_SERVER_LANG");
        try
        {
            Apply(langArg ?? "auto");
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("ServerLanguageSelectionFailed", TraceEventType.Verbose, error: ex);
            Apply("auto");
        }
    }

    public static CultureInfo? TryResolveAcceptLanguage(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue)) return null;
        var candidates = new List<(string Tag, double Quality, int Index)>();
        int index = 0;
        foreach (string part in headerValue.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] segments = part.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) continue;
            string token = segments[0].Replace('_', '-');
            if (token.Length == 0 || token == "*") continue;

            double quality = 1.0;
            bool validQuality = true;
            for (int i = 1; i < segments.Length; i++)
            {
                int eq = segments[i].IndexOf('=');
                if (eq <= 0) continue;
                string paramName = segments[i][..eq].Trim();
                if (!paramName.Equals("q", StringComparison.OrdinalIgnoreCase)) continue;
                string qText = segments[i][(eq + 1)..].Trim();
                if (!double.TryParse(qText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out quality)
                    || double.IsNaN(quality) || quality < 0.0 || quality > 1.0)
                {
                    validQuality = false;
                }
                break;
            }
            if (!validQuality || quality <= 0.0) continue;
            if (!IsValidLanguageTag(token)) continue;
            candidates.Add((token, quality, index++));
        }

        if (candidates.Count == 0) return null;
        candidates.Sort((a, b) =>
        {
            int byQ = b.Quality.CompareTo(a.Quality);
            return byQ != 0 ? byQ : a.Index.CompareTo(b.Index);
        });

        foreach (var (tag, _, _) in candidates)
        {
            if (tag.Equals("zh", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.GetCultureInfo("zh-CN");
            if (tag.Equals("en", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.GetCultureInfo("en-US");
        }

        return CultureInfo.GetCultureInfo("en-US");
    }

    private static bool IsValidLanguageTag(string tag)
    {
        if (tag.Length is < 2 or > 64) return false;
        string[] subtags = tag.Split('-');
        string primary = subtags[0];
        if (primary.Length is < 2 or > 8 || !primary.All(char.IsAsciiLetter)) return false;
        for (int i = 1; i < subtags.Length; i++)
        {
            string sub = subtags[i];
            if (sub.Length is < 1 or > 8 || !sub.All(char.IsAsciiLetterOrDigit)) return false;
        }
        return true;
    }

    public static string Get(string key)
        => Manager.GetString(key, EffectiveLookupCulture)
            ?? Manager.GetString(key, CultureInfo.InvariantCulture)
            ?? key;

    public static string Get(string key, CultureInfo culture)
        => Manager.GetString(key, LookupCultureFor(culture))
            ?? Manager.GetString(key, CultureInfo.InvariantCulture)
            ?? key;

    public static string? TryGet(string key)
        => Manager.GetString(key, EffectiveLookupCulture)
            ?? Manager.GetString(key, CultureInfo.InvariantCulture);

    public static string Format(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentUICulture, Get(key), args);
}
