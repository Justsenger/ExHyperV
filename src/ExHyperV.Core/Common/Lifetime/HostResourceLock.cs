using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

/// <summary>协调使用同一资源键的 Core 调用者；不阻止未遵循此协议的外部工具。</summary>
internal static partial class HostResourceLock
{
    private const uint SynchronizeAndModify = 0x00100001;
    private static readonly AsyncLocal<HeldScope?> CurrentScope = new();

    internal static Task<T> RunAsync<T>(string resource, Func<Task<T>> action,
        CancellationToken cancellationToken = default) =>
        RunAsync(new[] { resource }, action, cancellationToken);

    /// <summary>按资源键顺序取得全部锁，持有到异步业务及其恢复完成。</summary>
    /// <remarks>资源键必须由调用方规范化。嵌套取得新资源只能按升序进行；同资源重入明确失败，不能凭继承的执行上下文放行并行子任务。</remarks>
    internal static Task<T> RunAsync<T>(IEnumerable<string> resources, Func<Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(action);
        string[] keys = resources.Select(key =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            return key;
        }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (keys.Length == 0) throw new ArgumentException(SR.Common_HostResourceKeyRequired, nameof(resources));
        ValidateOrder(keys);

        // Windows mutex 归属线程。等待、持有及释放均在同一专用线程完成，
        // 异步 action 可以换线程，但不能把 ReleaseMutex 放到其 continuation 上。
        return Task.Factory.StartNew(() => RunOwned(keys, action, cancellationToken),
            cancellationToken, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default);
    }

    private static T RunOwned<T>(string[] keys, Func<Task<T>> action, CancellationToken token)
    {
        var handles = new List<(NativeMutex Mutex, bool Owned)>();
        var previous = CurrentScope.Value;
        HeldScope? scope = null;
        Exception? failure = null;
        List<Exception>? cleanupFailures = null;
        T result = default!;
        try
        {
            token.ThrowIfCancellationRequested();
            ValidateOrder(keys);
            foreach (string key in keys)
            {
                var mutex = OpenMutex(key);
                handles.Add((mutex, false));
                try
                {
                    if (token.CanBeCanceled)
                    {
                        if (WaitHandle.WaitAny(new WaitHandle[] { mutex, token.WaitHandle }) != 0)
                            token.ThrowIfCancellationRequested();
                    }
                    else mutex.WaitOne();
                    handles[^1] = (mutex, true);
                }
                catch (AbandonedMutexException error)
                {
                    // Wait 已经转移所有权，仍需在本线程释放；本次不继续修改资源。
                    handles[^1] = (mutex, true);
                    throw new AbandonedMutexException(SR.Common_PreviousResourceOperationAbnormal, error);
                }
                token.ThrowIfCancellationRequested();
            }

            scope = new HeldScope(keys, previous);
            CurrentScope.Value = scope;
            result = action().GetAwaiter().GetResult();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (scope != null) Volatile.Write(ref scope.Active, false);
            CurrentScope.Value = previous;
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                var entry = handles[i];
                try
                {
                    if (entry.Owned && !ReleaseMutex(entry.Mutex.SafeWaitHandle))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), SR.Common_HostMutexReleaseFailed);
                }
                catch (Exception error) { (cleanupFailures ??= new()).Add(error); }
                finally { entry.Mutex.Dispose(); }
            }
        }

        if (cleanupFailures != null)
        {
            if (failure != null) cleanupFailures.Insert(0, failure);
            throw new AggregateException(SR.Common_HostOperationOrMutexReleaseFailed, cleanupFailures);
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        return result;
    }

    private static void ValidateOrder(string[] keys)
    {
        for (HeldScope? scope = CurrentScope.Value; scope != null; scope = scope.Parent)
        {
            if (!Volatile.Read(ref scope.Active)) continue;
            if (StringComparer.Ordinal.Compare(keys[0], scope.Keys[^1]) <= 0)
                throw new InvalidOperationException(SR.Common_HostLockOrderViolation);
        }
    }

    internal static string GetMutexName(string resource) =>
        "Global\\ExHyperV.Core.Resource.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(resource)));

    /// <summary>检查当前逻辑操作是否已持有指定资源。</summary>
    internal static bool IsHeld(string resource)
    {
        for (HeldScope? scope = CurrentScope.Value; scope != null; scope = scope.Parent)
            if (Volatile.Read(ref scope.Active) && Array.BinarySearch(scope.Keys, resource, StringComparer.Ordinal) >= 0)
                return true;
        return false;
    }

    /// <summary>供锁内实现检查当前逻辑操作仍持有指定资源；不会创建或重入任何锁。</summary>
    internal static void AssertHeld(string resource)
    {
        if (!IsHeld(resource))
            throw new InvalidOperationException(SR.Common_HostResourceLockRequired);
    }

    internal static string BuildMutexSddl(string userSid, bool elevated) =>
        elevated
            ? "D:P(A;;0x00100001;;;SY)(A;;0x00100001;;;BA)S:(ML;;NW;;;HI)"
            : $"D:P(A;;0x00100001;;;SY)(A;;0x00100001;;;BA)(A;;0x00100001;;;{userSid})";

    private static NativeMutex OpenMutex(string resource)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new UnauthorizedAccessException(SR.Common_CurrentUserIdentityReadFailed);
        bool elevated = identity.User.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        // Global 名称跨登录会话一致；提权进程附加 High-IL 强制完整性标签，阻止同用户普通权限进程抢占或死锁。
        // 不把用户 SID、PID 或程序集版本加入名称，否则不同调用者会拿到不同的锁。
        string sddl = BuildMutexSddl(sid, elevated);
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), SR.Common_HostMutexSecurityDescriptorFailed);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor
            };
            SafeWaitHandle handle = CreateMutexExW(ref attributes, GetMutexName(resource), 0, SynchronizeAndModify);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, SR.Common_HostSharedLockAcquireFailed);
            }
            return new NativeMutex(handle);
        }
        finally { LocalFree(descriptor); }
    }

    private sealed class NativeMutex : WaitHandle
    {
        // 不创建额外的匿名 mutex；由 SafeWaitHandle 独占关闭这个原生句柄。
        internal NativeMutex(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    private sealed class HeldScope(string[] keys, HeldScope? parent)
    {
        internal readonly string[] Keys = keys;
        internal readonly HeldScope? Parent = parent;
        internal bool Active = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal nint SecurityDescriptor;
        internal int InheritHandle;
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string descriptor,
        uint revision, out nint securityDescriptor, out uint size);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeWaitHandle CreateMutexExW(ref SecurityAttributes attributes, string name,
        uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseMutex(SafeWaitHandle handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
