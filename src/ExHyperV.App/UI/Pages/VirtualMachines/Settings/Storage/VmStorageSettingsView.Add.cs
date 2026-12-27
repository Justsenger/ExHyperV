using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Storage;

public sealed partial class VmStorageSettingsView
{
    private async Task<FileCheck> CheckExistingDiskAsync(string path, string? replacingToken, FileCheck check, CancellationToken token)
    {
        if (!check.Valid) return check;
        if (DiskAttachmentConflict.IsAttached(attachments, path, replacingToken))
            return FileCheck.Error(L10n.Get("Storage_DiskAlreadyAttached"));
        bool conflict = await DiskAttachmentConflict.HasConflictAsync(attachments, path, false, replacingToken,
            async disk => Data(await AppBackend.Current.Settings.InspectDifferencingChainAsync(disk).WaitAsync(token)));
        return conflict ? FileCheck.Error(L10n.Get("Storage_DiskChainConflict")) : check;
    }

    private enum Source { Existing, New, Physical }
    private sealed class AddDraft
    {
        public bool Dvd, ShowAdvanced;
        public Source Source;
        public string DriveType => Dvd ? "DvdDrive" : "HardDisk";
        public readonly SlotDraft Slot = new();
        public string DiskPath = "", NewDisk = "", IsoPath = "", NewIso = "", Folder = "", Label = "NewISO";
        public string Parent = "", Type = "Dynamic", Capacity = "128", Sector = "Default";
        public int BlockMiB;
        public IReadOnlyList<VmPassthroughCandidate>? Candidates;
        public readonly List<VmPassthroughCandidate> Selected = [];
        public string Path
        {
            get => (Dvd, Source) switch
            {
                (true, Source.New) => NewIso, (true, _) => IsoPath, (false, Source.New) => NewDisk, _ => DiskPath
            };
            set
            {
                if (Dvd && Source == Source.New) NewIso = value;
                else if (Dvd) IsoPath = value;
                else if (Source == Source.New) NewDisk = value;
                else DiskPath = value;
            }
        }
    }

