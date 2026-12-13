using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>GPU 性能的独立可查询字段；可以任意选择其中一项，不要求整组读取或返回。</summary>
public static class VmGpuPerformanceFields
{
    /// <summary>GPU 三维引擎使用率：虚拟机 GPU 三维引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机 GPU 三维引擎的合计使用率，单位为 %。</meaning>
    /// <unit>%</unit>
    /// <values>对同类 GPU 引擎的使用率求和，多引擎并行时可以超过 100%。</values>
    /// <source>VmQueryService.GetGpuPerformanceAsync 的 GPU 引擎样本，读取或派生 Gpu3d。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> Gpu3d = new("GpuPerformance.Gpu3d", nameof(SR.Query_GpuPerformance_Gpu3d), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "Gpu3d");

    /// <summary>GPU 复制引擎使用率：虚拟机 GPU 复制引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机 GPU 复制引擎的合计使用率，单位为 %。</meaning>
    /// <unit>%</unit>
    /// <values>对同类 GPU 引擎的使用率求和，多引擎并行时可以超过 100%。</values>
    /// <source>VmQueryService.GetGpuPerformanceAsync 的 GPU 引擎样本，读取或派生 GpuCopy。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> GpuCopy = new("GpuPerformance.GpuCopy", nameof(SR.Query_GpuPerformance_GpuCopy), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "GpuCopy");

    /// <summary>GPU 编码引擎使用率：虚拟机 GPU 视频编码引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机 GPU 视频编码引擎的合计使用率，单位为 %。</meaning>
    /// <unit>%</unit>
    /// <values>对同类 GPU 引擎的使用率求和，多引擎并行时可以超过 100%。</values>
    /// <source>VmQueryService.GetGpuPerformanceAsync 的 GPU 引擎样本，读取或派生 GpuEncode。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> GpuEncode = new("GpuPerformance.GpuEncode", nameof(SR.Query_GpuPerformance_GpuEncode), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "GpuEncode");

    /// <summary>GPU 解码引擎使用率：虚拟机 GPU 视频解码引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机 GPU 视频解码引擎的合计使用率，单位为 %。</meaning>
    /// <unit>%</unit>
    /// <values>对同类 GPU 引擎的使用率求和，多引擎并行时可以超过 100%。</values>
    /// <source>VmQueryService.GetGpuPerformanceAsync 的 GPU 引擎样本，读取或派生 GpuDecode。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> GpuDecode = new("GpuPerformance.GpuDecode", nameof(SR.Query_GpuPerformance_GpuDecode), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "GpuDecode");

    /// <summary>GPU / NPU 计算引擎使用率：虚拟机 GPU 或 NPU 计算引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机 GPU 或 NPU 计算引擎的合计使用率，单位为 %。</meaning>
    /// <unit>%</unit>
    /// <values>对同类计算引擎的使用率求和，多引擎并行时可以超过 100%。</values>
    /// <source>VmQueryService.GetGpuPerformanceAsync 的 GPU Engine Compute 样本，读取或派生 GpuCompute。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> GpuCompute = new("GpuPerformance.GpuCompute", nameof(SR.Query_GpuPerformance_GpuCompute), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "GpuCompute");

    /// <summary>本次是否枚举到归属于虚拟机进程的 GPU 引擎计数器实例。</summary>
    /// <fielddoc>
    /// <meaning>存在匹配的引擎实例即为 true，即使使用率为 0%，不证明来宾驱动已安装、正常工作或正在执行 GPU 负载。</meaning>
    /// <source>VmQueryService.GetGpuPerformanceAsync 的 GPU 引擎样本，读取或派生 HasGpuEngineInstance。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// <values kind="options"><c>true</c> 表示找到匹配的 GPU 引擎实例，<c>false</c> 表示未找到。</values>
    /// </fielddoc>
    public static readonly VmQueryField<bool> HasGpuEngineInstance = new("GpuPerformance.HasGpuEngineInstance", nameof(SR.Query_GpuPerformance_HasGpuEngineInstance), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "HasGpuEngineInstance");

    /// <summary>GPU 专用显存占用：虚拟机进程在宿主上的 GPU 专用显存占用，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机关联工作进程在宿主 GPU Process Memory Dedicated Usage 中的当前占用字节数，UMA 核显通常为 0。</meaning>
    /// <unit>B</unit>
    /// <source>Windows GPU Process Memory 性能计数器的 Dedicated Usage 实例汇总，读取或派生 DedicatedMemoryUsedBytes。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// <values kind="format">单位为字节，例如 <c>1073741824</c> 表示 1 GiB，<c>0</c> 表示当前无对应显存占用。</values>
    /// </fielddoc>
    public static readonly VmQueryField<ulong> DedicatedMemoryUsedBytes = new("GpuPerformance.DedicatedMemoryUsedBytes", nameof(SR.Query_GpuPerformance_DedicatedMemoryUsedBytes), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "DedicatedMemoryUsedBytes");

