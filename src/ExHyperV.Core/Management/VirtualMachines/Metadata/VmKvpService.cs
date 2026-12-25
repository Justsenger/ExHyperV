using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>Hyper-V 来宾可见数据交换（KVP）三类键值池快照。</summary>
internal sealed record VmKvpExchangeSnapshot(
    Guid VmId,
    bool Enabled,
    Dictionary<string, string> Intrinsic,
    Dictionary<string, string> Guest,
    Dictionary<string, string> Host);

/// <summary>基于 Core WMI 管线与跨进程写锁读写 Hyper-V 来宾可见 KVP 数据池（Source = 0 / Intrinsic / Guest）。</summary>
internal static class VmKvpService
{
    private const string ExchangeComponentClass = "Msvm_KvpExchangeComponent";
    private const string SettingComponentClass = "Msvm_KvpExchangeComponentSettingData";
    private const string ItemClass = "Msvm_KvpExchangeDataItem";

    public static async Task<ApiResponse<VmKvpExchangeSnapshot>> ReadAsync(Guid vmId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (vmId == Guid.Empty)
            return ApiResponse<VmKvpExchangeSnapshot>.Fail(SR.Err_InvalidVmGuid, kind: ApiErrorKind.InvalidArgument);

        var vmPath = await QueryVmPathAsync(vmId).ConfigureAwait(false);
        if (!vmPath.HasData || string.IsNullOrWhiteSpace(vmPath.Data))
            return ApiResponse<VmKvpExchangeSnapshot>.Fail(
                vmPath.Success ? SR.Err_NotFound : vmPath.Error,
                vmPath.Code, vmPath.ErrorSource, vmPath.Exception,
                vmPath.Success ? ApiErrorKind.NotFound : vmPath.ErrorKind);

        bool enabled = false;
        var intrinsic = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var guest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var host = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var exchange = await WmiApi.QueryAsync(
            $"ASSOCIATORS OF {{{vmPath.Data}}} WHERE ResultClass = {ExchangeComponentClass}",
            row => (
                EnabledState: row["EnabledState"] is ushort state ? state : (ushort)0,
                IntrinsicItems: row["GuestIntrinsicExchangeItems"] as string[] ?? [],
                GuestItems: row["GuestExchangeItems"] as string[] ?? [])).ConfigureAwait(false);
        if (!exchange.Success)
            return ApiResponse<VmKvpExchangeSnapshot>.Fail(exchange.Error, exchange.Code, exchange.ErrorSource, exchange.Exception, exchange.ErrorKind);

        foreach (var comp in exchange.Data ?? [])
        {
            if (comp.EnabledState == 2) enabled = true;
            ParseExchangeItems(comp.IntrinsicItems, intrinsic);
            ParseExchangeItems(comp.GuestItems, guest);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var hostPool = await ReadHostPoolAsync(vmId).ConfigureAwait(false);
        if (!hostPool.Success)
            return ApiResponse<VmKvpExchangeSnapshot>.Fail(hostPool.Error, hostPool.Code, hostPool.ErrorSource, hostPool.Exception, hostPool.ErrorKind);
        foreach (var pair in hostPool.Data ?? [])
            host[pair.Key] = pair.Value;

        return ApiResponse<VmKvpExchangeSnapshot>.Ok(new VmKvpExchangeSnapshot(vmId, enabled, intrinsic, guest, host));
    }

    public static async Task<ApiResponse<int>> SetHostItemsAsync(
        Guid vmId,
        IReadOnlyDictionary<string, string> items,
        CancellationToken cancellationToken = default)
    {
        if (vmId == Guid.Empty)
            return ApiResponse<int>.Fail(SR.Err_InvalidVmGuid, kind: ApiErrorKind.InvalidArgument);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return ApiResponse<int>.Ok(0);

        int count = 0;
        var response = await VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var vmPath = await QueryVmPathAsync(vmId).ConfigureAwait(false);
            if (!vmPath.HasData || string.IsNullOrWhiteSpace(vmPath.Data))
                return ApiResponse.Fail(
                    vmPath.Success ? SR.Err_NotFound : vmPath.Error,
                    vmPath.Code, vmPath.ErrorSource, vmPath.Exception,
                    vmPath.Success ? ApiErrorKind.NotFound : vmPath.ErrorKind);

            var existingHost = await ReadHostPoolAsync(vmId).ConfigureAwait(false);
            if (!existingHost.HasData)
                return ApiResponse.Fail(existingHost.Error, existingHost.Code, existingHost.ErrorSource, existingHost.Exception, existingHost.ErrorKind);

            var toAdd = new List<string>();
            var toModify = new List<string>();
            try
            {
                foreach (var (key, value) in items)
                {
                    string xml = SerializeExchangeItem(key, value ?? string.Empty);
                    if (existingHost.Data.ContainsKey(key)) toModify.Add(xml);
                    else toAdd.Add(xml);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or XmlException)
            {
                return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.InvalidArgument);
            }

            if (toAdd.Count > 0)
            {
                var addResult = await InvokeKvpMethodAsync(vmPath.Data, "AddKvpItems", toAdd.ToArray()).ConfigureAwait(false);
                if (!addResult.Success)
                    return addResult;
            }

            if (toModify.Count > 0)
            {
                var modResult = await InvokeKvpMethodAsync(vmPath.Data, "ModifyKvpItems", toModify.ToArray()).ConfigureAwait(false);
                if (!modResult.Success)
                    return modResult;
            }

            count = toAdd.Count + toModify.Count;
            return ApiResponse.Ok();
        }).ConfigureAwait(false);

