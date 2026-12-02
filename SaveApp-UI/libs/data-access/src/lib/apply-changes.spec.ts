import { TestBed } from '@angular/core/testing';
import { deserialize, serialize } from 'node:v8';
import { Card, CardType, DBCollection } from '@save-app/models';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { BehaviorSubject, of, Subject, throwError } from 'rxjs';
import { applyCollectionCards, lockedCardIds } from './apply-changes';
import { REMOTE_COLLECTIONS_API } from './collections-api';
import { DATA_ACCESS_CONFIG } from './config';
import { COLLECTIONS_DEXIE, CollectionsDexie, DexieCollectionsDB, SYNC_TRIGGERS } from './dexie-collections-db';
import { SYNC_ACTIVE } from './sync-active';

// jsdom has no structuredClone, which fake-indexeddb needs.
globalThis.structuredClone ??= <T>(value: T): T => deserialize(serialize(value));

const card = (id: string, rank: string, version: number, key = id): Card => ({ id, key, cardType: CardType.SUBJECT, rank, version });
const settle = () => new Promise((resolve) => setTimeout(resolve, 20));
const row = (collectionId: string, c: Card) => ({ id: c.id, collectionId, rank: c.rank ?? '', version: c.version ?? 0, card: c });

describe('applyCollectionCards', () => {
  let db: CollectionsDexie;

  beforeEach(async () => {
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    await db.collections.put({ id: 'c1', title: 'C1', description: '', emoji: '', position: 0, version: 1, cardsLoaded: true });
  });

  afterEach(() => db.close());

  it('stores all cards', async () => {
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 1), card('b', 'a1', 1)], new Set());
    expect((await db.cards.toArray()).map((r) => [r.id, r.collectionId, r.rank])).toEqual([['a', 'c1', 'a0'], ['b', 'c1', 'a1']]);
  });

  it('keeps a card stored by a sync during the load', async () => {
    await db.cards.put(row('c1', card('synced', 'a5', 9)));
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 1)], new Set());
    expect((await db.cards.toCollection().primaryKeys()).sort()).toEqual(['a', 'synced']);
  });

  it('neither overwrites nor deletes a locked card', async () => {
    const local = card('a', 'a0', 1, 'local edit');
    await db.cards.put(row('c1', local));
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 5, 'server')], new Set(['a']));
    expect((await db.cards.get('a'))?.card.key).toBe('local edit');
  });

  it('does not overwrite a newer or equal version with an older one', async () => {
    await db.cards.bulkPut([row('c1', card('a', 'a0', 7, 'newer')), row('c1', card('b', 'a1', 3, 'same'))]);
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 4, 'older'), card('b', 'a1', 3, 'server'), card('c', 'a2', 2)], new Set());
    expect((await db.cards.get('a'))?.card.key).toBe('newer');
    expect((await db.cards.get('b'))?.card.key).toBe('same');
    expect((await db.cards.get('c'))?.version).toBe(2);
  });

  it('overwrites an older local version', async () => {
    await db.cards.put(row('c1', card('a', 'a0', 1, 'old')));
    await applyCollectionCards(db, 'c1', [card('a', 'a3', 2, 'new')], new Set());
    expect(await db.cards.get('a')).toMatchObject({ rank: 'a3', version: 2, card: { key: 'new' } });
  });

  it('stores nothing for a collection deleted during the load', async () => {
    await db.collections.delete('c1');
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 1)], new Set());
    expect(await db.cards.count()).toBe(0);
  });
});

describe('lockedCardIds', () => {
  it('collects every card id the outbox references', () => {
    const collection: DBCollection = { id: 'c', title: '', description: '', emoji: '', cards: [card('x', 'a0', 0)] };
    expect(lockedCardIds([
      { kind: 'createCard', collectionId: 'c', card: card('a', 'a0', 0) },
      { kind: 'moveCard', collectionId: 'c', fromCollectionId: 'd', cardId: 'b' },
      { kind: 'insertCollection', collectionId: 'c', collection },
      { kind: 'deleteCollection', collectionId: 'c' },
    ])).toEqual(new Set(['a', 'b', 'x']));
  });
});

