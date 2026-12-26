using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using static ExHyperV.Services.HostCpuEtwNative;

namespace ExHyperV.Tools;

internal readonly record struct NativeCode(int Index, ulong Value);
internal readonly record struct KernelFact(long FileTime, Guid Provider, ushort Id, byte Opcode, byte Level,
    ushort Task, uint Pid, uint Tid, Guid? VmId, NativeCode[] Codes);

internal sealed class FlightRecorder : IDisposable
{
    internal static readonly Guid[] Providers =
    [
        new("6066f867-7ca1-4418-85fd-36e3f9c0600c"), // VMMS
        new("51ddfa29-d5c8-4803-be4b-2ecb715570fe"), // Worker
        new("5931d877-4860-4ee7-a95c-610a5f0d1407"), // VID
        new("177d1599-9764-4e3a-bf9a-c86887aaddce"), // VmbusVdev
        new("17103e3f-3c6e-4677-bb17-3b267eb5be57"), // Compute
        new("1a9443d4-b099-44d6-8eb1-829b9c2fe290"), // PCI
        new("802ec45a-1e99-4b83-9920-87c98277ba9d"), // DxgKrnl
        new("9c205a39-1250-487d-abd7-e831c6290539")  // Kernel-PnP
    ];
    private readonly KernelFact[] ring = new KernelFact[8192];
    private readonly int[] accepted = new int[Providers.Length];
    private long count, lost;
    private long window;
    private volatile bool stopped;
    private IDisposable? session;
    internal int? Error { get; set; }
    internal int EnabledMask { get; set; }

    internal FlightRecorder(Func<FlightRecorder, IDisposable> attach)
    {
        try { session = attach(this); }
        catch (Exception e) { Error = e is System.ComponentModel.Win32Exception w ? w.NativeErrorCode : e.HResult; }
    }

    // One native ProcessTrace consumer. Enforce level 1..3 (Critical/Error/Warning, excluding level 0 LogAlways perf events)
    // and isolate per-provider 128/s budgets before touching TDH provider metadata.
    internal bool Admit(Guid provider, byte level)
    {
        if (stopped || level is 0 or > 3) return false;
        int idx = Array.IndexOf(Providers, provider);
        if (idx < 0) return false;
        long now = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        if (window != now) { window = now; Array.Clear(accepted); }
        if (++accepted[idx] <= 128) return true;
        Interlocked.Increment(ref lost);
        return false;
    }

    internal void Append(KernelFact item)
    {
        if (!Monitor.TryEnter(ring)) { Interlocked.Increment(ref lost); return; }
        try
        {
            if (!stopped) ring[count++ % ring.Length] = item;
        }
        finally { Monitor.Exit(ring); }
    }

