using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ExHyperV.Models;

namespace ExHyperV.Tools;

/// <summary>统一清洗后的面向用户错误展示结果。</summary>
internal sealed record PresentedError(
    string Summary,
    string Detail,
    CoreErrorCode DiagnosticCode,
    string ErrorKind);

/// <summary>跨 App / Server / MCP 共用的唯一错误文本清洗与摘要提炼出口。</summary>
internal static partial class CoreErrorPresenter
{
    private const uint FormatMessageIgnoreInserts = 0x00000200;
    private const uint FormatMessageFromSystem = 0x00001000;
    private const uint LangIdZhCn = 0x0804;
    private const uint LangIdEnUs = 0x0409;

    // 括号（全/半角）内含 8-4-4-4-12 GUID 的技术注解，禁止跨括号匹配
    private static readonly Regex GuidAnnotationPattern = new(
        @"\s*[\(（][^\(\)（）]*[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}[^\(\)（）]*[\)）]",
        RegexOptions.Compiled);

    // 合并异常断行到行首的标点符号（例如 Hyper-V 本地化文案中出现的 "\n。"）
    private static readonly Regex LeadingPunctuationBreakPattern = new(
        @"\n[ \t]*([。！？，、：；.,!?:;])",
        RegexOptions.Compiled);

    // WMI/Hyper-V 未展开的 %%<uint32> 占位符及紧随其后的 (0xXXXXXXXX)
    private static readonly Regex WmiPlaceholderPattern = new(
        @"([:：][ \t]*)?%%(\d{1,10})(?:[ \t]*[\(（]0[xX]([0-9A-Fa-f]{8})[\)）])?",
        RegexOptions.Compiled);

    // 通用 WMI 包装行中的原始十六进制码检测
    private static readonly Regex GenericWmiCodePattern = new(
        @"%%(?:2147749889|2147500037)|0[xX](?:80041001|80004005)",
        RegexOptions.Compiled);

    private static readonly Regex EmbeddedCodeTokenPattern = new(
        @"%%\d{1,10}|0[xX][0-9A-Fa-f]{8}",
        RegexOptions.Compiled);

