import { Injector } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { deserialize, serialize } from 'node:v8';
import { CardResponse, CardType, ChangesResponse, CollectionKind, CollectionMetadataResponse, CollectionResponse, CreateCollectionRequest, TombstoneKind } from '@save-app/contracts';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { BehaviorSubject, of, Subject, throwError } from 'rxjs';
import { applyCollectionCards, applyDelta, lockedCardIds, lockedRows, readWatermark } from './apply-changes';
import { REMOTE_COLLECTIONS_API } from './collections-api';
import { DATA_ACCESS_CONFIG } from './config';
import { COLLECTIONS_DEXIE, CollectionsDexie, DexieCollectionsDB, SYNC_TRIGGERS } from './dexie-collections-db';
import { SYNC_ACTIVE } from './sync-active';

// jsdom has no structuredClone, which fake-indexeddb needs.
globalThis.structuredClone ??= <T>(value: T): T => deserialize(serialize(value));

const card = (id: string, rank: string, version: number, key = id, collectionId = 'c1'): CardResponse =>
  ({ id, collectionId, key, value: null, cardType: CardType.SUBJECT, isFavorite: false, isArchived: false, rank, version });
const SETTLE_STEP_MS = 20;
const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
/** A stored card row: the server's card, in `collectionId`. */
const row = (collectionId: string, c: CardResponse): CardResponse => ({ ...c, collectionId });
const meta = (id: string, version: number, title = id, ordinal = 0): CollectionMetadataResponse =>
  ({ id, title, description: '', emoji: '', kind: CollectionKind.NORMAL, version, ordinal });
const collectionRow = (id: string, position: number, version: number, cardsLoaded: boolean) =>
  ({ ...meta(id, version, id, position), position, cardsLoaded });
// Fixtures leave out the wire fields the code under test doesn't read.
const page = (changes: Partial<Record<keyof ChangesResponse, unknown>>): ChangesResponse =>
  ({ version: 0, hasMore: false, reset: false, collections: [], cards: [], deleted: [], ...changes }) as ChangesResponse;
const noLocks = { cards: new Set<string>(), collections: new Set<string>() };
/** A card in a changes page, in the collection it is in now. */
const changed = row;

describe('applyCollectionCards', () => {
  let db: CollectionsDexie;

  beforeEach(async () => {
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    await db.collections.put(collectionRow('c1', 0, 1, true));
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
    expect((await db.cards.get('a'))?.key).toBe('local edit');
  });

  it('does not overwrite a newer or equal version with an older one', async () => {
    await db.cards.bulkPut([row('c1', card('a', 'a0', 7, 'newer')), row('c1', card('b', 'a1', 3, 'same'))]);
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 4, 'older'), card('b', 'a1', 3, 'server'), card('c', 'a2', 2)], new Set());
    expect((await db.cards.get('a'))?.key).toBe('newer');
    expect((await db.cards.get('b'))?.key).toBe('same');
    expect((await db.cards.get('c'))?.version).toBe(2);
  });

  it('overwrites an older local version', async () => {
    await db.cards.put(row('c1', card('a', 'a0', 1, 'old')));
    await applyCollectionCards(db, 'c1', [card('a', 'a3', 2, 'new')], new Set());
    expect(await db.cards.get('a')).toMatchObject({ rank: 'a3', version: 2, key: 'new' });
  });

  it('stores nothing for a collection deleted during the load', async () => {
    await db.collections.delete('c1');
    await applyCollectionCards(db, 'c1', [card('a', 'a0', 1)], new Set());
    expect(await db.cards.count()).toBe(0);
  });
});

describe('lockedCardIds / lockedRows', () => {
  const collection: CreateCollectionRequest = { id: 'c', title: '', description: '', emoji: '' };
  const outbox = [
    { kind: 'createCard' as const, collectionId: 'c', card: card('a', 'a0', 0) },
    { kind: 'moveCard' as const, collectionId: 'c', fromCollectionId: 'd', cardId: 'b' },
    { kind: 'insertCollection' as const, collectionId: 'c', collection },
    { kind: 'deleteCollection' as const, collectionId: 'e' },
  ];

  it('collects every card id the outbox references', () => {
    expect(lockedCardIds(outbox)).toEqual(new Set(['a', 'b']));
  });

  it('locks collection rows only for collection changes', () => {
    expect(lockedRows(outbox)).toEqual({ cards: new Set(['a', 'b']), collections: new Set(['c', 'e']) });
  });
});

