using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using ExHyperV.Tools;

namespace ExHyperV.Server.Api;

internal static class ApiExceptionDetails
{
    // Keep Core's public diagnostics (archive reason, limits and retained paths),
    // while leaving native Exception internals out of protocol serialization.
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Only exceptions declared in the rooted ExHyperV.Core assembly are inspected for public properties.")]
    public static Dictionary<string, object?> Capture(Exception error)
    {
        var presented = CoreErrorPresenter.PresentException(error, culture: DisplayText.ResolveUiCulture());
        var result = new Dictionary<string, object?>
        {
            ["type"] = error.GetType().Name,
            ["message"] = presented.Summary,
            ["detail"] = presented.Detail,
            ["diagnosticCode"] = presented.DiagnosticCode.ToString(),
            ["errorKind"] = presented.ErrorKind,
            ["hResult"] = error.HResult
        };
        for (Type? type = error.GetType(); type != null && type.Assembly == ApiCatalog.Core; type = type.BaseType)
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (property.GetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0)
                    result[System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(property.Name)] =
                        ApiCodec.IsSecretMemberName(property.Name) ? ApiCodec.Redacted : property.GetValue(error);
        return result;
    }
}
