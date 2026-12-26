using System.Runtime.InteropServices;
using System.Text.Json;

namespace ExHyperV.Tools;

// Read the allocated MEM_DES and MEM_LARGE_DES through Configuration Manager. Do not probe config space.
internal static partial class PciResources
{
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_First_Log_Conf(out nint config, uint node, uint flags);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Free_Log_Conf_Handle(nint config);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Next_Res_Des(out nint next, nint previous, uint kind, out uint type, uint flags);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Free_Res_Des_Handle(nint resource);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Res_Des_Data_Size(out uint size, nint resource, uint flags);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Res_Des_Data(nint resource, [Out] byte[] data, uint size, uint flags);

    internal static void Write(Utf8JsonWriter json, uint node)
    {
        int status = CM_Get_First_Log_Conf(out nint config, node, 2);
        if (status != 0) { json.WriteNumber("allocationError", status); return; }
        nint current = config;
        json.WriteStartArray("bars");
        try
        {
            for (int index = 0; index < 128; index++)
            {
                if (CM_Get_Next_Res_Des(out var next, current, 0, out uint type, 0) != 0) break;
                if (current != config) CM_Free_Res_Des_Handle(current);
                current = next;
                if (type is not (1 or 7) || CM_Get_Res_Des_Data_Size(out uint size, current, 0) != 0 || size is < 32 or > 65536) continue;
                byte[] data = new byte[size];
                if (CM_Get_Res_Des_Data(current, data, size, 0) == 0) Project(json, index, data);
            }
        }
        finally
        {
            json.WriteEndArray();
            if (current != config) CM_Free_Res_Des_Handle(current);
            CM_Free_Log_Conf_Handle(config);
        }
    }

    internal static void Project(Utf8JsonWriter json, int index, ReadOnlySpan<byte> data)
    {
        if (data.Length < 32) return;
        uint flags = BitConverter.ToUInt32(data[24..]);
        ulong first = BitConverter.ToUInt64(data[8..]), last = BitConverter.ToUInt64(data[16..]);
        if ((flags & 0x80) == 0 || last < first || last - first == ulong.MaxValue) return;
        json.WriteStartObject();
        json.WriteNumber("resourceIndex", index);
        json.WriteNumber("bytes", last - first + 1);
        json.WriteBoolean("prefetchable", (flags & 4) != 0);
        json.WriteNumber("allocationBits", last > uint.MaxValue ? 64 : 32);
        // A 64-bit BAR may be mapped below 4 GB. Do not claim 32-bit hardware from that allocation.
        if (last > uint.MaxValue) json.WriteNumber("barBits", 64);
        else json.WriteNull("barBits");
        json.WriteEndObject();
    }
}
