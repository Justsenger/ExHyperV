# ExHyperV GPU Capability Check (Pure PowerShell + Native Windows DLLs, Zero Dependencies)
# Source: https://check.exhyperv.com
# Supports Windows 10 / 11 / Server (x64 & ARM64)

param(
  [string]$Endpoint = "https://api.exhyperv.com/api/gpu-report",
  [switch]$NoUpload,
  [switch]$RawJson
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

function Write-ProbeStep {
  param([string]$Message)
  if (-not $RawJson) {
    Write-Host ("[ExHyperV] {0}" -f $Message) -ForegroundColor DarkGray
  }
}

Write-ProbeStep "Script loaded. Preparing GPU probe..."

# Block 32-bit PowerShell (x86 / WOW64) on 64-bit Windows to prevent false negatives
if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) {
  Write-Host ""
  Write-Host "Error: 32-bit PowerShell (x86) detected on 64-bit Windows." -ForegroundColor Red
  Write-Host "Please re-run in 64-bit PowerShell or Windows Terminal." -ForegroundColor Yellow
  return
}

# Ensure TLS 1.2+ and disable Expect: 100-continue on Windows PowerShell 5.1
try {
  [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
  try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 12288 } catch {}
  [Net.ServicePointManager]::Expect100Continue = $false
} catch {}

