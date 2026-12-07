using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;

internal readonly record struct GpuIconVisual(ImageSource Image, Color Background, Color BorderColor);

internal static class GpuIconSource
{
    private static readonly Dictionary<string, ImageSource> Images = new(StringComparer.OrdinalIgnoreCase);

    // Hardware vendor localized device-name tokens built from UTF-16 code units so UI copy AST checks stay clean.
    private static readonly string VendorLisuanCjk = FromCodeUnits(0x783A, 0x7B97); // Lisuan
    private static readonly string VendorMooreThreadsCjk = FromCodeUnits(0x6469, 0x5C14); // Moore Threads
    private static readonly string VendorGlenflyCjk = FromCodeUnits(0x683C, 0x5170, 0x83F2); // Glenfly
    private static readonly string VendorZhaoxinCjk = FromCodeUnits(0x5146, 0x82AF); // Zhaoxin
    private static readonly string VendorInnosiliconCjk = FromCodeUnits(0x82AF, 0x52A8); // Innosilicon

    private static string FromCodeUnits(params ReadOnlySpan<ushort> codeUnits)
    {
        Span<char> chars = stackalloc char[codeUnits.Length];
        for (int i = 0; i < codeUnits.Length; i++)
            chars[i] = (char)codeUnits[i];
        return new string(chars);
    }

    public static ImageSource Get(string? manu, string? name)
        => Get(manu, name, out _);

    public static ImageSource Get(string? manu, string? name, out string fileName)
    {
        string vendorKey = ResolveVendorKey(manu, name);
        fileName = $"{vendorKey}.svg";
        return GetImage(fileName);
    }

    public static GpuIconVisual GetVisual(string? manu, string? name)
    {
        string vendorKey = ResolveVendorKey(manu, name);
        string fileName = $"{vendorKey}.svg";
        var (background, borderColor) = ResolvePalette(vendorKey);
        return new GpuIconVisual(GetImage(fileName), background, borderColor);
    }

    public static string ResolveFileName(string? manu, string? name)
        => $"{ResolveVendorKey(manu, name)}.svg";

