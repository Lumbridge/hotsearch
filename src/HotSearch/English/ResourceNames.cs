using System.Text;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>
/// The English names of the resource types: the type name split at capitals, singular and plural, such as
/// <c>diagnostic report</c> and <c>diagnostic reports</c>, and the type name as one word.
/// </summary>
internal sealed class ResourceNames
{
    private static readonly Dictionary<string, string[]> Irregular = new(StringComparer.Ordinal)
    {
        ["person"] = ["people", "persons"],
        ["media"] = ["media"],
        ["parameters"] = ["parameters"],
        ["requirements"] = ["requirements"],
    };

    // Everyday names of a type, singular and plural, beside the names that its type name gives.
    private static readonly (string Singular, string Plural, string Type)[] Everyday =
    [
        ("allergy", "allergies", "AllergyIntolerance"),
        ("prescription", "prescriptions", "MedicationRequest"),
        ("vaccination", "vaccinations", "Immunization"),
    ];

    // Words that are near a type but mean more or less than it (R252), singular and plural, with what to suggest. They
    // are never read as the type.
    private static readonly (string Singular, string Plural, string[] Types, string Adjective)[] NearWords =
    [
        ("woman", "women", ["Patient"], "female "),
        ("man", "men", ["Patient"], "male "),
        ("girl", "girls", ["Patient"], "female "),
        ("boy", "boys", ["Patient"], "male "),
        ("doctor", "doctors", ["Practitioner"], string.Empty),
        ("GP", "GPs", ["Practitioner"], string.Empty),
        ("nurse", "nurses", ["Practitioner"], string.Empty),
        ("clinician", "clinicians", ["Practitioner"], string.Empty),
        ("physician", "physicians", ["Practitioner"], string.Empty),
        ("consultant", "consultants", ["Practitioner"], string.Empty),
        ("surgeon", "surgeons", ["Practitioner"], string.Empty),
        ("diagnosis", "diagnoses", ["Condition"], string.Empty),
        ("problem", "problems", ["Condition"], string.Empty),
        ("disease", "diseases", ["Condition"], string.Empty),
        ("illness", "illnesses", ["Condition"], string.Empty),
        ("referral", "referrals", ["ServiceRequest"], string.Empty),
        ("order", "orders", ["ServiceRequest", "MedicationRequest"], string.Empty),
        ("document", "documents", ["DocumentReference"], string.Empty),
        ("letter", "letters", ["DocumentReference"], string.Empty),
        ("hospital", "hospitals", ["Organization", "Location"], string.Empty),
        ("clinic", "clinics", ["Organization", "Location"], string.Empty),
        ("GP practice", "GP practices", ["Organization", "Location"], string.Empty),
        ("GP surgery", "GP surgeries", ["Organization", "Location"], string.Empty),
        ("visit", "visits", ["Encounter"], string.Empty),
        ("admission", "admissions", ["Encounter"], string.Empty),
        ("consultation", "consultations", ["Encounter"], string.Empty),
        ("result", "results", ["Observation"], string.Empty),
        ("test result", "test results", ["Observation"], string.Empty),
        ("lab result", "lab results", ["Observation"], string.Empty),
        ("vital sign", "vital signs", ["Observation"], string.Empty),
        ("measurement", "measurements", ["Observation"], string.Empty),
        ("report", "reports", ["DiagnosticReport"], string.Empty),
        ("lab report", "lab reports", ["DiagnosticReport"], string.Empty),
        ("operation", "operations", ["Procedure"], string.Empty),
        ("drug", "drugs", ["Medication"], string.Empty),
        ("medicine", "medicines", ["Medication"], string.Empty),
        ("jab", "jabs", ["Immunization"], string.Empty),
    ];

    // British spellings: immunisation, organisation.
    private const string American = "ization";
    private const string British = "isation";

    private readonly PhraseTable<string> _table;
    private readonly PhraseTable<string> _plurals;
    private readonly PhraseTable<IReadOnlyList<string>> _near;
    private readonly List<string> _spoken = [];
    private readonly Dictionary<string, string> _plural = new(StringComparer.Ordinal);

