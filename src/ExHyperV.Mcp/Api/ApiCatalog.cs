using System.Buffers;
using System.Text.Json.Serialization.Metadata;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Text.Json;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Api;

// The running Core assembly is authoritative. XML and the existing API guide supply Chinese text.
public sealed class ApiCatalog
{
    public static readonly Assembly Core = typeof(VmQueryService).Assembly;
    internal const BindingFlags PublicMembers = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    // Hosted services are created before the stdio handshake. Load Core metadata only
    // on first use and share one immutable snapshot across concurrent requests.
    private readonly Lazy<Index> index;
    private readonly Lazy<string> guide;
    private readonly Lazy<string> fingerprint;
    private readonly Lazy<bool> reviewed;

    public ApiCatalog() : this(new Lazy<string>(() => ReadResource("Core.API.md")),
        new Lazy<Index>(() =>
        {
            using var stream = OpenResource("Core.API.json");
            using var metadata = JsonDocument.Parse(stream);
            return new Index(metadata.RootElement);
        })) { }

    internal ApiCatalog(string guide, string metadata) : this(new Lazy<string>(() => guide),
        new Lazy<Index>(() =>
        {
            using var model = JsonDocument.Parse(metadata);
            return new Index(model.RootElement);
        })) { }

    private ApiCatalog(Lazy<string> guide, Lazy<Index> index)
    {
        this.guide = guide;
        this.index = index;
        fingerprint = new(ComputeFingerprint);
        reviewed = new(CheckContract);
    }

    internal bool IsIndexLoaded => index.IsValueCreated;
    internal bool AreCommentsLoaded => index.IsValueCreated && index.Value.comments.IsValueCreated;
    internal bool IsGuideLoaded => guide.IsValueCreated;
    public IReadOnlyDictionary<string, Type> Types => index.Value.Types;
    public IReadOnlyDictionary<string, MemberInfo> Members => index.Value.Members;
    public string Guide => guide.Value;
    public string? ReferenceFingerprint => index.Value.ReferenceFingerprint;
    public string ContractFingerprint => fingerprint.Value;
    public bool ContractReviewed => reviewed.Value;

    private bool CheckContract()
    {
        using var source = typeof(ApiCatalog).Assembly.GetManifestResourceStream("Core.Contracts.sha256");
        if (source == null) return false;
        using var reader = new StreamReader(source);
        return reader.ReadToEnd().Trim() == ContractFingerprint;
    }

    // The reviewed contract is sorted JSON records separated by a single LF.
    // Serialize the existing description once, excluding only its two prose fields.
    private static readonly JsonSerializerOptions ContractJson = new()
    {
        TypeInfoResolver = McpJson.ModelResolver.WithAddedModifier(info =>
        {
            if (!info.Properties.Any(p => p.Name == "apiId")) return;
            foreach (var property in info.Properties)
                if (property.Name is "description" or "category") property.ShouldSerialize = static (_, _) => false;
        })
    };

