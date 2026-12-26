using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct NVDRS_SETTING
{
    public uint version;
    public fixed char settingName[2048];
    public uint settingId;
    public uint settingType;
    public uint settingLocation;
    public uint isCurrentPredefined;
    public uint isPredefinedValid;
    public fixed byte predefinedUnion[4100];
    public fixed byte currentUnion[4100];
}
