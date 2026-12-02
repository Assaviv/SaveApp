import { Card } from '@save-app/models';
import type { CollectionsDexie, QueuedChange } from './dexie-collections-db';
import { withRanks } from './rank';

/** Cards a queued change still has to upload. Server data must not overwrite them. */
export function lockedCardIds(outbox: QueuedChange[]): Set<string> {
  return new Set(
    outbox.flatMap((c) => [c.card?.id, c.cardId, ...(c.collection?.cards ?? []).map((card) => card.id)]).filter((id): id is string => !!id),
  );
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
        .filter((card, i) => !locked.has(card.id) && (local[i]?.version ?? -1) < (card.version ?? 0))
        .map((card) => ({ id: card.id, collectionId, rank: card.rank ?? '', version: card.version ?? 0, card })),
    );
  });
}
