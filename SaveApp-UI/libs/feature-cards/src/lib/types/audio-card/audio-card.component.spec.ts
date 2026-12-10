import { ElementRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CardResponse } from '@save-app/contracts';
import { CollectionsFacade } from '@save-app/data-access';
import { readAudioFile } from '@save-app/ui';
import { CardActions } from '../../card-actions';
import { AudioCardComponent, formatTime } from './audio-card.component';

// Partial: card-builder still imports the real components from @save-app/ui.
jest.mock('@save-app/ui', () => ({
  ...jest.requireActual('@save-app/ui'),
  readAudioFile: jest.fn(),
}));

function create(value?: unknown): AudioCardComponent {
  TestBed.resetTestingModule().configureTestingModule({
    providers: [
      { provide: CardActions, useValue: {} },
      { provide: CollectionsFacade, useValue: null },
    ],
  });
  const component = TestBed.runInInjectionContext(
    () => new AudioCardComponent(),
  );
  component.card = { key: 'Song', value } as CardResponse;
  return component;
}

describe('AudioCardComponent', () => {
  it('formats seconds as m:ss', () => {
    expect(formatTime(0)).toBe('0:00');
    expect(formatTime(5.9)).toBe('0:05');
    expect(formatTime(125)).toBe('2:05');
    expect(formatTime(NaN)).toBe('0:00');
  });

  it('seeking sets the audio currentTime', () => {
    const component = create({ src: 'a.mp3' });
    const audio = document.createElement('audio');
    Object.defineProperty(component, 'audio', {
      value: () => new ElementRef(audio),
    });

    component.seek({ target: { value: '42.5' } } as unknown as Event);

    expect(audio.currentTime).toBe(42.5);
    expect(component.current()).toBe(42.5);
  });

  it('builds the meta line from whichever of artist and album exist', () => {
    expect(create({ src: 'a', artist: 'A', album: 'B' }).meta).toBe('A · B');
    expect(create({ src: 'a', artist: 'A' }).meta).toBe('A');
    expect(create({ src: 'a', album: 'B' }).meta).toBe('B');
    expect(create({ src: 'a' }).meta).toBe('');
  });

  it('has a cover style only with a cover', () => {
    expect(create({ src: 'a' }).coverImage).toBeNull();
    expect(
      create({ src: 'a', cover: 'data:image/jpeg;base64,AA' }).coverImage,
    ).toBe('url("data:image/jpeg;base64,AA")');
  });

  it('Replace sets the whole value from the file and keeps the key', async () => {
    const value = { src: 'data:audio/mpeg;base64,BB', artist: 'New' };
    jest.mocked(readAudioFile).mockResolvedValue({ value, title: 'Other' });
    const component = create({ src: 'old', album: 'Old album', cover: 'c' });
    component.failed.set(true);
    const file = new File([''], 'new.mp3');

    await component.handleAudioInput({
      target: { files: [file] },
    } as unknown as Event);

    expect(readAudioFile).toHaveBeenCalledWith(file);
    expect(component.card.value).toEqual(value);
    expect(component.card.key).toBe('Song');
    expect(component.failed()).toBe(false);
  });
});
