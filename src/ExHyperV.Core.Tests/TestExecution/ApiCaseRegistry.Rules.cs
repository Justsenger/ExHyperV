using System.ComponentModel;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Core.Tests.TestExecution;

internal static partial class ApiCaseRegistry
{
    private static void AddRuleCases(Action<string, Action<ApiCaseContext>[]> add)
    {
        add("HostGpuService.IsGpuPartitioningVersionSupported()", [c => { foreach (var row in new[] { (17133, false), (17134, true), (17135, true) }) c.Equal(row.Item2, c.Call(() => HostGpuService.IsGpuPartitioningVersionSupported(row.Item1)), "Build " + row.Item1); c.Equal(Environment.OSVersion.Version.Build >= 17134, c.Call(() => HostGpuService.IsGpuPartitioningVersionSupported()), "省略版本时使用宿主版本"); }]);
        add("HostGpuService.IsHardwareGpuSchedulingSupported()", [c => { foreach (var row in new[] { (19040, false), (19041, true), (19042, true) }) c.Equal(row.Item2, c.Call(() => HostGpuService.IsHardwareGpuSchedulingSupported(row.Item1)), "Build " + row.Item1); c.Equal(Environment.OSVersion.Version.Build >= 19041, c.Call(() => HostGpuService.IsHardwareGpuSchedulingSupported()), "省略版本时使用宿主版本"); }]);
        add("HostNvmeService.IsNativeNvmeSupported()", [c => { foreach (var row in new[] { (26099, false), (26100, true), (26101, true) }) c.Equal(row.Item2, c.Call(() => HostNvmeService.IsNativeNvmeSupported(row.Item1)), "Build " + row.Item1); c.Equal(Environment.OSVersion.Version.Build >= 26100, c.Call(() => HostNvmeService.IsNativeNvmeSupported()), "省略版本时使用宿主版本"); }]);
        add("HostNetworkService.ValidateDynamicMacAddressRange()", [c => {
            foreach(var row in new[]{("00:15:5d:00:00:00","00:15:5d:ff:ff:ff",true),("00155D000000","00155D000000",true),("00155DFFFFFF","00155D000000",false),("bad","00155DFFFFFF",false)}) {
                var r=c.Call(()=>HostNetworkService.ValidateDynamicMacAddressRange(row.Item1,row.Item2)); c.Equal(row.Item3,r.Error is null,"MAC 范围 "+row.Item1+" → "+row.Item2);
                if(row.Item3){c.Equal(row.Item1.Replace(":","").ToUpperInvariant(),r.Minimum,"规范下界");c.Equal(row.Item2.Replace(":","").ToUpperInvariant(),r.Maximum,"规范上界");}
            }
        }]);
        add("VmNetworkService 地址修改规则", [c => { c.Equal(true, c.Call(() => VmNetworkService.CanEditMacAddress(false)), "静止状态允许编辑"); c.Equal(false, c.Call(() => VmNetworkService.CanEditMacAddress(true)), "活动状态锁定 MAC"); }]);
        add("VmNetworkService.GetConnectionError()", [c => {
            foreach(var row in new[]{(true,0,true),(true,1,false),(false,0,false),(false,2,false)}) c.Equal(row.Item3,c.Call(()=>VmNetworkService.GetConnectionError(row.Item1,row.Item2)) is not null,"连接 "+row.Item1+"，交换机数量 "+row.Item2);
        }]);
        add("VmProcessorService.GetHostCapabilities()", [c => {
            foreach(var platform in Enum.GetValues<HostProcessorPlatform>()) foreach(bool supported in new[]{false,true}) foreach(var types in new[]{Array.Empty<string>(),new[]{"SNP"},new[]{"TDX"},new[]{"VBS"}}) {
                var r=c.Call(()=>VmProcessorService.GetHostCapabilities(platform,supported,types));
                c.Require(r.IsIntel==(platform==HostProcessorPlatform.Intel) && r.IsArm64==(platform==HostProcessorPlatform.Arm64) && r.HardwareIsolationSupported==(supported&&(types.Contains("SNP")||types.Contains("TDX"))),"平台 "+platform+"，支持="+supported+"，类型="+string.Join(',',types));
            }
        }]);
        add("VmSecurityService 状态修改规则", [c => {
            foreach(int generation in new[]{1,2}) foreach(var state in Enum.GetValues<VmState>()) c.Equal(generation==2&&state==VmState.PoweredOff,c.Call(()=>VmSecurityService.CanEdit(generation,state)),"代数 "+generation+"，状态 "+state);
        }]);
        add("VmStorageService.GetControllerNumbers()", [c => { c.Sequence(new[] { 0, 1 }, c.Call(() => VmStorageService.GetControllerNumbers("IDE")), "IDE 控制器编号"); c.Sequence(new[] { 0, 1, 2, 3 }, c.Call(() => VmStorageService.GetControllerNumbers("SCSI")), "SCSI 控制器编号"); }]);
        add("VmStorageService.GetControllerTypes()", [c => {
            foreach(var row in new[]{(1,false,"HardDisk",new[]{"IDE","SCSI"}),(1,true,"HardDisk",new[]{"SCSI"}),(1,false,"DvdDrive",new[]{"IDE"}),(1,true,"DvdDrive",new[]{"IDE"}),(2,false,"HardDisk",new[]{"SCSI"}),(2,true,"HardDisk",new[]{"SCSI"}),(2,false,"DvdDrive",new[]{"SCSI"}),(2,true,"DvdDrive",new[]{"SCSI"})}) c.Sequence(row.Item4,c.Call(()=>VmStorageService.GetControllerTypes(row.Item1,row.Item2,row.Item3)),"代数/活动/类型 "+row.Item1+"/"+row.Item2+"/"+row.Item3);
        }]);
        add("VmStorageService.CanEditStoragePath()", [c => {
            c.Equal(false,c.Call(()=>VmStorageService.CanEditStoragePath(null)),"目标缺席");c.Equal(false,c.Call(()=>VmStorageService.CanEditStoragePath(new(){DiskType="Physical"})),"物理磁盘");c.Equal(true,c.Call(()=>VmStorageService.CanEditStoragePath(new(){DiskType="Dynamic"})),"虚拟磁盘");
        }]);
        add("VmStorageService.GetAvailableLocations()", [c => {
            VmStorageAttachment[] occupied=[new(){ControllerType="SCSI",ControllerNumber=0,ControllerLocation=0},new(){ControllerType="SCSI",ControllerNumber=0,ControllerLocation=2},new(){ControllerType="SCSI",ControllerNumber=1,ControllerLocation=3}];
            c.Sequence(Enumerable.Range(0,64).Except([0,2]),c.Call(()=>VmStorageService.GetAvailableLocations("SCSI",0,occupied)),"仅排除所选控制器的占用位置");
            c.Sequence(new[]{0,1},c.Call(()=>VmStorageService.GetAvailableLocations("IDE",0,[])),"空 IDE 控制器");
            c.Equal(0,c.Call(()=>VmStorageService.GetAvailableLocations("IDE",0,[new(){ControllerType="IDE",ControllerNumber=0,ControllerLocation=0},new(){ControllerType="IDE",ControllerNumber=0,ControllerLocation=1}])).Count,"已满 IDE 控制器");
        }]);
        add("VmIpService.GetPrimaryAddress()", [c => {
            VmNetworkAdapter[] adapters=[new(){IpAddresses=["bad","::1","fe80::1"]},new(){IpAddresses=["192.0.2.8,192.0.2.9"]}];
            c.Equal("192.0.2.8",c.Call(()=>VmIpService.GetPrimaryAddress(adapters)),"跳过无效文本与 IPv6 后取得首个 IPv4");
        },c=>{c.Equal("",c.Call(()=>VmIpService.GetPrimaryAddress([])),"空列表默认值");c.Equal("备用",c.Call(()=>VmIpService.GetPrimaryAddress([],"备用")),"显式回退文本");}]);
        add("HostProcessorPlatformService.GetArchitecture()", [c => { CheckArchitecture(c); c.Evidence.Add("本进程架构：" + RuntimeInformation.ProcessArchitecture); }]);
        add("VmSerialPortService.NormalizePipePath()", [c =>
        {
            c.Equal("", c.Call(() => VmSerialPortService.NormalizePipePath(null)), "null 归一化为空串");
            c.Equal("", c.Call(() => VmSerialPortService.NormalizePipePath("   ")), "空白字符串归一化为空串");
            c.Equal(@"\\.\pipe\vm-com1", c.Call(() => VmSerialPortService.NormalizePipePath("vm-com1")), "短管道名补全本地命名管道前缀");
            c.Equal(@"\\.\pipe\vm-com2", c.Call(() => VmSerialPortService.NormalizePipePath("  vm-com2  ")), "短管道名先裁剪空白");
            c.Equal(@"\\.\pipe\existing", c.Call(() => VmSerialPortService.NormalizePipePath(@"\\.\pipe\existing")), "已有本地管道前缀保持原样");
            c.Equal(@"\\server01\pipe\kd2", c.Call(() => VmSerialPortService.NormalizePipePath(@"\\server01\pipe\kd2")), "完整远端管道路径保持原样");
        }]);
        add("VmSerialPortService.GetPipePathError()", [c =>
        {
            foreach (string valid in new[] { @"\\.\pipe\exhyperv-com1" })
                c.Equal<string?>(null, c.Call(() => VmSerialPortService.GetPipePathError(valid)), "有效管道路径：" + valid);
            foreach (string invalid in new[] { @"\\server01\pipe\kd_1", @"\\.\pipe\", @"\\.\pipe\.", @"\\.\pipe\..", @"\\.\pipe\foo\", @"\\.\pipe\bad?name", @"\\.\pipe\a/b", @"C:\pipe\test", @"\\.\other\name" })
                c.Require(c.Call(() => VmSerialPortService.GetPipePathError(invalid)) is not null, "非法管道路径：" + invalid);
        }]);
    }
    private static void CheckArchitecture(ApiCaseContext c)
    {
        // GetNativeSystemInfo can report x64 to an emulated x64 process on ARM64.
        const nint currentProcessPseudoHandle = -1;
        if (!IsWow64Process2(currentProcessPseudoHandle, out _, out var nativeMachine))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var expected = nativeMachine switch
        {
            Machine.I386 => Architecture.X86,
            Machine.Amd64 => Architecture.X64,
            Machine.Arm or Machine.ArmThumb2 => Architecture.Arm,
            Machine.Arm64 => Architecture.Arm64,
            _ => throw new InvalidDataException("未知宿主架构：" + nativeMachine)
        };
        c.Equal(expected, c.Call(HostProcessorPlatformService.GetArchitecture),
            $"与 Windows 原生架构对照，进程架构为 {RuntimeInformation.ProcessArchitecture}");
    }
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWow64Process2(nint process, out Machine processMachine, out Machine nativeMachine);
}
