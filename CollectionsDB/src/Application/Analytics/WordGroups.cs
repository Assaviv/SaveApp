using CollectionsDB.Persistence.Repositories;

namespace CollectionsDB.Application.Analytics;

/// <summary>
/// Groups keys that are too rare to be a field on their own but share whole words at their start ("Grades in math",
/// "Grades in English" → "Grades in …") or end ("Math grade", "English grade" → "… grade"). Only number values form
/// such a group: shared words like "My" or "Best" are common in names, and grouping those would be noise.
/// </summary>
internal static class WordGroups
{
    /// <summary>Words too common to make a group on their own: the shared words need at least one other word.</summary>
    private static readonly HashSet<string> Filler =
        ["a", "an", "the", "my", "your", "our", "his", "her", "their", "of", "in", "on", "for", "to", "and", "at", "by", "with", "from"];

    internal sealed record Member(FieldValueRow Row, string Label);

    internal sealed record Group(string Key, List<Member> Members);

    private sealed record Candidate(bool AtStart, int Words, List<(FieldValueRow Row, string[] Words)> Rows);

    internal static List<Group> Find(IReadOnlyCollection<FieldValueRow> rows, int minCards, double numericShare)
    {
        var keyed = rows
            .Select(r => (Row: r, Words: r.Spelling.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Where(r => r.Words.Length >= 2)
            .ToList();

        // Every shared start and end of every key is a candidate; the longest shared words win, then the most cards.
        var candidates = new[] { true, false }
            .SelectMany(atStart => keyed.SelectMany(r => Enumerable.Range(1, r.Words.Length - 1)
                .Select(n => (Id: (atStart, Shared: string.Join(' ', Slice(r.Words, n, atStart).Select(Normalize))), Words: n, Row: r))))
            .GroupBy(c => c.Id)
            .Select(g => new Candidate(g.Key.atStart, g.First().Words, g.Select(c => c.Row).ToList()))
            .OrderByDescending(c => c.Words).ThenByDescending(c => c.Rows.Sum(r => r.Row.Count))
            .ToList();

        var used = new HashSet<FieldValueRow>(ReferenceEqualityComparer.Instance);
        var groups = new List<Group>();
        foreach (var candidate in candidates)
        {
            var free = candidate.Rows.Where(r => !used.Contains(r.Row)).ToList();
            if (!IsGroup(free, candidate, minCards, numericShare)) continue;

            used.UnionWith(free.Select(r => r.Row));
            groups.Add(ToGroup(candidate, free));
        }

        return groups;
    }

    private static bool IsGroup(List<(FieldValueRow Row, string[] Words)> rows, Candidate candidate, int minCards, double numericShare)
    {
        var cards = rows.Sum(r => r.Row.Count);
        var numbers = rows.Where(r => r.Row.Number is not null).Sum(r => r.Row.Count);
        return cards >= minCards
            && rows.Select(r => r.Row.Norm).Distinct().Count() >= 2
            && Slice(rows[0].Words, candidate.Words, candidate.AtStart).Any(w => !Filler.Contains(Normalize(w)))
            && numbers >= numericShare * cards;
    }

    private static Group ToGroup(Candidate candidate, List<(FieldValueRow Row, string[] Words)> rows)
    {
        // The shared words as most cards spell them.
        var shared = rows
            .GroupBy(r => string.Join(' ', Slice(r.Words, candidate.Words, candidate.AtStart)))
            .OrderByDescending(g => g.Sum(r => r.Row.Count)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .First().Key;
        var key = candidate.AtStart ? $"{shared} …" : $"… {shared}";
        var members = rows
            .Select(r => new Member(r.Row, string.Join(' ', candidate.AtStart ? r.Words[candidate.Words..] : r.Words[..^candidate.Words])))
            .ToList();
        return new Group(key, members);
    }

    private static string[] Slice(string[] words, int n, bool atStart) => atStart ? words[..n] : words[^n..];

    /// <summary>Lower case, without surrounding punctuation or a plural "s", so "Grades:" and "grade" match.</summary>
    private static string Normalize(string word)
    {
        var w = word.Trim(':', ',', '.', ';', '-', '(', ')').ToLowerInvariant();
        return w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss") ? w[..^1] : w;
    }
}
