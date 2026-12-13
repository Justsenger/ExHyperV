#if DEBUG
using ExHyperV.App.Backend;
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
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
        optionsLoaded = true;
        notice.Hide();
        scroll.ChangeView(null, 0, null, true);
        mediaPath = @"D:\ISO\Win11_26H2_ARM64.iso";
        nameBox.Text = creationName = "Windows 11";
        pathBox.Text = VmStorageDefaults.Resolve(VmCreateService.DefaultVmDirectory, VmCreateService.DefaultDiskDirectory);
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
        StopInstallLivePreview(clearFrame: true);
        receipt = null;
        InstallationVm = null;
        installStatus = null;
        installErrorDetail = null;
        creationMessage = createError = "";
        var vm = new Guid("b3880814-dc25-4902-81a6-cd583543441b");
        bool snapshotLiveExpanded = false;
        bool snapshotLiveIcon = false;

        switch (stage.ToLowerInvariant())
        {
            case "wizard-step1":
                mediaPath = "";
                break;
            case "wizard-step2":
            case "wizard-step2-more":
                // The Web snapshot enters configuration through Skip, without installation media.
                mediaPath = "";
                nameBox.Text = "NewVM";
                memory.Value = 4;
                disk.Value = 128;
                dynamicMemory.IsOn = true;
                step = 2;
                more = stage.EndsWith("-more", StringComparison.OrdinalIgnoreCase);
                break;
            case "wizard-step3-creating":
                mediaPath = "";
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
            case "wizard-step4-installing-icon":
            case "wizard-step4-complete":
            case "wizard-step4-error":
                step = 4;
                ready = submitted = true;
                bool complete = stage.Equals("wizard-step4-complete", StringComparison.OrdinalIgnoreCase);
                bool failed = stage.Equals("wizard-step4-error", StringComparison.OrdinalIgnoreCase);
                snapshotLiveExpanded = stage.Equals("wizard-step4-installing", StringComparison.OrdinalIgnoreCase);
                snapshotLiveIcon = stage.Equals("wizard-step4-installing-icon", StringComparison.OrdinalIgnoreCase);
                string? errText = failed
                    ? L10n.Sample(
                        "虚拟机未能从安装光盘引导（Hyper-V 固件事件 18603），请检查安装镜像架构、完整性或安全启动设置。",
                        "The VM failed to boot from the installation disc (Hyper-V firmware event 18603). Check the ISO image architecture, integrity, or Secure Boot settings.")
                    : null;
                installErrorDetail = errText;
                installStatus = new WindowsInstallStatus(vm,
                    complete ? WindowsInstallPhase.Completed : failed ? WindowsInstallPhase.OutcomeUnknown : WindowsInstallPhase.WaitingForGuest,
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
        if (snapshotLiveExpanded || snapshotLiveIcon)
        {
            livePreviewDebugOverride = true;
            if (snapshotLiveExpanded)
            {
                livePreviewBitmap = CreateDebugInstallPreviewBitmap(480, 360);
                step4Preview.SetLiveFrame(livePreviewBitmap);
                step4Preview.SetLivePreview(available: true, enabled: true, hasFrame: true, forceShowHoverCta: true);
            }
            else
            {
                step4Preview.ClearLiveFrame();
                step4Preview.SetLivePreview(available: true, enabled: false, hasFrame: false);
            }
        }
        snapProgress = true;
        try { Render(); }
        finally { snapProgress = false; }
        if (creating) UpdateInstallAvailability(true);
        return Task.CompletedTask;
    }

    private static WriteableBitmap CreateDebugInstallPreviewBitmap(int width, int height)
    {
        var bmp = new WriteableBitmap(width, height);
        var pixels = new byte[width * height * 4];
        double cx = width * 0.5, cy = height * 0.36;
        double maxDist = Math.Sqrt(width * width * 0.35 + height * height * 0.55);
        int pos = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double dx = x - cx, dy = y - cy;
                double t = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / maxDist, 0, 1);
                byte r = (byte)(22 * (1 - t) + 8 * t);
                byte g = (byte)(59 * (1 - t) + 21 * t);
                byte b = (byte)(114 * (1 - t) + 43 * t);

                // Subtle centered Windows 11 Setup 4-pane blue tile + spinner ring silhouette
                double lx = x - width * 0.5, ly = y - height * 0.44;
                if (Math.Abs(lx) <= 26 && Math.Abs(ly) <= 26 && Math.Abs(lx) >= 2 && Math.Abs(ly) >= 2)
                {
                    r = 0x00; g = 0xA4; b = 0xEF;
                }
                double sx = x - width * 0.5, sy = y - height * 0.64;
                double sr = Math.Sqrt(sx * sx + sy * sy);
                if (sr is >= 11 and <= 14)
                {
                    double angle = Math.Atan2(sy, sx);
                    bool activeArc = angle is >= -2.3 and <= -0.3;
                    byte v = activeArc ? (byte)245 : (byte)85;
                    r = (byte)((r + v) / 2);
                    g = (byte)((g + v) / 2);
                    b = (byte)((b + v) / 2);
                }

                pixels[pos++] = b;
                pixels[pos++] = g;
                pixels[pos++] = r;
                pixels[pos++] = 255;
            }
        }
        using var stream = bmp.PixelBuffer.AsStream();
        stream.Write(pixels, 0, pixels.Length);
        bmp.Invalidate();
        return bmp;
    }
}
#endif
