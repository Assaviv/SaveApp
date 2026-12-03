# 02 – Versions on collection reads (backend API)

## Goal
`GET api/Collections/{id}` is how a client loads one collection's cards the first time the user opens it. It returns every card in display order `(Rank, Id)` in one response. Every collection and card in the responses carries its `version`, so the client can compare it with what it already has.

There is no paging inside a collection. Collections are small (tens to hundreds of cards), so loading a whole collection at once keeps the client simple. Paging can be added later if a collection grows large.

## Implementation
1. `CardResponse`: add `long Version` as the last parameter, and map `card.Version` in `CollectionMapper`. In `RAGController`, which builds `CardResponse` by hand, pass `Version: card.Version`.
2. `CollectionResponse`: add `long Version` as the last parameter (after `Cards`), and map `collection.Version` in `CollectionMapper`.
3. `GET api/Collections/{id}` is otherwise unchanged. It already returns all cards in `(Rank, Id COLLATE "C")` order through `CollectionsWithCards`, and 404 for a collection the user can't see.

## Scope Limits
- Don't add a paging or `afterRank`/`afterId` endpoint.
- Don't add a `since` or version filter to the collection read. Keeping loaded collections up to date is the job of `changes` (03).
- Don't change `GET api/Collections` (that's 05).
- Don't build the client side (that's 05).

## Dependencies
- Sub-feature 01, for `version`.

## Check When Done
- [x] With `X-Profile: {"id":"dev","name":"dev"}`, `GET api/Collections/{id}` returns every card in UI order, and the collection and each card carry `version`. Editing a card raises that card's version in the next read.
- [x] Two cards with the same rank come back ordered by `Id`.
- [x] Another user's collection ID returns 404.
- [ ] RAG search still streams its `cards` event, with each card's real `version`.
- [x] `CollectionsDB/README.md` and CLAUDE.md API notes mention that collection reads carry `version` and that `GET {id}` is the collection load.
