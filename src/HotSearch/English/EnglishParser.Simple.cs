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
            var valueStart = nameEnd;
            if (isForm != IsForm.None && IsWords.Match(_tokens, nameEnd).Any())
            {
                valueStart++;
            }
            else if (isForm == IsForm.Required)
            {
                Fail(nameEnd, General, nameEnd < _tokens.Count
                    ? Error(MessageCodes.UnknownWord, $"Write \"is\" after {Original(position, nameEnd)}.", nameEnd, nameEnd + 1)
                    : Error(MessageCodes.Incomplete, $"Write \"is\" and a value after {Original(position, nameEnd)}.", nameEnd - 1, nameEnd));
                continue;
            }

            foreach (var value in Values(parameter, valueStart, system))
            {
                var result = draft;
                if (value.WordAsCode)
                {
                    result = result.Add(Message(
                        Severity.Warning,
                        MessageCodes.WordUsedAsCode,
                        $"\"{_tokens[valueStart].Text}\" is used as a code of {parameter.Code}. A code is not a word: give the code, such as LOINC 1234-5, or search the text of the code.",
                        position,
                        value.Next,
                        [Original(position, nameEnd) + " text" + _text[_tokens[nameEnd - 1].End.._tokens[value.Next - 1].End]]));
                }

                yield return (Criterion(result, parameter.Code, value, clauseStart), value.Next);
            }
        }
    }

    // "named Smith": the name parameter.
    private IEnumerable<(Draft Draft, int Next)> Named(Draft draft, int position)
    {
        if (FindParameter(draft, "name") is not { } parameter)
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownParameter, $"{string.Join(" and ", draft.Types)} has no name parameter.", position, position + 1));
            yield break;
        }

        foreach (var value in Values(parameter, position + 1, null))
        {
            yield return (Criterion(draft, parameter.Code, value, position), value.Next);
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
                if (identifierSystem is null && parameter.Type == ParameterType.Token && !IsBoolean(parameter))
                {
                    var value = new ValueParse(new TokenValue(system.Url, null), end, false, false);
                    yield return (Criterion(draft, parameter.Code, value, clauseStart), end);
                }
            }
        }
    }

    private Draft Criterion(Draft draft, string code, ValueParse value, int clauseStart)
    {
        var start = _tokens[clauseStart].Start;
        var criterion = new ParameterCriterion([], code, null, [value.Value]);
        return draft.Add(new ParsedCriterion(criterion, start, _tokens[value.Next - 1].End - start, draft.Noun)) with
        {
            OpenValue = value.Open ? value.Next - 1 : -1,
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

        foreach (var (name, next) in _vocabulary.Parameters.Match(draft.Types[0], _tokens, position))
        {
            if (FindParameter(draft, name.Code) is { } parameter)
            {
                names.Add((parameter, name.IdentifierSystem, next));
            }
        }

        return names;
    }

    // The parameter of the first type, when every type of the draft has it.
    private ParameterDefinition? FindParameter(Draft draft, string code) =>
        draft.Types.All(t => _vocabulary.Definitions.Find(t, code) is not null) && draft.Types.Count > 0
            ? _vocabulary.Definitions.Find(draft.Types[0], code)
            : null;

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

        var phrases = draft.Types.Count == 0 ? [] : _vocabulary.Parameters.Phrases(draft.Types[0]);
        Fail(position, Specific, Error(
            MessageCodes.UnknownParameter,
            $"\"{token.Text}\" is not a parameter of {string.Join(" and ", draft.Types)}.",
            position,
            position + 1,
            Query.Suggestions.For(token.Text, phrases)));
    }
}
