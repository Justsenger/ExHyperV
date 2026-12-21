using ExHyperV.Tools;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace ExHyperV.Services;

/// <summary>无人值守安装的可恢复阶段。</summary>
public enum WindowsInstallPhase
{
    /// <summary>正在核验磁盘、准备辅助介质及引导顺序。</summary>
    Preparing,
    /// <summary>已提交冷启动，等待来宾的首次登录标记。</summary>
    WaitingForGuest,
    /// <summary>请打开控制台并使用创建的本地账户首次登录。</summary>
    WaitingForFirstManualLogon,
    /// <summary>冷启动或观察结果尚未确认，可重新连接。</summary>
    OutcomeUnknown,
    /// <summary>正在弹出介质或等待再次清理。</summary>
    CleanupPending,
    /// <summary>来宾已确认，收尾已结束。</summary>
    Completed,
    /// <summary>安装已退出，收尾已结束。</summary>
    Exited
}

/// <summary>可投影到向导的安装状态，不含凭据或应答文件。</summary>
/// <param name="VmId">目标虚拟机 GUID。</param>
/// <param name="Phase">当前阶段。</param>
/// <param name="ColdBootStarted">已持久记录唯一冷启动意图，包括原生提交结果未知的情况。</param>
/// <param name="PowerOnConfirmed">已收到冷启动成功回执。</param>
/// <param name="SystemDvd">安装盘清理状态，Pending、Ejected、Detached、Conflict 或 Unattached。</param>
/// <param name="AnswerDvd">应答盘清理状态，还可为等待关机拆槽的 EmptySlot。</param>
/// <param name="AnswerIsoDeleted">已确认清除自建辅助 ISO。</param>
public sealed record WindowsInstallStatus(Guid VmId, WindowsInstallPhase Phase, bool ColdBootStarted,
    bool PowerOnConfirmed, string SystemDvd, string AnswerDvd, bool AnswerIsoDeleted)
{
    /// <summary>该会话使用无桌面体验的 Server Core 映像。</summary>
    public bool IsServerCore { get; internal init; }
    /// <summary>最近一次开机、准备或收尾步骤返回的错误说明，无错误时为 null。</summary>
    public string? Error { get; internal init; }
}

// This is the entire serialization allowlist. Credentials and the answer document have no path to it.
internal sealed class InstallJournal
{
    public required InstallDiskReceipt Disk { get; init; }
    public Guid VmId => Disk.VmId;
    public required Guid RunToken { get; init; }
    public required InstallDvd System { get; init; }
    public InstallDvd? Answer { get; set; }
    public string? IsoId { get; set; }
    public string? IsoTemporaryName { get; set; }
    public string? SourceId { get; set; }
    public bool AttachRequested { get; set; }
    public string DiskSelection { get; set; } = "";
    public InstallBootOrder? Boot { get; set; }
    [JsonInclude]
    internal bool BootOrderPending { get; set; }
    public WindowsInstallPhase Phase { get; set; }
    public bool ColdBootStarted { get; set; }
    public DateTime? BootRequestedUtc { get; set; }
    public bool PowerOnConfirmed { get; set; }
    [JsonInclude]
    internal bool PowerOnRejected { get; set; }
    public bool GuestReady { get; set; }
    public bool ExitRequested { get; set; }
    public bool AutoLogonEnabled { get; init; }
    public bool IsServerCore { get; init; }
    public string SystemResult { get; set; } = "Pending";
    public string AnswerResult { get; set; } = "Unattached";
    public bool IsoDeleted { get; set; }
    public string? LastError { get; set; }
    // Older sessions stored the localized message only.
    [JsonInclude]
    internal bool? CanRefineBootFailure { get; set; }
    [JsonInclude]
    internal ulong BootEventRecordId { get; set; }
    [JsonInclude]
    internal ulong OsStartedRecordId { get; set; }
    [JsonInclude]
    internal DateTime? PendingFirmwareFailureUtc { get; set; }
    internal void AcknowledgeBootEvent(BootEventObservation batch)
    {
        BootEventRecordId = Math.Max(BootEventRecordId, batch.NewestRecordId);
        OsStartedRecordId = Math.Max(OsStartedRecordId, batch.OsStartedRecordId);
    }
    internal WindowsInstallStatus Status => new(VmId, Phase, ColdBootStarted, PowerOnConfirmed, SystemResult, AnswerResult, IsoDeleted)
        { IsServerCore = IsServerCore, Error = LastError };
    internal string StoreDirectory { get; init; } = InstallBase;
    internal string Workspace => Path.Combine(StoreDirectory, VmId.ToString("N"), RunToken.ToString("N"));
    internal string IsoPath => Path.Combine(Workspace, "unattend.iso");
    internal string XmlPath => Path.Combine(Workspace, "source", "Autounattend.xml");
    private static string InstallBase => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ExHyperV", "WindowsInstall");
    private static string JournalPath(Guid vm) => Path.Combine(InstallBase, vm.ToString("N"), "session.json");

