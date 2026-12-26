using System.Diagnostics;
using ExHyperV.Tools;
using System.Text.RegularExpressions;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Hosting;

/// <summary>
/// Enforces an optional host-side VM allowlist (--vm-allowlist / EXHYPERV_MCP_VM_ALLOWLIST)
/// so agents cannot inspect or mutate virtual machines outside the permitted scope.
/// </summary>
public sealed class VmScopeGuard
{
    public const int MaxPatternLength = 128;
    public const int MaxWildcardsPerPattern = 8;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private readonly HashSet<Guid> allowedIds;
    private readonly string[] allowedNamePatterns;
    private readonly Func<Guid, CancellationToken, Task<string?>> resolveVmName;

    private readonly VmScopeGuard? writeScope;
    public bool IsWriteRestricted => IsRestricted || writeScope is not null;
    public bool IsRestricted { get; }

    public VmScopeGuard(McpLaunchOptions launch, VmQueryService queryService)
        : this(launch.VmAllowlist, (vmId, ct) => QueryVmNameCoreAsync(queryService, vmId, ct), launch.VmWriteAllowlist)
    { }

    internal VmScopeGuard(
        IReadOnlyList<string>? rules,
        Func<Guid, CancellationToken, Task<string?>>? resolveVmName = null,
        IReadOnlyList<string>? writeRules = null)
    {
        if (writeRules is { Count: > 0 }) writeScope = new VmScopeGuard(writeRules, resolveVmName);
        allowedIds = [];
        var patterns = new List<string>();
        if (rules is { Count: > 0 })
        {
            foreach (string raw in rules)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string token = raw.Trim();
                if (Guid.TryParse(token, out Guid id) && id != Guid.Empty)
                {
                    allowedIds.Add(id);
                }
                else
                {
                    ValidateWildcardPattern(token);
                    patterns.Add(token);
                }
            }
        }
        allowedNamePatterns = patterns.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        IsRestricted = allowedIds.Count > 0 || allowedNamePatterns.Length > 0;
        this.resolveVmName = resolveVmName ?? ((_, _) => Task.FromResult<string?>(null));
    }

    public static VmScopeGuard Unrestricted { get; } = new((IReadOnlyList<string>?)null);

    public static void ValidateWildcardPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            throw new ArgumentException(L.Get("Err_InvalidWildcardPattern"));
        string trimmed = pattern.Trim();
        if (trimmed.Length > MaxPatternLength)
            throw new ArgumentException(L.Format("Err_WildcardPatternTooLong", MaxPatternLength));
        int stars = 0;
        foreach (char c in trimmed)
        {
            if (c == '*' && ++stars > MaxWildcardsPerPattern)
                throw new ArgumentException(L.Format("Err_WildcardTooComplex", MaxWildcardsPerPattern));
        }
    }

    public static bool MatchesWildcard(string candidate, string pattern)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrWhiteSpace(pattern))
            return false;
        string trimmed = pattern.Trim();
        if (!trimmed.Contains('*') && !trimmed.Contains('?'))
            return string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase);

        ValidateWildcardPattern(trimmed);
        string regex = "^" + Regex.Escape(trimmed).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(candidate, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    }

    public bool IsVmAllowed(Guid vmId, string? vmName)
    {
        if (!IsRestricted) return true;
        if (vmId != Guid.Empty && allowedIds.Contains(vmId)) return true;
        if (string.IsNullOrWhiteSpace(vmName)) return false;
        foreach (string pattern in allowedNamePatterns)
        {
            if (MatchesWildcard(vmName, pattern))
                return true;
        }
        return false;
    }

    internal async Task<bool> IsVmNameAllowedAsync(string? vmName, CancellationToken cancellationToken = default)
    {
        if (!IsRestricted) return true;
        if (string.IsNullOrWhiteSpace(vmName)) return false;
        string candidate = vmName.Trim();
        foreach (string pattern in allowedNamePatterns)
        {
            if (MatchesWildcard(candidate, pattern))
                return true;
        }
        foreach (Guid id in allowedIds)
        {
            string? resolved = await resolveVmName(id, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(resolved)
                && string.Equals(resolved.Trim(), candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public async Task DemandWriteAsync(Guid vmId, CancellationToken cancellationToken = default)
    {
        await DemandVmIdAsync(vmId, cancellationToken);
        if (writeScope != null) await writeScope.DemandVmIdAsync(vmId, cancellationToken);
    }

    public void DemandWriteName(string? name)
    {
        DemandVmName(name);
        writeScope?.DemandVmName(name);
    }

    internal async Task<HashSet<Guid>> WritableVmIdsAsync(IEnumerable<Guid> ids, CancellationToken token)
    {
        var readable = await AllowedVmIdsAsync(ids, token);
        return writeScope == null ? readable : await writeScope.AllowedVmIdsAsync(readable, token);
    }

    public async Task DemandVmIdAsync(Guid vmId, CancellationToken cancellationToken = default)
    {
        if (!IsRestricted) return;
        if (vmId == Guid.Empty)
            throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        if (!await IsVmAllowedAsync(vmId, cancellationToken))
            throw new UnauthorizedAccessException(L.Get("Scope_VmNotAllowed"));
    }

    internal async Task<bool> IsVmAllowedAsync(Guid vmId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsVmAllowed(vmId, null)) return true;
        if (vmId == Guid.Empty || allowedNamePatterns.Length == 0) return false;
        string? name = await resolveVmName(vmId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return IsVmAllowed(vmId, name);
    }

    internal async Task<HashSet<Guid>> AllowedVmIdsAsync(IEnumerable<Guid> vmIds, CancellationToken cancellationToken)
    {
        var allowed = new HashSet<Guid>();
        foreach (Guid vmId in vmIds.Distinct())
            if (await IsVmAllowedAsync(vmId, cancellationToken)) allowed.Add(vmId);
        return allowed;
    }

    public void DemandVmName(string? vmName)
    {
        if (!IsRestricted) return;
        if (string.IsNullOrWhiteSpace(vmName) || allowedNamePatterns.Length == 0)
            throw new UnauthorizedAccessException(L.Get("Scope_VmNameNotAllowed"));

        foreach (string pattern in allowedNamePatterns)
        {
            if (MatchesWildcard(vmName.Trim(), pattern))
                return;
        }
        throw new UnauthorizedAccessException(L.Get("Scope_VmNameNotAllowed"));
    }

    public IReadOnlyList<VmQueryRow> FilterRows(IReadOnlyList<VmQueryRow> rows)
    {
        if (!IsRestricted || rows.Count == 0) return rows;
        return rows.Where(row =>
        {
            Guid.TryParse(row.Key, out Guid rowId);
            string? vmName = row.Values.TryGetValue("Identity.Name", out var cell) && cell.HasValue
                ? cell.UntypedValue?.ToString()
                : null;
            return IsVmAllowed(rowId, vmName);
        }).ToArray();
    }

    private static async Task<string?> QueryVmNameCoreAsync(VmQueryService queryService, Guid vmId, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await queryService.QueryAsync(new VmQueryRequest([VmIdentityFields.Name], [vmId]), cancellationToken);
            if (!reply.HasData || reply.Data.VirtualMachines.Count == 0) return null;
            return reply.Data.VirtualMachines[0].Get(VmIdentityFields.Name)?.Value;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) CoreDiagnostics.Report("McpVmNameQueryFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }
}
