using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    public partial class VmGpuService
    {
        internal static bool ShouldSkipHostVendorProgramSubtree(
            string folderRelativePath,
            string subDirectoryRelativePath)
        {
            string normFolder = folderRelativePath
                .Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);
            string normSub = subDirectoryRelativePath
                .Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);

            // Guest ProgramData\NVIDIA Corporation\Drs is owned exclusively by offline Drs directory preparation
            // and guest NVAPI runtime; host nvtopps holds live host telemetry logs that do not belong in the guest.
            if (normFolder.Equals(@"ProgramData\NVIDIA Corporation", StringComparison.OrdinalIgnoreCase) &&
                (normSub.Equals("Drs", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"Drs\", StringComparison.OrdinalIgnoreCase) ||
                 normSub.Equals("nvtopps", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"nvtopps\", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            // Exclude host Intel Graphics Command Center service logs (GCC) and host installer logs (GFXInstaller)
            // while preserving clean application gaming profiles (AGS).
            if (normFolder.Equals(@"ProgramData\Intel", StringComparison.OrdinalIgnoreCase) &&
                (normSub.Equals("GCC", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"GCC\", StringComparison.OrdinalIgnoreCase) ||
                 normSub.Equals("GFXInstaller", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"GFXInstaller\", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
        }

        internal void PromoteBoundFile(
            GuestVolumeFiles volume,
            GpuDeploymentFileOperations files,
            string guestRoot,
            GpuBoundFilePromotion bound,
            GuestWindowsCapabilities? guestCapabilities = null,
            ConcurrentQueue<string>? warnings = null)
        {
            var context = new WindowsSyncContext(volume, files, warnings);
            LinkSingleFile(
                context,
                bound.PackagePlan,
                guestRoot,
                bound.Rule.SourceName,
                bound.Rule.TargetName,
                bound.Rule.TargetSubDir,
                bound.Rule.Mode,
                bound.Rule.PreferredPackageNames,
                bound.Rule.RequirePreferredPackage,
                bound.Rule.AllowAbsentInPackage,
                guestCapabilities,
                bound.Rule.UsePhysicalCopy);
        }

        private static void LinkSingleFile(
            WindowsSyncContext context,
            GpuDriverPackagePlan? activePlan,
            string assignedDriveLetter,
            string sourceName,
            string targetName,
            string targetSubDir,
            GpuFilePromotionMode promotionMode = GpuFilePromotionMode.PreserveExisting,
            IReadOnlyCollection<string>? preferredPackageNames = null,
            bool requirePreferredPackage = false,
            bool allowAbsentInPackage = false,
            GuestWindowsCapabilities? guestCapabilities = null,
            bool usePhysicalCopy = false)
        {
            try
            {
                string guestRepo = Path.Combine(assignedDriveLetter, "Windows", "System32", "HostDriverStore", "FileRepository");
                string hostDestDir = Path.Combine(assignedDriveLetter, "Windows", targetSubDir);
                string hostLinkPath = ResolveGuestPromotionTarget(hostDestDir, targetName);

                IReadOnlyCollection<string>? effectivePackageNames =
                    preferredPackageNames ?? activePlan?.PackageNames;
                bool allowRepositoryFallback = activePlan == null && !requirePreferredPackage;

                var foundFiles = FindDriverSourceFiles(
                    context.Volume,
                    guestRepo,
                    sourceName,
                    effectivePackageNames,
                    allowRepositoryFallback);
                if (foundFiles.Count == 0)
                {
                    if (!allowAbsentInPackage &&
                        (promotionMode != GpuFilePromotionMode.PreserveExisting || requirePreferredPackage))
                    {
                        string warning = $"[GPU Link] Required promotion source not found: {sourceName}.";
                        CoreDiagnostics.Report("PromotionSourceMissing");
                        context.Warnings?.Enqueue(warning);
                    }
                    return;
                }
                if (foundFiles.Count > 1)
                {
                    string warning = $"[GPU Link] Promotion source is ambiguous: {sourceName}.";
                    CoreDiagnostics.Report("PromotionSourceAmbiguous");
                    context.Warnings?.Enqueue(warning);
                    return;
                }

                FileInfo sourceFile = foundFiles[0];
                string hostSourceFile = sourceFile.FullName;
                string relativeSourcePath = Path.GetRelativePath(
                    Path.GetFullPath(assignedDriveLetter),
                    Path.GetFullPath(hostSourceFile));

                if (Path.IsPathRooted(relativeSourcePath) ||
                    relativeSourcePath.Equals("..", StringComparison.Ordinal) ||
                    relativeSourcePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    throw new IOException($"Driver source is outside the mounted guest volume: {hostSourceFile}");
                }

                string guestInternalTarget = Path.Combine(@"C:\", relativeSourcePath);

                string hostLinkDirectory = Path.GetDirectoryName(hostLinkPath)
                    ?? throw new IOException($"Invalid driver promotion target: {targetName}");
                using var parents = context.Volume.PinDirectory(hostLinkDirectory, create: true);
                using var sourceParents = context.Volume.PinDirectory(sourceFile.DirectoryName!);
                using var sourcePin = context.Volume.PinFile(hostSourceFile);
                if (guestCapabilities != null &&
                    !guestCapabilities.MatchesTargetSubDirBinaryArchitecture(targetSubDir, hostSourceFile))
                {
                    string warning = $"[GPU Link] Skipped architecture-mismatched promotion source ({sourceName} -> {targetSubDir}\\{targetName}).";
                    CoreDiagnostics.Report("PromotionSourceArchitectureMismatch");
                    context.Warnings?.Enqueue(warning);
                    return;
                }
                if (targetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) ||
                    targetSubDir.Contains("SyChpe32", StringComparison.OrdinalIgnoreCase) ||
                    targetSubDir.Contains("SysWOW64", StringComparison.OrdinalIgnoreCase))
                {
                    context.Files.PrepareDirectory(hostDestDir);
                }

                bool isReparsePoint = false;
                bool targetPathExists = false;
                bool targetIsDirectory = false;
                try
                {
                    FileAttributes targetAttrs = File.GetAttributes(hostLinkPath);
                    isReparsePoint = targetAttrs.HasFlag(FileAttributes.ReparsePoint);
                    targetIsDirectory = targetAttrs.HasFlag(FileAttributes.Directory);
                    targetPathExists = true;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception diagnosticError) { CoreDiagnostics.Report("LinkAttributesReadFailed", error: diagnosticError); }

                if (isReparsePoint)
                {
                    if (targetIsDirectory)
                        throw new GuestVolumeBoundaryException(SR.Gpu_TargetUnverifiedDirectoryReparse(hostLinkPath));
                    string? existingLinkTarget = null;
                    try { existingLinkTarget = new FileInfo(hostLinkPath).LinkTarget; }
                    catch { existingLinkTarget = null; }
                    if (!usePhysicalCopy && string.Equals(existingLinkTarget, guestInternalTarget, StringComparison.OrdinalIgnoreCase)) return;
                    if (!IsConfirmedHostDriverLinkTarget(hostLinkPath, existingLinkTarget, assignedDriveLetter))
                        throw new GuestVolumeBoundaryException(SR.Gpu_TargetUnverifiedReparsePoint(hostLinkPath));
                }

                if (targetPathExists)
                {
                    if (targetIsDirectory)
                    {
                        string warning = $"[GPU Link] Refusing to replace directory {hostLinkPath}.";
                        CoreDiagnostics.Report("PromotionTargetIsDirectory");
                        context.Warnings?.Enqueue(warning);
                        return;
                    }

                    // 升级既有虚拟机时，只要目标改走实体拷贝且当前仍为已确认的 HostDriverStore 符号链接，必须迁移为只读实体副本。
                    bool shouldReplace = (isReparsePoint && usePhysicalCopy) || promotionMode switch
                    {
                        GpuFilePromotionMode.Overwrite => true,
                        GpuFilePromotionMode.WhenNewer => IsSourceNewerThanDestination(
                            sourceFile,
                            hostLinkPath,
                            isReparsePoint,
                            assignedDriveLetter),
                        _ => isReparsePoint
                    };

                    if (!shouldReplace) return;
                }

                if (usePhysicalCopy)
                    context.Files.ReplaceWithCopy(hostSourceFile, hostLinkPath, targetPathExists, readOnly: true);
                else
                    context.Files.ReplaceWithLink(hostLinkPath, guestInternalTarget, targetPathExists);
            }
            catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
            {
                string warning = $"[GPU Link] {sourceName}: {ex.Message}";
                CoreDiagnostics.Report("LinkPromotionFailed", error: ex);
                context.Warnings?.Enqueue(warning);
            }
        }

        private static bool IsLocalDriveRoot(string? root) =>
            root is { Length: 3 } && char.IsAsciiLetter(root[0]) && root[1] == ':' && root[2] == '\\';

        internal static bool IsConfirmedHostDriverLinkTarget(string hostLinkPath, string? linkTarget, string guestRoot)
        {
            if (string.IsNullOrWhiteSpace(linkTarget)) return false;

            string normalized = linkTarget.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            string fullGuestRoot = Path.GetFullPath(guestRoot);
            string hostDriverStoreRoot = Path.GetFullPath(
                    Path.Combine(fullGuestRoot, "Windows", "System32", "HostDriverStore"))
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            string resolved;
            if (Path.IsPathFullyQualified(normalized))
            {
                // 仅允许标准本地盘符根（如 C:\），严禁 UNC 路径（\\server\share\...）或设备路径绕过溯源校验。
                string? targetRoot = Path.GetPathRoot(normalized);
                if (!IsLocalDriveRoot(targetRoot)) return false;
                string relativeToDrive = Path.GetRelativePath(targetRoot!, normalized);
                if (Path.IsPathRooted(relativeToDrive) ||
                    relativeToDrive.Equals("..", StringComparison.Ordinal) ||
                    relativeToDrive.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    return false;
                }
                resolved = Path.GetFullPath(Path.Combine(fullGuestRoot, relativeToDrive));
            }
            else if (!Path.IsPathRooted(normalized))
            {
                string linkDir = Path.GetDirectoryName(hostLinkPath) ?? fullGuestRoot;
                resolved = Path.GetFullPath(Path.Combine(linkDir, normalized));
            }
            else
            {
                return false;
            }

            return resolved.StartsWith(hostDriverStoreRoot, StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveGuestPromotionTarget(string destinationRoot, string targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName))
                throw new IOException("Driver promotion target is empty.");

            string normalizedTarget = targetName.Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalizedTarget))
                throw new IOException($"Driver promotion target must be relative: {targetName}");

            string[] targetParts = normalizedTarget.Split(
                Path.DirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries);
            if (targetParts.Length == 0 ||
                targetParts.Any(part => part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            {
                throw new IOException($"Invalid driver promotion target: {targetName}");
            }

            string fullRoot = Path.GetFullPath(destinationRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(targetParts)));
            if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Driver promotion target escapes the guest directory: {targetName}");

            return fullTarget;
        }

        private static List<FileInfo> FindDriverSourceFiles(
            GuestVolumeFiles volume,
            string guestRepo,
            string sourceName,
            IReadOnlyCollection<string>? preferredPackageNames,
            bool allowRepositoryFallback = true)
        {
            if (!Directory.Exists(guestRepo) || string.IsNullOrWhiteSpace(sourceName)) return new List<FileInfo>();

            string normalizedSource = sourceName.Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            while (normalizedSource.StartsWith(@".\", StringComparison.Ordinal))
                normalizedSource = normalizedSource[2..];
            if (Path.IsPathRooted(normalizedSource))
                throw new IOException($"Driver source must be relative to FileRepository: {sourceName}");

            string[] sourceParts = normalizedSource.Split(
                Path.DirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries);
            if (sourceParts.Length == 0 || sourceParts.Any(part => part is "." or ".."))
                throw new IOException($"Invalid DriverStore source path: {sourceName}");

            using var repository = volume.PinDirectory(guestRepo);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = sourceParts.Length == 1,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            };
            var matches = new List<FileInfo>();

            void SearchPackageDirectories(IEnumerable<string> packageDirectories)
            {
                string relativeDirectory = Path.GetDirectoryName(normalizedSource) ?? string.Empty;
                string filePattern = Path.GetFileName(normalizedSource);

                foreach (string packageDirectory in packageDirectories)
                {
                    try
                    {
                        string searchRoot = Path.Combine(packageDirectory, relativeDirectory);
                        if (!Directory.Exists(searchRoot)) continue;
                        using var directory = volume.PinDirectory(searchRoot);
                        matches.AddRange(new DirectoryInfo(searchRoot).GetFiles(filePattern, options));
                    }
                    catch (UnauthorizedAccessException ex) { CoreDiagnostics.Report("PromotionSourceAccessDenied", error: ex); }
                    catch (DirectoryNotFoundException) { }
                }
            }

            if (preferredPackageNames != null && preferredPackageNames.Count > 0)
            {
                var preferredDirectories = preferredPackageNames
                    .Where(name => !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name)
                    .Select(name => Path.Combine(guestRepo, name));
                SearchPackageDirectories(preferredDirectories);
            }

            if (matches.Count == 0 && allowRepositoryFallback)
            {
                if (sourceParts.Length > 1)
                    SearchPackageDirectories(Directory.EnumerateDirectories(guestRepo, "*", SearchOption.TopDirectoryOnly));
                else
                    matches.AddRange(new DirectoryInfo(guestRepo).GetFiles(normalizedSource, options));
            }

            return matches
                .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool IsSourceNewerThanDestination(
            FileInfo sourceFile,
            string destinationPath,
            bool destinationIsReparsePoint,
            string assignedDriveLetter)
        {
            try
            {
                string timestampPath = destinationPath;
                if (destinationIsReparsePoint)
                {
                    string? linkTarget = new FileInfo(destinationPath).LinkTarget;
                    if (string.IsNullOrWhiteSpace(linkTarget)) return true;

                    if (Path.IsPathFullyQualified(linkTarget))
                    {
                        string? targetRoot = Path.GetPathRoot(linkTarget);
                        if (!IsLocalDriveRoot(targetRoot)) return true;
                        string relativeTarget = Path.GetRelativePath(targetRoot!, linkTarget);
                        timestampPath = Path.Combine(assignedDriveLetter, relativeTarget);
                    }
                    else
                    {
                        timestampPath = Path.GetFullPath(
                            Path.Combine(Path.GetDirectoryName(destinationPath) ?? assignedDriveLetter, linkTarget));
                    }

                    if (!Path.GetFullPath(timestampPath).Equals(
                            Path.GetFullPath(sourceFile.FullName),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                if (!File.Exists(timestampPath)) return true;

                string extension = Path.GetExtension(destinationPath);
                if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    FileVersionInfo sourceVersion = FileVersionInfo.GetVersionInfo(sourceFile.FullName);
                    FileVersionInfo destinationVersion = FileVersionInfo.GetVersionInfo(timestampPath);
                    int versionComparison = CompareFileVersions(sourceVersion, destinationVersion);
                    if (versionComparison != 0) return versionComparison > 0;
                }

                return sourceFile.LastWriteTimeUtc > File.GetLastWriteTimeUtc(timestampPath);
            }
            catch
            {
                return true;
            }
        }

        private static int CompareFileVersions(FileVersionInfo left, FileVersionInfo right)
        {
            int comparison = left.FileMajorPart.CompareTo(right.FileMajorPart);
            if (comparison != 0) return comparison;
            comparison = left.FileMinorPart.CompareTo(right.FileMinorPart);
            if (comparison != 0) return comparison;
            comparison = left.FileBuildPart.CompareTo(right.FileBuildPart);
            return comparison != 0
                ? comparison
                : left.FilePrivatePart.CompareTo(right.FilePrivatePart);
        }

        private static async Task CopyVendorProgramFoldersAsync(
            WindowsSyncContext context,
            IEnumerable<GpuDriverVendor> vendors,
            string assignedDriveLetter,
            GuestWindowsCapabilities? guestCapabilities,
            Action<string> log)
        {
            foreach (GpuProgramFolderSpec folder in GpuDriverPromotionBuilder.CollectVendorProgramFolders(vendors))
            {
                string normRel = folder.RelativePath
                    .Trim()
                    .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                if (normRel.StartsWith(@"ProgramData\", StringComparison.OrdinalIgnoreCase) &&
                    guestCapabilities is { HasProgramData: false })
                {
                    continue;
                }

                if (normRel.StartsWith(@"Program Files (x86)\", StringComparison.OrdinalIgnoreCase) &&
                    guestCapabilities is { HasSysWow64: false } &&
                    !Directory.Exists(Path.Combine(assignedDriveLetter, "Program Files (x86)")))
                {
                    continue;
                }

                string targetPath = Path.Combine(assignedDriveLetter, folder.RelativePath);
                log?.Invoke(string.Format(Properties.Resources.Log_Gpu_Syncing, folder.SourcePath, targetPath));

                await CopyDirectoryTreeAsync(
                    context.Volume,
                    folder.SourcePath,
                    targetPath,
                    readOnly: false,
                    shouldSkipSubdirectory: relSub => ShouldSkipHostVendorProgramSubtree(folder.RelativePath, relSub));
            }
        }
    }
}
