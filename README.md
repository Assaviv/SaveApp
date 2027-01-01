<div align="center">

# Save App

**A personal memory app: keep what matters in collections, then ask about it in plain language.**

[![Verify](https://github.com/Assaviv/SaveApp/actions/workflows/verify.yml/badge.svg?branch=main)](https://github.com/Assaviv/SaveApp/actions/workflows/verify.yml?query=branch%3Amain)
[![License](https://img.shields.io/github/license/Assaviv/SaveApp)](LICENSE)

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Angular 18](https://img.shields.io/badge/Angular-18-DD0031?logo=angular&logoColor=white)
![Spring Boot 4](https://img.shields.io/badge/Spring%20Boot-4-6DB33F?logo=springboot&logoColor=white)
![Java 25](https://img.shields.io/badge/Java-25-ED8B00?logo=openjdk&logoColor=white)
![PostgreSQL + pgvector](https://img.shields.io/badge/PostgreSQL-pgvector-4169E1?logo=postgresql&logoColor=white)
![Ollama](https://img.shields.io/badge/LLM-Ollama%20(local)-000000?logo=ollama&logoColor=white)
![Android](https://img.shields.io/badge/Android-Capacitor-3DDC84?logo=android&logoColor=white)

</div>

<p align="center">
  <img width="900" alt="Save App: collections in the sidebar, the open collection's cards, and the card composer" src="https://github.com/user-attachments/assets/8b3fdeb3-8898-4b61-b09b-d42763265827" />
</p>

Save App keeps **collections**: ordered lists of typed **cards**: notes, stories, key/value facts, to-dos, links and media (images and music). A chat assistant answers questions about them using retrieval-augmented generation (RAG). The language model runs **locally** through Ollama, so your memories never leave your machine. It runs in the browser and as an Android app, and anything shared from another Android app lands in your inbox, even offline.

## Highlights

- **Local-first and offline.** Every change is written to IndexedDB first and queued in an outbox. A background sync uploads the outbox and pulls a versioned delta, so the app keeps working without a network.
- **Chat with your memories.** pgvector similarity search over your own cards feeds a local LLM. The answer streams over Server-Sent Events and cites its sources, and a click on a source opens the card.
- **AI suggestions while typing.** Optional ghost-text completions for a card's value, shaped by the collection you're writing in.
- **Android share sheet.** Shared text goes into a native queue and lands in the inbox collection the next time the app opens, signed in or not.
- **Multi-tenant by design.** Tenant isolation is enforced in one place (EF Core global query filters), and every user's data is versioned on its own counter.
- **Contract-first.** One OpenAPI 3.1 spec generates the wire models for C#, Java and TypeScript, and a script flags breaking changes before they ship.
- **Observable.** OpenTelemetry traces, metrics and logs from every service (including LLM timings) in the .NET Aspire dashboard.

## Screenshots

| Chat with your memories | Local development (Aspire) |
|---|---|
| <img alt="Chat assistant answering from a saved music card, with the card as its source" src="https://github.com/user-attachments/assets/d1523e46-4f16-45c3-911e-3b1c3344e6fa" /> | <img alt="Aspire dashboard" src="https://github.com/user-attachments/assets/c590150c-134c-4507-83e9-dc24ba6a3b34" /> |

## Architecture

```mermaid
flowchart LR
    UI["SaveApp-UI<br/>Angular web + Android"] -->|Bearer JWT| GW["SaveAppGateway<br/>Spring Cloud Gateway"]
    UI -.->|login| KC[Keycloak]
    GW -.->|JWKS| KC
    GW -->|X-Profile| CS["CollectionsService<br/>ASP.NET Core API"]
    GW -->|"X-Profile (/api/Analytics)"| AS["AnalyticsService<br/>automatic insights"]
    GW -->|"X-Profile (/api/RAG)"| SS["SearchService<br/>search + chat answers"]
    GW -->|"X-Profile (/api/Suggest)"| SG["SuggestService<br/>card text suggestions"]
    GW -->|"X-Profile (/api/Media)"| MS["MediaService<br/>signed links to files"]
    GW -->|"signed links (/api/files)"| SW[("SeaweedFS<br/>images + audio")]
    MS --> PG
    MS --> SW
    CS --> PG[("PostgreSQL + pgvector")]
    AS -->|"read views only"| PG
    CS -->|change events| KF[(Kafka)] --> SS
    SS --> PG
    SS --> OL["Ollama<br/>embeddings + LLM"]
    SG -->|suggestions| OL
    AH["SaveApp.AppHost<br/>.NET Aspire"] -. orchestrates .-> UI & GW & CS & AS & SS & SG & MS & KC & PG & OL & KF & SW
```

1. The **Angular app** (web or Android) signs in with **Keycloak** and calls the API with a bearer token.
2. The **gateway** validates the JWT, replaces any client-sent identity with a trusted `X-Profile` header, and proxies `/api/**`.
3. **CollectionsService** stores collections and cards in Postgres and publishes every change to Kafka.
4. **AnalyticsService** computes the Analytics panel's insights from CollectionsService's user-scoped read views (it can't read its tables).
5. **SearchService** embeds each card from those Kafka events with `nomic-embed-text`, and answers chat questions with a local Qwen model. It reads the cards it finds from the same read views.
6. **SuggestService** completes a card's text while it is typed, with the same Qwen model. It stores nothing.
7. **MediaService** gives signed links to upload and read image and audio files. The gateway streams the bytes to and from **SeaweedFS**. The apps don't use it yet.
8. **.NET Aspire** starts the whole stack locally with one command and collects its telemetry.

<details>
<summary>Generated service graph (Aspire)</summary>
<br/>
<img alt="Aspire architecture graph" src="https://github.com/user-attachments/assets/21827dfb-5f65-4da9-a3f0-b7c6fef3d3af" />
</details>

## Repository

| Project | Stack | What it is |
|---|---|---|
| [SaveApp-UI](SaveApp-UI/README.md) | Nx 19, Angular 18, Capacitor 8, Dexie | Web and Android apps, local-first store and sync, card-type registry |
| [SaveAppGateway](SaveAppGateway/README.md) | Spring Boot 4, Spring Cloud Gateway, Java 25 | JWT validation, identity forwarding, routing |
| [CollectionsDB](CollectionsDB/README.md) | ASP.NET Core 10, EF Core, CAP | REST API, sync endpoint, event outbox |
| [AnalyticsService](AnalyticsService/README.md) | ASP.NET Core 10, Npgsql | Automatic insights (`GET api/Analytics/overview`) over CollectionsService's read views |
| [SearchService](SearchService/README.md) | ASP.NET Core 10, EF Core, pgvector, Confluent.Kafka | Vector search and the RAG chat stream; card vectors fed from Kafka |
| [SuggestService](SuggestService/README.md) | ASP.NET Core 10, OllamaSharp | AI completion of a card's value while it is typed |
| [MediaService](MediaService/README.md) | ASP.NET Core 10, EF Core, AWS S3 SDK | Signed links for image and audio files, and the record of each file |
| [contracts](contracts/README.md) | OpenAPI 3.1 | Source of truth for every wire shape; each stack generates its models from it |
| [SaveApp.AppHost](SaveApp.AppHost/README.md) | .NET Aspire | Local orchestration: Postgres, Kafka, SeaweedFS, Ollama, Keycloak, every service |
| [SaveApp.Users](SaveApp.Users/README.md) | ASP.NET Core 10 | The request's user (`X-Profile`) for every .NET service; a missing user is a 401 |
| [SaveApp.Llm](SaveApp.Llm/README.md) | OllamaSharp | Ollama options and helpers shared by the answers and the suggestions |
| [SaveApp.ServiceDefaults](SaveApp.ServiceDefaults/README.md) | OpenTelemetry .NET | Shared telemetry and health-check defaults |

## Getting started

**Prerequisites:** Docker, the .NET 10 SDK with the [Aspire CLI](https://learn.microsoft.com/dotnet/aspire/cli/install), Node.js 22 and JDK 25.

```bash
# 1. Build the Postgres image with pgvector (once)
docker build -f CollectionsDB/Dockerfile.postgres -t postgres-vector CollectionsDB

# 2. Install the frontend dependencies
(cd SaveApp-UI && npm install)

# 3. Start everything: Postgres, Ollama, Keycloak, the API, the gateway and the web app
aspire run
```

The Aspire dashboard shows every resource, its logs and traces. The first start pulls the Ollama models, which takes a few minutes. Per-project commands are in each project's README.

## Quality

Every pull request into `main` must pass one required check, **Verify** ([`verify.yml`](.github/workflows/verify.yml)). It detects what changed and runs only the affected stacks, in parallel:

| Stack | What runs |
|---|---|
| UI | `nx affected -t lint test build`: ESLint, Jest and production builds of the web and Android apps |
| Backend | xUnit unit tests, plus integration tests against a real PostgreSQL + pgvector in Testcontainers (tenant isolation, sync triggers, the HTTP API) |
| Gateway | JUnit tests with Gradle |
| Contracts | A change runs every stack, since all of them generate code from it |

`scripts/check-breaking.sh` compares the API contract against a base revision with oasdiff and fails on breaking changes.

## Roadmap

Planned work is on the [SaveApp Roadmap](https://github.com/users/Assaviv/projects/2/views/2) board, ordered by priority. The main topics are chat history, RAG evals, and agent actions that you approve in the chat.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the workflow (Conventional Commits, focused PRs, desktop and mobile both checked) and [SECURITY.md](SECURITY.md) to report a vulnerability.

## License

[Apache License 2.0](LICENSE)
