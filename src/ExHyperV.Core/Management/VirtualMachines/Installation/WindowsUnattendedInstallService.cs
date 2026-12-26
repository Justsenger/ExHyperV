using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>从新建回执启动一次 Windows 安装，按虚拟机身份恢复观察并清理双光盘。</summary>
public static class WindowsUnattendedInstallService
{
    private static readonly ConcurrentDictionary<Guid, byte> Observers = new();
    private static string Gate(Guid vm) => "!windows-install:" + vm.ToString("N");

    /// <summary>按应答文件实际使用的计算机名校验本地管理员名称。</summary>
    /// <param name="vmId">本轮创建的虚拟机 GUID，用于非 ASCII 计算机名的回退。</param>
    /// <param name="computerName">拟传给安装入口的计算机名称。</param>
    /// <param name="administrator">拟创建的本地账户名。</param>
    /// <returns>通过账户命名、保留名和计算机重名检查时为 true。</returns>
    public static bool IsValidAdministratorName(Guid vmId, string computerName, string administrator) =>
        vmId != Guid.Empty && computerName != null && !string.Equals(computerName, administrator, StringComparison.OrdinalIgnoreCase)
        && UnattendAnswerBuilder.IsValidAccount(administrator, UnattendAnswerBuilder.ComputerName(computerName, vmId));

