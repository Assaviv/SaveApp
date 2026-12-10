# 01 – AUDIO card type (contract + backend)

## Goal
Add `AUDIO` as a card type that every stack knows. Media cards (`IMAGE`, `AUDIO`) give only their key to embeddings and to the RAG answer prompt, never their base64 value.

## Implementation
1. `contracts/schemas/card.yaml`: add `AUDIO` to the `CardType` enum. It is additive, and enums travel by name, so order doesn't matter. Rebuild so every stack regenerates (`SaveApp.Contracts`, `contracts/java`, `@save-app/contracts`).
2. `CollectionsDB/Domain/Cards/Card.cs`: add one rule for "the text of a card".
   - For `IMAGE` / `AUDIO` it is `Key` only. For every other type it stays `"{Key}: {Value}"`.
   - `ToEmbeddingText()` uses it.
   - Why: today an image's whole data URL is embedded. With a song (several MB) the embedding call fails, the card is saved without an embedding, and RAG never finds it.
3. `CollectionsDB/Services/Llm/OllamaCardAnswerService.cs` (the context line around `results[i].Value`): use the same rule, so the LLM gets the key and no base64. The rule is in one place, and both callers use it.
4. Frontend compile check: `cardToComponentMap` doesn't need an entry yet. A card with no component falls back the same way unknown types do today; check this. 02 adds the component.

## Scope Limits
- No UI work (02, 03).
- No MinIO, no metadata extraction, no change to the value's shape.
- No new endpoint. A music card uses the existing card endpoints.

## Dependencies
- None. No new packages.

## Check When Done
- [ ] `dotnet build` in `CollectionsDB/` passes, and the generated `CardType` has `AUDIO`.
- [ ] `scripts/check-breaking.sh main` passes.
- [ ] `./gradlew test` in `SaveAppGateway/` passes, and `npx nx lint data-access` and the other libs that import `CardType` pass.
- [ ] Creating an IMAGE card with a data URL stores an embedding (no embedding error in the logs). A RAG question about its caption finds it.
- [ ] CLAUDE.md ("To add a card type" and the RAG notes) and `CollectionsDB/README.md` say that media cards embed only their key.
