using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tools.Console;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Tests.Fakes;

internal sealed class ConsoleToolSuite
{
    public ConsoleSessionTools Session { get; }
    public ConsoleVisionTools Vision { get; }
    public ConsoleInputTools Input { get; }
    public ConsoleMediaTools Media { get; }

    public ConsoleToolSuite(
        ConsoleSessions sessions,
        IConsoleOcrEngine? ocr = null,
        Func<Guid, Task<ApiResponse>>? sendCad = null,
        Func<Guid, CancellationToken, Task<object?>>? queryHostVmDiagnostic = null,
        Func<Guid, string?, Task<(string CheckpointId, string Name)>>? createCheckpoint = null,
        Func<Guid, string, Task<string>>? applyCheckpoint = null,
        Func<Guid, string, Task>? deleteCheckpoint = null,
        SerialConsoleSessions? serialSessions = null,
        TempIsoDeliveries? isoDeliveries = null,
        McpLaunchOptions? launch = null,
        Func<Guid, CancellationToken, Task<VmState?>>? queryVmState = null,
        VmScopeGuard? scopeGuard = null)
    {
        var engine = ocr ?? new FakeConsoleOcrEngine();
        var executor = new ConsoleInputExecutor(engine, sendCad ?? (_ => Task.FromResult(ApiResponse.Ok())));
        Action noopAdmin = static () => { };

        Session = new ConsoleSessionTools(
            sessions,
            engine,
            noopAdmin,
            createCheckpoint,
            applyCheckpoint,
            deleteCheckpoint,
            serialSessions,
            isoDeliveries,
            launch,
            queryVmState,
            scopeGuard);
        Vision = new ConsoleVisionTools(sessions, engine, executor, noopAdmin, queryHostVmDiagnostic, launch);
        Input = new ConsoleInputTools(sessions, executor, engine, noopAdmin, launch);
        Media = new ConsoleMediaTools(sessions, noopAdmin);
    }
}
