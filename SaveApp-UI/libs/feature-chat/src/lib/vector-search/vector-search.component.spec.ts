import { TextDecoder, TextEncoder } from 'util';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CardResponse, CardType } from '@save-app/contracts';
import { DATA_ACCESS_CONFIG } from '@save-app/data-access';
import { AuthService } from '@save-app/feature-security';
import { VectorSearchComponent } from './vector-search.component';

// The real module pulls in keycloak-js (ESM), which this lib's Jest setup doesn't transform
jest.mock('@save-app/feature-security', () => {
  const { Component, Input } = jest.requireActual('@angular/core');
  class LoginRequiredComponent {
    feature = '';
  }
  Input()(LoginRequiredComponent.prototype, 'feature');
  return {
    AuthService: class {},
    LoginRequiredComponent: Component({
      selector: 'save-app-login-required',
      standalone: true,
      template: '',
    })(LoginRequiredComponent),
  };
});

// jsdom has neither
Object.assign(globalThis, { TextEncoder, TextDecoder });

type WithWebFetch = { CapacitorWebFetch?: typeof fetch };

function sseResponse(body: string): Response {
  const bytes = new TextEncoder().encode(body);
  return {
    ok: true,
    status: 200,
    body: {
      getReader: () => {
        let sent = false;
        return {
          read: async () =>
            sent
              ? { done: true, value: undefined }
              : ((sent = true), { done: false, value: bytes }),
        };
      },
    },
  } as unknown as Response;
}

describe('VectorSearchComponent', () => {
  const win = window as unknown as WithWebFetch;
  let fixture: ComponentFixture<VectorSearchComponent>;
  let component: VectorSearchComponent;
  let el: HTMLElement;

  const cards: CardResponse[] = [1, 2].map((number) => ({
    id: `card-${number}`,
    key: `Card ${number}`,
    value: `Value ${number}`,
    cardType: CardType.KEY_VALUE,
    collectionId: 'collection-1',
    isFavorite: false,
    isArchived: false,
    rank: 'a0',
    version: 1,
  }));

  const stream = (answer: string) =>
    `event: cards\ndata: ${JSON.stringify(cards)}\n\n` +
    `event: token\ndata: ${JSON.stringify(answer)}\n\nevent: done\ndata: {}\n\n`;

  const settle = async () => {
    await new Promise((r) => setTimeout(r, 0));
    fixture.detectChanges();
  };

  beforeEach(() => {
    win.CapacitorWebFetch = jest
      .fn()
      .mockResolvedValue(sseResponse(stream('See [1] and [2].')));
    Element.prototype.scrollIntoView = jest.fn();
    TestBed.configureTestingModule({
      imports: [VectorSearchComponent],
      providers: [
        { provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api/' } },
        {
          provide: AuthService,
          useValue: { getToken: async () => 'tok', hasAccess: true },
        },
      ],
    });
    fixture = TestBed.createComponent(VectorSearchComponent);
    component = fixture.componentInstance;
    el = fixture.nativeElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    delete win.CapacitorWebFetch;
    TestBed.resetTestingModule();
  });

  it('shows the greeting and suggestions, no header, New chat disabled, when empty', () => {
    expect(el.textContent).not.toContain('Ask your collections');
    expect(el.textContent).toContain('What do you want to remember?');
    expect(el.querySelectorAll('.chat-suggestion')).toHaveLength(3);
    expect(el.querySelector<HTMLButtonElement>('[aria-label="New chat"]')?.disabled).toBe(true);
    expect(
      el.querySelector<HTMLButtonElement>('[aria-label="Send message"]')
        ?.disabled,
    ).toBe(true);
  });

  it('sends a suggestion through ask() and hides the suggestions', async () => {
    el.querySelector<HTMLButtonElement>('.chat-suggestion')?.click();
    expect(win.CapacitorWebFetch).toHaveBeenCalledWith(
      '/api/RAG/search',
      expect.objectContaining({
        body: JSON.stringify('What songs did I save?'),
      }),
    );
    await settle();

    expect(component.messages[0]).toEqual({
      role: 'user',
      text: 'What songs did I save?',
    });
    expect(el.querySelectorAll('.chat-suggestion')).toHaveLength(0);
    expect(el.textContent).toContain('What do you want to remember?');
  });

  it('renders source chips and citation badges, and a chip click emits openCard', async () => {
    const opened: CardResponse[] = [];
    component.openCard.subscribe((card) => opened.push(card));
    component.ask('q');
    await settle();

    const chips = el.querySelectorAll<HTMLButtonElement>('.chat-source');
    expect(chips).toHaveLength(2);
    expect(chips[1].id).toBe('src-1-2');
    expect(chips[1].textContent).toContain('Value 2');
    expect(el.querySelectorAll('.chat-cite')).toHaveLength(2);

    chips[1].click();
    expect(opened).toEqual([cards[1]]);
  });

  it('flashes the source chip when its citation is clicked', async () => {
    component.ask('q');
    await settle();

    el.querySelector<HTMLButtonElement>('[aria-label="Source 2"]')?.click();
    const chip = el.querySelector('#src-1-2') as HTMLElement;
    expect(chip.scrollIntoView).toHaveBeenCalled();
    expect(chip.classList).toContain('chat-source--flash');
  });

  it('newChat() clears the chat, but not while loading', async () => {
    component.ask('q');
    component.newChat();
    expect(component.messages).toHaveLength(2); // still loading
    await settle();

    component.draft = 'half typed';
    el.querySelector<HTMLButtonElement>('[aria-label="New chat"]')?.click();
    fixture.detectChanges();
    expect(component.messages).toEqual([]);
    expect(component.draft).toBe('');
    expect(el.querySelectorAll('.chat-suggestion')).toHaveLength(3);
  });

  it('shows typing dots and the status while loading', () => {
    component.ask('q');
    fixture.detectChanges();

    expect(el.querySelector('.chat__dots')).not.toBeNull();
    expect(el.textContent).toContain('Searching your memories…');
    // The input stays enabled (and so keeps focus) while the bot answers.
    expect(el.querySelector<HTMLTextAreaElement>('textarea')?.disabled).toBe(false);
  });
});
