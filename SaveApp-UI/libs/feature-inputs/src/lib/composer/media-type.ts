import { AbstractControl, ValidationErrors } from '@angular/forms';
import { CardType } from '@save-app/contracts';
import { normalizeUrl } from './link-url';

const AUDIO_EXTENSION = /\.(mp3|m4a|ogg|oga|wav|flac|aac|opus)$/i;

const MUSIC_SERVICES: Record<string, string> = {
  'open.spotify.com': 'Spotify',
  'spotify.link': 'Spotify',
  'music.youtube.com': 'YouTube Music',
  'youtube.com': 'YouTube',
  'youtu.be': 'YouTube',
  'soundcloud.com': 'SoundCloud',
  'music.apple.com': 'Apple Music',
};

/** AUDIO for an audio file, IMAGE otherwise. */
export function mediaTypeFromFile(file: Pick<File, 'type'>): CardType {
  return file.type.startsWith('audio/') ? CardType.AUDIO : CardType.IMAGE;
}

/** AUDIO for a link to an audio file, IMAGE otherwise. Expects a link `urlValidator` accepts. */
export function mediaTypeFromUrl(url: string): CardType {
  // shortcut: type from the file extension; replace with server-side metadata extraction (Spotify etc.)
  return AUDIO_EXTENSION.test(new URL(normalizeUrl(url)).pathname) ? CardType.AUDIO : CardType.IMAGE;
}

/** The music service a link points at, or null. */
export function musicService(url: string): string | null {
  try {
    const host = new URL(normalizeUrl(url)).hostname.toLowerCase().replace(/^(www|m)\./, '');
    return MUSIC_SERVICES[host] ?? null;
  } catch {
    return null;
  }
}

/** Refuses music-service links with `{ musicService: name }`: without a metadata lookup they would make a broken IMAGE card. */
export function musicServiceValidator(control: AbstractControl): ValidationErrors | null {
  const service = musicService(String(control.value ?? ''));
  return service ? { musicService: service } : null;
}