describe('applyDelta', () => {
  let db: CollectionsDexie;

  beforeEach(async () => {
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    await db.collections.bulkPut([collectionRow('loaded', 0, 1, true), collectionRow('unloaded', 1, 2, false)]);
  });

  afterEach(() => db.close());

  it('stores a card into a loaded collection and writes the watermark', async () => {
    await applyDelta(db, page({ version: 10, cards: [changed('loaded', card('a', 'a0', 10))] }), noLocks);
    expect(await db.cards.get('a')).toMatchObject({ collectionId: 'loaded', rank: 'a0', version: 10 });
    expect(await db.cards.get('a')).toEqual(changed('loaded', card('a', 'a0', 10))); // stored flat, as sent
    expect(await readWatermark(db)).toBe(10);
  });

  it('stores a card into an unloaded collection; loading it later keeps the newer copy', async () => {
    await applyDelta(db, page({ version: 10, cards: [changed('unloaded', card('a', 'a0', 10, 'newer'))] }), noLocks);
    expect((await db.cards.get('a'))?.collectionId).toBe('unloaded');
    expect((await db.collections.get('unloaded'))?.cardsLoaded).toBe(false);

    await applyCollectionCards(db, 'unloaded', [card('a', 'a0', 4, 'older'), card('b', 'a1', 3)], new Set());
    expect((await db.cards.get('a'))?.key).toBe('newer');
    expect((await db.cards.get('b'))?.collectionId).toBe('unloaded');
  });

  it('stores a moved card under its new collection', async () => {
    await db.cards.put(row('loaded', card('a', 'a0', 3)));
    await applyDelta(db, page({ version: 11, cards: [changed('unloaded', card('a', 'b5', 11))] }), noLocks);
    expect(await db.cards.get('a')).toMatchObject({ collectionId: 'unloaded', rank: 'b5', version: 11 });
  });

  it('skips a locked row and still advances the watermark', async () => {
    await db.cards.put(row('loaded', card('a', 'a0', 3, 'local edit')));
    await db.collections.put(collectionRow('mine', 2, 0, true)); // created locally, still queued
    await applyDelta(db, page({
      version: 12,
      collections: [meta('mine', 9, 'server')],
      cards: [changed('loaded', card('a', 'a0', 12, 'server'))],
      deleted: [{ kind: TombstoneKind.CARD, id: 'a', collectionId: 'loaded', version: 13 }],
    }), { cards: new Set(['a']), collections: new Set(['mine']) });
    expect((await db.cards.get('a'))?.key).toBe('local edit');
    expect(await db.collections.get('mine')).toMatchObject({ title: 'mine', version: 0 });
    expect(await readWatermark(db)).toBe(12);
  });

  it('upserts collection metadata: known ones keep cardsLoaded, new ones are unloaded', async () => {
    await applyDelta(db, page({ version: 20, collections: [meta('new', 19, 'new', 2), meta('loaded', 20, 'Renamed', 0)] }), noLocks);
    expect(await db.collections.get('loaded')).toMatchObject({ title: 'Renamed', version: 20, position: 0, cardsLoaded: true });
    expect(await db.collections.get('new')).toMatchObject({ position: 2, cardsLoaded: false });
  });

  it('sets position from the server ordinal, so every device has the same order', async () => {
    await applyDelta(db, page({ version: 21, collections: [{ ...meta('new', 21), ordinal: 7 }, { ...meta('loaded', 21, 'Renamed'), ordinal: 3 }] }), noLocks);
    expect(await db.collections.get('new')).toMatchObject({ position: 7, cardsLoaded: false });
    expect(await db.collections.get('loaded')).toMatchObject({ title: 'Renamed', position: 3, cardsLoaded: true });
  });

  it('removes a deleted card', async () => {
    await db.cards.put(row('loaded', card('a', 'a0', 3)));
    await applyDelta(db, page({ version: 14, deleted: [{ kind: TombstoneKind.CARD, id: 'a', collectionId: 'loaded', version: 14 }] }), noLocks);
    expect(await db.cards.get('a')).toBeUndefined();
  });

  it('drops the cards of a deleted collection', async () => {
    await db.cards.bulkPut([row('loaded', card('a', 'a0', 3)), row('loaded', card('b', 'a1', 4)), row('unloaded', card('c', 'a0', 5))]);
    await applyDelta(db, page({ version: 15, deleted: [{ kind: TombstoneKind.COLLECTION, id: 'loaded', version: 15 }] }), noLocks);
    expect(await db.collections.get('loaded')).toBeUndefined();
    expect(await db.cards.toCollection().primaryKeys()).toEqual(['c']);
  });

  it('skips a card whose collection is not stored locally', async () => {
    await applyDelta(db, page({ version: 16, cards: [changed('gone', card('a', 'a0', 16))] }), noLocks);
    expect(await db.cards.count()).toBe(0);
  });

  it('never overwrites a newer or equal version with an older one', async () => {
    await db.cards.bulkPut([row('loaded', card('a', 'a0', 30, 'newer')), row('loaded', card('b', 'a1', 25, 'same')), row('loaded', card('c', 'a2', 40))]);
    await applyDelta(db, page({
      version: 26,
      collections: [meta('loaded', 1, 'older')],
      cards: [changed('loaded', card('a', 'a0', 21, 'older')), changed('loaded', card('b', 'a1', 25, 'server'))],
      deleted: [{ kind: TombstoneKind.CARD, id: 'c', collectionId: 'loaded', version: 22 }, { kind: TombstoneKind.COLLECTION, id: 'unloaded', version: 2 }],
    }), noLocks);
    expect((await db.cards.get('a'))?.key).toBe('newer');
    expect((await db.cards.get('b'))?.key).toBe('same');
    expect(await db.cards.get('c')).toBeDefined();
    expect((await db.collections.get('loaded'))?.title).toBe('loaded');
    expect(await db.collections.get('unloaded')).toBeDefined();
  });

  it('reset: wipes everything but locked rows, keeps the outbox, writes every collection unloaded in ordinal order', async () => {
    await db.collections.put(collectionRow('mine', 2, 0, true));
    await db.cards.bulkPut([row('loaded', card('a', 'a0', 3)), row('mine', card('queued', 'a0', 0))]);
    await db.outbox.add({ kind: 'insertCollection', collectionId: 'mine' });
    await db.outbox.add({ kind: 'createCard', collectionId: 'mine', card: card('queued', 'a0', 0) });
    const locked = lockedRows(await db.outbox.toArray());

    await applyDelta(db, page({ version: 50, reset: true, collections: [meta('s2', 40, 's2', 0), meta('loaded', 30, 'loaded', 1), meta('s1', 20, 's1', 2)] }), locked);

    expect(await db.outbox.count()).toBe(2);
    expect((await db.collections.orderBy('position').toArray()).map((c) => [c.id, c.cardsLoaded])).toEqual([
      ['s2', false], ['loaded', false], ['s1', false], ['mine', true],
    ]);
    expect(await db.cards.toCollection().primaryKeys()).toEqual(['queued']);
    expect(await readWatermark(db)).toBe(50);
  });

  it('reset: positions come from the server ordinals, locked rows go after them', async () => {
    await db.collections.put(collectionRow('mine', 0, 0, true));
    await db.outbox.add({ kind: 'insertCollection', collectionId: 'mine' });
    const locked = lockedRows(await db.outbox.toArray());

    await applyDelta(db, page({ version: 50, reset: true, collections: [{ ...meta('a', 40), ordinal: 5 }, { ...meta('b', 30), ordinal: 9 }] }), locked);

    expect((await db.collections.orderBy('position').toArray()).map((c) => [c.id, c.position])).toEqual([
      ['a', 5], ['b', 9], ['mine', 10],
    ]);
  });

  it('reset returns the collections that were loaded before, not the unloaded ones', async () => {
    const reload = await applyDelta(db, page({ version: 50, reset: true, collections: [meta('unloaded', 2), meta('loaded', 1)] }), noLocks);
    expect(reload).toEqual(['loaded']);
    expect(await applyDelta(db, page({ version: 51 }), noLocks)).toEqual([]);
  });
});

