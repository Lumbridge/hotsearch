namespace HotSearch.BigQuery;

/// <summary>One query parameter of the parameterized SQL.</summary>
/// <param name="Name">The name without the at sign: p1, p2 and so on.</param>
/// <param name="Type">STRING, FLOAT64, INT64, BOOL, DATE or TIMESTAMP.</param>
/// <param name="Value">The value as text.</param>
public sealed record SqlParameter(string Name, string Type, string Value);

/// <summary>One SQL statement in two forms.</summary>
/// <param name="Readable">The SQL with every value written as a literal.</param>
/// <param name="Parameterized">The SQL with every value as a query parameter.</param>
/// <param name="Parameters">The parameters in the order of their use.</param>
public sealed record SqlQuery(string Readable, string Parameterized, IReadOnlyList<SqlParameter> Parameters);
