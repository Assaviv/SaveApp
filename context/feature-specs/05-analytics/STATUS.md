# 05 – Analytics panel — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | [Card and collection timestamps](01-card-timestamps.md) | Contract + Backend + Client | – | ✅ Done | [#84](https://github.com/Assaviv/SaveApp/pull/84) |
| 02 | [Automatic insights (Release 1)](02-auto-insights.md) | Contract + AnalyticsService (new) + Client (`libs/feature-analytics/`, `libs/ui/`, both apps) | 01 (Activity section) | ✅ Done | [#85](https://github.com/Assaviv/SaveApp/pull/85) |
| 03 | [Metrics: user-defined rules (Release 2)](03-metrics.md) | Contract + Backend + Client | 02 | ⬜ Not started | |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred

## Context
Both apps already have an Analytics panel, but it only says "not ready yet" (web: `apps/save-app-web/src/app/collection-analytics/`; mobile: the `analytics` section in `mobile-view-modern.component.html`). Card data is generic (`key` + any-JSON `value` + `cardType`), so we can't know in advance what a user wants to measure. The panel should give every user **some** insight with no setup, then grow into analytics the user defines.

## Key decisions
- **Two releases.**
  - Release 1 (02) gives **automatic insights** with zero configuration.
  - Release 2 (03) adds **Metrics**, user-defined rules such as "`Score` 0–50 = Fail, 51–100 = Pass", drawn with the same chart parts.
- **Detected fields bridge the two releases.** Release 1 finds keys the user repeats (e.g. `Rating ×12`). Release 2 adds a "Make a metric" action on each one, so rules start from data the user already has.
- **Timestamps come first.**
  - Cards and collections get `createdAt` / `updatedAt`. Without them there are no trends.
  - The client sends `createdAt`, so cards made offline or shared from Android keep their real creation time.
- **Numbers are computed on the server** (SQL aggregates through `GET api/Analytics/…`), in a standalone **AnalyticsService** that reads CollectionsService's user-scoped read views (never its tables).
  - Cards load into Dexie only when a collection is opened, and media values are base64. Client-side numbers would need every card downloaded first.
  - The cost is that analytics require a connection, like the chat.
- **One scope switch for the whole panel**: **All collections** | **This collection** (defaults to the selected collection).
- **Archived cards are left out** of every insight. They appear only in the "Archived" tile.
- **IMAGE/AUDIO values are never read.** They are counted by type only.
- **No chart library.** Small CSS/SVG parts live in `libs/ui` (bar list, progress bar, column chart, donut). They use the theme's CSS variables and keep the mobile bundle small.
- **The UI is one lib, `feature-analytics`,** hosted by both apps, as `feature-settings` is.
- No backward compatibility (pre-production). Schema changes regenerate `InitialCreate`.

## Out of scope, planned for
- Offline analytics.
- Sharing or exporting charts.
- Metrics in the delta sync. They are online-only CRUD for now (`shortcut:`).
- AI-generated insights.
- Pinning a metric to a collection's header.
- Tuning the field-detection thresholds (≥ 3 cards, 80% numeric) after real use.

## Branches
- Feature branch: `feat/analytics`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/analytics`**, not into `main`.
- When every sub-feature is done, one PR merges `feat/analytics` into `main`.
