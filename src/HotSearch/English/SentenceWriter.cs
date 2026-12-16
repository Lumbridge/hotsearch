using System.Globalization;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>How plainly a part of a request is written. With none, it is written as a person would say it.</summary>
[Flags]
internal enum Explicit
{
    /// <summary>Everyday words, and nothing that the text does not need.</summary>
    None = 0,

    /// <summary>Quotes around each value that can have them.</summary>
    Quotes = 1,

    /// <summary>The code of each parameter, such as <c>value-quantity</c>, in place of an everyday word or phrase.</summary>
    Codes = 2,

    /// <summary>The URL of each code system in place of its name, as in <c>http://loinc.org|1234-5</c>.</summary>
    Systems = 4,

    /// <summary><c>via</c> and the parameter after each linked resource.</summary>
    Via = 8,

    /// <summary>Brackets around each linked resource and what is said about it.</summary>
    Brackets = 16,

    /// <summary><c>whose subject is a patient</c> in place of <c>for patients</c>.</summary>
    Whose = 32,

    /// <summary><c>referred to by an observation</c> in place of <c>with an observation</c>.</summary>
    ReferredTo = 64,

    /// <summary><c>raw "name=value"</c>.</summary>
    Raw = 128,
}

/// <summary>The words for one part of a request.</summary>
/// <param name="Text">The words, such as <c>with status final</c>.</param>
internal sealed record Phrase(string Text)
{
    /// <summary>True when it starts with <c>with</c>, which a phrase after another of that kind can leave out.</summary>
    public bool With { get; init; }

    /// <summary>True when it has several values with <c>or</c> between them.</summary>
    public bool HasOr { get; init; }

    /// <summary>True when it ends in a linked resource, so that a phrase after it could be about that.</summary>
    public bool Open { get; init; }

    /// <summary>True when another linked resource is inside the one it ends in.</summary>
    public bool Nested { get; init; }

    /// <summary>True for the phrase of a linked resource.</summary>
    public bool Linked { get; init; }
}

/// <summary>
/// Writes a request in English with the words of one translator. The nicest text comes first. Each text is read again, and one
/// that does not give the same request is made more explicit, one part at a time (R156). The conditions are in
/// SentenceWriter.Conditions.cs, their values in SentenceWriter.Values.cs, and includes and options in
/// SentenceWriter.Options.cs.
/// </summary>
/// <param name="vocabulary">The words of the translator.</param>
/// <param name="read">Translates a text: the request, or null when it does not give exactly one.</param>
internal sealed partial class SentenceWriter(Vocabulary vocabulary, Func<string, SearchRequest?> read)
{
    // The most characters to read again for one request. A longer request has no English that can be checked soon enough.
    private const int MostRead = 400_000;

    // The order in which forms are tried, for a part whose first form does not give the same request.
    private static readonly Explicit[] Levels =
    [
        Explicit.None,
        Explicit.Quotes,
        Explicit.Codes,
        Explicit.Systems,
        Explicit.Via,
        Explicit.Brackets,
        Explicit.Via | Explicit.Brackets,
        Explicit.ReferredTo | Explicit.Via,
        Explicit.ReferredTo | Explicit.Via | Explicit.Brackets,
        Explicit.Whose,
        Explicit.Whose | Explicit.Brackets,
        Explicit.Quotes | Explicit.Codes,
        Explicit.Codes | Explicit.Systems,
        Explicit.Quotes | Explicit.Codes | Explicit.Via | Explicit.Brackets,
        Explicit.Codes | Explicit.Systems | Explicit.Via | Explicit.Brackets,
        Explicit.Quotes | Explicit.Codes | Explicit.ReferredTo | Explicit.Via | Explicit.Brackets,
        Explicit.Codes | Explicit.Systems | Explicit.ReferredTo | Explicit.Via | Explicit.Brackets,
        Explicit.Quotes | Explicit.Codes | Explicit.Whose | Explicit.Brackets,
        Explicit.Codes | Explicit.Systems | Explicit.Whose | Explicit.Brackets,
    ];

    private readonly FhirDefinitions _definitions = vocabulary.Definitions;
    private int _read;

    private enum PartKind
    {
        Condition,
        Include,
        Option,
    }

    /// <summary>A part of the request that has words of its own.</summary>
    /// <param name="Kind">What it is.</param>
    /// <param name="Add">Adds it to a request.</param>
    /// <param name="Words">Its words at a level, or null when it has none there.</param>
    /// <param name="Split">The smaller parts that it can be said in, or one or none when it is not made of any.</param>
    private sealed record Part(PartKind Kind, Func<SearchRequest, SearchRequest> Add, Func<Explicit, Phrase?> Words, Func<IReadOnlyList<Part>> Split);

