using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using ExHyperV.Tools;
using ExHyperV.Vmcx.Internal;

namespace ExHyperV.Vmcx
{
    /// <summary>
    /// 描述针对现有 .vmcx 存储树的单键增量写入或移除操作（不拆卸无关顶层容器）。
    /// PathSpec 支持直达路径（如 /configuration/settings/memory/deferred_commit）
    /// 以及基于 manifest 自动解析唯一设备实例的逻辑路径：
    ///   - @vdev:device=&lt;设备类型GUID&gt;/&lt;相对路径&gt;
    ///   - @vdev:name=&lt;manifest设备名&gt;/&lt;相对路径&gt;
    /// </summary>
    internal sealed record VmcxKeyPatch
    {
        internal string PathSpec { get; }
        internal VmcxValue? Value { get; }
        internal bool IsRemoval => Value is null;

        private VmcxKeyPatch(string pathSpec, VmcxValue? value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pathSpec);
            PathSpec = pathSpec.Trim();
            Value = value;
        }

        internal static VmcxKeyPatch Set(string pathSpec, VmcxValue value)
        {
            ArgumentNullException.ThrowIfNull(value);
            return new(pathSpec, value);
        }

        internal static VmcxKeyPatch Remove(string pathSpec) => new(pathSpec, null);
    }

    /// <summary>
    /// 将直达配置路径或 @vdev: 逻辑设备路径统一解析为当前 VMCX 文档中的精确存储路径。
    /// </summary>
    internal static class VmcxPathResolver
    {
        internal const string VdevDevicePrefix = "@vdev:device=";
        internal const string VdevNamePrefix = "@vdev:name=";

        private static readonly char[] ForbiddenSegmentChars = ['/', '[', ']', '=', '"', '\0'];

        internal static string Resolve(IReadOnlyList<VmcxEntry> entries, string pathSpec)
        {
            if (!TryResolve(entries, pathSpec, out string? resolved, out string? error))
                throw new InvalidDataException(error ?? "Invalid VMCX path specification.");
            return resolved!;
        }

        internal static bool TryResolve(
            IReadOnlyList<VmcxEntry> entries,
            string pathSpec,
            out string? resolvedPath,
            out string? error)
        {
            resolvedPath = null;
            error = null;
            if (entries is null || entries.Count == 0)
            {
                error = "VMCX entries snapshot is empty.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(pathSpec))
            {
                error = "VMCX path specification cannot be empty.";
                return false;
            }

            string trimmed = pathSpec.Trim();
            string candidate;
            if (trimmed.StartsWith(VdevDevicePrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryResolveVdev(entries, trimmed[VdevDevicePrefix.Length..], matchByDeviceType: true, out candidate, out error))
                    return false;
            }
            else if (trimmed.StartsWith(VdevNamePrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryResolveVdev(entries, trimmed[VdevNamePrefix.Length..], matchByDeviceType: false, out candidate, out error))
                    return false;
            }
            else
            {
                candidate = trimmed;
            }

            if (!ValidateConcretePath(candidate, out error))
                return false;

            resolvedPath = candidate;
            return true;
        }

        private static bool TryResolveVdev(
            IReadOnlyList<VmcxEntry> entries,
            string body,
            bool matchByDeviceType,
            out string resolved,
            out string? error)
        {
            resolved = string.Empty;
            error = null;
            int slash = body.IndexOf('/');
            if (slash <= 0 || slash == body.Length - 1)
            {
                error = $"VDEV path specification '{body}' must include a target selector and relative key path.";
                return false;
            }

            string selector = body[..slash].Trim();
            string relative = body[(slash + 1)..].Trim();
            if (string.IsNullOrEmpty(selector) || string.IsNullOrEmpty(relative))
            {
                error = $"VDEV path specification '{body}' has an empty selector or key path.";
                return false;
            }

            var devices = VmcxDeviceTemplates.ReadDevices(entries);
            VmcxDevice[] matched;
            if (matchByDeviceType)
            {
                string normalizedSelector = selector.Trim('{', '}', ' ');
                matched = devices.Where(d => string.Equals(d.DeviceType.Trim('{', '}', ' '), normalizedSelector, StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            else
            {
                matched = devices.Where(d => string.Equals(d.Name, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
            }

            if (matched.Length == 0)
            {
                error = $"No manifest VDEV matched '{selector}'.";
                return false;
            }
            if (matched.Length > 1)
            {
                error = $"Multiple manifest VDEVs ({matched.Length}) matched '{selector}'. Use an explicit instance path.";
                return false;
            }
            if (!Guid.TryParse(matched[0].Instance.Trim('{', '}', '_', ' '), out Guid instanceId) || instanceId == Guid.Empty)
            {
                error = $"Manifest VDEV '{selector}' has an invalid instance GUID '{matched[0].Instance}'.";
                return false;
            }

            resolved = "/configuration/_" + instanceId.ToString("D") + "_/" + relative;
            return true;
        }

        internal static bool ValidateConcretePath(string path, out string? error)
        {
            error = null;
            if (!path.StartsWith("/configuration/", StringComparison.OrdinalIgnoreCase) || path.EndsWith('/'))
            {
                error = $"VMCX key path '{path}' must reside under '/configuration/' and target a concrete node.";
                return false;
            }

            string[] segments = path[1..].Split('/');
            if (segments.Length < 2)
            {
                error = $"VMCX key path '{path}' must contain at least one child segment under '/configuration'.";
                return false;
            }

            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            foreach (string segment in segments)
            {
                if (string.IsNullOrEmpty(segment)
                    || segment.IndexOfAny(ForbiddenSegmentChars) >= 0
                    || utf8.GetByteCount(segment) > 254)
                {
                    error = $"VMCX key segment '{segment}' in '{path}' is invalid.";
                    return false;
                }
            }
            return true;
        }
    }

    internal sealed partial class VmcxStore
    {
        internal static VmcxStore CreateNewForTesting(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            string fullPath = Path.GetFullPath(path);
            var st = new VmcxStore(fullPath);
            bool ok = false;
            try
            {
                EnsureInit();
                IntPtr hp = MakeHStr(st._path);
                try { Hr(D<DCreate>(s_create)(s_statics, hp, 1u, out st._store), "CreateInstance(" + path + ", create)"); }
                finally { WindowsDeleteString(hp); }
                Guid k = IID_KVS;
                Hr(D<DQI>(Slot(st._store, 0))(st._store, ref k, out st._ikv), "QI IKeyValueStore");
                ok = true;
                return st;
            }
            finally
            {
                if (!ok) st.Dispose();
            }
        }

        /// <summary>
        /// 在原厂 VmDataStore.dll 排他锁内对指定键值执行局部增量写入或移除。
        /// 保留原生文件头并递增 0x20 事务版本号，无需清空顶层容器，亦无需重启 vmms 服务。
        /// </summary>
        internal static VmcxEditResult PatchValuesInPlace(string path, IReadOnlyList<VmcxKeyPatch> patches)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(patches);
            string fullPath = Path.GetFullPath(path);
            if (!Path.GetExtension(fullPath).Equals(".vmcx", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(SR.Vmcx_ExistingVmcxFileOnly);

            var initialDoc = VmcxDocument.Read(fullPath);
            if (patches.Count == 0)
            {
                using var noopGuard = VmcxFileIO.OpenVerifiedSource(initialDoc);
                return new(fullPath, false, null, initialDoc.SourceSha256, initialDoc.SourceSha256);
            }

            // 先基于只读快照解析全部路径并检查同一批次内的冲突与是否实际产生变更。
            var resolvedPlan = new List<(string ConcretePath, VmcxValue? Value)>(patches.Count);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var patch in patches)
            {
                ArgumentNullException.ThrowIfNull(patch);
                string concrete = VmcxPathResolver.Resolve(initialDoc.Entries, patch.PathSpec);
                if (!seenPaths.Add(concrete))
                    throw new ArgumentException($"Duplicate VMCX patch target '{concrete}'.", nameof(patches));
                var existing = initialDoc.Find(concrete);
                if (existing.Count > 1)
                    throw new InvalidDataException(SR.Vmcx_PathMatchAmbiguousPrefix + concrete);
                if (existing.Count == 1 && existing[0].IsContainer)
                    throw new InvalidDataException($"Target VMCX path '{concrete}' is a container, not a value node.");
                resolvedPlan.Add((concrete, patch.Value));
            }

            bool anyEffectiveChange = resolvedPlan.Any(item =>
            {
                var found = initialDoc.Find(item.ConcretePath).SingleOrDefault();
                if (item.Value is null)
                    return found is not null;
                return found?.Value is null
                    || found.Value.Type != item.Value.Type
                    || !string.Equals(found.Value.Text, item.Value.Text, StringComparison.Ordinal);
            });

            if (!anyEffectiveChange)
            {
                using var unchangedGuard = VmcxFileIO.OpenVerifiedSource(initialDoc);
                return new(fullPath, false, null, initialDoc.SourceSha256, initialDoc.SourceSha256);
            }

            using var guard = VmcxFileIO.OpenVerifiedSource(initialDoc);
            using var apartment = new Apartment();
            string? backup = null;
            try
            {
                string backupPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".bak";
                using (var backupStream = File.Open(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    backup = backupPath;
                    guard.CopyTo(backupStream);
                }
                if (VmcxFileIO.HashFile(backup) != initialDoc.SourceSha256 || VmcxFileIO.HashFile(guard) != initialDoc.SourceSha256)
                    throw new IOException(SR.Vmcx_SourceChangedDuringBackup);
                VmcxFileIO.VerifyPathIdentity(fullPath, initialDoc.SourceFileIdentity, SR.Vmcx_SourceChangedDuringBackup);

                using (var target = Open(fullPath))
                using (var targetLock = target.BeginWrite())
                {
                    var lockedEntries = target.ReadEntries(Guid.NewGuid());
                    if (lockedEntries.Count != initialDoc.Entries.Count)
                        throw new IOException(SR.Vmcx_SourceChangedReloadRequired);

                    var knownContainers = lockedEntries
                        .Where(e => e.IsContainer)
                        .Select(e => e.Path)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    foreach (var (concretePath, newValue) in resolvedPlan)
                    {
                        var liveMatches = lockedEntries
                            .Where(e => string.Equals(e.Path, concretePath, StringComparison.OrdinalIgnoreCase))
                            .ToArray();
                        if (liveMatches.Length > 1)
                            throw new InvalidDataException(SR.Vmcx_PathMatchAmbiguousPrefix + concretePath);
                        if (liveMatches.Length == 1 && liveMatches[0].IsContainer)
                            throw new InvalidDataException($"Target VMCX path '{concretePath}' is a container.");

                        if (newValue is null)
                        {
                            if (liveMatches.Length == 1)
                                target.DoRemove(concretePath);
                            continue;
                        }

                        EnsureIntermediateContainers(target, concretePath, knownContainers);
                        if (liveMatches.Length == 1 && liveMatches[0].Value is { } oldVal && oldVal.Type != newValue.Type)
                            target.DoRemove(concretePath);
                        target.SetValue(concretePath, newValue);
                    }

                    targetLock.Commit();
                }

                var saved = VmcxDocument.Read(fullPath);
                foreach (var (concretePath, expectedValue) in resolvedPlan)
                {
                    var after = saved.Find(concretePath);
                    if (expectedValue is null)
                    {
                        if (after.Count != 0)
                            throw new InvalidDataException($"VMCX key '{concretePath}' remained present after removal commit.");
                    }
                    else
                    {
                        if (after.Count != 1 || after[0].Value is not { } actualValue
                            || actualValue.Type != expectedValue.Type
                            || !string.Equals(actualValue.Text, expectedValue.Text, StringComparison.Ordinal))
                        {
                            throw new InvalidDataException($"VMCX key '{concretePath}' read-back did not match committed value.");
                        }
                    }
                }

                return new(fullPath, true, backup, initialDoc.SourceSha256, saved.SourceSha256);
            }
            catch (Exception error)
            {
                bool intact = false;
                string? stateError = null;
                try
                {
                    VmcxFileIO.VerifyPathIdentity(fullPath, initialDoc.SourceFileIdentity, SR.Vmcx_SourceChangedReloadRequired);
                    intact = VmcxFileIO.HashFile(guard) == initialDoc.SourceSha256;
                }
                catch (Exception checkError)
                {
                    stateError = checkError.Message;
                }
                throw new VmcxEditException(error, backup, intact, stateError);
            }
        }

        private static void EnsureIntermediateContainers(
            VmcxStore store,
            string concreteValuePath,
            HashSet<string> knownContainers)
        {
            string[] segments = concreteValuePath[1..].Split('/');
            string current = "";
            for (int i = 0; i < segments.Length - 1; i++)
            {
                string parent = current;
                string segment = segments[i];
                current = parent + "/" + segment;
                if (knownContainers.Contains(current))
                    continue;

                using var xml = new MemoryStream();
                using (var writer = XmlWriter.Create(xml, new XmlWriterSettings { Encoding = Encoding.Unicode, OmitXmlDeclaration = true }))
                {
                    writer.WriteStartElement(segment);
                    writer.WriteEndElement();
                }
                store.ImportXml(xml.ToArray(), parent);
                knownContainers.Add(current);
            }
        }
    }
}
