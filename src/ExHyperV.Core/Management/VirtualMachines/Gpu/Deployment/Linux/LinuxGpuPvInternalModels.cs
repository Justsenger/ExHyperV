using System.Text.Json.Serialization;

namespace ExHyperV.Services;

internal sealed class LinuxBundleManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("probeSha256")]
    public string ProbeSha256 { get; set; } = string.Empty;

    [JsonPropertyName("modulesArchive")]
    public string? ModulesArchive { get; set; }

    [JsonPropertyName("modulesSha256")]
    public string? ModulesSha256 { get; set; }

    [JsonPropertyName("libraries")]
    public Dictionary<string, string> Libraries { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("kernels")]
    public List<LinuxBundleKernelEntry> Kernels { get; set; } = new();
}

internal sealed class LinuxBundleKernelEntry
{
    [JsonPropertyName("release")]
    public string Release { get; set; } = string.Empty;

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("vermagic")]
    public string Vermagic { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("srcversion")]
    public string? SrcVersion { get; set; }

    [JsonPropertyName("targets")]
    public List<string>? Targets { get; set; }
}

internal sealed class LinuxIsoDeviceManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = string.Empty;

    [JsonPropertyName("adapters")]
    public List<LinuxIsoAdapterEntry> Adapters { get; set; } = new();

    [JsonPropertyName("links")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Links { get; set; }

    [JsonPropertyName("executables")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Executables { get; set; }
}

internal sealed class LinuxIsoAdapterEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("device")]
    public string Device { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("package")]
    public string Package { get; set; } = string.Empty;
}

internal sealed class LinuxBundleException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);
