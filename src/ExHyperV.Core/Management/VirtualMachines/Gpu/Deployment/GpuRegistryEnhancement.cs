using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Tools;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

internal enum GpuRegistryApplyStatus
{
    Applied,
    SkippedOrPartialWarning,
    HiveStillMounted
}

internal sealed record GpuRegistryApplyOutcome(
    GpuRegistryApplyStatus Status,
    string MountKey,
    string HivePath,
    string? UnloadError = null);

internal sealed class OfflineHiveStillMountedException(string message, Exception? innerException = null)
    : IOException(message, innerException);

// 来宾注册表仅用于 GPU 环境增强，边界异常直接上抛，卸载失败必须进入清理保护。
internal static class GpuRegistryEnhancement
{
    internal static GpuRegistryApplyOutcome Apply(
        string hivePath,
        string mountKey,
        Action<RegistryKey> edit,
        Action<string> reportWarning,
        Action<GpuRegistryApplyOutcome>? onHiveStillMounted = null,
        Action<string, Exception?>? onDiagnostic = null)
    {
        bool hadWarning = false;
        void Warn(string stage, string stageCode, string details, Exception? error = null)
        {
            hadWarning = true;
            try
            {
                onDiagnostic?.Invoke(stageCode, error);
            }
            catch (Exception diagnosticError)
            {
                CoreDiagnostics.Report("WarningObserverFailed", error: diagnosticError);
            }
            try
            {
                reportWarning(SR.Gpu_RegistryEnhancementWarningDetail(stage,mountKey,hivePath,details));
            }
            catch (Exception diagnosticError)
            {
                CoreDiagnostics.Report("WarningObserverFailed", error: diagnosticError);
            }
        }

        string hiveName = Path.GetFileName(hivePath);
        if (!File.Exists(hivePath))
        {
            Warn(SR.Gpu_OfflineRegistryNotLoaded, "missing_hive", SR.Gpu_OfflineRegistryFileNotFound(hiveName));
            return new GpuRegistryApplyOutcome(GpuRegistryApplyStatus.SkippedOrPartialWarning, mountKey, hivePath);
        }

        string? unloadFailure = null;
        try
        {
            // TemporaryPrivileges 不传递 AsyncLocal，写入材料和警告接收者由调用方显式捕获。
            TemporaryPrivileges.Run(["SeBackupPrivilege", "SeRestorePrivilege"], () =>
            {
                bool loaded = false;
                string stage = SR.Gpu_OfflineRegistryLoadFailed;
                string stageCode = "load_failed";
                try
                {
                    var load = Win32Api.LoadHive(mountKey, hivePath);
                    if (!load.Success)
                    {
                        Warn(stage, stageCode, SR.Gpu_RegistryStatusDetailFormat(load.Error,load.ErrorSource,load.Code), load.Exception);
                        return 0;
                    }

                    loaded = true;
                    stage = SR.Gpu_OfflineRegistryOpenFailed;
                    stageCode = "open_failed";
                    using (var root = Registry.LocalMachine.OpenSubKey(mountKey, writable: true)
                        ?? throw new IOException(SR.Gpu_LoadedOfflineRegistryOpenFailed))
                    {
                        SafeOfflineRegistry.EnsureKeyInsideMountedHive(root.Handle, mountKey, mountKey);
                        stage = SR.Gpu_OfflineRegistryWriteFailed;
                        stageCode = "write_failed";
                        try
                        {
                            edit(root);
                            root.Flush();
                        }
                        catch (Exception error) when (!GuestVolumeBoundaryException.IsBoundaryFailure(error))
                        {
                            Warn(stage, stageCode, error.Message, error);
                        }

                        stage = SR.Gpu_RegistryKeyHandleCloseFailed;
                        stageCode = "close_failed";
                    }
                }
                catch (Exception error) when (!GuestVolumeBoundaryException.IsBoundaryFailure(error))
                {
                    Warn(stage, stageCode, error.Message, error);
                }
                finally
                {
                    if (loaded)
                    {
                        try
                        {
                            var unload = Win32Api.UnloadHive(mountKey);
                            if (!unload.Success)
                            {
                                GC.Collect();
                                GC.WaitForPendingFinalizers();
                                unload = Win32Api.UnloadHive(mountKey);
                            }

                            if (!unload.Success)
                            {
                                unloadFailure = SR.Gpu_RegistryStatusDetailFormat(unload.Error,unload.ErrorSource,unload.Code);
                                Warn(SR.Gpu_OfflineRegistryUnloadLeftoverMount, "unload_failed", unloadFailure, unload.Exception);
                            }
                        }
                        catch (Exception error)
                        {
                            unloadFailure = error.Message;
                            Warn(SR.Gpu_OfflineRegistryUnloadLeftoverMount, "unload_failed", unloadFailure, error);
                        }

                        if (unloadFailure != null)
                        {
                            var stuck = new GpuRegistryApplyOutcome(
                                GpuRegistryApplyStatus.HiveStillMounted,
                                mountKey,
                                hivePath,
                                unloadFailure);
                            onHiveStillMounted?.Invoke(stuck);
                        }
                    }
                }

                return 0;
            });
        }
        catch (Exception error) when (!GuestVolumeBoundaryException.IsBoundaryFailure(error))
        {
            Warn(SR.Gpu_TemporaryOperationOrCleanupFailed, "privilege_failed", error.Message, error);
        }

        if (unloadFailure != null)
            return new GpuRegistryApplyOutcome(GpuRegistryApplyStatus.HiveStillMounted, mountKey, hivePath, unloadFailure);

        return new GpuRegistryApplyOutcome(
            hadWarning ? GpuRegistryApplyStatus.SkippedOrPartialWarning : GpuRegistryApplyStatus.Applied,
            mountKey,
            hivePath);
    }
}

