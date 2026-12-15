using System.Collections.Concurrent;
using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>A parameter that a name gives.</summary>
/// <param name="Code">The parameter code.</param>
/// <param name="IdentifierSystem">For an identifier system name such as NHS number, its URL; else null.</param>
internal sealed record ParameterName(string Code, string? IdentifierSystem);

/// <summary>
/// The names of the parameters of each type: the code, with hyphens or spaces, in any case; an underscore parameter
/// by its exact code; and the everyday words of <see cref="Everyday"/>. The name of an identifier system, such as NHS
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
        ("id", "_id"),
    ];

    private readonly ConcurrentDictionary<string, PhraseTable<ParameterName>> _byType = new(StringComparer.Ordinal);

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

        entries.AddRange(Everyday
            .Where(e => definitions.Find(type, e.Code) is not null)
            .Select(e => (e.Phrase, new ParameterName(e.Code, null))));

        if (definitions.Find(type, "identifier") is { Type: ParameterType.Token })
        {
            entries.AddRange(codeSystems.All
                .Where(s => s.IsIdentifierSystem)
                .Select(s => (s.Name, new ParameterName("identifier", s.Url))));
        }

        return new PhraseTable<ParameterName>(entries);
    }
}