describe('DexieCollectionsDB sync', () => {
  let db: CollectionsDexie;
  let store: DexieCollectionsDB;
  let remote: { collection: jest.Mock; changes: jest.Mock };
  let active: BehaviorSubject<boolean>;
  let triggers: Subject<void>;
  const loaded = async () => (await db.collections.get('c1'))?.cardsLoaded;
  /**
   * Waits until the background sync pass (and, unless `loads` is false, the card loads it starts) has finished.
   * A fixed delay was flaky: on a busy machine the pass outlasted it.
   */
  const settle = async ({ loads = true } = {}) => {
    const s = store as unknown as { syncInProgress: boolean; syncRequested: boolean; loading: Set<string> };
    const busy = () => s.syncInProgress || s.syncRequested || (loads && s.loading.size > 0);
    const deadline = Date.now() + 2000;
    do await sleep(SETTLE_STEP_MS); while (busy() && Date.now() < deadline);
  };

  beforeEach(async () => {
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    await db.collections.put(collectionRow('c1', 0, 1, false));
    await db.meta.put({ key: 'watermark', value: 1 });
    remote = { collection: jest.fn(), changes: jest.fn(() => of(page({ version: 1 }))) };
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
    const response = new Subject<CollectionResponse>();
    remote.collection.mockReturnValue(response);
    const first = store.loadCards('c1');
    await new Promise((resolve) => setTimeout(resolve, 10));
    expect(await loaded()).toBe(true);
    await store.loadCards('c1');
    response.next({ ...meta('c1', 1), cards: [] });
    response.complete();
    await first;
    expect(remote.collection).toHaveBeenCalledTimes(1);
  });

  it('sends a queued change once when two tabs sync the same database', async () => {
    // A minimal Web Locks API: callbacks for one name run one after another, like navigator.locks across tabs.
    let held: Promise<unknown> = Promise.resolve();
    const locks = {
      request: (_name: string, pass: () => Promise<unknown>) => {
        const run = held.then(pass);
        held = run.catch(() => undefined);
        return run;
      },
    };
    Object.defineProperty(navigator, 'locks', { value: locks, configurable: true });
    try {
      const sent = jest.fn(() => new Promise<void>((resolve) => setTimeout(resolve, 20)));
      Object.assign(remote, { deleteCardFromCollection: sent });
      await db.outbox.add({ kind: 'deleteCard', collectionId: 'c1', cardId: 'a' });
      // A second store instance on the same database stands in for another tab.
      const otherTab = Injector.create({
        providers: [{ provide: DexieCollectionsDB }],
        parent: TestBed.inject(Injector),
      }).get(DexieCollectionsDB);

      await Promise.all([store.syncNow(), otherTab.syncNow()]);
      await new Promise((resolve) => setTimeout(resolve, 100)); // both tabs' passes, one after the other

      expect(sent).toHaveBeenCalledTimes(1);
      expect(await db.outbox.count()).toBe(0);
    } finally {
      delete (navigator as { locks?: unknown }).locks;
    }
  });

  it('sets cardsLoaded back to false when the load fails, and retries it after the next sync pass', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    await store.syncNow(); // the first call starts sync and its first pass
    await settle();
    remote.collection.mockReturnValue(throwError(() => new Error('offline')));
    await store.loadCards('c1');
    expect(await loaded()).toBe(false);

    remote.collection.mockReturnValue(of({ id: 'c1', cards: [card('a', 'a0', 1)] }));
    await store.syncNow();
    await settle();
    expect(remote.collection).toHaveBeenCalledTimes(2);
    expect(await loaded()).toBe(true);
  });

  it('keeps a card that a delta stores while the collection load is in flight', async () => {
    const response = new Subject<CollectionResponse>();
    remote.collection.mockReturnValue(response);
    const load = store.loadCards('c1');
    await settle({ loads: false }); // the load stays in flight until `response` emits
    remote.changes.mockReturnValue(of(page({ version: 9, cards: [changed('c1', card('a', 'a0', 9, 'from delta'))] })));
    await store.syncNow();
    await settle({ loads: false });
    response.next({ ...meta('c1', 1), cards: [card('a', 'a0', 5, 'older load'), card('b', 'a1', 4)] });
    response.complete();
    await load;
    expect((await db.cards.get('a'))?.key).toBe('from delta');
    expect((await db.cards.get('b'))?.collectionId).toBe('c1');
  });

  it('pulls every page while hasMore, sending each returned version as the next since', async () => {
    await store.syncNow(); // the first call starts sync and its first pass
    await settle();
    remote.changes.mockClear();
    remote.changes
      .mockReturnValueOnce(of(page({ version: 3, hasMore: true, cards: [changed('c1', card('a', 'a0', 3))] })))
      .mockReturnValueOnce(of(page({ version: 5, hasMore: true, cards: [changed('c1', card('b', 'a1', 5))] })))
      .mockReturnValueOnce(of(page({ version: 6, cards: [changed('c1', card('c', 'a2', 6))] })));
    await store.syncNow();
    await settle();
    expect(remote.changes.mock.calls.map(([since]) => since)).toEqual([1, 3, 5]);
    expect((await db.cards.toCollection().primaryKeys()).sort()).toEqual(['a', 'b', 'c']);
    expect(await readWatermark(db)).toBe(6);
  });

  it('a new device starts with since=0 and loads the inbox after the reset', async () => {
    await db.meta.clear();
    remote.changes.mockReturnValue(of(page({ version: 7, reset: true, collections: [{ ...meta('inbox', 1), kind: CollectionKind.INBOX }, meta('c1', 2)] })));
    remote.collection.mockReturnValue(of({ id: 'inbox', cards: [card('s', 'a0', 1)] }));
    await store.syncNow();
    await settle();
    expect(remote.changes).toHaveBeenCalledWith(0);
    expect(remote.collection).toHaveBeenCalledWith('inbox');
    expect(remote.collection).not.toHaveBeenCalledWith('c1');
    expect((await db.cards.get('s'))?.collectionId).toBe('inbox');
    expect(await db.collections.get('c1')).toMatchObject({ cardsLoaded: false });
  });

  it('after a reset, reloads the collections that were loaded (the open one gets its cards back without reopening)', async () => {
    await db.collections.update('c1', { cardsLoaded: true });
    await db.collections.put(collectionRow('c2', 1, 1, false));
    await db.cards.put(row('c1', card('a', 'a0', 1)));
    await db.meta.clear();
    remote.changes.mockReturnValueOnce(of(page({ version: 7, reset: true, collections: [meta('c1', 1), meta('c2', 1)] })));
    remote.collection.mockReturnValue(of({ id: 'c1', cards: [card('a', 'a0', 1), card('b', 'a1', 2)] }));
    await store.syncNow();
    await settle();
    expect(remote.collection).toHaveBeenCalledWith('c1');
    expect(remote.collection).not.toHaveBeenCalledWith('c2');
    expect(await loaded()).toBe(true);
    expect((await db.cards.toCollection().primaryKeys()).sort()).toEqual(['a', 'b']);
  });

  describe('while sync is inactive', () => {
    beforeEach(() => active.next(false));

    it('requests nothing, neither a sync nor a load', async () => {
      await store.syncNow();
      await store.loadCards('c1');
      await settle();
      expect(remote.changes).not.toHaveBeenCalled();
      expect(remote.collection).not.toHaveBeenCalled();
      expect(await loaded()).toBe(false);
    });

    it('turning active runs one sync pass, then the loads requested meanwhile', async () => {
      remote.collection.mockReturnValue(of({ id: 'c1', cards: [card('a', 'a0', 1)] }));
      await store.loadCards('c1');
      active.next(true);
      await settle();
      expect(remote.changes).toHaveBeenCalledTimes(1);
      expect(remote.collection).toHaveBeenCalledWith('c1');
      expect(remote.changes.mock.invocationCallOrder[0]).toBeLessThan(remote.collection.mock.invocationCallOrder[0]);
      expect(await loaded()).toBe(true);
      expect(await db.cards.count()).toBe(1);
    });
  });

  it('going inactive stops the poll', async () => {
    await store.syncNow();
    await settle();
    const passes = remote.changes.mock.calls.length;
    triggers.next();
    await settle();
    expect(remote.changes).toHaveBeenCalledTimes(passes + 1);
    active.next(false);
    triggers.next();
    await settle();
    expect(remote.changes).toHaveBeenCalledTimes(passes + 1);
  });
});