    /// <summary>The English for the request, or null when no text gives exactly this request.</summary>
    public string? Write(SearchRequest request)
    {
        request = Normal(request);
        if (Subject(request.Scope) is not { } subject)
        {
            return null;
        }

        var empty = request with { Criteria = [], Includes = [], Options = new ResultOptions() };
        var types = Types(request.Scope);
        var nodes = Nodes(types, request.Criteria);
        var options = OptionParts(request);

        // "how many female patients": the count and the first condition can be said around the subject.
        var start = (Text: subject, Request: empty, Nodes: nodes);
        if (nodes.Count > 0 && request.Scope is not AllTypesScope && Adjective(types, nodes[0]) is { } adjective)
        {
            start = ($"{adjective} {subject}", empty with { Criteria = [.. nodes[0].Criteria] }, [.. nodes.Skip(1)]);
        }

        var parts = start.Nodes.Select(n => ConditionPart(types, n)).Concat(options).ToList();
        if (request.Options.Summary == "count" && Whole("how many " + start.Text, parts.Where(p => !IsCount(p, empty)).ToList()) is { } counted && Same(counted, request))
        {
            return counted;
        }

        if (Whole(start.Text, parts) is { } whole && Same(whole, request))
        {
            return whole;
        }

        var plain = nodes.Select(n => ConditionPart(types, n)).Concat(options).ToList();
        return (parts.Count < plain.Count ? Pieces(start.Text, start.Request, parts, Explicit.None, raw: false) : null)
            ?? Pieces(subject, empty, plain, Explicit.None, raw: false)
            ?? Pieces(subject, empty, plain, Explicit.Brackets, raw: false)
            ?? Pieces(subject, empty, plain, Explicit.None, raw: true);
    }

    /// <summary>The English for the includes and options alone, with no <c>raw</c>; or null.</summary>
    public string? WriteOptions(SearchRequest request)
    {
        request = Normal(request);
        var parts = OptionParts(request);
        if (Subject(request.Scope) is not { } subject || parts.Count == 0)
        {
            return null;
        }

        var texts = new List<string>();
        foreach (var level in Levels)
        {
            if (Whole(string.Empty, parts, level) is { } text && !texts.Contains(text))
            {
                texts.Add(text);
                if (Same($"{subject}, {text.TrimStart(',', ' ')}", request))
                {
                    return text.TrimStart(',', ' ');
                }
            }
        }

        return null;
    }

    // Equal requests that the translator and the query reader write in one way only: eq is the same as no prefix, and a
    // count of 0 is the same as how many.
    private static SearchRequest Normal(SearchRequest request)
    {
        static SearchValue WithoutEq(SearchValue value) => value switch
        {
            OrderedValue { Prefix: Prefix.Eq } ordered => ordered with { Prefix = null },
            QuantityValue { Prefix: Prefix.Eq } quantity => quantity with { Prefix = null },
            CompositeValue composite => new CompositeValue([.. composite.Parts.Select(WithoutEq)]),
            _ => value,
        };

        return request with
        {
            Criteria = [.. request.Criteria.Select(c => c is ParameterCriterion p ? p with { Values = [.. p.Values.Select(WithoutEq)] } : c)],
            Options = request.Options is { Count: 0, Summary: null or "count" } options ? options with { Count = null, Summary = "count" } : request.Options,
        };
    }

    private static bool IsCount(Part part, SearchRequest empty) => part.Kind == PartKind.Option && part.Add(empty).Options == new ResultOptions { Summary = "count" };

    // True when the text gives exactly the request.
    private bool Same(string text, SearchRequest request)
    {
        _read += text.Length + 50;
        return _read <= MostRead && read(text) == request;
    }

