using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ExHyperV.Models;
using ExHyperV.Tools;
using ExHyperV.Vmcx;

namespace ExHyperV.Services;

/// <summary>
/// 将按需读取的 VMCX 文档节点投影为标准 VmQueryValue，与常规 WMI 查询字段共用同一返回模型。
/// </summary>
internal static class VmVmcxQueryProjector
{
    internal static VmQueryValue ProjectScalar(
        VmQueryField field,
        VmcxDocument? document,
        DateTimeOffset observedAt,
        string? documentError = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (document is null)
            return field.Make(VmQueryValueState.Unavailable, null, observedAt, documentError ?? SR.GpuRepair_VmcxNotFound);

        if (!VmcxPathResolver.TryResolve(document.Entries, field.Property, out string? concretePath, out string? resolveError))
            return field.Make(VmQueryValueState.Unavailable, null, observedAt, resolveError);

        var matches = document.Find(concretePath!);
        if (matches.Count == 0)
            return field.Make(VmQueryValueState.Unavailable, null, observedAt);
        if (matches.Count > 1)
            return field.Make(VmQueryValueState.Ambiguous, null, observedAt, SR.Query_AmbiguousConfigRecords);

        var entry = matches[0];
        if (entry.Value is null)
            return field.Make(VmQueryValueState.Failed, null, observedAt, $"VMCX node '{concretePath}' is a container, not a scalar value.");

        try
        {
            object raw = ExtractNativeObject(entry.Value);
            object? converted = ConvertToTargetType(raw, field.ValueType, field.ConvertValue);
            return field.Make(VmQueryValueState.Available, converted, observedAt);
        }
        catch (Exception error)
        {
            return field.Make(VmQueryValueState.Failed, null, observedAt, SR.Query_FieldConversionFailed + error.Message);
        }
    }

    private static object ExtractNativeObject(VmcxValue value) => value.Type switch
    {
        VmcxValueType.Boolean => value.GetBoolean(),
        VmcxValueType.Integer => value.GetInteger(),
        VmcxValueType.UnsignedInteger => value.GetUnsignedInteger(),
        VmcxValueType.Double => value.GetDouble(),
        VmcxValueType.String => value.GetString(),
        VmcxValueType.Raw => value.GetRaw(),
        _ => value.Text
    };

    private static object? ConvertToTargetType(object raw, Type targetType, Func<object, object?>? customConverter)
    {
        if (customConverter is not null)
            return customConverter(raw);

        Type unwrapped = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (unwrapped.IsInstanceOfType(raw))
            return raw;
        if (unwrapped.IsEnum)
            return Enum.ToObject(unwrapped, Convert.ChangeType(raw, Enum.GetUnderlyingType(unwrapped), CultureInfo.InvariantCulture));
        if (unwrapped == typeof(byte[]) && raw is string base64)
            return Convert.FromBase64String(base64);
        return Convert.ChangeType(raw, unwrapped, CultureInfo.InvariantCulture);
    }
}

internal sealed partial class VmQueryEngine
{
    internal const string VmcxSourceName = "Vmcx";

    private readonly ConcurrentDictionary<Guid, Lazy<Task<(VmcxDocument? Document, DateTimeOffset Time, VmQueryValueState State, string? Error)>>> _vmcxSnapshots = new();

    /// <summary>
    /// 按需读取并缓存单台虚拟机的 .vmcx 文档快照；仅在请求包含 Source == "Vmcx" 的已验证字段时调用。
    /// 同一请求内的多个 .vmcx 字段共享同一次 VmDataStore 快照读取，未请求时零文件 I/O。
    /// </summary>
    internal async Task<VmQueryValue> ProjectVmcxScalarAsync(Guid vmId, VmQueryField field)
    {
        var snapshot = await _vmcxSnapshots.GetOrAdd(
            vmId,
            id => new Lazy<Task<(VmcxDocument?, DateTimeOffset, VmQueryValueState, string?)>>(
                () => ReadVmcxDocumentSnapshotAsync(id),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value.ConfigureAwait(false);

        if (snapshot.Document is null)
            return field.Make(snapshot.State, null, snapshot.Time, snapshot.Error);

        return VmVmcxQueryProjector.ProjectScalar(field, snapshot.Document, snapshot.Time);
    }

    private async Task<(VmcxDocument? Document, DateTimeOffset Time, VmQueryValueState State, string? Error)> ReadVmcxDocumentSnapshotAsync(Guid vmId)
    {
        await _domainGate.WaitAsync(token).ConfigureAwait(false);
        var watch = Stopwatch.StartNew();
        try
        {
            token.ThrowIfCancellationRequested();
            var pathValue = VmFilePath(vmId, VmIdentityFields.ConfigurationFilePath);
            if (pathValue.State != VmQueryValueState.Available || pathValue is not VmQueryValue<string> { Value: { Length: > 0 } filePath })
                return (null, DateTimeOffset.UtcNow, pathValue.State, pathValue.Error);

            if (!File.Exists(filePath))
                return (null, DateTimeOffset.UtcNow, VmQueryValueState.Unavailable, SR.GpuRepair_VmcxNotFound);

            var document = await Task.Run(() => VmcxDocument.Read(filePath), token).ConfigureAwait(false);
            return (document, DateTimeOffset.UtcNow, VmQueryValueState.Available, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return (null, DateTimeOffset.UtcNow, VmQueryValueState.Failed, error.Message);
        }
        finally
        {
            _timings.Enqueue(new("Vmcx:" + vmId.ToString("D"), watch.Elapsed));
            _domainGate.Release();
        }
    }
}
