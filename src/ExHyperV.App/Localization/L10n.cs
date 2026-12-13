using System.Globalization;
using System.Resources;

namespace ExHyperV.App.Localization;

internal static class L10n
{
    private static readonly CultureInfo InitialUiCulture = CultureInfo.CurrentUICulture;
    private static readonly CultureInfo ZhCnCulture = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly CultureInfo EnUsCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly ResourceManager Manager = new("ExHyperV.App.Localization.Strings", typeof(L10n).Assembly);

    internal static string CurrentPreference { get; private set; } = "system";
    internal static CultureInfo UiCulture => uiCulture;
    internal static bool IsChinese => uiCulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
    internal static event EventHandler? LanguageChanged;
    private static CultureInfo uiCulture = InitialUiCulture;

    internal static void ApplyLanguage(string? preference)
    {
        var normalized = NormalizePreference(preference);
        bool changed = CurrentPreference != normalized;
        CurrentPreference = normalized;
        uiCulture = normalized switch
        {
            "zh-CN" => ZhCnCulture,
            "en" => EnUsCulture,
            _ => ResolveSystemCulture()
        };
        CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
        CultureInfo.CurrentUICulture = uiCulture;
        // Callbacks captured before a language switch can still carry the old CurrentUICulture.
        ExHyperV.Properties.Resources.Culture = uiCulture;
        if (changed) LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    internal static string NormalizePreference(string? preference) => preference switch
    {
        "zh-CN" or "zh-Hans" or "zh" => "zh-CN",
        "en" or "en-US" => "en",
        _ => "system"
    };

    private static CultureInfo ResolveSystemCulture()
    {
        var os = InitialUiCulture;
        if (os.Name.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)
            || os.Name.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)
            || os.Name.Equals("zh-SG", StringComparison.OrdinalIgnoreCase)
            || os.Name.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return ZhCnCulture;
        if (os.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return ZhCnCulture;
        return os;
    }

    internal static string Get(string key)
    {
#if DEBUG
        RecordDebugKey(key);
#endif
        return Manager.GetString(key, uiCulture) ?? key;
    }

    // CredUI renders its own labels in the Windows display language.
    internal static string GetSystem(string key) => Manager.GetString(key, ResolveSystemCulture()) ?? key;

    // Windows can return a localized power-setting unit independently of the app language.
    internal static bool MatchesSystemLabel(string? value, string key) =>
        value != null && (value == Manager.GetString(key, ZhCnCulture) || value == Manager.GetString(key, EnUsCulture));

    internal static string Format(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture, Get(key), args);

#if DEBUG
    internal static string Sample(string zhCn, string en)
        => uiCulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase) ? zhCn : en;

    private static readonly object DebugSync = new();
    private static HashSet<string>? debugTargetKeys;

    private static void RecordDebugKey(string key)
    {
        if (debugTargetKeys == null) return;
        lock (DebugSync)
        {
            debugTargetKeys?.Add(key);
        }
    }

    internal static void BeginDebugCapture()
    {
        lock (DebugSync)
        {
            debugTargetKeys = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    internal static IReadOnlyList<(string Key, string Value)> EndDebugCapture()
    {
        string[] keys;
        lock (DebugSync)
        {
            keys = debugTargetKeys?.OrderBy(k => k, StringComparer.Ordinal).ToArray() ?? [];
            debugTargetKeys = null;
        }
        return keys.Select(k => (k, Manager.GetString(k, uiCulture) ?? k)).ToArray();
    }

    internal static IReadOnlyDictionary<string, string> DumpAllForDebug()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var culture in new[] { CultureInfo.InvariantCulture, EnUsCulture, ZhCnCulture, uiCulture })
        {
            var set = Manager.GetResourceSet(culture, createIfNotExists: true, tryParents: true);
            if (set == null) continue;
            foreach (System.Collections.DictionaryEntry entry in set)
            {
                if (entry.Key is string k && entry.Value is string v)
                    result[k] = Manager.GetString(k, uiCulture) ?? v;
            }
        }
        return result;
    }
#endif
}
