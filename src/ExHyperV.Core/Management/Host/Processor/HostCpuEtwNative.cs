using ExHyperV.Tools;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using ExHyperV.Models;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

internal sealed record LogicalProcessorTopologyItem(
    int LogicalProcessorIndex,
    int ProcessorGroup,
    int GroupProcessorIndex,
    CpuCoreType CoreType,
    int SocketIndex = 0,
    int NumaNode = 0);

internal sealed record ProcessSnapshotItem(
    int ProcessId,
    int ParentProcessId,
    string ImageName,
    Guid? VmOwnerId = null);

internal sealed record ProcessThreadSnapshot(
    IReadOnlyDictionary<int, ProcessSnapshotItem> Processes,
    IReadOnlyDictionary<int, int> ThreadToProcess);

internal sealed record EtwHarvestWindow(
    long StartQpc,
    long EndQpc,
    long QpcFrequency,
    uint EventsLost,
    uint RealTimeBuffersLost,
    IReadOnlyDictionary<int, long> IdleTicksByLp,
    IReadOnlyDictionary<(int Lp, uint Pid), long> PidTicksByLp,
    IReadOnlyDictionary<(int Lp, uint Tid), long> UnresolvedTidTicksByLp,
    IReadOnlyDictionary<uint, uint> ObservedThreadToPid,
    IReadOnlyDictionary<int, ProcessSnapshotItem>? ObservedProcesses = null);

internal interface IKernelThreadTrace : IDisposable
{
    bool ProcessTopologyDirty { get; }
    event Action? VmProcessTopologyChanged;
    void ClearProcessTopologyDirty();
    void SeedProcesses(IReadOnlyDictionary<int, ProcessSnapshotItem> processes);
    void SeedThreads(IReadOnlyDictionary<int, int> threadToPid);
    EtwHarvestWindow HarvestWindow();
}

internal static unsafe partial class HostCpuEtwNative
{
    private const int InsufficientBuffer = 122;
    private const uint RelationProcessorCore = 0;
    private const uint RelationNumaNode = 1;
    private const uint RelationProcessorPackage = 3;
    private const uint RelationGroup = 4;
    private const uint RelationNumaNodeEx = 6;
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint Th32csSnapThread = 0x00000004;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint EventTraceSystemLoggerMode = 0x02000000;
    private const uint EventTraceFlagProcess = 0x00000001;
    private const uint EventTraceFlagThread = 0x00000002;
    private const uint EventTraceFlagCSwitch = 0x00000010;
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceControlFlush = 3;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    internal const uint ProcessTraceModeRawTimestamp = 0x00001000;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    internal const ushort EventHeaderFlag32BitHeader = 0x0020;
    internal const ushort EventHeaderFlag64BitHeader = 0x0040;
    private const ushort EventHeaderFlagProcessorIndex = 0x0200;

    internal static readonly Guid ProcessProviderGuid = new("3d6fa8d0-fe05-11d0-9dda-00c04fd7ba7c");
    internal static readonly Guid ThreadProviderGuid = new("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");

    private const ulong InvalidTraceHandle = ulong.MaxValue;
    private const string TraceSessionPrefix = "ExHyperV.CpuTrace.";
    private const int MaxQueryAllTracesSessions = 64;

    private static readonly ConcurrentDictionary<RealTimeKernelThreadTrace, byte> ActiveTraces = new();
    private static int _processExitHookRegistered;

    internal static void StopAllActiveTraces()
    {
        foreach (var active in ActiveTraces.Keys)
        {
            try { active.Dispose(); }
            catch { }
        }
    }

    private static void EnsureProcessExitHookRegistered()
    {
        if (Interlocked.CompareExchange(ref _processExitHookRegistered, 1, 0) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => StopAllActiveTraces();
        }
    }

