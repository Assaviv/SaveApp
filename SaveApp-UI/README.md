# SaveApp-UI

An Nx 19 / Angular 18 monorepo. It contains the desktop web app and the Capacitor Android app, which share feature libraries.

## Architecture

```mermaid
flowchart TD
    subgraph apps
        WEB["save-app-web<br/>desktop view"]
        MOB["save-app-mobile<br/>mobile-view-modern + Capacitor Android"]
    end

    subgraph features
        FCOL[feature-collections]
        FCARD[feature-cards]
        FIN[feature-inputs]
        FCHAT["feature-chat<br/>RAG chat (SSE via fetch)"]
        FSEC["feature-security<br/>Keycloak AuthService + interceptor"]
        FSET["feature-settings<br/>settings panel, per-app sections"]
        FAN["feature-analytics<br/>insights panel (GET api/Analytics)"]
    end

    UI["ui<br/>shared components, chart parts, ThemeService"]
    DA["data-access<br/>CollectionsFacade + local-first sync"]
    M["shared/contracts<br/>@save-app/contracts (generated)"]

    apps --> features
    apps --> UI & DA
    FCOL --> FSEC & UI & DA
    FCARD --> UI & DA
    FIN --> FCOL & DA
    FCHAT --> FSEC & DA
    FSET --> FSEC & UI
    FAN --> FCOL & UI & DA
    UI & DA --> M
    DA -->|"HTTP /api"| GW[SaveAppGateway]
```

Both apps use every library. `feature-security` doesn't depend on any other library. Libraries are imported through the `@save-app/*` aliases defined in `tsconfig.base.json`.

**Images (`libs/shared/assets`).** Both apps serve the same images from one folder: each app's `project.json` adds it as a second asset input next to its own `public/`, so files land at the site root (`bookmark.webp`, `icons/*.webp`). Images are WebP; convert new ones with `cwebp -q 90 -alpha_q 100 in.png -o out.webp`. The web favicon (`favicon.ico`) stays in `apps/save-app-web/public`.

**Analytics (`feature-analytics`).** One `<save-app-analytics>` panel for both apps (web Analytics side panel, mobile Analytics tab); the hosts keep the `LoginRequired` gate. It reads `GET api/Analytics/overview` through `AnalyticsService` (HttpClient, so `authInterceptor` adds the token) when it opens, on Refresh and when the scope changes, and only while `SYNC_ACTIVE` is true (otherwise "Analytics needs a connection"). The numbers come from the server, since cards load into Dexie only when a collection is opened; the footnote says it includes synced changes only. A scope switch picks **All collections** or **This collection** (the selected collection from `CollectionSelection`, or one picked in the panel; tapping a top collection narrows to it). Sections: tiles (Cards, Collections, Favorites, Archived), top collections, card mix, cards added per week with most active / untouched collections, checklists and detected fields; states for loading (skeletons), error and retry, and fewer than 5 cards. The charts are the plain CSS parts in `ui` (`BarListComponent`, `ColumnChartComponent`; checklist progress is a styled native `<progress>`): one series each, colored by the theme's `--app-button-background` (override with `--chart-mark`), text in the text tokens, values on hover and a screen-reader table for the column chart.

**Settings (`feature-settings`).** One `<save-app-settings>` panel for both apps (mobile Settings tab, desktop Settings side panel). Each app picks its sections with `provideSettings({ sections })` in `app.config.ts`; the panel renders them in that order. Sections: `account` (sign in/out), `waves` (mobile only: the desktop has no wave background), `ai` (AI suggestions while typing a card, off by default), `appearance` (theme picker, `ThemeService`). Non-theme preferences live in `SettingsPreferences` (signals backed by localStorage, e.g. `wavesEnabled`, `aiSuggestEnabled`). To add a setting: add a `SettingsSection`, a `@case` in the template, and list it in the apps that support it.

## Data models (`@save-app/contracts`)

