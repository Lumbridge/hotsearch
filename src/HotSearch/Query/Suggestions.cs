namespace HotSearch.Query;

/// <summary>Finds the names that a misspelt name could be.</summary>
internal static class Suggestions
{
    /// <summary>The most suggestions in one message.</summary>
    public const int Limit = 5;

    /// <summary>
    /// The candidates within an edit distance of 2 of <paramref name="text"/>, ignoring case, nearest first and then in
    /// ordinal order. At most <see cref="Limit"/>.
    /// </summary>
    public static IReadOnlyList<string> For(string text, IEnumerable<string> candidates)
    {
        var lower = text.ToUpperInvariant();
        return
        [
            .. candidates
                .Distinct(StringComparer.Ordinal)
                .Where(c => c != text)
                .Select(c => (Name: c, Distance: Distance(lower, c.ToUpperInvariant(), 2)))
                .Where(c => c.Distance <= 2)
                .OrderBy(c => c.Distance)
                .ThenBy(c => c.Name, StringComparer.Ordinal)
                .Take(Limit)
                .Select(c => c.Name),
        ];
    }

    /// <summary>The Levenshtein distance, or <paramref name="limit"/> + 1 when it is more than the limit.</summary>
    private static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit)
        {
            return limit + 1;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var best = current[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                best = Math.Min(best, current[j]);
            }

            if (best > limit)
            {
                return limit + 1;
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
