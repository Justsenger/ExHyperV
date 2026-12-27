using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HypervisorDetailInfoTests
{
    [TestMethod]
    [DataRow(Architecture.X64, 0x10, 0x20)]
    [DataRow(Architecture.Arm64, 0x04, 0x08)]
    public void ParseSeparatesVendorPrivilegesAndHardwareLeaves(Architecture arch, int dma, int interrupt)
    {
        var buffer = new byte[112];
        HypervisorDetail Parse(ulong privileges, uint hardware)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(48), privileges);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(64), hardware);
            Assert.IsTrue(HypervisorDetailInfo.TryParse(buffer, arch, out var value));
            Assert.AreEqual(privileges, value.HvFeatures);
            Assert.AreEqual(hardware, value.HwFeatures);
            return value;
        }

        Assert.AreEqual(HypervisorPartitionRole.NoHypervisor, Parse(0, 0).Role);
        if (arch == Architecture.X64)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0x4000000C);
            "Microsoft Hv"u8.CopyTo(buffer.AsSpan(4));
        }
        else
            "MsHyperV"u8.CopyTo(buffer.AsSpan(4));

        Assert.AreEqual(HypervisorPartitionRole.GuestOrOtherHypervisor, Parse(1UL << 48, 0).Role);
        var nested = Parse(1UL << 32, (uint)dma);
        Assert.AreEqual(HypervisorPartitionRole.NestedL1Guest, nested.Role);
        Assert.IsTrue(nested.DmaRemapping);
        Assert.IsFalse(nested.InterruptRemapping);
        var root = Parse(1UL << 44, (uint)interrupt);
        Assert.AreEqual(HypervisorPartitionRole.HyperVRoot, root.Role);
        Assert.IsFalse(root.DmaRemapping);
        Assert.IsTrue(root.InterruptRemapping);
        const ulong both = (1UL << 44) | (1UL << 32);
        Assert.AreEqual(HypervisorPartitionRole.HyperVRoot, Parse(both, 0).Role);
        buffer[arch == Architecture.X64 ? 15 : 11] ^= 1;
        Assert.AreEqual(HypervisorPartitionRole.GuestOrOtherHypervisor, Parse(both, 0).Role);
    }

    [TestMethod]
    public void Arm64RejectsMisplacedVendorAndNonzeroPadding()
    {
        var buffer = new byte[112];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(48), 1UL << 44);
        "MsHyperV"u8.CopyTo(buffer);
        Assert.AreEqual(HypervisorPartitionRole.GuestOrOtherHypervisor,
            HypervisorDetailInfo.ParseQueryResult(0, 112, buffer, Architecture.Arm64)?.Role);
        buffer.AsSpan(0, 4).Clear();
        "MsHyperV"u8.CopyTo(buffer.AsSpan(4));
        buffer[12] = 1;
        Assert.AreEqual(HypervisorPartitionRole.GuestOrOtherHypervisor,
            HypervisorDetailInfo.ParseQueryResult(0, 112, buffer, Architecture.Arm64)?.Role);
    }

    [TestMethod]
    public void QueryFailureIsDistinctFromSuccessfulEmptyVendor()
    {
        var buffer = new byte[112];
        HypervisorDetail? Read(int status, uint returned) =>
            HypervisorDetailInfo.ParseQueryResult(status, returned, buffer, Architecture.Arm64);
        Assert.IsNull(Read(unchecked((int)0xC0000022), 112));
        Assert.IsNull(Read(0, 0));
        Assert.IsNull(Read(0, 111));
        Assert.IsNull(Read(0, 113));
        Assert.AreEqual(HypervisorPartitionRole.NoHypervisor, Read(0, 112)?.Role);
        Assert.AreEqual(HypervisorPartitionRole.NoHypervisor, Read(1, 112)?.Role);
    }

    [TestMethod]
    public void RejectsWrongLayoutOrArchitecture()
    {
        Assert.IsFalse(HypervisorDetailInfo.TryParse(new byte[111], Architecture.X64, out _));
        Assert.IsFalse(HypervisorDetailInfo.TryParse(new byte[113], Architecture.Arm64, out _));
        Assert.IsFalse(HypervisorDetailInfo.TryParse(new byte[112], Architecture.X86, out _));
    }

    [TestMethod]
    public void CpuManagementUsesEbxBitTwelveOnly()
    {
        Assert.IsFalse(CpuId.HasCpuManagement(1));
        Assert.IsFalse(CpuId.HasCpuManagement(~0x1000u));
        Assert.IsTrue(CpuId.HasCpuManagement(0x1000));
        Assert.IsTrue(CpuId.HasCpuManagement(0x1001));
    }
}
