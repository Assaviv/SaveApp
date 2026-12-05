import { Injectable, signal } from '@angular/core';

const WAVES_STORAGE_KEY = 'save-app-mobile-theme-waves';

/** UI preferences edited in the settings panel and kept in localStorage. The theme itself lives in ThemeService. */
@Injectable({ providedIn: 'root' })
export class SettingsPreferences {
  readonly wavesEnabled = signal(readBoolean(WAVES_STORAGE_KEY, true));

  setWavesEnabled(enabled: boolean): void {
    this.wavesEnabled.set(enabled);
    try {
      localStorage.setItem(WAVES_STORAGE_KEY, String(enabled));
    } catch {
      /* Keep the in-memory preference. */
    }
  }
}

function readBoolean(key: string, fallback: boolean): boolean {
  try {
    const saved = localStorage.getItem(key);
    return saved === null ? fallback : saved === 'true';
  } catch {
    return fallback;
  }
}
