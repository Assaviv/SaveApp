import { DOCUMENT } from '@angular/common';
import { DestroyRef, inject, Injectable, InjectionToken } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import Dexie, { DexieOptions, liveQuery, Table } from 'dexie';
import { debounce, distinctUntilChanged, EMPTY, filter, firstValueFrom, from, fromEvent, map, merge, Observable, of, shareReplay, startWith, switchMap, tap, timeout, timer } from 'rxjs';
import { CardRequest, CardResponse, CollectionKind, CollectionMetadataResponse, CreateCollectionRequest } from '@save-app/contracts';
import { applyCollectionCards, applyDelta, dropChange, lockedCardIds, lockedRows, readWatermark, sinceForNewChange } from './apply-changes';
import { CollectionsApi, REMOTE_COLLECTIONS_API } from './collections-api';
import { SYNC_CONFIG } from './config';
import { isValidRank, rankBetween } from './rank';
import { SYNC_ACTIVE } from './sync-active';
import { describeError, isPermanentFailure, SYNC_REQUEST_TIMEOUT_MS, withSyncLock } from './sync-utils';

type ChangeKind = 'insertCollection' | 'deleteCollection' | 'createCard' | 'deleteCard' | 'updateCard' | 'moveCard';

/** One operation the server hasn't accepted yet. */
export interface QueuedChange {
  sequence?: number;
  kind: ChangeKind;
  /** For moveCard this is the target collection. */
  collectionId: string;
  /** Never sent. moveCard: the collection the card left. Other card changes: only set by `dropChange`. */
  fromCollectionId?: string;
  collection?: CreateCollectionRequest;
  card?: CardRequest;
  cardId?: string;
  /** moveCard only: the card's rank in the target. A move within one collection is a reorder. */
  rank?: string;
  /** Never sent. The watermark to go back to if the server refuses this change (see `dropChange`). */
  since?: number;
}

/**
 * Rows are the server's shapes, so a row created here holds "not synced yet" values in the fields the server
 * sets: `version` 0 (server versions start at 1), `kind` NORMAL, a local `ordinal`. The server's row replaces them.
 */
const NOT_SYNCED = 0;
/** `position` sorts the list (the server's `ordinal`); `cardsLoaded`: every card of the collection is stored locally. */
type CollectionRow = CollectionMetadataResponse & { position: number; cardsLoaded: boolean };
/** The IndexedDB globals Dexie runs on. */
export type IndexedDbImpl = Required<Pick<DexieOptions, 'indexedDB' | 'IDBKeyRange'>>;

export class CollectionsDexie extends Dexie {
  collections!: Table<CollectionRow, string>;
  cards!: Table<CardResponse, string>;
  outbox!: Table<QueuedChange, number>;
  meta!: Table<{ key: string; value: unknown }, string>;

  constructor(name: string, options: IndexedDbImpl) {
    super(name, options);
    this.version(1).stores({
      collections: 'id, position',
      cards: 'id, collectionId, [collectionId+rank]',
      outbox: '++sequence',
      meta: 'key',
    });
  }
}

/** The IndexedDB implementation Dexie runs on. Swap it for e.g. fake-indexeddb in tests. */
export const INDEXED_DB = new InjectionToken<IndexedDbImpl>('INDEXED_DB', {
  providedIn: 'root',
  factory: () => ({ indexedDB: globalThis.indexedDB, IDBKeyRange: globalThis.IDBKeyRange }),
});

export const COLLECTIONS_DEXIE = new InjectionToken<CollectionsDexie>('COLLECTIONS_DEXIE', {
  providedIn: 'root',
  factory: () => new CollectionsDexie(inject(SYNC_CONFIG).dbName, inject(INDEXED_DB)),
});

/** Every emission starts a background sync while `SYNC_ACTIVE` is true. The default polls and listens for the page becoming visible. */
export const SYNC_TRIGGERS = new InjectionToken<Observable<unknown>>('SYNC_TRIGGERS', {
  providedIn: 'root',
  factory: () => {
    const { pollIntervalMs, syncOnVisible } = inject(SYNC_CONFIG);
    const document = inject(DOCUMENT);
    return merge(
      pollIntervalMs > 0 ? timer(pollIntervalMs, pollIntervalMs) : EMPTY,
      syncOnVisible
        ? fromEvent(document, 'visibilitychange').pipe(filter(() => document.visibilityState === 'visible'))
        : EMPTY,
    );
  },
});

