using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>
/// Makes a <c>_filter</c> expression from conditions, or says which of them <c>_filter</c> cannot say (R143). A condition
/// becomes a test only when the test means the same as the search parameter; nothing is left out or changed to something
/// near it.
/// </summary>
/// <remarks>
/// <para>
/// A condition on a linked record is a path, such as <c>patient.name</c>. Where the link can have several values, the
/// conditions that must match on one record are in one bracket, as in <c>patient[name sw "Smith"].birthdate gt 1980</c>:
/// as two paths they could match two records, the fault of design rule 4 (R145).
/// </para>
/// <para>
/// "not" and a missing value about a linked record alone are refused: <c>not (patient.gender eq male)</c> is also true
/// where there is no patient, and the chain is not.
/// </para>
/// </remarks>
internal sealed class FilterBuilder
{
    // The most tests that come from writing "(a or b) and c" as "(a and c) or (b and c)".
    private const int MaxSpread = 64;

    private const string Split = "Split the search in two, and join the results.";

    // Parameters whose result only the server knows, or that are not about an element of the resource.
    private static readonly string[] NotSayable = ["_text", "_content", "_list", "_query", "_type", "_in", "_filter", "_has", "near", "phonetic"];

    private readonly FhirDefinitions _definitions;
    private readonly Dictionary<Noun, Noun> _same;
    private readonly bool _dropTypes;
    private int _spread;

    /// <param name="definitions">The definitions of the version.</param>
    /// <param name="criteria">Every criterion of the reading, which say which nouns are the same record.</param>
    /// <param name="dropTypes">
    /// True to write a link that can refer to several types with no type, which <c>_filter</c> cannot name. For a suggestion
    /// that says so.
    /// </param>
    public FilterBuilder(FhirDefinitions definitions, IReadOnlyList<ParsedCriterion> criteria, bool dropTypes = false)
    {
        _definitions = definitions;
        _same = RecordGrouping.SameRecords(criteria);
        _dropTypes = dropTypes;
    }

    /// <summary>What <c>_filter</c> cannot say, with what to do, after <see cref="Build"/> gave null. Never a value.</summary>
    public (string What, string Advice)? Refusal { get; private set; }

    /// <summary>The linked record that <see cref="Refusal"/> is about, when the cause is that it refers to the other; or null.</summary>
    public Noun? RefusedReverse { get; private set; }

    /// <summary>The filter for a resource of the subject, or null when <see cref="Refusal"/> says why there is none.</summary>
    public FilterExpression? Build(Condition condition, Noun subject)
    {
        var expression = On(condition, subject);
        if (expression is null)
        {
            return null;
        }

        // The reader takes a limited number of brackets, and everything written must read back the same.
        return FilterReader.Read(FilterWriter.Write(expression)) is (var read, null) && expression.Equals(read)
            ? expression
            : Refuse("so many brackets inside one another", "Use fewer brackets, or split the search.");
    }

    // The conditions as an expression about the record.
    private FilterExpression? On(Condition condition, Noun record)
    {
        switch (condition.Kind)
        {
            case ConditionKind.One:
                return Leaf(condition.Criterion!, record);
            case ConditionKind.Any:
                return Each(condition.Parts, p => On(p, record)) is { } any ? Join(any, or: true) : null;
            default:
                return All(condition.Parts, record);
        }
    }

    // Conditions that must all match. Those on one linked record stay together.
    private FilterExpression? All(IReadOnlyList<Condition> parts, Noun record)
    {
        var uses = parts.Select(p => Uses(p, record)).ToList();
        var written = new List<FilterExpression>();
        var done = new HashSet<Noun>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < parts.Count; i++)
        {
            var (own, linked) = uses[i];
            if (own || linked.Count > 1)
            {
                // "(of patient: a, or of the subject: b) and of patient: c" is about one patient, which two paths cannot say.
                foreach (var noun in linked)
                {
                    if (uses.Count(u => u.Linked.Contains(noun)) > 1 && RecordGrouping.LinkRepeats(noun, _definitions))
                    {
                        return Refuse(
                            $"conditions on one {noun.Link!.Code} on two sides of \"or\"",
                            $"{noun.Link.Code} can have several values. {Split}");
                    }
                }

                if (On(parts[i], record) is not { } one)
                {
                    return null;
                }

                written.Add(one);
                continue;
            }

            if (linked.Count == 0)
            {
                if (On(parts[i], record) is not { } one)
                {
                    return null;
                }

                written.Add(one);
                continue;
            }

            var link = linked.Single();
            if (!done.Add(link))
            {
                continue;
            }

            var same = parts.Where((_, k) => !uses[k].Own && uses[k].Linked.Count == 1 && uses[k].Linked.Contains(link));
            if (!CanFollow(link) || On(Condition.Join(ConditionKind.All, same), link) is not { } inside || Through(link, inside) is not { } path)
            {
                return null;
            }

            written.Add(path);
        }

