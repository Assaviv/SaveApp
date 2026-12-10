import { AbstractControl, ValidationErrors } from '@angular/forms';
import { Observable, of, timeout } from 'rxjs';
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
  return AUDIO_EXTENSION.test(new URL(normalizeUrl(url)).pathname)
    ? CardType.AUDIO
    : CardType.IMAGE;
}

/** The music service a link points at, or null. */
export function musicService(url: string): string | null {
  try {
    const host = new URL(normalizeUrl(url)).hostname
      .toLowerCase()
      .replace(/^(www|m)\./, '');
    return MUSIC_SERVICES[host] ?? null;
  } catch {
    return null;
  }
}

/** Refuses music-service links with `{ musicService: name }`: without a metadata lookup they would make a broken IMAGE card. */
export function musicServiceValidator(
  control: AbstractControl,
): ValidationErrors | null {
  const service = musicService(String(control.value ?? ''));
  return service ? { musicService: service } : null;
}

/** Whether the link really loads as an image (false after 10 s). Unsubscribing stops the download. */
export function imageLoads(url: string): Observable<boolean> {
  return new Observable<boolean>((subscriber) => {
    const img = new Image();
    img.onload = () => (subscriber.next(true), subscriber.complete());
    img.onerror = () => (subscriber.next(false), subscriber.complete());
    img.src = normalizeUrl(url);
    return () => {
      img.onload = img.onerror = null;
      img.src = '';
    };
  }).pipe(timeout({ first: 10_000, with: () => of(false) }));
}
