using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.CodeAnalysis;

internal static partial class ApiDocument
{
    private sealed record UiSchemaStats(int Sections, int Items, int SchemaSections, int BespokeCanvases);

    private sealed record ParsedNavItem(
        string Id,
        string RouteKey,
        string? Group,
        string? TitleResxKey,
        string? GlyphKey,
        bool WowOnly);

    private sealed record ParsedConsoleSlot(
        string Id,
        string[] XamlNames,
        string[] WowIds,
        bool Split,
        string? GlyphKey,
        bool DefaultVisible);

    private sealed record ParsedFieldItem(
        string Id,
        string WowSettingKey,
        string WowDataAttr,
        string ConditionKey,
        string? QueryField,
        string ControlKind,
        string TitleResxKey,
        string? HelpResxKey,
        string? WriteApi,
        string? GlyphKey,
        int Span,
        bool Gen2Only);

    private sealed record ParsedSection(
        string Id,
        string TitleResxKey,
        string RenderMode,
        ParsedFieldItem[] Items);

    private sealed record ParsedBespokeCanvas(
        string Id,
        string TitleResxKey,
        string WinUiView,
        string WowModule,
        string[] CoreSessions);

    private sealed record ParsedUiSchema(
        int SchemaVersion,
        string SourceSha256,
        ParsedNavItem[] Shell,
        ParsedNavItem[] VmTabs,
        ParsedNavItem[] VmDeviceSubNav,
        ParsedNavItem[] VmAdvancedSubNav,
        ParsedNavItem[] HostTabs,
        ParsedNavItem[] HostSubNav,
        ParsedNavItem[] SettingsSubNav,
        int TitlebarSlotCount,
        int TitlebarButtonCount,
        int DefaultVisibleCount,
        ParsedConsoleSlot Switcher,
        ParsedConsoleSlot[] TitlebarSlots,
        ParsedConsoleSlot[] FullscreenCapsuleSlots,
        string[] ForbiddenLegacyIds,
        ParsedSection[] Sections,
        ParsedBespokeCanvas[] BespokeCanvases);

    private static readonly HashSet<string> ValidControlKinds = new(StringComparer.Ordinal)
    {
        "Toggle",
        "SegmentedPill",
        "EnergySlider",
        "NumericStep",
        "TextBox",
        "Combo"
    };

    private static readonly HashSet<string> ValidRenderModes = new(StringComparer.Ordinal)
    {
        "schema",
        "catalog"
    };

    private static readonly string[] RequiredCoreSessions =
    [
        "ExHyperV.Services.VmPowerOperationSession",
        "ExHyperV.Services.GpuDeploymentSession",
        "ExHyperV.Services.PcieAssignmentSession",
        "ExHyperV.Services.VmPcieChangeSession"
    ];

    private static string UiSchemaCatalogPath(string coreRoot) =>
        Path.Combine(RepositoryRoot(coreRoot), "src", "ExHyperV.App", "UI", "Schema", "UiSchemaCatalog.g.cs");

    private static UiSchemaStats WriteUiSchema(string coreRoot, ScanResult scan)
    {
        var (parsed, generated) = ValidateAndBuildUiSchema(coreRoot, scan);
        string destination = UiSchemaCatalogPath(coreRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(destination, Utf8NoBom.GetBytes(generated));
        return BuildStats(parsed);
    }

    private static UiSchemaStats CheckUiSchema(string coreRoot, ScanResult scan)
    {
        var (parsed, generated) = ValidateAndBuildUiSchema(coreRoot, scan);
        string destination = UiSchemaCatalogPath(coreRoot);
        if (!File.Exists(destination))
            throw new InvalidOperationException("缺少 UI Schema 生成文件：src/ExHyperV.App/UI/Schema/UiSchemaCatalog.g.cs，请运行 --write。");

        byte[] expectedBytes = Utf8NoBom.GetBytes(generated);
        byte[] actualBytes = File.ReadAllBytes(destination);
        if (!actualBytes.AsSpan().SequenceEqual(expectedBytes))
            throw new InvalidOperationException("UI Schema 生成文件已漂移：src/ExHyperV.App/UI/Schema/UiSchemaCatalog.g.cs，请运行 --write。");

        return BuildStats(parsed);
    }

    private static UiSchemaStats BuildStats(ParsedUiSchema parsed) =>
        new(
            Sections: parsed.Sections.Length,
            Items: parsed.Sections.Sum(s => s.Items.Length),
            SchemaSections: parsed.Sections.Count(s => s.RenderMode == "schema"),
            BespokeCanvases: parsed.BespokeCanvases.Length);

    private static (ParsedUiSchema Schema, string GeneratedCode) ValidateAndBuildUiSchema(string coreRoot, ScanResult scan)
    {
        string schemaPath = DocumentationFile(coreRoot, "UiSchema.json");
        if (!File.Exists(schemaPath))
            throw new FileNotFoundException($"未找到 UI Schema 契约文件：{schemaPath}", schemaPath);

        string normalizedJson = File.ReadAllText(schemaPath, Encoding.UTF8).Replace("\r\n", "\n");
        string sourceSha256 = Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(normalizedJson))).ToLowerInvariant();

        using JsonDocument doc = JsonDocument.Parse(normalizedJson);
        var root = doc.RootElement;
        var errors = new List<string>();

        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("UiSchema.json 根节点必须是 JSON 对象。");

