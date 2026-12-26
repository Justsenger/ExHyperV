using System.Collections.Concurrent;
using System.Diagnostics;
using ExHyperV.Tools;

namespace ExHyperV.App.Diagnostics;

// Shared by the desktop backend and the UI components also compiled into offline tests.
internal static partial class AppDiagnostics
{
    private static DiagnosticHost? log = null;
    private static readonly ConcurrentDictionary<(string Category, string Name), byte> reported = new();

    internal static void Failure(string category, string name, Exception? error, TraceEventType level = TraceEventType.Error) =>
        log?.Failure(category, name, error, level);

    // Only fixed event names are accepted here. Repeated polling or rendering failures share one report.
    internal static void FailureOnce(string category, string name, Exception error, TraceEventType level)
    {
        if (log != null && reported.TryAdd((category, name), 0))
            Failure(category, name, error, level);
    }
}
