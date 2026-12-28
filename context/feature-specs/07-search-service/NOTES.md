# 07 – Search service: notes to read before merging

Collected while building 01, 02 and 03 (2026-12-28).

## Before you run it
- **With `IsPersistent` on, reset the Postgres and Kafka volumes together.** The `search_service` role and the new `InitialCreate` need a fresh database, and old events replayed into a new database would make deleted cards searchable.
- Merge order: #94 (01) and #95 (03) in any order, then #96 (02). The 02 branch contains both.

## Behavior worth knowing
- **Search is eventually consistent.** With real Ollama models on the dev laptop, three new cards were searchable about 1.3 seconds after saving.
- **Slow retry after a failure.** If embedding a card fails three times in a row, the next try comes about 4 to 5 minutes later, not after 1 minute. CAP decides this.
- **Kafka down when SearchService starts:** search answers at once, and the consumer connects by itself when Kafka comes up. Stopping the service while Kafka is down takes about 30 seconds.
- **A message without CAP's headers blocks the consumer.** For example one typed into Kafka UI. Found by reading CAP's source. Documented in the README, not fixed. CollectionsService always sends the headers.
- **Timeouts:** CAP counts a cancelled handler as success, which would lose the card. The handler turns a timeout into a failure, so it is retried. Tested against a real Kafka.
- **Some Kafka errors end CAP's consumer loop** while `/health` stays green. Two likely ones are now retried (topic missing, handler too slow); those two were not tested.

## Differences from the specs
- 01: `CardText` writes objects and arrays as compact JSON, so moving a card doesn't embed it again.
- 01: a tombstone retention under 90 days is refused at startup. A storage lock keeps CAP's retry passes from overlapping. The embedding timeout is 60 s.
- 02: `RagService` runs the search query itself instead of calling a repository.
- 02: a client that disconnects while the question is being embedded now also stops that request.

## Checked with real Ollama models (02)
Both services on spare ports, with throwaway Postgres and Kafka containers, called directly (no gateway, no UI):
- Create, edit and delete are followed by search. An uploaded image comes back with a null `value`.
- The answer streams `cards`, `token`…, `done`.
- Search and answers work while CollectionsService is stopped.
- Closing the connection cancels Ollama's work.
- No `X-Profile` gives 401.

## Not checked
- `aspire run` with these branches: the AppHost only compiles. The dev Aspire was running, and a second one can't use the same ports.
- The chat in a browser and on Android, thumbnails (03) included.
- One trace from the request through Kafka to the embedding.
- The SQL that requeues failed events.

## Unrelated, found on the way
- The build warns about a high-severity advisory in `YamlDotNet` 18.1.0 (GHSA-r5w3-c3gf-w53h), used by the AppHost. This feature didn't change AppHost packages.
