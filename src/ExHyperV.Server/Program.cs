using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using ExHyperV.Server.Api;
using ExHyperV.Server.Hosting;
using ExHyperV.Server.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ExHyperV.Server;

internal static class Program
{
    internal static readonly string Version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    internal static async Task<int> Main(string[] args)
    {
        try { Console.OutputEncoding = new System.Text.UTF8Encoding(false); } catch (IOException) { }
        L.TryApplyEarlyFromArgs(args);
        try
        {
            var options = LaunchOptions.Parse(args);
            L.Apply(options.Language);
            switch (options.Command)
            {
                case Command.Help: Console.WriteLine(L.Get("Cli_Help")); return 0;
                case Command.Version: Console.WriteLine(Version); return 0;
                case Command.Fingerprint: case Command.Verify: case Command.Catalog:
                    var catalog = new ApiCatalog();
                    if (options.Command == Command.Catalog)
                        ServerJson.Serialize(Console.OpenStandardOutput(), new { types = catalog.Types.Count, members = catalog.Members.Count,
                            coverage = catalog.Coverage(), entries = catalog.Members.Values.Select(m => catalog.Describe(m)) }, ServerJson.Default);
                    else Console.WriteLine(catalog.ContractFingerprint);
                    if (options.Command == Command.Verify && !catalog.ContractReviewed)
                    { Console.Error.WriteLine(L.Get("Cli_ContractChanged")); return 1; }
                    return 0;
                case Command.SaveConfig:
                    new ServerConfigStore(options.StateDirectory).Save(options);
                    Console.WriteLine(L.Get("Cli_ConfigSaved")); return 0;
                case Command.Install: case Command.Uninstall:
                    return await ServiceCommandBuilder.Execute(options, args);
                case Command.SetPassword:
                    await Authentication.SetPasswordAsync(options.StateDirectory, options.Password ?? await ReadPasswordAsync());
                    Console.WriteLine(L.Get("Cli_PasswordSaved")); return 0;
                case Command.ClearPassword:
                    new PasswordStore(options.StateDirectory).Clear();
                    Console.WriteLine(L.Get("Cli_PasswordCleared")); return 0;
            }

            using var diagnostics = ExHyperV.Tools.GatewayDiagnostics.Start("Server");
            await using var app = Build(options, Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN"));
            if (!options.Service && Console.IsInputRedirected)
                _ = Task.Run(() =>
                {
                    while (Console.ReadLine() is { } line)
                        if (line == "shutdown") { app.Lifetime.StopApplication(); break; }
                });
            await app.RunAsync();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(DisplayText.Clean(error is InvalidDataException ? error.Message : error.GetBaseException().Message));
            return 2;
        }
    }

    private static async Task<string> ReadPasswordAsync()
    {
        if (Console.IsInputRedirected) return await Console.In.ReadLineAsync() ?? throw new ArgumentException(L.Get("Cli_StdinPasswordRequired"));
        Console.Error.Write(L.Get("Cli_PasswordPrompt"));
        var password = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.Error.WriteLine(); return password.ToString(); }
            if (key.Key == ConsoleKey.Backspace && password.Length > 0) password.Length--;
            else if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
        }
    }

    internal static WebApplication Build(LaunchOptions options, string? token, Action<IServiceCollection>? configure = null, TimeProvider? clock = null)
    {
        var auth = new Authentication(options, token, clock ?? TimeProvider.System);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            { Args = [], ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production });
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        if (options.Service) builder.Host.UseWindowsService(service => service.ServiceName = options.ServiceName);
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(server =>
        {
            // The validated listener is authoritative, including when Kestrel endpoint settings exist in the environment.
            var certificates = builder.Configuration.GetSection("Kestrel:Certificates").AsEnumerable(makePathsRelative: true)
                .Where(pair => pair.Value != null).ToDictionary(pair => "Certificates:" + pair.Key, pair => pair.Value);
            server.Configure(new ConfigurationBuilder().AddInMemoryCollection(certificates).Build(), reloadOnChange: false);
            server.AddServerHeader = false;
            server.Limits.MaxConcurrentConnections = 256;
            server.Limits.MaxConcurrentUpgradedConnections = 128;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
            server.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            server.Limits.MaxRequestBodySize = 16 * 1024 * 1024;
            void Configure(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions listener)
            {
                if (options.Url.Scheme == "https") listener.UseHttps();
            }
            if (options.Url.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) server.ListenLocalhost(options.Url.Port, Configure);
            else server.Listen(IPAddress.Parse(options.Url.DnsSafeHost), options.Url.Port, Configure);
        });
        builder.Services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.TypeInfoResolverChain.Insert(0, ServerWebJsonContext.Default);
            json.SerializerOptions.TypeInfoResolverChain.Add(ServerJson.ModelResolver);
        });
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(auth);
        builder.Services.AddSingleton<ApiCatalog>();
        builder.Services.AddSingleton<ApiPolicy>();
        builder.Services.AddSingleton<ApiObjects>();
        builder.Services.AddSingleton<ApiCodec>();
        builder.Services.AddSingleton<ApiExecution>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ApiExecution>());
        builder.Services.AddSingleton<CoreGateway>();
        builder.Services.AddSingleton<LoginResources>();
        builder.Services.AddHostedService(p => p.GetRequiredService<LoginResources>());
        builder.Services.AddSingleton<SocketSessions>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<SocketSessions>());
        builder.Services.AddSingleton<IConsoleSessionFactory, CoreConsoleSessionFactory>();
        builder.Services.AddSingleton<ConsoleTransport>();
        builder.Services.AddSingleton<ConsoleSlots>();
        builder.Services.AddSingleton<ConsoleDirectory>();
        builder.Services.TryAddSingleton<ExHyperV.Extensions.ExtensionSlotDiscovery>();
        builder.Services.AddSingleton(p => new ExHyperV.Extensions.ExtensionDirectory(2,
            p.GetRequiredService<ExHyperV.Extensions.ExtensionSlotDiscovery>()));
        builder.Services.AddSingleton<ConsoleSources>();
        builder.Services.AddSingleton<Func<ITelemetrySampler>>(() => new CoreTelemetrySampler());
        configure?.Invoke(builder.Services);
        if (!builder.Services.Any(s => s.ServiceType == typeof(IConsoleExtensionProvider)))
        {
            builder.Services.TryAddSingleton<ExHyperV.ConsoleIpc.ConsoleIpcDiscovery>();
            builder.Services.AddSingleton<IConsoleExtensionProvider, ConsoleIpcServerProvider>();
        }
        var app = builder.Build();
        // Synchronous HTTP calls may be waiting for a Core decision while Kestrel drains requests.
        var resources = app.Services.GetRequiredService<LoginResources>();
        app.Lifetime.ApplicationStopping.Register(resources.BeginStop);
        app.Lifetime.ApplicationStopping.Register(app.Services.GetRequiredService<SocketSessions>().BeginStop);
        var defaultCulture = L.ResolveCulture(options.Language, CultureInfo.CurrentUICulture);
        app.Use(async (context, next) =>
        {
            var previousCulture = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = ResolveRequestCulture(context, defaultCulture, previousCulture);
            ExHyperV.Properties.SR.Culture = null;
            try
            {
                await next(context);
            }
            finally
            {
                CultureInfo.CurrentUICulture = previousCulture;
            }
        });
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.UseRouting();
        app.Use((context, next) => HttpAccess.Invoke(context, next, options, auth));
        app.Use((context, next) => resources.Invoke(context, next));
        Endpoints.Map(app, options, auth);
        SocketRoutes.Map(app);
        return app;
    }

    internal static CultureInfo ResolveRequestCulture(HttpContext context, CultureInfo defaultCulture, CultureInfo ambientCulture)
    {
        if (context.Request.Query.TryGetValue("lang", out var langValues) && langValues.Count == 1)
        {
            string? rawLang = langValues[0];
            if (!string.IsNullOrWhiteSpace(rawLang) && L.TryNormalizePreference(rawLang, out string pref))
            {
                if (pref != "auto") return L.ResolveCulture(pref);
                if (context.Request.Headers.TryGetValue("Accept-Language", out var autoAccept)
                    && L.TryResolveAcceptLanguage(autoAccept.ToString()) is { } autoCulture)
                    return autoCulture;
                return L.ResolveCulture("auto", ambientCulture);
            }
        }

        if (context.Request.Headers.TryGetValue("Accept-Language", out var acceptLang)
            && L.TryResolveAcceptLanguage(acceptLang.ToString()) is { } headerCulture)
            return headerCulture;

        return defaultCulture;
    }
}
