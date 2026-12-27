import { t, tf } from '../i18n.js';
import { networkScale } from '../network-chart.js';

export function createVmOverviewNetworkCard({
  appCtx,
  renderTitleFirstKvItemHtml,
  resolveOverviewChartColors,
  createUsageChartHtml
}) {
  function formatMacAddress(raw = '') {
    const clean = String(raw).replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (clean.length === 12) {
      return clean.match(/.{1,2}/g).join(':');
    }
    return String(raw || '').trim() || '--';
  }

  function resolveNetViewModel(net, vm = appCtx.getVm()) {
    const isRunning = Boolean(vm && vm.running);
    if (appCtx.serverAdapter.isLive) {
      if (!net) {
        return {
          isConnected: false,
          switchName: '',
          switchType: '--',
          macAddress: '--',
          macMode: '--',
          ipv4List: [],
          ipv6List: [],
          vlanText: t('未启用'),
          sendRate: '--',
          recvRate: '--',
          sendPts: [],
          recvPts: [],
          activeChart: false,
          railSub: t('未连接'),
          railStat: '',
          headerTitle: t('未连接'),
          headerReading: ''
        };
      }
      const rawSub = String(net.subtitle || '').trim();
      const isConn = Boolean(net.isConnected && rawSub);
      const sName = isConn ? rawSub : '';
      const macAddr = net.mac ? formatMacAddress(net.mac) : '--';
      const macMod = net.isStaticMac ? t('静态') : t('动态');
      const rawIps = Array.isArray(net.ips) ? net.ips.filter(Boolean) : [];
      const ipv4s = isRunning ? rawIps.filter((x) => !x.includes(':')) : [];
      if (isRunning && !ipv4s.length && net.ipv4 && net.ipv4 !== '--') ipv4s.push(...[].concat(net.ipv4).filter(Boolean));
      const ipv6s = isRunning ? rawIps.filter((x) => x.includes(':')) : [];
      if (isRunning && !ipv6s.length && net.ipv6) ipv6s.push(...[].concat(net.ipv6).filter(Boolean));
      const sRate = isRunning ? net.sendRate || net.txRate || '' : '';
      const rRate = isRunning ? net.recvRate || net.rxRate || '' : '';
      const sPts = Array.isArray(net.sendPts) ? net.sendPts.slice(-60) : [];
      const rPts = Array.isArray(net.recvPts) ? net.recvPts.slice(-60) : [];
      const act = isRunning && isConn;
      const hasRate = Boolean(sRate && rRate && (sRate !== '--' || rRate !== '--'));
      const hMode = appCtx.state.netHeaderMode || 'switch-ip';
      const hTitle = hMode === 'adapter-switch' ? net.title || t('网络适配器') : isConn ? sName : t('未连接');
      const hReading = hMode === 'adapter-switch' ? (isConn ? sName : t('未连接')) : '';
      return {
        isConnected: isConn,
        switchName: sName,
        switchType: isConn ? net.switchType || t('虚拟交换机') : '--',
        macAddress: macAddr,
        macMode: macMod,
        ipv4List: ipv4s,
        ipv6List: ipv6s,
        vlanText: net.vlanText || t('未启用'),
        sendRate: sRate,
        recvRate: rRate,
        sendPts: sPts,
        recvPts: rPts,
        activeChart: act, scale: networkScale(net),
        railSub: isConn ? sName : t('未连接'),
        railStat: act && hasRate ? tf('发 {0} 收 {1}', sRate, rRate) : '',
        headerTitle: hTitle,
        headerReading: hReading
      };
    }

    const mode = appCtx.state.netPreviewMode || 'connected';
    let isConnected = true;
    let switchName = (net && net.subtitle) || 'Default Switch';
    let switchType = 'NAT';
    let macAddress = formatMacAddress((net && net.mac) || '00:15:5D:01:2A:0B');
    let macMode = t('动态');
    let ipv4List = isRunning ? [(net && net.ipv4) || vm.ipWhenRunning || '172.24.118.94'] : [];
    let ipv6List = isRunning
      ? ['fd00:172:24::94', (net && net.ipv6) || vm.ipv6WhenRunning || 'fe80::215:5dff:fe01:2a0b']
      : [];
    let vlanText = t('未启用');
    let sendRate = isRunning ? (net && net.txRate) || '48 KB/s' : '0 KB/s';
    let recvRate = isRunning ? (net && net.rxRate) || '1.2 MB/s' : '0 KB/s';
    let sendPts = [10, 14, 12, 18, 15, 13];
    let recvPts = [16, 28, 22, 38, 30, 26];

    if (mode === 'bridge') {
      switchName = 'External-LAN';
      switchType = t('外部桥接');
      macAddress = '00:15:5D:01:2A:0B';
      macMode = t('静态');
      ipv4List = isRunning ? ['192.168.1.128'] : [];
      ipv6List = isRunning
        ? ['240e:3b0:1280:1::128', '240e:3b0:1280:1:8c4a:91ff:fe2b:41a0', 'fe80::215:5dff:fe01:2a0b']
        : [];
      vlanText = 'VLAN 20';
      sendRate = isRunning ? '860 KB/s' : '0 KB/s';
      recvRate = isRunning ? '14.5 MB/s' : '0 KB/s';
      sendPts = [18, 26, 22, 34, 28, 24];
      recvPts = [28, 46, 38, 62, 52, 48];
    } else if (mode === 'disconnected') {
      isConnected = false;
      switchName = '';
      switchType = '--';
      macAddress = '00:15:5D:01:2A:0B';
      macMode = t('动态');
      ipv4List = [];
      ipv6List = [];
      vlanText = t('未启用');
      sendRate = '0 KB/s';
      recvRate = '0 KB/s';
      sendPts = [6, 6, 6, 6, 6, 6];
      recvPts = [6, 6, 6, 6, 6, 6];
    }

    const activeChart = isRunning && isConnected;
    const railSub = isConnected ? switchName : t('未连接');
    const railStat = activeChart ? tf('发 {0} 收 {1}', sendRate, recvRate) : '';
    const headerMode = appCtx.state.netHeaderMode || 'switch-ip';
    const headerTitle =
      headerMode === 'adapter-switch' ? t('网络适配器') : isConnected ? switchName : t('未连接');
    const headerReading =
      headerMode === 'adapter-switch'
        ? isConnected
          ? switchName
          : t('未连接')
        : '';

    return {
      isConnected,
      switchName,
      switchType,
      macAddress,
      macMode,
      ipv4List,
      ipv6List,
      vlanText,
      sendRate,
      recvRate,
      sendPts,
      recvPts,
      activeChart,
      railSub,
      railStat,
      headerTitle,
      headerReading
    };
  }

  function renderNetIpKvItemHtml({ title, ipList = [], wide = false }) {
    const cls = wide ? 'dt-kv-item is-wide' : 'dt-kv-item';
    if (!ipList || ipList.length === 0) {
      return renderTitleFirstKvItemHtml({
        title,
        stateText: '--',
        wide
      });
    }
    if (ipList.length === 1) {
      const onlyIp = ipList[0];
      return renderTitleFirstKvItemHtml({
        title,
        stateText: onlyIp,
        wide
      });
    }
    const rowsHtml = ipList
      .map(
        (ip) => `
        <div class="dt-kv-multi-row">
          <span class="dt-kv-multi-val" title="${appCtx.escapeHtmlText(ip)}">${appCtx.escapeHtmlText(ip)}</span>
        </div>
      `
      )
      .join('');
    return `
      <div class="${cls}">
        <div class="dt-kv-head">
          <span class="dt-kv-title">${appCtx.escapeHtmlText(title)}</span>
        </div>
        <div class="dt-kv-multi-list">${rowsHtml}</div>
      </div>
    `;
  }

  function buildNetCanvasHtml(net, vm, chartHeight = 136, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    const info = resolveNetViewModel(net, vm);
    const cOpts = resolveOverviewChartColors('net', accentMode);
    const effectiveHeight = appCtx.state.singleChartHeight || chartHeight || 136;
    const cand = appCtx.state.netCandidate || 'a';
    const kvItems = [];

    if ( cand === 'a' ) {
      // 方案 A（推荐，2上1下同磁盘节奏）：顶部标题已是 Default Switch / 未连接
      // 左上 IPv4 地址 | 右上 MAC 地址 | 下方通栏 IPv6 地址
      kvItems.push(
        renderNetIpKvItemHtml({
          title: t('IPv4 地址'),
          ipList: info.ipv4List,
          wide: false
        }),
        renderTitleFirstKvItemHtml({
          title: t('MAC 地址'),
          stateText: info.macAddress
        }),
        renderNetIpKvItemHtml({
          title: t('IPv6 地址'),
          ipList: info.ipv6List,
          wide: true
        })
      );
    } else if (cand === 'b') {
      // 方案 B：左上 虚拟交换机（未连接时为 连接状态：未连接）| 右上 MAC 地址 + 下方 IPv4 通栏 + IPv6 通栏
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.isConnected ? t('虚拟交换机') : t('连接状态'),
          stateText: info.isConnected ? info.switchName : t('未连接')
        }),
        renderTitleFirstKvItemHtml({
          title: t('MAC 地址'),
          stateText: info.macAddress
        }),
        renderNetIpKvItemHtml({
          title: t('IPv4 地址'),
          ipList: info.ipv4List,
          wide: true
        }),
        renderNetIpKvItemHtml({
          title: t('IPv6 地址'),
          ipList: info.ipv6List,
          wide: true
        })
      );
    } else {
      // 方案 C（带 VLAN 与动态/静态 MAC）：左上 网络类型/状态 | 右上 VLAN + 左中 IPv4 | 右中 MAC + 下方 IPv6 通栏
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.isConnected ? t('网络模式') : t('连接状态'),
          stateText: info.isConnected ? info.switchType : t('未连接')
        }),
        renderTitleFirstKvItemHtml({
          title: 'VLAN',
          stateText: info.vlanText
        }),
        renderNetIpKvItemHtml({
          title: t('IPv4 地址'),
          ipList: info.ipv4List,
          wide: false
        }),
        renderTitleFirstKvItemHtml({
          title: t('MAC 地址'),
          stateText: `${info.macAddress} (${info.macMode})`
        }),
        renderNetIpKvItemHtml({
          title: t('IPv6 地址'),
          ipList: info.ipv6List,
          wide: true
        })
      );
    }

    return `
      <div class="transfer-charts-grid">
        ${createUsageChartHtml(t('发送'), info.activeChart, info.sendRate, info.sendPts, false, effectiveHeight, info.scale, cOpts)}
        ${createUsageChartHtml(t('接收'), info.activeChart, info.recvRate, info.recvPts, false, effectiveHeight, info.scale, cOpts)}
      </div>
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  return { resolveNetViewModel, buildNetCanvasHtml };
}
