using System.Globalization;
using ExHyperV.App.Localization;
using ExHyperV.Properties;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
[DoNotParallelize]
public sealed class AppLanguageTests
{
    [TestMethod]
    [DataRow("en", "zh-CN")]
    [DataRow("zh-CN", "en-US")]
    public void GpuDeploymentUsesNewLanguageInPreviouslyCapturedCallbacks(string initial, string target)
    {
        var preference = L10n.CurrentPreference;
        var current = CultureInfo.CurrentUICulture;
        var defaultCulture = CultureInfo.DefaultThreadCurrentUICulture;
        var coreCulture = SR.Culture;
        try
        {
            L10n.ApplyLanguage(initial);
            var callback = ExecutionContext.Capture()!;
            L10n.ApplyLanguage(target);
            var expected = CultureInfo.GetCultureInfo(target);
            ExecutionContext.Run(callback, _ =>
            {
                Assert.AreNotEqual(expected, CultureInfo.CurrentUICulture);
                Assert.AreEqual(SR.ResourceManager.GetString(nameof(SR.Task_Gpu_Power), expected), SR.Task_Gpu_Power);
                Assert.AreEqual(SR.ResourceManager.GetString(nameof(SR.Task_Gpu_DetectPartition), expected), SR.Task_Gpu_DetectPartition);
                Assert.AreEqual(SR.ResourceManager.GetString(nameof(SR.Task_Gpu_SelectPartition), expected), SR.Task_Gpu_SelectPartition);
                Assert.AreEqual(SR.ResourceManager.GetString(nameof(SR.Task_Gpu_Driver), expected), SR.Task_Gpu_Driver);
            }, null);
        }
        finally
        {
            L10n.ApplyLanguage(preference);
            SR.Culture = coreCulture;
            CultureInfo.DefaultThreadCurrentUICulture = defaultCulture;
            CultureInfo.CurrentUICulture = current;
        }
    }
}
