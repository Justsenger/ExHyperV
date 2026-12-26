using System.Diagnostics;
using ExHyperV.App.Backend;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public sealed partial class VmAddView
{
    private readonly ComboBox editions = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox languages = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox account = new() { PlaceholderText = T("Wizard_UserPlaceholder") };
    private readonly PasswordBox password = new() { PasswordRevealMode = PasswordRevealMode.Peek, PlaceholderText = T("Wizard_BlankPassword") };
    private readonly ToggleSwitch bypass = Toggle(), autoLogon = Toggle();
    private readonly TextBlock logonTitle = Label(T("Wizard_AutoLogon"));
    private readonly SettingInfoButton logonHelp = Info("Wizard_AutoLogon", "Wizard_AutoLogonInfo");
    private UIElement? installForm, utilityForm;
    private readonly TextBlock utilityType = Label(""), utilityArchitecture = Label(""), utilityVersion = Label(""), utilityLanguages = Label("");
    private Button? startInstall;
    private WindowsInstallStatus? installStatus;
    private string? installErrorDetail;
    private bool submitted, installError, serverCore;
    private bool livePreviewEnabled = LoadLivePreviewPreference();
    private bool livePreviewDebugOverride;
    private CancellationTokenSource? livePreviewCts;
    private Task livePreviewTask = Task.CompletedTask;
    private Guid livePreviewVm;
    private WriteableBitmap? livePreviewBitmap;
    private sealed record EditionChoice(int Index, IReadOnlyList<string> Languages, bool IsLanguageLocked, bool RequiresPassword, bool IsServerCore);
    private EditionChoice? Edition => (editions.SelectedItem as ComboBoxItem)?.Tag as EditionChoice;
    private string? SelectedLanguage => (languages.SelectedItem as ComboBoxItem)?.Tag as string;

    private void ConfigureInstall()
    {
        if (receipt?.VmId is not { } id || probe == null || installStatus?.ColdBootStarted == true) return;
        InstallationVm = id;
        step = 4;
        submitted = installError = false;
        installStatus = null;
        installErrorDetail = null;
        editions.Items.Clear();
        if (probe.UtilityMedia is { } medium)
        {
            password.Password = "";
            utilityForm ??= Card(Tiles(Field("Wizard_MediaType", utilityType), Field("Wizard_MediaArchitecture", utilityArchitecture),
                Field("Wizard_MediaVersion", utilityVersion), Field("Wizard_Language", utilityLanguages)));
            SetDetail(utilityType, T(medium.Kind == WindowsUtilityMediaKind.WindowsPe ? "Wizard_WindowsPeType" : "Wizard_ValidationOsType"));
            SetDetail(utilityArchitecture, medium.Architecture == "arm64" ? "ARM64" : "x64");
            SetDetail(utilityVersion, medium.Version.ToString());
            SetDetail(utilityLanguages, string.Join(", ", medium.Languages));
            Render();
            return;
        }
        EnsureInstallForm();
        var choices = IsX64Preview ? probe.X64PreviewEditions : probe.Editions.Where(e => e.IsCompatible);
        foreach (var edition in choices)
            editions.Items.Add(new ComboBoxItem
            {
                Content = edition.DisplayName, IsEnabled = !edition.RequiresKeyWarning && edition.Languages.Count > 0,
                Tag = new EditionChoice(edition.Index, edition.Languages, edition.IsLanguageLocked, edition.RequiresPassword, edition.IsServerCore)
            });
        editions.SelectedItem = editions.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
        string actual = receipt.ActualName!;
        account.Text = AppBackend.Current.Lifecycle.IsValidAdministratorName(id, actual, "Admin") ? "Admin" : "LocalUser";
        password.Password = "";
        account.IsEnabled = password.IsEnabled = bypass.IsEnabled = autoLogon.IsEnabled = !IsX64Preview;
        autoLogon.IsOn = bypass.IsOn = true;
        Render();

        static void SetDetail(TextBlock field, string value)
        {
            field.Text = value;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, value);
        }
    }

    private void EnsureInstallForm()
    {
        if (installForm != null) return;
        var fields = Tiles(Field("Wizard_Edition", editions), Field("Wizard_Language", languages),
            Field("Wizard_User", account), Field("Wizard_Password", password),
            Field("Wizard_Bypass", bypass, Info("Wizard_Bypass", "Wizard_BypassInfo")),
            Field("Wizard_AutoLogon", autoLogon, logonHelp, logonTitle));
        installForm = Card(fields);
        editions.SelectionChanged += (_, _) => EditionChanged();
        account.TextChanged += (_, _) => ValidateInstall();
        password.PasswordChanged += (_, _) => ValidateInstall();
        languages.SelectionChanged += (_, _) => ValidateInstall();
    }

    private void EditionChanged()
    {
        string? previous = SelectedLanguage;
        languages.Items.Clear();
        if (Edition is not { } edition) { languages.IsEnabled = false; ValidateInstall(); return; }
        foreach (string lang in edition.Languages)
        {
            string display;
            try
            {
                var culture = CultureInfo.GetCultureInfo(lang);
                display = L10n.IsChinese ? culture.DisplayName : culture.EnglishName;
            }
            catch (CultureNotFoundException) { display = lang; }
            languages.Items.Add(new ComboBoxItem { Content = display, Tag = lang });
        }
        languages.SelectedItem = (!edition.IsLanguageLocked
            ? languages.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, previous)) : null)
            ?? languages.Items.FirstOrDefault();
        languages.IsEnabled = !edition.IsLanguageLocked;
        password.PlaceholderText = T(edition.RequiresPassword ? "Wizard_ServerPassword" : "Wizard_BlankPassword");
        logonTitle.Text = T(edition.IsServerCore ? "Wizard_AutoLogonShell" : "Wizard_AutoLogon");
        ToolTipService.SetToolTip(logonTitle, logonTitle.Text);
        logonHelp.SetDescription(T(edition.IsServerCore ? "Wizard_AutoLogonShellInfo" : "Wizard_AutoLogonInfo"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(autoLogon, logonTitle.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(logonHelp, logonTitle.Text);
        ValidateInstall();
    }

    private bool ValidateInstall()
    {
        if (submitted || step != 4 || receipt?.VmId is not { } id) return false;
        if (probe?.UtilityMedia is { } medium)
        {
            notice.Show(T(medium.Kind == WindowsUtilityMediaKind.WindowsPe ? "Wizard_WindowsPeInfo" : "Wizard_ValidationOsInfo"),
                InfoBarSeverity.Informational);
            if (startInstall != null) startInstall.IsEnabled = false;
            return false;
        }
        if (IsX64Preview)
        {
            notice.Show(T("Wizard_X64PreviewOnly"), InfoBarSeverity.Informational);
            if (startInstall != null) startInstall.IsEnabled = false;
            return false;
        }
        string? key = Edition == null || languages.SelectedItem == null ? "Wizard_SelectEdition"
            : !AppBackend.Current.Lifecycle.IsValidAdministratorName(id, receipt.ActualName!, account.Text) ? "Wizard_InvalidUser"
            : Edition.RequiresPassword && password.Password.Length == 0 ? "Wizard_ServerPassword" : null;
        if (key != null) notice.Show(T(key), InfoBarSeverity.Warning);
        else notice.Hide();
        if (startInstall != null) startInstall.IsEnabled = key == null;
        return key == null;
    }

    private void BeginInstall()
    {
        if (probe?.IsSupported != true || !ValidateInstall() || receipt is not { VmId: { } vm } created || Edition is not { } edition) return;
        var iso = mediaPath;
        var gen = Generation;
        var index = edition.Index;
        var language = SelectedLanguage!;
        var user = account.Text;
        var secret = password.Password;
        bool login = autoLogon.IsOn, skip = bypass.IsOn;
        submitted = true;
        serverCore = edition.IsServerCore;
        password.Password = "";
        installError = false;
        installErrorDetail = null;
        Render();
        WindowsInstallCoordinator.Start(vm, serverCore, lifecycle => lifecycle.StartInstallAsync(created,
            iso, gen, index, language, created.ActualName!, user, secret, login, skip, skip));
    }

    internal void ShowSession(WindowsInstallCoordinator.Snapshot entry, string? vmName = null)
    {
        if (creating) return;
        if (InstallationVm != entry.VmId) { CancelProbe(); receipt = null; password.Password = ""; SetOs("Windows"); }
        if (!string.IsNullOrWhiteSpace(vmName)) creationName = vmName;
        InstallationVm = entry.VmId;
        step = 4;
        submitted = true;
        installStatus = entry.Status;
        installError = entry.Failed;
        string? rawInstallError = string.IsNullOrWhiteSpace(entry.Error) ? entry.Status?.Error : entry.Error;
        installErrorDetail = string.IsNullOrWhiteSpace(rawInstallError)
            ? null
            : CoreMessageResolver.PresentRaw(rawInstallError).Summary;
        serverCore = entry.ServerCore;
        notice.Hide();
        Render();
    }

    private void RenderInstall()
    {
        if (!submitted)
        {
            bodies[3].Content = probe?.UtilityMedia == null ? installForm : utilityForm;
            ActionButton("Wizard_Done", () => Closed?.Invoke());
            startInstall = ActionButton("Wizard_Start", BeginInstall, true);
            ValidateInstall();
            return;
        }
        if (InstallationVm is not { } vm) return;
        var phase = installStatus?.Phase ?? WindowsInstallPhase.Preparing;
        bool done = phase is WindowsInstallPhase.Completed or WindowsInstallPhase.Exited;
        var state = StateOf(4);
        string vmName = receipt?.ActualName ?? creationName;
        string heading = state == StepState.Error
            ? T("Wizard_InstallStopped")
            : phase switch
            {
                WindowsInstallPhase.Completed => string.IsNullOrWhiteSpace(vmName)
                    ? T("Wizard_InstallDone")
                    : L10n.Format("Wizard_InstallDoneName", vmName),
                WindowsInstallPhase.Exited => T("Wizard_Exited"),
                WindowsInstallPhase.WaitingForFirstManualLogon => T("Wizard_ManualLogon"),
                WindowsInstallPhase.WaitingForGuest => installStatus?.PowerOnConfirmed == true
                    ? T("Wizard_WaitGuest")
                    : T("Wizard_WaitPowerOn"),
                _ => T("Wizard_Preparing")
            };
        bool powerOnFailed = phase == WindowsInstallPhase.OutcomeUnknown && installStatus?.PowerOnConfirmed == false;
        string statusTitle = T(installError ? "Wizard_InstallFailed" : phase switch
        {
            WindowsInstallPhase.CleanupPending => "Wizard_Cleanup",
            WindowsInstallPhase.OutcomeUnknown => powerOnFailed
                ? "Wizard_PowerOnFailed"
                : !string.IsNullOrWhiteSpace(installErrorDetail) ? "Wizard_InstallFailed" : "Wizard_Unknown",
            _ => "Wizard_InstallFailed"
        });
        string extraConflict = installStatus?.SystemDvd == "Conflict" || installStatus?.AnswerDvd == "Conflict"
            ? T("Wizard_MediaChanged")
            : installStatus?.AnswerDvd == "EmptySlot"
                ? T("Wizard_EmptySlotPending")
                : "";
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(installErrorDetail)) details.Add(installErrorDetail.Trim());
        if (extraConflict.Length > 0) details.Add(extraConflict);
        int installPercent = done || installError ? 100 : phase switch
        {
            WindowsInstallPhase.WaitingForGuest when installStatus?.PowerOnConfirmed == true => 52,
            WindowsInstallPhase.WaitingForGuest => 34,
            WindowsInstallPhase.WaitingForFirstManualLogon => 78,
            WindowsInstallPhase.CleanupPending => 92,
            WindowsInstallPhase.OutcomeUnknown => 50,
            _ => 18
        };
        bodies[3].Content = Preview(step4Preview, heading, "", state, installPercent);
        if (state == StepState.Error)
        {
            string fullError = details.Count > 0 ? L10n.Format("Common_LabeledValue", statusTitle, string.Join(" ", details)) : statusTitle;
            notice.Show(fullError, InfoBarSeverity.Error);
        }
        else
        {
            notice.Hide();
        }
        SyncInstallLivePreview();
        if (state == StepState.Error)
        {
            ActionButton("Wizard_Done", () => Run(() => FinishFailedInstallAsync(vm)), true);
            return;
        }
        ActionButton("Wizard_Console", () => Run(() => ConsoleRequested?.Invoke(vm) ?? Task.CompletedTask));
        ActionButton(done ? "Wizard_Done" : "Wizard_Background", () => Closed?.Invoke(), true);
    }

    private async Task FinishFailedInstallAsync(Guid vm)
    {
        StopInstallLivePreview(clearFrame: true);
        await WindowsInstallCoordinator.DismissFailedAsync(vm);
        Closed?.Invoke();
    }

    private static string LivePreviewPreferencePath => Path.Combine(AppDiagnostics.DataDirectory, "install-live-preview.txt");

    private static bool LoadLivePreviewPreference()
    {
        try
        {
            if (File.Exists(LivePreviewPreferencePath))
                return !string.Equals(File.ReadAllText(LivePreviewPreferencePath).Trim(), "0", StringComparison.Ordinal);
        }
        catch (Exception ex) { AppDiagnostics.Failure("Installation", "PreviewPreferenceReadFailed", ex, TraceEventType.Warning); }
        return true;
    }

    private static void SaveLivePreviewPreference(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(AppDiagnostics.DataDirectory);
            File.WriteAllText(LivePreviewPreferencePath, enabled ? "1" : "0");
        }
        catch (Exception ex) { AppDiagnostics.Failure("Installation", "PreviewPreferenceWriteFailed", ex, TraceEventType.Warning); }
    }

    private void ToggleInstallLivePreview()
    {
        livePreviewEnabled = !livePreviewEnabled;
        SaveLivePreviewPreference(livePreviewEnabled);
        SyncInstallLivePreview();
    }

    private void HandleInstallMonitorClicked()
    {
        if (InstallationVm is not { } vm) return;
        if (livePreviewEnabled && livePreviewBitmap != null)
        {
            Run(() => ConsoleRequested?.Invoke(vm) ?? Task.CompletedTask);
            return;
        }
        livePreviewEnabled = true;
        SaveLivePreviewPreference(true);
        SyncInstallLivePreview();
    }

    private void SyncInstallLivePreview()
    {
        if (livePreviewDebugOverride) return;
        bool canLivePreview = step == 4 && submitted && !installError && InstallationVm is { } vm
            && installStatus?.PowerOnConfirmed == true
            && installStatus?.Phase is WindowsInstallPhase.WaitingForGuest or WindowsInstallPhase.WaitingForFirstManualLogon;
        if (!canLivePreview)
        {
            StopInstallLivePreview(clearFrame: true);
            step4Preview.SetLivePreview(available: false, enabled: livePreviewEnabled, hasFrame: false);
            return;
        }
        if (livePreviewVm != InstallationVm!.Value)
        {
            StopInstallLivePreview(clearFrame: true);
        }
        step4Preview.SetLivePreview(available: true, enabled: livePreviewEnabled, hasFrame: livePreviewBitmap != null);
        if (!livePreviewEnabled || !IsLoaded)
        {
            StopInstallLivePreview(clearFrame: false);
            return;
        }
        if (livePreviewCts != null && livePreviewVm == InstallationVm.Value) return;
        StopInstallLivePreview(clearFrame: false);
        livePreviewVm = InstallationVm.Value;
        var cts = new CancellationTokenSource();
        livePreviewCts = cts;
        livePreviewTask = RunInstallLivePreviewLoopAsync(livePreviewVm, cts);
    }

    private void StopInstallLivePreview(bool clearFrame)
    {
        livePreviewDebugOverride = false;
        if (livePreviewCts != null)
        {
            try { livePreviewCts.Cancel(); } catch { }
            livePreviewCts = null;
        }
        if (clearFrame)
        {
            livePreviewVm = Guid.Empty;
            livePreviewBitmap = null;
            step4Preview.ClearLiveFrame();
        }
    }

    private async Task RunInstallLivePreviewLoopAsync(Guid vm, CancellationTokenSource cts)
    {
        var token = cts.Token;
        byte[]? bgra = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var frame = await AppBackend.Current.Query.CaptureScreenshotAsync(vm, 640, 480).WaitAsync(token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    if (frame != null && !frame.IsEncoded && frame.Width > 0 && frame.Height > 0)
                    {
                        int w = frame.Width, h = frame.Height;
                        bgra = ConvertRgb565ToBgra(frame, bgra);
                        byte[] pixels = bgra;
                        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (!DispatcherQueue.TryEnqueue(() =>
                        {
                            try
                            {
                                if (token.IsCancellationRequested || !livePreviewEnabled || InstallationVm != vm) return;
                                if (livePreviewBitmap == null || livePreviewBitmap.PixelWidth != w || livePreviewBitmap.PixelHeight != h)
                                    livePreviewBitmap = new WriteableBitmap(w, h);
                                using var stream = livePreviewBitmap.PixelBuffer.AsStream();
                                stream.Seek(0, SeekOrigin.Begin);
                                stream.Write(pixels, 0, w * h * 4);
                                livePreviewBitmap.Invalidate();
                                step4Preview.SetLiveFrame(livePreviewBitmap);
                                step4Preview.SetLivePreview(available: true, enabled: true, hasFrame: true);
                            }
                            finally { applied.TrySetResult(); }
                        }))
                        {
                            return;
                        }
                        await applied.Task.ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { AppDiagnostics.FailureOnce("Installation", "PreviewRefreshFailed", ex, TraceEventType.Warning); }

                try { await Task.Delay(1200, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
        finally
        {
            if (ReferenceEquals(livePreviewCts, cts)) livePreviewCts = null;
            cts.Dispose();
        }
    }

    private static byte[] ConvertRgb565ToBgra(VmScreenshotImage image, byte[]? reuse)
    {
        int w = image.Width, h = image.Height, stride = image.Stride;
        int required = checked(w * h * 4);
        byte[] dst = reuse != null && reuse.Length == required ? reuse : new byte[required];
        byte[] src = image.CopyBytes();
        int dstPos = 0;
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                ushort px = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(row + x * 2, 2));
                int r = (px >> 11) & 31;
                int g = (px >> 5) & 63;
                int b = px & 31;
                dst[dstPos++] = (byte)((b << 3) | (b >> 2));
                dst[dstPos++] = (byte)((g << 2) | (g >> 4));
                dst[dstPos++] = (byte)((r << 3) | (r >> 2));
                dst[dstPos++] = 255;
            }
        }
        return dst;
    }
}
