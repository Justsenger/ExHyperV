using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ExHyperV.ConsoleIpc;
using ExHyperV.Extensions;
using ExHyperV.Server.Api;
using ExHyperV.Server.Hosting;
using ExHyperV.Services;
using Microsoft.AspNetCore.Http;

namespace ExHyperV.Server;

internal sealed record ErrorReply(string Error);

[JsonSerializable(typeof(PasswordHash))]
internal partial class ServerStoreJsonContext : JsonSerializerContext;

[JsonSerializable(typeof(ServerConfigStore.Settings))]
internal partial class ServerConfigJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ErrorReply))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(LoginReply))]
[JsonSerializable(typeof(SessionInfo))]
[JsonSerializable(typeof(SessionInfo[]))]
[JsonSerializable(typeof(PasswordRequest))]
[JsonSerializable(typeof(TicketScope))]
[JsonSerializable(typeof(TicketReply))]
[JsonSerializable(typeof(CallRequest))]
[JsonSerializable(typeof(AccessRequest))]
[JsonSerializable(typeof(SubscribeRequest))]
[JsonSerializable(typeof(ReplyRequest))]
[JsonSerializable(typeof(ConsoleDeviceEndpoints.Selection))]
[JsonSerializable(typeof(ConsoleDeviceEndpoints.CameraFilePathRequest))]
[JsonSerializable(typeof(ConsoleDeviceEndpoints.GuestToolsReply))]
[JsonSerializable(typeof(GpuQuotaEndpoints.ApplyGpuQuotaRequest))]
[JsonSerializable(typeof(GpuQuotaEndpoints.RemoveGpuQuotaRequest))]
[JsonSerializable(typeof(GpuQuotaEndpoints.GpuQuotaItemInput))]
[JsonSerializable(typeof(GpuCountersEndpoints.GpuCountersPartitionRequest))]
[JsonSerializable(typeof(HostBrowseEndpoints.GrantHostRequest))]
[JsonSerializable(typeof(ConsoleDeviceList))]
[JsonSerializable(typeof(ExtensionSnapshot))]
[JsonSerializable(typeof(HealthReply))]
[JsonSerializable(typeof(SessionsReply))]
[JsonSerializable(typeof(ConsoleBackendsReply))]
[JsonSerializable(typeof(ServerInfoReply))]
[JsonSerializable(typeof(ObjectsReply))]
[JsonSerializable(typeof(OperationsReply))]
[JsonSerializable(typeof(CancelOperationReply))]
[JsonSerializable(typeof(CallOperationReply))]
[JsonSerializable(typeof(CoreFailureReply))]
internal partial class ServerWebJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(TelemetryRequest))]
[JsonSerializable(typeof(ConsoleClipboardFormat[]))]
[JsonSerializable(typeof(ConsolePointerButton))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(short))]
[JsonSerializable(typeof(uint))]
internal partial class ServerSocketJsonContext : JsonSerializerContext;

// Endpoints, sockets and the Core gateway return Core DTOs and compiler-generated projections
// from rooted assemblies. Explicit metadata keeps JsonSerializerIsReflectionEnabledByDefault=false safe.
internal static class ServerJson
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Core and Server result models are preserved by publish roots. Typed request and state models use generated metadata.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "ExHyperV.Server publishes as a JIT single-file executable, not NativeAOT.")]
    private static IJsonTypeInfoResolver CreateResolver() => new DefaultJsonTypeInfoResolver();

    internal static IJsonTypeInfoResolver ModelResolver { get; } = CreateResolver();

    internal static IJsonTypeInfoResolver WebResolver { get; } =
        JsonTypeInfoResolver.Combine(ServerWebJsonContext.Default, ModelResolver);

    internal static IJsonTypeInfoResolver SocketResolver { get; } =
        JsonTypeInfoResolver.Combine(ServerSocketJsonContext.Default, ModelResolver);

    internal static readonly JsonSerializerOptions Default = new() { TypeInfoResolver = ModelResolver };

    internal static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = WebResolver
    };

    internal static readonly JsonSerializerOptions Socket = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = SocketResolver,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static readonly JsonSerializerOptions Codec = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = ModelResolver,
        IncludeFields = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static readonly ServerConfigJsonContext ConfigStore = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        PropertyNameCaseInsensitive = false
    });

    private static JsonTypeInfo Info(object? value, JsonSerializerOptions options) =>
        options.GetTypeInfo(value?.GetType() ?? typeof(object));

    internal static void Serialize(Stream utf8Json, object? value, JsonSerializerOptions? options = null) =>
        JsonSerializer.Serialize(utf8Json, value, Info(value, options ?? Default));

    internal static byte[] SerializeToUtf8Bytes(object? value, JsonSerializerOptions? options = null) =>
        JsonSerializer.SerializeToUtf8Bytes(value, Info(value, options ?? Default));

    internal static JsonElement SerializeToElement(object? value, JsonSerializerOptions? options = null) =>
        JsonSerializer.SerializeToElement(value, Info(value, options ?? Default));

    internal static object? Deserialize(JsonElement element, Type type, JsonSerializerOptions? options = null) =>
        element.Deserialize((options ?? Default).GetTypeInfo(type));

    internal static T? Deserialize<T>(JsonElement element, JsonSerializerOptions? options = null) =>
        (T?)element.Deserialize((options ?? Default).GetTypeInfo(typeof(T)));

    internal static IResult JsonResult<T>(T value, int? statusCode = null) =>
        Results.Json(value, (JsonTypeInfo<T>)Web.GetTypeInfo(typeof(T)), statusCode: statusCode);
}
