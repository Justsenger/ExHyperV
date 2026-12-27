using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostNetworkOverviewView
{
    // =========================================================================
    // Right-Click Scissors Cut
    // =========================================================================

    private static bool IsWireCuttable(NetworkWire wire) =>
        wire.Kind == NetworkWireKind.GuestAttachment;

    private void BeginKnifeCut(PointerRoutedEventArgs e, Microsoft.UI.Input.PointerPoint pt)
    {
        isKnifeCutting = true;
        knifePointerId = pt.PointerId;
        knifePoints.Clear();
        knifeHitWires.Clear();

        Point p = StageToCanvas(pt.Position);
        knifePoints.Add(p);
        knifeLine.Points.Clear();
        knifeLine.Points.Add(p);
        knifeLine.Visibility = Visibility.Visible;

        stageGrid.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void UpdateKnifeCut(PointerRoutedEventArgs e)
    {
        Point cur = StageToCanvas(e.GetCurrentPoint(stageGrid).Position);
        if (knifePoints.Count > 0)
        {
            Point prev = knifePoints[^1];
            if (double.Hypot(cur.X - prev.X, cur.Y - prev.Y) < 3.0) return;
            knifePoints.Add(cur);
            knifeLine.Points.Add(cur);

            bool changed = false;
            foreach (var (wire, visual) in links)
            {
                if (!IsWireCuttable(wire) || IsWireOptimisticallyHidden(wire) || knifeHitWires.Contains(wire)) continue;
                if (SegmentIntersectsPolyline(prev, cur, visual.Samples))
                {
                    knifeHitWires.Add(wire);
                    changed = true;
                }
            }
            if (changed) ApplyKnifeHitHighlights();
        }
    }

    private void ApplyKnifeHitHighlights()
    {
        bool light = ActualTheme == ElementTheme.Light;
        Color red = light ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C) : Color.FromArgb(255, 0xF8, 0x71, 0x71);
        foreach (var wire in knifeHitWires)
        {
            if (!links.TryGetValue(wire, out var visual)) continue;
            visual.Path.Stroke = Ink(red);
            visual.Path.StrokeThickness = 2.8;
            visual.Path.StrokeDashArray = [5, 3];
            visual.Layer.Opacity = 1.0;
        }
    }

    private void EndKnifeCut(PointerRoutedEventArgs e, bool canceled)
    {
        var cutList = knifeHitWires.ToList();
        if (!canceled && cutList.Count == 0 && knifePoints.Count <= 2 && knifePoints.Count > 0)
        {
            // Quick right-click directly on a cuttable wire also snips it
            Point clickPt = knifePoints[0];
            NetworkWire? hit = null;
            double best = 10.0;
            foreach (var (wire, visual) in links)
            {
                if (!IsWireCuttable(wire) || IsWireOptimisticallyHidden(wire)) continue;
                double d = PointToPolylineDistance(clickPt, visual.Samples);
                if (d < best) { best = d; hit = wire; }
            }
            if (hit != null) cutList.Add(hit);
        }

        isKnifeCutting = false;
        knifePoints.Clear();
        knifeLine.Points.Clear();
        knifeLine.Visibility = Visibility.Collapsed;
        stageGrid.ReleasePointerCapture(e.Pointer);

        foreach (var wire in knifeHitWires)
        {
            if (!links.TryGetValue(wire, out var visual)) continue;
            visual.Path.Stroke = Ink(visual.BaseColor);
            visual.Path.StrokeDashArray = visual.Dashed ? [4, 3] : null;
        }
        knifeHitWires.Clear();

        bool startedCut = !canceled && cutList.Count > 0;
        if (startedCut)
        {
            deferredExternalSnapshot = null;
            StartTrackedHostOperation(() => ExecuteCutWiresAsync(cutList));
        }

        ApplyFocusVisuals();
        if (!startedCut) FlushDeferredExternalSnapshotIfIdle();
    }

    private async Task ExecuteCutWiresAsync(List<NetworkWire> wiresToCut)
    {
        if (feedbackHost == null) return;
        var entries = wiresToCut.Select(w => (
            Wire: w,
            Key: GetWireKey(w),
            Visual: links.TryGetValue(w, out var v) ? v : null
        )).OrderBy(e => e.Wire.Kind == NetworkWireKind.ManagementReturn ? 1 : 0).ToList();

        var bridgeCutSwitches = entries
            .Where(e => e.Wire.Kind == NetworkWireKind.Bridge && e.Wire.To.Switch is { } s && Guid.TryParse(s.Id, out _))
            .Select(e => Guid.Parse(e.Wire.To.Switch!.Id)).ToHashSet();
        var mgmtCutSwitches = entries
            .Where(e => e.Wire.Kind == NetworkWireKind.ManagementReturn && e.Wire.From.Switch is { } s && Guid.TryParse(s.Id, out _))
            .Select(e => Guid.Parse(e.Wire.From.Switch!.Id)).ToHashSet();

        // Hide cut wires immediately (0 ms optimistic feedback, no snap-back while WMI runs)
        foreach (var entry in entries)
            PushHiddenWireKey(entry.Key);

        var settled = new bool[entries.Count];
        var recordedGuestCuts = new List<WireChangeItem>();
        int cutCount = 0;

        queuedWireOps++;
        await wireQueue.WaitAsync();
        activeWmiWrites++;
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var wire = entry.Wire;
                try
                {
                    switch (wire.Kind)
                    {
                        case NetworkWireKind.GuestAttachment when wire.To.Vm is { } vm && wire.To.Port is { } port:
                        {
                            var before = HostNetworkWireHistory.CaptureLiveEndpointState(inventory?.Network, vm.VmId, port.DeviceId);
                            var resp = await AppBackend.Current.Settings.GetNetworkAdaptersAsync(vm.VmId);
                            if (!resp.Success || resp.Data == null) throw new BackendOperationException(BackendResult.FromFailure(resp));
                            var adapter = resp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId);
                            if (adapter == null)
                            {
                                PopHiddenWireKey(entry.Key);
                                settled[i] = true;
                                continue;
                            }
                            adapter.IsConnected = false;
                            var upd = await AppBackend.Current.Settings.UpdateConnectionAsync(vm.VmId, adapter, null);
                            if (!upd.Success) throw new BackendOperationException(upd);
                            cutCount++;
                            pendingInventoryRefresh = true;
                            PatchLocalVmAdapter(vm.VmId, port.DeviceId, connected: false, null, null);
                            if (before.IsConnected)
                                recordedGuestCuts.Add(new WireChangeItem(vm.VmId, vm.Name, port.DeviceId, port.Name, before, new WireEndpointState(false, null, null)));
                            PopHiddenWireKey(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        case NetworkWireKind.ManagementReturn when wire.From.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                        {
                            if (!bridgeCutSwitches.Contains(swId))
                            {
                                var upstream = sw.Upstream ?? sw.Uplinks.FirstOrDefault();
                                if (upstream == null)
                                {
                                    PopHiddenWireKey(entry.Key);
                                    settled[i] = true;
                                    continue;
                                }
                                await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Bridge, upstream, allowManagementOS: false);
                            }
                            cutCount++;
                            pendingInventoryRefresh = true;
                            if (!string.IsNullOrEmpty(entry.Key)) deferredHiddenWireKeys.Add(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        case NetworkWireKind.HostAttachment when wire.To.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                        {
                            await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Isolated, null, allowManagementOS: false);
                            cutCount++;
                            pendingInventoryRefresh = true;
                            if (!string.IsNullOrEmpty(entry.Key)) deferredHiddenWireKeys.Add(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        case NetworkWireKind.Bridge when wire.To.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                        {
                            await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Isolated, null, allowManagementOS: !mgmtCutSwitches.Contains(swId) && sw.AllowManagementOS);
                            cutCount++;
                            pendingInventoryRefresh = true;
                            if (!string.IsNullOrEmpty(entry.Key)) deferredHiddenWireKeys.Add(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        default:
                            PopHiddenWireKey(entry.Key);
                            settled[i] = true;
                            break;
                    }
                }
                catch
                {
                    if (entry.Visual is { Samples.Length: >= 2 } vis)
                        SpawnWirePowderDissolve(vis.Samples, vis.BaseColor);
                    throw;
                }
            }

            if (recordedGuestCuts.Count > 0)
                wireHistory.RecordUserAction(recordedGuestCuts);
            if (cutCount > 0)
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_CutLines", cutCount));
        }
        catch
        {
            if (recordedGuestCuts.Count > 0)
                wireHistory.RecordUserAction(recordedGuestCuts);
            for (int i = 0; i < entries.Count; i++)
                if (!settled[i]) PopHiddenWireKey(entries[i].Key);
            throw;
        }
        finally
        {
            activeWmiWrites--;
            queuedWireOps--;
            wireQueue.Release();
            if (queuedWireOps == 0 && HasDeferredRefreshWork)
                ScheduleOrSettleDeferredRefresh();
        }
    }

    internal bool TryInvokeWireHistory(bool isRedo)
    {
        if (feedbackHost == null || inventory?.Network is not { Error: null } net) return false;
        if (isWiring || isKnifeCutting || activeWmiWrites > 0 || queuedWireOps > 0 || drawerBusy) return false;
        if (isRedo ? wireHistory.RedoCount == 0 : wireHistory.UndoCount == 0) return false;

        var plan = wireHistory.PopNextPlan(isRedo, net);
        if (!plan.FoundStep) return false;
        if (plan.Executable.Count == 0)
        {
            var missingSw = plan.Skipped.FirstOrDefault(s => s.Kind == WireSkipKind.MissingSwitch);
            var missingAdapter = plan.Skipped.FirstOrDefault(s => s.Kind == WireSkipKind.MissingVmOrAdapter);
            if (missingSw != null)
            {
                feedbackHost.ShowSettingsNotice(
                    L10n.Format(isRedo ? "Host_Net_RedoMissingSwitch" : "Host_Net_UndoMissingSwitch",
                        missingSw.TargetSwitchName ?? L10n.Get("Host_Net_Unknown")),
                    InfoBarSeverity.Warning);
            }
            else if (missingAdapter != null)
            {
                feedbackHost.ShowSettingsNotice(
                    L10n.Get(isRedo ? "Host_Net_RedoMissingAdapter" : "Host_Net_UndoMissingAdapter"),
                    InfoBarSeverity.Warning);
            }
            return true;
        }

        deferredExternalSnapshot = null;
        StartTrackedHostOperation(() => ExecuteWireHistoryReplayAsync(isRedo, plan));
        return true;
    }

    private async Task ExecuteWireHistoryReplayAsync(bool isRedo, WireReplayPlan plan)
    {
        if (feedbackHost == null) return;
        var items = plan.Executable;
        var wireKeys = new string[items.Count];
        var pendingByIndex = new PendingWireVisual?[items.Count];
        var settled = new bool[items.Count];
        var applied = new List<WireChangeItem>(items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            wireKeys[i] = $"guest:{item.VmId:N}:{item.DeviceId:N}";
            PushHiddenWireKey(wireKeys[i]);
            if (item.Target.IsConnected && item.Target.SwitchId is Guid swId && diagram != null)
            {
                var swBox = diagram.Boxes.FirstOrDefault(b =>
                    b.Kind == NetworkBoxKind.Switch && b.Switch != null &&
                    Guid.TryParse(b.Switch.Id, out var g) && g == swId);
                var portBox = diagram.Boxes.FirstOrDefault(b =>
                    b.Kind == NetworkBoxKind.GuestPort &&
                    b.Vm?.VmId == item.VmId &&
                    b.Port?.DeviceId == item.DeviceId);
                if (swBox != null && portBox != null)
                {
                    var (geom, samples) = BuildCubicCurve(new Point(swBox.Right, swBox.Mid), new Point(portBox.X, portBox.Mid));
                    pendingByIndex[i] = AddPendingWire(geom, samples, Accent(swBox));
                }
            }
        }

        queuedWireOps++;
        await wireQueue.WaitAsync();
        activeWmiWrites++;
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var adaptersResp = await AppBackend.Current.Settings.GetNetworkAdaptersAsync(item.VmId);
                if (!adaptersResp.Success || adaptersResp.Data == null)
                    throw new BackendOperationException(BackendResult.FromFailure(adaptersResp));
                var adapter = adaptersResp.Data.FirstOrDefault(ad => ad.DeviceId == item.DeviceId)
                    ?? throw new InvalidOperationException(L10n.Get("Host_Net_Unknown"));
                adapter.IsConnected = item.Target.IsConnected;
                var upd = await AppBackend.Current.Settings.UpdateConnectionAsync(
                    item.VmId,
                    adapter,
                    item.Target.IsConnected ? item.Target.SwitchId : null);
                if (!upd.Success) throw new BackendOperationException(upd);

                PatchLocalVmAdapter(
                    item.VmId,
                    item.DeviceId,
                    item.Target.IsConnected,
                    item.Target.IsConnected ? item.Target.SwitchId : null,
                    item.Target.IsConnected ? item.Target.SwitchName : null);
                if (pendingByIndex[i] is { } pending) RemovePendingWire(pending, dissolveOnFailure: false);
                PopHiddenWireKey(wireKeys[i]);
                settled[i] = true;
                pendingInventoryRefresh = true;

                applied.Add(isRedo
                    ? new WireChangeItem(item.VmId, item.VmName, item.DeviceId, item.PortName, Before: item.Current, After: item.Target)
                    : new WireChangeItem(item.VmId, item.VmName, item.DeviceId, item.PortName, Before: item.Target, After: item.Current));
            }

            if (applied.Count > 0)
            {
                wireHistory.PushOppositeStep(isRedo, applied);
                int invalidSkips = plan.Skipped.Count(s => s.Kind is WireSkipKind.MissingSwitch or WireSkipKind.MissingVmOrAdapter);
                if (invalidSkips > 0)
                {
                    feedbackHost.ShowSettingsNotice(
                        L10n.Format(isRedo ? "Host_Net_RedoBatchPartial" : "Host_Net_UndoBatchPartial", applied.Count, invalidSkips),
                        InfoBarSeverity.Warning);
                }
                else if (applied.Count == 1)
                {
                    var only = items[0];
                    if (only.Target.IsConnected)
                    {
                        feedbackHost.ShowSuccessToast(L10n.Format(
                            isRedo ? "Host_Net_RedoConnected" : "Host_Net_UndoConnected",
                            only.VmName,
                            only.PortName,
                            only.Target.SwitchName ?? L10n.Get("Host_Net_Unknown")));
                    }
                    else
                    {
                        feedbackHost.ShowSuccessToast(L10n.Format(
                            isRedo ? "Host_Net_RedoDisconnected" : "Host_Net_UndoDisconnected",
                            only.VmName,
                            only.PortName));
                    }
                }
                else
                {
                    feedbackHost.ShowSuccessToast(L10n.Format(
                        isRedo ? "Host_Net_RedoBatch" : "Host_Net_UndoBatch",
                        applied.Count));
                }
            }
        }
        catch
        {
            if (applied.Count > 0)
                wireHistory.PushOppositeStep(isRedo, applied);
            for (int i = 0; i < items.Count; i++)
            {
                if (settled[i]) continue;
                if (pendingByIndex[i] is { } pending) RemovePendingWire(pending, dissolveOnFailure: true);
                PopHiddenWireKey(wireKeys[i]);
            }
            throw;
        }
        finally
        {
            activeWmiWrites--;
            queuedWireOps--;
            wireQueue.Release();
            if (queuedWireOps == 0 && HasDeferredRefreshWork)
                ScheduleOrSettleDeferredRefresh();
        }
    }

    private static bool SegmentIntersectsPolyline(Point a1, Point a2, Point[] polyline)
    {
        for (int i = 1; i < polyline.Length; i++)
        {
            if (SegmentsIntersect(a1, a2, polyline[i - 1], polyline[i]))
                return true;
        }
        return false;
    }

    private static bool SegmentsIntersect(Point p1, Point p2, Point p3, Point p4)
    {
        static double Cross(Point a, Point b, Point c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        double d1 = Cross(p3, p4, p1);
        double d2 = Cross(p3, p4, p2);
        double d3 = Cross(p1, p2, p3);
        double d4 = Cross(p1, p2, p4);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
               ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private static double PointToPolylineDistance(Point p, Point[] polyline)
    {
        double best = double.MaxValue;
        for (int i = 1; i < polyline.Length; i++)
        {
            double d = PointToSegmentDistance(p, polyline[i - 1], polyline[i]);
            if (d < best) best = d;
        }
        return best;
    }

    private static double PointToSegmentDistance(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-6) return double.Hypot(p.X - a.X, p.Y - a.Y);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0.0, 1.0);
        return double.Hypot(p.X - (a.X + t * dx), p.Y - (a.Y + t * dy));
    }
}