        int schemaVersion = root.TryGetProperty("schemaVersion", out var versionProp) && versionProp.ValueKind == JsonValueKind.Number
            ? versionProp.GetInt32()
            : -1;
        if (schemaVersion != 1)
            errors.Add($"UiSchema.json schemaVersion 必须为 1，实际为 {schemaVersion}。");

        ValidateForbiddenPunctuation(root, "$", errors);

        var glyphKeys = LoadTokenGlyphKeys(coreRoot, errors);
        var (enResx, zhResx) = LoadAppResxTables(coreRoot, errors);
        var conditionKeys = VmWorkspaceService.EvaluateConditions(new VmWorkspaceConditionInput()).Fields.Keys
            .ToHashSet(StringComparer.Ordinal);
        var queryFieldMap = LoadQueryFieldConditionKeyMap();
        var publicQueryFields = CollectPublicQueryFields(scan);
        var publicMethods = CollectPublicMethods(scan);
        var publicTypeNames = scan.Types.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        void CheckResx(string? key, string path, bool required)
        {
            if (key is null)
            {
                if (required) errors.Add($"{path} 缺少必填资源键。");
                return;
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                errors.Add($"{path} 资源键不能为空白。");
                return;
            }
            if (!enResx.TryGetValue(key, out string? enVal) || string.IsNullOrWhiteSpace(enVal))
                errors.Add($"{path} 资源键 {key} 在 Strings.resx 中缺失或为空。");
            if (!zhResx.TryGetValue(key, out string? zhVal) || string.IsNullOrWhiteSpace(zhVal))
                errors.Add($"{path} 资源键 {key} 在 Strings.zh-CN.resx 中缺失或为空。");
        }

        void CheckGlyph(string? key, string path)
        {
            if (key is null) return;
            if (string.IsNullOrWhiteSpace(key) || !glyphKeys.Contains(key))
                errors.Add($"{path} 引用了 Tokens.json 中不存在的 glyphKey：{key}");
        }

        ParsedNavItem[] ParseNavArray(JsonElement navRoot, string propName)
        {
            if (!navRoot.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                errors.Add($"navigation.{propName} 必须是数组。");
                return [];
            }

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<ParsedNavItem>();
            int idx = 0;
            foreach (var item in arr.EnumerateArray())
            {
                string itemPath = $"navigation.{propName}[{idx++}]";
                string id = ReadRequiredString(item, "id", itemPath, errors);
                if (id.Length > 0 && !seenIds.Add(id))
                    errors.Add($"{itemPath} 存在重复 id：{id}");
                string routeKey = ReadOptionalString(item, "routeKey", itemPath, errors) ?? id;
                string? group = ReadOptionalString(item, "group", itemPath, errors);
                _ = ReadRequiredString(item, "zhTitle", itemPath, errors);
                bool wowOnly = ReadOptionalBool(item, "wowOnly", itemPath, errors, defaultValue: false);
                string? titleResxKey = ReadOptionalString(item, "titleResxKey", itemPath, errors);
                CheckResx(titleResxKey, $"{itemPath}.titleResxKey", required: !wowOnly);
                string? glyphKey = ReadOptionalString(item, "glyphKey", itemPath, errors);
                CheckGlyph(glyphKey, $"{itemPath}.glyphKey");
                list.Add(new(id, routeKey, group, titleResxKey, glyphKey, wowOnly));
            }
            return list.ToArray();
        }

        ParsedNavItem[] shell = [], vmTabs = [], vmDeviceSubNav = [], vmAdvancedSubNav = [], hostTabs = [], hostSubNav = [], settingsSubNav = [];
        if (!root.TryGetProperty("navigation", out var navEl) || navEl.ValueKind != JsonValueKind.Object)
        {
            errors.Add("UiSchema.json 缺少 navigation 对象。");
        }
        else
        {
            shell = ParseNavArray(navEl, "shell");
            vmTabs = ParseNavArray(navEl, "vmTabs");
            vmDeviceSubNav = ParseNavArray(navEl, "vmDeviceSubNav");
            vmAdvancedSubNav = ParseNavArray(navEl, "vmAdvancedSubNav");
            hostTabs = ParseNavArray(navEl, "hostTabs");
            hostSubNav = ParseNavArray(navEl, "hostSubNav");
            settingsSubNav = ParseNavArray(navEl, "settingsSubNav");
        }

        int titlebarSlotCount = 0;
        int titlebarButtonCount = 0;
        int defaultVisibleCount = 0;
        ParsedConsoleSlot switcher = new("switcher", ["Switcher"], ["consoleSwitcherBtn"], false, null, true);
        ParsedConsoleSlot[] titlebarSlots = [];
        ParsedConsoleSlot[] capsuleSlots = [];
        string[] forbiddenLegacyIds = [];

