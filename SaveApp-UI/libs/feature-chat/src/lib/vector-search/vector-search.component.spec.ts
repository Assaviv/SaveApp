import { TextDecoder, TextEncoder } from 'util';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CardResponse, CardType } from '@save-app/contracts';
import { CollectionsFacade, DATA_ACCESS_CONFIG } from '@save-app/data-access';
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
  let getLocalCard: jest.Mock<Promise<CardResponse | undefined>, [string]>;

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

  const stream = (answer: string, sources = cards) =>
    `event: cards\ndata: ${JSON.stringify(sources)}\n\n` +
    `event: token\ndata: ${JSON.stringify(answer)}\n\nevent: done\ndata: {}\n\n`;

  const settle = async () => {
    await new Promise((r) => setTimeout(r, 0));
    fixture.detectChanges();
  };

  beforeEach(() => {
    getLocalCard = jest.fn().mockResolvedValue(undefined);
    win.CapacitorWebFetch = jest
      .fn()
      .mockResolvedValue(sseResponse(stream('See [1] and [2].')));
    Element.prototype.scrollIntoView = jest.fn();
    TestBed.configureTestingModule({
      imports: [VectorSearchComponent],
      providers: [
        { provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api/' } },
        { provide: CollectionsFacade, useValue: { getLocalCard } },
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

  describe('source thumbnails', () => {
    const png = 'data:image/png;base64,AA';
    const source = (
      id: string,
      cardType: CardType,
      value: unknown,
    ): CardResponse => ({ ...cards[0], id, cardType, value });
    const thumbs = () =>
      Array.from(el.querySelectorAll('.chat-source')).map(
        (chip) =>
          chip.querySelector<HTMLElement>('.chat-source__thumb')?.style
            .backgroundImage,
      );
    const askWith = async (...sources: CardResponse[]) => {
      win.CapacitorWebFetch = jest
        .fn()
        .mockResolvedValue(sseResponse(stream('See [1].', sources)));
      component.ask('q');
      await settle();
    };

    it('come from the local card for an uploaded IMAGE and an AUDIO cover', async () => {
      const image = source('img', CardType.IMAGE, null);
      const audio = source('song', CardType.AUDIO, { artist: 'Nina' });
      const stored: Record<string, CardResponse> = {
        img: { ...image, key: 'Old', collectionId: 'old', value: png },
        song: {
          ...audio,
          value: { src: 'data:audio/mpeg;base64,SECRET', cover: png },
        },
      };
      getLocalCard.mockImplementation(async (id) => stored[id]);
      const opened: CardResponse[] = [];
      component.openCard.subscribe((card) => opened.push(card));

      await askWith(image, audio);

      expect(thumbs()).toEqual([
        expect.stringContaining(png),
        expect.stringContaining(png),
      ]);
      expect(el.textContent).toContain('Nina');
      expect(el.innerHTML).not.toContain('SECRET');
      el.querySelector<HTMLButtonElement>('.chat-source')?.click();
      expect(opened[0]).toMatchObject({
        id: 'img',
        key: image.key,
        collectionId: image.collectionId,
      });
    });

    it('stay empty for a card that is not on this device', async () => {
      await askWith(source('img', CardType.IMAGE, null));

      expect(getLocalCard).toHaveBeenCalledWith('img');
      expect(thumbs()).toEqual([undefined]);
      expect(el.querySelector('.chat-source__glyph')?.textContent).toBe('🖼️');
    });

    it('are not looked up for a linked image or a text card', async () => {
      const url = 'https://x.test/a.png';
      await askWith(source('link', CardType.IMAGE, url), cards[1]);

      expect(getLocalCard).not.toHaveBeenCalled();
      expect(thumbs()).toEqual([expect.stringContaining(url), undefined]);
    });

    it("don't affect the answer when the lookup fails", async () => {
      const warn = jest.spyOn(console, 'warn').mockImplementation();
      getLocalCard.mockRejectedValue(new Error('IndexedDB is closed'));
      await askWith(source('img', CardType.IMAGE, null));

      expect(component.messages[1].text).toBe('See [1].');
      expect(component.loading).toBe(false);
      expect(thumbs()).toEqual([undefined]);
      warn.mockRestore();
    });

    it("don't delay the answer, and land in their own message after New chat", async () => {
      const image = source('img', CardType.IMAGE, null);
      let resolve!: (card: CardResponse) => void;
      getLocalCard.mockReturnValue(new Promise((r) => (resolve = r)));
      await askWith(image);

      const answer = component.messages[1];
      expect(answer.text).toBe('See [1].');
      expect(component.loading).toBe(false);
      expect(thumbs()).toEqual([undefined]);

      component.newChat();
      await askWith(cards[0]);
      resolve({ ...image, value: png });
      await settle();

      expect(answer.cards?.[0].value).toBe(png);
      expect(component.messages[1].cards).toEqual([cards[0]]);
    });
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
