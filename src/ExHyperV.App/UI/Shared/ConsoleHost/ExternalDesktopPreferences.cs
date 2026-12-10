using ExHyperV.App.Backend;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Shared.ConsoleHost;

internal static class ExternalDesktopPreferences
{
    internal static bool PlaybackEnabled(VmQueryRow row)
    {
        var metadata = row.GetCollection(VmQueryCollection.Metadata);
        if (metadata.State != VmQueryValueState.Available) return false;
        foreach (var item in metadata.Rows)
        {
            if (item.Get(VmMetadataFields.Key).Value == VmMetadataKeys.ExternalPlayback)
                return item.Get(VmMetadataFields.Value).Value == "On";
        }
        return row.Get(VmConsoleFields.EnhancedAudioOutput) is { HasValue: true, Value: true };
    }
}
