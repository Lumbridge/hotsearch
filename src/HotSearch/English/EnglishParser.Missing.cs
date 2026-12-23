using HotSearch.Definitions;

namespace HotSearch.English;

// Missing values (R41): "without a gender", "with no gender" and "having no gender" are :missing=true, "with any
// gender" is :missing=false, and "with any NHS number" is any identifier of the system. After "and" or a comma, "any
// gender" needs no "with". "with a gender" alone is an error that suggests "with any gender".
internal sealed partial class EnglishParser
{
    private static readonly string[] Articles = ["a", "an", "any"];

    private List<(Draft Draft, int Next)> MissingClause(Draft draft, int position, bool afterConnector)
    {
        if (IsWord(position, "without"))
        {
            var next = position + 1;
            if (Articles.Any(a => IsWord(next, a)))
            {
                next++;
            }

            return Missing(draft, position, next, true);
        }

        if (afterConnector && IsWord(position, "any"))
        {
            return Missing(draft, position, position + 1, false);
        }

        var results = new List<(Draft Draft, int Next)>();
        foreach (var (_, next) in WithWords.Match(_tokens, position))
        {
            if (IsWord(next, "no"))
            {
                results.AddRange(Missing(draft, position, next + 1, true));
            }
            else if (IsWord(next, "any"))
            {
                results.AddRange(Missing(draft, position, next + 1, false));
            }
            else if (IsWord(next, "a") || IsWord(next, "an"))
            {
                WithAName(draft, position, next);
            }
        }

        return results;
    }

    // The criteria of "without X" or "with any X".
    private List<(Draft Draft, int Next)> Missing(Draft draft, int clauseStart, int position, bool missing)
    {
        var results = new List<(Draft Draft, int Next)>();
        var names = Names(draft, position);
        if (names.Count == 0)
        {
            UnknownName(draft, clauseStart, position);
            return results;
        }

        foreach (var (parameter, system, end) in names)
        {
            if (_valueGroups.ContainsKey(parameter))
            {
                Fail(end, Specific, Error(
                    MessageCodes.BadValue,
                    $"\"{Original(position, end)}\" is several parameters. Name the kind of value, such as {parameter.Code}-quantity or {parameter.Code}-concept.",
                    position,
                    end));
                continue;
            }

            SearchValue value;
            Modifier? modifier = null;
            if (system is not null)
            {
                // "with any NHS number" is an identifier of the system; FHIR cannot say that there is none.
                if (missing)
                {
                    Fail(end, Specific, Error(
                        MessageCodes.BadValue,
                        $"FHIR cannot search for {Plural(draft)} with no {Original(position, end)}, only for those with no {parameter.Code} at all, as in \"without an {parameter.Code}\".",
                        clauseStart,
                        end));
                    continue;
                }

                value = new TokenValue(system, null);
            }
            else
            {
                (value, modifier) = (new BooleanValue(missing), Modifier.Missing);
            }

            var start = _tokens[clauseStart].Start;
            var parsed = new ParsedCriterion(new ParameterCriterion(draft.Noun.Steps, parameter.Code, modifier, [value]), start, _tokens[end - 1].End - start, draft.Noun)
            {
                NameStart = _tokens[position].Start,
                NameLength = _tokens[end - 1].End - _tokens[position].Start,
            };
            var list = new ListState(new ItemReader(parameter, modifier, false), parameter.Code, clauseStart, position, end, position, end)
            {
                Start = Chain<ParsedCriterion>.CountOf(draft.Criteria),
                End = end,
                TakesValues = false,
            };
            results.Add((draft.Add(parsed) with { OpenValue = -1, List = list }, end));
        }

        return results;
    }

    // "with a gender" and no value: did it mean "with any gender"?
    private void WithAName(Draft draft, int clauseStart, int article)
    {
        foreach (var (parameter, _, end) in Names(draft, article + 1))
        {
            // "with a specimen" is a noun, not a parameter with no value, also when nothing links it (R56).
            if (_vocabulary.Resources.Match(_tokens, article + 1).Any(t => t.Next == end
                && (parameter.Type == ParameterType.Reference || draft.Types.Any(own => LinkResolver.AllLinks(_vocabulary.Definitions, own, t.Type).Count > 0))))
            {
                continue;
            }

            if (EndsClause(end))
            {
                var suggestion = $"{Original(clauseStart, article)} any {Original(article + 1, end)}";
                Fail(end, Specific, Error(
                    MessageCodes.MissingValue,
                    $"Give a value after {Original(article + 1, end)}. To find {Plural(draft)} that have any {Original(article + 1, end)}, write \"{suggestion}\".",
                    clauseStart,
                    end,
                    [suggestion]));
            }
        }
    }

    private string Plural(Draft draft) => PluralOf(draft.Noun);

    private string PluralOf(Noun noun) => noun.Types.Count == 1 ? _vocabulary.Resources.Plural(noun.Types[0]) : "resources";
}
