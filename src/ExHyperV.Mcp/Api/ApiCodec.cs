using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Api;

public sealed class ApiCodec(ApiCatalog catalog, ApiObjects objects, ApiPolicy? policy = null)
{
    internal const int MaxDecodeDepth = 24;
    internal const int MaxCollectionItems = 4096;
    internal const int MaxBinaryBytes = 4 * 1024 * 1024;
    internal bool CanRetain => objects.Count < 4096;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { TypeInfoResolver = McpJson.ModelResolver, IncludeFields = true, Converters = { new JsonStringEnumConverter() } };

    private static bool IsForbiddenHostEnv(string name) =>
        name.StartsWith("EXHYPERV_MCP_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("EXHYPERV_SERVER_", StringComparison.OrdinalIgnoreCase);

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Core constructors and writable members are rooted. TrimmerRoots.xml also retains constructors for the supported framework collections.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Core constructors and writable members are rooted. TrimmerRoots.xml also retains constructors for the supported framework collections.")]
    internal object? Decode(JsonElement input, Type type, ApiOperation? operation = null, int depth = 0, string? memberName = null)
    {
        if (depth > MaxDecodeDepth)
            throw new ArgumentException(L.Format("Codec_MaxDepthExceeded", MaxDecodeDepth));
        if (type.IsByRef) type = type.GetElementType()!;
        if (input.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) == null) throw new ArgumentException(L.Format("Codec_ValueRequired", type.Name));
            return null;
        }
        // Only an in-process frame producer can transfer ownership of a live resource.
        if (type == typeof(IDisposable))
            throw new ArgumentException(L.Get("Codec_OwnerMustBeNull"));
        if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("$handle", out var handle))
        {
            if (handle.ValueKind != JsonValueKind.String || !handle.TryGetGuid(out var id))
                throw new ArgumentException(L.Format("Codec_ValueRequired", "$handle"));
            if (operation != null) lock (operation) objects.Acquire(id, operation.Held);
            object value = objects.Get(id);
            if (type == typeof(ReadOnlyMemory<byte>) && value is byte[] memory) return new ReadOnlyMemory<byte>(memory);
            if (type == typeof(Memory<byte>) && value is byte[] buffer) return new Memory<byte>(buffer);
            if (!type.IsInstanceOfType(value)) throw new ArgumentException(L.Format("Codec_HandleTypeMismatch", value.GetType().Name, type.Name));
            return value;
        }
        if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("$environment", out var environment))
        {
            policy?.DemandSecretEnvironment();
            if (memberName is null ? depth != 0 : !IsSecretMemberName(memberName))
                throw new UnauthorizedAccessException(L.Get("Codec_SecretMemberRequired"));
            string? name = environment.ValueKind == JsonValueKind.String ? environment.GetString() : null;
            if (!string.IsNullOrEmpty(name) && IsForbiddenHostEnv(name))
                throw new ArgumentException(L.Get("Codec_SecretEnvReserved"));
            if (type != typeof(string) || string.IsNullOrWhiteSpace(name) || name.Length > 128
                || !name.StartsWith("EXHYPERV_", StringComparison.Ordinal)
                || !name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new ArgumentException(L.Get("Codec_SecretEnvPrefix"));
            return Environment.GetEnvironmentVariable(name) ?? throw new ArgumentException(L.Format("Codec_SecretEnvMissing", name));
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(Type)) return input.ValueKind == JsonValueKind.String ? catalog.ResolveType(input.GetString()!) : throw new ArgumentException(L.Format("Codec_ValueRequired", type.Name));
        if (type == typeof(JsonElement)) return input.Clone();
        if (type == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>((byte[])Decode(input, typeof(byte[]), operation, depth + 1)!);
        if (type == typeof(Memory<byte>)) return new Memory<byte>((byte[])Decode(input, typeof(byte[]), operation, depth + 1)!);
        if (type == typeof(byte[]) && input.ValueKind == JsonValueKind.String)
        {
            string b64 = input.GetString()!;
            if (b64.Length > (MaxBinaryBytes / 3 + 1) * 4) throw new ArgumentException(L.Get("Codec_InlineBinaryTooLarge"));
            byte[] decoded = input.GetBytesFromBase64();
            if (decoded.Length > MaxBinaryBytes) throw new ArgumentException(L.Get("Codec_InlineBinaryTooLarge"));
            return decoded;
        }
        if (type == typeof(object))
        {
            if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("$type", out var actual) && actual.ValueKind == JsonValueKind.String
                && catalog.ResolveType(actual.GetString()!) is var concreteType && concreteType != typeof(object))
                return Decode(input, concreteType, operation, depth + 1);
            return input.ValueKind switch
            {
                JsonValueKind.String => input.GetString(), JsonValueKind.Number => input.TryGetInt64(out long number) ? number : input.GetDouble(),
                JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Array => DecodeObjectArray(input, operation, depth + 1),
                _ => DecodeObjectDictionary(input, operation, depth + 1)
            };
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
            || type == typeof(TimeSpan) || type == typeof(DateTime) || type == typeof(DateTimeOffset))
            return input.Deserialize(Json.GetTypeInfo(type));
        if (type.IsArray)
        {
            if (input.ValueKind != JsonValueKind.Array) throw new ArgumentException(L.Format("Codec_ValueRequired", type.Name));
            int count = input.GetArrayLength();
            int maxLen = type == typeof(byte[]) ? MaxBinaryBytes : MaxCollectionItems;
            if (count > maxLen) throw new ArgumentException(L.Format("Codec_CollectionTooLarge", maxLen));
            var array = Array.CreateInstance(type.GetElementType()!, count);
            int i = 0;
            foreach (var item in input.EnumerateArray()) array.SetValue(Decode(item, type.GetElementType()!, operation, depth + 1), i++);
            return array;
        }
        Type? dictionary = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType &&
            item.GetGenericTypeDefinition() is var generic && (generic == typeof(IDictionary<,>) || generic == typeof(IReadOnlyDictionary<,>)));
        if (dictionary != null)
        {
            if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException(L.Format("Codec_ObjectOrHandleRequired", type.Name));
            var arguments = dictionary.GetGenericArguments();
            Type concrete = type.IsInterface || type.IsAbstract ? typeof(Dictionary<,>).MakeGenericType(arguments) : type;
            if (!IsSafeBclCollection(concrete))
            {
                var ctor = concrete.GetConstructor(Type.EmptyTypes) ?? throw new ArgumentException(L.Format("Codec_CollectionCreateFailed", type.Name));
                policy?.DemandConstruction(ctor);
            }
            var result = (IDictionary)Activator.CreateInstance(concrete)!;
            int count = 0;
            foreach (var property in input.EnumerateObject())
            {
                if (++count > MaxCollectionItems)
                    throw new ArgumentException(L.Format("Codec_CollectionTooLarge", MaxCollectionItems));
                object key = arguments[0] == typeof(string) ? property.Name : arguments[0].IsEnum ? Enum.Parse(arguments[0], property.Name)
                    : arguments[0] == typeof(Guid) ? Guid.Parse(property.Name) : Convert.ChangeType(property.Name, arguments[0]);
                result.Add(key, Decode(property.Value, arguments[1], operation, depth + 1));
            }
            return result;
        }
        Type? enumerable = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable != null && input.ValueKind == JsonValueKind.Array)
        {
            if (input.GetArrayLength() > MaxCollectionItems)
                throw new ArgumentException(L.Format("Codec_CollectionTooLarge", MaxCollectionItems));
            Type element = enumerable.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in input.EnumerateArray()) list.Add(Decode(item, element, operation, depth + 1));
            if (type.IsInstanceOfType(list)) return list;
            Type concrete = type.IsInterface && type.Name.Contains("Set") ? typeof(HashSet<>).MakeGenericType(element) : type;
            if (!IsSafeBclCollection(concrete))
            {
                var ctor = concrete.GetConstructor([typeof(IEnumerable<>).MakeGenericType(element)])
                    ?? concrete.GetConstructor([list.GetType()])
                    ?? throw new ArgumentException(L.Format("Codec_CollectionCreateFailed", type.Name));
                policy?.DemandConstruction(ctor);
            }
            return Activator.CreateInstance(concrete, [list]) ?? throw new ArgumentException(L.Format("Codec_CollectionCreateFailed", type.Name));
        }
        if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException(L.Format("Codec_ObjectOrHandleRequired", type.Name));
        if (input.TryGetProperty("$type", out var declared))
        {
            if (declared.ValueKind != JsonValueKind.String) throw new ArgumentException(L.Get("Codec_TypeConflict"));
            Type actual = catalog.ResolveType(declared.GetString()!);
            if (!type.IsAssignableFrom(actual)) throw new ArgumentException(L.Get("Codec_TypeConflict"));
            type = actual;
        }
        if (type.IsInterface || type.IsAbstract) throw new ArgumentException(L.Format("Codec_AbstractNeedsHandleOrType", type.Name));
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in input.EnumerateObject())
        {
            if (item.Name == "$type") continue;
            if (values.Count >= MaxCollectionItems) throw new ArgumentException(L.Format("Codec_ObjectPropertiesTooMany", MaxCollectionItems));
            values[item.Name] = item.Value;
        }
        var constructors = type.GetConstructors().Where(ctor => ctor.GetParameters().All(parameter => parameter.HasDefaultValue || values.ContainsKey(parameter.Name!)))
            .OrderByDescending(ctor => ctor.GetParameters().Count(parameter => values.ContainsKey(parameter.Name!))).ToArray();
        ConstructorInfo? constructor = constructors.FirstOrDefault();
        object instance;
        HashSet<string> assigned = new(StringComparer.OrdinalIgnoreCase);
        if (constructor != null)
        {
            policy?.DemandConstruction(constructor);
            object?[] arguments = constructor.GetParameters().Select(parameter =>
            {
                if (!values.TryGetValue(parameter.Name!, out var value)) return parameter.DefaultValue;
                assigned.Add(parameter.Name!);
                return Decode(value, parameter.ParameterType == typeof(ReadOnlySpan<byte>) ? typeof(byte[]) : parameter.ParameterType, operation, depth + 1, parameter.Name);
            }).ToArray();
            instance = ApiExecution.InvokeMember(constructor, null, arguments)!;
        }
        else if (type.IsValueType)
        {
            if (policy != null && !policy.Visible(type)) throw new UnauthorizedAccessException(L.Get("Policy_ModelGroupDisabled"));
            instance = Activator.CreateInstance(type)!;
        }
        else throw new ArgumentException(L.Format("Codec_NoMatchingPublicCtor", type.Name));
        foreach (var (name, value) in values)
        {
            if (assigned.Contains(name)) continue;
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            // A returned stage or rectangle includes its computed interpretation. Verify it without applying a setter.
            if ((type == typeof(ConsoleExtensionStage) && property?.Name == nameof(ConsoleExtensionStage.Code))
                || (type == typeof(ConsoleFrameRegion) && property?.Name == nameof(ConsoleFrameRegion.IsEmpty)))
            {
                if (!Equals(property.GetValue(instance), Decode(value, property.PropertyType, operation, depth + 1, property.Name)))
                    throw new ArgumentException(L.Format("Codec_ComputedMismatch", type.Name, name));
                continue;
            }
            if (property?.SetMethod?.IsPublic == true)
            {
                if (policy != null)
                {
                    if (ApiValuePolicy.HasIdentity(type)) policy.Demand(property, write: true);
                    else if (!policy.Visible(property)) throw new UnauthorizedAccessException(L.Get("Policy_ModelGroupDisabled"));
                }
                property.SetValue(instance, Decode(value, property.PropertyType, operation, depth + 1, property.Name));
                continue;
            }
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field != null && !field.IsInitOnly)
            {
                if (policy != null)
                {
                    if (ApiValuePolicy.HasIdentity(type)) policy.Demand(field, write: true);
                    else if (!policy.Visible(field)) throw new UnauthorizedAccessException(L.Get("Policy_ModelGroupDisabled"));
                }
                field.SetValue(instance, Decode(value, field.FieldType, operation, depth + 1, field.Name));
                continue;
            }
            throw new ArgumentException(L.Format("Codec_NotWritableProperty", type.Name, name));
        }
        return instance;
    }

    private object?[] DecodeObjectArray(JsonElement input, ApiOperation? operation, int depth)
    {
        if (input.GetArrayLength() > MaxCollectionItems)
            throw new ArgumentException(L.Format("Codec_CollectionTooLarge", MaxCollectionItems));
        return input.EnumerateArray().Select(item => Decode(item, typeof(object), operation, depth)).ToArray();
    }

    private Dictionary<string, object?> DecodeObjectDictionary(JsonElement input, ApiOperation? operation, int depth)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        int count = 0;
        foreach (var item in input.EnumerateObject())
        {
            if (++count > MaxCollectionItems)
                throw new ArgumentException(L.Format("Codec_CollectionTooLarge", MaxCollectionItems));
            dict[item.Name] = Decode(item.Value, typeof(object), operation, depth);
        }
        return dict;
    }

    private static bool IsSafeBclCollection(Type type)
    {
        if (!type.IsGenericType) return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(Dictionary<,>) || def == typeof(List<>) || def == typeof(HashSet<>);
    }

    internal static bool IsSecretMemberName(string name) =>
        name.Contains("Password", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Passphrase", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Secret", StringComparison.OrdinalIgnoreCase)
        || name.Contains("PrivateKey", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ApiKey", StringComparison.OrdinalIgnoreCase)
        || name.Contains("AccessToken", StringComparison.OrdinalIgnoreCase)
        || name.Contains("AuthToken", StringComparison.OrdinalIgnoreCase);
    public object? Pack(object? value, bool owned = true, int depth = 8, bool retain = false, Guid? parent = null) =>
        Pack(value, owned, depth, retain, parent, false, new(ReferenceEqualityComparer.Instance));

    internal bool TryTransferPacket(object?[] packet, out object?[] arguments)
    {
        arguments = packet;
        var frames = packet.OfType<ConsoleFrame>().ToArray();
        if (frames.Length == 0) return true;
        // Collect metadata while the queue still owns every lease. After registration a client can release its ID.
        var metadata = frames.Select(frame => (Dictionary<string, object?>)Snapshot(frame)!).ToArray();
        if (!objects.TryAddFrames(frames, out var ids)) return false;
        for (int i = 0; i < ids.Length; i++) metadata[i]["$handle"] = ids[i];
        int index = 0;
        arguments = packet.Select(value => value is ConsoleFrame ? metadata[index++] : value).ToArray();
        return true;
    }

    // Event snapshots never allocate handles. Dropping a packet then also drops all its data.
    internal object? Snapshot(object? value, int depth = 4) =>
        Pack(value, false, depth, false, null, true, new(ReferenceEqualityComparer.Instance));

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The Core result models and implemented Core interfaces inspected here are preserved.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The Core result models and implemented Core interfaces inspected here are preserved.")]
    private object? Pack(object? value, bool owned, int depth, bool retain, Guid? parent, bool snapshot, HashSet<object> parents)
    {
        if (value == null) return null;
        Type type = value.GetType();
        if (type.IsPrimitive || value is string or decimal or Guid or DateTime or DateTimeOffset or TimeSpan or JsonElement) return value;
        if (type.IsEnum) return value.ToString();
        if (value is Exception exception) return Pack(ApiExceptionDetails.Capture(exception), owned, Math.Max(depth, 1), false, parent, snapshot, parents);
        if (value is Type reflectedType) return ApiCatalog.TypeName(reflectedType);
        if (value is ReadOnlyMemory<byte> readOnly) value = readOnly.ToArray();
        if (value is Memory<byte> memory) value = memory.ToArray();
        if (value is byte[] bytes)
        {
            if (snapshot || !retain && bytes.Length <= 65536) return Convert.ToBase64String(bytes);
            Guid handle = objects.Add(bytes, owned, parent);
            return new Dictionary<string, object?>
            {
                ["$handle"] = handle,
                ["length"] = bytes.Length,
                ["encoding"] = "base64",
                ["readWith"] = "core_binary_read"
            };
        }
        if (retain && !snapshot && value is IEnumerable)
        {
            Guid handle = objects.Add(value, owned, parent);
            return new Dictionary<string, object?>
            {
                ["$handle"] = handle,
                ["$type"] = ApiCatalog.TypeName(type),
                ["value"] = Pack(value, owned, depth, false, handle, false, parents)
            };
        }
        if (value is IDictionary dictionary && depth > 0)
        {
            var result = new Dictionary<string, object?>();
            foreach (DictionaryEntry item in dictionary)
            {
                string key = item.Key.ToString()!;
                result[key] = IsSecretMemberName(key) ? L.Get("Codec_RedactedSecret")
                    : Pack(item.Value, owned, depth - 1, retain, parent, snapshot, parents);
            }
            return result;
        }
        if (value is IEnumerable sequence && depth > 0)
            return sequence.Cast<object?>().Select(item => Pack(item, owned, depth - 1, retain, parent, snapshot, parents)).ToArray();
        Guid? id = !snapshot && (retain || ApiValuePolicy.HasIdentity(type)) ? objects.Add(value, owned, parent) : null;
        var data = new Dictionary<string, object?>();
        if (id.HasValue) data["$handle"] = id.Value;
        if (type.Assembly == ApiCatalog.Core || id.HasValue) data["$type"] = ApiCatalog.TypeName(type);
        if (depth <= 0 || !parents.Add(value)) { data["$truncated"] = true; return data; }
        bool ownsChildren = id.HasValue && value is IDisposable or IAsyncDisposable;
        Guid? childParent = ownsChildren ? id : parent;
        bool childOwned = ownsChildren ? false : owned;
        try
        {
            IEnumerable<PropertyInfo> properties = type.IsVisible || type.Assembly != ApiCatalog.Core ? type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                : type.GetInterfaces().Where(item => item.Assembly == ApiCatalog.Core).SelectMany(item => item.GetProperties());
            foreach (var property in properties.DistinctBy(item => item.Name))
            {
                if (property.GetMethod?.IsPublic != true || property.GetIndexParameters().Length > 0 || property.PropertyType.IsByRefLike) continue;
                if (IsSecretMemberName(property.Name)) { data[property.Name] = L.Get("Codec_RedactedSecret"); continue; }
                try { data[property.Name] = Pack(property.GetValue(value), childOwned, depth - 1, false, childParent, snapshot, parents); }
                catch (Exception error) { data[property.Name] = new { readError = error.GetBaseException().Message }; }
            }
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                data[field.Name] = IsSecretMemberName(field.Name)
                    ? L.Get("Codec_RedactedSecret") : Pack(field.GetValue(value), childOwned, depth - 1, false, childParent, snapshot, parents);
            return data;
        }
        finally { parents.Remove(value); }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Success belongs to a preserved Core response model.")]
    internal static bool Failed(object? result) => result is ExHyperV.Models.GpuDeploymentSnapshot gpu
        ? gpu.State is ExHyperV.Models.GpuDeploymentState.Failed or ExHyperV.Models.GpuDeploymentState.CleanupRequired || gpu.OutcomeUnknown
        : result != null && result.GetType().GetProperty("Success")?.GetValue(result) is false;
}
