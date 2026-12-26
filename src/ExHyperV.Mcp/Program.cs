using ExHyperV.Mcp;
// Hosting pattern adapted from the official MCP C# QuickstartWeatherServer.
// Source and license are recorded in THIRD-PARTY-NOTICES.txt.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Catalog;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Tools.Console;
using ExHyperV.Mcp.Vm;
using ExHyperV.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Extensions.Tasks;
using SysConsole = System.Console;

try { SysConsole.OutputEncoding = new System.Text.UTF8Encoding(false); } catch (IOException) { }
L.TryApplyEarlyFromArgs(args);

if (args.Length > 0 && args[0] is "--doctor" or "--print-config")
{
    try
    {
        string[] options = args[1..];
        if (!options.Contains("--access"))
            options = ["--access", "read", .. options];
        if (options.Contains("--url") || options.Contains("--transport"))
            throw new ArgumentException(L.Get("Cli_Local"));
        var settings = McpLaunchOptions.Parse(options);
        if (settings.Tools != null) _ = settings.Definitions;
        var config = new { mcpServers = new { exhyperv = new { command = Environment.ProcessPath, args = options } } };
        var json = new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = McpJson.ModelResolver, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        if (args[0] == "--print-config")
            SysConsole.WriteLine(McpJson.Serialize(config, json));
        else
        {
            var names = ToolRegistry.Create(settings).Select(t => t.ProtocolTool.Name).ToArray();
            bool contractReviewed = new ApiCatalog().ContractReviewed;
            var host = await HyperVHostService.GetHyperVDiagnosticsAsync();
            bool admin = ServerAndHostTools.IsCurrentProcessAdministrator();
            SysConsole.WriteLine(McpJson.Serialize(new
            {
                version = GetInformationalVersion(), architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                isAdministrator = admin, isReady = host.IsReady, isInstalled = host.IsInstalled, statusText = host.StatusText, contractReviewed,
                profile = settings.Profile, loading = settings.Loading, access = settings.Access, readOnly = settings.ReadOnly, tools = names,
                next = !contractReviewed ? L.Get("Cli_ContractChanged") : !host.IsReady ? host.StatusText : L.Get(admin ? "Cli_Ready" : "Cli_Admin"), config
            }, json));
            if (!host.IsReady || !admin || !contractReviewed) Environment.ExitCode = 1;
        }
    }
    catch (ArgumentException error)
    {
        SysConsole.Error.WriteLine(error.Message);
        Environment.ExitCode = 2;
    }
    return;
}

