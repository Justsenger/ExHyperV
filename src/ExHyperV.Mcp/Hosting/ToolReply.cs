using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Localization;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Hosting;

internal static class ToolReply
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(), new ExceptionConverter() }
    };

    public static CallToolResult Result(object value, bool failed = false)
    {
        JsonElement data = JsonSerializer.SerializeToElement(value, value.GetType(), Json);
        return new()
        {
            IsError = failed,
            StructuredContent = data,
            Content = [new TextContentBlock { Text = data.GetRawText() }]
        };
    }

    public static CallToolResult ResultWithImage(object value, byte[] imageBytes, string mimeType, bool failed = false)
    {
        var result = Result(value, failed);
        result.Content.Add(ImageContentBlock.FromBytes(imageBytes, mimeType));
        return result;
    }

    public static CallToolResult ResultWithAudio(object value, byte[] audioBytes, string mimeType, bool failed = false)
    {
        var result = Result(value, failed);
        result.Content.Add(AudioContentBlock.FromBytes(audioBytes, mimeType));
        return result;
    }

    public static CallToolResult From(ApiResponse response)
    {
        if (!response.Success && string.IsNullOrWhiteSpace(response.Error) && response.DiagnosticCode != CoreErrorCode.None)
            response = response.WithError(CoreErrorMessageResolver.ResolveError(response));
        return Result(response, !response.Success);
    }

    public static CallToolResult From<T>(ApiResponse<T> response)
    {
        if (!response.Success && string.IsNullOrWhiteSpace(response.Error) && response.DiagnosticCode != CoreErrorCode.None)
            response = response.WithError(CoreErrorMessageResolver.ResolveError(response));
        return Result(response, !response.Success);
    }

    public static CallToolResult Error(string message, ApiErrorKind kind = ApiErrorKind.InvalidArgument) =>
        From(ApiResponse.Fail(message, kind: kind));

    internal static CallToolResult Normalize(CallToolResult result)
    {
        var data = result.StructuredContent;
        string? Field(string name) => data is { } element ? FailureField(element, name) : null;
        bool success = result.IsError != true;
        var normalized = Result(new
        {
            success,
            data,
            error = success ? null : new
            {
                kind = Field("errorKind") ?? "OperationFailed",
                message = Field("error") ?? L.Get("Reply_DefaultFailure")
            }
        }, !success);
        normalized.Content = normalized.Content.Concat(result.Content.Where(block => block is not TextContentBlock)).ToList();
        return normalized;
    }

    internal static string? FailureField(JsonElement data, string name, int depth = 0)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("result", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("response", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("data", StringComparison.OrdinalIgnoreCase))
            {
                if (FailureField(property.Value, name, depth + 1) is { } found) return found;
            }
        }
        return null;
    }

    public static async Task<CallToolResult> Run(Func<Task<CallToolResult>> operation)
    {
        try { return await operation(); }
        catch (OperationCanceledException) { throw; }
        catch (CoreOperationException error) { return From(error.Result); }
        catch (ArgumentException error) { return Failure(error, ApiErrorKind.InvalidArgument); }
        catch (NotSupportedException error) { return Failure(error, ApiErrorKind.Unsupported); }
        catch (InvalidOperationException error) { return Failure(error, ApiErrorKind.InvalidState); }
        catch (UnauthorizedAccessException error) { return Failure(error, ApiErrorKind.AccessDenied); }
        catch (Exception error) { return Failure(error, ApiErrorKind.OperationFailed); }
    }

    private static CallToolResult Failure(Exception error, ApiErrorKind kind) =>
        From(ApiResponse.Fail(error.Message, exception: error, kind: kind));

    public static void RequireAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException(L.Get("Reply_RequireAdmin"));
    }

    public static Task<CallToolResult> Management(Func<Task<CallToolResult>> operation) => Run(async () =>
    {
        RequireAdministrator();
        return await operation();
    });

    public static Guid VmId(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        RequireAdministrator();
        return id;
    }

    private sealed class ExceptionConverter : JsonConverter<Exception>
    {
        public override Exception Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, Exception value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, ApiExceptionDetails.Capture(value), options);
    }
}
