using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using ExHyperV.Server.Localization;
using ExHyperV.Services;

namespace ExHyperV.Server.Api;

internal sealed class ApiCodec(ApiCatalog catalog, ApiObjects objects, ApiPolicy? policy = null)
{
    internal const int MaxDecodeDepth = 24;
    internal const int MaxCollectionItems = 4096;
    internal const int MaxBinaryBytes = 4 * 1024 * 1024;
    internal bool CanRetain => objects.Count < 4096;
    private static readonly JsonSerializerOptions Json = ServerJson.Codec;

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Core constructors and writable members are rooted. TrimmerRoots.xml also retains constructors for the supported framework collections.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Core constructors and writable members are rooted. TrimmerRoots.xml also retains constructors for the supported framework collections.")]
    internal object? Decode(JsonElement input, Type type, HashSet<Guid>? held = null, int depth = 0)
    {
        if (depth > MaxDecodeDepth) throw new ArgumentException(L.Get("Codec_DepthExceeded"));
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
                throw new ArgumentException(L.Get("Codec_InvalidHandle"));
            if (held != null) objects.Acquire(id, held);
            object value = objects.Get(id);
            if (type == typeof(ReadOnlyMemory<byte>) && value is byte[] memory) return new ReadOnlyMemory<byte>(memory);
            if (type == typeof(Memory<byte>) && value is byte[] buffer) return new Memory<byte>(buffer);
            if (!type.IsInstanceOfType(value)) throw new ArgumentException(L.Format("Codec_HandleTypeMismatch", value.GetType().Name, type.Name));
            return value;
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(Type)) return ResolveType(input);
        if (type == typeof(JsonElement)) return input.Clone();
        if (type == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>((byte[])Decode(input, typeof(byte[]), held, depth + 1)!);
        if (type == typeof(Memory<byte>)) return new Memory<byte>((byte[])Decode(input, typeof(byte[]), held, depth + 1)!);
        if (type == typeof(byte[]) && input.ValueKind == JsonValueKind.String)
        {
            string b64 = input.GetString()!;
            if (b64.Length > (MaxBinaryBytes / 3 + 1) * 4) throw new ArgumentException(L.Get("Codec_BinaryTooLarge"));
            byte[] decoded = input.GetBytesFromBase64();
            if (decoded.Length > MaxBinaryBytes) throw new ArgumentException(L.Get("Codec_BinaryTooLarge"));
            return decoded;
        }
        if (type == typeof(object))
        {
            if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("$type", out var actual) && ResolveType(actual) is var concreteType && concreteType != typeof(object))
                return Decode(input, concreteType, held, depth + 1);
            if (input.ValueKind == JsonValueKind.Array && input.GetArrayLength() > MaxCollectionItems)
                throw new ArgumentException(L.Get("Codec_ArrayLimitExceeded"));
            return input.ValueKind switch
            {
                JsonValueKind.String => input.GetString(), JsonValueKind.Number when input.TryGetInt64(out long number) => number,
                JsonValueKind.Number => input.GetDouble(),
                JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Array => input.EnumerateArray().Select(item => Decode(item, typeof(object), held, depth + 1)).ToArray(),
                _ => DecodeObjectMap(input, held, depth + 1)
            };
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
            || type == typeof(TimeSpan) || type == typeof(DateTime) || type == typeof(DateTimeOffset))
            return ServerJson.Deserialize(input, type, Json);
        if (type.IsArray)
        {
            if (input.ValueKind != JsonValueKind.Array) throw new ArgumentException(L.Format("Codec_ArrayRequired", type.Name));
            int count = input.GetArrayLength();
            int maxLen = type == typeof(byte[]) ? MaxBinaryBytes : MaxCollectionItems;
            if (count > maxLen) throw new ArgumentException(L.Get("Codec_ArrayLimitExceeded"));
            var array = Array.CreateInstance(type.GetElementType()!, count);
            int i = 0;
            foreach (var item in input.EnumerateArray()) array.SetValue(Decode(item, type.GetElementType()!, held, depth + 1), i++);
            return array;
        }
        Type? dictionary = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType &&
            item.GetGenericTypeDefinition() is var generic && (generic == typeof(IDictionary<,>) || generic == typeof(IReadOnlyDictionary<,>)));
        if (dictionary != null)
        {
            if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException(L.Format("Codec_ObjectRequired", type.Name));
            var arguments = dictionary.GetGenericArguments();
            Type concrete = type.IsInterface || type.IsAbstract ? typeof(Dictionary<,>).MakeGenericType(arguments) : type;
            var result = (IDictionary)Activator.CreateInstance(concrete)!;
            int count = 0;
            foreach (var property in input.EnumerateObject())
            {
                if (++count > MaxCollectionItems) throw new ArgumentException(L.Get("Codec_DictionaryLimitExceeded"));
                object key = arguments[0] == typeof(string) ? property.Name : arguments[0].IsEnum ? Enum.Parse(arguments[0], property.Name)
                    : arguments[0] == typeof(Guid) ? Guid.Parse(property.Name) : Convert.ChangeType(property.Name, arguments[0]);
                result.Add(key, Decode(property.Value, arguments[1], held, depth + 1));
            }
            return result;
        }
        Type? enumerable = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable != null && input.ValueKind == JsonValueKind.Array)
        {
            if (input.GetArrayLength() > MaxCollectionItems) throw new ArgumentException(L.Get("Codec_CollectionLimitExceeded"));
            Type element = enumerable.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in input.EnumerateArray()) list.Add(Decode(item, element, held, depth + 1));
            if (type.IsInstanceOfType(list)) return list;
            Type concrete = type.IsInterface && type.Name.Contains("Set") ? typeof(HashSet<>).MakeGenericType(element) : type;
            return Activator.CreateInstance(concrete, [list]) ?? throw new ArgumentException(L.Format("Codec_CollectionCreateFailed", type.Name));
        }
        if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException(L.Format("Codec_ObjectOrHandleRequired", type.Name));
        if (input.TryGetProperty("$type", out var declared))
        {
            Type actual = ResolveType(declared);
            if (!type.IsAssignableFrom(actual)) throw new ArgumentException(L.Get("Codec_TypeConflict"));
            type = actual;
        }
        if (type.IsInterface || type.IsAbstract) throw new ArgumentException(L.Format("Codec_AbstractNeedsHandleOrType", type.Name));
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in input.EnumerateObject())
        {
            if (item.Name == "$type") continue;
            if (values.Count >= MaxCollectionItems) throw new ArgumentException(L.Get("Codec_FieldLimitExceeded"));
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
                return Decode(value, parameter.ParameterType == typeof(ReadOnlySpan<byte>) ? typeof(byte[]) : parameter.ParameterType, held, depth + 1);
            }).ToArray();
            instance = ApiExecution.InvokeMember(constructor, null, arguments)!;
        }
        else if (type.IsValueType)
        {
            if (policy != null && !policy.Visible(type)) throw new UnauthorizedAccessException(L.Get("Codec_ModelToolsetDisabled"));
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
                if (!Equals(property.GetValue(instance), Decode(value, property.PropertyType, held, depth + 1)))
                    throw new ArgumentException(L.Format("Codec_ComputedMismatch", type.Name, name));
                continue;
            }
            if (property?.SetMethod?.IsPublic == true)
            {
                if (policy != null)
                {
                    if (ApiValuePolicy.HasIdentity(type)) policy.Demand(property, write: true);
                    else if (!policy.Visible(property)) throw new UnauthorizedAccessException(L.Get("Codec_MemberToolsetDisabled"));
                }
                property.SetValue(instance, Decode(value, property.PropertyType, held, depth + 1));
                continue;
            }
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field != null && !field.IsInitOnly)
            {
                if (policy != null)
                {
                    if (ApiValuePolicy.HasIdentity(type)) policy.Demand(field, write: true);
                    else if (!policy.Visible(field)) throw new UnauthorizedAccessException(L.Get("Codec_MemberToolsetDisabled"));
                }
                field.SetValue(instance, Decode(value, field.FieldType, held, depth + 1));
                continue;
            }
            throw new ArgumentException(L.Format("Codec_NotWritableProperty", type.Name, name));
        }
        return instance;
    }

    private Dictionary<string, object?> DecodeObjectMap(JsonElement input, HashSet<Guid>? held, int depth)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var item in input.EnumerateObject())
        {
            if (map.Count >= MaxCollectionItems) throw new ArgumentException(L.Get("Codec_FieldLimitExceeded"));
            map[item.Name] = Decode(item.Value, typeof(object), held, depth);
        }
        return map;
    }

    private Type ResolveType(JsonElement name) => name.ValueKind == JsonValueKind.String
        ? catalog.ResolveType(name.GetString()!) : throw new ArgumentException(L.Get("Codec_TypeNameMustBeString"));

    internal static string Redacted => L.Get("Codec_RedactedSecret");
    private static readonly SearchValues<string> SecretNames = SearchValues.Create(
        ["Password", "Passphrase", "Secret", "PrivateKey", "ApiKey", "AccessToken", "AuthToken"], StringComparison.OrdinalIgnoreCase);
    internal static bool IsSecretMemberName(string name) => name.AsSpan().ContainsAny(SecretNames);

    public object? Pack(object? value, bool owned = true, int depth = 8, bool retain = false, Guid? parent = null) =>
        Pack(value, owned, depth, retain, parent, false, new(ReferenceEqualityComparer.Instance));

    internal object PackBinary(byte[] bytes, bool owned, Guid? parent, bool retain = false,
        ApiObjects.BinaryReservation? reservation = null, CancellationToken token = default)
    {
        if (!retain && bytes.Length <= 65536) return Convert.ToBase64String(bytes);
        Guid handle = reservation?.Commit(bytes, owned, parent, token) ?? objects.Add(bytes, owned, parent);
        return new Dictionary<string, object?> { ["$handle"] = handle, ["length"] = bytes.Length, ["href"] = $"/api/v1/binaries/{handle}" };
    }

    internal bool TryTransferPacket(object?[] packet, out object?[] arguments, FrameScope? scope = null)
    {
        arguments = packet;
        var frames = packet.OfType<ConsoleFrame>().ToArray();
        if (frames.Length == 0) return true;
        // Collect metadata while the queue still owns every lease. After registration a client can release its ID.
        var metadata = frames.Select(frame => (Dictionary<string, object?>)Snapshot(frame)!).ToArray();
        if (!objects.TryAddFrames(frames, out var ids, scope)) return false;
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
            return snapshot ? Convert.ToBase64String(bytes) : PackBinary(bytes, owned, parent, retain);
        if (retain && !snapshot && value is IEnumerable)
        {
            Guid handle = objects.Add(value, owned, parent);
            return new Dictionary<string, object?> { ["$handle"] = handle, ["$type"] = ApiCatalog.TypeName(type),
                ["value"] = Pack(value, owned, depth, false, handle, false, parents) };
        }
        if (value is IDictionary dictionary && depth > 0)
        {
            var result = new Dictionary<string, object?>();
            foreach (DictionaryEntry item in dictionary)
            {
                string key = item.Key.ToString()!;
                result[key] = IsSecretMemberName(key) ? Redacted : Pack(item.Value, owned, depth - 1, retain, parent, snapshot, parents);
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
                if (IsSecretMemberName(property.Name)) { data[property.Name] = Redacted; continue; }
                try { data[property.Name] = Pack(property.GetValue(value), childOwned, depth - 1, false, childParent, snapshot, parents); }
                catch (Exception error) { data[property.Name] = new { readError = DisplayText.Clean(error.GetBaseException().Message) }; }
            }
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                data[field.Name] = IsSecretMemberName(field.Name)
                    ? Redacted : Pack(field.GetValue(value), childOwned, depth - 1, false, childParent, snapshot, parents);
            return data;
        }
        finally { parents.Remove(value); }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Success belongs to a preserved Core response model.")]
    internal static bool Failed(object? result) => result is ExHyperV.Models.GpuDeploymentSnapshot gpu
        ? gpu.State is ExHyperV.Models.GpuDeploymentState.Failed or ExHyperV.Models.GpuDeploymentState.CleanupRequired || gpu.OutcomeUnknown
        : result?.GetType().GetProperty("Success")?.GetValue(result) is false;
}