if (TryParseUtilityCommand(args, out string? utilityCommand, out string? utilityError))
{
    switch (utilityCommand)
    {
        case "help":
            SysConsole.WriteLine(L.Get("Cli_Help"));
            return;
        case "version":
            SysConsole.WriteLine($"ExHyperV.Mcp {GetInformationalVersion()} ({RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()})");
            return;
        case "contract-fingerprint":
        case "verify-contracts":
            {
                var catalog = new ApiCatalog();
                SysConsole.WriteLine(catalog.ContractFingerprint);
                if (utilityCommand == "verify-contracts" && !catalog.ContractReviewed)
                {
                    SysConsole.Error.WriteLine(L.Get("Cli_ContractChanged"));
                    Environment.ExitCode = 1;
                }
                return;
            }
        case "api-catalog":
            {
                var catalog = new ApiCatalog();
                SysConsole.WriteLine(McpJson.Serialize(new
                {
                    types = catalog.Types.Count,
                    members = catalog.Members.Count,
                    coverage = catalog.Coverage(),
                    entries = catalog.Members.Values.Select(member => catalog.Describe(member))
                }, new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = McpJson.ModelResolver, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                return;
            }
    }
}
else if (utilityError is not null)
{
    SysConsole.Error.WriteLine(utilityError);
    Environment.ExitCode = 2;
    return;
}

McpLaunchOptions launch;
try
{
    launch = McpLaunchOptions.Parse(args);
    if (launch.Tools != null) _ = launch.Definitions;
}
catch (ArgumentException error)
{
    SysConsole.Error.WriteLine(error.Message);
    Environment.ExitCode = 2;
    return;
}
Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", null);
using var diagnostics = ExHyperV.Tools.GatewayDiagnostics.Start("Mcp");

if (launch.Transport == "http")
{
    // The portable executable may share its folder with unrelated apps. Do not
    // discover appsettings files or watch the installation directory for changes.
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
    builder.Configuration.AddEnvironmentVariables().AddEnvironmentVariables("ASPNETCORE_");
    builder.Services.AddRoutingCore();
    builder.WebHost.UseKestrelCore();
    builder.WebHost.UseKestrelHttpsConfiguration();
    builder.WebHost.UseUrls(launch.Url!.GetLeftPart(UriPartial.Authority));
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.Configure(builder.Configuration.GetSection("Kestrel"), reloadOnChange: false);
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
    app.Use(async (context, next) =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, app.Lifetime.ApplicationStopping);
        var originalAborted = context.RequestAborted;
        context.RequestAborted = linked.Token;
        try { await HttpAccess.InvokeAsync(context, next, launch); }
        finally { context.RequestAborted = originalAborted; }
    });
    app.MapMcp("/mcp");
    SysConsole.Error.WriteLine(L.Format("Cli_HttpListening", launch.Url.GetLeftPart(UriPartial.Authority), launch.Authentication, L.CurrentLanguageCode));
    await app.RunAsync();
}
else
{
    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WLOG_LEVEL")))
        Environment.SetEnvironmentVariable("WLOG_LEVEL", "OFF");
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory });
    ConfigureServices(builder, launch);
    await builder.Build().RunAsync();
}

static void ConfigureServices(IHostApplicationBuilder builder, McpLaunchOptions launch)
{
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
    if (launch.Transport != "http")
    {
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);
    }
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
    // Stop transports first, then drain durable receipts before releasing Core objects.
    var executionHostDescriptor = ServiceDescriptor.Singleton<IHostedService>(provider =>
    {
        // Resolve the factory singleton so the host owns and disposes the task-store lock.
        provider.GetRequiredService<PersistentTaskStore>();
        var execution = provider.GetRequiredService<ApiExecution>();
        provider.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(execution.BeginStop);
        return execution;
    });
    var journalHostDescriptor = ServiceDescriptor.Singleton<IHostedService>(provider => provider.GetRequiredService<InvocationJournal>());
    int firstHostedService = -1;
    for (int i = 0; i < builder.Services.Count; i++)
    {
        if (builder.Services[i].ServiceType == typeof(IHostedService))
        {
            firstHostedService = i;
            break;
        }
    }
    if (firstHostedService < 0) firstHostedService = builder.Services.Count;
    builder.Services.Insert(firstHostedService, executionHostDescriptor);
    builder.Services.Insert(firstHostedService + 1, journalHostDescriptor);

    // VM & Console Domain Services
    builder.Services.AddSingleton<OsCatalogService>();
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
    builder.Services.AddSingleton<OsCatalogTools>();
    builder.Services.AddSingleton<GuestSessions>();
    builder.Services.AddSingleton(provider => new GuestConditions(provider.GetRequiredService<GuestSessions>(),
        provider.GetRequiredService<IHyperVKvpBridge>(), provider.GetRequiredService<VmScopeGuard>()));
    builder.Services.AddSingleton<GuestCredentials>();
    builder.Services.AddSingleton<GuestCredentialTools>();
    builder.Services.AddSingleton<GuestExecutionTools>();
    builder.Services.AddSingleton<GuestFileTools>();
    builder.Services.AddSingleton<GuestStatusTools>();
    builder.Services.AddSingleton<GuestDisks>();
    builder.Services.AddSingleton<GuestDiskTools>();
    builder.Services.AddSingleton<ConsoleRecordTools>();
    builder.Services.AddSingleton<GuestOfflineTools>();
    builder.Services.AddSingleton<VmTools>();
    builder.Services.AddSingleton<CompactVmTools>();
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

    var toolNames = launch.Definitions.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
    var exposed = new Lazy<Dictionary<string, ModelContextProtocol.Server.McpServerTool>>(
        () => launch.Surface.ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal));
    var mcp = builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "ExHyperV", Version = GetInformationalVersion() };
        options.ServerInstructions = ToolRegistry.Instructions(launch);
    }).WithListToolsHandler((_, _) => ValueTask.FromResult(new ModelContextProtocol.Protocol.ListToolsResult
    {
        Tools = launch.Surface.Select(t => t.ProtocolTool).ToArray()
    })).WithCallToolHandler((request, token) =>
    {
        // Resolve against the public surface even if the client calls before listing.
        if (request.Params?.Name is not { } name || !exposed.Value.TryGetValue(name, out var target))
            return ValueTask.FromResult(ToolReply.Normalize(ToolReply.Error(L.Get("Access_Denied"))));
        request.MatchedPrimitive = target;
        return target.InvokeAsync(request, token);
    }).WithPrompts(McpPrompts.Create(toolNames, launch.Discover)).WithTasks(taskStore);
    if (toolNames.Contains("core_api_list") && toolNames.Contains("core_api_describe"))
        mcp.WithResources(CoreResources.Create());

    if (launch.Transport == "http") mcp.WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless);
    else mcp.WithStdioServerTransport();
}

