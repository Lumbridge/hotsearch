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
/// <param name="English">English that gives only this search. Empty until the English writer is available.</param>
/// <param name="Request">The search.</param>
/// <param name="Query">The search as a query.</param>
public sealed record Reading(string English, SearchRequest Request, SearchQuery Query);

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