$probeCSharp = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class ExHyperVGpuCheckV2
{
    public class AdapterInfo
    {
        public string Name;
        public string VendorId;
        public string DeviceId;
        public uint SubSysId;
        public uint Revision;
        public long AdapterLuid;
        public string LuidKey = "";
        public bool KmtQuerySucceeded;
        public bool RenderSupported = true;
        public string PnpInstanceId = "";
        public long DedicatedVramMB;
        public long SharedMemMB;
        public bool IsSoftware;
        public string UmdDriverVersion;
        public string WddmVersion;
        public bool Dx12Supported;
        public string Dx12FeatureLevel;
        public bool Dx11Supported;
        public string Dx11FeatureLevel;
        public bool DirectMlSupported;
        public int DecodeProfileCount;
        public List<string> DecodeCodecs = new List<string>();
    }

    public class DisplayAdapterInfo
    {
        public string Name = "";
        public string DeviceId = "";
        public bool IsRemoteSession;
    }

    public class OpenGlInfo
    {
        public bool Supported;
        public string Version = "";
        public string Vendor = "";
        public string Renderer = "";
    }

    public class VulkanDeviceInfo
    {
        public string Name;
        public string VendorId;
        public string DeviceId;
        public string ApiVersion;
        public string DeviceType;
        public bool DeviceVerified;
    }

    public class OpenClDeviceInfo
    {
        public string VendorId = "";
        public string Name = "";
    }

    public class ComputeInfo
    {
        public bool CudaSupported;
        public string CudaVersion = "";
        public List<string> CudaDevices = new List<string>();
        public List<OpenClDeviceInfo> OpenClDevices = new List<OpenClDeviceInfo>();
    }

    public class EncodeInfo
    {
        public bool Supported;
        public List<string> Codecs = new List<string>();
        public List<string> Encoders = new List<string>();
    }

    // ---- Common Win32 ----
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr hModule);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, byte[] buffer, int length, out int returnLength);

    public static string ProbeHostOsBuild()
    {
        try
        {
            byte[] buf = new byte[112];
            int retLen;
            if (NtQuerySystemInformation(0x9F, buf, buf.Length, out retLen) == 0 && retLen >= 48)
            {
                string iface = Encoding.ASCII.GetString(buf, 16, 4).Trim('\0', ' ');
                if (string.Equals(iface, "Hv#1", StringComparison.Ordinal))
                {
                    uint build = BitConverter.ToUInt32(buf, 32);
                    uint svcNum = BitConverter.ToUInt32(buf, 44) & 0xFFFFFFu;
                    if (build >= 10240 && build < 100000)
                        return svcNum > 0 ? string.Format("{0}.{1}", build, svcNum) : build.ToString();
                }
            }
        }
        catch { }
        return "";
    }

    // ---- Active Primary Present Adapter (EnumDisplayDevicesW, language-agnostic) ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    public static DisplayAdapterInfo ProbePresentAdapter()
    {
        const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
        const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;
        var res = new DisplayAdapterInfo { IsRemoteSession = GetSystemMetrics(0x1000) != 0 };
        string fbName = "";
        string fbId = "";
        try
        {
            for (uint i = 0; i < 32; i++)
            {
                var dd = new DISPLAY_DEVICEW();
                dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICEW));
                if (!EnumDisplayDevicesW(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
                {
                    string name = (dd.DeviceString ?? "").Trim();
                    string id = (dd.DeviceID ?? "").Trim();
                    if ((dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0 && !string.IsNullOrEmpty(name))
                    {
                        res.Name = name;
                        res.DeviceId = id;
                        return res;
                    }
                    if (string.IsNullOrEmpty(fbName) && !string.IsNullOrEmpty(name))
                    {
                        fbName = name;
                        fbId = id;
                    }
                }
            }
        }
        catch { }
        res.Name = fbName;
        res.DeviceId = fbId;
        return res;
    }

    // ---- WDDM Driver Model Version (D3DKMT) ----
    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_OPENADAPTERFROMLUID
    {
        public LUID AdapterLuid;
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERY_PHYSICAL_ADAPTER_PNP_KEY
    {
        public uint PhysicalAdapterIndex;
        public uint PnPKeyType;
        public IntPtr pDest;
        public IntPtr pCchDest;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref D3DKMT_OPENADAPTERFROMLUID pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

    public static string ParseInstanceIdFromHardwareKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        const string prefix = "\\REGISTRY\\MACHINE\\SYSTEM\\";
        const string suffix = "\\Device Parameters";
        if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return "";

        int bodyLen = key.Length - prefix.Length - suffix.Length;
        if (bodyLen <= 0) return "";
        string relative = key.Substring(prefix.Length, bodyLen);
        int sep = relative.IndexOf('\\');
        if (sep <= 0) return "";
        string controlSet = relative.Substring(0, sep);
        bool validCs = string.Equals(controlSet, "CurrentControlSet", StringComparison.OrdinalIgnoreCase);
        if (!validCs && controlSet.Length == 13 && controlSet.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase))
        {
            validCs = char.IsDigit(controlSet[10]) && char.IsDigit(controlSet[11]) && char.IsDigit(controlSet[12]);
        }
        if (!validCs) return "";

        relative = relative.Substring(sep + 1);
        if (!relative.StartsWith("Enum\\", StringComparison.OrdinalIgnoreCase)) return "";
        string id = relative.Substring(5).Trim();
        string[] parts = id.Split('\\');
        if (parts.Length < 2) return "";
        for (int i = 0; i < parts.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(parts[i])) return "";
        }
        return id;
    }

    private static void PopulateKmtAdapterIdentity(long adapterLuid, AdapterInfo info)
    {
        uint low = (uint)(adapterLuid & 0xFFFFFFFFL);
        int high = (int)(adapterLuid >> 32);
        info.AdapterLuid = adapterLuid;
        info.LuidKey = string.Format("{0:X8}:{1:X8}", (uint)high, low);
        info.WddmVersion = "";
        info.PnpInstanceId = "";

        try
        {
            var open = new D3DKMT_OPENADAPTERFROMLUID
            {
                AdapterLuid = new LUID { LowPart = low, HighPart = high }
            };
            if (D3DKMTOpenAdapterFromLuid(ref open) != 0 || open.hAdapter == 0) return;
            try
            {
                IntPtr pDword = Marshal.AllocHGlobal(4);
                try
                {
                    // Type 13: KMTQAITYPE_DRIVERVERSION (WDDM version)
                    Marshal.WriteInt32(pDword, 0);
                    var qVer = new D3DKMT_QUERYADAPTERINFO
                    {
                        hAdapter = open.hAdapter,
                        Type = 13,
                        pPrivateDriverData = pDword,
                        PrivateDriverDataSize = 4
                    };
                    if (D3DKMTQueryAdapterInfo(ref qVer) == 0)
                    {
                        uint ver = (uint)Marshal.ReadInt32(pDword);
                        if (ver >= 1000 && ver < 10000)
                            info.WddmVersion = string.Format("{0}.{1}", ver / 1000, (ver % 1000) / 100);
                    }

                    // Type 15: KMTQAITYPE_ADAPTERTYPE (bit 0 = RenderSupported)
                    Marshal.WriteInt32(pDword, 0);
                    var qType = new D3DKMT_QUERYADAPTERINFO
                    {
                        hAdapter = open.hAdapter,
                        Type = 15,
                        pPrivateDriverData = pDword,
                        PrivateDriverDataSize = 4
                    };
                    if (D3DKMTQueryAdapterInfo(ref qType) == 0)
                    {
                        uint flags = (uint)Marshal.ReadInt32(pDword);
                        info.KmtQuerySucceeded = true;
                        info.RenderSupported = (flags & 1u) != 0;
                    }

                    // Type 30: KMTQAITYPE_PHYSICALADAPTERCOUNT + Type 41: KMTQAITYPE_PHYSICALADAPTERPNPKEY
                    Marshal.WriteInt32(pDword, 0);
                    var qCount = new D3DKMT_QUERYADAPTERINFO
                    {
                        hAdapter = open.hAdapter,
                        Type = 30,
                        pPrivateDriverData = pDword,
                        PrivateDriverDataSize = 4
                    };
                    if (D3DKMTQueryAdapterInfo(ref qCount) == 0 && (uint)Marshal.ReadInt32(pDword) == 1u)
                    {
                        const int capacityChars = 1024;
                        IntPtr pDest = Marshal.AllocHGlobal(capacityChars * 2);
                        IntPtr pCch = Marshal.AllocHGlobal(4);
                        int pnpStructSize = Marshal.SizeOf(typeof(D3DKMT_QUERY_PHYSICAL_ADAPTER_PNP_KEY));
                        IntPtr pPnp = Marshal.AllocHGlobal(pnpStructSize);
                        try
                        {
                            Marshal.WriteInt32(pCch, capacityChars);
                            var pnpReq = new D3DKMT_QUERY_PHYSICAL_ADAPTER_PNP_KEY
                            {
                                PhysicalAdapterIndex = 0,
                                PnPKeyType = 1, // D3DKMT_PNP_KEY_HARDWARE
                                pDest = pDest,
                                pCchDest = pCch
                            };
                            Marshal.StructureToPtr(pnpReq, pPnp, false);
                            var qPnp = new D3DKMT_QUERYADAPTERINFO
                            {
                                hAdapter = open.hAdapter,
                                Type = 41,
                                pPrivateDriverData = pPnp,
                                PrivateDriverDataSize = (uint)pnpStructSize
                            };
                            if (D3DKMTQueryAdapterInfo(ref qPnp) == 0)
                            {
                                uint cch = (uint)Marshal.ReadInt32(pCch);
                                if (cch >= 2 && cch <= capacityChars)
                                {
                                    string hwKey = Marshal.PtrToStringUni(pDest, (int)cch - 1);
                                    if (!string.IsNullOrEmpty(hwKey) && hwKey.IndexOf('\0') < 0)
                                        info.PnpInstanceId = ParseInstanceIdFromHardwareKey(hwKey);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(pPnp);
                            Marshal.FreeHGlobal(pCch);
                            Marshal.FreeHGlobal(pDest);
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(pDword); }
            }
            finally
            {
                var close = new D3DKMT_CLOSEADAPTER { hAdapter = open.hAdapter };
                D3DKMTCloseAdapter(ref close);
            }
        }
        catch { }
    }

    // ---- DXGI + D3D12 + DirectML + D3D11 + D3D11VideoDevice ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D12_COMMAND_QUEUE_DESC
    {
        public int Type;
        public int Priority;
        public int Flags;
        public uint NodeMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("d3d12.dll")]
    private static extern int D3D12CreateDevice(IntPtr pAdapter, int minimumFeatureLevel, ref Guid riid, out IntPtr ppDevice);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        int[] featureLevels,
        uint featureLevelsCount,
        uint sdkVersion,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Del(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Del(IntPtr adapter, out DXGI_ADAPTER_DESC1 desc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CheckInterfaceSupportDel(IntPtr adapter, ref Guid interfaceName, out long umdVersion);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDel(IntPtr obj, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDel(IntPtr obj);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateCommandQueueDel(IntPtr dev12, ref D3D12_COMMAND_QUEUE_DESC desc, ref Guid riid, out IntPtr ppQueue);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDel(IntPtr dev11, ref D3D11_TEXTURE2D_DESC desc, IntPtr initData, out IntPtr ppTex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetVideoDecoderProfileCountDel(IntPtr videoDevice);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetVideoDecoderProfileDel(IntPtr videoDevice, uint index, out Guid decoderProfile);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DmlCreateDeviceDel(IntPtr d3d12Device, uint flags, ref Guid riid, out IntPtr ppDevice);

    private static T GetComMethod<T>(IntPtr comObj, int vtableIndex) where T : class
    {
        IntPtr vtable = Marshal.ReadIntPtr(comObj);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtable, vtableIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(T)) as T;
    }

    private static void SafeRelease(IntPtr comObj)
    {
        if (comObj == IntPtr.Zero) return;
        try { GetComMethod<ReleaseDel>(comObj, 2)(comObj); } catch { }
    }

    private static string FormatFeatureLevel(int fl)
    {
        switch (fl)
        {
            case 0xc200: return "12_2";
            case 0xc100: return "12_1";
            case 0xc000: return "12_0";
            case 0xb100: return "11_1";
            case 0xb000: return "11_0";
            case 0xa100: return "10_1";
            case 0xa000: return "10_0";
            default: return "";
        }
    }

    private static readonly string[] DecodeOrder = new string[]
    {
        "H.264", "HEVC", "HEVC-10bit", "VP9", "VP9-10bit", "AV1", "AV1-Profile1"
    };

    private static readonly string[] EncodeOrder = new string[]
    {
        "H.264", "HEVC", "VP9", "AV1"
    };

    private static readonly Dictionary<Guid, string> KnownDecodeProfiles = new Dictionary<Guid, string>
    {
        { new Guid("1b81be68-a0c7-11d3-b984-00c04f2e73c5"), "H.264" },
        { new Guid("5b11d51b-2f4c-4452-bcc3-09f2a1160cc0"), "HEVC" },
        { new Guid("107af0e0-ef1a-4d19-aba8-67a163073d13"), "HEVC-10bit" },
        { new Guid("463707f8-a1d0-4585-876d-83aa6d60b89e"), "VP9" },
        { new Guid("a4c749ef-6ecf-48aa-8448-50a7a1165ff7"), "VP9-10bit" },
        { new Guid("b8be4ccb-cf53-46ba-8d59-d6b8a6da5d2a"), "AV1" },
        { new Guid("6936ff0f-45b1-4163-9cc1-646ef6946108"), "AV1-Profile1" }
    };

    private static bool TryProbeDirectMl(IntPtr dev12)
    {
        IntPtr dmlLib = LoadLibrary("DirectML.dll");
        if (dmlLib == IntPtr.Zero) return false;
        try
        {
            IntPtr pCreate = GetProcAddress(dmlLib, "DMLCreateDevice");
            if (pCreate == IntPtr.Zero) return false;
            var dmlCreate = Marshal.GetDelegateForFunctionPointer<DmlCreateDeviceDel>(pCreate);
            Guid iidDmlDevice = new Guid("6dbd6437-96fd-423f-a98c-ae5e7c2a573f");
            IntPtr dmlDev;
            if (dmlCreate(dev12, 0, ref iidDmlDevice, out dmlDev) == 0 && dmlDev != IntPtr.Zero)
            {
                SafeRelease(dmlDev);
                return true;
            }
        }
        catch { }
        finally { FreeLibrary(dmlLib); }
        return false;
    }

    public static List<AdapterInfo> ProbeAdapters()
    {
        var list = new List<AdapterInfo>();
        Guid iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Guid iidD3D12Device = new Guid("189819f1-1db6-4b57-be54-1821339b85f7");
        Guid iidD3D12Queue = new Guid("0ec870a6-5d7e-4c22-8cfc-5baae07616ed");
        Guid iidD3D11VideoDevice = new Guid("10EC4D5B-975A-4689-B9E4-D0AAC30FE333");

        IntPtr factory;
        if (CreateDXGIFactory1(ref iidFactory1, out factory) != 0 || factory == IntPtr.Zero) return list;

        try
        {
            var enumAdapters1 = GetComMethod<EnumAdapters1Del>(factory, 12);
            for (uint i = 0; i < 16; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, out adapter) != 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var getDesc1 = GetComMethod<GetDesc1Del>(adapter, 10);
                    DXGI_ADAPTER_DESC1 desc;
                    if (getDesc1(adapter, out desc) != 0) continue;

                    var info = new AdapterInfo
                    {
                        Name = (desc.Description ?? "").Trim(),
                        VendorId = desc.VendorId.ToString("X4"),
                        DeviceId = desc.DeviceId.ToString("X4"),
                        SubSysId = desc.SubSysId,
                        Revision = desc.Revision,
                        DedicatedVramMB = (long)(desc.DedicatedVideoMemory.ToUInt64() / (1024UL * 1024UL)),
                        SharedMemMB = (long)(desc.SharedSystemMemory.ToUInt64() / (1024UL * 1024UL)),
                        IsSoftware = (desc.Flags & 3u) != 0,
                        UmdDriverVersion = ""
                    };
                    PopulateKmtAdapterIdentity(desc.AdapterLuid, info);

                    try
                    {
                        Guid iidDxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                        long umdVer;
                        if (GetComMethod<CheckInterfaceSupportDel>(adapter, 9)(adapter, ref iidDxgiDevice, out umdVer) == 0 && umdVer != 0)
                        {
                            ulong u = (ulong)umdVer;
                            info.UmdDriverVersion = string.Format("{0}.{1}.{2}.{3}",
                                (u >> 48) & 0xFFFF, (u >> 32) & 0xFFFF, (u >> 16) & 0xFFFF, u & 0xFFFF);
                        }
                    }
                    catch { }

                    // D3D12 + Direct CommandQueue smoke test + per-adapter DirectML
                    int[] levels12 = new int[] { 0xc200, 0xc100, 0xc000, 0xb100, 0xb000 };
                    for (int li = 0; li < levels12.Length; li++)
                    {
                        try
                        {
                            IntPtr dev12;
                            if (D3D12CreateDevice(adapter, levels12[li], ref iidD3D12Device, out dev12) == 0 && dev12 != IntPtr.Zero)
                            {
                                try
                                {
                                    var qDesc = new D3D12_COMMAND_QUEUE_DESC { Type = 0, Priority = 0, Flags = 0, NodeMask = 0 };
                                    IntPtr queue;
                                    if (GetComMethod<CreateCommandQueueDel>(dev12, 8)(dev12, ref qDesc, ref iidD3D12Queue, out queue) == 0 && queue != IntPtr.Zero)
                                    {
                                        SafeRelease(queue);
                                        info.Dx12Supported = true;
                                        info.Dx12FeatureLevel = FormatFeatureLevel(levels12[li]);
                                        info.DirectMlSupported = TryProbeDirectMl(dev12);
                                    }
                                }
                                finally { SafeRelease(dev12); }
                                if (info.Dx12Supported) break;
                            }
                        }
                        catch { break; }
                    }

                    // D3D11 + 16x16 RenderTarget Texture2D smoke test + D3D11VideoDevice decode profiles
                    try
                    {
                        int[] levels11 = new int[] { 0xb100, 0xb000, 0xa100, 0xa000 };
                        IntPtr dev11, ctx11;
                        int fl11;
                        if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, levels11, (uint)levels11.Length, 7, out dev11, out fl11, out ctx11) == 0 && dev11 != IntPtr.Zero)
                        {
                            try
                            {
                                var texDesc = new D3D11_TEXTURE2D_DESC
                                {
                                    Width = 16, Height = 16, MipLevels = 1, ArraySize = 1,
                                    Format = 28, SampleCount = 1, SampleQuality = 0,
                                    Usage = 0, BindFlags = 0x20, CPUAccessFlags = 0, MiscFlags = 0
                                };
                                IntPtr tex;
                                if (GetComMethod<CreateTexture2DDel>(dev11, 5)(dev11, ref texDesc, IntPtr.Zero, out tex) == 0 && tex != IntPtr.Zero)
                                {
                                    SafeRelease(tex);
                                    info.Dx11Supported = true;
                                    info.Dx11FeatureLevel = FormatFeatureLevel(fl11);
                                }

                                var qi = GetComMethod<QueryInterfaceDel>(dev11, 0);
                                IntPtr vdev;
                                if (qi(dev11, ref iidD3D11VideoDevice, out vdev) == 0 && vdev != IntPtr.Zero)
                                {
                                    try
                                    {
                                        uint count = GetComMethod<GetVideoDecoderProfileCountDel>(vdev, 11)(vdev);
                                        info.DecodeProfileCount = (int)count;
                                        var getProf = GetComMethod<GetVideoDecoderProfileDel>(vdev, 12);
                                        var found = new HashSet<string>();
                                        for (uint pi = 0; pi < count && pi < 128; pi++)
                                        {
                                            Guid g;
                                            if (getProf(vdev, pi, out g) == 0 && KnownDecodeProfiles.ContainsKey(g))
                                                found.Add(KnownDecodeProfiles[g]);
                                        }
                                        foreach (string codec in DecodeOrder)
                                        {
                                            if (found.Contains(codec)) info.DecodeCodecs.Add(codec);
                                        }
                                    }
                                    finally { SafeRelease(vdev); }
                                }
                            }
                            finally
                            {
                                SafeRelease(ctx11);
                                SafeRelease(dev11);
                            }
                        }
                    }
                    catch { }

                    list.Add(info);
                }
                finally { SafeRelease(adapter); }
            }
        }
        finally { SafeRelease(factory); }

        return list;
    }

    // ---- OpenGL (hidden Win32 window + WGL + glFinish smoke test) ----
    [StructLayout(LayoutKind.Sequential)]
    private struct PIXELFORMATDESCRIPTOR
    {
        public ushort nSize, nVersion;
        public uint dwFlags;
        public byte iPixelType, cColorBits, cRedBits, cRedShift, cGreenBits, cGreenShift, cBlueBits, cBlueShift;
        public byte cAlphaBits, cAlphaShift, cAccumBits, cAccumRedBits, cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits;
        public byte cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved;
        public uint dwLayerMask, dwVisibleMask, dwDamageMask;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr WndProcDel(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern int ChoosePixelFormat(IntPtr hdc, ref PIXELFORMATDESCRIPTOR ppfd);

    [DllImport("gdi32.dll")]
    private static extern int DescribePixelFormat(IntPtr hdc, int iPixelFormat, uint nBytes, ref PIXELFORMATDESCRIPTOR ppfd);

    [DllImport("gdi32.dll")]
    private static extern bool SetPixelFormat(IntPtr hdc, int format, ref PIXELFORMATDESCRIPTOR ppfd);

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglCreateContext(IntPtr hdc);

    [DllImport("opengl32.dll")]
    private static extern bool wglMakeCurrent(IntPtr hdc, IntPtr hglrc);

    [DllImport("opengl32.dll")]
    private static extern bool wglDeleteContext(IntPtr hglrc);

    [DllImport("opengl32.dll")]
    private static extern IntPtr glGetString(uint name);

    [DllImport("opengl32.dll")]
    private static extern void glFinish();

    private static bool TryReadOpenGl(IntPtr hdc, int fmt, ref PIXELFORMATDESCRIPTOR pfd, OpenGlInfo result)
    {
        if (fmt <= 0 || !SetPixelFormat(hdc, fmt, ref pfd)) return false;
        IntPtr hglrc = wglCreateContext(hdc);
        if (hglrc == IntPtr.Zero) return false;
        try
        {
            if (!wglMakeCurrent(hdc, hglrc)) return false;
            try
            {
                string vendor = Marshal.PtrToStringAnsi(glGetString(0x1F00)) ?? "";
                string renderer = Marshal.PtrToStringAnsi(glGetString(0x1F01)) ?? "";
                string version = Marshal.PtrToStringAnsi(glGetString(0x1F02)) ?? "";
                if (string.IsNullOrEmpty(renderer) || renderer.IndexOf("GDI Generic", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                glFinish();
                result.Vendor = vendor;
                result.Renderer = renderer;
                result.Version = version.Split(' ')[0];
                result.Supported = true;
                return true;
            }
            finally { wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); }
        }
        finally { wglDeleteContext(hglrc); }
    }

    public static OpenGlInfo ProbeOpenGl()
    {
        var result = new OpenGlInfo();
        string clsName = "ExHyperVGLCheck_" + Guid.NewGuid().ToString("N");
        IntPtr hInst = GetModuleHandle(null);
        WndProcDel wndProc = delegate(IntPtr h, uint m, IntPtr w, IntPtr l) { return DefWindowProc(h, m, w, l); };

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
            style = 0x0020,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
            hInstance = hInst,
            lpszClassName = clsName
        };

        if (RegisterClassEx(ref wc) == 0) return result;
        try
        {
            IntPtr hwnd = CreateWindowEx(0, clsName, "ExHyperVGLCheck", 0, 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) return result;
            IntPtr hdc = GetDC(hwnd);
            int maxFmt = 0;
            try
            {
                var pfd = new PIXELFORMATDESCRIPTOR
                {
                    nSize = (ushort)Marshal.SizeOf(typeof(PIXELFORMATDESCRIPTOR)),
                    nVersion = 1, dwFlags = 0x25, iPixelType = 0, cColorBits = 32, cDepthBits = 24
                };
                int fmt = ChoosePixelFormat(hdc, ref pfd);
                if (TryReadOpenGl(hdc, fmt, ref pfd, result)) return result;
                var probePfd = new PIXELFORMATDESCRIPTOR();
                maxFmt = DescribePixelFormat(hdc, 1, 40, ref probePfd);
            }
            finally
            {
                if (hdc != IntPtr.Zero) ReleaseDC(hwnd, hdc);
                DestroyWindow(hwnd);
            }

            int limit = Math.Min(maxFmt, 32);
            for (int i = 1; i <= limit; i++)
            {
                IntPtr h2 = CreateWindowEx(0, clsName, "ExHyperVGLCheck", 0, 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
                if (h2 == IntPtr.Zero) break;
                IntPtr dc2 = GetDC(h2);
                try
                {
                    var pi = new PIXELFORMATDESCRIPTOR();
                    DescribePixelFormat(dc2, i, 40, ref pi);
                    if ((pi.dwFlags & 0x24u) == 0x24u && pi.iPixelType == 0)
                    {
                        if (TryReadOpenGl(dc2, i, ref pi, result)) return result;
                    }
                }
                finally
                {
                    if (dc2 != IntPtr.Zero) ReleaseDC(h2, dc2);
                    DestroyWindow(h2);
                }
            }
        }
        catch { }
        finally
        {
            UnregisterClass(clsName, hInst);
            GC.KeepAlive(wndProc);
        }
        return result;
    }

    // ---- Vulkan (dynamic vulkan-1.dll + vkCreateDevice smoke test) ----
    [StructLayout(LayoutKind.Sequential)]
    private struct VkApplicationInfo
    {
        public uint sType; public IntPtr pNext; public IntPtr pApplicationName;
        public uint applicationVersion; public IntPtr pEngineName; public uint engineVersion; public uint apiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VkInstanceCreateInfo
    {
        public uint sType; public IntPtr pNext; public uint flags; public IntPtr pApplicationInfo;
        public uint enabledLayerCount; public IntPtr ppEnabledLayerNames;
        public uint enabledExtensionCount; public IntPtr ppEnabledExtensionNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VkDeviceQueueCreateInfo
    {
        public uint sType; public IntPtr pNext; public uint flags;
        public uint queueFamilyIndex; public uint queueCount; public IntPtr pQueuePriorities;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VkDeviceCreateInfo
    {
        public uint sType; public IntPtr pNext; public uint flags;
        public uint queueCreateInfoCount; public IntPtr pQueueCreateInfos;
        public uint enabledLayerCount; public IntPtr ppEnabledLayerNames;
        public uint enabledExtensionCount; public IntPtr ppEnabledExtensionNames;
        public IntPtr pEnabledFeatures;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VkCreateInstanceDel(ref VkInstanceCreateInfo createInfo, IntPtr allocator, out IntPtr instance);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void VkDestroyInstanceDel(IntPtr instance, IntPtr allocator);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VkEnumeratePhysicalDevicesDel(IntPtr instance, ref uint count, IntPtr[] devices);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void VkGetPhysicalDevicePropertiesDel(IntPtr device, IntPtr propertiesBuf);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VkCreateDeviceDel(IntPtr physDev, ref VkDeviceCreateInfo createInfo, IntPtr allocator, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void VkDestroyDeviceDel(IntPtr device, IntPtr allocator);

    public static List<VulkanDeviceInfo> ProbeVulkan()
    {
        var list = new List<VulkanDeviceInfo>();
        IntPtr lib = LoadLibrary("vulkan-1.dll");
        if (lib == IntPtr.Zero) return list;
        try
        {
            IntPtr pCreate = GetProcAddress(lib, "vkCreateInstance");
            IntPtr pDestroy = GetProcAddress(lib, "vkDestroyInstance");
            IntPtr pEnum = GetProcAddress(lib, "vkEnumeratePhysicalDevices");
            IntPtr pProps = GetProcAddress(lib, "vkGetPhysicalDeviceProperties");
            IntPtr pCreateDev = GetProcAddress(lib, "vkCreateDevice");
            IntPtr pDestroyDev = GetProcAddress(lib, "vkDestroyDevice");
            if (pCreate == IntPtr.Zero || pEnum == IntPtr.Zero || pProps == IntPtr.Zero) return list;

            var vkCreate = Marshal.GetDelegateForFunctionPointer<VkCreateInstanceDel>(pCreate);
            var vkDestroy = Marshal.GetDelegateForFunctionPointer<VkDestroyInstanceDel>(pDestroy);
            var vkEnum = Marshal.GetDelegateForFunctionPointer<VkEnumeratePhysicalDevicesDel>(pEnum);
            var vkProps = Marshal.GetDelegateForFunctionPointer<VkGetPhysicalDevicePropertiesDel>(pProps);
            var vkCreateDev = pCreateDev != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<VkCreateDeviceDel>(pCreateDev) : null;
            var vkDestroyDev = pDestroyDev != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<VkDestroyDeviceDel>(pDestroyDev) : null;

            var appInfo = new VkApplicationInfo { sType = 0, apiVersion = (1u << 22) | (0u << 12) };
            IntPtr pApp = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(VkApplicationInfo)));
            IntPtr instance = IntPtr.Zero;
            try
            {
                Marshal.StructureToPtr(appInfo, pApp, false);
                var ci = new VkInstanceCreateInfo { sType = 1, pApplicationInfo = pApp };
                if (vkCreate(ref ci, IntPtr.Zero, out instance) != 0 || instance == IntPtr.Zero) return list;

                uint count = 0;
                if (vkEnum(instance, ref count, null) != 0 || count == 0) return list;
                var devs = new IntPtr[count];
                if (vkEnum(instance, ref count, devs) != 0) return list;

                IntPtr buf = Marshal.AllocHGlobal(1024);
                IntPtr pPrio = Marshal.AllocHGlobal(4);
                Marshal.Copy(new float[] { 1.0f }, 0, pPrio, 1);
                IntPtr pQueueInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(VkDeviceQueueCreateInfo)));
                try
                {
                    var qci = new VkDeviceQueueCreateInfo { sType = 2, queueFamilyIndex = 0, queueCount = 1, pQueuePriorities = pPrio };
                    Marshal.StructureToPtr(qci, pQueueInfo, false);

                    foreach (var d in devs)
                    {
                        vkProps(d, buf);
                        uint apiVer = (uint)Marshal.ReadInt32(buf, 0);
                        uint vendorId = (uint)Marshal.ReadInt32(buf, 8);
                        uint deviceId = (uint)Marshal.ReadInt32(buf, 12);
                        uint devType = (uint)Marshal.ReadInt32(buf, 16);
                        byte[] nameBytes = new byte[256];
                        Marshal.Copy(IntPtr.Add(buf, 20), nameBytes, 0, 256);
                        int nul = Array.IndexOf(nameBytes, (byte)0);
                        string name = Encoding.UTF8.GetString(nameBytes, 0, nul >= 0 ? nul : 256).Trim();

                        string typeStr = devType == 1 ? "integrated" : devType == 2 ? "discrete" : devType == 3 ? "virtual" : devType == 4 ? "cpu" : "other";
                        string verStr = string.Format("{0}.{1}.{2}", (apiVer >> 22) & 0x7Fu, (apiVer >> 12) & 0x3FFu, apiVer & 0xFFFu);

                        bool verified = false;
                        if (devType != 4 && vkCreateDev != null && vkDestroyDev != null)
                        {
                            var dci = new VkDeviceCreateInfo { sType = 3, queueCreateInfoCount = 1, pQueueCreateInfos = pQueueInfo };
                            IntPtr logDev;
                            if (vkCreateDev(d, ref dci, IntPtr.Zero, out logDev) == 0 && logDev != IntPtr.Zero)
                            {
                                verified = true;
                                vkDestroyDev(logDev, IntPtr.Zero);
                            }
                        }

                        if (verified)
                        {
                            list.Add(new VulkanDeviceInfo
                            {
                                Name = name,
                                VendorId = vendorId.ToString("X4"),
                                DeviceId = deviceId.ToString("X4"),
                                ApiVersion = verStr,
                                DeviceType = typeStr,
                                DeviceVerified = true
                            });
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(pQueueInfo);
                    Marshal.FreeHGlobal(pPrio);
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                if (instance != IntPtr.Zero) vkDestroy(instance, IntPtr.Zero);
                Marshal.FreeHGlobal(pApp);
            }
        }
        catch { }
        finally { FreeLibrary(lib); }
        return list;
    }

    // ---- Media Foundation Hardware Video Encoders (Vendor Attribute + Brand Filter + ActivateObject) ----
    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFTEnumEx(Guid guidCategory, uint flags, IntPtr pInputType, IntPtr pOutputType, out IntPtr pppMFTActivate, out uint pnumMFTActivate);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAllocatedStringDel(IntPtr attr, ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ActivateObjectDel(IntPtr act, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ShutdownObjectDel(IntPtr act);

    private static bool VendorMatchesMft(string normVen, string mftVenAttr, string lowName)
    {
        if (string.IsNullOrEmpty(normVen)) return true;
        bool isQcom = (normVen == "4D4F4351" || normVen == "5143");
        if (!string.IsNullOrEmpty(mftVenAttr))
        {
            string up = mftVenAttr.ToUpperInvariant();
            if (isQcom)
            {
                if (up.Contains("10DE") || up.Contains("8086") || up.Contains("1002")) return false;
            }
            else if (up.Contains("VEN_"))
            {
                if (!up.Contains("VEN_" + normVen)) return false;
            }
        }
        if (isQcom && (lowName.Contains("nvidia") || lowName.Contains("intel") || lowName.Contains("amd"))) return false;
        if (normVen == "10DE" && (lowName.Contains("qcom") || lowName.Contains("intel") || lowName.Contains("amd"))) return false;
        if (normVen == "8086" && (lowName.Contains("qcom") || lowName.Contains("nvidia") || lowName.Contains("amd"))) return false;
        if (normVen == "1002" && (lowName.Contains("qcom") || lowName.Contains("nvidia") || lowName.Contains("intel"))) return false;
        return true;
    }

    public static EncodeInfo ProbeHardwareEncoders(string adapterVendorId)
    {
        var res = new EncodeInfo { Supported = false };
        Guid mftCatEncoder = new Guid("f79eac7d-e545-4387-bdee-d647d7bde42a");
        Guid attrFriendlyName = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");
        Guid attrHardwareVendor = new Guid("3aecb0cc-035b-4bcc-8185-2b8d551ef3af");
        Guid iidImfTransform = new Guid("bf94c121-5b05-4e6f-8000-ba598961414d");
        const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
        const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;

        try
        {
            if (MFStartup(0x00020070, 0) != 0) return res;
            try
            {
                IntPtr ppArr;
                uint count;
                if (MFTEnumEx(mftCatEncoder, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER, IntPtr.Zero, IntPtr.Zero, out ppArr, out count) != 0 || count == 0 || ppArr == IntPtr.Zero)
                    return res;

                var codecSet = new HashSet<string>();
                string normVen = (adapterVendorId ?? "").ToUpperInvariant();
                try
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr act = Marshal.ReadIntPtr(ppArr, (int)(i * IntPtr.Size));
                        if (act == IntPtr.Zero) continue;
                        try
                        {
                            var getStr = GetComMethod<GetAllocatedStringDel>(act, 13);
                            string mftVen = "";
                            IntPtr pVen; uint vLen;
                            if (getStr(act, ref attrHardwareVendor, out pVen, out vLen) == 0 && pVen != IntPtr.Zero)
                            {
                                mftVen = Marshal.PtrToStringUni(pVen) ?? "";
                                Marshal.FreeCoTaskMem(pVen);
                            }

                            IntPtr pStr; uint len;
                            if (getStr(act, ref attrFriendlyName, out pStr, out len) == 0 && pStr != IntPtr.Zero)
                            {
                                string name = Marshal.PtrToStringUni(pStr) ?? "";
                                Marshal.FreeCoTaskMem(pStr);
                                if (string.IsNullOrWhiteSpace(name)) continue;

                                string low = name.ToLowerInvariant();
                                if (!VendorMatchesMft(normVen, mftVen, low)) continue;

                                IntPtr mftObj;
                                if (GetComMethod<ActivateObjectDel>(act, 33)(act, ref iidImfTransform, out mftObj) != 0 || mftObj == IntPtr.Zero)
                                    continue;
                                SafeRelease(mftObj);
                                try { GetComMethod<ShutdownObjectDel>(act, 34)(act); } catch { }

                                res.Encoders.Add(name);
                                if (low.Contains("264") || low.Contains("avc")) codecSet.Add("H.264");
                                if (low.Contains("265") || low.Contains("hevc")) codecSet.Add("HEVC");
                                if (low.Contains("av1")) codecSet.Add("AV1");
                                if (low.Contains("vp9")) codecSet.Add("VP9");
                            }
                        }
                        finally { SafeRelease(act); }
                    }
                }
                finally { Marshal.FreeCoTaskMem(ppArr); }

                foreach (string codec in EncodeOrder)
                {
                    if (codecSet.Contains(codec)) res.Codecs.Add(codec);
                }
                res.Supported = res.Codecs.Count > 0;
            }
            finally { MFShutdown(); }
        }
        catch { }
        return res;
    }

    // ---- Compute: CUDA + OpenCL (per-device smoke tests with VendorID & Name) ----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuInitDel(uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuDriverGetVersionDel(out int version);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuDeviceGetCountDel(out int count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuDeviceGetNameDel(byte[] name, int len, int dev);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuCtxCreateDel(out IntPtr ctx, uint flags, int dev);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuCtxDestroyDel(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuMemAllocDel(out ulong dptr, UIntPtr byteSize);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CuMemFreeDel(ulong dptr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClGetPlatformIDsDel(uint numEntries, IntPtr[] platforms, out uint numPlatforms);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClGetDeviceIDsDel(IntPtr platform, ulong deviceType, uint numEntries, IntPtr[] devices, out uint numDevices);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClGetDeviceInfoDel(IntPtr device, uint paramName, UIntPtr paramValueSize, byte[] paramValue, out UIntPtr paramValueSizeRet);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr ClCreateContextDel(IntPtr properties, uint numDevices, IntPtr[] devices, IntPtr pfnNotify, IntPtr userData, out int errCode);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClReleaseContextDel(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr ClCreateBufferDel(IntPtr ctx, ulong flags, UIntPtr size, IntPtr hostPtr, out int errCode);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClReleaseMemObjectDel(IntPtr mem);

    private static IntPtr _cachedOpenClLib = IntPtr.Zero;

    public static ComputeInfo ProbeCompute()
    {
        var info = new ComputeInfo();

        // 1. CUDA + context & 1MB allocation
        IntPtr cuLib = LoadLibrary("nvcuda.dll");
        if (cuLib != IntPtr.Zero)
        {
            try
            {
                IntPtr pInit = GetProcAddress(cuLib, "cuInit");
                IntPtr pVer = GetProcAddress(cuLib, "cuDriverGetVersion");
                IntPtr pCnt = GetProcAddress(cuLib, "cuDeviceGetCount");
                IntPtr pName = GetProcAddress(cuLib, "cuDeviceGetName");
                IntPtr pCtxCreate = GetProcAddress(cuLib, "cuCtxCreate_v2");
                IntPtr pCtxDestroy = GetProcAddress(cuLib, "cuCtxDestroy_v2");
                IntPtr pMemAlloc = GetProcAddress(cuLib, "cuMemAlloc_v2");
                IntPtr pMemFree = GetProcAddress(cuLib, "cuMemFree_v2");

                if (pInit != IntPtr.Zero && pCnt != IntPtr.Zero && Marshal.GetDelegateForFunctionPointer<CuInitDel>(pInit)(0) == 0)
                {
                    int ver;
                    if (pVer != IntPtr.Zero && Marshal.GetDelegateForFunctionPointer<CuDriverGetVersionDel>(pVer)(out ver) == 0)
                        info.CudaVersion = string.Format("{0}.{1}", ver / 1000, (ver % 1000) / 10);

                    int cnt;
                    if (Marshal.GetDelegateForFunctionPointer<CuDeviceGetCountDel>(pCnt)(out cnt) == 0 && cnt > 0)
                    {
                        var ctxCreate = pCtxCreate != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<CuCtxCreateDel>(pCtxCreate) : null;
                        var ctxDestroy = pCtxDestroy != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<CuCtxDestroyDel>(pCtxDestroy) : null;
                        var memAlloc = pMemAlloc != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<CuMemAllocDel>(pMemAlloc) : null;
                        var memFree = pMemFree != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<CuMemFreeDel>(pMemFree) : null;
                        var getName = pName != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<CuDeviceGetNameDel>(pName) : null;

                        for (int i = 0; i < cnt; i++)
                        {
                            bool ok = false;
                            if (ctxCreate != null && ctxDestroy != null)
                            {
                                IntPtr ctx;
                                if (ctxCreate(out ctx, 0, i) == 0 && ctx != IntPtr.Zero)
                                {
                                    try
                                    {
                                        if (memAlloc != null && memFree != null)
                                        {
                                            ulong dptr;
                                            if (memAlloc(out dptr, (UIntPtr)(1024 * 1024)) == 0 && dptr != 0)
                                            {
                                                ok = true;
                                                memFree(dptr);
                                            }
                                        }
                                        else ok = true;
                                    }
                                    finally { ctxDestroy(ctx); }
                                }
                            }
                            if (ok)
                            {
                                info.CudaSupported = true;
                                if (getName != null)
                                {
                                    byte[] buf = new byte[256];
                                    if (getName(buf, 256, i) == 0)
                                    {
                                        int nul = Array.IndexOf(buf, (byte)0);
                                        info.CudaDevices.Add(Encoding.UTF8.GetString(buf, 0, nul >= 0 ? nul : 256).Trim());
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            finally { FreeLibrary(cuLib); }
        }

        // 2. OpenCL (GPU only) + per-device VendorId & Name + 1MB buffer smoke test
        // Keep OpenCL.dll loaded for process lifetime: vendor ICDs (e.g. igdrcl64.dll) remain pinned
        // after FreeLibrary(OpenCL.dll), breaking repeat checks in the same PowerShell session.
        if (_cachedOpenClLib == IntPtr.Zero)
            _cachedOpenClLib = LoadLibrary("OpenCL.dll");
        IntPtr clLib = _cachedOpenClLib;
        if (clLib != IntPtr.Zero)
        {
            try
            {
                IntPtr pPlat = GetProcAddress(clLib, "clGetPlatformIDs");
                IntPtr pDevs = GetProcAddress(clLib, "clGetDeviceIDs");
                IntPtr pDevInfo = GetProcAddress(clLib, "clGetDeviceInfo");
                IntPtr pCtxCreate = GetProcAddress(clLib, "clCreateContext");
                IntPtr pCtxRel = GetProcAddress(clLib, "clReleaseContext");
                IntPtr pBufCreate = GetProcAddress(clLib, "clCreateBuffer");
                IntPtr pBufRel = GetProcAddress(clLib, "clReleaseMemObject");

                if (pPlat != IntPtr.Zero && pDevs != IntPtr.Zero)
                {
                    var getPlats = Marshal.GetDelegateForFunctionPointer<ClGetPlatformIDsDel>(pPlat);
                    var getDevs = Marshal.GetDelegateForFunctionPointer<ClGetDeviceIDsDel>(pDevs);
                    var getDevInfo = pDevInfo != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<ClGetDeviceInfoDel>(pDevInfo) : null;
                    var createCtx = pCtxCreate != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<ClCreateContextDel>(pCtxCreate) : null;
                    var relCtx = pCtxRel != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<ClReleaseContextDel>(pCtxRel) : null;
                    var createBuf = pBufCreate != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<ClCreateBufferDel>(pBufCreate) : null;
                    var relBuf = pBufRel != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<ClReleaseMemObjectDel>(pBufRel) : null;

                    uint pCount;
                    if (getPlats(0, null, out pCount) == 0 && pCount > 0)
                    {
                        var plats = new IntPtr[pCount];
                        if (getPlats(pCount, plats, out pCount) == 0)
                        {
                            var seenDev = new HashSet<string>();
                            foreach (var pl in plats)
                            {
                                uint dCount;
                                if (getDevs(pl, 4UL, 0, null, out dCount) == 0 && dCount > 0)
                                {
                                    var dArr = new IntPtr[dCount];
                                    if (getDevs(pl, 4UL, dCount, dArr, out dCount) == 0)
                                    {
                                        foreach (var dev in dArr)
                                        {
                                            bool ok = false;
                                            if (createCtx != null && relCtx != null)
                                            {
                                                int err;
                                                IntPtr ctx = createCtx(IntPtr.Zero, 1, new IntPtr[] { dev }, IntPtr.Zero, IntPtr.Zero, out err);
                                                if (err == 0 && ctx != IntPtr.Zero)
                                                {
                                                    try
                                                    {
                                                        if (createBuf != null && relBuf != null)
                                                        {
                                                            int bErr;
                                                            IntPtr mem = createBuf(ctx, 1UL, (UIntPtr)(1024 * 1024), IntPtr.Zero, out bErr);
                                                            if (bErr == 0 && mem != IntPtr.Zero)
                                                            {
                                                                ok = true;
                                                                relBuf(mem);
                                                            }
                                                        }
                                                        else ok = true;
                                                    }
                                                    finally { relCtx(ctx); }
                                                }
                                            }
                                            if (ok)
                                            {
                                                string devName = "";
                                                string devVen = "";
                                                if (getDevInfo != null)
                                                {
                                                    byte[] vb = new byte[4];
                                                    UIntPtr r1;
                                                    if (getDevInfo(dev, 0x1001, (UIntPtr)4, vb, out r1) == 0)
                                                        devVen = BitConverter.ToUInt32(vb, 0).ToString("X4");
                                                    byte[] db = new byte[256];
                                                    UIntPtr r2;
                                                    if (getDevInfo(dev, 0x102B, (UIntPtr)256, db, out r2) == 0)
                                                    {
                                                        int nul = Array.IndexOf(db, (byte)0);
                                                        devName = Encoding.UTF8.GetString(db, 0, nul >= 0 ? nul : 256).Trim();
                                                    }
                                                }
                                                string key = devVen + "|" + devName;
                                                if (seenDev.Add(key))
                                                {
                                                    info.OpenClDevices.Add(new OpenClDeviceInfo { VendorId = devVen, Name = devName });
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        return info;
    }
}
'@

if (-not ('ExHyperVGpuCheckV2' -as [type])) {
  Write-ProbeStep "Compiling native GPU probe..."
  Add-Type -TypeDefinition $probeCSharp -Language CSharp
}

function Resolve-OsArch {
  try {
    $rt = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    if ($rt) { return $rt }
  } catch {}
  $raw = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
  switch -Regex ($raw) {
    'ARM64' { return 'Arm64' }
    'AMD64' { return 'X64' }
    default { return 'X86' }
  }
}

function Normalize-PresentAdapter {
  param($DispInfo)
  if (-not $DispInfo -or [string]::IsNullOrWhiteSpace($DispInfo.Name)) { return "Headless" }
  $id = [string]$DispInfo.DeviceId
  $name = [string]$DispInfo.Name
  if ($id -match 'DA0A7802-E377-4AAC-8E77-0558EB1073F8' -or $name -match 'Hyper-V') {
    return "Microsoft Hyper-V Video"
  }
  if ($id -match 'RDPIDD_INDIRECTDISPLAY' -or ($DispInfo.IsRemoteSession -and $name -match 'Remote Display')) {
    return "Microsoft Remote Display Adapter"
  }
  return $name
}

function Resolve-VendorName {
  param([string]$VendorId, [string]$Compat, [string]$ModelName)
  switch ($VendorId) {
    "10DE" { return "NVIDIA" }
    "8086" { return "Intel" }
    "1002" { return "AMD" }
    "5143" { return "Qualcomm" }
    "4D4F4351" { return "Qualcomm" }
    "1ED5" { return "Moore Threads" }
  }
  $probe = "$Compat $ModelName"
  if ($probe -match 'NVIDIA|GeForce|Quadro|Tesla|RTX|GTX') { return "NVIDIA" }
  if ($probe -match 'Intel|Arc|Iris|UHD|HD Graphics') { return "Intel" }
  if ($probe -match 'AMD|Radeon|ATI') { return "AMD" }
  if ($probe -match 'Qualcomm|Adreno') { return "Qualcomm" }
  if ($probe -match 'Moore Threads|MTT') { return "Moore Threads" }
  if ($Compat) { return $Compat }
  if ($VendorId) { return "VEN_$VendorId" }
  return "Unknown"
}

function Test-VendorTextMatch {
  param([string]$VendorId, [string]$VendorName, [string]$ModelName, [string]$TargetText)
  if ([string]::IsNullOrWhiteSpace($TargetText)) { return $false }
  $inner = $TargetText
  if ($inner -match 'D3D12\s*\((.+)\)') { $inner = $Matches[1].Trim() }
  if ($ModelName -and ($inner.IndexOf($ModelName, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $ModelName.IndexOf($inner, [StringComparison]::OrdinalIgnoreCase) -ge 0)) {
    return $true
  }
  if ($VendorName -and $VendorName -ne "Unknown" -and $inner.IndexOf($VendorName, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
    return $true
  }
  if ($VendorId -eq "10DE" -and $inner -match 'NVIDIA|GeForce|RTX|GTX|Quadro|Tesla') { return $true }
  if ($VendorId -eq "8086" -and $inner -match 'Intel|Iris|UHD|Arc|HD Graphics') { return $true }
  if ($VendorId -eq "1002" -and $inner -match 'AMD|Radeon') { return $true }
  if (($VendorId -eq "4D4F4351" -or $VendorId -eq "5143") -and $inner -match 'Qualcomm|Adreno') { return $true }
  return $false
}

$blacklistedVendors = @("1414", "1234", "15AD", "80EE", "1AF4", "1AB8")
$blacklistNameRe = 'Microsoft Basic|Hyper-V Video|Hyper-V \u89C6\u9891|Remote Display|WARP|VMware|VirtualBox|QXL|Virtual Display|Indirect Display|Parsec'
$blacklistPnpRe = 'DA0A7802-E377-4AAC-8E77-0558EB1073F8|RDPIDD_INDIRECTDISPLAY|^ROOT\\DISPLAY\\|^SWD\\RemoteDisplayEnum\\'

function Select-VerifiedGpuAdapters {
  param(
    [Parameter()]$RawAdapters,
    [string[]]$BlacklistedVendors = $blacklistedVendors,
    [string]$BlacklistNameRe = $blacklistNameRe,
    [string]$BlacklistPnpRe = $blacklistPnpRe
  )
  $items = @($RawAdapters)
  if ($items.Count -eq 0) { return @() }

  $indexed = for ($idx = 0; $idx -lt $items.Count; $idx++) {
    [PSCustomObject]@{ Index = $idx; Adapter = $items[$idx] }
  }
  $prioritized = $indexed | Sort-Object `
    @{ Expression = { if ($_.Adapter.RenderSupported) { 0 } else { 1 } } }, `
    @{ Expression = { if ($_.Adapter.Dx12Supported) { 0 } else { 1 } } }, `
    @{ Expression = { $_.Index } }

  $seen = @{}
  foreach ($entry in $prioritized) {
    $cand = $entry.Adapter
    if (-not $cand) { continue }
    if ($cand.IsSoftware -or ($BlacklistedVendors -contains $cand.VendorId) -or ($cand.Name -match $BlacklistNameRe)) { continue }
    if ($cand.KmtQuerySucceeded -and (-not $cand.RenderSupported)) { continue }
    if ($cand.PnpInstanceId -and ($cand.PnpInstanceId -match $BlacklistPnpRe)) { continue }

    $dedupKey = if ($cand.PnpInstanceId) {
      "PNP:$($cand.PnpInstanceId.ToUpperInvariant())"
    } elseif ($cand.LuidKey) {
      "LUID:$($cand.LuidKey.ToUpperInvariant())"
    } else {
      "IDX:$($entry.Index)"
    }
    if ($seen.ContainsKey($dedupKey)) { continue }
    $seen[$dedupKey] = [PSCustomObject]@{ Index = $entry.Index; Adapter = $cand }
  }

  return @($seen.Values | Sort-Object Index | ForEach-Object { $_.Adapter })
}

function Build-ReservedExactPnpSet {
  param([Parameter()]$Adapters)
  $reserved = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
  foreach ($item in @($Adapters)) {
    if ($item -and $item.PnpInstanceId) {
      [void]$reserved.Add([string]$item.PnpInstanceId)
    }
  }
  return ,$reserved
}

function Resolve-WmiControllerMatch {
  param(
    [Parameter()]$Adapter,
    [Parameter()]$Controllers,
    [Parameter()][System.Collections.Generic.HashSet[string]]$MatchedPnpSet,
    [Parameter()][System.Collections.Generic.HashSet[string]]$ReservedExactPnpSet
  )
  $ctrlList = @($Controllers)
  if ($Adapter.PnpInstanceId) {
    $exactMatch = $ctrlList | Where-Object {
      $_.PNPDeviceID -and $_.PNPDeviceID.Equals([string]$Adapter.PnpInstanceId, [StringComparison]::OrdinalIgnoreCase)
    } | Select-Object -First 1
    if ($exactMatch -and $exactMatch.PNPDeviceID) {
      [void]$MatchedPnpSet.Add([string]$exactMatch.PNPDeviceID)
    }
    return $exactMatch
  }

  # Fuzzy fallback is only used when DXGI lacks PnpInstanceId; never claim an errored (e.g. Code 43) WMI row on behalf of a healthy DXGI adapter.
  $fallbackMatch = $ctrlList | Where-Object {
    ([int]$_.ConfigManagerErrorCode -eq 0) -and
    (-not ($_.PNPDeviceID -and $MatchedPnpSet.Contains([string]$_.PNPDeviceID))) -and
    (-not ($ReservedExactPnpSet -and $_.PNPDeviceID -and $ReservedExactPnpSet.Contains([string]$_.PNPDeviceID))) -and
    (($_.PNPDeviceID -match "VEN_$($Adapter.VendorId)&DEV_$($Adapter.DeviceId)") -or ($_.Name -eq $Adapter.Name))
  } | Select-Object -First 1

  if ($fallbackMatch -and $fallbackMatch.PNPDeviceID) {
    [void]$MatchedPnpSet.Add([string]$fallbackMatch.PNPDeviceID)
  }
  return $fallbackMatch
}

Write-ProbeStep "Probing DXGI / DirectX / DirectML / HW Decode..."
$dxgiAdapters = @(Select-VerifiedGpuAdapters -RawAdapters ([ExHyperVGpuCheckV2]::ProbeAdapters()))

$allWmiControllers = @()
try { $allWmiControllers = @(Get-CimInstance Win32_VideoController) } catch {}
$wmiControllers = $allWmiControllers | Where-Object {
  $_.Name -and ($_.Name -notmatch $blacklistNameRe) -and ($_.PNPDeviceID -notmatch $blacklistPnpRe)
}

$presentInfo = [ExHyperVGpuCheckV2]::ProbePresentAdapter()
$presentAdapter = Normalize-PresentAdapter $presentInfo
$hostHvBuild = [ExHyperVGpuCheckV2]::ProbeHostOsBuild()
Write-ProbeStep "Probing OpenGL..."
$glInfo = [ExHyperVGpuCheckV2]::ProbeOpenGl()
Write-ProbeStep "Probing Vulkan..."
$vkDevices = [ExHyperVGpuCheckV2]::ProbeVulkan()
Write-ProbeStep "Probing Compute (CUDA / OpenCL)..."
$computeInfo = [ExHyperVGpuCheckV2]::ProbeCompute()
Write-ProbeStep "Probing HW Encoders..."

$osBuild = ""
try {
  $osReg = Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion"
  $osBuild = "$($osReg.CurrentBuild).$($osReg.UBR)"
} catch {}
$osArch = Resolve-OsArch

$results = @()
$matchedWmiPnp = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$reservedExactPnp = Build-ReservedExactPnpSet -Adapters $dxgiAdapters
$multiGpu = ($dxgiAdapters.Count -gt 1)

foreach ($ad in $dxgiAdapters) {
  $wmiMatch = Resolve-WmiControllerMatch -Adapter $ad -Controllers $wmiControllers -MatchedPnpSet $matchedWmiPnp -ReservedExactPnpSet $reservedExactPnp

  $pnpId = if ($ad.PnpInstanceId) { [string]$ad.PnpInstanceId } elseif ($wmiMatch) { [string]$wmiMatch.PNPDeviceID } else { "" }
  $isGpuPv = ($pnpId -match 'VEN_1414&DEV_008E')
  $hostOsBuild = if ($isGpuPv) { $hostHvBuild } else { "" }

  $vendorName = Resolve-VendorName $ad.VendorId $(if ($wmiMatch) { [string]$wmiMatch.AdapterCompatibility } else { "" }) $ad.Name
  $errCode = if ($wmiMatch) { [int]$wmiMatch.ConfigManagerErrorCode } else { 0 }

  # DirectX formatting (explicitly distinguish DX11-only from DX12)
  $dxSummary = ""
  if ($ad.Dx12Supported -and $ad.Dx11Supported) {
    $dxSummary = "$($ad.Dx12FeatureLevel) / $($ad.Dx11FeatureLevel)"
  } elseif ($ad.Dx12Supported) {
    $dxSummary = "DX12 $($ad.Dx12FeatureLevel)"
  } elseif ($ad.Dx11Supported) {
    $dxSummary = "DX11 $($ad.Dx11FeatureLevel)"
  }

  # OpenGL per-adapter attribution (handles GLon12 D3D12(...) and multi-GPU unknown)
  $glState = "no"
  $glVer = ""
  if (-not $multiGpu) {
    if ($glInfo.Supported) { $glState = "ok"; $glVer = $glInfo.Version }
  } else {
    if ($glInfo.Supported) {
      $glMatched = (Test-VendorTextMatch $ad.VendorId $vendorName $ad.Name $glInfo.Renderer) -or
                   (Test-VendorTextMatch $ad.VendorId $vendorName $ad.Name $glInfo.Vendor)
      if ($glMatched) {
        $glState = "ok"; $glVer = $glInfo.Version
      } else {
        $glState = "unknown"
      }
    } else {
      $glState = "no"
    }
  }

  # Vulkan per-adapter attribution
  $vkMatch = $vkDevices | Where-Object {
    ($_.VendorId -eq $ad.VendorId -and $_.DeviceId -eq $ad.DeviceId) -or ($_.Name -eq $ad.Name)
  } | Select-Object -First 1

  # HW Encode per-adapter attribution (avoid misattributing vendor-wide MFTs across distinct same-vendor GPU models)
  $sameVendorDistinctModels = @(
    $dxgiAdapters |
      Where-Object { $_.VendorId -eq $ad.VendorId } |
      ForEach-Object { "$($_.VendorId):$($_.DeviceId)" } |
      Select-Object -Unique
  )
  $encState = "no"
  $encSupported = $false
  $encCodecs = @()
  if ($sameVendorDistinctModels.Count -gt 1) {
    $encProbe = [ExHyperVGpuCheckV2]::ProbeHardwareEncoders($ad.VendorId)
    if ($encProbe.Supported) {
      $encState = "ambiguous"
    }
  } else {
    $encInfo = [ExHyperVGpuCheckV2]::ProbeHardwareEncoders($ad.VendorId)
    $encSupported = [bool]$encInfo.Supported
    $encCodecs = @($encInfo.Codecs)
    $encState = if ($encSupported -and $encCodecs.Count -gt 0) { "ok" } else { "no" }
  }

  # Compute per-adapter attribution (canonical order: CUDA / OpenCL / DirectML)
  $cudaForAd = $false
  if ($computeInfo.CudaSupported -and $ad.VendorId -eq "10DE") {
    if ($computeInfo.CudaDevices.Count -eq 0) {
      $cudaForAd = $true
    } else {
      foreach ($cn in $computeInfo.CudaDevices) {
        if (Test-VendorTextMatch $ad.VendorId $vendorName $ad.Name $cn) { $cudaForAd = $true; break }
      }
    }
  }

  $openclForAd = $false
  foreach ($clDev in $computeInfo.OpenClDevices) {
    $venHit = ($clDev.VendorId -eq $ad.VendorId) -or
              (($ad.VendorId -eq "4D4F4351" -or $ad.VendorId -eq "5143") -and ($clDev.VendorId -eq "5143" -or $clDev.VendorId -eq "4D4F4351"))
    if ($venHit -or (Test-VendorTextMatch $ad.VendorId $vendorName $ad.Name $clDev.Name)) {
      $openclForAd = $true
      break
    }
  }

  $computeParts = @()
  if ($cudaForAd) { $computeParts += "CUDA" }
  if ($openclForAd) { $computeParts += "OpenCL" }
  if ($ad.DirectMlSupported) { $computeParts += "DirectML" }

  $results += [ordered]@{
    timestamp      = (Get-Date).ToString("yyyy-MM-ddTHH:mm:ssK")
    deviceStatus   = $errCode
    isGpuPv        = $isGpuPv
    presentAdapter = $presentAdapter
    osBuild        = $osBuild
    hostOsBuild    = $hostOsBuild
    arch           = $osArch
    vendor         = $vendorName
    vendorId       = $ad.VendorId
    deviceId       = $ad.DeviceId
    model          = $ad.Name
    driverVersion  = if ($ad.UmdDriverVersion) { $ad.UmdDriverVersion } elseif ($wmiMatch) { [string]$wmiMatch.DriverVersion } else { "" }
    wddm            = $ad.WddmVersion
    uploadable      = ($encState -ne "ambiguous")
    nonUploadReason = $(if ($encState -eq "ambiguous") { "ambiguous_encode" } else { "" })
    capabilities    = [ordered]@{
      directx = [ordered]@{ dx12 = $ad.Dx12FeatureLevel; dx11 = $ad.Dx11FeatureLevel; summary = $dxSummary }
      opengl  = [ordered]@{ state = $glState; supported = ($glState -eq "ok"); version = $glVer }
      vulkan  = [ordered]@{ supported = ($null -ne $vkMatch); apiVersion = if ($vkMatch) { $vkMatch.ApiVersion } else { "" } }
      decode  = [ordered]@{ supported = ($ad.DecodeProfileCount -gt 0); codecs = @($ad.DecodeCodecs) }
      encode  = [ordered]@{ state = $encState; supported = $encSupported; codecs = @($encCodecs) }
      compute = [ordered]@{ cuda = $cudaForAd; opencl = $openclForAd; directml = $ad.DirectMlSupported; list = @($computeParts) }
    }
  }
}

# Recover Code 43 / Error GPUs hidden from DXGI via WMI
foreach ($wc in $wmiControllers) {
  $pnp = [string]$wc.PNPDeviceID
  if ($pnp -and $matchedWmiPnp.Contains($pnp)) { continue }
  $code = [int]$wc.ConfigManagerErrorCode
  if ($code -eq 0) { continue }

  $isGpuPvErr = ($pnp -match 'VEN_1414&DEV_008E')
  $vid = ""
  $did = ""
  if (-not $isGpuPvErr -and $pnp -match 'VEN_([0-9A-Fa-f]{4,8})&DEV_([0-9A-Fa-f]{4,8})') {
    $vid = $Matches[1].ToUpperInvariant()
    $did = $Matches[2].ToUpperInvariant()
    if ($blacklistedVendors -contains $vid) { continue }
  }

  $modelName = ([string]$wc.Name).Trim()
  $isGenericRender = ($modelName -match 'Microsoft Virtual Render Driver')
  $vendorName = Resolve-VendorName $vid ([string]$wc.AdapterCompatibility) $modelName

  $results += [ordered]@{
    timestamp      = (Get-Date).ToString("yyyy-MM-ddTHH:mm:ssK")
    deviceStatus   = $code
    isGpuPv        = $isGpuPvErr
    presentAdapter = $presentAdapter
    osBuild        = $osBuild
    hostOsBuild    = if ($isGpuPvErr) { $hostHvBuild } else { "" }
    arch           = $osArch
    vendor         = $vendorName
    vendorId       = $vid
    deviceId       = $did
    model          = $modelName
    driverVersion  = [string]$wc.DriverVersion
    wddm            = ""
    uploadable      = (-not $isGenericRender)
    nonUploadReason = $(if ($isGenericRender) { "generic_vrd" } else { "" })
    capabilities    = [ordered]@{
      directx = [ordered]@{ dx12 = ""; dx11 = ""; summary = "" }
      opengl  = [ordered]@{ state = "no"; supported = $false; version = "" }
      vulkan  = [ordered]@{ supported = $false; apiVersion = "" }
      decode  = [ordered]@{ supported = $false; codecs = @() }
      encode  = [ordered]@{ state = "no"; supported = $false; codecs = @() }
      compute = [ordered]@{ cuda = $false; opencl = $false; directml = $false; list = @() }
    }
  }
}

$json = ConvertTo-Json -InputObject @($results) -Depth 6
if ($RawJson) {
  Write-Output $json
  return
}

function Write-CheckLine {
  param(
    [string]$Label,
    [string]$StatusText,
    [string]$StatusColor,
    [string]$Detail
  )
  Write-Host ("  {0,-15} : " -f $Label) -NoNewline -ForegroundColor Gray
  Write-Host ("[{0,-4}]" -f $StatusText) -NoNewline -ForegroundColor $StatusColor
  Write-Host ("  {0}" -f $Detail) -ForegroundColor White
}

Write-Host ""
Write-Host "==============================================================" -ForegroundColor DarkCyan
Write-Host "  ExHyperV GPU Capability Report" -ForegroundColor Cyan
Write-Host "==============================================================" -ForegroundColor DarkCyan

if ($results.Count -eq 0) {
  Write-Host "  No hardware GPU detected (virtual/software adapters excluded)." -ForegroundColor Yellow
  Write-Host "==============================================================" -ForegroundColor DarkCyan
  return
}

Write-Host ("  {0,-15} : {1}" -f "Timestamp", (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")) -ForegroundColor Gray
Write-Host ("  {0,-15} : {1} ({2})" -f "OS Version", $osBuild, $osArch) -ForegroundColor Gray

foreach ($item in $results) {
  $cap = $item.capabilities
  Write-Host "--------------------------------------------------------------" -ForegroundColor DarkGray
  Write-Host ("  {0,-15} : {1}" -f "GPU Model", $item.model) -ForegroundColor White
  $idText = if ($item.vendorId -and $item.deviceId) { " ($($item.vendorId):$($item.deviceId))" } else { "" }
  Write-Host ("  {0,-15} : {1}{2}" -f "Vendor / ID", $item.vendor, $idText) -ForegroundColor Gray
  Write-Host ("  {0,-15} : {1}" -f "Environment", $(if ($item.isGpuPv) { "Virtual Machine (GPU-PV)" } else { "Physical Host" })) -ForegroundColor $(if ($item.isGpuPv) { "Cyan" } else { "Gray" })
  if ($item.isGpuPv -and $item.hostOsBuild) {
    Write-Host ("  {0,-15} : {1} ({2})" -f "Host OS", $item.hostOsBuild, $item.arch) -ForegroundColor Gray
  }
  Write-Host ("  {0,-15} : {1}" -f "Present Adapter", $item.presentAdapter) -ForegroundColor Gray
  Write-Host ("  {0,-15} : {1}" -f "Driver", $(if ($item.driverVersion) { $item.driverVersion } else { "Unknown" })) -ForegroundColor Gray
  Write-Host ("  {0,-15} : {1}" -f "WDDM", $(if ($item.wddm) { $item.wddm } else { "Unknown" })) -ForegroundColor Gray
  Write-Host "--------------------------------------------------------------" -ForegroundColor DarkGray

  if ($item.deviceStatus -eq 0) {
    Write-CheckLine "Device Status" "OK" "Green" "Code 0"
  } else {
    Write-CheckLine "Device Status" "FAIL" "Red" ("Code {0}" -f $item.deviceStatus)
  }

  if ($cap.directx.summary) {
    Write-CheckLine "DirectX" "OK" "Green" $cap.directx.summary
  } else {
    Write-CheckLine "DirectX" "NO" "Red" "None"
  }

  if ($cap.opengl.state -eq "ok") {
    Write-CheckLine "OpenGL" "OK" "Green" $cap.opengl.version
  } elseif ($cap.opengl.state -eq "unknown") {
    Write-CheckLine "OpenGL" "N/A" "DarkGray" "Not tested (secondary GPU)"
  } else {
    Write-CheckLine "OpenGL" "NO" "Red" "None"
  }

  if ($cap.vulkan.supported) {
    Write-CheckLine "Vulkan" "OK" "Green" $cap.vulkan.apiVersion
  } else {
    Write-CheckLine "Vulkan" "NO" "Red" "None"
  }

  if ($cap.decode.supported -and $cap.decode.codecs.Count -gt 0) {
    Write-CheckLine "HW Decode" "OK" "Green" ($cap.decode.codecs -join " / ")
  } else {
    Write-CheckLine "HW Decode" "NO" "Red" "None"
  }

  if ($cap.encode.supported -and $cap.encode.codecs.Count -gt 0) {
    Write-CheckLine "HW Encode" "OK" "Green" ($cap.encode.codecs -join " / ")
  } elseif ($cap.encode.state -eq "ambiguous") {
    Write-CheckLine "HW Encode" "N/A" "DarkGray" ("Shared vendor MFTs (ambiguous across multiple {0} GPUs)" -f $item.vendor)
  } else {
    Write-CheckLine "HW Encode" "NO" "Red" "None"
  }

  if ($cap.compute.list.Count -gt 0) {
    Write-CheckLine "Compute" "OK" "Green" ($cap.compute.list -join " / ")
  } else {
    Write-CheckLine "Compute" "NO" "Red" "None"
  }

  if (-not $item.uploadable) {
    if ($item.nonUploadReason -eq "ambiguous_encode") {
      Write-Host "  Note: Report upload skipped because hardware encoder MFTs are shared across multiple distinct GPUs of the same vendor." -ForegroundColor DarkGray
    } elseif ($item.nonUploadReason -eq "generic_vrd") {
      Write-Host "  Note: Host GPU driver files are not mapped into this VM (generic virtual render device)." -ForegroundColor Yellow
    }
  }
}

$hasGpuPvAdapter = @($results | Where-Object { $_.isGpuPv }).Count -gt 0
if (-not $hasGpuPvAdapter) {
  Write-Host "--------------------------------------------------------------" -ForegroundColor DarkGray
  Write-Host "  Note: Running on a physical host only records native GPU capabilities." -ForegroundColor Yellow
  Write-Host "  Deploy GPU-PV first, then run this command inside the VM to test GPU-PV capabilities." -ForegroundColor Gray
}

Write-Host "==============================================================" -ForegroundColor DarkCyan

$uploadItems = @($results | Where-Object { $_.uploadable })
if ($NoUpload -or $uploadItems.Count -eq 0) { return }

$choice = ""
try {
  $choice = Read-Host "`nSubmit this anonymized report to ExHyperV compatibility database? [Y/n]"
} catch {
  return
}
function Test-HasGlobalIPv6 {
  try {
    foreach ($ni in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
      if ($ni.OperationalStatus -ne [Net.NetworkInformation.OperationalStatus]::Up) { continue }
      if ($ni.NetworkInterfaceType -eq [Net.NetworkInformation.NetworkInterfaceType]::Loopback) { continue }
      foreach ($ua in $ni.GetIPProperties().UnicastAddresses) {
        $addr = $ua.Address
        if ($addr.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetworkV6) { continue }
        if ($addr.IsIPv6LinkLocal -or $addr.IsIPv6SiteLocal -or $addr.IsIPv6Teredo -or $addr.IsIPv6Multicast) { continue }
        $bytes = $addr.GetAddressBytes()
        if (($bytes[0] -band 0xFE) -eq 0xFC) { continue }
        return $true
      }
    }
  } catch {}
  return $false
}

function Get-UploadCandidateIps {
  param(
    [Parameter(Mandatory = $true)][Uri]$Uri,
    [bool]$IncludeIPv6 = $false
  )
  $parsed = $null
  if ([Net.IPAddress]::TryParse($Uri.Host, [ref]$parsed)) {
    return @()
  }
  $v4 = New-Object System.Collections.Generic.List[string]
  $v6 = New-Object System.Collections.Generic.List[string]
  try {
    foreach ($addr in [Net.Dns]::GetHostAddresses($Uri.Host)) {
      if ($addr.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork) {
        $s = $addr.IPAddressToString
        if (-not $v4.Contains($s)) { [void]$v4.Add($s) }
      } elseif ($IncludeIPv6 -and $addr.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetworkV6) {
        $s = ($addr.IPAddressToString -split '%')[0]
        if (-not $v6.Contains($s)) { [void]$v6.Add($s) }
      }
    }
  } catch {}

  # Interleave IPv6 and IPv4 so retries cycle across address families and anycast IPs
  $ordered = New-Object System.Collections.Generic.List[string]
  $max = [Math]::Max($v4.Count, $v6.Count)
  for ($i = 0; $i -lt $max; $i++) {
    if ($i -lt $v6.Count) { [void]$ordered.Add($v6[$i]) }
    if ($i -lt $v4.Count) { [void]$ordered.Add($v4[$i]) }
  }
  return @($ordered.ToArray())
}

function Invoke-GpuReportCurlPost {
  param(
    [Parameter(Mandatory = $true)][string]$CurlPath,
    [Parameter(Mandatory = $true)][Uri]$Uri,
    [Parameter(Mandatory = $true)][byte[]]$BodyBytes,
    [string]$ResolveIp = "",
    [bool]$ForceIPv4 = $false,
    [int]$ConnectTimeoutSec = 10,
    [int]$MaxTimeSec = 22
  )
  $tmpRoot = [IO.Path]::GetTempPath()
  $token = [Guid]::NewGuid().ToString("N")
  $bodyFile = Join-Path $tmpRoot ("exhv_req_{0}.json" -f $token)
  $respFile = Join-Path $tmpRoot ("exhv_rsp_{0}.json" -f $token)
  $proc = $null
  try {
    [IO.File]::WriteAllBytes($bodyFile, $BodyBytes)
    $argList = New-Object System.Collections.Generic.List[string]
    [void]$argList.Add("--silent")
    [void]$argList.Add("--show-error")
    [void]$argList.Add("--connect-timeout")
    [void]$argList.Add([string]$ConnectTimeoutSec)
    [void]$argList.Add("--max-time")
    [void]$argList.Add([string]$MaxTimeSec)
    if ($ResolveIp -ne "") {
      $fmtIp = if ($ResolveIp.Contains(":")) { "[{0}]" -f $ResolveIp } else { $ResolveIp }
      [void]$argList.Add("--resolve")
      [void]$argList.Add(('"{0}:{1}:{2}"' -f $Uri.Host, $Uri.Port, $fmtIp))
    } elseif ($ForceIPv4) {
      [void]$argList.Add("-4")
    }
    [void]$argList.Add("-X")
    [void]$argList.Add("POST")
    [void]$argList.Add("-H")
    [void]$argList.Add('"Content-Type: application/json; charset=utf-8"')
    [void]$argList.Add("-H")
    [void]$argList.Add('"Expect:"')
    [void]$argList.Add("--data-binary")
    [void]$argList.Add(('"@{0}"' -f $bodyFile))
    [void]$argList.Add("--output")
    [void]$argList.Add(('"{0}"' -f $respFile))
    [void]$argList.Add("--write-out")
    [void]$argList.Add('"%{http_code}"')
    [void]$argList.Add(('"{0}"' -f $Uri.AbsoluteUri))

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $CurlPath
    $psi.Arguments = ($argList -join " ")
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $proc = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $waitMs = ($MaxTimeSec + 5) * 1000
    if (-not $proc.WaitForExit($waitMs)) {
      try { $proc.Kill() } catch {}
      return @{ ok = $false; statusCode = 0; message = ("Request timed out after {0}s" -f $MaxTimeSec); response = $null }
    }
    $outText = ""
    $errText = ""
    try {
      if ($outTask.Wait(2000)) { $outText = $outTask.Result }
    } catch {}
    try {
      if ($errTask.Wait(2000)) { $errText = $errTask.Result }
    } catch {}
    $statusCode = 0
    [void][int]::TryParse(($outText -replace '[^0-9]', ''), [ref]$statusCode)
    $respText = ""
    if (Test-Path $respFile) {
      $respText = [IO.File]::ReadAllText($respFile, [Text.Encoding]::UTF8)
    }

    if ($proc.ExitCode -ne 0) {
      $msg = ($errText -replace '\r?\n', ' ').Trim()
      if ($msg -eq "") { $msg = ("curl exit code {0}" -f $proc.ExitCode) }
      $msg = $msg -replace '^curl:\s*\(\d+\)\s*', ''
      return @{ ok = $false; statusCode = 0; message = $msg; response = $null }
    }
    if ($statusCode -ge 200 -and $statusCode -lt 300) {
      $parsedResp = $null
      if ($respText.Trim() -ne "") {
        try { $parsedResp = $respText | ConvertFrom-Json } catch {}
      }
      if ($null -eq $parsedResp) {
        $parsedResp = [PSCustomObject]@{ status = ("HTTP {0}" -f $statusCode) }
      }
      return @{ ok = $true; statusCode = $statusCode; message = ""; response = $parsedResp }
    }
    $snippet = ($respText -replace '\r?\n', ' ').Trim()
    if ($snippet.Length -gt 120) { $snippet = $snippet.Substring(0, 120) }
    $httpMsg = if ($snippet -ne "") { "HTTP {0}: {1}" -f $statusCode, $snippet } else { "HTTP {0}" -f $statusCode }
    return @{ ok = $false; statusCode = $statusCode; message = $httpMsg; response = $null }
  } finally {
    if ($null -ne $proc) { try { $proc.Dispose() } catch {} }
    if (Test-Path $bodyFile) { try { Remove-Item $bodyFile -Force -ErrorAction SilentlyContinue } catch {} }
    if (Test-Path $respFile) { try { Remove-Item $respFile -Force -ErrorAction SilentlyContinue } catch {} }
  }
}

if ($choice -eq "" -or $choice -match '^[Yy]') {
  $endpointUri = $null
  $uriOk = [Uri]::TryCreate($Endpoint, [UriKind]::Absolute, [ref]$endpointUri)
  $hasEnvProxy = [bool]($env:HTTPS_PROXY -or $env:HTTP_PROXY -or $env:ALL_PROXY)
  $hasSysProxy = $false
  if ($uriOk) {
    try {
      $sysProxy = [Net.WebRequest]::GetSystemWebProxy()
      if ($null -ne $sysProxy -and -not $sysProxy.IsBypassed($endpointUri)) {
        $proxyUri = $sysProxy.GetProxy($endpointUri)
        if ($null -ne $proxyUri -and $proxyUri.AbsoluteUri -ne $endpointUri.AbsoluteUri) {
          $hasSysProxy = $true
        }
      }
    } catch {}
  }
  $curlPath = Join-Path $env:SystemRoot "System32\curl.exe"
  $safeUriForCurl = $uriOk -and ($endpointUri.AbsoluteUri.IndexOf('"') -lt 0) -and ($endpointUri.AbsoluteUri -notmatch '[\r\n\x00]')
  # Use inbox curl.exe for direct links (fast connect-timeout + IP rotation) and env proxies;
  # keep Invoke-RestMethod when Windows WinINET system proxy is configured or curl.exe is unavailable.
  $useCurl = $safeUriForCurl -and (Test-Path $curlPath) -and ($hasEnvProxy -or -not $hasSysProxy)
  $hasGlobalV6 = if ($useCurl -and -not $hasEnvProxy -and -not $hasSysProxy) { Test-HasGlobalIPv6 } else { $false }
  $baseCandidateIps = if ($useCurl -and -not $hasEnvProxy -and -not $hasSysProxy) {
    @(Get-UploadCandidateIps -Uri $endpointUri -IncludeIPv6 $hasGlobalV6)
  } else {
    @()
  }
  $preferredIp = ""

  foreach ($item in $uploadItems) {
    $body = $item | ConvertTo-Json -Depth 6
    $bodyBytes = [Text.Encoding]::UTF8.GetBytes($body)
    $attemptIps = @()
    if ($baseCandidateIps.Count -gt 0) {
      if ($preferredIp -ne "" -and ($baseCandidateIps -contains $preferredIp)) {
        $attemptIps = @($preferredIp) + @($baseCandidateIps | Where-Object { $_ -ne $preferredIp })
      } else {
        $attemptIps = $baseCandidateIps
      }
    }
    $maxAttempts = 6
    for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
      $statusCode = 0
      $errMessage = ""
      $targetIp = if ($attemptIps.Count -gt 0) { $attemptIps[($attempt - 1) % $attemptIps.Count] } else { "" }
      Write-ProbeStep ("Submitting report for {0} (attempt {1}/{2})..." -f $item.model, $attempt, $maxAttempts)

      if ($useCurl) {
        try {
          $curlRes = Invoke-GpuReportCurlPost -CurlPath $curlPath -Uri $endpointUri -BodyBytes $bodyBytes `
            -ResolveIp $targetIp -ForceIPv4 (-not $hasEnvProxy -and -not $hasGlobalV6) `
            -ConnectTimeoutSec 8 -MaxTimeSec 15
          if ($curlRes.ok) {
            if ($targetIp -ne "") { $preferredIp = $targetIp }
            $statusLabel = if ($null -ne $curlRes.response -and $curlRes.response.status) { $curlRes.response.status } else { "accepted" }
            Write-Host ("[{0}] Submitted: {1}" -f $item.model, $statusLabel) -ForegroundColor Green
            break
          }
          $statusCode = [int]$curlRes.statusCode
          $errMessage = [string]$curlRes.message
        } catch {
          # Fall back to Invoke-RestMethod if curl.exe cannot be spawned
          $useCurl = $false
          $errMessage = $_.Exception.Message
        }
      }

      if (-not $useCurl) {
        try {
          try { [Net.ServicePointManager]::DnsRefreshTimeout = 0 } catch {}
          $resp = Invoke-RestMethod -Uri $Endpoint -Method Post -ContentType "application/json; charset=utf-8" -Body $bodyBytes -TimeoutSec 25
          $statusLabel = if ($null -ne $resp -and $resp.status) { $resp.status } else { "accepted" }
          Write-Host ("[{0}] Submitted: {1}" -f $item.model, $statusLabel) -ForegroundColor Green
          break
        } catch {
          $errorResponse = $null
          try { $errorResponse = $_.Exception.Response } catch {}
          if ($null -ne $errorResponse) {
            try { $statusCode = [int]$errorResponse.StatusCode } catch { $statusCode = 0 }
          }
          $errMessage = $_.Exception.Message
        }
      }

      $retryable = ($statusCode -eq 0) -or ($statusCode -eq 408) -or ($statusCode -eq 429) -or ($statusCode -ge 500)
      if ($attempt -lt $maxAttempts -and $retryable) {
        Write-Host ("[{0}] Submit attempt {1}/{2} failed: {3}. Retrying..." -f $item.model, $attempt, $maxAttempts, $errMessage) -ForegroundColor DarkYellow
        Start-Sleep -Seconds ([Math]::Min([int][Math]::Ceiling($attempt / 2.0), 3))
      } else {
        Write-Host ("[{0}] Submit failed: {1}" -f $item.model, $errMessage) -ForegroundColor Yellow
        break
      }
    }
  }
}
