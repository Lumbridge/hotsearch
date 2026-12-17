namespace HotSearch;

/// <summary>One key of <c>_sort</c>.</summary>
/// <param name="Code">The parameter to sort by.</param>
/// <param name="Descending">True to sort from high to low (written with a leading minus).</param>
/// <param name="Modifier">A modifier written after the code, or null.</param>
public sealed record SortKey(string Code, bool Descending, Modifier? Modifier);

/// <summary>The options that shape the result and not the match, such as <c>_sort</c> and <c>_count</c>.</summary>
public sealed record ResultOptions
{
    /// <summary>The sort keys, in order.</summary>
    public ValueList<SortKey> Sort { get; init; } = [];

    /// <summary>The page size (<c>_count</c>).</summary>
    public int? Count { get; init; }

    /// <summary>The <c>_summary</c> value.</summary>
    public string? Summary { get; init; }

    /// <summary>The <c>_elements</c> to return.</summary>
    public ValueList<string> Elements { get; init; } = [];

    /// <summary>The <c>_total</c> value.</summary>
    public string? Total { get; init; }

    /// <summary>The <c>_contained</c> value.</summary>
    public string? Contained { get; init; }

    /// <summary>The <c>_containedType</c> value.</summary>
    public string? ContainedType { get; init; }

    /// <summary>The <c>_maxresults</c> value (R5).</summary>
    public int? MaxResults { get; init; }

    /// <summary>The <c>_graph</c> value (R5).</summary>
    public string? Graph { get; init; }

    /// <summary>The <c>_score</c> value (R5).</summary>
    public bool? Score { get; init; }

    /// <summary>The <c>_format</c> value.</summary>
    public string? Format { get; init; }

    /// <summary>The <c>_pretty</c> value.</summary>
    public bool? Pretty { get; init; }

    /// <summary>The breakdown to compute, or null when the request has none. Only SQL output can answer one.</summary>
    public Breakdown? Breakdown { get; init; }
}