    private string ComputeFingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        bool first = true;
        foreach (var (id, member) in Members.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!first) hash.AppendData("\n"u8);
            first = false;
            var row = new
            {
                id,
                metadata = Describe(member, detail: false, contract: true),
                parameters = member is MethodBase method ? method.GetParameters().Select(parameter => new
                {
                    parameter.Name, type = TypeName(parameter.ParameterType), parameter.IsOut, parameter.HasDefaultValue,
                    defaultValue = parameter.HasDefaultValue ? Convert.ToString(parameter.DefaultValue, System.Globalization.CultureInfo.InvariantCulture) : null
                }).ToArray() : null
            };
            JsonSerializer.Serialize(writer, row, ContractJson.GetTypeInfo(row.GetType()));
            writer.Flush();
            hash.AppendData(buffer.WrittenSpan);
            buffer.Clear();
            writer.Reset(buffer);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private sealed class Index
    {
        internal IReadOnlyDictionary<string, Type> Types { get; }
        internal IReadOnlyDictionary<string, MemberInfo> Members { get; }
        internal readonly Lazy<Dictionary<string, XElement>> comments = new(LoadComments);
        internal readonly Dictionary<MemberInfo, string> ids = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<string, string> categories = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> groups = new(StringComparer.Ordinal);
        internal readonly HashSet<string> readOnlyMembers = new(StringComparer.Ordinal);
        internal string? ReferenceFingerprint { get; }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only the fully rooted Core assembly is enumerated.")]
        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Every Core member is rooted and checked against the untrimmed catalog.")]
        internal Index(JsonElement root)
        {
            if (root.GetProperty("schemaVersion").GetInt32() != 1)
                throw new InvalidDataException("Unsupported Core API metadata version.");
            ReferenceFingerprint = root.GetProperty("source").GetProperty("contentSha256").GetString();
            foreach (var type in root.GetProperty("types").EnumerateArray())
            {
                string id = type.GetProperty("uid").GetString()!;
                categories[id] = type.GetProperty("area").GetString()!;
                groups[id] = type.GetProperty("toolGroup").GetString()!;
                foreach (var member in type.GetProperty("members").EnumerateArray())
                {
                    string memberId = member.GetProperty("uid").GetString()!;
                    categories[memberId] = string.Join(" / ", member.GetProperty("navigationPath").EnumerateArray().Select(part => part.GetString()));
                    groups[memberId] = member.GetProperty("toolGroup").GetString()!;
                    if (member.GetProperty("readOnly").GetBoolean()) readOnlyMembers.Add(memberId);
                }
            }
            Types = Core.GetExportedTypes().Where(type => type.Namespace?.StartsWith("ExHyperV.", StringComparison.Ordinal) == true && type.Namespace != "ExHyperV.Properties")
                .OrderBy(type => type.FullName, StringComparer.Ordinal).ToDictionary(type => TypeName(type));
            var members = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
            foreach (var type in Types.Values)
            {
                members[Id(type)] = type;
                foreach (var member in type.GetMembers(PublicMembers | BindingFlags.DeclaredOnly))
                    if (member is ConstructorInfo or PropertyInfo or EventInfo
                        || member is FieldInfo field && !field.IsSpecialName
                        || member is MethodInfo method && (!method.IsSpecialName || method.Name.StartsWith("op_")))
                        members[Id(member)] = member;
            }
            Members = members;
            foreach (var (id, member) in members) ids.Add(member, id);
        }
    }

