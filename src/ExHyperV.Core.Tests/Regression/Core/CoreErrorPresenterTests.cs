using System.Globalization;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests.Regression.Core;

[TestClass, TestCategory("Regression")]
public sealed class CoreErrorPresenterTests
{
    private const string TriggerBatteryWmiError =
        "“test”无法删除设备“Virtual Battery”: %%2147749889 (0x80041001)\n" +
        "。(虚拟机 ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)\n" +
        "当虚拟机正在运行时，“test”无法删除设备“Virtual Battery”。(虚拟机 ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)";

    [TestMethod]
    public void Classifier_ExtractsUnsignedDecimalPlaceholderHResults()
    {
        var wbemFailed = ApiResponse.Fail(TriggerBatteryWmiError, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.MethodFailed, wbemFailed.DiagnosticCode);

        var wbemFailedWithoutWmiCode = ApiResponse.Fail("Failed: %%2147749889", -1, ApiErrorSource.None);
        Assert.AreEqual(CoreErrorCode.MethodFailed, wbemFailedWithoutWmiCode.DiagnosticCode);

        var accessDenied = ApiResponse.Fail("Denied: %%2147942405", -1, ApiErrorSource.None);
        Assert.AreEqual(CoreErrorCode.AccessDenied, accessDenied.DiagnosticCode);

        var outOfMemory = ApiResponse.Fail("OOM: %%2147942414", -1, ApiErrorSource.None);
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, outOfMemory.DiagnosticCode);

