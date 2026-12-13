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
        var coreCulture = Resources.Culture;
        try
        {
            L10n.ApplyLanguage(initial);
            var callback = ExecutionContext.Capture()!;
            L10n.ApplyLanguage(target);
            var expected = CultureInfo.GetCultureInfo(target);
            ExecutionContext.Run(callback, _ =>
            {
                Assert.AreNotEqual(expected, CultureInfo.CurrentUICulture);
                Assert.AreEqual(Resources.ResourceManager.GetString(nameof(Resources.Task_Gpu_Power), expected), Resources.Task_Gpu_Power);
                Assert.AreEqual(Resources.ResourceManager.GetString(nameof(Resources.Task_Gpu_DetectPartition), expected), Resources.Task_Gpu_DetectPartition);
                Assert.AreEqual(Resources.ResourceManager.GetString(nameof(Resources.Task_Gpu_SelectPartition), expected), Resources.Task_Gpu_SelectPartition);
                Assert.AreEqual(Resources.ResourceManager.GetString(nameof(Resources.Task_Gpu_Driver), expected), Resources.Task_Gpu_Driver);
            }, null);
        }
        finally
        {
            L10n.ApplyLanguage(preference);
            Resources.Culture = coreCulture;
            CultureInfo.DefaultThreadCurrentUICulture = defaultCulture;
            CultureInfo.CurrentUICulture = current;
        }
    }
}
