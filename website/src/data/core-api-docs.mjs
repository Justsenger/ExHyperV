import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

function resolveApiJsonPath() {
  const cwd = process.cwd();
  const candidates = [
    path.resolve(cwd, '../src/ExHyperV.Core/Contracts/API.json'),
    path.resolve(cwd, 'src/ExHyperV.Core/Contracts/API.json'),
    path.resolve(cwd, 'public/api/API.json'),
    path.resolve(cwd, 'website/public/api/API.json'),
    path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../src/ExHyperV.Core/Contracts/API.json'),
  ];
  return candidates.find((candidate) => existsSync(candidate)) || candidates[0];
}

const SLUG_DICTIONARY = {
  // VM Instance operations
  '管理层面 / 虚拟机 / 实例 / 创建': 'vm/instances/create',
  '管理层面 / 虚拟机 / 实例 / 删除': 'vm/instances/delete',
  '管理层面 / 虚拟机 / 实例 / 导入': 'vm/instances/import',
  '管理层面 / 虚拟机 / 实例 / 导出': 'vm/instances/export',
  '管理层面 / 虚拟机 / 实例 / 升级': 'vm/instances/upgrade',
  // VM Capabilities
  '管理层面 / 虚拟机 / 基本信息': 'vm/basic',
  '管理层面 / 虚拟机 / 自定义数据': 'vm/custom-data',
  '管理层面 / 虚拟机 / 处理器': 'vm/processor',
  '管理层面 / 虚拟机 / 内存': 'vm/memory',
  '管理层面 / 虚拟机 / 存储': 'vm/storage',
  '管理层面 / 虚拟机 / 网络': 'vm/network',
  '管理层面 / 虚拟机 / GPU': 'vm/gpu',
  '管理层面 / 虚拟机 / PCIe': 'vm/pcie',
  '管理层面 / 虚拟机 / 串口': 'vm/serial',
  '管理层面 / 虚拟机 / 引导': 'vm/boot',
  '管理层面 / 虚拟机 / 安全': 'vm/security',
  '管理层面 / 虚拟机 / 显示': 'vm/display',
  '管理层面 / 虚拟机 / MMIO': 'vm/mmio',
  '管理层面 / 虚拟机 / 控制台': 'vm/console',
  '管理层面 / 虚拟机 / 电源': 'vm/power',
  '管理层面 / 虚拟机 / 快照': 'vm/snapshot',
  // Host Capabilities
  '管理层面 / 宿主 / 基本信息': 'host/basic',
  '管理层面 / 宿主 / 处理器': 'host/processor',
  '管理层面 / 宿主 / 处理器组': 'host/processor-group',
  '管理层面 / 宿主 / 内存': 'host/memory',
  '管理层面 / 宿主 / 存储': 'host/storage',
  '管理层面 / 宿主 / 网络': 'host/network',
  '管理层面 / 宿主 / GPU': 'host/gpu',
  '管理层面 / 宿主 / PCIe': 'host/pcie',
  '管理层面 / 宿主 / 调度器': 'host/scheduler',
  '管理层面 / 宿主 / 电源': 'host/power',
  '管理层面 / 宿主 / Hyper-V': 'host/hyperv',
  '管理层面 / 宿主 / 控制台': 'host/console',
  '管理层面 / 宿主 / 分组': 'host/groups',
  '管理层面 / 宿主 / ARP 嗅探': 'host/arp',
  '管理层面 / 宿主 / OpenHCL': 'host/openhcl',
  '管理层面 / 宿主 / 系统产品类型': 'host/product-type',
  // Tools
  '管理层面 / 工具 / VMCX 文件': 'tools/vmcx',
  '管理层面 / 工具 / ISO 构建': 'tools/iso',
  '管理层面 / 工具 / 磁盘分区解析': 'tools/disk-partition',
  // Business / Console Layer
  '业务层面 / 连接': 'business/connection',
  '业务层面 / 视频': 'business/video',
  '业务层面 / 控制': 'business/control',
  '业务层面 / 剪贴板': 'business/clipboard',
  '业务层面 / 音频': 'business/audio',
};

let cachedModel = null;

function escape(value) {
  return String(value ?? '').replace(/[&<>"']/g, (char) => ({
    '&': '&amp;',
    '<': '&lt;',
    '>': '&gt;',
    '"': '&quot;',
    "'": '&#39;',
  }[char]));
}

function stripTags(html) {
  return String(html ?? '')
    .replace(/<[^>]+>/g, '')
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&#39;/g, "'")
    .replace(/&amp;/g, '&')
    .replace(/\s+/g, ' ')
    .trim();
}

