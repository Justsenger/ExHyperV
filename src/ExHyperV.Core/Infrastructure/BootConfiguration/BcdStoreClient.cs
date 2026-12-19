using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

internal enum BcdSetting
{
    HypervisorLaunchType,
    HypervisorSchedulerType,
}

// 只管理本项目使用的当前启动项元素；不公开通用 BCD 编辑或原生对象。
internal static class BcdStoreClient
{
    private const string CurrentBootObject = "{fa926493-6f1c-4193-a414-58f0b2456d1e}";

    internal static ApiResponse<ulong> Read(BcdSetting setting) => Read(setting, OpenCurrent);

    internal static Task<ApiResponse> SetAsync(BcdSetting setting, ulong value)
        => Task.Run(() => Set(setting, value, OpenCurrent));

    // 接缝只覆盖一次打开、读取、写入及释放，正式实现不持有进程级 BCD 会话。
    internal interface ISession : IDisposable
    {
        ApiResponse<ulong> Read(uint element);
        ApiResponse Write(uint element, ulong value);
        ApiResponse<string> ReadString(uint element);
        ApiResponse SetString(uint element, string value);
        ApiResponse Delete(uint element);
    }

    private const uint ProductType = 0x22000112;

    internal static ApiResponse<string> ReadString(Func<ISession>? open = null)
    {
        try
        {
            using var session = (open ?? OpenCurrent)();
            return session.ReadString(ProductType);
        }
        catch (Exception ex) { return ReadFailure<string>(SR.Bcd_BootEntryReadFailed, ex); }
    }

    internal static ApiResponse SetString(string value, Func<ISession>? open = null)
        => value == "ServerNT" ? ChangeString(value, open ?? OpenCurrent)
            : ApiResponse.Fail(SR.Bcd_ElementOrValueInvalid, kind: ApiErrorKind.InvalidArgument);

    internal static ApiResponse Delete(Func<ISession>? open = null) => ChangeString(null, open ?? OpenCurrent);

    private static ApiResponse ChangeString(string? value, Func<ISession> open)
    {
        bool submitted = false;
        try
        {
            using var session = open();
            if (value == null)
            {
                var before = session.ReadString(ProductType);
                if (!before.Success) return ApiResponse.FromFailure(before);
                if (!before.HasData) return ApiResponse.Ok();
            }
            submitted = true;
            var result = value == null ? session.Delete(ProductType) : session.SetString(ProductType, value);
            if (!result.Success) return result;
            var actual = session.ReadString(ProductType);
            if (!actual.Success)
                return ApiResponse.Fail(SR.Bcd_WriteReadBackFailed(actual.Error), actual.Code,
                    actual.ErrorSource, actual.Exception, ApiErrorKind.OutcomeUnknown);
            if (!actual.HasData)
                return value == null ? ApiResponse.Ok() : ApiResponse.Fail(SR.Bcd_WriteReadBackElementMissing, kind: ApiErrorKind.Conflict);
            return actual.Data == value ? ApiResponse.Ok() :
                ApiResponse.Fail(SR.Bcd_WriteReadBackValueMismatch(actual.Data, value ?? "<absent>"), kind: ApiErrorKind.Conflict);
        }
        catch (Exception ex) { return Failure(SR.Bcd_BootEntryProcessFailed, ex, submitted); }
    }

    internal static ApiResponse<ulong> Read(BcdSetting setting, Func<ISession> open)
    {
        if (!TryGetElement(setting, out uint element, out _))
            return ApiResponse<ulong>.Fail(SR.Bcd_SupportedElementRequired, kind: ApiErrorKind.InvalidArgument);
        try
        {
            using ISession session = open();
            return session.Read(element);
        }
        catch (Exception ex)
        {
            return ReadFailure<ulong>(SR.Bcd_BootEntryReadFailed, ex);
        }
    }

    internal static ApiResponse Set(BcdSetting setting, ulong value, Func<ISession> open)
    {
        if (!TryGetElement(setting, out uint element, out ulong maxValue) || value > maxValue)
            return ApiResponse.Fail(SR.Bcd_ElementOrValueInvalid, kind: ApiErrorKind.InvalidArgument);
        bool writeStarted = false;
        try
        {
            using ISession session = open();
            ApiResponse written;
            try { writeStarted = true; written = session.Write(element, value); }
            catch (Exception ex) { return Failure(SR.Bcd_WriteResultIndeterminate, ex, writeSubmitted: true); }
            if (!written.Success) return written;

            ApiResponse<ulong> actual;
            try { actual = session.Read(element); }
            catch (Exception ex) { actual = ReadFailure<ulong>(SR.Bcd_BootEntryReadBackFailed, ex); }
            if (!actual.Success)
                return ApiResponse.Fail(SR.Bcd_WriteReadBackFailed(actual.Error), actual.Code,
                    actual.ErrorSource, actual.Exception, ApiErrorKind.OutcomeUnknown);
            if (!actual.HasData)
                return ApiResponse.Fail(SR.Bcd_WriteReadBackElementMissing, kind: ApiErrorKind.Conflict);
            if (actual.Data != value)
                return ApiResponse.Fail(SR.Bcd_WriteReadBackValueMismatch(actual.Data,value), kind: ApiErrorKind.Conflict);
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            return Failure(SR.Bcd_BootEntryProcessFailed, ex, writeStarted);
        }
    }

