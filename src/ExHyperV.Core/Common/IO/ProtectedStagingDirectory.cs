using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ExHyperV.Tools;

/// <summary>
/// Creates protected temporary staging directories for elevated Core workflows (such as compiling
/// guest helpers or assembling Linux GPU-PV ISOs) so non-elevated same-user processes cannot
/// tamper with staged payloads via user-writable %TEMP%.
/// </summary>
internal static class ProtectedStagingDirectory
{
    private const string ProductDirectoryName = "ExHyperV";
    private const string StagingDirectoryName = "Staging";

    internal static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true)
            return true;
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static string Create(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return CreateCore(prefix, IsCurrentProcessElevated(), customRoot: null);
    }

    internal static string CreateCore(string prefix, bool elevated, string? customRoot)
    {
        string baseRoot = !string.IsNullOrWhiteSpace(customRoot)
            ? Path.GetFullPath(customRoot)
            : ResolveBaseRoot(elevated);

        string stagingRoot = Path.Combine(baseRoot, ProductDirectoryName, StagingDirectoryName);
        EnsureProtectedDirectoryChain(baseRoot, stagingRoot, elevated);

        string leaf = Path.Combine(stagingRoot, $"{prefix}-{Guid.NewGuid():N}");
        if (elevated)
            FileSystemAclExtensions.CreateDirectory(CreateAdminOnlySecurity(), leaf);
        else
            Directory.CreateDirectory(leaf);

        EnsureNoReparsePoint(leaf);
        if (elevated)
            VerifyNoNonAdminWriteAccess(leaf);
        return leaf;
    }

    internal static string ResolveBaseRoot(bool elevated)
    {
        if (elevated)
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(programData))
                throw new InvalidOperationException("Cannot resolve ProgramData for elevated staging directory.");
            string full = Path.GetFullPath(programData);
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (IsSameOrUnder(full, tempRoot))
                throw new UnauthorizedAccessException("Elevated staging root cannot reside under user temporary directory.");
            return full;
        }
        return Path.GetFullPath(Path.GetTempPath());
    }

    private static void EnsureProtectedDirectoryChain(string baseRoot, string targetDir, bool elevated)
    {
        EnsureNoReparseAncestors(baseRoot);
        string relative = Path.GetRelativePath(baseRoot, targetDir);
        string current = baseRoot;
        foreach (string segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current))
            {
                if (elevated)
                    FileSystemAclExtensions.CreateDirectory(CreateAdminOnlySecurity(), current);
                else
                    Directory.CreateDirectory(current);
            }
            EnsureNoReparsePoint(current);
            if (elevated)
            {
                var info = new DirectoryInfo(current);
                info.SetAccessControl(CreateAdminOnlySecurity());
                VerifyNoNonAdminWriteAccess(current);
            }
        }
    }

    private static DirectorySecurity CreateAdminOnlySecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    private static void VerifyNoNonAdminWriteAccess(string directoryPath)
    {
        var security = new DirectoryInfo(directoryPath).GetAccessControl(AccessControlSections.Access);
        if (!security.AreAccessRulesProtected)
            throw new UnauthorizedAccessException($"Staging directory ACL inheritance must be protected: {directoryPath}");
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if (rule.IdentityReference is not SecurityIdentifier sid)
                throw new UnauthorizedAccessException($"Unexpected non-SID ACE on staging directory: {directoryPath}");
            bool trusted = sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
            if (!trusted)
                throw new UnauthorizedAccessException($"Untrusted principal '{sid.Value}' has access to elevated staging directory: {directoryPath}");
        }
    }

    private static void EnsureNoReparseAncestors(string path)
    {
        string? current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current) || File.Exists(current))
                EnsureNoReparsePoint(current);
            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }
    }

    private static void EnsureNoReparsePoint(string path)
    {
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Reparse point is not allowed in staging path: {path}");
    }

    private static bool IsSameOrUnder(string candidate, string root)
    {
        string trimmedRoot = Path.TrimEndingDirectorySeparator(root);
        string trimmedCandidate = Path.TrimEndingDirectorySeparator(candidate);
        return trimmedCandidate.Equals(trimmedRoot, StringComparison.OrdinalIgnoreCase)
            || trimmedCandidate.StartsWith(trimmedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
