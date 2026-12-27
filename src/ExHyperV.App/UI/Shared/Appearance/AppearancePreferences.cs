using ExHyperV.Extensions;
using ExHyperV.Services;
using System.Text.Json.Serialization;

namespace ExHyperV.App.UI.Shared.Appearance;

internal enum StartupMode { Off, Normal, Silent }
internal enum WindowCloseBehavior { Exit, Tray }
internal enum ConsoleSessionMode { RdpBasic, RdpEnhanced, External }

[Flags]
internal enum ConsoleFullscreenBarItems
{
    None = 0,
    VmName = 1 << 0,
    Power = 1 << 1,
    SessionMode = 1 << 2,
    Audio = 1 << 3,
    Mic = 1 << 4,
    Sas = 1 << 5,
    Fps = 1 << 6,
    Screenshot = 1 << 7,
    Resolution = 1 << 8,
    Zoom = 1 << 9,
    Default = VmName | Sas | Screenshot,
    All = VmName | Power | Resolution | Zoom | SessionMode | Audio | Mic | Sas | Fps | Screenshot
}

internal sealed record VmConsolePreference
{
    public bool? AutoOpenConsole { get; init; }
    public ConsoleSessionMode? DefaultConsoleSession { get; init; }
    public ConsoleEnhancedQuality? EnhancedQuality { get; init; }
    public bool? AudioMuted { get; init; }
    public bool? MicrophoneEnabled { get; init; }
}

internal sealed partial record AppearanceSettings
{
    [JsonPropertyName("Theme")]
    public int ThemeValue { get; init; }
    public bool AccentEnabled { get; init; } = true;
    public string AccentColor { get; init; } = "#4CC2FF";
    public bool LoggingEnabled { get; init; } = true;
    public bool VerboseDiagnostics { get; init; }
    public string Language { get; init; } = "system";
    public bool AutoOpenConsole { get; init; } = false;
    public StartupMode AutoStart { get; init; }
    public string? RegisteredStartupPath { get; init; }
    public WindowCloseBehavior CloseBehavior { get; init; }
    public ConsoleSessionMode DefaultConsoleSession { get; init; }
    public ConsoleEnhancedQuality EnhancedQuality { get; init; } = ConsoleEnhancedQuality.FrameRate;
    public Dictionary<string, bool>? ExtensionEntries { get; init; }

    internal bool ShowsExtension(string slot) => ExtensionEntries?.GetValueOrDefault(slot) == true;

    internal bool ShowsConsole => ShowsExtension(ExtensionFeatures.ConsoleSlot);

    internal AppearanceSettings WithExtension(string slot, bool show)
    {
        var entries = new Dictionary<string, bool>(ExtensionEntries ?? [], StringComparer.OrdinalIgnoreCase) { [slot] = show };
        var result = this with { ExtensionEntries = entries };
        return !show && slot == ExtensionFeatures.ConsoleSlot ? result.WithoutExternalConsoleDefaults() : result;
    }
    public bool AutoCheckUpdate { get; init; } = true;
    public string DefaultPowerAction { get; init; } = "Shutdown";
    public int? ConsoleFullscreenBarMask { get; init; }
    public bool ConsoleFullscreenBarPinned { get; init; } = true;
    /// <summary>-1 is the left edge, 0 the center and 1 the right edge.</summary>
    public double ConsoleFullscreenBarPosition { get; init; }
    /// <summary>Opacity in percent while the pointer is not over the bar.</summary>
    public int ConsoleFullscreenBarOpacity { get; init; } = 100;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, VmConsolePreference>? VmConsolePreferences { get; init; }

    internal static string FormatVmPreferenceKey(Guid vmId) => vmId.ToString("D").ToLowerInvariant();