        return Join(written, or: false);
    }

    // Whether the conditions are about the record itself, and the records linked to it that they are about.
    private (bool Own, HashSet<Noun> Linked) Uses(Condition condition, Noun record)
    {
        var own = false;
        var linked = new HashSet<Noun>(ReferenceEqualityComparer.Instance);
        foreach (var criterion in condition.Criteria())
        {
            if (LinkTo(RecordOf(criterion), record) is { } link)
            {
                linked.Add(link);
            }
            else
            {
                own = true;
            }
        }

        return (own, linked);
    }

    // The record that a criterion reads: "with an organization" reads the organization parameter of the record around it.
    private Noun RecordOf(ParsedCriterion parsed)
    {
        var noun = parsed.Noun;
        if (parsed.Criterion is ParameterCriterion criterion)
        {
            while (noun.Steps.Count > criterion.Steps.Count && noun.Parent is { } parent)
            {
                noun = parent;
            }
        }

        return _same.GetValueOrDefault(noun, noun);
    }

    // The record linked to the given one on the way to the target, or null when the target is the given record.
    private Noun? LinkTo(Noun target, Noun record)
    {
        Noun? link = null;
        for (var at = target; !ReferenceEquals(at, record) && at.Parent is { } parent; at = _same.GetValueOrDefault(parent, parent))
        {
            link = at;
        }

        return link;
    }

    private FilterExpression? Leaf(ParsedCriterion parsed, Noun record)
    {
        if (LinkTo(RecordOf(parsed), record) is not { } link)
        {
            return Tests(parsed, record);
        }

        return CanFollow(link) && Leaf(parsed, link) is { } inside ? Through(link, inside) : null;
    }

    // True when a path can go over the link: one that the record has itself, to one type.
    private bool CanFollow(Noun link)
    {
        if (link.Reverse || link.Link is not { } parameter)
        {
            RefusedReverse = Refusal is null ? link : RefusedReverse;
            Refuse(
                $"a condition on {ResourceNames.WithArticle(link.Types[0])} that refers to "
                    + (link.Parent is { Types: [var parent] } ? $"the {string.Join(' ', ResourceNames.Words(parent))}" : "the resource")
                    + (link.Link is { Code: var code } ? $" by {code} (_has)" : " (_has)"),
                Split);
            return false;
        }

        if (link.Steps[^1] is ChainStep { TargetType: null } && link.Types.Count == 1)
        {
            return true;
        }

        if (!_dropTypes)
        {
            Refuse($"the type of {parameter.Code}, which can refer to several types", Split);
        }

        return _dropTypes;
    }

    // An expression about a linked record as one about the record with the link.
    private FilterExpression? Through(Noun link, FilterExpression inside)
    {
        var code = link.Link!.Code;
        if (!FilterReader.IsName(code))
        {
            return Refuse(code, Split);
        }

        return Through(code, RecordGrouping.LinkRepeats(link, _definitions), inside);
    }

    private FilterExpression? Through(string code, bool repeats, FilterExpression inside)
    {
        if (inside is FilterTest { } test && IsPositive(test))
        {
            return Under(code, null, test);
        }

        if (inside is FilterOr)
        {
            return Each(Parts(inside), p => Through(code, repeats, p)) is { } any ? Join(any, or: true) : null;
        }

        if (inside is FilterAnd)
        {
            var parts = Parts(inside);
            if (!repeats && NeedsRecord(inside))
            {
                return Prefixed(code, inside);
            }

            // One record: every condition but one goes in the bracket, and that one after it.
            var last = parts.FindLastIndex(p => p is FilterTest t && IsPositive(t));
            if (repeats && last >= 0)
            {
                var where = Join([.. parts.Where((_, i) => i != last)], or: false);
                return Under(code, where, (FilterTest)parts[last]);
            }

            var either = parts.FindIndex(p => p is FilterOr);
            if (repeats && either >= 0)
            {
                var choices = Parts(parts[either]);
                _spread += choices.Count * parts.Count;
                return _spread > MaxSpread
                    ? Refuse($"so many conditions on one {code}", Split)
                    : Each(choices, c => Through(code, repeats, Join([.. parts.Select((p, i) => i == either ? c : p)], or: false))) is { } spread
                        ? Join(spread, or: true)
                        : null;
            }
        }

        return Refuse(
            $"only \"not\" or \"without\" about the {code}, because it would also find the records with no {code}",
            $"Say something else about the {code} too, or split the search.");
    }

    private static FilterTest Under(string code, FilterExpression? where, FilterTest test) =>
        test with { Path = [new FilterPathStep(code, where), .. test.Path] };

    // Every test with the link before it, for a link with one value.
    private static FilterExpression Prefixed(string code, FilterExpression expression) => expression switch
    {
        FilterTest test => Under(code, null, test),
        FilterNot not => new FilterNot(Prefixed(code, not.Inner)),
        var group => Join([.. Parts(group).Select(p => Prefixed(code, p))], group is FilterOr),
    };

    // True for a test that a record must have a value to match.
    private static bool IsPositive(FilterTest test) =>
        test.Operator is not (FilterOperator.Ni or FilterOperator.Ne) && !(test.Operator == FilterOperator.Pr && test.Value == "false");

    // True for an expression that no record matches when none of its tests has a value.
    private static bool NeedsRecord(FilterExpression expression) => expression switch
    {
        FilterTest test => IsPositive(test),
        FilterAnd => Parts(expression).Exists(NeedsRecord),
        FilterOr => Parts(expression).TrueForAll(NeedsRecord),
        _ => false,
    };

    // The parts of a run of "and" or "or", in order. A run is written left to right, so it can be long.
    private static List<FilterExpression> Parts(FilterExpression expression)
    {
        var parts = new List<FilterExpression>();
        var pending = new Stack<FilterExpression>();
        pending.Push(expression);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            var (left, right) = (expression, next) switch
            {
                (FilterAnd, FilterAnd and) => (and.Left, and.Right),
                (FilterOr, FilterOr or) => (or.Left, or.Right),
                _ => (null, (FilterExpression?)null),
            };
            if (left is null || right is null)
            {
                parts.Add(next);
                continue;
            }

            pending.Push(right);
            pending.Push(left);
        }

        return parts;
    }

    private static FilterExpression Join(List<FilterExpression> parts, bool or)
    {
        var joined = parts[0];
        foreach (var part in parts.Skip(1).SelectMany(p => or ? p is FilterOr ? Parts(p) : [p] : p is FilterAnd ? Parts(p) : [p]))
        {
            joined = or ? new FilterOr(joined, part) : new FilterAnd(joined, part);
        }

        return joined;
    }

    private static List<FilterExpression>? Each<T>(IEnumerable<T> items, Func<T, FilterExpression?> build)
    {
        var built = new List<FilterExpression>();
        foreach (var item in items)
        {
            if (build(item) is not { } expression)
            {
                return null;
            }

            built.Add(expression);
        }

        return built;
    }

    private FilterExpression? Refuse(string what, string advice)
    {
        Refusal ??= (what, advice);
        return null;
    }

    // The tests of one criterion, on its own record.
    private FilterExpression? Tests(ParsedCriterion parsed, Noun record)
    {
        if (parsed.Criterion is FilterCriterion filter)
        {
            return filter.Expression;
        }

        // Raw is text that the user wants as it is, and a filter would say it in another way (R210).
        if (parsed.Raw || parsed.Criterion is not ParameterCriterion criterion)
        {
            return Refuse("a raw parameter", Split);
        }

        // The test has only the code. The links before it are in the path that is written for the record, so they must be its.
        var (code, modifier) = (criterion.Code, criterion.Modifier);
        if (!RecordGrouping.SameSteps(criterion.Steps, record.Steps))
        {
            return Refuse($"{code} of another resource", Split);
        }

        var parameter = Parameter(record, code);
        if (parameter is null || NotSayable.Contains(code, StringComparer.Ordinal) || !FilterReader.IsName(code)
            || parameter.Type is ParameterType.Special or ParameterType.Composite)
        {
            return Refuse(code, Split);
        }

        FilterExpression? Test(SearchValue value) => Value(parameter, modifier, value, parsed.LinkType, record) is var (op, text, quoted)
            ? new FilterTest([new FilterPathStep(code, null)], op, text, quoted || !FilterWriter.CanBeToken(text))
            : null;
        if (Each(criterion.Values, Test) is not { Count: > 0 } tests)
        {
            return null;
        }

        // "gender:not=male" also finds those with no gender, as "not (gender eq male)" does and "ne" does not (R144).
        var any = Join(tests, or: true);
        return modifier == Modifier.Not ? new FilterNot(any) : any;
    }

    private ParameterDefinition? Parameter(Noun noun, string code) =>
        noun.Types.Count == 1 ? _definitions.Find(noun.Types[0], code)
        : noun.Types.Count == 0 ? null
        : SearchPaths.Shared(noun.Types, code, _definitions, every: !noun.AnyType).Parameter;

    // The operator and value that mean the same as the value with the modifier, or null after recording why none does.
    private (FilterOperator Operator, string Text, bool Quoted)? Value(
        ParameterDefinition parameter, Modifier? modifier, SearchValue value, string? linkType, Noun record)
    {
        var isToken = parameter.Type == ParameterType.Token;
        switch (modifier, value)
        {
            case (Modifier.Missing, BooleanValue missing):
                return (FilterOperator.Pr, missing.Value ? "false" : "true", false);
            case (null, TextValue text) when parameter.Type == ParameterType.String:
                return (FilterOperator.Sw, text.Text, true);
            case (Modifier.Contains, TextValue text) when parameter.Type == ParameterType.String:
                return (FilterOperator.Co, text.Text, true);
            case (null, TextValue text) when parameter.Type == ParameterType.Uri:
                return (FilterOperator.Eq, text.Text, false);
            case (null or Modifier.Not, TokenValue token) when isToken:
                return (FilterOperator.Eq, Token(token), false);

            // ss is true when the value subsumes a code of the resource, which is :below, and sb is the opposite (R98).
            case (Modifier.Below, TokenValue token) when isToken:
                return (FilterOperator.Ss, Token(token), false);
            case (Modifier.Above, TokenValue token) when isToken:
                return (FilterOperator.Sb, Token(token), false);
            case (Modifier.In, TextValue set) when isToken:
                return (FilterOperator.In, set.Text, false);
            case (Modifier.NotIn, TextValue set) when isToken:
                return (FilterOperator.Ni, set.Text, false);
            case (null, OrderedValue ordered):
                return Operator(ordered.Prefix, parameter, ordered.Literal) is { } compared ? (compared, ordered.Literal, false) : null;
            case (null, QuantityValue quantity):
                if (Operator(quantity.Prefix, parameter, null) is not { } op)
                {
                    return null;
                }

                return (op, quantity is { System: null, Unit: null } ? quantity.Number : $"{quantity.Number}|{Escaped(quantity.System)}|{Escaped(quantity.Unit)}", false);
            case (null, ReferenceValue reference):
                if ((reference.Type ?? linkType ?? OnlyTarget(record, parameter)) is not { } type)
                {
                    Refuse($"{parameter.Code} with an id and no type", "Give the type before the id.");
                    return null;
                }

                return (FilterOperator.Re, $"{type}/{reference.Id}" + (reference.Version is null ? string.Empty : $"/_history/{reference.Version}"), false);
            case (null, UrlReferenceValue url):
                return (FilterOperator.Re, url.Version is null ? url.Url : $"{url.Url}|{url.Version}", false);
        }

        Refuse(modifier is { } named ? $"{parameter.Code}:{SyntaxNames.ModifierName(named)}" : parameter.Code, Split);
        return null;
    }

    private static string Token(TokenValue token) =>
        token.System is null ? Escaped(token.Code) : $"{Escaped(token.System)}|{Escaped(token.Code)}";

    private static string Escaped(string? text) => text is null ? string.Empty : ValueEscaping.Escape(text);

    private string? OnlyTarget(Noun record, ParameterDefinition parameter) =>
        LinkResolver.Targets(_definitions, record.Types, parameter.Code) is [var only] ? only : null;

    // The operator for a prefix. The _filter page compares with gt, lt, ge, le, ap, sa and eb as the prefixes do. Its eq
    // needs the same value with the same precision, but the prefix finds each value inside the range of the one given, such
    // as any day of 1980. So eq and ne are used only where the element has one precision (R188).
    private FilterOperator? Operator(Prefix? prefix, ParameterDefinition parameter, string? literal)
    {
        switch (prefix)
        {
            case Prefix.Gt:
                return FilterOperator.Gt;
            case Prefix.Lt:
                return FilterOperator.Lt;
            case Prefix.Ge:
                return FilterOperator.Ge;
            case Prefix.Le:
                return FilterOperator.Le;
            case Prefix.Sa:
                return FilterOperator.Sa;
            case Prefix.Eb:
                return FilterOperator.Eb;
            case Prefix.Ap:
                return FilterOperator.Ap;
        }

        var exact = literal is not null && parameter.ElementTypes.Count > 0 && parameter.Type switch
        {
            ParameterType.Date => literal.Length == 10 && parameter.ElementTypes.All(t => t == "date"),
            ParameterType.Number => literal.All(char.IsAsciiDigit) && parameter.ElementTypes.All(t => t is "integer" or "positiveInt" or "unsignedInt" or "integer64"),
            _ => false,
        };
        if (exact && prefix != Prefix.Ne)
        {
            return FilterOperator.Eq;
        }

        if (exact && !parameter.Repeats)
        {
            return FilterOperator.Ne;
        }

        if (exact)
        {
            Refuse($"{parameter.Code} with \"not\", because {parameter.Code} can have several values and its ne is true when any one of them is different", Split);
            return null;
        }

        var date = parameter.Type == ParameterType.Date;
        Refuse(
            $"{parameter.Code} with a {(date ? "date" : "number")} and no comparison, because its eq needs the same precision",
            $"Give both ends, such as \"between {(date ? "2020-01-01 and 2020-12-31" : "4.5 and 5.5")}\", or split the search.");
        return null;
    }
}
