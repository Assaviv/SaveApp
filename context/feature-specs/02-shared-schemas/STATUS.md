# 02 – Shared schemas — status (complete)

Plan: [PLAN.md](PLAN.md). Each part is one PR into `feat/shared-schemas`.

| # | Part | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| A | Raw SQL out of `InitialCreate` (runs at startup) | Backend DB | – | ✅ Done | [#60](https://github.com/Assaviv/SaveApp/pull/60) |
| B | Contract-first OpenAPI in `contracts/` (C#, Java, TS generated) | All | A | ✅ Done | [#61](https://github.com/Assaviv/SaveApp/pull/61) |
| D | Shared Postgres: schema + role per service, user-scoped read views | Backend DB + AppHost | A, B | ✅ Done | [#62](https://github.com/Assaviv/SaveApp/pull/62) |
| C | Upgrade rules per layer (`contracts/README.md`, CLAUDE.md) | Docs | B, D | ✅ Done | [#63](https://github.com/Assaviv/SaveApp/pull/63) |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred
