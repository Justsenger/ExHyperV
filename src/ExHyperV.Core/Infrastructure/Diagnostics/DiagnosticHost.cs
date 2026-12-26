using System.Diagnostics;
using System.Text.Json;

namespace ExHyperV.Tools;

internal sealed class DiagnosticHost : IDisposable
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV");
    internal static string DirectoryPath => Path.Combine(Root, "Logs", "v2");
    private readonly object lifecycle = new();
    private readonly LocalTraceListener listener;
    private readonly Func<FlightRecorder, IDisposable>? attach;
    private readonly bool trace;
    private FlightRecorder? flight;
    private bool disposed;
    internal RollingLog Log { get; }
    internal FlightRecorder? Flight => Volatile.Read(ref flight);

    internal DiagnosticHost(string path, DiagnosticMode mode, Func<FlightRecorder, IDisposable>? attach, bool trace = false)
    {
        this.attach = attach;
        this.trace = trace;
        Log = new RollingLog(path, false, false);
        listener = new LocalTraceListener(Log);
        Configure(mode);
    }

    internal void Configure(DiagnosticMode mode)
    {
        lock (lifecycle)
        {
            if (disposed || mode == Log.Mode) return;
            if (mode != DiagnosticMode.Detailed) Interlocked.Exchange(ref flight, null)?.Dispose();
            bool active = Log.Mode != DiagnosticMode.Off;
            if (active && mode == DiagnosticMode.Off)
            {
                DiagnosticScope.Targeted -= Target;
                CoreDiagnostics.Structured -= listener.OnCoreEvent;
                if (trace) Trace.Listeners.Remove(listener);
            }
            Log.Configure(mode != DiagnosticMode.Off, mode == DiagnosticMode.Detailed);
            if (Log.Mode != mode) return;
            if (!active && mode != DiagnosticMode.Off)
            {
                DiagnosticScope.Targeted += Target;
                CoreDiagnostics.Structured += listener.OnCoreEvent;
                if (trace) Trace.Listeners.Add(listener);
            }
            if (mode == DiagnosticMode.Detailed && attach != null)
                Volatile.Write(ref flight, new FlightRecorder(attach));
        }
    }

    private void Target(ResourceKind kind, string raw)
    {
        var ids = Log.Ids;
        if (ids == null) return;
        string? key = kind switch
        {
            ResourceKind.Device => ids.Device(raw),
            ResourceKind.Disk => ids.Map("media", raw),
            ResourceKind.Nic => ids.Map("NicGuid", Guid.TryParse(raw, out var nic) ? nic.ToString("D") : raw),
            ResourceKind.Switch => ids.Map("SwitchId", Guid.TryParse(raw, out var sw) ? sw.ToString("D") : raw),
            _ => null
        };
        if (key == null || !Guid.TryParseExact(key, "N", out var id)) return;
        var scope = DiagnosticScope.Current;
        Log.Write(TraceEventType.Information, scope?.Module ?? "Core", "Target", item: new CoreDiagnosticEvent
        {
            Caller = scope?.Operation ?? "Other", VmId = scope?.VmId, OperationId = scope?.OperationId,
            Entry = scope?.Entry, EntryModule = scope?.EntryModule, Resource = (kind, id)
        });
    }

    internal void Write(string module, string name, string? fields = null, TraceEventType level = TraceEventType.Information) =>
        Log.Write(level, module, name, fields);

    internal void Failure(string module, string name, Exception? error, TraceEventType level = TraceEventType.Error) =>
        listener.Failure(module, name, error, level);

    internal void Clear()
    {
        lock (lifecycle) { Log.Clear(); flight?.Clear(); }
    }

    public void Dispose()
    {
        lock (lifecycle)
        {
            if (disposed) return;
            Configure(DiagnosticMode.Off);
            disposed = true;
            listener.Dispose();
            Log.Dispose();
        }
    }
}

internal sealed class GatewayDiagnostics : IDisposable
{
    private static GatewayDiagnostics? current;
    private readonly DiagnosticHost host;
    private readonly string role;
    private string settings;
    private DateTime stamp;

    private GatewayDiagnostics(string role)
    {
        this.role = role;
        settings = PreferencesPath();
        stamp = File.GetLastWriteTimeUtc(settings);
        host = new(DiagnosticHost.DirectoryPath, ReadMode(settings), null);
        host.Write(role, "Startup");
        current = this;
    }

    internal static GatewayDiagnostics? Start(string role)
    {
        try { return new(role); }
        catch (Exception) { return null; }
    }

    private static string PreferencesPath()
    {
        var path = Path.Combine(DiagnosticHost.Root, "appearance.json");
        var legacy = Path.Combine(DiagnosticHost.Root, "WinUI3", "appearance.json");
        return !File.Exists(path) && File.Exists(legacy) ? legacy : path;
    }

    internal static DiagnosticMode ReadMode(string path)
    {
        try
        {
            if (!File.Exists(path)) return DiagnosticMode.Basic;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 4194304) return DiagnosticMode.Off;
            using var data = JsonDocument.Parse(stream);
            var settings = data.RootElement;
            if (settings.TryGetProperty("LoggingEnabled", out var enabled) && !enabled.GetBoolean()) return DiagnosticMode.Off;
            return settings.TryGetProperty("VerboseDiagnostics", out var detailed) && detailed.GetBoolean()
                ? DiagnosticMode.Detailed : DiagnosticMode.Basic;
        }
        catch (Exception) { return DiagnosticMode.Off; }
    }

    // No polling timer. Recheck the desktop preference at the next invocation.
    internal static DiagnosticScope? Operation(string role)
    {
        var gateway = current;
        if (gateway == null) return null;
        try
        {
            lock (gateway)
            {
                string path = PreferencesPath();
                var next = File.GetLastWriteTimeUtc(path);
                if (gateway.stamp != next || gateway.settings != path)
                {
                    gateway.host.Configure(ReadMode(path));
                    gateway.settings = path;
                    gateway.stamp = next;
                }
            }
            return DiagnosticScope.Context("Execute", role + ".cs");
        }
        catch (Exception) { return null; }
    }

    // Both names are obtained from the resolved contract member, never the wire request.
    internal static DiagnosticScope? Invocation(string? module, string method, Guid? vm, bool readOnly) =>
        DiagnosticScope.Current == null ? null : DiagnosticScope.Invocation(module ?? "Other", method, vm, readOnly);

    internal static void Error(Exception e)
    {
        if (current is { } gateway) gateway.host.Failure(gateway.role, "ExecutionFailed", e);
    }

    public void Dispose()
    {
        current = null;
        host.Write(role, "ProcessExit");
        host.Dispose();
    }
}