static string GetInformationalVersion() =>
    typeof(ApiCatalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
    ?? typeof(ApiCatalog).Assembly.GetName().Version?.ToString()
    ?? "unknown";

static bool TryParseUtilityCommand(string[] args, out string? command, out string? error)
{
    command = null;
    error = null;
    string? langArg = null;
    bool sawNonUtilityArg = false;
    string? firstNonUtilityArg = null;

    for (int i = 0; i < args.Length; i++)
    {
        string arg = args[i];
        if (arg == "--lang")
        {
            if (++i >= args.Length)
            {
                error = L.Format("Err_MissingArgValue", arg);
                return false;
            }
            langArg = args[i];
            continue;
        }

        if (arg is "--help" or "-h")
        {
            if (command is not null && command != "help")
            {
                error = L.Format("Err_UnknownArg", arg);
                return false;
            }
            command = "help";
            continue;
        }

        if (arg is "--version" or "-v" or "-V")
        {
            if (command is not null && command != "version")
            {
                error = L.Format("Err_UnknownArg", arg);
                return false;
            }
            command = "version";
            continue;
        }

        if (arg == "--contract-fingerprint")
        {
            if (command is not null && command is not ("contract-fingerprint" or "verify-contracts"))
            {
                error = L.Format("Err_UnknownArg", arg);
                return false;
            }
            command ??= "contract-fingerprint";
            continue;
        }

        if (arg == "--verify-contracts")
        {
            if (command is not null && command is not ("contract-fingerprint" or "verify-contracts"))
            {
                error = L.Format("Err_UnknownArg", arg);
                return false;
            }
            command = "verify-contracts";
            continue;
        }

        if (arg == "--api-catalog")
        {
            if (command is not null && command != "api-catalog")
            {
                error = L.Format("Err_UnknownArg", arg);
                return false;
            }
            command = "api-catalog";
            continue;
        }

        sawNonUtilityArg = true;
        firstNonUtilityArg ??= arg;
        if (arg is "--transport" or "--url" or "--toolsets" or "--tools" or "--profile" or "--access" or "--loading" or "--allowed-iso-paths" or "--vm-allowlist" or "--vm-write-allowlist" or "--allowed-vhd-paths")
        {
            if (i + 1 < args.Length) i++;
        }
    }

    if (command is null)
        return false;

    if (sawNonUtilityArg)
    {
        error = L.Format("Err_UnknownArg", firstNonUtilityArg);
        return false;
    }

    if (langArg is not null)
    {
        try { L.Apply(langArg); }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    return true;
}