    internal void Write(Utf8JsonWriter json)
    {
        KernelFact[] copy;
        long total;
        lock (ring) { copy = (KernelFact[])ring.Clone(); total = count; }
        json.WriteNumber("enabledMask", EnabledMask);
        if (Error.HasValue) json.WriteNumber("error", Error.Value);
        json.WriteNumber("overwritten", Math.Max(0, total - copy.Length));
        json.WriteNumber("dropped", Interlocked.Read(ref lost));
        json.WriteStartArray("events");
        for (long i = Math.Max(0, total - copy.Length); i < total; i++)
        {
            var item = copy[i % copy.Length];
            if (!Providers.Contains(item.Provider) || item.FileTime is < 0 or > 2650467743999999999L) continue;
            json.WriteStartObject();
            json.WriteString("utc", DateTime.FromFileTimeUtc(item.FileTime));
            json.WriteString("provider", item.Provider);
            json.WriteNumber("eventId", item.Id);
            json.WriteNumber("opcode", item.Opcode);
            json.WriteNumber("level", item.Level);
            json.WriteNumber("task", item.Task);
            json.WriteNumber("pid", item.Pid);
            json.WriteNumber("tid", item.Tid);
            if (item.VmId is Guid vm) json.WriteString("vmId", DiagnosticIdentity.Vm(vm));
            foreach (var code in item.Codes)
                if ((uint)code.Index < WindowsEvents.Codes.Length)
                    json.WriteNumber(WindowsEvents.Codes[code.Index], code.Value);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    internal void Clear() { lock (ring) { Array.Clear(ring); count = 0; Interlocked.Exchange(ref lost, 0); } }

    public void Dispose()
    {
        stopped = true;
        Interlocked.Exchange(ref session, null)?.Dispose();
        Clear();
    }
}

internal sealed unsafe partial class KernelSession : IDisposable
{
    private const string Name = "ExHyperV.Diagnostics.v2";
    private static readonly Guid Owner = new("8c8fcc84-d4d3-4aa6-b48f-08e94ffa9813");
    private readonly FlightRecorder sink;
    private readonly Native.EventRecordCallback callback;
    private readonly EventWaitHandle lease;
    private ulong session, trace = ulong.MaxValue;
    private Thread? consumer;
    private nint logger;
    private int closed;
    private const int BufferSize = 4096;

    [LibraryImport("advapi32.dll")]
    private static partial uint EnableTraceEx2(ulong handle, in Guid provider, uint control, byte level,
        ulong any, ulong all, uint timeout, nint parameters);

    private static void Initialize(EVENT_TRACE_PROPERTIES* p)
    {
        new Span<byte>(p, BufferSize).Clear();
        p->Wnode.BufferSize = BufferSize;
        p->Wnode.Guid = Owner;
        p->Wnode.ClientContext = 2; // system time (FILETIME)
        p->Wnode.Flags = 0x20000;
        p->LogFileMode = 0x100; // real time, no file
        p->BufferSize = 64;
        p->MinimumBuffers = 4;
        p->MaximumBuffers = 32;
        p->FlushTimer = 1;
        p->LoggerNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES);
    }

    internal static void CleanupOrphan()
    {
        try
        {
            using var marker = new EventWaitHandle(false, EventResetMode.ManualReset, @"Global\" + Name, out bool created);
            if (created) StopOrphan();
        }
        catch (Exception) { }
    }

    private static void StopOrphan()
    {
        byte* buffer = stackalloc byte[BufferSize];
        var p = (EVENT_TRACE_PROPERTIES*)buffer;
        Initialize(p);
        p->Wnode.Guid = default;
        if (Native.ControlTraceW(0, Name, (nint)p, 0) == 0 && p->Wnode.Guid == Owner)
            Native.ControlTraceW(0, Name, (nint)p, 1);
    }

    internal KernelSession(FlightRecorder recorder)
    {
        sink = recorder;
        callback = OnEvent;
        lease = new EventWaitHandle(false, EventResetMode.ManualReset, @"Global\" + Name, out bool created);
        try
        {
            if (!created) throw new System.ComponentModel.Win32Exception(183);
            StopOrphan();
            byte* buffer = stackalloc byte[BufferSize];
            var p = (EVENT_TRACE_PROPERTIES*)buffer;
            Initialize(p);
            uint rc = Native.StartTraceW(out var handle, Name, (nint)p);
            if (rc != 0) throw new System.ComponentModel.Win32Exception((int)rc);
            session = handle;
            logger = Marshal.StringToHGlobalUni(Name);
            var log = new EVENT_TRACE_LOGFILEW
            {
                LoggerName = logger, ProcessTraceMode = 0x10000100,
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback)
            };
            trace = Native.OpenTraceW(ref log);
            if (trace == ulong.MaxValue) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            for (int i = 0; i < FlightRecorder.Providers.Length; i++)
            {
                // Restrict DxgKrnl at the kernel boundary to Admin | Operational channels (0x0C00000000000000)
                // so 60k+/sec LogAlways VSync/Present/DMA diagnostic events are never emitted into the process.
                ulong anyKeyword = i == 6 ? 0x0C00000000000000UL : 0UL;
                uint status = EnableTraceEx2(session, FlightRecorder.Providers[i], 1, 3, anyKeyword, 0, 0, 0);
                if (status == 0) recorder.EnabledMask |= 1 << i;
                else recorder.Error = (int)status;
            }
            if (recorder.EnabledMask == 0) throw new System.ComponentModel.Win32Exception(recorder.Error ?? 50);
            consumer = new Thread(Process) { IsBackground = true, Name = Name };
            consumer.Start();
        }
        catch { Dispose(); throw; }
    }

    private void Process()
    {
        try
        {
            ulong handle = trace;
            uint result = Native.ProcessTrace(&handle, 1, 0, 0);
            if (result != 0 && closed == 0) sink.Error = (int)result;
        }
        catch (Exception e) { sink.Error = e.HResult; }
        finally { GC.KeepAlive(callback); ReleaseName(); }
    }

    private void ReleaseName() => Marshal.FreeHGlobal(Interlocked.Exchange(ref logger, 0));

    private void OnEvent(EVENT_RECORD* record)
    {
        try
        {
            if (record == null || closed != 0) return;
            var header = record->EventHeader;
            var desc = header.EventDescriptor;
            if (!sink.Admit(header.ProviderId, desc.Level)) return;
            var codes = KernelProperties.Read(record, out var vm);
            sink.Append(new(header.TimeStamp, header.ProviderId, desc.Id, desc.Opcode, desc.Level,
                desc.Task, header.ProcessId, header.ThreadId, vm, codes));
        }
        catch (Exception e) { sink.Error = e.HResult; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        try
        {
            if (trace != ulong.MaxValue) Native.CloseTrace(trace);
            if (session != 0)
            {
                byte* buffer = stackalloc byte[BufferSize];
                Initialize((EVENT_TRACE_PROPERTIES*)buffer);
                uint status = Native.ControlTraceW(session, null, (nint)buffer, 1);
                if (status is not (0 or 4201)) sink.Error = (int)status;
            }
            if (consumer == null || !consumer.IsAlive) ReleaseName();
            else consumer.Join(TimeSpan.FromMilliseconds(750));
        }
        finally { lease.Dispose(); }
    }
}
