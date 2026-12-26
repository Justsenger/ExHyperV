global using SR = ExHyperV.Properties.SR;

using System.Globalization;
using System.Resources;

namespace ExHyperV.Properties;

internal static partial class SR
{
    private static readonly CultureInfo ZhCnCulture = CultureInfo.GetCultureInfo("zh-CN");

    internal static ResourceManager ResourceManager { get; } =
        new("ExHyperV.Properties.RuntimeStrings", typeof(SR).Assembly);

    internal static CultureInfo? Culture { get; set; }

    internal static CultureInfo EffectiveLookupCulture
    {
        get
        {
            var culture = Culture ?? CultureInfo.CurrentUICulture;
            return culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? ZhCnCulture
                : CultureInfo.InvariantCulture;
        }
    }

    internal static string Get(string key)
        => ResourceManager.GetString(key, EffectiveLookupCulture)
            ?? ResourceManager.GetString(key, CultureInfo.InvariantCulture)
            ?? key;

    internal static string Format(string key, object? arg0)
        => string.Format(CultureInfo.CurrentCulture, Get(key), arg0);

    internal static string Format(string key, object? arg0, object? arg1)
        => string.Format(CultureInfo.CurrentCulture, Get(key), arg0, arg1);

    internal static string Format(string key, object? arg0, object? arg1, object? arg2)
        => string.Format(CultureInfo.CurrentCulture, Get(key), arg0, arg1, arg2);

    internal static string Format(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