    private static bool TryGetElement(BcdSetting setting, out uint element, out ulong maxValue)
    {
        (element, maxValue) = setting switch
        {
            BcdSetting.HypervisorLaunchType => (0x250000F0u, 1ul), // Off=0、Auto=1。
            // Classic=0、Core=1、Root=2；由独立 BCD 文件上的 BCDEdit/WMI 双向验证确认。
            // 这是 BCD 配置枚举，与 Hyper-V 启动事件的调度器编号不同。
            BcdSetting.HypervisorSchedulerType => (0x2500011Au, 2ul),
            _ => (0u, 0ul),
        };
        return element != 0;
    }

    private static ISession OpenCurrent()
    {
        var scope = new ManagementScope(@"\\.\root\WMI", new ConnectionOptions
        {
            Impersonation = ImpersonationLevel.Impersonate,
            Authentication = AuthenticationLevel.PacketPrivacy,
            EnablePrivileges = true,
        });
        scope.Connect();
        using var storeClass = new ManagementClass(scope, new ManagementPath("BcdStore"), null);
        using (var opened = Invoke(storeClass, "OpenStore", ("File", "")))
        using (var storeInfo = RequiredObject(opened, "Store")) { }
        using var store = new ManagementObject(scope, new ManagementPath("BcdStore.FilePath=\"\""), null);
        using var result = Invoke(store, "OpenObject", ("Id", CurrentBootObject));
        using var info = RequiredObject(result, "Object");
        if (!Guid.TryParse(info["Id"] as string, out Guid id) || id == Guid.Empty)
            throw new ProviderFailureException(SR.Bcd_BootEntryIdentityInvalid);
        // 仅用已解析 GUID 构造系统存储对象，不接受 Provider 回传的任意存储路径。
        var current = new ManagementObject(scope,
            new ManagementPath($"BcdObject.Id=\"{id:B}\",StoreFilePath=\"\""), null);
        return new WmiSession(current);
    }

    private sealed class WmiSession(ManagementObject current) : ISession
    {
        public ApiResponse<ulong> Read(uint element) => ReadElement<ulong>(element, "Integer");
        public ApiResponse<string> ReadString(uint element) => ReadElement<string>(element, "String");

        private ApiResponse<T> ReadElement<T>(uint element, string property)
        {
            ManagementBaseObject result;
            try
            {
                result = Invoke(current, "GetElement", ("Type", element));
            }
            catch (Exception ex) when (IsMissingElement(ex))
            {
                // 只在 GetElement 阶段解释为缺省；打开存储或启动对象失败不得成为 Empty。
                // 元素不存在与整个对象已消失可能使用相同原生错误，先重查当前对象。
                try { current.Get(); return ApiResponse<T>.Empty(); }
                catch (Exception identityError) { return ReadFailure<T>(SR.Bcd_ElementMissingIdentityUnverified, identityError); }
            }
            catch (Exception ex) { return ReadFailure<T>(SR.Bcd_ElementReadFailed, ex); }
            using (result)
            {
                try
                {
                    using var item = RequiredObject(result, "Element");
                    if (item["Type"] is not uint returnedType || returnedType != element || item[property] is not T value)
                        return ApiResponse<T>.Fail(property == "Integer" ? SR.Bcd_ElementTypeOrIntegerInvalid : SR.Bcd_ProviderElementInvalid,
                            source: ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed);
                    return ApiResponse<T>.Ok(value);
                }
                catch (Exception ex) { return ReadFailure<T>(SR.Bcd_ProviderElementInvalid, ex); }
            }
        }

        public ApiResponse Write(uint element, ulong value) => Change("SetIntegerElement", element, "Integer", value);
        public ApiResponse SetString(uint element, string value) => Change("SetStringElement", element, "String", value);
        public ApiResponse Delete(uint element) => Change("DeleteElement", element, null, null);

        private ApiResponse Change(string method, uint element, string? property, object? value)
        {
            bool submitted = false;
            try
            {
                using var input = current.GetRequiredMethodParameters(method);
                input["Type"] = element;
                if (property != null) input[property] = value;
                submitted = true;
                using var output = current.InvokeMethod(method, input, null);
                RequireSuccess(output?["ReturnValue"], method);
                return ApiResponse.Ok();
            }
            catch (Exception ex) { return Failure(SR.Bcd_ElementWriteFailed, ex, submitted); }
        }

        public void Dispose() => current.Dispose();
    }

