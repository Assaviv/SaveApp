# SaveApp.Llm

What the two services that talk to a chat model in Ollama share. Each service keeps its own prompt and options:

| Service | Uses it for | Config section |
|---|---|---|
| [SearchService](../SearchService/README.md) | Chat answers (`OllamaCardAnswerService`) | `Answer:Ollama` |
| [SuggestService](../SuggestService/README.md) | Card value suggestions (`OllamaCardSuggestService`) | `Suggest:Ollama` |

| Type | What |
|---|---|
| `OllamaChatOptions` | One Ollama server and model: `Endpoint`, `Model`, `Timeout` (2 min). Builds the client and every `ChatRequest`. |
| `OllamaTimings` | Ollama's durations as milliseconds and span tags (`llm.load_ms`, `llm.eval_ms`, …) |
| `TextLimits` | Cuts text to a length without splitting an emoji |

**Context size and keep-alive belong to the Ollama server**, and no request sends them: a request with another context size makes Ollama reload the model, about 30 seconds on the dev laptop. The AppHost sets `OLLAMA_CONTEXT_LENGTH=4096` and `OLLAMA_KEEP_ALIVE=-1` on its container. An Ollama started outside Aspire needs the same two variables, or it uses its own defaults (a context size picked from the GPU memory, and unloading after 5 minutes).

Two services on one server should use the same `Model`, so only one is loaded. The AppHost gives both the same one, and a unit test in each service checks that its default matches.

```bash
dotnet test SaveApp.Llm/tests/SaveApp.Llm.Tests
```

`Support/` there holds the fake HTTP handler and the fake Ollama stream. SearchService's and SuggestService's test projects link the same files.
