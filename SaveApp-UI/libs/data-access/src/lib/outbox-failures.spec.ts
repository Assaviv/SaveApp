import 'fake-indexeddb/auto'; // Dexie's liveQuery only runs when a global indexedDB exists
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { deserialize, serialize } from 'node:v8';
import { CardRequest, CardResponse, CardType, ChangesResponse, CollectionKind, CollectionMetadataResponse, CollectionResponse, DeletedResponse, TombstoneKind } from '@save-app/contracts';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { BehaviorSubject, Observable, of, Subject, TimeoutError } from 'rxjs';
import { readWatermark } from './apply-changes';
import { REMOTE_COLLECTIONS_API } from './collections-api';
import { DATA_ACCESS_CONFIG } from './config';
import { COLLECTIONS_DEXIE, CollectionsDexie, DexieCollectionsDB, QueuedChange, SYNC_TRIGGERS } from './dexie-collections-db';
import { SYNC_ACTIVE } from './sync-active';
import { isPermanentFailure } from './sync-utils';

// jsdom has no structuredClone, which fake-indexeddb needs.
globalThis.structuredClone ??= <T>(value: T): T => deserialize(serialize(value));

const http = (status: number) => new HttpErrorResponse({ status });
const settle = () => new Promise((resolve) => setTimeout(resolve, 100));

/** The server's data and versions, answering as CollectionsService does. */
class FakeServer {
  version = 0;
  readonly collections = new Map<string, CollectionMetadataResponse>();
  readonly cards = new Map<string, CardResponse>();
  readonly deleted: DeletedResponse[] = [];
  /** Every write that arrived, as `kind:id`. */
  readonly calls: string[] = [];
  /** Answers for the next writes, in order: an error to throw, or null to handle the write normally. */
  readonly answers: unknown[] = [];

  addCollection(id: string): void {
    this.collections.set(id, { id, title: id, description: '', emoji: '', kind: CollectionKind.NORMAL, version: ++this.version, ordinal: this.version });
  }

  addCard(collectionId: string, id: string): void {
    this.put({ id, collectionId, key: id, value: null, cardType: CardType.SUBJECT, isFavorite: false, isArchived: false, rank: 'a0', version: 0 });
  }

  put(card: CardResponse): void {
    this.cards.set(card.id, { ...card, version: ++this.version });
  }

  removeCard(id: string): void {
    const card = this.cards.get(id);
    if (!card) return;
    this.cards.delete(id);
    this.deleted.push({ kind: TombstoneKind.CARD, id, collectionId: card.collectionId, version: ++this.version });
  }

  removeCollection(id: string): void {
    [...this.cards.values()].filter((c) => c.collectionId === id).forEach((c) => this.removeCard(c.id));
    if (this.collections.delete(id)) this.deleted.push({ kind: TombstoneKind.COLLECTION, id, version: ++this.version } as DeletedResponse);
  }

  // --- the HTTP client's methods ---

  changes(since: number): Observable<ChangesResponse> {
    const newer = <T extends { version: number }>(rows: Iterable<T>) => [...rows].filter((r) => r.version > since);
    const reset = since === 0;
    return of({
      version: this.version, hasMore: false, reset, collections: newer(this.collections.values()),
      cards: reset ? [] : newer(this.cards.values()), deleted: reset ? [] : newer(this.deleted),
    });
  }

  collection(id: string): Observable<CollectionResponse> {
    const cards = [...this.cards.values()].filter((c) => c.collectionId === id);
    return of({ ...this.collections.get(id), cards } as CollectionResponse);
  }

  async insert(collection: { id: string }): Promise<void> {
    this.receive('insertCollection', collection.id);
    this.addCollection(collection.id);
  }

  async deleteCollectionById(id: string): Promise<void> {
    this.receive('deleteCollection', id);
    this.removeCollection(id);
  }

  async createCardByCollectionId(collectionId: string, card: CardRequest): Promise<void> {
    this.receive('createCard', card.id!);
    if (this.collections.has(collectionId) && !this.cards.has(card.id!)) this.put({ ...card, collectionId } as CardResponse);
  }

  async deleteCardFromCollection(_collectionId: string, id: string): Promise<void> {
    this.receive('deleteCard', id);
    this.removeCard(id);
  }

  async updateCardFromCollection(_collectionId: string, card: CardRequest): Promise<void> {
    this.receive('updateCard', card.id!);
    const current = this.cards.get(card.id!);
    if (!current) throw http(404);
    this.put({ ...current, key: card.key, value: card.value });
  }

