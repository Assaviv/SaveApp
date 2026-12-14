using System.Text;
using System.Text.Json;

namespace CollectionsService.Tests.Support;

/// <summary>Builds the NDJSON stream Ollama's <c>/api/chat</c> answers with.</summary>
public static class Ollama
{
    public static FakeHttpHandler ChatHandler(params string[] tokens) =>
        new(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(ChatStream(tokens), Encoding.UTF8, "application/x-ndjson")
        });

    public static string ChatStream(params string[] tokens)
    {
        var sb = new StringBuilder();
        foreach (var token in tokens)
        {
            sb.AppendLine(JsonSerializer.Serialize(new
            {
                model = "test-model",
                created_at = "2026-01-01T00:00:00Z",
                message = new { role = "assistant", content = token },
                done = false
            }));
        }

        sb.AppendLine(JsonSerializer.Serialize(new
        {
            model = "test-model",
            created_at = "2026-01-01T00:00:00Z",
            message = new { role = "assistant", content = "" },
            done = true,
            done_reason = "stop",
            total_duration = 5_000_000_000L,
            load_duration = 1_000_000L,
            prompt_eval_count = 10,
            prompt_eval_duration = 2_000_000L,
            eval_count = tokens.Length,
            eval_duration = 3_000_000L
        }));
        return sb.ToString();
    }

    /// <summary>The <c>messages[].content</c> of a captured chat request body, in order.</summary>
    public static List<string> Messages(string requestBody)
    {
        using var doc = JsonDocument.Parse(requestBody);
        return doc.RootElement.GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("content").GetString() ?? "")
            .ToList();
    }
}