    /// <summary>重新探测已挂载的系统 ISO，核实新建空盘并提交唯一一次冷启动。</summary>
    /// <param name="creation">本进程本轮成功的单台新建虚拟机回执，须使用新建 VHDX。</param>
    /// <param name="isoPath">该虚拟机创建时挂载的 Windows 安装 ISO。</param>
    /// <param name="generation">向导探测时选择的虚拟机代数。</param>
    /// <param name="imageIndex">所选安装映像的 INDEX。</param>
    /// <param name="language">该索引支持的 Windows 语言标签。</param>
    /// <param name="computerName">期望的计算机名，转换为最多 15 个 ASCII 字节。</param>
    /// <param name="administrator">新建本地管理员名称。</param>
    /// <param name="password">本地账户密码。Client 可传空串或 null，Server 和 Server Core 须传非空密码。</param>
    /// <param name="autoLogon">是否启用一次自动登录。</param>
    /// <param name="labConfig">是否写入五项安装环境硬件检查选项。</param>
    /// <param name="bypassNro">是否设置 OOBE 网络要求选项。</param>
    /// <param name="cancellationToken">取消准备或首启辅助，已提交的启动仅允许重连。</param>
    /// <returns>已持久化的安装阶段与清理结果。提交前条件失败会抛出异常。</returns>
    public static async Task<WindowsInstallStatus> StartInstallAsync(VmCreationResult creation, string isoPath,
        int generation, int imageIndex, string language, string computerName, string administrator, string? password,
        bool autoLogon, bool labConfig, bool bypassNro, CancellationToken cancellationToken = default)
    {
        if (creation?.NewInstallDisk is not { } target || !creation.Success || creation.VmId != target.VmId ||
            creation.RegistrationState != VmRegistrationState.Registered || creation.ConfigurationIssues.Count != 0 ||
            creation.DiskPath != target.Path || generation != target.Generation || creation.InitialPowerChange == null)
            throw new InvalidOperationException("A successful new-disk creation receipt is required.");
        var vm = target.VmId;
        var status = await HostResourceLock.RunAsync(Gate(vm), async () =>
        {
            var previous = InstallJournal.Load(vm);
            if (previous != null && (previous.ColdBootStarted || previous.Phase != WindowsInstallPhase.Exited))
                throw new InvalidOperationException("An installation already exists for this VM.");
            if (!Path.GetExtension(isoPath).Equals(".iso", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected an ISO.");
            using var source = File.OpenRead(isoPath);
            var probe = WindowsInstallationMedia.Probe(source, generation, RuntimeInformation.OSArchitecture, cancellationToken);
            var edition = probe.Editions.SingleOrDefault(e => e.Index == imageIndex);
            if (!probe.IsSupported || edition is not { IsCompatible: true, RequiresKeyWarning: false })
                throw new InvalidOperationException(probe.UnsupportedReason ?? "Unsupported edition.");
            var drives = Data(await VmStorageService.GetVmStorageItemsAsync(vm));
            var system = InstallDvd.Capture(drives.Single(d => d.DriveType == "DvdDrive"));
            if (!SamePath(system.Path, isoPath) || system.FileId != HostDiskResource.Image(source.SafeFileHandle))
                throw new InvalidOperationException("Installation DVD changed.");
            var disk = drives.Single(d => d.DriveType == "HardDisk");
            var state = Data(await VmConfigurationState.ReadAsync(vm));
            if (!state.IsPoweredOff || state.Generation != generation || disk.MediaFileToken != target.FileId)
                throw new InvalidOperationException("Installation target changed.");
            var journal = new InstallJournal { RunToken = Guid.NewGuid(), Disk = target, DiskSelection = disk.SelectionToken,
                System = system, IsServerCore = edition.IsServerCore, AutoLogonEnabled = autoLogon };
            var xml = UnattendAnswerBuilder.Build(vm, journal.RunToken, edition, generation, computerName,
                administrator, password, language, autoLogon, labConfig, bypassNro);
            journal.Save();
            try
            {
                journal.BuildIso(xml, edition.UseImageIndexDeployment);
                if (HostDiskResource.Image(journal.IsoPath) != journal.IsoId) throw new IOException("Answer ISO changed.");
                journal.Save();
                cancellationToken.ThrowIfCancellationRequested();
                var systemDrive = drives.Single(system.Matches);
                // BIOS has a single optical boot class. Keep the system DVD in its original
                // lower IDE position, with the answer device immediately after it.
                if (generation == 1 && (systemDrive.ControllerType != "IDE" || systemDrive.ControllerNumber != 1 || systemDrive.ControllerLocation != 0))
                    throw new InvalidOperationException("Unexpected BIOS DVD order.");
                var slot = generation == 1 ? new VmStorageSlot("IDE", 1, 1)
                    : VmStorageService.GetBestSlot(2, false, "DvdDrive", drives).Slot ?? throw new InvalidOperationException("No DVD slot.");
                journal.AttachRequested = true;
                journal.Save();
                var attached = await VmStorageService.AddDriveAsync(vm, new VmStorageAddRequest { DriveType = "DvdDrive",
                    ControllerType = slot.ControllerType, ControllerNumber = slot.ControllerNumber, Location = slot.Location, PathOrNumber = journal.IsoPath });
                if (!attached.HasData)
                {
                    journal.AttachRequested = attached.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired;
                    throw new InvalidOperationException("Auxiliary DVD attachment failed.");
                }
                journal.Answer = await FindAnswer(journal) ?? throw new InvalidOperationException("Auxiliary DVD changed.");
                journal.AnswerResult = "Pending";
                journal.Save();
                using var answerPin = File.OpenRead(journal.IsoPath);
                if (HostDiskResource.Image(answerPin.SafeFileHandle) != journal.IsoId) throw new IOException("Answer ISO changed.");
                Stopwatch? bootClock = null;
                DateTime bootStartUtc = DateTime.UtcNow;
                await VmStorageService.WithInstallTargetAsync(target, async current =>
                {
                    if (current.Count != 3 || !current.Any(system.Matches) || !current.Any(journal.Answer.Matches) ||
                        !current.Any(d => d.DriveType == "HardDisk" && d.SelectionToken == journal.DiskSelection))
                        throw new InvalidOperationException("Attachment inventory changed.");
                    var order = Data(await VmBootService.GetBootOrderAsync(vm));
                    journal.Boot = VmBootService.PlanInstallBoot(order, target.Path, system.Path, journal.IsoPath);
                    await ApplyInstallBootAndRecordAsync(journal,
                        () => VmBootService.ApplyInstallBootAsync(vm, order, journal.Boot), j => j.Save());
                    var readback = Data(await VmBootService.GetBootOrderAsync(vm));
                    var verified = VmBootService.PlanInstallBoot(readback, target.Path, system.Path, journal.IsoPath);
                    if (!verified.Original.SequenceEqual(journal.Boot.Installed)) throw new InvalidOperationException("Boot order changed.");
                    // Firmware updates are separate VMMS jobs. Re-read the configuration after that wait.
                    var latest = Data(await VmStorageService.GetVmStorageItemsAsync(vm));
                    if (latest.Count != 3 || !latest.Any(system.Matches) || !latest.Any(journal.Answer.Matches) ||
                        !latest.Any(d => d.DriveType == "HardDisk" && d.MediaFileToken == target.FileId &&
                            d.SelectionToken == journal.DiskSelection) ||
                        Data(await VmCheckpointService.GetCheckpointNodesAsync(vm)).Any(n => !n.IsLogicalNode))
                        throw new InvalidOperationException("VM storage changed during boot configuration.");
                    var power = Data(await WmiApi.QueryFirstAsync($"SELECT EnabledState, TimeOfLastStateChange FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vm)}",
                        o => (State: Convert.ToUInt16(o["EnabledState"]), Changed: o["TimeOfLastStateChange"]?.ToString() ?? "")));
                    if (power.State != 3 || power.Changed != creation.InitialPowerChange) throw new InvalidOperationException("VM has already changed power state.");
                    cancellationToken.ThrowIfCancellationRequested();
                    journal.ColdBootStarted = true;
                    journal.Phase = WindowsInstallPhase.OutcomeUnknown;
                    bootStartUtc = DateTime.UtcNow.AddSeconds(-1);
                    journal.BootRequestedUtc = bootStartUtc;
                    journal.Save(); // Write-ahead fence. Recovery has no route back to this power request.
                    var powerOn = await WmiApi.InvokeAsync($"SELECT * FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vm)}",
                        "RequestStateChange", p => p["RequestedState"] = (ushort)2);
                    journal.PowerOnConfirmed = powerOn.Success;
                    journal.PowerOnRejected = !powerOn.Success && powerOn.ErrorKind != ApiErrorKind.OutcomeUnknown;
                    journal.LastError = powerOn.Success ? null : NormalizeInstallError(powerOn.Error);
                    journal.Phase = powerOn.Success ? Waiting(journal) : WindowsInstallPhase.OutcomeUnknown;
                    journal.Save();
                    if (powerOn.Success) bootClock = Stopwatch.StartNew();
                    return powerOn.Success;
                });
                if (journal.PowerOnConfirmed && bootClock != null)
                {
                    var (burstBytes, absoluteBytes) = ComputeBootReadThresholds(probe.ElToritoImageBytes, probe.BootWimBytes);
                    var boot = await AssistFirstBootAsync(journal, bootStartUtc, bootClock, burstBytes, absoluteBytes, cancellationToken);
                    if (boot.FirmwareFailure != null)
                    {
                        if (ApplyBootObservation(journal, journal.RunToken, new(0, boot.FirmwareFailure), DateTime.UtcNow))
                            journal.Save();
                    }
                    else if (!string.IsNullOrWhiteSpace(boot.FailureReason))
                    {
                        journal.LastError = NormalizeInstallError(boot.FailureReason);
                        journal.CanRefineBootFailure = boot.CanRefine;
                        journal.Phase = WindowsInstallPhase.OutcomeUnknown;
                        journal.Save();
                    }
                }
            }
            catch (Exception error) when (journal.ColdBootStarted || journal.BootOrderPending)
            {
                // A pending firmware or power submission can still be using the installation media.
                if (string.IsNullOrWhiteSpace(journal.LastError))
                    journal.LastError = NormalizeInstallError(error.Message);
                journal.Save();
            }
            catch (Exception error)
            {
                journal.ExitRequested = true;
                journal.LastError = NormalizeInstallError(error.Message);
                journal.Phase = WindowsInstallPhase.CleanupPending;
                journal.Save();
                await Cleanup(journal);
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(error.Message)
                        ? "Installation preparation failed. Inspect the saved cleanup status."
                        : error.Message,
                    error);
            }
            return journal.Status;
        }, cancellationToken).ConfigureAwait(false);
        Observe(vm);
        return status;
    }

    /// <summary>读取指定虚拟机最近保存的安装状态。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <returns>非秘密状态快照，尚无安装记录时为 null。</returns>
    public static WindowsInstallStatus? GetStatus(Guid vmId) => InstallJournal.Load(vmId)?.Status;

    /// <summary>恢复持久状态并开始后台观察首次登录，继续已获准的清理。</summary>
    /// <param name="vmId">具有本地安装记录的虚拟机 GUID。</param>
    /// <returns>本次重连后的安装状态。</returns>
    public static async Task<WindowsInstallStatus> AttachOrRecoverAsync(Guid vmId)
    {
        var status = await Refresh(vmId, false).ConfigureAwait(false);
        if (!Terminal(status.Phase)) Observe(vmId);
        return status;
    }

    /// <summary>核对来宾就绪状态，并重试剩余介质、临时文件与引导清理。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <returns>逐盘清理状态，尚无就绪标记时继续等待。</returns>
    public static Task<WindowsInstallStatus> RetryCleanupAsync(Guid vmId) => AttachOrRecoverAsync(vmId);

    /// <summary>结束安装观察，按原始身份清理两张介质并恢复安全引导顺序。</summary>
    /// <param name="vmId">用户决定退出安装的虚拟机 GUID。</param>
    /// <returns>退出后的状态或尚待完成的清理。</returns>
    public static Task<WindowsInstallStatus> ExitInstallAsync(Guid vmId) => Refresh(vmId, true);

    internal static WindowsInstallPhase Waiting(InstallJournal j) => j.AutoLogonEnabled ?
        WindowsInstallPhase.WaitingForGuest : WindowsInstallPhase.WaitingForFirstManualLogon;
    private static bool Terminal(WindowsInstallPhase phase) => phase is WindowsInstallPhase.Completed or WindowsInstallPhase.Exited;
    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    private static T Data<T>(ApiResponse<T> result) => result.HasData ? result.Data : throw new InvalidOperationException("Hyper-V inventory unavailable.");

    internal static async Task ApplyInstallBootAndRecordAsync(InstallJournal journal, Func<Task<ApiResponse>> apply,
        Action<InstallJournal> persist)
    {
        journal.BootOrderPending = true;
        journal.Phase = WindowsInstallPhase.OutcomeUnknown;
        persist(journal);
        var result = await apply();
        OperationOutcomeUnknownException.ThrowIfUnknown(result);
        journal.BootOrderPending = false;
        journal.Phase = WindowsInstallPhase.Preparing;
        if (!result.Success) throw new InvalidOperationException("Boot configuration failed.");
        persist(journal);
    }

    private static async Task<InstallDvd?> FindAnswer(InstallJournal j)
    {
        var drives = Data(await VmStorageService.GetVmStorageItemsAsync(j.VmId));
        var item = drives.SingleOrDefault(d => d.DriveType == "DvdDrive" && d.MediaFileToken == j.IsoId &&
            d.DiskType == "Virtual" && SamePath(d.PathOrDiskNumber, j.IsoPath));
        return item == null ? null : InstallDvd.Capture(item);
    }

    internal sealed record BootStoragePerfSample(string Name, ulong WriteOps, ulong ReadBytes);

    internal static string NormalizePerfPath(string fullPath) =>
        Path.GetFullPath(fullPath)
            .Replace('\\', '-')
            .Replace('/', '-')
            .Replace('(', '[')
            .Replace(')', ']');

    internal static bool MatchesPerfPath(string? perfName, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(perfName) || string.IsNullOrWhiteSpace(fullPath)) return false;
        string normalized = NormalizePerfPath(fullPath);
        return perfName.Equals(normalized, StringComparison.OrdinalIgnoreCase)
            || perfName.EndsWith(normalized, StringComparison.OrdinalIgnoreCase);
    }

