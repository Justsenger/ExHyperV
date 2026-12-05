using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

internal enum PdhAddCounterState { None = 0, Added, Unsupported, Failed }

internal readonly record struct PdhCounterSlot(nint Handle, PdhAddCounterState State, uint Status)
{
    internal bool IsAdded => State == PdhAddCounterState.Added && Handle != 0;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PdhFileTime
{
    internal uint LowDateTime;
    internal uint HighDateTime;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PdhRawCounter
{
    internal uint CStatus;
    internal PdhFileTime TimeStamp;
    internal long FirstValue;
    internal long SecondValue;
    internal uint MultiCount;
    internal readonly bool IsValid => CStatus is 0u or 1u;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PdhRawCounterItem
{
    internal char* Name;
    internal PdhRawCounter RawValue;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PdhFmtValue
{
    internal uint CStatus;
    internal double DoubleValue;
}

internal sealed unsafe partial class PdhCounterBatch : IDisposable
{
    internal const uint ErrorSuccess = 0, CStatusNewData = 1, CStatusNoInstance = 0x800007D1,
        MoreData = 0x800007D2, NoData = 0x800007D5, CalcNegativeDenominator = 0x800007D6,
        CalcNegativeTimebase = 0x800007D7, CalcNegativeValue = 0x800007D8,
        CStatusNoObject = 0xC0000BB8, CStatusNoCounter = 0xC0000BB9, CStatusInvalidData = 0xC0000BBA,
        FmtDouble = 0x200, FmtNoCap100 = 0x8000;
    private const uint MaxBufferBytes = 64 * 1024 * 1024;
    private nint _query;
    private void* _buffer;
    private uint _bufferCapacity;
    private int _activeCounters;
    private bool _disposed;

    internal delegate void RawItemVisitor<TState>(ReadOnlySpan<char> instanceName, in PdhRawCounter raw, ref TState state);

    internal bool TryOpen(out uint status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        status = _query == 0 ? Native.PdhOpenQueryW(null, 0, out _query) : ErrorSuccess;
        return status == ErrorSuccess;
    }

    internal PdhCounterSlot AddEnglishCounter(string englishPath)
    {
        if (!TryOpen(out uint status)) return new(0, PdhAddCounterState.Failed, status);
        status = Native.PdhAddEnglishCounterW(_query, englishPath, 0, out var handle);
        if (status == ErrorSuccess)
        {
            _activeCounters++;
            return new(handle, PdhAddCounterState.Added, status);
        }
        return new(0, status is CStatusNoObject or CStatusNoCounter
            ? PdhAddCounterState.Unsupported : PdhAddCounterState.Failed, status);
    }

    internal bool Collect(out uint status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        status = _query == 0 || _activeCounters == 0 ? NoData : Native.PdhCollectQueryData(_query);
        return status is ErrorSuccess or NoData or CStatusNoInstance;
    }

    internal bool TryForEachRawItem<TState>(nint counterHandle, ref TState state, RawItemVisitor<TState> visitor, out uint status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_buffer == null) Resize(64 * 1024);
        for (int attempt = 0; ; attempt++)
        {
            uint size = _bufferCapacity, count = 0;
            status = Native.PdhGetRawCounterArrayW(counterHandle, ref size, ref count, (nint)_buffer);
            if (status is NoData or CStatusNoInstance) return true;
            if (status == ErrorSuccess)
            {
                var items = (PdhRawCounterItem*)_buffer;
                for (uint i = 0; i < count; i++)
                    if (items[i].Name != null)
                        visitor(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].Name), in items[i].RawValue, ref state);
                return true;
            }
            if (status != MoreData || attempt == 4 || size > MaxBufferBytes || _bufferCapacity == MaxBufferBytes)
                return false;
            Resize(Math.Min(MaxBufferBytes, Math.Max(size + 16384, _bufferCapacity * 2)));
        }
    }

    private void Resize(uint capacity)
    {
        void* buffer = NativeMemory.Alloc(capacity);
        NativeMemory.Free(_buffer);
        _buffer = buffer;
        _bufferCapacity = capacity;
    }

    internal bool TryCalculateDouble(nint counterHandle, in PdhRawCounter current, in PdhRawCounter previous,
        bool capAt100, out double value, out uint status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        value = 0;
        status = CStatusInvalidData;
        if (!current.IsValid || !previous.IsValid) return false;
        status = Native.PdhCalculateCounterFromRawValue(counterHandle, capAt100 ? FmtDouble : FmtDouble | FmtNoCap100,
            in current, in previous, out var fmt);
        if (status == CalcNegativeDenominator && current.FirstValue == previous.FirstValue
            && current.SecondValue == previous.SecondValue && current.TimeStamp.LowDateTime == previous.TimeStamp.LowDateTime
            && current.TimeStamp.HighDateTime == previous.TimeStamp.HighDateTime)
        {
            status = ErrorSuccess;
            return true;
        }
        return ReadValue(fmt, out value, ref status);
    }

    internal bool TryReadFormattedDouble(nint counterHandle, out double value, out uint status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        status = Native.PdhGetFormattedCounterValue(counterHandle, FmtDouble, out _, out var fmt);
        return ReadValue(fmt, out value, ref status);
    }

    private static bool ReadValue(PdhFmtValue fmt, out double value, ref uint status)
    {
        value = 0;
        if (status != ErrorSuccess) return false;
        if (fmt.CStatus is not (ErrorSuccess or CStatusNewData) || !double.IsFinite(fmt.DoubleValue) || fmt.DoubleValue < 0)
        {
            status = fmt.CStatus is ErrorSuccess or CStatusNewData ? CStatusInvalidData : fmt.CStatus;
            return false;
        }
        value = fmt.DoubleValue;
        return true;
    }

    internal static bool TryCompute100NsPercent(in PdhRawCounter current, in PdhRawCounter previous, out double percent)
    {
        percent = 0;
        if (!current.IsValid || !previous.IsValid) return false;
        Int128 dt = (Int128)current.SecondValue - previous.SecondValue;
        Int128 dv = (Int128)current.FirstValue - previous.FirstValue;
        if (dt == 0 && dv == 0) return true;
        if (dt <= 0 || dv < 0) return false;
        percent = (double)dv * 100 / (double)dt;
        return double.IsFinite(percent) && percent >= 0;
    }

    ~PdhCounterBatch() => Release();

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Release()
    {
        if (_disposed) return;
        _disposed = true;
        NativeMemory.Free(_buffer);
        if (_query != 0) Native.PdhCloseQuery(_query);
        _buffer = null;
        _query = 0;
    }

    private static partial class Native
    {
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint PdhOpenQueryW(string? source, nuint userData, out nint query);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint PdhAddEnglishCounterW(nint query, string path, nuint userData, out nint counter);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhCollectQueryData")]
        internal static partial uint PdhCollectQueryData(nint query);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhCloseQuery")]
        internal static partial uint PdhCloseQuery(nint query);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhGetRawCounterArrayW")]
        internal static partial uint PdhGetRawCounterArrayW(nint counter, ref uint size, ref uint count, nint buffer);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhCalculateCounterFromRawValue")]
        internal static partial uint PdhCalculateCounterFromRawValue(nint counter, uint format, in PdhRawCounter current, in PdhRawCounter previous, out PdhFmtValue value);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterValue")]
        internal static partial uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out PdhFmtValue value);
    }
}
