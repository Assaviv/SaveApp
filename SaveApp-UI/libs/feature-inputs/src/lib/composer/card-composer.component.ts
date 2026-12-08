import { Component, DestroyRef, ElementRef, HostListener, inject, OnInit, signal, ViewChild } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, ValidatorFn, Validators } from '@angular/forms';
import { animate, style, transition, trigger } from '@angular/animations';
import { CardType } from '@save-app/models';
import { CardCreator } from '../input/card-creator';
import { InputsManagmentService } from '../input/inputs-managment.service';
import { canReadClipboard, readClipboardText } from './clipboard';
import { normalizeUrl, urlValidator } from './link-url';

interface TypeOption {
  type: CardType;
  label: string;
  /** SVG path data, 24×24, drawn with currentColor strokes. */
  icon: string;
  keyPlaceholder: string;
  valuePlaceholder: string;
}

const TYPE_OPTIONS: TypeOption[] = [
  { type: CardType.SUBJECT, label: 'Note', icon: 'M5 7h14M5 12h14M5 17h8', keyPlaceholder: 'Write a note…', valuePlaceholder: '' },
  { type: CardType.STORY, label: 'Story', icon: 'M6 4h9l3 3v13H6zM9 10h6M9 14h6M9 18h3', keyPlaceholder: 'Title', valuePlaceholder: 'Tell the story…' },
  { type: CardType.KEY_VALUE, label: 'Key · Value', icon: 'M8 15a3 3 0 1 1 2.8-4H20v3h-2v2h-3v-2h-4.2A3 3 0 0 1 8 15z', keyPlaceholder: 'Key, e.g. Favorite color', valuePlaceholder: 'Value' },
  { type: CardType.CHECKBOX, label: 'To-do', icon: 'M5 5h14v14H5zM8.5 12l2.5 2.5 4.5-5', keyPlaceholder: 'Something to do…', valuePlaceholder: '' },
  { type: CardType.LINK, label: 'Link', icon: 'M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1', keyPlaceholder: 'What is this link?', valuePlaceholder: 'https://…' },
  { type: CardType.IMAGE, label: 'Image', icon: 'M4 5h16v14H4zM4 16l5-5 4 4 3-3 4 4M15.5 9.5h.01', keyPlaceholder: 'Caption', valuePlaceholder: '' },
];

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
      transition('* => *', [style({ opacity: 0, transform: 'translateY(4px)' }), animate('140ms ease-out')]),
    ]),
  ],
})
export class CardComposerComponent implements OnInit {
  private readonly inputs = inject(InputsManagmentService);
  private readonly cardCreator = inject(CardCreator);
  private readonly destroyRef = inject(DestroyRef);

  readonly CardType = CardType;
  readonly types = TYPE_OPTIONS;
  readonly type = toSignal(this.inputs.inputType$, { requireSync: true });
  readonly reducedMotion = typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
  /** Shown only where one click reads the clipboard without a browser "Paste" popup. */
  readonly canPaste = signal(false);

  readonly inputForm = inject(FormBuilder).group({
    keyInput: ['', Validators.required],
    valueInput: ['' as unknown],
  });

  @ViewChild('keyInput') private keyInputRef?: ElementRef<HTMLTextAreaElement>;
  @ViewChild('fields') private fieldsRef?: ElementRef<HTMLElement>;

  private lastField: HTMLTextAreaElement | HTMLInputElement | null = null;

  get option(): TypeOption {
    return TYPE_OPTIONS.find((o) => o.type === this.type()) ?? TYPE_OPTIONS[0];
  }

  get hasValueText(): boolean {
    const t = this.type();
    return t === CardType.STORY || t === CardType.KEY_VALUE;
  }

  ngOnInit(): void {
    void canReadClipboard().then((ok) => this.canPaste.set(ok));
    // The value control changes shape with the type; the title is kept so a type can be picked after typing.
    this.inputs.inputType$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((type) => {
      this.animateHeight();
      const value = this.inputForm.controls.valueInput;
      value.setValidators(valueValidators(type));
      value.reset(type === CardType.CHECKBOX ? false : '', { emitEvent: false });
    });
  }

  selectType(type: CardType): void {
    this.inputs.changeInput(type);
    this.keyInputRef?.nativeElement.focus();
  }

  submit(): void {
    if (this.inputForm.invalid) return;
    const { keyInput, valueInput } = this.inputForm.getRawValue();
    this.cardCreator.create({
      cardType: this.type(),
      key: keyInput ?? '',
      value: normalizeValue(this.type(), valueInput),
    });
    this.inputForm.reset({ keyInput: '', valueInput: this.type() === CardType.CHECKBOX ? false : '' });
  }

  // --- Paste, image and keyboard focus ---

  // Paste goes to the text field edited last, at its caret.
  @HostListener('focusin', ['$event'])
  rememberField(event: FocusEvent): void {
    const el = event.target;
    if (el instanceof HTMLTextAreaElement || (el instanceof HTMLInputElement && (el.type === 'text' || el.type === 'url'))) {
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
    const el = this.lastField?.isConnected ? this.lastField : this.keyInputRef?.nativeElement;
    if (!text || !el) return;
    el.focus();
    el.setRangeText(text, el.selectionStart ?? el.value.length, el.selectionEnd ?? el.value.length, 'end');
    el.dispatchEvent(new Event('input', { bubbles: true })); // let the form control see it
  }

  pickImage(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => this.inputForm.patchValue({ valueInput: reader.result });
    reader.readAsDataURL(file);
    input.value = ''; // the same file can be picked again
  }

  clearImage(): void {
    this.inputForm.patchValue({ valueInput: '' });
  }

  /** Typing a character while nothing has focus starts a new card's title. */
  @HostListener('document:keydown', ['$event'])
  focusOnType(event: KeyboardEvent): void {
    if (event.key.length !== 1 || event.ctrlKey || event.metaKey || event.altKey) return;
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
      el.animate([{ height: `${from}px` }, { height: `${to}px` }], { duration: 160, easing: 'ease-out' })
        .finished.finally(() => (el.style.overflow = ''));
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
    default:
      return value;
  }
}