    /// <summary>GPU 共享显存占用：虚拟机进程在宿主上的 GPU 共享系统显存占用，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机关联工作进程在宿主 GPU Process Memory Shared Usage 中的当前占用字节数。</meaning>
    /// <unit>B</unit>
    /// <source>Windows GPU Process Memory 性能计数器的 Shared Usage 实例汇总，读取或派生 SharedMemoryUsedBytes。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// <values kind="format">单位为字节，例如 <c>1073741824</c> 表示 1 GiB，<c>0</c> 表示当前无对应显存占用。</values>
    /// </fielddoc>
    public static readonly VmQueryField<ulong> SharedMemoryUsedBytes = new("GpuPerformance.SharedMemoryUsedBytes", nameof(SR.Query_GpuPerformance_SharedMemoryUsedBytes), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "SharedMemoryUsedBytes");

    /// <summary>GPU 本地显存占用：虚拟机进程在宿主上的本地显存占用，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机关联工作进程在宿主 GPU Process Memory Local Usage 中的当前占用字节数，在 UMA 核显上反映内核为 GPU 预留或提交的本地段占用。</meaning>
    /// <unit>B</unit>
    /// <source>Windows GPU Process Memory 性能计数器的 Local Usage 实例汇总，读取或派生 LocalMemoryUsedBytes。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// <values kind="format">单位为字节，例如 <c>1073741824</c> 表示 1 GiB，<c>0</c> 表示当前无对应显存占用。</values>
    /// </fielddoc>
    public static readonly VmQueryField<ulong> LocalMemoryUsedBytes = new("GpuPerformance.LocalMemoryUsedBytes", nameof(SR.Query_GpuPerformance_LocalMemoryUsedBytes), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "LocalMemoryUsedBytes");

    /// <summary>GPU 总提交显存：虚拟机进程在宿主上的 GPU 总提交显存，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>虚拟机关联工作进程在宿主 GPU Process Memory Total Committed 中的当前提交字节数。</meaning>
    /// <unit>B</unit>
    /// <source>Windows GPU Process Memory 性能计数器的 Total Committed 实例汇总，读取或派生 CommittedMemoryBytes。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// <values kind="format">单位为字节，例如 <c>1073741824</c> 表示 1 GiB，<c>0</c> 表示当前无已提交显存。</values>
    /// </fielddoc>
    public static readonly VmQueryField<ulong> CommittedMemoryBytes = new("GpuPerformance.CommittedMemoryBytes", nameof(SR.Query_GpuPerformance_CommittedMemoryBytes), "GPU", VmQueryCollection.VirtualMachine, "GpuPerformance", "CommittedMemoryBytes");

    /// <summary>单卡 GPU 三维引擎使用率：该已分配 GPU 适配器上 3D 引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>按适配器 LUID 归属到当前 GPU 分区条目的 3D 引擎合计使用率，多引擎并行时可超过 100%。</meaning>
    /// <unit>%</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Engine 计数器。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> AdapterGpu3d = new("GpuPerformance.AdapterGpu3d", nameof(SR.Query_GpuPerformance_AdapterGpu3d), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterGpu3d");

    /// <summary>单卡 GPU 复制引擎使用率：该已分配 GPU 适配器上复制引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>按适配器 LUID 归属到当前 GPU 分区条目的复制引擎合计使用率。</meaning>
    /// <unit>%</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Engine 计数器。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> AdapterGpuCopy = new("GpuPerformance.AdapterGpuCopy", nameof(SR.Query_GpuPerformance_AdapterGpuCopy), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterGpuCopy");

    /// <summary>单卡 GPU 编码引擎使用率：该已分配 GPU 适配器上视频编码引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>按适配器 LUID 归属到当前 GPU 分区条目的视频编码引擎合计使用率。</meaning>
    /// <unit>%</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Engine 计数器。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> AdapterGpuEncode = new("GpuPerformance.AdapterGpuEncode", nameof(SR.Query_GpuPerformance_AdapterGpuEncode), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterGpuEncode");

    /// <summary>单卡 GPU 解码引擎使用率：该已分配 GPU 适配器上视频解码引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>按适配器 LUID 归属到当前 GPU 分区条目的视频解码引擎合计使用率。</meaning>
    /// <unit>%</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Engine 计数器。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> AdapterGpuDecode = new("GpuPerformance.AdapterGpuDecode", nameof(SR.Query_GpuPerformance_AdapterGpuDecode), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterGpuDecode");

    /// <summary>单卡计算引擎使用率：该已分配 GPU 或 NPU 适配器上计算引擎的合计使用率，单位为 %。</summary>
    /// <fielddoc>
    /// <meaning>按适配器 LUID 归属到当前分区条目的计算引擎合计使用率，用于 NPU-PV 或 GPU Compute 引擎监控。</meaning>
    /// <unit>%</unit>
    /// <source>按 LUID 关联 PnP 设备实例并汇总 GPU Engine Compute 计数器。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<double> AdapterGpuCompute = new("GpuPerformance.AdapterGpuCompute", nameof(SR.Query_GpuPerformance_AdapterGpuCompute), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterGpuCompute");