```mermaid
classDiagram
    class CollectionMetadataResponse {
        id, title, description, emoji
        kind: NORMAL | INBOX
        version: number
        ordinal: number
    }
    class CardResponse {
        id: string
        collectionId: string
        key: string
        value: unknown
        cardType: CardType
        isFavorite, isArchived
        rank: string
        version: number
    }
    class CardType {
        <<enum>>
        SUBJECT
        STORY
        KEY_VALUE
        CHECKBOX
        LINK
        IMAGE
        AUDIO
    }
    CollectionMetadataResponse "1" .. "*" CardResponse : cards$(id)
    CardResponse --> CardType
```

- The app uses the generated wire types directly, from the local store to the components: `CollectionMetadataResponse` is a collection without its cards, and a collection's cards are a separate stream (`cards$(id)`) of `CardResponse`, never a field of the collection. Writes take the request types (`CardRequest`, `CreateCollectionRequest`, `UpdateCollectionRequest`). A local row not yet synced holds "not synced" values (`version` 0, `kind` NORMAL, `ordinal` = local position). `facade.createCard` and `insertCollection` stamp the request with the device's `createdAt`; the queued change keeps it, so a card made offline (or shared from Android while signed out) keeps the time it was made. `updatedAt` comes only from the server.
- They come from [`contracts/`](../contracts/README.md): `npm run gen:api` (`openapi-typescript --enum --root-types`) writes `libs/shared/contracts/src/api.generated.ts`, which is git-ignored and regenerated by `postinstall` and before every Nx build, test, lint and serve. No file derives or re-declares a wire type. `libs/shared/models` (`@save-app/models`) keeps only UI types. `CardType`, `CollectionKind` and `TombstoneKind` are generated string enums and travel as their names.
- Card order is `rank`, a fractional-index string generated by the `fractional-indexing` package (wrapped in `libs/data-access/src/lib/rank.ts`). Cards sort by `(rank, id)` in code unit order everywhere: Dexie, the server and the UI.

## Card types

Cards are displayed through a registry and created through one composer:

| Where | Lib | What |
|---|---|---|
| `cardToComponentMap` | `feature-cards/registry/card-registry.ts` | One `CardBuilderComponent` per `CardType`, rendered dynamically (displays a card) |
| `TYPE_OPTIONS` | `feature-inputs/composer/card-composer.component.ts` | The composer's chip, placeholders and fields per `CardType` (creates a card) |

To add a card type: add it to `CardType` in `contracts/schemas/card.yaml` (every stack uses the generated enum), then add a card component to `cardToComponentMap` and its option, validators and fields to the composer.

**Image card (`feature-cards/types/image-card`).** Styled like an audio card with a cover: the photo (`value`, a data URL or a link) fills the card under a dark gradient, with the caption in light text at the bottom (long text wraps). Edit mode replaces the photo through "Replace…".

**Audio card (`feature-cards/types/audio-card`).** `AudioCardComponent` shows an `AUDIO` card (`value` is an `AudioCardValue`: `src`, a data URL or an audio URL, plus optional `artist`, `album` and `cover`) as a compact player, like a phone's media notification: an icon, the title, an `artist · album` line (whichever exist; long text wraps), and one row with play/pause, a seek bar and `m:ss / m:ss` (the button ends that row, so the title and meta get the full width). A `cover` replaces the icon and becomes the card's background under a dark gradient, with light text and controls on top (bound as a style, no sanitizer bypass). Each card owns a hidden `<audio preload="metadata">`. Starting one pauses every other `<audio>` on the page (a capture-phase `play` listener, no service). A source that fails shows "Can't play this". Edit mode replaces the file through a file input (`accept="audio/*"`): `readAudioFile` re-reads its tags and replaces the whole value, so a new song never keeps the old tags; the title stays.

**Chat (`feature-chat`).** `VectorSearchComponent` streams `POST /api/RAG/search` (SSE: `cards`, `token`…, `done`). It shows a slim bar (✨, New chat), the greeting "What do you want to remember?" with static suggestion chips, the answer, and below it one **source chip** per retrieved card: number, type glyph, key, a one-line preview and a thumbnail for IMAGE (the value) or AUDIO (the cover). `preview()` (`card-preview.ts`) never reads an AUDIO `src`, so no audio data reaches the screen. An IMAGE without a value or an AUDIO without a cover (an uploaded file the server left out) gets its picture from the local store after the chips are shown: `facade.getLocalCard(id)` + `withLocalThumb()`. Only the picture is local, the answer never waits for it, and a card that isn't on this device keeps just its glyph. `[n]` citations in the answer become badges that flash chip n. Clicking a chip emits `openCard(card)`; the host opens it in its collection. The desktop host calls `focusInput()` when the search panel opens.

