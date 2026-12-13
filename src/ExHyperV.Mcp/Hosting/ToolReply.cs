using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Hosting;

internal static class ToolReply
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = McpJson.ModelResolver,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(), new ExceptionConverter() }
    };

    public static CallToolResult Result(object? value, bool failed = false)
    {
        JsonElement data = McpJson.Element(value, Json);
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
            return FailurePayload(presented, response.ErrorKind, response.DiagnosticCode, response.Exception,
                response.Steps, response.RequiresRestart, response.RestartReasons,
                response.Code, response.ErrorSource, response.DiagnosticArgs);
        }
        if (response.Steps.Count == 0 && !response.RequiresRestart && response.RestartReasons.Count == 0)
            return Result(null, failed: false);
        return Result(new { response.RequiresRestart, response.RestartReasons, response.Steps }, failed: false);
    }

    public static CallToolResult From<T>(ApiResponse<T> response)
    {
        if (!response.Success)
        {
            var presented = CoreErrorPresenter.Present(response);
            return FailurePayload(presented, response.ErrorKind, response.DiagnosticCode, response.Exception,
                code: response.Code, errorSource: response.ErrorSource, diagnosticArgs: response.DiagnosticArgs);
        }
        return Result(response.Data, failed: false);
    }

    public static CallToolResult FromDeletion(VmDeletionResult result) =>
        Result(result, !result.Success);

    public static CallToolResult From(VmDeletionResult result) =>
        Result(result, !result.Success);

    public static CallToolResult From(VmCreationResult result) =>
        Result(result, !result.Success);

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The generic definition is checked to be the fully preserved Core ApiResponse<T>.")]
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
            var withError = typeof(ApiResponse<>).GetMethod("WithError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (withError != null)
                return type.GetMemberWithSameMetadataDefinitionAs(withError) is MethodInfo closed ? closed.Invoke(original, [presented.Summary]) : original;
        }

        return original;
    }

    private static CallToolResult FailurePayload(
        PresentedError presented,
        ApiErrorKind errorKind,
        CoreErrorCode diagnosticCode,
        Exception? exception,
        IReadOnlyList<OperationStepResult>? steps = null,
        bool requiresRestart = false,
        IReadOnlyList<RestartReason>? restartReasons = null,
        int code = 0,
        ApiErrorSource errorSource = ApiErrorSource.None,
        IReadOnlyList<string>? diagnosticArgs = null)
    {
        string resolvedKind = errorKind is ApiErrorKind.None or ApiErrorKind.Unspecified
            && !string.IsNullOrWhiteSpace(presented.ErrorKind)
            ? presented.ErrorKind
            : errorKind.ToString();
        CoreErrorCode resolvedDiagnostic = diagnosticCode == CoreErrorCode.None
            ? presented.DiagnosticCode
            : diagnosticCode;

        var obj = new JsonObject
        {
            ["error"] = presented.Summary,
            ["errorDetail"] = presented.Detail,
            ["errorKind"] = resolvedKind,
            ["diagnosticCode"] = resolvedDiagnostic.ToString()
        };
        if (code is not (0 or -1))
            obj["code"] = code;
        if (errorSource != ApiErrorSource.None)
            obj["errorSource"] = errorSource.ToString();
        if (diagnosticArgs is { Count: > 0 })
            obj["diagnosticArgs"] = McpJson.Node(diagnosticArgs, Json);
        if (steps is { Count: > 0 })
            obj["steps"] = McpJson.Node(steps, Json);
        if (requiresRestart)
            obj["requiresRestart"] = true;
        if (restartReasons is { Count: > 0 })
            obj["restartReasons"] = McpJson.Node(restartReasons, Json);
        if (HasCoreExceptionProperties(exception))
            obj["exception"] = McpJson.Node(ApiExceptionDetails.Capture(exception!), Json);

        JsonElement data = McpJson.Element(obj, Json);
        return new()
        {
            IsError = true,
            StructuredContent = data,
            Content = [new TextContentBlock { Text = data.GetRawText() }]
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The assembly check limits traversal to preserved Core exception properties.")]
    private static bool HasCoreExceptionProperties(Exception? exception)
    {
        for (Type? type = exception?.GetType(); type != null && type.Assembly == ApiCatalog.Core; type = type.BaseType)
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (property.GetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0)
                    return true;
            }
        }
        return false;
    }

    public static CallToolResult Error(string message, ApiErrorKind kind = ApiErrorKind.InvalidArgument) =>
        From(ApiResponse.Fail(message, kind: kind));

    internal static CallToolResult Normalize(CallToolResult result)
    {
        var rawData = result.StructuredContent;
        bool success = result.IsError != true;
        JsonElement? data = success ? rawData : CleanFailureData(rawData);
        JsonObject? error = null;
        if (!success)
        {
            string? Field(string name) => rawData is { } element ? FailureField(element, name) : null;
            string? rawMessage = Field("error");
            string? rawDetail = Field("errorDetail");
            string? rawKind = Field("errorKind");
            string? rawDiagnostic = Field("diagnosticCode");
            int? rawCode = rawData is { } codeElem ? FailureIntField(codeElem, "code") : null;
            string? rawSource = Field("errorSource");
            string[]? rawDiagArgs = rawData is { } argsElem ? FailureStringArrayField(argsElem, "diagnosticArgs") : null;

            string message = string.IsNullOrWhiteSpace(rawMessage)
                ? CoreErrorPresenter.CleanDisplayText(L.Get("Reply_DefaultFailure"))
                : CoreErrorPresenter.CleanDisplayText(rawMessage);
            string detail = string.IsNullOrWhiteSpace(rawDetail) ? message : rawDetail;

            error = new JsonObject
            {
                ["kind"] = string.IsNullOrWhiteSpace(rawKind) ? "OperationFailed" : rawKind,
                ["message"] = message,
                ["detail"] = detail,
                ["diagnosticCode"] = string.IsNullOrWhiteSpace(rawDiagnostic) ? nameof(CoreErrorCode.None) : rawDiagnostic
            };
            if (rawCode is int c && c != 0 && c != -1)
                error["code"] = c;
            if (!string.IsNullOrWhiteSpace(rawSource) && !rawSource.Equals(nameof(ApiErrorSource.None), StringComparison.OrdinalIgnoreCase))
                error["errorSource"] = rawSource;
            if (rawDiagArgs is { Length: > 0 })
                error["diagnosticArgs"] = McpJson.Node(rawDiagArgs, Json);
        }

        var normalized = Result(new
        {
            success,
            data,
            error
        }, !success);
        normalized.Content = normalized.Content.Concat(result.Content.Where(block => block is not TextContentBlock)).ToList();
        return normalized;
    }

    private static JsonElement? CleanFailureData(JsonElement? rawData)
    {
        if (rawData is not { ValueKind: JsonValueKind.Object } obj)
            return rawData;
        var clone = JsonObject.Create(obj);
        if (clone is null) return rawData;

        bool changed = false;
        bool hasErrorDetail = obj.TryGetProperty("errorDetail", out _);
        bool hasErrorEnvelope = hasErrorDetail
            || obj.TryGetProperty("errorKind", out _)
            || obj.TryGetProperty("diagnosticCode", out _);
        if (hasErrorEnvelope)
        {
            changed |= clone.Remove("error");
            changed |= clone.Remove("errorDetail");
            changed |= clone.Remove("errorKind");
            changed |= clone.Remove("diagnosticCode");
            if (hasErrorDetail)
            {
                changed |= clone.Remove("code");
                changed |= clone.Remove("errorSource");
                changed |= clone.Remove("diagnosticArgs");
            }
        }

        if (obj.TryGetProperty("response", out var responseElem) && responseElem.ValueKind == JsonValueKind.Object)
        {
            JsonElement? cleanedResponse = CleanFailureData(responseElem);
            if (cleanedResponse is null)
            {
                clone.Remove("response");
                changed = true;
            }
            else if (!JsonElement.DeepEquals(responseElem, cleanedResponse.Value))
            {
                clone["response"] = JsonNode.Parse(cleanedResponse.Value.GetRawText());
                changed = true;
            }
        }

        if (!changed) return rawData;
        return clone.Count == 0 ? null : McpJson.Element(clone, Json);
    }

    internal static string? FailureField(JsonElement data, string name, int depth = 0)
    {
        if (name.Equals("errorKind", StringComparison.OrdinalIgnoreCase))
        {
            if (HasOutcomeUnknown(data, depth))
                return nameof(ApiErrorKind.OutcomeUnknown);
            if (FindSpecificErrorKind(data, depth) is { } specificKind)
                return specificKind;
            if (FindStringField(data, "state", depth) is { } state
                && state.Equals(nameof(ApiErrorKind.CleanupRequired), StringComparison.OrdinalIgnoreCase))
                return nameof(ApiErrorKind.CleanupRequired);
            return FindStringField(data, "errorKind", depth);
        }

        if (name.Equals("error", StringComparison.OrdinalIgnoreCase))
            return FindErrorMessage(data, depth) ?? FindStringField(data, "cleanupError", depth);

        if (name.Equals("diagnosticCode", StringComparison.OrdinalIgnoreCase))
            return FindStringFieldOrInFailure(data, "diagnosticCode", null, depth);

        if (name.Equals("errorSource", StringComparison.OrdinalIgnoreCase))
            return FindStringFieldOrInFailure(data, "errorSource", "source", depth);

        return FindStringField(data, name, depth);
    }

    private static bool IsNestedContainer(string propertyName) =>
        propertyName.Equals("result", StringComparison.OrdinalIgnoreCase)
        || propertyName.Equals("response", StringComparison.OrdinalIgnoreCase)
        || propertyName.Equals("data", StringComparison.OrdinalIgnoreCase);

    private static bool HasOutcomeUnknown(JsonElement data, int depth)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("outcomeUnknown", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.True)
                return true;
        }
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && HasOutcomeUnknown(property.Value, depth + 1))
                return true;
        }
        return false;
    }

    private static bool IsSpecificKind(string? kind) =>
        !string.IsNullOrWhiteSpace(kind)
        && !kind.Equals(nameof(ApiErrorKind.None), StringComparison.OrdinalIgnoreCase)
        && !kind.Equals(nameof(ApiErrorKind.Unspecified), StringComparison.OrdinalIgnoreCase);

    private static string? FindSpecificErrorKind(JsonElement data, int depth)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("errorKind", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String
                && property.Value.GetString() is { } kind
                && IsSpecificKind(kind))
                return kind;
        }
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("failure", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object)
            {
                if (FindDirectString(property.Value, "kind") is { } failureKind && IsSpecificKind(failureKind))
                    return failureKind;
                if (FindDirectString(property.Value, "errorKind") is { } altKind && IsSpecificKind(altKind))
                    return altKind;
            }
        }
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && FindSpecificErrorKind(property.Value, depth + 1) is { } nested)
                return nested;
        }
        return null;
    }

    private static string? FindErrorMessage(JsonElement data, int depth)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("error", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                return property.Value.GetString();
        }
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("failure", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object)
            {
                if (FindDirectString(property.Value, "message") is { } msg && !string.IsNullOrWhiteSpace(msg))
                    return msg;
                if (FindDirectString(property.Value, "error") is { } err && !string.IsNullOrWhiteSpace(err))
                    return err;
            }
        }
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && FindErrorMessage(property.Value, depth + 1) is { } nested)
                return nested;
        }
        return null;
    }

    private static string? FindStringFieldOrInFailure(JsonElement data, string primary, string? failureAlias, int depth)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        if (FindDirectString(data, primary) is { } direct && !string.IsNullOrWhiteSpace(direct))
            return direct;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("failure", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object)
            {
                if (FindDirectString(property.Value, primary) is { } val && !string.IsNullOrWhiteSpace(val))
                    return val;
                if (failureAlias is not null && FindDirectString(property.Value, failureAlias) is { } aliasVal && !string.IsNullOrWhiteSpace(aliasVal))
                    return aliasVal;
            }
        }
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && FindStringFieldOrInFailure(property.Value, primary, failureAlias, depth + 1) is { } nested)
                return nested;
        }
        return null;
    }

    private static string? FindStringField(JsonElement data, string name, int depth)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        if (FindDirectString(data, name) is { } found)
            return found;
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && FindStringField(property.Value, name, depth + 1) is { } nested)
                return nested;
        }
        return null;
    }

    private static string? FindDirectString(JsonElement obj, string name)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }
        return null;
    }

    private static int? FailureIntField(JsonElement data, string name, int depth = 0)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt32(out int value)
                && value is not (0 or -1))
                return value;
        }
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("failure", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object
                && FailureIntField(property.Value, name, depth + 1) is { } failureCode)
                return failureCode;
        }
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && FailureIntField(property.Value, name, depth + 1) is { } nested)
                return nested;
        }
        return null;
    }

    private static string[]? FailureStringArrayField(JsonElement data, string name, int depth = 0)
    {
        if (depth > 8 || data.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in property.Value.EnumerateArray())
                {
                    string? text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                    if (!string.IsNullOrWhiteSpace(text))
                        list.Add(text);
                }
                if (list.Count > 0)
                    return list.ToArray();
            }
        }
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("failure", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object
                && FailureStringArrayField(property.Value, name, depth + 1) is { } failureArgs)
                return failureArgs;
        }
        foreach (var property in data.EnumerateObject())
        {
            if (IsNestedContainer(property.Name) && FailureStringArrayField(property.Value, name, depth + 1) is { } nested)
                return nested;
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
        if (error is not CoreOperationException
            && error is not System.Runtime.InteropServices.ExternalException
            && !string.Equals(error.GetType().FullName, "System.Management.ManagementException", StringComparison.Ordinal)
            && error.InnerException is null
            && !string.IsNullOrWhiteSpace(error.Message)
            && !error.Message.Contains("%%", StringComparison.Ordinal))
        {
            string cleaned = CoreErrorPresenter.CleanDisplayText(error.Message);
            return FailurePayload(new PresentedError(cleaned, cleaned, CoreErrorCode.None, kind.ToString()), kind, CoreErrorCode.None, error);
        }
        var response = ApiResponse.Fail(error.Message, exception: error, kind: kind);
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
            JsonSerializer.Serialize(writer, ApiExceptionDetails.Capture(value), options.GetTypeInfo(typeof(Dictionary<string, object?>)));
    }
}
