using System.IO;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>只在有可核对的包清单时收窄复制范围。驱动运行后可能在仓库中写入宿主应用历史等数据。</summary>
internal static class GpuDriverPackageInventory
{
    internal static IEnumerable<string> RequiredSources(GpuWindowsMergedPlan plan, string repository, string package)
    {
        bool Matches(string name) => name.Equals(package, StringComparison.OrdinalIgnoreCase);
        foreach (var (owner, rule) in plan.FilePromotions)
        {
            if (Path.GetFullPath(owner.HostFileRepository).Equals(repository, StringComparison.OrdinalIgnoreCase) &&
                (rule.PreferredPackageNames ?? owner.PackageNames).Any(Matches))
                yield return rule.SourceName;
        }
        foreach (var component in plan.MftSpecs)
            if (Matches(component.PackageName)) yield return component.PackageRelativeDllPath;
        foreach (var component in plan.OpenClSpecs)
            if (Matches(component.PackageName)) yield return component.PackageRelativeDllPath;
        foreach (var component in plan.VulkanSpecs)
            if (Matches(component.PackageName)) yield return component.PackageRelativeJsonPath;
    }

    internal static HashSet<string>? Select(string root, IEnumerable<string> relativeFiles, IEnumerable<string>? requiredSources = null)
    {
        var files = relativeFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] infs = files.Where(f => !f.Contains('\\') && f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (infs.Length != 1) return null;

        try
        {
            using var doc = new DriverInfFile(new FileInfo(Path.Combine(root, infs[0])));
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { infs[0] };
            foreach (var (key, fields) in doc.ReadKeyValueSection("Version"))
                if (IsSection(key, "CatalogFile") && fields.Length > 0 && files.Contains(fields[0]))
                    selected.Add(fields[0]);
            if (selected.Count == 1) return null;

            // 清单只用于与实际遍历出的相对路径求交，不将 INF 提供的路径用于文件访问。
            var sections = doc.ReadSectionNames();
            var disks = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string section in sections.Where(s => IsSection(s, "SourceDisksNames")))
            foreach (var (id, fields) in doc.ReadKeyValueSection(section))
            {
                if (!disks.TryGetValue(id, out var paths))
                    disks[id] = paths = new(StringComparer.OrdinalIgnoreCase);
                paths.Add(fields.Length > 3 ? fields[3] : "");
            }

            int metadataCount = selected.Count;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string section in sections.Where(s => IsSection(s, "SourceDisksFiles")))
            foreach (var (name, fields) in doc.ReadKeyValueSection(section))
            {
                if (fields.Length == 0 || !disks.TryGetValue(fields[0], out var paths)) return null;
                names.Add(name);
                foreach (string prefix in paths)
                {
                    string path = Path.Join(prefix, fields.Length > 1 ? fields[1] : "", name);
                    var parts = path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Contains("..") || path.Contains(':')) return null;
                    string relative = string.Join('\\', parts.Where(part => part != "."));
                    if (files.Contains(relative)) selected.Add(relative);
                }
            }

            // Windows 可省略可选文件。若实际文件落在清单无法解释的位置，保留该包，不能误删。
            names.ExceptWith(selected.Select(f => Path.GetFileName(f)));
            if (selected.Count == metadataCount || files.Any(f => names.Contains(Path.GetFileName(f))))
                return null;

            // 已确认的虚拟机复制指令和组件注册也可引用清单外文件。与 FindDriverSourceFiles 一致，
            // 只有不带目录的源名才递归匹配，保留同名冲突供后续检查，不能替调用方猜一个。
            var leafNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string source in requiredSources ?? [])
            {
                string relative = source.Trim().Replace('/', '\\');
                while (relative.StartsWith(@".\", StringComparison.Ordinal)) relative = relative[2..];
                if (!relative.Contains('\\')) leafNames.Add(relative);
                else if (files.Contains(relative)) selected.Add(relative);
            }
            selected.UnionWith(files.Where(f => leafNames.Contains(Path.GetFileName(f))));
            return selected;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            CoreDiagnostics.Report("GpuPackageInventoryUnavailable", details: ex.Message);
            return null;
        }
    }

    private static bool IsSection(string name, string key) =>
        name.Equals(key, StringComparison.OrdinalIgnoreCase) || name.StartsWith(key + ".", StringComparison.OrdinalIgnoreCase);
}
