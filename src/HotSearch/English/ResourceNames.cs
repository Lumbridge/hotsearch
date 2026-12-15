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

    private readonly PhraseTable<string> _table;
    private readonly List<string> _spoken = [];
    private readonly Dictionary<string, string> _plural = new(StringComparer.Ordinal);

    public ResourceNames(IEnumerable<string> types)
    {
        var entries = new List<(string, string)>();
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
                entries.Add((plural, type));
                entries.Add((plural.Replace(" ", string.Empty, StringComparison.Ordinal), type));
            }
        }

        _table = new PhraseTable<string>(entries);
    }

    /// <summary>Every type name that starts at the position.</summary>
    public IEnumerable<(string Type, int Next)> Match(IReadOnlyList<Token> tokens, int position) => _table.Match(tokens, position);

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
