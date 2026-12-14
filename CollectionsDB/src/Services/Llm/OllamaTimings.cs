using System.Diagnostics;
using OllamaSharp.Models.Chat;

namespace CollectionsDB.Services.Llm;

/// <summary>Ollama's reported durations (nanoseconds) as milliseconds and span tags.</summary>
public static class OllamaTimings
{
    public static long Ms(long ns) => ns / 1_000_000;

    public static void SetTimingTags(this Activity? activity, ChatDoneResponseStream done)
    {
        if (activity is null) return;
        activity.SetTag("llm.load_ms", Ms(done.LoadDuration));
        activity.SetTag("llm.prompt_eval_ms", Ms(done.PromptEvalDuration));
        activity.SetTag("llm.prompt_tokens", done.PromptEvalCount);
        activity.SetTag("llm.eval_ms", Ms(done.EvalDuration));
        activity.SetTag("llm.eval_tokens", done.EvalCount);
        activity.SetTag("llm.total_ms", Ms(done.TotalDuration));
    }
}
