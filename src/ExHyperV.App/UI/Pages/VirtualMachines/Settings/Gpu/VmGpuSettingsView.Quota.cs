using System.Collections.Concurrent;
using System.Globalization;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;

public sealed partial class VmGpuSettingsView
{
    private const int QuotaMemoryMinMiB = 512;
    private const int QuotaMemoryMaxMiB = 1048576;
    private const int QuotaSessionMaxLimit = 256;
    private const int QuotaMemoryScaleFactor = 10;

    private static readonly int[] QuotaMemoryStops =
    [
        512, 1024, 2048, 3072, 4096, 6144, 8192, 10240, 12288,
        16384, 20480, 24576, 32768, 49152, 65536, 98304, 131072
    ];

    private enum GpuQuotaSlotStatus { Loading, Error, Absent, Hidden, Ready, Unavailable }

    private sealed record GpuQuotaSlotState(
        GpuQuotaSlotStatus Status,
        bool Visible,
        bool Usable,
        ExtensionModule? Module,
        string Authorization,
        string Service,
        string Reason,
        bool CanUseMemory,
        bool CanUseCompute,
        string MemoryReason,
        string ComputeReason);

    private sealed class GpuQuotaDraft
    {
        public int? MemoryMiB { get; set; }
        public int PerformancePercent { get; set; } = 100;
        public int? MaxEncodeSessions { get; set; }
        public int? MaxDecodeSessions { get; set; }
        public string Status { get; set; } = "none";
        public bool PreviousQuotaDetected { get; set; }
        public string DiagnosticId { get; set; } = string.Empty;

        public GpuQuotaDraft Clone() => new()
        {
            MemoryMiB = MemoryMiB,
            PerformancePercent = PerformancePercent,
            MaxEncodeSessions = MaxEncodeSessions,
            MaxDecodeSessions = MaxDecodeSessions,
            Status = Status,
            PreviousQuotaDetected = PreviousQuotaDetected,
            DiagnosticId = DiagnosticId
        };

        public bool HasActiveLimit =>
            MemoryMiB.HasValue || PerformancePercent < 100 || MaxEncodeSessions.HasValue || MaxDecodeSessions.HasValue;

        public bool HasSavedOrWarning =>
            HasActiveLimit || PreviousQuotaDetected || Status is "applied" or "skipped" or "unconfirmed" or "unknown" or "failed";

        public bool LimitsEqual(GpuQuotaDraft? other) =>
            other != null &&
            MemoryMiB == other.MemoryMiB &&
            PerformancePercent == other.PerformancePercent &&
            MaxEncodeSessions == other.MaxEncodeSessions &&
            MaxDecodeSessions == other.MaxDecodeSessions;
    }

    private sealed record GpuQuotaMemoryBounds(bool IsDiscrete, bool IsUma, int TotalMiB, int SliderMaxMiB, int[] FiniteStops);

    private sealed record GpuQuotaSummaryDisplay(string Text, bool Caution);

    private static readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, GpuQuotaDraft>> savedQuotasByVm = new();

    private readonly ContentControl quotaSubpage = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly Dictionary<string, GpuQuotaDraft> selectionQuotaDrafts = new(StringComparer.OrdinalIgnoreCase);
    private string? activeSelectionQuotaKey;
    private VmGpuAssignment? activeQuotaAssignment;
    private GpuQuotaDraft? activeQuotaSubpageDraft;
    private bool quotaExtensionSubscribed;
    private CancellationTokenSource? standaloneQuotaCts;
    private bool standaloneQuotaRunning;
    private Dictionary<string, GpuQuotaDraft>? activeDeploymentRequestedQuotas;
    private IReadOnlyList<HostGpuInfo>? activeDeploymentGpus;
    private GpuDeploymentMode activeDeploymentMode = GpuDeploymentMode.AddWithDrivers;

    private void InitializeQuotaExtensionHooks()
    {
        if (IsNpu) return;
        Loaded += OnQuotaViewLoaded;
        Unloaded += OnQuotaViewUnloaded;
    }

    private void OnQuotaViewLoaded(object sender, RoutedEventArgs e)
    {
        if (IsNpu || quotaExtensionSubscribed) return;
        quotaExtensionSubscribed = true;
        backend.Extensions.Changed += OnQuotaExtensionStateChanged;
        if (Application.Current is App { Appearance: { } appearance })
            appearance.Changed += OnQuotaAppearanceChanged;
    }

    private void OnQuotaViewUnloaded(object sender, RoutedEventArgs e) => DetachQuotaExtensionHooks();

    private void DetachQuotaExtensionHooks()
    {
        if (!quotaExtensionSubscribed) return;
        quotaExtensionSubscribed = false;
        backend.Extensions.Changed -= OnQuotaExtensionStateChanged;
        if (Application.Current is App { Appearance: { } appearance })
            appearance.Changed -= OnQuotaAppearanceChanged;
    }

    private void OnQuotaExtensionStateChanged() =>
        DispatcherQueue.TryEnqueue(RefreshForQuotaExtensionChange);

    private void OnQuotaAppearanceChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(RefreshForQuotaExtensionChange);

    private void RefreshForQuotaExtensionChange()
    {
        if (closing || IsStopped || working || standaloneQuotaRunning) return;
        if (quotaSubpage.Visibility == Visibility.Visible)
        {
            var slot = InspectGpuQuotaExtension();
            if (!slot.Visible || activeQuotaAssignment == null)
            {
                ShowOverview();
                return;
            }
            RenderQuotaSubpage(activeQuotaAssignment, preserveDraft: true);
            return;
        }
        if (overview.Visibility == Visibility.Visible)
        {
            RenderAssignedList();
            return;
        }
        if (selection.Visibility == Visibility.Visible && hostGpuCatalog.Count > 0)
        {
            RebuildHostGpuPickerRows();
        }
    }

    private GpuQuotaSlotState InspectGpuQuotaExtension()
    {
        if (IsNpu)
        {
            return new GpuQuotaSlotState(
                GpuQuotaSlotStatus.Hidden, false, false, null, "none", "absent", string.Empty,
                false, false, string.Empty, string.Empty);
        }

        if (backend.Extensions.Failed)
        {
            string err = L10n.Get("Extension_Error");
            return new GpuQuotaSlotState(
                GpuQuotaSlotStatus.Error, true, false, null, "unknown", "offline", err,
                false, false, err, err);
        }

        var snapshot = backend.Extensions.Current;
        if (snapshot == null)
        {
            string loadingMsg = L10n.Get("Extension_Loading");
            return new GpuQuotaSlotState(
                GpuQuotaSlotStatus.Loading, true, false, null, "unknown", "loading", loadingMsg,
                false, false, loadingMsg, loadingMsg);
        }

        var module = snapshot.Modules.FirstOrDefault(m =>
            string.Equals(m.SlotId, ExtensionFeatures.GpuQuotaSlot, StringComparison.OrdinalIgnoreCase));
        if (module == null)
        {
            string needInstall = L10n.Get("GpuQuota_NeedInstall");
            return new GpuQuotaSlotState(
                GpuQuotaSlotStatus.Absent, true, false, null, "none", "absent", needInstall,
                false, false, needInstall, needInstall);
        }

        bool showEntry = Application.Current is App { Appearance: { } appearance }
            && appearance.Settings.ShowsExtension(ExtensionFeatures.GpuQuotaSlot);

        if (module.Service is "invalid" or "conflict")
        {
            string invalidReason = L10n.Get("Extension_Invalid");
            return new GpuQuotaSlotState(
                showEntry ? GpuQuotaSlotStatus.Unavailable : GpuQuotaSlotStatus.Hidden,
                showEntry, false, module, module.Authorization, module.Service,
                showEntry ? invalidReason : string.Empty,
                false, false, invalidReason, invalidReason);
        }

        if (!showEntry)
        {
            return new GpuQuotaSlotState(
                GpuQuotaSlotStatus.Hidden, false, false, module, module.Authorization, module.Service, string.Empty,
                false, false, string.Empty, string.Empty);
        }

        bool serviceOk = string.Equals(module.Service, "ready", StringComparison.OrdinalIgnoreCase);
        bool authOk = module.Authorization is "granted" or "target" or "partial";
        bool HasCap(string cap) => module.Capabilities.Contains(cap, StringComparer.OrdinalIgnoreCase);
        bool IsRestricted(string cap) => module.Restricted.Contains(cap, StringComparer.OrdinalIgnoreCase);

        bool canMem = serviceOk && authOk && HasCap(ExtensionFeatures.MemoryQuota) && !IsRestricted(ExtensionFeatures.MemoryQuota);
        bool canComp = serviceOk && authOk && HasCap(ExtensionFeatures.ComputeQuota) && !IsRestricted(ExtensionFeatures.ComputeQuota);
        bool anyUsable = serviceOk && authOk && module.Capabilities.Any(c => !IsRestricted(c));

        string ResolveSlotReason(string? capability)
        {
            if (module.Service == "incompatible") return L10n.Get("GpuQuota_ExtensionIncompatible");
            if (module.Service == "denied") return L10n.Get("Extension_AccessDenied");
            if (module.Service is "invalid" or "conflict") return L10n.Get("Extension_Invalid");
            if (!serviceOk) return L10n.Get("GpuQuota_ExtensionDisconnected");
            if (module.Authorization == "denied") return L10n.Get("GpuQuota_ExtensionNotAuthorized");
            if (module.Authorization == "expired") return L10n.Get("Extension_Expired");
            if (module.Authorization == "unknown") return L10n.Get("GpuQuota_AuthUnconfirmedUnavailable");
            if (!string.IsNullOrEmpty(capability))
            {
                if (IsRestricted(capability)) return L10n.Get("GpuQuota_FeatureRestricted");
                if (!HasCap(capability)) return L10n.Get("GpuQuota_FeatureNotProvided");
            }
            return L10n.Get("GpuQuota_ExtensionUnavailable");
        }

        return new GpuQuotaSlotState(
            anyUsable ? GpuQuotaSlotStatus.Ready : GpuQuotaSlotStatus.Unavailable,
            true,
            anyUsable,
            module,
            module.Authorization,
            module.Service,
            anyUsable ? string.Empty : ResolveSlotReason(null),
            canMem,
            canComp,
            canMem ? string.Empty : ResolveSlotReason(ExtensionFeatures.MemoryQuota),
            canComp ? string.Empty : ResolveSlotReason(ExtensionFeatures.ComputeQuota));
    }

