import { ElementRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CollectionsFacade } from '@save-app/data-access';
import { CardActions } from '../../card-actions';
import { AudioCardComponent, formatTime } from './audio-card.component';

describe('AudioCardComponent', () => {
  it('formats seconds as m:ss', () => {
    expect(formatTime(0)).toBe('0:00');
    expect(formatTime(5.9)).toBe('0:05');
    expect(formatTime(125)).toBe('2:05');
    expect(formatTime(NaN)).toBe('0:00');
  });

  it('seeking sets the audio currentTime', () => {
    TestBed.configureTestingModule({
      providers: [
        { provide: CardActions, useValue: {} },
        { provide: CollectionsFacade, useValue: null },
      ],
    });
    const component = TestBed.runInInjectionContext(
      () => new AudioCardComponent(),
    );
    const audio = document.createElement('audio');
    Object.defineProperty(component, 'audio', {
      value: () => new ElementRef(audio),
    });

    component.seek({ target: { value: '42.5' } } as unknown as Event);

    expect(audio.currentTime).toBe(42.5);
    expect(component.current()).toBe(42.5);
  });
});