    internal bool GetAutoOpenConsole(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.AutoOpenConsole.HasValue)
            return pref.AutoOpenConsole.Value;
        return AutoOpenConsole;
    }

    internal ConsoleSessionMode GetDefaultConsoleSession(Guid vmId)
    {
        ConsoleSessionMode mode = DefaultConsoleSession;
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref)
            && pref.DefaultConsoleSession is { } vmMode && Enum.IsDefined(vmMode))
        {
            mode = vmMode;
        }
        if (!Enum.IsDefined(mode)) mode = ConsoleSessionMode.RdpBasic;
        if (!ShowsConsole && mode == ConsoleSessionMode.External) mode = ConsoleSessionMode.RdpBasic;
        return mode;
    }

    internal static ConsoleEnhancedQuality NormalizeEnhancedQualityPreference(ConsoleEnhancedQuality preference) =>
        preference switch
        {
            ConsoleEnhancedQuality.Quality or ConsoleEnhancedQuality.Balanced => ConsoleEnhancedQuality.Quality,
            _ => ConsoleEnhancedQuality.FrameRate
        };

    internal ConsoleEnhancedQuality GetEnhancedQuality(Guid vmId)
    {
        ConsoleEnhancedQuality quality = NormalizeEnhancedQualityPreference(EnhancedQuality);
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref)
            && pref.EnhancedQuality is { } vmQuality && Enum.IsDefined(vmQuality))
        {
            quality = NormalizeEnhancedQualityPreference(vmQuality);
        }
        return quality;
    }

    internal bool GetConsoleAudioMuted(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.AudioMuted.HasValue)
            return pref.AudioMuted.Value;
        return false;
    }

    internal bool GetConsoleMicrophoneEnabled(Guid vmId)
    {
        if (vmId != Guid.Empty && TryGetVmConsolePreference(vmId, out var pref) && pref.MicrophoneEnabled.HasValue)
            return pref.MicrophoneEnabled.Value;
        return false;
    }

    internal AppearanceSettings WithVmConsoleAudioMuted(Guid vmId, bool muted)
    {
        if (vmId == Guid.Empty) return this;
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.AudioMuted == muted) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { AudioMuted = muted };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmConsoleMicrophoneEnabled(Guid vmId, bool enabled)
    {
        if (vmId == Guid.Empty) return this;
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.MicrophoneEnabled == enabled) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { MicrophoneEnabled = enabled };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmAutoOpenConsole(Guid vmId, bool enabled)
    {
        if (vmId == Guid.Empty) return this with { AutoOpenConsole = enabled };
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.AutoOpenConsole == enabled) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { AutoOpenConsole = enabled };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmDefaultConsoleSession(Guid vmId, ConsoleSessionMode mode)
    {
        if (!Enum.IsDefined(mode)) mode = ConsoleSessionMode.RdpBasic;
        if (vmId == Guid.Empty) return this with { DefaultConsoleSession = mode };
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current) && current.DefaultConsoleSession == mode) return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { DefaultConsoleSession = mode };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithVmEnhancedQuality(Guid vmId, ConsoleEnhancedQuality quality)
    {
        quality = NormalizeEnhancedQualityPreference(quality);
        if (vmId == Guid.Empty) return this with { EnhancedQuality = quality };
        string key = FormatVmPreferenceKey(vmId);
        if (TryGetVmConsolePreference(vmId, out var current)
            && current.EnhancedQuality is { } existing
            && NormalizeEnhancedQualityPreference(existing) == quality)
            return this;
        var map = CloneVmPreferences();
        map[key] = (current ?? new VmConsolePreference()) with { EnhancedQuality = quality };
        return this with { VmConsolePreferences = map };
    }

    internal AppearanceSettings WithoutExternalConsoleDefaults()
    {
        var globalMode = DefaultConsoleSession == ConsoleSessionMode.External ? ConsoleSessionMode.RdpBasic : DefaultConsoleSession;
        var map = NormalizeVmConsolePreferences(VmConsolePreferences, allowExternal: false);
        return this with { DefaultConsoleSession = globalMode, VmConsolePreferences = map };
    }

    internal static Dictionary<string, VmConsolePreference>? NormalizeVmConsolePreferences(
        Dictionary<string, VmConsolePreference>? source,
        bool allowExternal)
    {
        if (source == null || source.Count == 0) return null;
        Dictionary<string, VmConsolePreference>? result = null;
        foreach (var (rawKey, rawValue) in source)
        {
            if (rawValue == null || !Guid.TryParse(rawKey, out var vmId) || vmId == Guid.Empty) continue;
            ConsoleSessionMode? mode = rawValue.DefaultConsoleSession is { } m && Enum.IsDefined(m)
                ? (!allowExternal && m == ConsoleSessionMode.External ? ConsoleSessionMode.RdpBasic : m)
                : null;
            ConsoleEnhancedQuality? quality = rawValue.EnhancedQuality is { } q && Enum.IsDefined(q)
                ? NormalizeEnhancedQualityPreference(q)
                : null;
            if (!rawValue.AutoOpenConsole.HasValue && !mode.HasValue && !quality.HasValue &&
                !rawValue.AudioMuted.HasValue && !rawValue.MicrophoneEnabled.HasValue) continue;
            result ??= new Dictionary<string, VmConsolePreference>(StringComparer.OrdinalIgnoreCase);
            result[FormatVmPreferenceKey(vmId)] = new VmConsolePreference
            {
                AutoOpenConsole = rawValue.AutoOpenConsole,
                DefaultConsoleSession = mode,
                EnhancedQuality = quality,
                AudioMuted = rawValue.AudioMuted,
                MicrophoneEnabled = rawValue.MicrophoneEnabled
            };
        }
        return result;
    }

    private bool TryGetVmConsolePreference(Guid vmId, out VmConsolePreference preference)
    {
        preference = null!;
        if (VmConsolePreferences == null || VmConsolePreferences.Count == 0) return false;
        string key = FormatVmPreferenceKey(vmId);
        if (VmConsolePreferences.TryGetValue(key, out var exact) && exact != null)
        {
            preference = exact;
            return true;
        }
        foreach (var (entryKey, entryValue) in VmConsolePreferences)
        {
            if (entryValue != null && Guid.TryParse(entryKey, out var parsed) && parsed == vmId)
            {
                preference = entryValue;
                return true;
            }
        }
        return false;
    }

    private Dictionary<string, VmConsolePreference> CloneVmPreferences()
        => NormalizeVmConsolePreferences(VmConsolePreferences, allowExternal: true)
            ?? new Dictionary<string, VmConsolePreference>(StringComparer.OrdinalIgnoreCase);
}