    private void RenderAdd(AddDraft d)
    {
        draftProbe.Cancel();
        bool physical = d.Source == Source.Physical;
        bool create = d.Source == Source.New;
        bool diff = create && !d.Dvd && d.Type == "Differencing";
        bool gen2Optical = physical && d.Dvd && generation != 1;
        bool canAddInState = CanAddInPowerState;
        bool gen1NonOffOptical = generation == 1 && IsNotPoweredOff && d.Dvd;
        bool gen1RunningOptical = generation == 1 && powerState == VmState.Running && d.Dvd;
        var confirm = Command(L10n.Get("Pcie_Add"), () => _ = RunAsync(() => SubmitAddAsync(d)), accent: true, enabled: false);
        void SelectDrive(bool dvd)
        {
            if (dvd == d.Dvd) return;
            d.Dvd = dvd;
            d.Selected.Clear();
            Render();
        }
        pivot.Content = PivotHeader(this, ((string, string, bool, Action)[])[
            ("\uEDA2", L10n.Get("Storage_HardDisk"), !d.Dvd, () => SelectDrive(false)),
            ("\uE958", L10n.Get("Storage_OpticalDrive"), d.Dvd, () => SelectDrive(true))
        ], ShowList, confirm);

        var source = Pill(d.Source.ToString(), value =>
        {
            d.Source = Enum.Parse<Source>(value);
            Render();
        },
            new("Existing", L10n.Get("Storage_AttachFile")),
            new("New", d.Dvd ? L10n.Get("Storage_CreateIso") : L10n.Get("Storage_CreateDisk")),
            new("Physical", d.Dvd ? L10n.Get("Dev_PhysicalOpticalDrive") : L10n.Get("Dev_PhysicalDisk"), !d.Dvd || generation == 1));
        var rows = new List<UIElement> { SettingRow(L10n.Get("Storage_AddMethod"), null, source) };
        var feedback = new Border { Visibility = Visibility.Collapsed };
        var parentFeedback = new Border { Visibility = Visibility.Collapsed };
        var listFeedback = Stack();
        var listSpinner = new ProgressRing { Width = 14, Height = 14, IsActive = false, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var sizeFeedback = new Border { Visibility = Visibility.Collapsed };
        var batchFeedback = new Border { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        static void SetSlot(Border slot, UIElement? child)
        {
            slot.Child = child;
            slot.Visibility = child != null ? Visibility.Visible : Visibility.Collapsed;
        }
        bool sourceValid = false;
        Border? slotCard = null;
        StopPassthroughPoll();

        static string CandidateKey(VmPassthroughCandidate c) =>
            c.Disk is { } dk ? $"disk:{dk.Number}:{dk.UniqueId}" : $"dvd:{c.OpticalDrive?.PnpDeviceId}";

        bool CapacityValid()
        {
            if (!create || d.Dvd || diff) return true;
            int max = d.Path.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) ? 2040 : 65536;
            bool valid = int.TryParse(d.Capacity, out var n) && n >= 1 && n <= max;
            SetSlot(sizeFeedback, valid ? null : max == 2040 && n > max
                ? Banner(L10n.Get("Storage_VhdCapacityLimit"), InfoBarSeverity.Warning,
                    InlineCommand(L10n.Get("Storage_UseVhdx"), () => { d.Path = Path.ChangeExtension(d.Path, ".vhdx"); Render(); }))
                : Banner(L10n.Format("Storage_CapacityRange", max), InfoBarSeverity.Warning));
            return valid;
        }
        void Validate()
        {
            bool sizeValid = CapacityValid();
            bool enoughSlots = !physical || d.Selected.Count <= 1 || PhysicalSlots(d).Count == d.Selected.Count;
            SetSlot(batchFeedback, physical && d.Selected.Count > 1 ? Banner(enoughSlots
                ? L10n.Format("Storage_SequentialSlots", d.Selected.Count) : L10n.Get("Storage_NotEnoughSlots"),
                enoughSlots ? InfoBarSeverity.Informational : InfoBarSeverity.Warning) : null);
            confirm.IsEnabled = CanWrite && canAddInState
                && !gen2Optical && !gen1NonOffOptical
                && d.Slot.Error == null && sizeValid && sourceValid && enoughSlots && (!physical || d.Selected.Count > 0);
        }

        void RenderCandidateList(IReadOnlyList<VmPassthroughCandidate> all, bool dvd)
        {
            listSpinner.IsActive = false;
            listSpinner.Visibility = Visibility.Collapsed;
            var selectedKeys = d.Selected.Select(CandidateKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var candidates = all.Where(c => dvd ? c.OpticalDrive != null : c.Disk != null).ToList();
            d.Selected.Clear();
            foreach (var c in candidates)
                if (c.Availability == VmPassthroughAvailability.Available && selectedKeys.Contains(CandidateKey(c)))
                    d.Selected.Add(c);
            listFeedback.Children.Clear();
            if (candidates.Count == 0)
            {
                listFeedback.Children.Add(new TextBlock
                {
                    Text = dvd ? L10n.Get("Storage_NoHostOptical") : L10n.Get("Storage_NoHostDisks"),
                    FontSize = 13,
                    Opacity = 0.65,
                    Margin = new Thickness(2, 4, 2, 4)
                });
            }
            foreach (var c in candidates)
            {
                var card = CandidateCard(c, d.Selected.Contains(c), () =>
                {
                    if (!d.Selected.Remove(c)) d.Selected.Add(c);
                    Render();
                });
                listFeedback.Children.Add(card);
            }
            sourceValid = true;
            Validate();
        }

        void StartPassthroughAutoRefresh(bool dvd)
        {
            StopPassthroughPoll();
            passthroughPollHandler = async (_, _) =>
            {
                if (IsStopped || adding != d || d.Source != Source.Physical || d.Dvd != dvd)
                {
                    StopPassthroughPoll();
                    return;
                }
                if (passthroughPollBusy) return;
                passthroughPollBusy = true;
                try
                {
                    var latest = Data(await Task.Run(() => AppBackend.Current.Settings.GetPassthroughCandidatesAsync(VmId)).WaitAsync(CancellationToken));
                    if (IsStopped || adding != d || d.Source != Source.Physical || d.Dvd != dvd) return;
                    d.Candidates = latest;
                    RenderCandidateList(latest, dvd);
                }
                catch (Exception ex)
                {
                    if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Storage", "PassthroughRefreshFailed", ex, TraceEventType.Warning);
                }
                finally { passthroughPollBusy = false; }
            };
            passthroughPollTimer.Tick += passthroughPollHandler;
            passthroughPollTimer.Start();
        }

        void SetFeedback(FileCheck check)
        {
            sourceValid = check.Valid;
            if (physical)
            {
                listSpinner.IsActive = false;
                listSpinner.Visibility = Visibility.Collapsed;
                listFeedback.Children.Clear();
                if (check.Message.Length > 0) listFeedback.Children.Add(Banner(check.Message, check.Severity));
            }
            else
            {
                SetSlot(feedback, check.Message.Length > 0 ? Banner(check.Message, check.Severity) : null);
            }
            Validate();
        }

        void CheckSource()
        {
            bool conflict = diff && attachments.Any(item => item.DriveType == "HardDisk" &&
                item.DiskType == "Virtual" && SamePath(item.PathOrDiskNumber, d.Parent));
            if (slotCard != null) slotCard.Visibility = conflict ? Visibility.Collapsed : Visibility.Visible;
            if (conflict)
            {
                draftProbe.Cancel();
                sourceValid = false;
                SetSlot(feedback, null);
                SetSlot(parentFeedback, Banner(L10n.Get("Storage_ParentConflict"), InfoBarSeverity.Error));
                Validate();
                return;
            }
            if (d.Dvd && !physical && !create && d.Path.Length == 0)
            {
                draftProbe.Cancel();
                SetFeedback(FileCheck.Ok());
                return;
            }
            sourceValid = false;
            Validate();
            if (gen2Optical || (!physical && string.IsNullOrWhiteSpace(d.Path) && (!d.Dvd || create)))
            {
                draftProbe.Cancel();
                SetSlot(feedback, null);
                SetSlot(parentFeedback, null);
                listFeedback.Children.Clear();
                return;
            }
            if (physical)
            {
                if (d.Candidates != null)
                {
                    RenderCandidateList(d.Candidates, d.Dvd);
                    StartPassthroughAutoRefresh(d.Dvd);
                    return;
                }
                listFeedback.Children.Clear();
                listSpinner.IsActive = true;
                listSpinner.Visibility = Visibility.Visible;
                listFeedback.Children.Add(listSpinner);
            }
            else
            {
                SetSlot(feedback, null);
                SetSlot(parentFeedback, diff && !Path.IsPathFullyQualified(d.Parent)
                    ? Banner(L10n.Get("Storage_NoParentSelected")) : null);
            }
            string path = d.Path, parent = d.Parent, folder = d.Folder;
            bool dvd = d.Dvd;
            _ = draftProbe.StartAsync(CancellationToken, async token =>
            {
                if (physical)
                {
                    d.Candidates = Data(await Task.Run(() => AppBackend.Current.Settings.GetPassthroughCandidatesAsync(VmId), token).WaitAsync(token));
                    token.ThrowIfCancellationRequested();
                    RenderCandidateList(d.Candidates, dvd);
                    StartPassthroughAutoRefresh(dvd);
                    return;
                }
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                bool showPathChecking = path.Length > 0;
                bool showParentChecking = diff && Path.IsPathFullyQualified(parent);
                if (showPathChecking || showParentChecking)
                {
                    _ = ShowCheckingAfterDelayAsync(delayCts.Token, showPathChecking, showParentChecking);
                }
                async Task ShowCheckingAfterDelayAsync(CancellationToken delayToken, bool showPath, bool showParent)
                {
                    try
                    {
                        await Task.Delay(250, delayToken);
                        if (delayToken.IsCancellationRequested) return;
                        if (showPath) SetSlot(feedback, Banner(L10n.Get("Storage_CheckingPath")));
                        if (showParent) SetSlot(parentFeedback, Banner(L10n.Get("Storage_CheckingParentChain")));
                    }
                    catch (OperationCanceledException) { }
                }
                FileCheck result;
                VmDiskChainInspection? chain = null;
                try
                {
                    result = await Task.Run(() => CheckMedia(path, dvd, create), token).WaitAsync(token);
                    if (!create && !dvd) result = await CheckExistingDiskAsync(path, null, result, token);
                    if (create && dvd && !await Task.Run(() => Path.IsPathFullyQualified(folder) && Directory.Exists(folder), token).WaitAsync(token))
                        result = FileCheck.Error(L10n.Get("Storage_SelectIsoFolder"));
                    if (diff && Path.IsPathFullyQualified(parent))
                        chain = Data(await AppBackend.Current.Settings.InspectDifferencingChainAsync(parent).WaitAsync(token));
                }
                finally
                {
                    delayCts.Cancel();
                }
                token.ThrowIfCancellationRequested();
                SetFeedback(result);
                if (diff)
                {
                    SetSlot(parentFeedback, chain == null ? Banner(L10n.Get("Storage_NoParentSelected")) : ChainSummary(chain));
                    sourceValid &= chain?.IsComplete == true;
                    if (chain?.Nodes.FirstOrDefault()?.Format is string format && Path.IsPathFullyQualified(path)
                        && !SamePath(Path.GetExtension(path), format))
                    {
                        sourceValid = false;
                        SetSlot(parentFeedback, Banner(L10n.Format("Storage_ParentExtensionMismatch", format.TrimStart('.').ToUpperInvariant()), InfoBarSeverity.Warning,
                            InlineCommand(L10n.Format("Storage_ChangeExtension", format), () => { d.Path = Path.ChangeExtension(path, format); Render(); })));
                    }
                    Validate();
                }
            }, message => SetFeedback(FileCheck.Error(message)));
        }

        if (physical)
        {
            if (gen2Optical)
            {
                rows.Add(CardRow(Banner(L10n.Get("Storage_PhysicalDvdRequiresIde"), InfoBarSeverity.Warning,
                    InlineCommand(L10n.Get("Storage_SwitchToFile"), () => { d.Source = Source.Existing; Render(); }))));
            }
            else
            {
                var physContainer = new StackPanel { Spacing = 0, Children = { listFeedback, batchFeedback } };
                rows.Add(CardRow(physContainer, padding: new Thickness(16, 12, 16, 12)));
            }
        }
        else if (create && d.Dvd)
        {
            rows.Add(FieldRowCard(L10n.Get("Storage_SourceFolder"), null, null,
                PathInput(d.Folder, @"C:\Drivers\Package", StoragePickers.FolderAsync, v => { d.Folder = v; CheckSource(); }, out _)));
            var labelBox = new TextBox { Text = d.Label, Width = 240, PlaceholderText = "NewISO" };
            labelBox.TextChanged += (_, _) => d.Label = labelBox.Text.Trim();
            rows.Add(SettingRow(L10n.Get("Storage_VolumeLabel"), null, labelBox));
            rows.Add(FieldRowCard(L10n.Get("Storage_OutputPath"), null, null,
                PathInput(d.Path, @"D:\Hyper-V\ISO\output.iso", () => SaveMedia(true), v => { d.Path = v; CheckSource(); }, out _, L10n.Get("Storage_SaveTo")),
                feedback));
        }
        else if (create)
        {
            Grid? formatGrid = null;
            void UpdateFormatOptions()
            {
                bool vhd = d.Path.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase);
                if (vhd) { d.Sector = "Default"; d.BlockMiB = 0; }
                if (formatGrid == null || formatGrid.Tag is bool previous && previous == vhd) return;
                formatGrid.Tag = vhd;
                formatGrid.Children.Clear();
                var title = L10n.Get("Storage_PhysicalSectorFormat");
                FrameworkElement sectorCol = vhd
                    ? Split(SettingLabel(title, null), new TextBlock { Text = L10n.Get("Common_Default"), FontSize = 16 })
                    : StopSelector(title, L10n.Get("Storage_PhysicalSectorFormatHelp"),
                        [L10n.Get("Common_Default"), "512n", "512e", "4Kn"],
                        Array.IndexOf(Sectors, d.Sector), i => d.Sector = Sectors[i]);
                var blockTitle = L10n.Get("Storage_BlockSize");
                FrameworkElement blockCol = vhd
                    ? Split(SettingLabel(blockTitle, null), new TextBlock { Text = L10n.Get("Common_Default"), FontSize = 16 })
                    : StopSelector(blockTitle, L10n.Get("Storage_BlockSizeHelp"),
                        Blocks.Select(n => n == 0 ? L10n.Get("Common_Default") : $"{n} MiB").ToArray(),
                        Array.IndexOf(Blocks, d.BlockMiB), i => d.BlockMiB = Blocks[i]);
                Grid.SetColumn(blockCol, 1);
                formatGrid.Children.Add(sectorCol);
                formatGrid.Children.Add(blockCol);
            }
            rows.Add(FieldRowCard(L10n.Get("Storage_DiskFilePath"), null, L10n.Get("Storage_DiskExtensionHelp"),
                PathInput(d.Path, @"D:\Hyper-V\Virtual Hard Disks\new_disk.vhdx", () => SaveMedia(false), v => { d.Path = v; UpdateFormatOptions(); CheckSource(); }, out _, L10n.Get("Storage_SaveTo")),
                feedback));
            rows.Add(SettingRow(L10n.Get("Storage_DiskType"),
                L10n.Get("Storage_DiskTypeHelp"),
                Pill(d.Type, v => { d.Type = v; Render(); },
                    new("Dynamic", L10n.Get("Dev_VhdDynamic")), new("Fixed", L10n.Get("Dev_VhdFixed")), new("Differencing", L10n.Get("Storage_DifferencingDisk")))));
            if (diff)
            {
                rows.Add(FieldRowCard(L10n.Get("Storage_ParentPath"), null, L10n.Get("Storage_InheritParentFormat"),
                    PathInput(d.Parent, L10n.Get("Storage_SelectReadOnlyParent"), () => OpenMedia(false), v => { d.Parent = v; CheckSource(); }, out _),
                    parentFeedback));
            }
            else
            {
                rows.Add(CapacitySection(L10n.Get("Storage_VirtualCapacity"), L10n.Get("Storage_VirtualCapacityHelp"),
                    d.Capacity, v => { d.Capacity = v; Validate(); }, sizeFeedback));
                var advChevron = new FontIcon
                {
                    Glyph = d.ShowAdvanced ? "\uE70E" : "\uE70D",
                    FontFamily = AppFonts.SegoeFluent, FontSize = 12,
                    Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush")
                };
                var advRow = CardRow(Split(new TextBlock { Text = L10n.Get("Storage_AdvancedFormat"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center }, advChevron));
                var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                var hover = ThemeHelper.ThemeBrush(this, "SubtleFillColorTertiaryBrush");
                advRow.Background = transparent;
                advRow.PointerEntered += (_, _) => advRow.Background = hover;
                advRow.PointerExited += (_, _) => advRow.Background = transparent;
                advRow.PointerCanceled += (_, _) => advRow.Background = transparent;
                advRow.Tapped += (_, _) => { d.ShowAdvanced = !d.ShowAdvanced; Render(); };
                rows.Add(advRow);
                if (d.ShowAdvanced)
                {
                    formatGrid = new Grid { ColumnSpacing = 20 };
                    formatGrid.ColumnDefinitions.Add(new());
                    formatGrid.ColumnDefinitions.Add(new());
                    rows.Add(CardRow(formatGrid));
                }
            }
            UpdateFormatOptions();
        }
        else
        {
            rows.Add(FieldRowCard(
                d.Dvd ? L10n.Get("Storage_IsoImageFile") : L10n.Get("Storage_DiskFilePath"),
                null,
                null,
                PathInput(d.Path, d.Dvd ? L10n.Get("Storage_EmptyDvdPlaceholder") : @"D:\Hyper-V\Virtual Hard Disks\disk.vhdx",
                    () => OpenMedia(d.Dvd), v => { d.Path = v; CheckSource(); }, out _),
                feedback));
        }

        page.Children.Add(GroupedCard([.. rows]));
        if (gen1RunningOptical)
            page.Children.Add(Banner(L10n.Get("Storage_OfflineGen1Dvd"), InfoBarSeverity.Warning));
        if (!canAddInState)
            page.Children.Add(Banner(L10n.Get("Storage_AddStateRequired"), InfoBarSeverity.Warning));
        if (!gen2Optical && !gen1NonOffOptical)
        {
            var slotNotice = new Border();
            page.Children.Add(slotCard = SlotCard(d.Slot, d.DriveType, null, CanWrite && canAddInState, Validate, slotNotice));
            page.Children.Add(slotNotice);
        }
        CheckSource();
    }

    private static readonly string[] Sectors = ["Default", "512n", "512e", "4kn"];
    private static readonly int[] Blocks = [0, 1, 2, 4, 8, 16, 32, 64, 128, 256];
    private StackPanel StopSelector(string title, string description, string[] labels, int index, Action<int> change)
    {
        int safeIdx = Math.Clamp(index, 0, labels.Length - 1);
        var label = SettingLabel(title, description);
        var readout = new TextBlock
        {
            Text = labels[safeIdx], FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center
        };
        var slider = new SettingsEnergySlider(EnergySliderKind.Custom, compact: false) { CustomHintFormatter = i => labels[i] };
        slider.SetRange(0, labels.Length - 1);
        slider.Value = safeIdx;
        slider.ValueChanged += i => { readout.Text = labels[i]; change(i); };
        AutomationProperties.SetName(slider, title);
        return new StackPanel { Spacing = 8, Children = { Split(label, readout), slider } };
    }

    private FrameworkElement CandidateCard(VmPassthroughCandidate c, bool selected, Action select)
    {
        bool available = c.Availability == VmPassthroughAvailability.Available;
        string title = c.Disk is { } disk ? disk.FriendlyName : c.OpticalDrive!.Model;
        string sizeText = c.Disk is { } d2 ? ByteSizeFormatter.FormatFromGiB(d2.SizeGiB, binary: false, decimals: 1, zeroText: "0 B") : c.OpticalDrive!.Drive;
        string[] subParts = c.Disk is { } d3
            ? [L10n.Format("Overview_DiskIndexed", d3.Number), d3.IsOffline == true ? L10n.Get("Storage_DiskOffline") : d3.IsOffline == false ? L10n.Get("Storage_DiskOnline") : ""]
            : [c.OpticalDrive!.Drive];
        string status = c.Availability switch
        {
            VmPassthroughAvailability.Available => L10n.Get("Storage_AvailablePassthrough"),
            VmPassthroughAvailability.Assigned => c.OwnerVmId == VmId ? L10n.Get("Storage_AssignedHere") : L10n.Get("Storage_AssignedElsewhere"),
            _ => L10n.Get("Pcie_Unavailable")
        };

        var checkbox = new Border
        {
            Width = 18, Height = 18, CornerRadius = new(4), BorderThickness = new(1.5),
            BorderBrush = ThemeHelper.ThemeBrush(this, selected ? "VmAccentBrush" : "TextFillColorTertiaryBrush"),
            Background = selected ? ThemeHelper.ThemeBrush(this, "VmAccentBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = available ? 1.0 : 0.45,
            Child = selected ? new FontIcon
            {
                Glyph = "\uE73E", FontFamily = AppFonts.SegoeFluent, FontSize = 11,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
            } : null
        };

        var subRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var part in subParts.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            subRow.Children.Add(new TextBlock
            {
                Text = part, FontSize = 12,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
            });
        }
        var info = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = available ? 1.0 : 0.55,
            Children =
            {
                new TextBlock { Text = title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 },
                subRow
            }
        };
        var badge = Badge(this, status);
        badge.Height = 20;
        badge.Padding = new(7, 0, 7, 0);
        badge.Opacity = available ? 1.0 : 0.72;
        ((TextBlock)badge.Child).VerticalAlignment = VerticalAlignment.Center;

        var rightItems = new List<FrameworkElement> { badge };
        string reason = Clean(c.Message);
        if (!available && c.Availability != VmPassthroughAvailability.Assigned && !string.IsNullOrWhiteSpace(reason))
        {
            var reasonInfo = new SettingInfoButton(status, reason)
            {
                Width = 20, Height = 20, MinWidth = 20, MinHeight = 20
            };
            rightItems.Add(reasonInfo);
        }
        rightItems.Add(new TextBlock
        {
            Text = sizeText, FontSize = 12, MinWidth = 74, TextAlignment = TextAlignment.Right,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
            Opacity = available ? 1.0 : 0.72,
            VerticalAlignment = VerticalAlignment.Center
        });
        var iconBadge = new Border
        {
            Width = 36, Height = 36, CornerRadius = new(4),
            Opacity = available ? 1.0 : 0.55,
            Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorSecondaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            Child = new FontIcon
            {
                Glyph = c.Disk != null ? "\uEC59" : "\uE958",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 17,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush")
            }
        };
        var right = Actions(8, [.. rightItems]);
        var rowContent = Split(WithLeading(checkbox, WithLeading(iconBadge, info)), right);

        if (!available)
        {
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new(4),
                BorderThickness = new(1),
                Padding = new(12, 10, 12, 10),
                Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorTertiaryBrush"),
                BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
                Child = rowContent
            };
        }

        var host = new Grid();
        if (selected)
        {
            host.Children.Add(new Border
            {
                Width = 3, Height = 20, CornerRadius = new(1.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(-12, 0, 0, 0),
                Background = ThemeHelper.ThemeBrush(this, "VmAccentBrush")
            });
        }
        host.Children.Add(rowContent);

        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new(4),
            BorderThickness = new(1),
            Padding = new(12, 10, 12, 10),
            Background = ThemeHelper.ThemeBrush(this, selected ? "CardBackgroundFillColorDefaultBrush" : "SubtleFillColorTertiaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, selected ? "VmAccentBrush" : "CardStrokeColorDefaultBrush"),
            Content = host
        };
        AutomationProperties.SetName(b, $"{title} {status}");
        b.Click += (_, _) => select();
        return b;
    }

    private List<VmStorageSlot> PhysicalSlots(AddDraft d)
    {
        var first = new VmStorageSlot(d.Slot.Type, d.Slot.Number, d.Slot.Location);
        var available = from type in AppBackend.Current.Settings.GetControllerTypes(generation, IsNotPoweredOff, d.DriveType)
                        from number in AppBackend.Current.Settings.GetControllerNumbers(type)
                        from location in AppBackend.Current.Settings.GetAvailableLocations(type, number, attachments)
                        select new VmStorageSlot(type, number, location);
        // A manual batch uses the selected slot, then the same controller's remaining slots.
        return available.OrderByDescending(s => s == first)
            .ThenByDescending(s => !d.Slot.Automatic && s.ControllerType == first.ControllerType && s.ControllerNumber == first.ControllerNumber)
            .Take(d.Selected.Count).ToList();
    }

    private async Task SubmitAddAsync(AddDraft d)
    {
        if (!CanWrite || d != adding) return;
        bool create = d.Source == Source.New;
        if (d.Source == Source.Physical) { await SubmitPhysicalAsync(d); return; }
        bool disk = create && !d.Dvd, independent = disk && d.Type != "Differencing";
        var request = new VmStorageAddRequest
        {
            DriveType = d.DriveType, ControllerType = d.Slot.Type, ControllerNumber = d.Slot.Number, Location = d.Slot.Location,
            IsNew = create, PathOrNumber = d.Path,
            VhdType = disk ? d.Type : "Dynamic", ParentPath = disk && !independent ? d.Parent : null,
            SizeGiB = independent ? int.Parse(d.Capacity) : null, SectorFormat = independent ? d.Sector : "Default",
            BlockSizeBytes = independent && d.BlockMiB > 0 ? (uint)d.BlockMiB * 1048576 : null,
            IsoSourcePath = create && d.Dvd ? d.Folder : null, IsoOutputPath = create && d.Dvd ? d.Path : null,
            IsoVolumeLabel = create && d.Dvd ? d.Label : null
        };
        await ReadSnapshotAsync();
        if (!CanAddInPowerState) { Render(); throw new ArgumentException(L10n.Get("Storage_AddStateRequired")); }
        var prepared = await Task.Run(() => AppBackend.Current.Settings.PrepareAddRequest(request, generation, IsNotPoweredOff, attachments));
        if (!prepared.Success) { Render(); throw new InvalidOperationException(CoreMessageResolver.PresentRaw(prepared.Error).Summary); }
        CancellationToken.ThrowIfCancellationRequested();
        string title = create && d.Dvd ? L10n.Get("Storage_PackAttachIso") : L10n.Get("Storage_AddDevice");
        await RunSingleAsync(title, async () =>
        {
            var result = await AppBackend.Current.Settings.AddDriveAsync(VmId, prepared.Request!);
            return result.Success ? BackendResult.Ok() : Failure(result);
        }, openList: !(create && d.Dvd));
    }

    private async Task SubmitPhysicalAsync(AddDraft d)
    {
        await ReadSnapshotAsync();
        if (!CanAddInPowerState) { Render(); throw new ArgumentException(L10n.Get("Storage_AddStateRequired")); }
        var candidates = Data(await AppBackend.Current.Settings.GetPassthroughCandidatesAsync(VmId).WaitAsync(CancellationToken));
        if (d.Selected.Any(selected => !candidates.Any(current => current.Availability == VmPassthroughAvailability.Available &&
            (selected.Disk is { } disk ? current.Disk is { } fresh && disk.Number == fresh.Number &&
                disk.SizeBytes == fresh.SizeBytes && SamePath(disk.UniqueId, fresh.UniqueId) && SamePath(disk.SerialNumber, fresh.SerialNumber)
                : SamePath(selected.OpticalDrive!.PnpDeviceId, current.OpticalDrive?.PnpDeviceId)))))
        {
            d.Candidates = candidates;
            d.Selected.Clear();
            Render();
            throw new ArgumentException(L10n.Get("Storage_PassthroughChanged"));
        }
        var slots = PhysicalSlots(d);
        if (slots.Count == 0 || slots.Count != d.Selected.Count ||
            slots[0] != new VmStorageSlot(d.Slot.Type, d.Slot.Number, d.Slot.Location))
        {
            Render();
            throw new ArgumentException(L10n.Get("Storage_SlotChanged"));
        }
        var requests = new List<VmStorageAddRequest>();
        for (int i = 0; i < slots.Count; i++)
        {
            var c = d.Selected[i];
            var slot = slots[i];
            var request = new VmStorageAddRequest
            {
                DriveType = d.DriveType, IsPhysical = true, PhysicalDisk = c.Disk, PathOrNumber = c.OpticalDrive?.PnpDeviceId,
                ControllerType = slot.ControllerType, ControllerNumber = slot.ControllerNumber, Location = slot.Location
            };
            var prepared = AppBackend.Current.Settings.PrepareAddRequest(request, generation, IsNotPoweredOff, attachments);
            if (!prepared.Success) throw new InvalidOperationException(CoreMessageResolver.PresentRaw(prepared.Error).Summary);
            requests.Add(prepared.Request!);
        }
        var labels = d.Selected.Select(c => c.Disk is { } disk ? L10n.Format("Storage_AttachDiskStep", disk.Number, disk.FriendlyName)
            : L10n.Format("Storage_AttachDvdStep", c.OpticalDrive!.Drive)).ToArray();
        await RunStorageTaskAsync(L10n.Get("Storage_AddPhysicalDevice"), labels, async (progress, ct) =>
        {
            for (int i = 0; i < requests.Count; i++)
            {
                if (i == 0) ct.ThrowIfCancellationRequested();
                progress.Report((i, -1, labels[i]));
                var result = await AppBackend.Current.Settings.AddDriveAsync(VmId, requests[i]);
                if (!result.Success) return Failure(result);
                progress.Report((i, 100, labels[i] + L10n.Get("Common_Completed")));
            }
            return BackendResult.Ok();
        }, openList: true);
    }
}
