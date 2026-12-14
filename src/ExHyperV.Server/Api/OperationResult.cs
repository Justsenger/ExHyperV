using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Server.Localization;
using ExHyperV.Tools;

namespace ExHyperV.Server.Api;

internal static class DisplayText
{
    internal static string Clean(string text) =>
        CoreErrorPresenter.CleanDisplayText(text, ResolveUiCulture());

    internal static CultureInfo ResolveUiCulture() =>
        L.CurrentLanguageCode == "en"
            ? CultureInfo.GetCultureInfo("en-US")
            : CultureInfo.GetCultureInfo("zh-CN");
}

internal sealed record OperationResult(
    bool Success,
    object? Result,
    string? ErrorKind = null,
    string? Error = null,
    string? ErrorDetail = null,
    string? DiagnosticCode = null,
    IReadOnlyList<string>? DiagnosticArgs = null,
    int? Code = null,
    string? ErrorSource = null)
{
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Generic ApiResponse<T>.WithError belongs to the rooted ExHyperV.Core assembly.")]
    internal static object? PrepareCoreValue(object? original)
    {
        if (original == null || !ApiCodec.Failed(original))
            return original;

        var culture = DisplayText.ResolveUiCulture();
        if (original is ApiResponse response)
        {
            var presented = CoreErrorPresenter.Present(response, culture);
            return response.WithError(presented.Summary);
        }

        if (IsGenericApiResponse(original.GetType()))
        {
            var info = ExtractApiResponseInfo(original);
            var presented = CoreErrorPresenter.PresentDiagnostic(
                info.DiagnosticCode,
                info.DiagnosticArgs,
                info.Exception,
                info.Error,
                info.ErrorKind,
                culture: culture,
                source: info.ErrorSource);
            var withError = original.GetType().GetMethod("WithError", BindingFlags.Instance | BindingFlags.NonPublic);
            if (withError != null)
                return withError.Invoke(original, [presented.Summary]);
        }

        return original;
    }

    public static OperationResult FromCore(object? original, object? packed)
    {
        if (!ApiCodec.Failed(original))
            return new(true, packed);

        var culture = DisplayText.ResolveUiCulture();
        if (original is GpuDeploymentSnapshot { OutcomeUnknown: true })
        {
            string verify = DisplayText.Clean(L.Get("Common_VerifyResourceState"));
            return new(false, packed, nameof(ApiErrorKind.OutcomeUnknown), verify, verify, nameof(CoreErrorCode.None), Array.Empty<string>());
        }

        if (original is ApiResponse response)
        {
            var presented = CoreErrorPresenter.Present(response, culture);
            string summary = EnsureNonEmpty(presented.Summary, culture);
            string detail = string.IsNullOrWhiteSpace(presented.Detail) ? summary : presented.Detail;
            return new(
                false,
                packed,
                presented.ErrorKind,
                summary,
                detail,
                presented.DiagnosticCode.ToString(),
                response.DiagnosticArgs,
                response.Code,
                response.ErrorSource.ToString());
        }

        if (original != null && IsGenericApiResponse(original.GetType()))
        {
            var info = ExtractApiResponseInfo(original);
            var presented = CoreErrorPresenter.PresentDiagnostic(
                info.DiagnosticCode,
                info.DiagnosticArgs,
                info.Exception,
                info.Error,
                info.ErrorKind,
                culture: culture,
                source: info.ErrorSource);
            string summary = EnsureNonEmpty(presented.Summary, culture);
            string detail = string.IsNullOrWhiteSpace(presented.Detail) ? summary : presented.Detail;
            return new(
                false,
                packed,
                presented.ErrorKind,
                summary,
                detail,
                presented.DiagnosticCode.ToString(),
                info.DiagnosticArgs,
                info.Code,
                info.ErrorSource.ToString());
        }

        JsonElement data = ServerJson.SerializeToElement(packed);
        string? rawKind = ReadStringField(data, "errorKind");
        string? rawError = ReadStringField(data, "error");
        string? rawDiagCode = ReadStringField(data, "diagnosticCode");
        string[] rawDiagArgs = ReadStringArrayField(data, "diagnosticArgs");
        int? rawCode = ReadIntField(data, "code");
        string? rawSource = ReadStringField(data, "errorSource");

        ApiErrorKind parsedKind = Enum.TryParse<ApiErrorKind>(rawKind, ignoreCase: true, out var k)
            ? k
            : ApiErrorKind.OperationFailed;
        CoreErrorCode parsedDiag = Enum.TryParse<CoreErrorCode>(rawDiagCode, ignoreCase: true, out var d)
            ? d
            : CoreErrorCode.None;

        ApiErrorSource parsedSource = Enum.TryParse<ApiErrorSource>(rawSource, ignoreCase: true, out var src)
            ? src
            : ApiErrorSource.None;
        string? effectiveRaw = string.IsNullOrWhiteSpace(rawError) ? null : rawError;
        var presentedFallback = effectiveRaw == null && parsedDiag == CoreErrorCode.None
            ? new PresentedError(
                DisplayText.Clean(L.Get("Common_OperationFailed")),
                DisplayText.Clean(L.Get("Common_OperationFailed")),
                CoreErrorCode.None,
                string.IsNullOrWhiteSpace(rawKind) ? nameof(ApiErrorKind.OperationFailed) : rawKind)
            : CoreErrorPresenter.PresentDiagnostic(
                parsedDiag,
                rawDiagArgs,
                null,
                effectiveRaw,
                parsedKind,
                rawKind,
                culture,
                parsedSource);

        string fallbackSummary = EnsureNonEmpty(presentedFallback.Summary, culture);
        string fallbackDetail = string.IsNullOrWhiteSpace(presentedFallback.Detail) ? fallbackSummary : presentedFallback.Detail;
        return new(
            false,
            packed,
            presentedFallback.ErrorKind,
            fallbackSummary,
            fallbackDetail,
            presentedFallback.DiagnosticCode.ToString(),
            rawDiagArgs,
            rawCode,
            rawSource);
    }

    public static OperationResult FromException(Exception error, ApiCodec codec)
    {
        if (error is TargetInvocationException { InnerException: { } inner }) error = inner;
        if (error is CoreOperationException core)
        {
            var prepared = PrepareCoreValue(core.Result);
            return FromCore(core.Result, codec.Pack(prepared));
        }

        var culture = DisplayText.ResolveUiCulture();
        ApiErrorKind fallbackKind = error switch
        {
            OperationCanceledException => ApiErrorKind.Cancelled,
            UnauthorizedAccessException => ApiErrorKind.AccessDenied,
            NotSupportedException => ApiErrorKind.Unsupported,
            ArgumentException or FormatException or OverflowException or JsonException or TargetException or TargetParameterCountException => ApiErrorKind.InvalidArgument,
            InvalidOperationException => ApiErrorKind.InvalidState,
            _ => ApiErrorKind.OperationFailed
        };

        var presented = CoreErrorPresenter.PresentException(error, fallbackKind, culture);
        string summary = EnsureNonEmpty(presented.Summary, culture);
        string detail = string.IsNullOrWhiteSpace(presented.Detail) ? summary : presented.Detail;
        var failure = ApiFailure.From(error);
        return new(
            false,
            codec.Snapshot(ApiExceptionDetails.Capture(error)),
            presented.ErrorKind,
            summary,
            detail,
            presented.DiagnosticCode.ToString(),
            Array.Empty<string>(),
            failure.Code != -1 ? failure.Code : error.HResult,
            failure.Source.ToString());
    }

    private static string EnsureNonEmpty(string? text, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(text)
            ? CoreErrorPresenter.CleanDisplayText(L.Get("Common_OperationFailed"), culture)
            : text;

    private static bool IsGenericApiResponse(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ApiResponse<>);

    private readonly record struct ApiResponseInfo(
        string Error,
        ApiErrorKind ErrorKind,
        CoreErrorCode DiagnosticCode,
        IReadOnlyList<string> DiagnosticArgs,
        Exception? Exception,
        int Code,
        ApiErrorSource ErrorSource);

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Generic ApiResponse<T> properties belong to the rooted ExHyperV.Core assembly.")]
    private static ApiResponseInfo ExtractApiResponseInfo(object instance)
    {
        var type = instance.GetType();
        string error = type.GetProperty(nameof(ApiResponse.Error))?.GetValue(instance) as string ?? string.Empty;
        var errorKind = type.GetProperty(nameof(ApiResponse.ErrorKind))?.GetValue(instance) is ApiErrorKind k ? k : ApiErrorKind.OperationFailed;
        var diagnosticCode = type.GetProperty(nameof(ApiResponse.DiagnosticCode))?.GetValue(instance) is CoreErrorCode d ? d : CoreErrorCode.None;
        var diagnosticArgs = type.GetProperty(nameof(ApiResponse.DiagnosticArgs))?.GetValue(instance) as IReadOnlyList<string> ?? Array.Empty<string>();
        var exception = type.GetProperty(nameof(ApiResponse.Exception))?.GetValue(instance) as Exception;
        int code = type.GetProperty(nameof(ApiResponse.Code))?.GetValue(instance) is int c ? c : -1;
        var errorSource = type.GetProperty(nameof(ApiResponse.ErrorSource))?.GetValue(instance) is ApiErrorSource s ? s : ApiErrorSource.None;
        return new(error, errorKind, diagnosticCode, diagnosticArgs, exception, code, errorSource);
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement data, string key, out JsonElement value)
    {
        if (data.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in data.EnumerateObject())
            {
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? ReadStringField(JsonElement data, string key)
    {
        if (!TryGetPropertyIgnoreCase(data, key, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Undefined)
            return null;
        string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static int? ReadIntField(JsonElement data, string key)
    {
        if (!TryGetPropertyIgnoreCase(data, key, out var value))
            return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int num) ? num : null;
    }

    private static string[] ReadStringArrayField(JsonElement data, string key)
    {
        if (!TryGetPropertyIgnoreCase(data, key, out var value) || value.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            string? text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                items.Add(text);
        }
        return items.ToArray();
    }
}
