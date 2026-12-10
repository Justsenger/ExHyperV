using System.Globalization;

namespace ExHyperV.App.UI.Shared;

/// <summary>Adaptive binary-scale size formatting that avoids rounding positive non-zero values down to zero.</summary>
internal static class ByteSizeFormatter
{
    private const double KiB = 1024d;
    private const double MiB = KiB * 1024d;
    private const double GiB = MiB * 1024d;

    private static readonly string[] DecimalUnits = ["B", "KB", "MB", "GB", "TB"];
    private static readonly string[] BinaryUnits = ["B", "KiB", "MiB", "GiB", "TiB"];

    internal static string FormatBytes(double bytes, bool binary = false, int maxDecimals = 2, bool fixedDecimals = false)
    {
        var units = binary ? BinaryUnits : DecimalUnits;
        if (!double.IsFinite(bytes) || bytes <= 0) return $"0 {units[0]}";
        int unit = 0;
        double value = bytes;
        while (value >= 1024d && unit < units.Length - 1)
        {
            value /= 1024d;
            unit++;
        }
        if (unit == 0)
            return $"{Math.Max(1, Math.Round(value)):0} {units[0]}";
        int clamped = Math.Clamp(maxDecimals, 0, 2);
        string fmt = fixedDecimals
            ? "F" + clamped
            : clamped == 0 ? "0" : "0." + new string('#', clamped);
        return $"{value.ToString(fmt, CultureInfo.CurrentCulture)} {units[unit]}";
    }

    internal static string FormatBytes(long bytes, bool binary = false, int maxDecimals = 2, bool fixedDecimals = false) =>
        FormatBytes((double)bytes, binary, maxDecimals, fixedDecimals);

    internal static string FormatBytes(ulong bytes, bool binary = false, int maxDecimals = 2, bool fixedDecimals = false) =>
        FormatBytes((double)bytes, binary, maxDecimals, fixedDecimals);

    internal static string FormatFromGiB(
        double gib,
        bool binary = false,
        int decimals = 1,
        bool trimTrailingZeros = false,
        double tbThresholdGiB = 1024d,
        string? zeroText = null)
    {
        var units = binary ? BinaryUnits : DecimalUnits;
        int clamped = Math.Clamp(decimals, 0, 2);
        if (!double.IsFinite(gib) || gib <= 0)
        {
            if (zeroText != null) return zeroText;
            string zeroNum = clamped > 0 && !trimTrailingZeros ? "0." + new string('0', clamped) : "0";
            return $"{zeroNum} {units[3]}";
        }
        if (gib >= tbThresholdGiB)
        {
            double tb = gib / 1024d;
            string tbFmt = trimTrailingZeros ? (clamped == 0 ? "0" : "0." + new string('#', clamped)) : "F" + clamped;
            return $"{tb.ToString(tbFmt, CultureInfo.CurrentCulture)} {units[4]}";
        }
        if (gib >= 1d)
        {
            string gbFmt = trimTrailingZeros ? (clamped == 0 ? "0" : "0." + new string('#', clamped)) : "F" + clamped;
            return $"{gib.ToString(gbFmt, CultureInfo.CurrentCulture)} {units[3]}";
        }
        double mib = gib * 1024d;
        return FormatBytes(gib * GiB, binary: binary, maxDecimals: clamped, fixedDecimals: !trimTrailingZeros && mib >= 1d && mib < 10d);
    }