    internal static void CleanupOrphanedTraceSessions()
    {
        try
        {
            const int maxChars = 1024;
            int structSize = sizeof(EVENT_TRACE_PROPERTIES);
            int itemStride = structSize + maxChars * sizeof(char) * 2;
            int totalBytes = itemStride * (MaxQueryAllTracesSessions + 1);
            IntPtr block = Marshal.AllocHGlobal(totalBytes);
            try
            {
                Unsafe.InitBlockUnaligned((void*)block, 0, (uint)totalBytes);
                IntPtr* ptrs = stackalloc IntPtr[MaxQueryAllTracesSessions];
                for (int i = 0; i < MaxQueryAllTracesSessions; i++)
                {
                    IntPtr item = block + i * itemStride;
                    var props = (EVENT_TRACE_PROPERTIES*)item;
                    props->Wnode.BufferSize = (uint)itemStride;
                    props->LoggerNameOffset = (uint)structSize;
                    props->LogFileNameOffset = (uint)(structSize + maxChars * sizeof(char));
                    ptrs[i] = item;
                }

                uint rc = Native.QueryAllTracesW(ptrs, MaxQueryAllTracesSessions, out uint count);
                if (rc is not (0 or 234)) return;

                IntPtr stopBuf = block + MaxQueryAllTracesSessions * itemStride;
                int limit = (int)Math.Min(count, (uint)MaxQueryAllTracesSessions);
                for (int i = 0; i < limit; i++)
                {
                    var props = (EVENT_TRACE_PROPERTIES*)ptrs[i];
                    uint nameOff = props->LoggerNameOffset;
                    if (nameOff < (uint)structSize || nameOff >= (uint)(itemStride - sizeof(char)))
                        continue;

                    int maxNameChars = (itemStride - (int)nameOff) / sizeof(char);
                    char* nameStart = (char*)((byte*)props + nameOff);
                    int len = 0;
                    while (len < maxNameChars && nameStart[len] != '\0') len++;
                    if (len <= TraceSessionPrefix.Length) continue;

                    string loggerName = new(nameStart, 0, len);
                    if (!loggerName.StartsWith(TraceSessionPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    ReadOnlySpan<char> remainder = loggerName.AsSpan(TraceSessionPrefix.Length);
                    int dot = remainder.IndexOf('.');
                    ReadOnlySpan<char> pidPart = dot >= 0 ? remainder[..dot] : remainder;
                    if (!int.TryParse(pidPart, NumberStyles.None, CultureInfo.InvariantCulture, out int ownerPid))
                        continue;

                    if (!IsOrphanTraceOwner(ownerPid))
                        continue;

                    Unsafe.InitBlockUnaligned((void*)stopBuf, 0, (uint)itemStride);
                    var stopProps = (EVENT_TRACE_PROPERTIES*)stopBuf;
                    stopProps->Wnode.BufferSize = (uint)itemStride;
                    stopProps->LoggerNameOffset = (uint)structSize;
                    stopProps->LogFileNameOffset = (uint)(structSize + maxChars * sizeof(char));
                    _ = Native.ControlTraceW(0, loggerName, stopBuf, EventTraceControlStop);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(block);
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("EtwOrphanCleanupFailed", error: ex);
        }
    }

    internal static bool IsOrphanTraceOwner(int pid)
    {
        if (pid <= 0) return true;
        if (pid == Environment.ProcessId) return false;

        Process? proc;
        try
        {
            proc = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch
        {
            return false;
        }

        using (proc)
        {
            try
            {
                if (proc.HasExited) return true;
            }
            catch (Win32Exception)
            {
                // Access denied across elevation/session boundary: treat as alive to avoid killing active sessions.
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            catch
            {
                return false;
            }

            try
            {
                string processName = proc.ProcessName;
                if (!string.IsNullOrEmpty(processName) &&
                    !processName.StartsWith("ExHyperV", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }
    }

    internal static IReadOnlyList<LogicalProcessorTopologyItem> ReadProcessorTopology()
    {
        var groupBytes = QueryLogicalProcessorBuffer(RelationGroup);
        if (groupBytes is not { Length: >= 32 }) return FallbackTopology();

        ushort activeGroups = BinaryPrimitives.ReadUInt16LittleEndian(groupBytes.AsSpan(10));
        ushort maxGroups = BinaryPrimitives.ReadUInt16LittleEndian(groupBytes.AsSpan(8));
        if (activeGroups == 0 || maxGroups < activeGroups || groupBytes.Length < 32 + activeGroups * 48)
            return FallbackTopology();

        var coreTypes = ReadCoreTypesByGroupBit();
        var packageIndices = ReadPackageIndicesByGroupBit();
        var numaNodes = ReadNumaNodesByGroupBit();
        var items = new List<LogicalProcessorTopologyItem>();
        int globalIndex = 0;

        for (int g = 0; g < activeGroups; g++)
        {
            int infoOffset = 32 + g * 48;
            ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(groupBytes.AsSpan(infoOffset + 40));
            for (int bit = 0; bit < 64; bit++)
            {
                if ((mask & (1UL << bit)) == 0) continue;
                var type = coreTypes.TryGetValue((g, bit), out var parsedType) ? parsedType : CpuCoreType.Unknown;
                int socketIndex = packageIndices.TryGetValue((g, bit), out int pkg) ? pkg : 0;
                int numaNode = numaNodes.TryGetValue((g, bit), out int node) ? node : 0;
                items.Add(new LogicalProcessorTopologyItem(globalIndex, g, bit, type, socketIndex, numaNode));
                globalIndex++;
            }
        }

        return items.Count > 0 ? items : FallbackTopology();
    }

    private static IReadOnlyList<LogicalProcessorTopologyItem> FallbackTopology()
    {
        int count = Math.Max(1, Environment.ProcessorCount);
        var items = new LogicalProcessorTopologyItem[count];
        for (int i = 0; i < count; i++)
            items[i] = new LogicalProcessorTopologyItem(i, i / 64, i % 64, CpuCoreType.Unknown, 0, 0);
        return items;
    }

    internal static Dictionary<(int Group, int Bit), int> ReadPackageIndicesByGroupBit()
    {
        var map = new Dictionary<(int Group, int Bit), int>();
        var bytes = QueryLogicalProcessorBuffer(RelationProcessorPackage);
        if (bytes is not { Length: >= 32 }) return map;

        int offset = 0;
        int socketIndex = 0;
        while (offset + 32 <= bytes.Length)
        {
            uint rel = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4));
            if (size < 32 || offset + size > bytes.Length) break;
            if (rel == RelationProcessorPackage)
            {
                int groupCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 30));
                for (int g = 0; g < groupCount; g++)
                {
                    int entryOffset = offset + 32 + g * 16;
                    if (entryOffset + 16 > offset + size) break;
                    ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(entryOffset));
                    int group = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(entryOffset + 8));
                    for (int bit = 0; bit < 64; bit++)
                    {
                        if ((mask & (1UL << bit)) != 0)
                            map[(group, bit)] = socketIndex;
                    }
                }
                socketIndex++;
            }
            offset += size;
        }
        return map;
    }

    internal static Dictionary<(int Group, int Bit), int> ReadNumaNodesByGroupBit()
    {
        var map = new Dictionary<(int Group, int Bit), int>();
        bool isEx = true;
        var bytes = QueryLogicalProcessorBuffer(RelationNumaNodeEx);
        if (bytes is not { Length: >= 48 })
        {
            isEx = false;
            bytes = QueryLogicalProcessorBuffer(RelationNumaNode);
        }
        if (bytes is not { Length: >= 48 }) return map;

        int offset = 0;
        while (offset + 48 <= bytes.Length)
        {
            uint rel = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4));
            if (size < 48 || offset + size > bytes.Length) break;
            if (rel == RelationNumaNode || rel == RelationNumaNodeEx)
            {
                uint rawNode = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 8));
                int nodeNumber = rawNode <= int.MaxValue ? (int)rawNode : 0;
                int groupCount = isEx ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 30)) : 1;
                if (groupCount <= 0) groupCount = 1;
                for (int g = 0; g < groupCount; g++)
                {
                    int entryOffset = offset + 32 + g * 16;
                    if (entryOffset + 16 > offset + size) break;
                    ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(entryOffset));
                    int group = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(entryOffset + 8));
                    for (int bit = 0; bit < 64; bit++)
                    {
                        if ((mask & (1UL << bit)) != 0)
                            map[(group, bit)] = nodeNumber;
                    }
                }
            }
            offset += size;
        }
        return map;
    }

    internal static Dictionary<(int Group, int Bit), CpuCoreType> ReadCoreTypesByGroupBit()
    {
        var map = new Dictionary<(int Group, int Bit), CpuCoreType>();
        var coreBytes = QueryLogicalProcessorBuffer(RelationProcessorCore);
        if (coreBytes is not { Length: >= 32 }) return map;

        var raw = new List<(int Group, int Bit, byte EfficiencyClass)>();
        byte minClass = byte.MaxValue;
        byte maxClass = byte.MinValue;
        int offset = 0;

        while (offset + 32 <= coreBytes.Length)
        {
            uint rel = BinaryPrimitives.ReadUInt32LittleEndian(coreBytes.AsSpan(offset));
            int size = BinaryPrimitives.ReadInt32LittleEndian(coreBytes.AsSpan(offset + 4));
            if (size < 32 || offset + size > coreBytes.Length) break;
            if (rel == RelationProcessorCore)
            {
                byte efficiency = coreBytes[offset + 9];
                if (efficiency > maxClass) maxClass = efficiency;
                if (efficiency < minClass) minClass = efficiency;
                int groupCount = BinaryPrimitives.ReadUInt16LittleEndian(coreBytes.AsSpan(offset + 30));
                for (int g = 0; g < groupCount; g++)
                {
                    int entryOffset = offset + 32 + g * 16;
                    if (entryOffset + 16 > offset + size) break;
                    ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(coreBytes.AsSpan(entryOffset));
                    int group = BinaryPrimitives.ReadUInt16LittleEndian(coreBytes.AsSpan(entryOffset + 8));
                    for (int bit = 0; bit < 64; bit++)
                    {
                        if ((mask & (1UL << bit)) != 0)
                            raw.Add((group, bit, efficiency));
                    }
                }
            }
            offset += size;
        }

        if (maxClass <= minClass) return map;
        foreach (var entry in raw)
            map[(entry.Group, entry.Bit)] = entry.EfficiencyClass == maxClass ? CpuCoreType.Performance : CpuCoreType.Efficient;
        return map;
    }

    internal static IReadOnlyList<(int Threads, byte EfficiencyClass)> ReadPhysicalCores()
    {
        var cores = new List<(int Threads, byte EfficiencyClass)>();
        var coreBytes = QueryLogicalProcessorBuffer(RelationProcessorCore);
        if (coreBytes is not { Length: >= 32 }) return cores;

        int offset = 0;
        while (offset + 32 <= coreBytes.Length)
        {
            uint rel = BinaryPrimitives.ReadUInt32LittleEndian(coreBytes.AsSpan(offset));
            int size = BinaryPrimitives.ReadInt32LittleEndian(coreBytes.AsSpan(offset + 4));
            if (size < 32 || offset + size > coreBytes.Length) break;
            if (rel == RelationProcessorCore)
            {
                byte efficiency = coreBytes[offset + 9];
                int groupCount = BinaryPrimitives.ReadUInt16LittleEndian(coreBytes.AsSpan(offset + 30));
                int threads = 0;
                for (int g = 0; g < groupCount; g++)
                {
                    int entryOffset = offset + 32 + g * 16;
                    if (entryOffset + 16 > offset + size) break;
                    ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(coreBytes.AsSpan(entryOffset));
                    threads += System.Numerics.BitOperations.PopCount(mask);
                }
                if (threads > 0) cores.Add((threads, efficiency));
            }
            offset += size;
        }
        return cores;
    }

    private static byte[]? QueryLogicalProcessorBuffer(uint relationship)
    {
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint size = 0;
                bool ok = Native.GetLogicalProcessorInformationEx(relationship, IntPtr.Zero, ref size);
                int err = Marshal.GetLastWin32Error();
                if (!ok && err != InsufficientBuffer) return null;
                if (size is < 32 or > 16 * 1024 * 1024) return null;
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (!Native.GetLogicalProcessorInformationEx(relationship, buffer, ref size))
                    {
                        if (Marshal.GetLastWin32Error() == InsufficientBuffer) continue;
                        return null;
                    }
                    byte[] copy = new byte[size];
                    Marshal.Copy(buffer, copy, 0, (int)size);
                    return copy;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        catch (Exception diagnosticError) { CoreDiagnostics.Report("EtwPropertyReadFailed", error: diagnosticError); }
        return null;
    }

    internal static ProcessThreadSnapshot SnapshotProcessesAndThreads()
    {
        var processes = new Dictionary<int, ProcessSnapshotItem>();
        var threads = new Dictionary<int, int>();

        IntPtr snap = Native.CreateToolhelp32Snapshot(Th32csSnapProcess | Th32csSnapThread, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return new ProcessThreadSnapshot(processes, threads);

        try
        {
            var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Native.Process32FirstW(snap, ref pe))
            {
                do
                {
                    int pid = checked((int)pe.th32ProcessID);
                    int ppid = checked((int)pe.th32ParentProcessID);
                    processes[pid] = new ProcessSnapshotItem(pid, ppid, new string(NativeText.UntilNull(new ReadOnlySpan<char>(pe.szExeFile, 260))));
                }
                while (Native.Process32NextW(snap, ref pe));
            }

            var te = new THREADENTRY32 { dwSize = (uint)Marshal.SizeOf<THREADENTRY32>() };
            if (Native.Thread32First(snap, ref te))
            {
                do
                {
                    threads[checked((int)te.th32ThreadID)] = checked((int)te.th32OwnerProcessID);
                }
                while (Native.Thread32Next(snap, ref te));
            }
        }
        finally
        {
            Native.CloseHandle(snap);
        }

        return new ProcessThreadSnapshot(processes, threads);
    }

    internal static bool TryParseVirtualMachineSid(ReadOnlySpan<byte> sidBytes, out Guid vmId)
    {
        // NT VIRTUAL MACHINE\<VmGuid> uses S-1-5-83-1-<d0>-<d1>-<d2>-<d3> (Revision=1, SubAuthorityCount=6,
        // NT Authority=5, SubAuth[0]=83, SubAuth[1]=1), where SubAuth[2..5] store the 16-byte Windows GUID directly.
        if (sidBytes.Length >= 32
            && sidBytes[0] == 1
            && sidBytes[1] == 6
            && sidBytes[2] == 0 && sidBytes[3] == 0 && sidBytes[4] == 0
            && sidBytes[5] == 0 && sidBytes[6] == 0 && sidBytes[7] == 5
            && BinaryPrimitives.ReadUInt32LittleEndian(sidBytes.Slice(8, 4)) == 83
            && BinaryPrimitives.ReadUInt32LittleEndian(sidBytes.Slice(12, 4)) == 1)
        {
            var parsed = new Guid(sidBytes.Slice(16, 16));
            if (parsed != Guid.Empty)
            {
                vmId = parsed;
                return true;
            }
        }

        vmId = Guid.Empty;
        return false;
    }

    internal static bool TryParseProcessEvent(
        byte version,
        ushort headerFlags,
        ReadOnlySpan<byte> userData,
        out ProcessSnapshotItem process)
    {
        process = default!;
        if (version is < 1 or > 4)
            return false;

        int ptrSize = (headerFlags & EventHeaderFlag64BitHeader) != 0
            ? 8
            : (headerFlags & EventHeaderFlag32BitHeader) != 0
                ? 4
                : IntPtr.Size;

        // Process_TypeGroup1:
        // V1: PageDirectoryBase(ptr), ProcessId(4), ParentId(4), SessionId(4), UserSID, ImageFileName
        // V2: UniqueProcessKey(ptr),  ProcessId(4), ParentId(4), SessionId(4), ExitStatus(4), UserSID, ImageFileName
        // V3: + DirectoryTableBase(ptr)
        // V4: + Flags(4)
        int off = ptrSize;
        int fixedAfterIds = version switch
        {
            1 => 4,
            2 => 8,
            3 => 8 + ptrSize,
            4 => 12 + ptrSize,
            _ => -1
        };
        if (fixedAfterIds < 0 || off + 8 + fixedAfterIds > userData.Length)
            return false;

        uint rawPid = BinaryPrimitives.ReadUInt32LittleEndian(userData.Slice(off, 4));
        uint rawPpid = BinaryPrimitives.ReadUInt32LittleEndian(userData.Slice(off + 4, 4));
        if (rawPid > int.MaxValue)
            return false;

        int pid = (int)rawPid;
        int ppid = rawPpid <= int.MaxValue ? (int)rawPpid : 0;
        off += 8 + fixedAfterIds;

        Guid? vmOwnerId = null;
        if (off + 4 > userData.Length)
            return false;

        uint sidMarker = BinaryPrimitives.ReadUInt32LittleEndian(userData.Slice(off, 4));
        if (sidMarker == 0)
        {
            off += 4;
        }
        else
        {
            // Non-null UserSID in kernel ETW is serialized as TOKEN_USER (2 * ptrSize) immediately followed by SID.
            off += ptrSize * 2;
            if (off + 8 > userData.Length)
                return false;
            byte revision = userData[off];
            byte subAuthCount = userData[off + 1];
            int sidLen = 8 + subAuthCount * 4;
            if (revision != 1 || subAuthCount > 15 || off + sidLen > userData.Length)
                return false;
            if (TryParseVirtualMachineSid(userData.Slice(off, sidLen), out var parsedVmId))
                vmOwnerId = parsedVmId;
            off += sidLen;
        }

        if (off >= userData.Length)
            return false;

        int nulIndex = userData[off..].IndexOf((byte)0);
        if (nulIndex <= 0)
            return false;

        string imageName = Encoding.Latin1.GetString(userData.Slice(off, nulIndex)).Trim();
        if (string.IsNullOrEmpty(imageName))
            return false;

        process = new ProcessSnapshotItem(pid, ppid, imageName, vmOwnerId);
        return true;
    }

    internal static Guid? TryReadVirtualMachineTokenOwner(int processId)
    {
        if (processId <= 4) return null;
        try
        {
            using var process = Native.OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (process.IsInvalid) return null;
            if (!Native.OpenProcessToken(process, TokenQuery, out var token))
            {
                token?.Dispose();
                return null;
            }
            using (token)
            {
                Native.GetTokenInformation(token, 1, IntPtr.Zero, 0, out uint length);
                if (Marshal.GetLastWin32Error() != InsufficientBuffer || length < (uint)IntPtr.Size + 8 || length > 1048576)
                    return null;
                IntPtr buf = Marshal.AllocHGlobal((int)length);
                try
                {
                    if (!Native.GetTokenInformation(token, 1, buf, length, out _)) return null;
                    IntPtr sidPtr = Marshal.ReadIntPtr(buf);
                    if (sidPtr == IntPtr.Zero) return null;
                    var sid = new SecurityIdentifier(sidPtr);
                    if (sid.BinaryLength >= 32)
                    {
                        byte[] sidBytes = new byte[sid.BinaryLength];
                        sid.GetBinaryForm(sidBytes, 0);
                        if (TryParseVirtualMachineSid(sidBytes, out var directVmId))
                            return directVmId;
                    }
                    if (!sid.Value.StartsWith("S-1-5-83-", StringComparison.Ordinal)) return null;
                    var account = sid.Translate(typeof(NTAccount)).Value;
                    int slash = account.IndexOf('\\');
                    string name = slash >= 0 ? account[(slash + 1)..] : account;
                    return Guid.TryParse(name, out var vmId) ? vmId : null;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("CpuProcessOwnerProbeFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }

    internal static bool TryStartKernelThreadTrace(
        int processorCount,
        out IKernelThreadTrace? trace,
        out int win32ErrorCode,
        out string? errorMessage)
    {
        try
        {
            var created = RealTimeKernelThreadTrace.Start(processorCount);
            trace = created;
            win32ErrorCode = 0;
            errorMessage = null;
            return true;
        }
        catch (Win32Exception ex)
        {
            trace = null;
            win32ErrorCode = ex.NativeErrorCode;
            errorMessage = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            trace = null;
            win32ErrorCode = ex.HResult;
            errorMessage = ex.Message;
            return false;
        }
    }

    internal static long QueryQpc()
    {
        Native.QueryPerformanceCounter(out long qpc);
        return qpc;
    }

    internal static long QueryQpcFrequency()
    {
        Native.QueryPerformanceFrequency(out long freq);
        return Math.Max(1L, freq);
    }

    internal sealed class RealTimeKernelThreadTrace : IKernelThreadTrace
    {
        internal delegate uint StartSession(out ulong session, string name, IntPtr properties);
        internal delegate uint StopSession(ulong session, string name, IntPtr properties);

        private readonly string _sessionName;
        private readonly int _lpCount;
        private readonly long _qpcFrequency;
        private readonly object _syncRoot = new();
        private readonly object _controlLock = new();
        private readonly StartSession _startSession;
        private readonly StopSession _stopSession;

        private ulong _sessionHandle;
        private ulong _traceHandle = InvalidTraceHandle;
        private IntPtr _propertiesPtr;
        private int _propertiesSize;
        private IntPtr _loggerNamePtr;
        private Native.EventRecordCallback _eventCallback;
        private Native.BufferCallback _bufferCallback;
        private Thread? _consumerThread;

        private readonly uint[] _currentTid;
        private readonly long[] _lastSwitchQpc;
        private readonly bool[] _lpInitialized;
        private long _windowStartQpc;

        private readonly long[] _idleTicks;
        private Dictionary<(int Lp, uint Pid), long> _pidTicks = new();
        private Dictionary<(int Lp, uint Tid), long> _unresolvedTidTicks = new();
        private readonly Dictionary<uint, uint> _tidToPid = new(8192);
        private readonly HashSet<uint> _idleTids = new() { 0 };
        private HashSet<uint> _endedTidsCurrent = [];
        private HashSet<uint> _endedTidsPrevious = [];
        private readonly Dictionary<int, ProcessSnapshotItem> _processes = new(512);
        private HashSet<int> _endedPidsCurrent = [];
        private HashSet<int> _endedPidsPrevious = [];

        private int _processTopologyDirty = 1;
        private int _buffersProcessed;
        private int _disposed;
        private volatile string? _consumerFailure;
        private uint _previousEventsLost, _previousBuffersLost;

        public event Action? VmProcessTopologyChanged;

        internal RealTimeKernelThreadTrace(string sessionName, int lpCount, long qpcFrequency,
            StartSession startSession, StopSession stopSession)
        {
            _sessionName = sessionName;
            _lpCount = Math.Max(1, lpCount);
            _qpcFrequency = Math.Max(1L, qpcFrequency);
            _startSession = startSession;
            _stopSession = stopSession;
            _currentTid = new uint[_lpCount];
            _lastSwitchQpc = new long[_lpCount];
            _lpInitialized = new bool[_lpCount];
            _idleTicks = new long[_lpCount];
            _eventCallback = OnEventRecord;
            _bufferCallback = OnBuffer;
        }

        public bool ProcessTopologyDirty => Volatile.Read(ref _processTopologyDirty) != 0;

        internal bool IsStopping => Volatile.Read(ref _disposed) != 0;

        public void ClearProcessTopologyDirty() => Interlocked.Exchange(ref _processTopologyDirty, 0);

        public void SeedProcesses(IReadOnlyDictionary<int, ProcessSnapshotItem> processes)
        {
            if (processes == null || processes.Count == 0) return;
            lock (_syncRoot)
            {
                foreach (var kv in processes)
                {
                    if (kv.Key <= 0 || string.IsNullOrWhiteSpace(kv.Value.ImageName)) continue;
                    if (!_processes.TryGetValue(kv.Key, out var existing))
                    {
                        _processes[kv.Key] = kv.Value;
                    }
                    else if (string.IsNullOrWhiteSpace(existing.ImageName)
                        || (existing.VmOwnerId is null && kv.Value.VmOwnerId is not null))
                    {
                        _processes[kv.Key] = kv.Value with { VmOwnerId = kv.Value.VmOwnerId ?? existing.VmOwnerId };
                    }
                }
            }
        }

        public void SeedThreads(IReadOnlyDictionary<int, int> threadToPid)
        {
            if (threadToPid == null || threadToPid.Count == 0) return;
            lock (_syncRoot)
            {
                foreach (var kv in threadToPid)
                {
                    if (kv.Key <= 0 || kv.Value < 0) continue;
                    uint tid = checked((uint)kv.Key);
                    uint pid = checked((uint)kv.Value);
                    if (_tidToPid.TryAdd(tid, pid))
                    {
                        if (pid == 0) _idleTids.Add(tid);
                        FlushUnresolvedTidLocked(tid, pid);
                    }
                }
            }
        }

        public static RealTimeKernelThreadTrace Start(int processorCount)
        {
            int lpCount = Math.Max(1, processorCount);
            string sessionName = $"ExHyperV.CpuTrace.{Environment.ProcessId}.{Guid.NewGuid():N}";
            EnsureProcessExitHookRegistered();
            CleanupOrphanedTraceSessions();
            var instance = new RealTimeKernelThreadTrace(sessionName, lpCount, QueryQpcFrequency(), Native.StartTraceW,
                (session, name, properties) => Native.ControlTraceW(session, name, properties, EventTraceControlStop));
            try
            {
                instance.Initialize();
                return instance;
            }
            catch
            {
                instance.Dispose();
                throw;
            }
        }

        internal void Initialize()
        {
            lock (_controlLock)
            {
                ObjectDisposedException.ThrowIf(IsStopping, this);
                ActiveTraces[this] = 0;
                InitializeUnderControlLock();
            }
        }

        private void InitializeUnderControlLock()
        {
            int structSize = sizeof(EVENT_TRACE_PROPERTIES);
            int nameBytes = (_sessionName.Length + 2) * sizeof(char);
            _propertiesSize = structSize + nameBytes;
            _propertiesPtr = Marshal.AllocHGlobal(_propertiesSize);
            Unsafe.InitBlockUnaligned((void*)_propertiesPtr, 0, (uint)_propertiesSize);

            var props = (EVENT_TRACE_PROPERTIES*)_propertiesPtr;
            props->Wnode.BufferSize = (uint)_propertiesSize;
            props->Wnode.Flags = WnodeFlagTracedGuid;
            props->Wnode.ClientContext = 1; // QueryPerformanceCounter
            props->BufferSize = 64;
            props->MinimumBuffers = (uint)Math.Clamp(_lpCount * 2, 8, 256);
            props->MaximumBuffers = (uint)Math.Clamp(_lpCount * 8, 32, 1024);
            props->LogFileMode = EventTraceRealTimeMode | EventTraceSystemLoggerMode;
            props->FlushTimer = 1;
            props->EnableFlags = EventTraceFlagProcess | EventTraceFlagThread | EventTraceFlagCSwitch;
            props->LoggerNameOffset = (uint)structSize;
            fixed (char* namePtr = _sessionName)
            {
                Buffer.MemoryCopy(namePtr, (byte*)_propertiesPtr + structSize, nameBytes, _sessionName.Length * sizeof(char));
            }

            ObjectDisposedException.ThrowIf(IsStopping, this);
            uint rc = _startSession(out ulong session, _sessionName, _propertiesPtr);
            if (rc != 0)
                throw new Win32Exception(checked((int)rc));
            _sessionHandle = session;
            ObjectDisposedException.ThrowIf(IsStopping, this);

            _loggerNamePtr = Marshal.StringToHGlobalUni(_sessionName);
            EVENT_TRACE_LOGFILEW logfile = default;
            logfile.LoggerName = _loggerNamePtr;
            logfile.ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord | ProcessTraceModeRawTimestamp;
            logfile.BufferCallback = Marshal.GetFunctionPointerForDelegate(_bufferCallback);
            logfile.EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_eventCallback);

            ObjectDisposedException.ThrowIf(IsStopping, this);
            _traceHandle = Native.OpenTraceW(ref logfile);
            if (_traceHandle == InvalidTraceHandle)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            long startQpc = QueryQpc();
            lock (_syncRoot)
            {
                _windowStartQpc = startQpc;
                for (int i = 0; i < _lpCount; i++) _lastSwitchQpc[i] = startQpc;
            }

            ObjectDisposedException.ThrowIf(IsStopping, this);
            _consumerThread = new Thread(RunProcessTrace)
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "ExHyperV-ETW-CpuTrace"
            };
            _consumerThread.Start();
        }

        private void RunProcessTrace()
        {
            try
            {
                ulong handle = _traceHandle;
                if (handle == InvalidTraceHandle) return;
                uint result = Native.ProcessTrace(&handle, 1, IntPtr.Zero, IntPtr.Zero);
                if (!IsStopping) _consumerFailure = $"ProcessTrace exited ({result}).";
            }
            catch (Exception ex)
            {
                _consumerFailure = ex.Message;
            }
        }

        private uint OnBuffer(EVENT_TRACE_LOGFILEW* logfile) => IsStopping ? 0u : 1u;

        private void OnEventRecord(EVENT_RECORD* record)
        {
            if (IsStopping || record == null) return;
            Interlocked.Increment(ref _buffersProcessed);

            ref readonly EVENT_HEADER header = ref record->EventHeader;
            if (header.ProviderId == ThreadProviderGuid)
            {
                byte opcode = header.EventDescriptor.Opcode;
                if (opcode == 36 && record->UserDataLength >= 8 && record->UserData != IntPtr.Zero)
                {
                    uint* payload = (uint*)record->UserData;
                    uint newTid = payload[0];
                    uint oldTid = payload[1];
                    int lp = (header.Flags & EventHeaderFlagProcessorIndex) != 0
                        ? record->BufferContext.ProcessorIndex
                        : record->BufferContext.ProcessorNumber;
                    RecordContextSwitch(lp, header.TimeStamp, oldTid, newTid);
                }
                else if (opcode is 1 or 3 && record->UserDataLength >= 8 && record->UserData != IntPtr.Zero)
                {
                    uint* payload = (uint*)record->UserData;
                    uint pid = payload[0];
                    uint tid = payload[1];
                    RecordThreadStart(tid, pid);
                }
                else if (opcode == 2 && record->UserDataLength >= 8 && record->UserData != IntPtr.Zero)
                {
                    uint* payload = (uint*)record->UserData;
                    uint pid = payload[0];
                    uint tid = payload[1];
                    RecordThreadEnd(tid, pid);
                }
                else if (opcode == 4 && record->UserDataLength >= 8 && record->UserData != IntPtr.Zero)
                {
                    uint* payload = (uint*)record->UserData;
                    uint pid = payload[0];
                    uint tid = payload[1];
                    RecordThreadStart(tid, pid);
                }
            }
            else if (header.ProviderId == ProcessProviderGuid && header.EventDescriptor.Opcode is 1 or 2 or 3 or 4)
            {
                Interlocked.Exchange(ref _processTopologyDirty, 1);
                if (record->UserData != IntPtr.Zero && record->UserDataLength > 0)
                {
                    var span = new ReadOnlySpan<byte>((void*)record->UserData, record->UserDataLength);
                    if (TryParseProcessEvent(header.EventDescriptor.Version, header.Flags, span, out var parsed))
                    {
                        RecordProcessEvent(header.EventDescriptor.Opcode, parsed);
                    }
                }
            }
        }

        internal void RecordProcessEvent(byte opcode, ProcessSnapshotItem process)
        {
            if (process.ProcessId <= 0) return;

            bool notifyVm = false;
            lock (_syncRoot)
            {
                if (opcode is 1 or 3)
                {
                    _processes[process.ProcessId] = process;
                    _endedPidsCurrent.Remove(process.ProcessId);
                    _endedPidsPrevious.Remove(process.ProcessId);
                    notifyVm = opcode == 1 && (process.VmOwnerId is not null || HostCpuThreadAggregator.IsVmHostProcessImage(process.ImageName));
                }
                else if (opcode == 2)
                {
                    if (!_processes.TryGetValue(process.ProcessId, out var existing))
                    {
                        _processes[process.ProcessId] = process;
                    }
                    else if (existing.VmOwnerId is null && process.VmOwnerId is not null)
                    {
                        _processes[process.ProcessId] = existing with { VmOwnerId = process.VmOwnerId };
                    }
                    _endedPidsCurrent.Add(process.ProcessId);
                    notifyVm = process.VmOwnerId is not null || HostCpuThreadAggregator.IsVmHostProcessImage(process.ImageName);
                }
                else if (opcode == 4)
                {
                    if (!_processes.ContainsKey(process.ProcessId))
                        _processes[process.ProcessId] = process;
                }
            }

            if (notifyVm)
            {
                try { VmProcessTopologyChanged?.Invoke(); }
                catch (Exception ex) { CoreDiagnostics.Report("VmTopologyNotifyFailed", TraceEventType.Verbose, error: ex); }
            }
        }

        internal void RecordThreadStart(uint tid, uint pid)
        {
            if (tid == 0) return;
            lock (_syncRoot)
            {
                _tidToPid[tid] = pid;
                if (pid == 0) _idleTids.Add(tid);
                else _idleTids.Remove(tid);
                _endedTidsCurrent.Remove(tid);
                _endedTidsPrevious.Remove(tid);
                FlushUnresolvedTidLocked(tid, pid);
            }
        }

        internal void RecordThreadEnd(uint tid, uint? eventPid = null)
        {
            if (tid == 0) return;
            lock (_syncRoot)
            {
                uint pid;
                bool hasPid = false;
                if (eventPid is uint ep && ep != uint.MaxValue)
                {
                    pid = ep;
                    hasPid = true;
                    _tidToPid[tid] = pid;
                    if (pid == 0) _idleTids.Add(tid);
                    else _idleTids.Remove(tid);
                }
                else if (_tidToPid.TryGetValue(tid, out uint existingPid))
                {
                    pid = existingPid;
                    hasPid = true;
                }
                else
                {
                    pid = 0;
                }

                if (hasPid)
                {
                    FlushUnresolvedTidLocked(tid, pid);
                    // Defer removal until after HarvestWindow() drains any trailing CSwitch events for this TID.
                    _endedTidsCurrent.Add(tid);
                }
            }
        }

        private void FlushUnresolvedTidLocked(uint tid, uint pid)
        {
            if (_unresolvedTidTicks.Count == 0) return;
            for (int lp = 0; lp < _lpCount; lp++)
            {
                var key = (lp, tid);
                if (_unresolvedTidTicks.Remove(key, out long dt) && dt > 0)
                {
                    if (pid == 0) _idleTicks[lp] += dt;
                    else
                    {
                        var pidKey = (lp, pid);
                        _pidTicks[pidKey] = _pidTicks.TryGetValue(pidKey, out long cur) ? cur + dt : dt;
                    }
                }
            }
        }

        internal void RecordContextSwitch(int lp, long qpc, uint oldTid, uint newTid)
        {
            if ((uint)lp >= (uint)_lpCount) return;
            lock (_syncRoot)
            {
                long start = Math.Max(_lastSwitchQpc[lp], _windowStartQpc);
                if (qpc > start)
                {
                    long dt = qpc - start;
                    uint switchedOut = _lpInitialized[lp] ? _currentTid[lp] : oldTid;
                    AccumulateSliceLocked(lp, switchedOut, dt);
                    _lastSwitchQpc[lp] = qpc;
                }
                else if (!_lpInitialized[lp])
                {
                    _lastSwitchQpc[lp] = Math.Max(start, qpc);
                }

                _currentTid[lp] = newTid;
                _lpInitialized[lp] = true;
            }
        }

        private void AccumulateSliceLocked(int lp, uint tid, long dt)
        {
            if (dt <= 0) return;
            if (tid == 0 || _idleTids.Contains(tid))
            {
                _idleTicks[lp] += dt;
                return;
            }
            if (_tidToPid.TryGetValue(tid, out uint pid))
            {
                if (pid == 0) _idleTicks[lp] += dt;
                else
                {
                    var key = (lp, pid);
                    _pidTicks[key] = _pidTicks.TryGetValue(key, out long cur) ? cur + dt : dt;
                }
                return;
            }
            var tKey = (lp, tid);
            _unresolvedTidTicks[tKey] = _unresolvedTidTicks.TryGetValue(tKey, out long uCur) ? uCur + dt : dt;
        }

        public EtwHarvestWindow HarvestWindow()
        {
            if (_consumerFailure is { } failure) throw new IOException(failure);
            int beforeFlush = Volatile.Read(ref _buffersProcessed);
            uint eventsLost = 0;
            uint rtBuffersLost = 0;

            lock (_controlLock)
            {
                if (_sessionHandle != 0 && _propertiesPtr != IntPtr.Zero)
                {
                    uint flushRc = Native.ControlTraceW(_sessionHandle, null, _propertiesPtr, EventTraceControlFlush);
                    if (flushRc != 0) throw new Win32Exception((int)flushRc);
                    var props = (EVENT_TRACE_PROPERTIES*)_propertiesPtr;
                    eventsLost = unchecked(props->EventsLost - _previousEventsLost);
                    rtBuffersLost = unchecked(props->RealTimeBuffersLost - _previousBuffersLost);
                    _previousEventsLost = props->EventsLost;
                    _previousBuffersLost = props->RealTimeBuffersLost;
                }
            }

            // Wait briefly for the ProcessTrace consumer thread to drain flushed kernel buffers.
            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(2);
                int current = Volatile.Read(ref _buffersProcessed);
                if (current == beforeFlush && i > 0) break;
                beforeFlush = current;
            }

            return HarvestWindowAt(QueryQpc(), eventsLost, rtBuffersLost);
        }

        internal void SetWindowStartQpc(long startQpc)
        {
            lock (_syncRoot)
            {
                _windowStartQpc = startQpc;
                for (int i = 0; i < _lpCount; i++) _lastSwitchQpc[i] = startQpc;
            }
        }

        internal EtwHarvestWindow HarvestWindowAt(long harvestQpc, uint eventsLost = 0, uint rtBuffersLost = 0)
        {
            lock (_syncRoot)
            {
                long startQpc = _windowStartQpc;
                long endQpc = Math.Max(startQpc, harvestQpc);

                for (int lp = 0; lp < _lpCount; lp++)
                {
                    long lastQpc = Math.Max(_lastSwitchQpc[lp], startQpc);
                    if (_lpInitialized[lp] && endQpc > lastQpc)
                    {
                        AccumulateSliceLocked(lp, _currentTid[lp], endQpc - lastQpc);
                    }
                    _lastSwitchQpc[lp] = endQpc;
                }

                var idleCopy = new Dictionary<int, long>(_lpCount);
                for (int lp = 0; lp < _lpCount; lp++)
                {
                    if (_idleTicks[lp] > 0) idleCopy[lp] = _idleTicks[lp];
                    _idleTicks[lp] = 0;
                }

                var pidCopy = _pidTicks;
                _pidTicks = new Dictionary<(int Lp, uint Pid), long>(pidCopy.Count);

                var unresolvedCopy = _unresolvedTidTicks;
                _unresolvedTidTicks = new Dictionary<(int Lp, uint Tid), long>(unresolvedCopy.Count);

                var tidMapCopy = new Dictionary<uint, uint>(_tidToPid);
                var processesCopy = new Dictionary<int, ProcessSnapshotItem>(_processes);

                // Two-generation retirement: keep ended TIDs/PIDs across the harvest boundary so
                // processes/threads that exited inside this window (or whose final CSwitch trails End)
                // still attribute accurately, then evict cleanly on the next harvest.
                foreach (uint deadTid in _endedTidsPrevious)
                {
                    if (!_endedTidsCurrent.Contains(deadTid))
                    {
                        _tidToPid.Remove(deadTid);
                        _idleTids.Remove(deadTid);
                    }
                }
                _endedTidsPrevious = _endedTidsCurrent;
                _endedTidsCurrent = [];

                foreach (int deadPid in _endedPidsPrevious)
                {
                    if (!_endedPidsCurrent.Contains(deadPid))
                    {
                        _processes.Remove(deadPid);
                    }
                }
                _endedPidsPrevious = _endedPidsCurrent;
                _endedPidsCurrent = [];

                _windowStartQpc = endQpc;

                return new EtwHarvestWindow(
                    startQpc,
                    endQpc,
                    _qpcFrequency,
                    eventsLost,
                    rtBuffersLost,
                    idleCopy,
                    pidCopy,
                    unresolvedCopy,
                    tidMapCopy,
                    processesCopy);
            }
        }

        ~RealTimeKernelThreadTrace()
        {
            DisposeCore(fromFinalizer: true);
        }

        public void Dispose()
        {
            DisposeCore(fromFinalizer: false);
            GC.SuppressFinalize(this);
        }

        private void DisposeCore(bool fromFinalizer)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            uint stopResult = 0, closeResult = 0;
            IntPtr propsPtrToFree;
            lock (_controlLock)
            {
                ulong session = Interlocked.Exchange(ref _sessionHandle, 0);
                propsPtrToFree = Interlocked.Exchange(ref _propertiesPtr, IntPtr.Zero);
                if (session != 0 && propsPtrToFree != IntPtr.Zero)
                {
                    try
                    {
                        stopResult = _stopSession(session, _sessionName, propsPtrToFree);
                    }
                    catch { }
                }
                ActiveTraces.TryRemove(this, out _);
            }

            ulong trace = Interlocked.Exchange(ref _traceHandle, InvalidTraceHandle);
            if (trace != InvalidTraceHandle)
            {
                try { closeResult = Native.CloseTrace(trace); }
                catch { }
            }

            bool consumerStopped = true;
            var consumer = _consumerThread;
            if (consumer is { IsAlive: true })
            {
                if (!fromFinalizer && Thread.CurrentThread != consumer)
                {
                    try { consumerStopped = consumer.Join(TimeSpan.FromSeconds(5)); }
                    catch { consumerStopped = false; }
                }
                else
                {
                    consumerStopped = false;
                }
            }

            if (propsPtrToFree != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(propsPtrToFree);
            }

            if (consumerStopped)
            {
                IntPtr loggerPtr = Interlocked.Exchange(ref _loggerNamePtr, IntPtr.Zero);
                if (loggerPtr != IntPtr.Zero) Marshal.FreeHGlobal(loggerPtr);
            }

            if (!fromFinalizer)
            {
                if (stopResult is not (0 or 4201))
                    CoreDiagnostics.Report("EtwTraceStopFailed", details: $"session={_sessionName} rc={stopResult}");
                if (closeResult is not (0 or 7007)) // ERROR_CTX_CLOSE_PENDING
                    CoreDiagnostics.Report("EtwTraceCloseFailed", details: $"session={_sessionName} rc={closeResult}");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WNODE_HEADER
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_HEADER
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TIME_ZONE_INFORMATION
    {
        public int Bias;
        public fixed char StandardName[32];
        public fixed ushort StandardDate[8];
        public int StandardBias;
        public fixed char DaylightName[32];
        public fixed ushort DaylightDate[8];
        public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public TIME_ZONE_INFORMATION TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_LOGFILEW
    {
        public IntPtr LogFileName;
        public IntPtr LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EVENT_TRACE CurrentEvent;
        public TRACE_LOGFILE_HEADER LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_DESCRIPTOR
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_HEADER
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EVENT_DESCRIPTOR EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 4)]
    internal struct ETW_BUFFER_CONTEXT
    {
        [FieldOffset(0)] public byte ProcessorNumber;
        [FieldOffset(1)] public byte Alignment;
        [FieldOffset(0)] public ushort ProcessorIndex;
        [FieldOffset(2)] public ushort LoggerId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;
        public ETW_BUFFER_CONTEXT BufferContext;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct THREADENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ThreadID;
        public uint th32OwnerProcessID;
        public int tpBasePri;
        public int tpDeltaPri;
        public uint dwFlags;
    }

    internal static partial class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate void EventRecordCallback(EVENT_RECORD* eventRecord);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate uint BufferCallback(EVENT_TRACE_LOGFILEW* logfile);

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint StartTraceW(out ulong sessionHandle, string instanceName, IntPtr properties);

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint ControlTraceW(ulong sessionHandle, string? instanceName, IntPtr properties, uint controlCode);

        [LibraryImport("advapi32.dll")]
        internal static partial uint QueryAllTracesW(IntPtr* propertyArray, uint propertyArrayCount, out uint loggerCount);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        internal static partial ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

        [LibraryImport("advapi32.dll")]
        internal static partial uint ProcessTrace(ulong* handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [LibraryImport("advapi32.dll")]
        internal static partial uint CloseTrace(ulong traceHandle);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetLogicalProcessorInformationEx(uint relationship, IntPtr buffer, ref uint length);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool QueryPerformanceCounter(out long performanceCount);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool QueryPerformanceFrequency(out long frequency);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool Thread32First(IntPtr snapshot, ref THREADENTRY32 entry);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool Thread32Next(IntPtr snapshot, ref THREADENTRY32 entry);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CloseHandle(IntPtr handle);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, IntPtr info, uint length, out uint returned);
    }
}
