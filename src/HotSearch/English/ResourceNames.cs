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
    ];

    private readonly PhraseTable<string> _table;
    private readonly PhraseTable<string> _plurals;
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
    }

    /// <summary>Every type name that starts at the position.</summary>
    public IEnumerable<(string Type, int Next)> Match(IReadOnlyList<Token> tokens, int position) => _table.Match(tokens, position);

    /// <summary>Every plural type name that starts at the position, such as <c>diagnostic reports</c>.</summary>
    public IEnumerable<(string Type, int Next)> MatchPlural(IReadOnlyList<Token> tokens, int position) => _plurals.Match(tokens, position);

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
