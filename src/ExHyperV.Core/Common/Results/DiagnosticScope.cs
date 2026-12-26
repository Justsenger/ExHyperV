using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ExHyperV.Tools;

internal enum ResourceKind { Disk, Nic, Switch, Device }

// Immutable context flows with ExecutionContext, including Task.Run. Never store an argument bag.
internal sealed class DiagnosticScope : IDisposable
{
    private static readonly AsyncLocal<DiagnosticScope?> Active = new();
    private readonly DiagnosticScope? parent;
    private readonly long start = Stopwatch.GetTimestamp();
    private readonly bool visible;
    private readonly bool contextOnly;
    internal static DiagnosticScope? Current => Active.Value;
    internal Guid OperationId { get; }
    internal Guid? VmId { get; }
    internal string Module { get; }
    internal string Operation { get; }
    internal string Entry => parent?.Entry ?? Operation;
    internal string EntryModule => parent?.EntryModule ?? Module;

    internal static string ModuleName(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        int dot = name.IndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private DiagnosticScope(Guid? vmId, bool detail, string caller, string file, bool contextOnly = false)
    {
        parent = Current;
        OperationId = parent?.OperationId ?? Guid.NewGuid();
        VmId = vmId ?? parent?.VmId;
        Module = ModuleName(file);
        Operation = caller;
        this.contextOnly = contextOnly;
        visible = (parent == null || parent.contextOnly) && !detail;
        Active.Value = this;
        if (!contextOnly) Publish("Begin");
    }

    internal static DiagnosticScope? Context(string caller, string file) =>
        CoreDiagnostics.Observed && Current == null ? new(null, true, caller, file, contextOnly: true) : null;

    internal static DiagnosticScope? Invocation(string module, string method, Guid? vm, bool readOnly) =>
        CoreDiagnostics.Observed ? new(vm, false, method, module + ".cs", contextOnly: readOnly) : null;

    internal static DiagnosticScope? Begin(Guid? vmId = null, bool detail = false,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") =>
        CoreDiagnostics.Observed ? new(vmId, detail, caller, file) : null;

    private void Publish(string name) => CoreDiagnostics.Report(name,
        visible ? TraceEventType.Information : TraceEventType.Verbose,
        vmId: VmId, caller: Operation, file: Module + ".cs",
        metrics: new(ElapsedUs: (long)Stopwatch.GetElapsedTime(start).TotalMicroseconds));

    internal static event Action<ResourceKind, string>? Targeted;

    internal static void Target(ResourceKind kind, string? instance)
    {
        if (instance is not { Length: > 0 and <= 32768 }) return;
        try { Targeted?.Invoke(kind, instance); }
        catch (Exception) { /* Diagnostic identity lookup is independent of operation success. */ }
    }

    internal static void Step(string name, long? state = null, long? value = null, Guid? vmId = null,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        if (CoreDiagnostics.Observed)
            CoreDiagnostics.Report(name, TraceEventType.Verbose, vmId: vmId, caller: caller, file: file,
                metrics: new(state, value, Current is { } scope ? (long)Stopwatch.GetElapsedTime(scope.start).TotalMicroseconds : null));
    }

    public void Dispose()
    {
        if (Current != this) return;
        try { if (!contextOnly) Publish("End"); }
        finally { Active.Value = parent; }
    }
}

internal readonly record struct DiagnosticMetrics(long? State = null, long? Value = null, long? ElapsedUs = null);
