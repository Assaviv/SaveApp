# feature-analytics

The `<save-app-analytics>` insights panel, hosted by both apps (web: the Analytics side panel, `collection-analytics`; mobile: the `analytics` section). The hosts keep the `LoginRequired` gate.

## How it works

```mermaid
flowchart LR
    Panel["AnalyticsComponent"] -->|scope, collectionId, refresh| Svc["AnalyticsService<br/>(HttpClient)"]
    Svc -->|GET api/Analytics/overview| API[(CollectionsService)]
    Panel --> View["analytics-view.ts<br/>response → chart rows"]
    View --> Charts["@save-app/ui charts<br/>BarList · ColumnChart"]
```

- The response is `AnalyticsOverviewResponse` from `@save-app/contracts`. The numbers come from the server because Dexie only holds the cards of collections that were opened.
- The panel loads when it opens, on **Refresh** and on a scope change, and only while `SYNC_ACTIVE` is true. Otherwise it shows "Analytics needs a connection".
- **Scope:** *All collections* or *This collection*. This collection is the one picked in the panel, else `CollectionSelection`'s selected collection. Tapping a top collection narrows the scope to it.
- **States:** loading (skeletons), error with retry, fewer than `MIN_INSIGHT_CARDS` (5) cards, ready.
- Detected fields: every count is a number of different cards (`Pet · 4 cards`, `dog · 3 cards`). A categorical field whose values never repeat is shown as a plain list (`cow · dogs · pigs`) instead of bars of 1s.
- A numeric **word group** (`Grades in …`, `… grade`) shows each card's number as a bar (`math 100`, `English 89`) instead of the histogram.
- Checklist progress is a native `<progress>` element styled in the panel, not a component.
- **Sections:** tiles, top collections, card mix, cards added per week with most active and untouched collections, checklists, and detected fields. Each field has an empty `.field-actions` slot for "Make a metric".
- `analytics-view.ts` holds the pure mapping and formatting (labels, percentages, UTC week labels, histogram rows). Keep it free of Angular so it stays easy to test.

## Commands

```bash
npx nx test feature-analytics
npx nx lint feature-analytics
```
