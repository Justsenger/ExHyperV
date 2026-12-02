// Hosting pattern adapted from the official MCP C# QuickstartWeatherServer.
// Source and license are recorded in THIRD-PARTY-NOTICES.txt.
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Tools.Console;
using ExHyperV.Mcp.Vm;
using ExHyperV.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Extensions.Tasks;
using SysConsole = System.Console;

SysConsole.OutputEncoding = System.Text.Encoding.UTF8;
L.TryApplyEarlyFromArgs(args);

if (args.Contains("--help", StringComparer.Ordinal))
{
    SysConsole.WriteLine(L.Get("Cli_Help"));
    return;
}

if (args.Contains("--contract-fingerprint", StringComparer.Ordinal) || args.Contains("--verify-contracts", StringComparer.Ordinal))
{
    var catalog = new ApiCatalog();
    SysConsole.WriteLine(catalog.ContractFingerprint);
    if (args.Contains("--verify-contracts", StringComparer.Ordinal) && !catalog.ContractReviewed)
    {
        SysConsole.Error.WriteLine(L.Get("Cli_ContractChanged"));
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Contains("--api-catalog", StringComparer.Ordinal))
{
    var catalog = new ApiCatalog();
    SysConsole.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
    {
        types = catalog.Types.Count,
        members = catalog.Members.Count,
        coverage = catalog.Coverage(),
        entries = catalog.Members.Values.Select(member => catalog.Describe(member))
    }));
    return;
}

McpLaunchOptions launch;
try { launch = McpLaunchOptions.Parse(args); }
catch (ArgumentException error)
{
    SysConsole.Error.WriteLine(error.Message);
    Environment.ExitCode = 2;
    return;
}

if (launch.Transport == "http")
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
    builder.WebHost.UseUrls(launch.Url!.GetLeftPart(UriPartial.Authority));
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxRequestBodySize = 24L * 1024 * 1024;
        options.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
        options.Limits.MaxRequestHeaderCount = 64;
        options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
        options.Limits.MaxConcurrentConnections = 64;
    });
    ConfigureServices(builder, launch);
    var app = builder.Build();
    app.Use((context, next) => HttpAccess.InvokeAsync(context, next, launch));
    app.MapMcp("/mcp");
    SysConsole.Error.WriteLine(L.Format("Cli_HttpListening", launch.Url.GetLeftPart(UriPartial.Authority), launch.Authentication, L.CurrentLanguageCode));
    await app.RunAsync();
}
else
{
    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WLOG_LEVEL")))
        Environment.SetEnvironmentVariable("WLOG_LEVEL", "OFF");
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], ContentRootPath = AppContext.BaseDirectory });
    ConfigureServices(builder, launch);
    await builder.Build().RunAsync();
}

static void ConfigureServices(IHostApplicationBuilder builder, McpLaunchOptions launch)
{
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
    builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromMinutes(2));

    // Hosting & Persistence
    builder.Services.AddSingleton(launch);
    builder.Services.AddSingleton<InvocationJournal>();
    var taskStore = new PersistentTaskStore();
    builder.Services.AddSingleton<PersistentTaskStore>(_ => taskStore);

    // Core Reflection & Runtime Lease Engine
    builder.Services.AddSingleton<ApiCatalog>();
    builder.Services.AddSingleton<ApiPolicy>();
    builder.Services.AddSingleton<ApiObjects>();
    builder.Services.AddSingleton<ApiCodec>();
    builder.Services.AddSingleton<ApiExecution>();
    builder.Services.AddHostedService(provider =>
    {
        // Resolve the factory singleton so the host owns and disposes the task-store lock.
        provider.GetRequiredService<PersistentTaskStore>();
        return provider.GetRequiredService<ApiExecution>();
    });

    // VM & Console Domain Services
    builder.Services.AddSingleton<VmQueryService>();
    builder.Services.AddSingleton<VmScopeGuard>();
    builder.Services.AddSingleton<VmGpuService>();
    builder.Services.AddSingleton<VmCheckpointCoordinator>();
    builder.Services.AddSingleton<GpuSessions>();
    builder.Services.AddSingleton<IHyperVKvpBridge, CoreHyperVKvpBridge>();
    builder.Services.AddSingleton<TempIsoDeliveries>(provider =>
        new TempIsoDeliveries(
            provider.GetRequiredService<ApiObjects>(),
            provider.GetRequiredService<VmQueryService>(),
            launch.AllowedIsoPaths));
    builder.Services.AddSingleton<ConsoleSessions>();
    builder.Services.AddSingleton<SerialConsoleSessions>();
    builder.Services.AddSingleton<IConsoleOcrEngine, WindowsConsoleOcrEngine>();
    builder.Services.AddSingleton<ConsoleInputExecutor>();

    // Thin MCP Tool & Resource Facades
    builder.Services.AddSingleton<CoreResources>();
    builder.Services.AddSingleton<ServerAndHostTools>();
    builder.Services.AddSingleton<VmTools>();
    builder.Services.AddSingleton<VmIsoTools>();
    builder.Services.AddSingleton<VmCheckpointTools>();
    builder.Services.AddSingleton<VmKvpTools>();
    builder.Services.AddSingleton<GpuTools>();
    builder.Services.AddSingleton<ConsoleSessionTools>();
    builder.Services.AddSingleton<ConsoleVisionTools>();
    builder.Services.AddSingleton<ConsoleInputTools>();
    builder.Services.AddSingleton<ConsoleMediaTools>();
    builder.Services.AddSingleton<ConsoleSerialTools>();
    builder.Services.AddSingleton<ApiTools>();

    var mcp = builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "ExHyperV", Version = "2.0.0-Alpha" };
        options.ServerInstructions = L.Get(launch.IsLite ? "Server_Instructions_Lite" : "Server_Instructions");
    }).WithTools(ToolRegistry.Create(launch)).WithResources(CoreResources.Create()).WithPrompts(McpPrompts.Create()).WithTasks(taskStore);

    if (launch.Transport == "http") mcp.WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless);
    else mcp.WithStdioServerTransport();
}
