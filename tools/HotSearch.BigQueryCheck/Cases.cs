using System.Globalization;

namespace HotSearch.BigQueryCheck;

/// <summary>One case of the rows command: a FHIR query or an English line and the rows its SQL should give.</summary>
internal sealed record RowCase(string English, IReadOnlyList<string[]> Rows);

/// <summary>Reads a case file and compares rows. It touches no file and no network.</summary>
internal static class Cases
{
    /// <summary>
    /// A case is a FHIR query or an English line. Then come the expected rows, one for each line (cells separated by a tab,
    /// <c>NULL</c> for a null). A blank line ends it. A line that starts with <c>#</c> is ignored. A case may have no rows.
    /// </summary>
    public static IReadOnlyList<RowCase> Parse(IEnumerable<string> lines)
    {
        var cases = new List<RowCase>();
        string? english = null;
        var rows = new List<string[]>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('#'))
            {
                continue;
            }

            if (line.Trim().Length == 0)
            {
                Finish();
            }
            else if (english is null)
            {
                english = line.Trim();
            }
            else
            {
                rows.Add(line.Split('\t'));
            }
        }

        Finish();
        return cases;

        void Finish()
        {
            if (english is not null)
            {
                cases.Add(new RowCase(english, [.. rows]));
            }

            english = null;
            rows = [];
        }
    }

    /// <summary>
    /// True when the rows are the same in the same order. A cell of <c>NULL</c> is a null. Two cells that are both
    /// numbers are the same when they are equal as numbers.
    /// </summary>
    public static bool Same(IReadOnlyList<string[]> expected, IReadOnlyList<string?[]> actual) =>
        expected.Count == actual.Count
        && expected.Zip(actual).All(pair => pair.First.Length == pair.Second.Length
            && pair.First.Zip(pair.Second).All(cell => SameCell(cell.First, cell.Second)));

    private static bool SameCell(string expected, string? actual)
    {
        if (actual is null)
        {
            return expected == "NULL";
        }

        return expected == actual
            || (double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                && double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
                && Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Abs(a)));
    }

    /// <summary>The rows as a tab-separated text for a report line.</summary>
    public static string Show(IEnumerable<string?[]> rows) =>
        string.Join(" | ", rows.Select(r => string.Join('\t', r.Select(c => c ?? "NULL"))));
}
