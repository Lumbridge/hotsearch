using HotSearch.Definitions;

namespace HotSearch.English;

// Simple clauses: "with gender male", "whose gender is male", "named Smith", "with any LOINC code", and after "and"
// or a comma, "gender male".
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<string> WithWords =
        new([("with", "with"), ("having", "having"), ("who have", "who have"), ("that have", "that have")]);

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
        }
    }

    // A parameter name, then "is" or "are" if the form needs it, then a value.
    private IEnumerable<(Draft Draft, int Next)> NameAndValue(Draft draft, int clauseStart, int position, IsForm isForm)
    {
        var names = Names(draft, position);
        if (names.Count == 0)
        {
            UnknownName(draft, clauseStart, position);
            yield break;
        }

        foreach (var (parameter, system, nameEnd) in names)
        {
            // A longer name at the same position, such as "family name" against "family".
            var longer = names.Where(n => n.Next > nameEnd).Select(n => n.Next).ToList();
            foreach (var value in ModifiedValues(draft, parameter, position, nameEnd, system, isForm))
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
                    result = result.Add(Message(
                        Severity.Warning,
                        MessageCodes.WordUsedAsId,
                        $"\"{_tokens[value.From].Text}\" is read as the id of a resource, not as its name.",
                        value.From,
                        value.To));
                }

                var reader = new ItemReader(parameter, value.Negated ? null : value.Modifier, value.Negated) { IdentifierSystem = system };
                yield return (Criterion(result, parameter.Code, value, clauseStart, position, nameEnd, reader), value.Next);
            }
        }
    }

    // "named Smith": the name parameter.
    private IEnumerable<(Draft Draft, int Next)> Named(Draft draft, int position)
    {
        if (FindParameter(draft, "name") is not { } parameter)
        {
            if (NotSharedReason(draft, "name") is { } reason)
            {
                NotShared(reason, position, position + 1);
                yield break;
            }

            Fail(position, Specific, Error(
                MessageCodes.UnknownParameter, $"{Subject(draft)} has no name parameter.", position, position + 1));
            yield break;
        }

        foreach (var value in ModifiedValues(draft, parameter, position, position + 1, null, IsForm.None))
        {
            yield return (Criterion(draft, parameter.Code, value, position, -1, -1), value.Next);
        }
    }

    // "with any LOINC code": any code of the system.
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
        var parsed = new ParsedCriterion(new ParameterCriterion([], code, value.Modifier, [value.Value]), start, _tokens[value.Next - 1].End - start, draft.Noun)
        {
            ValueStart = _tokens[value.From].Start,
            ValueLength = _tokens[value.To - 1].End - _tokens[value.From].Start,
        };
        if (nameFrom >= 0)
        {
            parsed = parsed with { NameStart = _tokens[nameFrom].Start, NameLength = _tokens[nameTo - 1].End - _tokens[nameFrom].Start };
        }

        var result = draft.Add(parsed);
        if (value.Second is { } second)
        {
            result = result.Add(parsed with { Criterion = new ParameterCriterion([], code, value.Modifier, [second]) });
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

    // The parameter names at the position that every type of the draft has.
    private List<(ParameterDefinition Parameter, string? System, int Next)> Names(Draft draft, int position)
    {
        var names = new List<(ParameterDefinition, string?, int)>();
        if (draft.Types.Count == 0)
        {
            return names;
        }

        // The names of every type, so that the order of the types does not matter. A search of all types has only the
        // common parameters, which every type names the same way.
        var matches = draft.AllTypes ? _vocabulary.Parameters.Match(draft.Types[0], _tokens, position)
            : draft.Types.SelectMany(t => _vocabulary.Parameters.Match(t, _tokens, position)).Distinct();
        foreach (var (name, next) in matches)
        {
            if (FindParameter(draft, name.Code) is { } parameter)
            {
                names.Add((parameter, name.IdentifierSystem, next));
            }
            else if (ValueGroup(draft, name.Code) is { } group)
            {
                names.Add((group, null, next));
            }
        }

        return names;
    }

    // The parameter as every type of the draft reads it, in any order of the types (R111); or null.
    private ParameterDefinition? FindParameter(Draft draft, string code) =>
        draft.Types.Count switch
        {
            0 => null,
            1 => _vocabulary.Definitions.Find(draft.Types[0], code),
            _ => Query.SearchPaths.Shared(draft.Types, code, _vocabulary.Definitions).Parameter,
        };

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

        // A parameter of some types of the search but not all (R88).
        if (draft.Types.Count > 1)
        {
            foreach (var type in draft.Types)
            {
                foreach (var (name, next) in _vocabulary.Parameters.Match(type, _tokens, position))
                {
                    if (NotSharedReason(draft, name.Code) is { } reason)
                    {
                        NotShared(reason, position, next);
                        return;
                    }
                }
            }
        }

        var phrases = draft.Types.Count == 0 ? []
            : draft.AllTypes ? _vocabulary.Parameters.Phrases(draft.Types[0])
            : [.. draft.Types.SelectMany(_vocabulary.Parameters.Phrases).Distinct().Order(StringComparer.Ordinal)];
        Fail(position, Specific, Error(
            MessageCodes.UnknownParameter,
            draft.AllTypes ? $"\"{token.Text}\" is not a parameter that every type has." : $"\"{token.Text}\" is not a parameter of {Subject(draft)}.",
            position,
            position + 1,
            Query.Suggestions.For(token.Text, phrases)));
    }
}