    private static string ResolveGpuQuotaAdapterKey(string? instanceId, string? partitionPath, string? fallbackName = null)
    {
        string raw = (string.IsNullOrWhiteSpace(instanceId)
            ? (string.IsNullOrWhiteSpace(partitionPath) ? fallbackName ?? string.Empty : partitionPath)
            : instanceId).Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        if (raw.StartsWith(@"\\?\", StringComparison.Ordinal)) raw = raw[4..];
        int brace = raw.IndexOf("#{", StringComparison.Ordinal);
        if (brace < 0) brace = raw.IndexOf('{');
        if (brace >= 0) raw = raw[..brace];
        return raw.Replace('#', '\\').Trim('\\');
    }

    private static string ResolveGpuQuotaAdapterKey(VmGpuAssignment gpu) =>
        ResolveGpuQuotaAdapterKey(gpu.HostDeviceInstanceId, gpu.PartitionableGpuPath, gpu.Name);

    private static string ResolveGpuQuotaAdapterKey(HostGpuInfo gpu) =>
        ResolveGpuQuotaAdapterKey(gpu.InstanceId, gpu.PartitionableGpuPath, gpu.Name);

    private static string InferGpuQuotaVendor(string? instanceId, string? manu, string? vendor, string? name)
    {
        string haystack = $"{instanceId} {manu} {vendor} {name}".ToUpperInvariant();
        if (haystack.Contains("VEN_10DE", StringComparison.Ordinal) || haystack.Contains("NVIDIA", StringComparison.Ordinal)
            || haystack.Contains("GEFORCE", StringComparison.Ordinal) || haystack.Contains("RTX", StringComparison.Ordinal)
            || haystack.Contains("GTX", StringComparison.Ordinal) || haystack.Contains("QUADRO", StringComparison.Ordinal)
            || haystack.Contains("TESLA", StringComparison.Ordinal))
            return "nvidia";
        if (haystack.Contains("VEN_1002", StringComparison.Ordinal) || haystack.Contains("AMD", StringComparison.Ordinal)
            || haystack.Contains("RADEON", StringComparison.Ordinal))
            return "amd";
        if (haystack.Contains("VEN_8086", StringComparison.Ordinal) || haystack.Contains("INTEL", StringComparison.Ordinal)
            || haystack.Contains("ARC", StringComparison.Ordinal) || haystack.Contains("IRIS", StringComparison.Ordinal)
            || haystack.Contains("UHD", StringComparison.Ordinal))
            return "intel";
        if (haystack.Contains("VEN_QCOM", StringComparison.Ordinal) || haystack.Contains("QUALCOMM", StringComparison.Ordinal)
            || haystack.Contains("ADRENO", StringComparison.Ordinal))
            return "qualcomm";
        return "unknown";
    }

    private static bool SupportsHardwareEncodeQuota(string? instanceId, string? manu, string? vendor, string? name) =>
        string.Equals(InferGpuQuotaVendor(instanceId, manu, vendor, name), "nvidia", StringComparison.OrdinalIgnoreCase);

    private GpuQuotaDraft GetSavedGpuQuota(string adapterKey)
    {
        if (string.IsNullOrEmpty(adapterKey)) return new GpuQuotaDraft();
        if (savedQuotasByVm.TryGetValue(VmId, out var map) && map.TryGetValue(adapterKey, out var existing))
            return existing.Clone();
        return new GpuQuotaDraft();
    }

    private void SetSavedGpuQuota(string adapterKey, GpuQuotaDraft next)
    {
        if (string.IsNullOrEmpty(adapterKey)) return;
        var map = savedQuotasByVm.GetOrAdd(VmId, _ => new ConcurrentDictionary<string, GpuQuotaDraft>(StringComparer.OrdinalIgnoreCase));
        map[adapterKey] = next.Clone();
    }

    private GpuQuotaDraft EnsureSelectionQuotaDraft(string adapterKey)
    {
        if (!selectionQuotaDrafts.TryGetValue(adapterKey, out var draft))
        {
            draft = new GpuQuotaDraft();
            selectionQuotaDrafts[adapterKey] = draft;
        }
        return draft;
    }

    private static GpuQuotaMemoryBounds ResolveGpuQuotaMemoryBounds(ulong? dedicatedBytes, ulong? sharedBytes)
    {
        int dedicatedMiB = dedicatedBytes is > 0 ? (int)Math.Clamp(Math.Round(dedicatedBytes.Value / (1024d * 1024)), 0, QuotaMemoryMaxMiB) : 0;
        int sharedMiB = sharedBytes is > 0 ? (int)Math.Clamp(Math.Round(sharedBytes.Value / (1024d * 1024)), 0, QuotaMemoryMaxMiB) : 0;
        bool isUma = dedicatedBytes is null or <= 512UL * 1024 * 1024;
        bool isDiscrete = !isUma && dedicatedMiB > 0;
        int totalMiB = isDiscrete ? dedicatedMiB : (sharedMiB > 0 ? sharedMiB : dedicatedMiB);
        int sliderMaxMiB = Math.Max(1024, totalMiB > 0 ? totalMiB : 16384);
        int[] finite = QuotaMemoryStops.Where(s => s < sliderMaxMiB).ToArray();
        if (finite.Length == 0) finite = [QuotaMemoryMinMiB];
        return new GpuQuotaMemoryBounds(isDiscrete, isUma, totalMiB, sliderMaxMiB, finite);
    }

    private static string FormatMiBAsGbShort(int mib)
    {
        double gb = mib / 1024d;
        if (gb <= 0) return "0 GB";
        return mib % 1024 == 0
            ? $"{(int)Math.Round(gb)} GB"
            : $"{gb.ToString("0.0", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.')} GB";
    }

    private static string FormatMemoryTooltipText(int? mib, GpuQuotaMemoryBounds bounds)
    {
        if (mib is null or <= 0) return L10n.Get("GpuQuota_Unlimited");
        int val = mib.Value;
        string gbText = FormatMiBAsGbShort(val);
        if (bounds.IsDiscrete && bounds.TotalMiB > 0)
        {
            int pct = Math.Clamp((int)Math.Round(val * 100d / bounds.TotalMiB), 1, 100);
            return val >= 1024
                ? L10n.Format("GpuQuota_MemoryTooltipDiscreteGb", val, gbText, pct)
                : L10n.Format("GpuQuota_MemoryTooltipDiscreteMb", val, pct);
        }
        return val >= 1024
            ? L10n.Format("GpuQuota_MemoryTooltipUmaGb", val, gbText)
            : $"{val} MiB";
    }

    private static GpuQuotaSummaryDisplay? FormatGpuQuotaCardSummary(GpuQuotaDraft saved)
    {
        if (saved.Status == "skipped" && saved.PreviousQuotaDetected)
            return new GpuQuotaSummaryDisplay(L10n.Get("GpuQuota_StatusPrevNotCarried"), true);
        if (saved.Status == "unconfirmed")
            return new GpuQuotaSummaryDisplay(L10n.Get("GpuQuota_StatusUnconfirmed"), true);
        if (saved.Status == "unknown")
            return new GpuQuotaSummaryDisplay(L10n.Get("GpuQuota_StatusUnknown"), true);
        if (saved.Status == "failed")
            return new GpuQuotaSummaryDisplay(L10n.Get("GpuQuota_StatusFailed"), true);
        if (!saved.HasActiveLimit)
            return null;

        var parts = new List<string>(4);
        if (saved.MemoryMiB.HasValue) parts.Add(L10n.Format("GpuQuota_SummaryVram", saved.MemoryMiB.Value));
        if (saved.PerformancePercent < 100) parts.Add(L10n.Format("GpuQuota_SummaryPerf", saved.PerformancePercent));
        if (saved.MaxEncodeSessions.HasValue) parts.Add(L10n.Format("GpuQuota_SummaryEncode", saved.MaxEncodeSessions.Value));
        if (saved.MaxDecodeSessions.HasValue) parts.Add(L10n.Format("GpuQuota_SummaryDecode", saved.MaxDecodeSessions.Value));
        return new GpuQuotaSummaryDisplay(string.Join(" / ", parts), false);
    }

    private static string FormatCompactPickerQuotaBadge(GpuQuotaDraft draft)
    {
        if (!draft.HasActiveLimit) return string.Empty;
        var parts = new List<string>(4);
        if (draft.MemoryMiB.HasValue) parts.Add($"{draft.MemoryMiB.Value} MiB");
        if (draft.PerformancePercent < 100) parts.Add($"{draft.PerformancePercent}%");
        if (draft.MaxEncodeSessions.HasValue) parts.Add(L10n.Format("GpuQuota_SummaryEncode", draft.MaxEncodeSessions.Value));
        if (draft.MaxDecodeSessions.HasValue) parts.Add(L10n.Format("GpuQuota_SummaryDecode", draft.MaxDecodeSessions.Value));
        return string.Join(" / ", parts);
    }

    private static int? StepSessionLimit(int? current, int direction)
    {
        if (direction > 0)
            return current is null ? 1 : Math.Min(QuotaSessionMaxLimit, Math.Max(1, current.Value) + 1);
        if (direction < 0)
            return current is null or <= 1 ? null : current.Value - 1;
        return current;
    }

    private UIElement? BuildAssignedGpuQuotaActionButton(
        VmGpuAssignment gpu,
        GpuQuotaSlotState slot,
        GpuQuotaDraft saved,
        GpuQuotaSummaryDisplay? summary,
        bool canMutate,
        string? lockReason)
    {
        if (IsNpu || !slot.Visible) return null;

        bool canOpen = canMutate && (slot.Usable || (slot.Status == GpuQuotaSlotStatus.Unavailable && saved.HasSavedOrWarning));
        string tip = canOpen
            ? L10n.Get("GpuQuota_Title")
            : (!canMutate && !string.IsNullOrWhiteSpace(lockReason)
                ? lockReason!
                : (!string.IsNullOrWhiteSpace(slot.Reason) ? slot.Reason : L10n.Get("GpuQuota_Unavailable")));

        var btn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE9E9",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            },
            Style = (Style)Application.Current.Resources["RoundIconButtonStyle"],
            IsEnabled = canOpen
        };
        if (canOpen) ToolTipService.SetToolTip(btn, tip);
        AutomationProperties.SetName(btn, tip);
        btn.Tapped += (_, e) => e.Handled = true;
        btn.Click += (_, _) => ShowQuotaSubpage(gpu);

        if (summary?.Caution == true)
        {
            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11)),
                Stroke = ThemeHelper.TryBrush("SolidBackgroundFillColorTertiaryBrush", Color.FromArgb(255, 42, 42, 42)),
                StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 1, 0),
                Opacity = canOpen ? 1.0 : 0.4,
                IsHitTestVisible = false
            };
            var host = new Grid
            {
                Width = 36,
                Height = 36,
                Background = new SolidColorBrush(Colors.Transparent),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!canOpen)
            {
                ToolTipService.SetToolTip(host, CoreMessageResolver.CleanDisplayText(tip));
                host.Tapped += (_, e) => e.Handled = true;
            }
            host.Children.Add(btn);
            host.Children.Add(dot);
            return host;
        }

        if (!canOpen)
        {
            var wrapped = WrapDisabledTooltip(btn, tip);
            wrapped.Tapped += (_, e) => e.Handled = true;
            return wrapped;
        }

        return btn;
    }

    private void ShowQuotaSubpage(VmGpuAssignment gpu)
    {
        if (IsNpu || working || closing || IsStopped) return;
        ClearOperationFeedback();
        activeQuotaAssignment = gpu;
        RenderQuotaSubpage(gpu, preserveDraft: false);
    }

    private void RenderQuotaSubpage(VmGpuAssignment gpu, bool preserveDraft)
    {
        var slot = InspectGpuQuotaExtension();
        if (!slot.Visible)
        {
            ShowOverview();
            return;
        }

        string adapterKey = ResolveGpuQuotaAdapterKey(gpu);
        var saved = GetSavedGpuQuota(adapterKey);
        if (!preserveDraft || activeQuotaSubpageDraft == null)
            activeQuotaSubpageDraft = saved.Clone();
        var draft = activeQuotaSubpageDraft;

        var backBtn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
        backBtn.Click += (_, _) =>
        {
            activeQuotaAssignment = null;
            activeQuotaSubpageDraft = null;
            ShowOverview();
        };

        var applyBtn = new Button
        {
            Content = L10n.Get("Common_Apply"),
            Height = 32,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };

        bool ComputeCanApply()
        {
            if (!slot.Usable || !CanMutateGpu || working || closing) return false;
            if (!draft.LimitsEqual(saved)) return true;
            return draft.HasActiveLimit && saved.Status != "applied";
        }

        void UpdateHeaderState()
        {
            applyBtn.IsEnabled = ComputeCanApply();
        }

        applyBtn.Click += async (_, _) =>
        {
            if (!ComputeCanApply()) return;
            string action = draft.HasActiveLimit ? "apply" : "remove";
            await RunGpuOperationAsync(() => RunStandaloneQuotaWorkflowAsync(gpu, draft.Clone(), action));
        };

        var headerActionItems = new List<FrameworkElement> { backBtn };
        if (saved.HasSavedOrWarning)
        {
            var removeBtn = new Button
            {
                Content = L10n.Get("GpuQuota_RemoveButton"),
                Height = 32,
                IsEnabled = CanMutateGpu && !working && !closing
            };
            removeBtn.Click += async (_, _) =>
            {
                await RunGpuOperationAsync(() => RunStandaloneQuotaWorkflowAsync(gpu, new GpuQuotaDraft(), "remove"));
            };
            headerActionItems.Add(removeBtn);
        }
        headerActionItems.Add(applyBtn);
        UpdateHeaderState();

        var rootStack = new StackPanel { Spacing = 12 };

        // Clean GPU header card: icon + title only (no VRAM/driver subtitle, no status pill)
        var headGrid = new Grid { ColumnSpacing = 12 };
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = BuildGpuIconBadge(gpu.Manu, gpu.Name, 38);
        headGrid.Children.Add(icon);
        var titleBlock = new TextBlock
        {
            Text = NormalizeDeviceTitle(gpu.Name, isNpu: false),
            FontSize = 15,
            FontWeight = FontWeights.Normal,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleBlock, 1);
        headGrid.Children.Add(titleBlock);
        rootStack.Children.Add(new Border
        {
            Background = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255)),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            MinHeight = 62,
            Child = headGrid
        });

        // Optional status / warning banners
        if (saved.Status == "skipped" && saved.PreviousQuotaDetected)
            rootStack.Children.Add(DeviceWorkbench.InlineBanner(this, L10n.Get("GpuQuota_WarnUpdatePrevNotCarried"), InfoBarSeverity.Warning));
        else if (saved.Status == "unconfirmed")
            rootStack.Children.Add(DeviceWorkbench.InlineBanner(this, L10n.Get("GpuQuota_WarnApplyUnconfirmed"), InfoBarSeverity.Warning));
        else if (saved.Status == "unknown")
        {
            string msg = string.IsNullOrWhiteSpace(saved.DiagnosticId)
                ? L10n.Get("GpuQuota_WarnUnknown")
                : L10n.Format("GpuQuota_WarnUnknownDiag", saved.DiagnosticId);
            rootStack.Children.Add(DeviceWorkbench.InlineBanner(this, msg, InfoBarSeverity.Warning));
        }

        if (!slot.Usable && !string.IsNullOrWhiteSpace(slot.Reason))
        {
            rootStack.Children.Add(DeviceWorkbench.InlineBanner(
                this,
                slot.Reason,
                slot.Status == GpuQuotaSlotStatus.Loading ? InfoBarSeverity.Informational : InfoBarSeverity.Warning));
        }

        // Flat 2x2 Option B quota editor grid
        var bounds = ResolveGpuQuotaMemoryBounds(gpu.MemoryBytes, gpu.SharedSystemMemoryBytes);
        bool encodeSupported = SupportsHardwareEncodeQuota(gpu.HostDeviceInstanceId, gpu.Manu, gpu.Vendor, gpu.Name);
        rootStack.Children.Add(BuildGpuQuotaEditorGrid(draft, bounds, slot, encodeSupported, UpdateHeaderState));

        quotaSubpage.Content = new ScrollViewer
        {
            Content = rootStack,
            Padding = new Thickness(0, 0, 16, 20),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        overview.Visibility = selection.Visibility = deployment.Visibility = Visibility.Collapsed;
        quotaSubpage.Visibility = Visibility.Visible;
        SetHeaderTrailingAction(DeviceWorkbench.Actions(headerActionItems.ToArray()));
    }

    private SettingsFieldPanel BuildGpuQuotaEditorGrid(
        GpuQuotaDraft draft,
        GpuQuotaMemoryBounds bounds,
        GpuQuotaSlotState slot,
        bool encodeSupported,
        Action onChanged)
    {
        var panel = new SettingsFieldPanel { Spacing = 16 };
        panel.Children.Add(BuildMemoryLimitCard(draft, bounds, slot, onChanged));
        panel.Children.Add(BuildPerformanceLimitCard(draft, slot, onChanged));
        panel.Children.Add(BuildSessionStepperCard(
            L10n.Get("GpuQuota_EncodeLimitTitle"),
            L10n.Get("GpuQuota_EncodeLimitHelp"),
            () => draft.MaxEncodeSessions,
            val => draft.MaxEncodeSessions = val,
            enabled: slot.Usable && encodeSupported,
            disabledReason: !slot.Usable ? slot.Reason : L10n.Get("GpuQuota_EncodeUnsupported"),
            hardUnsupported: slot.Usable && !encodeSupported,
            onChanged));
        panel.Children.Add(BuildSessionStepperCard(
            L10n.Get("GpuQuota_DecodeLimitTitle"),
            L10n.Get("GpuQuota_DecodeLimitHelp"),
            () => draft.MaxDecodeSessions,
            val => draft.MaxDecodeSessions = val,
            enabled: slot.Usable,
            disabledReason: slot.Reason,
            hardUnsupported: false,
            onChanged));
        return panel;
    }

    private Border BuildMemoryLimitCard(
        GpuQuotaDraft draft,
        GpuQuotaMemoryBounds bounds,
        GpuQuotaSlotState slot,
        Action onChanged)
    {
        int[] finiteStops = bounds.FiniteStops;
        int maxStopIndex = finiteStops.Length;
        int sliderMaxPos = maxStopIndex * QuotaMemoryScaleFactor;
        int lastFiniteMiB = finiteStops[^1];

        int MemoryToPos(int? mib)
        {
            if (mib is null or <= 0) return sliderMaxPos;
            int val = mib.Value;
            if (val <= finiteStops[0]) return 0;
            if (val <= lastFiniteMiB)
            {
                for (int i = 0; i < finiteStops.Length - 1; i++)
                {
                    if (val <= finiteStops[i + 1])
                    {
                        double frac = (double)(val - finiteStops[i]) / Math.Max(1, finiteStops[i + 1] - finiteStops[i]);
                        return (int)Math.Round((i + frac) * QuotaMemoryScaleFactor);
                    }
                }
                return (finiteStops.Length - 1) * QuotaMemoryScaleFactor;
            }
            int hi = Math.Max(lastFiniteMiB + 1, bounds.SliderMaxMiB);
            double tailFrac = Math.Clamp((double)(val - lastFiniteMiB) / Math.Max(1, hi - lastFiniteMiB), 0.1, 0.8);
            return (int)Math.Round(((finiteStops.Length - 1) + tailFrac) * QuotaMemoryScaleFactor);
        }

        int? PosToMemory(int pos)
        {
            if (pos >= sliderMaxPos) return null;
            int idx = Math.Clamp((pos + QuotaMemoryScaleFactor / 2) / QuotaMemoryScaleFactor, 0, maxStopIndex);
            return idx >= finiteStops.Length ? null : finiteStops[idx];
        }

        bool enabled = slot.CanUseMemory;
        string title = L10n.Get("GpuQuota_MemoryLimitTitle");
        string help = L10n.Get("GpuQuota_MemoryLimitHelp");

        var valueBox = new TextBox
        {
            FontSize = 16,
            Padding = new Thickness(4, 0, 4, 0),
            MinWidth = 36,
            MinHeight = 30,
            TextAlignment = TextAlignment.Right,
            PlaceholderText = L10n.Get("GpuQuota_Unlimited"),
            PlaceholderForeground = Brush("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = enabled
        };
        SettingFieldEditor.MakeBorderlessTransparent(valueBox);
        AutomationProperties.SetName(valueBox, title);

        var unitText = new TextBlock
        {
            Text = "MiB",
            FontSize = 14,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerValue = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = enabled ? 1.0 : 0.45
        };
        headerValue.Children.Add(valueBox);
        headerValue.Children.Add(unitText);

        var slider = new SettingsEnergySlider(EnergySliderKind.Custom)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = enabled,
            SnapValue = v => ((v + QuotaMemoryScaleFactor / 2) / QuotaMemoryScaleFactor) * QuotaMemoryScaleFactor,
            CustomHintFormatter = pos => FormatMemoryTooltipText(PosToMemory(pos), bounds)
        };
        slider.SetRange(0, sliderMaxPos);
        AutomationProperties.SetName(slider, title);

        bool syncing = false;
        void ApplyMemoryDisplay(bool hasValue)
        {
            valueBox.FontSize = hasValue ? 20 : 16;
            unitText.Visibility = hasValue ? Visibility.Visible : Visibility.Collapsed;
        }
        void SyncFromDraft()
        {
            syncing = true;
            try
            {
                bool hasVal = draft.MemoryMiB.HasValue;
                valueBox.Text = hasVal ? draft.MemoryMiB!.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
                ApplyMemoryDisplay(hasVal);
                slider.Value = MemoryToPos(draft.MemoryMiB);
            }
            finally { syncing = false; }
        }
        SyncFromDraft();

        slider.ValueChanged += pos =>
        {
            if (syncing) return;
            draft.MemoryMiB = PosToMemory(pos);
            syncing = true;
            try
            {
                bool hasVal = draft.MemoryMiB.HasValue;
                valueBox.Text = hasVal ? draft.MemoryMiB!.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
                ApplyMemoryDisplay(hasVal);
            }
            finally { syncing = false; }
            onChanged();
        };

        valueBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            string raw = valueBox.Text.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                draft.MemoryMiB = null;
                ApplyMemoryDisplay(false);
                syncing = true;
                try { slider.Value = sliderMaxPos; }
                finally { syncing = false; }
                onChanged();
                return;
            }
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)) return;
            if (parsed <= 0)
            {
                draft.MemoryMiB = null;
                ApplyMemoryDisplay(false);
                syncing = true;
                try { slider.Value = sliderMaxPos; }
                finally { syncing = false; }
                onChanged();
                return;
            }
            int clamped = Math.Clamp(parsed, QuotaMemoryMinMiB, QuotaMemoryMaxMiB);
            draft.MemoryMiB = clamped;
            ApplyMemoryDisplay(true);
            syncing = true;
            try { slider.Value = MemoryToPos(clamped); }
            finally { syncing = false; }
            onChanged();
        };

        valueBox.LostFocus += (_, _) => SyncFromDraft();

        return BuildQuotaSliderCardShell(title, help, enabled, slot.MemoryReason, headerValue, slider);
    }

    private Border BuildPerformanceLimitCard(
        GpuQuotaDraft draft,
        GpuQuotaSlotState slot,
        Action onChanged)
    {
        bool enabled = slot.CanUseCompute;
        string title = L10n.Get("GpuQuota_PerformanceLimitTitle");
        string help = L10n.Get("GpuQuota_PerformanceLimitHelp");

        var valueBox = new TextBox
        {
            FontSize = 16,
            Padding = new Thickness(4, 0, 4, 0),
            MinWidth = 36,
            MinHeight = 30,
            TextAlignment = TextAlignment.Right,
            PlaceholderText = L10n.Get("GpuQuota_Unlimited"),
            PlaceholderForeground = Brush("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = enabled
        };
        SettingFieldEditor.MakeBorderlessTransparent(valueBox);
        AutomationProperties.SetName(valueBox, title);

        var unitText = new TextBlock
        {
            Text = "%",
            FontSize = 14,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerValue = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = enabled ? 1.0 : 0.45
        };
        headerValue.Children.Add(valueBox);
        headerValue.Children.Add(unitText);

        var slider = new SettingsEnergySlider(EnergySliderKind.Custom)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = enabled,
            CustomHintFormatter = val => val >= 100 ? L10n.Get("GpuQuota_Unlimited") : $"{val}%"
        };
        slider.SetRange(1, 100);
        AutomationProperties.SetName(slider, title);

        bool syncing = false;
        void ApplyPerfDisplay(bool unlimited)
        {
            valueBox.FontSize = unlimited ? 16 : 20;
            unitText.Visibility = unlimited ? Visibility.Collapsed : Visibility.Visible;
        }
        void SyncFromDraft()
        {
            syncing = true;
            try
            {
                bool unlimited = draft.PerformancePercent >= 100;
                valueBox.Text = unlimited ? string.Empty : draft.PerformancePercent.ToString(CultureInfo.InvariantCulture);
                ApplyPerfDisplay(unlimited);
                slider.Value = Math.Clamp(draft.PerformancePercent, 1, 100);
            }
            finally { syncing = false; }
        }
        SyncFromDraft();

        slider.ValueChanged += val =>
        {
            if (syncing) return;
            draft.PerformancePercent = Math.Clamp(val, 1, 100);
            syncing = true;
            try
            {
                bool unlimited = draft.PerformancePercent >= 100;
                valueBox.Text = unlimited ? string.Empty : draft.PerformancePercent.ToString(CultureInfo.InvariantCulture);
                ApplyPerfDisplay(unlimited);
            }
            finally { syncing = false; }
            onChanged();
        };

        valueBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            string raw = valueBox.Text.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                draft.PerformancePercent = 100;
                ApplyPerfDisplay(true);
                syncing = true;
                try { slider.Value = 100; }
                finally { syncing = false; }
                onChanged();
                return;
            }
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)) return;
            if (parsed <= 0 || parsed >= 100)
            {
                draft.PerformancePercent = 100;
                ApplyPerfDisplay(true);
                syncing = true;
                try { slider.Value = 100; }
                finally { syncing = false; }
                onChanged();
                return;
            }
            draft.PerformancePercent = Math.Clamp(parsed, 1, 99);
            ApplyPerfDisplay(false);
            syncing = true;
            try { slider.Value = draft.PerformancePercent; }
            finally { syncing = false; }
            onChanged();
        };

        valueBox.LostFocus += (_, _) => SyncFromDraft();

        return BuildQuotaSliderCardShell(title, help, enabled, slot.ComputeReason, headerValue, slider);
    }

    private static Border BuildQuotaSliderCardShell(
        string title,
        string help,
        bool enabled,
        string? disabledReason,
        FrameworkElement headerValue,
        SettingsEnergySlider slider)
    {
        var label = SettingLabel(title, help, out var info);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Opacity = enabled ? 1.0 : 0.45;
        info.SetDescription(help, enabled ? null : disabledReason, isHardUnsupported: false);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(label);
        Grid.SetColumn(headerValue, 1);
        header.Children.Add(headerValue);

        var grid = new Grid { RowSpacing = 12 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        Grid.SetRow(slider, 1);
        grid.Children.Add(header);
        grid.Children.Add(slider);

        return new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            MinHeight = 116,
            Child = grid
        };
    }

    private static Border BuildSessionStepperCard(
        string title,
        string help,
        Func<int?> getter,
        Action<int?> setter,
        bool enabled,
        string? disabledReason,
        bool hardUnsupported,
        Action onChanged)
    {
        var label = SettingLabel(title, help, out var info);
        label.Opacity = enabled ? 1.0 : 0.45;
        info.Width = info.Height = info.MinWidth = info.MinHeight = 28;
        info.SetDescription(help, enabled ? null : disabledReason, hardUnsupported ? SettingDisabledTone.HardUnsupported : SettingDisabledTone.ActionRequired);

        var text = new TextBox
        {
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Padding = new Thickness(0),
            MinWidth = 46,
            Width = 46,
            MinHeight = 0,
            Height = double.NaN,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            PlaceholderText = L10n.Get("GpuQuota_Unlimited"),
            PlaceholderForeground = Brush("TextFillColorPrimaryBrush"),
            IsEnabled = enabled
        };
        SettingFieldEditor.MakeBorderlessTransparent(text, clearInteractive: true);
        AutomationProperties.SetName(text, title);

        text.Loaded += (_, _) =>
        {
            if (VisualTreeHelper.GetChildrenCount(text) == 0) return;
            var templateRoot = VisualTreeHelper.GetChild(text, 0);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(templateRoot); i++)
            {
                if (VisualTreeHelper.GetChild(templateRoot, i) is not FrameworkElement child) continue;
                if (child.Name is "ContentElement" or "PlaceholderTextContentPresenter")
                    child.VerticalAlignment = VerticalAlignment.Center;
                else if (child.Name == "DeleteButton")
                {
                    child.Width = child.MinWidth = child.MaxWidth = 0;
                    child.Height = child.MinHeight = child.MaxHeight = 0;
                    child.Opacity = 0;
                    child.IsHitTestVisible = false;
                }
            }
        };

        var textHost = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        textHost.PointerPressed += (_, _) =>
        {
            if (text.IsEnabled && text.FocusState == FocusState.Unfocused)
                text.Focus(FocusState.Pointer);
        };
        textHost.Children.Add(text);

        static Button MakeStepBtn(string tooltip, string glyph)
        {
            var transparent = new SolidColorBrush(Colors.Transparent);
            var btn = new Button
            {
                Width = 26,
                Height = 34,
                MinWidth = 26,
                MinHeight = 34,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = transparent,
                CornerRadius = new CornerRadius(5),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Content = new FontIcon { Glyph = glyph, FontSize = 11 }
            };
            btn.Resources["ButtonBackground"] = transparent;
            btn.Resources["ButtonBackgroundDisabled"] = transparent;
            btn.Resources["ButtonBorderBrush"] = transparent;
            btn.Resources["ButtonBorderBrushPointerOver"] = transparent;
            btn.Resources["ButtonBorderBrushPressed"] = transparent;
            btn.Resources["ButtonBorderBrushDisabled"] = transparent;
            ToolTipService.SetToolTip(btn, tooltip);
            return btn;
        }

        var decBtn = MakeStepBtn(L10n.Format("Step_Decrease", title), "\uE738");
        var incBtn = MakeStepBtn(L10n.Format("Step_Increase", title), "\uE710");

        bool syncing = false;
        void SyncVisual()
        {
            int? cur = getter();
            syncing = true;
            try
            {
                text.FontSize = cur.HasValue ? 15 : 13.5;
                text.FontWeight = cur.HasValue ? FontWeights.SemiBold : FontWeights.Normal;
                text.Text = cur.HasValue ? cur.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
            }
            finally { syncing = false; }
            decBtn.IsEnabled = enabled && cur.HasValue;
            incBtn.IsEnabled = enabled && (!cur.HasValue || cur.Value < QuotaSessionMaxLimit);
        }

        decBtn.Click += (_, _) =>
        {
            if (!enabled) return;
            setter(StepSessionLimit(getter(), -1));
            SyncVisual();
            onChanged();
        };
        incBtn.Click += (_, _) =>
        {
            if (!enabled) return;
            setter(StepSessionLimit(getter(), 1));
            SyncVisual();
            onChanged();
        };
        text.TextChanged += (_, _) =>
        {
            if (syncing || !enabled) return;
            string raw = text.Text.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                setter(null);
                text.FontSize = 13.5;
                text.FontWeight = FontWeights.Normal;
                decBtn.IsEnabled = false;
                incBtn.IsEnabled = true;
                onChanged();
                return;
            }
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)) return;
            if (parsed <= 0)
            {
                setter(null);
                text.FontSize = 13.5;
                text.FontWeight = FontWeights.Normal;
                decBtn.IsEnabled = false;
                incBtn.IsEnabled = true;
                onChanged();
                return;
            }
            int clamped = Math.Clamp(parsed, 1, QuotaSessionMaxLimit);
            setter(clamped);
            text.FontSize = 15;
            text.FontWeight = FontWeights.SemiBold;
            decBtn.IsEnabled = true;
            incBtn.IsEnabled = clamped < QuotaSessionMaxLimit;
            onChanged();
        };
        text.LostFocus += (_, _) => SyncVisual();

        SyncVisual();

        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        Grid.SetColumn(decBtn, 0);
        Grid.SetColumn(textHost, 1);
        Grid.SetColumn(incBtn, 2);
        inner.Children.Add(decBtn);
        inner.Children.Add(textHost);
        inner.Children.Add(incBtn);

        var stepperBox = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = enabled ? 1.0 : 0.45,
            Child = inner
        };
        void ApplyBoxTheme()
        {
            bool light = stepperBox.ActualTheme == ElementTheme.Light;
            stepperBox.Background = new SolidColorBrush(light
                ? Color.FromArgb(8, 0, 0, 0)
                : Color.FromArgb(61, 0, 0, 0));
            stepperBox.BorderBrush = new SolidColorBrush(light
                ? Color.FromArgb(20, 0, 0, 0)
                : Color.FromArgb(22, 255, 255, 255));
        }
        ApplyBoxTheme();
        stepperBox.ActualThemeChanged += (_, _) => ApplyBoxTheme();

        var row = new Grid { ColumnSpacing = 8, MinHeight = 40 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(label);
        Grid.SetColumn(stepperBox, 1);
        row.Children.Add(stepperBox);

        return new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 14, 16, 14),
            MinHeight = 68,
            Child = row
        };
    }

    private (FrameworkElement? ButtonControl, Border? DrawerHost, Action<bool> OnSelectionChanged) BuildPickerRowQuotaControls(
        HostGpuInfo gpu,
        GpuQuotaSlotState slot)
    {
        if (IsNpu || !slot.Visible) return (null, null, _ => { });
        string adapterKey = ResolveGpuQuotaAdapterKey(gpu);
        if (string.IsNullOrEmpty(adapterKey)) return (null, null, _ => { });

        if (!slot.Usable)
        {
            string note = slot.Status == GpuQuotaSlotStatus.Absent
                ? L10n.Get("GpuQuota_NeedInstall")
                : L10n.Format("GpuQuota_PickerFallbackNote", string.IsNullOrWhiteSpace(slot.Reason) ? L10n.Get("GpuQuota_ExtensionUnavailable") : slot.Reason);
            var disabledBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE9E9", FontFamily = AppFonts.SegoeFluent, FontSize = 14 },
                Height = 30,
                MinHeight = 30,
                Padding = new Thickness(8, 0, 8, 0),
                IsEnabled = false
            };
            AutomationProperties.SetName(disabledBtn, note);
            var wrapped = WrapDisabledTooltip(disabledBtn, note);
            return (wrapped, null, _ => { });
        }

        var draft = EnsureSelectionQuotaDraft(adapterKey);
        var valText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var chevIcon = new FontIcon
        {
            Glyph = "\uE70D",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 10,
            Foreground = Brush("TextFillColorSecondaryBrush")
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new FontIcon { Glyph = "\uE9E9", FontFamily = AppFonts.SegoeFluent, FontSize = 14 });
        content.Children.Add(valText);
        content.Children.Add(chevIcon);

        var toggleBtn = new Button
        {
            Content = content,
            Height = 30,
            MinHeight = 30,
            Padding = new Thickness(9, 0, 9, 0),
            CornerRadius = new CornerRadius(5)
        };

        var drawerHost = new Border
        {
            Padding = new Thickness(0, 4, 0, 4),
            Visibility = Visibility.Collapsed
        };

        void SyncBadge()
        {
            string badge = FormatCompactPickerQuotaBadge(draft);
            valText.Text = badge;
            valText.Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible;
            string tip = string.IsNullOrEmpty(badge)
                ? L10n.Get("GpuQuota_Title")
                : $"{L10n.Get("GpuQuota_Title")} ({badge})";
            ToolTipService.SetToolTip(toggleBtn, tip);
            AutomationProperties.SetName(toggleBtn, tip);
        }

        void SyncExpanded(bool selected)
        {
            bool expanded = selected && string.Equals(activeSelectionQuotaKey, adapterKey, StringComparison.OrdinalIgnoreCase);
            chevIcon.Glyph = expanded ? "\uE70E" : "\uE70D";
            if (expanded)
            {
                if (drawerHost.Child == null)
                {
                    var bounds = ResolveGpuQuotaMemoryBounds(gpu.MemoryBytes, gpu.SharedSystemMemoryBytes);
                    bool encodeSupported = SupportsHardwareEncodeQuota(gpu.InstanceId, gpu.Manu, gpu.Vendor, gpu.Name);
                    drawerHost.Child = BuildGpuQuotaEditorGrid(draft, bounds, slot, encodeSupported, SyncBadge);
                }
                drawerHost.Visibility = Visibility.Visible;
            }
            else
            {
                drawerHost.Visibility = Visibility.Collapsed;
            }
            SyncBadge();
        }

        toggleBtn.Click += (_, _) =>
        {
            bool nowOpen = !string.Equals(activeSelectionQuotaKey, adapterKey, StringComparison.OrdinalIgnoreCase);
            if (nowOpen && !string.IsNullOrWhiteSpace(gpu.InstanceId))
            {
                selectedHostGpuIds.Add(gpu.InstanceId);
                UpdateBeginSelectionState();
            }
            activeSelectionQuotaKey = nowOpen ? adapterKey : null;
            RebuildHostGpuPickerRows();
        };

        return (toggleBtn, drawerHost, SyncExpanded);
    }

    private (IReadOnlyList<GpuQuotaItem>? Items, Dictionary<string, GpuQuotaDraft>? Drafts) CollectSelectedGpuQuotas(
        IReadOnlyList<HostGpuInfo> chosenGpus,
        GpuDeploymentMode mode)
    {
        if (IsNpu || mode != GpuDeploymentMode.AddWithDrivers) return (null, null);
        var slot = InspectGpuQuotaExtension();
        if (!slot.Visible || !slot.Usable) return (null, null);

        var items = new List<GpuQuotaItem>();
        var drafts = new Dictionary<string, GpuQuotaDraft>(StringComparer.OrdinalIgnoreCase);
        foreach (var gpu in chosenGpus)
        {
            string key = ResolveGpuQuotaAdapterKey(gpu);
            if (string.IsNullOrEmpty(key) || !selectionQuotaDrafts.TryGetValue(key, out var draft) || !draft.HasActiveLimit)
                continue;
            drafts[key] = draft.Clone();
            items.Add(BuildGpuQuotaItem(
                string.IsNullOrWhiteSpace(gpu.InstanceId) ? gpu.PartitionableGpuPath : gpu.InstanceId,
                InferGpuQuotaVendor(gpu.InstanceId, gpu.Manu, gpu.Vendor, gpu.Name),
                draft));
        }

        return items.Count > 0 ? (items, drafts) : (null, null);
    }

    private static GpuQuotaItem BuildGpuQuotaItem(string deviceRef, string vendor, GpuQuotaDraft draft) => new(
        deviceRef,
        vendor,
        ComputePercent: draft.PerformancePercent < 100 ? draft.PerformancePercent : null,
        MemoryMiB: draft.MemoryMiB,
        SharedMemoryMiB: null,
        MaxNvencSessions: draft.MaxEncodeSessions,
        UtilDisplayMode: null,
        MaxEncodeSessions: draft.MaxEncodeSessions,
        MaxDecodeSessions: draft.MaxDecodeSessions);

    private string FormatQuotaOutcomeWarning(GpuQuotaExecutionResult result, GpuDeploymentMode mode, string action)
    {
        bool isStandaloneApply = mode == GpuDeploymentMode.AddWithDrivers && string.Equals(action, "standalone-apply", StringComparison.Ordinal);
        bool isUpdate = mode == GpuDeploymentMode.UpdateDrivers;
        string diag = result.DiagnosticId ?? string.Empty;

        return result.Outcome switch
        {
            GpuQuotaOutcome.Unconfirmed => isStandaloneApply
                ? L10n.Get("GpuQuota_WarnApplyUnconfirmed")
                : (isUpdate && result.PreviousQuotaDetected
                    ? L10n.Get("GpuQuota_WarnUpdateUnconfirmed")
                    : L10n.Get("GpuQuota_WarnDeployUnconfirmed")),
            GpuQuotaOutcome.Skipped => isUpdate && result.PreviousQuotaDetected
                ? L10n.Get("GpuQuota_WarnUpdatePrevNotCarried")
                : (isStandaloneApply ? L10n.Get("GpuQuota_WarnApplyDenied") : L10n.Get("GpuQuota_WarnDeployDenied")),
            GpuQuotaOutcome.Unknown => string.IsNullOrWhiteSpace(diag)
                ? L10n.Get("GpuQuota_WarnUnknown")
                : L10n.Format("GpuQuota_WarnUnknownDiag", diag),
            GpuQuotaOutcome.None => L10n.Get("GpuQuota_NeedInstall"),
            GpuQuotaOutcome.Blocked => string.IsNullOrWhiteSpace(diag)
                ? (string.IsNullOrWhiteSpace(result.Message) ? L10n.Get("GpuQuota_WarnBlocked") : CoreMessageResolver.CleanDisplayText(result.Message))
                : L10n.Format("GpuQuota_WarnBlockedDiag", diag),
            _ => !string.IsNullOrWhiteSpace(result.Message)
                ? CoreMessageResolver.CleanDisplayText(result.Message)
                : (string.IsNullOrWhiteSpace(diag)
                    ? (action == "remove" ? L10n.Get("GpuQuota_RemoveFailed") : L10n.Get("GpuQuota_WarnApplyFailed"))
                    : L10n.Format("GpuQuota_WarnApplyFailedDiag", diag))
        };
    }

    private void ApplyCooperativeQuotaResultAfterDeployment(IGpuDeploymentSession session)
    {
        if (IsNpu) return;
        var qResult = session.LastGpuQuotaResult;
        if (qResult == null || qResult.Outcome == GpuQuotaOutcome.None) return;

        var targetKeys = new List<string>();
        if (activeDeploymentRequestedQuotas is { Count: > 0 })
            targetKeys.AddRange(activeDeploymentRequestedQuotas.Keys);
        else if (activeDeploymentGpus is { Count: > 0 })
            targetKeys.AddRange(activeDeploymentGpus.Select(ResolveGpuQuotaAdapterKey).Where(k => !string.IsNullOrEmpty(k)));

        bool appliedOk = qResult.Outcome == GpuQuotaOutcome.Completed
            && string.Equals(qResult.Authorization, "granted", StringComparison.OrdinalIgnoreCase);

        if (appliedOk)
        {
            if (activeDeploymentRequestedQuotas != null)
            {
                foreach (var (key, draft) in activeDeploymentRequestedQuotas)
                {
                    var next = draft.Clone();
                    next.Status = next.HasActiveLimit ? "applied" : "none";
                    next.PreviousQuotaDetected = false;
                    next.DiagnosticId = string.Empty;
                    SetSavedGpuQuota(key, next);
                }
            }
            return;
        }

        string statusText = qResult.Outcome switch
        {
            GpuQuotaOutcome.Skipped => "skipped",
            GpuQuotaOutcome.Unconfirmed => "unconfirmed",
            GpuQuotaOutcome.Unknown => "unknown",
            _ => "failed"
        };

        foreach (string key in targetKeys)
        {
            var existing = GetSavedGpuQuota(key);
            existing.Status = statusText;
            existing.PreviousQuotaDetected |= qResult.PreviousQuotaDetected;
            existing.DiagnosticId = qResult.DiagnosticId ?? string.Empty;
            SetSavedGpuQuota(key, existing);
        }

        bool shouldWarn = qResult.Outcome is GpuQuotaOutcome.Unconfirmed or GpuQuotaOutcome.Blocked or GpuQuotaOutcome.Failed or GpuQuotaOutcome.Unknown
            || (qResult.Outcome == GpuQuotaOutcome.Skipped && (qResult.PreviousQuotaDetected || activeDeploymentRequestedQuotas is { Count: > 0 }));
        if (shouldWarn)
        {
            string warnMsg = FormatQuotaOutcomeWarning(qResult, activeDeploymentMode, "apply");
            Notice(warnMsg, InfoBarSeverity.Warning);
        }
    }

    private async Task RunStandaloneQuotaWorkflowAsync(VmGpuAssignment gpu, GpuQuotaDraft requestedDraft, string action)
    {
        EnsureCanMutateGpu();
        standaloneQuotaCts?.Cancel();
        standaloneQuotaCts?.Dispose();
        standaloneQuotaCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var ct = standaloneQuotaCts.Token;
        standaloneQuotaRunning = true;

        string adapterKey = ResolveGpuQuotaAdapterKey(gpu);
        string stepPowerTitle = ExHyperV.Properties.Resources.Task_Gpu_Power;
        string stepPartTitle = ExHyperV.Properties.Resources.Task_Gpu_DetectPartition;
        string stepQuotaTitle = action == "remove" ? L10n.Get("GpuQuota_RemoveStep") : L10n.Get("GpuQuota_ApplyStep");

        var stepStatuses = new[]
        {
            GpuDeploymentStepStatus.Running,
            GpuDeploymentStepStatus.Pending,
            GpuDeploymentStepStatus.Pending
        };
        string? quotaRightBadge = null;
        bool quotaStepCaution = false;
        bool quotaStepSkipped = false;
        UIElement? inlineBanner = null;
        UIElement? inlineDecision = null;
        FrameworkElement? headerActions = null;

        void RenderStandaloneSteps()
        {
            stepsPanel.Children.Clear();
            fallbackDecisionPanel.Children.Clear();
            fallbackDecisionHost.Visibility = Visibility.Collapsed;

            if (inlineBanner != null)
                stepsPanel.Children.Add(inlineBanner);

            string[] labels = [stepPowerTitle, stepPartTitle, stepQuotaTitle];
            var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
            var activeBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
            var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));

            for (int i = 0; i < 3; i++)
            {
                bool isQuotaStep = i == 2;
                bool isSkipped = isQuotaStep && quotaStepSkipped;
                bool isCaution = isQuotaStep && quotaStepCaution;
                bool isActive = stepStatuses[i] == GpuDeploymentStepStatus.Running;
                bool isDone = !isSkipped && !isCaution && stepStatuses[i] == GpuDeploymentStepStatus.Success;
                bool isFailed = stepStatuses[i] == GpuDeploymentStepStatus.Failed;
                bool isPending = !isActive && !isDone && !isSkipped && !isCaution && !isFailed;

                var mainRow = new Grid { ColumnSpacing = 14, Margin = new Thickness(16, 12, 16, 12) };
                mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                FrameworkElement statusIcon = isCaution
                    ? FloatingNoticeBanner.CreateNoticeBadge(ActualTheme, InfoBarSeverity.Warning)
                    : DeviceWorkbench.BuildStepIcon(isSkipped, isDone, isFailed, isActive, ActualTheme);
                var iconHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(statusIcon);
                mainRow.Children.Add(iconHost);

                var titleText = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(titleText, 1);
                mainRow.Children.Add(titleText);

                if (isQuotaStep && !string.IsNullOrWhiteSpace(quotaRightBadge))
                {
                    var badge = new TextBlock
                    {
                        Text = quotaRightBadge,
                        FontSize = 12.5,
                        Foreground = isCaution
                            ? ThemeHelper.ThemeBrush(this, "SystemFillColorCautionBrush")
                            : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(badge, 2);
                    mainRow.Children.Add(badge);
                }

                stepsPanel.Children.Add(new Border
                {
                    Background = isActive ? activeBg : defaultBg,
                    BorderBrush = isActive ? AccentBorderBrush(0.35) : defaultStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Opacity = isPending ? 0.62 : 1.0,
                    Child = mainRow
                });

                if (i == 1 && inlineDecision != null)
                    stepsPanel.Children.Add(inlineDecision);
            }

            SetHeaderTrailingAction(headerActions);
        }

        Button CreateBackButton()
        {
            var btn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
            btn.Click += (_, _) =>
            {
                standaloneQuotaCts?.Cancel();
                standaloneQuotaRunning = false;
                activeQuotaAssignment = null;
                activeQuotaSubpageDraft = null;
                ShowOverview();
            };
            return btn;
        }

        overview.Visibility = selection.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
        deployment.Visibility = Visibility.Visible;
        renderedStructureSignature = null;
        workflow = null;
        snapshot = null;
        headerActions = CreateBackButton();
        RenderStandaloneSteps();

        try
        {
            // Step 1: Check VM power state (and confirm TurnOff if running)
            var stateResp = await backend.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(ct);
            if (!stateResp.HasData)
            {
                stepStatuses[0] = GpuDeploymentStepStatus.Failed;
                headerActions = CreateBackButton();
                RenderStandaloneSteps();
                Notice(CoreMessageResolver.PresentError(stateResp), InfoBarSeverity.Error);
                return;
            }

            if (!stateResp.Data!.IsPoweredOff)
            {
                var powerDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var reg = ct.Register(() => powerDecision.TrySetCanceled(ct));
                var backBtn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
                backBtn.Click += (_, _) => powerDecision.TrySetResult(false);
                var offBtn = new Button
                {
                    Content = L10n.Get("Gpu_ForceOffContinue"),
                    Height = 32,
                    Style = (Style)Application.Current.Resources["AccentButtonStyle"]
                };
                offBtn.Click += (_, _) => powerDecision.TrySetResult(true);
                headerActions = DeviceWorkbench.Actions(backBtn, offBtn);
                RenderStandaloneSteps();

                bool accepted = await powerDecision.Task;
                if (!accepted || ct.IsCancellationRequested)
                {
                    ShowOverview();
                    return;
                }

                headerActions = CreateBackButton();
                RenderStandaloneSteps();
                var offResult = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(VmId, VmPowerAction.TurnOff), ct);
                if (!offResult.Success)
                {
                    stepStatuses[0] = GpuDeploymentStepStatus.Failed;
                    RenderStandaloneSteps();
                    Notice(CoreMessageResolver.PresentError(offResult), InfoBarSeverity.Error);
                    return;
                }
                for (int i = 0; i < 30; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var poll = await backend.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(ct);
                    if (poll.HasData && poll.Data!.IsPoweredOff) break;
                    await Task.Delay(350, ct);
                }
            }

            stepStatuses[0] = GpuDeploymentStepStatus.Success;
            stepStatuses[1] = GpuDeploymentStepStatus.Running;
            headerActions = CreateBackButton();
            RenderStandaloneSteps();

            // Step 2: Scan VM partitions & select unencrypted Windows partition
            var scan = await Task.Run(() => backend.Extensions.ScanVmPartitionsForGpuQuotaAsync(VmId, ct), ct);
            if (!scan.Success)
            {
                stepStatuses[1] = GpuDeploymentStepStatus.Failed;
                RenderStandaloneSteps();
                string rawErr = string.Join(Environment.NewLine, scan.Errors.Concat(scan.CleanupErrors));
                var presented = CoreMessageResolver.PresentRaw(rawErr);
                Notice(scan.OutcomeUnknown ? L10n.Get("Gpu_OutcomeUnknown") : presented.Summary, InfoBarSeverity.Error, presented.Detail);
                return;
            }

            var windowsPartitions = scan.Partitions
                .Where(p => p.OsType == OperatingSystemType.Windows && !p.IsBitLocker)
                .ToArray();
            string? selectedPartitionSelector = null;

            if (windowsPartitions.Length == 1)
            {
                selectedPartitionSelector = windowsPartitions[0].PartitionGuid != Guid.Empty
                    ? windowsPartitions[0].PartitionGuid.ToString("D")
                    : windowsPartitions[0].PartitionNumber.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                var partDecision = new TaskCompletionSource<DiskPartitionInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var reg = ct.Register(() => partDecision.TrySetCanceled(ct));
                var (partBody, partActions) = BuildStandaloneQuotaPartitionPicker(scan.Partitions, partDecision);
                inlineDecision = partBody;
                headerActions = partActions;
                RenderStandaloneSteps();

                var chosen = await partDecision.Task;
                inlineDecision = null;
                if (chosen == null || ct.IsCancellationRequested)
                {
                    ShowOverview();
                    return;
                }
                selectedPartitionSelector = chosen.PartitionGuid != Guid.Empty
                    ? chosen.PartitionGuid.ToString("D")
                    : chosen.PartitionNumber.ToString(CultureInfo.InvariantCulture);
            }

            stepStatuses[1] = GpuDeploymentStepStatus.Success;
            stepStatuses[2] = GpuDeploymentStepStatus.Running;
            headerActions = CreateBackButton();
            RenderStandaloneSteps();

            // Step 3: Execute standalone apply or remove via Core extension coordinator
            BackendResult<GpuQuotaExecutionResult> resp;
            if (action == "remove")
            {
                resp = await Task.Run(() => backend.Extensions.RemoveGpuQuotaAsync(VmId, selectedPartitionSelector, ct), ct);
            }
            else
            {
                string deviceRef = string.IsNullOrWhiteSpace(gpu.HostDeviceInstanceId)
                    ? (gpu.PartitionableGpuPath ?? adapterKey)
                    : gpu.HostDeviceInstanceId;
                string vendor = InferGpuQuotaVendor(gpu.HostDeviceInstanceId, gpu.Manu, gpu.Vendor, gpu.Name);
                GpuQuotaItem[] quotaItems = [BuildGpuQuotaItem(deviceRef, vendor, requestedDraft)];
                resp = await Task.Run(() => backend.Extensions.ApplyGpuQuotaAsync(VmId, selectedPartitionSelector, quotaItems, ct), ct);
            }

            if (!resp.Success || resp.Data == null)
            {
                stepStatuses[2] = GpuDeploymentStepStatus.Failed;
                RenderStandaloneSteps();
                var presented = CoreMessageResolver.PresentError(resp);
                string summary = resp.ErrorKind == BackendErrorKind.OutcomeUnknown
                    ? L10n.Get("Gpu_OutcomeUnknown")
                    : resp.ErrorKind == BackendErrorKind.CleanupRequired
                        ? L10n.Get("Gpu_CleanupRequired")
                        : presented.Summary;
                Notice(summary, InfoBarSeverity.Error, presented.Detail);
                return;
            }

            var qResult = resp.Data;
            bool appliedOk = qResult.Outcome == GpuQuotaOutcome.Completed
                && (action == "remove" || string.Equals(qResult.Authorization, "granted", StringComparison.OrdinalIgnoreCase));

            if (appliedOk)
            {
                if (action == "remove")
                {
                    SetSavedGpuQuota(adapterKey, new GpuQuotaDraft());
                }
                else
                {
                    var savedNext = requestedDraft.Clone();
                    savedNext.Status = savedNext.HasActiveLimit ? "applied" : "none";
                    savedNext.PreviousQuotaDetected = false;
                    savedNext.DiagnosticId = string.Empty;
                    SetSavedGpuQuota(adapterKey, savedNext);
                }

                InvalidateAssignments();
                try { await RefreshAssignmentsAsync(); }
                catch (Exception ex) { Notice(L10n.Format("Gpu_RefreshFailed", CoreMessageResolver.ResolveException(ex)), InfoBarSeverity.Warning); }
                NotifyChanged();
                activeQuotaAssignment = null;
                activeQuotaSubpageDraft = null;
                ShowOverview();
                Notice(L10n.Get(action == "remove" ? "GpuQuota_RemovedToast" : "GpuQuota_AppliedToast"), InfoBarSeverity.Success);
                return;
            }

            // Non-completed outcome (Skipped / Unconfirmed / Unknown / Blocked / Failed / None)
            var existingSaved = GetSavedGpuQuota(adapterKey);
            existingSaved.Status = qResult.Outcome switch
            {
                GpuQuotaOutcome.Skipped => "skipped",
                GpuQuotaOutcome.Unconfirmed => "unconfirmed",
                GpuQuotaOutcome.Unknown => "unknown",
                _ => "failed"
            };
            existingSaved.PreviousQuotaDetected |= qResult.PreviousQuotaDetected;
            existingSaved.DiagnosticId = qResult.DiagnosticId ?? string.Empty;
            SetSavedGpuQuota(adapterKey, existingSaved);

            string warningText = FormatQuotaOutcomeWarning(
                qResult,
                GpuDeploymentMode.AddWithDrivers,
                action == "remove" ? "remove" : "standalone-apply");
            var bannerSeverity = qResult.Outcome is GpuQuotaOutcome.Failed or GpuQuotaOutcome.Blocked
                ? InfoBarSeverity.Error
                : InfoBarSeverity.Warning;
            inlineBanner = DeviceWorkbench.InlineBanner(this, warningText, bannerSeverity);

            if (qResult.Outcome is GpuQuotaOutcome.Skipped or GpuQuotaOutcome.None)
            {
                quotaStepSkipped = true;
                quotaRightBadge = L10n.Get("Gpu_Skipped");
                stepStatuses[2] = GpuDeploymentStepStatus.Success;
            }
            else if (qResult.Outcome is GpuQuotaOutcome.Unconfirmed or GpuQuotaOutcome.Unknown)
            {
                quotaStepCaution = true;
                quotaRightBadge = qResult.Outcome == GpuQuotaOutcome.Unknown
                    ? L10n.Get("GpuQuota_NeedsVerification")
                    : L10n.Get("Extension_UnknownGrant");
                stepStatuses[2] = GpuDeploymentStepStatus.Success;
            }
            else
            {
                stepStatuses[2] = GpuDeploymentStepStatus.Failed;
            }

            headerActions = CreateBackButton();
            RenderStandaloneSteps();
            NotifyChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!closing && !IsStopped) ShowOverview();
        }
        finally
        {
            standaloneQuotaRunning = false;
        }
    }

    private (UIElement Body, FrameworkElement HeaderActions) BuildStandaloneQuotaPartitionPicker(
        IReadOnlyList<DiskPartitionInfo> partitions,
        TaskCompletionSource<DiskPartitionInfo?> decisionSource)
    {
        static bool IsEligible(DiskPartitionInfo? p) =>
            p != null && !p.IsBitLocker && p.OsType == OperatingSystemType.Windows;

        DiskPartitionInfo? selected = partitions.FirstOrDefault(IsEligible) ?? partitions.FirstOrDefault();

        var backBtn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
        backBtn.Click += (_, _) => decisionSource.TrySetResult(null);

        var nextBtn = new Button
        {
            Content = L10n.Get("Common_Continue"),
            Height = 32,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            IsEnabled = IsEligible(selected)
        };
        nextBtn.Click += (_, _) =>
        {
            if (IsEligible(selected)) decisionSource.TrySetResult(selected);
        };

        var list = new StackPanel { Spacing = 8 };
        if (partitions.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = L10n.Get("GpuQuota_WindowsOnlyEmpty"),
                FontSize = 12.5,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            var rowSyncs = new List<(DiskPartitionInfo Part, Action<bool> SetSelected)>();
            var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
            var selectedBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
            var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));
            var selectedStroke = AccentBorderBrush(0.35);

            foreach (var part in partitions)
            {
                var radioOuter = new Ellipse { Width = 16, Height = 16, Stroke = Brush("TextFillColorTertiaryBrush"), StrokeThickness = 1.5 };
                var radioInner = new Ellipse { Width = 8, Height = 8, Fill = Brush("VmAccentBrush"), Visibility = Visibility.Collapsed };
                var radioHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                radioHost.Children.Add(radioOuter);
                radioHost.Children.Add(radioInner);

                var partIcon = new FontIcon
                {
                    Glyph = part.IsBitLocker ? "\uE72E" : "\uEDA2",
                    FontFamily = AppFonts.SegoeFluent,
                    FontSize = 18,
                    Foreground = Brush("TextFillColorPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                };

                string partTitle = part.IsBitLocker
                    ? L10n.Get("Gpu_BitLockerPartition")
                    : (!string.IsNullOrWhiteSpace(part.TypeDescription) ? part.TypeDescription : part.OsType.ToString());
                string diskLabel = !string.IsNullOrWhiteSpace(part.DiskDisplayName)
                    ? part.DiskDisplayName
                    : (!string.IsNullOrWhiteSpace(part.DiskPath) ? System.IO.Path.GetFileName(part.DiskPath) : "--");
                string subtitle = L10n.Format("Gpu_PartitionSubtitleFormat", diskLabel, part.PartitionNumber);

                var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = partTitle,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brush("TextFillColorPrimaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12,
                    Foreground = Brush("TextFillColorSecondaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                bool unsupported = !part.IsBitLocker && part.OsType != OperatingSystemType.Windows;
                if (part.IsBitLocker || unsupported)
                {
                    string badgeText = part.IsBitLocker ? L10n.Get("Gpu_BitLockerBadge") : L10n.Get("GpuQuota_WindowsOnlyBadge");
                    string helpText = part.IsBitLocker ? L10n.Get("Gpu_BitLockerHelp") : L10n.Get("GpuQuota_WindowsOnlyHelp");
                    rightStack.Children.Add(new Border
                    {
                        Background = ThemeHelper.TryBrush("VmBadgeBrush", Color.FromArgb(14, 255, 255, 255)),
                        BorderBrush = Brush("VmKvWellBorderBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2),
                        Child = new TextBlock { Text = badgeText, FontSize = 11, Foreground = Brush("TextFillColorSecondaryBrush") }
                    });
                    var infoBtn = new SettingInfoButton(badgeText, helpText) { Width = 24, Height = 24, MinWidth = 24, MinHeight = 24 };
                    rightStack.Children.Add(infoBtn);
                }
                rightStack.Children.Add(new TextBlock
                {
                    Text = ByteSizeFormatter.FormatBytes(part.SizeInBytes, binary: true, maxDecimals: 1),
                    FontSize = 12,
                    Foreground = Brush("TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var rowGrid = new Grid { ColumnSpacing = 12 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(radioHost, 0);
                Grid.SetColumn(partIcon, 1);
                Grid.SetColumn(textStack, 2);
                Grid.SetColumn(rightStack, 3);
                rowGrid.Children.Add(radioHost);
                rowGrid.Children.Add(partIcon);
                rowGrid.Children.Add(textStack);
                rowGrid.Children.Add(rightStack);

                var rowCard = new Border
                {
                    Background = defaultBg,
                    BorderBrush = defaultStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(14, 10, 14, 10),
                    Child = rowGrid
                };

                void SetRowSelected(bool isSel)
                {
                    rowCard.Background = isSel ? selectedBg : defaultBg;
                    rowCard.BorderBrush = isSel ? selectedStroke : defaultStroke;
                    radioOuter.Stroke = isSel ? Brush("VmAccentBrush") : Brush("TextFillColorTertiaryBrush");
                    radioInner.Visibility = isSel ? Visibility.Visible : Visibility.Collapsed;
                }

                rowSyncs.Add((part, SetRowSelected));
                SetRowSelected(ReferenceEquals(part, selected));

                var captured = part;
                rowCard.PointerPressed += (_, _) =>
                {
                    selected = captured;
                    foreach (var (p, sync) in rowSyncs) sync(ReferenceEquals(p, selected));
                    nextBtn.IsEnabled = IsEligible(selected);
                };
                list.Children.Add(rowCard);
            }
        }

        var container = new Border
        {
            Background = ThemeHelper.TryBrush("LayerOnMicaBaseAltFillColorDefaultBrush", Color.FromArgb(10, 255, 255, 255)),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = list
        };

        return (container, DeviceWorkbench.Actions(backBtn, nextBtn));
    }
}
