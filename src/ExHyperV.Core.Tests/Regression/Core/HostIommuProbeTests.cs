using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostIommuProbeTests
{
    [TestMethod]
    public void ParseVidIommuStatus_MapsEveryVmmsErrorBranch()
    {
        Assert.IsNull(HostIommuProbe.ParseVidIommuStatus(new byte[47]));

        var buf = new byte[48];
        Assert.AreEqual(
            new HostIommuStatus(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));

        buf[0x00] = 1;
        Assert.AreEqual(
            new HostIommuStatus(true, HostIommuReason.Ready, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));

        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(0x08, 8), 2);
        Assert.AreEqual(
            new HostIommuStatus(false, HostIommuReason.DisabledByPolicy, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));

        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(0x08, 8), 0);
        buf[0x18] = 0x02;
        Assert.AreEqual(
            new HostIommuStatus(false, HostIommuReason.InterruptRemappingUnsupported, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));

        buf[0x18] = 0x08;
        Assert.AreEqual(
            new HostIommuStatus(false, HostIommuReason.DmaRemappingUnsupported, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));

        buf[0x18] = 0x00;
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(0x20, 8), 1UL);
        Assert.AreEqual(
            new HostIommuStatus(false, HostIommuReason.FirmwareTableError, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));

        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(0x20, 8), 1UL << 63);
        Assert.AreEqual(
            new HostIommuStatus(false, HostIommuReason.DisabledByErrata, HostIommuProbeSource.VidHypervisor),
            HostIommuProbe.ParseVidIommuStatus(buf));
    }

    [TestMethod]
    public void ParseDmarTable_RequiresSignatureLengthAndInterruptRemappingFlag()
    {
        Assert.AreEqual(HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbe.ParseDmarTable(new byte[47]).Reason);

        var wrongSig = new byte[48];
        Encoding.ASCII.GetBytes("APIC").CopyTo(wrongSig, 0);
        wrongSig[0x25] = 1;
        Assert.AreEqual(HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbe.ParseDmarTable(wrongSig).Reason);

        var noIr = new byte[48];
        Encoding.ASCII.GetBytes("DMAR").CopyTo(noIr, 0);
        noIr[0x25] = 0x02; // X2APIC_OPT_OUT without INTR_REMAP
        var noIrResult = HostIommuProbe.ParseDmarTable(noIr);
        Assert.IsFalse(noIrResult.Available);
        Assert.AreEqual(HostIommuReason.InterruptRemappingUnsupported, noIrResult.Reason);

        noIr[0x25] = 0x01;
        var okResult = HostIommuProbe.ParseDmarTable(noIr);
        Assert.IsTrue(okResult.Available);
        Assert.AreEqual(HostIommuReason.Ready, okResult.Reason);
    }

    [TestMethod]
    public void ParseIortTable_DetectsSmmuNodesAndRejectsMalformedOrNonSmmuTables()
    {
        byte[] BuildIort(params (byte Type, ushort Length)[] nodes)
        {
            int total = 48 + nodes.Sum(n => n.Length);
            var buf = new byte[total];
            Encoding.ASCII.GetBytes("IORT").CopyTo(buf, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x24, 4), (uint)nodes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x28, 4), 48u);
            int off = 48;
            foreach (var (type, len) in nodes)
            {
                buf[off] = type;
                BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 1, 2), len);
                off += len;
            }
            return buf;
        }

        Assert.IsFalse(HostIommuProbe.ParseIortTable(BuildIort((0, 16), (2, 24))).Available);
        Assert.IsTrue(HostIommuProbe.ParseIortTable(BuildIort((0, 16), (3, 20))).Available);
        Assert.IsTrue(HostIommuProbe.ParseIortTable(BuildIort((2, 24), (4, 32))).Available);

        // Zero-length node must terminate safely without looping.
        var malformed = new byte[64];
        Encoding.ASCII.GetBytes("IORT").CopyTo(malformed, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(0x24, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(0x28, 4), 48u);
        Assert.IsFalse(HostIommuProbe.ParseIortTable(malformed).Available);
    }

    [TestMethod]
    public void ProbeViaAcpi_RoutesByArchitectureAndVendor()
    {
        var dmar = new byte[48];
        Encoding.ASCII.GetBytes("DMAR").CopyTo(dmar, 0);
        dmar[0x25] = 0x01;

        var ivrs = new byte[48];
        Encoding.ASCII.GetBytes("IVRS").CopyTo(ivrs, 0);

        Assert.IsTrue(HostIommuProbe.ProbeViaAcpi(
            Architecture.X64,
            readCpuVendor: () => "GenuineIntel",
            readAcpiTable: sig => sig == 0x52414D44u ? dmar : null).Available);

        Assert.IsTrue(HostIommuProbe.ProbeViaAcpi(
            Architecture.X64,
            readCpuVendor: () => "AuthenticAMD",
            readAcpiTable: sig => sig == 0x53525649u ? ivrs : null).Available);

        Assert.AreEqual("GenuineIntel", CpuId.DecodeVendorId(0x756E6547u, 0x49656E69u, 0x6C65746Eu));
        Assert.AreEqual("AuthenticAMD", CpuId.DecodeVendorId(0x68747541u, 0x69746E65u, 0x444D4163u));
    }

    [TestMethod]
    [DataRow(Architecture.Arm64, false)]
    [DataRow(Architecture.Arm64, true)]
    [DataRow(Architecture.X64, false)]
    [DataRow(Architecture.X64, true)]
    public void GuestNeverUsesVidOrFirmware(Architecture arch, bool nested)
    {
        var role = nested ? HypervisorPartitionRole.NestedL1Guest : HypervisorPartitionRole.GuestOrOtherHypervisor;
        var status = HostIommuProbe.Probe(new(role, 0, 0x3C, arch),
            () => throw new AssertFailedException(), () => throw new AssertFailedException(), () => throw new AssertFailedException());
        Assert.AreEqual(new HostIommuStatus(false, HostIommuReason.GuestPartition, HostIommuProbeSource.HypervisorDetail), status);
    }

    [TestMethod]
    [DataRow(Architecture.Arm64, 0x0C, true)]
    [DataRow(Architecture.Arm64, 0x04, false)]
    [DataRow(Architecture.Arm64, 0x08, false)]
    [DataRow(Architecture.Arm64, 0x30, false)]
    [DataRow(Architecture.X64, 0x30, true)]
    [DataRow(Architecture.X64, 0x10, false)]
    [DataRow(Architecture.X64, 0x20, false)]
    [DataRow(Architecture.X64, 0x0C, false)]
    public void RootWithoutVidRequiresBothRuntimeRemappingBits(Architecture arch, int hardware, bool available)
    {
        int attempts = 0;
        var status = HostIommuProbe.Probe(new(HypervisorPartitionRole.HyperVRoot, 1UL << 44, (uint)hardware, arch),
            () => throw new AssertFailedException(), () => { attempts++; return null; }, () => throw new AssertFailedException());
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(HostIommuProbeSource.HypervisorDetail, status.Source);
        Assert.AreEqual(available, status.Available);
        Assert.AreEqual(available, status.Reason == HostIommuReason.Ready);
    }

    [TestMethod]
    public void VidPolicyDenialWinsOverHardwareFeatures()
    {
        var denied = new HostIommuStatus(false, HostIommuReason.DisabledByPolicy, HostIommuProbeSource.VidHypervisor);
        var root = new HypervisorDetail(HypervisorPartitionRole.HyperVRoot, 1UL << 44, 0x30, Architecture.X64);
        Assert.AreEqual(denied, HostIommuProbe.Probe(root,
            () => throw new AssertFailedException(), () => denied, () => throw new AssertFailedException()));
    }

    [TestMethod]
    public void OnlyConfirmedBareMetalUsesAcpiEvenWhenDetailIsUnavailable()
    {
        var firmware = new HostIommuStatus(true, HostIommuReason.Ready, HostIommuProbeSource.AcpiFirmwareTable);
        Assert.AreEqual(firmware, HostIommuProbe.Probe(new(HypervisorPartitionRole.NoHypervisor, 0, 0, Architecture.Arm64),
            () => throw new AssertFailedException(), () => throw new AssertFailedException(), () => firmware));
        HostIommuStatus Fallback(HypervisorPartitionRole? role) =>
            HostIommuProbe.Probe(null, () => role, () => null, () => firmware);
        Assert.AreEqual(firmware, Fallback(HypervisorPartitionRole.NoHypervisor));
        Assert.AreEqual(HostIommuProbeSource.CpuId, Fallback(HypervisorPartitionRole.GuestOrOtherHypervisor).Source);
        Assert.IsFalse(Fallback(HypervisorPartitionRole.HyperVRoot).Available);
        Assert.IsFalse(Fallback(null).Available);
    }

    [TestMethod]
    public void LiveHostProbe_ReturnsConsistentStatus()
    {
        var status = HyperVHostService.GetIommuStatus();
        Assert.AreEqual(status.Available, HyperVHostService.IsIommuEnabled());
        Assert.AreEqual(status.Available, status.Reason == HostIommuReason.Ready);
        Assert.AreEqual(status.Reason == HostIommuReason.RuntimeUnavailable, status.Source == HostIommuProbeSource.None);
    }
}
