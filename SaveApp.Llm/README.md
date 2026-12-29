# SaveApp.Llm

What the two services that talk to a chat model in Ollama share. Each service keeps its own prompt and options:

| Service | Uses it for | Config section |
|---|---|---|
| [SearchService](../SearchService/README.md) | Chat answers (`OllamaCardAnswerService`) | `Answer:Ollama` |
| [CollectionsService](../CollectionsDB/README.md) | Card value suggestions (`OllamaCardSuggestService`) | `Suggest:Ollama` |

| Type | What |
|---|---|
| `OllamaChatOptions` | One Ollama server and model: `Endpoint`, `Model`, `ContextTokens` (4096), `KeepAlive` (`-1m`), `Timeout` (2 min). Builds the client and every `ChatRequest`. |
| `OllamaTimings` | Ollama's durations as milliseconds and span tags (`llm.load_ms`, `llm.eval_ms`, …) |
| `TextLimits` | Cuts text to a length without splitting an emoji |

**Two services on one Ollama server must keep `Model`, `ContextTokens` and `KeepAlive` equal.** Otherwise Ollama reloads the model between them, about 30 seconds on the dev laptop. The AppHost gives both the same endpoint and model, and a unit test in each service checks that its defaults match these.

```bash
dotnet test SaveApp.Llm/tests/SaveApp.Llm.Tests
```
