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
    { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };

    private static bool IsForbiddenHostEnv(string name) =>
        name.StartsWith("EXHYPERV_MCP_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("EXHYPERV_SERVER_", StringComparison.OrdinalIgnoreCase);

    internal object? Decode(JsonElement input, Type type, ApiOperation? operation = null, int depth = 0)
    {
        if (depth > MaxDecodeDepth) throw new ArgumentException("Argument nesting depth exceeds limit.");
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
            if (operation != null) objects.Acquire(id, operation.Held);
            object value = objects.Get(id);
            if (type == typeof(ReadOnlyMemory<byte>) && value is byte[] memory) return new ReadOnlyMemory<byte>(memory);
            if (type == typeof(Memory<byte>) && value is byte[] buffer) return new Memory<byte>(buffer);
            if (!type.IsInstanceOfType(value)) throw new ArgumentException(L.Format("Codec_HandleTypeMismatch", value.GetType().Name, type.Name));
            return value;
        }
        if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("$environment", out var environment))
        {
            policy?.DemandSecretEnvironment();
            string? name = environment.ValueKind == JsonValueKind.String ? environment.GetString() : null;
            if (type != typeof(string) || string.IsNullOrWhiteSpace(name)
                || !name.StartsWith("EXHYPERV_", StringComparison.Ordinal) || IsForbiddenHostEnv(name))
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
            if (b64.Length > (MaxBinaryBytes / 3 + 1) * 4) throw new ArgumentException(L.Get("Api_MaxBinaryBase64"));
            byte[] decoded = input.GetBytesFromBase64();
            if (decoded.Length > MaxBinaryBytes) throw new ArgumentException(L.Get("Api_MaxBinaryBase64"));
            return decoded;
        }
        if (type == typeof(object))
        {
            if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("$type", out var actual) && actual.ValueKind == JsonValueKind.String
                && catalog.ResolveType(actual.GetString()!) is var concreteType && concreteType != typeof(object))
                return Decode(input, concreteType, operation, depth + 1);
            if (input.ValueKind == JsonValueKind.Array && input.GetArrayLength() > MaxCollectionItems)
                throw new ArgumentException("Collection element count exceeds limit.");
            return input.ValueKind switch
            {
                JsonValueKind.String => input.GetString(), JsonValueKind.Number => input.TryGetInt64(out long number) ? number : input.GetDouble(),
                JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Array => input.EnumerateArray().Select(item => Decode(item, typeof(object), operation, depth + 1)).ToArray(),
                _ => DecodeObjectMap(input, operation, depth + 1)
            };
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
            || type == typeof(TimeSpan) || type == typeof(DateTime) || type == typeof(DateTimeOffset))
            return input.Deserialize(type, Json);
        if (type.IsArray)
        {
            if (input.ValueKind != JsonValueKind.Array) throw new ArgumentException(L.Format("Codec_ValueRequired", type.Name));
            int count = input.GetArrayLength();
            int maxLen = type == typeof(byte[]) ? MaxBinaryBytes : MaxCollectionItems;
            if (count > maxLen) throw new ArgumentException("Array length exceeds limit.");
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
            var result = (IDictionary)Activator.CreateInstance(concrete)!;
            int count = 0;
            foreach (var property in input.EnumerateObject())
            {
                if (++count > MaxCollectionItems) throw new ArgumentException("Dictionary entry count exceeds limit.");
                object key = arguments[0] == typeof(string) ? property.Name : arguments[0].IsEnum ? Enum.Parse(arguments[0], property.Name)
                    : arguments[0] == typeof(Guid) ? Guid.Parse(property.Name) : Convert.ChangeType(property.Name, arguments[0]);
                result.Add(key, Decode(property.Value, arguments[1], operation, depth + 1));
            }
            return result;
        }
        Type? enumerable = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable != null && input.ValueKind == JsonValueKind.Array)
        {
            if (input.GetArrayLength() > MaxCollectionItems) throw new ArgumentException("Collection element count exceeds limit.");
            Type element = enumerable.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in input.EnumerateArray()) list.Add(Decode(item, element, operation, depth + 1));
            if (type.IsInstanceOfType(list)) return list;
            Type concrete = type.IsInterface && type.Name.Contains("Set") ? typeof(HashSet<>).MakeGenericType(element) : type;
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
            if (values.Count >= MaxCollectionItems) throw new ArgumentException("Object property count exceeds limit.");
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
                return Decode(value, parameter.ParameterType == typeof(ReadOnlySpan<byte>) ? typeof(byte[]) : parameter.ParameterType, operation, depth + 1);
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
                if (!Equals(property.GetValue(instance), Decode(value, property.PropertyType, operation, depth + 1)))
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
                property.SetValue(instance, Decode(value, property.PropertyType, operation, depth + 1));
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
                field.SetValue(instance, Decode(value, field.FieldType, operation, depth + 1));
                continue;
            }
            throw new ArgumentException(L.Format("Codec_NotWritableProperty", type.Name, name));
        }
        return instance;
    }

    private Dictionary<string, object?> DecodeObjectMap(JsonElement input, ApiOperation? operation, int depth)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var item in input.EnumerateObject())
        {
            if (map.Count >= MaxCollectionItems) throw new ArgumentException("Object property count exceeds limit.");
            map[item.Name] = Decode(item.Value, typeof(object), operation, depth);
        }
        return map;
    }

    public object? Pack(object? value, bool owned = true, int depth = 8, bool retain = false, Guid? parent = null) =>
        Pack(value, owned, depth, retain, parent, false, new(ReferenceEqualityComparer.Instance));

    // Event snapshots never allocate handles. Dropping a packet then also drops all its data.
    internal object? Snapshot(object? value, int depth = 4) =>
        Pack(value, false, depth, false, null, true, new(ReferenceEqualityComparer.Instance));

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
            return bytes.Length <= 65536 || snapshot ? Convert.ToBase64String(bytes) : new { handle = objects.Add(bytes), length = bytes.Length, encoding = "base64", readWith = "core_binary_read" };
        if (value is IDictionary dictionary && depth > 0)
        {
            var result = new Dictionary<string, object?>();
            foreach (DictionaryEntry item in dictionary) result[item.Key.ToString()!] = Pack(item.Value, owned, depth - 1, retain, parent, snapshot, parents);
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
                if (property.Name.Contains("Password", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("Passphrase", StringComparison.OrdinalIgnoreCase)) { data[property.Name] = L.Get("Codec_RedactedSecret"); continue; }
                try { data[property.Name] = Pack(property.GetValue(value), childOwned, depth - 1, false, childParent, snapshot, parents); }
                catch (Exception error) { data[property.Name] = new { readError = error.GetBaseException().Message }; }
            }
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                data[field.Name] = field.Name.Contains("Password", StringComparison.OrdinalIgnoreCase) || field.Name.Contains("Passphrase", StringComparison.OrdinalIgnoreCase)
                    ? L.Get("Codec_RedactedSecret") : Pack(field.GetValue(value), childOwned, depth - 1, false, childParent, snapshot, parents);
            return data;
        }
        finally { parents.Remove(value); }
    }

    internal static bool Failed(object? result) => result is ExHyperV.Models.GpuDeploymentSnapshot gpu
        ? gpu.State is ExHyperV.Models.GpuDeploymentState.Failed or ExHyperV.Models.GpuDeploymentState.CleanupRequired || gpu.OutcomeUnknown
        : result?.GetType().GetProperty("Success")?.GetValue(result) is false;
}
