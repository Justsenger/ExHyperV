using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Cryptography;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.Services;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Use the native clipboard formats to preserve the packed DIB (including masks and palette)
// and CF_HTML byte offsets. WinRT supplies the change notification on the desktop.
internal sealed partial class ConsoleClipboardBridge : IDisposable
{
    private const int FormatLimit = 16 * 1024 * 1024, TotalLimit = 32 * 1024 * 1024;
    private static readonly uint Html = RegisterClipboardFormatW("HTML Format");
    private static readonly uint Png = RegisterClipboardFormatW("PNG");
    private static readonly uint FileGroupDescriptorW = RegisterClipboardFormatW("FileGroupDescriptorW");
    private bool AllowPng => channel is IConsoleClipboardProvider;
    private readonly IConsoleClipboard channel;
    private readonly DispatcherQueue dispatcher;
    private readonly Guid vmId;
    private readonly nint hwnd;
    private bool CanTransfer(bool toHost) => channel.IsAvailable && (channel is not IConsoleClipboardProvider provider ||
        provider.ProviderInfo is { IsReady: true } info && info.VmId == vmId && (toHost ? info.CanRead : info.CanWrite));
    private readonly Func<bool> focused;
    private readonly Action<string> notify;
    private bool disposed;
    private long revision;
    private uint observedSequence;
    private byte[]? fingerprint;
    private readonly IConsoleFileClipboard? fileChannel;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? capture;
    private nint oleObject;
    private bool oleInitialized;

    internal ConsoleClipboardBridge(IConsoleClipboard channel, DispatcherQueue dispatcher, nint hwnd, Guid vmId,
        Func<bool> focused, Action<string> notify)
    {
        this.channel = channel;
        this.dispatcher = dispatcher;
        this.vmId = vmId;
        this.hwnd = hwnd;
        this.focused = focused;
        this.notify = notify;
        fileChannel = channel as IConsoleFileClipboard;
        if (fileChannel != null) fileChannel.FilesReceived += OnGuestFiles;
        Clipboard.ContentChanged += OnHostChanged;
        channel.ClipboardAvailabilityChanged += OnAvailability;
        channel.ClipboardReceived += OnGuestChanged;
    }

    internal void Activated() => Schedule(null);
    private void OnHostChanged(object? sender, object args) => dispatcher.TryEnqueue(() =>
    {
        if (disposed || AlreadyObserved() || OwnsFileClipboard) return;
        capture?.Cancel();
        fileChannel?.RevokeFiles();
        ReleaseFileObject();
        Schedule(null);
    });
    private void OnAvailability(bool available) => dispatcher.TryEnqueue(() =>
    {
        if (disposed) return;
        AppDiagnostics.Write("Clipboard", "Availability", $"available={available} focused={focused()}");
        revision++;
        observedSequence = 0;
        fingerprint = null;
        if (available) Schedule(null);
    });
    private void OnGuestChanged(ConsoleClipboardData data) => Schedule(data);

    private void Schedule(ConsoleClipboardData? guest) => dispatcher.TryEnqueue(() =>
    {
        if (!disposed && focused() && CanTransfer(guest != null) &&
            (guest != null || !OwnsFileClipboard && !AlreadyObserved()))
            _ = SynchronizeAsync(guest, ++revision);
    });

