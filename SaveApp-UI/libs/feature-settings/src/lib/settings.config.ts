import { InjectionToken, Provider } from '@angular/core';
import { bgcolor } from '@save-app/models';

/** A block of the settings panel. Each app lists the ones its platform supports. */
export type SettingsSection = 'account' | 'waves' | 'ai' | 'appearance';

export interface SettingsConfig {
  /** Sections to show, in this order. */
  sections: SettingsSection[];
}

export interface ThemeOption {
  id: bgcolor;
  label: string;
}

export const THEME_OPTIONS: ThemeOption[] = [
  { id: 'system', label: 'System' },
  { id: 'elemental', label: 'Elemental' },
  { id: 'elemental-dark', label: 'Elemental Dark' },
  { id: 'electric-violet', label: 'Electric Violet' },
  { id: 'juicy-orange', label: 'Juicy Orange' },
  { id: 'mojito', label: 'Mojito' },
  { id: 'cherry', label: 'Cherry' },
  { id: 'modern-bg', label: 'Modern' },
];

export const SETTINGS_CONFIG = new InjectionToken<SettingsConfig>('SETTINGS_CONFIG', {
  providedIn: 'root',
  factory: () => ({ sections: ['account', 'appearance'] }),
});

export function provideSettings(config: SettingsConfig): Provider {
  return { provide: SETTINGS_CONFIG, useValue: config };
}
