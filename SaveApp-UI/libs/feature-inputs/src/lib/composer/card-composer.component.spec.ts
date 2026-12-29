import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { finalize, of, Subject } from 'rxjs';
import { CardType } from '@save-app/contracts';
import { SettingsPreferences } from '@save-app/feature-settings';
import { readAudioFile } from '@save-app/ui';
import { imageLoads } from './media-type';
import { CardCreator } from '../input/card-creator';
import { CardSuggestService } from '../input/card-suggest.service';
import { InputsManagmentService } from '../input/inputs-managment.service';
import { CardComposerComponent } from './card-composer.component';

jest.mock('@save-app/ui', () => ({
  ...jest.requireActual('@save-app/ui'),
  readAudioFile: jest.fn(),
}));
const readAudio = readAudioFile as jest.MockedFunction<typeof readAudioFile>;
// jsdom never loads images, so the link check is mocked: links load unless a test says otherwise.
jest.mock('./media-type', () => ({
  ...jest.requireActual('./media-type'),
  imageLoads: jest.fn(),
}));
const imageLoad = imageLoads as jest.MockedFunction<typeof imageLoads>;
beforeEach(() => imageLoad.mockReturnValue(of(true)));
const AUDIO_SRC = 'data:audio/mpeg;base64,YWJj';

