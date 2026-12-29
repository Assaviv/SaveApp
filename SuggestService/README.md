# SuggestService

Completes the **value** of a card while it is typed (`POST api/Suggest`, never the key), with a local Ollama model. It stores nothing and reads no stored data: the client sends the collection context with each request. So it has no database and no Kafka.

```mermaid
sequenceDiagram
    participant UI
    participant C as SuggestController
    participant S as OllamaCardSuggestService
    participant Ollama
    UI->>C: POST /api/Suggest { cardType, key, value, collection? }
    Note over C: no user: 401, not completable: 400
    C->>S: value, plus key and context cut to their limits
    S->>Ollama: chat (at most 24 tokens, one line)
    Ollama-->>S: completion
    S-->>UI: { text } to append (echoes of the typed text removed)
```

- **KEY_VALUE and STORY only.** 400 for another type, when key and value are both blank, or when the value has a line break or is longer than `Suggest:MaxValueChars`.
- **The context is cut, not rejected:** the key, title, description and each example to their limits, and examples beyond `Suggest:MaxExamples`. The examples are the collection's latest cards, so the model copies their style and topic.
- **503** when Ollama fails or takes over 30 seconds. A missing suggestion is harmless.
- **The typed text goes last in the prompt**, so Ollama reuses its cached prefix while the user types.
- **A client that drops the request stops Ollama.** Under Aspire the endpoint is unproxied for this: Aspire's proxy doesn't pass the disconnect on.
- **It needs a user** ([SaveApp.Users](../SaveApp.Users/README.md)), like the other services. With the gateway's security off no `X-Profile` is sent, so suggestions answer 401.
- Each suggestion adds an `llm.suggest` span with Ollama's timings.

Wire types come from [`contracts/`](../contracts/README.md) (`SuggestRequest`, `SuggestResponse`); enums travel by name.

## Run

Under Aspire it starts as `suggest-service` on port 5059, once the answer model is pulled. The gateway sends `/api/Suggest/**` here. Standalone, with an Ollama on `localhost:11434`:

```bash
dotnet run --project SuggestService/src
curl -H 'X-Profile: {"id":"dev","name":"dev"}' -H 'Content-Type: application/json' \
  -d '{"cardType":"KEY_VALUE","key":"Pet","value":"My favorite p"}' http://localhost:5059/api/Suggest
```

| Setting (validated at startup) | Meaning |
|---|---|
| `Suggest:MaxValueChars` | Longest value accepted (1000). The client's `MAX_SUGGEST_INPUT` must not exceed it |
| `Suggest:MaxKeyChars`, `MaxTitleChars`, `MaxDescriptionChars` | Cut there (100, 100, 300) |
| `Suggest:MaxExamples`, `MaxExampleChars` | Examples used (3), and each one's key and value length (200) |
| `Suggest:Ollama:*` | The shared [`OllamaChatOptions`](../SaveApp.Llm/README.md), with a 30 s timeout. Context size and keep-alive are set on the Ollama server. On a shared one, use the same `Model` as SearchService's `Answer:Ollama` |

## Tests

```bash
dotnet test SuggestService/tests/SuggestService.Tests   # no Docker
```

Ollama is a fake HTTP handler (linked from [SaveApp.Llm](../SaveApp.Llm/README.md)'s tests). `SuggestApiTests` sends HTTP requests to the real `Program.cs`; the rest are unit tests.