        if (!root.TryGetProperty("consoleToolbar", out var tbEl) || tbEl.ValueKind != JsonValueKind.Object)
        {
            errors.Add("UiSchema.json 缺少 consoleToolbar 对象。");
        }
        else
        {
            titlebarSlotCount = ReadRequiredInt(tbEl, "titlebarSlotCount", "consoleToolbar", errors);
            titlebarButtonCount = ReadRequiredInt(tbEl, "titlebarButtonCount", "consoleToolbar", errors);
            defaultVisibleCount = ReadRequiredInt(tbEl, "defaultVisibleCount", "consoleToolbar", errors);

            var tbIds = new HashSet<string>(StringComparer.Ordinal);
            var tbXamlNames = new HashSet<string>(StringComparer.Ordinal);
            var tbWowIds = new HashSet<string>(StringComparer.Ordinal);

            if (!tbEl.TryGetProperty("switcher", out var swEl) || swEl.ValueKind != JsonValueKind.Object)
            {
                errors.Add("consoleToolbar.switcher 必须是对象。");
            }
            else
            {
                string swId = ReadRequiredString(swEl, "id", "consoleToolbar.switcher", errors);
                string swXaml = ReadRequiredString(swEl, "xamlName", "consoleToolbar.switcher", errors);
                string swWow = ReadRequiredString(swEl, "wowId", "consoleToolbar.switcher", errors);
                tbIds.Add(swId);
                tbXamlNames.Add(swXaml);
                tbWowIds.Add(swWow);
                switcher = new(swId, [swXaml], [swWow], false, null, true);
            }

            if (!tbEl.TryGetProperty("titlebarSlots", out var tbArr) || tbArr.ValueKind != JsonValueKind.Array)
            {
                errors.Add("consoleToolbar.titlebarSlots 必须是数组。");
            }
            else
            {
                var list = new List<ParsedConsoleSlot>();
                int idx = 0;
                foreach (var slot in tbArr.EnumerateArray())
                {
                    string slotPath = $"consoleToolbar.titlebarSlots[{idx++}]";
                    string id = ReadRequiredString(slot, "id", slotPath, errors);
                    if (id.Length > 0 && !tbIds.Add(id))
                        errors.Add($"{slotPath} 存在重复槽位 id：{id}");
                    string[] xamlNames = ReadStringArray(slot, "xamlNames", slotPath, errors, requireNonEmpty: true);
                    string[] wowIds = ReadStringArray(slot, "wowIds", slotPath, errors, requireNonEmpty: true);
                    if (xamlNames.Length != wowIds.Length)
                        errors.Add($"{slotPath} xamlNames 与 wowIds 数量不一致。");
                    bool split = ReadOptionalBool(slot, "split", slotPath, errors, defaultValue: false);
                    if (split && xamlNames.Length != 2)
                        errors.Add($"{slotPath} split 槽位必须包含 2 个按钮。");
                    foreach (string x in xamlNames)
                        if (!tbXamlNames.Add(x)) errors.Add($"{slotPath} 存在重复 xamlName：{x}");
                    foreach (string w in wowIds)
                        if (!tbWowIds.Add(w)) errors.Add($"{slotPath} 存在重复 wowId：{w}");
                    string? glyphKey = ReadOptionalString(slot, "glyphKey", slotPath, errors);
                    CheckGlyph(glyphKey, $"{slotPath}.glyphKey");
                    list.Add(new(id, xamlNames, wowIds, split, glyphKey, true));
                }
                titlebarSlots = list.ToArray();
            }

            if (titlebarSlotCount != 10 || titlebarSlots.Length != 10)
                errors.Add($"consoleToolbar.titlebarSlots 必须为 10 项（声明={titlebarSlotCount}，实际={titlebarSlots.Length}）。");
            int totalTbButtons = 1 + titlebarSlots.Sum(s => s.XamlNames.Length);
            int totalWowTbButtons = 1 + titlebarSlots.Sum(s => s.WowIds.Length);
            if (titlebarButtonCount != 12 || totalTbButtons != 12 || totalWowTbButtons != 12)
                errors.Add($"consoleToolbar 标题栏按钮总数必须为 12（声明={titlebarButtonCount}，XAML={totalTbButtons}，WoW={totalWowTbButtons}）。");

            var capIds = new HashSet<string>(StringComparer.Ordinal);
            var capXamlNames = new HashSet<string>(StringComparer.Ordinal);
            var capWowIds = new HashSet<string>(StringComparer.Ordinal);
            if (!tbEl.TryGetProperty("fullscreenCapsuleSlots", out var capArr) || capArr.ValueKind != JsonValueKind.Array)
            {
                errors.Add("consoleToolbar.fullscreenCapsuleSlots 必须是数组。");
            }
            else
            {
                var list = new List<ParsedConsoleSlot>();
                int idx = 0;
                foreach (var slot in capArr.EnumerateArray())
                {
                    string slotPath = $"consoleToolbar.fullscreenCapsuleSlots[{idx++}]";
                    string id = ReadRequiredString(slot, "id", slotPath, errors);
                    if (id.Length > 0 && !capIds.Add(id))
                        errors.Add($"{slotPath} 存在重复胶囊槽位 id：{id}");
                    string xamlName = ReadRequiredString(slot, "xamlName", slotPath, errors);
                    string wowId = ReadRequiredString(slot, "wowId", slotPath, errors);
                    if (xamlName.Length > 0 && !capXamlNames.Add(xamlName))
                        errors.Add($"{slotPath} 存在重复 xamlName：{xamlName}");
                    if (wowId.Length > 0 && !capWowIds.Add(wowId))
                        errors.Add($"{slotPath} 存在重复 wowId：{wowId}");
                    string? glyphKey = ReadOptionalString(slot, "glyphKey", slotPath, errors);
                    CheckGlyph(glyphKey, $"{slotPath}.glyphKey");
                    bool defaultVisible = ReadRequiredBool(slot, "defaultVisible", slotPath, errors);
                    list.Add(new(id, [xamlName], [wowId], false, glyphKey, defaultVisible));
                }
                capsuleSlots = list.ToArray();
            }

            int actualDefaultVisible = capsuleSlots.Count(s => s.DefaultVisible);
            if (capsuleSlots.Length != 12)
                errors.Add($"consoleToolbar.fullscreenCapsuleSlots 必须为 12 项，实际为 {capsuleSlots.Length}。");
            if (defaultVisibleCount != 5 || actualDefaultVisible != 5)
                errors.Add($"consoleToolbar 全屏胶囊默认可见槽位必须为 5 项（声明={defaultVisibleCount}，实际={actualDefaultVisible}）。");

            forbiddenLegacyIds = ReadStringArray(tbEl, "forbiddenLegacyIds", "consoleToolbar", errors, requireNonEmpty: true);
            var seenForbidden = new HashSet<string>(StringComparer.Ordinal);
            foreach (string legacyId in forbiddenLegacyIds)
            {
                if (!seenForbidden.Add(legacyId))
                    errors.Add($"consoleToolbar.forbiddenLegacyIds 存在重复项：{legacyId}");
                if (tbWowIds.Contains(legacyId) || capWowIds.Contains(legacyId))
                    errors.Add($"consoleToolbar.forbiddenLegacyIds 与现役按钮冲突：{legacyId}");
            }
            if (forbiddenLegacyIds.Length != 8)
                errors.Add($"consoleToolbar.forbiddenLegacyIds 必须为 8 项，实际为 {forbiddenLegacyIds.Length}。");
        }

