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
        "with", "without", "having", "who", "that", "whose", "named", "for", "born", "aged", "nor",
        "after", "before", "since", "from", "to", "up", "until", "on", "in", "about", "around", "approximately",
        "starting", "ending", "between", "over", "under", "below", "above", "at", "more", "greater", "less", "last", "this", "past", "next",
        "older", "younger", "today", "yesterday", "tomorrow", ">", ">=", "<", "<=",
        "via", "referred",

        // Scopes and common parameters (Task 11).
        "updated", "tagged", "conforming", "mentioning", "using", "within", "near", "raw",

        // Includes and result options.
        "including", "include", "then", "sorted", "sort", "ordered", "order", "by", "newest", "oldest", "latest",
        "earliest", "most", "least", "recently", "first", "page", "pages", "only", "returning", "return", "showing",
        "summary", "summaries", "narrative", "as", "indented", "pretty", "how", "count", "number", "no", "exact",
        "accurate", "estimated", "contained", "repeatedly",

        // Everyday clauses (R254, R257, R258). Words that are also names, such as given, or common values are not here.
        "which", "died", "belonging", "recorded", "performed", "administered", "prescribed", "issued", "authored", "taken", "written",

        // "or" between conditions, and filters (Task 12).
        "either", "neither", "matching",
    ];

    private static readonly FrozenSet<string> ClauseStarts = ClauseStartWords.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Fixed codes that are everyday words with another meaning before a noun (R84): "other patients" are not
    // gender=other, and "home patients" are not address-use=home. Before a noun they are an error that suggests the
    // full form, such as "patients with gender other". "extension structure definitions" are definitions of
    // extensions, not ext-context=extension; "empty subscriptions" and "ok message headers" say something else too. A
    // code with no letter, such as 0 or 4.0.1, or of one character, is never an adjective either.
    private static readonly string[] NotAdjectiveWords =
    [
        "all", "any", "new", "other", "unknown", "current", "old", "home", "work", "temp", "billing", "example", "special",
        "status", "type", "system", "instance", "exclude", "extension", "element", "empty", "ok",
    ];

    private static readonly FrozenSet<string> NotAdjectives = NotAdjectiveWords.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Common units of letters only, which an unquoted word after a number may be (R49). A unit with any other
    // character, such as mg/dL or %, a quoted unit, a joined unit such as 5mg, and a unit after a code system name need
    // not be here.
    private static readonly string[] UnitWords =
    [
        // Mass.
        "g", "mg", "mcg", "ug", "µg", "ng", "pg", "kg", "lb", "lbs", "oz", "st",
        "gram", "grams", "milligram", "milligrams", "microgram", "micrograms", "nanogram", "nanograms",
        "kilogram", "kilograms", "pound", "pounds", "ounce", "ounces", "stone",

        // Volume.
        "l", "ml", "dl", "cl", "ul", "µl", "fl",
        "litre", "litres", "liter", "liters", "millilitre", "millilitres", "milliliter", "milliliters",
        "decilitre", "decilitres", "deciliter", "deciliters", "microlitre", "microlitres", "microliter", "microliters",

        // Amount.
        "mol", "mmol", "umol", "µmol", "nmol", "pmol", "eq", "meq", "osm", "mosm",
        "mole", "moles", "millimole", "millimoles", "micromole", "micromoles", "nanomole", "nanomoles",

        // Length.
        "m", "cm", "mm", "km", "um", "µm", "nm", "ft",
        "metre", "metres", "meter", "meters", "centimetre", "centimetres", "centimeter", "centimeters",
        "millimetre", "millimetres", "millimeter", "millimeters", "kilometre", "kilometres", "kilometer", "kilometers",
        "inch", "inches", "foot", "feet",

        // Pressure.
        "mmhg", "kpa", "pa", "bar", "mbar", "atm",

        // Temperature.
        "cel", "degc", "degf", "k", "celsius", "centigrade", "fahrenheit", "kelvin",

        // Rate and frequency.
        "bpm", "rpm", "hz",

        // Time.
        "s", "sec", "secs", "second", "seconds", "min", "mins", "minute", "minutes", "h", "hr", "hrs", "hour", "hours",
        "d", "day", "days", "wk", "wks", "week", "weeks", "mo", "mos", "month", "months", "y", "yr", "yrs", "year", "years",

        // Energy.
        "cal", "kcal", "j", "kj", "calorie", "calories", "kilocalorie", "kilocalories", "joule", "joules",

        // Others.
        "percent", "pct", "iu", "kiu", "miu", "u", "ku", "mu", "unit", "units", "kat", "katal",
    ];

    private static readonly FrozenSet<string> Units = UnitWords.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly Lazy<FrozenSet<string>> _parameterCodes;

    public Vocabulary(FhirDefinitions definitions, TranslatorOptions options)
    {
        _parameterCodes = new Lazy<FrozenSet<string>>(() =>
            definitions.ResourceTypes.SelectMany(definitions.ParametersFor).Select(p => p.Code).ToFrozenSet(StringComparer.OrdinalIgnoreCase));
        Definitions = definitions;
        CodeSystems = new CodeSystems(options.ExtraCodeSystems);
        Resources = new ResourceNames(definitions.ResourceTypes);
        Parameters = new ParameterNames(definitions, CodeSystems);
    }

    /// <summary>The leading verbs, which are ignored.</summary>
    public static PhraseTable<string> Verbs { get; } = new([("find", "find"), ("show", "show"), ("get", "get"), ("list", "list"), ("search for", "search for"), ("give", "give"), ("fetch", "fetch"), ("look for", "look for")]);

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

    /// <summary>True for the code of a parameter of any type, in any case.</summary>
    public bool IsParameterCode(string word) => _parameterCodes.Value.Contains(word);

    /// <summary>True for a word that is never an unquoted value, in any case.</summary>
    public static bool IsReserved(string word) => Reserved.Contains(word);

    /// <summary>
    /// True for a fixed code or a boolean parameter name that is not read as an adjective before a noun (R84): an
    /// everyday word with another meaning, such as other, a code with no letter, or a code of one character.
    /// </summary>
    public static bool IsNotAdjective(string code) =>
        NotAdjectives.Contains(code) || code.Length == 1 || !code.Any(char.IsLetter);

    /// <summary>True for a word that starts a clause or a comparison, in any case, so it is not a unit.</summary>
    public static bool IsClauseStart(string word) => ClauseStarts.Contains(word);

    /// <summary>
    /// True for an unquoted word after a number that is a unit by itself (R49): a word with a character that is not a
    /// letter, such as mg/dL or %, or a common unit such as mg, mmHg or years, in any case.
    /// </summary>
    public static bool IsUnitWord(string word) => word.Length > 0 && (!word.All(char.IsLetter) || Units.Contains(word));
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
