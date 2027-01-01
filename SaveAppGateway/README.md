# SaveAppGateway

A Spring Cloud Gateway (WebFlux, Spring Boot 4, Java 25) that sits in front of the backend services. It checks the Keycloak JWT, forwards the user's identity to the backend, and proxies `/api/Analytics/**` to `AnalyticsService`, `/api/RAG/**` to `SearchService`, `/api/Suggest/**` to `SuggestService`, `/api/Media/**` to `MediaService`, `/api/files/media/**` to the media store (SeaweedFS) and every other `/api/**` to `CollectionsService`.

## Architecture

```mermaid
flowchart LR
    Client["Web / Mobile<br/>Authorization: Bearer JWT"] --> CORS

    subgraph Gateway[":8000"]
        CORS[CORS] --> SEC["SecurityWebFilterChain<br/>JWT resource server"]
        SEC --> PHF["ProfileHeaderFilter<br/>(highest precedence)"]
        PHF --> RA["route 'analytics' (order -1)<br/>Path=/api/Analytics/**"]
        PHF --> RS["route 'search' (order -1)<br/>Path=/api/RAG/**"]
        PHF --> RG["route 'suggest' (order -1)<br/>Path=/api/Suggest/**"]
        PHF --> RM["route 'media' (order -1)<br/>Path=/api/Media/**"]
        PHF --> RF["route 'media-files' (order -1)<br/>Path=/api/files/media/**, no login for GET and PUT"]
        PHF --> ROUTE["route 'collections'<br/>Path=/api/**"]
    end

    SEC -.->|"JWKS (TLS via keycloak-dev.pem)"| KC[Keycloak]
    RA -->|"X-Profile: {id, name}"| AS[AnalyticsService]
    RS -->|"X-Profile: {id, name}"| SS[SearchService]
    RG -->|"X-Profile: {id, name}"| SG[SuggestService]
    RM -->|"X-Profile: {id, name}"| MS[MediaService]
    RF -->|"signed request, StripPrefix=2"| SW[("SeaweedFS")]
    ROUTE -->|"X-Profile: {id, name}"| CS[CollectionsService]
```

| Component | Responsibility |
|---|---|
| `SecurityConfig` | When `app.security.enabled=true`: requires a valid JWT everywhere except `OPTIONS`, `/actuator/health/**`, and `GET` and `PUT` on `/api/files/media/**`. Validates the token signature against the JWKS and checks `iss` against `allowed-issuers` (local and Tailscale Keycloak URLs). When disabled: allows all requests, and refuses to start under a `prod`, `production` or `staging` profile. |
| `ProfileHeaderFilter` | Always **removes** any `X-Profile` header sent by the client. For an authenticated request it sets `X-Profile` to `{"id": sub, "name": name or preferred_username}`. The backend trusts only this header. The JSON is the `UserProfile` model, from the `com.aviv.saveapp:contracts` library ([`contracts/java`](../contracts/README.md), a Gradle `includeBuild`), generated at build from `contracts/schemas/user-profile.yaml`. |
| `RequireContentLengthGatewayFilterFactory` | Route filter `RequireContentLength`: a `PUT` without `Content-Length` gets 411. Used on `media-files`, because Spring's `RequestSize` checks only that header, so a chunked body would skip the limit. |
| `AuthProperties` | `app.security.*`: `enabled`, `issuer-uri`, `jwk-set-uri`, `trust-bundle`, `allowed-issuers`. |

With security disabled no `X-Profile` is sent, and the backends reject every request that needs a user (401), suggestions included.

## Media files

`/api/files/media/**` streams image and audio bytes to and from the store, never holding a whole file in memory. The links are signed by [MediaService](../MediaService/README.md), and the store checks them. They replace the login, because `<img>` and `<audio>` can't send a token.

- The signature covers the store's own host and the path after `StripPrefix=2`, so `MEDIA_STORE_URL` must be exactly the address MediaService signs for (`Media:Store:Endpoint`).
- **The forwarded headers must be removed.** SeaweedFS checks the signature against `X-Forwarded-Host` when it is there, and Tailscale Funnel adds it: every link would get 403.
- `Authorization` and `X-Profile` never reach the store. `Origin` is removed too, so that only the gateway adds CORS headers.
- A body over 21 MB gets 413, and one without a length 411.

## Configuration

| Env var | Purpose |
|---|---|
| `SERVER_PORT` | Port (default 8080; Aspire uses 8000). |
| `COLLECTIONS_DB_URL` | CollectionsService base URL: every `/api/**` request not routed elsewhere. |
| `ANALYTICS_SERVICE_URL` | AnalyticsService base URL: `/api/Analytics/**` (route `order: -1`, so it wins over the catch-all). |
| `SEARCH_SERVICE_URL` | SearchService base URL: `/api/RAG/**` (route `order: -1`). |
| `SUGGEST_SERVICE_URL` | SuggestService base URL: `/api/Suggest/**` (route `order: -1`; it matches `/api/Suggest` too). |
| `MEDIA_SERVICE_URL` | MediaService base URL: `/api/Media/**` (route `order: -1`). |
| `MEDIA_STORE_URL` | The media store's S3 address: `/api/files/media/**` (route `order: -1`). |
| `APP_SECURITY_ENABLED` | Turns JWT checks on or off. |
| `KEYCLOAK_ISSUER_URI`, `KEYCLOAK_JWK_SET_URI` | Where JWKS comes from (defaults to `<issuer>/protocol/openid-connect/certs`). |
| `APP_SECURITY_ALLOWED_ISSUERS` | Comma-separated list of accepted `iss` values. |
| `SPRING_PROFILES_ACTIVE=dev` | Loads `application-dev.yml`, which trusts `certs/keycloak-dev.pem` (`KEYCLOAK_DEV_CERT`). |

Telemetry: when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (the AppHost sets it), `bootRun` attaches the OpenTelemetry Java agent (`otelAgent` configuration in `build.gradle`). The agent auto-instruments Netty/WebFlux, Spring Cloud Gateway routing, the JWKS fetch and the JVM, and propagates `traceparent` to the backend. A plain `./gradlew bootRun` runs without it. The dashboard's endpoint uses the ASP.NET dev certificate, so the AppHost also sets `OTEL_EXPORTER_OTLP_CERTIFICATE` to Aspire's CA bundle.

Allowed CORS origins are listed in **two** places in `application.yml`: `spring.cloud.gateway…globalcors` and `app.cors.allowed-origins`. Keep them in sync.

## Run

```bash
./gradlew bootRun
./gradlew test
```
