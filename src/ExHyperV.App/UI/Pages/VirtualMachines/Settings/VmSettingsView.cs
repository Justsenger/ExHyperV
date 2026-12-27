using ExHyperV.App.Backend;

using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

/// <summary>设置页的加载、错误显示及离开时等待；标题与返回由仪表盘宿主提供。</summary>
public abstract partial class VmSettingsView : UserControl
{
    private CancellationTokenSource cancellation = new();
    private static int activeOperationsCount;
    internal static bool HasActiveSettingsWrite => Volatile.Read(ref activeOperationsCount) > 0;
    protected static void BeginExternalWrite() => Interlocked.Increment(ref activeOperationsCount);
    protected static void EndExternalWrite() => Interlocked.Decrement(ref activeOperationsCount);
    private readonly Grid layout = new();
    private readonly ContentControl body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private IDashboardFeedbackHost? feedbackHost;
    private UIElement? headerTrailingAction;
    private FloatingNoticeBanner? standaloneNotice;
    private readonly ContentControl recoveryHost = new() { HorizontalAlignment = HorizontalAlignment.Right, IsTabStop = false };
    private Task running = Task.CompletedTask;
    private readonly List<Task> backgroundReads = [];
    private int operationVersion;
    private Action? revisitSettings;
    private readonly List<(int Slot, int Version, Func<Task> Callback)> silentRevalidators = [];
    private int nextRevalidatorSlot;
    private long lastRevalidateTimestamp;
    internal VmSettingsCache SettingsCache { get; set; } = new();
    private protected static HostInventoryCache HostInventory => ((App)Application.Current).HostInventory;
    protected virtual bool CanRevalidate => false;
    protected virtual bool CanRevalidateOnFocus => CanRevalidate;
    protected virtual bool HasPendingEdits => false;
    internal virtual bool HasUnsavedDraft => false;
    internal virtual bool CanApplyUnsavedDraft => false;
    internal virtual Task<bool> TryApplyUnsavedDraftAsync() => Task.FromResult(false);
    internal virtual void DiscardUnsavedDraft() { }
    internal Func<Task<bool>>? ConfirmLeaveDraftAsync { get; set; }

    protected async Task<bool> CanReturnToListAsync()
    {
        if (stopped || IsBusy) return false;
        if (!HasUnsavedDraft) return true;
        return ConfirmLeaveDraftAsync is { } confirm && await confirm() && !stopped && !IsBusy && !HasUnsavedDraft;
    }
    protected virtual TimeSpan? PeriodicRevalidateInterval => CanRevalidate ? TimeSpan.FromSeconds(15) : null;
    private int? silentVersion;
    protected bool IsSilentLoading => silentVersion == operationVersion;
    private Task? stopping;
    private readonly List<string> stopFailures = [];
    private bool forceFormRead;
    protected int FormVersion => operationVersion;
    protected bool CanApplyForm(int version) => !IsStopped && version == operationVersion &&
        (!IsSilentLoading || (!IsBusy && !HasPendingEdits && !HasFocusedInputOrPopup(this)));

    private protected Task<T> ReadFormAsync<T>(SettingsDomain<T> domain) =>
        SettingsCache.LoadAsync(VmId, domain, CancellationToken, forceRefresh: IsSilentLoading && forceFormRead);

    protected virtual bool FormNeedsRefresh => false;

    protected void InvalidateCompute() => SettingsCache.InvalidateCompute(VmId);

    protected void CheckEditBaseline(bool unchanged)
    {
        if (unchanged) return;
        InvalidateCompute();
        throw new ArgumentException(L10n.Get("Err_SettingsChangedDuringEdit"));
    }

    private bool changedDuringOperation;
    private bool loaded;
    private bool stopped;
    private bool operationBusy;
    private bool nestedBusy;
    private bool powerStateStale;
    private VmState? lastNotifiedPowerState;
    private (string Title, Border Content)[] sections = [];
    private ContentControl? sectionHost;
    private ScrollViewer? sectionScroll;

    protected VmSettingsView(Guid vmId)
    {
        VmId = vmId;
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(recoveryHost);
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        Content = layout;
        Loaded += async (_, _) =>
        {
            if (loaded || stopped) return;
            loaded = true;
            await RunAsync(LoadAsync);
        };
    }

