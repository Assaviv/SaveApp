# 02 – Cards page endpoint (backend API)

## Goal
A client can load one collection's cards one page at a time, in display order, so a new device downloads cards only as the user scrolls.

## Implementation
1. Add `GET api/Collections/{id:length(36)}/Cards?afterRank=&afterId=&limit=50` to `CollectionsController`.
2. Add `limit` validation: clamp it to 1–200.
3. Add a repository method `GetCardsPageAsync(collectionId, afterRank, afterId, limit)`. Its keyset is `(Rank, Id COLLATE "C") > (afterRank, afterId)`, ordered by `Rank, Id COLLATE "C"`, take `limit + 1`. It uses the existing `(CollectionId, Rank)` index.
4. Add a response `CardsPageResponse { cards: CardResponse[], hasMore }`.
5. Add `version` and `collectionId` to `CardResponse`, and update `CollectionMapper`.
6. Return 404 for a collection the user can't see. The existing per-user filter decides that.

## Scope Limits
- Don't remove or change `GET api/Collections` (that's 05).
- Don't build the client side (that's 05).
- Don't make it public or cross-user. The social feed is out of scope.
- Don't add offset paging. Use the keyset only.

## Dependencies
- Sub-feature 01, for `version`.

## Check When Done
- [ ] With `X-Profile: {"id":"dev","name":"dev"}`, paging a 5-card collection with `limit=2` returns 2 + 2 + 1, `hasMore` = true, true, false, in the same order as the UI, with no gaps or duplicates.
- [ ] Cards with tied ranks page correctly (the tie is broken by `Id`).
- [ ] Another user's collection ID returns 404.
- [ ] `CollectionsDB/README.md` and CLAUDE.md API notes list the endpoint.
