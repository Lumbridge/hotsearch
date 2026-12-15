namespace HotSearch.English;

/// <summary>A code system that the text can name.</summary>
/// <param name="Name">The name, such as LOINC.</param>
/// <param name="Url">The system URL.</param>
/// <param name="IsIdentifierSystem">
/// True for an identifier system, such as NHS number, whose name also works as a parameter name for <c>identifier</c>.
/// </param>
internal sealed record CodeSystem(string Name, string Url, bool IsIdentifierSystem);

/// <summary>
/// The code system names: the built-in ones and the caller's. Names match in any case. A caller's name wins over a
/// built-in name; it keeps the built-in name's identifier mark.
/// </summary>
internal sealed class CodeSystems
{
    private static readonly CodeSystem[] BuiltIn =
    [
        new("LOINC", "http://loinc.org", false),
        new("SNOMED", "http://snomed.info/sct", false),
        new("SNOMED CT", "http://snomed.info/sct", false),
        new("RxNorm", "http://www.nlm.nih.gov/research/umls/rxnorm", false),
        new("UCUM", "http://unitsofmeasure.org", false),
        new("ICD-10", "http://hl7.org/fhir/sid/icd-10", false),
        new("dm+d", "https://dmd.nhs.uk", false),
        new("NHS number", "https://fhir.nhs.uk/Id/nhs-number", true),
    ];

    private readonly PhraseTable<CodeSystem> _table;

    /// <exception cref="ArgumentException">A name is blank or a URL is null or blank.</exception>
    public CodeSystems(IReadOnlyDictionary<string, string> extra)
    {
        var systems = BuiltIn.ToDictionary(s => Key(s.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, url) in extra)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            {
                throw new ArgumentException("A code system needs a name and a URL.", nameof(extra));
            }

            var key = Key(name);
            systems[key] = new CodeSystem(key, url, systems.TryGetValue(key, out var old) && old.IsIdentifierSystem);
        }

        All = [.. systems.Values];
        _table = new PhraseTable<CodeSystem>(All.Select(s => (Key(s.Name), s)));
    }

    /// <summary>Every code system.</summary>
    public IReadOnlyList<CodeSystem> All { get; }

    /// <summary>Every code system name that starts at the position.</summary>
    public IEnumerable<(CodeSystem System, int Next)> Match(IReadOnlyList<Token> tokens, int position) => _table.Match(tokens, position);

    // The name as words with single spaces and plain characters.
    private static string Key(string name) =>
        string.Join(' ', Tokenizer.Normalise(name).Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