@Injectable({ providedIn: 'root' })
export class DexieCollectionsDB implements CollectionsApi {
  private readonly db = inject(COLLECTIONS_DEXIE);
  private readonly remote = inject(REMOTE_COLLECTIONS_API);
  private readonly sync = inject(SYNC_CONFIG);
  private readonly triggers = inject(SYNC_TRIGGERS);
  private readonly active$ = inject(SYNC_ACTIVE);
  private readonly destroyRef = inject(DestroyRef);

  private started = false;
  private syncInProgress = false;
  private syncRequested = false;
  /** Latest `SYNC_ACTIVE` value: no request is sent while false. */
  private active = false;
  /** Collections whose `loadCards` request is running. */
  private readonly loading = new Set<string>();
  /** Collections opened while sync was inactive; loaded after the next successful sync pass. */
  private readonly pendingLoads = new Set<string>();

  private readonly outbox$ = from(liveQuery(() => this.db.outbox.toArray())).pipe(shareReplay({ bufferSize: 1, refCount: true }));

  // Reads only the collections table, so card writes don't re-run it.
  private readonly collectionList$ = from(liveQuery(() => this.db.collections.orderBy('position').toArray())).pipe(
    map((rows) => rows.map(({ position: _position, cardsLoaded: _cardsLoaded, ...c }): CollectionMetadataResponse => c)),
    startWith([] as CollectionMetadataResponse[]),
    shareReplay({ bufferSize: 1, refCount: true }),
  );

  readonly hasUnsyncedChanges$ = this.outbox$.pipe(
    map((changes) => changes.length > 0),
    distinctUntilChanged(),
    debounce((pending) => timer(pending ? this.sync.unsyncedDebounceMs : 0)),
    distinctUntilChanged(),
  );

  collections$(): Observable<CollectionMetadataResponse[]> {
    this.startBackgroundSync();
    return this.collectionList$;
  }

  cards$(collectionId: string): Observable<CardResponse[]> {
    this.startBackgroundSync();
    // Index order is (collectionId, rank), then the primary key (id) on ties: the same as the server.
    // Reads only this collection's range, so writes to other collections don't re-run it.
    return from(liveQuery(() => this.db.cards
      .where('[collectionId+rank]')
      .between([collectionId, Dexie.minKey], [collectionId, Dexie.maxKey])
      .toArray()));
  }

  async getLocalCard(id: string): Promise<CardResponse | undefined> {
    return this.db.cards.get(id);
  }

  cardSynced$(cardId: string): Observable<boolean> {
    // Same delay as hasUnsyncedChanges$: "unsynced" only shows if the change is still queued after it.
    return this.outbox$.pipe(
      map((changes) => !changes.some((c) => keepsCardUnsynced(c, cardId))),
      distinctUntilChanged(),
      debounce((synced) => timer(synced ? 0 : this.sync.unsyncedDebounceMs)),
      distinctUntilChanged(),
    );
  }

  insert(collection: CreateCollectionRequest): Promise<void> {
    return this.mutate({ kind: 'insertCollection', collectionId: collection.id, collection }, async () => {
      const position = await this.nextCollectionPosition();
      // Created here and empty, so every card is already local.
      await this.db.collections.put({
        ...collection, kind: CollectionKind.NORMAL, version: NOT_SYNCED, ordinal: position, position, cardsLoaded: true,
      });
    });
  }

  deleteCollectionById(id: string): Promise<void> {
    return this.mutate({ kind: 'deleteCollection', collectionId: id }, async () => {
      await this.db.collections.delete(id);
      await this.db.cards.where('collectionId').equals(id).delete();
    });
  }

  createCardByCollectionId(collectionId: string, card: CardRequest): Promise<void> {
    const change: QueuedChange = { kind: 'createCard', collectionId, card };
    return this.mutate(change, async () => {
      if (!(await this.exists(collectionId))) return false;
      // shortcut: end of an unloaded collection is a guess, the server's next version decides
      const rank = isValidRank(card.rank) ? card.rank : rankBetween(await this.lastRank(collectionId), null);
      const id = card.id || crypto.randomUUID();
      change.card = { ...card, id, rank }; // queued with the id and rank, so the server stores the same card and order
      await this.db.cards.put({
        id, collectionId, key: card.key, value: card.value ?? null, cardType: card.cardType,
        isFavorite: card.isFavorite ?? false, isArchived: card.isArchived ?? false, rank, version: NOT_SYNCED, createdAt: card.createdAt,
      });
      return true;
    });
  }

