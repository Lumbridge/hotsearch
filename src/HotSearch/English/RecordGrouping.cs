using System.Runtime.CompilerServices;
using System.Text;
using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>
/// Keeps the conditions that the text puts on one record together (design rule 4). FHIR checks each <c>_has</c> and
/// each chain alone, so two conditions on one noun reached through either can match two different records. A composite
/// parameter whose components are those conditions says the same record; where none fits, a warning says what else the
/// query finds. Runs on each complete reading, before the validator.
/// </summary>
internal static class RecordGrouping
{
    /// <summary>The most values that a composite made from parts with lists can have.</summary>
    public const int MaxCombinations = 16;

    private static readonly ConditionalWeakTable<FhirDefinitions, CompositeTable> Tables = new();

    /// <summary>
    /// The draft with a composite for each set of conditions on one noun that one fits (R139), and a warning for each
    /// record whose conditions can still match different records (R137).
    /// </summary>
    /// <param name="draft">A complete reading.</param>
    /// <param name="vocabulary">The words of the translator, with its definitions.</param>
    /// <param name="tokens">The tokens of the text, for the position of a warning.</param>
    public static Draft Group(Draft draft, Vocabulary vocabulary, IReadOnlyList<Token> tokens)
    {
        if (Chain<ParsedCriterion>.CountOf(draft.Criteria) < 2)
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
        var criteria = Combine(before, table, Repeats);
        var grouped = ReferenceEquals(criteria, before) ? draft : draft with { Criteria = ToChain(criteria) };
        var subject = draft.Noun;
        while (subject.Parent is { } parent)
        {
            subject = parent;
        }

        foreach (var warning in Warnings(criteria, subject, vocabulary, tokens, Repeats))
        {
            grouped = grouped.Add(warning);
        }

        return grouped;
    }

    /// <summary>
    /// True when FHIR can pick another record for each condition on the noun: the path from the subject to it has a
    /// <c>_has</c>, or a chain whose parameter can have several values.
    /// </summary>
    private static bool PathRepeats(Noun noun, FhirDefinitions definitions)
    {
        for (var at = noun; at.Parent is { } parent; at = parent)
        {
            if (at.Reverse || at.Link is null)
            {
                return true;
            }

            // The link's own definition for each type of the noun it is on; one that repeats is enough.
            var found = parent.Types.Select(t => definitions.Find(t, at.Link.Code)).OfType<ParameterDefinition>().ToList();
            if (found.Count == 0 ? at.Link.Repeats : found.Any(p => p.Repeats))
            {
                return true;
            }
        }

        return false;
    }

    // The criteria with the conditions that a composite says replaced by it. The same list when nothing changes.
    private static IReadOnlyList<ParsedCriterion> Combine(IReadOnlyList<ParsedCriterion> criteria, CompositeTable table, Func<Noun, bool> repeats)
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

            // The conditions on the noun itself, with its path. An existence condition such as "with an organization"
            // has the path of the noun around it, so it is not one of them.
            var on = Enumerable.Range(0, criteria.Count)
                .Where(i => ReferenceEquals(criteria[i].Noun, noun) && criteria[i].Criterion is ParameterCriterion p && p.Steps.Equals(noun.Steps))
                .ToList();
            if (on.Count < 2)
            {
                continue;
            }

            // On a record that cannot repeat, two conditions can still match two elements of one that can, such as two
            // components of an observation. Only a composite about such an element says more there (R139).
            var anyRecord = noun.Parent is not null && repeats(noun);
            var fits = new List<Fit>();
            foreach (var composite in table.Shared(noun.Types))
            {
                if (!anyRecord && !composite.Repeats)
                {
                    continue;
                }

                if (Parts(composite, on, criteria) is { } parts)
                {
                    fits.Add(new Fit(composite, parts));
                }
            }

            foreach (var fit in Chosen(fits))
            {
                if (Composite(fit, noun, criteria) is { } made)
                {
                    replaced[fit.Parts.Min()] = made;
                    removed.UnionWith(fit.Parts.Where(i => i != fit.Parts.Min()));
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

    // The index of the condition for each component, in the order of the components; or null when a component has none,
    // has two (the same component twice has no composite that says it), or has one that a composite cannot hold.
    private static int[]? Parts(SharedComposite composite, List<int> on, IReadOnlyList<ParsedCriterion> criteria)
    {
        var parts = new int[composite.Components.Count];
        for (var c = 0; c < parts.Length; c++)
        {
            var matching = on.Where(i => ((ParameterCriterion)criteria[i].Criterion).Code == composite.Components[c]).ToList();
            if (matching.Count != 1 || !Holdable((ParameterCriterion)criteria[matching[0]].Criterion))
            {
                return null;
            }

            parts[c] = matching[0];
        }

        return parts;
    }

    // A condition that can be a part of a composite: no modifier, no "not", and values that a part can be.
    private static bool Holdable(ParameterCriterion criterion) =>
        criterion.Modifier is null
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
            var size = fit.Parts.Length;
            if (overlapping.Any(f => f.Parts.Length > size))
            {
                continue;
            }

            var tied = overlapping.Where(f => f.Parts.Length == size).ToList();
            if (tied.Count == 0 || (fit.Composite.AboutElement && tied.All(f => !f.Composite.AboutElement)))
            {
                yield return fit;
            }
        }
    }

