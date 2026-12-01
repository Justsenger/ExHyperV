#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines;

#if DEBUG
public sealed partial class VmAddView
{
    internal Task ApplyDebugSnapshotAsync(string stage)
    {
        // Only seed presentation data. Capturing a stage never waits for VMMS or opens the ISO.
        CancelProbe();
        step = 1;
        ResetConfiguration();
        loadingOptions = false;
        notice.Hide();
        scroll.ChangeView(null, 0, null, true);
        mediaPath = @"D:\ISO\Win11_26H2_ARM64.iso";
        nameBox.Text = creationName = "Windows 11";
        pathBox.Text = @"C:\Hyper-V";
        versions.Items.Add("12.3");
        versions.SelectedIndex = 0;
        switches.Items.Add(new ComboBoxItem { Content = "Default Switch" });
        switches.SelectedIndex = 1;
        templates.Items.Add(new ComboBoxItem { Content = "Microsoft Windows" });
        templates.SelectedIndex = 1;
        cpu.SetRange(1, 12);
        cpu.Value = 4;
        memory.SetRange(1, 32);
        memory.Value = 8;
        disk.Value = 64;
        dynamicMemory.IsOn = false;
        allowInstall = true;
        ready = partialCreation = more = creating = submitted = installError = serverCore = snapProgress = false;
        progressPercent = 0;
        step3Preview.Reset();
        step4Preview.Reset();
        receipt = null;
        InstallationVm = null;
        installStatus = null;
        creationMessage = createError = "";
        var vm = new Guid("b3880814-dc25-4902-81a6-cd583543441b");

        switch (stage.ToLowerInvariant())
        {
            case "wizard-step1":
                mediaPath = "";
                break;
            case "wizard-step2":
            case "wizard-step2-more":
                step = 2;
                more = stage.EndsWith("-more", StringComparison.OrdinalIgnoreCase);
                break;
            case "wizard-step3-creating":
                step = 3;
                creating = true;
                progressPercent = 66;
                creationMessage = T("Wizard_StageDiskIso");
                break;
            case "wizard-step3-ready":
                step = 3;
                ready = true;
                progressPercent = 100;
                creationMessage = "";
                break;
            case "wizard-step4-config":
                step = 4;
                ready = true;
                EnsureInstallForm();
                editions.Items.Clear();
                editions.Items.Add(new ComboBoxItem
                {
                    Content = T("Wizard_ExampleEdition"),
                    Tag = new EditionChoice(1, (string[])["zh-CN"], true, false, false)
                });
                editions.SelectedIndex = 0;
                account.Text = "Admin";
                password.Password = "";
                bypass.IsOn = autoLogon.IsOn = true;
                break;
            case "wizard-step4-installing":
            case "wizard-step4-complete":
                step = 4;
                ready = submitted = true;
                bool complete = stage.EndsWith("-complete", StringComparison.OrdinalIgnoreCase);
                installStatus = new WindowsInstallStatus(vm, complete ? WindowsInstallPhase.Completed : WindowsInstallPhase.WaitingForGuest,
                    ColdBootStarted: true, PowerOnConfirmed: true, SystemDvd: complete ? "Ejected" : "Pending",
                    AnswerDvd: "Detached", AnswerIsoDeleted: true);
                break;
            default:
                throw new ArgumentException($"Unknown wizard snapshot stage: {stage}", nameof(stage));
        }

        if (ready)
        {
            receipt = new VmCreationResult(true, vm, creationName, VmRegistrationState.Registered, Array.Empty<string>());
            InstallationVm = vm;
        }
        snapProgress = true;
        try { Render(); }
        finally { snapProgress = false; }
        if (step == 2 || creating) UpdateInstallAvailability(true);
        return Task.CompletedTask;
    }
}
#endif
