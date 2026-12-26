using System.Diagnostics;

namespace ExHyperV.Tools;

internal sealed class LocalTraceListener(RollingLog log) : TraceListener
{
    internal void OnCoreEvent(CoreDiagnosticEvent item) =>
        log.Write(item.Level, item.Category, item.EventName, timestamp: item.Timestamp, item: item);

    internal void Failure(string category, string name, Exception? error, TraceEventType level = TraceEventType.Error)
    {
        // A managed exception may override Message and ToString. Neither is consulted here.
        var scope = DiagnosticScope.Current;
        log.Write(level, category, name, item: new CoreDiagnosticEvent
        {
            ExceptionType = error?.GetType().FullName, HResult = error?.HResult,
            OperationId = scope?.OperationId, Entry = scope?.Entry, EntryModule = scope?.EntryModule, VmId = scope?.VmId
        });
    }

    public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? format, params object?[]? args)
    {
        string name = format switch
        {
            "UI operation canceled: {0}" => "UiOperationCancelled",
            "UI event failed: {0}" => "UiEventFailed",
            "Could not display UI event failure: {0}" => "UiFeedbackFailed",
            "Host telemetry loop stopped: {0}" => "HostTelemetryStopped",
            "VM page cleanup failed: {0}" => "VmPageCleanupFailed",
            "Host page cleanup failed: {0}" => "HostPageCleanupFailed",
            _ => "TraceEvent"
        };
        if (args is [Exception error]) Failure("Trace", name, error, type);
        else if (type is TraceEventType.Critical or TraceEventType.Error or TraceEventType.Warning)
            log.Write(type, "Trace", name, $"id={id}");
    }

    public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? message) =>
        TraceEvent(cache, source, type, id, message, null);
    public override void Write(string? message) { }
    public override void WriteLine(string? message) { }
}
