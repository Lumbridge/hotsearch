using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Simple clauses: "with gender male", "whose gender is male", "named Smith", "with any LOINC code", and after "and"
// or a comma, "gender male" and "any LOINC code".
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<string> WithWords =
        new(
        [
            ("with", "with"), ("having", "having"), ("who have", "who have"), ("that have", "that have"),
            ("who has", "who has"), ("that has", "that has"), ("which have", "which have"), ("which has", "which has"),
        ]);

    private static readonly PhraseTable<string> IsWords = new([("is", "is"), ("are", "are")]);

    private enum IsForm
    {
        // "with gender male"
        None,

        // "whose gender is male"
        Required,

        // "and gender male" or "and gender is male"
        Optional,
    }

    private IEnumerable<(Draft Draft, int Next)> SimpleClause(Draft draft, int position, bool afterConnector)
    {
        foreach (var (_, next) in WithWords.Match(_tokens, position))
        {
            foreach (var result in NameAndValue(draft, position, next, IsForm.None))
            {
                yield return result;
            }

            // "with a value over 10". "With a GP 5" and "with an active observation" have a noun, which is
            // another clause (R253).
            if ((IsWord(next, "a") || IsWord(next, "an")) && Names(draft, next + 1).Any(n => TakesArticle(n.Parameter)))
            {
                foreach (var result in NameAndValue(draft, position, next + 1, IsForm.None, article: true))
                {
                    yield return result;
                }
            }

            foreach (var result in AnyCodeOfSystem(draft, position, next))
            {
                yield return result;
            }
        }

        if (IsWord(position, "whose"))
        {
            foreach (var result in NameAndValue(draft, position, position + 1, IsForm.Required))
            {
                yield return result;
            }
        }

        if (IsWord(position, "named"))
        {
            foreach (var result in Named(draft, position))
            {
                yield return result;
            }
        }

        if (afterConnector)
        {
            foreach (var result in NameAndValue(draft, position, position, IsForm.Optional))
            {
                yield return result;
            }

            foreach (var result in AnyCodeOfSystem(draft, position, position))
            {
                yield return result;
            }
        }
    }

    // A parameter name, then "is" or "are" if the form needs it, then a value.
    private IEnumerable<(Draft Draft, int Next)> NameAndValue(Draft draft, int clauseStart, int position, IsForm isForm, bool article = false)
    {
        var names = Names(draft, position);
        if (names.Count == 0)
        {
            UnknownName(draft, clauseStart, position);
            yield break;
        }

        foreach (var (parameter, system, nameEnd) in names)
        {
            // "with a surname of Smith" and "with value of 10", but "identifier of type" (R253).
            var valueAt = isForm == IsForm.None && IsWord(nameEnd, "of") && nameEnd + 1 < _tokens.Count && !IsWord(nameEnd + 1, "type") ? nameEnd + 1 : nameEnd;
            if (article && (!TakesArticle(parameter) || (EndsClause(valueAt) && !StartsUnnamed(valueAt))))
            {
                continue;
            }

            // A longer name at the same position, such as "family name" against "family".
            var longer = names.Where(n => n.Next > nameEnd).Select(n => n.Next).ToList();
            foreach (var value in ModifiedValues(draft, parameter, position, valueAt, system, isForm))
            {
                // The value words finish the longer name: "family name" is not family=name.
                if (value.From == nameEnd && longer.Any(end => end <= value.To))
                {
                    continue;
                }

                var result = draft;
                if (value.Warning == ValueWarning.WordAsCode)
                {
                    // The suggestion searches the text: "code text headache". It is given only for a plain code.
                    var plain = value.Modifier is null && !value.Negated;
                    result = result.Add(Message(
                        Severity.Warning,
                        MessageCodes.WordUsedAsCode,
                        $"\"{_tokens[value.From].Text}\" is used as a code of {parameter.Code}. A code is not a word: give the code, such as LOINC 1234-5, or search the text of the code.",
                        position,
                        value.To,
                        plain ? [Original(position, nameEnd) + " text" + _text[_tokens[nameEnd - 1].End.._tokens[value.To - 1].End]] : []));
                }
                else if (value.Warning == ValueWarning.WordAsId)
                {
                    result = result.Add(WordAsId(draft, parameter, clauseStart, position, nameEnd, value));
                }
                else if (value.Warning == ValueWarning.WordAsText && value.Modifier is null && !value.Negated)
                {
                    // The suggestion names the coded value: "value concept positive".
                    result = result.Add(WordAsText(
                        parameter.Code,
                        position,
                        value.To,
                        [Original(position, nameEnd) + " concept" + _text[_tokens[nameEnd - 1].End.._tokens[value.To - 1].End]]));
                }

                var reader = new ItemReader(parameter, value.Negated ? null : value.Modifier, value.Negated) { IdentifierSystem = system };
                yield return (Criterion(result, parameter.Code, value, clauseStart, position, nameEnd, reader), value.Next);
            }
        }
    }

    private static bool TakesArticle(ParameterDefinition parameter) => parameter.Type != ParameterType.Reference && !IsBoolean(parameter);

    // R215: "value positive" searches the text with value-string, and not the codes of a coded value. The text names no word
    // of the value.
    private Message WordAsText(string group, int from, int to, IReadOnlyList<string> suggestions) => Message(
        Severity.Warning,
        MessageCodes.ValueAsText,
        $"A word with no quotes is searched as text here, with {group}-string, and not as a code: {group}-concept searches the codes of a coded value. To search those, write \"{group} concept\".",
        from,
        to,
        suggestions);

    // "with GP Smith": the warning that Smith is an id, with the text that searches by name (R62) when a resource that
    // the parameter refers to has a name.
    private Message WordAsId(Draft draft, ParameterDefinition parameter, int clauseStart, int nameFrom, int nameTo, ValueParse value)
    {
        var text = $"\"{_tokens[value.From].Text}\" is read as the id of a resource, not as its name.";
        var targets = Reachable(draft.Noun, parameter);
        if (value.Modifier is not null || value.Needs != ListNeeds.None || value.From != value.Head
            || !targets.Any(t => _vocabulary.Definitions.Find(t, "name") is { Type: ParameterType.String }))
        {
            return Message(Severity.Warning, MessageCodes.WordUsedAsId, text, value.From, value.To);
        }

        // "whose GP is Smith": only the value changes.
        var named = $"named {AsValue(value.From)}";
        if (value.From > nameTo)
        {
            return Message(
                Severity.Warning, MessageCodes.WordUsedAsId, $"{text} To search by name, write \"{named}\".", value.From, value.To, [named]);
        }

        // "an endpoint" is a noun, which can be linked in more ways than the parameter.
        var name = Original(nameFrom, nameTo);
        var lead = clauseStart < nameFrom ? Original(clauseStart, nameFrom) : "with";
        var isNoun = _vocabulary.Resources.Match(_tokens, nameFrom)
            .Where(t => t.Next == nameTo && draft.Types.Count == 1)
            .Select(t => LinkResolver.Resolve(_vocabulary.Definitions, draft.Types[0], t.Type))
            .Any(links => links.Count > 0 && links is not [{ Reverse: false } only] || links is [var one] && one.Parameter.Code != parameter.Code);
        var suggestion = isNoun ? $"whose {name} is {named}" : $"{lead} {ResourceNames.Article(name)} {name} {named}";
        return Message(
            Severity.Warning, MessageCodes.WordUsedAsId, $"{text} To search by name, write \"{suggestion}\".", clauseStart, value.To, [suggestion]);
    }

    // "named Smith": the name parameter.
    private IEnumerable<(Draft Draft, int Next)> Named(Draft draft, int position)
    {
        if (FindParameter(draft, "name") is not { } parameter)
        {
            if (CannotRead(draft.Noun, "name", position, position + 1))
            {
                yield break;
            }

            Fail(position, Specific, Error(
                MessageCodes.UnknownParameter, $"{Subject(draft)} has no name parameter.", position, position + 1));
            yield break;
        }

        var outer = AboutOuter(draft, draft.Noun, Described(draft), "named", "name", n => ParameterOf(n, "name") is not null);
        foreach (var value in ModifiedValues(draft, parameter, position, position + 1, null, IsForm.None))
        {
            var result = Criterion(draft, parameter.Code, value, position, -1, -1);
            yield return (result with { List = result.List! with { Outer = outer } }, value.Next);
        }
    }

    // The resource that "named" or "whose" here would describe: what an include straight before brings in, or the innermost
    // open noun. One that is given by its id, as in "an observation with id 5", needs no description (R191).
    private Noun Described(Draft draft) =>
        _included ?? _open.FirstOrDefault(n => !IsGivenById(draft, n)) ?? draft.Noun;

    // True for a linked noun with its id straight after it.
    private bool IsGivenById(Draft draft, Noun noun)
    {
        if (noun.Parent is null)
        {
            return false;
        }

        for (var node = draft.Criteria; node is not null && node.Count > noun.CriteriaBefore; node = node.Tail)
        {
            Step();
            if (ReferenceEquals(node.Head.Noun, noun) && node.Head.Criterion is ParameterCriterion { Code: "_id", Modifier: null }
                && node.Head.Start == _tokens[noun.To].Start)
            {
                return true;
            }
        }

        return false;
    }

    // The warning for a clause about a noun around the one that it would describe, which does not have what the clause names
    // (R173, R189, R190); else null. After a comma, the clause is about the subject or the noun of the bracket, so that
    // form is suggested only when the clause is already about it.
    private OuterClause? AboutOuter(Draft draft, Noun owner, Noun described, string words, string name, Func<Noun, bool> has)
    {
        var around = described.Parent;
        while (around is not null && !ReferenceEquals(around, owner))
        {
            Step();
            around = around.Parent;
        }

        if (around is null || Has(described, has))
        {
            return null;
        }

        var without = described.Types.Count == 1 ? ResourceNames.WithArticle(described.Types[0])
            : ReferenceEquals(described, _included) ? IncludedWords(described)
            : NounWords(described);
        return new OuterClause(
            MessageCodes.ClauseOfOuter,
            words,
            $"is read as the {name} of {OwnerWords(owner)}, because {without} cannot be searched by {name}.",
            ReferenceEquals(owner, Floor(draft)));
    }

    // True when the noun has something, or when one of the types that it can be has it. Types can have a parameter with
    // one name and different values, which the noun as a whole cannot read.
    private static bool Has(Noun noun, Func<Noun, bool> has) =>
        noun.AnyType ? noun.Types.Any(t => has(new Noun(-1, [t]))) : has(noun);

    private static string OwnerWords(Noun noun) =>
        noun is { AnyType: false, Types: { Count: > 1 } types }
            ? "the " + string.Join(" or ", types.Select(t => string.Join(' ', ResourceNames.Words(t))))
            : NounWords(noun);

    // The warning about the clause between two tokens. The comma goes before any "and" or "or".
    private Message OfOuter(OuterClause outer, int clauseStart, int end)
    {
        var from = clauseStart - (IsWord(clauseStart - 1, "and") || IsWord(clauseStart - 1, "or") ? 1 : 0);
        return Message(
            Severity.Warning,
            outer.Code,
            $"\"{outer.Words ?? Original(clauseStart, end)}\" {outer.Text}",
            from,
            end,
            outer.AfterComma ? [", " + Original(from, end)] : []);
    }

    // "any LOINC code": any code of the system.
    private IEnumerable<(Draft Draft, int Next)> AnyCodeOfSystem(Draft draft, int clauseStart, int position)
    {
        if (!IsWord(position, "any"))
        {
            yield break;
        }

        foreach (var (system, next) in _vocabulary.CodeSystems.Match(_tokens, position + 1))
        {
            if (next == _tokens.Count)
            {
                Fail(next, Specific, Error(MessageCodes.Incomplete, $"Name the parameter after {system.Name}, such as \"any {system.Name} code\".", next - 1, next));
            }

            foreach (var (parameter, identifierSystem, end) in Names(draft, next))
            {
                if (identifierSystem is null && parameter.Type == ParameterType.Token && HasFixedCodes(parameter))
                {
                    Fail(next, Specific, Error(
                        MessageCodes.SystemNotAllowed,
                        $"{parameter.Code} takes only its own codes, so a code system cannot be named.",
                        position + 1,
                        end));
                }
                else if (identifierSystem is null && parameter.Type == ParameterType.Token)
                {
                    var value = new ValueParse(new TokenValue(system.Url, null), position + 1, next, end, false);
                    yield return (Criterion(draft, parameter.Code, value, clauseStart, next, end), end);
                }
            }
        }
    }

    /// <summary>
    /// The draft with the criterion of a value, with the spans of its clause, name and value: two criteria when the
    /// value has a second one, such as <c>between</c>. A comparison sets <see cref="Draft.LastComparison"/>, a date
    /// that needs an order of day and month sets <see cref="Draft.DateOrder"/>, and the value's notes are added.
    /// </summary>
    /// <param name="draft">The draft.</param>
    /// <param name="code">The parameter code, unless the value gives its own.</param>
    /// <param name="value">The value.</param>
    /// <param name="clauseStart">The first token of the clause.</param>
    /// <param name="nameFrom">The first token of the parameter name, or -1 when the clause names no parameter.</param>
    /// <param name="nameTo">The token after the name.</param>
    /// <param name="reader">How more values of a list are read, or null to read them as this one.</param>
    private Draft Criterion(Draft draft, string code, ValueParse value, int clauseStart, int nameFrom, int nameTo, ItemReader? reader = null)
    {
        var named = code;
        code = value.Code ?? code;
        var start = _tokens[clauseStart].Start;
        var parsed = new ParsedCriterion(new ParameterCriterion(draft.Noun.Steps, code, value.Modifier, [value.Value]), start, _tokens[value.Next - 1].End - start, draft.Noun)
        {
            ValueStart = _tokens[value.From].Start,
            ValueLength = _tokens[value.To - 1].End - _tokens[value.From].Start,
            LinkType = reader?.LinkType,
        };
        if (nameFrom >= 0)
        {
            parsed = parsed with { NameStart = _tokens[nameFrom].Start, NameLength = _tokens[nameTo - 1].End - _tokens[nameFrom].Start };
        }

        var result = draft.Add(parsed);
        if (CapitalInName(draft.Noun, code, nameFrom, nameTo, value) is { } capital)
        {
            result = result.Add(capital);
        }

        if (value.Second is { } second)
        {
            result = result.Add(parsed with { Criterion = new ParameterCriterion(draft.Noun.Steps, code, value.Modifier, [second]) });
        }

        Message? openNote = null;
        foreach (var note in value.Notes)
        {
            result = result.Add(note);
            openNote = note.Code == MessageCodes.IncludesLaterDates ? note : null;
        }

        var quantities = new[] { value.Value, value.Second }.OfType<QuantityValue>().ToList();
        var compared = value.Value is OrderedValue or QuantityValue && FindParameter(draft, code) is { } parameter
            ? new LastComparison(
                parameter,
                value.IsAge,
                openNote,
                quantities.FirstOrDefault(q => q.Unit is not null),
                quantities.Count > 0 && quantities.All(q => q is { Unit: null, System: null })
                    ? [new UnitlessValue(value.From, value.To, quantities.Count)]
                    : [])
            : null;
        return result with
        {
            OpenValue = value.Open ? value.Next - 1 : -1,
            DateOrder = value.Order == DateOrder.Unknown ? draft.DateOrder : value.Order,
            LastComparison = compared,
            List = NewList(draft, named, code, value, clauseStart, nameFrom, nameTo, reader),
        };
    }

    // R214: "address State Street" is address-state, but the capital can begin the value of a shorter name that takes text:
    // the warning suggests "address "State Street"". Only when the value follows the name and is not in quotes. The text
    // names no word of the value.
    private Message? CapitalInName(Noun noun, string code, int nameFrom, int nameTo, ValueParse value)
    {
        if (nameFrom < 0 || nameTo - nameFrom < 2 || value.From != nameTo || _tokens[value.From].Quoted || StartsWithCapital(nameFrom))
        {
            return null;
        }

        for (var capital = nameFrom + 1; capital < nameTo; capital++)
        {
            if (!StartsWithCapital(capital))
            {
                continue;
            }

            var shorter = NamesOf(noun, nameFrom).FirstOrDefault(n => n.Next == capital && n.Parameter.Type is ParameterType.String or ParameterType.Token).Parameter;
            return shorter is null ? null : Message(
                Severity.Warning,
                MessageCodes.NameOrValue,
                $"This is read as {code}, but a later word of the name has a capital, so it may begin a value of {shorter.Code}. If it does, put the value in quotes.",
                nameFrom,
                value.To,
                [$"{Original(nameFrom, capital)} {Quote(capital, value.To)}"]);
        }

        return null;

        bool StartsWithCapital(int position) => _tokens[position].Text is [var first, ..] && char.IsUpper(first);
    }

    // The parameter names at the position that the draft's noun has.
    private List<(ParameterDefinition Parameter, string? System, int Next)> Names(Draft draft, int position) => NamesOf(draft.Noun, position);

    // The parameters of nouns with several types, by the types and the code.
    private readonly Dictionary<(string Types, string Code), ParameterDefinition?> _parameters = [];

    // The codes that some of the types after a chain with no type have, when another of them takes any code.
    private readonly Dictionary<ParameterDefinition, HashSet<string>> _someCodes = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<(string Types, int Position), List<(ParameterDefinition Parameter, string? System, int Next)>> _names = [];

    private List<(ParameterDefinition Parameter, string? System, int Next)> NamesOf(Noun noun, int position)
    {
        if (!_names.TryGetValue((noun.Key, position), out var names))
        {
            names = NamesOf(noun, _tokens, position);
            _names[(noun.Key, position)] = names;
        }

        return names;
    }

    // The parameter names at a position of any tokens. The names of every type count, so that the order of the types does
    // not matter; a search of all types has only the common parameters, which every type names the same way.
    private List<(ParameterDefinition Parameter, string? System, int Next)> NamesOf(Noun noun, IReadOnlyList<Token> tokens, int position)
    {
        var names = new List<(ParameterDefinition, string?, int)>();
        var seen = new HashSet<(string, string?, int)>();
        foreach (var type in noun.AllTypes ? noun.Types.Take(1) : noun.Types)
        {
            foreach (var (name, next) in _vocabulary.Parameters.Match(type, tokens, position))
            {
                if (!seen.Add((name.Code, name.IdentifierSystem, next)))
                {
                    continue;
                }

                if (ParameterOf(noun, name.Code) is { } parameter)
                {
                    names.Add((parameter, name.IdentifierSystem, next));
                }
                else if (ValueGroup(noun, name.Code) is { } group)
                {
                    names.Add((group, null, next));
                }
            }
        }

        return names;
    }

    // The parameter of the draft's noun with the code.
    private ParameterDefinition? FindParameter(Draft draft, string code) => ParameterOf(draft.Noun, code);

    // The parameter with the code as the types of the noun read it, in any order of the types; or null. Every type must
    // have it (R111), except after a chain with no type, where the types that have it count (R132).
    private ParameterDefinition? ParameterOf(Noun noun, string code)
    {
        if (noun.Types.Count < 2)
        {
            return noun.Types.Count == 0 ? null : _vocabulary.Definitions.Find(noun.Types[0], code);
        }

        // The same object each time, because a parameter of several types is made for them.
        if (!_parameters.TryGetValue((noun.Key, code), out var parameter))
        {
            parameter = SearchPaths.Shared(noun.Types, code, _vocabulary.Definitions, every: !noun.AnyType).Parameter;
            _parameters[(noun.Key, code)] = parameter;
            if (noun.AnyType && parameter is { Codes.Count: 0 })
            {
                var codes = noun.Types.Select(t => _vocabulary.Definitions.Find(t, code)).OfType<ParameterDefinition>().SelectMany(p => p.Codes).ToHashSet(StringComparer.Ordinal);
                if (codes.Count > 0)
                {
                    _someCodes[parameter] = codes;
                }
            }
        }

        return parameter;
    }

    // The open nouns, when the draft's noun is one of them; else only that noun.
    private List<Noun> OpenWith(Draft draft) => _open.Contains(draft.Noun) ? _open : [draft.Noun];

    // The types of a noun for a message, as in "gender is not a parameter of Observation".
    private static string TypeWords(Noun noun) =>
        noun.AnyType ? Some(noun.Types)
        : noun.AllTypes ? "a search of all types"
        : noun.Types.Count > 1 ? $"a search of {string.Join(" and ", noun.Types.Order(StringComparer.Ordinal))}"
        : string.Join(" and ", noun.Types);

    /// <summary>The types of the draft's noun at the start of a message.</summary>
    private static string Subject(Draft draft) => Sentence(TypeWords(draft.Noun));

    private static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Some(IReadOnlyList<string> types)
    {
        const int Most = 10;
        return types.Count <= Most ? string.Join(", ", types) : string.Join(", ", types.Take(Most)) + " and others";
    }

    private IEnumerable<string> PhrasesOf(Noun noun) =>
        (noun.AllTypes ? noun.Types.Take(1) : noun.Types).SelectMany(_vocabulary.Parameters.Phrases).Distinct(StringComparer.Ordinal);

    private void UnknownName(Draft draft, int clauseStart, int position)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(
                MessageCodes.Incomplete, "Give a parameter and a value, such as \"with gender male\".", clauseStart, position));
            return;
        }

        var token = _tokens[position];
        if (!IsPlainWord(position))
        {
            Fail(position, General, Error(MessageCodes.UnknownWord, $"\"{token.Text}\" is not a parameter name.", position, position + 1));
            return;
        }

        // The message is the same for each open noun, and the suggestions take time.
        if (!Keeps(position, Specific))
        {
            return;
        }

        var nouns = OpenWith(draft).Where(n => NamesOf(n, position).Count == 0).ToList();
        var types = string.Join(" or ", nouns.Select(TypeWords).Distinct(StringComparer.Ordinal));

        // A parameter that only some types of a noun have, or that they read differently (R88, R111, R132).
        foreach (var several in nouns.Where(n => n.Types.Count > 1))
        {
            foreach (var type in several.Types)
            {
                foreach (var (name, next) in _vocabulary.Parameters.Match(type, _tokens, position))
                {
                    if (CannotRead(several, name.Code, position, next))
                    {
                        return;
                    }
                }
            }
        }

        // "with observation with code X": a noun with no article.
        if (!IsWord(clauseStart, "whose") && _vocabulary.Resources.Match(_tokens, position).ToList() is { Count: > 0 } resources)
        {
            var (type, next) = resources.MaxBy(r => r.Next);
            if (nouns.Any(n => n.Types.Any(t => LinkResolver.AllLinks(_vocabulary.Definitions, t, type).Count > 0)))
            {
                var words = Original(position, next);
                if (!EndsClause(next))
                {
                    Fail(position, Specific, Error(
                        MessageCodes.UnknownParameter,
                        $"\"{words}\" is not a parameter of {types}. To give the id of one that is linked, write \"for {words}\".",
                        clauseStart,
                        next,
                        [$"for {words}"]));
                    return;
                }

                var noun = $"{ResourceNames.Article(words)} {words}";
                var suggestion = clauseStart < position || Parallel(draft, position).Count > 0 ? noun : $"with {noun}";
                Fail(position, Specific, Error(
                    MessageCodes.UnknownParameter,
                    $"\"{words}\" is not a parameter of {types}. To find those linked to one, write \"{suggestion}\".",
                    position,
                    next,
                    [suggestion]));
                return;
            }
        }

        Fail(position, Specific, Error(
            MessageCodes.UnknownParameter,
            nouns is [{ AllTypes: true }] ? $"\"{token.Text}\" is not a parameter that every type has." : $"\"{token.Text}\" is not a parameter of {types}.",
            position,
            position + 1,
            Query.Suggestions.For(token.Text, nouns.SelectMany(PhrasesOf))));
    }
}
