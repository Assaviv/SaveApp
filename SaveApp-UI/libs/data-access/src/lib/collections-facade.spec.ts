import { TestBed } from '@angular/core/testing';
import { CardRequest, CardResponse, CardType, CollectionKind, CollectionMetadataResponse } from '@save-app/contracts';
import { BehaviorSubject, firstValueFrom, of } from 'rxjs';
import { CollectionsApi } from './collections-api';
import { CollectionsFacade } from './collections-facade';

describe('CollectionsFacade', () => {
  let facade: CollectionsFacade;
  let collections: BehaviorSubject<CollectionMetadataResponse[]>;
  let api: jest.Mocked<CollectionsApi>;
  const card = (id: string, rank: string): CardResponse => ({
    id, collectionId: 'one', key: id.toUpperCase(), value: null, cardType: CardType.SUBJECT,
    isFavorite: false, isArchived: false, rank, version: 1,
  });
  const collection = (id: string, title: string, kind = CollectionKind.NORMAL): CollectionMetadataResponse =>
    ({ id, title, description: '', emoji: '📚', kind, version: 1, ordinal: 0 });
  const first = card('a', 'a0');
  const second = card('b', 'a1');

  beforeEach(() => {
    collections = new BehaviorSubject<CollectionMetadataResponse[]>([collection('one', 'One')]);
    api = {
      hasUnsyncedChanges$: of(false),
      cardSynced$: jest.fn((_cardId: string) => of(true)),
      collections$: jest.fn(() => collections.asObservable()),
      cards$: jest.fn((id: string) => of(id === 'one' ? [first, second] : [])),
      getLocalCard: jest.fn(async (id: string) => [first, second].find((c) => c.id === id)),
      insert: jest.fn().mockResolvedValue(undefined),
      deleteCollectionById: jest.fn().mockResolvedValue(undefined),
      createCardByCollectionId: jest.fn().mockResolvedValue(undefined),
      deleteCardFromCollection: jest.fn().mockResolvedValue(undefined),
      updateCardFromCollection: jest.fn().mockResolvedValue(undefined),
      moveCard: jest.fn().mockResolvedValue(undefined),
      syncNow: jest.fn().mockResolvedValue(undefined),
      loadCards: jest.fn().mockResolvedValue(undefined),
    };
    TestBed.configureTestingModule({ providers: [CollectionsFacade, { provide: CollectionsApi, useValue: api }] });
    facade = TestBed.inject(CollectionsFacade);
  });

  it('lists the collections, without re-emitting when only a version changed', async () => {
    const lists: CollectionMetadataResponse[][] = [];
    const subscription = facade.collectionList$.subscribe((list) => lists.push(list));
    collections.next([{ ...collection('one', 'One'), version: 2 }]);
    collections.next([collection('one', 'Renamed')]);
    subscription.unsubscribe();
    expect(lists.map((list) => list.map((c) => c.title))).toEqual([['One'], ['Renamed']]);
  });

  it('reads a collection\'s cards from the api\'s per-collection stream', async () => {
    await expect(firstValueFrom(facade.cards$('one'))).resolves.toEqual([first, second]);
    expect(api.cards$).toHaveBeenCalledWith('one');
  });

  it('trims the text of created and updated cards, keeping newlines inside', async () => {
    await facade.createCard('one', { cardType: CardType.SUBJECT, key: '\na\nb\n' });
    await facade.updateCard('one', { ...first, key: '\na\nb\n' });
    expect(api.createCardByCollectionId).toHaveBeenCalledWith('one', expect.objectContaining({ key: 'a\nb' }));
    expect(api.updateCardFromCollection).toHaveBeenCalledWith('one', { ...first, key: 'a\nb' });
  });

  it('reads one local card from the api, without loading its collection', async () => {
    await expect(facade.getLocalCard('b')).resolves.toEqual(second);
    await expect(facade.getLocalCard('unknown')).resolves.toBeUndefined();
    expect(api.loadCards).not.toHaveBeenCalled();
  });

  it('delegates a new card stamped with the device time (the store gives it an id)', async () => {
    jest.useFakeTimers({ now: new Date('2026-01-02T03:04:05.000Z') });
    const draft: CardRequest = { key: 'New', value: 'Value', cardType: CardType.SUBJECT };

    await facade.createCard('one', draft);

    expect(api.createCardByCollectionId).toHaveBeenCalledWith('one', { ...draft, createdAt: '2026-01-02T03:04:05.000Z' });
    jest.useRealTimers();
  });

  it('keeps a createdAt the caller already set', async () => {
    const draft: CardRequest = { key: 'New', cardType: CardType.SUBJECT, createdAt: '2025-05-05T00:00:00.000Z' };

    await facade.createCard('one', draft);

    expect(api.createCardByCollectionId).toHaveBeenCalledWith('one', draft);
  });

  it('reorders by moving only the dragged card to a rank between its new neighbours', async () => {
    const third = card('c', 'a2');
    await facade.reorderCards('one', [first, second, third], 0, 1);

    expect(api.moveCard).toHaveBeenCalledTimes(1);
    expect(api.moveCard).toHaveBeenCalledWith('one', 'one', first.id, 'a1V');
  });

  it('ranks a card dragged to either end against the open side', async () => {
    const third = card('c', 'a2');
    await facade.reorderCards('one', [first, second, third], 2, 0);
    await facade.reorderCards('one', [first, second, third], 0, 2);

    expect(api.moveCard).toHaveBeenNthCalledWith(1, 'one', 'one', third.id, 'Zz');
    expect(api.moveCard).toHaveBeenNthCalledWith(2, 'one', 'one', first.id, 'a3');
  });

  it('re-ranks the list when the new neighbours tie or have no rank', async () => {
    const tied: CardResponse = { ...second, id: 'b2' };            // same rank as `second`: two devices appended at once
    await facade.reorderCards('one', [first, second, tied], 0, 1);

    // New order: second, first, tied → ranks a0, a1, a2. Only cards whose rank changes are sent.
    expect(api.moveCard).toHaveBeenCalledWith('one', 'one', second.id, 'a0');
    expect(api.moveCard).toHaveBeenCalledWith('one', 'one', first.id, 'a1');
    expect(api.moveCard).toHaveBeenCalledWith('one', 'one', tied.id, 'a2');

    jest.mocked(api.moveCard).mockClear();
    // `first` lands next to a card without a rank: re-rank. `first` keeps a0, only `unranked` is sent.
    const unranked = card('u', '');
    await facade.reorderCards('one', [unranked, first], 1, 0);
    expect(api.moveCard).toHaveBeenCalledTimes(1);
    expect(api.moveCard).toHaveBeenCalledWith('one', 'one', unranked.id, 'a1');
  });

  it('forwards card, collection and sync operations', async () => {
    const updated = { ...first, key: 'Updated' };
    await facade.updateCard('one', updated);
    await facade.deleteCard('one', first.id);
    await facade.deleteCollection('one');
    await facade.syncNow();

    expect(api.updateCardFromCollection).toHaveBeenCalledWith('one', updated);
    expect(api.deleteCardFromCollection).toHaveBeenCalledWith('one', first.id);
    expect(api.deleteCollectionById).toHaveBeenCalledWith('one');
    expect(api.syncNow).toHaveBeenCalled();
  });

  it('inserts collection drafts as metadata with an id', async () => {
    // Ensure crypto and randomUUID exist in the test environment before spying
    if (!global.crypto) {
      global.crypto = {} as any;
    }
    if (!global.crypto.randomUUID) {
      global.crypto.randomUUID = () => 'fallback-id-0-0-0';
    }

    const randomUUID = jest.spyOn(crypto, 'randomUUID').mockReturnValue('new-collection-id-0-0');

    await expect(facade.insertCollection({ title: 'New', description: 'About', emoji: '✨' }))
      .resolves.toBe('new-collection-id-0-0');

    expect(api.insert).toHaveBeenCalledWith({
      id: 'new-collection-id-0-0', title: 'New', description: 'About', emoji: '✨', createdAt: expect.any(String),
    });
    randomUUID.mockRestore();
  });
  it('pins the inbox first and exposes it', async () => {
    const inbox = collection('inbox', 'Inbox', CollectionKind.INBOX);
    collections.next([collections.value[0], inbox]);

    const list = await firstValueFrom(facade.collectionList$);
    expect(list.map((c) => c.id)).toEqual(['inbox', 'one']);
    expect(list[0].kind).toBe(CollectionKind.INBOX);
    await expect(firstValueFrom(facade.inbox$)).resolves.toEqual(inbox);
  });

  it('never deletes the inbox', async () => {
    collections.next([collection('inbox', 'Inbox', CollectionKind.INBOX)]);

    await facade.deleteCollection('inbox');

    expect(api.deleteCollectionById).not.toHaveBeenCalled();
  });

  it('moves a card between collections and ignores moves to the same collection', async () => {
    await facade.moveCard('one', 'two', first.id);
    await facade.moveCard('one', 'one', first.id);

    expect(api.moveCard).toHaveBeenCalledTimes(1);
    expect(api.moveCard).toHaveBeenCalledWith('one', 'two', first.id);
  });
});
