# 02 – Move search and answers

## Goal
SearchService answers `POST /api/RAG/search` from its own index, and CollectionsService no longer knows about embeddings or RAG. The path, request body and SSE event names stay the same.

## Implementation
1. **Search in SearchService.** Keep today's rules: the user's rows only (query filter), cosine distance ≤ 0.5, the nearest 3. The nearest ids come from `search.card_embeddings`, and the cards from `collections_read.cards_v1`, with no call to another service. Keep `UseUnauthorizedAs401()`, and read the user before the stream starts.
2. **Move the RAG code** with its tests: `RAGController`, `RagService`, `OllamaCardAnswerService`, `AnswerOptions` and `LlmWarmupService`. The answer prompt uses `CardText` (01).
   - `WithoutAudioSrc` is dropped. Events already leave out base64 media, so a remaining `src` is a short link.
3. **Shared project `SaveApp.Llm/`** for what Answer and Suggest both use: `OllamaChatOptions`, `OllamaTimings` and `TextLimits`, with `TextLimitsTests`. The services still never reference each other. While both use one Ollama server, their `Model`, `ContextTokens` and `KeepAlive` must stay equal, or Ollama reloads the model between them.
4. **Remove from CollectionsService:**
   - `EmbeddingService`, the `Embedding` config, `CardEmbedding`, `card_embeddings` and `Card.Embedding`.
   - `Card.ToText()`, `SearchCardsAsync`, `UpsertEmbedding` and `TryGetEmbeddingAsync`.
   - The Pgvector package. `Collection` and `Card` writes then only write the row and its event.
   - Regenerate `InitialCreate` as described in CLAUDE.md.
   - Keep `CardSearchResult` (kept for future use).
5. **Gateway.** A `search` route: `/api/RAG/**` → `${SEARCH_SERVICE_URL:}`, `order: -1`, like `analytics`. Add its routing test.
6. **AppHost.**
   - `search-service` gets `Answer__Ollama__*` and waits for the answer model. The gateway gets `SEARCH_SERVICE_URL`.
   - Its endpoint is **unproxied**, like `collections-service`: Aspire's proxy doesn't pass on a client abort, so a closed chat would keep Ollama busy.
   - `collections-service` keeps only `Suggest__Ollama__*`, and no longer waits for the embedding model.
7. **Postgres init.** The `vector` extension stays in `10-collections.sh`, since only a superuser script can create it. Fix its comment: SearchService uses it now.
8. **Contract.** No shape changes. In `collections-api.yaml`, describe the `cards` event: uploaded media is left out (`value` is null for an uploaded IMAGE; an uploaded AUDIO has no `src` or `cover`). In `events.yaml`, replace "a search service will be fed" wording with the real consumer, if any is left.
9. **Docs.** CLAUDE.md (layout, request flow, backend structure, API notes), the READMEs of CollectionsDB, SearchService, the gateway and the AppHost, and the root README.

## Scope Limits
- No change to ranking, the distance limit, the prompt or the number of sources.
- No length limit on the question (maintenance note 07 stays open).
- Suggest does not move.

## Dependencies
- 01 (the index) and 03 (without it, uploaded images lose their thumbnail in the chat).
- Dev databases must be reset for the new `InitialCreate`. With `IsPersistent` on, reset the Kafka volume too.

## Check When Done
- [ ] The moved unit tests pass in `SearchService/tests`.
- [ ] Integration tests through the real `Program.cs`, with a fake embedder and Ollama:
  - [ ] Nearest first, distance ≤ 0.5, at most 3, no deleted cards.
  - [ ] Another user's cards are never returned.
  - [ ] No `X-Profile` → 401, and an empty question → 400.
  - [ ] The SSE order is `cards`, `token`…, `done`, or `error` when Ollama fails.
- [ ] CollectionsService saves a card with Ollama stopped, with no delay and no error in the log.
- [ ] No reference to `Embedding`, `card_embeddings` or `Pgvector` is left in `CollectionsDB/`.
- [ ] `scripts/check-breaking.sh feat/search-service` passes.
- [ ] `aspire run`, on web and mobile:
  - [ ] A new card can be found from the chat shortly after it is saved.
  - [ ] Its edited text is found, and after a delete the card is not.
  - [ ] Closing the chat mid-answer stops Ollama.
  - [ ] Search still works with `collections-service` stopped.
