using System.ComponentModel;
using System.IO;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    internal static Task<IReadOnlyList<string>> CleanupCreatedPathsAsync(IEnumerable<string> paths)
        => CleanupCreatedPathsAsync(paths, null);

    internal static async Task<IReadOnlyList<string>> CleanupCreatedPathsAsync(IEnumerable<string> paths,
        IDictionary<string, VmImportOwnedPath>? identities)
    {
        var remaining = new List<string>();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length))
        {
            bool removed = false;
            bool aborted = false;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (identities != null && identities.TryGetValue(path, out var expected))
                    {
                        VmPurgeFileSafety.DeleteOwnedPath(path, expected.Identity, expected.Directory);
                        identities.Remove(path);
                        removed = true;
                        break;
                    }
                    VmPurgeFileSafety.EnsureNoReparse(path);
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.Directory) != 0) Directory.Delete(path, recursive: false);
                    else File.Delete(path);
                    // A subsequent importer may claim the path as soon as our delete succeeds.
                    removed = true;
                    break;
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException
                    or Win32Exception { NativeErrorCode: 2 or 3 })
                {
                    if (IsImportPathMissing(path))
                    {
                        identities?.Remove(path);
                        removed = true;
                    }
                    break;
                }
                catch (Win32Exception error) when (identities != null && attempt < 5 && error.NativeErrorCode is 32 or 33)
                {
                    await Task.Delay(250);
                }
                catch (Exception error)
                {
                    CoreDiagnostics.Report("ImportCleanupAttemptFailed", error: error);
                    if (identities != null) { aborted = true; break; }
                    if (attempt < 5) await Task.Delay(250);
                }
            }
            if (!removed || aborted) remaining.Add(path);
        }
        return remaining.AsReadOnly();
    }

    private static async Task CleanupFailedImportAsync(VmImportSession session)
    {
        await CleanupSessionAsync(session);
    }

    internal static async Task CleanupSessionAsync(VmImportSession session)
    {
        if (session.CleanupGuard.IsBlocked && !await session.CleanupGuard.TryResolveAsync())
        {
            RecordDeferredImportCleanup(session);
            return;
        }
        if (!session.IsRealized && !string.IsNullOrWhiteSpace(session.PlannedSystemPath))
        {
            try
            {
                if (!await DestroyPlannedSystemAsync(session))
                    throw new InvalidOperationException(SR.VmImport_PlannedSystemStillExists);
            }
            catch (Exception ex)
            {
                if (session.OperationStateUnknown) RecordDeferredImportCleanup(session);
                else
                {
                    session.CleanupState = VmImportCleanupState.Failed;
                    session.CleanupError = SR.VmImport_PlannedSystemCleanupFailed(ex.Message);
                    session.CleanupFailure = ApiFailure.From(ex);
                    RefreshRetainedImportPaths(session);
                }
                return;
            }
        }
        session.PlannedSystemPath = string.Empty;
        if (!session.IsRealized)
        {
            var remaining = await CleanupCreatedPathsAsync(session.OwnedCreatedPaths, session.OwnedPathIdentities);
            session.OwnedCreatedPaths.Clear();
            session.OwnedCreatedPaths.AddRange(remaining);
        }
        else
        {
            session.OwnedCreatedPaths.Clear();
            session.OwnedPathIdentities.Clear();
        }
        if (session.ConfigurationStagingRoot is string config && IsImportPathMissing(config)) session.ConfigurationStagingRoot = null;
        if (session.DiskStagingRoot is string disk && IsImportPathMissing(disk)) session.DiskStagingRoot = null;
        if (session.OwnsTemporaryRoot && session.TemporaryRoot is string temp && IsImportPathMissing(temp)) session.TemporaryRoot = null;
        RefreshRetainedImportPaths(session);
        // 共享解压根由批次持有，不属于单机会话释放范围。
        bool failed = session.OwnedCreatedPaths.Count > 0 || session.ConfigurationStagingRoot != null
            || session.DiskStagingRoot != null || (session.OwnsTemporaryRoot && session.TemporaryRoot != null);
        session.CleanupState = failed ? VmImportCleanupState.Failed : VmImportCleanupState.Completed;
        session.CleanupError = failed ? SR.VmImport_WorkingFilesRetained : null;
        session.CleanupFailure = failed ? new(ApiErrorKind.CleanupRequired, -1, ApiErrorSource.None, session.CleanupError!) : null;
    }

    private static void RecordDeferredImportCleanup(VmImportSession session)
    {
        session.CleanupState = VmImportCleanupState.Deferred;
        session.CleanupError = SR.VmImport_TaskOrPlannedRemovalUnconfirmed;
        session.CleanupFailure = new(ApiErrorKind.OutcomeUnknown, -1, ApiErrorSource.None, session.CleanupError);
        RefreshRetainedImportPaths(session);
    }

    internal static void RefreshRetainedImportPaths(VmImportSession session)
    {
        session.RetainedPaths = Array.AsReadOnly(new[] { session.TemporaryRoot,
                session.ConfigurationStagingRoot, session.DiskStagingRoot }
            .Concat(session.IsRealized ? Enumerable.Empty<string>() : session.OwnedCreatedPaths)
            .Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!)
            .Where(path => !IsImportPathMissing(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static VmImportResult GetImportResult(VmImportSession session, bool success, string? error = null)
        => new(success, session.PlannedGuid == Guid.Empty ? null : session.PlannedGuid,
            session.IsRealized, session.OperationStateUnknown, session.CleanupState,
            session.RetainedPaths, error, session.CleanupError) { CleanupFailure = session.CleanupFailure };

    internal static bool IsImportPathMissing(string path)
    {
        try
        {
            VmPurgeFileSafety.EnsureNoReparseAncestors(path);
            File.GetAttributes(path);
            return false;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch { return false; }
    }
}
