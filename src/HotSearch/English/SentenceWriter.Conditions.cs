using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// The conditions of a request: which of them one noun can have (R158), and the words of each linked resource.
internal sealed partial class SentenceWriter
{
    /// <summary>One or more criteria that stand together and have one phrase.</summary>
    /// <param name="Criteria">The criteria as they are in the request.</param>
    private abstract record Node(IReadOnlyList<Criterion> Criteria);

    /// <summary>Conditions on one parameter of the noun itself: one, or several as in <c>born between 1980 and 1990</c>.</summary>
    /// <param name="Criteria">The criteria as they are in the request.</param>
    /// <param name="Own">The criteria without the path to the noun.</param>
    private sealed record Conditions(IReadOnlyList<Criterion> Criteria, IReadOnlyList<ParameterCriterion> Own) : Node(Criteria);

    /// <summary>A linked resource and the conditions on it.</summary>
    /// <param name="Criteria">The criteria as they are in the request.</param>
    /// <param name="Step">The link.</param>
    /// <param name="Types">The types that it can be.</param>
    /// <param name="Inner">The conditions on it. Empty when it only has to exist.</param>
    private sealed record Link(IReadOnlyList<Criterion> Criteria, PathStep Step, IReadOnlyList<string> Types, IReadOnlyList<Node> Inner) : Node(Criteria);

    /// <summary>A filter, a named query with its parameters, or a parameter that is passed as it is.</summary>
    /// <param name="Criteria">The criteria as they are in the request.</param>
    private sealed record Other(IReadOnlyList<Criterion> Criteria) : Node(Criteria);

    private Part ConditionPart(IReadOnlyList<string> types, Node node)
    {
        var said = new Dictionary<Explicit, Phrase?>();
        return new Part(
            PartKind.Condition,
            r => r with { Criteria = [.. r.Criteria, .. node.Criteria] },
            level => said.TryGetValue(level, out var words) ? words : said[level] = Words(types, node, level),
            () => node.Criteria.Count < 2 ? [] : [.. node.Criteria.SelectMany(c => Nodes(types, [c])).Select(n => ConditionPart(types, n))])
        {
            Node = node,
        };
    }

    // True when a condition could be said about a linked resource too, or about one inside it that the words end in.
    private bool CouldBeAbout(Link link, Node next)
    {
        for (var open = link; open is not null; open = open.Inner.Count > 0 ? open.Inner[^1] as Link : null)
        {
            if (open.Types.Any(t => CanHave(t, next)))
            {
                return true;
            }
        }

        return false;
    }

    // Kept, since it is asked for each condition of each reading.
    private bool CanHave(string type, Node node)
    {
        var key = (type, node switch
        {
            Conditions { Own: [var own, ..] } => $"{own.Code}:{own.Values.Any(v => v is ReferenceValue)}",
            Link link => $"{link.Step} {string.Join(',', link.Types)}",
            _ => string.Empty,
        });
        return _canHave.TryGetValue(key, out var can) ? can : _canHave[key] = FindCanHave(type, node);
    }

    private bool FindCanHave(string type, Node node)
    {
        bool IsLinkedTo(string other) => LinkResolver.Resolve(_definitions, type, other).Count > 0;
        bool HasName(string name) => Tokenizer.Tokenize(name) is ({ Count: > 0 } words, null) && vocabulary.Parameters.Match(type, words, 0).Any(m => m.Next == words.Count);
        return node switch
        {
            // By the name that is said, which can be another parameter there: "value" is value-quantity of an observation.
            Conditions { Own: [var own, ..] } => _definitions.Find(type, own.Code) is not null || HasName(Name(own.Code))
                || ParameterNames.ValueGroups.Any(g => own.Code.StartsWith(g + "-", StringComparison.Ordinal) && HasName(g))
                || (own.Values.Any(v => v is ReferenceValue) && IsLinkedTo("Patient")),
            Link { Step: HasStep has } => IsLinkedTo(has.SourceType),
            Link { Step: ChainStep chain } next => _definitions.Find(type, chain.Code) is not null || next.Types.Any(IsLinkedTo),
            _ => false,
        };
    }

    private List<Node> Nodes(IReadOnlyList<string> types, ValueList<Criterion> criteria)
    {
        var nodes = new List<Node>();
        for (var i = 0; i < criteria.Count;)
        {
            if (criteria[i] is ParameterCriterion { Code: not "_query" })
            {
                var run = criteria.Skip(i).TakeWhile(c => c is ParameterCriterion { Code: not "_query" }).Cast<ParameterCriterion>().ToList();
                nodes.AddRange(Nodes(types, run, run));
                i += run.Count;
                continue;
            }

            // "using query name with a=1 and b=2"
            var count = 1;
            while (criteria[i] is ParameterCriterion && i + count < criteria.Count && criteria[i + count] is RawCriterion)
            {
                count++;
            }

            nodes.Add(new Other([.. criteria.Skip(i).Take(count)]));
            i += count;
        }

        return nodes;
    }

