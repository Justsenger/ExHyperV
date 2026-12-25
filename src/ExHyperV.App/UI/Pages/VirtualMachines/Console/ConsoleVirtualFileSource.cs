using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Streams virtual clipboard files (FileGroupDescriptorW + FileContents, such as files copied
// across an outer RDP/mstsc session or from a ZIP/shell folder) directly to the VM without
// materializing them onto the intermediate host disk. All COM calls run on a dedicated
// OLE-initialized STA thread with a Win32 message pump so the UI thread never blocks.
internal sealed unsafe partial class ConsoleVirtualFileSource : IDisposable
{
    private const uint TymedHGlobal = 1, TymedIStream = 4;
    private const uint AspectContent = 1;
    private const uint StatFlagNoName = 1;
    private const uint QsAllInput = 0x04FF, MwmoInputAvailable = 0x0004, PmRemove = 0x0001;
    private const int MaxDescriptorBytes = 4 + ConsoleFileDescriptor.MaxFiles * ConsoleFileDescriptor.DescriptorBytes;

    private static readonly ushort FileGroupDescriptorFormat = (ushort)RegisterClipboardFormatW("FileGroupDescriptorW");
    private static readonly ushort FileContentsFormat = (ushort)RegisterClipboardFormatW("FileContents");

    private readonly ConsoleFileDescriptor[] entries;
    private readonly ConcurrentQueue<ReadWork> queue = new();
    private readonly AutoResetEvent wake = new(false);
    private volatile bool disposed;

    private sealed class ReadWork(uint index, uint flags, long offset, uint length)
    {
        internal uint Index => index;
        internal uint Flags => flags;
        internal long Offset => offset;
        internal uint Length => length;
        internal TaskCompletionSource<byte[]> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private ConsoleVirtualFileSource(ConsoleFileDescriptor[] entries) => this.entries = entries;

    internal static Task<ConsoleLocalFiles?> CaptureClipboardAsync(CancellationToken token) =>
        CaptureAsync(AcquireClipboardDataObject, token);

    internal static Task<ConsoleLocalFiles?> CaptureAsync(Func<nint> acquireDataObject, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(acquireDataObject);
        TaskCompletionSource<ConsoleLocalFiles?> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (token.IsCancellationRequested)
        {
            ready.TrySetCanceled(token);
            return ready.Task;
        }
        var registration = token.Register(() => ready.TrySetCanceled(token));
        var thread = new Thread(() =>
        {
            try { RunStaWorker(acquireDataObject, ready, token); }
            finally { registration.Dispose(); }
        })
        {
            IsBackground = true,
            Name = "ExHyperV.VirtualFileClipboard"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    private static nint AcquireClipboardDataObject() =>
        OleGetClipboard(out nint dataObj) >= 0 ? dataObj : 0;

    private static void RunStaWorker(
        Func<nint> acquireDataObject,
        TaskCompletionSource<ConsoleLocalFiles?> ready,
        CancellationToken token)
    {
        int oleHr = OleInitialize(0);
        bool oleInitialized = oleHr >= 0;
        nint dataObj = 0;
        ConsoleVirtualFileSource? source = null;
        try
        {
            if (!oleInitialized || FileGroupDescriptorFormat == 0 || FileContentsFormat == 0 || token.IsCancellationRequested)
            {
                ready.TrySetResult(null);
                return;
            }

            dataObj = acquireDataObject();
            if (dataObj == 0)
            {
                ready.TrySetResult(null);
                return;
            }

            byte[]? rawDescriptor = TryReadDescriptor(dataObj);
            if (rawDescriptor == null)
            {
                ready.TrySetResult(null);
                return;
            }

            ConsoleFileDescriptor[] entries;
            try { entries = AppBackend.Current.Console.DecodeFileDescriptors(rawDescriptor); }
            catch (Exception ex)
            {
                AppDiagnostics.Failure("Clipboard", "FileDescriptorDecodeFailed", ex, TraceEventType.Warning);
                ready.TrySetResult(null);
                return;
            }

            int firstFile = Array.FindIndex(entries, static e => !e.Directory);
            if (firstFile >= 0 && !SupportsFileContents(dataObj, firstFile))
            {
                ready.TrySetResult(null);
                return;
            }

            source = new ConsoleVirtualFileSource(entries);
            ConsoleLocalFiles localFiles;
            try
            {
                localFiles = AppBackend.Current.Console.CaptureVirtualFiles(entries, source.Read, source);
            }
            catch (Exception ex)
            {
                source.Dispose();
                source = null;
                ready.TrySetException(ex);
                return;
            }

            if (token.IsCancellationRequested || !ready.TrySetResult(localFiles))
            {
                localFiles.Dispose();
                return;
            }

            source.ServeLoop(dataObj);
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
        }
        finally
        {
            if (dataObj != 0) ReleaseCom(dataObj);
            if (source != null)
            {
                source.FailPending();
                source.wake.Dispose();
            }
            if (oleInitialized) OleUninitialize();
        }
    }

    private byte[] Read(uint index, uint flags, long offset, uint length)
    {
        if (disposed) throw new ObjectDisposedException(nameof(ConsoleVirtualFileSource));
        var work = new ReadWork(index, flags, offset, length);
        queue.Enqueue(work);
        try { wake.Set(); }
        catch (ObjectDisposedException)
        {
            work.Completion.TrySetException(new ObjectDisposedException(nameof(ConsoleVirtualFileSource)));
        }
        if (disposed)
            work.Completion.TrySetException(new ObjectDisposedException(nameof(ConsoleVirtualFileSource)));
        return work.Completion.Task.GetAwaiter().GetResult();
    }

    private void ServeLoop(nint dataObj)
    {
        int cachedIndex = -1;
        ShellMedium cachedMedium = default;
        long cachedPosition = 0;

        void ReleaseCached()
        {
            if (cachedIndex < 0) return;
            ShellMedium toRelease = cachedMedium;
            cachedMedium = default;
            cachedIndex = -1;
            cachedPosition = 0;
            ReleaseStgMedium(&toRelease);
        }

        try
        {
            SafeWaitHandle handle = wake.SafeWaitHandle;
            while (!disposed)
            {
                while (!disposed && queue.TryDequeue(out var work))
                {
                    try
                    {
                        byte[] result = ExecuteWork(dataObj, work, ref cachedIndex, ref cachedMedium, ref cachedPosition, ReleaseCached);
                        work.Completion.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        ReleaseCached();
                        work.Completion.TrySetException(ex);
                    }
                }
                if (disposed) break;

                DrainMessages();
                if (!queue.IsEmpty || disposed) continue;

                bool addedRef = false;
                try
                {
                    handle.DangerousAddRef(ref addedRef);
                    nint rawHandle = handle.DangerousGetHandle();
                    _ = MsgWaitForMultipleObjectsEx(1, &rawHandle, 250, QsAllInput, MwmoInputAvailable);
                }
                catch (ObjectDisposedException) { break; }
                finally { if (addedRef) handle.DangerousRelease(); }
                DrainMessages();
            }
        }
        finally
        {
            ReleaseCached();
            FailPending();
        }
    }

    private byte[] ExecuteWork(
        nint dataObj,
        ReadWork work,
        ref int cachedIndex,
        ref ShellMedium cachedMedium,
        ref long cachedPosition,
        Action releaseCached)
    {
        int index = checked((int)work.Index);
        if ((uint)index >= (uint)entries.Length || entries[index].Directory)
            throw new InvalidDataException("Invalid virtual clipboard file index.");

        if (work.Flags == 1)
        {
            if (work.Offset != 0 || work.Length != 8)
                throw new InvalidDataException("Invalid virtual clipboard size request.");
            if (entries[index].Size is long known)
            {
                byte[] bytes = new byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(bytes, known);
                return bytes;
            }
            EnsureOpen(dataObj, index, ref cachedIndex, ref cachedMedium, ref cachedPosition, releaseCached);
            long queriedSize = QueryOpenLength(cachedMedium);
            byte[] result = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(result, queriedSize);
            return result;
        }

        if (work.Flags != 2 || work.Offset < 0 || work.Length > ConsoleFileDescriptor.MaxChunk)
            throw new InvalidDataException("Invalid virtual clipboard range request.");

        if (work.Length == 0) return [];

        EnsureOpen(dataObj, index, ref cachedIndex, ref cachedMedium, ref cachedPosition, releaseCached);

        if (cachedMedium.Type == TymedHGlobal)
            return ReadFromHGlobal(cachedMedium.Value, work.Offset, (int)work.Length);

        if (cachedMedium.Type != TymedIStream || cachedMedium.Value == 0)
            throw new IOException("Unsupported virtual clipboard file medium.");

        nint stream = cachedMedium.Value;
        if (work.Offset != cachedPosition)
        {
            ulong newPosition = 0;
            int seekHr = StreamSeek(stream, work.Offset, 0, &newPosition);
            if (seekHr < 0)
            {
                // Some virtual providers only support forward sequential streams; reopen from start if seeking fails.
                releaseCached();
                EnsureOpen(dataObj, index, ref cachedIndex, ref cachedMedium, ref cachedPosition, releaseCached);
                stream = cachedMedium.Value;
                if (cachedMedium.Type == TymedHGlobal)
                    return ReadFromHGlobal(stream, work.Offset, (int)work.Length);
                if (work.Offset != 0)
                {
                    seekHr = StreamSeek(stream, work.Offset, 0, &newPosition);
                    if (seekHr < 0) throw new IOException($"Virtual clipboard stream seek failed (0x{seekHr:X8}).");
                }
            }
            cachedPosition = (long)newPosition;
        }

        byte[] buffer = new byte[work.Length];
        int total = 0;
        fixed (byte* ptr = buffer)
        {
            while (total < buffer.Length)
            {
                if (disposed) throw new ObjectDisposedException(nameof(ConsoleVirtualFileSource));
                uint got = 0;
                int hr = StreamRead(stream, ptr + total, (uint)(buffer.Length - total), &got);
                if (hr < 0) throw new IOException($"Virtual clipboard stream read failed (0x{hr:X8}).");
                total += (int)got;
                cachedPosition += got;
                if (got == 0 || hr == 1) break;
            }
        }

        if (total < buffer.Length || (entries[index].Size is long expected && cachedPosition >= expected))
            releaseCached();

        return total == buffer.Length ? buffer : buffer[..total];
    }

    private static void EnsureOpen(
        nint dataObj,
        int index,
        ref int cachedIndex,
        ref ShellMedium cachedMedium,
        ref long cachedPosition,
        Action releaseCached)
    {
        if (cachedIndex == index && cachedMedium.Value != 0) return;
        releaseCached();

        ShellFormat format = new()
        {
            Format = FileContentsFormat,
            TargetDevice = 0,
            Aspect = AspectContent,
            Index = index,
            Medium = TymedIStream | TymedHGlobal
        };
        ShellMedium medium = default;
        int hr = DataObjectGetData(dataObj, &format, &medium);
        if (hr < 0)
        {
            // Retry explicitly with TYMED_ISTREAM alone for servers that reject bitmask TYMED values.
            format.Medium = TymedIStream;
            hr = DataObjectGetData(dataObj, &format, &medium);
        }
        if (hr < 0)
        {
            format.Medium = TymedHGlobal;
            hr = DataObjectGetData(dataObj, &format, &medium);
        }
        if (hr < 0 || medium.Value == 0 || (medium.Type != TymedIStream && medium.Type != TymedHGlobal))
        {
            if (medium.Type != 0) ReleaseStgMedium(&medium);
            throw new IOException($"Virtual clipboard GetData(FileContents, {index}) failed (0x{hr:X8}).");
        }
        cachedIndex = index;
        cachedMedium = medium;
        cachedPosition = 0;
    }

    private static long QueryOpenLength(ShellMedium medium)
    {
        if (medium.Type == TymedHGlobal)
            return checked((long)GlobalSize(medium.Value));
        if (medium.Type != TymedIStream || medium.Value == 0)
            throw new IOException("Unsupported virtual clipboard file medium.");
        ShellStreamStat stat = default;
        int hr = StreamStat(medium.Value, &stat, StatFlagNoName);
        if (hr < 0 || stat.Size < 0)
            throw new IOException($"Virtual clipboard IStream.Stat failed (0x{hr:X8}).");
        return stat.Size;
    }

    private static byte[] ReadFromHGlobal(nint hGlobal, long offset, int length)
    {
        long totalSize = checked((long)GlobalSize(hGlobal));
        if (offset >= totalSize) return [];
        int take = (int)Math.Min(length, totalSize - offset);
        nint ptr = GlobalLock(hGlobal);
        if (ptr == 0) throw new IOException("Failed to lock virtual clipboard HGLOBAL.");
        try
        {
            byte[] data = new byte[take];
            new ReadOnlySpan<byte>((byte*)ptr + offset, take).CopyTo(data);
            return data;
        }
        finally { GlobalUnlock(hGlobal); }
    }

    private static byte[]? TryReadDescriptor(nint dataObj)
    {
        ShellFormat format = new()
        {
            Format = FileGroupDescriptorFormat,
            TargetDevice = 0,
            Aspect = AspectContent,
            Index = -1,
            Medium = TymedHGlobal
        };
        ShellMedium medium = default;
        if (DataObjectGetData(dataObj, &format, &medium) < 0) return null;
        try
        {
            if (medium.Type != TymedHGlobal || medium.Value == 0) return null;
            nuint rawSize = GlobalSize(medium.Value);
            if (rawSize < 4 || rawSize > (nuint)MaxDescriptorBytes) return null;
            nint ptr = GlobalLock(medium.Value);
            if (ptr == 0) return null;
            try
            {
                int count = BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>((void*)ptr, 4));
                if (count is <= 0 or > ConsoleFileDescriptor.MaxFiles) return null;
                int expectedBytes = 4 + count * ConsoleFileDescriptor.DescriptorBytes;
                if ((nuint)expectedBytes > rawSize) return null;
                byte[] copy = new byte[expectedBytes];
                new ReadOnlySpan<byte>((void*)ptr, expectedBytes).CopyTo(copy);
                return copy;
            }
            finally { GlobalUnlock(medium.Value); }
        }
        finally { ReleaseStgMedium(&medium); }
    }

    private static bool SupportsFileContents(nint dataObj, int firstFileIndex)
    {
        foreach (int idx in new[] { firstFileIndex, -1 })
        foreach (uint tymed in new[] { TymedIStream, TymedIStream | TymedHGlobal, TymedHGlobal })
        {
            ShellFormat format = new()
            {
                Format = FileContentsFormat,
                TargetDevice = 0,
                Aspect = AspectContent,
                Index = idx,
                Medium = tymed
            };
            if (DataObjectQueryGetData(dataObj, &format) == 0) return true;
        }
        return false;
    }

    private void FailPending()
    {
        while (queue.TryDequeue(out var work))
            work.Completion.TrySetException(new ObjectDisposedException(nameof(ConsoleVirtualFileSource)));
    }

    private static void DrainMessages()
    {
        WinMsg msg;
        while (PeekMessageW(&msg, 0, 0, 0, PmRemove) != 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        FailPending();
        try { wake.Set(); } catch (ObjectDisposedException) { }
    }

    private static uint ReleaseCom(nint comObj) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)comObj)[2])(comObj);
    private static int DataObjectGetData(nint comObj, ShellFormat* format, ShellMedium* medium) =>
        ((delegate* unmanaged[Stdcall]<nint, ShellFormat*, ShellMedium*, int>)(*(nint**)comObj)[3])(comObj, format, medium);
    private static int DataObjectQueryGetData(nint comObj, ShellFormat* format) =>
        ((delegate* unmanaged[Stdcall]<nint, ShellFormat*, int>)(*(nint**)comObj)[5])(comObj, format);
    private static int StreamRead(nint comObj, byte* buffer, uint count, uint* read) =>
        ((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)(*(nint**)comObj)[3])(comObj, buffer, count, read);
    private static int StreamSeek(nint comObj, long offset, uint origin, ulong* newPosition) =>
        ((delegate* unmanaged[Stdcall]<nint, long, uint, ulong*, int>)(*(nint**)comObj)[5])(comObj, offset, origin, newPosition);
    private static int StreamStat(nint comObj, ShellStreamStat* stat, uint flags) =>
        ((delegate* unmanaged[Stdcall]<nint, ShellStreamStat*, uint, int>)(*(nint**)comObj)[12])(comObj, stat, flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinMsg
    {
        internal nint Hwnd;
        internal uint Message;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int PtX, PtY;
        internal uint LPrivate;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormatW(string name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleInitialize(nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial void OleUninitialize();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleGetClipboard(out nint dataObject);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial void ReleaseStgMedium(ShellMedium* medium);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int PeekMessageW(WinMsg* msg, nint hwnd, uint filterMin, uint filterMax, uint removeMsg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int TranslateMessage(WinMsg* msg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(WinMsg* msg);
}
