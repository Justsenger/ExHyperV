using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ExHyperV.Services;

internal sealed record HostInterfaceRow(Guid Id, uint Index, ulong Luid, string Name, string Description,
    uint OperStatus, bool Online, uint Type, uint PhysicalMedium, byte Flags, ulong Speed, string Mac, ulong Received, ulong Sent);

internal static unsafe partial class HostInterfaceTable
{
    // netioapi.h MIB_IF_ROW2 and the naturally aligned first row of MIB_IF_TABLE2.
    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        internal ulong Luid;
        internal uint Index;
        internal Guid Id;
        internal fixed char Alias[257];
        internal fixed char Description[257];
        internal uint AddressLength;
        internal fixed byte Address[32];
        internal fixed byte PermanentAddress[32];
        internal uint Mtu, Type, TunnelType, MediaType, PhysicalMedium, AccessType, DirectionType;
        internal byte Flags;
        internal uint OperStatus, AdminStatus, MediaConnectState;
        internal Guid NetworkGuid;
        internal uint ConnectionType;
        internal ulong TransmitSpeed, ReceiveSpeed, InOctets;
        internal fixed ulong InPacketStats[8];
        internal ulong OutOctets;
        internal fixed ulong OutPacketStats[8];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Table { internal uint Count; internal Row First; }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(out Table* table);
    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(Table* table);

    internal static IReadOnlyList<HostInterfaceRow> Read()
    {
        uint status = GetIfTable2(out var table);
        if (status != 0) throw new Win32Exception((int)status);
        try
        {
            var result = new List<HostInterfaceRow>(checked((int)table->Count));
            for (int i = 0; i < table->Count; i++)
            {
                var row = &table->First + i;
                result.Add(new(row->Id, row->Index, row->Luid, new string(row->Alias), new string(row->Description),
                    row->OperStatus, row->OperStatus == 1 && row->MediaConnectState != 2, row->Type, row->PhysicalMedium, row->Flags,
                    row->TransmitSpeed, Convert.ToHexString(new ReadOnlySpan<byte>(row->Address, (int)Math.Min(32, row->AddressLength))),
                    row->InOctets, row->OutOctets));
            }
            return result;
        }
        finally { FreeMibTable(table); }
    }
}
