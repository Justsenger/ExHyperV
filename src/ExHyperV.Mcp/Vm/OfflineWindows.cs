using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Vm;

internal static partial class OfflineWindows
{
    internal static bool ValidVolume(string path) => Regex.IsMatch(path,
        @"^\\\\\?\\Volume\{[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}\}\\\z", RegexOptions.CultureInvariant);

    private static bool IsWindows(string volume)
    {
        if (!ValidVolume(volume)) return false;
        string current = volume;
        foreach (string component in new[] { "Windows", "System32", "config", "SYSTEM" })
        {
            current = Path.Combine(current, component);
            if (!Path.Exists(current) || (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return File.Exists(current);
    }

    internal static async Task<CallToolResult> RunAsync(GuestDisks disks, string path, string[]? features, CancellationToken token)
    {
        if (features != null && (features.Length is 0 or > 32 ||
            features.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 128 ||
                f.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))))
            return ToolReply.Error(L.Get("Access_InvalidArgs"));
        string file = disks.PathForWrite(path);
        using var pinned = HostDiskResource.PinImage(file);
        if (features != null) await disks.DemandUnusedLeafAsync(file, token);
        bool readOnly = features == null;
        var lease = await HostDiskService.MountVhdxAsync(file, readOnly, token);
        var completed = new List<object>();
        var volumes = new List<string>();
        var mount = lease.Result;
        ApiResponse? cleanup = null;
        bool success = false, restart = false, unmounted = true;
        string? folder = null;
        try
        {
            if (!mount.Success || !mount.CreatedByCall || mount.IsReadOnly != readOnly)
                throw new InvalidOperationException();
            var rows = await WmiApi.QueryCimAsync($"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber={mount.DiskNumber}",
                row => row["AccessPaths"] as string[] ?? [], WmiScope.Storage).WaitAsync(token);
            if (!rows.HasData) throw new InvalidOperationException();
            volumes.AddRange(rows.Data.SelectMany(paths => paths).Where(IsWindows).Distinct(StringComparer.OrdinalIgnoreCase));
            if (features != null)
            {
                if (volumes.Count != 1) throw new InvalidOperationException();
                // Driver servicing requires a DOS path. Never pass a host drive or an unverified directory to DISM.
                string directory = Path.Combine(InvocationJournal.StateDirectory, "offline-" + Guid.NewGuid().ToString("N")) + "\\";
                LocalFilePaths.EnsurePrivateDirectory(directory);
                if (!SetVolumeMountPointW(directory, volumes.Single()))
                {
                    Directory.Delete(directory);
                    throw new InvalidOperationException();
                }
                folder = directory;
                var native = new OfflineApi(folder, volumes.Single());
                foreach (string feature in features.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    var result = await DismApi.EnableFeatureWithResultAsync(feature, true, native);
                    restart |= result.Response.RequiresRestart;
                    completed.Add(new { feature, result.Response.Success, result.NativeCode, result.CloseCode,
                        result.ShutdownCode, result.ReloadRequired, result.Response.RequiresRestart, result.Response.Error });
                    if (!result.Response.Success) throw new InvalidOperationException();
                }
            }
            success = true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { success = false; }
        finally
        {
            if (folder != null)
            {
                unmounted = DeleteVolumeMountPointW(folder);
                if (unmounted)
                {
                    try { Directory.Delete(folder); }
                    catch (IOException) { unmounted = false; }
                    catch (UnauthorizedAccessException) { unmounted = false; }
                }
            }
            cleanup = await lease.ReleaseAsync();
        }
        bool timedOut = token.IsCancellationRequested;
        success &= unmounted && cleanup.Success && !timedOut;
        return ToolReply.Result(new { path = file, mount, windowsVolumes = volumes, features = completed, requiresRestart = restart,
            cleanup = new { success = unmounted && cleanup.Success, cleanup.Error, remainingPath = unmounted ? null : folder }, timedOut,
            errorKind = !unmounted || !cleanup.Success ? "CleanupRequired" : timedOut ? "Timeout" : success ? null : "OfflineOperationFailed",
            error = success ? null : L.Get(timedOut ? "Guest_Timeout" : "Offline_Failed") }, !success);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetVolumeMountPointW(string path, string volume);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteVolumeMountPointW(string path);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPointW(string path, [Out] char[] name, int length);

    // Only the mounted volume selected by disk number can be used as the DISM image.
    private sealed class OfflineApi(string directory, string volume) : DismApi.INativeApi
    {
        public int Initialize() => DismNativeMethods.DismInitialize(DismNativeMethods.DismLogLevel.DismLogErrorsWarningsInfo, null, null);
        public int OpenSession(out uint session)
        {
            var name = new char[128];
            if (!ValidVolume(volume) || !GetVolumeNameForVolumeMountPointW(directory, name, name.Length)
                || !new string(name).TrimEnd('\0').Equals(volume, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException();
            return DismNativeMethods.DismOpenSession(directory, null, null, out session);
        }
        public int EnableFeature(uint session, string feature, bool enableAll) => DismNativeMethods.DismEnableFeature(
            session, feature, null, DismNativeMethods.DismPackageIdentifier.DismPackageNone,
            true, null, 0, enableAll, nint.Zero, nint.Zero, nint.Zero);
        public int GetFeatureInfo(uint session, string feature, out nint info) => throw new NotSupportedException();
        public int AddPackage(uint session, string path, bool ignoreCheck, bool preventPending) => throw new NotSupportedException();
        public int DisableFeature(uint session, string feature, bool removePayload) => throw new NotSupportedException();
        public int Delete(nint info) => DismNativeMethods.DismDelete(info);
        public int CloseSession(uint session) => DismNativeMethods.DismCloseSession(session);
        public int Shutdown() => DismNativeMethods.DismShutdown();
    }
}
