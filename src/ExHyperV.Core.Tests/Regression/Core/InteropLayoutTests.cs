using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class InteropLayoutTests
{
    // x64 and ARM64 use the same Windows layouts. Check names as well as offsets
    // so swapping two equally sized fields cannot pass the size check.
    [TestMethod]
    public void DisplayAndProcessBuffersMatchWindows64()
    {
        Check<NativeMethods.DISPLAY_DEVICEW>(840,
            ("cb", 0), ("DeviceName", 4), ("DeviceString", 68), ("StateFlags", 324), ("DeviceID", 328), ("DeviceKey", 584));
        Check<NativeMethods.DEVMODEW>(220,
            ("dmDeviceName", 0), ("dmSpecVersion", 64), ("dmDriverVersion", 66), ("dmSize", 68), ("dmDriverExtra", 70),
            ("dmFields", 72), ("dmPositionX", 76), ("dmPositionY", 80), ("dmDisplayOrientation", 84), ("dmDisplayFixedOutput", 88),
            ("dmColor", 92), ("dmDuplex", 94), ("dmYResolution", 96), ("dmTTOption", 98), ("dmCollate", 100), ("dmFormName", 102),
            ("dmLogPixels", 166), ("dmBitsPerPel", 168), ("dmPelsWidth", 172), ("dmPelsHeight", 176), ("dmDisplayFlags", 180),
            ("dmDisplayFrequency", 184), ("dmICMMethod", 188), ("dmICMIntent", 192), ("dmMediaType", 196), ("dmDitherType", 200),
            ("dmReserved1", 204), ("dmReserved2", 208), ("dmPanningWidth", 212), ("dmPanningHeight", 216));
        Check<HostCpuEtwNative.PROCESSENTRY32W>(568,
            ("dwSize", 0), ("cntUsage", 4), ("th32ProcessID", 8), ("th32DefaultHeapID", 16), ("th32ModuleID", 24),
            ("cntThreads", 28), ("th32ParentProcessID", 32), ("pcPriClassBase", 36), ("dwFlags", 40), ("szExeFile", 44));
        Check<NVDRS_SETTING>(12320,
            ("version", 0), ("settingName", 4), ("settingId", 4100), ("settingType", 4104), ("settingLocation", 4108),
            ("isCurrentPredefined", 4112), ("isPredefinedValid", 4116), ("predefinedUnion", 4120), ("currentUnion", 8220));
    }

    [TestMethod]
    public void FileStructuresMatchWindows64()
    {
        Check<ConsoleAppShortcutService.OpenFileNameW>(152,
            ("StructSize", 0), ("HwndOwner", 8), ("Instance", 16), ("Filter", 24), ("CustomFilter", 32), ("MaxCustomFilter", 40),
            ("FilterIndex", 44), ("File", 48), ("MaxFile", 56), ("FileTitle", 64), ("MaxFileTitle", 72), ("InitialDir", 80),
            ("Title", 88), ("Flags", 96), ("FileOffset", 100), ("FileExtension", 102), ("DefExt", 104), ("CustData", 112),
            ("Hook", 120), ("TemplateName", 128), ("PvReserved", 136), ("DwReserved", 144), ("FlagsEx", 148));
        Check<HostDiskResource.AttributeTag>(8, ("Attributes", 0), ("Tag", 4));
        Check<GuestVolumeFiles.NativeFileTime>(8, ("dwLowDateTime", 0), ("dwHighDateTime", 4));
        Check<GuestVolumeFiles.BasicInfo>(40, ("Creation", 0), ("Access", 8), ("Write", 16), ("Change", 24), ("Attributes", 32));
        Check<GuestVolumeFiles.FileInformation>(52,
            ("RawAttributes", 0), ("Creation", 4), ("Access", 12), ("Write", 20), ("Volume", 28),
            ("SizeHigh", 32), ("SizeLow", 36), ("Links", 40), ("IndexHigh", 44), ("IndexLow", 48));
        Check<ExportSourceLease.FileIdentity>(52,
            ("Attributes", 0), ("CreationLow", 4), ("CreationHigh", 8), ("AccessLow", 12), ("AccessHigh", 16),
            ("WriteLow", 20), ("WriteHigh", 24), ("Volume", 28), ("SizeHigh", 32), ("SizeLow", 36),
            ("Links", 40), ("IndexHigh", 44), ("IndexLow", 48));
    }

    private static void Check<T>(int size, params (string Name, int Offset)[] fields) where T : unmanaged
    {
        Assert.AreEqual(size, Unsafe.SizeOf<T>(), typeof(T).FullName);
        Assert.AreEqual(size, Marshal.SizeOf<T>(), typeof(T).FullName);
        Assert.AreEqual(fields.Length, typeof(T).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length);
        foreach (var (name, offset) in fields)
            Assert.AreEqual((nint)offset, Marshal.OffsetOf<T>(name), $"{typeof(T).Name}.{name}");
    }
}
