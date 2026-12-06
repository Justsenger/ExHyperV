using System.Diagnostics;
using ExHyperV.Models;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{
    private const int MaxCachedVmTelemetry = 16;
    private static readonly TimeSpan TelemetryHistoryTtl = TimeSpan.FromMinutes(10);

    private sealed record RateHistorySnapshot(
        double[] FirstSamples,
        string FirstLabel,
        double? FirstValue,
        double[]? SecondSamples,
        string? SecondLabel,
        double? SecondValue,
        string HeaderReading,
        string RailStat);

    private sealed record GpuHistorySnapshot(
        string ReadingText,
        bool? EngineBound,
        ulong? DedicatedUsedBytes,
        ulong? SharedUsedBytes,
        ulong? LocalUsedBytes,
        double?[] Values,
        (double[] Samples, string Label)[] Charts);

    private sealed class VmTelemetrySnapshot
    {
        public required long CapturedAtTimestamp { get; init; }
        public double? CpuUsagePercent { get; init; }
        public required string CpuReadingText { get; init; }
        public long? MemAssignedMiB { get; init; }
        public double? MemUsedPercent { get; init; }
        public int? MemPressurePercent { get; init; }
        public long? MemDemandMiB { get; init; }
        public long? MemSmartPagingMiB { get; init; }
        public required string MemReadingText { get; init; }
        public required string GpuReadingText { get; init; }
        public bool? GpuDriverBound { get; init; }
        public required Dictionary<int, (double[] Samples, string Label)> CoreCharts { get; init; }
        public required (double[] Samples, string Label) MemoryChart { get; init; }
        public required Dictionary<string, (double[] Samples, bool Inactive, string StatText)> RailSparklines { get; init; }
        public required Dictionary<string, RateHistorySnapshot> DiskRates { get; init; }
        public required Dictionary<string, RateHistorySnapshot> NetworkRates { get; init; }
        public required Dictionary<string, string[]> NetworkAddresses { get; init; }
        public required Dictionary<string, GpuHistorySnapshot> Gpus { get; init; }
    }

    private readonly Dictionary<Guid, VmTelemetrySnapshot> telemetryHistory = new();
    private Guid? pendingHistoryRestoreVmId;
    private bool telemetryDirty;

    private void SaveCurrentTelemetryHistory()
    {
        if (current is not { } vm) return;
        if (state != VmState.Running)
        {
            if (stateVerified) telemetryHistory.Remove(vm.Id);
            telemetryDirty = false;
            return;
        }
        if (!telemetryDirty) return;

        bool hasAnySample = cpuUsagePercent.HasValue
            || memUsedPercent.HasValue
            || memAssignedMiB.HasValue
            || charts.Values.Any(c => c.CaptureHistory().Samples.Length > 0)
            || memoryChart.CaptureHistory().Samples.Length > 0
            || diskEntries.Any(d => d.Rate is { } dr && dr.CaptureHistory().FirstSamples.Length > 0)
            || networkEntries.Any(n => n.Rate is { } nr && nr.CaptureHistory().FirstSamples.Length > 0)
            || gpuEntries.Any(g => g.Charts.Any(c => c.CaptureHistory().Samples.Length > 0));
        if (!hasAnySample) return;

        var coreSnap = new Dictionary<int, (double[] Samples, string Label)>(charts.Count);
        foreach (var (index, chart) in charts)
            coreSnap[index] = chart.CaptureHistory();

        var railSnap = new Dictionary<string, (double[] Samples, bool Inactive, string StatText)>(overviewRailItems.Count, StringComparer.Ordinal);
        foreach (var item in overviewRailItems)
        {
            var (samples, inactive) = item.Sparkline.CaptureHistory();
            railSnap[item.Key] = (samples, inactive, item.StatText.Text);
        }

        var diskSnap = new Dictionary<string, RateHistorySnapshot>(diskEntries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var disk in diskEntries)
        {
            if (disk.Rate == null) continue;
            var h = disk.Rate.CaptureHistory();
            diskSnap[disk.Key] = new(h.FirstSamples, h.FirstLabel, h.FirstValue, h.SecondSamples, h.SecondLabel, h.SecondValue, disk.HeaderReadingText, disk.RailStatText);
        }

        var netSnap = new Dictionary<string, RateHistorySnapshot>(networkEntries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var net in networkEntries)
        {
            if (net.Rate == null) continue;
            var h = net.Rate.CaptureHistory();
            netSnap[net.Key] = new(h.FirstSamples, h.FirstLabel, h.FirstValue, h.SecondSamples, h.SecondLabel, h.SecondValue, string.Empty, net.RailStatText);
        }

        var addrSnap = new Dictionary<string, string[]>(networkAddresses.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, list) in networkAddresses)
            if (list.Count > 0) addrSnap[key] = list.ToArray();

        var gpuSnap = new Dictionary<string, GpuHistorySnapshot>(gpuEntries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var gpu in gpuEntries)
        {
            gpuSnap[gpu.Key] = new(
                gpu.ReadingText,
                gpu.EngineBound,
                gpu.DedicatedUsedBytes,
                gpu.SharedUsedBytes,
                gpu.LocalUsedBytes,
                (double?[])gpu.Values.Clone(),
                gpu.Charts.Select(c => c.CaptureHistory()).ToArray());
        }

        telemetryHistory[vm.Id] = new VmTelemetrySnapshot
        {
            CapturedAtTimestamp = Stopwatch.GetTimestamp(),
            CpuUsagePercent = cpuUsagePercent,
            CpuReadingText = cpuReadingText,
            MemAssignedMiB = memAssignedMiB,
            MemUsedPercent = memUsedPercent,
            MemPressurePercent = memPressurePercent,
            MemDemandMiB = memDemandMiB,
            MemSmartPagingMiB = memSmartPagingMiB,
            MemReadingText = memReadingText,
            GpuReadingText = gpuReadingText,
            GpuDriverBound = gpuDriverBound,
            CoreCharts = coreSnap,
            MemoryChart = memoryChart.CaptureHistory(),
            RailSparklines = railSnap,
            DiskRates = diskSnap,
            NetworkRates = netSnap,
            NetworkAddresses = addrSnap,
            Gpus = gpuSnap
        };

        telemetryDirty = false;
        while (telemetryHistory.Count > MaxCachedVmTelemetry)
        {
            Guid oldest = telemetryHistory.MinBy(pair => pair.Value.CapturedAtTimestamp).Key;
            telemetryHistory.Remove(oldest);
        }
    }

    private bool TryRestoreTelemetryHistory(Guid vmId)
    {
        if (!telemetryHistory.TryGetValue(vmId, out var snap)) return false;
        if (Stopwatch.GetElapsedTime(snap.CapturedAtTimestamp) > TelemetryHistoryTtl)
        {
            telemetryHistory.Remove(vmId);
            return false;
        }

        cpuUsagePercent = snap.CpuUsagePercent;
        cpuReadingText = snap.CpuReadingText;
        memAssignedMiB = snap.MemAssignedMiB;
        memUsedPercent = snap.MemUsedPercent;
        memPressurePercent = snap.MemPressurePercent;
        memDemandMiB = snap.MemDemandMiB;
        memSmartPagingMiB = snap.MemSmartPagingMiB;
        memReadingText = snap.MemReadingText;
        gpuReadingText = snap.GpuReadingText;
        gpuDriverBound = snap.GpuDriverBound;

        if (charts.Count == 0 && snap.CoreCharts.Count > 0)
            EnsureCoreCharts(snap.CoreCharts.Count);
        foreach (var (index, chartHistory) in snap.CoreCharts)
        {
            if (charts.TryGetValue(index, out var chart))
                chart.RestoreHistory(chartHistory.Samples, chartHistory.Label);
        }

        memoryChart.RestoreHistory(snap.MemoryChart.Samples, snap.MemoryChart.Label);

        foreach (var disk in diskEntries)
        {
            if (!snap.DiskRates.TryGetValue(disk.Key, out var h)) continue;
            disk.Rate?.RestoreHistory(h.FirstSamples, h.FirstLabel, h.FirstValue, h.SecondSamples, h.SecondLabel, h.SecondValue);
            if (string.IsNullOrEmpty(disk.HeaderReadingText) && !string.IsNullOrEmpty(h.HeaderReading))
                disk.HeaderReadingText = h.HeaderReading;
            disk.RailStatText = h.RailStat;
        }

        foreach (var net in networkEntries)
        {
            if (snap.NetworkRates.TryGetValue(net.Key, out var h))
            {
                net.Rate?.RestoreHistory(h.FirstSamples, h.FirstLabel, h.FirstValue, h.SecondSamples, h.SecondLabel, h.SecondValue);
                net.RailStatText = h.RailStat;
            }
            if (snap.NetworkAddresses.TryGetValue(net.Key, out var ips) && ips.Length > 0)
            {
                networkAddresses[net.Key] = ips;
                RenderAddresses(net.Key, net);
            }
        }

        foreach (var gpu in gpuEntries)
        {
            if (!snap.Gpus.TryGetValue(gpu.Key, out var h)) continue;
            gpu.ReadingText = h.ReadingText;
            gpu.EngineBound = h.EngineBound;
            gpu.DedicatedUsedBytes = h.DedicatedUsedBytes;
            gpu.SharedUsedBytes = h.SharedUsedBytes;
            gpu.LocalUsedBytes = h.LocalUsedBytes;
            int valLen = Math.Min(gpu.Values.Length, h.Values.Length);
            for (int i = 0; i < valLen; i++) gpu.Values[i] = h.Values[i];
            int chartLen = Math.Min(gpu.Charts.Length, h.Charts.Length);
            for (int i = 0; i < chartLen; i++)
                gpu.Charts[i].RestoreHistory(h.Charts[i].Samples, h.Charts[i].Label);
        }

        foreach (var item in overviewRailItems)
        {
            if (snap.RailSparklines.TryGetValue(item.Key, out var r))
            {
                item.Sparkline.RestoreHistory(r.Samples, r.Inactive);
                item.StatText.Text = item.Key == "cpu"
                    ? FormatCpuRailStat()
                    : item.Key == "mem"
                        ? FormatMemoryRailStat()
                        : r.StatText;
            }
        }

        RenderMemoryKvCard();
        RefreshSelectedGpuKvCard();
        UpdateOverviewDetailHeader();
        telemetryDirty = false;
        return true;
    }

    private void InvalidateTelemetryHistory(Guid vmId) => telemetryHistory.Remove(vmId);

    private void RedrawOverviewCharts()
    {
        foreach (var chart in charts.Values) chart.Redraw();
        memoryChart.Redraw();
        foreach (var gpu in gpuEntries)
            foreach (var chart in gpu.Charts)
                chart.Redraw();
        foreach (var rate in diskRates.Values) rate.Redraw();
        foreach (var rate in networkRates.Values) rate.Redraw();
        foreach (var item in overviewRailItems) item.Sparkline.Redraw();
    }
}
