using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace SaveApp.Search;

/// <summary>Bound from the <c>Search</c> config section.</summary>
public sealed class SearchOptions
{
    public const string Section = "Search";

    /// <summary>
    /// How long a deleted card's tombstone is kept. At least 90 days (contracts/schemas/events.yaml): the producer keeps
    /// a failed event that long for a retry, and without the tombstone a late one would bring the card back.
    /// </summary>
    [Range(90, 3650)]
    public int TombstoneRetentionDays { get; set; } = 90;
}

[OptionsValidator]
public sealed partial class SearchOptionsValidator : IValidateOptions<SearchOptions>;