    internal static string FormatPairFromGiB(
        double leftGiB,
        double rightGiB,
        bool binary = false,
        int decimals = 1,
        bool trimTbZeros = false,
        double tbThresholdGiB = 1024d,
        string separator = " / ")
    {
        var units = binary ? BinaryUnits : DecimalUnits;
        int clamped = Math.Clamp(decimals, 0, 2);
        string rightFmt = FormatFromGiB(rightGiB, binary, clamped, trimTrailingZeros: trimTbZeros && rightGiB >= tbThresholdGiB, tbThresholdGiB);
        if (!double.IsFinite(leftGiB) || leftGiB <= 0)
        {
            int idx = rightFmt.LastIndexOf(' ');
            if (idx > 0)
            {
                string unit = rightFmt[(idx + 1)..];
                string zeroNum = unit == units[4] && trimTbZeros
                    ? "0"
                    : clamped > 0 ? "0." + new string('0', clamped) : "0";
                return $"{zeroNum}{separator}{rightFmt}";
            }
        }
        double displayLeftGiB = ClampPairLeftGiB(leftGiB, rightGiB, clamped, tbThresholdGiB);
        string leftFmt = FormatFromGiB(displayLeftGiB, binary, clamped, trimTrailingZeros: trimTbZeros && displayLeftGiB >= tbThresholdGiB, tbThresholdGiB);
        int li = leftFmt.LastIndexOf(' ');
        int ri = rightFmt.LastIndexOf(' ');
        if (li > 0 && ri > 0 && string.Equals(leftFmt[(li + 1)..], rightFmt[(ri + 1)..], StringComparison.Ordinal))
            return $"{leftFmt[..li]}{separator}{rightFmt}";
        return $"{leftFmt}{separator}{rightFmt}";
    }

    internal static string FormatMemoryPairFromMiB(double usedMiB, long capacityMiB, bool slashSpaced)
    {
        string sep = slashSpaced ? " / " : "/";
        if (capacityMiB >= 1024)
        {
            double capGb = capacityMiB / 1024d;
            double usedGb = usedMiB / 1024d;
            if (usedMiB > 0 && Math.Round(usedGb, 1, MidpointRounding.AwayFromZero) <= 0)
                return $"{FormatFromMiB(usedMiB)}{sep}{capGb:0.0} GB";
            double displayUsedGb = ClampUsedBelowCapacity(usedGb, capGb, decimals: 1);
            return $"{displayUsedGb:0.0}{sep}{capGb:0.0} GB";
        }
        if (usedMiB > 0 && usedMiB < 1d)
            return $"{FormatFromMiB(usedMiB)}{sep}{capacityMiB} MB";
        double displayUsedMiB = ClampUsedBelowCapacity(usedMiB, capacityMiB, decimals: 0);
        return $"{Math.Round(displayUsedMiB, MidpointRounding.AwayFromZero):0}{sep}{capacityMiB} MB";
    }

    internal static int FormatClampedPercent(double percent) =>
        !double.IsFinite(percent) || percent <= 0 ? 0 :
        percent >= 100 ? 100 :
        Math.Clamp((int)Math.Round(percent, MidpointRounding.AwayFromZero), 1, 99);

    internal static double ClampUsedBelowCapacity(double used, double capacity, int decimals)
    {
        if (!double.IsFinite(used) || !double.IsFinite(capacity) || used <= 0 || capacity <= 0 || used >= capacity)
            return used;
        double roundedCap = Math.Round(capacity, decimals, MidpointRounding.AwayFromZero);
        double roundedUsed = Math.Round(used, decimals, MidpointRounding.AwayFromZero);
        if (roundedUsed < roundedCap) return used;
        double step = decimals == 0 ? 1d : Math.Pow(10d, -decimals);
        return roundedCap > step ? roundedCap - step : used;
    }

    private static double ClampPairLeftGiB(double leftGiB, double rightGiB, int decimals, double tbThresholdGiB)
    {
        if (!double.IsFinite(leftGiB) || !double.IsFinite(rightGiB) || leftGiB <= 0 || rightGiB <= 0 || leftGiB >= rightGiB)
            return leftGiB;
        if (rightGiB >= tbThresholdGiB)
            return ClampUsedBelowCapacity(leftGiB / 1024d, rightGiB / 1024d, decimals) * 1024d;
        if (rightGiB >= 1d)
            return ClampUsedBelowCapacity(leftGiB, rightGiB, decimals);
        return ClampUsedBelowCapacity(leftGiB * 1024d, rightGiB * 1024d, decimals) / 1024d;
    }

    internal static string FormatFromMiB(double mib, bool binary = false, string? zeroText = null)
    {
        var units = binary ? BinaryUnits : DecimalUnits;
        if (!double.IsFinite(mib) || mib <= 0) return zeroText ?? $"0 {units[2]}";
        return FormatBytes(mib * MiB, binary: binary, maxDecimals: mib >= 1024d ? 2 : 1);
    }
}