function sanitizeApiHtmlProse(html) {
  return String(html ?? '')
    .split(/(<pre\b[\s\S]*?<\/pre>|<code\b[\s\S]*?<\/code>)/gi)
    .map((segment, index) => {
      if (index % 2 === 1) return segment;
      return segment
        .replace(/\s*(?:&#183;|&#xb7;|\u00b7)\s*/gi, ' / ')
        .replace(/；/g, '，');
    })
    .join('');
}

function extractHeadings(html) {
  const headings = [];
  const seen = new Set();
  for (const match of html.matchAll(/<h([23])\b[^>]*\bid="([^"]+)"[^>]*>([\s\S]*?)<\/h\1>/gi)) {
    const depth = Number(match[1]);
    const slug = match[2];
    const text = stripTags(match[3]);
    if (!slug || !text || seen.has(slug)) continue;
    seen.add(slug);
    headings.push({ depth, slug, text });
  }
  return headings;
}

export function loadCoreApiDocs() {
  if (cachedModel && process.env.NODE_ENV === 'production') return cachedModel;

  const jsonPath = resolveApiJsonPath();
  const data = JSON.parse(readFileSync(jsonPath, 'utf8'));
  const types = data.types || [];
  const typeMap = new Map(types.map((type) => [type.id, type]));
  const memberMap = new Map();
  for (const type of types) {
    for (const member of type.members || []) {
      memberMap.set(member.id, { type, member });
    }
  }

  const fieldsByEnum = new Map();
  const fieldsByExpression = new Map();
  for (const { member } of memberMap.values()) {
    if (member.queryField) {
      fieldsByExpression.set(member.queryField.expression, member);
      const enumId = member.queryField.enumTypeId;
      if (enumId) {
        if (!fieldsByEnum.has(enumId)) fieldsByEnum.set(enumId, []);
        fieldsByEnum.get(enumId).push(member);
      }
    }
  }
  const enumOwners = new Map(
    [...fieldsByEnum].filter(([, fields]) => fields.length === 1).map(([id, fields]) => [id, fields[0]]),
  );
  const referenceTargets = new Map();
  for (const [enumId, field] of enumOwners) {
    referenceTargets.set(enumId, field.id);
    for (const value of typeMap.get(enumId)?.members || []) {
      referenceTargets.set(value.id, `${field.id}--${value.id}`);
    }
  }
  const referenceTarget = (id) => referenceTargets.get(id) || referenceTargets.get(String(id).split('--')[0]) || id;

  const categories = data.categories || [];
  const pathKey = (p) => p.join(' / ');
  const displayPath = (p) => (
    p[0] === '管理层面' && ['虚拟机', '宿主'].includes(p[1]) && ['查询', '修改'].includes(p[2])
      ? [...p.slice(0, 2), ...p.slice(3)]
      : p
  );
  const typePaths = (type) => type.navigationPaths || [];
  const memberPaths = (member) => member.navigationPaths || [member.navigationPath || []];
  const insideArea = (p, area) => !area || pathKey(p) === area || pathKey(p).startsWith(area + ' / ');

  const queryPath = data.queryPath || ['管理层面', '虚拟机', '查询'];
  const queryKey = pathKey(queryPath);
  const queryTypes = types.filter((type) => typePaths(type).some((p) => insideArea(p, queryKey)));
  const queryMethod = queryTypes.find((type) => type.shortName === 'VmQueryService').members.find((member) => member.name === 'QueryAsync');
  const queryEntries = types.flatMap((type) => (type.members || []).filter((member) => member.queryEntry).map((member) => ({ type, member, ...member.queryEntry })));
  const queryGroups = categories
    .filter((category) => insideArea(category.path, queryKey) && category.path.length > queryPath.length)
    .map((category) => ({
      ...category,
      entries: queryEntries.filter((entry) => entry.category === category.path.at(-1)),
      fields: types
        .flatMap((type) => (type.members || [])
          .filter((member) => member.queryField && pathKey(member.navigationPath) === category.area)
          .map((member) => ({ type, member, ...member.queryField })))
        .sort((left, right) => Number(left.type.shortName === 'VmAffinityFields') - Number(right.type.shortName === 'VmAffinityFields')
          || left.type.source.localeCompare(right.type.source, 'en')
          || left.order - right.order),
    }))
    .filter((group) => group.fields.length || group.entries.length);

  const queryFields = types.flatMap((type) => (type.members || []).filter((member) => member.queryField).map((member) => ({ type, member, ...member.queryField })));
  const hostEntries = types.flatMap((type) => (type.members || []).filter((member) => member.hostEntry).map((member) => ({ type, member, ...member.hostEntry }))).sort((a, b) => a.order - b.order);
  const hostEntryMap = new Map(hostEntries.map((entry) => [entry.member.id, entry]));
  const hostGroups = (area) => categories
    .filter((category) => category.path.length === 4 && category.path[1] === '宿主' && category.path[2] === area)
    .map((category) => ({ ...category, entries: hostEntries.filter((entry) => entry.area === area && entry.category === category.path[3]) }))
    .filter((group) => group.entries.length);
  const hostReadGroups = hostGroups('查询');
  const hostWriteGroups = hostGroups('修改');

  const modificationPath = [...queryPath.slice(0, -1), '修改'];
  const modificationKey = pathKey(modificationPath);
  const modificationFields = queryFields.map((field) => ({ ...field, id: 'modify-' + field.member.id, change: field.member.modification }));
  const editableFields = modificationFields.filter((field) => ['supported', 'unavailable'].includes(field.change.kind));
  const allModificationActions = types.flatMap((type) => (type.members || []).filter((member) => member.editEntry).map((member) => ({ type, member, ...member.editEntry })));
  const modificationActions = allModificationActions.filter((action) => memberPaths(action.member).some((p) => insideArea(p, modificationKey)));
  const modificationGroups = categories
    .filter((category) => insideArea(category.path, modificationKey) && category.path.length > modificationPath.length)
    .map((group) => ({
      ...group,
      fields: editableFields
        .filter((field) => field.category === group.path.at(-1))
        .sort((left, right) => Number(left.type.shortName === 'VmAffinityFields') - Number(right.type.shortName === 'VmAffinityFields')
          || left.type.source.localeCompare(right.type.source, 'en')
          || left.order - right.order),
      actions: modificationActions.filter((action) => action.category === group.path.at(-1)).sort((left, right) => left.order - right.order),
    }));

  const instancePath = [...queryPath.slice(0, -1), '实例'];
  const instanceKey = pathKey(instancePath);
  const instanceEntries = types
    .flatMap((type) => (type.members || []).filter((member) => member.instanceEntry).map((member) => ({ type, member, id: 'instance-' + member.id, ...member.instanceEntry })))
    .sort((a, b) => a.order - b.order || a.member.id.localeCompare(b.member.id));
  const groupedInstanceEntries = new Map();
  for (const entry of instanceEntries) {
    const key = JSON.stringify([entry.category, entry.label]);
    if (!groupedInstanceEntries.has(key)) groupedInstanceEntries.set(key, { ...entry, variants: [] });
    groupedInstanceEntries.get(key).variants.push(entry);
  }
  const instanceActions = [...groupedInstanceEntries.values()];
  const instanceGroups = categories
    .filter((category) => !category.isEmpty && insideArea(category.path, instanceKey) && category.path.length === instancePath.length + 1)
    .map((group) => ({ ...group, actions: instanceActions.filter((action) => memberPaths(action.member).some((p) => pathKey(p) === group.area)) }))
    .filter((group) => group.actions.length > 0);
  const orderedInstanceActions = instanceGroups.flatMap((group) => group.actions);
  const instanceGroupFor = (action) => instanceGroups.find((group) => group.actions.includes(action));

  const referenceGroups = categories.filter((category) => !category.isEmpty && (
    (category.path[0] === '业务层面' && category.path.length === 2)
    || (category.path[0] === '管理层面' && category.path[1] === '工具' && category.path.length === 3)
    || (category.path[0] === '管理层面' && category.path[1] === '虚拟机' && category.path.length === 3 && !['查询', '修改', '实例'].includes(category.path[2]))
  ));

  const managementByPath = new Map();
  const managementSources = new Map([...queryGroups, ...modificationGroups, ...hostReadGroups, ...hostWriteGroups].map((group) => [group.id, group]));
  for (const category of categories.filter((c) => c.path[0] === '管理层面' && ['虚拟机', '宿主'].includes(c.path[1]) && ['查询', '修改'].includes(c.path[2]) && c.path.length === 4)) {
    const source = managementSources.get(category.id) || category;
    const p = displayPath(source.path);
    const area = pathKey(p);
    if (!managementByPath.has(area)) managementByPath.set(area, { id: source.id, path: p, area, kind: 'management', sources: [], fields: [], methods: [] });
    managementByPath.get(area).sources.push(source);
  }
  const managementGroups = [...managementByPath.values()];
  for (const group of managementGroups) {
    const areas = new Set(group.sources.map((source) => source.area));
    const fields = new Map();
    const methods = new Map();
    const addMethod = (type, member, label) => {
      if (member?.presentation.callable && !methods.has(member.id)) {
        methods.set(member.id, { type, member, label: member.displayName || label });
      }
    };
    for (const source of group.sources) {
      for (const field of source.fields || []) {
        if (field.member.queryField && !fields.has(field.member.id)) {
          fields.set(field.member.id, { type: field.type, member: field.member, label: field.label });
        }
      }
      for (const entry of [...(source.entries || []), ...(source.actions || [])]) {
        if (entry.member.presentation.callable) addMethod(entry.type, entry.member, entry.label);
        else if (!fields.has(entry.member.id)) fields.set(entry.member.id, entry);
        for (const reference of [entry.reader, entry.related].filter(Boolean)) {
          const target = memberMap.get(reference.id);
          if (target) addMethod(target.type, target.member, hostEntryMap.get(reference.id)?.label);
        }
      }
    }
    for (const type of types) {
      for (const member of type.members || []) {
        if (
          memberPaths(member).some((p) => areas.has(pathKey(p)))
          && member.presentation.callable
          && type.role === 'entry'
          && !['ToString', 'Equals', 'GetHashCode'].includes(member.name)
          && !['构造函数', '构造器', '主构造器', '运算符'].includes(member.kind)
        ) {
          addMethod(type, member, member.queryEntry?.label || member.editEntry?.label || member.hostEntry?.label);
        }
      }
    }
    if (group.path[1] === '虚拟机' && fields.size) {
      methods.set(queryMethod.id, { type: memberMap.get(queryMethod.id).type, member: queryMethod, label: queryMethod.displayName });
    }
    group.fields = [...fields.values()];
    group.methods = [...methods.values()].sort((a, b) => Number(b.member.id === queryMethod.id) - Number(a.member.id === queryMethod.id)
      || Number(b.member.isPrimary) - Number(a.member.isPrimary));
  }

  const nonEmptyManagementGroups = managementGroups.filter((group) => (
    group.fields.length > 0
    || group.methods.length > 0
    || (group.path[1] === '宿主' && (data.hostUsage || []).some((usage) => ['查询', '修改'].includes(usage.area) && usage.category === group.path.at(-1)))
  ));
  const managementAliases = new Map(nonEmptyManagementGroups.flatMap((group) => group.sources.map((source) => [source.id, group.id])));
  const groupPages = [
    ...nonEmptyManagementGroups,
    ...instanceGroups.map((group) => ({ ...group, kind: 'instance' })),
    ...referenceGroups.map((group) => ({ ...group, kind: 'reference' })),
  ];
  const pageForMember = new Map();
  for (const group of groupPages) {
    for (const field of group.fields || []) pageForMember.set(field.id || field.member.id, group);
    for (const entry of group.entries || []) pageForMember.set(entry.member.id, group);
    for (const method of group.methods || []) if (!pageForMember.has(method.member.id)) pageForMember.set(method.member.id, group);
    if (group.kind === 'management') {
      for (const field of group.fields) {
        pageForMember.set(field.member.id, group);
        pageForMember.set('modify-' + field.member.id, group);
      }
    }
    for (const action of group.actions || []) {
      if (group.kind === 'instance') {
        for (const variant of action.variants) {
          pageForMember.set(variant.id, group);
          pageForMember.set(variant.member.id, group);
        }
      } else {
        pageForMember.set(action.member.id, group);
      }
    }
  }

  const contractHomes = new Map();
  const contractRoots = new Map();
  const basicInformationPage = managementGroups.find((group) => group.path[1] === '虚拟机' && group.path.at(-1) === '基本信息')?.id;
  const fieldReferences = new Map();
  const capabilityReferences = new Map();
  const processorCapabilities = {
    ProcessorCount: 'Count', ResourceReservation: 'Reservation', ResourceLimit: 'Limit', SchedulingWeight: 'RelativeWeight',
    NestedVirtualization: 'ExposeVirtualizationExtensions', HostResourceProtection: 'EnableHostResourceProtection',
    MigrationCompatibility: 'CompatibilityForMigrationEnabled', MigrationFeatureSet: 'CompatibilityForMigrationMode',
    LegacyOperatingSystemCompatibility: 'CompatibilityForOlderOperatingSystemsEnabled', SimultaneousMultithreading: 'SmtMode',
    SpeculationControlPolicy: 'DisableSpeculationControls', ArchitecturalPerformanceMonitoring: 'EnablePerfmonArchPmu',
    ActivityCounters: 'AllowAcountMcount', ProcessorBrand: 'CpuBrandString', InterruptControllerMode: 'ApicMode',
    L3CacheAssociativity: 'L3CacheWays', L3ProcessorDistribution: 'L3DistributionPolicy', LargePageMitigation: 'PageShatterMode',
    FrequencyMaximum: 'PerfCpuFreqCapMhz', FrequencyMinimum: 'PerfCpuFreqMinMhz', DesiredFrequency: 'PerfCpuFreqDesiredMhz',
    EnergyPerformancePreference: 'PerfCpuEnergyPerformancePreference', AutonomousActivityWindow: 'PerfCpuAutonomousActivityWindow',
    IgnoreHostFrequencyMaximum: 'PerfCpuIgnoreHostMaxFrequency', PerformanceMonitoring: 'EnablePerfmonPmu',
    LastBranchRecording: 'EnablePerfmonLbr', PreciseEventSampling: 'EnablePerfmonPebs', InstructionTracing: 'EnablePerfmonIpt',
    HardwareIsolation: 'HardwareIsolationExtensionsEnabled', HardwareIsolatedGuestLimit: 'MaxHwIsolatedGuests',
    ProcessorClustersPerSocket: 'MaxClusterCountPerSocket', ProcessorsPerL3Domain: 'MaxProcessorCountPerL3',
    ProcessorsPerNumaNode: 'MaxProcessorsPerNumaNode', NumaNodesPerSocket: 'MaxNumaNodesPerSocket',
    PhysicalAddressWidth: 'PhysicalAddressWidth', LocalPeripheralInterruptMode: 'LpiMode',
  };
  const processorCapabilityType = types.find((type) => type.shortName === 'VmProcessorCapability');
  const processorFields = types.find((type) => type.shortName === 'VmProcessorFields');
  const processorPage = pageForMember.get(processorFields.members[0].id);
  referenceTargets.set(processorCapabilityType.id, processorPage.id + '--fields');
  for (const capability of processorCapabilityType.members) {
    const field = processorFields.members.find((member) => member.name === processorCapabilities[capability.name]);
    if (field) {
      referenceTargets.set(capability.id, field.id);
      capabilityReferences.set(field.id, capability);
    }
  }

  const usesOf = (member) => [
    ...[...new Set((member.usage?.parameters || []).flatMap((parameter) => parameter.types))].map((id) => ({ id, slot: 'parameters' })),
    ...(member.usage?.returns || []).map((id) => ({ id, slot: 'returns' })),
    ...(member.usage?.value || []).map((id) => ({ id, slot: 'value' })),
    ...(member.usage?.exceptions || []).map((id) => ({ id, slot: 'exceptions' })),
  ];
  const memberPage = (type, member) => pageForMember.get(member.id)
    || groupPages.find((group) => group.kind === 'reference' && memberPaths(member).some((p) => insideArea(p, group.area)))
    || type;

  const roots = [...memberMap.values()].filter(({ type, member }) => type.role === 'entry'
    && member.id !== queryMethod.id
    && memberPage(type, member).id !== basicInformationPage
    && !['构造函数', '构造器', '主构造器', '运算符'].includes(member.kind)
    && !['ToString', 'Equals', 'GetHashCode'].includes(member.name)
    && memberPage(type, member));
  let candidates = roots.map((item) => ({ ...item, root: item.member.id, page: memberPage(item.type, item.member).id }));
  let pending = types.filter((type) => type.role === 'contract' && !referenceTargets.has(type.id) && !type.members.every((member) => member.queryField));
  while (candidates.length && pending.length) {
    const available = candidates.flatMap((candidate) => usesOf(candidate.member).map((use) => ({ ...candidate, ...use })));
    const assigned = [];
    for (const type of pending) {
      const choices = available.filter((use) => use.id === type.id && use.type.id !== type.id);
      const score = (use) => (use.member.queryEntry ? -40 : use.member.isPrimary ? -30 : 0)
        + (typePaths(type).some((p) => memberPaths(use.member).some((other) => pathKey(displayPath(other)) === pathKey(displayPath(p)))) ? -20 : 0)
        + ({ parameters: 3, returns: -6, value: 0, exceptions: 6 }[use.slot]);
      choices.sort((a, b) => score(a) - score(b) || a.member.id.localeCompare(b.member.id));
      if (!choices.length) continue;
      const owner = choices[0];
      contractHomes.set(type.id, { member: owner.member.id, slot: owner.slot, root: owner.root, page: owner.page });
      contractRoots.set(owner.root, owner.page);
      referenceTargets.set(type.id, `${owner.root}--type-${type.id}`);
      for (const member of type.members) referenceTargets.set(member.id, `${owner.root}--${member.id}`);
      assigned.push(type);
    }
    pending = pending.filter((type) => !contractHomes.has(type.id));
    candidates = assigned.flatMap((type) => (type.shortName === 'VmModificationCondition' ? [] : type.members.map((member) => ({ ...contractHomes.get(type.id), type, member }))));
  }

  const propertyFields = new Map();
  for (const { member: field } of memberMap.values()) {
    if (field.queryField && field.modification) {
      for (const match of field.modification.input.matchAll(/\b(\w+)\.(\w+)\b/g)) {
        for (const methodId of field.modification.memberIds) {
          const method = memberMap.get(methodId)?.member;
          const parameter = method?.usage?.parameters.find((param) => param.name === match[1]);
          for (const typeId of parameter?.types || []) {
            const property = typeMap.get(typeId)?.members.find((m) => m.name === match[2] && !m.presentation.callable);
            if (!property) continue;
            if (!propertyFields.has(property.id)) propertyFields.set(property.id, new Set());
            propertyFields.get(property.id).add(field.id);
          }
        }
      }
    }
  }
  for (const [property, fields] of propertyFields) {
    if (fields.size === 1) {
      const field = [...fields][0];
      fieldReferences.set(property, field);
      referenceTargets.set(property, field);
    }
  }
  for (const { type, member } of memberMap.values()) {
    if (type.role === 'contract' && !member.presentation.callable && pageForMember.has(member.id) && !member.queryField) {
      fieldReferences.set(member.id, member.id);
      referenceTargets.delete(member.id);
    }
  }

  const resultFieldReferences = new Map();
  const standaloneContractMembers = new Set();
  const affinityResult = types.find((type) => type.shortName === 'CpuAffinityService.AffinityState');
  if (affinityResult) {
    for (const member of affinityResult.members) {
      if (member.presentation.callable) {
        referenceTargets.delete(member.id);
        standaloneContractMembers.add(member.id);
        continue;
      }
      const owner = member.name === 'State' ? 'VmIdentityFields' : 'VmAffinityFields';
      const field = types.find((type) => type.shortName === owner)?.members.find((f) => f.name === member.name && f.queryField);
      if (field) {
        resultFieldReferences.set(member.id, field.id);
        referenceTargets.set(member.id, field.id);
      }
    }
  }

  let documentationPage = '';
  let renderedContracts = new Set();
  const shortName = (type) => type.shortName || type.name;
  const typeTitle = (type) => type.displayName;
  const groupId = (type, index) => `${type.id}--group-${index}`;
  const groupsFor = (type) => {
    const groups = new Map();
    for (const member of type.members || []) {
      const label = member.group || member.kind || '成员';
      if (!groups.has(label)) groups.set(label, []);
      groups.get(label).push(member);
    }
    const order = ['构造函数', '属性', '命令', '事件', '静态方法', '方法', '受保护方法', '字段与常量', '枚举值', '运算符'];
    const rank = (label) => {
      const idx = order.indexOf(label);
      return idx < 0 ? order.length : idx;
    };
    return [...groups].sort(([left], [right]) => rank(left) - rank(right) || left.localeCompare(right, 'zh-CN'));
  };
  const link = (id, text, className = '') => `<a href="#${escape(referenceTarget(id))}"${className ? ` class="${escape(className)}"` : ''}>${text}</a>`;
  const typeLink = (type) => link(type.id, `<code>${escape(shortName(type))}</code>`);
  const referenceRow = (label, html, className = '') => (html ? `<div${className ? ` class="${className}"` : ''}><dt>${label}</dt><dd>${html}</dd></div>` : '');

  function usageSection(html, id, level = 2) {
    return html?.trim()
      ? `<section class="capability-usage" id="${escape(id)}" aria-labelledby="${escape(id)}--heading"><h${level} class="member-group-heading" id="${escape(id)}--heading">功能说明</h${level}><div class="usage-content">${html}</div></section>`
      : '';
  }

  function hostUsageFor(areas, category) {
    return (data.hostUsage || []).filter((usage) => [areas].flat().includes(usage.area) && usage.category === category);
  }

  function hostUsageHtml(areas, category, prefix = '') {
    const usages = hostUsageFor(areas, category);
    const distinct = new Map();
    for (const usage of usages) {
      const key = JSON.stringify([usage.title, usage.html]);
      if (!distinct.has(key)) distinct.set(key, { ...usage, aliases: [] });
      distinct.get(key).aliases.push(usage.id);
    }
    const html = [...distinct.values()]
      .map((usage) => '<section class="host-usage">'
        + usage.aliases.map((id) => `<span id="${escape(prefix + id)}"></span>`).join('')
        + `<h3>${escape(usage.title)}</h3>`
        + usage.html
        + '</section>')
      .join('');
    return usages.length ? usageSection(html, prefix + usages[0].id + '--description') : '';
  }

  function valueList(enumTypeId, fieldId) {
    const type = typeMap.get(enumTypeId);
    if (type?.kind !== '枚举') return '';
    const owner = enumOwners.get(enumTypeId);
    if (!owner || owner.id !== fieldId) {
      return link(owner?.id || enumTypeId, escape(owner?.queryField.label || typeTitle(type)));
    }
    const members = (typeMap.get(enumTypeId)?.members || []).filter((m) => m.kind === '枚举值').sort((a, b) => a.order - b.order);
    return members.length
      ? `<ul class="enum-values">${members.map((member) => `<li id="${fieldId}--${member.id}"><code>${escape(member.signature)}</code><span>${member.summaryHtml}</span></li>`).join('')}</ul>`
      : '';
  }

  function modificationDescription(change) {
    if (!change) return '';
    const notes = change.html.replace(/<a href="#([^"]+)">([\s\S]*?)<\/a>/g, (original, id, caption) => {
      const member = memberMap.get(id)?.member;
      const text = caption.replace(/<[^>]+>/g, '');
      const codeReference = text === member?.name || text === member?.presentation.expression || text.endsWith('.' + member?.name);
      if (!member?.presentation.callable) return original;
      return link(id, codeReference ? escape(member.displayName) : caption.replace(/^<code>([\s\S]*)<\/code>$/, '$1'));
    });
    const methods = (change.memberIds || [])
      .filter((id) => !notes.includes(`href="#${id}"`))
      .map((id) => {
        const member = memberMap.get(id)?.member;
        return member ? link(id, escape(member.queryField?.label || member.displayName)) : '';
      })
      .filter(Boolean)
      .join('、');
    const status = change.kind === 'supported' ? '读写' : '只读';
    if (notes) return status + '。' + notes + (methods ? `<div class="doc-paragraph">${methods}</div>` : '');
    return status + (methods ? '，可' + methods + '。' : '');
  }

  function queryFieldContent(field, extra = '', change = field.member?.modification) {
    const fieldId = fieldsByExpression.get(field.expression)?.id;
    const valuesHtml = valueList(field.enumTypeId, fieldId) + field.valuesHtml;
    const properties = [...fieldReferences].filter(([, target]) => target === fieldId).map(([id]) => memberMap.get(id).member);
    const capability = capabilityReferences.get(fieldId);
    const membersHtml = `<code>${escape(field.expression)}</code>`
      + properties.map((member) => `<div class="field-member-reference"><span>配置</span> <code>${escape(member.presentation.expression)}</code> <code>${member.presentation.valueTypeHtml}</code></div>`).join('')
      + (capability ? `<div class="field-member-reference"><span>支持判断</span> <code>VmProcessorCapability.${escape(capability.name)}</code></div>` : '');
    return '<dl class="field-reference">'
      + referenceRow('描述', field.descriptionHtml, 'field-description')
      + referenceRow('成员', membersHtml, 'field-member')
      + referenceRow('类型', `<code>${escape(field.valueType)}</code>`)
      + referenceRow('取值', valuesHtml, 'field-values')
      + referenceRow('属性', modificationDescription(change))
      + extra + `</dl>${field.detailsHtml}`;
  }

  function usageContent(member, slot) {
    if (member.id === queryMethod.id || documentationPage === basicInformationPage) return '';
    const references = usesOf(member).filter((use) => use.slot === slot);
    return [...new Set(references.map((use) => use.id))]
      .map((id) => {
        const type = typeMap.get(id);
        if (!type || type.role !== 'contract') return '';
        const home = contractHomes.get(id);
        if (home?.member === member.id && home.slot === slot && home.page === documentationPage && !renderedContracts.has(id)) {
          renderedContracts.add(id);
          return contractContent(type);
        }
        return `<p class="contract-reference">${link(id, escape(enumOwners.get(id)?.queryField.label || typeTitle(type)))}</p>`;
      })
      .join('');
  }

  function contractContent(type) {
    if (type.shortName === 'VmModificationCondition') {
      return '<section class="inline-contract" id="' + referenceTarget(type.id) + '"><table class="contract-fields"><thead><tr><th>成员</th><th>类型</th><th>描述</th></tr></thead><tbody>'
        + type.members.filter((m) => !m.presentation.callable).map((member) => '<tr id="' + referenceTarget(member.id) + '"><td><code>' + escape(member.name) + '</code></td><td><code>' + member.presentation.valueTypeHtml + '</code></td><td>' + member.summaryHtml + '</td></tr>').join('')
        + '</tbody></table></section>';
    }
    const home = contractHomes.get(type.id);
    const heading = `<h4>${escape(typeTitle(type))} <code>${escape(shortName(type))}</code></h4>`;
    const notes = type.descriptionHtml || '';
    if (type.id === affinityResult?.id) {
      const rows = type.members
        .filter((member) => resultFieldReferences.has(member.id))
        .map((member) => {
          const field = memberMap.get(resultFieldReferences.get(member.id)).member;
          return `<tr><td><code>${escape(member.name)}</code></td><td><code>${member.presentation.valueTypeHtml}</code></td><td>${link(field.id, escape(field.queryField.label))}</td></tr>`;
        })
        .join('');
      return `<section class="inline-contract" id="${referenceTarget(type.id)}"><table class="contract-fields"><thead><tr><th>成员</th><th>类型</th><th>说明</th></tr></thead><tbody>${rows}</tbody></table></section>`;
    }
    if (type.kind === '枚举') {
      return `<section class="inline-contract" id="${referenceTarget(type.id)}">${heading}<dl class="field-reference">${referenceRow('描述', type.summaryHtml + notes)}</dl><ul class="enum-values">`
        + type.members
          .filter((member) => member.kind === '枚举值')
          .sort((a, b) => a.order - b.order)
          .map((member) => `<li id="${referenceTarget(member.id)}"><code>${escape(member.signature)}</code><span>${member.summaryHtml}</span></li>`)
          .join('')
        + '</ul></section>';
    }
    const fields = type.members.filter((member) => !member.presentation.callable && !fieldReferences.has(member.id));
    const rows = fields
      .map((member) => {
        const field = fieldReferences.get(member.id);
        const description = field ? link(field, escape(memberMap.get(field).member.queryField.label)) : member.presentation.descriptionHtml;
        const rowId = home ? `${home.root}--${member.id}` : member.id;
        return `<tr id="${rowId}"><td>${escape(member.displayName)}<br><code>${escape(member.name)}</code></td><td><code>${member.presentation.valueTypeHtml}</code></td><td>${description}${member.presentation.valuesHtml}</td></tr>`;
      })
      .join('');
    const details = fields.map((member) => usageContent(member, 'value') + usageContent(member, 'exceptions')).join('');
    const relatedFields = [...new Set(type.members.map((member) => fieldReferences.get(member.id)).filter(Boolean))];
    const fieldsLink = relatedFields.length ? `<p class="contract-reference">配置项见${link(pageForMember.get(relatedFields[0]).id + '--fields', '上方字段')}。</p>` : '';
    const methods = type.members.filter((member) => member.presentation.callable).map((member) => memberCard(type, member, member.displayName, 5)).join('');
    return `<section class="inline-contract" id="${referenceTarget(type.id)}">${heading}<dl class="field-reference">${referenceRow('描述', type.summaryHtml + notes)}</dl>`
      + fieldsLink
      + (rows ? `<table class="contract-fields"><thead><tr><th>成员</th><th>类型</th><th>描述</th></tr></thead><tbody>${rows}</tbody></table>` : '')
      + details
      + methods
      + '</section>';
  }

  function memberCard(type, member, title = member.displayName, level = 3, extra = '') {
    if (member.presentation.callable && title === member.name) title = member.displayName;
    if (member.queryField) {
      const cardId = escape(member.id);
      return `<section class="field-sheet member-card"><h${level} id="${cardId}">${escape(member.queryField.label)}</h${level}>${queryFieldContent(member.queryField, extra, member.modification)}</section>`;
    }
    const item = member.presentation;
    const declaration = `<pre class="member-declaration"><code>${member.signatureHtml || escape(member.signature)}</code></pre>`;
    if (item.callable) {
      const cardId = escape(referenceTarget(member.id));
      const returns = (item.valueType ? `<div class="method-return-type"><code>${item.valueTypeHtml || escape(item.valueType)}</code></div>` : '')
        + item.returnsHtml
        + usageContent(member, 'returns');
      return `<section class="field-sheet member-card method-card"><h${level} id="${cardId}">${escape(title)}</h${level}><dl class="field-reference">`
        + referenceRow('描述', item.descriptionHtml + item.notesHtml, 'field-description')
        + referenceRow('成员', link(type.id, `<code>${escape(item.expression)}</code>`))
        + referenceRow('声明', declaration)
        + referenceRow('参数', item.parametersHtml + usageContent(member, 'parameters'))
        + referenceRow('返回', returns)
        + referenceRow('异常', item.exceptionsHtml + usageContent(member, 'exceptions'))
        + referenceRow('示例', item.examplesHtml)
        + extra + '</dl></section>';
    }
    const cardId = escape(member.id);
    const values = item.valuesHtml + usageContent(member, 'value') || valueList(item.enumTypeId);
    return `<section class="field-sheet member-card"><h${level} id="${cardId}">${escape(title)}</h${level}><dl class="field-reference">`
      + referenceRow('描述', item.descriptionHtml, 'field-description')
      + referenceRow('成员', link(type.id, `<code>${escape(item.expression)}</code>`))
      + referenceRow('类型', item.valueType ? `<code>${item.valueTypeHtml || escape(item.valueType)}</code>` : '')
      + referenceRow('取值', values, 'field-values')
      + referenceRow('参数', item.parametersHtml)
      + referenceRow('返回', item.returnsHtml)
      + referenceRow('异常', item.exceptionsHtml)
      + referenceRow('示例', item.examplesHtml)
      + extra + '</dl></section>';
  }

  function metadataKeyTable(group) {
    const keys = (data.metadataKeys || []).filter((item) => item.navigationPaths.some((p) => pathKey(displayPath(p)) === group.area));
    return keys.length
      ? `<section class="metadata-keys"><h2 class="member-group-heading" id="${group.id}--metadata-keys">ExHyperV 已使用的键</h2><table class="metadata-keys-table"><thead><tr><th>键名</th><th>用途</th><th>保存内容</th></tr></thead><tbody>${keys.map((item) => `<tr><td><code>${escape(item.key)}</code></td><td>${escape(item.purpose)}</td><td>${escape(item.content)}</td></tr>`).join('')}</tbody></table></section>`
      : '';
  }

  function typeExamplesContent(entries, gid) {
    const examples = [...new Map(entries.map((type) => [type.id, type])).values()].filter((type) => type.examplesHtml?.trim());
    return examples.length
      ? `<section class="capability-examples"><h2 class="member-group-heading" id="${gid}--examples">示例</h2>${examples.map((type) => `<section class="type-example"><h3 id="${gid}--${type.id}--examples">${escape(typeTitle(type))}</h3>${type.examplesHtml}</section>`).join('')}</section>`
      : '';
  }

  function capabilityContent(selected, group) {
    const entries = selected.filter((type) => type.role === 'entry');
    const fields = [];
    const methods = [];
    for (const type of entries) {
      for (const member of type.members.filter((m) => memberPaths(m).some((p) => insideArea(p, group.area)))) {
        if (member.presentation.callable) {
          if (!['构造函数', '构造器', '主构造器', '运算符'].includes(member.kind) && !['ToString', 'Equals', 'GetHashCode'].includes(member.name)) {
            methods.push(memberCard(type, member));
          }
        } else {
          fields.push(memberCard(type, member));
        }
      }
    }
    return entries.map((type) => `<span id="${type.id}"></span>`).join('')
      + (fields.length ? `<section class="capability-fields"><h2 class="member-group-heading" id="${group.id}--fields">字段</h2>${fields.join('')}</section>` : '')
      + (methods.length ? `<section class="capability-methods"><h2 class="member-group-heading" id="${group.id}--methods">方法</h2>${methods.join('')}</section>` : '')
      + typeExamplesContent(entries, group.id);
  }

  function typeContent(type, selectedMembers = type.members, level = 2) {
    const groups = groupsFor({ ...type, members: selectedMembers });
    const detailsId = `${type.id}--description`;
    const hasDetails = Boolean(type.descriptionHtml?.trim());
    const memberDetailsId = `${type.id}--members`;
    const description = hasDetails ? usageSection(type.descriptionHtml, detailsId, 3) : '';
    const members = groups
      .map(([label, entries], index) => `<section aria-labelledby="${groupId(type, index)}"><h3 class="member-group-heading" id="${groupId(type, index)}">${escape(label)}</h3>${type.kind === '枚举' ? `<ul class="enum-values">${entries.map((member) => `<li id="${member.id}"><code>${escape(member.signature)}</code><span>${member.summaryHtml}</span></li>`).join('')}</ul>` : entries.map((member) => memberCard(type, member, member.displayName, 4)).join('')}</section>`)
      .join('');
    return `<section class="shared-type-block"><h${level} class="type-heading-name" id="${escape(type.id)}">${escape(typeTitle(type))} <code>${escape(shortName(type))}</code></h${level}><dl class="field-reference">${referenceRow('描述', type.summaryHtml || '')}${referenceRow('声明', `<pre><code>${type.signatureHtml || escape(type.signature)}</code></pre>`)}</dl>${description}<div id="${memberDetailsId}">${members}</div></section>`;
  }

  function renderGroupHtml(group) {
    documentationPage = group.id;
    renderedContracts = new Set();
    let content = '';
    if (group.kind === 'management') {
      const owners = [...new Map(group.fields.filter((f) => f.member.queryField).map((f) => [f.type.id, f.type])).values()];
      const aliases = group.sources.filter((s) => s.id !== group.id).map((s) => `<span id="${s.id}"></span>`).join('');
      const ownerAnchors = owners.map((type) => `<span id="${type.id}"></span><span id="${type.id}--members"></span>`).join('');
      const fields = group.fields
        .map((field) => `<span id="modify-${field.member.id}"></span>` + memberCard(field.type, field.member, field.label, 3) + `<span id="${field.member.id}--usage"></span>`)
        .join('');
      const methods = group.methods
        .map((entry) => group.fields.filter((f) => f.reader?.id === entry.member.id).map((f) => `<span id="${f.member.id}--read"></span>`).join('')
          + memberCard(entry.type, entry.member, entry.label, 3)
          + `<span id="${entry.member.id}--usage"></span>`)
        .join('');
      content = aliases
        + ownerAnchors
        + (fields ? `<section class="capability-fields" aria-labelledby="${group.id}--fields"><h2 class="member-group-heading" id="${group.id}--fields">字段</h2>${fields}${metadataKeyTable(group)}</section>` : '')
        + (methods ? `<section class="capability-methods" aria-labelledby="${group.id}--methods"><h2 class="member-group-heading" id="${group.id}--methods">方法</h2>${methods}</section>` : '');
      content += typeExamplesContent(group.methods.map((entry) => entry.type), group.id);
      if (group.path[1] === '宿主') content += hostUsageHtml(['查询', '修改'], group.path.at(-1));
    } else if (group.kind === 'instance') {
      content = group.actions
        .map((action) => action.variants.map((variant) => `<section id="${variant.id}"><span id="${variant.id}--usage"></span>${memberCard(variant.type, variant.member, action.label + (variant.mode ? ' / ' + variant.mode : ''), 2)}</section>`).join(''))
        .join('');
    } else {
      const selected = types.filter((type) => typePaths(type).some((p) => insideArea(p, group.area)));
      const usage = group.path[0] === '业务层面' ? (data.businessUsage || []).find((item) => item.category === group.path[1])?.html || '' : '';
      content = categories.filter((c) => c.id !== group.id && insideArea(c.path, group.area)).map((c) => `<span id="${c.id}"></span>`).join('')
        + usageSection(usage, group.id + '--description')
        + capabilityContent(selected, group);
    }
    return `<div id="${group.id}">${content || '<p class="empty">本分类暂无公开成员。</p>'}</div>`;
  }

  function findType(name) {
    return types.find((type) => shortName(type) === name);
  }

  function symbolRef(typeName, memberName = '') {
    const owner = findType(typeName);
    const label = memberName ? `${typeName}.${memberName}` : typeName;
    if (!owner) return `<code>${escape(label)}</code>`;
    if (!memberName) return typeLink(owner);
    const target = (owner.members || []).find((item) => item.name === memberName);
    return target ? link(target.id, `<code>${escape(label)}</code>`) : typeLink(owner);
  }

  function extractExamplePre(key) {
    const marker = `<section class="member-example" data-example="${key}">`;
    for (const type of types) {
      for (const member of type.members || []) {
        const html = member.presentation?.examplesHtml || '';
        const start = html.indexOf(marker);
        if (start < 0) continue;
        const preStart = html.indexOf('<pre>', start);
        const preEnd = html.indexOf('</pre>', preStart);
        if (preStart >= 0 && preEnd >= 0) return html.slice(preStart, preEnd + '</pre>'.length);
      }
    }
    return '';
  }

  function renderOverviewHtml() {
    const examplePre = extractExamplePre('list');
    return `<div class="overview-shell" id="overview">`
      + (data.version ? `<p class="overview-version-line"><span class="overview-version">${escape(data.version)}</span></p>` : '')
      + (examplePre
        ? `<section class="overview-quick" aria-labelledby="overview-quickstart" data-example="list"><h2 id="overview-quickstart">快速开始</h2>`
          + `<p class="overview-quick-note">先用 ${symbolRef('VmQueryService')} 列出本机虚拟机拿到 <code>vm.Key</code>（<code>Guid</code>）。后续开关机、修改配置与连接桌面均以 <code>Guid</code> 为准。</p>${examplePre}</section>`
        : '')
      + `<section class="overview-tasks" aria-labelledby="overview-tasks-heading"><h2 id="overview-tasks-heading">常用入口</h2>`
      + `<div class="overview-rows">`
      + `<div class="overview-row"><span class="overview-row-desc">查虚拟机列表、状态与硬件信息</span><span class="overview-row-links">${symbolRef('VmQueryService', 'QueryAsync')}${symbolRef('VmQueryRequest')}</span></div>`
      + `<div class="overview-row"><span class="overview-row-desc">开关机、调整内存与处理器设置</span><span class="overview-row-links">${symbolRef('VmPowerService')}${symbolRef('VmMemoryService')}${symbolRef('VmProcessorService')}</span></div>`
      + `<div class="overview-row"><span class="overview-row-desc">新建、导入、导出与删除虚拟机</span><span class="overview-row-links">${link('instances', '<code>实例操作</code>')}${symbolRef('VmCreateService')}</span></div>`
      + `<div class="overview-row"><span class="overview-row-desc">配置 GPU-PV 显卡分区与驱动</span><span class="overview-row-links">${symbolRef('GpuDeploymentSession')}</span></div>`
      + `<div class="overview-row"><span class="overview-row-desc">连接控制台画面、音视频与键鼠</span><span class="overview-row-links">${symbolRef('ConsoleService')}${symbolRef('VmScreenshotSource')}</span></div>`
      + `</div></section></div>`;
  }

  function renderInstancesOverviewHtml() {
    return `<div id="instances">`
      + usageSection('<p>每次创建、删除、导入或导出一台虚拟机。名称与磁盘方案由调用方指定。多台任务的命名、调度、失败处理和后续启动由上层应用安排。</p>', 'instances--description')
      + `<section><h2 id="instances--list" class="member-group-heading">操作入口</h2>`
      + `<table class="instances-table"><thead><tr><th>入口</th><th>方法</th><th>用途</th></tr></thead><tbody>`
      + orderedInstanceActions
        .map((action) => {
          const group = instanceGroupFor(action);
          return `<tr id="${group.id}"><td>${link(action.id, escape(action.label))}</td><td>${action.variants.map((v) => `<div>${link(v.id, `<code>${escape(v.type.shortName + '.' + v.member.name)}</code>`)}</div>`).join('')}</td><td>${action.variants.map((v) => `<div>${v.mode ? `<strong>${escape(v.mode)}：</strong>` : ''}${v.member.summaryHtml}</div>`).join('')}</td></tr>`;
        })
        .join('')
      + `</tbody></table></section></div>`;
  }

  function slugForGroup(group) {
    const key = pathKey(group.path);
    return SLUG_DICTIONARY[key] || `group/${group.id}`;
  }

  const rawPages = [];

  // 1. Overview
  rawPages.push({
    slug: '',
    href: '/docs/api/',
    title: 'ExHyperV.Core API',
    navLabel: '概览',
    groupKind: 'overview',
    rawHtml: renderOverviewHtml(),
  });

  // 2. VM Instance Overview
  rawPages.push({
    slug: 'vm/instances',
    href: '/docs/api/vm/instances/',
    title: '虚拟机实例操作',
    navLabel: '实例总览',
    groupKind: 'instances-overview',
    rawHtml: renderInstancesOverviewHtml(),
  });

  // 3. All capability group pages
  for (const group of groupPages) {
    const slug = slugForGroup(group);
    const leaf = group.path.at(-1);
    const prefix = group.path[0] === '管理层面' && ['虚拟机', '宿主'].includes(group.path[1]) ? `${group.path[1]} / ` : '';
    rawPages.push({
      slug,
      href: `/docs/api/${slug}/`,
      title: `${prefix}${leaf}`,
      navLabel: leaf,
      groupPath: group.path,
      groupId: group.id,
      groupKind: group.kind,
      rawHtml: renderGroupHtml(group),
    });
  }

  // Collect all anchors emitted so far so we know which shared/protocol types still need a home
  const emittedIds = new Set();
  for (const page of rawPages) {
    for (const match of page.rawHtml.matchAll(/\bid="([^"]+)"/g)) {
      emittedIds.add(match[1]);
    }
  }

  // 4. Shared & Query Protocol Types page (/docs/api/shared/)
  documentationPage = 'shared-types';
  renderedContracts = new Set();
  const unrenderedTypes = types.filter((type) => {
    const resolved = referenceTarget(type.id);
    return !emittedIds.has(type.id) && !emittedIds.has(resolved);
  });
  const standaloneHtml = [...standaloneContractMembers]
    .filter((id) => !emittedIds.has(id))
    .map((id) => {
      const hit = memberMap.get(id);
      return hit ? memberCard(hit.type, hit.member, hit.member.displayName, 2) : '';
    })
    .join('');
  const sharedHtml = `<div id="shared-types">`
    + `<p class="overview-quick-note">汇总跨能力复用的查询协议模型、统一响应包装与诊断异常契约。</p>`
    + standaloneHtml
    + unrenderedTypes.map((type) => typeContent(type, type.members, 2)).join('')
    + `</div>`;

  rawPages.push({
    slug: 'shared',
    href: '/docs/api/shared/',
    title: '查询协议与共用类型',
    navLabel: '查询协议与共用类型',
    groupKind: 'shared',
    rawHtml: sharedHtml,
  });

  // Build global anchor -> pageHref lookup
  const anchorToHref = new Map();
  // Register capability pages BEFORE overview tables so group.id resolves to its own dedicated page
  for (const page of rawPages) {
    if (page.groupKind === 'instances-overview') continue;
    for (const match of page.rawHtml.matchAll(/\bid="([^"]+)"/g)) {
      if (!anchorToHref.has(match[1])) {
        anchorToHref.set(match[1], page.href);
      }
    }
  }
  anchorToHref.set('instances', '/docs/api/vm/instances/');
  anchorToHref.set('overview', '/docs/api/');

  // Also map aliases
  for (const [alias, target] of Object.entries(data.categoryAliases || {})) {
    const resolved = managementAliases.get(target) || target;
    if (anchorToHref.has(resolved)) anchorToHref.set(alias, anchorToHref.get(resolved));
  }
  for (const [alias, target] of managementAliases) {
    if (anchorToHref.has(target)) anchorToHref.set(alias, anchorToHref.get(target));
  }
  for (const action of instanceActions) {
    const group = instanceGroupFor(action);
    const groupSlug = group ? slugForGroup(group) : 'vm/instances';
    anchorToHref.set(action.id, `/docs/api/${groupSlug}/`);
  }

  function resolveCrossPageLink(rawId, currentPageHref) {
    let id = rawId;
    id = data.categoryAliases?.[id] || id;
    id = managementAliases.get(id) || id;
    const resolved = referenceTarget(id);
    const basePart = String(resolved).split('--')[0];
    const targetHref = anchorToHref.get(resolved)
      || anchorToHref.get(id)
      || anchorToHref.get(basePart)
      || '/docs/api/shared/';
    const finalAnchor = anchorToHref.has(resolved) ? resolved : (anchorToHref.has(id) ? id : basePart);
    if (targetHref === currentPageHref) {
      return `#${escape(finalAnchor)}`;
    }
    if (finalAnchor === 'instances' || finalAnchor === 'overview') {
      return targetHref;
    }
    return `${targetHref}#${escape(finalAnchor)}`;
  }

  const pages = rawPages.map((page) => {
    const linkedHtml = page.rawHtml.replace(/href="#([^"]+)"/g, (_, id) => {
      const decoded = id.replace(/&amp;/g, '&');
      return `href="${resolveCrossPageLink(decoded, page.href)}"`;
    });
    const html = sanitizeApiHtmlProse(linkedHtml);
    return {
      ...page,
      html,
      headings: extractHeadings(html),
    };
  });

  const vmCapPages = pages.filter((p) => p.groupKind === 'management' && p.groupPath?.[1] === '虚拟机');
  const vmInstPages = pages.filter((p) => p.groupKind === 'instance');
  const hostCapPages = pages.filter((p) => p.groupKind === 'management' && p.groupPath?.[1] === '宿主');
  const toolPages = pages.filter((p) => p.groupKind === 'reference' && p.groupPath?.[1] === '工具');
  const businessPages = pages.filter((p) => p.groupKind === 'reference' && p.groupPath?.[0] === '业务层面');

  const sidebarGroup = {
    label: 'ExHyperV.Core API',
    collapsed: true,
    items: [
      { label: '概览与快速开始', link: '/docs/api/' },
      {
        label: '管理层面',
        collapsed: false,
        items: [
          {
            label: '虚拟机',
            collapsed: true,
            items: [
              {
                label: '实例',
                collapsed: true,
                items: [
                  { label: '实例总览', link: '/docs/api/vm/instances/' },
                  ...vmInstPages.map((p) => ({ label: p.navLabel, link: p.href })),
                ],
              },
              ...vmCapPages.map((p) => ({ label: p.navLabel, link: p.href })),
            ],
          },
          {
            label: '宿主',
            collapsed: true,
            items: hostCapPages.map((p) => ({ label: p.navLabel, link: p.href })),
          },
          {
            label: '工具',
            collapsed: true,
            items: toolPages.map((p) => ({ label: p.navLabel, link: p.href })),
          },
        ],
      },
      {
        label: '业务层面',
        collapsed: false,
        items: businessPages.map((p) => ({ label: p.navLabel, link: p.href })),
      },
    ],
  };

  cachedModel = {
    version: data.version,
    pages,
    pagesBySlug: new Map(pages.map((p) => [p.slug, p])),
    sidebarGroup,
  };
  return cachedModel;
}
