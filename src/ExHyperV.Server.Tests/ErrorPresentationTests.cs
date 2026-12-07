using System.Globalization;
using System.Text.Json;
using ExHyperV.Server.Api;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Server.Tests;

[TestClass]
public sealed class ErrorPresentationTests
{
    private const string TriggerBatteryWmiError =
        "\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d: %%2147749889 (0x80041001)\n" +
        "\u3002(\u865a\u62df\u673a ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)\n" +
        "\u5f53\u865a\u62df\u673a\u6b63\u5728\u8fd0\u884c\u65f6\uff0c\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d\u3002(\u865a\u62df\u673a ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)";

    [TestMethod]
    public void FromCore_PresentsCleanedSummaryDetailAndDiagnostics()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var failure = ApiResponse.Fail(TriggerBatteryWmiError, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
                .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);

            var prepared = OperationResult.PrepareCoreValue(failure);
            var packed = JsonSerializer.SerializeToElement(prepared);
            var result = OperationResult.FromCore(failure, packed);

            Assert.IsFalse(result.Success);
            Assert.AreEqual("OperationFailed", result.ErrorKind);
            Assert.AreEqual("MethodFailed", result.DiagnosticCode);
            Assert.AreEqual(32768, result.Code);
            Assert.AreEqual("Wmi", result.ErrorSource);
            Assert.IsNotNull(result.DiagnosticArgs);
            Assert.AreEqual(1, result.DiagnosticArgs.Count);
            Assert.AreEqual("\u5f53\u865a\u62df\u673a\u6b63\u5728\u8fd0\u884c\u65f6\uff0c\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d\u3002", result.Error);
            Assert.IsNotNull(result.ErrorDetail);
            Assert.IsFalse(result.ErrorDetail.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(result.ErrorDetail.Contains("\n\u3002", StringComparison.Ordinal));
            Assert.IsFalse(result.ErrorDetail.Contains("3B92533F-BB6A-42A1-ABB2-52ED18FD7974", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public void FromCore_EmptyPackedErrorFallsBackToLocalizedDefault()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var original = new { Success = false, ErrorKind = "OperationFailed" };
            var packed = new { success = false, errorKind = "OperationFailed" };
            var result = OperationResult.FromCore(original, packed);

            Assert.IsFalse(result.Success);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.ErrorDetail));
            Assert.AreEqual("OperationFailed", result.ErrorKind);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public void FromCore_FiltersCjkWhenUiIsEnglish()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var failure = ApiResponse<string>.Fail(TriggerBatteryWmiError, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
                .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);

            var result = OperationResult.FromCore(failure, new { success = false, error = failure.Error });
            Assert.IsFalse(result.Success);
            Assert.AreEqual("MethodFailed", result.DiagnosticCode);
            Assert.IsFalse(CoreErrorPresenter.ContainsCjkWhenNonChinese(result.Error, CultureInfo.CurrentUICulture));
            Assert.IsFalse(CoreErrorPresenter.ContainsCjkWhenNonChinese(result.ErrorDetail, CultureInfo.CurrentUICulture));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
