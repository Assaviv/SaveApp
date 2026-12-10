import {
  Component,
  ElementRef,
  OnDestroy,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AudioCardValue } from '@save-app/contracts';
import { readAudioFile } from '@save-app/ui';
import { CardBuilderComponent } from '../../card/card-builder-component/card-builder-component';

/** Seconds as `m:ss`. */
export function formatTime(seconds: number): string {
  const s = Number.isFinite(seconds) && seconds > 0 ? Math.floor(seconds) : 0;
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

let nextId = 0;

@Component({
  selector: 'save-app-audio-card',
  standalone: true,
  imports: [FormsModule, CardBuilderComponent],
  templateUrl: './audio-card.component.html',
  styleUrls: ['./audio-card.component.scss'],
})
export class AudioCardComponent
  extends CardBuilderComponent
  implements OnInit, OnDestroy
{
  readonly audio = viewChild<ElementRef<HTMLAudioElement>>('audio');
  readonly playing = signal(false);
  readonly current = signal(0);
  readonly duration = signal(0);
  readonly failed = signal(false);
  readonly fileInputId = `audio-file-${nextId++}`;
  readonly formatTime = formatTime;

  get value(): Partial<AudioCardValue> {
    return (this.card.value as AudioCardValue | undefined) ?? {};
  }

  get src(): string {
    return this.value.src ?? '';
  }

  get cover(): string | undefined {
    return this.value.cover;
  }

  /** `artist · album`, whichever exist. */
  get meta(): string {
    return [this.value.artist, this.value.album].filter(Boolean).join(' · ');
  }

  // A style binding (no sanitizer bypass); JSON quotes the data URL as a CSS string.
  get coverImage(): string | null {
    return this.cover ? `url(${JSON.stringify(this.cover)})` : null;
  }

  // `play` doesn't bubble, so listen in the capture phase to pause every other card's audio.
  private readonly pauseOthers = (event: Event) => {
    const own = this.audio()?.nativeElement;
    if (!own || event.target !== own) return;
    document.querySelectorAll('audio').forEach((a) => a !== own && a.pause());
  };

  override ngOnInit(): void {
    super.ngOnInit();
    document.addEventListener('play', this.pauseOthers, true);
  }

  ngOnDestroy(): void {
    document.removeEventListener('play', this.pauseOthers, true);
  }

  toggle(): void {
    const audio = this.audio()?.nativeElement;
    if (!audio) return;
    if (!audio.paused) return audio.pause();
    this.failed.set(false);
    audio.play().catch(() => this.failed.set(true)); // rejects on a bad source
  }

  seek(event: Event): void {
    const audio = this.audio()?.nativeElement;
    if (!audio) return;
    audio.currentTime = Number((event.target as HTMLInputElement).value);
    this.current.set(audio.currentTime);
  }

  syncTime(audio: HTMLAudioElement): void {
    this.current.set(audio.currentTime);
    this.duration.set(Number.isFinite(audio.duration) ? audio.duration : 0);
  }

  async handleAudioInput(event: Event) {
    const file = (event.target as HTMLInputElement).files?.[0];
    if (!file) return;
    // The whole value is replaced, so a new song never keeps the old one's tags.
    this.card.value = (await readAudioFile(file)).value;
    this.failed.set(false);
  }
}
