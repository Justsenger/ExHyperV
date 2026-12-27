using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class DeviceInteropTests
{
    [TestMethod]
    public void ConfigManagerUsesSdkConstantsAndWin32Mapping()
    {
        Assert.AreEqual(1u, NativeMethods.CM_GETIDLIST_FILTER_ENUMERATOR);
        Assert.AreEqual(0x22, NativeMethods.CR_NEED_RESTART);
        Assert.AreNotEqual(5, Win32Api.MapConfigRetToWin32(5));
        Assert.AreEqual(5, Win32Api.MapConfigRetToWin32(0x33));
    }

    [TestMethod]
    public void PcipMatchesOnlyTheCompleteHardwareSegment()
    {
        Assert.IsTrue(Win32Api.MatchesPcipHardwareSegment(@"PCIP\VEN_ABCD\1", "ven_abcd"));
        Assert.IsFalse(Win32Api.MatchesPcipHardwareSegment(@"PCIP\VEN_ABCD&DEV_0001\1", "VEN_ABCD"));
        Assert.IsFalse(Win32Api.MatchesPcipHardwareSegment(@"PCIP\OTHER\VEN_ABCD", "VEN_ABCD"));
    }

    [TestMethod]
    public void DdaRewritesOnlySave()
    {
        Assert.IsTrue(HostPcieService.ShouldRewriteShutdownActionForDda(3));
        Assert.IsFalse(HostPcieService.ShouldRewriteShutdownActionForDda(4));
        Assert.IsFalse(HostPcieService.ShouldRewriteShutdownActionForDda(2));
        Assert.IsFalse(HostPcieService.ShouldRewriteShutdownActionForDda(null));
    }

    [TestMethod]
    public void IncompleteAdapterEnumerationNeverOpensSharedAccess()
    {
        static IEnumerable<int> Partial()
        {
            yield return 7;
            throw new InvalidOperationException();
        }

        int calls = 0;
        int Cleanup(IReadOnlySet<int> _) => ++calls;
        Assert.AreEqual(0, IcsCore.ClearStaleSharedAccessIndices(Partial, Cleanup));
        Assert.AreEqual(0, IcsCore.ClearStaleSharedAccessIndices(() => throw new InvalidOperationException(), Cleanup));
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    [DataRow("PrivateIndex")]
    [DataRow("PublicIndex")]
    public void OnlyOrphanedIndicesReceiveTheUnboundDword(string orphan)
    {
        var writes = new List<(string, object, RegistryValueKind)>();
        int count = IcsCore.ClearStaleSharedAccessIndices(() => [7, 9], indices =>
            IcsCore.ResetSharedAccessIndices(indices, name => name == orphan ? 42 : 9,
                (name, value, kind) => writes.Add((name, value, kind))));
        Assert.AreEqual(1, count);
        Assert.AreEqual((orphan, (object)(-1), RegistryValueKind.DWord), writes.Single());
    }
}