    internal static BootStoragePerfSample? MatchSingleStoragePerf(IReadOnlyList<BootStoragePerfSample> samples, string path)
    {
        var exact = samples.Where(v => MatchesPerfPath(v.Name, path)).ToArray();
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1) return null;
        string leaf = Path.GetFileName(path).Replace('(', '[').Replace(')', ']');
        if (string.IsNullOrEmpty(leaf)) return null;
        var byLeaf = samples.Where(v => v.Name.Contains(leaf, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byLeaf.Length == 1 ? byLeaf[0] : null;
    }

    internal readonly record struct FirstBootOutcome(bool BootConfirmed, string? FailureReason, bool CanRefine = false,
        BootFailureEvent? FirmwareFailure = null)
    {
        public static FirstBootOutcome Confirmed => new(true, null);
        public static FirstBootOutcome Unverified => new(false, null);
        public static FirstBootOutcome Failed(string reason, bool canRefine = false) => new(false, reason, canRefine);
    }

    internal static (ulong BurstBytes, ulong AbsoluteBytes) ComputeBootReadThresholds(ulong elToritoImageBytes, ulong bootWimBytes)
    {
        const ulong MetadataMarginBytes = 1UL * 1024 * 1024;
        const ulong FallbackElToritoBytes = 3UL * 1024 * 1024;
        const ulong MaxBurstBytes = 16UL * 1024 * 1024;

        ulong preBootCeiling = (elToritoImageBytes > 0 ? elToritoImageBytes : FallbackElToritoBytes) + MetadataMarginBytes;
        ulong wimTarget = bootWimBytes > 0 ? bootWimBytes / 32 : 8UL * 1024 * 1024;
        ulong burstBytes = Math.Clamp(wimTarget, preBootCeiling, MaxBurstBytes);
        if (bootWimBytes > 0 && bootWimBytes / 2 < burstBytes)
            burstBytes = Math.Max(preBootCeiling, bootWimBytes / 2);
        return (burstBytes, preBootCeiling + burstBytes);
    }

    private static Task<FirstBootOutcome> AssistFirstBootAsync(
        InstallJournal j, DateTime bootStartUtc, Stopwatch postPowerClock,
        ulong bootWimBurstBytes, ulong bootWimAbsoluteBytes, CancellationToken cancel)
    {
        return AssistFirstBootCoreAsync(
            j.Disk.Path,
            j.System.Path,
            postPowerClock,
            bootWimBurstBytes,
            bootWimAbsoluteBytes,
            async _ =>
            {
                var hb = await WmiApi.QueryFirstAsync(
                    $"SELECT OperationalStatus FROM Msvm_HeartbeatComponent WHERE SystemName = '{j.VmId:D}'",
                    o => o["OperationalStatus"] as ushort[] ?? []);
                return hb.HasData ? hb.Data! : [];
            },
            async _ =>
            {
                var stats = await WmiApi.QueryAsync(
                    "SELECT Name, WriteOperationsPersec, ReadBytesPersec FROM Win32_PerfRawData_Counters_HyperVVirtualStorageDevice",
                    o => new BootStoragePerfSample(
                        o["Name"]?.ToString() ?? "",
                        Convert.ToUInt64(o["WriteOperationsPersec"] ?? 0UL),
                        Convert.ToUInt64(o["ReadBytesPersec"] ?? 0UL)),
                    WmiScope.CimV2);
                return stats.Data ?? [];
            },
            async _ =>
            {
                var rt = await WmiApi.QueryFirstAsync(
                    $"SELECT EnabledState, OnTimeInMilliseconds FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(j.VmId)}",
                    o => (State: Convert.ToUInt16(o["EnabledState"]), Uptime: Convert.ToUInt64(o["OnTimeInMilliseconds"])));
                return rt.HasData && rt.Data.State is 2 or 3 ? (rt.Data.State == 2, rt.Data.Uptime) : null;
            },
            (minRecordId, _) => Task.FromResult(HyperVBootEventProbe.TryReadBootEvents(j.VmId, bootStartUtc, minRecordId)),
            async key => (await VmInputService.SendKeyAsync(j.VmId, key)).Success,
            async () => (await WmiApi.InvokeAsync(
                $"SELECT * FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(j.VmId)}",
                "RequestStateChange", p => p["RequestedState"] = (ushort)11)).Success,
            ms => Task.Delay(ms, cancel),
            cancel, handled =>
            {
                // A completed reset consumes its triggering summary. Recovery and the observer
                // must begin after that record, even if they attach from another process.
                j.AcknowledgeBootEvent(handled);
                j.Save();
            });
    }

    internal static async Task<FirstBootOutcome> AssistFirstBootCoreAsync(
        string diskPath,
        string systemIsoPath,
        Stopwatch postPowerClock,
        ulong bootWimReadBurstBytes,
        ulong bootWimReadAbsoluteBytes,
        Func<CancellationToken, Task<ushort[]>> readHeartbeat,
        Func<CancellationToken, Task<IReadOnlyList<BootStoragePerfSample>>> readStoragePerf,
        Func<CancellationToken, Task<(bool Running, ulong Uptime)?>> readRuntime,
        Func<ulong, CancellationToken, Task<BootEventObservation?>> readBootEvents,
        Func<uint, Task<bool>> sendBootKey,
        Func<Task<bool>> resetVm,
        Func<int, Task> delayAsync,
        CancellationToken cancel,
        Action<BootEventObservation>? recordHandled = null)
    {
        ulong? baselineIsoReadBytes = null;
        ulong lastEventRecordId = 0;
        int keysSent = 0;
        int resetRetries = 0;
        int consecutiveNotRunning = 0;
        TimeSpan resetSettlingUntil = TimeSpan.Zero;
        const uint Enter = 0x0D;

        while (!cancel.IsCancellationRequested && postPowerClock.Elapsed < TimeSpan.FromSeconds(25))
        {
            var runtime = await readRuntime(cancel);
            if (runtime == null)
            {
                consecutiveNotRunning = 0;
                await delayAsync(200);
                continue;
            }
            if (!runtime.Value.Running)
            {
                consecutiveNotRunning++;
                if (consecutiveNotRunning >= 2 && postPowerClock.Elapsed >= resetSettlingUntil)
                    return FirstBootOutcome.Failed(SR.Install_VmStoppedFirstBoot, canRefine: true);
                await delayAsync(200);
                continue;
            }
            consecutiveNotRunning = 0;
            var rt = runtime.Value;

            var events = await readBootEvents(lastEventRecordId, cancel) ?? default;
            var bootFail = events.Failure;
            if (bootFail is { IsDefinitive: true })
                return FirstBootOutcome.Failed(HyperVBootEventProbe.FormatFailureReason(bootFail, afterInstallBoot: false));
            if (events.OsStartedRecordId != 0)
            {
                recordHandled?.Invoke(new(events.OsStartedRecordId, null));
                return bootFail == null ? FirstBootOutcome.Confirmed :
                    new(false, HyperVBootEventProbe.FormatFailureReason(bootFail, afterInstallBoot: true), true, bootFail);
            }
            var heartbeat = await readHeartbeat(cancel);
            if (heartbeat.Contains((ushort)2)) return FirstBootOutcome.Confirmed;

            var perf = await readStoragePerf(cancel);
            var diskPerf = MatchSingleStoragePerf(perf, diskPath);
            if (diskPerf is { WriteOps: > 0 }) return FirstBootOutcome.Confirmed;

            var isoPerf = MatchSingleStoragePerf(perf, systemIsoPath);
            if (isoPerf != null)
            {
                if (baselineIsoReadBytes == null || isoPerf.ReadBytes < baselineIsoReadBytes.Value)
                    baselineIsoReadBytes = isoPerf.ReadBytes;
                if (isoPerf.ReadBytes >= bootWimReadAbsoluteBytes ||
                    isoPerf.ReadBytes - baselineIsoReadBytes.Value >= bootWimReadBurstBytes)
                    return FirstBootOutcome.Confirmed;
            }

            // 原生 Hyper-V 固件引导失败事件（Event ID 18603）：零图像猜测，直接区分安全启动拦截与引导超时。
            if (bootFail != null)
            {
                lastEventRecordId = bootFail.RecordId;
                if (resetRetries == 0 && await resetVm())
                {
                    recordHandled?.Invoke(events);
                    resetRetries++;
                    resetSettlingUntil = postPowerClock.Elapsed + TimeSpan.FromSeconds(5);
                    baselineIsoReadBytes = null;
                    keysSent = 0;
                    await delayAsync(250);
                    continue;
                }
                // The firmware summary can precede a successful boot by another candidate.
                // Give the background observer a chance to see that receipt.
                return new(false, HyperVBootEventProbe.FormatFailureReason(bootFail, afterInstallBoot: false), true, bootFail);
            }

            if (isoPerf != null)
            {
                // Enter answers the DVD prompt and also selects the default Windows Boot Manager entry.
                if (isoPerf.ReadBytes > 0 && keysSent < 10)
                {
                    await sendBootKey(Enter);
                    keysSent++;
                    await delayAsync(400);
                }
                else
                {
                    await delayAsync(150);
                }
            }
            else
            {
                // 存储性能计数器不可用时降级为运行时长节拍，同时仍保留 Event 18603 与心跳监控。
                if (rt.Uptime >= 450 && keysSent < 10)
                {
                    await sendBootKey(Enter);
                    keysSent++;
                    await delayAsync(500);
                }
                else
                {
                    await delayAsync(200);
                }
            }
        }
        return FirstBootOutcome.Unverified;
    }

    private static void Observe(Guid vm)
    {
        if (Observers.TryAdd(vm, 0)) _ = Task.Run(async () =>
        {
            try
            {
                var elapsed = Stopwatch.StartNew();
                DateTime observeStartUtc = DateTime.UtcNow;
                Guid observedToken = Guid.Empty;
                int consecutiveOffPolls = 0;
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(elapsed.Elapsed >= TimeSpan.FromHours(2) ? 30 : 5));
                    try
                    {
                        var current = InstallJournal.Load(vm);
                        if (current == null) return;
                        if (observedToken != current.RunToken)
                        {
                            observeStartUtc = current.BootRequestedUtc ?? (observedToken == Guid.Empty ? observeStartUtc : DateTime.UtcNow);
                            observedToken = current.RunToken;
                            consecutiveOffPolls = 0;
                            elapsed.Restart();
                        }
                        BootEventObservation? events = null;
                        string? fallback = null;
                        if (CanObserveBootFailure(current))
                        {
                            // A guest can report its stop code immediately before powering off.
                            events = HyperVBootEventProbe.TryReadBootEvents(vm, observeStartUtc, current.BootEventRecordId);
                            if (events is { NewestRecordId: > 0 })
                            {
                                consecutiveOffPolls = 0;
                            }
                            else if (current.Phase != WindowsInstallPhase.OutcomeUnknown)
                            {
                                if (elapsed.Elapsed >= TimeSpan.FromHours(2))
                                    fallback = current.Phase == WindowsInstallPhase.WaitingForGuest ? SR.Install_InitialSetupTimedOut : null;
                                else
                                {
                                    var power = await WmiApi.QueryFirstAsync(
                                        $"SELECT EnabledState FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vm)}",
                                        o => Convert.ToUInt16(o["EnabledState"]));
                                    if (power.HasData) consecutiveOffPolls = power.Data == 3 ? consecutiveOffPolls + 1 : 0;
                                    if (consecutiveOffPolls >= 6) fallback = SR.Install_VmShutDownIncomplete;
                                }
                            }
                        }
                        var status = await Refresh(vm, false, observedToken, events, fallback).ConfigureAwait(false);
                        if (Terminal(status.Phase)) return;
                    }
                    catch (Exception error) when (error is IOException or System.Xml.XmlException or AbandonedMutexException)
                    {
                        // Transient read failure. The saved journal remains the authority on the next poll.
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) CoreDiagnostics.Report("WindowsInstallObserverFault", TraceEventType.Warning, error: ex);
            }
            finally { Observers.TryRemove(vm, out _); }
        });
    }