    internal void Preload(bool revisit = false)
    {
        if (stopped || IsBusy) return;
        if (loaded)
        {
            if (revisit && !HasPendingEdits && (CanRevalidate || powerStateStale))
            {
                bool forceReload = powerStateStale;
                powerStateStale = false;
                if (forceReload)
                    _ = RunAsync(LoadAsync);
                else
                    revisitSettings?.Invoke();
            }
            return;
        }
        powerStateStale = false;
        loaded = true;
        _ = RunAsync(LoadAsync);
    }

    internal void HandlePowerStateNotification(VmState resolvedPower, bool isActiveView)
    {
        if (stopped) return;
        bool changed = lastNotifiedPowerState.HasValue && lastNotifiedPowerState.Value != resolvedPower;
        lastNotifiedPowerState = resolvedPower;
        if (!changed) return;
        OnPowerStateChanged(resolvedPower, isActiveView);
    }

    protected virtual void OnPowerStateChanged(VmState resolvedPower, bool isActiveView)
    {
        if (!loaded || stopped) return;
        if (isActiveView && !IsBusy && !HasPendingEdits)
        {
            powerStateStale = false;
            _ = RunAsync(LoadAsync);
            return;
        }
        powerStateStale = true;
    }

    private protected Task PresentSettingsAsync<T>(SettingsDomain<T> domain, Action<T> apply,
        Func<T, T, bool>? areEqual = null) =>
        PresentAsync(
            () => SettingsCache.TryGet(VmId, domain),
            () => SettingsCache.LoadAsync(VmId, domain, CancellationToken),
            apply,
            () => CanRevalidate,
            recheckOnActivation: true,
            forceRead: () => SettingsCache.LoadAsync(VmId, domain, CancellationToken, forceRefresh: true),
            areEqual: areEqual);

    // A cached subview keeps its editors and notices on a fresh hit. A recreated view draws immediately.
    private protected async Task PresentAsync<T>(Func<CacheSnapshot<T>?> peek, Func<Task<T>> read,
        Action<T> apply, Func<bool> canRefresh, bool recheckOnActivation = false, Func<Task<T>>? forceRead = null,
        Func<T, T, bool>? areEqual = null)
    {
        if (recheckOnActivation) revisitSettings = () => _ = RunAsync(LoadAsync);
        int version = operationVersion;
        int slot = ++nextRevalidatorSlot;
        bool revalidating = false;
        Func<T, T, bool> equals = areEqual ?? SnapshotsEqual;

        silentRevalidators.RemoveAll(r => r.Version != version);
        var cached = peek();
        var displayed = cached != null ? cached.Value : await read().WaitAsync(CancellationToken);
        if (stopped || version != operationVersion || (cached == null && !IsCurrent(displayed))) return;
        apply(displayed);

        // Register once per data source. Redrawing must not keep callbacks for older snapshots alive.
        silentRevalidators.RemoveAll(r => r.Version != version || r.Slot == slot);
        silentRevalidators.Add((slot, version, RevalidateAsync));
        if (recheckOnActivation) revisitSettings = () =>
        {
            var latest = peek();
            if (latest == null) { _ = RunAsync(LoadAsync); return; }
            DrawIfChanged(latest.Value);
            if (!latest.IsFresh) TrackBackground(RefreshAsync(operationVersion));
        };
        if (cached is { IsFresh: false }) TrackBackground(RefreshAsync(version));

        bool IsCurrent(T snapshot) => peek() is { } current && Equals(current.Value, snapshot);

        void DrawIfChanged(T snapshot)
        {
            if (equals(displayed, snapshot)) return;
            apply(snapshot);
            displayed = snapshot;
        }

        async Task RevalidateAsync()
        {
            if (revalidating || stopped || version != operationVersion || IsBusy || HasActiveSettingsWrite || !canRefresh()) return;
            revalidating = true;
            try
            {
                var latest = await (forceRead ?? read)().WaitAsync(CancellationToken);
                if (!stopped && version == operationVersion && !IsBusy && !HasActiveSettingsWrite && canRefresh() && IsCurrent(latest))
                    DrawIfChanged(latest);
            }
            finally
            {
                revalidating = false;
            }
        }

        async Task RefreshAsync(int expectedVersion)
        {
            var updated = await read().WaitAsync(CancellationToken);
            if (!stopped && expectedVersion == operationVersion && canRefresh() && IsCurrent(updated)) DrawIfChanged(updated);
        }
    }

