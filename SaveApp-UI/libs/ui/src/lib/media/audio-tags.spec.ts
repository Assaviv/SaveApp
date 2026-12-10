import { readAudioFile } from './audio-tags';

const parseBlob = jest.fn();
jest.mock('music-metadata', () => ({ parseBlob: (...args: unknown[]) => parseBlob(...args) }));

const file = () => new File(['abc'], 'song.mp3', { type: 'audio/mpeg' });

describe('readAudioFile', () => {
  beforeEach(() => parseBlob.mockReset());

  it('returns the data URL with title, artist and album', async () => {
    parseBlob.mockResolvedValue({ common: { title: ' Song ', artist: 'Artist', album: 'Album' } });
    const tags = await readAudioFile(file());
    expect(tags.title).toBe('Song');
    expect(tags.value).toEqual({ src: expect.stringMatching(/^data:audio\/mpeg;base64,/), artist: 'Artist', album: 'Album' });
  });

  it('leaves out empty tags and a cover it cannot draw', async () => {
    // jsdom has no createImageBitmap, so the cover is dropped instead of failing the read
    parseBlob.mockResolvedValue({ common: { artist: '', picture: [{ format: 'image/png', data: new Uint8Array([1]) }] } });
    const tags = await readAudioFile(file());
    expect(tags.title).toBeUndefined();
    expect(Object.keys(tags.value)).toEqual(['src']);
  });

  it('still returns the file when the tags are unreadable', async () => {
    parseBlob.mockRejectedValue(new Error('bad tags'));
    const tags = await readAudioFile(file());
    expect(tags.value.src).toMatch(/^data:/);
  });
});
