using System.Runtime.CompilerServices;
using System.Text;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>
/// Keeps the conditions that the text puts on one record together (design rule 4). FHIR checks each <c>_has</c> and
/// each chain alone, so two conditions on one noun reached through either can match two different records; and two
/// conditions about an element that repeats, such as a component, can match two elements of one record. A composite
/// parameter whose components are those conditions says the same record or element; where none fits, a warning says
/// what else the query finds. Runs on each complete reading, before the validator.
/// </summary>
internal static class RecordGrouping
{
    private const string QueryNote = " The suggestion is a query and not English:";

    /// <summary>The most values that one composite made from parts with lists can have.</summary>
    public const int MaxCombinations = 16;

    private static readonly ConditionalWeakTable<FhirDefinitions, CompositeTable> Tables = new();

    /// <summary>
    /// The draft with a composite for each set of conditions on one noun that one fits (R139, R170), a warning for each
    /// record whose conditions can still match different records (R137, R171, R172), and a warning for each element whose
    /// conditions can match different repeats of it (R170).
    /// </summary>
    /// <param name="draft">A complete reading.</param>
    /// <param name="vocabulary">The words of the translator, with its definitions.</param>
    /// <param name="tokens">The tokens of the text, for the position of a warning.</param>
    public static Draft Group(Draft draft, Vocabulary vocabulary, IReadOnlyList<Token> tokens)
    {
        if (Chain<ParsedCriterion>.CountOf(draft.Criteria) < 2 && draft.Criteria?.Head.Conditions is null)
        {
            return draft;
        }

        var definitions = vocabulary.Definitions;
        var table = Tables.GetValue(definitions, d => new CompositeTable(d));
        var repeats = new Dictionary<Noun, bool>(ReferenceEqualityComparer.Instance);
        bool Repeats(Noun noun)
        {
            if (!repeats.TryGetValue(noun, out var value))
            {
                value = PathRepeats(noun, definitions);
                repeats[noun] = value;
            }

            return value;
        }

        var before = draft.CriteriaInOrder();
        var same = SameRecords(before);
        var taken = new HashSet<int>();
        var criteria = Combine(before, table, Repeats, taken);
        var grouped = ReferenceEquals(criteria, before) ? draft : draft with { Criteria = ToChain(criteria) };
        var subject = draft.Noun;
        while (subject.Parent is { } parent)
        {
            subject = parent;
        }

        foreach (var warning in RecordWarnings(criteria, same, subject, vocabulary, tokens, Repeats, c => OneRecord(draft, criteria, c, subject, vocabulary)))
        {
            grouped = grouped.Add(warning);
        }

        // In a filter too, each test can match another repeat of an element: those that must match together are checked with
        // the conditions outside the filter.
        var outside = before.Where(c => c.Conditions is null).ToList();
        var inFilters = before.SelectMany(c => c.Conditions?.Groups(around: true) ?? [])
            .SelectMany(g => ElementWarnings([.. outside, .. g], same, [], table, outside.Count));
        foreach (var warning in ElementWarnings(before, same, taken, table).Concat(inFilters))
        {
            grouped = grouped.Add(warning);
        }

        return grouped;
    }

