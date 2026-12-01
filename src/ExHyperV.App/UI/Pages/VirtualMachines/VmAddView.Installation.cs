using System.Globalization;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
    private readonly TextBlock validation = Label("");
    private UIElement? installForm;
    private Button? startInstall;
    private WindowsInstallStatus? installStatus;
    private string? installErrorDetail;
    private bool submitted, installError, serverCore;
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
        EnsureInstallForm();
        editions.Items.Clear();
        foreach (var edition in probe.Editions.Where(e => e.IsCompatible))
            editions.Items.Add(new ComboBoxItem
            {
                Content = edition.DisplayName, IsEnabled = !edition.RequiresKeyWarning && edition.Languages.Count > 0,
                Tag = new EditionChoice(edition.Index, edition.Languages, edition.IsLanguageLocked, edition.RequiresPassword, edition.IsServerCore)
            });
        editions.SelectedItem = editions.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
        string actual = receipt.ActualName!;
        account.Text = WindowsUnattendedInstallService.IsValidAdministratorName(id, actual, "Admin") ? "Admin" : "LocalUser";
        password.Password = "";
        autoLogon.IsOn = bypass.IsOn = true;
        Render();
    }

    private void EnsureInstallForm()
    {
        if (installForm != null) return;
        var panel = new StackPanel { Spacing = 8 };
        var fields = Tiles(Field("Wizard_Edition", editions), Field("Wizard_Language", languages),
            Field("Wizard_User", account), Field("Wizard_Password", password),
            Field("Wizard_Bypass", bypass, Info("Wizard_Bypass", "Wizard_BypassInfo")),
            Field("Wizard_AutoLogon", autoLogon, logonHelp, logonTitle));
        validation.Foreground = ErrorBrush();
        validation.Visibility = Visibility.Collapsed;
        panel.Children.Add(validation);
        panel.Children.Add(Card(fields));
        installForm = panel;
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
            try { display = CultureInfo.GetCultureInfo(lang).DisplayName; }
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
        string? key = Edition == null || languages.SelectedItem == null ? "Wizard_SelectEdition"
            : !WindowsUnattendedInstallService.IsValidAdministratorName(id, receipt.ActualName!, account.Text) ? "Wizard_InvalidUser"
            : Edition.RequiresPassword && password.Password.Length == 0 ? "Wizard_ServerPassword" : null;
        validation.Text = key == null ? "" : T(key);
        validation.Visibility = Show(key != null);
        if (startInstall != null) startInstall.IsEnabled = key == null;
        return key == null;
    }

    private void BeginInstall()
    {
        if (!ValidateInstall() || receipt is not { VmId: { } vm } created || Edition is not { } edition) return;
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
        WindowsInstallCoordinator.Start(vm, serverCore, () => WindowsUnattendedInstallService.StartInstallAsync(created,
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
        installErrorDetail = string.IsNullOrWhiteSpace(entry.Error) ? entry.Status?.Error : entry.Error;
        serverCore = entry.ServerCore;
        notice.Hide();
        Render();
    }

    private void RenderInstall()
    {
        if (!submitted)
        {
            bodies[3].Content = installForm;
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
        string? errorTitle = state == StepState.Error ? statusTitle : null;
        string? errorBanner = state != StepState.Error
            ? null
            : details.Count > 0 ? string.Join("\n", details) : null;
        string caption = state == StepState.Error ? T("Wizard_InstallErrorHint") : "";
        int installPercent = done || installError ? 100 : phase switch
        {
            WindowsInstallPhase.WaitingForGuest when installStatus?.PowerOnConfirmed == true => 52,
            WindowsInstallPhase.WaitingForGuest => 34,
            WindowsInstallPhase.WaitingForFirstManualLogon => 78,
            WindowsInstallPhase.CleanupPending => 92,
            WindowsInstallPhase.OutcomeUnknown => 50,
            _ => 18
        };
        bodies[3].Content = Preview(step4Preview, heading, caption, state, installPercent, errorBanner, errorTitle);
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
        await WindowsInstallCoordinator.DismissFailedAsync(vm);
        Closed?.Invoke();
    }
}
