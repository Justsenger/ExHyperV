using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public sealed partial class VmAddView
{
    private readonly TextBox nameBox = new(), pathBox = new(), firmwarePath = new();
    private readonly SettingsEnergySlider cpu = new(EnergySliderKind.Custom, trackHeightOverride: 28, thumbHeightOverride: 36),
        memory = new(EnergySliderKind.Custom, trackHeightOverride: 28, thumbHeightOverride: 36),
        disk = new(EnergySliderKind.Custom, trackHeightOverride: 28, thumbHeightOverride: 36)
        {
            Stops = [1, 2, 4, 8, 16, 32, 40, 50, 64, 80, 100, 128, 160, 200, 256, 320, 512, 768, 1024, 1536, 2048, 4096]
        };
    private readonly SettingsSegmentedPill generation = new(), fixedDisk = new();
    private readonly ComboBox versions = new(), switches = new(), isolation = new(), templates = new(), diskMode = new();
    private readonly ToggleSwitch nested = Toggle(), dynamicMemory = Toggle(), snapshots = Toggle(), secureBoot = Toggle(), tpm = Toggle();
    private readonly ToggleSwitch diffDisk = Toggle();
    private readonly Border advanced = new();
    private readonly Button moreExpander = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1)
    };
    private readonly TextBlock moreTitle = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly RotateTransform moreRotate = new();
    private readonly List<Action> refreshReadouts = [];
    private readonly Dictionary<FrameworkElement, (SettingInfoButton Help, string Description)> explanations = [];
    private readonly Button osPicker = new();
    private static readonly Guid WindowsTemplateId = new("1734c6e8-3154-4dda-ba5f-a874cc483422");
    private static readonly Guid UefiCaTemplateId = new("272e7447-90a4-4563-a4b9-8e4ab00526ce");
    private static readonly Guid OpenSourceShieldedTemplateId = new("4292ae2b-ee2c-42b5-a969-dd8f8689f6f3");
    private FrameworkElement firmwareRow = null!, diffField = null!, modeField = null!, fixedField = null!;
    private string osType = "Windows", createError = "", creationName = "";
    private bool allowInstall, templateEdited, memoryEdited, pathEdited, populating, hostIsolation, loadingOptions, optionsLoaded;
    private int opening;
    private int Generation => generation.SelectedValue is 1 ? 1 : 2;
    private bool IsIso => Path.GetExtension(mediaPath).Equals(".iso", StringComparison.OrdinalIgnoreCase);
    private bool HasDisk => mediaPath.Length > 0 && !IsIso;
    private int DiskMode => HasDisk ? 1 : mediaPath.Length == 0 && diskMode.SelectedIndex == 1 ? 2 : 0;
    private bool CanOfferInstall => IsIso && DiskMode == 0 && (probe?.IsSupported == true || IsX64Preview || probe?.UtilityMedia != null);
    private bool IsX64Preview => probe is { IsSupported: false, X64PreviewEditions.Count: > 0 };
    private static ToggleSwitch Toggle() => new() { OffContent = "", OnContent = "", MinWidth = 42 };

    private UIElement BuildConfiguration()
    {
        cpu.SetRange(1, Math.Max(1, Environment.ProcessorCount));
        memory.SetRange(1, 64);
        memory.ValueChanged += _ => { if (!populating) memoryEdited = true; };
        disk.SetRange(1, int.MaxValue);
        var basic = BuildBasicCards();
        generation.SetOptions((SettingOption[])[new(2, T("Wizard_Gen2")), new(1, T("Wizard_Gen1"), AppBackend.Current.Lifecycle.SupportsGeneration1)]);
        generation.SelectedValue = 2;
        generation.SelectionChanged += _ =>
        {
            if (step == 2) { ScheduleProbe(); Render(); }
        };
        fixedDisk.SetOptions((SettingOption[])[new(false, T("Dev_VhdDynamic")), new(true, T("Dev_VhdFixed"))]);
        fixedDisk.SelectedValue = false;
        diskMode.Items.Add(T("Wizard_NewDisk"));
        diskMode.Items.Add(T("Wizard_EmptyDisk"));
        diskMode.SelectedIndex = 0;
        diskMode.SelectionChanged += (_, _) => RefreshControls();
        nested.Toggled += (_, _) => { if (nested.IsOn) dynamicMemory.IsOn = false; };
        dynamicMemory.Toggled += (_, _) => { if (dynamicMemory.IsOn) nested.IsOn = false; };
        secureBoot.Toggled += (_, _) => RefreshControls();
        templates.SelectionChanged += (_, _) => { if (!populating) templateEdited = true; };
        isolation.SelectionChanged += (_, _) => RefreshControls();

        var grid = Tiles();
        void Row(FrameworkElement left, FrameworkElement? right = null)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(left, row);
            grid.Children.Add(left);
            if (right == null) Grid.SetColumnSpan(left, 2);
            else
            {
                Grid.SetRow(right, row);
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
            }
        }
        Border Setting(string key, FrameworkElement editor, string description, bool path = false)
        {
            var help = path ? new SettingInfoButton(T(key), T(description)) : Info(key, description);
            explanations[editor] = (help, T(description));
            return Field(key, editor, help, path: path);
        }
        pathBox.TextChanging += (_, _) => { if (!populating) pathEdited = true; };
        var browse = ButtonFor("Common_Browse", () => Run(async () =>
        {
            int request = opening;
            if (await StoragePickers.FolderAsync() is { } value && request == opening && step == 2)
                pathBox.Text = value;
        }));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pathBox, T("VmAdd_FieldLocation"));
        Row(Setting("VmAdd_FieldLocation", Columns(pathBox, browse), "VmAdd_LocationHint", path: true));
        Row(Setting("VmAdd_AdvGenerationTitle", generation, "Wizard_GenerationInfo"),
            Setting("VmAdd_AdvVersionTitle", versions, "VmAdd_AdvVersionDesc"));
        Row(Setting("Wizard_Nested", nested, "Wizard_NestedInfo"),
            Setting("VmAdd_AdvDynMemTitle", dynamicMemory, "VmAdd_AdvDynMemDesc"));

        modeField = Setting("Wizard_DiskMode", diskMode, "Wizard_DiskModeInfo");
        fixedField = Setting("Storage_DiskType", fixedDisk, "Wizard_DiskTypeInfo");
        diffField = Setting("Storage_DifferencingDisk", diffDisk, "Wizard_DiffInfo");
        Row(modeField, fixedField);
        Grid.SetRow(diffField, Grid.GetRow(modeField));
        Grid.SetColumnSpan(diffField, 2);
        grid.Children.Add(diffField);
        Row(Setting("VmAdd_FieldSwitch", switches, "VmAdd_SwitchHint"), Setting("Wizard_Snapshots", snapshots, "Wizard_SnapshotInfo"));
        Row(Setting("Security_SecureBoot", secureBoot, "VmAdd_AdvSecureBootDesc"), Setting("Wizard_Template", templates, "Wizard_TemplateInfo"));
        Row(Setting("VmAdd_AdvTpmTitle", tpm, "VmAdd_AdvTpmDesc"), Setting("VmAdd_AdvIsolationTitle", isolation, "VmAdd_AdvIsolationDesc"));
        var pickFirmware = ButtonFor("Common_Browse", () => Run(async () =>
        {
            if (await StoragePickers.OpenAsync(".igvm", ".bin", ".img") is { } value) firmwarePath.Text = value;
        }));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(firmwarePath, T("VmAdd_AdvIgvmTitle"));
        firmwareRow = Setting("VmAdd_AdvIgvmTitle", Columns(firmwarePath, pickFirmware), "Wizard_FirmwareInfo", path: true);
        // Keep the conditional firmware row outside the grid so it leaves no row gap when hidden.
        var settings = new StackPanel { Spacing = 8 };
        settings.Children.Add(grid);
        settings.Children.Add(firmwareRow);
        advanced.Child = settings;
        advanced.CornerRadius = new CornerRadius(8);
        advanced.Padding = new Thickness(12);
        advanced.BorderThickness = new Thickness(1);
        var moreChevron = new FontIcon
        {
            Glyph = "\uE70D", FontSize = 11, RenderTransformOrigin = new(0.5, 0.5),
            RenderTransform = moreRotate, VerticalAlignment = VerticalAlignment.Center
        };
        moreExpander.Content = Columns(moreTitle, moreChevron);
        moreExpander.Click += (_, _) => { more = !more; RefreshControls(); };
        refreshTheme.Add(() =>
        {
            advanced.Background = BrushFor("VmCardBrush");
            advanced.BorderBrush = BrushFor("VmStrokeBrush");
            moreExpander.Background = BrushFor("VmCardBrush");
            moreExpander.BorderBrush = BrushFor(more ? "VmAccentBrush" : "VmStrokeBrush");
        });
        var all = new StackPanel { Spacing = 10 };
        all.Children.Add(basic);
        all.Children.Add(moreExpander);
        all.Children.Add(advanced);
        return all;
    }

    private void ResetConfiguration()
    {
        invalidAmounts.Clear();
        opening++;
        populating = true;
        loadingOptions = true;
        optionsLoaded = false;
        showingOptionsWarning = false;
        templateEdited = false;
        memoryEdited = false;
        pathEdited = false;
        pathBox.Text = "";
        nameBox.Text = "NewVM";
        SetOs("Windows");
        generation.SelectedValue = 2;
        cpu.Value = Math.Min(4, Math.Max(1, Environment.ProcessorCount));
        memory.Value = 4;
        disk.Value = 128;
        snapshots.IsOn = secureBoot.IsOn = tpm.IsOn = dynamicMemory.IsOn = true;
        nested.IsOn = diffDisk.IsOn = false;
        fixedDisk.SelectedValue = false;
        diskMode.SelectedIndex = 0;
        firmwarePath.Text = "";
        allowInstall = false;
        progressPercent = 0;
        createError = "";
        versions.Items.Clear(); switches.Items.Clear(); templates.Items.Clear(); isolation.Items.Clear();
        switches.Items.Add(new ComboBoxItem { Content = T("VmAdd_NoSwitch") });
        templates.Items.Add(new ComboBoxItem { Content = T("Wizard_Default") });
        isolation.Items.Add(new ComboBoxItem { Content = T("Common_Off"), Tag = "Disabled" });
        templates.SelectedIndex = switches.SelectedIndex = isolation.SelectedIndex = 0;
        hostIsolation = false;
        populating = false;
        foreach (var refresh in refreshReadouts) refresh();
    }

    private void RefreshControls()
    {
        if (!initialized) return;
        advanced.Visibility = Show(more);
        bool gen2 = Generation == 2;
        moreTitle.Text = T(more ? "Wizard_HideMoreSettings" : "Wizard_MoreSettings");
        moreRotate.Angle = more ? 180 : 0;
        moreExpander.BorderBrush = BrushFor(more ? "VmAccentBrush" : "VmStrokeBrush");
        isolation.IsEnabled = gen2 && hostIsolation;
        string iso = IsolationType;
        bool isolated = gen2 && iso is not ("Disabled" or "OpenHCL");
        if (isolated) tpm.IsOn = true;
        if (gen2 && iso == "TrustedLaunch") secureBoot.IsOn = true;
        tpm.IsEnabled = gen2 && !isolated;
        secureBoot.IsEnabled = gen2 && iso != "TrustedLaunch";
        templates.IsEnabled = gen2 && secureBoot.IsOn && templates.Items.Count > 1;
        firmwareRow.Visibility = Show(gen2 && iso == "OpenHCL");
        diffField.Visibility = Show(HasDisk);
        modeField.Visibility = Show(mediaPath.Length == 0);
        fixedField.Visibility = Show(DiskMode == 0);
        Grid.SetColumn(fixedField, IsIso ? 0 : 1);
        Grid.SetColumnSpan(fixedField, IsIso ? 2 : 1);
        Grid.SetColumnSpan(modeField, DiskMode == 2 ? 2 : 1);
        disk.IsEnabled = DiskMode == 0;
        foreach (var refresh in refreshReadouts) refresh();
        UpdateInstallAvailability(CanOfferInstall);
        SetReason(generation, AppBackend.Current.Lifecycle.SupportsGeneration1 ? null : "VmAdd_Arm64NoGen1Hint");
        SetReason(tpm, !gen2 ? "Wizard_RequiresGen2" : isolated ? "Wizard_IsolationTpm" : null);
        SetReason(secureBoot, !gen2 ? "Wizard_RequiresGen2" : iso == "TrustedLaunch" ? "Wizard_TrustedBoot" : null);
        SetReason(isolation, !gen2 ? "Wizard_RequiresGen2" : !hostIsolation ? "Wizard_NoHostIsolation" : null);
        SetReason(templates, !gen2 ? "Wizard_RequiresGen2" : !secureBoot.IsOn ? "Wizard_EnableSecureBoot"
            : templates.Items.Count <= 1 ? "Wizard_NoTemplates" : null);
    }

    private void UpdateInstallAvailability(bool available)
    {
        if (step == 2 || (step == 3 && creating)) SetStep4Visible(available);
    }

    private string IsolationType => (isolation.SelectedItem as ComboBoxItem)?.Tag as string ?? "Disabled";

    private void SetReason(FrameworkElement input, string? reason)
    {
        var (help, description) = explanations[input];
        help.SetDescription(description, reason == null ? null : T(reason));
    }

    private async Task LoadOptionsAsync(CancellationToken token)
    {
        int request = opening;
        bool retry = step == 2;
        var optionsTask = AppBackend.Current.Lifecycle.GetCreationOptionsAsync();
        var templateTask = AppBackend.Current.Settings.GetSecureBootTemplatesAsync();
        await Task.WhenAll(optionsTask, templateTask).WaitAsync(token);
        var options = await optionsTask;
        var available = await templateTask;
        if (token.IsCancellationRequested || request != opening || step > 2) return;
        if (options.HasData)
        {
            optionsLoaded = true;
            if (showingOptionsWarning)
            {
                notice.Clear(NoticePriority.Warning);
                showingOptionsWarning = false;
            }
            var opts = options.Data;
            if (!pathEdited)
            {
                populating = true;
                try { pathBox.Text = VmStorageDefaults.Resolve(opts.DefaultVmPath, opts.DefaultVhdPath); }
                finally { populating = false; }
            }
            foreach (var v in opts.Versions) versions.Items.Add(v);
            versions.SelectedItem = opts.Versions.FirstOrDefault(v => Version.TryParse(v, out var ver) && ver.Major < 200) ?? opts.Versions.FirstOrDefault();
            foreach (var type in opts.IsolationTypes.Where(i => i != "Disabled")) isolation.Items.Add(new ComboBoxItem { Content = type, Tag = type });
            hostIsolation = opts.IsolationSupported;
            foreach (var pair in opts.Switches)
                switches.Items.Add(new ComboBoxItem { Content = pair.Value, Tag = pair.Key });
            switches.SelectedItem = switches.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Content.ToString()?.Contains("Default", StringComparison.OrdinalIgnoreCase) == true)
                ?? switches.Items[0];
        }
        else
        {
            // Opening the wizard is allowed even when host options are temporarily unavailable.
            if (retry && step == 2)
            {
                var diagnostic = await AppBackend.Current.Host.GetHyperVDiagnosticsAsync().WaitAsync(token);
                if (!token.IsCancellationRequested && request == opening && step == 2)
                {
                    Warn(string.IsNullOrWhiteSpace(diagnostic.StatusText)
                        ? CoreMessageResolver.ResolveError(options) : diagnostic.StatusText);
                    showingOptionsWarning = true;
                }
            }
            return;
        }
        if (available.HasData)
        {
            foreach (var t in available.Data) templates.Items.Add(new ComboBoxItem { Content = FormatSecureBootTemplateName(t.Id, t.Name), Tag = t.Id });
            SyncSecureBootTemplate();
        }
        var ram = await Task.Run(AppBackend.Current.Host.TryReadHostMemoryMiB, token).WaitAsync(token);
        if (token.IsCancellationRequested || request != opening || step > 2) return;
        if (ram is { TotalMiB: > 0 })
        {
            int maxGb = Math.Max(1, (int)(ram.Value.TotalMiB / 1024));
            memory.SetRange(1, maxGb);
            if (!memoryEdited && ram.Value.AvailableMiB > 0 && ram.Value.AvailableMiB < 4608)
            {
                int floorGb = Math.Min(string.Equals(osType, "Windows", StringComparison.OrdinalIgnoreCase) ? 2 : 1, maxGb);
                int safeGb = Math.Clamp((int)((ram.Value.AvailableMiB - 512) / 1024), floorGb, Math.Min(4, maxGb));
                populating = true;
                try { memory.Value = safeGb; }
                finally { populating = false; }
            }
        }
        foreach (var refresh in refreshReadouts) refresh();
    }

    private static string FormatSecureBootTemplateName(Guid id, string? hostName)
    {
        if (id == WindowsTemplateId) return "Microsoft Windows";
        if (id == UefiCaTemplateId) return L10n.Get("Wizard_Template_UefiCa");
        if (id == OpenSourceShieldedTemplateId) return L10n.Get("Wizard_Template_OpenSourceShielded");
        return string.IsNullOrWhiteSpace(hostName) ? id.ToString("D") : hostName;
    }

    private void SyncSecureBootTemplate(bool force = false)
    {
        if (force) templateEdited = false;
        if (templateEdited || templates.Items.Count <= 1) return;
        bool isWindows = string.Equals(osType, "Windows", StringComparison.OrdinalIgnoreCase);
        Guid preferredId = isWindows ? WindowsTemplateId : UefiCaTemplateId;
        var match = templates.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is Guid id && id == preferredId)
            ?? templates.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                i.Tag is Guid && i.Content?.ToString() is { } text && (isWindows
                    ? text.Contains("Microsoft Windows", StringComparison.OrdinalIgnoreCase)
                      && !text.Contains("UEFI", StringComparison.OrdinalIgnoreCase)
                    : text.Contains("UEFI", StringComparison.OrdinalIgnoreCase)
                      || text.Contains("Certificate Authority", StringComparison.OrdinalIgnoreCase)));
        if (match == null) return;
        populating = true;
        try { templates.SelectedItem = match; }
        finally { populating = false; }
    }

    private async Task CreateAsync()
    {
        if (creating || loadingOptions || step != 2) return;
        if (invalidAmounts.Count > 0) { Warn(T("Slider_InvalidInteger")); return; }
        if (!optionsLoaded)
        {
            // Do not submit newly populated host defaults until the user has seen them.
            await RefreshCreationOptionsAsync();
            return;
        }
        if (pathEdited && string.IsNullOrWhiteSpace(pathBox.Text))
        {
            more = true;
            RefreshControls();
            Warn(T("VmAdd_LocationRequired"));
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLoaded || step != 2 || !more || !string.IsNullOrWhiteSpace(pathBox.Text)) return;
                pathBox.Focus(FocusState.Programmatic);
                pathBox.SelectAll();
                pathBox.StartBringIntoView();
            });
            return;
        }
        long memoryMiB = (long)memory.Value * 1024;
        long dynamicFloorMiB = string.Equals(osType, "Windows", StringComparison.OrdinalIgnoreCase) ? 2048L : 512L;
        var template = new VmCreationParameters
        {
            Name = nameBox.Text.Trim(), Path = pathBox.Text.Trim(), StoreNewDisksWithVm = true, Generation = Generation,
            Version = versions.SelectedItem as string ?? "8.0", ProcessorCount = cpu.Value, MemoryMiB = memoryMiB,
            MinimumMemoryMiB = dynamicMemory.IsOn ? Math.Min(memoryMiB, dynamicFloorMiB) : null,
            EnableDynamicMemory = dynamicMemory.IsOn, EnableSecureBoot = Generation == 2 && secureBoot.IsOn,
            SecureBootTemplateId = Generation == 2 && secureBoot.IsOn ? (templates.SelectedItem as ComboBoxItem)?.Tag as Guid? : null,
            EnableTpm = Generation == 2 && tpm.IsOn, IsolationType = Generation == 2 ? IsolationType : "Disabled",
            OpenHclIgvmPath = firmwarePath.Text.Trim(), DiskMode = DiskMode, DiskSizeGiB = disk.Value, UseFixedDisk = fixedDisk.SelectedValue is true,
            VhdPath = HasDisk ? mediaPath : "", CreateDifferencingDisk = HasDisk && diffDisk.IsOn,
            IsoPath = IsIso ? mediaPath : "", SwitchId = (switches.SelectedItem as ComboBoxItem)?.Tag as Guid?
        };
        if (AppBackend.Current.Lifecycle.GetCreationError(template) is { } invalid) { Warn(invalid); return; }
        var creationCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        createTask = creationCompletion.Task;
        using var source = new CancellationTokenSource();
        creationCancel = source;
        bool cancelled = false;
        string name = template.Name;
        creating = true;
        snapProgress = false;
        progressPercent = 0;
        step3Preview.Reset();
        creationName = name;
        createError = "";
        step = 3;
        progressPercent = 4;
        creationMessage = T("Wizard_StagePreparing");
        Render();
        try
        {
            try { await probeTask.WaitAsync(source.Token); }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { cancelled = true; return; }
            allowInstall = CanOfferInstall;
            progressPercent = Math.Max(progressPercent, 6);
            creationMessage = T("Wizard_StageDirectory");
            Render();

            var creationProgress = new Progress<VmCreationProgress>(p =>
            {
                if (creationCancel != source || source.IsCancellationRequested) return;
                SetStep3Progress(Math.Clamp(p.Percentage, 0, 100), DescribeCreationStage(p.Stage, template));
            });
            var result = await AppBackend.Current.Lifecycle.CreateVirtualMachineAsync(template, creationProgress, source.Token);
            creationCancel = null;
            if (result.CancelledCleanly)
            {
                cancelled = true;
                if (result.VmId.HasValue && Created != null) await Created(null);
                return;
            }
            partialCreation |= result.VmId.HasValue || result.OutcomeUnknown
                || result.CleanupError != null || result.RetainedPaths.Count > 0;
            if (!result.Success || result.VmId is not { } vm)
            {
                allowInstall = false;
                receipt = null;
                progressPercent = 100;
                creationMessage = "";
                createError = result.EnvironmentIssue is
                    { Stage: HyperVCheckStage.Vmms, DiagnosticKind: HyperVDiagnosticKind.NotRunning }
                    ? T("Wizard_VmmsNotRunning")
                    : string.IsNullOrWhiteSpace(result.Error)
                    ? T("VmAdd_CreateFailed")
                    : CoreMessageResolver.PresentRaw(result.Error, result.ErrorKind).Summary;
                if (result.CleanupError != null) createError += Environment.NewLine + result.CleanupError;
                return;
            }
            creationName = result.ActualName ?? template.Name;
            SetStep3Progress(94, T("Wizard_StageFinalize"));
            Render();
            var metadata = await AppBackend.Current.Lifecycle.SetMetadataAsync(vm, VmMetadataKeys.OsType, osType);
            if (Created != null) await Created(vm);
            Require(metadata);
            if (nested.IsOn)
                Require(await AppBackend.Current.Settings.SetVmProcessorAsync(vm, new VmProcessorSettings { ExposeVirtualizationExtensions = true },
                    (string[])[nameof(VmProcessorSettings.ExposeVirtualizationExtensions)]));
            Require(await AppBackend.Current.Settings.SetCheckpointsEnabledAsync(vm, snapshots.IsOn));
            if (allowInstall && result.ConfigurationIssues.Count == 0) receipt = result;
            else allowInstall = false;
            progressPercent = 100;
            ready = true;
            creationMessage = "";
        }
        catch (BackendOperationException ex) when (template.DiskMode == 1 && !template.CreateDifferencingDisk &&
            !partialCreation && ex.Result.ErrorKind == BackendErrorKind.Conflict)
        {
            // The backend refused writable attachment before provisioning. Keep the user's configuration.
            step = 2;
            more = true;
            Warn(ex.Result.Error);
        }
        catch (Exception ex)
        {
            allowInstall = false;
            receipt = null;
            progressPercent = 100;
            creationMessage = "";
            createError = CoreMessageResolver.ResolveException(ex);
        }
        finally
        {
            creationCancel = null;
            creating = false;
            creationCompletion.TrySetResult();
            if (cancelled) Closed?.Invoke();
            else Render();
        }
    }

    private void SetStep3Progress(int percent, string message)
    {
        progressPercent = Math.Max(progressPercent, Math.Clamp(percent, 0, 100));
        creationMessage = message;
        if (step == 3 && creating)
            step3Preview.UpdateProgress(progressPercent, message, active: true);
    }

    private static string DescribeCreationStage(VmCreationStage stage, VmCreationParameters template) => stage switch
    {
        VmCreationStage.ReservingDirectory => T("Wizard_StageDirectory"),
        VmCreationStage.WritingConfiguration => T("Wizard_StageConfig"),
        VmCreationStage.ApplyingHardware => T("Wizard_StageHardware"),
        VmCreationStage.CreatingDisk => template.DiskMode switch
        {
            2 => T("Wizard_StageDiskEmpty"),
            1 => T(template.CreateDifferencingDisk ? "Wizard_StageDiskDiff" : "Wizard_StageDiskAttach"),
            _ when template.UseFixedDisk => L10n.Format("Wizard_StageDiskFixed", template.DiskSizeGiB),
            _ when !string.IsNullOrWhiteSpace(template.IsoPath) => T("Wizard_StageDiskIso"),
            _ => L10n.Format("Wizard_StageDisk", template.DiskSizeGiB)
        },
        VmCreationStage.AttachingMedia => T("Wizard_StageMedia"),
        VmCreationStage.ConfiguringSecurity => template.EnableTpm
            ? T("Wizard_StageSecurityTpm")
            : template.EnableSecureBoot
                ? T("Wizard_StageSecurity")
                : T("Wizard_StageFinalize"),
        _ => T("Wizard_StagePreparing")
    };

    private static void Require(BackendResult response)
    {
        if (!response.Success) throw new BackendOperationException(response);
    }
}