    private static Task<WindowsInstallStatus> Refresh(Guid vm, bool exit, Guid observedToken = default,
        BootEventObservation? events = null, string? fallback = null) => HostResourceLock.RunAsync(Gate(vm), async () =>
    {
        var journal = InstallJournal.Load(vm) ?? throw new InvalidOperationException("Installation session not found.");
        var status = await RecoverAsync(journal, exit,
            async token =>
            {
                var kvp = await WmiApi.QueryFirstAsync($"SELECT GuestExchangeItems FROM Msvm_KvpExchangeComponent WHERE SystemName = '{vm:D}'",
                    o => o["GuestExchangeItems"] as string[] ?? []);
                return kvp.HasData && GuestReady(kvp.Data!, token);
            }, j => j.Save(), Cleanup, async () =>
            {
                var state = await VmConfigurationState.ReadAsync(vm);
                return state.HasData && state.Data.IsPoweredOff;
            });
        if (ApplyBootObservation(journal, observedToken, events, DateTime.UtcNow, fallback))
        {
            journal.Save();
            return journal.Status;
        }
        return status;
    });

    // An OutcomeUnknown journal may also describe an indeterminate power, firmware or
    // storage operation. Only a previous nonspecific boot observation can be refined.
    private static bool CanObserveBootFailure(InstallJournal journal) =>
        journal.ColdBootStarted && journal.PowerOnConfirmed && !journal.PowerOnRejected && !journal.BootOrderPending &&
        !journal.GuestReady && !journal.ExitRequested &&
        (journal.Phase is WindowsInstallPhase.WaitingForGuest or WindowsInstallPhase.WaitingForFirstManualLogon ||
         journal.Phase == WindowsInstallPhase.OutcomeUnknown && (journal.CanRefineBootFailure ??
             (journal.LastError != null && LegacyGenericBootErrors.Contains(journal.LastError))));

