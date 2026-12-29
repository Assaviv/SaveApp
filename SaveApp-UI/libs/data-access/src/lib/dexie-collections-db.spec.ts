import 'fake-indexeddb/auto'; // Dexie's liveQuery only runs when a global indexedDB exists
import { TestBed } from '@angular/core/testing';
import { randomUUID } from 'node:crypto';
import { deserialize, serialize } from 'node:v8';
import { CardResponse, CardType, CollectionKind, CollectionMetadataResponse } from '@save-app/contracts';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { BehaviorSubject, Subject, Subscription } from 'rxjs';
import { REMOTE_COLLECTIONS_API } from './collections-api';
import { DATA_ACCESS_CONFIG } from './config';
import { COLLECTIONS_DEXIE, CollectionsDexie, DexieCollectionsDB, SYNC_TRIGGERS } from './dexie-collections-db';
import { SYNC_ACTIVE } from './sync-active';

// jsdom has no structuredClone, which fake-indexeddb needs.
globalThis.structuredClone ??= <T>(value: T): T => deserialize(serialize(value));
// jsdom's crypto has no randomUUID, which the store uses for a card without an id.
if (!globalThis.crypto.randomUUID) Object.defineProperty(globalThis.crypto, 'randomUUID', { value: randomUUID });

const card = (id: string, rank: string, key = id, collectionId = 'A'): CardResponse =>
  ({ id, collectionId, key, value: null, cardType: CardType.SUBJECT, isFavorite: false, isArchived: false, rank, version: 1 });
/** A stored card row: the server's card, in `collectionId`. */
const row = (collectionId: string, c: CardResponse): CardResponse => ({ ...c, collectionId });
const meta = (id: string, position: number): CollectionMetadataResponse =>
  ({ id, title: id, description: '', emoji: '', kind: CollectionKind.NORMAL, version: 1, ordinal: position });
const collectionRow = (id: string, position: number) => ({ ...meta(id, position), position, cardsLoaded: true });
/** Long enough for a liveQuery to re-run after a write. */
const settle = () => new Promise((resolve) => setTimeout(resolve, 50));

describe('DexieCollectionsDB live queries', () => {
  let db: CollectionsDexie;
  let store: DexieCollectionsDB;
  let subscriptions: Subscription;

  /** Subscribes and records every emission. */
  function record<T>(source: { subscribe: (next: (value: T) => void) => Subscription }): T[] {
    const values: T[] = [];
    subscriptions.add(source.subscribe((v) => values.push(v)));
    return values;
  }

  beforeEach(async () => {
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    subscriptions = new Subscription();
    await db.collections.bulkPut([collectionRow('A', 0), collectionRow('B', 1)]);
    await db.cards.bulkPut([
      row('A', card('a2', 'a1')), row('A', card('a1', 'a1')), row('A', card('a0', 'a0')),
      row('B', card('b0', 'a0')),
    ]);
    TestBed.configureTestingModule({
      providers: [
        { provide: COLLECTIONS_DEXIE, useValue: db },
        { provide: REMOTE_COLLECTIONS_API, useValue: {} },
        { provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api' } },
        { provide: SYNC_TRIGGERS, useValue: new Subject<void>() },
        // Offline: writes only reach the local tables and the outbox.
        { provide: SYNC_ACTIVE, useValue: new BehaviorSubject(false) },
      ],
    });
    store = TestBed.inject(DexieCollectionsDB);
  });

  afterEach(() => {
    subscriptions.unsubscribe();
    db.close();
  });

  it('emits metadata only, in position order', async () => {
    const lists = record(store.collections$());
    await settle();
    expect(lists.at(-1)).toEqual([meta('A', 0), meta('B', 1)]);
  });

  it('getLocalCard reads the stored card, or undefined for an unknown id, and sends no request', async () => {
    const remote = { collection: jest.fn(), changes: jest.fn() };
    Object.assign(TestBed.inject(REMOTE_COLLECTIONS_API), remote);
    // Online, so a loadCards or a sync pass started by the read would reach the remote.
    (TestBed.inject(SYNC_ACTIVE) as BehaviorSubject<boolean>).next(true);
    await db.collections.update('A', { cardsLoaded: false });

    await expect(store.getLocalCard('a1')).resolves.toEqual(row('A', card('a1', 'a1')));
    await expect(store.getLocalCard('unknown')).resolves.toBeUndefined();
    await settle();

    expect(remote.collection).not.toHaveBeenCalled();
    expect(remote.changes).not.toHaveBeenCalled();
    expect((await db.collections.get('A'))?.cardsLoaded).toBe(false);
  });

  it("emits a collection's cards in (rank, id) order, and again after a change in it", async () => {
    const emissions = record(store.cards$('A'));
    await settle();
    expect(emissions.map((cards) => cards.map((c) => c.id))).toEqual([['a0', 'a1', 'a2']]);

    await store.updateCardFromCollection('A', { ...card('a1', 'ignored'), key: 'edited' });
    await settle();
    expect(emissions).toHaveLength(2);
    expect(emissions[1].map((c) => [c.id, c.key, c.rank])).toEqual([['a0', 'a0', 'a0'], ['a1', 'edited', 'a1'], ['a2', 'a2', 'a1']]);
  });

  it("editing a card in B emits from neither A's cards nor the collection list", async () => {
    const aCards = record(store.cards$('A'));
    const bCards = record(store.cards$('B'));
    const lists = record(store.collections$());
    await settle();
    const [aBefore, listsBefore] = [aCards.length, lists.length];

    await store.updateCardFromCollection('B', { ...card('b0', 'a0', 'b0', 'B'), key: 'edited' });
    await settle();

    expect(bCards.at(-1)?.[0].key).toBe('edited'); // the write was observed
    expect(aCards).toHaveLength(aBefore);
    expect(lists).toHaveLength(listsBefore);
  });

  it('stores a new card as a full server-shaped row: a new id, a rank at the end, "not synced yet" values', async () => {
    const createdAt = '2026-01-02T03:04:05.000Z';
    await store.createCardByCollectionId('A', { key: 'New', cardType: CardType.SUBJECT, createdAt });

    const created = (await db.cards.where('collectionId').equals('A').toArray()).find((c) => c.key === 'New')!;
    expect(created).toMatchObject({ collectionId: 'A', value: null, isFavorite: false, isArchived: false, version: 0, createdAt });
    expect(created.id).toBeTruthy();
    expect(created.rank > 'a1').toBe(true); // after the last card of A
    const [queued] = await db.outbox.toArray();
    expect(queued.card).toMatchObject({ id: created.id, rank: created.rank, createdAt }); // a replay sends the same id, order and time
  });

  it('renaming or adding a collection emits from the collection list but from no cards stream', async () => {
    const aCards = record(store.cards$('A'));
    const bCards = record(store.cards$('B'));
    const lists = record(store.collections$());
    await settle();
    const [aBefore, bBefore, listsBefore] = [aCards.length, bCards.length, lists.length];

    await db.collections.update('A', { title: 'Renamed' });
    await settle();
    await store.insert({ id: 'C', title: 'C', description: '', emoji: '' });
    await settle();

    expect(lists).toHaveLength(listsBefore + 2);
    expect(lists.at(-1)?.map((c) => [c.id, c.title])).toEqual([['A', 'Renamed'], ['B', 'B'], ['C', 'C']]);
    expect(lists.at(-1)?.[2]).toMatchObject({ kind: CollectionKind.NORMAL, version: 0, ordinal: 2 }); // not synced yet
    expect(aCards).toHaveLength(aBefore);
    expect(bCards).toHaveLength(bBefore);
  });
});
