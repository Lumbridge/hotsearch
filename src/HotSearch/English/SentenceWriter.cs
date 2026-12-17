using System.Globalization;
using System.Text;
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

    /// <summary>Brackets around the linked resource itself, and not around those inside it.</summary>
    Closed = 256,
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
/// Writes requests in English with the words of one translator. The nicest text comes first. Each text is read again, and one
/// that does not give the same request is made more explicit, one part at a time (R156). The requests are the readings of one
/// text, so what one needs is tried first for the next. The conditions are in SentenceWriter.Conditions.cs, their values in
/// SentenceWriter.Values.cs, and includes and options in SentenceWriter.Options.cs. Breakdowns are in
/// SentenceWriter.Breakdowns.cs.
/// </summary>
/// <param name="vocabulary">The words of the translator.</param>
/// <param name="texts">Translates each text back.</param>
internal sealed partial class SentenceWriter(Vocabulary vocabulary, ReadBacks texts)
{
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

    // The forms with everything said that can be, for a request that the steps above take too long for.
    private static readonly Explicit[] Plainest =
    [
        Explicit.Via | Explicit.Brackets,
        Explicit.Whose | Explicit.Via | Explicit.Brackets,
        Explicit.Quotes | Explicit.Codes | Explicit.Whose | Explicit.Via | Explicit.Brackets,
        Explicit.Codes | Explicit.Systems | Explicit.Whose | Explicit.Via | Explicit.Brackets,
    ];

    // After so many texts for one request, what one part needs is also tried first for the next that is alike.
    private const int ManyTexts = 40;

    private readonly FhirDefinitions _definitions = vocabulary.Definitions;

