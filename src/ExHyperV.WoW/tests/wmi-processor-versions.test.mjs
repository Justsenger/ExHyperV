import assert from 'node:assert/strict';
import test from 'node:test';
import { evaluateLocalFieldCondition } from '../scripts/vm-conditions.js';

function condition(name, vmVersion, processorSupportedProps = [name]) {
  return evaluateLocalFieldCondition('Processor.' + name, { state: 'PoweredOff' }, {
    vmVersion, processorSupportedProps, isArm64Host: name === 'LpiMode'
  });
}

test('processor version boundaries match the provider checks', () => {
  for (const [name, below, minimum] of [
    ['EnablePerfmonArchPmu', '9.3', '10.0'],
    ['PhysicalAddressWidth', '11.0', '11.1'],
    ['LpiMode', '12.0', '12.1']
  ]) {
    assert.equal(condition(name, below).reasonCode, 'VmConfigVersionTooLow', name);
    assert.equal(condition(name, minimum).canModify, true, name);
  }
});

test('offline CPU brand and frequency fields require a column without a fabricated version floor', () => {
  for (const name of [
    'CpuBrandString', 'PerfCpuFreqCapMhz', 'PerfCpuFreqMinMhz', 'PerfCpuFreqDesiredMhz',
    'PerfCpuAutonomousActivityWindow', 'PerfCpuEnergyPerformancePreference', 'PerfCpuIgnoreHostMaxFrequency'
  ]) {
    assert.equal(condition(name, '9.0').canModify, true, name);
    assert.equal(condition(name, '9.0', []).reasonCode, 'HostSettingMissing', name);
  }
});