    private static HashSet<string> BootMessages(params string[] keys) =>
        keys.SelectMany(key => new[] { SR.ResourceManager.GetString(key, CultureInfo.InvariantCulture),
            SR.ResourceManager.GetString(key, CultureInfo.GetCultureInfo("zh-CN")) })
        .OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> FirmwareBootErrors =
        BootMessages(nameof(SR.Install_MediaBootFailed), nameof(SR.Install_SystemDiskBootFailed));
    private static readonly HashSet<string> LegacyGenericBootErrors =
        [.. FirmwareBootErrors, .. BootMessages(nameof(SR.Install_VmShutDownIncomplete),
            nameof(SR.Install_VmStoppedFirstBoot), nameof(SR.Install_InitialSetupTimedOut))];

    // A single 18603 can describe a failed DVD prompt while another boot is already under way.
    // The observer polls every five seconds. A later OS start cancels this provisional failure.
    internal static readonly TimeSpan FirmwareFailureGrace = TimeSpan.FromSeconds(30);

    internal static bool ApplyBootObservation(InstallJournal journal, Guid observedToken, BootEventObservation? events,
        DateTime nowUtc, string? fallback = null)
    {
        if (observedToken != journal.RunToken || !CanObserveBootFailure(journal)) return false;
        bool changed = false;
        if (events is { } batch)
        {
            if (batch.OsStartedRecordId > journal.BootEventRecordId)
            {
                bool resume = journal.Phase == WindowsInstallPhase.OutcomeUnknown &&
                    (journal.PendingFirmwareFailureUtc != null || FirmwareBootErrors.Contains(journal.LastError ?? ""));
                journal.AcknowledgeBootEvent(new(batch.OsStartedRecordId, null));
                journal.PendingFirmwareFailureUtc = null;
                if (resume)
                {
                    journal.Phase = Waiting(journal);
                    journal.LastError = null;
                    journal.CanRefineBootFailure = null;
                }
                changed = true;
            }
            if (batch.Failure is { } failure && failure.RecordId > journal.BootEventRecordId)
            {
                journal.AcknowledgeBootEvent(batch);
                changed = true;
                if (failure.IsDefinitive)
                {
                    journal.PendingFirmwareFailureUtc = null;
                    TryRecordBootFailure(journal, observedToken, failure);
                    return true;
                }
                if (journal.Phase != WindowsInstallPhase.OutcomeUnknown)
                    journal.PendingFirmwareFailureUtc ??= nowUtc;
            }
            if (journal.Phase != WindowsInstallPhase.OutcomeUnknown &&
                journal.PendingFirmwareFailureUtc is { } firstSeen && nowUtc - firstSeen >= FirmwareFailureGrace)
            {
                return TryRecordBootFailure(journal, observedToken, new(journal.BootEventRecordId, []),
                    afterInstallBoot: journal.OsStartedRecordId != 0) || changed;
            }
        }
        if (!changed && journal.PendingFirmwareFailureUtc == null && fallback != null)
            return TryRecordBootFailure(journal, observedToken, null, fallback);
        return changed;
    }