  deleteCardFromCollection(collectionId: string, cardId: string): Promise<void> {
    return this.mutate({ kind: 'deleteCard', collectionId, cardId }, async () => {
      if (!(await this.exists(collectionId))) return false;
      if ((await this.db.cards.get(cardId))?.collectionId === collectionId) await this.db.cards.delete(cardId);
      return true;
    });
  }

  updateCardFromCollection(collectionId: string, card: CardResponse): Promise<void> {
    return this.mutate({ kind: 'updateCard', collectionId, card }, async () => {
      if (!(await this.exists(collectionId))) return false;
      const row = await this.db.cards.get(card.id);
      // Content only: the collection, rank and version stay (the rank changes through moveCard).
      if (row?.collectionId === collectionId) {
        await this.db.cards.put({ ...card, collectionId: row.collectionId, rank: row.rank, version: row.version });
      }
      return true;
    });
  }

  moveCard(fromCollectionId: string, toCollectionId: string, cardId: string, rank?: string): Promise<void> {
    const change: QueuedChange = { kind: 'moveCard', collectionId: toCollectionId, fromCollectionId, cardId };
    return this.mutate(change, async () => {
      const row = await this.db.cards.get(cardId);
      if (row?.collectionId !== fromCollectionId || !(await this.exists(toCollectionId))) return false;
      if (fromCollectionId === toCollectionId && !isValidRank(rank)) return false;
      // shortcut: end of an unloaded collection is a guess, the server's next version decides
      change.rank = isValidRank(rank) ? rank : rankBetween(await this.lastRank(toCollectionId), null);
      await this.db.cards.put({ ...row, collectionId: toCollectionId, rank: change.rank });
      return true;
    });
  }

  /**
   * Downloads a collection's cards the first time it is opened. `cardsLoaded` is set before the request,
   * so a sync during it stores this collection's newer cards (the version check keeps them); a failure
   * clears it again so the next open retries. While sync is inactive it only remembers the collection.
   */
  async loadCards(collectionId: string): Promise<void> {
    this.startBackgroundSync();
    if (!this.active) {
      this.pendingLoads.add(collectionId);
      return;
    }
    if (this.loading.has(collectionId)) return;
    this.loading.add(collectionId);
    try {
      const row = await this.db.collections.get(collectionId);
      if (!row || row.cardsLoaded) return;
      await this.db.collections.update(collectionId, { cardsLoaded: true });
      try {
        const remote = await firstValueFrom(this.remote.collection(collectionId).pipe(timeout(SYNC_REQUEST_TIMEOUT_MS)));
        const { collections, cards, outbox } = this.db;
        await this.db.transaction('rw', collections, cards, outbox, async () =>
          applyCollectionCards(this.db, collectionId, remote.cards ?? [], lockedCardIds(await outbox.toArray())));
      } catch (e) {
        await this.db.collections.update(collectionId, { cardsLoaded: false });
        this.pendingLoads.add(collectionId); // retried after the next successful sync pass
        console.warn(`[sync] loading collection ${collectionId} failed; retried after the next sync or open`, describeError(e));
      }
    } finally {
      this.loading.delete(collectionId);
    }
  }

  syncNow(): Promise<void> {
    this.startBackgroundSync();
    return this.syncWithServer();
  }

  /**
   * Applies a local change and queues it in the outbox in one transaction. `apply` returning false skips
   * queueing; `apply` may fill in `change` (e.g. the rank it picked) before it is queued.
   */
  private async mutate(change: QueuedChange, apply: () => Promise<boolean | void>): Promise<void> {
    const { collections, cards, outbox, meta } = this.db;
    await this.db.transaction('rw', collections, cards, outbox, meta, async () => {
      if ((await apply()) !== false) await outbox.add({ ...change, since: await sinceForNewChange(this.db) });
    });
    void this.syncWithServer();
  }

  private async exists(collectionId: string): Promise<boolean> {
    return (await this.db.collections.get(collectionId)) !== undefined;
  }

  private async nextCollectionPosition(): Promise<number> {
    return ((await this.db.collections.orderBy('position').last())?.position ?? -1) + 1;
  }

  private async lastRank(collectionId: string): Promise<string | null> {
    const last = await this.db.cards
      .where('[collectionId+rank]')
      .between([collectionId, Dexie.minKey], [collectionId, Dexie.maxKey])
      .last();
    return last?.rank ?? null;
  }

