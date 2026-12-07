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
  title: '宿主调试',
  sections: [],
  mappings: []
};

export function getHostCandidatePanel(lang: string = 'zh-CN'): CandidatePanelConfig {
  const isEn = String(lang).toLowerCase().startsWith('en');
  return isEn ? { ...HOST_CANDIDATE_PANEL, title: 'Host debug' } : HOST_CANDIDATE_PANEL;
}