    // The nodes of one noun: the criteria without the path to it, and each as it is in the request.
    private List<Node> Nodes(IReadOnlyList<string> types, List<ParameterCriterion> own, List<ParameterCriterion> whole)
    {
        var nodes = new List<Node>();
        for (var i = 0; i < own.Count;)
        {
            var count = 1;
            if (own[i].Steps is [var step, ..])
            {
                // One noun for conditions that must be about one resource: a path that cannot repeat.
                while (i + count < own.Count && own[i + count].Steps is [var other, ..] && other == step && !Repeats(types, step))
                {
                    count++;
                }

                var next = TypesAfter(types, step);
                var inner = own.Skip(i).Take(count).Select(c => c with { Steps = [.. c.Steps.Skip(1)] }).ToList();
                var exists = inner is [{ Steps.Count: 0, Code: "_id", Modifier: Modifier.Missing, Values: [BooleanValue { Value: false }] }];
                nodes.Add(new Link([.. whole.Skip(i).Take(count)], step, next, exists ? [] : Nodes(next, inner, whole.GetRange(i, count))));
            }
            else
            {
                while (i + count < own.Count && SaidOnce(types, own[i], own[i + count]))
                {
                    count++;
                }

                nodes.Add(new Conditions([.. whole.Skip(i).Take(count)], own.GetRange(i, count)));
            }

            i += count;
        }

        return nodes;
    }

    // Two conditions that can have the name of the parameter once: "after 1980 and before 1990", "not male and not female".
    private bool SaidOnce(IReadOnlyList<string> types, ParameterCriterion first, ParameterCriterion second) =>
        second.Steps.Count == 0 && first.Code == second.Code && first.Values.Count == 1 && second.Values.Count == 1
        && Parameter(types, first.Code) is { } parameter
        && (parameter.Type is ParameterType.Date or ParameterType.Number or ParameterType.Quantity
            ? first.Modifier is null && second.Modifier is null && PrefixOf(first.Values[0]) is not null && PrefixOf(second.Values[0]) is not null
            : first.Modifier == Modifier.Not && second.Modifier == Modifier.Not);

    private bool Repeats(IReadOnlyList<string> types, PathStep step) =>
        step is not ChainStep chain || types.Any(t => _definitions.Find(t, chain.Code) is { Repeats: true });

    private IReadOnlyList<string> TypesAfter(IReadOnlyList<string> types, PathStep step) => step switch
    {
        HasStep has => [has.SourceType],
        ChainStep { TargetType: { } type } => [type],
        ChainStep chain => LinkResolver.Targets(_definitions, types, chain.Code),
        _ => [],
    };

    private ParameterDefinition? Parameter(IReadOnlyList<string> types, string code)
    {
        foreach (var type in types)
        {
            if (_definitions.Find(type, code) is { } parameter)
            {
                return parameter;
            }
        }

        return null;
    }

    private Phrase? Words(IReadOnlyList<string> types, Node node, Explicit level) => node switch
    {
        Conditions c => ConditionWords(types, c.Own, level),
        Link link => LinkWords(types, link, level),
        Other other => OtherWords(other, level),
        _ => null,
    };

    private static Phrase? OtherWords(Other node, Explicit level)
    {
        switch (node.Criteria[0])
        {
            case FilterCriterion filter:
                return new Phrase($"matching filter ({FilterWriter.Write(filter.Expression)})");
            case ParameterCriterion { Values: [var value] } when value is TextValue or TokenValue { System: null, Code: not null }:
                var name = value is TextValue text ? text.Text : ((TokenValue)value).Code!;
                var pairs = node.Criteria.Skip(1).Cast<RawCriterion>()
                    .Select(r => IsSimple(r.Name) && IsSimple(r.Value) && !level.HasFlag(Explicit.Quotes) ? $"{r.Name}={r.Value}" : Quoted($"{r.Name}={r.Value}"))
                    .ToList();
                return new Phrase($"using query {(IsSimple(name) ? name : Quoted(name))}{(pairs.Count > 0 ? " with " + List(pairs, "and") : string.Empty)}");
            default:
                return null;
        }
    }

