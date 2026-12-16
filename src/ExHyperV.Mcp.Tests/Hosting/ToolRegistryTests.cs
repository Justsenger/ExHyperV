using System.ComponentModel;
using System.Reflection;
using ExHyperV.Mcp.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class ToolRegistryTests
{
    [TestMethod]
    [DataRow("list VMs", "vm_inspect")]
    [DataRow("列出虚拟机", "vm_inspect")]
    [DataRow("查看虚拟机的内存配置", "vm_memory_get")]
    [DataRow("set startup memory", "vm_set_memory")]
    [DataRow("设置动态内存", "vm_memory_set")]
    [DataRow("configure dynamic memory", "vm_memory_set")]
    [DataRow("list snapshots", "vm_checkpoint_list")]
    [DataRow("原始快照节点", "vm_checkpoints")]
    [DataRow("GetVmMemorySettingsAsync", null)]
    [DataRow("vm_memory_set", null)]
    public void TaskPreferencesDistinguishSimpleAndAdvancedOperations(string query, string? expected)
        => Assert.AreEqual(expected, CapabilityIntent.Preferred(query));

    [TestMethod]
    public void DiscoveryAndToolSelectionDoNotBuildSchemasBeforeFirstUse()
    {
        foreach (string[] args in new string[][] {
            ["--access", "read"], ["--access", "manage"], ["--access", "manage", "--tools", "@read,vm_set_memory"],
            ["--access", "read", "--loading", "all", "--toolsets", "vm,core"], ["--access", "manage", "--loading", "all", "--profile", "full"] })
        {
            var options = McpLaunchOptions.Parse(args);
            var plan = options.Definitions;
            Assert.IsFalse(string.IsNullOrEmpty(ToolRegistry.Instructions(options)));
            Assert.IsFalse(options.SchemasLoaded);
            Assert.IsNotNull(ToolRegistry.Create(options));
            Assert.IsTrue(options.SchemasLoaded);
            CollectionAssert.AreEqual(plan.Select(t => t.Name).ToArray(),
                options.Targets.Select(t => t.ProtocolTool.Name).ToArray());
        }
    }

    [TestMethod]
    public async Task ListingAndPolicyUseMetadataUntilATargetIsRequested()
    {
        foreach (var access in new[] { "read", "manage" })
        {
            var options = McpLaunchOptions.Parse(["--access", access]);
            var names = options.Surface.Select(t => t.ProtocolTool.Name).ToHashSet();
            var plan = options.Definitions;
            var policy = new ExHyperV.Mcp.Api.ApiPolicy(new ExHyperV.Mcp.Api.ApiCatalog(), options);
            Assert.IsTrue(policy.HasTool("vm_memory_get"));
            Assert.AreEqual(access == "manage", policy.HasTool("vm_set_memory"));
            var before = plan.Where(t => t.IsCreated).Select(t => t.Name).ToArray();
            CollectionAssert.AreEqual(plan.Where(t => names.Contains(t.Name)).Select(t => t.Name).ToArray(), before);
            var deferred = plan.Single(t => t.Name == "vm_query_fields");
            Assert.IsFalse(deferred.IsCreated);
            var copies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => deferred.Tool)));
            Assert.IsTrue(copies.All(tool => ReferenceEquals(tool, deferred.Tool)));
            Assert.AreEqual(before.Length + 1, plan.Count(t => t.IsCreated));
            Assert.AreSame(deferred.Tool, options.Targets.Single(t => t.ProtocolTool.Name == deferred.Name));
            foreach (var item in plan)
            {
                Assert.AreEqual(item.ReadOnly, item.Tool.ProtocolTool.Annotations?.ReadOnlyHint == true, item.Name);
                Assert.AreEqual(ExHyperV.Mcp.Localization.L.ToolTitle(item.Name, item.Title), item.Tool.ProtocolTool.Title, item.Name);
            }
        }
    }

    [TestMethod]
    public void NamedWritesCanKeepDiscoveryWithoutSharingExecution()
    {
        var selected = McpLaunchOptions.Parse(["--access", "manage", "--tools", "@read,vm_set_memory"]);
        var tools = ToolRegistry.Create(selected).Select(t => t.ProtocolTool.Name).ToHashSet();
        Assert.AreEqual("full", selected.Preset.Name);
        Assert.AreEqual("auto", selected.Loading);
        Assert.IsTrue(tools.IsSupersetOf(["capability_search", "capability_query", "vm_set_memory"]));
        Assert.IsFalse(tools.Overlaps(["capability_execute", "vm_set_cpu", "core_api_call"]));
        var queries = McpLaunchOptions.Parse(["--access", "read"]).Targets;
        CollectionAssert.AreEquivalent(queries.Select(t => t.ProtocolTool.Name).Append("vm_set_memory").ToArray(),
            selected.Targets.Select(t => t.ProtocolTool.Name).ToArray());
        var policy = new ExHyperV.Mcp.Api.ApiPolicy(new ExHyperV.Mcp.Api.ApiCatalog(), selected);
        Assert.IsTrue(policy.ReadOnly);
        Assert.Throws<ArgumentException>(() => ToolRegistry.Create(McpLaunchOptions.Parse(
            ["--access", "read", "--tools", "@read,vm_set_memory"])));
    }

    [TestMethod]
    public void DedicatedBindingsMatchRealCoreMethodsAndRespectSelection()
    {
        var full = McpLaunchOptions.Parse(["--access", "manage"]);
        var catalog = new ExHyperV.Mcp.Api.ApiCatalog();
        var policy = new ExHyperV.Mcp.Api.ApiPolicy(catalog, full);
        var filtered = new ExHyperV.Mcp.Api.ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "read", "--tools", "server_info"]));
        int count = 0;
        foreach (var t in full.Targets)
        {
            foreach (var b in t.Metadata.OfType<CoreBindingAttribute>())
            {
                var method = catalog.Members.Values.OfType<MethodInfo>()
                    .Single(b.Matches);
                Assert.AreEqual(t.ProtocolTool.Name, policy.PreferredTool(method));
                Assert.IsNull(filtered.PreferredTool(method));
                count++;
            }
        }
        Assert.IsGreaterThanOrEqualTo(26, count);
        foreach (string name in new[] { "GetVmProcessorAsync", "ExecuteControlActionAsync" })
        {
            var overloads = catalog.Members.Values.OfType<MethodInfo>().Where(m => m.Name == name).ToArray();
            Assert.IsGreaterThan(1, overloads.Length);
            var recommended = overloads.Single(m => policy.PreferredTool(m) != null);
            Assert.AreEqual(typeof(Guid), recommended.GetParameters()[0].ParameterType);
            if (name == "GetVmProcessorAsync") Assert.IsTrue(catalog.IsReadOnly(recommended));
            else Assert.AreEqual(typeof(ExHyperV.Models.VmPowerAction), recommended.GetParameters()[1].ParameterType);
        }
    }

    [TestMethod]
    public void DiscoveryProjectsOnlyAuthorizedTargetsAndCachesTheSurface()
    {
        foreach (string access in new[] { "read", "manage" })
        {
            var options = McpLaunchOptions.Parse(["--access", access]);
            var surface = ToolRegistry.Create(options);
            Assert.AreSame(surface, ToolRegistry.Create(options));
            var names = surface.Select(t => t.ProtocolTool.Name).ToHashSet();
            Assert.IsTrue(names.Contains("capability_search") && names.Contains("capability_query"));
            Assert.AreEqual(access == "manage", names.Contains("capability_execute"));
            Assert.IsFalse(names.Contains("vm_memory_set"));
            Assert.AreEqual(access == "read" ? 12 : 13, names.Count);
            Assert.IsTrue(names.IsSupersetOf(["vm_memory_get", "vm_processor_get", "vm_query",
                "host_system_info", "vm_checkpoint_list", "capability_cleanup"]));
            Assert.IsFalse(names.Any(ToolRegistry.IsCleanup));
            var expected = McpLaunchOptions.Parse(access == "read" ? ["--profile", "full", "--access", "read", "--loading", "all"] : ["--access", "manage", "--loading", "all", "--profile", "full"]);
            CollectionAssert.AreEqual(expected.Targets.Select(t => t.ProtocolTool.Name).ToArray(),
                options.Targets.Select(t => t.ProtocolTool.Name).ToArray());
        }
    }

    [TestMethod]
    public void FlatWriteKeyBelongsOnlyToTheExecutionGateway()
    {
        var options = McpLaunchOptions.Parse(["--access", "manage"]);
        foreach (var t in options.Surface.Concat(options.Targets))
        {
            var properties = t.ProtocolTool.InputSchema.GetProperty("properties");
            bool hasKey = properties.TryGetProperty("writeKey", out var key);
            Assert.AreEqual(t.ProtocolTool.Name == "capability_execute", hasKey, t.ProtocolTool.Name);
            if (!hasKey) continue;
            Assert.AreEqual(128, key.GetProperty("maxLength").GetInt32());
            StringAssert.Contains(key.GetProperty("description").GetString()!, "requestKey");
        }
    }

    [TestMethod]
    public void DiscoveryFiltersDoNotGrantAdditionalAccess()
    {
        var read = McpLaunchOptions.Parse(["--access", "read", "--toolsets", "vm"]);
        Assert.IsTrue(read.ReadOnly);
        Assert.IsFalse(read.Targets.Any(t => t.ProtocolTool.Name.StartsWith("core_", StringComparison.Ordinal)));
        Assert.Throws<ArgumentException>(() => ToolRegistry.Create(McpLaunchOptions.Parse(["--tools", "vm_set_cpu", "--access", "read"])));
        var selected = McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--tools", "vm_set_memory"]);
        CollectionAssert.AreEquivalent(new[] { "vm_inspect", "server_requests", "vm_set_memory" },
            selected.Targets.Select(t => t.ProtocolTool.Name).ToArray());
        Assert.AreSame(selected.Targets, ToolRegistry.Create(selected));
        Assert.IsFalse(selected.Discover);
        var unrestricted = McpLaunchOptions.Parse(["--access", "manage"]);
        Assert.IsTrue(ToolRegistry.Create(unrestricted).Single(t => t.ProtocolTool.Name == "capability_execute")
            .ProtocolTool.Annotations!.DestructiveHint == true);
    }

    [TestMethod]
    [DataRow("lite")]
    [DataRow("vm-ops")]
    [DataRow("compact")]
    [DataRow("guided")]
    [DataRow("daily")]
    public void RetiredProfilesAreRejected(string profile)
    {
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", profile]));
        Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(["--profile", profile, "--access", "read", "--loading", "all"]));
    }

    [TestMethod]
    public void ProfileSetsHaveOnlyTheDeclaredOverlap()
    {
        HashSet<string> Names(string profile) => ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", profile]))
            .Select(t => t.ProtocolTool.Name).ToHashSet();
        var all = Names("full");
        var desktop = Names("computer-use");
        var management = Names("vm-manage");
        Assert.IsTrue(all.SetEquals(desktop.Union(management)));
        Assert.IsTrue(all.Except(management).ToHashSet().SetEquals(all.Where(n => n.StartsWith("console_", StringComparison.Ordinal))));
        CollectionAssert.AreEquivalent(new[] { "server_info", "server_requests", "host_hyperv_status",
            "vm_query", "vm_query_fields", "vm_power", "vm_checkpoint_apply", "vm_checkpoint_create",
            "vm_checkpoint_delete", "vm_checkpoint_list", "vm_iso_list", "vm_iso_mount_files", "vm_iso_eject_files",
            "vm_kvp_read", "vm_kvp_set", "vm_kvp_remove" }, desktop.Intersect(management).ToArray());
    }

    [TestMethod]
    public async Task SettingsWriteMustReportAnUnverifiedReadbackWithoutRepeatingTheWrite()
    {
        Guid vmId = Guid.NewGuid();
        foreach (bool fail in new[] { false, true })
        {
            var result = await ExHyperV.Mcp.Tools.VmTools.VerifySettings(vmId, ExHyperV.Tools.ApiResponse.Ok(),
                () => fail ? throw new IOException() : Task.FromResult<(object?, bool)>((new { count = 2 }, true)));
            var data = result.StructuredContent!.Value;
            Assert.IsTrue(data.GetProperty("writeApplied").GetBoolean());
            Assert.AreEqual(!fail, data.GetProperty("verified").GetBoolean());
            if (fail) Assert.IsFalse(string.IsNullOrEmpty(data.GetProperty("warning").GetString()));
            else Assert.AreEqual(2, data.GetProperty("readback").GetProperty("count").GetInt32());
        }
    }

    [TestMethod]
    public void ProfileAccessAndLoadingAreIndependent()
    {
        var defaults = McpLaunchOptions.Parse([]);
        Assert.AreEqual(("full", "read", "auto"), (defaults.Profile, defaults.Access, defaults.Loading));
        foreach (var (profile, count) in new[] { ("full",105), ("vm-manage",80), ("computer-use",41) })
        {
            var scope = McpLaunchOptions.Parse(["--profile", profile, "--access", "manage", "--loading", "all"]).Definitions;
            Assert.AreEqual(count, scope.Count);
            foreach (string access in new[] { "read", "manage" })
            foreach (string loading in new[] { "auto", "all" })
            {
                var options = McpLaunchOptions.Parse(["--loading", loading, "--access", access, "--profile", profile]);
                var expected = scope.Where(t => access == "manage" || t.ReadOnly || ToolRegistry.IsCleanup(t.Name)).Select(t => t.Name).ToArray();
                CollectionAssert.AreEquivalent(expected, options.Definitions.Select(t => t.Name).ToArray());
                var names = options.Surface.Select(t => t.ProtocolTool.Name).ToArray();
                if (loading == "all") CollectionAssert.AreEquivalent(expected, names);
                else
                {
                    Assert.IsTrue(names.Contains("capability_search"));
                    Assert.AreEqual(access == "manage", names.Contains("capability_execute"));
                    Assert.IsTrue(names.All(n => n.StartsWith("capability_", StringComparison.Ordinal) || expected.Contains(n)));
                }
            }
            var single = McpLaunchOptions.Parse(["--profile", profile]);
            Assert.IsTrue(single.ReadOnly && single.Discover);
        }
        foreach (string[] args in new string[][] { ["--loading"], ["--loading", "bad"], ["--read-only"],
            ["--loading", "all", "--loading", "auto"], ["--profile", "full", "--profile", "computer-use"],
            ["--access", "manage", "--access", "read"] })
            Assert.Throws<ArgumentException>(() => McpLaunchOptions.Parse(args));
    }

    [TestMethod]
    public void DefaultAndCustomSelectionsKeepRecoveryWithoutBroadeningWriteAccess()
    {
        foreach (string[] args in new string[][] { [], ["--access", "read"], ["--lang", "en"], ["--vm-allowlist", "Lab"] })
        {
            var initial = McpLaunchOptions.Parse(args);
            Assert.IsTrue(initial.ReadOnly);
            Assert.AreEqual("read", initial.Access);
            Assert.AreEqual(12, ToolRegistry.Create(initial).Count);
        }
        var custom = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--tools", "vm_power,vm_query"]));
        CollectionAssert.AreEquivalent(new[] { "vm_power", "vm_query", "server_requests" }, custom.Select(t => t.ProtocolTool.Name).ToArray());
        foreach (string[] args in new string[][] {
            ["--access", "read", "--loading", "all", "--tools", "vm_power"], ["--access", "manage", "--loading", "all", "--tools", "unknown"], ["--access", "manage", "--loading", "all", "--profile", "computer-use", "--tools", "vm_purge"],
            ["--access", "manage", "--loading", "all", "--toolsets", "vm", "--tools", "core_api_call"] })
            Assert.Throws<ArgumentException>(() => ToolRegistry.Create(McpLaunchOptions.Parse(args)));
    }

    [TestMethod]
    public void ProfileInstructionsAndDurableWritesHaveRegisteredDependencies()
    {
        foreach (string profile in new[] { "full", "computer-use", "vm-manage" })
        foreach (bool readOnly in new[] { true, false })
        {
            var launch = McpLaunchOptions.Parse(readOnly ? ["--profile", profile, "--access", "read", "--loading", "all"] : ["--access", "manage", "--loading", "all", "--profile", profile]);
            var tools = ToolRegistry.Create(launch);
            var names = tools.Select(t => t.ProtocolTool.Name).ToHashSet();
            Assert.IsTrue(McpPrompts.ReferencesAvailable(ToolRegistry.Instructions(launch), names));
            foreach (string name in new[] { "server_info", "host_hyperv_status", "server_requests", "vm_query" })
                Assert.IsTrue(names.Contains(name), profile + " " + name);
            if (profile == "computer-use") Assert.IsTrue(names.Contains("vm_iso_list"));
            if (readOnly) Assert.IsFalse(names.Contains("vm_power"));
            foreach (var tool in tools.Where(t => t.ProtocolTool.Name is "vm_power" or "vm_resize" or "vm_set_cpu" or "vm_set_memory" or "console_connect" or "console_rollback"))
                Assert.IsTrue(tool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));
        }
    }

    [TestMethod]
    public async Task ReopeningReceiptsAfterLostReplyDoesNotRepeatPowerOrCheckpointActions()
    {
        var folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "ExHyperV-receipts-" + Guid.NewGuid().ToString("N")));
        foreach (string tool in new[] { "vm_power", "console_connect", "console_rollback", "vm_checkpoint_create" })
        {
            Guid vmId = Guid.NewGuid();
            string key = Guid.NewGuid().ToString("N");
            var args = System.Text.Json.JsonSerializer.SerializeToElement(new { vmId });
            int calls = 0;
            Task<ModelContextProtocol.Protocol.CallToolResult> Apply()
            {
                calls++;
                return Task.FromResult(ToolReply.Result(new { vmId, checkpointId = "snapshot-id" }));
            }
            using (var first = new InvocationJournal(folder.FullName))
                await first.RunAsync(key, tool, args, Apply);
            using var second = new InvocationJournal(folder.FullName);
            var entry = System.Text.Json.JsonSerializer.SerializeToElement(second.List(lookupKey: key)).GetProperty("entries")[0];
            Assert.AreEqual("Completed", entry.GetProperty("State").GetString());
            Assert.AreEqual("snapshot-id", entry.GetProperty("ResourceIds").GetProperty("checkpointId").GetString());
            await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(key, tool, args, Apply));
            Assert.AreEqual(1, calls);
        }
        folder.Delete(recursive: true);
    }

    [TestMethod]
    public void ConsoleKeyReportsTheArrayParameterBeforeDispatch()
    {
        var schema = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]))
            .Single(tool => tool.ProtocolTool.Name == "console_key").ProtocolTool.InputSchema;
        var args = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["keys"] = System.Text.Json.JsonSerializer.SerializeToElement("Esc")
        };
        var error = Assert.ThrowsExactly<ArgumentException>(() => ToolRegistry.ValidateArrayArguments(schema, args));
        StringAssert.Contains(error.Message, "keys");
        args["keys"] = System.Text.Json.JsonSerializer.SerializeToElement(new[] { "Esc" });
        ToolRegistry.ValidateArrayArguments(schema, args);
    }

    [TestMethod]
    public void QueryAliasesResolveToCatalogIdsAndAmbiguousFieldsAreRejected()
    {
        Assert.AreEqual("Processor.Count", ExHyperV.Mcp.Tools.VmTools.ResolveField("CpuCount"));
        Assert.AreEqual("Memory.Startup", ExHyperV.Mcp.Tools.VmTools.ResolveField(" memory.startup "));
        Assert.AreEqual("Identity.Name", ExHyperV.Mcp.Tools.VmTools.ResolveField("Name"));
        Assert.ThrowsExactly<ArgumentException>(() => ExHyperV.Mcp.Tools.VmTools.ResolveField("Memory"));
        var result = ExHyperV.Mcp.Tools.VmTools.QueryFields("CPU", limit: 1);
        Assert.AreEqual("Processor.Count", result.StructuredContent!.Value.GetProperty("fields")[0].GetProperty("id").GetString());
    }

    [TestMethod]
    public void ToolsetAndReadOnlyPoliciesFilterConsoleAndVmToolsCorrectly()
    {
        var consoleOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--toolsets", "console"]));
        string[] expectedConsole =
        [
            "console_audio_capture", "console_audio_send", "console_batch", "console_capture_scroll",
            "console_click_text", "console_clipboard_get", "console_clipboard_set", "console_connect",
            "console_disconnect", "console_key", "console_mouse", "console_ocr", "console_reconnect",
            "console_resize", "console_rollback", "console_screenshot", "console_serial_connect",
            "console_serial_disconnect", "console_serial_read", "console_serial_send", "console_serial_wait",
            "console_sessions", "console_trace", "console_type", "console_wait"
        ];
        foreach (string name in expectedConsole)
            Assert.IsTrue(consoleOnly.Any(tool => tool.ProtocolTool.Name == name), name);
        Assert.IsFalse(consoleOnly.Any(tool => tool.ProtocolTool.Name is "vm_power" or "host_gpus" or "vm_iso_mount_files" or "vm_kvp_read" or "vm_checkpoint_create"));

        var readOnlyConsole = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "console"]));
        foreach (string allowed in new[] { "console_sessions", "console_trace", "console_screenshot", "console_ocr", "console_wait", "console_clipboard_get", "console_audio_capture", "console_serial_read", "console_serial_wait" })
            Assert.IsTrue(readOnlyConsole.Any(tool => tool.ProtocolTool.Name == allowed), allowed);
        foreach (string blocked in new[] { "console_connect", "console_disconnect", "console_reconnect", "console_rollback", "console_batch", "console_capture_scroll", "console_click_text", "console_resize", "console_mouse", "console_key", "console_type", "console_clipboard_set", "console_audio_send", "console_serial_connect", "console_serial_disconnect", "console_serial_send" })
            Assert.IsFalse(readOnlyConsole.Any(tool => tool.ProtocolTool.Name == blocked), blocked);

        var vmOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--toolsets", "vm"]));
        foreach (string name in new[] { "vm_iso_mount_files", "vm_iso_list", "vm_iso_eject_files", "vm_checkpoint_list", "vm_checkpoint_create", "vm_checkpoint_apply", "vm_checkpoint_delete", "vm_kvp_read", "vm_kvp_set", "vm_kvp_remove" })
            Assert.IsTrue(vmOnly.Any(tool => tool.ProtocolTool.Name == name), name);

        var readOnlyVm = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "vm"]));
        foreach (string allowed in new[] { "vm_iso_list", "vm_checkpoint_list", "vm_kvp_read" })
            Assert.IsTrue(readOnlyVm.Any(tool => tool.ProtocolTool.Name == allowed), allowed);
        foreach (string blocked in new[] { "vm_iso_mount_files", "vm_iso_eject_files", "vm_checkpoint_create", "vm_checkpoint_apply", "vm_checkpoint_delete", "vm_kvp_set", "vm_kvp_remove" })
            Assert.IsFalse(readOnlyVm.Any(tool => tool.ProtocolTool.Name == blocked), blocked);
    }

    [TestMethod]
    public void ProfilesAndInteractiveJournalBypassBehaveCorrectly()
    {
        var cuProfile = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "computer-use"]));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "console_connect"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "console_rollback"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_query"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_query_fields"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_checkpoint_create"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_kvp_read"));
        Assert.IsFalse(cuProfile.Any(t => t.ProtocolTool.Name is "core_api_call" or "gpu_deployment_create" or "host_usb_devices"));

        var managementProfile = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "vm-manage"]));
        Assert.IsTrue(managementProfile.Any(t => t.ProtocolTool.Name == "vm_query"));
        Assert.IsTrue(managementProfile.Any(t => t.ProtocolTool.Name == "host_gpus"));
        Assert.IsFalse(managementProfile.Any(t => t.ProtocolTool.Name.StartsWith("console_", StringComparison.Ordinal)));

        Assert.IsTrue(ToolRegistry.IsInteractiveIo("console_mouse"));
        Assert.IsFalse(ToolRegistry.IsInteractiveIo("vm_power"));

        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        var mouseTool = allTools.Single(t => t.ProtocolTool.Name == "console_mouse");
        Assert.IsFalse(mouseTool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));
        var powerTool = allTools.Single(t => t.ProtocolTool.Name == "vm_power");
        Assert.IsTrue(powerTool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));

        var batchStepProps = allTools.Single(t => t.ProtocolTool.Name == "console_batch").ProtocolTool.InputSchema
            .GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties");
        var batchOpEnum = batchStepProps.GetProperty("op").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(batchOpEnum, "click_text");
        var batchBtnEnum = batchStepProps.GetProperty("button").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.DoesNotContain(batchBtnEnum, "None");

        var apiListProps = allTools.Single(t => t.ProtocolTool.Name == "core_api_list").ProtocolTool.InputSchema.GetProperty("properties");
        var kindEnum = apiListProps.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        var groupEnum = apiListProps.GetProperty("group").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(kindEnum, "Method");
        CollectionAssert.Contains(groupEnum, "host");
    }

    [TestMethod]
    public async Task VmQueryNameFilterExplicitSessionAndGuidErrorTranslationWork()
    {
        static ExHyperV.Services.VmQueryValue MakeCell<T>(T value) =>
            (ExHyperV.Services.VmQueryValue)Activator.CreateInstance(
                typeof(ExHyperV.Services.VmQueryValue<T>),
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [ExHyperV.Services.VmQueryValueState.Available, value, DateTimeOffset.UtcNow, null],
                null)!;

        static ExHyperV.Services.VmQueryRow MakeRow(string key, string name, ExHyperV.Models.VmState state, int gen)
        {
            var ctor = typeof(ExHyperV.Services.VmQueryRow).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [typeof(string), typeof(IDictionary<string, ExHyperV.Services.VmQueryValue>), typeof(IDictionary<ExHyperV.Services.VmQueryCollection, ExHyperV.Services.VmQueryCollectionResult>)],
                null)!;
            var values = new Dictionary<string, ExHyperV.Services.VmQueryValue>(StringComparer.Ordinal)
            {
                ["Identity.Name"] = MakeCell(name),
                ["Identity.State"] = MakeCell(state),
                ["Identity.Generation"] = MakeCell(gen)
            };
            return (ExHyperV.Services.VmQueryRow)ctor.Invoke([key, values, null]);
        }

        Guid vm1 = Guid.NewGuid();
        Guid vm2 = Guid.NewGuid();
        var rows = new[]
        {
            MakeRow(vm1.ToString("D"), "SampleVm11", ExHyperV.Models.VmState.PoweredOff, 2),
            MakeRow(vm2.ToString("D"), "ExHV-Bench-Win11", ExHyperV.Models.VmState.Running, 2)
        };
        var filtered = ExHyperV.Mcp.Tools.VmTools.FilterRowsByName(rows, ["*Bench*"]);
        Assert.AreEqual(1, filtered.Count);
        Assert.AreEqual(vm2.ToString("D"), filtered[0].Key);

        var objects = new ExHyperV.Mcp.Api.ApiObjects();
        var fake = new ExHyperV.Mcp.Tests.Fakes.FakeConsoleConnection(ExHyperV.Services.ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(800, 600, 1); }
        };
        var sessions = new ExHyperV.Mcp.Console.ConsoleSessions(objects, (_, _) => fake);
        var suite = new ExHyperV.Mcp.Tests.Fakes.ConsoleToolSuite(sessions);
        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ExHyperV.Services.ConsoleService.RdpBasicBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        Assert.Throws<ArgumentException>(() => ToolRegistry.ValidateConsoleSession(null, sessions));
        await suite.Session.Disconnect(sessionId);
        Assert.Throws<ArgumentException>(() => ToolRegistry.ValidateConsoleSession(null, sessions));

        var guidEx = new System.Text.Json.JsonException("The JSON value could not be converted to System.Guid[].", "$.vmIds[0]", null, null);
        var friendly = ToolRegistry.TryBuildFriendlyBindingException(guidEx);
        Assert.IsNotNull(friendly);
        Assert.Contains("vmIds", friendly.Message);
    }

    [TestMethod]
    public void AllRegisteredToolSchemasAndPromptsContainZeroForbiddenPunctuation()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        foreach (var tool in allTools)
        {
            string desc = tool.ProtocolTool.Description ?? string.Empty;
            string input = tool.ProtocolTool.InputSchema.GetRawText();
            Assert.IsFalse(desc.Contains('；') || desc.Contains('·'), $"工具 {tool.ProtocolTool.Name} 描述包含禁用标点：{desc}");
            Assert.IsFalse(input.Contains('；') || input.Contains('·'), $"工具 {tool.ProtocolTool.Name} 参数 Schema 包含禁用标点。");
        }

        foreach (var method in typeof(McpPrompts).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            string? desc = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
            if (desc is not null)
                Assert.IsFalse(desc.Contains('；') || desc.Contains('·'), $"Prompt {method.Name} 描述包含禁用标点：{desc}");
        }

        var batchTool = allTools.Single(t => t.ProtocolTool.Name == "console_batch");
        var opEnum = batchTool.ProtocolTool.InputSchema.GetProperty("properties")
            .GetProperty("steps").GetProperty("items").GetProperty("properties").GetProperty("op").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.IsTrue(opEnum.Contains("screenshot", StringComparer.Ordinal), "console_batch op enum must include screenshot.");
    }

    private static readonly HashSet<string> IndependentReadOnlyCleanupWhitelist = new(StringComparer.Ordinal)
    {
        "core_operation_release",
        "core_object_release",
        "core_operation_cancel",
        "server_task_release"
    };

    [TestMethod]
    public void ReadOnlyMatrixGateExcludesAllMutationsExceptIndependentCleanupWhitelist()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        var readOnlyTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--profile", "full"]));
        var readOnlyNames = readOnlyTools.Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);

        foreach (string blocked in new[] { "vm_iso_eject_files", "console_disconnect", "console_serial_disconnect" })
            Assert.IsFalse(readOnlyNames.Contains(blocked), $"--access read must block {blocked}.");

        foreach (var tool in readOnlyTools)
        {
            string name = tool.ProtocolTool.Name;
            bool isReadOnly = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
            Assert.IsTrue(isReadOnly || IndependentReadOnlyCleanupWhitelist.Contains(name),
                $"--access read exposed non-read-only tool outside minimal cleanup whitelist: {name}");
        }

        foreach (var tool in allTools)
        {
            string name = tool.ProtocolTool.Name;
            bool isReadOnly = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
            if (!isReadOnly && !IndependentReadOnlyCleanupWhitelist.Contains(name))
                Assert.IsFalse(readOnlyNames.Contains(name), $"Non-read-only tool {name} leaked into --access read.");
        }
    }

    [TestMethod]
    public void DomainToolsetsWithoutReadOnlyNeverExposeCoreWriteTools()
    {
        string[] forbiddenCoreTools = ["core_api_call", "core_api_set", "core_event_subscribe", "core_callback_reply"];
        foreach (string toolset in new[] { "host", "vm", "console", "devices" })
        {
            var tools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--toolsets", toolset]));
            var names = tools.Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string forbidden in forbiddenCoreTools)
                Assert.IsFalse(names.Contains(forbidden), $"--toolsets {toolset} must never expose {forbidden}.");
            Assert.IsFalse(names.Any(n => n.StartsWith("core_", StringComparison.Ordinal)),
                $"--toolsets {toolset} must not implicitly include core_* tools.");
        }
    }

    [TestMethod]
    public void ToolAnnotationsOutputSchemaAndListSizeBudgetAreEnforced()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        var byName = allTools.ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal);

        Assert.AreEqual(true, byName["vm_kvp_remove"].ProtocolTool.Annotations?.DestructiveHint);
        Assert.AreEqual(true, byName["gpu_deployment_linux_bundle"].ProtocolTool.Annotations?.OpenWorldHint);
        Assert.AreEqual(false, byName["console_connect"].ProtocolTool.Annotations?.DestructiveHint);

        foreach (var tool in allTools)
        {
            string name = tool.ProtocolTool.Name;
            Assert.IsNull(tool.ProtocolTool.Annotations?.Title, $"{name}.Annotations.Title must be null to avoid duplicate title metadata.");
            Assert.IsTrue(tool.ProtocolTool.OutputSchema.HasValue, $"{name} missing OutputSchema.");
            var schema = tool.ProtocolTool.OutputSchema.Value;
            Assert.AreEqual("object", schema.GetProperty("type").GetString(), name);
            var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
            CollectionAssert.AreEquivalent(new[] { "success", "data", "error" }, required, name);
            var props = schema.GetProperty("properties");
            Assert.IsTrue(props.TryGetProperty("success", out _), name);
            Assert.IsTrue(props.TryGetProperty("data", out _), name);
            Assert.IsTrue(props.TryGetProperty("error", out _), name);
        }

        int fullToolsBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(allTools.Select(t => t.ProtocolTool)).Length;
        var discoveryTools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage"]));
        int discoveryToolsBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(discoveryTools.Select(t => t.ProtocolTool)).Length;
        Assert.IsTrue(fullToolsBytes < 220_000, $"Full tools/list payload exceeded budget: {fullToolsBytes} bytes.");
        Assert.IsTrue(discoveryToolsBytes < 28_000, $"Discovery tools/list payload exceeded budget: {discoveryToolsBytes} bytes.");
    }
}
