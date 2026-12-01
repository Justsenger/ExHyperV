export interface CandidateItem {
  attr: string;
  value: string;
  label: string;
  icon?: string;
  swatches?: string[];
  active?: boolean;
}

export interface CandidateStepper {
  attr: string;
  key: string;
  min: number;
  max: number;
  step: number;
  defaultValue: number;
  unit?: string;
}

export interface CandidateSection {
  id: string;
  subhead: string;
  scope?: string;
  columns?: number;
  stepper?: CandidateStepper;
  items: CandidateItem[];
}

export interface CandidatePanelConfig {
  title: string;
  sections: CandidateSection[];
  mappings: [string, string][];
}

export const HOST_CANDIDATE_PANEL: CandidatePanelConfig = {
  title: '宿主网络调试',
  sections: [
    {
      id: 'dcpSwitchScenario',
      subhead: '模拟交换机数量',
      columns: 2,
      items: [
        { attr: 'data-host-switch-scenario', value: 'standard', label: '标准 (7 台)', active: true },
        { attr: 'data-host-switch-scenario', value: 'minimal', label: '仅默认 (1 台)' },
        { attr: 'data-host-switch-scenario', value: 'dense', label: '高密度 (12 台)' },
        { attr: 'data-host-switch-scenario', value: 'empty', label: '空状态' }
      ]
    }
  ],
  mappings: [
    ['data-host-switch-scenario', 'switchScenario']
  ]
};