    internal static bool SnapshotsEqual<T>(T left, T right)
    {
        if (EqualityComparer<T>.Default.Equals(left, right)) return true;
        if (left is null || right is null) return false;
        if (left is not string && left is System.Collections.IEnumerable leftSeq &&
            right is not string && right is System.Collections.IEnumerable rightSeq)
        {
            var leftEnum = leftSeq.GetEnumerator();
            var rightEnum = rightSeq.GetEnumerator();
            try
            {
                while (true)
                {
                    bool hasLeft = leftEnum.MoveNext();
                    bool hasRight = rightEnum.MoveNext();
                    if (hasLeft != hasRight) return false;
                    if (!hasLeft) return true;
                    if (!SnapshotsEqual(leftEnum.Current, rightEnum.Current)) return false;
                }
            }
            finally
            {
                (leftEnum as IDisposable)?.Dispose();
                (rightEnum as IDisposable)?.Dispose();
            }
        }
        return false;
    }

    internal virtual void TrySilentRevalidate(bool fromFocus)
    {
        if (stopped || !loaded || IsBusy || HasActiveSettingsWrite) return;
        if (fromFocus && silentRevalidators.Count == 0 && lastRevalidateTimestamp != 0 &&
            Stopwatch.GetElapsedTime(lastRevalidateTimestamp) < TimeSpan.FromSeconds(5) && !FormNeedsRefresh) return;
        if (!fromFocus)
        {
            if (PeriodicRevalidateInterval is not { } interval || !CanRevalidate) return;
            if (lastRevalidateTimestamp != 0 && Stopwatch.GetElapsedTime(lastRevalidateTimestamp) < interval)
                return;
        }
        else
        {
            if (!CanRevalidateOnFocus || HasPendingEdits || HasFocusedInputOrPopup(this)) return;
        }

        var activeRevalidators = silentRevalidators.Where(r => r.Version == operationVersion).ToArray();
        if (activeRevalidators.Length > 0)
        {
            lastRevalidateTimestamp = Stopwatch.GetTimestamp();
            foreach (var entry in activeRevalidators)
                TrackBackground(entry.Callback());
            return;
        }

        if (silentVersion == null && (fromFocus ? CanRevalidateOnFocus : FormNeedsRefresh))
        {
            lastRevalidateTimestamp = Stopwatch.GetTimestamp();
            TrackBackground(SilentReloadFormAsync(operationVersion, fromFocus));
        }
    }

    private async Task SilentReloadFormAsync(int expectedVersion, bool force)
    {
        if (stopped || expectedVersion != operationVersion || IsBusy || HasActiveSettingsWrite ||
            HasPendingEdits || HasFocusedInputOrPopup(this))
            return;
        forceFormRead = force;
        silentVersion = expectedVersion;
        try
        {
            await LoadAsync();
        }
        catch (OperationCanceledException) when (stopped || CancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppDiagnostics.Failure(GetType().Name, "SilentReloadFailed", ex);
        }
        finally
        {
            forceFormRead = false;
            silentVersion = null;
        }
    }

