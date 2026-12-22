using ExHyperV.Tools;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace ExHyperV.Services;

internal sealed class FreeRdpNative(bool enhanced) : IConsoleNativeBackend
{
    // Successful code modules stay loaded for the process; every connection owns and frees its contexts.
    private static readonly object ApiGate = new();
    private static NativeApi? loadedApi;
    private static NativeApi GetApi(string? cacheRoot = null)
    {
        // Publish only a complete load. LoadApi releases failed modules and file locks;
        // a later connection may retry after a temporary extraction/loading failure.
        lock (ApiGate) return loadedApi ??= LoadApi(cacheRoot);
    }
    public IConsoleNativeConnection Create(ConsoleConnectionOptions options, Action<uint, byte[], uint, uint> callback, Action<ConsoleFrame> frameCallback)
        => new Connection(GetApi(), options, enhanced, callback, frameCallback);

    internal static uint RunSelfTest() => GetApi(IsProcessElevated() ? null : AppContext.BaseDirectory).SelfTest();
    internal static uint RunGfxSelfTest() => GetApi(IsProcessElevated() ? null : AppContext.BaseDirectory).SelfTestGfxD3D11?.Invoke()
        ?? throw new MissingMethodException("exhv_selftest_gfx_d3d11");

    private sealed class Connection : IConsoleNativeConnection
    {
        private readonly NativeApi api;
        private readonly Callback callback;
        private readonly object gpuGate = new();
        private GpuCallback? gpuCallback;
        private Action? gpuAvailable;
        private nint handle;
        internal Connection(NativeApi api, ConsoleConnectionOptions options, bool enhanced, Action<uint, byte[], uint, uint> receiver, Action<ConsoleFrame> frameReceiver)
        {
            this.api = api;
            callback = (kind, data, length, a, b, _) =>
            {
                try
                {
                    if (kind == 7)
                    {
                        DeliverFrame(api, data, length, a, b, frameReceiver);
                        return;
                    }
                    uint limit = kind == 9 ? (uint)ConsolePayload.MaxAudioPacketBytes
                        : kind == 11 ? 1024u * 1024u
                        : ConsolePayload.MaxClipboardBytes;
                    if (kind == 3 || length > limit || (length != 0 && data == 0)) return;
                    byte[] copy = length == 0 ? [] : new byte[checked((int)length)];
                    if (length != 0) Marshal.Copy(data, copy, 0, copy.Length);
                    receiver(kind, copy, a, b);
                }
                catch (Exception diagnosticError) { CoreDiagnostics.Report("NativeCallbackFailed", error: diagnosticError); }
            };
            uint modeFlags = 0u;
            if (enhanced)
            {
                modeFlags |= 1u;
                if (!options.RedirectClipboard) modeFlags |= 2u;
                if (!options.RedirectAudioOutput) modeFlags |= 4u;
                if (!options.RedirectAudioInput) modeFlags |= 8u;
                modeFlags |= ((uint)options.EnhancedQuality & 3u) << 4;
            }
            handle = api.Create(options.VmId.ToString("D"), modeFlags,
                (uint)options.Width, (uint)options.Height, options.DesktopScale,
                (uint)Math.Ceiling(options.ConnectTimeout.TotalMilliseconds), callback, 0);
            if (handle == 0) throw new InvalidOperationException("FreeRDP could not initialize the console connection.");
        }
        public uint Run()
        {
            nint h = Volatile.Read(ref handle);
            return h != 0 ? api.Run(h) : 0u;
        }
        public void Stop()
        {
            lock (gpuGate)
            {
                nint h = Volatile.Read(ref handle);
                if (h != 0) api.Stop(h);
            }
        }
        public ConsoleFrame? CaptureFrame()
        {
            nint descriptor;
            lock (gpuGate)
            {
                nint h = Volatile.Read(ref handle);
                if (h == 0) return null;
                descriptor = api.CaptureFrame(h);
            }
            if (descriptor == 0) return null;
            try
            {
                var info = Marshal.PtrToStructure<FrameDescriptor>(descriptor);
                ConsoleFrame? result = null;
                DeliverFrame(api, descriptor, info.Size, info.Width, info.Height, frame => result = frame.Retain());
                return result;
            }
            finally { api.FrameRelease(descriptor); }
        }
        public unsafe bool Send(uint kind, ReadOnlySpan<byte> payload)
        {
            lock (gpuGate)
            {
                nint h = Volatile.Read(ref handle);
                if (h == 0) return false;
                fixed (byte* data = payload) return api.Send(h, kind, (nint)data, (uint)payload.Length) != 0;
            }
        }
        public uint GfxCodecMask
        {
            get
            {
                lock (gpuGate)
                {
                    nint h = Volatile.Read(ref handle);
                    return h != 0 && api.GfxCodecMask is { } probe ? probe(h) : 0u;
                }
            }
        }
        public bool SupportsGpu
        {
            get
            {
                lock (gpuGate)
                {
                    nint h = Volatile.Read(ref handle);
                    return h != 0 && api.IsGfxD3D11 is { } probe && probe(h) != 0;
                }
            }
        }
        public bool OpenGpu(Action available)
        {
            lock (gpuGate)
            {
                nint h = Volatile.Read(ref handle);
                if (h == 0 || api.GpuOpen is null || api.IsGfxD3D11 is null || api.IsGfxD3D11(h) == 0) return false;
                Volatile.Write(ref gpuAvailable, available);
                gpuCallback ??= _ =>
                {
                    var listener = Volatile.Read(ref gpuAvailable);
                    if (listener is null) return;
                    try { listener(); }
                    catch (Exception diagnosticError) { CoreDiagnostics.Report("NativeGpuCallbackFailed", error: diagnosticError); }
                };
                return api.GpuOpen(h, gpuCallback, 0) != 0;
            }
        }
        public void CloseGpu()
        {
            lock (gpuGate)
            {
                Volatile.Write(ref gpuAvailable, null);
                nint h = Volatile.Read(ref handle);
                if (h != 0) api.GpuClose?.Invoke(h);
            }
        }
        public (long AdapterLuid, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Texture, ulong ReadKey, ulong ReturnKey)? TakeGpuLatest()
        {
            lock (gpuGate)
            {
                nint h = Volatile.Read(ref handle);
                if (h == 0 || api.GpuTakeLatest is null) return null;
                if (api.GpuTakeLatest(h, 1u, (uint)Marshal.SizeOf<NativeGpuFrameDescriptor>(), out var gf) == 0 || gf.TextureHandle == 0)
                    return null;
                var texHandle = new SafeFileHandle(gf.TextureHandle, ownsHandle: true);
                ulong slotDims = ((ulong)(ushort)gf.Slot) | ((ulong)gf.Width << 16) | ((ulong)gf.Height << 32);
                return (gf.AdapterLuid, gf.Epoch, checked((long)gf.Sequence), slotDims, texHandle, gf.ReadKey, gf.ReturnKey);
            }
        }
        public ulong RequestGpuCpu()
        {
            lock (gpuGate)
            {
                nint h = Volatile.Read(ref handle);
                return (h != 0 && api.GpuRequestCpu is not null) ? api.GpuRequestCpu(h) : 0;
            }
        }
        public void Dispose()
        {
            lock (gpuGate)
            {
                Volatile.Write(ref gpuAvailable, null);
                nint owned = Interlocked.Exchange(ref handle, 0);
                if (owned != 0)
                {
                    api.GpuClose?.Invoke(owned);
                    api.Destroy(owned);
                }
            }
            GC.KeepAlive(callback);
            GC.KeepAlive(gpuCallback);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameDescriptor
    {
        internal uint Size, Width, Height, Stride, ByteLength, Flags;
        internal nint Pixels;
        internal ulong Sequence, BaseSequence;
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeGpuFrameDescriptor
    {
        internal uint Size, Slot;
        internal long AdapterLuid;
        internal ulong Epoch, Sequence;
        internal uint Width, Height, Flags, Reserved;
        internal ulong ReadKey, ReturnKey;
        internal nint TextureHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RegionDescriptor
    {
        internal ConsoleFrameUpdateKind Kind;
        internal uint DirtyCount, MoveCount, Reserved;
        internal nint Dirty, Moves;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly ConsoleFrameRegion Region => new(Left, Top, checked(Right - Left), checked(Bottom - Top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMove
    {
        internal int SourceX, SourceY;
        internal NativeRect Destination;
    }

    // SafeHandle pins each individual read even if a saved list outlives its frame.
    private sealed class RegionList<TNative, T>(NativeFrameHandle owner, nint address, int count, Func<TNative, T> convert)
        : IReadOnlyList<T> where TNative : unmanaged
    {
        public int Count => count;
        public unsafe T this[int index]
        {
            get
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)count);
                bool held = false;
                try
                {
                    owner.DangerousAddRef(ref held);
                    return convert(((TNative*)address)[index]);
                }
                finally { if (held) owner.DangerousRelease(); }
            }
        }
        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void DeliverFrame(NativeApi api, nint descriptor, uint length, uint width, uint height, Action<ConsoleFrame> receiver)
    {
        if (descriptor == 0 || length != 64) return;
        var frame = Marshal.PtrToStructure<FrameDescriptor>(descriptor);
        if (frame.Size != 64 || frame.Width != width || frame.Height != height || frame.Pixels == 0
            || width == 0 || height == 0 || width > 8192 || height > 8192 || frame.Stride != (ulong)width * 4
            || frame.ByteLength != (ulong)frame.Stride * height || frame.ByteLength > ConsolePayload.MaxFrameBytes
            || (frame.Flags & ~1u) != 0 || frame.Sequence == 0 || frame.Sequence > long.MaxValue || frame.BaseSequence >= frame.Sequence
            || frame.Left < 0 || frame.Top < 0 || frame.Right < frame.Left || frame.Bottom < frame.Top
            || frame.Right > width || frame.Bottom > height) return;
        if (api.FrameRetain(descriptor) == 0) return;
        NativeFrameHandle? owner = null;
        bool transferred = false;
        try
        {
            owner = new NativeFrameHandle(descriptor, api.FrameRelease);
            var envelope = new ConsoleFrameRegion(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
            using var lease = ReadFrame(api, owner, frame, envelope);
            if (lease == null) return;
            transferred = true;
            // Disjoint dirty rectangles can give the legacy reader a full-screen envelope.
            if (lease.Damage != envelope) return;
            receiver(lease);
        }
        finally
        {
            if (!transferred)
            {
                if (owner is not null) owner.Dispose();
                else api.FrameRelease(descriptor);
            }
        }
    }

    private static ConsoleFrame? ReadFrame(NativeApi api, NativeFrameHandle owner, FrameDescriptor frame, ConsoleFrameRegion envelope)
    {
        if (api.QueryRegions == null)
            return new((int)frame.Width, (int)frame.Height, (int)frame.Stride, frame.Pixels, (int)frame.ByteLength,
                owner, (long)frame.Sequence, (long)frame.BaseSequence, envelope, (frame.Flags & 1) != 0);

        if (api.QueryRegions(owner.DangerousGetHandle(), 1, (uint)Marshal.SizeOf<RegionDescriptor>(), out var regions) == 0
            || regions.Reserved != 0 || regions.DirtyCount > int.MaxValue / 16 || regions.MoveCount > int.MaxValue / 24
            || (regions.DirtyCount != 0 && regions.Dirty == 0) || (regions.MoveCount != 0 && regions.Moves == 0)) return null;

        IReadOnlyList<ConsoleFrameRegion> dirty = regions.DirtyCount == 0 ? [] :
            new RegionList<NativeRect, ConsoleFrameRegion>(owner, regions.Dirty, (int)regions.DirtyCount, static r => r.Region);
        IReadOnlyList<ConsoleFrameMove> moves = regions.MoveCount == 0 ? [] :
            new RegionList<NativeMove, ConsoleFrameMove>(owner, regions.Moves, (int)regions.MoveCount,
                static m => new(m.SourceX, m.SourceY, m.Destination.Region));
        return new((int)frame.Width, (int)frame.Height, (int)frame.Stride, frame.Pixels, (int)frame.ByteLength,
            owner, (long)frame.Sequence, (long)frame.BaseSequence, regions.Kind, dirty, moves);
    }

    internal static void RunFrameFixture(Action<ConsoleFrame> receiver)
    {
        var api = GetApi(IsProcessElevated() ? null : AppContext.BaseDirectory);
        Exception? failure = null;
        var fixture = api.FrameFixture ?? throw new EntryPointNotFoundException("The native frame fixture is missing.");
        uint result = fixture((_, data, length, width, height, _) =>
        {
            try { DeliverFrame(api, data, length, width, height, receiver); }
            catch (Exception error) { failure ??= error; }
        }, 0);
        if (result != 0 || failure != null) throw new InvalidDataException($"Frame fixture failed ({result}).", failure);
    }

    private sealed class NativeFrameHandle : SafeHandle
    {
        private readonly StopDelegate release;
        internal NativeFrameHandle(nint handle, StopDelegate release) : base(0, true)
        { this.release = release; SetHandle(handle); }
        public override bool IsInvalid => handle == 0;
        protected override bool ReleaseHandle() { release(handle); return true; }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Callback(uint kind, nint data, uint length, uint a, uint b, nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string vmId, uint enhanced, uint width, uint height, uint scale, uint timeout, Callback callback, nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint RunDelegate(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StopDelegate(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SendDelegate(nint handle, uint kind, nint data, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint SelfTestDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FrameRetainDelegate(nint frame);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CaptureFrameDelegate(nint connection);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int QueryRegionsDelegate(nint frame, uint version, uint size, out RegionDescriptor regions);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint FrameFixtureDelegate(Callback receiver, nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GpuCallback(nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GpuOpenDelegate(nint connection, GpuCallback? callback, nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GpuCloseDelegate(nint connection);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GpuTakeLatestDelegate(nint connection, uint version, uint size, out NativeGpuFrameDescriptor descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong GpuRequestCpuDelegate(nint connection);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IsGfxD3D11Delegate(nint connection);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint GfxCodecMaskDelegate(nint connection);

    private sealed class NativeApi(nint module, List<FileStream> locks)
    {
        // Keep the verified files open for the same lifetime as the loaded module, including its dependencies.
        private readonly List<FileStream> artifactLocks = locks;
        internal readonly CreateDelegate Create = Export<CreateDelegate>(module, "exhv_create");
        internal readonly RunDelegate Run = Export<RunDelegate>(module, "exhv_run");
        internal readonly StopDelegate Stop = Export<StopDelegate>(module, "exhv_stop");
        internal readonly StopDelegate Destroy = Export<StopDelegate>(module, "exhv_destroy");
        internal readonly SendDelegate Send = Export<SendDelegate>(module, "exhv_send");
        internal readonly SelfTestDelegate SelfTest = Export<SelfTestDelegate>(module, "exhv_selftest");
        internal readonly FrameRetainDelegate FrameRetain = Export<FrameRetainDelegate>(module, "exhv_frame_retain");
        internal readonly StopDelegate FrameRelease = Export<StopDelegate>(module, "exhv_frame_release");
        internal readonly CaptureFrameDelegate CaptureFrame = Export<CaptureFrameDelegate>(module, "exhv_capture_frame");
        internal readonly QueryRegionsDelegate? QueryRegions = Optional<QueryRegionsDelegate>(module, "exhv_frame_query_regions");
        internal readonly FrameFixtureDelegate? FrameFixture = Optional<FrameFixtureDelegate>(module, "exhv_selftest_frames");
        internal readonly GpuOpenDelegate? GpuOpen = Optional<GpuOpenDelegate>(module, "exhv_gpu_open");
        internal readonly GpuCloseDelegate? GpuClose = Optional<GpuCloseDelegate>(module, "exhv_gpu_close");
        internal readonly GpuTakeLatestDelegate? GpuTakeLatest = Optional<GpuTakeLatestDelegate>(module, "exhv_gpu_take_latest");
        internal readonly GpuRequestCpuDelegate? GpuRequestCpu = Optional<GpuRequestCpuDelegate>(module, "exhv_gpu_request_cpu");
        internal readonly IsGfxD3D11Delegate? IsGfxD3D11 = Optional<IsGfxD3D11Delegate>(module, "exhv_is_gfx_d3d11");
        internal readonly GfxCodecMaskDelegate? GfxCodecMask = Optional<GfxCodecMaskDelegate>(module, "exhv_gfx_codec_mask");
        internal readonly SelfTestDelegate? SelfTestGfxD3D11 = Optional<SelfTestDelegate>(module, "exhv_selftest_gfx_d3d11");
        private static T? Optional<T>(nint module, string name) where T : Delegate
            => NativeLibrary.TryGetExport(module, name, out var address) ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;
        private static T Export<T>(nint module, string name) where T : Delegate
            => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
    }

    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const int TokenElevationInfoClass = 20;
    private static readonly SecurityIdentifier TrustedInstallerSid = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    internal static bool IsProcessElevated()
    {
        if (GetTokenInformation((nint)(-4), TokenElevationInfoClass, out uint elevated, sizeof(uint), out _) && elevated != 0)
            return true;
        using var identity = WindowsIdentity.GetCurrent();
        return identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static string ResolveDefaultCacheRoot(bool elevated)
    {
        if (elevated)
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrWhiteSpace(programFiles))
                throw new InvalidOperationException("Cannot resolve Program Files for the elevated native console cache.");
            string full = Path.GetFullPath(programFiles);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData) && IsSameOrUnder(full, Path.GetFullPath(localAppData)))
                throw new UnauthorizedAccessException("Elevated native console cache cannot reside under LocalApplicationData.");
            if (IsSameOrUnder(full, Path.GetFullPath(Path.GetTempPath())))
                throw new UnauthorizedAccessException("Elevated native console cache cannot reside under the user temporary directory.");
            return full;
        }

        string userCache = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(userCache))
            throw new InvalidOperationException("Cannot resolve LocalApplicationData for the native console cache.");
        return Path.GetFullPath(userCache);
    }

    private static NativeApi LoadApi(string? cacheRoot)
    {
        string rid = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "win-arm64",
            Architecture.X64 => "win-x64",
            _ => throw new PlatformNotSupportedException("The FreeRDP console supports Windows ARM64 and x64.")
        };
        bool elevated = IsProcessElevated();
        if (string.IsNullOrWhiteSpace(cacheRoot))
        {
            string bundledDirectory = GetBundledDirectory();
            if (File.Exists(Path.Combine(bundledDirectory, "ExHyperV.FreeRdp.dll")))
            {
                try
                {
                    return LoadFromBundledDirectory(bundledDirectory, elevated);
                }
                catch (UnauthorizedAccessException) when (elevated && HasEmbeddedConsolePackage(rid))
                {
                    // Elevated developer/debug runs inside a user-writable build folder fall back
                    // to the admin-protected Program Files cache when an embedded archive is present.
                }
            }
        }
        using var resource = OpenConsolePackage(rid);
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        string identity = Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length))));
        using var mutex = CreateCacheMutex(identity, elevated);
        bool acquired = false;
        var locks = new List<FileStream>();
        SafeFileHandle? folderPin = null;
        nint module = 0;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException("Timed out preparing the native console package.");
            bytes.Position = 0;
            var staged = StagePackageCore(bytes, cacheRoot, rid, identity, elevated);
            folderPin = staged.FolderPin;
            locks = staged.Locks;
            VerifyLoadedDependencies(locks, staged.FinalPaths);
            // Absolute directory search avoids changing the application's PATH or DLL search policy.
            module = LoadLibraryExW(Path.Combine(staged.Folder, "ExHyperV.FreeRdp.dll"), 0, 0x100 | 0x1000);
            if (module == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to load the FreeRDP console libraries.");
            VerifyLoadedDependencies(locks, staged.FinalPaths);
            return new NativeApi(module, locks);
        }
        catch
        {
            if (module != 0) NativeLibrary.Free(module);
            foreach (var file in locks) file.Dispose();
            throw;
        }
        finally
        {
            folderPin?.Dispose();
            if (acquired) mutex.ReleaseMutex();
        }
    }

    internal static string GetBundledDirectory(string? baseDirectory = null) =>
        Path.Combine(string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory, "native", "freerdp");

    private static NativeApi LoadFromBundledDirectory(string directory, bool elevated)
    {
        var verified = VerifyBundledDirectoryCore(directory, elevated);
        nint module = 0;
        try
        {
            VerifyLoadedDependencies(verified.Locks, verified.FinalPaths);
            module = LoadLibraryExW(Path.Combine(verified.Folder, "ExHyperV.FreeRdp.dll"), 0, 0x100 | 0x1000);
            if (module == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to load the FreeRDP console libraries.");
            VerifyLoadedDependencies(verified.Locks, verified.FinalPaths);
            return new NativeApi(module, verified.Locks);
        }
        catch
        {
            if (module != 0) NativeLibrary.Free(module);
            foreach (var file in verified.Locks) file.Dispose();
            throw;
        }
        finally
        {
            verified.FolderPin.Dispose();
        }
    }

    internal static (string Folder, SafeFileHandle FolderPin, List<FileStream> Locks, Dictionary<string, string> FinalPaths) VerifyBundledDirectoryCore(
        string directory, bool elevated)
    {
        string fullDir = Path.GetFullPath(directory);
        EnsureNoReparseAncestors(fullDir);
        if (elevated)
            VerifyAdminOnlyDirectory(fullDir, requireProtectedDacl: false);

        SafeFileHandle folderPin = OpenDirectoryNoReparse(fullDir);
        var locks = new List<FileStream>();
        try
        {
            string folderFinal = GetFinalPathByHandle(folderPin);
            string folderPrefix = folderFinal.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string manifestPath = Path.Combine(fullDir, "sha256.json");
            Dictionary<string, byte[]> expectedDlls;
            using (var manifestHandle = OpenVerifiedRegularFile(manifestPath, FileShare.Read))
            {
                string manifestFinal = GetFinalPathByHandle(manifestHandle);
                if (!manifestFinal.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("Bundled native manifest escaped the verified directory.");
                using var manifestStream = new FileStream(manifestHandle, FileAccess.Read);
                if (manifestStream.Length is <= 0 or > 256 * 1024)
                    throw new InvalidDataException("Invalid bundled native manifest size.");
                expectedDlls = ParseManifestHashes(manifestStream);
            }

            if (!expectedDlls.ContainsKey("ExHyperV.FreeRdp.dll"))
                throw new InvalidDataException("Bundled native manifest is missing ExHyperV.FreeRdp.dll.");

            foreach (string entry in Directory.EnumerateFileSystemEntries(fullDir))
            {
                if (Directory.Exists(entry))
                    throw new UnauthorizedAccessException($"Unexpected directory '{Path.GetFileName(entry)}' in bundled native console directory.");
                string name = Path.GetFileName(entry);
                if (!IsSafeFlatFileName(name))
                    throw new UnauthorizedAccessException($"Invalid entry '{name}' in bundled native console directory.");
                if (expectedDlls.ContainsKey(name))
                    continue;
                if (name.Equals("sha256.json", StringComparison.OrdinalIgnoreCase)
                    || (name.StartsWith("LICENSE-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
                    continue;
                throw new UnauthorizedAccessException($"Unexpected file '{name}' in bundled native console directory.");
            }

            var finalPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (dllName, expectedHash) in expectedDlls)
            {
                string path = Path.Combine(fullDir, dllName);
                var handle = OpenVerifiedRegularFile(path, FileShare.Read);
                FileStream? stream = null;
                try
                {
                    string fileFinal = GetFinalPathByHandle(handle);
                    if (!fileFinal.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                        throw new UnauthorizedAccessException($"Bundled native file '{dllName}' escaped the verified directory.");
                    stream = new FileStream(handle, FileAccess.Read);
                    byte[] actualHash = SHA256.HashData(stream);
                    if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
                        throw new InvalidDataException($"Integrity check failed for bundled native library '{dllName}'.");
                    locks.Add(stream);
                    finalPaths[dllName] = fileFinal;
                    stream = null;
                }
                finally
                {
                    if (stream != null) stream.Dispose();
                    else if (!locks.Any(l => ReferenceEquals(l.SafeFileHandle, handle))) handle.Dispose();
                }
            }

            return (fullDir, folderPin, locks, finalPaths);
        }
        catch
        {
            foreach (var l in locks) l.Dispose();
            folderPin.Dispose();
            throw;
        }
    }

    private static bool IsSafeFlatFileName(string name) =>
        !string.IsNullOrEmpty(name)
        && name != "."
        && name != ".."
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static Dictionary<string, byte[]> ParseManifestHashes(Stream manifestStream)
    {
        using var doc = JsonDocument.Parse(manifestStream);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Bundled native manifest must be a JSON object.");
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            string name = prop.Name;
            if (!IsSafeFlatFileName(name) || !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid library entry '{name}' in bundled native manifest.");
            if (prop.Value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"Invalid hash value for '{name}' in bundled native manifest.");
            string? hex = prop.Value.GetString();
            if (string.IsNullOrWhiteSpace(hex) || hex.Length != 64)
                throw new InvalidDataException($"Invalid SHA-256 hash length for '{name}' in bundled native manifest.");
            byte[] hash;
            try { hash = Convert.FromHexString(hex); }
            catch (FormatException ex) { throw new InvalidDataException($"Invalid SHA-256 hex for '{name}' in bundled native manifest.", ex); }
            if (!result.TryAdd(name, hash))
                throw new InvalidDataException($"Duplicate library entry '{name}' in bundled native manifest.");
        }
        return result;
    }

    internal static (string Folder, SafeFileHandle FolderPin, List<FileStream> Locks, Dictionary<string, string> FinalPaths) StagePackageCore(
        Stream packageBytes, string? cacheRoot, string rid, string identity, bool elevated)
    {
        string baseRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? ResolveDefaultCacheRoot(elevated)
            : Path.GetFullPath(cacheRoot);
        EnsureNoReparseAncestors(baseRoot);
        if (elevated)
            VerifyAdminOnlyDirectory(baseRoot, requireProtectedDacl: false);

        string folder = PrepareCacheHierarchy(baseRoot, rid, identity, elevated);
        SafeFileHandle folderPin = OpenDirectoryNoReparse(folder);
        var locks = new List<FileStream>();
        try
        {
            string folderFinal = GetFinalPathByHandle(folderPin);
            string folderPrefix = folderFinal.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            packageBytes.Position = 0;
            using var archive = new ZipArchive(packageBytes, ZipArchiveMode.Read, leaveOpen: true);
            var expectedEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (entry.Name != entry.FullName || !expectedEntries.TryAdd(entry.Name, entry) || entry.Length > 32 * 1024 * 1024
                    || !entry.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
                    throw new InvalidDataException("Invalid native console package entry.");
            }
            if (!expectedEntries.ContainsKey("ExHyperV.FreeRdp.dll"))
                throw new InvalidDataException("The native console library is missing.");

            PurgeUnexpectedEntries(folder, expectedEntries.Keys);

            var finalPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (entryName, entry) in expectedEntries)
            {
                string path = Path.Combine(folder, entryName);
                using var source = entry.Open();
                using var content = new MemoryStream();
                source.CopyTo(content);
                byte[] expected = SHA256.HashData(content.GetBuffer().AsSpan(0, checked((int)content.Length)));
                bool matches = false;
                if (File.Exists(path))
                {
                    if (TryOpenVerifiedRegularFile(path, out var existingHandle))
                    {
                        using var existing = new FileStream(existingHandle, FileAccess.Read);
                        matches = CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(existing));
                    }
                    else
                    {
                        DeleteUnlinkedEntry(path);
                    }
                }
                if (!matches)
                {
                    string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        using (var tempHandle = CreateNewRegularFile(temporary))
                        using (var output = new FileStream(tempHandle, FileAccess.Write))
                        {
                            content.Position = 0;
                            content.CopyTo(output);
                            output.Flush(true);
                        }
                        if (File.Exists(path)) DeleteUnlinkedEntry(path);
                        File.Move(temporary, path, overwrite: false);
                    }
                    finally
                    {
                        if (File.Exists(temporary))
                        {
                            try { DeleteUnlinkedEntry(temporary); } catch { }
                        }
                    }
                }
                if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var lockedHandle = OpenVerifiedRegularFile(path, FileShare.Read);
                    var locked = new FileStream(lockedHandle, FileAccess.Read);
                    locks.Add(locked);
                    string finalPath = GetFinalPathByHandle(locked.SafeFileHandle);
                    if (!finalPath.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(finalPath, Path.Combine(folderFinal, entryName), StringComparison.OrdinalIgnoreCase))
                        throw new UnauthorizedAccessException("Native console library path escaped the verified cache directory.");
                    if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(locked)))
                        throw new InvalidDataException("Native console library verification failed.");
                    finalPaths[entryName] = finalPath;
                }
            }

            VerifyNoExtraEntriesRemain(folder, expectedEntries.Keys);
            return (folder, folderPin, locks, finalPaths);
        }
        catch
        {
            foreach (var file in locks) file.Dispose();
            folderPin.Dispose();
            throw;
        }
    }

    internal static DirectorySecurity CreateAdminOnlyDirectorySecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.SetOwner(admins);
        foreach (var sid in new[] { system, admins })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }
        return security;
    }

    private static Mutex CreateCacheMutex(string identity, bool elevated)
    {
        if (!elevated)
            return new Mutex(false, @"Local\ExHyperV.ConsoleNative." + identity);

        var security = new MutexSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.AddAccessRule(new MutexAccessRule(system, MutexRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(admins, MutexRights.FullControl, AccessControlType.Allow));
        try
        {
            return MutexAcl.Create(false, @"Global\ExHyperV.ConsoleNative." + identity, out _, security);
        }
        catch (UnauthorizedAccessException)
        {
            return MutexAcl.Create(false, @"Local\ExHyperV.ConsoleNative." + identity, out _, security);
        }
    }

    private static string PrepareCacheHierarchy(string baseRoot, string rid, string identity, bool elevated)
    {
        string current = baseRoot;
        string[] segments = ["ExHyperV", "console-native", rid, identity];
        DirectorySecurity? adminAcl = elevated ? CreateAdminOnlyDirectorySecurity() : null;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (elevated)
            {
                bool existed = Directory.Exists(current);
                if (!existed)
                    FileSystemAclExtensions.CreateDirectory(adminAcl!, current);
                // Top-level ExHyperV under Program Files may already exist from Inno Setup with inherited Program Files ACLs.
                bool requireProtected = i >= 1;
                VerifyAdminOnlyDirectory(current, requireProtectedDacl: false);
                if (requireProtected)
                {
                    var dirInfo = new DirectoryInfo(current);
                    var existingAcl = dirInfo.GetAccessControl(AccessControlSections.Access);
                    if (!existingAcl.AreAccessRulesProtected)
                        dirInfo.SetAccessControl(adminAcl!);
                    VerifyAdminOnlyDirectory(current, requireProtectedDacl: true);
                }
            }
            else
            {
                Directory.CreateDirectory(current);
                using var handle = OpenDirectoryNoReparse(current);
            }
        }
        return current;
    }

    private static void PurgeUnexpectedEntries(string folder, ICollection<string> allowedNames)
    {
        var allowed = allowedNames as HashSet<string> ?? new HashSet<string>(allowedNames, StringComparer.OrdinalIgnoreCase);
        foreach (string subDir in Directory.EnumerateDirectories(folder))
        {
            try
            {
                var attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(subDir, recursive: false);
                else
                    Directory.Delete(subDir, recursive: true);
            }
            catch (Exception ex)
            {
                throw new UnauthorizedAccessException($"Unable to remove unexpected directory '{Path.GetFileName(subDir)}' in native console cache.", ex);
            }
        }

        foreach (string existingFile in Directory.EnumerateFiles(folder))
        {
            string name = Path.GetFileName(existingFile);
            if (allowed.Contains(name)) continue;
            try
            {
                DeleteUnlinkedEntry(existingFile);
            }
            catch (Exception ex)
            {
                throw new UnauthorizedAccessException($"Unable to remove unexpected file '{name}' in native console cache.", ex);
            }
        }
    }

    private static void VerifyNoExtraEntriesRemain(string folder, ICollection<string> allowedNames)
    {
        var allowed = allowedNames as HashSet<string> ?? new HashSet<string>(allowedNames, StringComparer.OrdinalIgnoreCase);
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
        {
            string name = Path.GetFileName(entry);
            if (!allowed.Contains(name) || Directory.Exists(entry))
                throw new UnauthorizedAccessException($"Unexpected entry '{name}' remained in native console cache.");
        }
    }

    private static void DeleteUnlinkedEntry(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0 && (attrs & FileAttributes.ReparsePoint) == 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch (FileNotFoundException) { return; }
        if (!DeleteFileW(path))
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 2 /* ERROR_FILE_NOT_FOUND */)
                throw new Win32Exception(err);
        }
    }

