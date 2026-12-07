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
        if (!response.Success)
        {
            var presented = CoreErrorPresenter.Present(response);
            response = response.WithError(presented.Summary);
            return ResultWithDetail(response, presented.Detail, failed: true);
        }
        return Result(response, failed: false);
    }

    public static CallToolResult From<T>(ApiResponse<T> response)
    {
        if (!response.Success)
        {
            var presented = CoreErrorPresenter.Present(response);
            response = response.WithError(presented.Summary);
            return ResultWithDetail(response, presented.Detail, failed: true);
        }
        return Result(response, failed: false);
    }

    internal static object? PrepareCoreValue(object? original, out PresentedError? presented)
    {
        presented = null;
        if (original == null || !ApiCodec.Failed(original))
            return original;

        if (original is ApiResponse response)
        {
            presented = CoreErrorPresenter.Present(response);
            return response.WithError(presented.Summary);
        }

        var type = original.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ApiResponse<>))
        {
            string error = type.GetProperty(nameof(ApiResponse.Error))?.GetValue(original) as string ?? string.Empty;
            var errorKind = type.GetProperty(nameof(ApiResponse.ErrorKind))?.GetValue(original) is ApiErrorKind k ? k : ApiErrorKind.OperationFailed;
            var diagCode = type.GetProperty(nameof(ApiResponse.DiagnosticCode))?.GetValue(original) is CoreErrorCode d ? d : CoreErrorCode.None;
            var diagArgs = type.GetProperty(nameof(ApiResponse.DiagnosticArgs))?.GetValue(original) as IReadOnlyList<string> ?? Array.Empty<string>();
            var exception = type.GetProperty(nameof(ApiResponse.Exception))?.GetValue(original) as Exception;
            var source = type.GetProperty(nameof(ApiResponse.ErrorSource))?.GetValue(original) is ApiErrorSource s ? s : ApiErrorSource.None;
            presented = CoreErrorPresenter.PresentDiagnostic(diagCode, diagArgs, exception, error, errorKind, source: source);
            var withError = type.GetMethod("WithError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (withError != null)
                return withError.Invoke(original, [presented.Summary]);
        }

        return original;
    }

    private static CallToolResult ResultWithDetail(object value, string detail, bool failed)
    {
        JsonElement serialized = JsonSerializer.SerializeToElement(value, value.GetType(), Json);
        if (serialized.ValueKind != JsonValueKind.Object)
            return Result(value, failed);

        var obj = System.Text.Json.Nodes.JsonObject.Create(serialized);
        if (obj != null && !string.IsNullOrWhiteSpace(detail))
            obj["errorDetail"] = detail;

        JsonElement data = obj != null
            ? JsonSerializer.SerializeToElement(obj, Json)
            : serialized;
        return new()
        {
            IsError = failed,
            StructuredContent = data,
            Content = [new TextContentBlock { Text = data.GetRawText() }]
        };
    }

    public static CallToolResult Error(string message, ApiErrorKind kind = ApiErrorKind.InvalidArgument) =>
        From(ApiResponse.Fail(message, kind: kind));

    internal static CallToolResult Normalize(CallToolResult result)
    {
        var data = result.StructuredContent;
        string? Field(string name) => data is { } element ? FailureField(element, name) : null;
        bool success = result.IsError != true;
        string? rawMessage = Field("error");
        string? rawDetail = Field("errorDetail");
        string? rawKind = Field("errorKind");
        string? rawDiagnostic = Field("diagnosticCode");
        string message = string.IsNullOrWhiteSpace(rawMessage)
            ? CoreErrorPresenter.CleanDisplayText(L.Get("Reply_DefaultFailure"))
            : CoreErrorPresenter.CleanDisplayText(rawMessage);
        string? detail = string.IsNullOrWhiteSpace(rawDetail) ? message : rawDetail;
        var normalized = Result(new
        {
            success,
            data,
            error = success ? null : new
            {
                kind = string.IsNullOrWhiteSpace(rawKind) ? "OperationFailed" : rawKind,
                message,
                detail,
                diagnosticCode = string.IsNullOrWhiteSpace(rawDiagnostic) ? nameof(CoreErrorCode.None) : rawDiagnostic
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

    private static CallToolResult Failure(Exception error, ApiErrorKind kind)
    {
        var response = ApiResponse.Fail(error.Message, exception: error, kind: kind);
        if (kind == ApiErrorKind.InvalidState
            && error.GetType() == typeof(InvalidOperationException)
            && error.InnerException == null
            && !string.IsNullOrWhiteSpace(error.Message)
            && !error.Message.Contains("%%", StringComparison.Ordinal))
        {
            string cleaned = CoreErrorPresenter.CleanDisplayText(error.Message);
            return ResultWithDetail(response.WithError(cleaned), cleaned, failed: true);
        }
        return From(response);
    }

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
