using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using SaveApp.Llm;

namespace SaveApp.Search.Rag;

/// <summary>Settings of <see cref="OllamaCardAnswerService"/>, bound from the <c>Answer</c> config section.</summary>
public sealed class AnswerOptions
{
    public const string Section = "Answer";

    [ValidateObjectMembers]
    public OllamaChatOptions Ollama { get; set; } = new();

    /// <summary>Per-card limit, so three long cards plus the prompt fit in the server's 4096-token context (OLLAMA_CONTEXT_LENGTH). ~3000 chars (~750 tokens) is a 500-word story.</summary>
    [Range(1, 100_000)]
    public int MaxCardChars { get; set; } = 3000;
}

[OptionsValidator]
public sealed partial class AnswerOptionsValidator : IValidateOptions<AnswerOptions>;
