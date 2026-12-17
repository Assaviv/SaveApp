# 02 – Automatic insights, Release 1 (contract + backend + client)

## Goal
Replace the "not ready yet" placeholder in both apps with a panel that is useful with **zero configuration**, for one collection or across all of them.

User stories:
1. I open Analytics and immediately see how much I've saved, and of what kind.
2. I switch between **one collection** and **all collections**.
3. I see my progress on checklists without setting anything up.
4. I see the fields I keep repeating (e.g. `Rating`), with their numbers summarized.
5. I see when I've been active and which collections I've neglected.

## Behaviour

### FR-1 Access and states
- The panel requires sign-in. The existing `LoginRequired` gate stays.
- **Offline** (`SYNC_ACTIVE` false): "Analytics needs a connection", with a retry action.
- **Loading**: a skeleton for each section.
- **Error**: an inline error with a retry action.
- **Too little data** (fewer than 5 cards in scope): "Add a few more cards to see insights". The tiles still show.
- Data loads when the panel opens, and a **Refresh** button reloads it.
- A footnote says "Includes synced changes only".

### FR-2 Scope
- A switch at the top: **All collections** | **This collection**.
- *This collection* defaults to the selected collection (`CollectionSelectionService`), and a picker can change it.
- Every section respects the scope.
- Archived cards are **excluded** from every insight. They appear only in the "Archived" tile.

### FR-3 Overview tiles
- The tiles are **Cards**, **Collections** (all-collections scope only), **Favorites** and **Archived**.
- All-collections scope also lists the **top 5 collections by card count**. Tapping one switches the scope to it.

### FR-4 Card mix
- One bar per card type (Subject, Story, Key–value, Checkbox, Link, Image, Audio), with count and %.
- Types with 0 cards are hidden.

### FR-5 Activity
- **Cards added per week** for the last 12 weeks, as a column chart. Empty weeks show as 0.
- All-collections scope adds two lists:
  - **Most active this month**: the top 3 collections by cards added or edited in the last 30 days.
  - **Untouched for 90+ days**: collections with no card change in 90 days.
- A card with no `createdAt` is counted in the totals but not in trends.

### FR-6 Checklists
- Each collection with CHECKBOX cards shows **done / total** and a progress bar.
- A card is done when its value is `true`.
- Collections are sorted with the least complete first.
- The section is hidden when the scope has no CHECKBOX cards.

### FR-7 Detected fields
- A **field** is a key prefix shared by **≥ 3** KEY_VALUE or STORY cards in the scope: the key without a trailing number, so `Yesterday part 1`, `Yesterday part 2` and `Yesterday part 3` are one field `Yesterday part` (the number may follow a space, `#`, `-`, `.` or sit in brackets; a key that is only a number stays whole). Keys are matched trimmed and case-insensitively, and the most common spelling is shown (e.g. `Rating · 12 cards`). Every count is a number of different cards.
- **Numeric field**: at least 80% of its values are numbers (a JSON number, or a string matching `^\s*-?\d+(\.\d+)?\s*$`). It shows:
  - min / average / max
  - a 5-bin histogram
  - the count of values that are not numbers
