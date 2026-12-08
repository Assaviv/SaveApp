import { AbstractControl, ValidationErrors } from '@angular/forms';

/** Adds https:// to a link typed without a scheme. */
export function normalizeUrl(value: string): string {
  const trimmed = value.trim();
  return /^https?:\/\//i.test(trimmed) ? trimmed : `https://${trimmed}`;
}

/** Accepts a URL with or without a scheme whose host has a dot. Empty is left to `required`. */
export function urlValidator(control: AbstractControl): ValidationErrors | null {
  const value = String(control.value ?? '').trim();
  if (!value) return null;
  try {
    return new URL(normalizeUrl(value)).hostname.includes('.') ? null : { url: true };
  } catch {
    return { url: true };
  }
}