        // WMI 明确返回 InvalidState (32775) 时，不应被 %%2147749889 降级为 MethodFailed
        var invalidState = ApiResponse.Fail("Failed: %%2147749889", 32775, ApiErrorSource.Wmi, kind: ApiErrorKind.InvalidState);
        Assert.AreEqual(CoreErrorCode.InvalidState, invalidState.DiagnosticCode);
    }

    [TestMethod]
    public void Presenter_CleansTriggerBatteryErrorAndExtractsRootCauseSummary()
    {
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        var response = ApiResponse.Fail(
                TriggerBatteryWmiError,
                32768,
                ApiErrorSource.Wmi,
                kind: ApiErrorKind.OperationFailed)
            .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);

        var presented = CoreErrorPresenter.Present(response, zh);

        Assert.AreEqual(CoreErrorCode.MethodFailed, presented.DiagnosticCode);
        Assert.AreEqual("OperationFailed", presented.ErrorKind);
        Assert.AreEqual("当虚拟机正在运行时，“test”无法删除设备“Virtual Battery”。", presented.Summary);

        Assert.IsFalse(presented.Summary.Contains("%%2147749889", StringComparison.Ordinal));
        Assert.IsFalse(presented.Detail.Contains("%%2147749889", StringComparison.Ordinal));
        Assert.IsFalse(presented.Detail.Contains("0x80041001", StringComparison.Ordinal));
        Assert.IsFalse(presented.Detail.Contains("\n。", StringComparison.Ordinal));
        Assert.IsFalse(presented.Detail.Contains("虚拟机 ID", StringComparison.Ordinal));
        Assert.IsFalse(presented.Detail.Contains("3B92533F-BB6A-42A1-ABB2-52ED18FD7974", StringComparison.OrdinalIgnoreCase));

        AssertNoForbiddenPunctuation(presented.Summary);
        AssertNoForbiddenPunctuation(presented.Detail);
        StringAssert.Contains(presented.Detail, "“test”无法删除设备“Virtual Battery”：操作失败。");
        StringAssert.Contains(presented.Detail, "当虚拟机正在运行时，“test”无法删除设备“Virtual Battery”。");
    }

    [TestMethod]
    public void Presenter_FiltersCjkWhenUiIsEnglish()
    {
        var en = CultureInfo.GetCultureInfo("en-US");
        var response = ApiResponse.Fail(
                TriggerBatteryWmiError,
                32768,
                ApiErrorSource.Wmi,
                kind: ApiErrorKind.OperationFailed)
            .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);

        var presented = CoreErrorPresenter.Present(response, en);

        Assert.IsFalse(CoreErrorPresenter.ContainsCjkWhenNonChinese(presented.Summary, en));
        Assert.IsFalse(CoreErrorPresenter.ContainsCjkWhenNonChinese(presented.Detail, en));
        Assert.IsFalse(presented.Detail.Contains("%%2147749889", StringComparison.Ordinal));
        AssertNoForbiddenPunctuation(presented.Summary);
        AssertNoForbiddenPunctuation(presented.Detail);
    }

    [TestMethod]
    public void Presenter_ScrubsForbiddenPunctuationAndDeduplicatesLines()
    {
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        var raw = "第一项失败；原因 A; 标签 · B。(Virtual machine ID 11111111-2222-3333-4444-555555555555)\r\n" +
                  "第一项失败；原因 A; 标签 · B。\r\n";

        var presented = CoreErrorPresenter.PresentRaw(raw, ApiErrorKind.OperationFailed, culture: zh);
        AssertNoForbiddenPunctuation(presented.Summary);
        AssertNoForbiddenPunctuation(presented.Detail);
        Assert.AreEqual(1, presented.Detail.Split('\n').Length);
        Assert.IsFalse(presented.Detail.Contains("Virtual machine ID", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Presenter_PreservesInvalidOperationExceptionMessageInsteadOfPowerStateError()
    {
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        var ex = new InvalidOperationException("虚拟机监控程序未运行");
        var presented = CoreErrorPresenter.PresentException(ex, culture: zh);

        Assert.AreEqual("虚拟机监控程序未运行", presented.Summary);
        Assert.AreNotEqual(CoreErrorCode.InvalidState, presented.DiagnosticCode);
        AssertNoForbiddenPunctuation(presented.Summary);
    }

    [TestMethod]
    public void Presenter_RespectsProcessResourceCultureWhenThreadCultureDiffers()
    {
        var previousResourceCulture = ExHyperV.Properties.SR.Culture;
        var previousThreadCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            ExHyperV.Properties.SR.Culture = CultureInfo.GetCultureInfo("en-US");

            string? reason = CoreErrorPresenter.ResolveConditionReason(ExHyperV.Models.VmModificationCondition.RequiresHardwareIsolation());
            Assert.AreEqual("Host lacks hardware isolation support.", reason);

            var response = ApiResponse.Fail(TriggerBatteryWmiError, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
                .WithDiagnostic(CoreErrorCode.MethodFailed, TriggerBatteryWmiError);
            var presented = CoreErrorPresenter.Present(response);
            Assert.IsFalse(CoreErrorPresenter.ContainsCjkWhenNonChinese(presented.Summary, CultureInfo.GetCultureInfo("en-US")));
            Assert.IsFalse(CoreErrorPresenter.ContainsCjkWhenNonChinese(presented.Detail, CultureInfo.GetCultureInfo("en-US")));
        }
        finally
        {
            ExHyperV.Properties.SR.Culture = previousResourceCulture;
            CultureInfo.CurrentUICulture = previousThreadCulture;
        }
    }

    [TestMethod]
    public void Presenter_TranslatesBareNativeAotRuntimeResourceKeysInsteadOfLeakingArgComException()
    {
        var en = CultureInfo.GetCultureInfo("en-US");
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        var comEx = new System.Runtime.InteropServices.COMException("Arg_COMException", unchecked((int)0x80070426));

        var presentedEn = CoreErrorPresenter.PresentException(comEx, culture: en);
        Assert.IsFalse(presentedEn.Summary.Contains("Arg_COMException", StringComparison.Ordinal));
        Assert.IsFalse(presentedEn.Detail.Contains("Arg_COMException", StringComparison.Ordinal));
        StringAssert.Contains(presentedEn.Detail, "service has not been started");

        var presentedZh = CoreErrorPresenter.PresentException(comEx, culture: zh);
        Assert.IsFalse(presentedZh.Summary.Contains("Arg_COMException", StringComparison.Ordinal));
        Assert.IsFalse(presentedZh.Detail.Contains("Arg_COMException", StringComparison.Ordinal));
        StringAssert.Contains(presentedZh.Detail, "服务尚未启动");

        var runtimeMsgEn = CoreErrorPresenter.ResolveRuntimeMessage(comEx, en);
        StringAssert.Contains(runtimeMsgEn, "service has not been started");
        Assert.IsFalse(runtimeMsgEn.Contains("Arg_COMException", StringComparison.Ordinal));

        var wrapped = new InvalidOperationException("Cannot confirm mobile hotspot state: Arg_COMException", comEx);
        var wrappedEn = CoreErrorPresenter.PresentException(wrapped, culture: en);
        Assert.IsFalse(wrappedEn.Summary.Contains("Arg_COMException", StringComparison.Ordinal));
        Assert.IsFalse(wrappedEn.Detail.Contains("Arg_COMException", StringComparison.Ordinal));
        AssertNoForbiddenPunctuation(wrappedEn.Summary);
    }

    private static void AssertNoForbiddenPunctuation(string text)
    {
        Assert.IsFalse(text.Contains(';'), $"Found ASCII semicolon in: {text}");
        Assert.IsFalse(text.Contains('；'), $"Found fullwidth semicolon in: {text}");
        Assert.IsFalse(text.Contains('·'), $"Found middot in: {text}");
    }
}
