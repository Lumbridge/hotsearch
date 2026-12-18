namespace HotSearch;

/// <summary>Whether a text gave one search, several, or none.</summary>
public enum Outcome
{
    /// <summary>The text gave one search.</summary>
    Success,

    /// <summary>The text can mean more than one search. <see cref="Translation.Readings"/> has each.</summary>
    Ambiguous,

    /// <summary>The text gave no search. <see cref="Translation.Messages"/> says why.</summary>
    Failed,
}

/// <summary>One meaning of a text.</summary>
/// <param name="English">English that gives only this search. Empty when there is none, and then a message says why.</param>
/// <param name="Request">The search.</param>
/// <param name="Query">The search as a query.</param>
/// <param name="Messages">
/// The warnings and notes of this reading that not every reading has. With those of <see cref="Translation.Messages"/> they are
/// everything about it.
/// </param>
public sealed record Reading(string English, SearchRequest Request, SearchQuery Query, IReadOnlyList<Message> Messages)
{
    /// <summary>The words of <see cref="English"/> that give a part of the search, in order. None when it is empty.</summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}

/// <summary>A query in English.</summary>
/// <param name="English">
/// English that translates to this search and to nothing else. Null when the query has an error, and when no English gives
/// exactly this search, which a message then says.
/// </param>
/// <param name="Request">The search, or null when the query has an error.</param>
/// <param name="Messages">What is wrong with the query, at its positions.</param>
public sealed record Explanation(string? English, SearchRequest? Request, IReadOnlyList<Message> Messages)
{
    /// <summary>The words of <see cref="English"/> that give a part of the search, in order. None when there is no English.</summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}

/// <summary>The result of translating a text.</summary>
/// <param name="Outcome">Whether the text gave one search, several, or none.</param>
/// <param name="Request">The search when the outcome is <see cref="Outcome.Success"/>; else null.</param>
/// <param name="Query">The query when the outcome is <see cref="Outcome.Success"/>; else null.</param>
/// <param name="Readings">One item on success, two or more when ambiguous, none when failed.</param>
/// <param name="Messages">
/// On success, the warnings and notes of the reading. When ambiguous, only the messages that every reading has. When
/// failed, at least one error.
/// </param>
public sealed record Translation(
    Outcome Outcome, SearchRequest? Request, SearchQuery? Query, IReadOnlyList<Reading> Readings, IReadOnlyList<Message> Messages)
{
    /// <summary>
    /// The words that give a part of the search, in order. When the text has several meanings, only the words that give
    /// the same part in each. None when the text gave no search.
    /// </summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}

/// <summary>One meaning of a text, before it is written as a FHIR query.</summary>
/// <param name="English">English that gives only this request. Empty when there is none. A message then says why.</param>
/// <param name="Request">The request.</param>
/// <param name="Messages">
/// The warnings and notes of this reading that not every reading has. With those of <see cref="Interpretation.Messages"/>
/// they are everything about it.
/// </param>
public sealed record RequestReading(string English, SearchRequest Request, IReadOnlyList<Message> Messages)
{
    /// <summary>The words of <see cref="English"/> that give a part of the search, in order. None when it is empty.</summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}

/// <summary>
/// The requests that a text means, before they are written as FHIR queries. It is for an output such as SQL. A request
/// here can have a breakdown, which no FHIR query can ask.
/// </summary>
/// <param name="Outcome">Whether the text gave one request, several or none.</param>
/// <param name="Request">The request when the outcome is <see cref="Outcome.Success"/>. Else null.</param>
/// <param name="Readings">One item on success. Two or more when ambiguous. None when failed.</param>
/// <param name="Messages">
/// On success, the warnings and notes of the reading. When ambiguous, only the messages that every reading has. When
/// failed, at least one error.
/// </param>
public sealed record Interpretation(
    Outcome Outcome, SearchRequest? Request, IReadOnlyList<RequestReading> Readings, IReadOnlyList<Message> Messages)
{
    /// <summary>
    /// The words that give a part of the request, in order. When the text has several meanings, only the words that give
    /// the same part in each. None when the text gave no request.
    /// </summary>
    public IReadOnlyList<WordSpan> Words { get; init; } = [];
}

/// <summary>What a word of English gives in its search: the part of the query that it has the colour of.</summary>
public enum WordRole
{
    /// <summary>A resource type, such as <c>patients</c>.</summary>
    Type,

    /// <summary>A parameter, such as <c>named</c> or <c>born</c>.</summary>
    Name,

    /// <summary>A prefix of a number or a date, such as <c>after</c> or <c>over</c>.</summary>
    Prefix,

    /// <summary>A value, such as <c>Smith</c>, <c>1980</c> or <c>SNOMED</c>.</summary>
    Value,
}

/// <summary>Words of English with the part of the search that they give.</summary>
/// <param name="Start">The position in the text as written.</param>
/// <param name="Length">The length. Several words, such as <c>medication requests</c>, are one span.</param>
/// <param name="Role">The part of the search.</param>
public sealed record WordSpan(int Start, int Length, WordRole Role);