/// <summary>
/// 逐级校验离线注册表子键，拦截一切 REG_LINK 符号链接或越出挂载根的内核对象重定向。
/// </summary>
internal static class SafeOfflineRegistry
{
    private const int RegOptionNonVolatile = 0x0000;
    private const int RegOptionOpenLink = 0x0008;
    private const int KeyQueryValue = 0x0001;
    private const int KeyRead = 0x20019;
    private const int KeyReadWrite = 0x2001F;
    private const int RegOptionBackupRestore = 0x00000004;
    private const uint RegLinkType = 6;
    private const int KeyNameInformationClass = 3;
    private const int StatusBufferOverflow = unchecked((int)0x80000005);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);

    internal static RegistryKey? OpenVerifiedSubKey(
        RegistryKey mountedRoot,
        string mountKeyName,
        string relativePath,
        bool writable)
    {
        EnsureKeyInsideMountedHive(mountedRoot.Handle, mountKeyName, mountKeyName);
        string[] segments = SplitSegments(relativePath);
        if (segments.Length == 0)
            return RegistryKey.FromHandle(DuplicateKeyHandle(mountedRoot.Handle, writable), RegistryView.Default);

        SafeRegistryHandle? current = null;
        try
        {
            SafeRegistryHandle parent = mountedRoot.Handle;
            string traversed = mountKeyName;
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                traversed = $"{traversed}\\{segment}";
                RejectIfSymbolicLink(parent, segment, traversed);

                int access = (i == segments.Length - 1 && writable) ? KeyReadWrite : KeyRead;
                int err = RegOpenKeyExW(parent, segment, 0, access, out SafeRegistryHandle next);
                if (err == 2 /* ERROR_FILE_NOT_FOUND */)
                {
                    next.Dispose();
                    current?.Dispose();
                    return null;
                }

                if (err != 0)
                {
                    next.Dispose();
                    throw new Win32Exception(err, SR.Gpu_OfflineRegistrySubkeyOpenFailed(traversed));
                }

                try
                {
                    EnsureKeyInsideMountedHive(next, mountKeyName, traversed);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }

                current?.Dispose();
                current = next;
                parent = current;
            }

            var result = RegistryKey.FromHandle(current!, RegistryView.Default);
            current = null;
            return result;
        }
        finally
        {
            current?.Dispose();
        }
    }

    internal static RegistryKey CreateVerifiedSubKey(
        RegistryKey mountedRoot,
        string mountKeyName,
        string relativePath)
    {
        EnsureKeyInsideMountedHive(mountedRoot.Handle, mountKeyName, mountKeyName);
        string[] segments = SplitSegments(relativePath);
        if (segments.Length == 0)
            return RegistryKey.FromHandle(DuplicateKeyHandle(mountedRoot.Handle, writable: true), RegistryView.Default);

        SafeRegistryHandle? current = null;
        try
        {
            SafeRegistryHandle parent = mountedRoot.Handle;
            string traversed = mountKeyName;
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                traversed = $"{traversed}\\{segment}";
                RejectIfSymbolicLink(parent, segment, traversed);

                int err = RegCreateKeyExW(
                    parent,
                    segment,
                    0,
                    null,
                    RegOptionNonVolatile,
                    KeyReadWrite,
                    0,
                    out SafeRegistryHandle next,
                    out _);
                if (err != 0)
                {
                    next.Dispose();
                    throw new Win32Exception(err, SR.Gpu_OfflineRegistrySubkeyCreateFailed(traversed));
                }

                try
                {
                    EnsureKeyInsideMountedHive(next, mountKeyName, traversed);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }

                current?.Dispose();
                current = next;
                parent = current;
            }

            var result = RegistryKey.FromHandle(current!, RegistryView.Default);
            current = null;
            return result;
        }
        finally
        {
            current?.Dispose();
        }
    }

    internal static void SetRawValue(
        RegistryKey mountedRoot,
        string mountKeyName,
        string parentPath,
        string childKeyName,
        string valueName,
        uint valueType,
        byte[] data)
    {
        EnsureKeyInsideMountedHive(mountedRoot.Handle, mountKeyName, mountKeyName);
        string fullRelativePath = string.IsNullOrWhiteSpace(parentPath)
            ? childKeyName
            : $"{parentPath}\\{childKeyName}";
        string[] segments = SplitSegments(fullRelativePath);
        if (segments.Length == 0)
            throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryTargetPathEmpty(fullRelativePath));

        SafeRegistryHandle? current = null;
        try
        {
            SafeRegistryHandle parent = mountedRoot.Handle;
            string traversed = mountKeyName;
            foreach (string segment in segments)
            {
                traversed = $"{traversed}\\{segment}";
                RejectIfSymbolicLinkBackupAware(parent, segment, traversed);

                int err = RegCreateKeyExW(
                    parent,
                    segment,
                    0,
                    null,
                    RegOptionBackupRestore,
                    KeyReadWrite,
                    0,
                    out SafeRegistryHandle next,
                    out _);
                if (err != 0)
                {
                    next.Dispose();
                    err = RegCreateKeyExW(
                        parent,
                        segment,
                        0,
                        null,
                        RegOptionNonVolatile,
                        KeyReadWrite,
                        0,
                        out next,
                        out _);
                }

                if (err != 0)
                {
                    next.Dispose();
                    throw new Win32Exception(err, SR.Gpu_OfflineRegistryValueKeyOpenOrCreateFailed(traversed));
                }

                try
                {
                    EnsureKeyInsideMountedHive(next, mountKeyName, traversed);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }

                current?.Dispose();
                current = next;
                parent = current;
            }

            int setErr;
            unsafe
            {
                fixed (byte* p = data)
                {
                    setErr = RegSetValueExW(current!, valueName, 0, valueType, (nint)p, (uint)data.Length);
                }
            }

            if (setErr != 0)
                throw new Win32Exception(setErr, SR.Gpu_OfflineRegistryValueWriteFailed(fullRelativePath,valueName));
        }
        finally
        {
            current?.Dispose();
        }
    }

    internal static RegistryKey? OpenProtectedVerifiedSubKey(
        RegistryKey mountedRoot,
        string mountKeyName,
        string relativePath,
        bool writable)
    {
        EnsureKeyInsideMountedHive(mountedRoot.Handle, mountKeyName, mountKeyName);
        string[] segments = SplitSegments(relativePath);
        if (segments.Length == 0)
            return RegistryKey.FromHandle(DuplicateKeyHandle(mountedRoot.Handle, writable), RegistryView.Default);

        SafeRegistryHandle? current = null;
        try
        {
            SafeRegistryHandle parent = mountedRoot.Handle;
            string traversed = mountKeyName;
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                traversed = $"{traversed}\\{segment}";
                RejectIfSymbolicLinkBackupAware(parent, segment, traversed);

                int access = (i == segments.Length - 1 && writable) ? KeyReadWrite : KeyRead;
                int err = RegOpenKeyExW(parent, segment, RegOptionBackupRestore, access, out SafeRegistryHandle next);
                if (err != 0 && err != 2 /* ERROR_FILE_NOT_FOUND */)
                {
                    next.Dispose();
                    err = RegOpenKeyExW(parent, segment, 0, access, out next);
                }

                if (err == 2 /* ERROR_FILE_NOT_FOUND */)
                {
                    next.Dispose();
                    current?.Dispose();
                    return null;
                }

                if (err != 0)
                {
                    next.Dispose();
                    throw new Win32Exception(err, SR.Gpu_OfflineRegistryProtectedSubkeyOpenFailed(traversed));
                }

                try
                {
                    EnsureKeyInsideMountedHive(next, mountKeyName, traversed);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }

                current?.Dispose();
                current = next;
                parent = current;
            }

            var result = RegistryKey.FromHandle(current!, RegistryView.Default);
            current = null;
            return result;
        }
        finally
        {
            current?.Dispose();
        }
    }

    internal static bool TryQueryRawValue(
        RegistryKey mountedRoot,
        string mountKeyName,
        string relativeKeyPath,
        string valueName,
        out uint valueType,
        out byte[] data)
    {
        valueType = 0;
        data = Array.Empty<byte>();
        using RegistryKey? key = OpenProtectedVerifiedSubKey(mountedRoot, mountKeyName, relativeKeyPath, writable: false);
        if (key == null)
            return false;

        uint size = 0;
        int err = RegQueryValueExW(key.Handle, valueName, 0, out valueType, 0, ref size);
        if (err == 2 /* ERROR_FILE_NOT_FOUND */)
            return false;
        if (err != 0 && err != 234 /* ERROR_MORE_DATA */)
            throw new Win32Exception(err, SR.Gpu_OfflineRegistryValueReadFailed(relativeKeyPath,valueName));
        if (size == 0)
        {
            data = Array.Empty<byte>();
            return true;
        }

        byte[] buffer = new byte[checked((int)size)];
        unsafe
        {
            fixed (byte* p = buffer)
            {
                err = RegQueryValueExW(key.Handle, valueName, 0, out valueType, (nint)p, ref size);
            }
        }
        if (err != 0)
            throw new Win32Exception(err, SR.Gpu_OfflineRegistryValueDataReadFailed(relativeKeyPath,valueName));

        if (size < buffer.Length)
            Array.Resize(ref buffer, (int)size);
        data = buffer;
        return true;
    }

    internal static void DeleteRawValueOrEmptyChildKey(
        RegistryKey mountedRoot,
        string mountKeyName,
        string parentPath,
        string? childKeyName,
        string valueName,
        bool deleteChildKeyIfCreated)
    {
        string targetPath = string.IsNullOrWhiteSpace(childKeyName) ? parentPath : $"{parentPath}\\{childKeyName}";
        using (RegistryKey? key = OpenProtectedVerifiedSubKey(mountedRoot, mountKeyName, targetPath, writable: true))
        {
            if (key != null)
                _ = RegDeleteValueW(key.Handle, valueName);
        }

        if (deleteChildKeyIfCreated && !string.IsNullOrWhiteSpace(childKeyName))
        {
            using RegistryKey? parentKey = OpenProtectedVerifiedSubKey(mountedRoot, mountKeyName, parentPath, writable: true);
            if (parentKey != null)
                _ = RegDeleteKeyW(parentKey.Handle, childKeyName);
        }
    }

    private static void RejectIfSymbolicLinkBackupAware(SafeRegistryHandle parent, string segment, string displayPath)
    {
        int err = RegOpenKeyExW(parent, segment, RegOptionOpenLink | RegOptionBackupRestore, KeyQueryValue, out SafeRegistryHandle probe);
        if (err != 0 && err != 2 /* ERROR_FILE_NOT_FOUND */)
        {
            probe.Dispose();
            err = RegOpenKeyExW(parent, segment, RegOptionOpenLink, KeyQueryValue, out probe);
        }

        using (probe)
        {
            if (err == 2 /* ERROR_FILE_NOT_FOUND */)
                return;

            if (err != 0)
            {
                CoreDiagnostics.Report("OfflineRegistryLinkProbeFailed", details: $"{displayPath} (Win32={err})");
                throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistrySymlinkVerifyFailed(displayPath,err));
            }

            uint dataSize = 0;
            int qErr = RegQueryValueExW(probe, "SymbolicLinkValue", 0, out uint valueType, 0, ref dataSize);
            if (qErr == 2 /* ERROR_FILE_NOT_FOUND */)
                return;

            if ((qErr == 0 || qErr == 234 /* ERROR_MORE_DATA */) && valueType != RegLinkType)
                return;

            CoreDiagnostics.Report("OfflineRegistrySymlinkRejected", details: $"{displayPath} (qErr={qErr}, type={valueType})");
            throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistrySymlinkTraversalRefused(displayPath));
        }
    }

    private static SafeRegistryHandle DuplicateKeyHandle(SafeRegistryHandle source, bool writable)
    {
        int err = RegOpenKeyExW(source, string.Empty, 0, writable ? KeyReadWrite : KeyRead, out SafeRegistryHandle dup);
        if (err != 0)
        {
            dup.Dispose();
            throw new Win32Exception(err, SR.Gpu_OfflineRegistryRootHandleDuplicateFailed);
        }

        return dup;
    }

    private static string[] SplitSegments(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return Array.Empty<string>();

        if (relativePath.IndexOf('/') >= 0)
            throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryPathInvalidSeparators(relativePath));

        string trimmed = relativePath.Trim('\\');
        if (trimmed.Length == 0)
            return Array.Empty<string>();

        string[] parts = trimmed.Split('\\');
        foreach (string part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || part is "." or "..")
                throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryPathInvalidSegments(relativePath));
        }

        return parts;
    }

    private static void RejectIfSymbolicLink(SafeRegistryHandle parent, string segment, string displayPath)
    {
        int err = RegOpenKeyExW(parent, segment, RegOptionOpenLink, KeyQueryValue, out SafeRegistryHandle probe);
        using (probe)
        {
            if (err == 2 /* ERROR_FILE_NOT_FOUND */)
                return;

            if (err != 0)
            {
                CoreDiagnostics.Report("OfflineRegistryLinkProbeFailed", details: $"{displayPath} (Win32={err})");
                throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistrySymlinkVerifyFailed(displayPath,err));
            }

            uint dataSize = 0;
            int qErr = RegQueryValueExW(probe, "SymbolicLinkValue", 0, out uint valueType, 0, ref dataSize);
            if (qErr == 2 /* ERROR_FILE_NOT_FOUND */)
                return;

            if ((qErr == 0 || qErr == 234 /* ERROR_MORE_DATA */) && valueType != RegLinkType)
                return;

            CoreDiagnostics.Report("OfflineRegistrySymlinkRejected", details: $"{displayPath} (qErr={qErr}, type={valueType})");
            throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistrySymlinkTraversalRefused(displayPath));
        }
    }

    internal static void EnsureKeyInsideMountedHive(SafeRegistryHandle handle, string mountKeyName, string displayPath)
    {
        string kernelPath = QueryKernelKeyName(handle, displayPath);
        string expectedRoot = mountKeyName.StartsWith(@"\REGISTRY\", StringComparison.OrdinalIgnoreCase)
            ? mountKeyName.TrimEnd('\\')
            : $@"\REGISTRY\MACHINE\{mountKeyName}";
        if (kernelPath.Equals(expectedRoot, StringComparison.OrdinalIgnoreCase) ||
            kernelPath.StartsWith(expectedRoot + @"\", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CoreDiagnostics.Report("OfflineRegistryEscapeRejected", details: $"{displayPath} -> {kernelPath}");
        throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryHandleEscapesBoundary(displayPath,kernelPath));
    }

    internal static unsafe string QueryKernelKeyName(SafeRegistryHandle handle, string displayPath)
    {
        uint needed = 512;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            byte[] buffer = new byte[needed];
            fixed (byte* ptr = buffer)
            {
                int status = NtQueryKey(handle, KeyNameInformationClass, (nint)ptr, (uint)buffer.Length, out needed);
                if (status == StatusBufferOverflow || status == StatusBufferTooSmall)
                {
                    needed = checked(needed + 64);
                    continue;
                }

                if (status < 0)
                    throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryKernelPathVerifyFailed(displayPath,status));

                int byteLen = Marshal.ReadInt32((nint)ptr);
                if (byteLen < 0 || byteLen > buffer.Length - 4)
                    throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryKernelPathLengthAbnormal(displayPath));

                return Encoding.Unicode.GetString(buffer, 4, byteLen);
            }
        }

        throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryKernelPathTooLong(displayPath));
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        int ulOptions,
        int samDesired,
        out SafeRegistryHandle phkResult);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        int reserved,
        string? lpClass,
        int dwOptions,
        int samDesired,
        nint lpSecurityAttributes,
        out SafeRegistryHandle phkResult,
        out uint lpdwDisposition);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(
        SafeRegistryHandle hKey,
        string lpValueName,
        int lpReserved,
        out uint lpType,
        nint lpData,
        ref uint lpcbData);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(
        SafeRegistryHandle hKey,
        string lpValueName,
        int reserved,
        uint dwType,
        nint lpData,
        uint cbData);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegDeleteValueW(
        SafeRegistryHandle hKey,
        string lpValueName);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegDeleteKeyW(
        SafeRegistryHandle hKey,
        string lpSubKey);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryKey(
        SafeRegistryHandle keyHandle,
        int keyInformationClass,
        nint keyInformation,
        uint length,
        out uint resultLength);
}