    internal static bool TryRecordBootFailure(InstallJournal journal, Guid observedToken,
        BootFailureEvent? failure, string? fallback = null, bool afterInstallBoot = true)
    {
        if (observedToken != journal.RunToken || !CanObserveBootFailure(journal) ||
            (failure == null && string.IsNullOrWhiteSpace(fallback)) ||
            (journal.Phase == WindowsInstallPhase.OutcomeUnknown && failure?.IsDefinitive != true)) return false;
        journal.LastError = NormalizeInstallError(failure == null ? fallback :
            HyperVBootEventProbe.FormatFailureReason(failure, afterInstallBoot));
        journal.CanRefineBootFailure = failure?.IsDefinitive != true;
        journal.Phase = WindowsInstallPhase.OutcomeUnknown;
        return true;
    }

    internal static async Task<WindowsInstallStatus> RecoverAsync(InstallJournal j, bool exit,
        Func<Guid, Task<bool>> ready, Action<InstallJournal> persist, Func<InstallJournal, Task> cleanup,
        Func<Task<bool>>? isPoweredOff = null)
    {
        if (Terminal(j.Phase)) return j.Status;
        bool wasExitRequested = j.ExitRequested;
        if (j.BootOrderPending)
        {
            j.ExitRequested |= exit;
            return KeepOutcomeUnknown();
        }
        j.ExitRequested |= exit || !j.ColdBootStarted;
        bool unconfirmedBoot = j.ColdBootStarted && !j.PowerOnConfirmed;
        if ((!j.ExitRequested || unconfirmedBoot) && !j.GuestReady)
            j.GuestReady = await ready(j.RunToken);
        if (j.ExitRequested && unconfirmedBoot && !j.GuestReady &&
            !(j.PowerOnRejected && isPoweredOff != null && await isPoweredOff()))
            return KeepOutcomeUnknown();
        if (j.GuestReady) j.LastError = null;
        if (j.ExitRequested || j.GuestReady)
        {
            j.Phase = WindowsInstallPhase.CleanupPending;
            persist(j);
            await cleanup(j);
        }
        return j.Status;

        WindowsInstallStatus KeepOutcomeUnknown()
        {
            bool changed = j.Phase != WindowsInstallPhase.OutcomeUnknown || wasExitRequested != j.ExitRequested;
            j.Phase = WindowsInstallPhase.OutcomeUnknown;
            if (changed) persist(j);
            return j.Status;
        }
    }

