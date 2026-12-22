using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>
/// Finds the words of English that give a part of a request: a type, a parameter, a prefix or a value. A word counts only
/// for a part that the request has, so a word that the parser did not read, such as a misspelt type, has no role (R251).
/// </summary>
internal static class WordRoles
{
    // The words of a comparison, such as "after" and "at least".
    private static readonly PhraseTable<bool> Comparisons = new(
        EnglishParser.CompareWords.Phrases
            .Concat(EnglishParser.AfterWords.Phrases)
            .Concat(EnglishParser.AgeOnlyWords.Phrases)
            .Concat(EnglishParser.AgeAfterWords.Phrases)
            .Select(p => (p, true)));

    // Words that the parser reads as a parameter of their own.
    private static readonly (string Word, string Code)[] OwnWords =
    [
        ("named", "name"), ("born", "birthdate"), ("aged", "birthdate"), ("older", "birthdate"), ("younger", "birthdate"),
        .. EnglishParser.TruthWords.Select(t => (t.Word, t.Code)),
        .. EnglishParser.VerbCodes,
    ];

    // "value" and the other names that stand for the value parameters, such as value-quantity.
    private static readonly PhraseTable<string> ValueGroups = new(ParameterNames.ValueGroups
        .SelectMany(g => new[] { (g, g), (g.Replace('-', ' '), g) }));

    // A comparison word counts when a number or a date follows it within this many tokens, as in "in the last 7 days".
    private const int ComparisonReach = 4;

    /// <summary>The words of each request, and of those only the ones that every request shares. In order.</summary>
    public static IReadOnlyList<WordSpan> Find(string text, IReadOnlyList<SearchRequest> requests, Vocabulary vocabulary)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var (tokens, error) = Tokenizer.Tokenize(text);
        if (error is not null)
        {
            return [];
        }

