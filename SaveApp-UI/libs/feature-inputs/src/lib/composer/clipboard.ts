import { Capacitor } from '@capacitor/core';

/** Reads clipboard text for the composer's paste button. */
export function readClipboardText(): Promise<string> {
  return navigator.clipboard.readText();
}

/**
 * Whether to show the paste button. On the web it shows wherever the clipboard API exists; Firefox and Safari
 * add their own "Paste" popup, which is accepted there.
 */
export async function canReadClipboard(): Promise<boolean> {
  // shortcut: the Android WebView shows its own "Paste" bubble for readText, so no button in the app; add @capacitor/clipboard to read natively.
  if (Capacitor.isNativePlatform()) return false;
  return !!navigator.clipboard?.readText;
}