    private static ManagementBaseObject Invoke(ManagementObject target, string method, params (string Name, object Value)[] values)
    {
        using var input = target.GetRequiredMethodParameters(method);
        foreach (var (name, value) in values) input[name] = value;
        ManagementBaseObject? output = target.InvokeMethod(method, input, null);
        try { RequireSuccess(output?["ReturnValue"], method); return output!; }
        catch { output?.Dispose(); throw; }
    }

    private static void RequireSuccess(object? returnValue, string method)
    {
        if (returnValue is not bool success)
            throw new ProviderFailureException(SR.Bcd_ProviderBooleanResultMissing(method));
        if (!success)
        {
            if (method == "OpenStore") DiagnoseSystemStoreOpenFailure();
            throw new ProviderFailureException(SR.Bcd_WmiCallFailedUnknownReason(method), definitiveFailure: true);
        }
    }

    // bcd.dll 的日志回调在进程内共享。串行注册，只收集本次打开操作所在的线程。
    private static readonly object BcdLogLock = new();
    [ThreadStatic] private static List<string>? openErrors;
    private const int BcdLogError = 4;
    private static readonly BcdLogCallback LogCallback = (level, message) =>
    {
        if (level == BcdLogError && !string.IsNullOrWhiteSpace(message))
            openErrors?.Add(message);
    };

    private static void DiagnoseSystemStoreOpenFailure()
    {
        lock (BcdLogLock)
        {
            bool registered = false;
            try
            {
                openErrors = [];
                registered = BcdSetLogging(BcdLogError, LogCallback) >= 0;
                if (!registered) return;
                int status = BcdOpenSystemStore(out nint store);
                if (status >= 0)
                    BcdCloseStore(store);
                else if (openErrors.Count != 0)
                    throw new Win32Exception(RtlNtStatusToDosError(status),
                        SR.Bcd_ErrorCodeFormat(status,string.Join(Environment.NewLine, openErrors)));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            finally
            {
                openErrors = null;
                if (registered) BcdSetLogging(0, null);
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate void BcdLogCallback(int level, [MarshalAs(UnmanagedType.LPWStr)] string message);

    [DllImport("bcd.dll", ExactSpelling = true)]
    private static extern int BcdSetLogging(int level, BcdLogCallback? callback);

    [DllImport("bcd.dll", ExactSpelling = true)]
    private static extern int BcdOpenSystemStore(out nint store);

    [DllImport("bcd.dll", ExactSpelling = true)]
    private static extern int BcdCloseStore(nint store);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int RtlNtStatusToDosError(int status);

    private static ManagementBaseObject RequiredObject(ManagementBaseObject output, string property)
        => output[property] as ManagementBaseObject
            ?? throw new ProviderFailureException(SR.Bcd_ProviderObjectMissing(property));

    private static bool IsMissingElement(Exception ex)
        => ex is ManagementException { ErrorCode: ManagementStatus.NotFound }
            || ex is COMException && unchecked((uint)ex.HResult) == 0xD0000225u;

    private static ApiResponse<T> ReadFailure<T>(string message, Exception ex)
    {
        ApiResponse failure = Failure(message, ex);
        return ApiResponse<T>.Fail(failure.Error, failure.Code, failure.ErrorSource, failure.Exception, failure.ErrorKind);
    }

    private static ApiResponse Failure(string message, Exception ex, bool writeSubmitted = false)
    {
        int code = ex is ManagementException me ? (int)me.ErrorCode
            : ex is Win32Exception we ? we.NativeErrorCode
            : ex is ProviderFailureException ? -1 : ex.HResult;
        ApiErrorSource source = ex switch
        {
            ManagementException or ProviderFailureException => ApiErrorSource.Wmi,
            COMException => ApiErrorSource.Com,
            Win32Exception => ApiErrorSource.Win32,
            _ => ApiErrorSource.None,
        };
        ApiErrorKind kind = IsAccessDenied(ex) ? ApiErrorKind.AccessDenied
            : ex is ManagementException { ErrorCode: ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass or ManagementStatus.NotSupported }
                ? ApiErrorKind.Unsupported
            : writeSubmitted && ex is not ProviderFailureException { DefinitiveFailure: true } ? ApiErrorKind.OutcomeUnknown
            : ApiErrorKind.OperationFailed;
        return ApiResponse.Fail(SR.Bcd_MessageWithDetailFormat(message,(string.IsNullOrWhiteSpace(ex.Message) ? $"0x{ex.HResult:X8}" : ex.Message)),
            code, source, ex, kind);
    }

    private static bool IsAccessDenied(Exception ex)
        => ex is UnauthorizedAccessException
            || ex is ManagementException { ErrorCode: ManagementStatus.AccessDenied }
            || ex is Win32Exception { NativeErrorCode: 5 or 1314 }
            || unchecked((uint)ex.HResult) is 0x80070005u or 0x80070522u or 0x80041003u or 0xD0000022u or 0xD0000061u;

    private sealed class ProviderFailureException(string message, bool definitiveFailure = false) : Exception(message)
    {
        internal bool DefinitiveFailure { get; } = definitiveFailure;
    }
}
