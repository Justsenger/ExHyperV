import { HOST_LED_OTHER_COLOR, esc, hostState, toSelectionSet } from './state.js';
import { STORAGE_STYLE_CANDIDATES } from './storage-breakdown.js';
import { formatStoragePairReading, formatStorageRateMb, formatStorageSizeGb } from './storage-format.js';
import { t, tf } from '../i18n.js';
import { normalizeBinaryStorageUnitText } from '../vm-conditions.js';

export { STORAGE_STYLE_CANDIDATES, HOST_STORAGE_PRESETS, buildHostStorageBreakdown } from './storage-breakdown.js';
export { formatStorageSizeGb, formatStoragePairReading } from './storage-format.js';

export const STORAGE_SPEED_MODES = ['off', 'header-pill', 'footer-row', 'dual-bar'];

export const STORAGE_SPEED_IDLE_MODES = ['hide-idle', 'always'];

function renderHostStorageLegendSidebar(storageData, hoveredKey) {
  const selectedSet = new Set(hostState.selectedStorageKeys || []);
  const makeChip = (it) => {
    const chipReading = formatStorageSizeGb(it.actualGb);
    const chipTitle = tf('{0}，实占 {1}，速率 {2} / {3}', it.name, chipReading, formatStorageRateMb(it.readMb || 0), formatStorageRateMb(it.writeMb || 0));
    return `
      <button type="button"
        class="host-led-chip ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-storage-key="${esc(it.key)}"
        title="${esc(chipTitle)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  const hasVms = (storageData.vmItems || []).length > 0;
  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host ${hasVms ? '' : 'is-no-individual'}">
        ${makeChip(storageData.hostItem)}
      </div>
      <div class="host-led-legend host-led-vm-scroll">${storageData.vmItems.map((v) => makeChip(v)).join('')}</div>
    </div>
  `;
}

function buildStorageBarSegmentsHtml({ diskNumber, kind, tipJson, items, totalValue, focusSet, barCls, isIoBar = false }) {
  const safeTotal = Math.max(0.01, totalValue);
  let renderItems = items;
  if (isIoBar && !focusSet && items.length > 6) {
    const kept = [];
    let otherMb = 0;
    items.forEach((it) => {
      const pct = (it.totalMb / safeTotal) * 100;
      if (it.kind === 'host' || kept.length < 5 || pct >= 4) {
        kept.push(it);
      } else {
        otherMb += it.totalMb;
      }
    });
    if (otherMb > 0) {
      kept.push({ key: '__other__', name: t('其他低负载虚拟机'), kind: 'other', color: HOST_LED_OTHER_COLOR, totalMb: otherMb });
    }
    renderItems = kept;
  }

  const segsHtml = renderItems
    .map((item) => {
      const isFree = item.kind === 'free';
      const isOther = item.kind === 'other';
      const isSelectable = !isFree && !isOther;
      const isFocused = isSelectable && Boolean(focusSet && focusSet.has(item.key));
      const isDimmed = Boolean(focusSet) && !isFocused;
      const segId = `${kind}:${diskNumber}:${item.key}`;
      const keyAttr = isSelectable ? ` data-storage-key="${esc(item.key)}"` : '';
      const val = isIoBar ? item.totalMb : item.actualGb;
      if (val <= (hostState.isLive && !isIoBar ? 0.01 : 0)) return '';
      const rawPct = (val / safeTotal) * 100;
      const cls = [
        'host-share-seg',
        isFree ? 'is-free' : '',
        isFocused ? 'is-focused' : '',
        isDimmed ? 'is-dimmed' : ''
      ].filter(Boolean).join(' ');
      const bgStyle = isFree ? '' : `background:${item.color};`;
      return `<div class="${cls}"${keyAttr} data-storage-seg="${esc(segId)}" data-storage-tip="${esc(tipJson)}" style="width:${Math.max(0.5, rawPct).toFixed(2)}%;${bgStyle}"></div>`;
    })
    .filter(Boolean)
    .join('');

  return `<div class="host-share-bar ${barCls}">${segsHtml}</div>`;
}

function getStorageDiskMeta(card, focusSet, orderedItems) {
  const {
    disk,
    sizeGb,
    actualUsedGb,
    freeGb,
    capConsumers,
    capBarItems,
    ioConsumers,
    totalRead,
    totalWrite,
    activePct
  } = card;
  const matchedCap = focusSet ? capBarItems.filter((c) => c.kind !== 'free' && focusSet.has(c.key)) : [];
  const matchedIo = focusSet ? ioConsumers.filter((c) => focusSet.has(c.key)) : [];
  const focusedActualGb = matchedCap.reduce((s, c) => s + (c.actualGb || 0), 0);
  const focusedRead = matchedIo.reduce((s, c) => s + (c.readMb || 0), 0);
  const focusedWrite = matchedIo.reduce((s, c) => s + (c.writeMb || 0), 0);

  const isOfflineEmpty = Boolean(disk.offline) && capConsumers.length === 0;
  const hasFocusMatch = !focusSet || (isOfflineEmpty ? focusSet.has('__host__') : (matchedCap.length > 0 || matchedIo.length > 0));
  const headCapReading = focusSet
    ? formatStorageSizeGb(focusedActualGb)
    : formatStoragePairReading(actualUsedGb, sizeGb);
  const headIoReading = focusSet
    ? `${formatStorageRateMb(focusedRead)} / ${formatStorageRateMb(focusedWrite)}`
    : `${formatStorageRateMb(totalRead)} / ${formatStorageRateMb(totalWrite)}`;

  const singleItem = focusSet && focusSet.size === 1 ? orderedItems.find((it) => focusSet.has(it.key)) : null;
  const headSubText = isOfflineEmpty
    ? t('已脱机（可直通独占）')
    : focusSet
      ? tf('{0}  读 {1}  写 {2}', singleItem ? singleItem.name : tf('已选 {0} 项', focusSet.size), formatStorageRateMb(focusedRead), formatStorageRateMb(focusedWrite))
      : disk.offline
        ? tf('直通独占  读 {0}  写 {1}', formatStorageRateMb(totalRead), formatStorageRateMb(totalWrite))
        : tf('空闲 {0}  读 {1}  写 {2}', formatStorageSizeGb(freeGb), formatStorageRateMb(totalRead), formatStorageRateMb(totalWrite));

  const capTipSlices = capConsumers
    .filter((c) => !hostState.isLive || c.actualGb > 0.01)
    .map((c) => ({
      key: c.key,
      name: c.name,
      value: formatStorageSizeGb(c.actualGb),
      color: c.color
    }));
  capTipSlices.push({
    key: '__free__',
    name: t('空闲'),
    value: formatStorageSizeGb(freeGb),
    color: 'rgba(128, 136, 148, 0.55)',
    divider: true
  });

  const capTipJson = JSON.stringify({
    kind: 'pool',
    title: tf('磁盘 {0}', disk.number),
    sub: formatStoragePairReading(actualUsedGb, sizeGb),
    slices: capTipSlices
  });

  const ioTipJson = JSON.stringify({
    kind: 'pool',
    title: tf('磁盘 {0}', disk.number),
    sub: tf('实时 IO ({0} / 活动 {1}%)', formatStorageRateMb(card.totalIo), activePct),
    slices: ioConsumers.map((c) => ({
      key: c.key,
      name: c.name,
      value: tf('读 {0} / 写 {1}', formatStorageRateMb(c.readMb), formatStorageRateMb(c.writeMb)),
      color: c.color
    })),
    emptyText: t('当前磁盘无读写吞吐')
  });

  const roleBadge = disk.number === 0
    ? t('系统盘')
    : disk.offline && !isOfflineEmpty
      ? t('直通独占盘')
      : disk.canPassthrough
        ? t('可直通独占')
        : t('数据盘');
  const vmCountOnDisk = Math.max(0, card.capConsumers.filter((c) => c.kind === 'vm').length);
  const shareBadge = isOfflineEmpty
    ? t('已脱机')
    : disk.offline
      ? t('VM 直通独占')
      : vmCountOnDisk > 0
        ? tf('宿主 + {0} 台 VM', vmCountOnDisk)
        : t('仅宿主使用');

  return {
    hasFocusMatch,
    isOfflineEmpty,
    headCapReading,
    headIoReading,
    headSubText,
    focusedGb: focusedActualGb,
    focusedRead,
    focusedWrite,
    capTipJson,
    ioTipJson,
    roleBadge,
    shareBadge
  };
}

export function renderHostStorageOverview(storageData, focusKeys, hoveredKey) {
  const focusSet = toSelectionSet(focusKeys);
  const styleMode = STORAGE_STYLE_CANDIDATES.includes(hostState.storageStyle) ? hostState.storageStyle : 'capacity-hero';
  const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;

  if (styleMode === 'capacity-hero') {
    const onlineCount = storageData.cards.filter((c) => !(c.disk.offline && c.capConsumers.length === 0)).length;
    const stageCount = onlineCount > 0 ? onlineCount : storageData.cards.length;
    const countCls = stageCount <= 4 ? `is-mem-count-${stageCount}` : 'is-mem-count-many';
    const speedMode = STORAGE_SPEED_MODES.includes(hostState.storageSpeed) ? hostState.storageSpeed : 'off';
    const idleMode = STORAGE_SPEED_IDLE_MODES.includes(hostState.storageSpeedIdle) ? hostState.storageSpeedIdle : 'hide-idle';
    const cardsHtml = storageData.cards.length === 0
      ? `<div class="host-share-card host-mem-node-card is-empty"><div style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${esc(t('宿主机未上报物理磁盘设备'))}</div></div>`
      : storageData.cards
      .map((card) => {
        const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
        if (meta.isOfflineEmpty) {
          return `
            <div class="host-share-card host-mem-node-card host-storage-hero-card is-offline-disk ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
              <div class="host-share-card-head">
                <div class="host-share-card-title-wrap">
                  <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
                  <div class="host-share-title-line">
                    <span class="host-share-title">${tf('磁盘 {0}', card.disk.number)}</span>
                    <span class="host-share-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  </div>
                </div>
                <div class="host-share-reading-col">
                  <span class="host-share-reading-sub">${t('已脱机')}</span>
                  <span class="host-share-reading">${esc(formatStorageSizeGb(card.sizeGb))}</span>
                </div>
              </div>
            </div>
          `;
        }
        const capBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'cap',
          tipJson: meta.capTipJson,
          items: card.capBarItems,
          totalValue: card.sizeGb,
          focusSet,
          barCls: 'is-hero'
        });
        const heroReading = meta.headCapReading;
        const readMb = focusSet ? meta.focusedRead : card.totalRead;
        const writeMb = focusSet ? meta.focusedWrite : card.totalWrite;
        const isRateActive = readMb + writeMb >= 0.1;
        const showRate = speedMode !== 'off' && (idleMode === 'always' || isRateActive);
        const rateText = tf('读 {0} / 写 {1}', formatStorageRateMb(readMb), formatStorageRateMb(writeMb));
        const headerPillHtml = speedMode === 'header-pill' && showRate
          ? `<span class="host-storage-rate-pill ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
          : '';
        let extraSpeedHtml = '';
        if (speedMode === 'footer-row') {
          const rightRateHtml = showRate
            ? `<span class="host-storage-hero-rate ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
            : '';
          extraSpeedHtml = `
            <div class="host-storage-hero-foot">
              <span>${tf('空闲 {0}', esc(formatStorageSizeGb(card.freeGb)))}</span>
              ${rightRateHtml}
            </div>
          `;
        } else if (speedMode === 'dual-bar') {
          const ioBarHtml = buildStorageBarSegmentsHtml({
            diskNumber: card.disk.number,
            kind: 'io',
            tipJson: meta.ioTipJson,
            items: card.ioConsumers,
            totalValue: Math.max(0.1, card.totalIo),
            focusSet,
            barCls: 'is-hero-io',
            isIoBar: true
          });
          const ioRightHtml = showRate
            ? `<span class="host-storage-hero-rate ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
            : `<span class="host-storage-hero-rate is-quiet">${t('静默')}</span>`;
          extraSpeedHtml = `
            <div class="host-storage-hero-io">
              <div class="host-storage-hero-io-head">
                <span>${t('实时读写分摊')}</span>
                ${ioRightHtml}
              </div>
              ${ioBarHtml}
            </div>
          `;
        }
        return `
          <div class="host-share-card host-mem-node-card host-storage-hero-card ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
            <div class="host-share-card-head">
              <div class="host-share-card-title-wrap">
                <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
                <div class="host-share-title-line">
                  <span class="host-share-title">${tf('磁盘 {0}', card.disk.number)}</span>
                  <span class="host-share-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  ${headerPillHtml}
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(heroReading)}</span>
              </div>
            </div>
            ${capBarHtml}
            ${extraSpeedHtml}
          </div>
        `;
      })
      .join('');
    return `
      <div class="host-rel-wrap is-legend-right ${hlCls}">
        <div class="host-share-stage is-mem-stage ${countCls}">${cardsHtml}</div>
        ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
      </div>
    `;
  }

  if (styleMode === 'side-by-side') {
    const sectionsHtml = storageData.cards
      .map((card) => {
        const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
        const capBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'cap',
          tipJson: meta.capTipJson,
          items: card.capBarItems,
          totalValue: card.sizeGb,
          focusSet,
          barCls: 'is-storage-side'
        });
        const ioBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'io',
          tipJson: meta.ioTipJson,
          items: card.ioConsumers,
          totalValue: Math.max(0.1, card.totalIo),
          focusSet,
          barCls: 'is-storage-side',
          isIoBar: true
        });
        const capFootLeft = focusSet
          ? tf('所选实占 {0} / 总容量 {1}', formatStorageSizeGb(meta.focusedGb), formatStorageSizeGb(card.sizeGb))
          : tf('已用 {0}% / 总容量 {1}', Math.round((card.actualUsedGb / card.sizeGb) * 100), formatStorageSizeGb(card.sizeGb));
        const capFootRight = tf('空闲 {0}', formatStorageSizeGb(card.freeGb));

        const pairHtml = meta.isOfflineEmpty
          ? `
            <div class="host-storage-offline-bar">
              <span class="fi">&#xEDA2;</span>
              <span>${tf('当前物理盘已脱机（{0}）', card.disk.canPassthrough ? t('支持直通给单台虚拟机独占访问，不参与宿主文件系统共享') : t('当前未联机分配'))}</span>
            </div>
          `
          : `
            <div class="host-storage-pair-grid">
              <div class="host-cpu-bar-tile host-storage-metric-tile">
                <div class="host-led-tile-head">
                  <span class="host-led-lp">${t('空间分配')}</span>
                  <span class="host-led-pct">${esc(meta.headCapReading)}</span>
                </div>
                ${capBarHtml}
                <div class="host-storage-foot">
                  <span>${esc(capFootLeft)}</span>
                  <span>${esc(capFootRight)}</span>
                </div>
              </div>
              <div class="host-cpu-bar-tile host-storage-metric-tile">
                <div class="host-led-tile-head">
                  <span class="host-led-lp">${t('实时吞吐（读 / 写）')}</span>
                  <span class="host-led-pct">${esc(meta.headIoReading)}</span>
                </div>
                ${ioBarHtml}
                <div class="host-storage-foot">
                  <span>${tf('活动时间 {0}%', card.activePct)}</span>
                  <span>${tf('总吞吐 {0}', formatStorageRateMb(card.totalIo))}</span>
                </div>
              </div>
            </div>
          `;

        return `
          <section class="host-cpu-section ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
            <div class="host-cpu-head">
              <div class="host-gpu-head-left">
                <div class="host-gpu-head-icon"><span class="fi">&#xEDA2;</span></div>
                <div class="host-gpu-head-title-row">
                  <span class="host-gpu-head-idx">${tf('磁盘 {0}', card.disk.number)}</span>
                  <span class="host-gpu-head-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.roleBadge)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.shareBadge)}</span></span>
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(meta.isOfflineEmpty ? t('已脱机') : meta.headCapReading)}</span>
              </div>
            </div>
            ${pairHtml}
          </section>
        `;
      })
      .join('');

    return `
      <div class="host-rel-wrap is-legend-right ${hlCls}">
        <div class="host-share-stage is-cpu-stage">${sectionsHtml}</div>
        ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
      </div>
    `;
  }

  // Candidate 3 ('cap-plus-io'): Per-disk card with Hero Capacity Bar + Sleek Live IO Bar
  const cardsHtml = storageData.cards
    .map((card) => {
      const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
      const capBarHtml = buildStorageBarSegmentsHtml({
        diskNumber: card.disk.number,
        kind: 'cap',
        tipJson: meta.capTipJson,
        items: card.capBarItems,
        totalValue: card.sizeGb,
        focusSet,
        barCls: 'is-storage-cap'
      });
      const ioBarHtml = buildStorageBarSegmentsHtml({
        diskNumber: card.disk.number,
        kind: 'io',
        tipJson: meta.ioTipJson,
        items: card.ioConsumers,
        totalValue: Math.max(0.1, card.totalIo),
        focusSet,
        barCls: 'is-storage-io',
        isIoBar: true
      });
      const capRightLabel = tf('已用 {0} / 空闲 {1}', formatStorageSizeGb(card.actualUsedGb), formatStorageSizeGb(card.freeGb));

      const bodyBarsHtml = meta.isOfflineEmpty
        ? `
          <div class="host-storage-offline-bar">
            <span class="fi">&#xEDA2;</span>
            <span>${card.disk.canPassthrough ? t('当前磁盘已脱机并处于可直通状态，尚未挂载到任何虚拟机。挂载后将由单台虚拟机独占访问。') : t('当前物理盘处于脱机状态。')}</span>
          </div>
        `
        : `
          <div class="host-share-bar-section">
            <div class="host-share-bar-label">
              <span>${t('空间分配')}</span>
              <span>${esc(capRightLabel)}</span>
            </div>
            ${capBarHtml}
          </div>
          <div class="host-share-bar-section is-io-row">
            <div class="host-share-bar-label">
              <span>${t('实时读写 IO 分摊')}</span>
              <span>${tf('读 {0} / 写 {1} / 活动 {2}%', formatStorageRateMb(focusSet ? meta.focusedRead : card.totalRead), formatStorageRateMb(focusSet ? meta.focusedWrite : card.totalWrite), card.activePct)}</span>
            </div>
            ${ioBarHtml}
          </div>
        `;

      return `
        <div class="host-share-card host-storage-card ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
          <div class="host-share-card-head">
            <div class="host-share-card-title-wrap">
              <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
              <div class="host-share-title-col">
                <div class="host-share-title-line">
                  <span class="host-share-title">${tf('磁盘 {0}', card.disk.number)}</span>
                  <span class="host-share-model">${esc(card.disk.name)}</span>
                </div>
                <div class="host-share-badges">
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(normalizeBinaryStorageUnitText(card.disk.sizeText))}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.shareBadge)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.roleBadge)}</span></span>
                </div>
              </div>
            </div>
            <div class="host-share-reading-col">
              <span class="host-share-reading">${esc(meta.isOfflineEmpty ? t('已脱机') : meta.headCapReading)}</span>
            </div>
          </div>
          ${bodyBarsHtml}
        </div>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-share-stage">${cardsHtml}</div>
      ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
    </div>
  `;
}