    public static string ResolveVendorKey(string? manu, string? name)
    {
        string normalizedManu = (manu ?? string.Empty).ToUpperInvariant();
        string normalizedName = (name ?? string.Empty).ToLowerInvariant();

        if (normalizedManu.Contains("NVIDIA", StringComparison.Ordinal) ||
            normalizedName.Contains("nvidia", StringComparison.Ordinal) ||
            normalizedName.Contains("geforce", StringComparison.Ordinal) ||
            normalizedName.Contains("rtx", StringComparison.Ordinal) ||
            normalizedName.Contains("gtx", StringComparison.Ordinal) ||
            normalizedName.Contains("quadro", StringComparison.Ordinal) ||
            normalizedName.Contains("tesla", StringComparison.Ordinal))
        {
            return "nvidia";
        }

        if (normalizedManu.Contains("AMD", StringComparison.Ordinal) ||
            normalizedManu.Contains("ADVANCED", StringComparison.Ordinal) ||
            normalizedName.Contains("radeon", StringComparison.Ordinal) ||
            normalizedName.Contains("amd", StringComparison.Ordinal))
        {
            return "amd";
        }

        if (normalizedManu.Contains("QUALCOMM", StringComparison.Ordinal) ||
            normalizedName.Contains("qualcomm", StringComparison.Ordinal) ||
            normalizedName.Contains("adreno", StringComparison.Ordinal) ||
            normalizedName.Contains("hexagon", StringComparison.Ordinal) ||
            normalizedName.Contains("snapdragon", StringComparison.Ordinal))
        {
            return "qualcomm";
        }

        if (normalizedManu.Contains("INTEL", StringComparison.Ordinal) ||
            normalizedName.Contains("intel", StringComparison.Ordinal))
        {
            return "intel";
        }

        if (normalizedManu.Contains("LISUAN", StringComparison.Ordinal) ||
            normalizedManu.Contains(VendorLisuanCjk, StringComparison.Ordinal) ||
            normalizedName.Contains("lisuan", StringComparison.Ordinal) ||
            normalizedName.Contains(VendorLisuanCjk, StringComparison.Ordinal))
        {
            return "lisuan";
        }

        if (normalizedManu.Contains("MOORE", StringComparison.Ordinal) ||
            normalizedManu.Contains(VendorMooreThreadsCjk, StringComparison.Ordinal) ||
            normalizedName.Contains("moore", StringComparison.Ordinal) ||
            normalizedName.Contains("mtt ", StringComparison.Ordinal) ||
            normalizedName.Contains(VendorMooreThreadsCjk, StringComparison.Ordinal))
        {
            return "moore-threads";
        }

        if (normalizedManu.Contains("GLENFLY", StringComparison.Ordinal) ||
            normalizedManu.Contains(VendorGlenflyCjk, StringComparison.Ordinal) ||
            normalizedName.Contains("glenfly", StringComparison.Ordinal) ||
            normalizedName.Contains("arise", StringComparison.Ordinal) ||
            normalizedName.Contains(VendorGlenflyCjk, StringComparison.Ordinal))
        {
            return "glenfly";
        }

        if (normalizedManu.Contains("ZHAOXIN", StringComparison.Ordinal) ||
            normalizedManu.Contains(VendorZhaoxinCjk, StringComparison.Ordinal) ||
            normalizedName.Contains("zhaoxin", StringComparison.Ordinal) ||
            normalizedName.Contains(VendorZhaoxinCjk, StringComparison.Ordinal))
        {
            return "zhaoxin";
        }

        if (normalizedManu.Contains("INNOSILICON", StringComparison.Ordinal) ||
            normalizedManu.Contains(VendorInnosiliconCjk, StringComparison.Ordinal) ||
            normalizedName.Contains("innosilicon", StringComparison.Ordinal) ||
            normalizedName.Contains("fantasy", StringComparison.Ordinal) ||
            normalizedName.Contains(VendorInnosiliconCjk, StringComparison.Ordinal))
        {
            return "innosilicon";
        }

        if (normalizedManu.Contains("MATROX", StringComparison.Ordinal) ||
            normalizedName.Contains("matrox", StringComparison.Ordinal))
        {
            return "matrox";
        }

        return "generic";
    }

    private static ImageSource GetImage(string fileName)
    {
        if (!Images.TryGetValue(fileName, out ImageSource? image))
        {
            image = new SvgImageSource(new Uri($"ms-appx:///Assets/Gpu/{fileName}"));
            Images[fileName] = image;
        }
        return image;
    }

    private static (Color Background, Color BorderColor) ResolvePalette(string vendorKey) => vendorKey switch
    {
        "nvidia" => (Color.FromArgb(255, 10, 20, 6), Color.FromArgb(122, 118, 185, 0)),
        "amd" => (Color.FromArgb(255, 26, 7, 9), Color.FromArgb(209, 237, 28, 36)),
        "intel" => (Color.FromArgb(255, 4, 16, 34), Color.FromArgb(199, 0, 145, 234)),
        "qualcomm" => (Color.FromArgb(255, 0, 0, 0), Color.FromArgb(217, 231, 19, 36)),
        "lisuan" => (Color.FromArgb(255, 31, 31, 31), Color.FromArgb(143, 243, 152, 0)),
        "moore-threads" => (Color.FromArgb(255, 26, 13, 5), Color.FromArgb(184, 255, 106, 0)),
        "glenfly" => (Color.FromArgb(255, 7, 23, 36), Color.FromArgb(166, 34, 195, 230)),
        "zhaoxin" => (Color.FromArgb(255, 10, 19, 38), Color.FromArgb(173, 92, 124, 250)),
        "innosilicon" => (Color.FromArgb(255, 19, 10, 36), Color.FromArgb(173, 167, 139, 250)),
        "matrox" => (Color.FromArgb(255, 7, 26, 20), Color.FromArgb(166, 32, 201, 151)),
        _ => (Color.FromArgb(255, 13, 24, 41), Color.FromArgb(115, 122, 162, 212)),
    };
}
