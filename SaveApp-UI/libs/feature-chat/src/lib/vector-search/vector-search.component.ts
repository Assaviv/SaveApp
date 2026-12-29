import { Component, ElementRef, EventEmitter, NgZone, Output, inject, ViewChild } from '@angular/core';
import { CardResponse } from '@save-app/contracts';
import { FormsModule } from '@angular/forms';
import { CollectionsFacade, DATA_ACCESS_CONFIG } from '@save-app/data-access';
import { AuthService, LoginRequiredComponent } from '@save-app/feature-security';
import { CARD_GLYPHS, lacksThumb, preview, segments, withLocalThumb } from './card-preview';

type ChatMessage = {
  role: 'user' | 'assistant';
  text: string;
  cards?: CardResponse[];
};

@Component({
  selector: 'save-app-vector-search',
  standalone: true,
  imports: [FormsModule, LoginRequiredComponent],
  templateUrl: './vector-search.component.html',
  styleUrl: './vector-search.component.scss',
})
export class VectorSearchComponent {
  private readonly zone = inject(NgZone);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly collections = inject(CollectionsFacade);
  readonly auth = inject(AuthService);
  private readonly endpoint = inject(DATA_ACCESS_CONFIG).apiBaseUrl.replace(/\/$/, '') + '/RAG/search';

  @ViewChild('messageList') private messageList?: ElementRef<HTMLElement>;
  @ViewChild('input') private input?: ElementRef<HTMLTextAreaElement>;

  /** A retrieved card the user wants to open; the host app navigates to it. */
  @Output() readonly openCard = new EventEmitter<CardResponse>();

  readonly suggestions = [
    'What songs did I save?',
    'Show my latest notes',
    "What's in my inbox?",
  ];
  readonly glyphs = CARD_GLYPHS;
  readonly preview = preview;
  readonly segments = segments;

  messages: ChatMessage[] = [];
  draft = '';
  loading = false;
  loadingStatus = 'Searching your memories…';

  sendMessage(): void {
    const text = this.draft.trim();
    if (!text || this.loading) return;

    this.messages.push({ role: 'user', text });
    const assistantMessage: ChatMessage = { role: 'assistant', text: '', cards: [] };
    this.messages.push(assistantMessage);
    this.draft = '';
    this.loading = true;
    this.loadingStatus = 'Searching your memories…';
    this.scrollToLatest();
    void this.streamSearch(text, assistantMessage);
  }

  ask(text: string): void {
    this.draft = text;
    this.sendMessage();
  }

  /** Disabled while loading: a reset mid-stream would let the stream write into a dropped message. */
  newChat(): void {
    if (this.loading) return;
    this.messages = [];
    this.draft = '';
  }

  focusInput(): void {
    this.input?.nativeElement.focus();
  }

  /** Scrolls to source chip n of a message and flashes it. */
  flashSource(messageIndex: number, n: number): void {
    const chip = this.host.nativeElement.querySelector<HTMLElement>(`#src-${messageIndex}-${n}`);
    if (!chip) return;
    chip.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    chip.classList.remove('chat-source--flash');
    void chip.offsetWidth; // restart the animation on a repeat click
    chip.classList.add('chat-source--flash');
    setTimeout(() => chip.classList.remove('chat-source--flash'), 1200);
  }

  /** A CSS url() for a thumbnail; JSON quotes it so a link with ')' can't break out. */
  thumbUrl(thumb: string): string {
    return `url(${JSON.stringify(thumb)})`;
  }

  private async streamSearch(query: string, assistantMessage: ChatMessage): Promise<void> {
    let completed = false;

    try {
      const token = await this.auth.getToken();
      const headers = new Headers({
        Accept: 'text/event-stream',
        'Content-Type': 'application/json',
      });
      if (token) headers.set('Authorization', `Bearer ${token}`);

      // With CapacitorHttp enabled, window.fetch is a native call that returns the whole
      // body at once (no streaming). Capacitor keeps the WebView's own fetch here.
      const webFetch =
        (window as { CapacitorWebFetch?: typeof fetch }).CapacitorWebFetch ?? fetch;
      const response = await webFetch(this.endpoint, {
        method: 'POST',
        headers,
        body: JSON.stringify(query),
      });

      if (!response.ok || !response.body) {
        throw new Error(`Search request failed (${response.status})`);
      }

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';

      while (!completed) {
        const { value, done } = await reader.read();
        buffer += decoder.decode(value, { stream: !done }).replace(/\r\n/g, '\n');

        let eventEnd = buffer.indexOf('\n\n');
        while (eventEnd >= 0) {
          const rawEvent = buffer.slice(0, eventEnd);
          buffer = buffer.slice(eventEnd + 2);
          completed = this.handleSseEvent(rawEvent, assistantMessage);
          eventEnd = buffer.indexOf('\n\n');
        }

        if (done) {
          // The last event may arrive without its terminating blank line
          if (!completed && buffer.trim()) completed = this.handleSseEvent(buffer, assistantMessage);
          break;
        }
      }

      if (!completed) throw new Error('The answer stream ended unexpectedly.');
    } catch {
      this.zone.run(() => {
        assistantMessage.text = assistantMessage.cards?.length
          ? `${assistantMessage.text} Sorry, I couldn't finish the answer.`.trim()
          : "Sorry I'm offline";
      });
    } finally {
      this.zone.run(() => {
        this.loading = false;
        this.scrollToLatest();
      });
    }
  }

  private handleSseEvent(rawEvent: string, message: ChatMessage): boolean {
    let eventName = 'message';
    const data: string[] = [];

    for (const line of rawEvent.split('\n')) {
      if (line.startsWith('event:')) eventName = line.slice(6).trim();
      else if (line.startsWith('data:')) data.push(line.slice(5).trimStart());
    }

    const payload = data.join('\n');
    if (eventName === 'cards') {
      const cards = JSON.parse(payload) as CardResponse[];
      this.zone.run(() => {
        message.cards = cards.slice(0, 3);
        this.loadingStatus = 'Writing answer…';
        this.scrollToLatest();
      });
      // Not awaited: the chips are already shown and the answer must not wait for the pictures.
      message.cards?.filter(lacksThumb).forEach((card) => void this.addLocalThumb(message, card.id));
    } else if (eventName === 'token') {
      const token = JSON.parse(payload) as string;
      this.zone.run(() => {
        message.text += token;
        this.scrollToLatest();
      });
    } else if (eventName === 'error') {
      throw new Error(JSON.parse(payload) as string);
    } else if (eventName === 'done') {
      return true;
    }

    return false;
  }

  /** Takes a source chip's picture from the card stored on this device. Without one the chip keeps its icon. */
  private async addLocalThumb(message: ChatMessage, cardId: string): Promise<void> {
    try {
      const local = await this.collections.getLocalCard(cardId);
      if (!local) return;
      this.zone.run(() => {
        message.cards = message.cards?.map((card) => (card.id === cardId ? withLocalThumb(card, local) : card));
      });
    } catch (e) {
      console.warn('[chat] reading a source thumbnail from the local store failed', e);
    }
  }

  private scrollToLatest(): void {
    setTimeout(() => {
      const element = this.messageList?.nativeElement;
      if (element) element.scrollTop = element.scrollHeight;
    });
  }
}
