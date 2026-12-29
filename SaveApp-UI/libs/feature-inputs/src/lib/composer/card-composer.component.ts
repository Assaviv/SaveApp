import {
  Component,
  computed,
  DestroyRef,
  ElementRef,
  HostListener,
  inject,
  OnInit,
  signal,
  ViewChild,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import {
  FormBuilder,
  FormControl,
  ReactiveFormsModule,
  ValidatorFn,
  Validators,
} from '@angular/forms';
import { animate, style, transition, trigger } from '@angular/animations';
import {
  catchError,
  debounceTime,
  defer,
  EMPTY,
  filter,
  finalize,
  map,
  merge,
  of,
  Subject,
  switchMap,
  tap,
} from 'rxjs';
import { AudioCardValue, CardRequest, CardType } from '@save-app/contracts';
import { CARD_TEXT_TOO_LONG, isCardTextTooLong } from '@save-app/data-access';
import { SettingsPreferences } from '@save-app/feature-settings';
import { readAudioFile } from '@save-app/ui';
import { CardCreator } from '../input/card-creator';
import {
  CardSuggestService,
  MAX_SUGGEST_INPUT,
  SUGGEST_CARD_TYPES,
} from '../input/card-suggest.service';
import { InputsManagmentService } from '../input/inputs-managment.service';
import { canReadClipboard, readClipboardText } from './clipboard';
import { normalizeUrl, urlValidator } from './link-url';
import {
  imageLoads,
  mediaTypeFromFile,
  mediaTypeFromUrl,
  musicServiceValidator,
} from './media-type';

interface TypeOption {
  type: CardType;
  label: string;
  /** SVG path data, 24×24, drawn with currentColor strokes. */
  icon: string;
  keyPlaceholder: string;
  valuePlaceholder: string;
}

const TYPE_OPTIONS: TypeOption[] = [
  {
    type: CardType.SUBJECT,
    label: 'Note',
    icon: 'M5 7h14M5 12h14M5 17h8',
    keyPlaceholder: 'Write a note…',
    valuePlaceholder: '',
  },
  {
    type: CardType.STORY,
    label: 'Story',
    icon: 'M6 4h9l3 3v13H6zM9 10h6M9 14h6M9 18h3',
    keyPlaceholder: 'Title',
    valuePlaceholder: 'Tell the story…',
  },
  {
    type: CardType.KEY_VALUE,
    label: 'Key · Value',
    icon: 'M8 15a3 3 0 1 1 2.8-4H20v3h-2v2h-3v-2h-4.2A3 3 0 0 1 8 15z',
    keyPlaceholder: 'Key, e.g. Favorite color',
    valuePlaceholder: 'Value',
  },
  {
    type: CardType.CHECKBOX,
    label: 'To-do',
    icon: 'M5 5h14v14H5zM8.5 12l2.5 2.5 4.5-5',
    keyPlaceholder: 'Something to do…',
    valuePlaceholder: '',
  },
  {
    type: CardType.LINK,
    label: 'Link',
    icon: 'M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1',
    keyPlaceholder: 'What is this link?',
    valuePlaceholder: 'https://…',
  },
  {
    type: CardType.IMAGE,
    label: 'Media',
    icon: 'M4 5h16v14H4zM10 9v6l5-3z',
    keyPlaceholder: 'Caption',
    valuePlaceholder: 'Or paste an image or audio link…',
  },
];

/** The Media chip picks one of these from the file or link. */
const MEDIA_TYPES: CardType[] = [CardType.IMAGE, CardType.AUDIO];

// shortcut: size cap until uploads go to MinIO
// As base64 a file grows by a third; this keeps the outbox POST under Kestrel's 30 MB body limit.
const MAX_MEDIA_BYTES = 20 * 1024 * 1024;
const LINK_CHECK_DEBOUNCE_MS = 500;

/** Not only spaces or newlines: saving trims them, which would leave an empty card. */
const hasText = Validators.pattern(/\S/);

/** AI text shown after the value typed so far; Tab or Enter appends it. */
interface Ghost {
  typed: string;
  text: string;
}

/**
 * The card creation bar used by both apps: pick a type from the chips, fill the fields, send.
 * The type lives in InputsManagmentService, so the mobile "add" button can cycle it.
 */
@Component({
  selector: 'save-app-card-composer',
  standalone: true,
  imports: [ReactiveFormsModule],
  templateUrl: './card-composer.component.html',
  styleUrls: ['./card-composer.component.scss', './card-composer-fields.scss'],
  animations: [
    // A quick fade-and-rise of the fields when the type changes.
    trigger('typeSwitch', [
      transition('* => *', [
        style({ opacity: 0, transform: 'translateY(4px)' }),
        animate('140ms ease-out'),
      ]),
    ]),
  ],
})
export class CardComposerComponent implements OnInit {
  private readonly inputs = inject(InputsManagmentService);
  private readonly cardCreator = inject(CardCreator);
  private readonly suggester = inject(CardSuggestService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly valueFocus$ = new Subject<void>();

  readonly CardType = CardType;
  readonly types = TYPE_OPTIONS;
  readonly type = toSignal(this.inputs.inputType$, { requireSync: true });
  readonly reducedMotion =
    typeof matchMedia === 'function' &&
    matchMedia('(prefers-reduced-motion: reduce)').matches;
  readonly aiEnabled = inject(SettingsPreferences).aiSuggestEnabled;
  readonly ghost = signal<Ghost | null>(null);
  readonly loading = signal(false);
  /** Shown only where one click reads the clipboard without a browser "Paste" popup. */
  readonly canPaste = signal(false);
  /** The chip shown active: the Media chip stands for IMAGE and AUDIO. */
  readonly chipType = computed(() =>
    this.type() === CardType.AUDIO ? CardType.IMAGE : this.type(),
  );
  /** A valid media link becomes the value; a picked file clears it, so only one of them is the value. */
  readonly mediaLink = new FormControl('', {
    nonNullable: true,
    validators: [urlValidator, musicServiceValidator],
  });
  /** Why the last picked file was refused, or ''. */
  readonly mediaError = signal('');
  /** Bumped by every reset, so a slow tag read can tell it was overtaken. */
  private mediaPick = 0;

  readonly textTooLong = CARD_TEXT_TOO_LONG;
  readonly inputForm = inject(FormBuilder).group(
    {
      keyInput: ['', [Validators.required, hasText]],
      valueInput: ['' as unknown],
    },
    {
      validators: ({ value }) =>
        isCardTextTooLong(this.toCard(value)) ? { textTooLong: true } : null,
    },
  );

  @ViewChild('keyInput') private keyInputRef?: ElementRef<HTMLTextAreaElement>;
  @ViewChild('fields') private fieldsRef?: ElementRef<HTMLElement>;

  private valueFocused = false;
  private lastField: HTMLTextAreaElement | HTMLInputElement | null = null;

  get option(): TypeOption {
    return (
      TYPE_OPTIONS.find((o) => o.type === this.chipType()) ?? TYPE_OPTIONS[0]
    );
  }

  get isMedia(): boolean {
    return MEDIA_TYPES.includes(this.type());
  }

  /** The value is a picked file, not a link. */
  get isMediaFile(): boolean {
    return this.mediaSrc().startsWith('data:');
  }

  /** The media value's URL: an AUDIO value is an AudioCardValue, an IMAGE value a string. */
  mediaSrc(): string {
    const value = this.inputForm.controls.valueInput.value;
    return typeof value === 'string'
      ? value
      : (value as AudioCardValue | null)?.src ?? '';
  }

  /** The cover read from an uploaded audio file's tags, or ''. */
  mediaCover(): string {
    const value = this.inputForm.controls.valueInput.value;
    return typeof value === 'object'
      ? (value as AudioCardValue | null)?.cover ?? ''
      : '';
  }

  get hasValueText(): boolean {
    return SUGGEST_CARD_TYPES.includes(this.type());
  }

  ngOnInit(): void {
    void canReadClipboard().then((ok) => this.canPaste.set(ok));
    // The value control changes shape with the type; the title is kept so a type can be picked after typing.
    this.inputs.inputType$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((type) => {
        this.animateHeight();
        const value = this.inputForm.controls.valueInput;
        value.setValidators(valueValidators(type));
        value.reset(type === CardType.CHECKBOX ? false : '', {
          emitEvent: false,
        });
        this.ghost.set(null);
        if (!MEDIA_TYPES.includes(type)) this.resetMedia();
      });
    // A link becomes the value only once it is known to be media: an image link must load as an image.
    this.mediaLink.valueChanges
      .pipe(
        tap(() => this.inputForm.patchValue({ valueInput: '' })), // a half-typed link is never saved
        debounceTime(LINK_CHECK_DEBOUNCE_MS), // the error changes only once typing stops
        switchMap((link) => {
          if (!link.trim() || this.mediaLink.invalid) {
            this.mediaError.set('');
            return EMPTY;
          }
          const type = mediaTypeFromUrl(link);
          return (type === CardType.AUDIO ? of(true) : imageLoads(link)).pipe(
            map((ok) => ({ link, type, ok })),
          );
        }),
        filter(({ link }) => link === this.mediaLink.value), // Remove resets the link without an event
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(({ link, type, ok }) => {
        this.mediaError.set(ok ? '' : "That link isn't an image.");
        if (!ok) return;
        this.setMediaType(type);
        this.inputForm.patchValue({ valueInput: link });
      });
    this.startSuggestions();
  }

  selectType(type: CardType): void {
    this.resetMedia();
    this.inputs.changeInput(type);
    this.keyInputRef?.nativeElement.focus();
  }

  submit(): void {
    if (this.inputForm.invalid) return;
    this.cardCreator.create(this.toCard(this.inputForm.getRawValue()));
    this.inputForm.reset({
      keyInput: '',
      valueInput: this.type() === CardType.CHECKBOX ? false : '',
    });
    this.resetMedia();
    this.ghost.set(null);
  }

  private toCard(form: {
    keyInput: string | null;
    valueInput: unknown;
  }): CardRequest {
    return {
      cardType: this.type(),
      key: form.keyInput ?? '',
      value: normalizeValue(this.type(), form.valueInput),
    };
  }

  // --- AI suggestions (the value of KEY_VALUE and STORY cards only) ---

  /** The suggestion to show after the value, or ''. */
  ghostText(): string {
    return this.aiEnabled() ? this.ghost()?.text ?? '' : '';
  }

  focusValue(focused: boolean): void {
    this.valueFocused = focused;
    this.valueFocus$.next();
  }

  /** Tab with a suggestion shown accepts it; otherwise Tab moves focus as usual. */
  acceptGhost(event: Event): void {
    const ghost = this.ghost();
    if (!ghost || !this.ghostText()) return;
    event.preventDefault();
    this.ghost.set(null);
    // No valueChanges: accepting must not ask for yet another continuation.
    this.inputForm.controls.valueInput.setValue(ghost.typed + ghost.text, {
      emitEvent: false,
    });
  }

  /** Enter accepts a shown suggestion first (phones have no Tab key), and submits when there is none. */
  acceptOrSubmit(event: Event): void {
    event.preventDefault();
    if (this.ghostText()) this.acceptGhost(event);
    else this.submit();
  }

  private startSuggestions(): void {
    merge(this.inputForm.valueChanges, this.valueFocus$)
      .pipe(
        // Typing the start of the shown suggestion only shortens it: no new request.
        filter(() => !this.advanceGhost()),
        tap(() => this.ghost.set(null)),
        debounceTime(500),
        map(() => this.suggestRequest()),
        // switchMap unsubscribes the stale HTTP request, which also stops the server's generation.
        switchMap((req) =>
          !req
            ? of(null)
            : defer(() => {
                this.loading.set(true);
                return this.suggester.suggest(req.cardType, req.key, req.value);
              }).pipe(
                map((text): Ghost | null =>
                  text ? { typed: req.value, text } : null,
                ),
                catchError(() => of(null)),
                finalize(() => this.loading.set(false)),
              ),
        ),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((ghost) => this.ghost.set(ghost));
  }

  /** True while the value is still a prefix of typed + suggestion; trims the shown part. */
  private advanceGhost(): boolean {
    const ghost = this.ghost();
    if (!ghost || !this.valueFocused) return false;
    const current = this.currentValue();
    const full = ghost.typed + ghost.text;
    if (
      !current.startsWith(ghost.typed) ||
      !full.startsWith(current) ||
      current === full
    )
      return false;
    this.ghost.set({ typed: current, text: full.slice(current.length) });
    return true;
  }

  private suggestRequest(): {
    cardType: CardType;
    key: string;
    value: string;
  } | null {
    const cardType = this.type();
    if (
      !this.valueFocused ||
      !this.aiEnabled() ||
      !SUGGEST_CARD_TYPES.includes(cardType)
    )
      return null;
    const key = this.inputForm.controls.keyInput.value ?? '';
    const value = this.currentValue();
    if (!key.trim() && !value.trim()) return null;
    if (value.length > MAX_SUGGEST_INPUT || /[\r\n]/.test(value)) return null;
    return { cardType, key, value };
  }

  private currentValue(): string {
    const value = this.inputForm.controls.valueInput.value;
    return typeof value === 'string' ? value : '';
  }

  // --- Paste, media and keyboard focus ---

  // Paste goes to the text field edited last, at its caret.
  @HostListener('focusin', ['$event'])
  rememberField(event: FocusEvent): void {
    const el = event.target;
    if (
      el instanceof HTMLTextAreaElement ||
      (el instanceof HTMLInputElement &&
        (el.type === 'text' || el.type === 'url'))
    ) {
      this.lastField = el;
    }
  }

  async paste(): Promise<void> {
    let text: string;
    try {
      text = await readClipboardText();
    } catch {
      return; // permission refused: the user can still long-press / Ctrl+V
    }
    const el = this.lastField?.isConnected
      ? this.lastField
      : this.keyInputRef?.nativeElement;
    if (!text || !el) return;
    el.focus();
    el.setRangeText(
      text,
      el.selectionStart ?? el.value.length,
      el.selectionEnd ?? el.value.length,
      'end',
    );
    el.dispatchEvent(new Event('input', { bubbles: true })); // let the form control see it
  }

  async pickMedia(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = ''; // the same file can be picked again
    if (!file) return;
    if (file.size > MAX_MEDIA_BYTES) {
      this.mediaError.set('That file is over 20 MB.');
      return;
    }
    this.resetMedia();
    const type = mediaTypeFromFile(file);
    this.setMediaType(type);
    const fileName = file.name.replace(/\.[^.]+$/, '');
    if (type === CardType.AUDIO) {
      const pick = this.mediaPick;
      const { value, title } = await readAudioFile(file);
      if (pick !== this.mediaPick) return; // Remove, another pick or a type change came first
      this.prefillKey(title || fileName);
      this.inputForm.patchValue({ valueInput: value });
      return;
    }
    this.prefillKey(fileName);
    const reader = new FileReader();
    reader.onload = () =>
      this.inputForm.patchValue({ valueInput: reader.result });
    reader.readAsDataURL(file);
  }

  private prefillKey(key: string): void {
    if (!this.inputForm.controls.keyInput.value?.trim())
      this.inputForm.patchValue({ keyInput: key });
  }

  clearMedia(): void {
    this.resetMedia();
    this.setMediaType(CardType.IMAGE);
    this.inputForm.patchValue({ valueInput: '' });
  }

  /** Call before setting the value: a type change resets it (see ngOnInit). */
  private setMediaType(type: CardType): void {
    if (type !== this.type()) this.inputs.changeInput(type);
  }

  private resetMedia(): void {
    this.mediaPick++;
    this.mediaLink.reset('', { emitEvent: false });
    this.mediaError.set('');
  }

  /** Typing a character while nothing has focus starts a new card's title. */
  @HostListener('document:keydown', ['$event'])
  focusOnType(event: KeyboardEvent): void {
    if (
      event.key.length !== 1 ||
      event.ctrlKey ||
      event.metaKey ||
      event.altKey
    )
      return;
    const active = document.activeElement;
    if (active && active !== document.body) return; // a field, button or link keeps its keys
    this.keyInputRef?.nativeElement.focus();
  }

  /** Story adds a line: grow or shrink the fields smoothly instead of jumping. Reads the height before the switch renders. */
  private animateHeight(): void {
    const el = this.fieldsRef?.nativeElement;
    if (!el || this.reducedMotion || typeof el.animate !== 'function') return;
    const from = el.offsetHeight;
    requestAnimationFrame(() => {
      const to = el.offsetHeight;
      if (from === to) return;
      el.style.overflow = 'hidden';
      el.animate([{ height: `${from}px` }, { height: `${to}px` }], {
        duration: 160,
        easing: 'ease-out',
      }).finished.finally(() => (el.style.overflow = ''));
    });
  }
}

function valueValidators(type: CardType): ValidatorFn[] {
  switch (type) {
    case CardType.SUBJECT:
    case CardType.CHECKBOX:
      return [];
    case CardType.LINK:
      return [Validators.required, urlValidator];
    case CardType.KEY_VALUE:
    case CardType.STORY:
      return [Validators.required, hasText];
    default:
      return [Validators.required];
  }
}

function normalizeValue(type: CardType, value: unknown): unknown {
  switch (type) {
    case CardType.SUBJECT:
      return undefined;
    case CardType.CHECKBOX:
      return !!value;
    case CardType.LINK:
      return normalizeUrl(String(value));
    case CardType.IMAGE:
      // A picked file is a data URL and passes unchanged; a link gets its scheme.
      return typeof value === 'string' && !value.startsWith('data:')
        ? normalizeUrl(value)
        : value;
    case CardType.AUDIO:
      // A picked file is already an AudioCardValue; a link becomes one.
      return typeof value === 'string'
        ? ({ src: normalizeUrl(value) } satisfies AudioCardValue)
        : value;
    default:
      return value;
  }
}
