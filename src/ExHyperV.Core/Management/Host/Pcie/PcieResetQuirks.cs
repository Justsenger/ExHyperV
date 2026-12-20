using System.Text.RegularExpressions;
using ExHyperV.Models;

namespace ExHyperV.Services;

/// <summary>
/// 已知 PCIe 硬件复位缺陷静态查表（来源：Linux drivers/pci/quirks.c 与 gnif/vendor-reset）。
/// 仅用于在设备选择器中提供非拦截的风险提示，不阻止直通。
/// </summary>
internal static partial class PcieResetQuirks
{
    [GeneratedRegex(@"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VenDevRegex();

    private static readonly HashSet<uint> AmdResetBugIds =
    [
        // AMD Polaris 10
        0x100267C0, 0x100267C1, 0x100267C2, 0x100267C4, 0x100267C7, 0x100267C8,
        0x100267C9, 0x100267CA, 0x100267CC, 0x100267CF, 0x100267D0, 0x100267DF, 0x10026FDF,
        // AMD Polaris 11
        0x100267E0, 0x100267E1, 0x100267E3, 0x100267E7, 0x100267E8, 0x100267E9,
        0x100267EB, 0x100267EF, 0x100267FF,
        // AMD Polaris 12
        0x10026980, 0x10026981, 0x10026985, 0x10026986, 0x10026987, 0x10026995, 0x10026997, 0x1002699F,
        // AMD Vega 10
        0x10026860, 0x10026861, 0x10026862, 0x10026863, 0x10026864,
        0x10026867, 0x10026868, 0x10026869, 0x1002686A, 0x1002686B, 0x1002686C, 0x1002686D, 0x1002686E, 0x1002686F,
        0x1002687F,
        // AMD Vega 20
        0x100266A0, 0x100266A1, 0x100266A2, 0x100266A3, 0x100266A4, 0x100266A7, 0x100266AF,
        // AMD Navi 10
        0x10027310, 0x10027312, 0x10027318, 0x10027319, 0x1002731A, 0x1002731B, 0x1002731E, 0x1002731F, 0x10021681,
        // AMD Navi 12
        0x10027360, 0x10027362,
        // AMD Navi 14
        0x10027340, 0x10027341, 0x10027347, 0x1002734F,
        // AMD Arcturus (Instinct MI100)
        0x1002738C,
    ];

    private static readonly HashSet<uint> BrokenResetIds =
    [
        // 假 FLR（S2）
        0x10221487, 0x1022148C, 0x1022149C, 0x10227901, 0x10221502, 0x102217F0,
        0x14C30616, 0x14C37925,
        0x80861502, 0x80861503,
        0xD0631000,
        // 假 FLR + SBR 后掉线
        0x80864905,
        // SBR 后掉线
        0x17CB1103, 0x17CB1107, 0x17CB0308,
        0x168C0030, 0x168C0032, 0x168C0033, 0x168C0034, 0x168C003C, 0x168C003E,
        0x1B211164,
        0x10DE22CE, 0x10DE22D0,
        0x177DA100,
        0x104CB005,
    ];

    internal static PcieResetQuirk Resolve(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return PcieResetQuirk.None;
        var match = VenDevRegex().Match(instanceId);
        if (!match.Success) return PcieResetQuirk.None;

        ushort vid = Convert.ToUInt16(match.Groups[1].Value, 16);
        ushort did = Convert.ToUInt16(match.Groups[2].Value, 16);
        uint key = ((uint)vid << 16) | did;

        if (AmdResetBugIds.Contains(key)) return PcieResetQuirk.AmdResetBug;
        if (BrokenResetIds.Contains(key)) return PcieResetQuirk.BrokenReset;
        // NVIDIA Hopper 数据中心 GPU（10DE:2340–237F）SBR 后掉线
        if (vid == 0x10DE && did >= 0x2340 && did <= 0x237F) return PcieResetQuirk.BrokenReset;

        return PcieResetQuirk.None;
    }
}