    // The form that a part needed, by its nicest words; and by what it is about, with the request that it was in.
    private readonly Dictionary<string, Explicit> _needed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Explicit Form, int Request)> _neededAbout = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Type, string Node), bool> _canHave = [];
    private int _textsBefore;
    private int _request;

    private enum PartKind
    {
        Condition,
        Include,
        Option,
        Breakdown,
    }

    /// <summary>A part of the request that has words of its own.</summary>
    /// <param name="Kind">What it is.</param>
    /// <param name="Add">Adds it to a request.</param>
    /// <param name="Words">Its words at a level, or null when it has none there.</param>
    /// <param name="Split">The smaller parts that it can be said in, or one or none when it is not made of any.</param>
    private sealed record Part(PartKind Kind, Func<SearchRequest, SearchRequest> Add, Func<Explicit, Phrase?> Words, Func<IReadOnlyList<Part>> Split)
    {
        /// <summary>The condition, or null for an include or an option.</summary>
        public Node? Node { get; init; }
    }

    /// <summary>The English for each request, or null for one that no text gives exactly, or when there is no work left.</summary>
    public IEnumerable<string?> WriteAll(IReadOnlyList<SearchRequest> requests)
    {
        for (var i = 0; i < requests.Count; i++)
        {
            // The first ones take the most, since they find the forms for the others. What one does not use is there for the
            // others, and a share is kept for the last forms of this one.
            _request = i;
            texts.Share(((requests.Count - i) / 4) + 2);
            yield return Write(requests[i]);
        }
    }

    /// <summary>The English for the request, or null when no text gives exactly this request.</summary>
    public string? Write(SearchRequest request)
    {
        _textsBefore = texts.Count;
        request = Normal(request);
        if (Subject(request.Scope) is not { } subject)
        {
            return null;
        }

        // A breakdown's measures come before the subject, as in "how many patients by gender". Its groups are an option.
        var lead = (Words: string.Empty, Options: new ResultOptions());
        if (request.Options.Breakdown is { } breakdown)
        {
            if (Lead(request, breakdown, subject) is not { } measures)
            {
                return null;
            }

            lead = measures;
        }

        var empty = request with { Criteria = [], Includes = [], Options = lead.Options };
        var types = Types(request.Scope);
        var nodes = Nodes(types, request.Criteria);
        var options = OptionParts(request);

        // "how many female patients": the count and the first condition can be said around the subject.
        var start = (Text: lead.Words + subject, Request: empty, Nodes: nodes);
        if (nodes.Count > 0 && request.Scope is not AllTypesScope && Adjective(types, nodes[0]) is { } adjective)
        {
            start = ($"{lead.Words}{adjective} {subject}", empty with { Criteria = [.. nodes[0].Criteria] }, [.. nodes.Skip(1)]);
        }

        // From here the subject has the measures before it.
        subject = lead.Words + subject;

        var parts = start.Nodes.Select(n => ConditionPart(types, n)).Concat(options).ToList();
        if (request.Options.Summary == "count" && Whole("how many " + start.Text, parts.Where(p => !IsCount(p, empty)).ToList()) is { } counted && Same(counted, request))
        {
            return counted;
        }

        if (Whole(start.Text, parts) is { } whole)
        {
            if (whole.Length > texts.MaxLength)
            {
                // The plainer forms are longer still.
                return null;
            }

            // With little work left, the forms that the other requests needed are tried at once.
            var isUnlikely = texts.IsScarce && parts.Exists(p => FirstForm(p, Explicit.None) != Explicit.None);
            if (!isUnlikely && Same(whole, request))
            {
                return whole;
            }
        }

        var plain = nodes.Select(n => ConditionPart(types, n)).Concat(options).ToList();
        return (parts.Count < plain.Count ? Pieces(start.Text, start.Request, parts, Explicit.None, raw: false) : null)
            ?? Pieces(subject, empty, plain, Explicit.None, raw: false)
            ?? Pieces(subject, empty, plain, Explicit.Brackets, raw: false)
            ?? Pieces(subject, empty, plain, Explicit.None, raw: true)
            ?? Plain(subject, request, plain);
    }

    // The whole text in each of the plainest forms, with the work that the steps before could not use.
    private string? Plain(string subject, SearchRequest request, List<Part> parts)
    {
        texts.Share(1);
        foreach (var level in Plainest)
        {
            var forms = parts.ConvertAll(p => p.Words(level) is null ? Explicit.Raw : level);
            if (Text(subject, parts, forms, parts.Count) is { } text && Same(text, request))
            {
                return text;
            }
        }

        return null;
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

        var tried = new List<string>();
        foreach (var level in Levels)
        {
            if (Whole(string.Empty, parts, level) is { } text && !tried.Contains(text))
            {
                tried.Add(text);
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
    private bool Same(string text, SearchRequest request) => texts.Gives(text, request);

    // The text with every part in the same way, or null when one has no words. It is not read yet.
    private string? Whole(string start, IReadOnlyList<Part> parts, Explicit level = Explicit.None) =>
        Text(start, parts, [.. parts.Select(_ => level)], parts.Count);

    // The text of the first parts, each in its form, or null when one has no words in it.
    private string? Text(string start, IReadOnlyList<Part> parts, List<Explicit> forms, int count, List<int>? joiners = null)
    {
        var text = new StringBuilder(start);
        Phrase? before = null;
        for (var i = 0; i < count; i++)
        {
            var joiner = joiners?[i] ?? 0;
            if (Words(parts, i, forms[i]) is not { } words || Joined(parts[i].Kind, before, words, IsLast(parts, i)) is not { } ways || ways.Count <= joiner)
            {
                return null;
            }

            text.Append(ways[joiner]);
            before = words;
            if (text.Length > texts.MaxLength)
            {
                break;
            }
        }

        return text.ToString();
    }

    private static bool IsLast(IReadOnlyList<Part> parts, int index) => index + 1 == parts.Count || parts[index + 1].Kind != parts[index].Kind;

    // The words of a part where it is. What is said about a linked resource is in brackets when the next condition could be said
    // about it too, since a comma alone does not say whose it is. "with a ... and a ..." names two beside each other.
    private Phrase? Words(IReadOnlyList<Part> parts, int index, Explicit level)
    {
        if (level.HasFlag(Explicit.Raw))
        {
            return RawWords(parts[index]);
        }

        var words = parts[index].Words(level);
        return words is { Linked: true, Open: true } && parts[index].Node is Link link && index + 1 < parts.Count && parts[index + 1] is { Node: { } next } after
            && !(IsLast(parts, index + 1) && !words.Nested && words.With && after.Words(Explicit.None) is { With: true, Linked: true })
            && CouldBeAbout(link, next)
            ? parts[index].Words(level | Explicit.Closed)
            : words;
    }

    // The form to try first: what a part with the same words needed, else the nicest that there is.
    private Explicit FirstForm(Part part, Explicit always)
    {
        var words = part.Words(Explicit.None);
        if (words is not null && _needed.TryGetValue(words.Text, out var needed))
        {
            return needed == Explicit.Raw ? needed : needed | always;
        }

        if (About(part) is { } about && _neededAbout.TryGetValue(about, out var alike) && (alike.Request < _request || texts.Count - _textsBefore > ManyTexts))
        {
            return alike.Form == Explicit.Raw ? alike.Form : alike.Form | always;
        }

        if (words is not null)
        {
            return always;
        }

        foreach (var level in Levels)
        {
            if (part.Words(level | always) is not null)
            {
                return level | always;
            }
        }

        return Explicit.Raw;
    }

    private void Remember(Part part, Explicit form)
    {
        if (part.Words(Explicit.None) is { } nicest)
        {
            _needed[nicest.Text] = form;
        }

        if (About(part) is { } about)
        {
            _neededAbout[about] = (form, _request);
        }
    }

    // The links of a condition, or its parameter when it has none, without the values; or null for an include or an option.
    private static string? About(Part part) => part.Node switch
    {
        Link link => string.Join('&', link.Criteria.OfType<ParameterCriterion>().Select(c => string.Join('.', c.Steps)).Distinct()),
        { } node => string.Join('&', node.Criteria.Select(c => c is ParameterCriterion p ? $"{p.Code}:{p.Modifier}" : c.GetType().Name)),
        _ => null,
    };

    // The text with each part in the first form that gives the request so far. The whole text is tried first; when it is not
    // right, the first part that is wrong is found by halving, and gets another form. A part with no form of its own is written
    // as raw; with raw, any part can be.
    private string? Pieces(string start, SearchRequest empty, IReadOnlyList<Part> all, Explicit always, bool raw)
    {
        var parts = all.ToList();
        var forms = parts.ConvertAll(p => FirstForm(p, always));
        var joiners = parts.ConvertAll(_ => 0);
        var right = 0;

        // In a long text, what one part needs is used for the next ones that are alike.
        void UseForOthers(int part)
        {
            if (texts.Count - _textsBefore > ManyTexts && About(parts[part]) is { } about)
            {
                for (var i = part + 1; i < parts.Count; i++)
                {
                    (forms[i], joiners[i]) = About(parts[i]) == about ? (forms[part], joiners[part]) : (forms[i], joiners[i]);
                }
            }
        }

        var requests = new List<SearchRequest> { empty };
        while (!texts.IsGone)
        {
            while (requests.Count <= parts.Count)
            {
                requests.Add(parts[requests.Count - 1].Add(requests[^1]));
            }

            bool IsRight(int count) => Text(start, parts, forms, count, joiners) is { } text && Same(text, requests[count]);
            if (IsRight(parts.Count))
            {
                return Text(start, parts, forms, parts.Count, joiners);
            }

            if (right == parts.Count)
            {
                return null;
            }

            for (var wrong = parts.Count; wrong - right > 1;)
            {
                var middle = (right + wrong) / 2;
                (right, wrong) = IsRight(middle) ? (middle, wrong) : (right, middle);
            }

            if (Text(start, parts, forms, right, joiners) is not { } text)
            {
                return null;
            }

            var before = right == 0 ? null : Words(parts, right - 1, forms[right - 1]);
            if (Find(parts, right, text, before, always, requests[right + 1]) is { } found)
            {
                (forms[right], joiners[right]) = found;
                Remember(parts[right], found.Form);
                UseForOthers(right);
                right++;
                continue;
            }

            if (parts[right].Split() is { Count: > 1 } smaller)
            {
                requests.RemoveRange(right + 1, requests.Count - right - 1);
                parts.RemoveAt(right);
                forms.RemoveAt(right);
                joiners.RemoveAt(right);
                parts.InsertRange(right, smaller);
                forms.InsertRange(right, smaller.Select(p => FirstForm(p, always)));
                joiners.InsertRange(right, smaller.Select(_ => 0));
                continue;
            }

            // Alone it has no form, or only not here.
            var never = Find([parts[right]], 0, start, null, always, parts[right].Add(empty)) is null;
            if ((never || raw) && Try(parts, right, text, before, Explicit.Raw, requests[right + 1]) is { } joiner)
            {
                (forms[right], joiners[right]) = (Explicit.Raw, joiner);
                if (never && parts[right].Kind == PartKind.Condition)
                {
                    Remember(parts[right], Explicit.Raw);
                    UseForOthers(right);
                }

                right++;
                continue;
            }

            return null;
        }

        return null;
    }

    // The first form of a part after the text so far, and the way to join it, that give the request; or null.
    private (Explicit Form, int Joiner)? Find(IReadOnlyList<Part> parts, int index, string text, Phrase? before, Explicit always, SearchRequest request)
    {
        // Of several things about a linked resource, or about one inside it, the last could be about the subject too.
        IEnumerable<Explicit> levels = parts[index].Node is Link link && (link.Inner.Count > 1 || link.Inner.Any(n => n is Link))
            ? [Explicit.None, Explicit.Closed, .. Levels.Skip(1)]
            : Levels;
        foreach (var level in levels)
        {
            if (Try(parts, index, text, before, level | always, request) is { } joiner)
            {
                return (level | always, joiner);
            }
        }

        return null;
    }

    private int? Try(IReadOnlyList<Part> parts, int index, string text, Phrase? before, Explicit form, SearchRequest request)
    {
        if (Words(parts, index, form) is not { } words)
        {
            return null;
        }

        var found = Joined(parts[index].Kind, before, words, IsLast(parts, index)).FindIndex(j => Same(text + j, request));
        return found < 0 ? null : found;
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

        // "how many patients named Smith by gender": the groups follow with no comma.
        if (kind == PartKind.Breakdown)
        {
            return [$" {text}"];
        }

        if (kind != PartKind.Condition)
        {
            var close = before is null && (text.StartsWith("sorted ", StringComparison.Ordinal) || text.StartsWith("including ", StringComparison.Ordinal) || text.StartsWith("raw ", StringComparison.Ordinal));
            return close ? [$" {text}", $", {text}"] : [$", {text}"];
        }

        if (before is null)
        {
            return [$" {text}"];
        }

        // "with an observation with code X and a final observation": the second is beside the first. After a resource inside
        // another, "with" is needed again.
        var after = before.With && words.With && !(before.Nested && words.Linked) ? text["with ".Length..] : text;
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

        return last ? [$" and {after}", $" and {text}", $", and {text}", $", {text}"]
            : before.Linked && !words.Linked ? [$", {text}", $", and {text}"]
            : [$", {after}", $", {text}", $", and {text}"];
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