    // The composite criterion, with every combination of the values of its parts; or null past the limit.
    private static ParsedCriterion? Composite(Fit fit, Noun noun, IReadOnlyList<ParsedCriterion> criteria)
    {
        var parts = fit.Parts.Select(i => (ParameterCriterion)criteria[i].Criterion).ToList();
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

        var start = fit.Parts.Min(i => criteria[i].Start);
        var end = fit.Parts.Max(i => criteria[i].Start + criteria[i].Length);
        var criterion = new ParameterCriterion(
            parts[0].Steps, fit.Composite.Code, null, [.. product.Select(p => (SearchValue)new CompositeValue([.. p]))]);
        return new ParsedCriterion(criterion, start, end - start, noun);
    }

    // A warning for each record with two or more conditions written apart, its own or those of nouns inside it (R137).
    private static IEnumerable<Message> Warnings(
        IReadOnlyList<ParsedCriterion> criteria, Noun subject, Vocabulary vocabulary, IReadOnlyList<Token> tokens, Func<Noun, bool> repeats)
    {
        var records = new Dictionary<Noun, List<ParsedCriterion>>(ReferenceEqualityComparer.Instance);
        foreach (var parsed in criteria)
        {
            if (parsed.Criterion is not ParameterCriterion)
            {
                continue;
            }

            for (var noun = parsed.Noun; noun.Parent is not null; noun = noun.Parent)
            {
                if (repeats(noun))
                {
                    if (!records.TryGetValue(noun, out var list))
                    {
                        records[noun] = list = [];
                    }

                    list.Add(parsed);
                }
            }
        }

        foreach (var (noun, conditions) in records.OrderBy(r => r.Key.Id))
        {
            if (conditions.Count >= 2 && Span(noun, tokens) is { } span)
            {
                yield return new Message(
                    Severity.Warning,
                    MessageCodes.MayMatchDifferentRecords,
                    WarningText(noun, subject, conditions, vocabulary),
                    span.Start,
                    span.Length,
                    []);
            }
        }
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

    // R138: the type, the parameters, and what else matches. Never a value: values are health data.
    // Task 12 adds the _filter suggestion for a path of chains to this warning.
    private static string WarningText(Noun record, Noun subject, List<ParsedCriterion> conditions, Vocabulary vocabulary)
    {
        var names = conditions.Select(c => RelativeName((ParameterCriterion)c.Criterion, record)).ToList();
        var (one, plural) = record.Types.Count == 1
            ? (string.Join(' ', ResourceNames.Words(record.Types[0])), vocabulary.Resources.Plural(record.Types[0]))
            : ("resource", "resources");
        var subjects = subject.Types.Count == 1 && !subject.AllTypes ? vocabulary.Resources.Plural(subject.Types[0]) : "resources";
        return $"FHIR checks {List(names)} of {ResourceNames.Article(one)} {one} one at a time, so they can match different {plural}: "
            + $"this also finds {subjects} with one {one} with {names[0]} and another with {names[1]}.";
    }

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

    /// <summary>A composite that fits the conditions on a noun, with the index of the condition for each component.</summary>
    private sealed record Fit(SharedComposite Composite, int[] Parts);
}

/// <summary>A composite that every type of a noun has, with the parameters that its components are.</summary>
/// <param name="Code">The composite's code.</param>
/// <param name="Components">The code of the parameter for each component, in order.</param>
/// <param name="Repeats">True when it is about an element that can repeat, on every type.</param>
/// <param name="AboutElement">True when every component is part of the composite's own element, with no <c>%resource</c>.</param>
internal sealed record SharedComposite(string Code, IReadOnlyList<string> Components, bool Repeats, bool AboutElement);

/// <summary>
/// The composites of each type of one version whose components are the same as parameters: the composite's expression
/// with the component's reads the same element as the parameter's (R139). The others are left out.
/// </summary>
internal sealed class CompositeTable
{
    private readonly Dictionary<string, List<SharedComposite>> _byType = new(StringComparer.Ordinal);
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
                    list.Add(new SharedComposite(
                        composite.Code,
                        [.. composite.Components.Select(c => c.Code)],
                        composite.Repeats,
                        !composite.Components.Any(c => c.Expression.TrimStart('(', ' ').StartsWith("%resource", StringComparison.Ordinal))));
                }
            }

            _byType[type] = list;
        }
    }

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

                if (part.TrimStart('(', ' ').StartsWith("%resource", StringComparison.Ordinal))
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