    private static string? NormalizeInstallError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        string cleaned = string.Join(Environment.NewLine,
            message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return cleaned.Length == 0 ? null : cleaned;
    }

    internal static bool GuestReady(string[] items, Guid token) => items.Length <= 4096 &&
        VmMetadataService.ParseItems(items, 1).TryGetValue("ExHyperV.UnattendDone", out var value) && value == token.ToString("D");

    private static async Task Cleanup(InstallJournal j)
    {
        try
        {
            j.EraseSource();
            if (!j.AttachRequested && j.Answer == null) j.AnswerResult = "Unattached";
            if (j.AttachRequested && j.Answer == null)
            {
                j.Answer = await FindAnswer(j);
                j.AnswerResult = "Pending";
                j.Save();
            }
            if (j.Answer != null && j.AnswerResult is "Pending" or "EmptySlot" or "Unattached")
                j.AnswerResult = await VmStorageService.CleanupInstallDvdAsync(j.VmId, j.Answer, true);
        }
        catch { j.AnswerResult = "Pending"; }
        j.Save();
        try
        {
            if (j.SystemResult == "Pending")
                j.SystemResult = await VmStorageService.CleanupInstallDvdAsync(j.VmId, j.System, false);
        }
        catch { j.SystemResult = "Pending"; }
        j.Save();
        try
        {
            if (!j.IsoDeleted && j.AnswerResult != "Pending")
            {
                if (j.IsoId != null && j.IsoTemporaryName is { } name && name == Path.GetFileName(name)
                    && name.StartsWith(".exhyperv-", StringComparison.Ordinal) && name.EndsWith(".iso.tmp", StringComparison.Ordinal))
                {
                    var temp = Path.Combine(j.Workspace, name);
                    if (File.Exists(temp)) OwnedFileOperations.MoveOrDelete(temp, j.IsoId, null);
                }
                j.IsoDeleted = j.IsoId == null || await VmStorageService.DeleteInstallIsoAsync(j.IsoPath, j.IsoId);
            }
            if (j.IsoDeleted && j.SystemResult != "Pending" && j.AnswerResult is not ("Pending" or "EmptySlot") &&
                (j.Boot == null || await VmBootService.RestoreInstallBootAsync(j.VmId, j.Boot)))
            {
                j.Phase = j.ExitRequested ? WindowsInstallPhase.Exited : WindowsInstallPhase.Completed;
            }
        }
        catch { j.Phase = WindowsInstallPhase.CleanupPending; }
        j.Save();
    }
}
