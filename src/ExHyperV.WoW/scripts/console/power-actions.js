import { t, tf } from '../i18n.js';
import { evaluateLocalFieldCondition } from '../vm-conditions.js';
import { normalizeVmStateKey } from '../vm-state.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createPowerActions(context) {
  const { getDefaultPowerAction, executeVmPowerAction, enableConsoleSupport, onVmPowerChanged } = context.options;
  const { turnOffModal, turnOffTitle, turnOffBody, turnOffDesc, powerFlyout, primaryActionBtn } = context.elements;
  const { sessions } = context;

  let pendingConfirmResolve = null;

  function readDefaultPowerAction(session) {
    const fromGetter = getDefaultPowerAction?.();
    if (fromGetter) return String(fromGetter);
    if (session?.vm?.defaultPowerAction) return String(session.vm.defaultPowerAction);
    try {
      const saved = localStorage.getItem('exhyperv.defaultPowerAction');
      if (saved === 'Save' || saved === 'Shutdown') return saved;
    } catch {}
    return 'Shutdown';
  }

  function closeTurnOffConfirm(confirmed) {
    if (turnOffModal) turnOffModal.hidden = true;
    const resolve = pendingConfirmResolve;
    pendingConfirmResolve = null;
    if (typeof resolve === 'function') resolve(Boolean(confirmed));
  }

  function openTurnOffConfirm({ title, paragraphs }) {
    if (!turnOffModal) return Promise.resolve(true);
    closeTurnOffConfirm(false);
    if (turnOffTitle) turnOffTitle.textContent = title;
    const lines = (Array.isArray(paragraphs) ? paragraphs : [paragraphs]).filter((p) => typeof p === 'string' && p.trim().length > 0);
    if (turnOffBody) {
      turnOffBody.innerHTML = lines
        .map((line, idx) => `<p${idx === 0 ? ' id="consoleTurnOffDesc"' : ''}>${context.viewRender.escapeHtml(line)}</p>`)
        .join('');
    } else if (turnOffDesc && lines[0]) {
      turnOffDesc.textContent = lines[0];
    }
    turnOffModal.hidden = false;
    return new Promise((resolve) => {
      pendingConfirmResolve = resolve;
    });
  }

  function canRunPower(session, action) {
    if (!session) return false;
    if (!session.busyPower) return true;
    return (
      session.activePowerAction !== 'turnoff' &&
      action !== session.activePowerAction &&
      (action === 'turnoff' || action === 'restart')
    );
  }

  function canEscalateStopError(err) {
    if (!err || err.canEscalate === false) return false;
    const kind = String(err.errorKind || '').toLowerCase();
    if (kind === 'outcomeunknown' || kind === 'cancelled') return false;
    const code = String(err.diagnosticCode || err.code || '').toLowerCase();
    if (code === 'accessdenied' || code === 'notfound' || code === 'vmmsunavailableorshuttingdown') return false;
    return true;
  }

  async function handlePowerAction(session, act) {
    if (!session || !act) return;
    if (act === 'connect-only') {
      context.socketStream.startSessionConnecting(session, session.mode);
      return;
    }
    if (!canRunPower(session, act)) return;
    const gen = (session.powerGeneration = (session.powerGeneration || 0) + 1);
    const isCurrent = () => session.powerGeneration === gen && sessions.has(session.id);
    session.busyPower = true;
    session.activePowerAction = act;
    session.activePowerFromState = normalizeVmStateKey(session.vm);
    context.viewRender.render();
    try {
      if (act === 'turnoff') {
        const confirmed = await openTurnOffConfirm({
          title: tf('强制关闭 {0}？', session.vm.name || t('虚拟机')),
          paragraphs: [t('强制断电会丢失虚拟机系统中未保存的数据')]
        });
        if (!confirmed || !isCurrent()) return;
      }

      if (act === 'start') {
        if (session.vm.running) {
          context.socketStream.startSessionConnecting(session, session.mode);
          return;
        }
        context.socketStream.closeSessionSocket(session);
        session.connState = 'connecting';
        session.liveError = '';
        context.viewRender.render();
        if (typeof executeVmPowerAction === 'function') {
          try {
            await executeVmPowerAction(session.vm.id, 'start');
          } catch (err) {
            if (!isCurrent()) return;
            session.connState = 'stopped';
            session.liveError = err?.message || t('启动虚拟机失败');
            context.viewRender.render();
            context.viewRender.showToast(session.liveError, 'error');
            return;
          }
        }
        if (!isCurrent()) return;
        session.vm.running = true;
        session.vm.state = 'Running';
        session.activePowerAction = null;
        session.activePowerFromState = null;
        onVmPowerChanged?.({ ...session.vm, action: 'start' });
        context.socketStream.startSessionConnecting(session, session.mode);
        return;
      }

      if (act === 'restart') {
        context.socketStream.closeSessionSocket(session);
        session.connState = 'connecting';
        session.liveError = '';
        context.viewRender.render();
        if (typeof executeVmPowerAction === 'function') {
          try {
            await executeVmPowerAction(session.vm.id, 'restart');
          } catch (err) {
            if (!isCurrent()) return;
            session.connState = session.vm.running ? 'disconnected' : 'stopped';
            session.liveError = err?.message || t('重启虚拟机失败');
            context.viewRender.render();
            context.viewRender.showToast(session.liveError, 'error');
            return;
          }
        }
        if (!isCurrent()) return;
        session.activePowerAction = null;
        session.activePowerFromState = null;
        context.socketStream.startSessionConnecting(session, session.mode);
        return;
      }

      if (typeof executeVmPowerAction === 'function') {
        try {
          const handled = await executeVmPowerAction(session.vm.id, act);
          if (!isCurrent()) return;
          if (handled !== true) {
            session.vm.running = false;
            onVmPowerChanged?.(session.vm);
          }
        } catch (err) {
          if (!isCurrent()) return;
          if (act === 'shutdown' && session.vm.running && canEscalateStopError(err)) {
            const reason = err?.message || t('电源操作失败');
            const escalate = await openTurnOffConfirm({
              title: tf('无法正常关闭 {0}', session.vm.name || t('虚拟机')),
              paragraphs: [reason, t('是否强制关闭？这等于断电，虚拟机内未保存的数据将会丢失。')]
            });
            if (!escalate || !isCurrent()) return;
            session.activePowerAction = 'turnoff';
            context.viewRender.render();
            try {
              const forcedHandled = await executeVmPowerAction(session.vm.id, 'turnoff');
              if (!isCurrent()) return;
              if (forcedHandled !== true) {
                session.vm.running = false;
                onVmPowerChanged?.(session.vm);
              }
            } catch (forceErr) {
              if (!isCurrent()) return;
              context.viewRender.showToast(forceErr?.message || t('电源操作失败'), 'error');
              return;
            }
          } else {
            context.viewRender.showToast(err?.message || t('电源操作失败'), 'error');
            return;
          }
        }
      }
      context.socketStream.closeSessionSocket(session);
      session.vm.running = false;
      session.connState = 'stopped';
      session.inputCaptured = false;
      context.viewRender.render();
    } finally {
      if (session.powerGeneration === gen) {
        session.busyPower = false;
        session.activePowerAction = null;
        session.activePowerFromState = null;
        if (sessions.has(session.id)) context.viewRender.render();
      }
    }
  }

  async function handleEnableConsole(session) {
    if (!session || session.busyPower || session.busyEnableConsole) return;
    const enableCond = evaluateLocalFieldCondition('Console.BasicEnabled', session.vm, {
      shielded: Boolean(session.adv?.shielding)
    });
    if (!enableCond.canModify) return;
    const gen = (session.powerGeneration = (session.powerGeneration || 0) + 1);
    const isCurrent = () => session.powerGeneration === gen && sessions.has(session.id);
    session.busyEnableConsole = true;
    context.viewRender.render();
    try {
      let updated = null;
      if (typeof enableConsoleSupport === 'function') {
        updated = await enableConsoleSupport(session.vm.id);
      } else {
        updated = { adv: { ...session.adv, consoleSupport: true } };
      }
      if (!isCurrent()) return;
      if (updated?.vm) session.vm = { ...session.vm, ...updated.vm };
      if (updated?.adv) session.adv = { ...session.adv, ...updated.adv };
      else session.adv = { ...session.adv, consoleSupport: true };

      if (context.sessionTabs.isConsoleDisabled(session.vm, session.adv)) {
        session.connState = 'disabled';
        context.viewRender.render();
      } else if (!session.vm.running) {
        session.connState = 'stopped';
        context.viewRender.render();
      } else {
        context.socketStream.startSessionConnecting(session, session.mode);
      }
    } catch (err) {
      if (!isCurrent()) return;
      context.viewRender.showToast(err?.message || t('启用控制台失败'), 'error');
      context.viewRender.render();
    } finally {
      if (isCurrent()) {
        session.busyEnableConsole = false;
        context.viewRender.render();
      }
    }
  }

  function startActiveVm() {
    const session = context.sessionTabs.activeSession();
    if (!session || (/** @type {HTMLButtonElement | null} */ (primaryActionBtn))?.disabled) return;
    if (session.connState === 'disabled') {
      void handleEnableConsole(session);
      return;
    }
    if (session.vm.running && session.connState === 'disconnected') {
      void handlePowerAction(session, 'connect-only');
      return;
    }
    void handlePowerAction(session, 'start');
  }

  function openPowerFlyout(anchorEl, fromCapsule, e) {
    const session = context.sessionTabs.activeSession();
    if (!session || !powerFlyout) return;
    const isSavePrimary = readDefaultPowerAction(session).toLowerCase() === 'save';
    /** @type {HTMLElement | null} */
    const shutdownItem = powerFlyout.querySelector('[data-console-power="shutdown"]');
    /** @type {HTMLElement | null} */
    const saveItem = powerFlyout.querySelector('[data-console-power="save"]');
    const restartItem = powerFlyout.querySelector('[data-console-power="restart"]');
    if (fromCapsule) {
      if (shutdownItem) shutdownItem.hidden = false;
      if (saveItem) saveItem.hidden = false;
      if (typeof powerFlyout.insertBefore === 'function' && restartItem && shutdownItem && saveItem) {
        if (isSavePrimary) {
          powerFlyout.insertBefore(shutdownItem, restartItem);
          powerFlyout.insertBefore(saveItem, restartItem);
        } else {
          powerFlyout.insertBefore(saveItem, restartItem);
          powerFlyout.insertBefore(shutdownItem, restartItem);
        }
      }
    } else {
      if (shutdownItem) shutdownItem.hidden = !isSavePrimary;
      if (saveItem) saveItem.hidden = isSavePrimary;
    }
    powerFlyout.querySelectorAll('[data-console-power]').forEach((item) => {
      const act = item.getAttribute('data-console-power');
      if (act) (/** @type {HTMLInputElement} */ (item)).disabled = !canRunPower(session, act);
    });
    context.flyoutMenus.toggleFlyoutMenu(powerFlyout, e, anchorEl);
  }

  return {
    readDefaultPowerAction, canRunPower, closeTurnOffConfirm, startActiveVm, handlePowerAction,
    openPowerFlyout
  };
}
