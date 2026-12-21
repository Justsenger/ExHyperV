using System.IO;
using System.Runtime.InteropServices;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

// 只补当前系统自己的组件，不修改 SKU，不提供任意包安装入口。
internal static class HyperVFeatureInstaller
{
    internal static Task<ApiResponse> EnableAsync() => EnableAsync(new WindowsBackend());

    // 只在系统明确不认识功能且没有本地注册路径时阻止启用。读取失败不等同于组件缺失。
    internal static async Task<string?> GetEnableBlockReasonAsync()
    {
        var backend = new WindowsBackend();
        var edition = backend.ReadEdition();
        var query = await backend.GetFeatureStateAsync(FeatureName(edition.Server)).ConfigureAwait(false);
        if (!query.Success || !query.IsEmpty) return null;
        if (!edition.Home || edition.Server) return SR.HyperV_FeatureUnrecognizedNoLocalPath;
        return backend.FindPackages().Length == 0 ? SR.HyperV_InstallManifestMumNotFound : null;
    }

    private static string FeatureName(bool server) => server ? "Microsoft-Hyper-V" : "Microsoft-Hyper-V-All";

    internal interface IBackend
    {
        (bool Server, bool Home) ReadEdition();
        Task<ApiResponse<DismFeatureState>> GetFeatureStateAsync(string feature);
        string[] FindPackages();
        Task<ApiResponse> AddPackageAsync(string path);
        Task<DismFeatureOperation> EnableFeatureAsync(string feature);
    }

