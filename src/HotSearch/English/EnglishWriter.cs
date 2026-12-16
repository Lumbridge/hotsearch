using System.Runtime.CompilerServices;
using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>
/// Writes a <see cref="SearchRequest"/> in English, the opposite of <see cref="SearchTranslator.Translate(string)"/>.
/// Each text is translated again before it is given, so it never means something else than the request.
/// </summary>
public static class EnglishWriter
{
    private static readonly ConditionalWeakTable<FhirDefinitions, Vocabulary> Vocabularies = new();

    // A written text has no date that depends on today, so any day gives the same result.
    private static readonly DateTimeOffset AnyDay = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Writes a request in English.</summary>
    /// <param name="request">The request.</param>
    /// <param name="definitions">The definitions of the request's version.</param>
    /// <returns>
    /// English that translates to this request and to nothing else, with the built-in code systems. Empty when there is none, as for
    /// a request that is not valid or that is too long to translate.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The definitions are for another version.</exception>
    public static string Write(SearchRequest request, FhirDefinitions definitions)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(definitions);
        if (request.Version != definitions.Version)
        {
            throw new ArgumentException($"The request is {request.Version} but the definitions are {definitions.Version}.", nameof(definitions));
        }

        var vocabulary = Vocabularies.GetValue(definitions, static d => new Vocabulary(d, new TranslatorOptions()));
        return WriteWith(request, vocabulary, TranslatorOptions.DefaultMaxTextLength) ?? string.Empty;
    }

    /// <summary>
    /// The English for the request with the words of a translator, or null when there is none that is at most the given number
    /// of characters long.
    /// </summary>
    internal static string? WriteWith(SearchRequest request, Vocabulary vocabulary, int maxLength) => For(vocabulary, maxLength).Write(request);

    /// <summary>
    /// The English for the includes and the result options of a request, without the words before them and without <c>raw</c>;
    /// or null when there is none.
    /// </summary>
    internal static string? WriteOptions(SearchRequest request, Vocabulary vocabulary) =>
        For(vocabulary, TranslatorOptions.DefaultMaxTextLength).WriteOptions(request);

    private static SentenceWriter For(Vocabulary vocabulary, int maxLength) =>
        new(vocabulary, text => text.Length > maxLength ? null : SearchTranslator.ReadBack(text, vocabulary, AnyDay));
}