        var parsedSections = new List<ParsedSection>();
        var seenSectionIds = new HashSet<string>(StringComparer.Ordinal);
        if (!root.TryGetProperty("sections", out var secArr) || secArr.ValueKind != JsonValueKind.Array)
        {
            errors.Add("UiSchema.json 缺少 sections 数组。");
        }
        else
        {
            int sIdx = 0;
            foreach (var sec in secArr.EnumerateArray())
            {
                string secPath = $"sections[{sIdx++}]";
                string secId = ReadRequiredString(sec, "id", secPath, errors);
                if (secId.Length > 0 && !seenSectionIds.Add(secId))
                    errors.Add($"{secPath} 存在重复 section id：{secId}");
                string titleResxKey = ReadRequiredString(sec, "titleResxKey", secPath, errors);
                CheckResx(titleResxKey, $"{secPath}.titleResxKey", required: true);
                _ = ReadRequiredString(sec, "zhTitle", secPath, errors);
                string renderMode = ReadRequiredString(sec, "renderMode", secPath, errors);
                if (!ValidRenderModes.Contains(renderMode))
                    errors.Add($"{secPath}.renderMode 无效：{renderMode}");

                var items = new List<ParsedFieldItem>();
                var seenItemIds = new HashSet<string>(StringComparer.Ordinal);
                if (!sec.TryGetProperty("items", out var itemArr) || itemArr.ValueKind != JsonValueKind.Array || itemArr.GetArrayLength() == 0)
                {
                    errors.Add($"{secPath}.items 必须是非空数组。");
                }
                else
                {
                    int iIdx = 0;
                    foreach (var item in itemArr.EnumerateArray())
                    {
                        string itemPath = $"{secPath}({secId}).items[{iIdx++}]";
                        string itemId = ReadRequiredString(item, "id", itemPath, errors);
                        if (itemId.Length > 0 && !seenItemIds.Add(itemId))
                            errors.Add($"{itemPath} 存在重复 item id：{itemId}");
                        string wowSettingKey = ReadRequiredString(item, "wowSettingKey", itemPath, errors);
                        string wowDataAttr = ReadOptionalString(item, "wowDataAttr", itemPath, errors) ?? "data-setting-key";
                        string conditionKey = ReadRequiredString(item, "conditionKey", itemPath, errors);
                        if (conditionKey.Length > 0 && !conditionKeys.Contains(conditionKey))
                            errors.Add($"{itemPath}.conditionKey 在 VmWorkspaceService.EvaluateConditions 中不存在：{conditionKey}");

                        string? queryField = ReadOptionalString(item, "queryField", itemPath, errors);
                        if (queryField is not null)
                        {
                            if (!publicQueryFields.Contains(queryField))
                                errors.Add($"{itemPath}.queryField 不是公开的 VmQueryField 静态字段：{queryField}");
                            if (queryFieldMap != null)
                            {
                                if (!queryFieldMap.TryGetValue(queryField, out string? mappedCondition))
                                    errors.Add($"{itemPath}.queryField 未在 VmWorkspaceService.QueryFieldConditionKeyMap 中注册：{queryField}");
                                else if (!string.Equals(mappedCondition, conditionKey, StringComparison.Ordinal))
                                    errors.Add($"{itemPath}.queryField ({queryField}) 映射到条件键 {mappedCondition}，与声明的 {conditionKey} 不一致。");
                            }
                        }

                        string controlKind = ReadRequiredString(item, "controlKind", itemPath, errors);
                        if (!ValidControlKinds.Contains(controlKind))
                            errors.Add($"{itemPath}.controlKind 无效：{controlKind}");

                        string itemTitleResxKey = ReadRequiredString(item, "titleResxKey", itemPath, errors);
                        CheckResx(itemTitleResxKey, $"{itemPath}.titleResxKey", required: true);
                        _ = ReadRequiredString(item, "zhTitle", itemPath, errors);

                        string? itemHelpResxKey = ReadOptionalString(item, "helpResxKey", itemPath, errors);
                        CheckResx(itemHelpResxKey, $"{itemPath}.helpResxKey", required: false);
                        _ = ReadOptionalString(item, "zhHelp", itemPath, errors);

                        string? writeApi = ReadOptionalString(item, "writeApi", itemPath, errors);
                        if (writeApi is not null && !publicMethods.Contains(writeApi))
                            errors.Add($"{itemPath}.writeApi 在 Core 公开 API 中不存在：{writeApi}");

                        string? glyphKey = ReadOptionalString(item, "glyphKey", itemPath, errors);
                        CheckGlyph(glyphKey, $"{itemPath}.glyphKey");

                        int span = ReadRequiredInt(item, "span", itemPath, errors);
                        if (span is not (1 or 2))
                            errors.Add($"{itemPath}.span 必须为 1 或 2，实际为 {span}。");

                        bool gen2Only = ReadOptionalBool(item, "gen2Only", itemPath, errors, defaultValue: false);

                        items.Add(new(
                            itemId,
                            wowSettingKey,
                            wowDataAttr,
                            conditionKey,
                            queryField,
                            controlKind,
                            itemTitleResxKey,
                            itemHelpResxKey,
                            writeApi,
                            glyphKey,
                            span,
                            gen2Only));
                    }
                }

                parsedSections.Add(new(secId, titleResxKey, renderMode, items.ToArray()));
            }
        }

