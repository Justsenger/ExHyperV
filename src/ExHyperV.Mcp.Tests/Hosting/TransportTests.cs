using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Tests.Fakes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class TransportTests
{
    private string directory = null!;
    private string? isolatedExecutable;
    private static string Exe => Environment.GetEnvironmentVariable("EXHYPERV_TEST_MCP_PACKAGE")
        ?? Path.ChangeExtension(typeof(ApiCatalog).Assembly.Location, ".exe");

    // Package runs also cover extraction into a folder shared with another application.
    // The framework-dependent test host needs its original sibling assemblies.
    private string ExecutableBesideUnrelatedSettings()
    {
        if (Environment.GetEnvironmentVariable("EXHYPERV_TEST_MCP_PACKAGE") is not { } package)
            return Exe;
        string folder = Directory.CreateDirectory(Path.Combine(directory, "共享 目录")).FullName;
        string executable = Path.Combine(folder, Path.GetFileName(package));
        File.Copy(package, executable);
        isolatedExecutable = executable;
        File.WriteAllText(Path.Combine(folder, "appsettings.json"), "{ invalid neighboring application configuration");
        return executable;
    }

    [TestInitialize]
    public void Initialize() => directory = TestStorage.CreatePath();

    [TestCleanup]
    public void Cleanup()
    {
        // Windows may still hold the executable image briefly after WaitForExitAsync.
        // Only retry deleting the test-owned copy, and propagate a persistent failure.
        if (isolatedExecutable != null)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { File.Delete(isolatedExecutable); break; }
                catch (UnauthorizedAccessException) when (attempt < 10) { Thread.Sleep(50); }
                catch (IOException) when (attempt < 10) { Thread.Sleep(50); }
            }
        }
        TestStorage.Delete(directory);
    }

    [TestMethod]
    public async Task StdioListsContractsReturnsStructuredDataAndFiltersTools()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Command = Exe,
            Arguments = ["--access", "read", "--loading", "all", "--toolsets", "vm,core"],
            EnvironmentVariables = new Dictionary<string, string?> { ["EXHYPERV_MCP_STATE_DIRECTORY"] = directory }
        }), cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.IsTrue(tools.All(tool => tool.ProtocolTool.OutputSchema.HasValue));
        Assert.IsFalse(tools.Any(tool => tool.Name == "vm_power"));

        var result = await client.CallToolAsync("core_api_list", new Dictionary<string, object?> { ["search"] = "GetVmMemorySettingsAsync" }, cancellationToken: timeout.Token);
        Assert.IsFalse(result.IsError == true);
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("success").GetBoolean());
        Assert.AreEqual(1, result.StructuredContent.Value.GetProperty("data").GetProperty("total").GetInt32());

        var blocked = await client.CallToolAsync("core_api_query", new Dictionary<string, object?>
        {
            ["apiId"] = "M:ExHyperV.Services.ArpSnoopService.Start"
        }, cancellationToken: timeout.Token);
        Assert.IsTrue(blocked.IsError);

        var resources = await client.ListResourcesAsync(cancellationToken: timeout.Token);
        Assert.IsTrue(resources.Any(resource => resource.Uri == "exhyperv://core/api"));
    }

    [TestMethod]
    public async Task HttpRetainsTasksAcrossRequestsAndRequiresConfiguredToken()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        string token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(ExecutableBesideUnrelatedSettings())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[] { "--profile", "full", "--transport", "http", "--url", $"http://127.0.0.1:{port}", "--access", "read", "--loading", "all" })
            start.ArgumentList.Add(argument);
        start.Environment["EXHYPERV_MCP_TOKEN"] = token;
        start.Environment["EXHYPERV_MCP_STATE_DIRECTORY"] = directory;

        using var process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            var endpoint = new Uri($"http://127.0.0.1:{port}/mcp");
            for (int i = 0; ; i++)
            {
                if (process.HasExited) Assert.Fail(await errors);
                try
                {
                    using var response = await http.GetAsync(endpoint, timeout.Token);
                    Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
                    break;
                }
                catch (HttpRequestException) when (i < 100)
                {
                    await Task.Delay(100, timeout.Token);
                }
            }

            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new()
            {
                Endpoint = endpoint,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
            }, http, ownsHttpClient: false), cancellationToken: timeout.Token);

            var result = await client.CallToolWithPollingAsync(new CallToolRequestParams
            {
                Name = "core_api_list",
                Arguments = new Dictionary<string, JsonElement> { ["limit"] = JsonSerializer.SerializeToElement(1) }
            }, cancellationToken: timeout.Token);
            Assert.IsFalse(result.IsError == true);
            Assert.IsTrue(result.StructuredContent!.Value.GetProperty("success").GetBoolean());
            Assert.IsTrue(Directory.EnumerateFiles(Path.Combine(directory, "tasks"), "*.json").Any());
            var receipts = await client.CallToolAsync("server_requests",
                new Dictionary<string, object?> { ["lookupKey"] = "unsubmitted" }, cancellationToken: timeout.Token);
            Assert.AreEqual(0, receipts.StructuredContent!.Value.GetProperty("data").GetProperty("total").GetInt32());
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            await Task.WhenAll(errors, output);
        }
    }

    [TestMethod]
    public async Task HttpAccessRejectsCrossSiteFetchMetadataAndSetsSecurityHeaders()
    {
        var loopbackOpts = ExHyperV.Mcp.Hosting.McpLaunchOptions.Parse(["--transport", "http", "--url", "http://127.0.0.1:5188"]);

        var okCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        okCtx.Request.Scheme = "http";
        okCtx.Request.Host = new("127.0.0.1:5188");
        okCtx.Connection.RemoteIpAddress = IPAddress.Loopback;
        await ExHyperV.Mcp.Hosting.HttpAccess.InvokeAsync(okCtx, _ => Task.CompletedTask, loopbackOpts);
        Assert.AreEqual(200, okCtx.Response.StatusCode);
        Assert.AreEqual("nosniff", okCtx.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.AreEqual("DENY", okCtx.Response.Headers["X-Frame-Options"].ToString());

        foreach (string fetchSite in new[] { "cross-site", "same-site" })
        {
            var crossCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            crossCtx.Request.Scheme = "http";
            crossCtx.Request.Host = new("127.0.0.1:5188");
            crossCtx.Connection.RemoteIpAddress = IPAddress.Loopback;
            crossCtx.Request.Headers["Sec-Fetch-Site"] = fetchSite;
            await ExHyperV.Mcp.Hosting.HttpAccess.InvokeAsync(crossCtx, _ => Task.CompletedTask, loopbackOpts);
            Assert.AreEqual(403, crossCtx.Response.StatusCode, fetchSite);
        }

        string prevToken = Environment.GetEnvironmentVariable("EXHYPERV_MCP_TOKEN") ?? "";
        try
        {
            string testToken = "ExHV_IPv6_Test_Token_0123456789ab";
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", testToken);
            var ipv6Opts = ExHyperV.Mcp.Hosting.McpLaunchOptions.Parse(["--transport", "http", "--url", "http://[2001:db8::1]:5188"]);
            var v6Ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            v6Ctx.Request.Scheme = "http";
            v6Ctx.Request.Host = new("[2001:DB8:0:0:0:0:0:1]:5188");
            v6Ctx.Request.Headers.Authorization = "Bearer " + testToken;
            v6Ctx.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8::9");
            await ExHyperV.Mcp.Hosting.HttpAccess.InvokeAsync(v6Ctx, _ => Task.CompletedTask, ipv6Opts);
            Assert.AreEqual(200, v6Ctx.Response.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXHYPERV_MCP_TOKEN", string.IsNullOrEmpty(prevToken) ? null : prevToken);
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunMcpCliAsync(
        string[] args,
        Dictionary<string, string?>? envOverrides = null)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);
        if (envOverrides is not null)
        {
            foreach (var (k, v) in envOverrides)
            {
                if (v is null) psi.Environment.Remove(k);
                else psi.Environment[k] = v;
            }
        }

        using var proc = Process.Start(psi)!;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await proc.WaitForExitAsync(timeout.Token);
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    [TestMethod]
    public async Task CliRejectsInvalidArgumentsAndLanHttpWithoutTokenWithExitCode2AndEmptyStdout()
    {
        string[][] invalidCases =
        [
            ["--unknown"],
            ["--bogus", "--help"],
            ["--lang", "-v"]
        ];

        foreach (string[] caseArgs in invalidCases)
        {
            var (exitCode, stdout, stderr) = await RunMcpCliAsync(caseArgs);
            Assert.AreEqual(2, exitCode, $"Args [{string.Join(' ', caseArgs)}] should exit 2, stderr={stderr}");
            Assert.AreEqual(string.Empty, stdout, $"Args [{string.Join(' ', caseArgs)}] must keep stdout empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(stderr), $"Args [{string.Join(' ', caseArgs)}] must report error to stderr.");
        }

        var lanResult = await RunMcpCliAsync(
            ["--transport", "http", "--url", "http://0.0.0.0:5188"],
            new Dictionary<string, string?> { ["EXHYPERV_MCP_TOKEN"] = null });
        Assert.AreEqual(2, lanResult.ExitCode, lanResult.Stderr);
        Assert.AreEqual(string.Empty, lanResult.Stdout);
        Assert.IsFalse(string.IsNullOrWhiteSpace(lanResult.Stderr));
    }

    [TestMethod]
    public async Task CliUtilityCommandsVerifyContractsVersionAndApiCatalogExitZero()
    {
        var verify = await RunMcpCliAsync(["--verify-contracts"]);
        Assert.AreEqual(0, verify.ExitCode, verify.Stderr);
        Assert.AreEqual(64, verify.Stdout.Trim().Length, verify.Stdout);

        string expectedVersion = typeof(ApiCatalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ApiCatalog).Assembly.GetName().Version?.ToString()
            ?? string.Empty;
        var version = await RunMcpCliAsync(["--version"]);
        Assert.AreEqual(0, version.ExitCode, version.Stderr);
        Assert.Contains(expectedVersion, version.Stdout);

        var catalog = await RunMcpCliAsync(["--api-catalog"]);
        Assert.AreEqual(0, catalog.ExitCode, catalog.Stderr);
        using var doc = JsonDocument.Parse(catalog.Stdout);
        Assert.IsTrue(doc.RootElement.GetProperty("types").GetInt32() > 0);
        Assert.IsTrue(doc.RootElement.GetProperty("members").GetInt32() > 0);
        Assert.IsTrue(doc.RootElement.GetProperty("entries").GetArrayLength() > 0);
    }

    [TestMethod]
    public async Task StdioInitializeToolsListAndCleanExitProducesEmptyStderrAndMatchesAssemblyVersion()
    {
        string expectedVersion = typeof(ApiCatalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ApiCatalog).Assembly.GetName().Version?.ToString()
            ?? string.Empty;

        var psi = new ProcessStartInfo(ExecutableBesideUnrelatedSettings())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["EXHYPERV_MCP_STATE_DIRECTORY"] = directory;

        using var proc = Process.Start(psi)!;
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            string initRequest = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test-client","version":"1.0"}}}""";
            await proc.StandardInput.WriteLineAsync(initRequest.AsMemory(), timeout.Token);
            await proc.StandardInput.FlushAsync(timeout.Token);

            string? initLine = await proc.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.IsNotNull(initLine, "Expected initialize response line on stdout.");
            using (var initDoc = JsonDocument.Parse(initLine))
            {
                string serverVersion = initDoc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString()!;
                Assert.AreEqual(expectedVersion, serverVersion);
            }

            string initializedNotif = """{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""";
            await proc.StandardInput.WriteLineAsync(initializedNotif.AsMemory(), timeout.Token);
            // A direct call must obey the same public surface before the first tools/list.
            string hiddenRequest = """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"core_api_list","arguments":{}}}""";
            await proc.StandardInput.WriteLineAsync(hiddenRequest.AsMemory(), timeout.Token);
            await proc.StandardInput.FlushAsync(timeout.Token);
            using (var rejected = JsonDocument.Parse((await proc.StandardOutput.ReadLineAsync(timeout.Token))!))
            {
                var result = rejected.RootElement.GetProperty("result");
                Assert.IsTrue(result.GetProperty("isError").GetBoolean());
                Assert.IsFalse(result.GetProperty("structuredContent").GetProperty("success").GetBoolean());
            }

            string allowedRequest = """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"server_requests","arguments":{}}}""";
            await proc.StandardInput.WriteLineAsync(allowedRequest.AsMemory(), timeout.Token);
            await proc.StandardInput.FlushAsync(timeout.Token);
            using (var accepted = JsonDocument.Parse((await proc.StandardOutput.ReadLineAsync(timeout.Token))!))
                Assert.IsTrue(accepted.RootElement.GetProperty("result").GetProperty("structuredContent").GetProperty("success").GetBoolean());

            string listRequest = """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""";
            await proc.StandardInput.WriteLineAsync(listRequest.AsMemory(), timeout.Token);
            await proc.StandardInput.FlushAsync(timeout.Token);

            string? listLine = await proc.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.IsNotNull(listLine, "Expected tools/list response line on stdout.");
            using (var listDoc = JsonDocument.Parse(listLine))
            {
                var initial = listDoc.RootElement.GetProperty("result").GetProperty("tools");
                Assert.AreEqual(12, initial.GetArrayLength());
                Assert.IsFalse(initial.EnumerateArray().Any(t => t.GetProperty("name").ValueEquals("capability_execute")));
                Assert.IsTrue(initial.EnumerateArray().Any(t => t.GetProperty("name").ValueEquals("vm_inspect")));
                Assert.IsTrue(initial.EnumerateArray().Any(t => t.GetProperty("name").ValueEquals("server_requests")));
            }

            proc.StandardInput.Close();
            await proc.WaitForExitAsync(timeout.Token);
            string stderr = await stderrTask;
            Assert.AreEqual(0, proc.ExitCode, $"Expected clean exit 0, got {proc.ExitCode}. stderr: {stderr}");
            Assert.AreEqual(string.Empty, stderr, $"Normal stdio session must produce completely empty stderr, got: {stderr}");
        }
        finally
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
    }

    [TestMethod]
    public async Task DiscoverySearchResolvesPcieDdaAndPartialQueriesWithoutMetaHijack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Command = Exe,
            Arguments = ["--access", "manage", "--lang", "zh-CN"],
            EnvironmentVariables = new Dictionary<string, string?> { ["EXHYPERV_MCP_STATE_DIRECTORY"] = directory }
        }), cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var searchTool = tools.Single(t => t.Name == "capability_search");
        StringAssert.Contains(searchTool.Description, "PCIe/DDA");
        StringAssert.Contains(searchTool.Description, "GPU-PV");

        async Task<JsonElement> SearchAsync(string query)
        {
            var reply = await client.CallToolAsync("capability_search", new Dictionary<string, object?> { ["query"] = query }, cancellationToken: timeout.Token);
            Assert.IsFalse(reply.IsError == true, query);
            return reply.StructuredContent!.Value.GetProperty("data");
        }

        foreach (string query in new[] { "pcie", "dda", "直通", "PCIe DDA 直通 HostPcieService", "PCIe/DDA 显卡 直通" })
        {
            var data = await SearchAsync(query);
            Assert.AreEqual("api", data.GetProperty("group").GetString(), $"Expected API fallback for '{query}': {data}");
            var entries = data.GetProperty("page").GetProperty("entries").EnumerateArray().ToArray();
            Assert.IsTrue(entries.Any(e => e.GetProperty("type").GetString() == "ExHyperV.Services.HostPcieService"),
                $"Expected HostPcieService in results for '{query}': {data}");
        }

        var exactMeta = await SearchAsync("core_api_list");
        Assert.AreEqual("core_api_list", exactMeta.GetProperty("tool").GetString());
        Assert.IsTrue(exactMeta.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("search", out _));

        var partialDedicated = await SearchAsync("console ocr zzzunknown");
        var partialTools = partialDedicated.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("tool").GetString()).ToArray();
        Assert.IsTrue(partialTools.Contains("console_ocr"),
            $"Expected console_ocr for partial dedicated query: {partialDedicated}");

        var missing = await SearchAsync("totallyunknownxyz123");
        Assert.AreEqual("api", missing.GetProperty("group").GetString());
        Assert.AreEqual(0, missing.GetProperty("page").GetProperty("total").GetInt32());
    }
}
