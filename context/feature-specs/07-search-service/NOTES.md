# 07 – Search service: notes

What is still useful from building the first version (#94, the old #96), 2026-12-28. The design is in [STATUS.md](STATUS.md) and [02](02-move-search.md).

## Measured with real Ollama models on the dev laptop (old version, to be repeated)
- Three new cards could be found about 1.3 seconds after saving.
- For a 150,000-character text, Ollama cut the input at 2,048 tokens and returned a vector without an error, in about 5 seconds.
- Closing the chat's connection cancelled Ollama's work.

## Worth knowing while building 02
- Reading 3 cards by id through the view uses the primary key and reads only those rows.
- `jsonb` adds spaces and can reorder keys. The text of a list or object value must be written in one fixed form before hashing, or its next event embeds it again.
- `dotnet ef` may write the model snapshot to the wrong folder (see CLAUDE.md).

## Not checked yet
- `aspire run` with the new service.
- The chat in a browser and on Android, thumbnails (03) included.

## Unrelated, found on the way
- The build warns about a high-severity advisory in `YamlDotNet` 18.1.0 (GHSA-r5w3-c3gf-w53h), used by the AppHost.