**Card composer (`feature-inputs`).** Both apps create cards with `<save-app-card-composer>` (`composer/card-composer.component.ts`): a chip row picks the type, and the fields below change with it (title, plus value text, link, "done" toggle or media). The **Media** chip takes an uploaded file or a link and picks IMAGE or AUDIO from the file's MIME type or the link's extension (`composer/media-type.ts`), with an image or audio preview. An AUDIO value is an `AudioCardValue` (`{ src, artist?, album?, cover? }`): an upload reads its tags through `readAudioFile` (`@save-app/ui`), and its title fills an empty title (else the file name) and its cover shows next to the preview; a link becomes `{ src }`. Files over 20 MB are refused (base64 must stay under the server's body limit), and music-service links (Spotify, YouTube, …) get a "coming soon" hint. An image link is only accepted once it loads as an image in the browser (`imageLoads`, 10 s timeout); otherwise the composer says "That link isn't an image." The type lives in `InputsManagmentService`, so the mobile ➕ button cycles types (AUDIO is skipped: the Media chip picks it). Typing a character while nothing has focus starts a new card's title. The title and value grow with their text (a hidden mirror behind each textarea, 4 rows, then scroll). Enter submits, and Shift+Enter adds a line.

**Text limit.** A card holds up to 150,000 characters (key + value, uploaded media not counted; `isCardTextTooLong` in `data-access/card-text.ts`, the same limit as the server's `CardText`). The composer and card editing refuse more with a message and keep the text, and the Android share sheet refuses it with a toast. It is checked before saving because the server's 400 would block the outbox.

**Newlines.** `CollectionsFacade.createCard` / `updateCard` trim the ends of the key and text value (`trimCardText`); newlines inside the text are kept, and the cards show them (`white-space: pre-line`).

**AI suggestions (`feature-inputs`).** When the `ai` setting is on, the composer completes the **value** of KEY_VALUE and STORY cards (never the key) with the server's LLM. After a 500 ms pause in the focused value, `CardSuggestService` posts to `POST /api/Suggest` with the key, the value so far and the current collection's title, description and its last 3 cards (read from Dexie). The answer shows as grey ghost text after the caret (a mirror element behind the textarea), and Tab or Enter appends it. Typing the start of the ghost only shortens it, a newer keystroke cancels the request in flight (`switchMap`), and a value with a newline or over 1000 chars (`MAX_SUGGEST_INPUT`, matching the server's `Suggest:MaxValueChars`) sends nothing. Nothing is sent either while `SYNC_ACTIVE` is false (signed out or offline).

## Data access: local-first sync

```mermaid
flowchart LR
    C[Components] --> F[CollectionsFacade]
    F -->|"collections$() · cards$(id)"| API{{"CollectionsApi"}}
    API --> DX["DexieCollectionsDB<br/>tables: collections, cards, outbox, meta"]
    DX -.->|"liveQuery: collections table"| LC["collections$(): CollectionMetadataResponse[]<br/>(sidebar, inbox$, drop targets)"]
    DX -.->|"liveQuery: cards [collectionId+rank] range"| LK["cards$(id): Card[]<br/>(the open collection)"]
    DX -->|"sync: upload outbox, then pull changes since the watermark"| REM["CollectionsDB<br/>HttpClient"]
    DX -->|"loadCards(id) on first open"| REM
    REM --> GW["GET /api/Sync/changes?since=V (delta)<br/>GET /api/Collections/{id} (cards)"]
```

- `CollectionsApi` is always `DexieCollectionsDB`. `CollectionsDB` is only the HTTP client it syncs through (`REMOTE_COLLECTIONS_API`), not a store of its own. The sync options come from `environment.dataAccess` (`dbName`, `pollIntervalMs`, `unsyncedDebounceMs`, `syncOnVisible`), passed as `provideDataAccess(config, environment.dataAccess)`.
- **`DexieCollectionsDB`** (Dexie 4, `liveQuery`) keeps cards in their own table:

  | Table | Key / indexes | Row |
  |---|---|---|
  | `collections` | `id`, `position` | collection without `cards`, plus `position` (the server's `ordinal`, or max + 1 for a local insert until the server answers), `version` (server row version, 0 if none) and `cardsLoaded` (all its cards are stored locally: true for collections created here or loaded on open) |
  | `cards` | `id`, `collectionId`, `[collectionId+rank]` | `{ id, collectionId, rank, version, card: Card }` (`rank` copied from `card.rank` for the index, `version` from `card.version`) |
  | `outbox` | `++sequence` | queued change |
  | `meta` | `key` | `{ key, value }`; `{ key: 'watermark', value: number }` = every server change up to that version is stored locally (absent = 0 = next pull is a reset) |

  **Two live queries, not one tree.** `collections$()` reads only the `collections` table (ordered by `position`, without `position` / `cardsLoaded`), and `cards$(id)` reads only that collection's `[collectionId+rank]` range, mapped to `row.card` (`(rank, id)` order). Dexie re-runs a `liveQuery` only when a table range it read changes, so a card edit in B doesn't re-run A's cards or the sidebar, and renaming a collection doesn't re-run any card list. Both streams start the background sync. `getLocalCard(id)` is a single read of the `cards` table by id: no request, no `loadCards`. `insert` takes metadata only: a new collection is always empty, and the server's create request has no `cards`.

  The old hand-written IndexedDB store (cards embedded in their collection) was removed, with no migration. Its data lived under the same `dbName`, so clear the browser database on devices that ran it.
  DI tokens let you swap its dependencies: `COLLECTIONS_DEXIE` (the database), `INDEXED_DB` (the IndexedDB implementation, e.g. fake-indexeddb), `SYNC_TRIGGERS` (the observable that starts background syncs) and `SYNC_ACTIVE` (whether sync may send requests).
- Each change is written to IndexedDB **and** added to the `outbox` in one transaction, so the UI updates immediately.
- **`SYNC_ACTIVE`** (`sync-active.ts`) gates every request: it is true while `syncEnabled$` is (the apps pass `toObservable(computed(() => authService.hasAccess))`: signed in or auth off) and the device is online. While it is false nothing is sent: changes wait in the outbox and `loadCards` only remembers the collection. When it turns true, a sync pass runs, then the pending loads.
- While active, a sync runs after every change, every `pollIntervalMs` (5 minutes), and when the tab becomes visible.
- Sync uploads outbox entries in order and stops at the first failure that a retry can fix (network, timeout, 5xx, 401/403/408/429) and at any failed create. Each server call has a 30 s rxjs `timeout` (`SYNC_REQUEST_TIMEOUT_MS` in `sync-utils.ts`), so a request that never settles can't wedge `syncInProgress`. Failures are logged as `[sync] …` in the console. Because a timed-out change may already be applied, the server's creates are idempotent.
- **Refused changes.** An update, move or delete the server refuses for good (another 4xx, e.g. 404: another device deleted the card) is dropped with a `[sync] …` warning, so it can't block the changes after it. The delete wins; the edit is lost. `dropChange` (`apply-changes.ts`) lets the next pull restore the server's state:
  - The watermark goes back to the change's `since`: the watermark when it was queued, or the oldest queued change's `since`. Pulls skipped newer versions of the locked rows after that point.
  - The card's local copy is removed and the collection it came from is loaded again, since a row the server never changed is in no delta (a move to a deleted collection, a refused edit).
  - If other queued changes still need the card, it stays until they are done.
- Tabs share the IndexedDB outbox, so the upload and pull of a sync pass run under a Web Lock named after the database (`withSyncLock` in `sync-utils.ts`): one tab syncs at a time, and a tab that waits reads the outbox only after the other is done. Without it, a tab could replay a change another tab already sent after a newer one (e.g. re-create a card deleted since).
- **Delta sync.** After the upload, the pass calls `GET /api/Sync/changes?since=<watermark>` and repeats with the returned `version` while `hasMore`. `applyDelta` (`apply-changes.ts`) stores each page and its `version` as the new watermark in one transaction:
  - Collections: metadata upsert; `position` is set from the server's `ordinal`, so every device has the same order. Known ones keep `cardsLoaded`, new ones get `cardsLoaded = false`.
  - Cards: stored whatever their collection, loaded or not, under the `collectionId` they have now (so moves just work). An unloaded collection holds only recently changed cards until it is opened.
  - Deletions: a card tombstone removes the card, a collection tombstone removes the collection and its local cards.
  - A row is skipped when its local `version` is the same or newer, or when the outbox locks it **by row id** (cards it references; collections it creates or deletes). The watermark still advances: the queued write comes back later with a newer version.
  - **Reset** (`reset: true`, the answer to `since=0`): every collection and card except locked rows is wiped (the outbox stays), all collections are written with `position` = `ordinal` and `cardsLoaded = false` (locked local ones go after them), and cards load on open. Collections that were loaded before the reset (e.g. the one on screen) are re-loaded right after that pass.
  ```mermaid
  sequenceDiagram
      participant D as DexieCollectionsDB
      participant S as Server
      Note over D: SYNC_ACTIVE is true (poll, visible, change, syncNow)
      D->>S: upload outbox (in order, drop refused changes, stop at other failures)
      loop while hasMore
          D->>S: GET /api/Sync/changes?since=watermark
          S-->>D: { version, hasMore, reset, collections, cards, deleted }
          D->>D: applyDelta + meta.watermark = version (one transaction)
      end
      D->>S: pending loads + inbox: GET /api/Collections/{id} (if not loaded)
  ```
- **Load on open.** Opening a collection (`CardsViewComponent` on web and mobile) calls `facade.loadCards(id)`. It does nothing if the collection is loaded or a load is running. It sets `cardsLoaded = true` before `GET /api/Collections/{id}`, so a sync during the request can store newer cards, and sets it back to `false` if the request fails, so the next open (or the next successful sync pass) retries. `applyCollectionCards` (`apply-changes.ts`) stores the response, except cards the outbox still references and cards whose local `version` is the same or newer, and never deletes local cards (deletions arrive through delta sync). The inbox is loaded after every sync pass, for the share drain and the sidebar drop targets. A card created in or moved into an unloaded collection goes after the local last rank, which is a guess the server's next version corrects. After the first load, delta sync keeps the collection current.
  ```mermaid
  sequenceDiagram
      participant V as CardsView
      participant D as DexieCollectionsDB
      participant S as Server
      V->>D: loadCards(id)
      alt cardsLoaded or loading
          D-->>V: no-op
      else
          D->>D: cardsLoaded = true
          D->>S: GET /api/Collections/{id}
          alt ok
              D->>D: applyCollectionCards (skip locked / same-or-newer version)
          else failure
              D->>D: cardsLoaded = false
          end
      end
  ```
- `moveCard` updates both collections locally in one transaction and queues a single `moveCard` change. Both collections count as locally changed until it syncs.
- **Navbar search (web).** The search box in the middle of the top bar (`navbar/global-search`, Ctrl/Cmd+F, which replaces the browser's find in page) filters the local Dexie store only, with no server call: collection titles and descriptions, card keys and each card's readable text (`preview()` from `@save-app/feature-chat`, never base64). It finds only the cards already on the device. Picking a collection selects it; picking a card also sets `CardHighlight`, like the chat's source chips.
- **Drag to another collection (web).** In `save-app-web` a card can be dragged from the open list onto a collection tile in the sidebar. Tiles are not CDK drop lists: they carry `data-card-drop-target="<collectionId>"`, and `CardsViewComponent` finds the tile under the pointer on every `cdkDragMoved` (only the release point counts, so leaving a tile cancels the move). On drop it calls `facade.moveCard(from, tileId, cardId)`; `vacuum-drop.ts` plays the "vacuum" animation instead of CDK's return animation. While a card hovers a tile, the card leans toward it and the tile swings open on a dark void. The drag preview stays inside the list (`cdkDragPreviewContainer="parent"`) so it keeps the list's inherited styles. The open collection's own tile is ignored. Mobile turns drag off (`enableDragDrop=false`).
- **Open from the chat.** A chat source chip emits `openCard(card)`. The host calls `CollectionSelection.select(card.collectionId)` and sets `CardHighlight.id`; `CardsViewComponent` scrolls to the row with that `data-card-id` once it is rendered (waiting for `loadCards` if needed), flashes it and clears the id. Web keeps the chat panel open; mobile switches to the Cards section.
- **Ordering.** A reorder is a move within the same collection: `reorderCards` gives the dragged card a rank between its new neighbours (`rankBetween`) and queues one `moveCard` change with that `rank`, so only that card is rewritten and shows as unsynced. If the neighbours tie or have no rank, it re-ranks the list and sends a move only for cards whose rank changes. New cards and cards moved into another collection get "after the last rank". The Dexie schema stays at version 1 (no production data): clear the site data on a device that ran the old `position` schema.
  ```mermaid
  sequenceDiagram
      participant V as CardsView (drag)
      participant F as CollectionsFacade
      participant D as DexieCollectionsDB
      participant S as Server
      V->>F: reorderCards(cards, from, to)
      F->>F: rank = rankBetween(prev.rank, next.rank)
      F->>D: moveCard(c, c, cardId, rank)
      D->>D: cards.put(rank) + outbox.add(moveCard) (one transaction)
      D-->>S: POST /{c}/Cards/{cardId}/move { rank } (background sync)
  ```
- The server's inbox (`kind: 'INBOX'`) is pinned first by the facade (`inbox$`), and its delete control is hidden on desktop and mobile.
- `cardSynced$` and `hasUnsyncedChanges$` drive the "unsynced" indicators. Both wait `unsyncedDebounceMs` before reporting a change as unsynced (and clear immediately), so a change that syncs quickly never shows the icon.

## Auth (`feature-security`)

- **Web:** keycloak-js with `check-sso` and PKCE.
- **Native:** the login page opens in the system browser (`@capacitor/browser`) and redirects back to `com.aviv.saveapp:/auth`. Tokens, including the `offline_access` refresh token, are kept in secure storage.
- `authInterceptor` adds `Authorization: Bearer`. `KEYCLOAK_CONFIG.enabled=false` turns auth off.

## Mobile specifics

- Environment: `apps/save-app-mobile/src/environments/environments.ts` (Tailscale host).
- **Rule: every data change goes through the Angular app.** Native/Capacitor code never calls the backend itself; it hands data to the Angular app, which saves it via `CollectionsFacade`, so it gets the local store, the outbox (offline), ranks and auth.
- **Share sheet → inbox (offline, no app launch).** The share sheet starts native Java without a WebView, so it can't write to Dexie directly:

  ```mermaid
  sequenceDiagram
    participant S as Share sheet
    participant R as ShareReceiverActivity
    participant Q as ShareQueue (SharedPreferences)
    participant A as ShareInboxService (JS)
    participant F as CollectionsFacade / Dexie outbox
    S->>R: ACTION_SEND text
    R->>Q: add {id, text, type, url?, key?}
    R-->>S: toast "Saved" (no network, no token)
    Note over A: app start (after auth.init) / resume / inbox first known
    A->>Q: ShareInbox.getPending()
    A->>F: createCard(inboxId, draft) — normal insert
    A->>Q: ShareInbox.remove([id])
    F->>F: outbox syncs to the server when signed in + online
  ```

  - `ShareQueue.java` is the hand-off buffer, and `ShareInboxPlugin.java` (`ShareInbox`, registered in `MainActivity`) exposes `getPending()` / `remove(ids)`.
  - `src/app/share/share-inbox.service.ts` turns each item into a normal card: a link becomes `LINK` (key = host, value = URL), anything else becomes `SUBJECT` (key = text). Items wait in the queue until the inbox has been synced once.
  - Items are stored even while signed out. Signing in turns `SYNC_ACTIVE` on, which runs a sync pass, so anything queued while signed out uploads immediately.
  - A shared item reaches the server the next time the app opens or resumes. A true background upload (WorkManager) is not built yet.

## Commands

```bash
npm install
npx nx serve save-app-web               # auth off, /api -> localhost:8000
npx nx serve save-app-web -c aspire     # auth via Keycloak
npx nx serve save-app-mobile
npx nx test <project>                   # data-access, feature-*, ui
npx nx lint <project>
npx nx build save-app-mobile && (cd apps/save-app-mobile && npx cap sync android)
```
