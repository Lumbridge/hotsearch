using System.Collections.Concurrent;
using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>A parameter that a name gives.</summary>
/// <param name="Code">The parameter code.</param>
/// <param name="IdentifierSystem">For an identifier system name such as NHS number, its URL; else null.</param>
internal sealed record ParameterName(string Code, string? IdentifierSystem);

/// <summary>
/// The names of the parameters of each type: the code, with hyphens or spaces, in any case; an underscore parameter
/// by its exact code; and the everyday words of <see cref="Everyday"/> and <see cref="AlsoRead"/>. The name of an identifier system, such as NHS
/// number, names <c>identifier</c> with that system.
/// </summary>
internal sealed class ParameterNames(FhirDefinitions definitions, CodeSystems codeSystems)
{
    // Everyday words for parameters. Each works on a type that has the parameter.
    private static readonly (string Phrase, string Code)[] Everyday =
    [
        ("family name", "family"),
        ("surname", "family"),
        ("last name", "family"),
        ("given name", "given"),
        ("first name", "given"),
        ("date of birth", "birthdate"),
        ("birth date", "birthdate"),
        ("DOB", "birthdate"),
        ("GP", "general-practitioner"),
        ("content type", "contenttype"),
        ("id", "_id"),
    ];

    // More words that are read (R252). The English of a query never uses them.
    private static readonly (string Phrase, string Code)[] AlsoRead =
    [
        ("forename", "given"),
        ("birthday", "birthdate"),
        ("date of death", "death-date"),
        ("sex", "gender"),
        ("postcode", "address-postalcode"),
        ("post code", "address-postalcode"),
        ("postal code", "address-postalcode"),
        ("zip code", "address-postalcode"),
        ("city", "address-city"),
        ("town", "address-city"),
        ("country", "address-country"),
        ("phone number", "phone"),
        ("telephone", "phone"),
        ("telephone number", "phone"),
        ("email address", "email"),
    ];

    private readonly ConcurrentDictionary<string, PhraseTable<ParameterName>> _byType = new(StringComparer.Ordinal);

    /// <summary>
    /// The names that stand for the value parameters of each kind, such as <c>value</c> for value-quantity,
    /// value-string, value-concept and value-date, when the type has no parameter of that name.
    /// </summary>
    public static IReadOnlyList<string> ValueGroups { get; } = ["value", "component-value", "combo-value"];

    /// <summary>The kinds of value parameter that a value group stands for: value-quantity, value-date and so on.</summary>
    public static IReadOnlyList<string> ValueSuffixes { get; } = ["quantity", "date", "concept", "string"];

    /// <summary>The first everyday word for the parameter, such as <c>family name</c>, or null.</summary>
    public static string? Spoken(string code) => Array.Find(Everyday, e => e.Code == code).Phrase;

    /// <summary>Every parameter name of the type that starts at the position, not only the longest.</summary>
    public IEnumerable<(ParameterName Name, int Next)> Match(string type, IReadOnlyList<Token> tokens, int position) =>
        For(type).Match(tokens, position);

    /// <summary>The names of the type's parameters, for suggestions.</summary>
    public IReadOnlyList<string> Phrases(string type) => For(type).Phrases;

    private PhraseTable<ParameterName> For(string type) => _byType.GetOrAdd(type, Build);

    private PhraseTable<ParameterName> Build(string type)
    {
        var entries = new List<(string, ParameterName)>();
        foreach (var parameter in definitions.ParametersFor(type))
        {
            var name = new ParameterName(parameter.Code, null);
            entries.Add((parameter.Code, name));
            if (!parameter.Code.StartsWith('_') && parameter.Code.Contains('-', StringComparison.Ordinal))
            {
                entries.Add((parameter.Code.Replace('-', ' '), name));
            }
        }

        entries.AddRange(Everyday.Concat(AlsoRead)
            .Where(e => definitions.Find(type, e.Code) is not null && definitions.Find(type, e.Phrase) is null)
            .Select(e => (e.Phrase, new ParameterName(e.Code, null))));

        // "value" for value-quantity, value-string, value-concept and value-date, on a type with no value of its own.
        foreach (var group in ValueGroups)
        {
            if (definitions.Find(type, group) is null && ValueSuffixes.Any(s => definitions.Find(type, $"{group}-{s}") is not null))
            {
                var name = new ParameterName(group, null);
                entries.Add((group, name));
                entries.Add((group.Replace('-', ' '), name));
            }
        }

        if (definitions.Find(type, "identifier") is { Type: ParameterType.Token })
        {
            entries.AddRange(codeSystems.All
                .Where(s => s.IsIdentifierSystem)
                .Select(s => (s.Name, new ParameterName("identifier", s.Url))));
        }

        return new PhraseTable<ParameterName>(entries);
    }
}