    public ResourceNames(IEnumerable<string> types)
    {
        var entries = new List<(string, string)>();
        var pluralEntries = new List<(string, string)>();
        foreach (var type in types)
        {
            var words = Words(type);
            var plurals = Plurals(words);
            _plural[type] = plurals[0];
            var singular = string.Join(' ', words);
            _spoken.Add(singular);
            _spoken.AddRange(plurals);
            entries.Add((singular, type));
            if (singular.Contains(American, StringComparison.Ordinal))
            {
                entries.Add((singular.Replace(American, British, StringComparison.Ordinal), type));
                pluralEntries.AddRange(plurals.Select(p => (p.Replace(American, British, StringComparison.Ordinal), type)));
            }

            entries.Add((type, type));
            foreach (var plural in plurals)
            {
                pluralEntries.Add((plural, type));
                pluralEntries.Add((plural.Replace(" ", string.Empty, StringComparison.Ordinal), type));
            }
        }

        foreach (var (singular, plural, type) in Everyday.Where(e => _plural.ContainsKey(e.Type)))
        {
            _spoken.Add(singular);
            _spoken.Add(plural);
            entries.Add((singular, type));
            pluralEntries.Add((plural, type));
        }

        _table = new PhraseTable<string>(entries.Concat(pluralEntries));
        _plurals = new PhraseTable<string>(pluralEntries);
        _near = new PhraseTable<IReadOnlyList<string>>(NearWords.SelectMany(n =>
        {
            string[] known = [.. n.Types.Where(_plural.ContainsKey)];
            return new[]
            {
                (n.Singular, (IReadOnlyList<string>)[.. known.Select(t => n.Adjective + string.Join(' ', Words(t)))]),
                (n.Plural, [.. known.Select(t => n.Adjective + _plural[t])]),
            };
        }).Where(n => n.Item2.Count > 0));
    }

    /// <summary>Every type name that starts at the position.</summary>
    public IEnumerable<(string Type, int Next)> Match(IReadOnlyList<Token> tokens, int position) => _table.Match(tokens, position);

    /// <summary>Every plural type name that starts at the position, such as <c>diagnostic reports</c>.</summary>
    public IEnumerable<(string Type, int Next)> MatchPlural(IReadOnlyList<Token> tokens, int position) => _plurals.Match(tokens, position);

    /// <summary>
    /// The names of types to suggest for a word that is near them, such as <c>practitioners</c> for <c>doctors</c>, with the
    /// position after the longest such word; or null.
    /// </summary>
    public (IReadOnlyList<string> Suggestions, int Next)? Near(IReadOnlyList<Token> tokens, int position) =>
        _near.Match(tokens, position).ToList() is { Count: > 0 } found ? found.MaxBy(n => n.Next) : null;

    /// <summary>The singular English name of a type with its article, such as <c>an audit event</c>.</summary>
    public static string WithArticle(string type) => Article(type) + " " + string.Join(' ', Words(type));

    /// <summary><c>a</c> or <c>an</c>, for the word.</summary>
    public static string Article(string word) => word.Length > 0 && "aeiouAEIOU".Contains(word[0], StringComparison.Ordinal) ? "an" : "a";

    /// <summary>The plural English name of a type, such as <c>diagnostic reports</c>.</summary>
    public string Plural(string type) => _plural.TryGetValue(type, out var plural) ? plural : type;

    /// <summary>The English names within an edit distance of 2 of the text.</summary>
    public IReadOnlyList<string> Suggest(string text) => Suggestions.For(text, _spoken);

    /// <summary>The words of a type name in lower case, split at capitals: <c>EpisodeOfCare</c> gives episode, of, care.</summary>
    public static IReadOnlyList<string> Words(string type)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        for (var i = 0; i < type.Length; i++)
        {
            var c = type[i];
            var startsWord = char.IsUpper(c) && word.Length > 0
                && (char.IsLower(type[i - 1]) || (i + 1 < type.Length && char.IsLower(type[i + 1])));
            if (startsWord)
            {
                words.Add(word.ToString());
                word.Clear();
            }

            word.Append(char.ToLowerInvariant(c));
        }

        words.Add(word.ToString());
        return words;
    }

    // The plural makes the head noun plural: the last word, or the word before "of".
    private static string[] Plurals(IReadOnlyList<string> words)
    {
        var of = words.ToList().IndexOf("of");
        var head = of > 0 ? of - 1 : words.Count - 1;
        return
        [
            .. PluralWords(words[head]).Select(plural =>
                string.Join(' ', words.Select((w, i) => i == head ? plural : w))),
        ];
    }

    private static string[] PluralWords(string word)
    {
        if (Irregular.TryGetValue(word, out var irregular))
        {
            return irregular;
        }

        if (word.EndsWith('s') || word.EndsWith('x') || word.EndsWith('z')
            || word.EndsWith("ch", StringComparison.Ordinal) || word.EndsWith("sh", StringComparison.Ordinal))
        {
            return [word + "es"];
        }

        if (word.Length > 1 && word.EndsWith('y') && !"aeiou".Contains(word[^2], StringComparison.Ordinal))
        {
            return [word[..^1] + "ies"];
        }

        return [word + "s"];
    }
}