  async moveCard(_from: string, to: string, id: string, rank: string): Promise<void> {
    this.receive('moveCard', id);
    const card = this.cards.get(id);
    if (!card || !this.collections.has(to)) throw http(404);
    this.put({ ...card, collectionId: to, rank });
  }

  private receive(kind: string, id: string): void {
    this.calls.push(`${kind}:${id}`);
    const answer = this.answers.shift();
    if (answer) throw answer;
  }
}

describe('isPermanentFailure', () => {
  it.each([400, 404, 409, 413, 422])('HTTP %s is permanent, except for creates', (status) => {
    expect(isPermanentFailure('updateCard', http(status))).toBe(true);
    expect(isPermanentFailure('moveCard', http(status))).toBe(true);
    expect(isPermanentFailure('createCard', http(status))).toBe(false);
    expect(isPermanentFailure('insertCollection', http(status))).toBe(false);
  });

  it.each([http(0), http(401), http(403), http(408), http(429), http(500), http(503), new TimeoutError(), undefined])(
    '%s is not', (e) => expect(isPermanentFailure('updateCard', e)).toBe(false));
});

describe('a change the server refuses', () => {
  let db: CollectionsDexie;
  let server: FakeServer;
  let store: DexieCollectionsDB;
  let active: BehaviorSubject<boolean>;

  /** Collections A (x, y) and B, all of it stored and loaded on this device. */
  beforeEach(async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    server = new FakeServer();
    server.addCollection('A');
    server.addCollection('B');
    server.addCard('A', 'x');
    server.addCard('A', 'y');
    db = new CollectionsDexie('test', { indexedDB: new IDBFactory(), IDBKeyRange });
    active = new BehaviorSubject(true);
    TestBed.configureTestingModule({
      providers: [
        { provide: COLLECTIONS_DEXIE, useValue: db },
        { provide: REMOTE_COLLECTIONS_API, useValue: server },
        { provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api' } },
        { provide: SYNC_TRIGGERS, useValue: new Subject<void>() },
        { provide: SYNC_ACTIVE, useValue: active },
      ],
    });
    store = TestBed.inject(DexieCollectionsDB);
    await sync();
    await store.loadCards('A');
    await store.loadCards('B');
    active.next(false);
    expect(await local()).toEqual(['A/x:x', 'A/y:y']);
  });

  afterEach(() => {
    active.next(false);
    db.close();
    jest.restoreAllMocks();
  });

  /** Goes online, or runs one more pass when it already is. */
  async function sync(): Promise<void> {
    if (active.value) void store.syncNow();
    else active.next(true);
    await settle();
  }

  /** Goes offline again after one pass, so nothing uploads until the next `sync()`. */
  async function syncOnce(): Promise<void> {
    await sync();
    active.next(false);
  }

  /** Every local card as `collection/id:key`. */
  const local = async () => (await db.cards.orderBy('id').toArray()).map((c) => `${c.collectionId}/${c.id}:${c.key}`);
  const onServer = () => [...server.cards.values()].map((c) => `${c.collectionId}/${c.id}:${c.key}`).sort();
  const queued = async () => (await db.outbox.toArray()).map((c) => c.kind);
  const edit = async (id: string, key: string) => {
    const card = (await db.cards.get(id))!;
    await store.updateCardFromCollection(card.collectionId, { ...card, key });
  };

  it('is dropped, and the changes after it still upload', async () => {
    await edit('x', 'edited');
    await edit('y', 'edited too');
    server.removeCard('x');

    await sync();

    expect(server.calls).toEqual(['updateCard:x', 'updateCard:y']);
    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['A/y:edited too']);
    expect(onServer()).toEqual(['A/y:edited too']);
  });

  it.each([['503', http(503)], ['401', http(401)], ['network error', http(0)], ['timeout', new TimeoutError()]])(
    'is kept, with everything after it, on a %s', async (_name, error) => {
      await edit('x', 'edited');
      await edit('y', 'edited too');
      server.answers.push(error);

      await syncOnce();
      expect(server.calls).toEqual(['updateCard:x']);
      expect(await queued()).toEqual(['updateCard', 'updateCard']);
      expect(await local()).toEqual(['A/x:edited', 'A/y:edited too']);

      await sync();
      expect(await queued()).toEqual([]);
      expect(onServer()).toEqual(['A/x:edited', 'A/y:edited too']);
    });

  it.each([400, 404])('is never dropped when it is a create (%s)', async (status) => {
    await store.createCardByCollectionId('A', { id: 'new', key: 'new', cardType: CardType.SUBJECT });
    await edit('x', 'edited');
    server.answers.push(http(status));

    await sync();

    expect(await queued()).toEqual(['createCard', 'updateCard']);
    expect(await local()).toContain('A/new:new');
  });

  it('gets the deletion a pull skipped while the card was locked', async () => {
    const before = await readWatermark(db);
    await edit('x', 'edited');
    server.removeCard('x');
    server.answers.push(http(503));
    await syncOnce(); // the upload fails, the pull works: it skips the locked card and moves on
    expect(await local()).toContain('A/x:edited');
    expect(await readWatermark(db)).toBeGreaterThan(before);

    const changes = jest.spyOn(server, 'changes');
    await sync();

    expect(changes.mock.calls[0]).toEqual([before]); // from where the edit was made, not a reset
    expect(await local()).toEqual(['A/y:y']);
    expect(await readWatermark(db)).toBe(server.version);
  });

  it('gets a move by another device that a pull skipped', async () => {
    server.addCollection('C');
    await syncOnce();
    await store.moveCard('A', 'B', 'x');
    server.put({ ...server.cards.get('x')!, collectionId: 'C' });
    server.removeCollection('B');
    server.answers.push(http(503));
    await syncOnce();

    await sync();

    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['C/x:x', 'A/y:y']);
  });

  it('puts a card moved to a deleted collection back where it was', async () => {
    await store.moveCard('A', 'B', 'x');
    server.removeCollection('B');

    await sync();

    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['A/x:x', 'A/y:y']);
    expect((await db.collections.get('A'))?.cardsLoaded).toBe(true);
  });

  it("puts the server's content back after a refused edit", async () => {
    await edit('x', 'refused');
    server.answers.push(http(400));

    await sync();

    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['A/x:x', 'A/y:y']);
  });

  it('recovers when two changes of one card are refused in different passes', async () => {
    await edit('x', 'first');
    server.removeCard('x');
    server.answers.push(http(503));
    await syncOnce(); // the watermark is now past the deletion
    await edit('x', 'second');
    server.answers.push(null, http(503)); // the first is refused with a 404, the second fails for now
    await syncOnce();
    expect(await queued()).toEqual(['updateCard']);
    expect(await local()).toContain('A/x:second');

    await sync();

    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['A/y:y']);
  });

  it('gives a later change the `since` of an older one, so a move skipped before it was made is not lost', async () => {
    server.addCollection('C');
    await syncOnce();
    await edit('x', 'first');
    server.put({ ...server.cards.get('x')!, collectionId: 'C' });
    server.answers.push(http(503));
    await syncOnce(); // the watermark is now past the move
    await edit('x', 'second');
    server.answers.push(http(400), http(503));
    await syncOnce();
    expect(await queued()).toEqual(['updateCard']);
    server.answers.push(http(400));

    await sync();

    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['C/x:x', 'A/y:y']);
  });

  it('puts a card back where it was when a later change of it is refused in a later pass', async () => {
    await store.moveCard('A', 'B', 'x');
    await store.moveCard('B', 'B', 'x', 'a5');
    server.removeCollection('B');
    server.answers.push(null, http(503));
    await syncOnce();
    expect(await queued()).toEqual(['moveCard']);

    await sync();

    expect(await queued()).toEqual([]);
    expect(await local()).toEqual(['A/x:x', 'A/y:y']);
  });

  it('leaves other queued changes and their cards alone', async () => {
    await edit('x', 'refused');
    await edit('y', 'kept');
    await store.createCardByCollectionId('B', { id: 'new', key: 'new', cardType: CardType.SUBJECT });
    server.answers.push(http(400), http(503));

    await syncOnce();

    expect(await queued()).toEqual(['updateCard', 'createCard']);
    expect(await local()).toEqual(['B/new:new', 'A/x:x', 'A/y:kept']);
  });

  it('brings back a collection whose delete was refused', async () => {
    await store.deleteCollectionById('A');
    server.answers.push(http(400));

    await sync();
    await store.loadCards('A');

    expect(await local()).toEqual(['A/x:x', 'A/y:y']);
  });

  it('starts over with a reset when the change has no `since`', async () => {
    const old: QueuedChange = { kind: 'updateCard', collectionId: 'A', card: { ...(await db.cards.get('x'))!, key: 'old' } };
    await db.outbox.add(old);
    await edit('y', 'edited');
    expect((await db.outbox.toArray()).map((c) => c.since)).toEqual([undefined, 0]);
    server.removeCard('x');
    const changes = jest.spyOn(server, 'changes');

    await sync();

    expect(changes.mock.calls[0]).toEqual([0]);
    expect(await local()).toEqual(['A/y:edited']);
  });
});
