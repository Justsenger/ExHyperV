using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Tests.Api;

[TestClass]
public sealed class ContractTests
{
    [TestMethod]
    public async Task CoreIndexLoadsOnceOnDemandWithoutOpeningTheGuide()
    {
        var catalog = new ApiCatalog();
        Assert.IsFalse(catalog.IsIndexLoaded);
        Assert.IsFalse(catalog.IsGuideLoaded);
        var readers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            (Members: catalog.Members, Reviewed: catalog.ContractReviewed, Fingerprint: catalog.ContractFingerprint))));
        Assert.IsTrue(catalog.IsIndexLoaded);
        Assert.IsFalse(catalog.AreCommentsLoaded);
        foreach (var (id, member) in catalog.Members)
            Assert.AreEqual(id, catalog.MemberId(member));
        _ = catalog.Describe(catalog.Members.Values.First());
        Assert.IsTrue(catalog.AreCommentsLoaded);
        foreach (var result in readers)
        {
            Assert.AreSame(readers[0].Members, result.Members);
            Assert.AreSame(readers[0].Fingerprint, result.Fingerprint);
            Assert.IsTrue(result.Reviewed);
        }
        Assert.IsFalse(catalog.IsGuideLoaded);
        Assert.IsFalse(string.IsNullOrEmpty(catalog.Guide));
        Assert.IsTrue(catalog.IsGuideLoaded);
    }

    [TestMethod]
    public void CorePublicContractHasBeenReviewed()
    {
        var catalog = new ApiCatalog();
        Assert.IsTrue(catalog.ContractReviewed, "Core 契约已变化。检查映射和只读声明后更新 Api/Contracts.sha256。");
        var coverage = JsonSerializer.SerializeToElement(catalog.Coverage());
        Assert.AreEqual(0, coverage.GetProperty("transportGaps").GetArrayLength());
    }

    [TestMethod]
    public void EveryToolHasAnOutputContractAndStableOrdering()
    {
        var tools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "full"]));
        foreach (var tool in tools)
        {
            Assert.IsNotNull(tool.ProtocolTool.OutputSchema, tool.ProtocolTool.Name);
            Assert.AreEqual("object", tool.ProtocolTool.InputSchema.GetProperty("type").GetString());
        }
        CollectionAssert.AreEqual(
            tools.Select(tool => tool.ProtocolTool.Name).Order(StringComparer.Ordinal).ToArray(),
            tools.Select(tool => tool.ProtocolTool.Name).ToArray());
    }

    [TestMethod]
    public void ReadOnlyAndToolsetFiltersRemoveWriteAndUnrelatedTools()
    {
        var hostOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--toolsets", "host"]));
        Assert.IsTrue(hostOnly.Any(tool => tool.ProtocolTool.Name == "host_hyperv_status"));
        Assert.IsFalse(hostOnly.Any(tool => tool.ProtocolTool.Name.StartsWith("core_", StringComparison.Ordinal)),
            "--toolsets host must never expose core_* reflection tools.");

        var tools = ToolRegistry.Create(McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "core,host"]));
        Assert.IsTrue(tools.Any(tool => tool.ProtocolTool.Name == "host_hyperv_status"));
        Assert.IsFalse(tools.Any(tool => tool.ProtocolTool.Name is "vm_power" or "gpu_deployment_start" or "core_api_call" or "core_api_set"));
        Assert.IsTrue(tools.All(tool => tool.ProtocolTool.Annotations?.ReadOnlyHint == true || ToolRegistry.IsCleanup(tool.ProtocolTool.Name)));
        foreach (string name in new[] { "core_operation_release", "core_object_release", "core_operation_cancel", "server_task_release" })
            Assert.IsTrue(tools.Any(tool => tool.ProtocolTool.Name == name), name);
    }

    [TestMethod]
    public void GenericApiCannotBypassDomainOrReadonlyPolicy()
    {
        var catalog = new ApiCatalog();
        var policy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "host"]));
        var start = catalog.Find("M:ExHyperV.Services.ArpSnoopService.Start");
        Assert.IsFalse(catalog.IsReadOnly(start));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(start));
        var vmPolicy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "vm"]));
        foreach (var memberName in new[] { "GetVtpmStateAsync", "InspectDiskAsync", "InspectDifferencingChainAsync" })
            vmPolicy.Demand(catalog.Members.Values.Single(member => member.Name == memberName));
        foreach (var memberName in new[] { "ExportLocalGuardianAsync", "SetVtpmPolicyAsync", "InspectResizeSafetyAsync",
            "ResizeVirtualDiskAsync", "DeleteAttachedMediaFileAsync", "MergeDifferencingDiskAsync", "CreateSnapshotAsync" })
        {
            var member = catalog.Members.Values.Single(item => item.Name == memberName);
            Assert.IsFalse(catalog.IsReadOnly(member), memberName);
            Assert.Throws<UnauthorizedAccessException>(() => vmPolicy.Demand(member));
        }
        var vm = catalog.Members.Values.First(member => member.Name == "ExecuteControlActionAsync");
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(vm));
    }

    [TestMethod]
    public void ParameterSchemaCarriesNamesTypesAndRequiredFields()
    {
        var catalog = new ApiCatalog();
        var member = catalog.Find("M:ExHyperV.Services.VmMemoryService.GetVmMemorySettingsAsync(System.Guid)");
        var description = JsonSerializer.SerializeToElement(catalog.Describe(member));
        var input = description.GetProperty("inputSchema");
        Assert.AreEqual("uuid", input.GetProperty("properties").GetProperty("vmId").GetProperty("format").GetString());
        Assert.AreEqual("vmId", input.GetProperty("required")[0].GetString());
        Assert.AreEqual(JsonValueKind.Object, description.GetProperty("valueSchema").ValueKind);
    }

    [TestMethod]
    public void ValuesCanStillBeExplicitlyRetainedForInstanceCalls()
    {
        var objects = new ApiObjects();
        var codec = new ApiCodec(new ApiCatalog(), objects);
        var model = new ExHyperV.Models.VmMemorySettings { Startup = 2048 };
        codec.Pack(model);
        Assert.AreEqual(0, objects.Count);
        var value = JsonSerializer.SerializeToElement(codec.Pack(model, retain: true));
        Assert.AreSame(model, objects.Get(value.GetProperty("$handle").GetGuid()));
    }

    [TestMethod]
    public void ScalarContractsAcceptFlagsCharactersAndExplicitNull()
    {
        var codec = new ApiCodec(new ApiCatalog(), new ApiObjects());
        Assert.AreEqual(FileAttributes.ReadOnly | FileAttributes.Hidden,
            codec.Decode(JsonSerializer.SerializeToElement("ReadOnly, Hidden"), typeof(FileAttributes)));
        Assert.AreEqual('中', codec.Decode(JsonSerializer.SerializeToElement("中"), typeof(char)));
        Assert.IsNull(codec.Decode(JsonSerializer.SerializeToElement<string?>(null), typeof(string)));
        var flags = JsonSerializer.SerializeToElement(ApiSchema.Type(typeof(FileAttributes), input: true));
        Assert.IsFalse(flags.TryGetProperty("enum", out _));
        Assert.AreEqual("string", JsonSerializer.SerializeToElement(ApiSchema.Type(typeof(char), input: true)).GetProperty("type").GetString());
        var method = typeof(ContractTests).GetMethod(nameof(NullableInput))!;
        var input = JsonSerializer.SerializeToElement(ApiSchema.Arguments(method, _ => ""));
        Assert.AreEqual("null", input.GetProperty("properties").GetProperty("value").GetProperty("anyOf")[1].GetProperty("type").GetString());
    }

    [TestMethod]
    public void DocumentationProseDoesNotChangeExecutionPolicyOrContractFingerprint()
    {
        var original = new ApiCatalog();
        var data = System.Text.Json.Nodes.JsonNode.Parse(ApiCatalog.ReadResource("Core.API.json"))!;
        foreach (var type in data["types"]!.AsArray())
        {
            type!["area"] = "改写后的分类标题";
            foreach (var member in type["members"]!.AsArray())
                member!["navigationPath"] = new System.Text.Json.Nodes.JsonArray("改写后的目录");
        }
        var revised = new ApiCatalog("# 全新的开发者指南", data.ToJsonString());
        Assert.AreEqual(original.ContractFingerprint, revised.ContractFingerprint);
        foreach (var member in original.Members.Values)
        {
            Assert.AreEqual(original.IsReadOnly(member), revised.IsReadOnly(member), ApiCatalog.Id(member));
            Assert.AreEqual(original.Group(member), revised.Group(member), ApiCatalog.Id(member));
        }
    }

    [TestMethod]
    public void ChangingAMutationToReadOnlyInvalidatesTheReviewedContract()
    {
        var data = System.Text.Json.Nodes.JsonNode.Parse(ApiCatalog.ReadResource("Core.API.json"))!;
        var setter = typeof(VmMemoryService).GetMethod("SetVmMemorySettingsAsync")!;
        var entry = data["types"]!.AsArray().SelectMany(t => t!["members"]!.AsArray())
            .Single(m => m!["uid"]!.GetValue<string>() == ApiCatalog.Id(setter))!;
        Assert.IsFalse(entry["readOnly"]!.GetValue<bool>());
        entry["readOnly"] = true;
        var changed = new ApiCatalog("", data.ToJsonString());
        Assert.IsTrue(changed.IsReadOnly(setter));
        Assert.IsFalse(changed.ContractReviewed);
    }

    [TestMethod]
    public void ReadOnlyPolicyIncludesPreparationQueriesAndExcludesWrites()
    {
        var catalog = new ApiCatalog();
        foreach (var type in new[] { typeof(VmMemoryService), typeof(VmProcessorService) })
        {
            var method = type.GetMethods().Single(m => m.Name == "GetModificationCondition" && !m.GetParameters().Any(p => p.Name == "vmVersion"));
            Assert.IsTrue(catalog.IsReadOnly(method), ApiCatalog.Id(method));
        }
        Assert.IsTrue(catalog.IsReadOnly(typeof(VmCreateService).GetMethod("GetCreationOptionsAsync")!));
        Assert.IsFalse(catalog.IsReadOnly(typeof(VmMemoryService).GetMethod("SetVmMemorySettingsAsync")!));
        Assert.IsFalse(catalog.IsReadOnly(typeof(VmProcessorService).GetMethod("SetVmProcessorAsync")!));
    }

    public static void NullableInput(string? value) { }

    [TestMethod]
    public async Task ConsoleSnapshotsTravelByValueAndRemoteCallsCannotTransferFrameOwnership()
    {
        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var policy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "read", "--loading", "all", "--toolsets", "console"]));
        var codec = new ApiCodec(catalog, objects, policy);
        var stage = new ConsoleExtensionStage(821);
        var snapshot = new ConsoleExtensionSnapshot(8, stage, stage, stage, stage, (ConsoleTransportKind)72, 2,
            ConsoleCapabilities.Video, ConsoleCapabilities.None, new(true, false, 0), [ConsoleExtensionActionId.RetryConnection], null, "d8");
        policy.Demand(typeof(ConsoleExtensionSnapshot).GetConstructors().Single());
        var packed = JsonSerializer.SerializeToElement(codec.Pack(snapshot));
        var decoded = (ConsoleExtensionSnapshot)codec.Decode(packed, typeof(ConsoleExtensionSnapshot))!;
        Assert.AreEqual((821, ConsoleExtensionStateCode.Unknown, 72), (decoded.Host.RawCode, decoded.Host.Code, (int)decoded.TransportKind));
        CollectionAssert.AreEqual(snapshot.AvailableActions.ToArray(), decoded.AvailableActions.ToArray());
        Assert.AreEqual(0, objects.Count);
        var handle = JsonSerializer.SerializeToElement(codec.Pack(snapshot, retain: true)).GetProperty("$handle").GetGuid();
        Assert.AreEqual(1, objects.Count);
        Assert.Throws<ArgumentException>(() => codec.Decode(JsonSerializer.SerializeToElement(new Dictionary<string, Guid> { ["$handle"] = handle }), typeof(IDisposable)));
        await objects.ReleaseAsync(handle);
        Assert.AreEqual(0, objects.Count);
        var frameCtor = typeof(ConsoleFrame).GetConstructors().Single(c => c.GetParameters().Any(p => p.Name == "owner"));
        var schema = JsonSerializer.SerializeToElement(ApiSchema.Arguments(frameCtor, _ => ""));
        Assert.AreEqual("null", schema.GetProperty("properties").GetProperty("owner").GetProperty("type").GetString());
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(frameCtor));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(IConsoleDisplayModes).GetMethod(nameof(IConsoleDisplayModes.SetMode))!));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(typeof(IConsoleCursorStateSource).GetEvent(nameof(IConsoleCursorStateSource.CursorStateChanged))!));
    }

    [TestMethod]
    public void AudioPacketConstructionDecodesBinarySamplesThroughTheTypedNativeSpanAdapter()
    {
        var codec = new ApiCodec(new ApiCatalog(), new ApiObjects());
        byte[] samples = [1, 2, 3, 4];
        var argument = JsonSerializer.SerializeToElement(new
        {
            format = new ConsoleAudioFormat(48000, 2, ConsoleAudioSampleFormat.Signed16LittleEndian),
            samples,
            sequence = 2,
            timestamp = TimeSpan.Zero
        });
        var packet = (ConsoleAudioPacket)codec.Decode(argument, typeof(ConsoleAudioPacket))!;
        CollectionAssert.AreEqual(samples, packet.CopySamples());
    }

    [TestMethod]
    public void VmManageProfileBlocksConsoleServiceAndAllConsoleCoreMembers()
    {
        var catalog = new ApiCatalog();
        var policy = new ApiPolicy(catalog, McpLaunchOptions.Parse(["--access", "manage", "--loading", "all", "--profile", "vm-manage"]));

        var consoleMembers = catalog.Members.Values
            .Where(member => catalog.Group(member) == "console")
            .ToArray();
        Assert.IsTrue(consoleMembers.Length > 0, "Expected console group members in ApiCatalog.");
        Assert.IsTrue(consoleMembers.Any(m => (m as Type ?? m.DeclaringType) == typeof(ConsoleService)),
            "ConsoleService must belong to console group.");

        foreach (var member in consoleMembers)
        {
            string id = ApiCatalog.Id(member);
            Assert.IsFalse(policy.Visible(member), $"vm-manage profile must hide console member {id}.");
            Assert.Throws<UnauthorizedAccessException>(() => policy.Demand(member), $"vm-manage profile must deny console member {id}.");
        }
    }

    [TestMethod]
    public void ApiValuePolicyHasIdentityCoversAllCoreIdentityTypesAndRoundTripsHandle()
    {
        Type[] identityTypes =
        [
            typeof(BootOrderItem),
            typeof(CheckpointNode),
            typeof(DiskPartitionInfo),
            typeof(HostDiskInfo),
            typeof(HostGpuInfo),
            typeof(PcieAssignmentTarget),
            typeof(PcieDeviceInfo),
            typeof(SwitchUpstreamAdapter),
            typeof(VmGpuAssignment),
            typeof(VmGpuRepairService.StaleGpuPartition),
            typeof(VmImportPreview),
            typeof(VmNetworkAdapter),
            typeof(VmPcieDeviceSetting),
            typeof(VmQueryField),
            typeof(VmScreenshotImage),
            typeof(VmStorageAttachment)
        ];

        var catalog = new ApiCatalog();
        var objects = new ApiObjects();
        var codec = new ApiCodec(catalog, objects);

        foreach (Type type in identityTypes)
        {
            Assert.IsTrue(ApiValuePolicy.HasIdentity(type), $"{type.FullName} must be treated as Core identity.");
            object instance = type == typeof(VmQueryField)
                ? VmIdentityFields.Name
                : RuntimeHelpers.GetUninitializedObject(type);
            var packed = JsonSerializer.SerializeToElement(codec.Pack(instance, owned: false));
            Assert.IsTrue(packed.TryGetProperty("$handle", out var handleProp), $"{type.Name} Pack must include $handle.");
            Assert.IsTrue(handleProp.TryGetGuid(out Guid handle) && handle != Guid.Empty, $"{type.Name} $handle must be valid GUID.");
            object? decoded = codec.Decode(packed, type);
            Assert.AreSame(instance, decoded, $"{type.Name} Decode via $handle must return original instance.");
        }
    }

    [TestMethod]
    public void EmbeddedCoreBrotliResourcesAndContractHashAreValid()
    {
        var assembly = typeof(ApiCatalog).Assembly;
        foreach (string name in new[] { "Core.API.md.br", "Core.API.json.br", "Core.XML.br", "Core.Contracts.sha256" })
        {
            using var stream = assembly.GetManifestResourceStream(name);
            Assert.IsNotNull(stream, $"Missing embedded resource: {name}");
            Assert.IsTrue(stream.Length > 0, $"Embedded resource is empty: {name}");
        }

        using var xmlBr = assembly.GetManifestResourceStream("Core.XML.br")!;
        using var brotli = new BrotliStream(xmlBr, CompressionMode.Decompress);
        var doc = XDocument.Load(brotli);
        Assert.AreEqual("doc", doc.Root?.Name.LocalName);
        var vmQueryDoc = doc.Descendants("member")
            .FirstOrDefault(m => string.Equals((string?)m.Attribute("name"), "T:ExHyperV.Services.VmQueryService", StringComparison.Ordinal));
        Assert.IsNotNull(vmQueryDoc, "Decompressed Core.XML.br must contain real Core XML documentation members.");
        Assert.IsFalse(string.IsNullOrWhiteSpace(vmQueryDoc.Element("summary")?.Value));
    }
}