    internal static bool HasFocusedInputOrPopup(UIElement root)
    {
        if (root.XamlRoot is not { } xamlRoot) return false;
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused)
        {
            for (DependencyObject? current = focused; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (ReferenceEquals(current, root))
                {
                    if (IsInteractiveInputElement(focused)) return true;
                    break;
                }
            }
        }
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.IsOpen) return true;
        }
        return false;
    }

    private static bool IsInteractiveInputElement(DependencyObject focused)
    {
        for (DependencyObject? current = focused; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is TextBox or NumberBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox or Microsoft.UI.Xaml.Controls.Primitives.RangeBase)
                return true;
            if (current is UserControl or Page) break;
        }
        return false;
    }

    protected void TrackBackground(Task read)
    {
        async Task ObserveAsync()
        {
            try { await read; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppDiagnostics.Failure(GetType().Name, "BackgroundReadFailed", ex); }
        }
        backgroundReads.RemoveAll(task => task.IsCompleted);
        backgroundReads.Add(ObserveAsync());
    }

    internal void BindFeedbackHost(IDashboardFeedbackHost host)
    {
        feedbackHost = host;
        if (headerTrailingAction != null)
            feedbackHost.SetPageTabsTrailingAction(headerTrailingAction);
    }
    protected void BindChildFeedback(VmSettingsView child) => child.feedbackHost = feedbackHost;
    protected void SetHeaderTrailingAction(UIElement? content)
    {
        headerTrailingAction = content;
        feedbackHost?.SetPageTabsTrailingAction(content);
    }

    public Guid VmId { get; }
    internal string? VmDisplayName { get; set; }
    protected string NoticeVmName => string.IsNullOrWhiteSpace(VmDisplayName) ? VmId.ToString() : VmDisplayName;
    internal bool HandlesScrolling { get; private set; }
    internal IEnumerable<string> SectionTitles => sections.Select(section => section.Title);
    internal event Action<bool>? BusyChanged;
    public event EventHandler? Changed;
    protected bool Updating { get; set; }
    protected bool IsStopped => stopped;
    protected bool IsBusy => operationBusy || nestedBusy;
    internal bool CanLeaveDraft => !IsBusy && !stopped;
    protected CancellationToken CancellationToken => cancellation.Token;
    protected void SetBody(UIElement element, bool handlesScrolling = false)
    {
        HandlesScrolling = handlesScrolling;
        body.Content = element;
    }
    protected void SetSectionedBody(IEnumerable<(string Title, Border Content)> items)
    {
        sections = items.ToArray();
        sectionHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        sectionScroll = new ScrollViewer { Content = sectionHost, Padding = new Thickness(0, 0, 16, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        ShowSection(0);
        SetBody(sectionScroll, handlesScrolling: true);
    }

    internal void ShowSection(int index)
    {
        if (sectionHost == null || index < 0 || index >= sections.Length) return;
        sectionHost.Content = sections[index].Content;
        sectionScroll!.ChangeView(null, 0, null, disableAnimation: true);
        OnSectionShown(index);
    }
    protected virtual void OnSectionShown(int index) { }
    protected void SetNestedBusy(bool busy)
    {
        nestedBusy = busy;
        body.IsEnabled = !stopped && !IsBusy;
        BusyChanged?.Invoke(IsBusy);
    }
    protected void NotifyProgressBar(bool active) => BusyChanged?.Invoke(active || IsBusy);
    protected abstract Task LoadAsync();
    protected void NotifyChanged()
    {
        // Finish the settings read-back before the dashboard starts its broader queries.
        if (IsBusy) changedDuringOperation = true;
        else Changed?.Invoke(this, EventArgs.Empty);
    }

#if DEBUG
    internal async Task FreezeForSnapshotAsync()
    {
        // Stopping background work also disables the body. Keep its pre-stop appearance for capture.
        bool enabled = body.IsEnabled;
        IsHitTestVisible = false;
        await StopAsync();
        body.IsEnabled = enabled;
    }
#endif

    public virtual Task StopAsync()
    {
        if (stopping is { IsCompleted: false }) return stopping;
        if (stopped) return Task.CompletedTask;
        return stopping = StopCoreAsync();
    }

    private async Task StopCoreAsync()
    {
        stopFailures.Clear();
        stopped = true;
        cancellation.Cancel();
        await running;
        await UiEvent.WaitBoundedAsync(Task.WhenAll(backgroundReads.ToArray()), UiEvent.ShutdownDrainTimeout, "Settings.BackgroundReads");
        if (stopFailures.Count == 0)
        {
            SetHeaderTrailingAction(null);
            return;
        }

        // 离页等待期间发生的失败必须先交给用户；下一次离页不重复拦截已显示的结果。
        string failure = string.Join(Environment.NewLine, stopFailures);
        stopFailures.Clear();
        stopped = false;
        cancellation.Dispose();
        cancellation = new CancellationTokenSource();
        body.IsEnabled = true;
        ShowError(L10n.Format("SettingsView_LeavePending", failure));
        throw new InvalidOperationException(failure);
    }

    protected Task RunAsync(Func<Task> operation) => RunSubmissionAsync(async () =>
    {
        await operation();
        return true;
    });

    protected Task<bool> RunSubmissionAsync(Func<Task<bool>> operation)
    {
        if (stopped || IsBusy) return Task.FromResult(false);
        operationVersion++;
        var task = RunOperationAsync(operation);
        running = task;
        return task;
    }

    protected sealed class ActionableException(string message, string actionLabel, Func<Task> onAction) : Exception(message)
    {
        public string ActionLabel { get; } = actionLabel;
        public Func<Task> OnAction { get; } = onAction;
    }

    private async Task<bool> RunOperationAsync(Func<Task<bool>> operation)
    {
        Interlocked.Increment(ref activeOperationsCount);
        operationBusy = true;
        body.IsEnabled = false;
        BusyChanged?.Invoke(true);
        HideAppliedToast();
        recoveryHost.Content = null;
        standaloneNotice?.Hide();
        feedbackHost?.HideSuccessToast();
        feedbackHost?.ClearSettingsNotice();
        try { return await operation() && !stopped; }
        catch (CacheInvalidatedException)
        {
            if (!stopped && HasUnsavedDraft) ShowError(L10n.Get("Err_SettingsChangedDuringEdit"));
        }
        catch (OperationCanceledException) when (stopped)
        {
            // Leaving the page cancels its pending read.
        }
        catch (ActionableException ex) { ShowError(ex.Message, ex.ActionLabel, ex.OnAction); }
        catch (Exception ex)
        {
            AppDiagnostics.Failure(GetType().Name, "OperationFailed", ex);
            ShowError(CoreMessageResolver.PresentException(ex));
        }
        finally
        {
            Interlocked.Decrement(ref activeOperationsCount);
            operationBusy = false;
            if (!stopped)
            {
                body.IsEnabled = !IsBusy;
            }
            BusyChanged?.Invoke(IsBusy);
            if (changedDuringOperation)
            {
                changedDuringOperation = false;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        return false;
    }

    protected void ShowRecoveryWarning(string text, Func<Task> refresh) =>
        ShowError(text, L10n.Get("Action_RefreshStatus"), refresh, null, InfoBarSeverity.Warning);

    protected void ShowError(string? text) => ShowError(text, null, null, null);

    internal void ShowError(AppPresentedError presented, string? actionLabel = null, Func<Task>? onAction = null) =>
        ShowError(presented.Summary, actionLabel, onAction, presented.Detail, NoticePolicy.Failure(presented));

    protected void ShowError(string? text, string? actionLabel, Func<Task>? onAction) =>
        ShowError(text, actionLabel, onAction, null);

    protected void ShowError(string? text, string? actionLabel, Func<Task>? onAction, string? detail, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        string summary = string.IsNullOrWhiteSpace(text) ? L10n.Get("Err_NoValidData") : text;
        string fullDetail = string.IsNullOrWhiteSpace(detail) ? summary : detail;
        if (stopped)
        {
            if (!stopFailures.Contains(summary)) stopFailures.Add(summary);
            return;
        }
        AppDiagnostics.Write("UI", "SettingsErrorShown", $"view={GetType().Name} hasAction={onAction != null}", TraceEventType.Warning);
        HideAppliedToast();
        recoveryHost.Content = CreateRecoveryButton(actionLabel, onAction);
        if (feedbackHost != null)
            feedbackHost.ShowSettingsNotice(summary, severity, fullDetail);
        else
            EnsureStandaloneNotice().Show(summary, severity, fullDetail);
    }

    private Button? CreateRecoveryButton(string? label, Func<Task>? onAction)
    {
        if (string.IsNullOrWhiteSpace(label) || onAction == null) return null;
        var button = new Button { Content = label, Padding = new Thickness(10, 4, 10, 4), FontSize = 12.5 };
        button.Click += async (_, _) =>
        {
            if (stopped || IsBusy) return;
            button.IsEnabled = false;
            try { await onAction(); }
            catch (ActionableException ex) { ShowError(ex.Message, ex.ActionLabel, ex.OnAction); }
            catch (Exception ex) { ShowError(CoreMessageResolver.PresentException(ex)); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    protected void ClearOperationFeedback()
    {
        HideAppliedToast();
        recoveryHost.Content = null;
        standaloneNotice?.Hide();
        feedbackHost?.ClearSettingsNotice();
    }

    protected void ShowInformation(string text, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        HideAppliedToast();
        if (feedbackHost != null)
            feedbackHost.ShowSettingsNotice(text, severity);
        else
            EnsureStandaloneNotice().Show(text, severity);
    }

    protected void ShowAppliedToast(string? text = null)
    {
        if (feedbackHost?.HasSettingsError == true) return;
        if (feedbackHost != null)
            feedbackHost.ShowSuccessToast(text);
        else
            EnsureStandaloneNotice().ShowSuccess(text);
    }

    private void HideAppliedToast() => standaloneNotice?.HideSuccess();

    private FloatingNoticeBanner EnsureStandaloneNotice()
    {
        if (standaloneNotice == null)
        {
            standaloneNotice = new FloatingNoticeBanner();
            Grid.SetRow(standaloneNotice, 1);
            layout.Children.Add(standaloneNotice);
        }
        return standaloneNotice;
    }

    private protected static void RequireSuccess(BackendResult result)
    {
        if (!result.Success) throw new BackendOperationException(result);
    }

    private protected async Task ReloadAfterWriteAsync(BackendResult result)
    {
        try { await LoadAsync(); }
        catch (Exception ex) when (!result.Success)
        {
            // 离页可能取消回读，但不能让取消异常覆盖已经取得的写入失败。
            var writeError = CoreMessageResolver.PresentError(result);
            var readError = CoreMessageResolver.PresentException(ex);
            var combined = BackendResult.Fail(
                L10n.Format("SettingsView_ReadbackSuffix", writeError.Summary, readError.Summary),
                result.Code,
                result.ErrorSource,
                ex,
                result.ErrorKind);
            throw new BackendOperationException(combined);
        }
        RequireSuccess(result);
        ShowAppliedToast();
    }

    protected async Task<VmQueryRow> QueryAsync(params VmQueryField[] fields)
    {
        return await Task.Run(async () =>
        {
            await using var query = AppBackend.Current.Query.CreateScope();
            var result = await query.QueryAsync(new VmQueryRequest(fields, (Guid[])[VmId]), CancellationToken);
            if (!result.HasData) throw new BackendOperationException(BackendResult.FromFailure(result));
            return result.Data!.VirtualMachines.FirstOrDefault()
                ?? throw new BackendOperationException(BackendResult.Fail(L10n.Get("SettingsView_VmNotFound"), kind: BackendErrorKind.NotFound));
        }, CancellationToken).WaitAsync(CancellationToken);
    }

    protected async Task<(int Generation, VmState State, bool IsRunning)> ReadContextAsync()
    {
        var full = await ReadContextWithVersionAsync();
        return (full.Generation, full.State, full.IsRunning);
    }

    protected async Task<(int Generation, VmState State, bool IsRunning, string Version)> ReadContextWithVersionAsync()
    {
        // Settings need configuration state, not an enhanced-console availability probe.
        var result = await AppBackend.Current.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(CancellationToken);
        if (!result.HasData) throw new InvalidOperationException(CoreMessageResolver.ResolveError(result));
        var state = result.Data!;
        return (state.Generation, state.State, state.IsRunning, state.Version);
    }

    protected Task<VmProcessorService.HostCapabilities> ReadHostCapabilitiesAsync() =>
        HostInventory.GetCapabilitiesAsync(CancellationToken);

    protected static Brush Brush(string key) => ThemeHelper.ResourceBrush(key);

    protected static ToggleSwitch Switch() => new()
    {
        OnContent = string.Empty,
        OffContent = string.Empty,
        VerticalAlignment = VerticalAlignment.Center,
        MinWidth = 42,
        IsEnabled = false
    };

    protected static Grid Row(string title, string? description, FrameworkElement editor)
    {
        var row = new Grid { Margin = new Thickness(24, 16, 24, 16), ColumnSpacing = 24 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = SettingLabel(title, description, editor);
        row.Children.Add(label);
        Grid.SetColumn(editor, 1);
        editor.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(editor);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor, title);
        return row;
    }

    protected static Grid SettingLabel(string title, string? description, FrameworkElement? editor = null)
        => SettingLabel(title, description, out _, editor);

    private protected static Grid SettingLabel(string title, string? description, out SettingInfoButton info, FrameworkElement? editor = null)
    {
        var label = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, ColumnSpacing = 4 };
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        caption.Foreground = ThemeHelper.ThemeBrush(caption, "TextFillColorPrimaryBrush");
        label.Children.Add(caption);
        info = new SettingInfoButton(title, description);
        var infoBtn = info;
        Grid.SetColumn(infoBtn, 1);
        label.Children.Add(infoBtn);
        if (editor is SettingFieldEditor field)
            field.AvailabilityChanged += reason =>
            {
                label.Opacity = field.IsFieldEnabled ? 1.0 : 0.45;
                infoBtn.SetDescription(description, reason, field.DisabledTone);
            };
        return label;
    }

    private protected static Grid FieldRow(string title, string? description, SettingFieldEditor field, SettingEditorKind kind)
    {
        field.UseAvailableWidth();
        var row = new Grid { RowSpacing = 8, ColumnSpacing = 12, MinHeight = 44 };
        if (kind == SettingEditorKind.Toggle)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(field, 1);
        }
        else
        {
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(field, 1);
        }
        row.Children.Add(SettingLabel(title, description, field));
        row.Children.Add(field);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, title);
        return row;
    }

    internal static void StyleCardBorder(Grid row, double minHeight, double rowSpacing = 0, Thickness? padding = null)
    {
        // Element-scoped brushes follow ActualTheme on Loaded and ActualThemeChanged.
        row.Background = ThemeHelper.ThemeBrush(row, "CardBackgroundFillColorDefaultBrush");
        row.BorderBrush = ThemeHelper.ThemeBrush(row, "CardStrokeColorDefaultBrush");
        row.BorderThickness = new Thickness(1);
        row.CornerRadius = new CornerRadius(4);
        row.Padding = padding ?? new Thickness(16, 12, 16, 12);
        row.MinHeight = minHeight;
        row.RowSpacing = rowSpacing;
    }

    internal static Grid EnergyFieldRow(string title, string? help, SettingFieldEditor field)
    {
        var row = new Grid();
        var content = new Grid { RowSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = SettingLabel(title, help, field);
        label.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(label);
        if (field.HeaderValueControl != null)
        {
            Grid.SetColumn(field.HeaderValueControl, 1);
            header.Children.Add(field.HeaderValueControl);
            void SyncHeaderValueOpacity() => field.HeaderValueControl.Opacity = field.IsFieldEnabled ? 1.0 : 0.45;
            SyncHeaderValueOpacity();
            field.AvailabilityChanged += _ => SyncHeaderValueOpacity();
        }
        Grid.SetRow(header, 0);
        Grid.SetRow(field, 1);
        content.Children.Add(header);
        content.Children.Add(field);
        row.Children.Add(content);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, title);
        return row;
    }

    private static Border ThemedCard(Border card)
    {
        card.Background = ThemeHelper.ThemeBrush(card, "CardBackgroundFillColorDefaultBrush");
        card.BorderBrush = ThemeHelper.ThemeBrush(card, "CardStrokeColorDefaultBrush");
        return card;
    }

    protected static Border FieldCard(string title, IEnumerable<Grid> editors, UIElement? footer = null)
    {
        var content = new StackPanel { Spacing = 8 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(content, title);
        var grid = new SettingsFieldPanel();
        foreach (var editor in editors) grid.Children.Add(editor);
        content.Children.Add(grid);
        if (footer != null) content.Children.Add(footer);
        return ThemedCard(new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(16, 16, 16, 16), Margin = new Thickness(0, 0, 0, 16), Child = content
        });
    }

    protected static Border Card(params UIElement[] rows)
    {
        var content = new StackPanel();
        foreach (var row in rows)
        {
            if (content.Children.Count > 0)
            {
                var divider = new Border { Height = 1, Margin = new Thickness(24, 0, 24, 0) };
                divider.Background = ThemeHelper.ThemeBrush(divider, "CardStrokeColorDefaultBrush");
                content.Children.Add(divider);
            }
            content.Children.Add(row);
        }
        return ThemedCard(new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 0, 16), Child = content
        });
    }

    private protected static Border UniformCard(
        string title,
        string? description,
        FrameworkElement editor,
        out Grid label,
        out SettingInfoButton info,
        bool span2 = false)
    {
        var row = new Grid { ColumnSpacing = 20 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label = SettingLabel(title, description, out info);
        row.Children.Add(label);
        editor.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        if (editor is Control control)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, title);

        var card = ThemedCard(new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(16, 12, 16, 12),
            MinHeight = 64,
            Child = row
        });
        SettingsFieldPanel.SetSpan2(card, span2);
        return card;
    }

    private protected static void ApplyCardState(
        Grid label,
        SettingInfoButton info,
        Control control,
        string? description,
        bool available,
        bool editable,
        string? unavailableReason,
        string? lockedReason = null)
    {
        bool enabled = available && editable;
        control.IsEnabled = enabled;
        label.Opacity = enabled ? 1.0 : 0.55;
        string? disabledReason = !available
            ? (unavailableReason ?? L10n.Get("SettingsView_UnsupportedByHost"))
            : !editable
                ? lockedReason
                : null;
        info.SetDescription(description, disabledReason, isHardUnsupported: !available);
    }

    protected static void AddSection(StackPanel panel, string title, Border card)
    {
        panel.Children.Add(new TextBlock { Text = title, FontSize = 14, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(card);
    }
}