    internal static async Task<ApiResponse> EnableAsync(IBackend backend)
    {
        var steps = new List<OperationStepResult>();
        bool restart = false;
        bool submitted = false;
        ApiResponse Finish(ApiResponse response) => response.WithRestartRequired(restart).WithSteps(steps);
        try
        {
            var edition = backend.ReadEdition();
            string feature = FeatureName(edition.Server);
            var query = await backend.GetFeatureStateAsync(feature).ConfigureAwait(false);
            if (!query.Success) return Finish(QueryFailure(feature, query));
            if (query.IsEmpty)
            {
                // 家庭版兼容入口只使用原已支持的本机客户端包，不转换 SKU。
                if (!edition.Home || edition.Server)
                    return Finish(ApiResponse.Fail(SR.HyperV_FeatureUnrecognizedNoLocalPath,
                        kind: ApiErrorKind.Unsupported));
                string[] packages = backend.FindPackages();
                if (packages.Length == 0)
                    return Finish(ApiResponse.Fail(SR.HyperV_InstallManifestMumNotFound,
                        kind: ApiErrorKind.Unsupported));
                foreach (string package in packages)
                {
                    submitted = true;
                    var added = await backend.AddPackageAsync(package).ConfigureAwait(false);
                    if (added.RequiresRestart) added = added.WithRestartReason(RestartReason.PackageRegistration);
                    restart |= added.RequiresRestart;
                    steps.Add(OperationStepResult.From("AddHomePackage", added) with { ResourceId = Path.GetFileName(package) });
                    if (!added.Success && added.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired or ApiErrorKind.AccessDenied)
                        return Finish(added);
                }
                // 并存的旧修订或不适用候选不要求全部成功；保留逐包诊断，随后只重查一次。
                query = await backend.GetFeatureStateAsync(feature).ConfigureAwait(false);
                if (!query.Success) return Finish(QueryFailure(feature, query));
                if (query.IsEmpty)
                    return Finish(ApiResponse.Fail(SR.HyperV_FeatureUnrecognizedAfterRegister,
                        kind: ApiErrorKind.Unsupported));
            }

            string[] required = edition.Server
                ? [feature, "Microsoft-Hyper-V-Offline", "Microsoft-Hyper-V-Online"]
                : [feature, "Microsoft-Hyper-V", "Microsoft-Hyper-V-Hypervisor", "Microsoft-Hyper-V-Services"];
            var states = new Dictionary<string, DismFeatureState>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in required)
            {
                var state = name == feature ? query : await backend.GetFeatureStateAsync(name).ConfigureAwait(false);
                if (!state.HasData) return Finish(QueryFailure(name, state));
                states[name] = state.Data;
            }
            // 在任何功能修改前核对整组，不能先修改 A 才发现 B 处于待完成或异常状态。
            foreach (var (name, state) in states)
            {
                var invalid = ValidateState(name, state, allowInstallPending: restart);
                if (invalid != null) return Finish(invalid);
            }
            foreach (string name in required)
            {
                // 前面的启用可能已连带改变子功能，执行前重新查询，避免重复提交。
                var state = await backend.GetFeatureStateAsync(name).ConfigureAwait(false);
                if (!state.HasData) return Finish(QueryFailure(name, state));
                var invalid = ValidateState(name, state.Data, allowInstallPending: restart);
                if (invalid != null) return Finish(invalid);
                if (state.Data == DismFeatureState.Installed || state.Data == DismFeatureState.InstallPending) continue;
                submitted = true;
                var enabled = await backend.EnableFeatureAsync(name).ConfigureAwait(false);
                if (enabled.Response.RequiresRestart)
                    enabled = enabled with { Response = enabled.Response.WithRestartReason(RestartReason.WindowsFeatureChange) };
                restart |= enabled.Response.RequiresRestart;
                steps.Add(OperationStepResult.From("EnableFeature", enabled.Response) with { ResourceId = name });
                steps.AddRange(enabled.Response.Steps.Select(step => step with { ResourceId = name }));
                if (!enabled.Response.Success) return Finish(enabled.Response);
                // 每次调用均结束映像会话；这里重新打开查询，也覆盖 RELOAD_IMAGE_SESSION_REQUIRED。
                var actual = await backend.GetFeatureStateAsync(name).ConfigureAwait(false);
                if (!actual.HasData) return Finish(QueryFailure(name, actual));
                if (actual.Data != DismFeatureState.Installed && !(restart && actual.Data == DismFeatureState.InstallPending))
                    return Finish(ApiResponse.Fail(SR.HyperV_DismFeatureEnableUnconfirmed(name,actual.Data),
                        enabled.NativeCode, ApiErrorSource.Win32, kind: ApiErrorKind.InvalidState));
            }
            // 顶层 Enabled 不替代必要子功能复核；本检查仍不等于文件完整性或运行就绪。
            foreach (string name in required)
            {
                var actual = await backend.GetFeatureStateAsync(name).ConfigureAwait(false);
                if (!actual.HasData) return Finish(QueryFailure(name, actual));
                if (actual.Data != DismFeatureState.Installed && !(restart && actual.Data == DismFeatureState.InstallPending))
                    return Finish(ApiResponse.Fail(SR.HyperV_RequiredFeatureNotConfirmedEnabled(name,actual.Data),
                        kind: ApiErrorKind.InvalidState));
            }
            return Finish(ApiResponse.Ok());
        }
        catch (Exception error)
        {
            return Finish(ApiResponse.Fail(SR.HyperV_ComponentProcessingUnconfirmed(error.Message), error.HResult,
                ApiErrorSource.Win32, error,
                submitted ? ApiErrorKind.OutcomeUnknown : error is UnauthorizedAccessException
                    ? ApiErrorKind.AccessDenied : ApiErrorKind.OperationFailed));
        }
    }

    private static ApiResponse? ValidateState(string name, DismFeatureState state, bool allowInstallPending)
        => state switch
        {
            DismFeatureState.Installed or DismFeatureState.Staged or DismFeatureState.Removed => null,
            DismFeatureState.InstallPending when allowInstallPending => null,
            DismFeatureState.InstallPending or DismFeatureState.UninstallPending => ApiResponse.Fail(
                SR.HyperV_FeaturePendingComponentChanges(name,state),
                kind: ApiErrorKind.InvalidState),
            _ => ApiResponse.Fail(SR.HyperV_FeatureStateBlockedModify(name,state), kind: ApiErrorKind.InvalidState)
        };

    private static ApiResponse QueryFailure(string name, ApiResponse<DismFeatureState> result)
        => result.Success ? ApiResponse.Fail(SR.HyperV_RequiredFeatureUnrecognized(name), kind: ApiErrorKind.Unsupported)
            : ApiResponse.Fail(SR.HyperV_FeatureQueryFailed(name,result.Error), result.Code,
                result.ErrorSource, result.Exception, result.ErrorKind);
    // CBS 包文件名包含包名、发布者、公用架构、语言和包自身版本。
    // 保留语言资源和本机并存的修订号；最终适用性与签名由 Windows 检查。
    internal static string[] SelectLocalPackages(IEnumerable<string> paths, string architecture)
    {
        const string prefix = "Microsoft-Hyper-V-";
        const string suffix = "-Package";
        var candidates = new List<string>();
        bool hasClientBase = false;
        foreach (string path in paths)
        {
            if (!Path.GetExtension(path).Equals(".mum", StringComparison.OrdinalIgnoreCase)) continue;
            string[] identity = Path.GetFileNameWithoutExtension(path).Split('~');
            if (identity.Length != 5 || !identity[1].Equals("31bf3856ad364e35", StringComparison.OrdinalIgnoreCase)
                || !identity[2].Equals(architecture, StringComparison.OrdinalIgnoreCase)
                || !Version.TryParse(identity[4], out var version) || version.Revision < 0) continue;
            string name = identity[0];
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                || name.Length <= prefix.Length + suffix.Length) continue;
            string family = name[prefix.Length..^suffix.Length];
            if (!ClientPackageFamilies.Contains(family)) continue;
            candidates.Add(path);
            if (family.Equals("ClientEdition", StringComparison.OrdinalIgnoreCase) && identity[3].Length == 0)
                hasClientBase = true;
        }
        return hasClientBase ? candidates.Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    }

    private static readonly HashSet<string> ClientPackageFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "ClientEdition", "ClientEdition-WOW64", "Hypervisor", "Hypervisor-merged", "Hypervisor-onecore",
        "Offline", "Offline-merged", "Offline-Common", "Offline-Common-merged", "Offline-Core-Group",
        "Offline-Core-Group-merged", "Offline-Core-Group-onecore", "Offline-Core-Group-vm",
        "Online", "Online-Services", "Online-Services-merged", "Online-Services-vm",
        "Package-base", "Package-base-merged", "Services"
    };

    internal static (bool Server, bool Home) ResolveEdition(string? productType, string? editionId)
    {
        if (productType is not ("WinNT" or "ServerNT" or "LanmanNT"))
            throw new InvalidOperationException(SR.HyperV_WindowsProductTypeUnknown);

        string edition = (editionId ?? string.Empty).Trim();
        if (edition.Length > 0)
        {
            if (HostProductTypeService.IsGenuineServerEdition(edition))
                return (true, false);

            bool home = edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase);
            return (false, home);
        }

        return (productType is "ServerNT" or "LanmanNT", false);
    }

    private sealed class WindowsBackend : IBackend
    {
        public (bool Server, bool Home) ReadEdition()
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var product = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            string? type = product?.GetValue("ProductType") as string;
            using var version = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string? edition = version?.GetValue("EditionID") as string;
            return ResolveEdition(type, edition);
        }

        public Task<ApiResponse<DismFeatureState>> GetFeatureStateAsync(string feature) => DismApi.GetFeatureStateAsync(feature);
        public Task<DismFeatureOperation> EnableFeatureAsync(string feature) => DismApi.EnableFeatureWithResultAsync(feature, enableAll: true);
        public string[] FindPackages()
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "servicing", "Packages");
            string architecture = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "amd64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                _ => throw new PlatformNotSupportedException(SR.HyperV_ComponentArchitectureUnknown)
            };
            return SelectLocalPackages(Directory.EnumerateFiles(directory, "Microsoft-Hyper-V-*.mum"), architecture);
        }

        public async Task<ApiResponse> AddPackageAsync(string path)
        {
            var added = await DismApi.AddPackageAsync(path).ConfigureAwait(false);
            return added.RequiresRestart ? added.WithRestartReason(RestartReason.PackageRegistration) : added;
        }
    }
}