        foreach (string requiredId in new[] { "vm.advanced.power", "vm.advanced.other", "vm.vtpm.policies" })
        {
            var found = parsedSections.FirstOrDefault(s => s.Id == requiredId);
            if (found is null || found.RenderMode != "schema")
                errors.Add($"必须包含 renderMode 为 schema 的分节：{requiredId}");
        }

        var parsedCanvases = new List<ParsedBespokeCanvas>();
        var seenCanvasIds = new HashSet<string>(StringComparer.Ordinal);
        var coveredSessions = new HashSet<string>(StringComparer.Ordinal);
        if (!root.TryGetProperty("bespokeCanvases", out var canvasArr) || canvasArr.ValueKind != JsonValueKind.Array)
        {
            errors.Add("UiSchema.json 缺少 bespokeCanvases 数组。");
        }
        else
        {
            int cIdx = 0;
            foreach (var canvas in canvasArr.EnumerateArray())
            {
                string cPath = $"bespokeCanvases[{cIdx++}]";
                string id = ReadRequiredString(canvas, "id", cPath, errors);
                if (id.Length > 0 && !seenCanvasIds.Add(id))
                    errors.Add($"{cPath} 存在重复 canvas id：{id}");
                string titleResxKey = ReadRequiredString(canvas, "titleResxKey", cPath, errors);
                CheckResx(titleResxKey, $"{cPath}.titleResxKey", required: true);
                _ = ReadRequiredString(canvas, "zhTitle", cPath, errors);
                string winUiView = ReadRequiredString(canvas, "winUiView", cPath, errors);
                string wowModule = ReadRequiredString(canvas, "wowModule", cPath, errors);
                string[] sessions = ReadStringArray(canvas, "coreSessions", cPath, errors, requireNonEmpty: false);
                foreach (string sessionType in sessions)
                {
                    if (!publicTypeNames.Contains(sessionType))
                        errors.Add($"{cPath}.coreSessions 引用了不存在的 Core 公开类型：{sessionType}");
                    else
                        coveredSessions.Add(sessionType);
                }
                parsedCanvases.Add(new(id, titleResxKey, winUiView, wowModule, sessions));
            }
        }

        foreach (string requiredSession in RequiredCoreSessions)
        {
            if (!coveredSessions.Contains(requiredSession))
                errors.Add($"bespokeCanvases 未覆盖必需的 Core 会话类型：{requiredSession}");
        }

        if (errors.Count > 0)
            throw new InvalidOperationException("UiSchema.json 校验失败：\n" + string.Join("\n", errors));

        var parsed = new ParsedUiSchema(
            SchemaVersion: schemaVersion,
            SourceSha256: sourceSha256,
            Shell: shell,
            VmTabs: vmTabs,
            VmDeviceSubNav: vmDeviceSubNav,
            VmAdvancedSubNav: vmAdvancedSubNav,
            HostTabs: hostTabs,
            HostSubNav: hostSubNav,
            SettingsSubNav: settingsSubNav,
            TitlebarSlotCount: titlebarSlotCount,
            TitlebarButtonCount: titlebarButtonCount,
            DefaultVisibleCount: defaultVisibleCount,
            Switcher: switcher,
            TitlebarSlots: titlebarSlots,
            FullscreenCapsuleSlots: capsuleSlots,
            ForbiddenLegacyIds: forbiddenLegacyIds,
            Sections: parsedSections.ToArray(),
            BespokeCanvases: parsedCanvases.ToArray());