    // "for patients named Smith", "with an observation with code X", "with a GP named Jones".
    private Phrase? LinkWords(IReadOnlyList<string> types, Link link, Explicit level)
    {
        var (noun, plural) = (string.Empty, string.Empty);
        string lead;
        var via = false;
        var named = false;
        var both = false;
        string code;
        switch (link.Step)
        {
            case HasStep has:
                code = has.ReferenceCode;
                (noun, plural) = Nouns(has.SourceType, link, level);

                // A link from a type to itself goes both ways: only "referred to by" and "whose" are one way alone.
                both = IsLink(types, has.SourceType, code, reverse: false);
                lead = both || level.HasFlag(Explicit.ReferredTo) ? "referred to by " : "with ";
                via = both || !IsTheLink(types, has.SourceType, code, reverse: true);
                break;
            case ChainStep chain:
                code = chain.Code;
                var targets = LinkResolver.Targets(_definitions, types, code);
                if (targets.Count == 0 || (chain.TargetType is not null && targets.Count == 1))
                {
                    return null;
                }

                var name = level.HasFlag(Explicit.Codes) ? code : Name(code);
                var target = chain.TargetType ?? (targets.Count == 1 ? targets[0] : null);
                if (target is not null)
                {
                    (noun, plural) = Nouns(target, link, level);
                }

                both = target is not null && chain.TargetType is not null && IsLink(types, target, code, reverse: true);
                if (level.HasFlag(Explicit.Whose) || (both && !level.HasFlag(Explicit.ReferredTo)))
                {
                    if (target is not null && chain.TargetType is not null)
                    {
                        lead = $"whose {name} is ";
                        break;
                    }

                    if (Possessive(name, link, level) is { } possessive)
                    {
                        return possessive;
                    }
                }

                if (level.HasFlag(Explicit.ReferredTo))
                {
                    return null;
                }

                var isType = vocabulary.Resources.Match([new Token(name, 0, name.Length, false)], 0).Any();
                if (target is null || (chain.TargetType is null && !level.HasFlag(Explicit.Via) && !isType))
                {
                    // "with a GP named Jones": the name of the link stands for the resource.
                    if (isType)
                    {
                        return Possessive(name, link, level);
                    }

                    (lead, noun, named) = ("with ", $"{ResourceNames.Article(name)} {name}", true);
                    break;
                }

                via = !IsTheLink(types, target, code, reverse: false);
                (lead, noun) = target == "Patient" ? ("for ", plural) : ("with ", noun);
                break;
            default:
                return null;
        }

        if (Inner(link, level & ~Explicit.Closed) is not { } inner)
        {
            return null;
        }

        var viaWords = !lead.StartsWith("whose ", StringComparison.Ordinal) && (via || level.HasFlag(Explicit.Via)) && !named
            ? $" via {(level.HasFlag(Explicit.Codes) ? code : Name(code))}"
            : string.Empty;

        // What is said with "with" about a resource of the same type could be about either of them.
        var brackets = (level & (Explicit.Brackets | Explicit.Closed)) != 0 || (both && inner.Contains(" with ", StringComparison.Ordinal));
        var said = noun + viaWords + inner;
        return new Phrase(lead + (brackets ? $"({said})" : said))
        {
            With = lead == "with ",
            Linked = true,
            Open = !brackets,
            Nested = link.Inner.Any(n => n is Link),
        };
    }

    // A type as "a female patient" and "female patients".
    private (string One, string Many) Nouns(string type, Link link, Explicit level)
    {
        var one = string.Join(' ', ResourceNames.Words(type));
        var many = vocabulary.Resources.Plural(type);
        if (HasAdjective(link, level) is { } adjective)
        {
            (one, many) = ($"{adjective} {one}", $"{adjective} {many}");
        }

        return ($"{ResourceNames.Article(one)} {one}", many);
    }

    private string? HasAdjective(Link link, Explicit level) =>
        link.Inner.Count > 0 && link.Types.Count == 1 && (level & (Explicit.Codes | Explicit.Systems)) == 0 && link.Step is not ChainStep { TargetType: null }
            ? Adjective(link.Types, link.Inner[0])
            : null;

    // "whose subject is named peter", "whose subject's status is active".
    private Phrase? Possessive(string name, Link link, Explicit level)
    {
        if (link.Inner is not [Conditions { Own: [{ } own] } condition] || Words(link.Types, condition, level) is not { } words)
        {
            return null;
        }

        var inner = words.Text.StartsWith("named ", StringComparison.Ordinal) || words.Text.StartsWith("born ", StringComparison.Ordinal) ? $"whose {name} is {words.Text}"
            : own.Modifier != Modifier.Missing && NameAndValue(link.Types, [own], level) is { } said ? $"whose {name}'s {said.Name} is {said.Value}"
            : null;
        return inner is null ? null : new Phrase(inner) { Linked = true, Open = true };
    }

    // What is said about a linked resource, with a space before it. Only the last thing can be about another linked resource
    // without brackets around that.
    private string? Inner(Link link, Explicit level)
    {
        var text = string.Empty;
        Phrase? before = null;
        var nodes = HasAdjective(link, level) is null ? link.Inner : [.. link.Inner.Skip(1)];
        for (var i = 0; i < nodes.Count; i++)
        {
            var last = i + 1 == nodes.Count;
            if (Words(link.Types, nodes[i], nodes[i] is Link && !last ? level | Explicit.Brackets : level) is not { } words)
            {
                return null;
            }

            text += before is null ? $" {words.Text}"
                : before is { With: true, Linked: false, HasOr: false } && words is { With: true, Linked: false } ? $" and {words.Text["with ".Length..]}"
                : $" and {words.Text}";
            before = words;
        }

        return text;
    }

    private bool IsLink(IReadOnlyList<string> types, string type, string code, bool reverse) =>
        types.Any(t => LinkResolver.AllLinks(_definitions, t, type).Any(l => l.Reverse == reverse && l.Parameter.Code == code));

    // True when the link is the one that the words "with a T" give, on each of the types.
    private bool IsTheLink(IReadOnlyList<string> types, string type, string code, bool reverse) =>
        types.All(t => LinkResolver.Resolve(_definitions, t, type) is [var choice] && choice.Reverse == reverse && choice.Parameter.Code == code);
}