    private static Stream OpenResource(string name)
    {
        var assembly = typeof(ApiCatalog).Assembly;
        if (assembly.GetManifestResourceStream(name + ".br") is { } packed)
            return new BrotliStream(packed, CompressionMode.Decompress);
        return assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"Missing API resource: {name}");
    }

    internal static string ReadResource(string name)
    {
        using var stream = OpenResource(name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static Dictionary<string, XElement> LoadComments()
    {
        XDocument? document = null;
        var assembly = typeof(ApiCatalog).Assembly;
        if (assembly.GetManifestResourceStream("Core.XML.br") is { } packed)
        {
            using (packed)
            using (var decompressed = new BrotliStream(packed, CompressionMode.Decompress))
                document = XDocument.Load(decompressed);
        }
        else if (assembly.GetManifestResourceStream("Core.XML") is { } plain)
        {
            using (plain)
                document = XDocument.Load(plain);
        }
        else
        {
#pragma warning disable IL3000
            string? xml = !string.IsNullOrEmpty(Core.Location) ? Path.ChangeExtension(Core.Location, ".xml") : null;
#pragma warning restore IL3000
            if (string.IsNullOrEmpty(xml) || !File.Exists(xml))
                xml = Path.Combine(AppContext.BaseDirectory, "ExHyperV.Core.xml");
            if (File.Exists(xml))
                document = XDocument.Load(xml);
        }
        return document?.Descendants("member")
            .ToDictionary(node => (string)node.Attribute("name")!, node => node) ?? [];
    }

    public MemberInfo Find(string id) => Members.TryGetValue(id, out var member) ? member
        : throw new ArgumentException(L.Get("Api_NotFound"));

    internal string MemberId(MemberInfo member) => index.Value.ids.TryGetValue(member, out var id) ? id : Id(member);

    public string Category(MemberInfo member) => index.Value.categories.GetValueOrDefault(MemberId(member))
        ?? index.Value.categories.GetValueOrDefault(MemberId(member as Type ?? member.DeclaringType!), "Core");

    public string Group(MemberInfo member) => index.Value.groups.GetValueOrDefault(MemberId(member))
        ?? index.Value.groups.GetValueOrDefault(MemberId(member as Type ?? member.DeclaringType!), "core");

    public bool IsClassified(MemberInfo member) => index.Value.groups.ContainsKey(MemberId(member))
        || index.Value.groups.ContainsKey(MemberId(member as Type ?? member.DeclaringType!));

    public bool IsReadOnly(MemberInfo member) => index.Value.readOnlyMembers.Contains(MemberId(member)) && !ApiValuePolicy.IsHelper(member);

    private const int MaxTypeNameLength = 1024;
    private const int MaxTypeDepth = 16;

    public Type ResolveType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length > MaxTypeNameLength)
            throw new ArgumentException(L.Get("Codec_TypeNameTooLong"));
        return ResolveType(name, 0);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "Definitions and arguments come from rooted Core types or the explicit framework list below.")]
    private Type ResolveType(string name, int depth)
    {
        if (depth > MaxTypeDepth)
            throw new ArgumentException(L.Format("Codec_MaxDepthExceeded", MaxTypeDepth));
        if (Types.TryGetValue(name, out var type)) return type;
        if (name.EndsWith("[]", StringComparison.Ordinal)) return ResolveType(name[..^2], depth + 1).MakeArrayType();
        int bracket = name.IndexOf('[');
        if (bracket > 0 && name.EndsWith(']'))
        {
            Type definition = ResolveType(name[..bracket], depth + 1);
            var arguments = new List<string>();
            int nesting = 0, start = bracket + 1;
            for (int i = start; i < name.Length - 1; i++)
            {
                if (name[i] == '[') nesting++;
                else if (name[i] == ']') { if (--nesting < 0) throw new ArgumentException(L.Format("Api_InvalidTypeName", name)); }
                else if (name[i] == ',' && nesting == 0) { arguments.Add(name[start..i].Trim()); start = i + 1; }
            }
            if (nesting != 0) throw new ArgumentException(L.Format("Api_InvalidTypeName", name));
            arguments.Add(name[start..^1].Trim());
            return definition.MakeGenericType(arguments.Select(argument => ResolveType(argument, depth + 1)).ToArray());
        }
        return name switch
        {
            "string" or "System.String" => typeof(string), "bool" or "System.Boolean" => typeof(bool),
            "byte" or "System.Byte" => typeof(byte), "int" or "System.Int32" => typeof(int),
            "uint" or "System.UInt32" => typeof(uint), "long" or "System.Int64" => typeof(long),
            "ulong" or "System.UInt64" => typeof(ulong), "short" or "System.Int16" => typeof(short),
            "ushort" or "System.UInt16" => typeof(ushort), "float" or "System.Single" => typeof(float),
            "double" or "System.Double" => typeof(double), "decimal" or "System.Decimal" => typeof(decimal),
            "object" or "System.Object" => typeof(object), "Guid" or "System.Guid" => typeof(Guid),
            "TimeSpan" or "System.TimeSpan" => typeof(TimeSpan), "DateTime" or "System.DateTime" => typeof(DateTime),
            "DateTimeOffset" or "System.DateTimeOffset" => typeof(DateTimeOffset),
            "System.Collections.Generic.List`1" => typeof(List<>), "System.Collections.Generic.IReadOnlyList`1" => typeof(IReadOnlyList<>),
            "System.Collections.Generic.IEnumerable`1" => typeof(IEnumerable<>), "System.Collections.Generic.HashSet`1" => typeof(HashSet<>),
            "System.Collections.Generic.Dictionary`2" => typeof(Dictionary<,>), "System.Nullable`1" => typeof(Nullable<>),
            _ => throw new ArgumentException(L.Format("Api_InvalidTypeName", name))
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "The declaring generic definition and its constructors belong to the rooted Core catalog.")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Only cataloged Core methods are closed. ResolveType limits arguments to the preserved contract types.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Members of closed Core types come from the preserved generic definition.")]
    public MemberInfo Close(MemberInfo member, string[]? typeArguments, string[]? methodArguments, object? target)
    {
        var declaring = member.DeclaringType;
        if (declaring?.IsGenericTypeDefinition == true)
        {
            Type? closed = target?.GetType();
            if (closed?.IsGenericType == true && closed.GetGenericTypeDefinition() == declaring) { }
            else closed = declaring.MakeGenericType((typeArguments ?? []).Select(name => ResolveType(name)).ToArray());
            member = closed.GetMembers(PublicMembers).Single(item => item.MetadataToken == member.MetadataToken && item.Module == member.Module);
        }
        if (member is MethodInfo { IsGenericMethodDefinition: true } method)
            return method.MakeGenericMethod((methodArguments ?? []).Select(name => ResolveType(name)).ToArray());
        return member;
    }

    internal string SearchText(MemberInfo member) =>
        Category(member) + " " + Group(member) + " " + Text(index.Value.comments.Value.GetValueOrDefault(MemberId(member))?.Element("summary"));

    public object Describe(MemberInfo member, bool detail = true) => Describe(member, detail, contract: false);

    private object Describe(MemberInfo member, bool detail, bool contract)
    {
        string id = MemberId(member);
        var doc = contract ? null : index.Value.comments.Value.GetValueOrDefault(id);
        var modification = doc?.Element("fielddoc")?.Element("modification");
        var declaring = member as Type ?? member.DeclaringType!;
        var parameters = member switch { MethodBase method => method.GetParameters(), PropertyInfo property => property.GetIndexParameters(), _ => [] };
        return new
        {
            apiId = id, name = member.Name, type = TypeName(declaring), kind = member.MemberType.ToString(),
            category = contract ? null : Category(member), group = Group(member), readOnly = IsReadOnly(member), auxiliary = ApiValuePolicy.IsHelper(member),
            description = contract ? null : Text(doc?.Element("summary")) is { Length: > 0 } summary ? summary : L.Format(member is ConstructorInfo ? "Api_PublicCtorFallback" : member is MethodInfo ? "Api_PublicMethodFallback" : "Api_PublicMemberFallback", declaring.Name, member.Name),
            details = detail ? Text(doc?.Element("remarks")) : null,
            returns = detail ? Text(doc?.Element("returns")) : null,
            fieldDetails = detail ? doc?.Element("fielddoc")?.Elements().ToDictionary(element => element.Name.LocalName, Text) : null,
            fieldModification = detail && modification != null ? new
            {
                kind = (string?)modification.Attribute("kind"), input = (string?)modification.Attribute("input"),
                submission = (string?)modification.Attribute("submission"), description = Text(modification)
            } : null,
            exceptions = detail ? doc?.Elements("exception").Select(element => new
                { type = (string?)element.Attribute("cref"), description = Text(element) }).ToArray() : null,
            returnType = member switch { MethodInfo method => TypeName(method.ReturnType), PropertyInfo property => TypeName(property.PropertyType), FieldInfo field => TypeName(field.FieldType), _ => null },
            isStatic = member switch { MethodBase method => method.IsStatic, PropertyInfo property => property.GetMethod?.IsStatic ?? property.SetMethod?.IsStatic, FieldInfo field => field.IsStatic, EventInfo evt => evt.AddMethod?.IsStatic, _ => null },
            canRead = member is PropertyInfo p ? p.GetMethod?.IsPublic == true : member is FieldInfo,
            canWrite = member is PropertyInfo p2 ? Writable(p2) : member is FieldInfo { IsInitOnly: false, IsLiteral: false },
            inputSchema = detail ? ApiSchema.Arguments(member, parameter => Text(doc?.Elements("param").FirstOrDefault(node => (string?)node.Attribute("name") == parameter.Name))) : null,
            valueSchema = detail ? ApiSchema.Type(member switch { MethodInfo method => method.ReturnType, PropertyInfo property => property.PropertyType, FieldInfo field => field.FieldType, ConstructorInfo ctor => ctor.DeclaringType!, Type model => model, _ => typeof(object) }, input: false) : null,
            initializable = member is PropertyInfo initial && initial.SetMethod?.IsPublic == true,
            parameters = detail ? parameters.Select(parameter => new
            {
                name = parameter.Name, type = TypeName(parameter.ParameterType), parameter.IsOut,
                byReference = parameter.ParameterType.IsByRef, optional = parameter.HasDefaultValue,
                defaultValue = parameter.HasDefaultValue ? parameter.DefaultValue?.ToString() : null,
                suppliedByMcp = parameter.ParameterType == typeof(CancellationToken) || IsCallback(parameter.ParameterType),
                description = Text(doc?.Elements("param").FirstOrDefault(node => (string?)node.Attribute("name") == parameter.Name))
            }).ToArray() : null,
            genericTypeParameters = declaring.IsGenericTypeDefinition ? declaring.GetGenericArguments().Select(type => type.Name).ToArray() : [],
            genericMethodParameters = member is MethodInfo { IsGenericMethodDefinition: true } generic ? generic.GetGenericArguments().Select(type => type.Name).ToArray() : [],
            enumValues = member is Type { IsEnum: true } enumeration ? Enum.GetValues(enumeration).Cast<object>().Select(value => new { name = value.ToString(), value = Convert.ChangeType(value, Enum.GetUnderlyingType(enumeration)) }).ToArray() : null
        };
    }

    public static bool IsCallback(Type type) => typeof(Delegate).IsAssignableFrom(type)
        || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IProgress<>);

    public static bool Writable(PropertyInfo property) => property.SetMethod?.IsPublic == true
        && !property.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit));

    public object Coverage() => new
    {
        coreVersion = Core.GetName().Version?.ToString(), coreModuleId = Core.ManifestModule.ModuleVersionId,
        referenceFingerprint = ReferenceFingerprint,
        contractFingerprint = ContractFingerprint, contractReviewed = ContractReviewed,
        types = Types.Count, members = Members.Count,
        unclassifiedTypes = Types.Values.Where(type => !index.Value.categories.ContainsKey(Id(type))).Select(Id).ToArray(),
        byKind = Members.Values.GroupBy(member => member is Type ? "Type" : member.MemberType.ToString()).ToDictionary(group => group.Key, group => group.Count()),
        transportGaps = Members.Values.Where(member => member switch
        {
            MethodBase callable => callable.GetParameters().Any(parameter => parameter.ParameterType.IsPointer
                || parameter.ParameterType.IsByRefLike && !ApiExecution.SupportsSpanCall(callable)),
            PropertyInfo property => property.PropertyType.IsByRefLike
                && !(property.DeclaringType == typeof(ConsoleFrame) && property.Name == "Pixels")
                && !(property.DeclaringType == typeof(ConsoleAudioPacket) && property.Name == "Samples"),
            _ => false
        }).Select(Id).ToArray()
    };

    public static string TypeName(Type type)
    {
        if (type.IsByRef) return TypeName(type.GetElementType()!) + "&";
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (type.IsGenericParameter) return type.Name;
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
            return (type.GetGenericTypeDefinition().FullName ?? type.Name).Replace('+', '.') + "[" + string.Join(",", type.GetGenericArguments().Select(TypeName)) + "]";
        return (type.FullName ?? type.Name).Replace('+', '.');
    }

    public static string Id(MemberInfo member)
    {
        if (member is Type type) return "T:" + (type.FullName ?? type.Name).Replace('+', '.');
        string prefix = member switch { MethodBase => "M:", PropertyInfo => "P:", FieldInfo => "F:", EventInfo => "E:", _ => throw new ArgumentException(L.Get("Api_InvalidMemberKind")) };
        string name = member is ConstructorInfo ? "#ctor" : member.Name.Replace('.', '#');
        if (member is MethodInfo { IsGenericMethodDefinition: true } method) name += "``" + method.GetGenericArguments().Length;
        string owner = (member.DeclaringType!.FullName ?? member.DeclaringType.Name).Replace('+', '.');
        var parameters = member switch { MethodBase callable => callable.GetParameters(), PropertyInfo property => property.GetIndexParameters(), _ => [] };
        string args = parameters.Length == 0 ? "" : "(" + string.Join(",", parameters.Select(parameter => XmlType(parameter.ParameterType))) + ")";
        string result = member is MethodInfo conversion && name is "op_Implicit" or "op_Explicit" ? "~" + XmlType(conversion.ReturnType) : "";
        return prefix + owner + "." + name + args + result;
    }

    private static string XmlType(Type type)
    {
        if (type.IsByRef) return XmlType(type.GetElementType()!) + "@";
        if (type.IsArray) return XmlType(type.GetElementType()!) + (type.GetArrayRank() == 1 ? "[]" : "[" + string.Join(",", Enumerable.Repeat("0:", type.GetArrayRank())) + "]");
        if (type.IsGenericParameter) return (type.DeclaringMethod == null ? "`" : "``") + type.GenericParameterPosition;
        if (type.IsGenericType) return Regex.Replace((type.GetGenericTypeDefinition().FullName ?? type.Name).Replace('+', '.'), @"`\d+", "") + "{" + string.Join(",", type.GetGenericArguments().Select(XmlType)) + "}";
        return (type.FullName ?? type.Name).Replace('+', '.');
    }

    private static string Text(XElement? element) => element == null ? "" : Regex.Replace(NodeText(element), @"\s+", " ").Trim();

    private static string NodeText(XNode node)
    {
        if (node is XText text) return text.Value;
        if (node is not XElement element) return "";
        string content = string.Concat(element.Nodes().Select(NodeText));
        if (element.Name.LocalName is "see" or "seealso")
        {
            string? target = (string?)element.Attribute("cref") ?? (string?)element.Attribute("href");
            if (string.IsNullOrWhiteSpace(content)) return target ?? "";
            return target == null || content == target ? content : $"{content} ({target})";
        }
        if (element.Name.LocalName is "paramref" or "typeparamref") return (string?)element.Attribute("name") ?? content;
        return element.Name.LocalName is "para" or "p" or "code" or "item" ? $" {content} " : content;
    }
}