    /// <summary>
    /// True when FHIR can pick another record for each condition on the noun: the path from the subject to it has a
    /// <c>_has</c>, or a chain whose parameter can have several values.
    /// </summary>
    internal static bool PathRepeats(Noun noun, FhirDefinitions definitions)
    {
        for (var at = noun; at.Parent is { } parent; at = parent)
        {
            if (LinkRepeats(at, definitions))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when a record can be linked to several of the noun: by a <c>_has</c>, or a parameter that can have several values.
    /// </summary>
    internal static bool LinkRepeats(Noun noun, FhirDefinitions definitions)
    {
        if (noun.Reverse || noun.Link is not { } link || noun.Parent is not { } parent)
        {
            return true;
        }

        // The link's own definition for each type of the noun it is on; one that repeats is enough.
        var found = parent.Types.Select(t => definitions.Find(t, link.Code)).OfType<ParameterDefinition>().ToList();
        return found.Count == 0 ? link.Repeats : found.Any(p => p.Repeats);
    }

    // The criteria with the conditions that a composite says replaced by it, the same list when nothing changes. The
    // indices of the conditions that a composite took are added to taken.
    private static IReadOnlyList<ParsedCriterion> Combine(
        IReadOnlyList<ParsedCriterion> criteria, CompositeTable table, Func<Noun, bool> repeats, HashSet<int> taken)
    {
        var replaced = new Dictionary<int, ParsedCriterion>();
        var removed = new HashSet<int>();
        var nouns = criteria.Select(c => c.Noun).Distinct(ReferenceEqualityComparer.Instance).Cast<Noun>().ToList();
        foreach (var noun in nouns)
        {
            if (noun.AllTypes || noun.Types.Count == 0)
            {
                continue;
            }

            // Raw is not a part of a composite, and does not keep the other conditions from being one.
            var on = On(criteria, [noun]).FindAll(i => !criteria[i].Raw);
            if (on.Count < 2)
            {
                continue;
            }

            // On a record that cannot repeat, two conditions can still match two elements of one that can, such as two
            // components of an observation. Only a composite about such an element says more there (R139).
            var anyRecord = noun.Parent is not null && repeats(noun);
            var composites = table.Shared(noun.Types);
            var fits = new List<Fit>();
            foreach (var composite in composites)
            {
                if ((anyRecord || composite.Repeats) && Runs(composite, on, criteria) is { } runs)
                {
                    fits.Add(new Fit(composite, runs));
                }
            }

            foreach (var fit in Chosen(fits))
            {
                var made = fit.Runs.Select(run => Composite(fit.Composite, run, noun, criteria)).ToList();
                if (made.Any(m => m is null))
                {
                    continue;
                }

                for (var r = 0; r < fit.Runs.Count; r++)
                {
                    var first = fit.Runs[r].Min();
                    replaced[first] = made[r]!;
                    removed.UnionWith(fit.Runs[r].Where(i => i != first));
                    taken.UnionWith(fit.Runs[r]);
                }
            }
        }

        if (replaced.Count == 0)
        {
            return criteria;
        }

        var result = new List<ParsedCriterion>();
        for (var i = 0; i < criteria.Count; i++)
        {
            if (replaced.TryGetValue(i, out var made))
            {
                result.Add(made);
            }
            else if (!removed.Contains(i))
            {
                result.Add(criteria[i]);
            }
        }

        return result;
    }

    // The runs of conditions that the composite says, each with the index of the condition for each component in the
    // order of the components; or null. A composite about the record itself needs each component once: the same
    // component twice has no composite that says it. One about an element that repeats can have its components given
    // again, each time in the same order, and each run is one element (R170). Every part must be one that a composite
    // can hold.
    private static List<int[]>? Runs(SharedComposite composite, List<int> on, IReadOnlyList<ParsedCriterion> criteria)
    {
        var size = composite.Components.Count;
        var about = on.Where(i => composite.Components.Contains(Code(criteria[i]), StringComparer.Ordinal)).ToList();
        if (about.Count == 0 || about.Count % size != 0 || (!composite.Repeats && about.Count != size))
        {
            return null;
        }

        var order = about.Take(size).Select(i => Code(criteria[i])).ToList();
        if (order.Distinct(StringComparer.Ordinal).Count() != size)
        {
            return null;
        }

        var runs = new List<int[]>();
        for (var start = 0; start < about.Count; start += size)
        {
            var run = new int[size];
            for (var k = 0; k < size; k++)
            {
                var index = about[start + k];
                if (Code(criteria[index]) != order[k] || !Holdable(criteria[index]))
                {
                    return null;
                }

                run[IndexOf(composite.Components, order[k])] = index;
            }

            runs.Add(run);
        }

        return runs;
    }

    // The conditions on the nouns themselves, with their own paths. An existence condition such as "with an
    // organization" has the path of the noun around it, so it is not one of them.
    private static List<int> On(IReadOnlyList<ParsedCriterion> criteria, IReadOnlyCollection<Noun> nouns) =>
        [.. Enumerable.Range(0, criteria.Count).Where(i =>
            nouns.Contains(criteria[i].Noun, ReferenceEqualityComparer.Instance)
            && criteria[i].Criterion is ParameterCriterion p && p.Steps.Equals(criteria[i].Noun.Steps))];

    private static int IndexOf(IReadOnlyList<string> codes, string code)
    {
        for (var i = 0; i < codes.Count; i++)
        {
            if (codes[i] == code)
            {
                return i;
            }
        }

        return -1;
    }

    private static string Code(ParsedCriterion parsed) => ((ParameterCriterion)parsed.Criterion).Code;

    // A condition that can be a part of a composite: not from raw, no modifier, no "not", and values that a part can be.
    private static bool Holdable(ParsedCriterion parsed) =>
        !parsed.Raw
        && parsed.Criterion is ParameterCriterion { Modifier: null } criterion
        && criterion.Values.Count > 0
        && criterion.Values.All(v => v switch
        {
            TokenValue token => token.Code is not null || token.System is not null,
            OrderedValue ordered => ordered.Prefix != Prefix.Ne,
            QuantityValue quantity => quantity.Prefix != Prefix.Ne,
            TextValue or ReferenceValue => true,
            _ => false,
        });

    // The fits to use. Where two share a condition, the one with more components; where neither has more, the one about
    // the element itself, if only one is; else neither (R139).
    private static IEnumerable<Fit> Chosen(List<Fit> fits)
    {
        foreach (var fit in fits)
        {
            var overlapping = fits.Where(f => !ReferenceEquals(f, fit) && f.Parts.Intersect(fit.Parts).Any()).ToList();
            var size = fit.Composite.Components.Count;
            if (overlapping.Any(f => f.Composite.Components.Count > size))
            {
                continue;
            }

            var tied = overlapping.Where(f => f.Composite.Components.Count == size).ToList();
            if (tied.Count == 0 || (fit.Composite.AboutElement && tied.All(f => !f.Composite.AboutElement)))
            {
                yield return fit;
            }
        }
    }

    // The composite criterion of one run, with every combination of the values of its parts; or null past the limit.
    private static ParsedCriterion? Composite(SharedComposite composite, int[] run, Noun noun, IReadOnlyList<ParsedCriterion> criteria)
    {
        var parts = run.Select(i => (ParameterCriterion)criteria[i].Criterion).ToList();
        long combinations = 1;
        foreach (var part in parts)
        {
            combinations *= part.Values.Count;
            if (combinations > MaxCombinations)
            {
                return null;
            }
        }

        IEnumerable<IEnumerable<SearchValue>> product = [[]];
        foreach (var part in parts)
        {
            var values = part.Values;
            product = product.SelectMany(_ => values, (done, value) => done.Append(value)).ToList();
        }

        var start = run.Min(i => criteria[i].Start);
        var end = run.Max(i => criteria[i].Start + criteria[i].Length);
        var criterion = new ParameterCriterion(
            parts[0].Steps, composite.Code, null, [.. product.Select(p => (SearchValue)new CompositeValue([.. p]))]);
        return new ParsedCriterion(criterion, start, end - start, noun);
    }

    // R170: for each element that repeats and that a composite of a record is about, a warning when two or more
    // conditions on the record are about it and a composite did not take them all. A record here is all the nouns that
    // are one record (R171, R178), and the element is known from every composite about it, also those left out as
    // composites. Conditions that all use one parameter mean as many elements, as the query does: no warning (R179).
    // Only those with a condition from an index on are given.
    private static IEnumerable<Message> ElementWarnings(
        IReadOnlyList<ParsedCriterion> criteria, Dictionary<Noun, Noun> same, HashSet<int> taken, CompositeTable table, int from = 0)
    {
        var records = criteria.Select(c => c.Noun).Distinct(ReferenceEqualityComparer.Instance).Cast<Noun>()
            .Where(n => !n.AllTypes && n.Types.Count > 0)
            .GroupBy(n => same[n], ReferenceEqualityComparer.Instance)
            .OrderBy(g => ((Noun)g.Key!).Id);
        foreach (var record in records)
        {
            var nouns = record.ToList();
            var on = On(criteria, nouns);
            if (on.Count < 2)
            {
                continue;
            }

            var types = nouns.SelectMany(n => n.Types).Distinct(StringComparer.Ordinal).ToList();
            var byElement = new Dictionary<string, (RepeatingElement Element, SortedSet<int> Conditions)>(StringComparer.Ordinal);
            foreach (var element in table.Elements(types))
            {
                var about = on.Where(i => element.Parameters.Contains(Code(criteria[i]), StringComparer.Ordinal)).ToList();
                if (about.Count >= 2 && !about.All(i => taken.Contains(i) || (criteria[i].Raw && about.Exists(taken.Contains))))
                {
                    if (!byElement.TryGetValue(element.Element, out var found))
                    {
                        byElement[element.Element] = found = (element, []);
                    }

                    found.Conditions.UnionWith(about);
                }
            }

            foreach (var (element, indices) in byElement.Values)
            {
                var conditions = indices.Select(i => criteria[i]).ToList();
                var names = conditions.Select(Code).ToList();
                if (indices.Max >= from && names.Distinct(StringComparer.Ordinal).Count() >= 2)
                {
                    yield return ElementWarning((Noun)record.Key!, types, element, conditions, names);
                }
            }
        }
    }

    // R170: the conditions can match different repeats of the element in one record. At the conditions, which the
    // subject has no noun phrase for. Names two different parameters, and never a value.
    private static Message ElementWarning(Noun record, List<string> types, RepeatingElement element, List<ParsedCriterion> conditions, List<string> names)
    {
        var (start, length) = SpanOf(conditions);
        var named = string.Join(" or ", element.Alternatives.Select(a =>
            types.Count == 1 ? (a.Length == 0 ? types[0] : types[0] + "." + a) : (a.Length == 0 ? "the resource itself" : a)));
        var (one, _) = Words(record, types);
        return new Message(
            Severity.Warning,
            MessageCodes.MayMatchDifferentRecords,
            $"FHIR checks {List(names)} one at a time, so on one {one} they can match different repeats of {named}: "
            + $"one with {names[0]} and another with {names.First(n => n != names[0])}.",
            start,
            length,
            []);
    }

    // The span from the first condition to the end of the last.
    private static (int Start, int Length) SpanOf(IEnumerable<ParsedCriterion> conditions)
    {
        var start = conditions.Min(c => c.Start);
        return (start, conditions.Max(c => c.Start + c.Length) - start);
    }

    // The singular and plural words of a record, from the types of all its nouns: the type when they have one, also
    // when the text names only a link that can refer to one type; else the link (whose GP's), as when one noun has no
    // type and the link can refer to several (R182).
    private static (string One, string Plural) Words(Noun record, List<string> types, Vocabulary? vocabulary = null) =>
        types.Count == 1
            ? (string.Join(' ', ResourceNames.Words(types[0])), vocabulary?.Resources.Plural(types[0]) ?? types[0])
            : record.Link is { } link ? (link.Code, link.Code + "s") : ("resource", "resources");

    // A warning for each record with two or more conditions written apart, its own or those of nouns inside it (R137).
    // A possessive or "whose P is" said again is the same record (R171). An outer record with exactly the conditions of
    // a record inside it gives no warning of its own (R172).
    private static IEnumerable<Message> RecordWarnings(
        IReadOnlyList<ParsedCriterion> criteria, Dictionary<Noun, Noun> same, Noun subject, Vocabulary vocabulary, IReadOnlyList<Token> tokens,
        Func<Noun, bool> repeats, Func<List<ParsedCriterion>, (string Query, string Note)?> oneRecord)
    {
        Noun? Outer(Noun noun) => noun.Parent is { } parent ? same[parent] : null;

        var records = new Dictionary<Noun, List<ParsedCriterion>>(ReferenceEqualityComparer.Instance);
        foreach (var parsed in criteria)
        {
            // A filter keeps its own conditions on one record together, so it counts as one.
            var nouns = new HashSet<Noun>(ReferenceEqualityComparer.Instance);
            foreach (var condition in parsed.Conditions?.Criteria() ?? [parsed])
            {
                for (var noun = condition.Criterion is ParameterCriterion ? same[condition.Noun] : null; noun?.Parent is not null; noun = Outer(noun))
                {
                    if (repeats(noun) && nouns.Add(noun))
                    {
                        if (!records.TryGetValue(noun, out var list))
                        {
                            records[noun] = list = [];
                        }

                        list.Add(parsed);
                    }
                }
            }
        }

        bool HasInnerWithSame(Noun record, int count) =>
            records.Any(r => !ReferenceEquals(r.Key, record) && r.Value.Count == count && IsInside(r.Key, record));
        bool IsInside(Noun inner, Noun outer)
        {
            for (var noun = Outer(inner); noun is not null; noun = Outer(noun))
            {
                if (ReferenceEquals(noun, outer))
                {
                    return true;
                }
            }

            return false;
        }

        foreach (var (noun, conditions) in records.OrderBy(r => r.Key.Id))
        {
            if (conditions.Count >= 2 && !HasInnerWithSame(noun, conditions.Count))
            {
                // A noun with no noun phrase in the text warns at its conditions.
                var span = Span(noun, tokens) ?? SpanOf(conditions);
                var one = oneRecord(conditions);
                yield return new Message(
                    Severity.Warning,
                    MessageCodes.MayMatchDifferentRecords,
                    WarningText(noun, [.. same.Where(n => ReferenceEquals(n.Value, noun)).SelectMany(n => n.Key.Types).Distinct(StringComparer.Ordinal)], subject, conditions, vocabulary) + one?.Note,
                    span.Start,
                    span.Length,
                    one is null ? [] : [one.Value.Query]);
            }
        }
    }

    // Each noun of the criteria and the nouns around them, with the first noun that is the same record: a noun opened by
    // a possessive or "whose P is", with the same steps as one before it whose outer noun is the same record (R171).
    // Any other noun is its own.
    internal static Dictionary<Noun, Noun> SameRecords(IReadOnlyList<ParsedCriterion> criteria)
    {
        var all = new HashSet<Noun>(ReferenceEqualityComparer.Instance);
        foreach (var parsed in criteria.SelectMany(c => c.Conditions?.Criteria() ?? [c]))
        {
            for (Noun? noun = parsed.Noun; noun is not null && all.Add(noun); noun = noun.Parent)
            {
            }
        }

        var same = new Dictionary<Noun, Noun>(ReferenceEqualityComparer.Instance);
        var firsts = new List<(Noun Outer, Noun First)>();
        foreach (var noun in all.OrderBy(n => n.Id).ThenBy(n => n.Steps.Count))
        {
            if (noun.Parent is not { } parent || noun.Form != NounForm.Whose)
            {
                same[noun] = noun;
                continue;
            }

            var outer = same[parent];
            var first = firsts.FirstOrDefault(f => ReferenceEquals(f.Outer, outer) && SameSteps(f.First.Steps, noun.Steps)).First;
            if (first is null)
            {
                firsts.Add((outer, noun));
                first = noun;
            }

            same[noun] = first;
        }

        return same;
    }

    // R178: steps that reach the same record. A chain with no type is the same as one with a type; two types are not.
    internal static bool SameSteps(ValueList<PathStep> a, ValueList<PathStep> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            var same = (a[i], b[i]) switch
            {
                (ChainStep x, ChainStep y) => x.Code == y.Code && (x.TargetType is null || y.TargetType is null || x.TargetType == y.TargetType),
                var (x, y) => x.Equals(y),
            };
            if (!same)
            {
                return false;
            }
        }

        return true;
    }

    // The words of the noun phrase in the text.
    private static (int Start, int Length)? Span(Noun noun, IReadOnlyList<Token> tokens)
    {
        if (noun.From < 0 || noun.To <= noun.From || noun.To > tokens.Count)
        {
            return null;
        }

        var start = tokens[noun.From].Start;
        return (start, tokens[noun.To - 1].End - start);
    }

    /// <summary>
    /// The warning with no suggested query, for a result with several readings: the query is one of them, and the warning is
    /// about all.
    /// </summary>
    public static Message WithoutQuery(Message message) =>
        message.Code == MessageCodes.MayMatchDifferentRecords && message.Text.IndexOf(QueryNote, StringComparison.Ordinal) is >= 0 and var at
            ? message with { Text = message.Text[..at], Suggestions = [] }
            : message;

    // R147: the whole query with one _filter in place of the conditions on one record, which then must match on one; with
    // what to say about it. Null when _filter cannot say them, as for a _has.
    private static (string Query, string Note)? OneRecord(
        Draft draft, IReadOnlyList<ParsedCriterion> criteria, List<ParsedCriterion> conditions, Noun subject, Vocabulary vocabulary)
    {
        var definitions = vocabulary.Definitions;
        var builder = new FilterBuilder(definitions, criteria, dropTypes: true);
        var all = Condition.Join(ConditionKind.All, conditions.Select(c => c.Conditions ?? Condition.One(c)));
        if (builder.Build(all, subject) is not { } expression)
        {
            return null;
        }

        var filtered = criteria
            .Where(c => ReferenceEquals(c, conditions[0]) || !conditions.Contains(c, ReferenceEqualityComparer.Instance))
            .Select(c => ReferenceEquals(c, conditions[0]) ? c with { Criterion = new FilterCriterion(expression) } : c);
        var request = (draft with { Criteria = ToChain([.. filtered]) }).ToRequest(definitions.Version);
        if (RequestValidator.ValidateWithSources(request, definitions, strict: true).Any(m => m.Message.Severity == Severity.Error))
        {
            return null;
        }

        // A type in the text is left out, and a quantity has no format that the filter page gives.
        var parameters = all.Criteria().Select(c => c.Criterion).OfType<ParameterCriterion>().ToList();
        return (
            QueryWriter.Write(request).Readable,
            QueryNote + " its _filter asks for one record with all of them."
                + (parameters.Exists(p => p.Steps.Any(s => s is ChainStep { TargetType: not null })) ? " It cannot name the type of the record." : string.Empty)
                + " Many servers do not support _filter."
                + (parameters.Exists(p => p.Values.Any(v => v is QuantityValue)) ? " FHIR does not say how to write a quantity in _filter." : string.Empty));
    }

    // R138: the type, the parameters, and what else matches. Never a value: values are health data.
    private static string WarningText(Noun record, List<string> types, Noun subject, List<ParsedCriterion> conditions, Vocabulary vocabulary)
    {
        var names = conditions.Select(c => c.Conditions is { } inside
            ? "either " + string.Join(" or ", inside.Criteria().Where(i => IsOn(i, record)).Select(i => RelativeName((ParameterCriterion)i.Criterion, record)).Distinct(StringComparer.Ordinal))
            : RelativeName((ParameterCriterion)c.Criterion, record)).ToList();
        var (one, plural) = Words(record, types, vocabulary);
        var subjects = subject.Types.Count == 1 && !subject.AllTypes ? vocabulary.Resources.Plural(subject.Types[0]) : "resources";
        return $"FHIR checks {List(names)} of {ResourceNames.Article(one)} {one} one at a time, so they can match different {plural}: "
            + $"this also finds {subjects} with one {one} with {names[0]} and another with {names[1]}.";
    }

    // True for a condition with the path of the record, or a longer one.
    private static bool IsOn(ParsedCriterion parsed, Noun record) =>
        parsed.Criterion is ParameterCriterion criterion && criterion.Steps.Count >= record.Steps.Count
        && SameSteps([.. criterion.Steps.Take(record.Steps.Count)], record.Steps);

    // The parameter as the query writes it, from the record: encounter.class for a class of the record's encounter.
    private static string RelativeName(ParameterCriterion criterion, Noun record)
    {
        var name = new StringBuilder();
        foreach (var step in criterion.Steps.Skip(record.Steps.Count))
        {
            name.Append(step switch
            {
                ChainStep chain => chain.Code + (chain.TargetType is null ? string.Empty : ":" + chain.TargetType) + ".",
                HasStep has => $"_has:{has.SourceType}:{has.ReferenceCode}:",
                _ => string.Empty,
            });
        }

        return name.Append(criterion.Code).ToString();
    }

    private static string List(List<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    private static Chain<ParsedCriterion>? ToChain(IReadOnlyList<ParsedCriterion> criteria)
    {
        Chain<ParsedCriterion>? chain = null;
        foreach (var criterion in criteria)
        {
            chain = new(criterion, chain);
        }

        return chain;
    }

    /// <summary>A composite that fits the conditions on a noun, with its runs: the condition for each component, once per element.</summary>
    private sealed record Fit(SharedComposite Composite, List<int[]> Runs)
    {
        public IEnumerable<int> Parts => Runs.SelectMany(r => r);
    }
}

/// <summary>A composite that every type of a noun has, with the parameters that its components are.</summary>
/// <param name="Code">The composite's code.</param>
/// <param name="Components">The code of the parameter for each component, in order.</param>
/// <param name="Repeats">True when it is about an element that can repeat, on every type.</param>
/// <param name="AboutElement">True when every component is part of the composite's own element, with no <c>%resource</c>.</param>
/// <param name="Element">The element it is about, as its expression names it, such as Observation.component.</param>
/// <param name="ElementComponents">The components that are part of that element: those with no <c>%resource</c>.</param>
internal sealed record SharedComposite(
    string Code, IReadOnlyList<string> Components, bool Repeats, bool AboutElement, string Element, IReadOnlyList<string> ElementComponents);

/// <summary>An element that repeats and that a composite is about, with the parameters inside it.</summary>
/// <param name="Alternatives">
/// The element from its type, such as component, for each part of the composite's expression; empty for the resource
/// itself, as one part of a combo.
/// </param>
/// <param name="Parameters">The parameters of the composite's components that read only inside the element.</param>
internal sealed record RepeatingElement(IReadOnlyList<string> Alternatives, IReadOnlyList<string> Parameters)
{
    /// <summary>The element, as a key and for tests: the alternatives joined with or.</summary>
    public string Element => string.Join(" or ", Alternatives);
}

/// <summary>
/// The composites of each type of one version whose components are the same as parameters: the composite's expression
/// with the component's reads the same element as the parameter's (R139). The others are left out.
/// </summary>
internal sealed class CompositeTable
{
    private readonly Dictionary<string, List<SharedComposite>> _byType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<RepeatingElement>> _elements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<SharedComposite>> _shared = [];
    private readonly Lock _lock = new();

    public CompositeTable(FhirDefinitions definitions)
    {
        foreach (var type in definitions.ResourceTypes)
        {
            var list = new List<SharedComposite>();
            foreach (var composite in definitions.ParametersFor(type).Where(p => p.Type == ParameterType.Composite))
            {
                if (Matches(composite, type, definitions))
                {
                    var inElement = composite.Components.Where(c => !IsResource(c.Expression)).Select(c => c.Code).ToList();
                    list.Add(new SharedComposite(
                        composite.Code,
                        [.. composite.Components.Select(c => c.Code)],
                        composite.Repeats,
                        inElement.Count == composite.Components.Count,
                        string.Join(" or ", Alternatives(composite.Expression!).Select(a => Path(a, type))),
                        inElement));
                }
            }

            _byType[type] = list;
            _elements[type] = [.. definitions.ParametersFor(type)
                .Where(p => p.Type == ParameterType.Composite && p.Repeats)
                .Select(p => Element(p, type, definitions))
                .OfType<RepeatingElement>()];
        }
    }

    /// <summary>The elements that repeat and that a composite of any of the types is about.</summary>
    public IReadOnlyList<RepeatingElement> Elements(IReadOnlyList<string> types) =>
        [.. types.Where(_elements.ContainsKey).SelectMany(t => _elements[t])];

    /// <summary>The composites that every type has, with the same components.</summary>
    public IReadOnlyList<SharedComposite> Shared(IReadOnlyList<string> types)
    {
        var key = string.Join(',', types);
        lock (_lock)
        {
            if (_shared.TryGetValue(key, out var found))
            {
                return found;
            }
        }

        IReadOnlyList<SharedComposite> result = [];
        if (types.All(_byType.ContainsKey))
        {
            result = [.. _byType[types[0]]
                .Where(c => types.All(t => _byType[t].Any(o => o.Code == c.Code && o.Components.SequenceEqual(c.Components))))
                .Select(c => c with
                {
                    Repeats = types.All(t => _byType[t].First(o => o.Code == c.Code).Repeats),
                    AboutElement = types.All(t => _byType[t].First(o => o.Code == c.Code).AboutElement),
                })];
        }

        lock (_lock)
        {
            _shared[key] = result;
        }

        return result;
    }

    // The element that a composite about an element that repeats is about, with the parameters of its components that
    // read only inside it; or null when fewer than two do. A composite left out of the table, such as relationship with
    // its components the wrong way round, still says which element its parameters are in (R170).
    private static RepeatingElement? Element(ParameterDefinition composite, string type, FhirDefinitions definitions)
    {
        if (Paths(composite.Expression, type) is not { } roots)
        {
            return null;
        }

        var inside = new List<string>();
        foreach (var component in composite.Components)
        {
            var parameter = definitions.Find(type, component.Code);
            if (parameter is not null && parameter.Type != ParameterType.Composite && Paths(parameter.Expression, type) is { } read
                && read.All(path => roots.Any(root => path.StartsWith(root + ".", StringComparison.Ordinal))))
            {
                inside.Add(component.Code);
            }
        }

        return inside.Count < 2
            ? null
            : new RepeatingElement([.. roots.Order(StringComparer.Ordinal).Select(r => r == type ? string.Empty : r.StartsWith(type + ".", StringComparison.Ordinal) ? r[(type.Length + 1)..] : r)], inside);
    }

    /// <summary>True when the composite has two or more components and each reads the element of its parameter.</summary>
    public static bool Matches(ParameterDefinition composite, string type, FhirDefinitions definitions)
    {
        if (composite.Components.Count < 2 || Paths(composite.Expression, type) is not { } roots)
        {
            return false;
        }

        foreach (var component in composite.Components)
        {
            var parameter = definitions.Find(type, component.Code);
            if (parameter is null || parameter.Type == ParameterType.Composite || Paths(parameter.Expression, type) is not { } read)
            {
                return false;
            }

            var own = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in Alternatives(component.Expression))
            {
                var path = Path(part, type);
                if (path.Length == 0)
                {
                    return false;
                }

                if (IsResource(part))
                {
                    own.Add(path);
                }
                else
                {
                    own.UnionWith(roots.Select(r => r + "." + path));
                }
            }

            if (!own.SetEquals(read))
            {
                return false;
            }
        }

        return true;
    }

    // The elements an expression reads, with type tests taken out: (Observation.value as Quantity) and
    // Observation.value.ofType(Quantity) both read Observation.value. Null when there is no expression.
    private static HashSet<string>? Paths(string? expression, string type)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return null;
        }

        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in Alternatives(expression))
        {
            var path = Path(part, type);
            if (path.Length == 0)
            {
                return null;
            }

            paths.Add(path);
        }

        return paths;
    }

    // The parts of an expression joined with | outside brackets.
    private static List<string> Alternatives(string expression)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            switch (expression[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case '|' when depth == 0:
                    parts.Add(expression[start..i]);
                    start = i + 1;
                    break;
            }
        }

        parts.Add(expression[start..]);
        return parts;
    }

    // One alternative as a plain path: brackets, "as T", ".as(T)" and ".ofType(T)" taken out, %resource as the type.
    private static string Path(string part, string type)
    {
        var text = new StringBuilder();
        var i = 0;
        while (i < part.Length)
        {
            var c = part[i];
            if (c is '(' or ')' || (char.IsWhiteSpace(c) && !IsAs(part, i)))
            {
                i++;
                continue;
            }

            if (IsAs(part, i))
            {
                // " as Type": skip it.
                i += 4;
                while (i < part.Length && char.IsLetterOrDigit(part[i]))
                {
                    i++;
                }

                continue;
            }

            if (TypeTest(part, i) is { } after)
            {
                i = after;
                continue;
            }

            text.Append(c);
            i++;
        }

        var path = text.ToString();
        return path.StartsWith("%resource", StringComparison.Ordinal) ? type + path["%resource".Length..] : path;
    }

    // True for an expression from the root of the resource, not from the composite's element.
    private static bool IsResource(string expression) => expression.TrimStart('(', ' ').StartsWith("%resource", StringComparison.Ordinal);

    private static bool IsAs(string part, int i) =>
        i + 4 <= part.Length && part.AsSpan(i, 4).SequenceEqual(" as ");

    // The position after ".as(T)" or ".ofType(T)" at i, or null.
    private static int? TypeTest(string part, int i)
    {
        foreach (var name in (string[])[".as(", ".ofType("])
        {
            if (string.CompareOrdinal(part, i, name, 0, name.Length) == 0)
            {
                var close = part.IndexOf(')', i + name.Length);
                return close < 0 ? null : close + 1;
            }
        }

        return null;
    }
}
