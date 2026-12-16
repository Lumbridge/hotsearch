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
public sealed record Reading(string English, SearchRequest Request, SearchQuery Query, IReadOnlyList<Message> Messages);

/// <summary>A query in English.</summary>
/// <param name="English">
/// English that translates to this search and to nothing else. Null when the query has an error, and when no English gives
/// exactly this search, which a message then says.
/// </param>
/// <param name="Request">The search, or null when the query has an error.</param>
/// <param name="Messages">What is wrong with the query, at its positions.</param>
public sealed record Explanation(string? English, SearchRequest? Request, IReadOnlyList<Message> Messages);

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
    Outcome Outcome, SearchRequest? Request, SearchQuery? Query, IReadOnlyList<Reading> Readings, IReadOnlyList<Message> Messages);
