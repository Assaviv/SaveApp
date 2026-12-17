# 03 – Metrics: user-defined rules, Release 2 (contract + backend + client)

## Goal
Users define their own analytics: they pick cards by key, sort the values into named buckets, and see the result as a chart. Example: for every `Score` card, 0–50 counts as **Fail** and 51–100 as **Pass**, with a bar chart comparing them.

User stories:
1. I define a metric such as "`Score` 0–50 = Fail, 51–100 = Pass" and see it as a chart.
2. I turn a detected field (02, FR-7) into a metric in one click.

## Behaviour

### FR-8 Metric definition
- **Name**: required, at most 40 characters.
- **Scope**: all collections, or one or more chosen collections.
- **Filter**: a key (equals, case-insensitive, with autocomplete from detected fields), and optionally card types.
- **Buckets**: an ordered list of **label + color + condition**. A condition is one of:
  - number range: min and/or max, inclusive
  - text equals one of several values (case-insensitive)
  - checked / unchecked
- **Bucket matching**: the first matching bucket wins. A card that matches no bucket goes to an automatic **Unmatched** bucket, which is shown and never dropped.
- **Chart**: Bar, Donut, or Trend (bucket counts per week, by the card's `createdAt`).
- Archived cards are excluded.

**Example**: name `Exam results`, key `Score`, buckets `Fail: 0–50` and `Pass: 51–100`, chart Bar. The result is **Fail 4 · Pass 9 · Unmatched 1**.

### FR-9 Builder
- A step form: name → scope → key → buckets → chart.
- A **live preview** updates while the user edits and shows only the result of the latest edit.
- Validation:
  - at least one bucket
  - min ≤ max in every range
  - overlapping ranges get a warning, since the first match wins
- **Make a metric** on a detected field opens the builder filled in:
  - numeric field: two buckets split at the median
  - categorical field: one bucket per value

### FR-10 Saved metrics
- Saved metrics appear as chart cards at the **top** of the panel, filtered by the scope. In *This collection*, only metrics that include that collection show.
- Each card offers **Edit**, **Delete** (with confirmation) and **Duplicate**.
- Metrics are stored on the server per user, so web and mobile share them. Creating and editing need a connection.

## Implementation
1. **Contract** (`contracts/schemas/analytics.yaml`):
   - `Metric { id, name, scope: { all: boolean, collectionIds: string[] }, filter: { key, cardTypes? }, buckets: MetricBucket[], chart: BAR | DONUT | TREND }`
   - `MetricBucket { label, color?, when }`, where `when` is discriminated by `kind`: `NUMBER_RANGE { min?, max? }` | `TEXT_EQUALS { values[] }` | `CHECKED { checked }`
   - `MetricResultResponse { buckets [{ label, count }], unmatched, weekly? [{ weekStart, counts[] }] }`
   - Paths:
     - `GET` / `POST /api/Analytics/metrics`
     - `PUT` / `DELETE /api/Analytics/metrics/{id}`
     - `GET /api/Analytics/metrics/{id}/result`
     - `POST /api/Analytics/metrics/preview` (definition in the body, nothing saved)
2. **Backend**:
   - `Domain/Analytics/Metric` stores the definition as `jsonb`, with a `UserId` shadow column and a query filter in `CollectionsDBContext`. Regenerate `InitialCreate`.
   - The client creates IDs. **POST with an existing ID is a no-op (201)**, like the other creates.
   - The evaluator turns the buckets into one SQL `CASE` + `GROUP BY`, with the numeric regex guarding every cast. Raw SQL is schema-qualified and filters `"UserId"`. No card rows are loaded into memory.
   - When a collection is deleted, its ID is removed from metric scopes, in the same transaction as the delete or when results are read.
   - Validation failures (no buckets, min > max) return 400.
3. **Client** (`feature-analytics`):
   - `AnalyticsService` gains the metrics CRUD, `result` and `preview`.
   - `MetricBuilderComponent` (the step form). Its preview is debounced 300 ms, and `switchMap` cancels any older request.
   - `MetricCardComponent` draws each saved metric with the `ui` chart parts, plus a `DonutComponent` added in `libs/ui`.
   - Wire **Make a metric** on the detected fields from 02.
4. **Docs**: CLAUDE.md (the endpoints and the `Metric` entity), `CollectionsDB/README.md`, `SaveApp-UI/README.md`.

## Acceptance criteria
- The example gives the correct counts, and a non-numeric `Score` counts as Unmatched.
- The preview reflects edits within about 1 s, and an old preview never overwrites a newer one.
- A metric made with *Make a metric* is valid with no further edits.
- A metric created on web appears on mobile after a refresh.
- Deleting a collection removes it from metric scopes. A metric left with no scope shows "No collections".
- Saving the same metric twice (a replay) creates no duplicate.
- User B never sees user A's metrics.

## Verification
- Use `curl` against :5056 with `X-Profile`: preview and save the example metric, check its result, and POST it again to confirm idempotency.
- `npx nx test feature-analytics ui`, `npx nx lint feature-analytics`.
- Check the acceptance criteria manually on web and mobile.