    internal static InstallJournal? Load(Guid vm) => Read(JournalPath(vm), vm);

    internal static InstallJournal? Read(string path, Guid vm)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1 << 20) throw new InvalidDataException("Invalid install journal.");
            var journal = JsonSerializer.Deserialize(stream, InstallJson.Default.InstallJournal);
            return journal?.VmId == vm && journal.RunToken != Guid.Empty ? journal : throw new InvalidDataException("Invalid install identity.");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void Save() => Write(Path.Combine(StoreDirectory, VmId.ToString("N"), "session.json"));

    internal void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        VmPurgeFileSafety.EnsureNoReparse(Path.GetDirectoryName(path)!);
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            string id;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                id = HostDiskResource.Image(stream.SafeFileHandle);
                JsonSerializer.Serialize(stream, this, InstallJson.Default.InstallJournal);
                stream.Flush(true);
            }
            OwnedFileOperations.MoveOrDelete(temp, id, path, replaceExisting: true, allowOpenReaders: true);
        }
        finally { File.Delete(temp); }
    }

    internal void BuildIso(XDocument xml, bool deployByIndex = false)
    {
        // Protect the directory at creation. Only SYSTEM/VMMS, this account and the target VM
        // receive access. IMAPI creates its temporary output alongside the final file.
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        using var identity = WindowsIdentity.GetCurrent();
        void Grant(IdentityReference sid, FileSystemRights rights) => acl.AddAccessRule(
            new FileSystemAccessRule(sid, rights, inherit, PropagationFlags.None, AccessControlType.Allow));
        Grant(identity.User!, FileSystemRights.FullControl);
        Grant(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        // A virtual machine SID is S-1-5-83-1 followed by the four little-endian GUID words.
        var guid = VmId.ToByteArray();
        Grant(new SecurityIdentifier("S-1-5-83-1-" + string.Join("-", Enumerable.Range(0, 4)
            .Select(i => BitConverter.ToUInt32(guid, 4 * i)))), FileSystemRights.ReadAndExecute);
        if (Directory.Exists(Workspace)) throw new IOException("Installation workspace already exists.");
        new DirectoryInfo(Workspace).Create(acl);
        BuildAnswerMedia(xml, deployByIndex);
    }

    internal void BuildAnswerMedia(XDocument xml, bool deployByIndex = false)
    {
        IReadOnlyDictionary<string, byte[]>? bootFiles = null;
        if (deployByIndex) (xml, bootFiles) = ImageIndexDeployment.Prepare(xml, RunToken, Disk.Generation);
        string discDirectory = deployByIndex ? ImageIndexDeployment.InstalledDirectory : "";
        Directory.CreateDirectory(Path.GetDirectoryName(XmlPath)!);
        try
        {
            using (var source = new FileStream(XmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                SourceId = HostDiskResource.Image(source.SafeFileHandle);
                Save();
                xml.Save(source);
            }
            using var pin = File.OpenRead(XmlPath);
            if (HostDiskResource.Image(pin.SafeFileHandle) != SourceId) throw new IOException("Answer source changed.");
            IsoBuilderService.BuildUdfIso([new(Path.GetDirectoryName(XmlPath)!, discDirectory)], IsoPath, "EXHYPERV", null, false,
                onTemporaryCreated: (path, id) => { IsoId = id; IsoTemporaryName = Path.GetFileName(path); Save(); },
                allowStaging: false, rootFiles: bootFiles);
        }
        finally { EraseSource(); }
    }

    internal void EraseSource()
    {
        if (SourceId == null) return;
        try
        {
            VmPurgeFileSafety.EnsureNoReparse(XmlPath);
            using (var source = new FileStream(XmlPath, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                OwnedFileOperations.RequireSingleLink(source.SafeFileHandle);
                if (HostDiskResource.Image(source.SafeFileHandle) != SourceId) throw new IOException("Source file changed.");
                var zero = new byte[4096];
                long length = source.Length;
                for (long p = 0; p < length; p += zero.Length)
                    source.Write(zero, 0, (int)Math.Min(zero.Length, length - p));
                source.Flush(true);
            }
            OwnedFileOperations.MoveOrDelete(XmlPath, SourceId, null);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}

[JsonSerializable(typeof(InstallJournal))]
internal partial class InstallJson : JsonSerializerContext;