describe('DexieCollectionsDB.loadCards', () => {
  let db: CollectionsDexie;
  let store: DexieCollectionsDB;
  let remote: { collection: jest.Mock; retrieveCollections: jest.Mock };
  let active: BehaviorSubject<boolean>;
  let triggers: Subject<void>;
  const loaded = async () => (await db.collections.get('c1'))?.cardsLoaded;

  beforeEach(async () => {
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    await db.collections.put({ id: 'c1', title: 'C1', description: '', emoji: '', position: 0, version: 1, cardsLoaded: false });
    const c1 = { id: 'c1', title: 'C1', description: '', emoji: '', version: 1 };
    remote = { collection: jest.fn(), retrieveCollections: jest.fn(() => of([c1])) };
    active = new BehaviorSubject(true);
    triggers = new Subject<void>();
    TestBed.configureTestingModule({
      providers: [
        { provide: COLLECTIONS_DEXIE, useValue: db },
        { provide: REMOTE_COLLECTIONS_API, useValue: remote },
        { provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api' } },
        { provide: SYNC_TRIGGERS, useValue: triggers },
        { provide: SYNC_ACTIVE, useValue: active },
      ],
    });
    store = TestBed.inject(DexieCollectionsDB);
  });

  afterEach(() => db.close());

  it('stores the cards once and does not request a loaded collection again', async () => {
    remote.collection.mockReturnValue(of({ id: 'c1', cards: [card('a', 'a0', 1)] }));
    await store.loadCards('c1');
    await store.loadCards('c1');
    expect(remote.collection).toHaveBeenCalledTimes(1);
    expect(await loaded()).toBe(true);
    expect(await db.cards.count()).toBe(1);
  });

  it('sets cardsLoaded before the request and ignores a second call while it runs', async () => {
    const response = new Subject<DBCollection>();
    remote.collection.mockReturnValue(response);
    const first = store.loadCards('c1');
    await new Promise((resolve) => setTimeout(resolve, 10));
    expect(await loaded()).toBe(true);
    await store.loadCards('c1');
    response.next({ id: 'c1', title: 'C1', description: '', emoji: '', cards: [] });
    response.complete();
    await first;
    expect(remote.collection).toHaveBeenCalledTimes(1);
  });

  it('sets cardsLoaded back to false when the load fails', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    remote.collection.mockReturnValue(throwError(() => new Error('offline')));
    await store.loadCards('c1');
    expect(await loaded()).toBe(false);
  });

  it('merges metadata only: kept collections keep their cards and flag, new ones start unloaded, gone ones drop', async () => {
    await db.collections.update('c1', { cardsLoaded: true });
    await db.collections.put({ id: 'gone', title: 'Gone', description: '', emoji: '', position: 1, version: 1, cardsLoaded: true });
    await db.cards.bulkPut([row('c1', card('a', 'a0', 1)), row('gone', card('g', 'a0', 1))]);
    remote.retrieveCollections.mockReturnValue(of([
      { id: 'c1', title: 'Renamed', description: '', emoji: '', version: 2 },
      { id: 'new', title: 'New', description: '', emoji: '', version: 1 },
    ]));
    await store.syncNow();
    await settle(); // the first syncNow starts the pass in the background
    expect(await db.collections.get('c1')).toMatchObject({ title: 'Renamed', cardsLoaded: true });
    expect(await db.collections.get('new')).toMatchObject({ cardsLoaded: false });
    expect(await db.collections.get('gone')).toBeUndefined();
    expect(await db.cards.toCollection().primaryKeys()).toEqual(['a']);
    expect(remote.collection).not.toHaveBeenCalled();
  });

  it('loads the inbox after a sync', async () => {
    remote.retrieveCollections.mockReturnValue(of([{ id: 'inbox', title: 'Inbox', description: '', emoji: '', kind: 'INBOX', version: 1 }]));
    remote.collection.mockReturnValue(of({ id: 'inbox', cards: [card('s', 'a0', 1)] }));
    await store.syncNow();
    await settle();
    expect(remote.collection).toHaveBeenCalledWith('inbox');
    expect((await db.cards.get('s'))?.collectionId).toBe('inbox');
  });

  describe('while sync is inactive', () => {
    beforeEach(() => active.next(false));

    it('requests nothing, neither a sync nor a load', async () => {
      await store.syncNow();
      await store.loadCards('c1');
      await settle();
      expect(remote.retrieveCollections).not.toHaveBeenCalled();
      expect(remote.collection).not.toHaveBeenCalled();
      expect(await loaded()).toBe(false);
    });

    it('turning active runs one sync pass, then the loads requested meanwhile', async () => {
      remote.collection.mockReturnValue(of({ id: 'c1', cards: [card('a', 'a0', 1)] }));
      await store.loadCards('c1');
      active.next(true);
      await settle();
      expect(remote.retrieveCollections).toHaveBeenCalledTimes(1);
      expect(remote.collection).toHaveBeenCalledWith('c1');
      expect(remote.retrieveCollections.mock.invocationCallOrder[0]).toBeLessThan(remote.collection.mock.invocationCallOrder[0]);
      expect(await loaded()).toBe(true);
      expect(await db.cards.count()).toBe(1);
    });
  });

  it('going inactive stops the poll', async () => {
    await store.syncNow();
    await settle();
    const passes = remote.retrieveCollections.mock.calls.length;
    triggers.next();
    await settle();
    expect(remote.retrieveCollections).toHaveBeenCalledTimes(passes + 1);
    active.next(false);
    triggers.next();
    await settle();
    expect(remote.retrieveCollections).toHaveBeenCalledTimes(passes + 1);
  });
});
