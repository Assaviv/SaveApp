using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using SaveApp.Llm;

namespace CollectionsDB.Services.Llm;

/// <summary>Limits for <c>POST api/Suggest</c>, bound from the <c>Suggest</c> config section.</summary>
public sealed class SuggestOptions
{
    public const string Section = "Suggest";

    /// <summary>A suggestion must come back quickly or not at all: the user keeps typing.</summary>
    [ValidateObjectMembers]
    public OllamaChatOptions Ollama { get; set; } = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Longest value (the text being completed) accepted. Longer is a 400: cutting it would break the continuation.</summary>
    [Range(1, 4000)]
    public int MaxValueChars { get; set; } = 1000;

    /// <summary>The key is a short title: longer keys are cut.</summary>
    [Range(1, 1000)]
    public int MaxKeyChars { get; set; } = 100;

    [Range(1, 1000)]
    public int MaxTitleChars { get; set; } = 100;

    [Range(1, 2000)]
    public int MaxDescriptionChars { get; set; } = 300;

    /// <summary>How many of the collection's cards (sent by the client as examples) go into the prompt; extra ones are ignored.</summary>
    [Range(0, 10)]
    public int MaxExamples { get; set; } = 3;

    /// <summary>Each example's key and value are cut to this length.</summary>
    [Range(1, 2000)]
    public int MaxExampleChars { get; set; } = 200;
}

[OptionsValidator]
public sealed partial class SuggestOptionsValidator : IValidateOptions<SuggestOptions>;