        string code = RenderUiSchemaCatalogCs(parsed);
        VerifyAsciiOnlyGeneratedCode(code);
        return (parsed, code);
    }

    private static void ValidateForbiddenPunctuation(JsonElement element, string path, List<string> errors)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                    ValidateForbiddenPunctuation(prop.Value, $"{path}.{prop.Name}", errors);
                break;
            case JsonValueKind.Array:
                int i = 0;
                foreach (var item in element.EnumerateArray())
                    ValidateForbiddenPunctuation(item, $"{path}[{i++}]", errors);
                break;
            case JsonValueKind.String:
                string raw = element.GetString() ?? string.Empty;
                string stripped = Regex.Replace(raw, @"&(?:#x[0-9A-Fa-f]+|#[0-9]+|[A-Za-z][A-Za-z0-9]+);", "");
                stripped = Regex.Replace(stripped, @"\*\.[\w]+(?:;\*\.[\w]+)+", "");
                if (stripped.IndexOfAny([';', '；', '·']) >= 0)
                    errors.Add($"{path} 包含禁用标点（分号或间隔号）：{raw}");
                break;
        }
    }

    private static HashSet<string> LoadTokenGlyphKeys(string coreRoot, List<string> errors)
    {
        string tokensPath = DocumentationFile(coreRoot, "Tokens.json");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(tokensPath))
        {
            errors.Add($"未找到 Tokens.json：{tokensPath}");
            return keys;
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(tokensPath, Encoding.UTF8));
        if (doc.RootElement.TryGetProperty("glyphs", out var glyphs) && glyphs.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in glyphs.EnumerateObject())
                keys.Add(prop.Name);
        }
        else
        {
            errors.Add("Tokens.json 缺少 glyphs 对象。");
        }
        return keys;
    }

    private static (Dictionary<string, string> En, Dictionary<string, string> Zh) LoadAppResxTables(string coreRoot, List<string> errors)
    {
        string locDir = Path.Combine(RepositoryRoot(coreRoot), "src", "ExHyperV.App", "Localization");
        Dictionary<string, string> ReadOne(string fileName)
        {
            string full = Path.Combine(locDir, fileName);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(full))
            {
                errors.Add($"未找到应用资源文件：{full}");
                return map;
            }
            var xdoc = XDocument.Load(full);
            foreach (var data in xdoc.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
            {
                string? name = (string?)data.Attribute("name");
                if (!string.IsNullOrEmpty(name))
                    map[name] = data.Element("value")?.Value ?? string.Empty;
            }
            return map;
        }
        return (ReadOne("Strings.resx"), ReadOne("Strings.zh-CN.resx"));
    }

    private static IReadOnlyDictionary<string, string>? LoadQueryFieldConditionKeyMap()
    {
        var prop = typeof(VmWorkspaceService).GetProperty(
            "QueryFieldConditionKeyMap",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        return prop?.GetValue(null) as IReadOnlyDictionary<string, string>;
    }

    private static HashSet<string> CollectPublicQueryFields(ScanResult scan)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in scan.Types)
        {
            foreach (var member in type.Members)
            {
                if (member.Kind != "字段") continue;
                var field = type.Symbol.GetMembers(member.Name).OfType<IFieldSymbol>().SingleOrDefault();
                if (field is { IsStatic: true }
                    && field.Type is INamedTypeSymbol { Name: "VmQueryField", Arity: 1 } ft
                    && ft.ContainingNamespace.ToDisplayString() == "ExHyperV.Services")
                {
                    set.Add(type.Symbol.Name + "." + member.Name);
                }
            }
        }
        return set;
    }

    private static HashSet<string> CollectPublicMethods(ScanResult scan)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in scan.Types)
        {
            foreach (var member in type.Members)
            {
                if (member.Kind != "方法") continue;
                set.Add(type.Symbol.Name + "." + member.Name);
                set.Add(type.Name + "." + member.Name);
            }
        }
        return set;
    }

    private static string ReadRequiredString(JsonElement obj, string propName, string path, List<string> errors)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{path}.{propName} 必须是非空字符串。");
            return string.Empty;
        }
        string val = prop.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(val))
            errors.Add($"{path}.{propName} 不能为空白。");
        return val;
    }

    private static string? ReadOptionalString(JsonElement obj, string propName, string path, List<string> errors)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return null;
        if (prop.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{path}.{propName} 必须是字符串或 null。");
            return null;
        }
        return prop.GetString();
    }

    private static int ReadRequiredInt(JsonElement obj, string propName, string path, List<string> errors)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int val))
        {
            errors.Add($"{path}.{propName} 必须是整数。");
            return 0;
        }
        return val;
    }

    private static bool ReadRequiredBool(JsonElement obj, string propName, string path, List<string> errors)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors.Add($"{path}.{propName} 必须是布尔值。");
            return false;
        }
        return prop.GetBoolean();
    }

    private static bool ReadOptionalBool(JsonElement obj, string propName, string path, List<string> errors, bool defaultValue)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors.Add($"{path}.{propName} 必须是布尔值。");
            return defaultValue;
        }
        return prop.GetBoolean();
    }

    private static string[] ReadStringArray(JsonElement obj, string propName, string path, List<string> errors, bool requireNonEmpty)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{path}.{propName} 必须是字符串数组。");
            return [];
        }
        var items = new List<string>();
        int idx = 0;
        foreach (var el in prop.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(el.GetString()))
                errors.Add($"{path}.{propName}[{idx}] 必须是非空字符串。");
            else
                items.Add(el.GetString()!);
            idx++;
        }
        if (requireNonEmpty && items.Count == 0)
            errors.Add($"{path}.{propName} 不能为空数组。");
        return items.ToArray();
    }

    private static void VerifyAsciiOnlyGeneratedCode(string code)
    {
        char[] fullwidthPunctuation = ['，', '。', '、', '：', '！', '？', '（', '）', '「', '」', '【', '】'];
        foreach (char ch in code)
        {
            if (ch is >= '\u3400' and <= '\u9fff' || Array.IndexOf(fullwidthPunctuation, ch) >= 0)
                throw new InvalidOperationException("UiSchemaCatalog.g.cs 不允许包含中文字符或全角标点，展示文案必须通过 L10n.Get 解析。");
        }
    }

    private static string CsLiteral(string? value)
    {
        if (value is null) return "null";
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append(@"\r"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\t': sb.Append(@"\t"); break;
                default: sb.Append(ch); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string CsStringArray(string[] values) =>
        values.Length == 0
            ? "System.Array.Empty<string>()"
            : "new string[] { " + string.Join(", ", values.Select(CsLiteral)) + " }";

    private static string SectionFieldName(string sectionId) => sectionId switch
    {
        "vm.advanced.power" => "PowerSection",
        "vm.advanced.other" => "OtherSection",
        "vm.vtpm.policies" => "VtpmPoliciesSection",
        _ => "Section_" + Regex.Replace(sectionId, @"[^A-Za-z0-9]", "_")
    };

    private static string RenderUiSchemaCatalogCs(ParsedUiSchema schema)
    {
        var sb = new StringBuilder(16384);
        sb.Append("// <auto-generated />\n");
        sb.Append("// Generated from src/ExHyperV.Core/Contracts/UiSchema.json by ExHyperV.Core Contracts Generator.\n");
        sb.Append("// Zero-reflection static catalog for NativeAOT compatibility. Display text is resolved via L10n.Get.\n");
        sb.Append("#nullable enable\n\n");
        sb.Append("namespace ExHyperV.App.UI.Schema;\n\n");

        sb.Append("internal enum UiControlKind\n{\n");
        sb.Append("    Toggle,\n");
        sb.Append("    SegmentedPill,\n");
        sb.Append("    EnergySlider,\n");
        sb.Append("    NumericStep,\n");
        sb.Append("    TextBox,\n");
        sb.Append("    Combo\n");
        sb.Append("}\n\n");

        sb.Append("internal enum UiSectionRenderMode\n{\n");
        sb.Append("    Schema,\n");
        sb.Append("    Catalog\n");
        sb.Append("}\n\n");

        sb.Append("internal sealed record UiSchemaFieldDescriptor(\n");
        sb.Append("    string Id,\n");
        sb.Append("    string WowSettingKey,\n");
        sb.Append("    string WowDataAttr,\n");
        sb.Append("    string ConditionKey,\n");
        sb.Append("    string? QueryField,\n");
        sb.Append("    UiControlKind ControlKind,\n");
        sb.Append("    string TitleResxKey,\n");
        sb.Append("    string? HelpResxKey,\n");
        sb.Append("    string? WriteApi,\n");
        sb.Append("    string? GlyphKey,\n");
        sb.Append("    int Span,\n");
        sb.Append("    bool Gen2Only);\n\n");

        sb.Append("internal sealed record UiSchemaSectionDescriptor(\n");
        sb.Append("    string Id,\n");
        sb.Append("    string TitleResxKey,\n");
        sb.Append("    UiSectionRenderMode RenderMode,\n");
        sb.Append("    UiSchemaFieldDescriptor[] Items);\n\n");

        sb.Append("internal sealed record UiSchemaNavItem(\n");
        sb.Append("    string Id,\n");
        sb.Append("    string RouteKey,\n");
        sb.Append("    string? Group,\n");
        sb.Append("    string? TitleResxKey,\n");
        sb.Append("    string? GlyphKey,\n");
        sb.Append("    bool WowOnly);\n\n");

        sb.Append("internal sealed record UiSchemaConsoleSlot(\n");
        sb.Append("    string Id,\n");
        sb.Append("    string[] XamlNames,\n");
        sb.Append("    string[] WowIds,\n");
        sb.Append("    bool Split,\n");
        sb.Append("    string? GlyphKey,\n");
        sb.Append("    bool DefaultVisible);\n\n");

        sb.Append("internal sealed record UiSchemaBespokeCanvas(\n");
        sb.Append("    string Id,\n");
        sb.Append("    string TitleResxKey,\n");
        sb.Append("    string WinUiView,\n");
        sb.Append("    string WowModule,\n");
        sb.Append("    string[] CoreSessions);\n\n");

        sb.Append("internal static class UiSchemaCatalog\n{\n");
        sb.Append($"    internal const int SchemaVersion = {schema.SchemaVersion};\n");
        sb.Append($"    internal const string SourceSha256 = {CsLiteral(schema.SourceSha256)};\n");
        sb.Append($"    internal const int ConsoleTitlebarSlotCount = {schema.TitlebarSlotCount};\n");
        sb.Append($"    internal const int ConsoleTitlebarButtonCount = {schema.TitlebarButtonCount};\n");
        sb.Append($"    internal const int ConsoleCapsuleDefaultVisibleCount = {schema.DefaultVisibleCount};\n\n");

        void EmitNav(string fieldName, ParsedNavItem[] items)
        {
            sb.Append($"    internal static readonly UiSchemaNavItem[] {fieldName} = new UiSchemaNavItem[]\n    {{\n");
            foreach (var item in items)
            {
                sb.Append("        new(");
                sb.Append($"{CsLiteral(item.Id)}, ");
                sb.Append($"{CsLiteral(item.RouteKey)}, ");
                sb.Append($"{CsLiteral(item.Group)}, ");
                sb.Append($"{CsLiteral(item.TitleResxKey)}, ");
                sb.Append($"{CsLiteral(item.GlyphKey)}, ");
                sb.Append(item.WowOnly ? "true" : "false");
                sb.Append("),\n");
            }
            sb.Append("    };\n\n");
        }

        EmitNav("ShellNavigation", schema.Shell);
        EmitNav("VmTabs", schema.VmTabs);
        EmitNav("VmDeviceSubNav", schema.VmDeviceSubNav);
        EmitNav("VmAdvancedSubNav", schema.VmAdvancedSubNav);
        EmitNav("HostTabs", schema.HostTabs);
        EmitNav("HostSubNav", schema.HostSubNav);
        EmitNav("SettingsSubNav", schema.SettingsSubNav);

        void EmitConsoleSlotInline(ParsedConsoleSlot slot, string indent)
        {
            sb.Append($"{indent}new(");
            sb.Append($"{CsLiteral(slot.Id)}, ");
            sb.Append($"{CsStringArray(slot.XamlNames)}, ");
            sb.Append($"{CsStringArray(slot.WowIds)}, ");
            sb.Append(slot.Split ? "true, " : "false, ");
            sb.Append($"{CsLiteral(slot.GlyphKey)}, ");
            sb.Append(slot.DefaultVisible ? "true)" : "false)");
        }

        sb.Append("    internal static readonly UiSchemaConsoleSlot ConsoleSwitcher =\n");
        EmitConsoleSlotInline(schema.Switcher, "        ");
        sb.Append(";\n\n");

        sb.Append("    internal static readonly UiSchemaConsoleSlot[] ConsoleTitlebarSlots = new UiSchemaConsoleSlot[]\n    {\n");
        foreach (var slot in schema.TitlebarSlots)
        {
            EmitConsoleSlotInline(slot, "        ");
            sb.Append(",\n");
        }
        sb.Append("    };\n\n");

        sb.Append("    internal static readonly UiSchemaConsoleSlot[] ConsoleFullscreenCapsuleSlots = new UiSchemaConsoleSlot[]\n    {\n");
        foreach (var slot in schema.FullscreenCapsuleSlots)
        {
            EmitConsoleSlotInline(slot, "        ");
            sb.Append(",\n");
        }
        sb.Append("    };\n\n");

        sb.Append("    internal static readonly string[] ForbiddenLegacyConsoleIds = new string[]\n    {\n");
        foreach (string legacyId in schema.ForbiddenLegacyIds)
            sb.Append($"        {CsLiteral(legacyId)},\n");
        sb.Append("    };\n\n");

        foreach (var sec in schema.Sections)
        {
            string fieldName = SectionFieldName(sec.Id);
            string accessibility = fieldName is "PowerSection" or "OtherSection" or "VtpmPoliciesSection" ? "internal" : "private";
            string modeEnum = sec.RenderMode == "schema" ? "UiSectionRenderMode.Schema" : "UiSectionRenderMode.Catalog";
            sb.Append($"    {accessibility} static readonly UiSchemaSectionDescriptor {fieldName} = new(\n");
            sb.Append($"        {CsLiteral(sec.Id)},\n");
            sb.Append($"        {CsLiteral(sec.TitleResxKey)},\n");
            sb.Append($"        {modeEnum},\n");
            sb.Append("        new UiSchemaFieldDescriptor[]\n        {\n");
            foreach (var item in sec.Items)
            {
                sb.Append("            new(");
                sb.Append($"{CsLiteral(item.Id)}, ");
                sb.Append($"{CsLiteral(item.WowSettingKey)}, ");
                sb.Append($"{CsLiteral(item.WowDataAttr)}, ");
                sb.Append($"{CsLiteral(item.ConditionKey)}, ");
                sb.Append($"{CsLiteral(item.QueryField)}, ");
                sb.Append($"UiControlKind.{item.ControlKind}, ");
                sb.Append($"{CsLiteral(item.TitleResxKey)}, ");
                sb.Append($"{CsLiteral(item.HelpResxKey)}, ");
                sb.Append($"{CsLiteral(item.WriteApi)}, ");
                sb.Append($"{CsLiteral(item.GlyphKey)}, ");
                sb.Append($"{item.Span}, ");
                sb.Append(item.Gen2Only ? "true" : "false");
                sb.Append("),\n");
            }
            sb.Append("        });\n\n");
        }

        sb.Append("    internal static readonly UiSchemaSectionDescriptor[] Sections = new UiSchemaSectionDescriptor[]\n    {\n");
        foreach (var sec in schema.Sections)
            sb.Append($"        {SectionFieldName(sec.Id)},\n");
        sb.Append("    };\n\n");

        sb.Append("    internal static readonly UiSchemaBespokeCanvas[] BespokeCanvases = new UiSchemaBespokeCanvas[]\n    {\n");
        foreach (var canvas in schema.BespokeCanvases)
        {
            sb.Append("        new(");
            sb.Append($"{CsLiteral(canvas.Id)}, ");
            sb.Append($"{CsLiteral(canvas.TitleResxKey)}, ");
            sb.Append($"{CsLiteral(canvas.WinUiView)}, ");
            sb.Append($"{CsLiteral(canvas.WowModule)}, ");
            sb.Append($"{CsStringArray(canvas.CoreSessions)}");
            sb.Append("),\n");
        }
        sb.Append("    };\n\n");

        sb.Append("    internal static UiSchemaSectionDescriptor? GetSection(string id)\n    {\n");
        sb.Append("        for (int i = 0; i < Sections.Length; i++)\n        {\n");
        sb.Append("            if (string.Equals(Sections[i].Id, id, System.StringComparison.Ordinal))\n");
        sb.Append("                return Sections[i];\n");
        sb.Append("        }\n");
        sb.Append("        return null;\n");
        sb.Append("    }\n");
        sb.Append("}\n");
        return sb.ToString();
    }
}
