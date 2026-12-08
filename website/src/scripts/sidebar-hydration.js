import { relativeName, versionLabel } from '../data/navigation-labels';

let navigationPromise = null;

function createArrowSvg() {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('class', 'dropdown-arrow');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('aria-hidden', 'true');
  const use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
  use.setAttribute('href', '#sb-dd');
  svg.append(use);
  return svg;
}

function createDisclosure(label, fullName, id) {
  const button = document.createElement('button');
  button.id = `${id}-label`;
  button.className = 'collapsible-header';
  button.type = 'button';
  button.dataset.fullName = fullName || label;
  button.setAttribute('aria-label', fullName || label);
  button.setAttribute('aria-expanded', 'false');
  button.setAttribute('aria-controls', id);

  const span = document.createElement('span');
  span.className = 'nav-label';
  span.textContent = label;
  button.append(span, createArrowSvg());
  return button;
}

function createVersionLink(record, prefixes, parentName, singleProduct = false, labelOverride = undefined) {
  const link = document.createElement('a');
  link.id = `version-label-${record.id}`;
  link.href = `/os/${record.id}/`;
  link.dataset.version = record.id;
  link.dataset.fullName = record.name;
  if (record.arch) link.dataset.architecture = record.arch;
  link.setAttribute('aria-label', record.name);
  link.className = singleProduct ? 'devilist single-product-link' : 'devilist';

  const span = document.createElement('span');
  span.className = 'nav-label';
  span.textContent = labelOverride || versionLabel(record.name, prefixes, parentName);
  link.append(span);
  return link;
}

function createVersionList(records, collection, prefixes, parentName) {
  const ul = document.createElement('ul');
  ul.className = collection ? 'version-list collection-versions' : 'version-list';
  for (const record of records) {
    if (!record) continue;
    const li = document.createElement('li');
    li.append(createVersionLink(record, prefixes, parentName));
    ul.append(li);
  }
  return ul;
}

function createNavigationTree(nodes, byId, idPrefix, level = 0, prefixes = ['Windows Server', 'Windows'], parentName = '') {
  const ul = document.createElement('ul');
  ul.className = 'collapsible collapsible-accordion version-collections navigation-tree';
  ul.style.setProperty('--tree-depth', String(level));

  nodes.forEach((node, index) => {
    const id = `${idPrefix}-node-${index}`;
    const li = document.createElement('li');
    li.dataset.collection = node.key;

    if (node.version_id) {
      const record = byId.get(node.version_id);
      if (record) li.append(createVersionLink(record, prefixes, parentName, true, node.label));
    } else {
      const label = node.label || relativeName(node.name, prefixes);
      li.append(createDisclosure(label, node.name, id));
      const body = document.createElement('div');
      body.className = 'collapsible-body';
      body.id = id;
      body.hidden = true;
      body.append(createNavigationTree(
        node.children || [],
        byId,
        id,
        level + 1,
        [node.name, ...prefixes],
        node.name,
      ));
      li.append(body);
    }

    ul.append(li);
  });

  return ul;
}

function createCollectionFragment(category, group, collection, collectionId) {
  const fragment = document.createDocumentFragment();
  const byId = new Map(group.devices.map(device => [device.id, device]));
  const versionIds = collection.versionIds || [];
  if (collection.navigation) {
    fragment.append(createNavigationTree(
      collection.navigation,
      byId,
      collectionId,
      1,
      [collection.name, group.name, category.name],
      '',
    ));
  } else {
    const items = versionIds.map(id => byId.get(id)).filter(Boolean);
    fragment.append(createVersionList(items, true, [collection.name, group.name, category.name], collection.name));
  }
  return fragment;
}