    /// <summary>当前虚拟机在该适配器上各物理引擎的占用率，按 Windows 节点号索引。</summary>
    /// <fielddoc>
    /// <meaning>按节点号汇总属于同一虚拟机的进程，仅包含采样到的节点。</meaning>
    /// <unit>%</unit>
    /// <values>键为节点号，值为 0 到 100 的占用百分比。</values>
    /// <source>Windows GPU Engine 性能计数器。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<IReadOnlyDictionary<int, double>> AdapterGpuNodes = new("GpuPerformance.AdapterGpuNodes", nameof(SR.Query_GpuPerformance_AdapterGpuNodes), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterGpuNodes");

    /// <summary>单卡引擎实例可见：本次是否枚举到归属于该已分配 GPU 或 NPU 的引擎计数器实例。</summary>
    /// <fielddoc>
    /// <meaning>存在匹配该适配器 LUID 的引擎实例即为 true，用于区分多卡场景中单张卡是否已建立引擎监控实例。</meaning>
    /// <source>按 LUID 关联 PnP 设备实例并检查 GPU Engine 计数器存在性。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// <values kind="options"><c>true</c> 表示存在该卡的引擎实例，<c>false</c> 表示未检测到。</values>
    /// </fielddoc>
    public static readonly VmQueryField<bool> AdapterHasEngineInstance = new("GpuPerformance.AdapterHasEngineInstance", nameof(SR.Query_GpuPerformance_AdapterHasEngineInstance), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterHasEngineInstance");

    /// <summary>单卡 GPU 专用显存占用：虚拟机进程在该已分配 GPU 上的专用显存占用，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>按 LUID 归属到当前 GPU 分区条目的 GPU Process Memory Dedicated Usage 占用字节数。</meaning>
    /// <unit>B</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Process Memory。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<ulong> AdapterDedicatedMemoryUsedBytes = new("GpuPerformance.AdapterDedicatedMemoryUsedBytes", nameof(SR.Query_GpuPerformance_AdapterDedicatedMemoryUsedBytes), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterDedicatedMemoryUsedBytes");

    /// <summary>单卡 GPU 共享显存占用：虚拟机进程在该已分配 GPU 上的共享显存占用，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>按 LUID 归属到当前 GPU 分区条目的 GPU Process Memory Shared Usage 占用字节数。</meaning>
    /// <unit>B</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Process Memory。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<ulong> AdapterSharedMemoryUsedBytes = new("GpuPerformance.AdapterSharedMemoryUsedBytes", nameof(SR.Query_GpuPerformance_AdapterSharedMemoryUsedBytes), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterSharedMemoryUsedBytes");

    /// <summary>单卡 GPU 本地显存占用：虚拟机进程在该已分配 GPU 上的本地显存占用，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>按 LUID 归属到当前 GPU 分区条目的 GPU Process Memory Local Usage 占用字节数。</meaning>
    /// <unit>B</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Process Memory。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<ulong> AdapterLocalMemoryUsedBytes = new("GpuPerformance.AdapterLocalMemoryUsedBytes", nameof(SR.Query_GpuPerformance_AdapterLocalMemoryUsedBytes), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterLocalMemoryUsedBytes");

    /// <summary>单卡 GPU 总提交显存：虚拟机进程在该已分配 GPU 上的总提交显存，单位为字节。</summary>
    /// <fielddoc>
    /// <meaning>按 LUID 归属到当前 GPU 分区条目的 GPU Process Memory Total Committed 字节数。</meaning>
    /// <unit>B</unit>
    /// <source>按 LUID 关联 DXGI PnP 设备实例并汇总 GPU Process Memory。</source>
    /// <references><see cref="VmGpuService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<ulong> AdapterCommittedMemoryBytes = new("GpuPerformance.AdapterCommittedMemoryBytes", nameof(SR.Query_GpuPerformance_AdapterCommittedMemoryBytes), "GPU", VmQueryCollection.GpuAssignments, "GpuAdapterPerformance", "AdapterCommittedMemoryBytes");

    internal static readonly VmQueryField[] Items =
    [
        Gpu3d, GpuCopy, GpuEncode, GpuDecode, GpuCompute, HasGpuEngineInstance,
        DedicatedMemoryUsedBytes, SharedMemoryUsedBytes, LocalMemoryUsedBytes, CommittedMemoryBytes,
        AdapterGpu3d, AdapterGpuCopy, AdapterGpuEncode, AdapterGpuDecode, AdapterGpuCompute, AdapterGpuNodes, AdapterHasEngineInstance,
        AdapterDedicatedMemoryUsedBytes, AdapterSharedMemoryUsedBytes, AdapterLocalMemoryUsedBytes, AdapterCommittedMemoryBytes
    ];
}