    // The text with every part in the same way, or null when one has no words. It is not read yet.
    private static string? Whole(string start, IReadOnlyList<Part> parts, Explicit level = Explicit.None)
    {
        var text = start;
        Phrase? before = null;
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].Words(level) is not { } words)
            {
                return null;
            }

            text += Joined(parts[i].Kind, before, words, IsLast(parts, i))[0];
            before = words;
        }

        return text;
    }

    private static bool IsLast(IReadOnlyList<Part> parts, int index) => index + 1 == parts.Count || parts[index + 1].Kind != parts[index].Kind;

    // The text made one part at a time, each in the first form that gives the request so far. A part with no form of its own
    // is written as raw; with raw, any part can be.
    private string? Pieces(string start, SearchRequest empty, IReadOnlyList<Part> all, Explicit always, bool raw)
    {
        var (text, done) = (start, empty);
        Phrase? before = null;
        var parts = all.ToList();
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var next = part.Add(done);
            var found = Find(part, always, words => Joined(part.Kind, before, words, IsLast(parts, i)).Select(j => text + j), next);
            if (found is null && part.Split() is { Count: > 1 } smaller)
            {
                parts.RemoveAt(i);
                parts.InsertRange(i, smaller);
                i--;
                continue;
            }

            // Alone it has no form, or only not here.
            if (found is null && (raw || Find(part, always, words => Joined(part.Kind, null, words, true).Select(j => start + j), part.Add(empty)) is null)
                && RawWords(part) is { } rawWords)
            {
                found = Joined(part.Kind, before, rawWords, IsLast(parts, i)).Select(j => text + j).Where(t => Same(t, next)).Select(t => (t, rawWords)).FirstOrDefault();
            }

            if (found is not { Text: not null } right)
            {
                return null;
            }

            (text, done, before) = (right.Text, next, right.Words);
        }

        return text;
    }

    private (string Text, Phrase Words)? Find(Part part, Explicit always, Func<Phrase, IEnumerable<string>> texts, SearchRequest request)
    {
        var tried = new HashSet<string>(StringComparer.Ordinal);
        foreach (var level in Levels)
        {
            if (part.Words(level | always) is not { } words || !tried.Add(words.Text))
            {
                continue;
            }

            foreach (var text in texts(words))
            {
                if (Same(text, request))
                {
                    return (text, words);
                }

                if (_read > MostRead)
                {
                    return null;
                }
            }
        }

        return null;
    }

    // raw "name=value" for a part that is one parameter of the query.
    private Phrase? RawWords(Part part)
    {
        var alone = part.Add(new SearchRequest(_definitions.Version, new AllTypesScope([]), [], [], new ResultOptions()));
        return QueryWriter.Parameters(alone) is [var (name, value)] ? new Phrase($"raw {Quoted($"{name}={value}")}") : null;
    }

    // The ways to put a phrase after the one before it, the most natural first.
    private static List<string> Joined(PartKind kind, Phrase? before, Phrase words, bool last)
    {
        var text = words.Text;
        if (kind != PartKind.Condition)
        {
            var close = before is null && (text.StartsWith("sorted ", StringComparison.Ordinal) || text.StartsWith("including ", StringComparison.Ordinal) || text.StartsWith("raw ", StringComparison.Ordinal));
            return close ? [$" {text}", $", {text}"] : [$", {text}"];
        }

        if (before is null)
        {
            return [$" {text}", $", {text}"];
        }

        // "with an observation with code X and a final observation": the second is beside the first.
        var after = before.With && words.With ? text["with ".Length..] : text;
        if (before.Open)
        {
            return words.Linked && !before.Nested && before.With && words.With
                ? last ? [$" and {after}", $", and {text}", $", {text}"] : [$", {text}", $", and {text}"]
                : last ? [$", and {text}", $", {text}"] : [$", {text}", $", and {text}"];
        }

        if (before.HasOr)
        {
            return last ? [$", and {text}", $" and {text}", $", {text}"] : [$", {text}", $", and {text}"];
        }

        return last ? [$" and {after}", $" and {text}", $", and {text}", $", {text}"] : [$", {after}", $", {text}", $", and {text}"];
    }

    // The words for where the search runs, or null when there are none.
    private string? Subject(SearchScope scope) => scope switch
    {
        TypeScope type => vocabulary.Resources.Plural(type.ResourceType),
        AllTypesScope { Types: [] } => "everything",
        AllTypesScope { Types: [var type] } => $"everything of type {string.Join(' ', ResourceNames.Words(type))}",
        AllTypesScope all => List([.. all.Types.Select(vocabulary.Resources.Plural)], "and"),
        CompartmentScope c => $"{(c.ResourceType is null ? "everything" : vocabulary.Resources.Plural(c.ResourceType))} in the record of {string.Join(' ', ResourceNames.Words(c.Compartment))} {c.Id}",
        _ => null,
    };

    // The types that the conditions are about: every type when the scope names none.
    private IReadOnlyList<string> Types(SearchScope scope) =>
        SearchPaths.ScopeTypes(scope, _definitions) is { Count: > 0 } types ? types : _definitions.ResourceTypes;

    // "a", "a or b", "a, b or c".
    private static string List(List<string> items, string joiner) =>
        items.Count < 2 ? string.Concat(items) : $"{string.Join(", ", items.Take(items.Count - 1))} {joiner} {items[^1]}";

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