        return response.Success
            ? ApiResponse<int>.Ok(count)
            : ApiResponse<int>.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind);
    }

    public static async Task<ApiResponse<int>> RemoveHostItemsAsync(
        Guid vmId,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken = default)
    {
        if (vmId == Guid.Empty)
            return ApiResponse<int>.Fail(SR.Err_InvalidVmGuid, kind: ApiErrorKind.InvalidArgument);
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
            return ApiResponse<int>.Ok(0);

        int count = 0;
        var response = await VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var vmPath = await QueryVmPathAsync(vmId).ConfigureAwait(false);
            if (!vmPath.HasData || string.IsNullOrWhiteSpace(vmPath.Data))
                return ApiResponse.Fail(
                    vmPath.Success ? SR.Err_NotFound : vmPath.Error,
                    vmPath.Code, vmPath.ErrorSource, vmPath.Exception,
                    vmPath.Success ? ApiErrorKind.NotFound : vmPath.ErrorKind);

            var existingHost = await ReadHostPoolAsync(vmId).ConfigureAwait(false);
            if (!existingHost.HasData)
                return ApiResponse.Fail(existingHost.Error, existingHost.Code, existingHost.ErrorSource, existingHost.Exception, existingHost.ErrorKind);

            var toRemove = new List<string>();
            try
            {
                foreach (string key in keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (existingHost.Data.TryGetValue(key, out string? existingValue))
                        toRemove.Add(SerializeExchangeItem(key, existingValue));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or XmlException)
            {
                return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.InvalidArgument);
            }

            if (toRemove.Count == 0)
                return ApiResponse.Ok();

            var removeResult = await InvokeKvpMethodAsync(vmPath.Data, "RemoveKvpItems", toRemove.ToArray()).ConfigureAwait(false);
            if (!removeResult.Success)
                return removeResult;

            count = toRemove.Count;
            return ApiResponse.Ok();
        }).ConfigureAwait(false);

        return response.Success
            ? ApiResponse<int>.Ok(count)
            : ApiResponse<int>.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind);
    }

    private static Task<ApiResponse<string>> QueryVmPathAsync(Guid vmId)
        => WmiApi.QueryFirstAsync(
            $"SELECT * FROM Msvm_ComputerSystem WHERE Name = '{vmId:D}'",
            row => row.Path.Path);

    private static async Task<ApiResponse<Dictionary<string, string>>> ReadHostPoolAsync(Guid vmId)
    {
        var host = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var settings = await WmiApi.QueryFirstAsync(
            $"SELECT InstanceID FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemIdentifier = '{vmId:D}' AND VirtualSystemType = 'Microsoft:Hyper-V:System:Realized'",
            row => row.Path.Path).ConfigureAwait(false);
        if (!settings.Success)
            return ApiResponse<Dictionary<string, string>>.Fail(settings.Error, settings.Code, settings.ErrorSource, settings.Exception, settings.ErrorKind);
        if (string.IsNullOrWhiteSpace(settings.Data))
            return ApiResponse<Dictionary<string, string>>.Ok(host);

        var components = await WmiApi.QueryAsync(
            $"ASSOCIATORS OF {{{settings.Data}}} WHERE ResultClass = {SettingComponentClass}",
            row => row["HostExchangeItems"] as string[] ?? []).ConfigureAwait(false);
        if (!components.Success)
            return ApiResponse<Dictionary<string, string>>.Fail(components.Error, components.Code, components.ErrorSource, components.Exception, components.ErrorKind);

        foreach (string[] items in components.Data ?? [])
            ParseExchangeItems(items, host);
        return ApiResponse<Dictionary<string, string>>.Ok(host);
    }

    private static Task<ApiResponse> InvokeKvpMethodAsync(string targetSystemPath, string methodName, string[] items)
        => WmiApi.InvokeAsync(
            "SELECT * FROM Msvm_VirtualSystemManagementService",
            methodName,
            parameters =>
            {
                parameters["TargetSystem"] = targetSystemPath;
                parameters["DataItems"] = items;
            });

    internal static void ParseExchangeItems(IEnumerable<string>? xmlItems, Dictionary<string, string> target)
    {
        if (xmlItems is null) return;
        foreach (string xml in xmlItems)
        {
            if (string.IsNullOrWhiteSpace(xml)) continue;
            try
            {
                using var text = new StringReader(xml);
                using var reader = new XmlTextReader(text)
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    Normalization = false
                };
                XElement instance = XElement.Load(reader);
                string? name = null;
                string? data = null;
                foreach (var prop in instance.Descendants("PROPERTY"))
                {
                    string? propName = prop.Attribute("NAME")?.Value;
                    string? value = prop.Element("VALUE")?.Value;
                    if (string.Equals(propName, "Name", StringComparison.OrdinalIgnoreCase)) name = value;
                    else if (string.Equals(propName, "Data", StringComparison.OrdinalIgnoreCase)) data = value ?? string.Empty;
                }
                if (!string.IsNullOrEmpty(name))
                    target[name] = data ?? string.Empty;
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("GuestKvpRecordParseFailed", TraceEventType.Verbose, error: ex);
                // Ignore malformed individual KVP XML records reported by guest agents.
            }
        }
    }

    internal static string SerializeExchangeItem(string key, string value, ushort source = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        XmlConvert.VerifyXmlChars(key);
        XmlConvert.VerifyXmlChars(value);
        var instance = new XElement("INSTANCE", new XAttribute("CLASSNAME", ItemClass),
            Property("Name", "string", key),
            Property("Data", "string", value),
            Property("Source", "uint16", source.ToString(CultureInfo.InvariantCulture)));
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize
        }))
        {
            instance.WriteTo(writer);
        }
        return output.ToString();

        static XElement Property(string name, string type, string contents) => new("PROPERTY",
            new XAttribute("NAME", name),
            new XAttribute("TYPE", type),
            new XElement("VALUE", contents));
    }
}
