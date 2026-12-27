using System.Globalization;
using System.Text.Json;
using ExHyperV.App.Localization;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Appearance;

internal sealed partial record AppearanceSettings
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ElementTheme Theme { get => (ElementTheme)ThemeValue; init => ThemeValue = (int)value; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ConsoleFullscreenBarItems FullscreenBarItems =>
        ConsoleFullscreenBarMask.HasValue
            ? (ConsoleFullscreenBarItems)(ConsoleFullscreenBarMask.Value & (int)ConsoleFullscreenBarItems.All)
            : ConsoleFullscreenBarItems.Default;

    internal static string NormalizePowerAction(string? value)
        => string.Equals(value, "Save", StringComparison.OrdinalIgnoreCase) ? "Save" : "Shutdown";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ExHyperV", "appearance.json");

    private static string LegacyFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ExHyperV", "WinUI3", "appearance.json");

    public static AppearanceSettings Load(out Exception? loadError)
    {
        loadError = null;
        try
        {
            string path = File.Exists(FilePath) ? FilePath : LegacyFilePath;
            if (!File.Exists(path)) return new();
            var value = JsonSerializer.Deserialize(File.ReadAllText(path), DesktopJson.Default.AppearanceSettings);
            if (value == null || !Enum.IsDefined(value.Theme) || !TryParseColor(value.AccentColor, out _)) return new();
            var defaultSession = Enum.IsDefined(value.DefaultConsoleSession) ? value.DefaultConsoleSession : ConsoleSessionMode.RdpBasic;
            return value with
            {
                Language = L10n.NormalizePreference(value.Language),
                AutoStart = Enum.IsDefined(value.AutoStart) ? value.AutoStart : StartupMode.Off,
                CloseBehavior = Enum.IsDefined(value.CloseBehavior) ? value.CloseBehavior : WindowCloseBehavior.Exit,
                DefaultConsoleSession = defaultSession,
                EnhancedQuality = Enum.IsDefined(value.EnhancedQuality) ? value.EnhancedQuality : ExHyperV.Services.ConsoleEnhancedQuality.FrameRate,
                VerboseDiagnostics = value.LoggingEnabled && value.VerboseDiagnostics,
                DefaultPowerAction = NormalizePowerAction(value.DefaultPowerAction),
                VmConsolePreferences = NormalizeVmConsolePreferences(value.VmConsolePreferences, allowExternal: true)
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        {
            loadError = exception;
            return new();
        }
    }

    public string? Save()
    {
        string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, DesktopJson.Default.AppearanceSettings));
            File.Move(temporary, FilePath, overwrite: true);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return L10n.Format("Settings_AppearanceSaveFailed", CoreMessageResolver.ResolveRuntimeMessage(exception));
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A leftover temporary file can be removed after the next successful save.
            }
        }
    }

    public static bool TryParseColor(string? text, out Color color)
    {
        color = default;
        if (text is not { Length: 7 } || text[0] != '#' ||
            !uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return false;
        color = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
