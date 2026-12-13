using System.Globalization;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class GpuEngineNameTests
{
    private const string Amd = @"PCI\VEN_1002&DEV_7480";
    private const string Intel = @"PCI\VEN_8086&DEV_9A49";
    private const string Nvidia = @"PCI\VEN_10DE&DEV_1F15";
    private const string Qualcomm = @"ACPI\QCOM0D0A";

    [TestMethod]
    public void OnlyKnownOrdinalsJoinTheSameEngineFamily()
    {
        Assert.AreEqual(GpuEngineNames.GetFamily(Nvidia, "Security", 7), GpuEngineNames.GetFamily(Nvidia, "Security_1", 17));
        Assert.AreEqual(GpuEngineNames.GetFamily(Amd, "Compute 0", 2), GpuEngineNames.GetFamily(Amd, "Compute 1", 3));
        Assert.AreEqual("Compute_2", GpuEngineNames.GetFamily(Nvidia, "Compute_2", 19).Label);
        Assert.AreEqual("Compute_1", GpuEngineNames.GetFamily(Amd, "Compute_1", 19).Label);
        Assert.AreNotEqual(GpuEngineNames.GetFamily(Intel, "", 5), GpuEngineNames.GetFamily(Intel, "", 6));
    }

    [TestMethod]
    public void PreservesVendorSpellingAndUnknownNames()
    {
        foreach (var (device, raw) in new[]
        {
            (Nvidia, "Compute 0"), (Amd, "Compute_0"), (Intel, "Cuda"),
            (Nvidia, "JPEG_Decode_8"), (Amd, "Video Codec 2"), (Nvidia, "NVENC1"),
            (Qualcomm, "Video Engine 4"), (Intel, "GSC"), (Intel, "DMA_Unknown"),
            (@"PCI\VEN_FFFF", "Compute_0"), (Amd, "  Future_CODEC_9  ")
        })
            Assert.AreEqual(raw, GpuEngineNames.GetDisplayName(device, raw, 7));
    }

    [TestMethod]
    public void SeparatesVideoFunctionsAndKeepsObservedOrdinalsAcrossCultures()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            foreach (var (device, raw, expected) in new[]
            {
                (Intel, "VideoProcessing", "视频处理"), (Intel, "VideoDecode", "视频解码"),
                (Intel, "GDI Render", "GDI 绘制"), (Intel, "VideoCodec", "视频编解码"),
                (Amd, "Compute 0", "通用计算 0"), (Amd, "Video Codec 0", "视频编解码 0"),
                (Nvidia, "cOmPuTe_1", "通用计算 1"), (Nvidia, "VideoEncode", "视频编码"),
                (Nvidia, "JPEG_Decode_7", "JPEG 解码 7"), (Nvidia, "NVEnc_4", "NVENC 编码 4"),
                (Qualcomm, "Video Engine 2", "视频引擎 2"), (Qualcomm, "Video Encode/Decode", "视频编解码"),
                (@"PCI\VEN_17CB", "Video Engine 3", "视频引擎 3"), (@"PCI\VEN_FFFF", "Copy", "数据复制")
            })
                Assert.AreEqual(expected, GpuEngineNames.GetDisplayName(device, raw, 5), raw);

            Assert.AreEqual("引擎 6", GpuEngineNames.GetDisplayName(Intel, "", 6));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.AreEqual("Compute 1", GpuEngineNames.GetDisplayName(Nvidia, "Compute_1", 5));
            Assert.AreEqual("Video processing", GpuEngineNames.GetDisplayName(null, "VideoProcessing", 5));
            Assert.AreEqual("Engine 6", GpuEngineNames.GetDisplayName(null, null, 6));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