function createGroupFragment(category, group, groupId) {
  const fragment = document.createDocumentFragment();
  const byId = new Map(group.devices.map(device => [device.id, device]));
  const primary = group.primaryIds
    ? group.primaryIds.map(id => byId.get(id)).filter(Boolean)
    : group.devices;

  if (group.navigation) {
    fragment.append(createNavigationTree(group.navigation, byId, groupId));
    return fragment;
  }

  if (primary.length > 0) {
    fragment.append(createVersionList(primary, false, [group.name, category.name], ''));
  }

  if (group.collections?.length) {
    const collectionsUl = document.createElement('ul');
    collectionsUl.className = 'collapsible collapsible-accordion version-collections';

    group.collections.forEach((collection, index) => {
      const collectionLi = document.createElement('li');
      collectionLi.dataset.collection = collection.key;
      const versionIds = collection.versionIds || [];
      const single = versionIds.length === 1;

      if (single) {
        const record = byId.get(versionIds[0]);
        if (record) collectionLi.append(createVersionLink(record, [group.name, category.name], '', true));
      } else {
        const collectionId = `${groupId}-collection-${index}`;
        collectionLi.append(createDisclosure(relativeName(collection.name, [group.name, category.name]), collection.name, collectionId));
        const collectionBody = document.createElement('div');
        collectionBody.className = 'collapsible-body';
        collectionBody.id = collectionId;
        collectionBody.hidden = true;
        collectionBody.append(createCollectionFragment(category, group, collection, collectionId));
        collectionLi.append(collectionBody);
      }

      collectionsUl.append(collectionLi);
    });

    fragment.append(collectionsUl);
  }

  return fragment;
}

function buildCategoryGroups(category, familyId) {
  const subList = document.createElement('ul');
  subList.className = 'collapsible collapsible-accordion system-subcategories';

  category.groups.forEach((group, groupIndex) => {
    const groupId = `${familyId}-group-${groupIndex}`;
    const groupLi = document.createElement('li');
    groupLi.dataset.group = group.key;
    groupLi.dataset.groupName = group.name;
    groupLi.append(createDisclosure(group.name, group.name, groupId));

    const groupBody = document.createElement('div');
    groupBody.className = 'collapsible-body';
    groupBody.id = groupId;
    groupBody.hidden = true;
    groupBody.append(createGroupFragment(category, group, groupId));
    groupLi.append(groupBody);
    subList.append(groupLi);
  });

  return subList;
}

export async function loadNavigationData() {
  if (!navigationPromise) {
    navigationPromise = fetch('/api/os/navigation.json')
      .then(response => {
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        return response.json();
      })
      .catch(error => {
        navigationPromise = null;
        throw error;
      });
  }
  return navigationPromise;
}

export async function ensureSidebarHydrated(sidebar) {
  if (!sidebar) return false;
  const targets = [...sidebar.querySelectorAll('[data-lazy-family], [data-lazy-group], [data-lazy-collection]')];
  if (!targets.length) return false;

  const data = await loadNavigationData();
  const byCategoryId = new Map((data.categories || []).map(category => [category.id, category]));
  let updated = false;

  for (const container of targets) {
    if (!container.isConnected) continue;

    if (container.hasAttribute('data-lazy-family')) {
      const category = byCategoryId.get(container.dataset.lazyFamily);
      container.removeAttribute('data-lazy-family');
      container.dataset.hydrated = 'true';
      if (!category) continue;
      container.replaceChildren(buildCategoryGroups(category, container.id));
      updated = true;
      continue;
    }

    if (container.hasAttribute('data-lazy-group')) {
      const [categoryId, groupKey] = container.dataset.lazyGroup.split(':');
      const category = byCategoryId.get(categoryId);
      const group = category?.groups.find(item => item.key === groupKey);
      container.removeAttribute('data-lazy-group');
      container.dataset.hydrated = 'true';
      if (!category || !group) continue;
      container.replaceChildren(createGroupFragment(category, group, container.id));
      updated = true;
      continue;
    }

    if (container.hasAttribute('data-lazy-collection')) {
      const [categoryId, groupKey, collectionKey] = container.dataset.lazyCollection.split(':');
      const category = byCategoryId.get(categoryId);
      const group = category?.groups.find(item => item.key === groupKey);
      const collection = group?.collections?.find(item => item.key === collectionKey);
      container.removeAttribute('data-lazy-collection');
      container.dataset.hydrated = 'true';
      if (!category || !group || !collection) continue;
      container.replaceChildren(createCollectionFragment(category, group, collection, container.id));
      updated = true;
    }
  }

  return updated;
}
