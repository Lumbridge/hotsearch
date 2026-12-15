using System.Collections.Frozen;
using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>
/// The words that the parser knows for one translator: resource names, parameter names, code systems and keywords.
/// Instances do not change after they are made, and are safe to share between threads.
/// </summary>
internal sealed class Vocabulary
{
    // Words that are never an unquoted value. A later clause family adds its keywords here.
    private static readonly string[] ReservedWords =
    [
        "and", "or", "not", "with", "without", "whose", "having", "for", "in", "on", "of", "the", "a", "an", "is", "are",
    ];

    private static readonly FrozenSet<string> Reserved = ReservedWords.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // The first words of clauses and of comparisons, which are never a unit after a number unless quoted. A later
    // clause family adds the words that start its clauses here.
    private static readonly string[] ClauseStartWords =
    [
        "with", "having", "who", "that", "whose", "named", "for", "born", "aged",
        "after", "before", "since", "from", "to", "up", "until", "on", "in", "about", "around", "approximately",
        "starting", "ending", "between", "over", "under", "at", "more", "greater", "less", "last", "this", "past", "next",
        "older", "younger", "today", "yesterday", "tomorrow", ">", ">=", "<", "<=",
    ];

    private static readonly FrozenSet<string> ClauseStarts = ClauseStartWords.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public Vocabulary(FhirDefinitions definitions, TranslatorOptions options)
    {
        Definitions = definitions;
        CodeSystems = new CodeSystems(options.ExtraCodeSystems);
        Resources = new ResourceNames(definitions.ResourceTypes);
        Parameters = new ParameterNames(definitions, CodeSystems);
    }

    /// <summary>The leading verbs, which are ignored.</summary>
    public static PhraseTable<string> Verbs { get; } = new([("find", "find"), ("show", "show"), ("get", "get"), ("list", "list"), ("search for", "search for")]);

    /// <summary>The words that can follow a leading verb, which are ignored.</summary>
    public static PhraseTable<string> VerbFillers { get; } = new([("me", "me"), ("all", "all"), ("the", "the")]);

    /// <summary>The definitions of the version, with any extra parameters.</summary>
    public FhirDefinitions Definitions { get; }

    /// <summary>The names of the resource types.</summary>
    public ResourceNames Resources { get; }

    /// <summary>The names of the parameters of each type.</summary>
    public ParameterNames Parameters { get; }

    /// <summary>The names of the code systems.</summary>
    public CodeSystems CodeSystems { get; }

    /// <summary>True for a word that is never an unquoted value, in any case.</summary>
    public static bool IsReserved(string word) => Reserved.Contains(word);

    /// <summary>True for a word that starts a clause or a comparison, in any case, so it is not a unit.</summary>
    public static bool IsClauseStart(string word) => ClauseStarts.Contains(word);
}

/// <summary>
/// Phrases of one or more words, each with a value. A phrase matches unquoted tokens, in any case. The words of a
/// phrase are separated by single spaces.
/// </summary>
/// <typeparam name="T">The value of a phrase.</typeparam>
internal sealed class PhraseTable<T>
{
    private readonly Dictionary<string, List<(string[] Words, T Value)>> _byFirstWord = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _phrases = [];

    public PhraseTable(IEnumerable<(string Phrase, T Value)> entries)
    {
        var seen = new HashSet<(string, T)>();
        foreach (var (phrase, value) in entries)
        {
            var words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !seen.Add((string.Join(' ', words).ToUpperInvariant(), value)))
            {
                continue;
            }

            if (!_byFirstWord.TryGetValue(words[0], out var list))
            {
                _byFirstWord[words[0]] = list = [];
            }

            list.Add((words, value));
            _phrases.Add(string.Join(' ', words));
        }
    }

    /// <summary>The phrases, for suggestions.</summary>
    public IReadOnlyList<string> Phrases => _phrases;

    /// <summary>Every phrase that starts at the position, with the position after it. Not only the longest.</summary>
    public IEnumerable<(T Value, int Next)> Match(IReadOnlyList<Token> tokens, int position)
    {
        if (position >= tokens.Count || tokens[position].Quoted
            || !_byFirstWord.TryGetValue(tokens[position].Text, out var candidates))
        {
            yield break;
        }

        foreach (var (words, value) in candidates)
        {
            if (position + words.Length > tokens.Count)
            {
                continue;
            }

            var all = true;
            for (var i = 1; i < words.Length && all; i++)
            {
                all = tokens[position + i].Is(words[i]);
            }

            if (all)
            {
                yield return (value, position + words.Length);
            }
        }
    }
}