- **Categorical field**: not numeric, with at most 8 distinct values. When a value repeats it shows each value with its number of cards, e.g. `done · 7 cards`, `todo · 3 cards`; when no value repeats it lists the values (`cow · dogs · pigs`).
- **Word groups**: keys too rare to be a field on their own that share whole words at their start or end, e.g. `Grades in math`, `Grades in English` (`Grades in …`) or `Math grade`, `English grade` (`… grade`), form a field when 3+ cards share the words and 80%+ of the values are numbers (case and plurals ignored; the shared words must include one that isn't filler such as "my", "the" or "in"). Text values never form a word group: names like "My trip" or "Best movie" would be noise. A word group is numeric and lists each card's differing words with its number (`math 100`, `English 89`), highest first, at most 10.
- Any other field shows only its name and count.
- At most 10 fields are shown, the most frequent first.
- Leave room for 03's **Make a metric** action on each field.

## Implementation
1. **Contract**: a new `contracts/schemas/analytics.yaml` with `AnalyticsOverviewResponse`:
   - `totals { cards, collections, favorites, archived }`
   - `byType [{ cardType, count }]`
   - `topCollections [{ id, title, emoji, count }]`
   - `weekly [{ weekStart, count }]`
   - `activeCollections`, `staleCollections`
   - `checklists [{ collectionId, title, done, total }]`
   - `fields [{ key, count, kind: NUMERIC | CATEGORICAL | OTHER, numeric?: { min, avg, max, nonNumeric, bins [{ from, to, count }] }, values?: [{ value, count }] }]`

   Add `GET /api/Analytics/overview?collectionId=` (optional) to `collections-api.yaml`.
2. **Backend**: a standalone **AnalyticsService** (`AnalyticsService/`: `Api/AnalyticsController.cs` → `Application/AnalyticsService.cs` → `Persistence/NpgsqlAnalyticsRepository.cs`), routed by the gateway (`/api/Analytics/**`, `ANALYTICS_SERVICE_URL`) and started by the AppHost as `analytics-service` on :5057. CollectionsService's code is unchanged.
   - It never reads `collections.*`. CollectionsService publishes user-scoped read views (`collections_read.cards_v1`, `collections_read.collections_v1`, in `Persistence/Sql/read_views.sql`); the service logs in as `analytics_service` (group `shared_reader`, `SELECT` on the views only; `Postgres/init/20-analytics.sh`).
   - Every read runs in one read-only `REPEATABLE READ` transaction that first sets `app.user_id`; the views keep only that user's rows, so no query filters on the user.
   - Field detection is one SQL query (`jsonb_typeof`, `value #>> '{}'`, the numeric regex guarding every cast). The view has no IMAGE/AUDIO values, and the query reads only KEY_VALUE/STORY.
   - No `X-Profile` returns 401. An unknown `collectionId` returns 404.
3. **Chart parts** in `libs/ui`, exported from `@save-app/ui`:
   - `BarListComponent` (horizontal bars with label and value; used for the mix, top collections, histogram and categorical values)
   - `ProgressBarComponent`
   - `ColumnChartComponent` (weekly)

   They are plain CSS/SVG, with colors from the theme's CSS variables. Read the `dataviz` skill before building them.
4. **New lib `feature-analytics`** (`libs/feature-analytics`, alias `@save-app/feature-analytics` in `tsconfig.base.json`, set up like `feature-settings`):
   - `AnalyticsService`: HttpClient `GET api/Analytics/overview`, through the gateway. The `authInterceptor` adds the token.
   - `<save-app-analytics>`: the scope switch, the sections from FR-1 to FR-7, and the states. Standalone, signals, `inject()`.
5. **Hosts**:
   - Web: `collection-analytics.component.html` keeps its `LoginRequired` gate and renders `<save-app-analytics>`.
   - Mobile: the `*ngSwitchCase="'analytics'"` section in `mobile-view-modern.component.html` does the same.
6. **Docs**: CLAUDE.md (the endpoint, the new service, the new lib in the Nx project list and in Frontend structure), `AnalyticsService/README.md`, `CollectionsDB/README.md` (read views), `SaveApp.AppHost/README.md`, `SaveAppGateway/README.md`, `SaveApp-UI/README.md`.

## Acceptance criteria
- A new user with 0 cards sees the empty state and no errors.
- Seeded collection: 5 Checkbox cards with 2 done, and `Score` on 6 cards with one value `"n/a"`. The panel shows **2/5**, and `Score` as numeric with **1 non-numeric** value.
- Switching scope updates every section, and the numbers match that collection's cards.
- Archived cards change only the Archived tile.
- A card created offline and synced later counts in the week it was created.
- User B never sees user A's numbers.
- Works on web (side panel) and mobile (Analytics tab), light and dark theme.

## Verification
- Seed the data above through the API on :5056 with `X-Profile: {"id":"dev","name":"dev"}`, then `curl` the overview on :5057 (AnalyticsService) for both scopes.
- `npx nx test feature-analytics`, `npx nx test ui`, `npx nx lint feature-analytics`.
- Check the acceptance criteria manually on web and mobile, then sign in as a second user to confirm isolation.