    private static readonly Regex WrapperPrefixPattern = new(
        @"^(?:[""“][^""”]+[""”]\s*)?(?:无法|未能|failed\s+to|cannot|could\s+not|unable\s+to).*[:：]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MultiSpacePattern = new(@"[ \t]{2,}", RegexOptions.Compiled);
    private static readonly Regex SpaceBeforeCjkPunctPattern = new(@"[ \t]+([。！？，、：])", RegexOptions.Compiled);
    private static readonly Regex DuplicateZhPeriodPattern = new(@"[。.]{0,1}。{2,}|。\.|\.。", RegexOptions.Compiled);
    private static readonly Regex TrailingColonPattern = new(@"[:：][ \t]*(?=[。.]?$)", RegexOptions.Compiled);

    // Release NativeAOT (UseSystemResourceKeys=true) 会把 .NET 运行时异常消息折叠成裸资源键（如 Arg_COMException、IO_SharingViolation_NoFileName）。
    // UseSystemResourceKeys appends format arguments after a comma. Match only the key, keeping the path.
    [GeneratedRegex(@"(?<=(?:^|[:：。.(（])[ \t]*)" +
        @"(?:Arg|Argument|IO|InvalidOperation|NotSupported|UnauthorizedAccess|ObjectDisposed|Format|Overflow|OutOfMemory|Serialization|Security|Cryptography|ExternalException|COMException|Win32)_[A-Za-z0-9_]+" +
        @"(?=[,，:：)）]|[。.]?[ \t]*\r?$)", RegexOptions.Multiline)]
    private static partial Regex RuntimeResourceKeyPattern();

    private static readonly Dictionary<uint, (string Zh, string En)> KnownStatusMessages = new()
    {
        // WBEM (0x80041xxx)
        [0x80041001u] = ("操作失败", "Operation failed"),
        [0x80041002u] = ("找不到目标对象", "Object not found"),
        [0x80041003u] = ("拒绝访问", "Access denied"),
        [0x80041004u] = ("提供程序失败", "Provider failure"),
        [0x80041005u] = ("类型不匹配", "Type mismatch"),
        [0x80041006u] = ("内存不足", "Out of memory"),
        [0x80041007u] = ("上下文无效", "Invalid context"),
        [0x80041008u] = ("参数无效", "Invalid parameter"),
        [0x80041009u] = ("资源暂不可用", "Not available"),
        [0x8004100Au] = ("发生严重内部错误", "Critical error"),
        [0x8004100Bu] = ("流对象无效", "Invalid stream"),
        [0x8004100Cu] = ("不支持此操作", "Not supported"),
        [0x8004100Du] = ("父类无效", "Invalid superclass"),
        [0x8004100Eu] = ("命名空间无效", "Invalid namespace"),
        [0x8004100Fu] = ("对象无效", "Invalid object"),
        [0x80041010u] = ("类定义无效", "Invalid class"),
        [0x80041011u] = ("找不到提供程序", "Provider not found"),
        [0x80041013u] = ("提供程序加载失败", "Provider load failure"),
        [0x80041014u] = ("初始化失败", "Initialization failure"),
        [0x80041015u] = ("传输失败", "Transport failure"),
        [0x80041016u] = ("操作无效", "Invalid operation"),
        [0x80041017u] = ("查询无效", "Invalid query"),
        [0x80041019u] = ("对象已存在", "Already exists"),
        [0x8004101Du] = ("意外错误", "Unexpected error"),
        [0x80041023u] = ("服务当前过忙", "Server too busy"),
        [0x80041024u] = ("提供程序不支持此操作", "Provider not capable"),
        [0x8004102Bu] = ("值超出范围", "Value out of range"),
        [0x8004102Fu] = ("方法参数无效", "Invalid method parameters"),
        [0x80041032u] = ("操作已取消", "Call cancelled"),
        [0x80041033u] = ("服务正在关闭", "Shutting down"),
        [0x8004103Au] = ("对象路径无效", "Invalid object path"),
        [0x8004103Bu] = ("磁盘空间不足", "Out of disk space"),
        [0x80041055u] = ("方法未实现", "Method not implemented"),
        [0x80041062u] = ("缺少所需特权", "Privilege not held"),
        [0x80041069u] = ("操作已超时", "Operation timed out"),

        // 常见 COM / Win32 / Hyper-V HRESULT
        [0x80004005u] = ("操作失败", "Unspecified error"),
        [0x80070002u] = ("找不到指定的文件", "The system cannot find the file specified"),
        [0x80070003u] = ("找不到指定的路径", "The system cannot find the path specified"),
        [0x80070005u] = ("拒绝访问", "Access is denied"),
        [0x8007000Eu] = ("内存不足", "Not enough memory resources are available"),
        [0x80070020u] = ("文件正被其他进程占用", "The file is in use by another process"),
        [0x80070021u] = ("文件区域已被锁定", "The process cannot access the file because another process has locked it"),
        [0x80070027u] = ("磁盘空间不足", "The disk is full"),
        [0x80070032u] = ("不支持该请求", "The request is not supported"),
        [0x80070057u] = ("参数无效", "The parameter is incorrect"),
        [0x80070070u] = ("磁盘空间不足", "There is not enough space on the disk"),
        [0x80070426u] = ("相关系统服务尚未启动", "The service has not been started"),
        [0x80070490u] = ("找不到目标元素", "Element not found"),
        [0x800705AAu] = ("系统资源不足", "Insufficient system resources exist to complete the requested service"),
        [0xC0350005u] = ("虚拟机监控程序参数无效或不受支持", "The hypervisor could not perform the operation because an invalid parameter was specified"),
        [0xC03A000Du] = ("虚拟硬盘差异链已断开", "The virtual hard disk chain is broken")
    };

    private readonly record struct CleanedLine(string Text, bool IsGenericWrapper);

    public static PresentedError Present(ApiResponse response, CultureInfo? culture = null) =>
        PresentDiagnostic(
            response.DiagnosticCode,
            response.DiagnosticArgs,
            response.Exception,
            response.Error,
            response.ErrorKind,
            source: response.ErrorSource,
            culture: culture);

    public static PresentedError Present<T>(ApiResponse<T> response, CultureInfo? culture = null) =>
        PresentDiagnostic(
            response.DiagnosticCode,
            response.DiagnosticArgs,
            response.Exception,
            response.Error,
            response.ErrorKind,
            source: response.ErrorSource,
            culture: culture);

    public static PresentedError PresentException(
        Exception exception,
        ApiErrorKind? fallbackKind = null,
        CultureInfo? culture = null)
    {
        if (exception is CoreOperationException core)
            return Present(core.Result, culture);

        var failure = ApiFailure.From(exception);
        var mappedKind = fallbackKind ?? MapExceptionKind(exception);
        var kind = failure.Kind is not (ApiErrorKind.None or ApiErrorKind.Unspecified or ApiErrorKind.OperationFailed)
            ? failure.Kind
            : mappedKind != ApiErrorKind.None && mappedKind != ApiErrorKind.Unspecified
                ? mappedKind
                : failure.Kind is ApiErrorKind.None or ApiErrorKind.Unspecified
                    ? ApiErrorKind.OperationFailed
                    : failure.Kind;
        var diagnostic = CoreErrorClassifier.Classify(kind, failure.Source, failure.Code, exception, exception.Message);
        return PresentDiagnostic(
            diagnostic,
            Array.Empty<string>(),
            exception,
            exception.Message,
            kind,
            source: failure.Source,
            culture: culture);
    }

    public static PresentedError PresentRaw(
        string? rawError,
        ApiErrorKind kind = ApiErrorKind.OperationFailed,
        string? fallbackErrorKind = null,
        CultureInfo? culture = null)
    {
        var diagnostic = CoreErrorClassifier.Classify(kind, ApiErrorSource.None, -1, null, rawError);
        return PresentDiagnostic(
            diagnostic,
            Array.Empty<string>(),
            null,
            rawError,
            kind,
            fallbackErrorKind,
            culture);
    }

    private static string? LeadingRuntimeKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains('_')) return null;
        var match = RuntimeResourceKeyPattern().Match(text.TrimStart());
        return match.Success && match.Index == 0 ? match.Value : null;
    }

    internal static bool IsBareRuntimeResourceKey(string? text) => LeadingRuntimeKey(text) != null;

    private static bool IsAccessDeniedKey(string key) =>
        key.StartsWith("UnauthorizedAccess_", StringComparison.Ordinal) ||
        key.StartsWith("Security_", StringComparison.Ordinal) ||
        key is "Arg_UnauthorizedAccessException" or "Arg_SecurityException" or "Arg_AccessDenied" ||
        (key.StartsWith("IO_", StringComparison.Ordinal) && key.Contains("Denied", StringComparison.Ordinal));

    private static string LocalizeRuntimeKeys(string text, CultureInfo culture, Exception? exception = null)
    {
        if (!text.Contains('_')) return text;
        return RuntimeResourceKeyPattern().Replace(text, match =>
        {
            string key = match.Value;
            var cause = exception?.GetBaseException();
            if (IsAccessDeniedKey(key) || cause is UnauthorizedAccessException or System.Security.SecurityException)
                return ResolveRuntimeStatus(0x80070005u, culture);
            if (key.StartsWith("IO_SharingViolation", StringComparison.Ordinal))
                return ResolveRuntimeStatus(0x80070020u, culture);
            if (key.StartsWith("IO_FileNotFound", StringComparison.Ordinal))
                return ResolveRuntimeStatus(0x80070002u, culture);
            if (key.StartsWith("IO_PathNotFound", StringComparison.Ordinal))
                return ResolveRuntimeStatus(0x80070003u, culture);
            if (cause != null && cause.HResult != 0)
                return ResolveRuntimeStatus(unchecked((uint)cause.HResult), culture, includeCode: true);
            if (key.StartsWith("Argument_", StringComparison.Ordinal) || key.StartsWith("Arg_Argument", StringComparison.Ordinal))
                return ResolveRuntimeStatus(0x80070057u, culture);
            return ResolveRuntimeStatus(0x80004005u, culture);
        });
    }

    private static string ResolveRuntimeStatus(uint code, CultureInfo culture, bool includeCode = false)
    {
        string? message = TryResolveStatusCodeText(code, culture, IsChineseCulture(culture));
        if (string.IsNullOrWhiteSpace(message))
        {
            var fallback = KnownStatusMessages[0x80041001u];
            message = IsChineseCulture(culture) ? fallback.Zh : fallback.En;
        }
        return includeCode ? $"{message} (0x{code:X8})" : message;
    }

    /// <summary>在 NativeAOT UseSystemResourceKeys=true 下把裸运行时资源键解析为可读系统/HRESULT 文案。</summary>
    internal static string ResolveRuntimeMessage(Exception exception, CultureInfo? culture = null)
    {
        var uiCulture = culture ?? SR.Culture ?? CultureInfo.CurrentUICulture;
        string raw = exception.Message;
        if ((exception is UnauthorizedAccessException or System.Security.SecurityException) && !IsBareRuntimeResourceKey(raw))
            return ResolveRuntimeStatus(0x80070005u, uiCulture);
        if (!string.IsNullOrWhiteSpace(raw))
            return LocalizeRuntimeKeys(raw, uiCulture, exception);
        if (exception.HResult != 0)
            return ResolveRuntimeStatus(unchecked((uint)exception.HResult), uiCulture, includeCode: true);

        return CleanDisplayText(GetLocalizedFallback(CoreErrorCode.None), uiCulture);
    }

    public static PresentedError PresentDiagnostic(
        CoreErrorCode diagnosticCode,
        IReadOnlyList<string>? args,
        Exception? exception,
        string? rawError,
        ApiErrorKind kind = ApiErrorKind.OperationFailed,
        string? fallbackErrorKind = null,
        CultureInfo? culture = null,
        ApiErrorSource source = ApiErrorSource.None)
    {
        var uiCulture = culture ?? SR.Culture ?? CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentUICulture;
        bool switched = !uiCulture.Equals(previousCulture);
        if (switched)
            CultureInfo.CurrentUICulture = uiCulture;

        try
        {
            var effectiveArgs = args ?? Array.Empty<string>();
            var effectiveCode = diagnosticCode;
            if (effectiveCode == CoreErrorCode.None && (!string.IsNullOrWhiteSpace(rawError) || exception != null))
            {
                effectiveCode = CoreErrorClassifier.Classify(
                    kind,
                    source,
                    exception?.HResult ?? -1,
                    exception,
                    rawError);
            }

            string? effectiveRaw = rawError;
            if (!string.IsNullOrWhiteSpace(effectiveRaw))
            {
                if (effectiveCode == CoreErrorCode.None && LeadingRuntimeKey(effectiveRaw) is { } key && IsAccessDeniedKey(key))
                    effectiveCode = CoreErrorCode.AccessDenied;
                effectiveRaw = exception != null && effectiveRaw == exception.Message
                    ? ResolveRuntimeMessage(exception, uiCulture)
                    : LocalizeRuntimeKeys(effectiveRaw, uiCulture, exception);
            }

            bool preserveCallerSpecificText = source == ApiErrorSource.None
                && (exception == null || exception is InvalidOperationException or NotSupportedException or ArgumentException)
                && !string.IsNullOrWhiteSpace(effectiveRaw)
                && !EmbeddedCodeTokenPattern.IsMatch(effectiveRaw)
                && effectiveCode is CoreErrorCode.InvalidState
                    or CoreErrorCode.NotFound
                    or CoreErrorCode.AccessDenied
                    or CoreErrorCode.Unsupported
                    or CoreErrorCode.FileNotFound
                    or CoreErrorCode.InvalidParameter
                    or CoreErrorCode.MethodFailed
                    or CoreErrorCode.None;

            string resolved = preserveCallerSpecificText
                ? effectiveRaw!
                : CoreErrorMessageResolver.ResolveDiagnostic(effectiveCode, effectiveArgs, exception, effectiveRaw);
            bool usesRawLines = preserveCallerSpecificText
                || effectiveCode is CoreErrorCode.MethodFailed
                    or CoreErrorCode.InvalidParameter
                    or CoreErrorCode.None
                    or CoreErrorCode.Unsupported
                    or CoreErrorCode.FileNotFound;

            var cleanedResolved = FormatWmiLines(resolved, uiCulture);
            string summary;
            string detail;

            if (cleanedResolved.Count == 0 || ContainsCjkWhenNonChinese(string.Join("\n", cleanedResolved.Select(l => l.Text)), uiCulture))
            {
                string fallback = CleanDisplayText(GetLocalizedFallback(effectiveCode), uiCulture);
                summary = fallback;
                detail = fallback;
            }
            else if (usesRawLines)
            {
                summary = ExtractSummary(cleanedResolved);
                detail = string.Join("\n", cleanedResolved.Select(l => l.Text));
            }
            else
            {
                summary = cleanedResolved[0].Text;
                var detailLines = cleanedResolved.Select(l => l.Text).ToList();

                // 若存在不同的清洗后原始说明且不含跨语种 CJK 泄漏，则保留到详情供弹窗查看
                if (!string.IsNullOrWhiteSpace(effectiveRaw)
                    && effectiveCode is not CoreErrorCode.StartFailedUnsupported)
                {
                    var cleanedRaw = FormatWmiLines(effectiveRaw, uiCulture);
                    foreach (var line in cleanedRaw)
                    {
                        if (ContainsCjkWhenNonChinese(line.Text, uiCulture))
                            continue;
                        if (!ContainsNormalizedLine(detailLines, line.Text))
                            detailLines.Add(line.Text);
                    }
                }

                detail = string.Join("\n", detailLines);
            }

            if (string.IsNullOrWhiteSpace(summary))
                summary = CleanDisplayText(GetLocalizedFallback(effectiveCode), uiCulture);
            if (string.IsNullOrWhiteSpace(detail))
                detail = summary;

            string errorKind = ResolveErrorKindString(kind, fallbackErrorKind);
            return new PresentedError(summary, detail, effectiveCode, errorKind);
        }
        finally
        {
            if (switched)
                CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    public static string? ResolveConditionReason(VmModificationCondition condition, CultureInfo? culture = null)
    {
        if (condition.CanModify) return null;
        var uiCulture = culture ?? SR.Culture ?? CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentUICulture;
        bool switched = !uiCulture.Equals(previousCulture);
        if (switched)
            CultureInfo.CurrentUICulture = uiCulture;

        try
        {
            var resolved = CoreErrorMessageResolver.ResolveConditionReason(condition);
            if (string.IsNullOrWhiteSpace(resolved))
                return CleanDisplayText(SR.Cond_UnsupportedVmVersion, uiCulture);
            var cleaned = FormatWmiText(resolved, uiCulture);
            if (string.IsNullOrWhiteSpace(cleaned) || ContainsCjkWhenNonChinese(cleaned, uiCulture))
                return CleanDisplayText(SR.Cond_UnsupportedVmVersion, uiCulture);
            return cleaned;
        }
        finally
        {
            if (switched)
                CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    public static string FormatWmiText(string? rawText, CultureInfo? culture = null)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return string.Empty;
        var uiCulture = culture ?? SR.Culture ?? CultureInfo.CurrentUICulture;
        var lines = FormatWmiLines(rawText, uiCulture);
        if (lines.Count == 0)
            return CleanDisplayText(rawText.Trim(), uiCulture);
        return string.Join("\n", lines.Select(l => l.Text));
    }

    public static string CleanDisplayText(string? text, CultureInfo? culture = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var uiCulture = culture ?? SR.Culture ?? CultureInfo.CurrentUICulture;
        bool isZh = IsChineseCulture(uiCulture);
        char comma = isZh ? '\uff0c' : ',';
        return LocalizeRuntimeKeys(text, uiCulture)
            .Replace('\u003b', comma)
            .Replace('\uff1b', comma)
            .Replace('\u00b7', ' ')
            .Trim();
    }

    internal static bool ContainsCjkWhenNonChinese(string? text, CultureInfo? culture = null)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (IsChineseCulture(culture ?? SR.Culture ?? CultureInfo.CurrentUICulture))
            return false;
        foreach (char ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
                return true;
        }
        return false;
    }

    private static List<CleanedLine> FormatWmiLines(string rawText, CultureInfo uiCulture)
    {
        var results = new List<CleanedLine>();
        if (string.IsNullOrWhiteSpace(rawText))
            return results;

        bool isZh = IsChineseCulture(uiCulture);
        string normalized = rawText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        // 先合并行首孤立标点（如 Hyper-V 的 "%%2147749889 (0x80041001)\n。(虚拟机 ID ...)"）
        normalized = LeadingPunctuationBreakPattern.Replace(normalized, "$1");

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmedRaw = rawLine.Trim();
            if (trimmedRaw.Length == 0)
                continue;

            bool isWrapper = IsGenericWmiWrapperLine(trimmedRaw);
            string line = GuidAnnotationPattern.Replace(trimmedRaw, string.Empty);
            line = ExpandWmiPlaceholders(line, uiCulture, isZh);
            line = MultiSpacePattern.Replace(line, " ");
            line = SpaceBeforeCjkPunctPattern.Replace(line, "$1");
            line = DuplicateZhPeriodPattern.Replace(line, "。");
            line = TrailingColonPattern.Replace(line, string.Empty);
            line = CleanDisplayText(line, uiCulture);
            line = MultiSpacePattern.Replace(line, " ");

            if (line.Length == 0 || line is "。" or "." or ":" or "：")
                continue;

            string key = NormalizeDedupKey(line);
            if (key.Length == 0 || !seenKeys.Add(key))
                continue;

            results.Add(new CleanedLine(line, isWrapper));
        }

        return results;
    }

    private static string ExpandWmiPlaceholders(string line, CultureInfo uiCulture, bool isZh)
    {
        if (!line.Contains("%%", StringComparison.Ordinal))
            return line;

        return WmiPlaceholderPattern.Replace(line, match =>
        {
            string colonPrefix = match.Groups[1].Value;
            string decToken = match.Groups[2].Value;
            string hexToken = match.Groups[3].Value;

            uint? code = null;
            if (uint.TryParse(decToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint parsedDec))
                code = parsedDec;
            else if (hexToken.Length == 8 && uint.TryParse(hexToken, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsedHex))
                code = parsedHex;

            string? expanded = code.HasValue ? TryResolveStatusCodeText(code.Value, uiCulture, isZh) : null;
            if (!string.IsNullOrWhiteSpace(expanded))
            {
                string sep = string.IsNullOrEmpty(colonPrefix)
                    ? string.Empty
                    : (isZh ? "：" : ": ");
                return sep + expanded;
            }

            // 无法解析的占位符：移除 %%<digits> 噪声，避免留下悬空冒号
            return string.Empty;
        });
    }

    private static string? TryResolveStatusCodeText(uint code, CultureInfo uiCulture, bool isZh)
    {
        if (KnownStatusMessages.TryGetValue(code, out var known))
            return isZh ? known.Zh : known.En;

        // 仅对标准 HRESULT / NTSTATUS 或 Win32 错误尝试 FormatMessageW 安全回退
        if (!OperatingSystem.IsWindows())
            return null;

        uint lookupCode = (code & 0xFFFF0000u) == 0x80070000u ? (code & 0xFFFFu) : code;
        if (lookupCode == 0)
            return null;

        uint preferredLang = isZh ? LangIdZhCn : LangIdEnUs;
        string? formatted = TryFormatSystemMessage(lookupCode, preferredLang)
            ?? TryFormatSystemMessage(lookupCode, 0);

        if (string.IsNullOrWhiteSpace(formatted))
            return null;

        string cleaned = formatted
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim()
            .TrimEnd('.', '。', '!', '！');

        if (cleaned.Length == 0 || ContainsCjkWhenNonChinese(cleaned, uiCulture))
            return null;

        return CleanDisplayText(cleaned, uiCulture);
    }

    private static string? TryFormatSystemMessage(uint messageId, uint languageId)
    {
        try
        {
            var buffer = new char[512];
            uint len = FormatMessageW(
                FormatMessageFromSystem | FormatMessageIgnoreInserts,
                IntPtr.Zero,
                messageId,
                languageId,
                buffer,
                (uint)buffer.Length,
                IntPtr.Zero);
            return len > 0 ? new string(buffer, 0, (int)len) : null;
        }
        catch
        {
            return null;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FormatMessageW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint FormatMessageW(
        uint dwFlags,
        IntPtr lpSource,
        uint dwMessageId,
        uint dwLanguageId,
        [Out] char[] lpBuffer,
        uint nSize,
        IntPtr arguments);

    private static bool IsGenericWmiWrapperLine(string rawLine)
    {
        if (GenericWmiCodePattern.IsMatch(rawLine))
            return true;
        if (WrapperPrefixPattern.IsMatch(rawLine) && EmbeddedCodeTokenPattern.IsMatch(rawLine))
            return true;
        return false;
    }

    private static string ExtractSummary(IReadOnlyList<CleanedLine> lines)
    {
        if (lines.Count == 0)
            return string.Empty;
        if (lines.Count == 1)
            return lines[0].Text;

        if (lines[0].IsGenericWrapper)
        {
            for (int i = 1; i < lines.Count; i++)
            {
                if (!lines[i].IsGenericWrapper && lines[i].Text.Length >= 4)
                    return lines[i].Text;
            }
        }

        return lines[0].Text;
    }

    private static bool ContainsNormalizedLine(IReadOnlyList<string> existing, string candidate)
    {
        string key = NormalizeDedupKey(candidate);
        if (key.Length == 0) return true;
        foreach (string item in existing)
        {
            if (string.Equals(NormalizeDedupKey(item), key, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string NormalizeDedupKey(string line) =>
        line.Trim().TrimEnd('。', '.', '!', '！');

    private static string GetLocalizedFallback(CoreErrorCode code) => code switch
    {
        CoreErrorCode.Unsupported => SR.Err_Unsupported,
        CoreErrorCode.FileNotFound => SR.Err_FileNotFound,
        CoreErrorCode.InvalidParameter => SR.Err_InvalidParameter,
        CoreErrorCode.InvalidState => SR.Err_InvalidState,
        CoreErrorCode.AccessDenied => SR.Err_AccessDenied,
        CoreErrorCode.NotFound => SR.Err_NotFound,
        CoreErrorCode.MethodFailed => SR.Err_MethodFailed,
        _ => SR.Err_GenericDefault
    };

    private static ApiErrorKind MapExceptionKind(Exception exception) => exception switch
    {
        OperationCanceledException => ApiErrorKind.Cancelled,
        UnauthorizedAccessException or System.Security.SecurityException => ApiErrorKind.AccessDenied,
        NotSupportedException => ApiErrorKind.Unsupported,
        ArgumentException or FormatException or OverflowException => ApiErrorKind.InvalidArgument,
        InvalidOperationException => ApiErrorKind.OperationFailed,
        _ => ApiErrorKind.OperationFailed
    };

    private static string ResolveErrorKindString(ApiErrorKind kind, string? fallbackErrorKind)
    {
        if (kind != ApiErrorKind.None && kind != ApiErrorKind.Unspecified && Enum.IsDefined(kind))
            return kind.ToString();
        if (!string.IsNullOrWhiteSpace(fallbackErrorKind)
            && !string.Equals(fallbackErrorKind, "None", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fallbackErrorKind, "Unspecified", StringComparison.OrdinalIgnoreCase))
            return fallbackErrorKind.Trim();
        return nameof(ApiErrorKind.OperationFailed);
    }

    private static bool IsChineseCulture(CultureInfo culture) =>
        culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
}