  private startBackgroundSync(): void {
    if (this.started) return;
    this.started = true;
    // Becoming active runs a pass at once; while inactive, triggers are not even listened to.
    this.active$
      .pipe(
        tap((active) => (this.active = active)),
        switchMap((active) => (active ? merge(of('now'), this.triggers) : EMPTY)),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(() => void this.syncWithServer());
  }

  /**
   * One sync at a time, across tabs too (see withSyncLock); a request made while one runs in this tab
   * triggers exactly one more pass afterwards.
   */
  private async syncWithServer(): Promise<void> {
    if (!this.active) return; // the change waits in the outbox; becoming active runs a pass
    if (this.syncInProgress) {
      this.syncRequested = true;
      return;
    }
    this.syncInProgress = true;
    try {
      await withSyncLock(this.db.name, async () => {
        await this.uploadPendingChanges();
        await this.pullChanges();
      });
      // The inbox loads right away (share drain, drop targets); a no-op once loaded.
      const inbox = await this.db.collections.filter((c) => c.kind === CollectionKind.INBOX).first();
      if (inbox) this.pendingLoads.add(inbox.id);
      for (const id of this.pendingLoads) {
        this.pendingLoads.delete(id);
        void this.loadCards(id);
      }
    } catch (e) {
      // Keep local data available while the server is unreachable.
      console.warn('[sync] pass failed; will retry on the next trigger', describeError(e));
    } finally {
      this.syncInProgress = false;
      if (this.syncRequested) {
        this.syncRequested = false;
        void this.syncWithServer();
      }
    }
  }

  /**
   * Replays the outbox in order. A change the server refuses for good is dropped, and the pull that follows restores
   * the server's state. Any other failure stops here, keeping it and everything after it for the next try.
   */
  private async uploadPendingChanges(): Promise<void> {
    for (const change of await this.db.outbox.toArray()) {
      try {
        await firstValueFrom(from(this.send(change)).pipe(timeout(SYNC_REQUEST_TIMEOUT_MS)));
      } catch (e) {
        if (isPermanentFailure(change.kind, e)) {
          console.warn(`[sync] ${change.kind} #${change.sequence} was refused by the server; dropped`, describeError(e));
          const reload = await dropChange(this.db, change.sequence!);
          if (reload) this.pendingLoads.add(reload);
          continue;
        }
        console.warn(`[sync] ${change.kind} #${change.sequence} failed; it and later changes stay queued`, describeError(e));
        return;
      }
      await this.db.outbox.delete(change.sequence!);
    }
  }

  private send(change: QueuedChange): Promise<void> {
    const { collectionId: id } = change;
    switch (change.kind) {
      case 'insertCollection': return this.remote.insert(change.collection!);
      case 'deleteCollection': return this.remote.deleteCollectionById(id);
      case 'createCard': return this.remote.createCardByCollectionId(id, change.card!);
      case 'deleteCard': return this.remote.deleteCardFromCollection(id, change.cardId!);
      case 'updateCard': return this.remote.updateCardFromCollection(id, change.card!);
      case 'moveCard': return this.remote.moveCard(change.fromCollectionId!, id, change.cardId!, change.rank!);
    }
  }

  /** Pulls every page of changes since the watermark; `applyDelta` stores each page with its new watermark. */
  private async pullChanges(): Promise<void> {
    const { collections, cards, outbox, meta } = this.db;
    let hasMore = true;
    while (hasMore) {
      const page = await firstValueFrom(this.remote.changes(await readWatermark(this.db)).pipe(timeout(SYNC_REQUEST_TIMEOUT_MS)));
      const unloaded = await this.db.transaction('rw', collections, cards, outbox, meta, async () =>
        applyDelta(this.db, page, lockedRows(await outbox.toArray())));
      unloaded.forEach((id) => this.pendingLoads.add(id)); // a reset emptied them; reload after this pass
      hasMore = page.hasMore;
    }
  }
}

/**
 * Sync indicator only (used by `cardSynced$`): does this queued change still have to reach the server
 * before the card on screen matches it? Not a general "does this change touch the card" check.
 * `insertCollection` creates an empty collection; `deleteCollection` already removed its cards locally, so none is left to mark.
 * No `default`: a new `ChangeKind` fails to compile until it's handled here.
 */
function keepsCardUnsynced(change: QueuedChange, cardId: string): boolean {
  switch (change.kind) {
    case 'createCard':
    case 'updateCard': return change.card?.id === cardId;
    case 'deleteCard':
    case 'moveCard': return change.cardId === cardId;
    case 'insertCollection': // created empty
    case 'deleteCollection': return false;
  }
}
