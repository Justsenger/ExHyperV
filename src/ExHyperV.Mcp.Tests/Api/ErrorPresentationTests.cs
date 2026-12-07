using System.Globalization;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Mcp.Tests.Api;

[TestClass]
public sealed class ErrorPresentationTests
{
    private const string TriggerBatteryWmiError =
        "\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d: %%2147749889 (0x80041001)\n" +
        "\u3002(\u865a\u62df\u673a ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)\n" +
        "\u5f53\u865a\u62df\u673a\u6b63\u5728\u8fd0\u884c\u65f6\uff0c\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d\u3002(\u865a\u62df\u673a ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)";

    [TestMethod]
    public void ToolReply_FromAlwaysCleansRawWmiErrorViaPresenter()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var failure = ApiResponse.Fail(TriggerBatteryWmiError, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
                .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);

            var reply = ToolReply.From(failure);
            Assert.IsTrue(reply.IsError == true);
            var normalized = ToolReply.Normalize(reply);
            var errorObj = normalized.StructuredContent!.Value.GetProperty("error");

            Assert.AreEqual("OperationFailed", errorObj.GetProperty("kind").GetString());
            Assert.AreEqual("MethodFailed", errorObj.GetProperty("diagnosticCode").GetString());
            Assert.AreEqual("\u5f53\u865a\u62df\u673a\u6b63\u5728\u8fd0\u884c\u65f6\uff0c\u201ctest\u201d\u65e0\u6cd5\u5220\u9664\u8bbe\u5907\u201cVirtual Battery\u201d\u3002", errorObj.GetProperty("message").GetString());
            string detail = errorObj.GetProperty("detail").GetString() ?? string.Empty;
            Assert.IsFalse(detail.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("\n\u3002", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("3B92533F-BB6A-42A1-ABB2-52ED18FD7974", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public void ApiExceptionDetails_CaptureUsesCoreErrorPresenter()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var ex = new InvalidOperationException(TriggerBatteryWmiError);
            var captured = ApiExceptionDetails.Capture(ex);

            string msg = captured["message"] as string ?? string.Empty;
            string detail = captured["detail"] as string ?? string.Empty;
            Assert.IsFalse(msg.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("%%2147749889", StringComparison.Ordinal));
            Assert.IsFalse(detail.Contains("3B92533F-BB6A-42A1-ABB2-52ED18FD7974", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
