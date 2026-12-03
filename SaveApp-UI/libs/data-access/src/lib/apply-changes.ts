import { Card } from '@save-app/models';
import type { ChangedCard, ChangesResponse, CollectionMetadata, DeletedRow } from './collections-db';
import type { CollectionsDexie, QueuedChange } from './dexie-collections-db';
import { withRanks } from './rank';

/** Cards a queued change still has to upload. Server data must not overwrite them. */
export function lockedCardIds(outbox: QueuedChange[]): Set<string> {
  return new Set(
    outbox.flatMap((c) => [c.card?.id, c.cardId, ...(c.collection?.cards ?? []).map((card) => card.id)]).filter((id): id is string => !!id),
  );
}

/** Rows the outbox still has to upload, by row id. Server data must not overwrite them. */
export interface LockedRows {
  cards: ReadonlySet<string>;
  /** Collections whose own row has a queued change (created or deleted locally). */
  collections: ReadonlySet<string>;
}

export function lockedRows(outbox: QueuedChange[]): LockedRows {
  return {
    cards: lockedCardIds(outbox),
    collections: new Set(
      outbox.filter((c) => c.kind === 'insertCollection' || c.kind === 'deleteCollection').map((c) => c.collectionId),
    ),
  };
}

/**
 * Stores the cards of one collection read (`GET api/Collections/{id}`). A card is skipped when it is
 * locked or its local copy has the same or a newer version (e.g. stored by a sync during the load).
 * Local cards missing from the response are kept: they come from local edits or a newer sync, and
 * deletions arrive as tombstones.
 */
export async function applyCollectionCards(
  db: CollectionsDexie, collectionId: string, cards: Card[], locked: ReadonlySet<string>,
): Promise<void> {
  await db.transaction('rw', db.collections, db.cards, async () => {
    if (!(await db.collections.get(collectionId))) return; // deleted while loading
    const ranked = withRanks(cards);
    const local = await db.cards.bulkGet(ranked.map((card) => card.id));
    await db.cards.bulkPut(
      ranked
        .filter((card, i) => !locked.has(card.id) && isNewer(card.version, local[i]))
        .map((card) => ({ id: card.id, collectionId, rank: card.rank ?? '', version: card.version ?? 0, card })),
    );
  });
}

const WATERMARK = 'watermark';

/** "Every change up to this version is stored locally." 0 (the default) makes the next pull a reset. */
export async function readWatermark(db: CollectionsDexie): Promise<number> {
  return ((await db.meta.get(WATERMARK))?.value as number | undefined) ?? 0;
}

/**
 * Applies one page of `GET api/Sync/changes` and stores its `version` as the watermark, in one transaction.
 * A row is skipped when it is locked or its local copy has the same or a newer version; the watermark
 * still advances (the queued write comes back later with a newer version). Changed cards are stored
 * whatever their collection, loaded or not: opening it later loads the rest, and the version check
 * keeps the newer copy. Returns the collections a reset unloaded that were loaded before: reload them.
 */
export async function applyDelta(db: CollectionsDexie, page: ChangesResponse, locked: LockedRows): Promise<string[]> {
  return db.transaction('rw', db.collections, db.cards, db.meta, async () => {
    let unloaded: string[] = [];
    if (page.reset) {
      unloaded = await applyReset(db, page.collections, locked);
    } else {
      await upsertCollections(db, page.collections, locked);
      await upsertCards(db, page.cards, locked);
      await applyDeletions(db, page.deleted, locked);
    }
    await db.meta.put({ key: WATERMARK, value: page.version });
    return unloaded;
  });
}

const isNewer = (version: number | undefined, local: { version: number } | undefined) => (local?.version ?? -1) < (version ?? 0);

async function upsertCollections(db: CollectionsDexie, incoming: CollectionMetadata[], locked: LockedRows): Promise<void> {
  const local = await db.collections.bulkGet(incoming.map((c) => c.id));
  let end = ((await db.collections.orderBy('position').last())?.position ?? -1) + 1;
  await db.collections.bulkPut(
    incoming
      .map((c, i) => ({ c, local: local[i] }))
      .filter(({ c, local }) => !locked.collections.has(c.id) && isNewer(c.version, local))
      // shortcut: no server ordinal in the response, upgrade if devices disagree on order
      .map(({ c, local }) => ({ ...c, version: c.version ?? 0, position: local?.position ?? end++, cardsLoaded: local?.cardsLoaded ?? false })),
  );
}

async function upsertCards(db: CollectionsDexie, incoming: ChangedCard[], locked: LockedRows): Promise<void> {
  const local = await db.cards.bulkGet(incoming.map((c) => c.id));
  // A card can't outlive its collection: skip cards whose collection isn't here (deleted locally, still queued).
  const collectionIds = new Set(await db.collections.toCollection().primaryKeys());
  await db.cards.bulkPut(
    incoming
      .filter((c, i) => !locked.cards.has(c.id) && collectionIds.has(c.collectionId) && isNewer(c.version, local[i]))
      // Stored under the collection it is in now, so a move just works.
      .map(({ collectionId, ...card }) => ({ id: card.id, collectionId, rank: card.rank ?? '', version: card.version ?? 0, card })),
  );
}

async function applyDeletions(db: CollectionsDexie, deleted: DeletedRow[], locked: LockedRows): Promise<void> {
  for (const d of deleted) {
    if (d.kind === 'card') {
      if (!locked.cards.has(d.id) && isNewer(d.version, await db.cards.get(d.id))) await db.cards.delete(d.id);
    } else if (!locked.collections.has(d.id) && isNewer(d.version, await db.collections.get(d.id))) {
      // Its cards go too, queued edits included: the server drops writes to a deleted collection anyway.
      await db.collections.delete(d.id);
      await db.cards.where('collectionId').equals(d.id).delete();
    }
  }
}

/**
 * Starts over from the server's collection list (in its order). Locked rows stay; cards load on open.
 * Returns the server collections that were loaded before, so an open one doesn't stay empty.
 */
async function applyReset(db: CollectionsDexie, incoming: CollectionMetadata[], locked: LockedRows): Promise<string[]> {
  const wasLoaded = new Set(await db.collections.filter((c) => c.cardsLoaded).primaryKeys());
  const kept = (await db.collections.bulkGet([...locked.collections])).filter((c): c is NonNullable<typeof c> => !!c);
  await db.collections.clear();
  await db.cards.filter((c) => !locked.cards.has(c.id)).delete();
  const fromServer = incoming
    .filter((c) => !locked.collections.has(c.id))
    .map((c, position) => ({ ...c, version: c.version ?? 0, position, cardsLoaded: false }));
  await db.collections.bulkPut([...fromServer, ...kept.map((c, i) => ({ ...c, position: fromServer.length + i }))]);
  return fromServer.filter((c) => wasLoaded.has(c.id)).map((c) => c.id);
}