    private async Task SynchronizeAsync(ConsoleClipboardData? guest, long version)
    {
        try
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (disposed || version != revision || !focused() || !CanTransfer(guest != null)) return;
                uint sequence = GetClipboardSequenceNumber();
                if (guest == null && sequence != 0 && sequence == observedSequence) return;
                if (OpenClipboard(hwnd) != 0)
                {
                    string[]? paths = null;
                    bool hasVirtualFiles = false;
                    try
                    {
                        if (guest != null)
                        {
                            Write(guest);
                            observedSequence = GetClipboardSequenceNumber();
                            AppDiagnostics.Write("Clipboard", "GuestToHost", $"formats={guest.Formats.Count} seq={observedSequence}");
                        }
                        else if (fileChannel is { IsFileClipboardReady: true } && IsClipboardFormatAvailable(15) != 0)
                        {
                            if (!OwnsFileClipboard) ReleaseFileObject();
                            paths = ConsoleFileDropHost.ReadPaths(GetClipboardData(15));
                        }
                        else if (fileChannel is { IsFileClipboardReady: true } && !OwnsFileClipboard &&
                                 FileGroupDescriptorW != 0 && IsClipboardFormatAvailable(FileGroupDescriptorW) != 0)
                        {
                            ReleaseFileObject();
                            hasVirtualFiles = true;
                        }
                        else
                        {
                            if (!OwnsFileClipboard) ReleaseFileObject();
                            var data = Read(AllowPng);
                            if (data == null)
                            {
                                fileChannel?.RevokeFiles();
                                fingerprint = null;
                                observedSequence = GetClipboardSequenceNumber();
                                AppDiagnostics.Write("Clipboard", "HostUnsupported", $"seq={observedSequence}");
                                return;
                            }
                            byte[] hash = Hash(data);
                            if (fingerprint == null || !hash.AsSpan().SequenceEqual(fingerprint))
                            {
                                if (!channel.SetClipboard(data))
                                {
                                    AppDiagnostics.Write("Clipboard", "HostToGuestRejected", $"formats={data.Formats.Count}");
                                    return;
                                }
                                fingerprint = hash;
                                AppDiagnostics.Write("Clipboard", "HostToGuest", $"formats={data.Formats.Count} seq={sequence}");
                            }
                            observedSequence = GetClipboardSequenceNumber();
                        }
                    }
                    finally { CloseClipboard(); }
                    if (paths != null)
                    {
                        bool ok = await SendFilesAsync(paths, version);
                        if (ok && !disposed && version == revision)
                            observedSequence = sequence;
                        AppDiagnostics.Write("Clipboard", "HostFiles", $"count={paths.Length} ok={ok} seq={sequence}");
                    }
                    else if (hasVirtualFiles)
                    {
                        bool ok = await SendVirtualFilesAsync(version);
                        if (ok && !disposed && version == revision)
                            observedSequence = sequence;
                        AppDiagnostics.Write("Clipboard", "HostVirtualFiles", $"ok={ok} seq={sequence}");
                    }
                    return;
                }
                await Task.Delay(25 * (attempt + 1));
            }
            AppDiagnostics.Write("Clipboard", "OpenFailed", $"guest={guest != null}");
            if (!disposed && focused()) notify(L10n.Get("Console_ClipboardBusy"));
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write("Clipboard", "SyncError", $"guest={guest != null} error={ex.GetType().Name}:{ex.Message}");
            if (!disposed && version == revision) notify(L10n.Get("Console_ClipboardFailed"));
        }
    }

    internal async Task<bool> DropAsync(string[] paths, Func<bool> focusForPaste)
    {
        observedSequence = GetClipboardSequenceNumber();
        bool ok = await SendFilesAsync(paths, ++revision, focusForPaste);
        AppDiagnostics.Write("Clipboard", "HostDropFiles", $"count={paths.Length} ok={ok} seq={observedSequence}");
        return ok;
    }

    private async Task<bool> SendFilesAsync(string[] paths, long version, Func<bool>? focusForPaste = null) =>
        await SendSelectionAsync(token => CaptureFilesAsync(paths, token), version, focusForPaste);

    private async Task<bool> SendVirtualFilesAsync(long version) =>
        await SendSelectionAsync(ConsoleVirtualFileSource.CaptureClipboardAsync, version);

    private async Task<bool> SendSelectionAsync(
        Func<CancellationToken, Task<ConsoleLocalFiles?>> captureSelection,
        long version,
        Func<bool>? focusForPaste = null)
    {
        if (fileChannel is not { IsFileClipboardReady: true } || disposed || !focused() || !CanTransfer(false)) return false;
        capture?.Cancel();
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        capture = current;
        try
        {
            var selection = await captureSelection(current.Token);
            if (selection == null) return false;
            if (disposed || version != revision || !focused() || !CanTransfer(false) ||
                !fileChannel.IsFileClipboardReady || current.IsCancellationRequested)
            {
                selection.Dispose();
                return false;
            }
            fingerprint = null;
            bool ok = await fileChannel.AnnounceAsync(selection, current.Token);
            if (!ok || disposed || version != revision || !fileChannel.IsCurrent(selection))
            {
                if (ok && fileChannel.IsCurrent(selection)) fileChannel.RevokeFiles();
                return false;
            }
            if (focusForPaste == null) return true;
            bool pasted = focusForPaste() && await fileChannel.PasteIfCurrentAsync(selection, current.Token);
            if (!pasted && fileChannel.IsCurrent(selection)) fileChannel.RevokeFiles();
            return pasted;
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { return false; }
        finally { if (capture == current) capture = null; }
    }

    private static async Task<ConsoleLocalFiles?> CaptureFilesAsync(string[] paths, CancellationToken token)
    {
        // A network filesystem call may outlive the window. Cancellation releases the UI
        // immediately. The worker closes any handles that arrive after cancellation.
        TaskCompletionSource<ConsoleLocalFiles?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => result.TrySetCanceled(token));
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var selection = ConsoleFileDropHost.Capture(paths, token);
                if (!result.TrySetResult(selection)) selection.Dispose();
            }
            catch (Exception error) { result.TrySetException(error); }
        });
        return await result.Task.ConfigureAwait(false);
    }

    private bool OwnsFileClipboard => oleObject != 0 && OleIsCurrentClipboard(oleObject) == 0;
    private bool AlreadyObserved() => observedSequence != 0 && observedSequence == GetClipboardSequenceNumber();

    private void OnGuestFiles(ConsoleRemoteFiles files) => dispatcher.TryEnqueue(() =>
    {
        if (disposed || !focused() || !CanTransfer(true) || !files.IsCurrent)
        {
            files.ReportPublishResult(false);
            return;
        }
        capture?.Cancel();
        _ = PublishGuestFilesAsync(files, ++revision);
    });

    private async Task PublishGuestFilesAsync(ConsoleRemoteFiles files, long version)
    {
        try
        {
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                if (disposed || !focused() || !CanTransfer(true) || revision != version || !files.IsCurrent)
                {
                    files.ReportPublishResult(false);
                    return;
                }
                try
                {
                    PublishFileObject(files);
                    files.ReportPublishResult(true);
                    return;
                }
                catch (COMException e) when (e.HResult == unchecked((int)0x800401d0) && attempt < 5)
                {
                    await Task.Delay(25 * attempt, lifetime.Token);
                }
            }
            files.ReportPublishResult(false);
        }
        catch (Exception)
        {
            files.ReportPublishResult(false);
            if (!disposed && revision == version) notify(L10n.Get("Console_ClipboardFailed"));
        }
    }

    private unsafe void PublishFileObject(ConsoleRemoteFiles files)
    {
        if (!dispatcher.HasThreadAccess) throw new InvalidOperationException();
        if (!oleInitialized)
        {
            Marshal.ThrowExceptionForHR(OleInitialize(0));
            oleInitialized = true;
        }
        nint next = (nint)ComInterfaceMarshaller<IShellDataObject>.ConvertToUnmanaged(new ConsoleFileDataObject(files));
        try
        {
            Marshal.ThrowExceptionForHR(OleSetClipboard(next));
            ReleaseFileObject();
            oleObject = next;
            next = 0;
            observedSequence = GetClipboardSequenceNumber();
            fingerprint = null;
        }
        finally { if (next != 0) ComInterfaceMarshaller<IShellDataObject>.Free((void*)next); }
    }

    private unsafe void ReleaseFileObject()
    {
        if (oleObject != 0) ComInterfaceMarshaller<IShellDataObject>.Free((void*)oleObject);
        oleObject = 0;
    }

    private static uint CanonicalFormatKey(ConsoleClipboardFormat f) => f.Name switch
    {
        "HTML Format" => 0x48544D01u,
        "PNG" => 0x504E4701u,
        _ => f.Id
    };

    private static byte[] Hash(ConsoleClipboardData data)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[8];
        foreach (var format in data.Formats.OrderBy(CanonicalFormatKey))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header, CanonicalFormatKey(format));
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], format.Data.Length);
            hash.AppendData(header);
            hash.AppendData(format.Data.Span);
        }
        return hash.GetHashAndReset();
    }

    private static ConsoleClipboardData? Read(bool includePng)
    {
        var formats = new List<ConsoleClipboardFormat>();
        int total = 4;
        uint[] order = includePng ? [13u, 8u, Html, Png] : [13u, 8u, Html];
        foreach (uint id in order)
        {
            if (id == 0 || IsClipboardFormatAvailable(id) == 0) continue;
            nint memory = GetClipboardData(id);
            nuint size = GlobalSize(memory);
            if (size is 0 or > FormatLimit) continue;
            nint ptr = GlobalLock(memory);
            if (ptr == 0) continue;
            try
            {
                byte[] bytes = new byte[(int)size];
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
                int length = bytes.Length;
                if (id == 13)
                {
                    int end = MemoryMarshal.Cast<byte, ushort>(bytes).IndexOf((ushort)0);
                    if (end < 0) continue;
                    length = (end + 1) * 2;
                }
                string? name = id == Html ? "HTML Format" : id == Png ? "PNG" : null;
                int nameBytes = id == Html ? 11 : id == Png ? 3 : 0;
                total += length + 12 + nameBytes;
                if (total > TotalLimit) break;
                formats.Add(new(id, name, bytes.AsMemory(0, length)));
            }
            finally { GlobalUnlock(memory); }
        }
        return formats.Count != 0 || CountClipboardFormats() == 0 ? new(formats) : null;
    }

    private static ConsoleClipboardData? ValidateForWrite(ConsoleClipboardData data)
    {
        var accepted = new List<ConsoleClipboardFormat>(4);
        int total = 4;
        int seen = 0;
        foreach (var format in data.Formats)
        {
            uint id = format.Name == "HTML Format" ? Html : format.Name == "PNG" ? Png : format.Id;
            if (id == 0 || (id != Html && id != Png && id is not (8 or 13))) continue;
            int bit = id == 13 ? 1 : id == 8 ? 2 : id == Html ? 4 : 8;
            if ((seen & bit) != 0) continue;
            var bytes = format.Data.Span;
            if (bytes.Length is 0 or > FormatLimit ||
                (id == 13 && ((bytes.Length & 1) != 0 || bytes[^2] != 0 || bytes[^1] != 0)))
                continue;
            string? name = id == Html ? "HTML Format" : id == Png ? "PNG" : null;
            int nameBytes = id == Html ? 11 : id == Png ? 3 : 0;
            int size = bytes.Length + 12 + nameBytes;
            if (size > TotalLimit - total) continue;
            seen |= bit;
            total += size;
            accepted.Add(new(id, name, format.Data));
            if (accepted.Count == 4) break;
        }
        return accepted.Count == 0 && data.Formats.Count != 0 ? null : new(accepted);
    }

    private unsafe void Write(ConsoleClipboardData data)
    {
        var valid = ValidateForWrite(data);
        if (valid == null) return;
        byte[] hash = Hash(valid);
        if (fingerprint != null && hash.AsSpan().SequenceEqual(fingerprint)) return;

        var blocks = new List<(uint Id, nint Handle)>();
        try
        {
            foreach (var format in valid.Formats)
            {
                nint block = GlobalAlloc(0x42, (nuint)format.Data.Length);
                if (block == 0) throw new OutOfMemoryException();
                blocks.Add((format.Id, block));
                nint ptr = GlobalLock(block);
                if (ptr == 0) throw new IOException();
                try { format.Data.Span.CopyTo(new Span<byte>((void*)ptr, format.Data.Length)); }
                finally { GlobalUnlock(block); }
            }
            if (EmptyClipboard() == 0) throw new IOException();
            for (int i = 0; i < blocks.Count; i++)
            {
                var (id, handle) = blocks[i];
                if (SetClipboardData(id, handle) == 0) throw new IOException();
                blocks[i] = (id, 0); // Windows owns this allocation now.
            }
        }
        finally { foreach (var block in blocks) if (block.Handle != 0) GlobalFree(block.Handle); }
        fingerprint = hash;
    }

    public void Dispose()
    {
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        if (fileChannel != null) { fileChannel.FilesReceived -= OnGuestFiles; fileChannel.RevokeFiles(); }
        if (OwnsFileClipboard) OleSetClipboard(0);
        ReleaseFileObject();
        if (oleInitialized) OleUninitialize();
        Clipboard.ContentChanged -= OnHostChanged;
        channel.ClipboardAvailabilityChanged -= OnAvailability;
        channel.ClipboardReceived -= OnGuestChanged;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormatW(string name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int OpenClipboard(nint window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int CloseClipboard();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int EmptyClipboard();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int CountClipboardFormats();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int IsClipboardFormatAvailable(uint format);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial uint GetClipboardSequenceNumber();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint format);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint format, nint memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleInitialize(nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial void OleUninitialize();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleSetClipboard(nint dataObject);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleIsCurrentClipboard(nint dataObject);
}
