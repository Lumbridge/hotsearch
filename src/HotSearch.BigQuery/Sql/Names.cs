using System.Text.RegularExpressions;

namespace HotSearch.BigQuery.Sql;

/// <summary>Checks for the names that go into SQL as identifiers.</summary>
internal static partial class Names
{
    // https://cloud.google.com/bigquery/docs/reference/standard-sql/lexical#reserved_keywords
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALL", "AND", "ANY", "ARRAY", "AS", "ASC", "ASSERT_ROWS_MODIFIED", "AT", "BETWEEN", "BY", "CASE", "CAST",
        "COLLATE", "CONTAINS", "CREATE", "CROSS", "CUBE", "CURRENT", "DEFAULT", "DEFINE", "DESC", "DISTINCT", "ELSE",
        "END", "ENUM", "ESCAPE", "EXCEPT", "EXCLUDE", "EXISTS", "EXTRACT", "FALSE", "FETCH", "FOLLOWING", "FOR",
        "FROM", "FULL", "GROUP", "GROUPING", "GROUPS", "HASH", "HAVING", "IF", "IGNORE", "IN", "INNER", "INTERSECT",
        "INTERVAL", "INTO", "IS", "JOIN", "LATERAL", "LEFT", "LIKE", "LIMIT", "LOOKUP", "MERGE", "NATURAL", "NEW",
        "NO", "NOT", "NULL", "NULLS", "OF", "ON", "OR", "ORDER", "OUTER", "OVER", "PARTITION", "PRECEDING", "PROTO",
        "QUALIFY", "RANGE", "RECURSIVE", "RESPECT", "RIGHT", "ROLLUP", "ROWS", "SELECT", "SET", "SOME", "STRUCT",
        "TABLESAMPLE", "THEN", "TO", "TREAT", "TRUE", "UNBOUNDED", "UNION", "UNNEST", "USING", "WHEN", "WHERE",
        "WINDOW", "WITH", "WITHIN",
    };

    /// <summary>True when the name is a column or alias name: letters, digits and underscores.</summary>
    public static bool IsField(string name) => FieldPattern().IsMatch(name);

    /// <summary>True for "dataset" or "project.dataset".</summary>
    public static bool IsDataset(string name) => DatasetPattern().IsMatch(name);

    /// <summary>True when BigQuery reserves the name as a keyword.</summary>
    public static bool IsReserved(string name) => Reserved.Contains(name);

    // \z and not $ so that a trailing new line is not accepted.
    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex FieldPattern();

    [GeneratedRegex(@"\A([a-z][a-z0-9-]{4,28}[a-z0-9]\.)?[A-Za-z0-9_]{1,1024}\z")]
    private static partial Regex DatasetPattern();
}
