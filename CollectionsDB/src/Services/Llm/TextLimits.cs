namespace CollectionsDB.Services.Llm;

public static class TextLimits
{
    /// <summary>Cuts <paramref name="text"/> to <paramref name="maxChars"/> and marks the cut with "…". Null becomes "".</summary>
    public static string Truncate(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
            return text ?? string.Empty;

        // Don't cut a surrogate pair in half.
        var cut = char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
        return string.Concat(text.AsSpan(0, cut), "…");
    }
}