describe('CardComposerComponent', () => {
  let fixture: ComponentFixture<CardComposerComponent>;
  let component: CardComposerComponent;
  let create: jest.Mock;

  beforeEach(async () => {
    create = jest.fn();
    await TestBed.configureTestingModule({
      imports: [CardComposerComponent],
      providers: [
        { provide: CardCreator, useValue: { create } },
        { provide: CardSuggestService, useValue: { suggest: jest.fn() } },
        provideNoopAnimations(),
      ],
    }).compileComponents();
    TestBed.inject(InputsManagmentService).changeInput(CardType.SUBJECT);

    fixture = TestBed.createComponent(CardComposerComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  const chip = (label: string) => {
    const found = fixture.debugElement
      .queryAll(By.css('.type-chip'))
      .find((c) => c.nativeElement.textContent.includes(label));
    if (!found) throw new Error(`No chip ${label}`);
    return found;
  };

  it('switches type from a chip and shows its fields', () => {
    chip('Story').nativeElement.click();
    fixture.detectChanges();

    expect(component.type()).toBe(CardType.STORY);
    expect(chip('Story').nativeElement.getAttribute('aria-checked')).toBe(
      'true',
    );
    expect(fixture.debugElement.queryAll(By.css('textarea'))).toHaveLength(2);
  });

  it('keeps the title when the type changes', () => {
    component.inputForm.patchValue({ keyInput: 'Dog' });
    component.selectType(CardType.KEY_VALUE);

    expect(component.inputForm.value.keyInput).toBe('Dog');
    expect(component.inputForm.invalid).toBe(true); // the value is now required
  });

  it('creates a note from the title alone', () => {
    component.inputForm.patchValue({ keyInput: 'Buy milk' });
    component.submit();

    expect(create).toHaveBeenCalledWith({
      cardType: CardType.SUBJECT,
      key: 'Buy milk',
      value: undefined,
    });
  });

  it('refuses a title or value of only spaces and newlines', () => {
    component.inputForm.patchValue({ keyInput: ' \n' });
    expect(component.inputForm.invalid).toBe(true);

    component.selectType(CardType.STORY);
    component.inputForm.patchValue({ keyInput: 'Title', valueInput: '\n\n' });
    expect(component.inputForm.invalid).toBe(true);

    component.inputForm.patchValue({ valueInput: 'a\nb' });
    expect(component.inputForm.valid).toBe(true);
  });

  it('refuses text over the limit, says so, and keeps what was typed', () => {
    component.selectType(CardType.STORY);
    fixture.detectChanges(); // the value field is there before anyone types
    component.inputForm.patchValue({ keyInput: 'Title', valueInput: 'x'.repeat(150_000) });
    component.submit();
    fixture.detectChanges();

    expect(create).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('[role=alert]').textContent).toContain('150,000 characters');
    expect(component.inputForm.value.keyInput).toBe('Title');

    component.inputForm.patchValue({ valueInput: 'x'.repeat(149_995) });
    component.submit();
    expect(create).toHaveBeenCalledTimes(1);
  });

  it('sends a to-do as a boolean, even after a reset', () => {
    component.selectType(CardType.CHECKBOX);
    component.inputForm.patchValue({ keyInput: 'Call mom' });
    component.submit();
    component.inputForm.patchValue({ keyInput: 'Pay rent' });
    component.submit();

    expect(create).toHaveBeenNthCalledWith(1, {
      cardType: CardType.CHECKBOX,
      key: 'Call mom',
      value: false,
    });
    expect(create).toHaveBeenNthCalledWith(2, {
      cardType: CardType.CHECKBOX,
      key: 'Pay rent',
      value: false,
    });
  });

  it('validates and normalizes links', () => {
    component.selectType(CardType.LINK);
    component.inputForm.patchValue({
      keyInput: 'Docs',
      valueInput: 'not a link',
    });
    expect(component.inputForm.invalid).toBe(true);

    component.inputForm.patchValue({ valueInput: 'angular.dev' });
    component.submit();

    expect(create).toHaveBeenCalledWith({
      cardType: CardType.LINK,
      key: 'Docs',
      value: 'https://angular.dev',
    });
  });

  it('pastes the clipboard at the caret of the field edited last', async () => {
    Object.defineProperty(navigator, 'clipboard', {
      value: { readText: () => Promise.resolve('milk') },
      configurable: true,
    });
    component.selectType(CardType.STORY);
    fixture.detectChanges();
    const [title, value] = fixture.debugElement
      .queryAll(By.css('textarea'))
      .map((d) => d.nativeElement as HTMLTextAreaElement);
    title.value = 'Buy ';
    title.dispatchEvent(new Event('input'));
    value.focus();
    title.focus();
    title.setSelectionRange(4, 4);

    await component.paste();

    expect(component.inputForm.value.keyInput).toBe('Buy milk');
    expect(component.inputForm.value.valueInput).toBe('');
  });

  describe('media', () => {
    const pick = async (file: File) => {
      component.pickMedia({
        target: { files: [file], value: '' },
      } as unknown as Event);
      for (let i = 0; i < 50 && !component.inputForm.value.valueInput; i++)
        await new Promise((r) => setTimeout(r, 5));
    };

    const setLink = (link: string) => {
      component.mediaLink.setValue(link);
      jest.advanceTimersByTime(500);
    };

    beforeEach(() => {
      readAudio.mockResolvedValue({ value: { src: AUDIO_SRC } });
      component.selectType(CardType.IMAGE);
    });

    afterEach(() => jest.useRealTimers());

    it('sets AUDIO from an audio file, keeps it as the value and prefills an empty title', async () => {
      await pick(new File(['abc'], 'My Song.mp3', { type: 'audio/mpeg' }));
      fixture.detectChanges();

      expect(component.type()).toBe(CardType.AUDIO);
      expect(component.inputForm.value.keyInput).toBe('My Song');
      expect(component.inputForm.value.valueInput).toEqual({ src: AUDIO_SRC });
      expect(chip('Media').nativeElement.getAttribute('aria-checked')).toBe(
        'true',
      );
      expect(
        fixture.debugElement.query(By.css('audio.audio-preview')),
      ).toBeTruthy();

      const value = component.inputForm.value.valueInput;
      component.submit();
      expect(create).toHaveBeenCalledWith({
        cardType: CardType.AUDIO,
        key: 'My Song',
        value,
      });
    });

    it("takes an audio file's tags: the value with its cover, and the key from its title", async () => {
      const value = {
        src: AUDIO_SRC,
        artist: 'Queen',
        album: 'A Night at the Opera',
        cover: 'data:image/jpeg;base64,eHl6',
      };
      readAudio.mockResolvedValue({ value, title: 'Bohemian Rhapsody' });
      await pick(new File(['abc'], 'track01.mp3', { type: 'audio/mpeg' }));
      fixture.detectChanges();

      expect(component.inputForm.value.keyInput).toBe('Bohemian Rhapsody');
      expect(component.inputForm.value.valueInput).toEqual(value);
      expect(
        fixture.debugElement
          .query(By.css('audio.audio-preview'))
          .nativeElement.getAttribute('src'),
      ).toBe(AUDIO_SRC);
      expect(
        fixture.debugElement
          .query(By.css('img.preview'))
          .nativeElement.getAttribute('src'),
      ).toBe(value.cover);
      expect(fixture.debugElement.query(By.css('input[type=url]'))).toBeNull(); // a file, not a link
    });

    it('drops a tag read that finishes after Remove', async () => {
      let finish!: (tags: Awaited<ReturnType<typeof readAudioFile>>) => void;
      readAudio.mockReturnValue(new Promise((resolve) => (finish = resolve)));
      component.pickMedia({
        target: {
          files: [new File(['abc'], 'slow.mp3', { type: 'audio/mpeg' })],
          value: '',
        },
      } as unknown as Event);
      component.clearMedia();
      finish({ value: { src: AUDIO_SRC } });
      await new Promise((r) => setTimeout(r));

      expect(component.inputForm.value.valueInput).toBe('');
      expect(component.type()).toBe(CardType.IMAGE);
    });

    it('sets IMAGE from an image file and keeps a typed title', async () => {
      TestBed.inject(InputsManagmentService).changeInput(CardType.AUDIO);
      component.inputForm.patchValue({ keyInput: 'Cat' });
      await pick(new File(['abc'], 'cat.png', { type: 'image/png' }));

      expect(component.type()).toBe(CardType.IMAGE);
      expect(component.inputForm.value.keyInput).toBe('Cat');
      expect(component.inputForm.value.valueInput).toMatch(
        /^data:image\/png;base64,/,
      );
    });

    it('refuses a file over the size cap', async () => {
      const file = new File(['abc'], 'long.mp3', { type: 'audio/mpeg' });
      Object.defineProperty(file, 'size', { value: 21 * 1024 * 1024 });
      await pick(file);

      expect(component.inputForm.value.valueInput).toBe('');
      expect(component.type()).toBe(CardType.IMAGE);
      expect(component.mediaError()).toContain('20 MB');
    });

    it('picks the type from a link and normalizes it', () => {
      jest.useFakeTimers();
      component.inputForm.patchValue({ keyInput: 'Song' });
      setLink('example.com/song.mp3');
      expect(component.type()).toBe(CardType.AUDIO);
      component.submit();
      expect(create).toHaveBeenCalledWith({
        cardType: CardType.AUDIO,
        key: 'Song',
        value: { src: 'https://example.com/song.mp3' },
      });

      setLink('https://example.com/cat.png');
      expect(component.type()).toBe(CardType.IMAGE);
      expect(component.inputForm.value.valueInput).toBe(
        'https://example.com/cat.png',
      );
    });

    it('refuses a link that does not load as an image', () => {
      jest.useFakeTimers();
      imageLoad.mockReturnValue(of(false));
      component.inputForm.patchValue({ keyInput: 'Cat' });
      setLink('https://example.com/article');
      fixture.detectChanges();
      component.submit();

      expect(create).not.toHaveBeenCalled();
      expect(component.inputForm.value.valueInput).toBe('');
      expect(fixture.nativeElement.textContent).toContain(
        "That link isn't an image.",
      );
    });

    it('keeps the error steady while the link is being typed', () => {
      jest.useFakeTimers();
      imageLoad.mockClear().mockReturnValue(of(false));
      setLink('https://example.com/article');
      component.mediaLink.setValue('https://example.com/article2');
      jest.advanceTimersByTime(100);

      expect(component.mediaError()).toBe("That link isn't an image.");
      expect(imageLoad).toHaveBeenCalledTimes(1);
    });

    it('refuses a Spotify link with a hint', () => {
      jest.useFakeTimers();
      component.inputForm.patchValue({ keyInput: 'Song' });
      setLink('https://open.spotify.com/track/1');
      fixture.detectChanges();

      expect(component.inputForm.value.valueInput).toBe('');
      expect(component.inputForm.invalid).toBe(true);
      expect(fixture.nativeElement.textContent).toContain(
        'Links from Spotify are coming soon',
      );
    });

    it('clears the value on Remove and returns to IMAGE', () => {
      jest.useFakeTimers();
      setLink('example.com/song.mp3');
      fixture.detectChanges();
      const remove = fixture.debugElement
        .queryAll(By.css('.link-button'))
        .find((b) => b.nativeElement.textContent.includes('Remove'));
      remove?.nativeElement.click();

      expect(component.type()).toBe(CardType.IMAGE);
      expect(component.inputForm.value.valueInput).toBe('');
      expect(component.mediaLink.value).toBe('');
    });
  });

  it('does not create a card from an invalid form', () => {
    component.submit();
    expect(create).not.toHaveBeenCalled();
  });
});

describe('CardComposerComponent AI suggestions', () => {
  let component: CardComposerComponent;
  let suggest: jest.Mock;
  let response: Subject<string>;
  let unsubscribed: number;

  const type = (field: 'keyInput' | 'valueInput', text: string) =>
    component.inputForm.controls[field].setValue(text);
  const key = (k: string) =>
    new KeyboardEvent('keydown', { key: k, cancelable: true });

  beforeEach(async () => {
    jest.useFakeTimers();
    unsubscribed = 0;
    suggest = jest.fn(() => {
      response = new Subject<string>();
      return response.pipe(finalize(() => unsubscribed++));
    });
    await TestBed.configureTestingModule({
      imports: [CardComposerComponent],
      providers: [
        { provide: CardCreator, useValue: { create: jest.fn() } },
        { provide: CardSuggestService, useValue: { suggest } },
        provideNoopAnimations(),
      ],
    }).compileComponents();

    TestBed.inject(SettingsPreferences).aiSuggestEnabled.set(true);
    TestBed.inject(InputsManagmentService).changeInput(CardType.KEY_VALUE);
    const fixture = TestBed.createComponent(CardComposerComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
    component.focusValue(true);
  });

  afterEach(() => jest.useRealTimers());

  it('asks for a continuation of the value after a pause', () => {
    type('keyInput', 'Dog');
    type('valueInput', 'My favorite p');
    jest.advanceTimersByTime(500);

    expect(suggest).toHaveBeenCalledTimes(1);
    expect(suggest).toHaveBeenCalledWith(
      CardType.KEY_VALUE,
      'Dog',
      'My favorite p',
    );
    response.next('et is a dog');
    expect(component.ghostText()).toBe('et is a dog');
  });

  it('accepts the ghost on Tab, and lets Tab through without one', () => {
    const noGhost = key('Tab');
    component.acceptGhost(noGhost);
    expect(noGhost.defaultPrevented).toBe(false);

    type('valueInput', 'My favorite p');
    jest.advanceTimersByTime(500);
    response.next('et is a dog');
    const tab = key('Tab');
    component.acceptGhost(tab);

    expect(tab.defaultPrevented).toBe(true);
    expect(component.inputForm.value.valueInput).toBe(
      'My favorite pet is a dog',
    );
    expect(component.ghostText()).toBe('');
    jest.advanceTimersByTime(500);
    expect(suggest).toHaveBeenCalledTimes(1);
  });

  it('shortens the ghost while the user types it, without a new request', () => {
    type('valueInput', 'My favorite p');
    jest.advanceTimersByTime(500);
    response.next('et is a dog');

    type('valueInput', 'My favorite pet');
    jest.advanceTimersByTime(500);

    expect(component.ghostText()).toBe(' is a dog');
    expect(suggest).toHaveBeenCalledTimes(1);
  });

  it('cancels the request in flight when the user keeps typing', () => {
    type('valueInput', 'My favorite p');
    jest.advanceTimersByTime(500);
    type('valueInput', 'My favorite cat');
    jest.advanceTimersByTime(500);

    expect(unsubscribed).toBe(1);
    expect(suggest).toHaveBeenCalledTimes(2);
  });

  it('accepts the ghost on Enter, and submits on Enter without one', () => {
    type('keyInput', 'Dog');
    type('valueInput', 'My favorite p');
    jest.advanceTimersByTime(500);
    response.next('et is a dog');
    const submit = jest.spyOn(component, 'submit');

    component.acceptOrSubmit(key('Enter'));
    expect(component.inputForm.value.valueInput).toBe(
      'My favorite pet is a dog',
    );
    expect(submit).not.toHaveBeenCalled();

    component.acceptOrSubmit(key('Enter'));
    expect(submit).toHaveBeenCalledTimes(1);
  });

  it('never completes while the title has focus, or for other card types', () => {
    component.focusValue(false);
    type('keyInput', 'Do');
    jest.advanceTimersByTime(500);

    component.focusValue(true);
    component.selectType(CardType.LINK);
    type('valueInput', 'angular');
    jest.advanceTimersByTime(500);

    expect(suggest).not.toHaveBeenCalled();
  });

  it('sends nothing when the setting is off, or the value is not one short paragraph', () => {
    TestBed.inject(SettingsPreferences).aiSuggestEnabled.set(false);
    type('valueInput', 'My favorite p');
    jest.advanceTimersByTime(500);

    TestBed.inject(SettingsPreferences).aiSuggestEnabled.set(true);
    type('valueInput', 'line one\nline two');
    jest.advanceTimersByTime(500);
    type('valueInput', 'x'.repeat(1001));
    jest.advanceTimersByTime(500);

    expect(suggest).not.toHaveBeenCalled();
  });
});
