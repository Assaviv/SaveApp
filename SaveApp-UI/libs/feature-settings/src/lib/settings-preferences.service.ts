import { Injectable, signal } from '@angular/core';

const WAVES_STORAGE_KEY = 'save-app-mobile-theme-waves';
const AI_SUGGEST_STORAGE_KEY = 'save-app-ai-suggest';

/** UI preferences edited in the settings panel and kept in localStorage. The theme itself lives in ThemeService. */
@Injectable({ providedIn: 'root' })
export class SettingsPreferences {
  readonly wavesEnabled = signal(readBoolean(WAVES_STORAGE_KEY, true));
  /** AI completion of a card's key/value while typing. Off by default: it calls the server's LLM. */
  readonly aiSuggestEnabled = signal(readBoolean(AI_SUGGEST_STORAGE_KEY, false));

  setWavesEnabled(enabled: boolean): void {
    this.wavesEnabled.set(enabled);
    writeBoolean(WAVES_STORAGE_KEY, enabled);
  }

  setAiSuggestEnabled(enabled: boolean): void {
    this.aiSuggestEnabled.set(enabled);
    writeBoolean(AI_SUGGEST_STORAGE_KEY, enabled);
  }
}

function writeBoolean(key: string, value: boolean): void {
  try {
    localStorage.setItem(key, String(value));
  } catch {
    /* Keep the in-memory preference. */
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
