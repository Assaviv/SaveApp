import { FormControl } from '@angular/forms';
import { CardType } from '@save-app/contracts';
import {
  imageLoads,
  mediaTypeFromFile,
  mediaTypeFromUrl,
  musicService,
  musicServiceValidator,
} from './media-type';

describe('media-type', () => {
  it('picks the type from a file', () => {
    expect(mediaTypeFromFile({ type: 'audio/mpeg' })).toBe(CardType.AUDIO);
    expect(mediaTypeFromFile({ type: 'image/png' })).toBe(CardType.IMAGE);
    expect(mediaTypeFromFile({ type: '' })).toBe(CardType.IMAGE);
  });

  it('picks the type from the extension of a link path', () => {
    expect(mediaTypeFromUrl('https://example.com/song.mp3')).toBe(
      CardType.AUDIO,
    );
    expect(mediaTypeFromUrl('example.com/a/Track.FLAC?x=1')).toBe(
      CardType.AUDIO,
    );
    expect(mediaTypeFromUrl('https://example.com/cat.png')).toBe(
      CardType.IMAGE,
    );
    expect(mediaTypeFromUrl('https://example.com/song.mp3.html')).toBe(
      CardType.IMAGE,
    );
  });

  it('knows music-service hosts', () => {
    expect(musicService('https://open.spotify.com/track/1')).toBe('Spotify');
    expect(musicService('www.youtube.com/watch?v=1')).toBe('YouTube');
    expect(musicService('https://soundcloud.com/a/b')).toBe('SoundCloud');
    expect(musicService('https://example.com/song.mp3')).toBeNull();
    expect(musicService('')).toBeNull();
  });

  it('refuses music-service links in the validator', () => {
    expect(
      musicServiceValidator(new FormControl('https://music.apple.com/x')),
    ).toEqual({ musicService: 'Apple Music' });
    expect(
      musicServiceValidator(new FormControl('https://example.com/cat.png')),
    ).toBeNull();
  });
});

describe('imageLoads', () => {
  it('gives up after 10 s when the link never loads', () => {
    jest.useFakeTimers();
    const results: boolean[] = [];
    imageLoads('https://example.com/never').subscribe((ok) => results.push(ok));
    jest.advanceTimersByTime(10_000);
    jest.useRealTimers();

    expect(results).toEqual([false]);
  });
});