        var each = requests.Select(r => Find(tokens, Parts.Of(r, vocabulary.Definitions), vocabulary)).ToList();
        return [.. each[0].Where(span => each.TrueForAll(other => other.Contains(span)))];
    }

    private static List<WordSpan> Find(IReadOnlyList<Token> tokens, Parts parts, Vocabulary vocabulary)
    {
        var spans = new List<WordSpan>();
        WordRole? last = null;
        for (var i = 0; i < tokens.Count;)
        {
            if (Match(tokens, i, parts, vocabulary, last) is ({ } role, var next))
            {
                spans.Add(new WordSpan(tokens[i].Start, tokens[next - 1].End - tokens[i].Start, role));
                (i, last) = (next, role);
            }
            else
            {
                (i, last) = (i + 1, null);
            }
        }

        return spans;
    }

    private static (WordRole? Role, int Next) Match(IReadOnlyList<Token> tokens, int i, Parts parts, Vocabulary vocabulary, WordRole? last)
    {
        var token = tokens[i];
        if (token.Quoted)
        {
            return (WordRole.Value, i + 1);
        }

        if (Longest(vocabulary.Resources.Match(tokens, i).Where(m => parts.Types.Contains(m.Type)).Select(m => m.Next)) is { } type)
        {
            return (WordRole.Type, type);
        }

        var names = parts.Types.SelectMany(t => vocabulary.Parameters.Match(t, tokens, i))
            .Where(m => parts.Codes.Contains(m.Name.Code)).Select(m => m.Next)
            .Concat(ValueGroups.Match(tokens, i).Where(m => parts.Codes.Any(c => c.StartsWith(m.Value + "-", StringComparison.Ordinal))).Select(m => m.Next))
            .Concat(OwnWords.Where(w => token.Is(w.Word) && parts.Codes.Contains(w.Code)).Select(_ => i + 1));
        if (Longest(names) is { } name)
        {
            return (WordRole.Name, name);
        }

        if (parts.HasPrefix && Longest(Comparisons.Match(tokens, i).Select(m => m.Next).Where(n => NumberFollows(tokens, n))) is { } comparison)
        {
            return (WordRole.Prefix, comparison);
        }

        if (Longest(vocabulary.CodeSystems.Match(tokens, i).Where(m => parts.Systems.Contains(m.System.Url)).Select(m => m.Next)) is { } system)
        {
            return (WordRole.Value, system);
        }

        var isValue = parts.Values.Contains(token.Text)
            || (parts.HasNumbers && IsNumber(token.Text))
            || (parts.HasNumbers && last == WordRole.Value && i > 0 && IsNumber(tokens[i - 1].Text) && Vocabulary.IsUnitWord(token.Text));
        return isValue ? (WordRole.Value, i + 1) : (null, i);
    }

    private static int? Longest(IEnumerable<int> ends) => ends.Select(e => (int?)e).Max();

    private static bool NumberFollows(IReadOnlyList<Token> tokens, int from)
    {
        for (var i = from; i < tokens.Count && i < from + ComparisonReach; i++)
        {
            if (IsNumber(tokens[i].Text))
            {
                return true;
            }
        }

        return false;
    }

    // A number, a date or a position, such as 5.4, -3, 01/02/1980, 2024-01-01 or 52.48,-1.89.
    private static bool IsNumber(string word)
    {
        var at = word.Length > 1 && word[0] is '-' or '+' or '>' or '<' ? 1 : 0;
        return at < word.Length && char.IsAsciiDigit(word[at]);
    }

    /// <summary>The types, the parameter codes, the code systems and the values of a request.</summary>
    private sealed class Parts
    {
        public HashSet<string> Types { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Codes { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Systems { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>True when a value has a prefix, such as gt.</summary>
        public bool HasPrefix { get; private set; }

        /// <summary>True when a value is a number, a date, a quantity or a position.</summary>
        public bool HasNumbers { get; private set; }

        public static Parts Of(SearchRequest request, FhirDefinitions definitions)
        {
            var parts = new Parts();
            IReadOnlyList<string> scope = request.Scope switch
            {
                TypeScope s => [s.ResourceType],
                AllTypesScope s => s.Types,
                CompartmentScope s => s.ResourceType is null ? [s.Compartment] : [s.Compartment, s.ResourceType],
                _ => [],
            };
            parts.Types.UnionWith(scope);
            if (request.Scope is CompartmentScope compartment)
            {
                parts.Values.Add(compartment.Id);
            }

            foreach (var criterion in request.Criteria)
            {
                parts.Add(criterion, scope, definitions);
            }

            foreach (var include in request.Includes)
            {
                parts.Codes.Add(include.Code);
                if (include.SourceType is { } source)
                {
                    parts.Types.Add(source);
                    parts.Types.UnionWith(include.TargetType is { } target ? [target] : Targets(definitions, [source], include.Code));
                }
            }

            var options = request.Options;
            parts.Codes.UnionWith(options.Sort.Select(s => s.Code));
            parts.Values.UnionWith(options.Elements);
            parts.Values.UnionWith(new[] { options.Count, options.MaxResults }.OfType<int>().Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (options.Breakdown is { } breakdown)
            {
                parts.Codes.UnionWith(breakdown.Groups.Select(g => g.Code));
                parts.Codes.UnionWith(breakdown.Measures.Select(m => m.Code).OfType<string>());
            }

            return parts;
        }

        private void Add(Criterion criterion, IReadOnlyList<string> scope, FhirDefinitions definitions)
        {
            switch (criterion)
            {
                case ParameterCriterion parameter:
                    var types = scope;
                    foreach (var step in parameter.Steps)
                    {
                        types = step switch
                        {
                            ChainStep chain => chain.TargetType is { } target ? [target] : Targets(definitions, types, chain.Code),
                            HasStep has => [has.SourceType],
                            _ => types,
                        };
                        Codes.Add(step is ChainStep c ? c.Code : ((HasStep)step).ReferenceCode);
                        Types.UnionWith(types);
                    }

                    Codes.Add(parameter.Code);

                    // The parts of a composite, such as code and value-quantity of code-value-quantity.
                    Codes.UnionWith(types.Select(t => definitions.Find(t, parameter.Code)).OfType<ParameterDefinition>()
                        .SelectMany(p => p.Components).Select(c => c.Code));
                    foreach (var value in parameter.Values)
                    {
                        Add(value);
                    }

                    break;

                case RawCriterion raw:
                    Codes.Add(raw.Name);
                    Values.Add(raw.Value);
                    break;

                case FilterCriterion filter:
                    Add(filter.Expression);
                    break;
            }
        }

        // A long filter nests deeply, so it is walked with a stack of its own and not by recursion.
        private void Add(FilterExpression expression)
        {
            var pending = new Stack<FilterExpression>();
            pending.Push(expression);
            while (pending.Count > 0)
            {
                switch (pending.Pop())
                {
                    case FilterTest test:
                        foreach (var step in test.Path)
                        {
                            Codes.Add(step.Code);
                            if (step.Where is { } where)
                            {
                                pending.Push(where);
                            }
                        }

                        Values.Add(test.Value);
                        HasPrefix |= test.Operator is FilterOperator.Gt or FilterOperator.Lt or FilterOperator.Ge or FilterOperator.Le
                            or FilterOperator.Sa or FilterOperator.Eb or FilterOperator.Ap;
                        HasNumbers |= IsNumber(test.Value);
                        break;
                    case FilterAnd and:
                        pending.Push(and.Right);
                        pending.Push(and.Left);
                        break;
                    case FilterOr or:
                        pending.Push(or.Right);
                        pending.Push(or.Left);
                        break;
                    case FilterNot not:
                        pending.Push(not.Inner);
                        break;
                }
            }
        }

        private void Add(SearchValue value)
        {
            switch (value)
            {
                case TextValue text:
                    Values.Add(text.Text);
                    break;
                case OrderedValue ordered:
                    Values.Add(ordered.Literal);
                    HasPrefix |= ordered.Prefix is not null;
                    HasNumbers = true;
                    break;
                case TokenValue token:
                    AddOptional(token.Code);
                    AddSystem(token.System);
                    break;
                case TypedIdentifierValue identifier:
                    Values.Add(identifier.Value);
                    Values.Add(identifier.Code);
                    AddSystem(identifier.System);
                    break;
                case QuantityValue quantity:
                    Values.Add(quantity.Number);
                    AddOptional(quantity.Unit);
                    HasPrefix |= quantity.Prefix is not null;
                    HasNumbers = true;
                    break;
                case ReferenceValue reference:
                    Values.Add(reference.Id);
                    break;
                case UrlReferenceValue url:
                    Values.Add(url.Url);
                    break;
                case CompositeValue composite:
                    foreach (var part in composite.Parts)
                    {
                        Add(part);
                    }

                    break;
                case NearValue near:
                    AddOptional(near.Units);
                    HasNumbers = true;
                    break;
            }
        }

        private void AddOptional(string? value)
        {
            if (value is not null)
            {
                Values.Add(value);
            }
        }

        private void AddSystem(string? system)
        {
            if (system is not null)
            {
                Systems.Add(system);
            }
        }

        private static IReadOnlyList<string> Targets(FhirDefinitions definitions, IEnumerable<string> types, string code) =>
            [.. types.Select(t => definitions.Find(t, code)).OfType<ParameterDefinition>().Where(p => !p.AnyTarget).SelectMany(p => p.Targets).Distinct()];
    }
}
