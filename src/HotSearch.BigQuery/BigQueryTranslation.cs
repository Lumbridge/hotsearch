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

/// <summary>One meaning of a text, with its SQL.</summary>
/// <param name="English">
/// English that gives only this search. Empty when there is none. Then a message says why.
/// </param>
/// <param name="Request">The search.</param>
/// <param name="Sql">The SQL. Null when a part of the search has none. Then an error says why.</param>
/// <param name="Messages">
/// The messages of this reading that not every reading has. Its errors about the SQL are here too. With those of
/// <see cref="BigQueryTranslation.Messages"/> they are everything about it.
/// </param>
public sealed record SqlReading(string English, SearchRequest Request, SqlQuery? Sql, IReadOnlyList<Message> Messages)
{
    /// <summary>The words of <see cref="English"/> that give a part of the search, in order. None when it is empty.</summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}

/// <summary>The result of translating English or a FHIR query into BigQuery SQL.</summary>
/// <param name="Outcome">
/// Success for one search with SQL. Ambiguous when the text can mean more than one search, whether or not each has
/// SQL. Failed when the text gave no search or when its one search has no SQL.
/// </param>
/// <param name="Request">The search when the outcome is <see cref="Outcome.Success"/>; else null.</param>
/// <param name="Sql">The SQL when the outcome is <see cref="Outcome.Success"/>; else null.</param>
/// <param name="Readings">One item on success, two or more when ambiguous, none when failed.</param>
/// <param name="Messages">
/// The core's messages followed by those about the SQL. On success, the warnings and notes of the reading. When
/// ambiguous, only the messages that every reading has. Errors about the SQL stay with their reading. When failed, at
/// least one error.
/// </param>
public sealed record BigQueryTranslation(
    Outcome Outcome, SearchRequest? Request, SqlQuery? Sql, IReadOnlyList<SqlReading> Readings, IReadOnlyList<Message> Messages)
{
    /// <summary>
    /// The words of English that give a part of the search, in order, as <see cref="Interpretation.Words"/> has them. None
    /// for a FHIR query and when the text gave no search.
    /// </summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}