    private static void EnsureNoReparseAncestors(string fullPath)
    {
        string normalized = Path.GetFullPath(fullPath);
        int rootLen = Path.GetPathRoot(normalized)?.Length ?? 0;
        if (rootLen > 0)
        {
            string driveRoot = normalized[..rootLen];
            if (Directory.Exists(driveRoot) && (File.GetAttributes(driveRoot) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Reparse point rejected on drive root '{driveRoot}'.");
        }
        int start = rootLen;
        while (start < normalized.Length)
        {
            int end = normalized.IndexOf(Path.DirectorySeparatorChar, start);
            string prefix = end < 0 ? normalized : normalized[..end];
            try
            {
                if ((File.GetAttributes(prefix) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException($"Reparse point rejected on cache ancestor '{prefix}'.");
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
            if (end < 0) break;
            start = end + 1;
        }
    }

    internal static void VerifyAdminOnlyDirectory(string directoryPath, bool requireProtectedDacl)
    {
        using var handle = OpenDirectoryNoReparse(directoryPath);
        uint err = GetSecurityInfo(handle, 1 /* SE_FILE_OBJECT */, 5u /* OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION */,
            out _, out _, out _, out _, out nint sd);
        if (err != 0 || sd == 0)
            throw new UnauthorizedAccessException("Unable to inspect native console cache directory security descriptor.");
        DirectorySecurity acl;
        try
        {
            uint len = GetSecurityDescriptorLength(sd);
            byte[] binary = new byte[len];
            Marshal.Copy(sd, binary, 0, checked((int)len));
            acl = new DirectorySecurity();
            acl.SetSecurityDescriptorBinaryForm(binary);
        }
        finally
        {
            LocalFree(sd);
        }

        if (requireProtectedDacl && !acl.AreAccessRulesProtected)
            throw new UnauthorizedAccessException("Elevated native console cache directory must disable inherited ACLs.");

        var owner = acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null || !IsAdminTrustedSid(owner))
            throw new UnauthorizedAccessException("Elevated native console cache directory has an untrusted owner.");

        const FileSystemRights UnsafeWriteRights =
            FileSystemRights.Write | FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories |
            FileSystemRights.AppendData | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

        foreach (FileSystemAccessRule rule in acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if ((rule.FileSystemRights & UnsafeWriteRights) == 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0 && sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid))
                continue;
            if (!IsAdminTrustedSid(sid))
                throw new UnauthorizedAccessException("Elevated native console cache directory grants write access to a non-administrative principal.");
        }
    }

    private static bool IsAdminTrustedSid(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
        sid.Equals(TrustedInstallerSid);

    private static bool IsSameOrUnder(string candidate, string parent)
    {
        string rel = Path.GetRelativePath(parent, candidate);
        return rel == "." || (!Path.IsPathRooted(rel) && rel != ".." && !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static SafeFileHandle OpenDirectoryNoReparse(string path)
    {
        var handle = CreateFileW(path, GenericRead, FileShare.ReadWrite, 0, FileMode.Open,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint, 0);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new UnauthorizedAccessException($"Cannot open cache directory '{path}' ({err}).");
        }
        try
        {
            if (!GetFileInformationByHandle(handle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0
                || (info.FileAttributes & (uint)FileAttributes.Directory) == 0)
                throw new UnauthorizedAccessException($"Cache directory '{path}' is a reparse point or not a directory.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static bool TryOpenVerifiedRegularFile(string path, out SafeFileHandle handle)
    {
        handle = CreateFileW(path, GenericRead, FileShare.Read, 0, FileMode.Open, FileFlagOpenReparsePoint, 0);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return false;
        }
        if (!GetFileInformationByHandle(handle, out var info)
            || (info.FileAttributes & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Directory)) != 0
            || info.NumberOfLinks != 1)
        {
            handle.Dispose();
            return false;
        }
        return true;
    }

    private static SafeFileHandle OpenVerifiedRegularFile(string path, FileShare share)
    {
        var handle = CreateFileW(path, GenericRead, share, 0, FileMode.Open, FileFlagOpenReparsePoint, 0);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(err);
        }
        try
        {
            if (!GetFileInformationByHandle(handle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.FileAttributes & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Directory)) != 0
                || info.NumberOfLinks != 1)
                throw new UnauthorizedAccessException($"Rejected link or non-regular file '{Path.GetFileName(path)}' in native console cache.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle CreateNewRegularFile(string path)
    {
        var handle = CreateFileW(path, GenericWrite, FileShare.None, 0, FileMode.CreateNew, FileFlagOpenReparsePoint, 0);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(err);
        }
        return handle;
    }

    private static string GetFinalPathByHandle(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(32768);
        uint len = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (len == 0 || len >= buffer.Capacity)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return NormalizeDosPath(buffer.ToString());
    }

    private static string NormalizeDosPath(string rawPath)
    {
        if (rawPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + rawPath[8..];
        if (rawPath.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            return rawPath[4..];
        return Path.GetFullPath(rawPath);
    }

    private static bool HasEmbeddedConsolePackage(string rid)
    {
        string name = $"ExHyperV.ConsoleNative.{rid}.zip";
        var core = typeof(FreeRdpNative).Assembly;
        return core.GetManifestResourceInfo(name + ".br") != null
            || core.GetManifestResourceInfo(name) != null;
    }

    private static Stream OpenConsolePackage(string rid)
    {
        string name = $"ExHyperV.ConsoleNative.{rid}.zip";
        var core = typeof(FreeRdpNative).Assembly;
        if (core.GetManifestResourceStream(name + ".br") is { } packed)
            return new BrotliStream(packed, CompressionMode.Decompress);
        if (core.GetManifestResourceStream(name) is { } portable) return portable;
        throw new FileNotFoundException($"The {rid} native console package was not included in this build.");
    }

    private static void VerifyLoadedDependencies(IEnumerable<FileStream> files, IReadOnlyDictionary<string, string> expectedFinalPaths)
    {
        foreach (var file in files)
        {
            string fileName = Path.GetFileName(file.Name);
            nint loaded = GetModuleHandleW(fileName);
            if (loaded == 0) continue;
            var path = new StringBuilder(32768);
            uint length = GetModuleFileNameW(loaded, path, (uint)path.Capacity);
            if (length == 0 || length >= path.Capacity || !expectedFinalPaths.TryGetValue(fileName, out string? expectedFinal))
                throw new InvalidOperationException($"Unable to verify loaded module path for {fileName}.");
            using var loadedHandle = OpenVerifiedRegularFile(NormalizeDosPath(path.ToString()), FileShare.ReadWrite);
            string loadedFinal = GetFinalPathByHandle(loadedHandle);
            if (!loadedFinal.Equals(expectedFinal, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Another version of {fileName} is already loaded in this process. The console requires its bundled native libraries.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInfo
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetModuleFileNameW(nint module, StringBuilder path, uint capacity);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, FileShare dwShareMode, nint lpSecurityAttributes, FileMode dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInfo lpFileInformation);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFileW(string lpFileName);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint tokenHandle, int tokenInformationClass, out uint tokenInformation, uint tokenInformationLength, out uint returnLength);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int objectType, uint securityInfo, out nint ppsidOwner, out nint ppsidGroup, out nint ppDacl, out nint ppSacl, out nint ppSecurityDescriptor);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern uint GetSecurityDescriptorLength(nint pSecurityDescriptor);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint hMem);
}
