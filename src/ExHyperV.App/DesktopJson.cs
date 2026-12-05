using System.Text.Json.Serialization;
using ExHyperV.App.UI.Shared.Appearance;

namespace ExHyperV.App;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
    Converters = [typeof(JsonStringEnumConverter<StartupMode>), typeof(JsonStringEnumConverter<WindowCloseBehavior>),
        typeof(ConsoleSessionModeConverter)])]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(VmConsolePreference))]
[JsonSerializable(typeof(Dictionary<string, VmConsolePreference>))]
[JsonSerializable(typeof(AppearanceSettings))]
internal sealed partial class DesktopJson : JsonSerializerContext;
