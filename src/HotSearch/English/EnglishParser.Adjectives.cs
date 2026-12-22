using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>The criterion of one or more adjectives before a noun, with the tokens it came from.</summary>
/// <param name="Criterion">The criterion, such as gender=female or status=final,amended.</param>
/// <param name="From">The first token of its words.</param>
/// <param name="To">The token after its words.</param>
internal sealed record AdjectiveCriterion(ParameterCriterion Criterion, int From, int To);

// Adjectives before a noun (R84): "female patients", "final or amended observations", "active patients",
// "in progress encounters". An adjective is a fixed code of exactly one token parameter of the noun's type, or the
// name of a boolean parameter; one that fits several is several readings. Everyday words that are codes, such as
// "other", "not" and words that are not codes are errors that suggest the full form. Words are never turned into
// codes. Any clause family can call Nouns, Adjectives and AddAdjectives for a noun of its own.
internal sealed partial class EnglishParser
{
    // The most words of adjectives before a noun.
    private const int MaxAdjectiveWords = 8;

    // Parameters that a word that is not a code likely belongs to, for the suggestion: "laboratory observations" is
    // "observations with category laboratory".
    private static readonly string[] LikelyParameters = ["category", "type", "class", "kind"];

    // Words that are never between an adjective and its noun.
    private static readonly string[] AfterAdjectives =
        ["a", "an", "any", "with", "without", "whose", "for", "via", "named", "born", "aged", "referred", "is", "are"];

    private enum AdjectiveJoiner
    {
        None,
        And,
        Or,
        Comma,
    }

    /// <summary>The adjectives of one parameter: one value, or a list joined by <c>or</c>.</summary>
    private sealed record AdjectiveGroup(ParameterDefinition Parameter, IReadOnlyList<string> Codes, int From, int To, bool NeedsOr);

    /// <summary>
    /// The nouns that start at the position, with or without adjectives before them: each type name at the position,
    /// and each type name up to <see cref="MaxAdjectiveWords"/> words later. A longer type name at the position that
    /// ends where the noun ends wins over adjectives (R84).
    /// </summary>
    private IEnumerable<SubjectNoun> Nouns(int start)
    {
        var atStart = _vocabulary.Resources.Match(_tokens, start).ToList();
        foreach (var (type, next) in atStart)
        {
            yield return new SubjectNoun(type, start, start, next);
        }

        for (var nounStart = start + 1; nounStart < _tokens.Count && nounStart <= start + MaxAdjectiveWords; nounStart++)
        {
            var before = _tokens[nounStart - 1];
            if (before.Quoted || before.Is("(") || before.Is(")") || EndsAdjectives(before))
            {
                yield break;
            }

            foreach (var (type, next) in _vocabulary.Resources.Match(_tokens, nounStart))
            {
                if (!atStart.Any(m => m.Next == next))
                {
                    yield return new SubjectNoun(type, start, nounStart, next);
                }
            }
        }
    }

    /// <summary>
    /// Every reading of the words from <paramref name="from"/> up to the noun as adjectives of the type: for each, the
    /// criteria in the order of the words. No words give one empty reading. A word that cannot be read records why,
    /// unless <paramref name="quiet"/>, at <paramref name="from"/>, so that a later failure of another reading wins.
    /// </summary>
    /// <param name="type">The type of the noun.</param>
    /// <param name="from">The first token of the adjectives.</param>
    /// <param name="nounStart">The first token of the noun.</param>
    /// <param name="nounEnd">The token after the noun, for suggestions.</param>
    /// <param name="quiet">True to record nothing.</param>
    private List<IReadOnlyList<AdjectiveCriterion>> Adjectives(string type, int from, int nounStart, int nounEnd, bool quiet = false)
    {
        var readings = new List<IReadOnlyList<AdjectiveCriterion>>();
        if (from == nounStart)
        {
            readings.Add([]);
            return readings;
        }

        var context = new AdjectiveContext(type, from, nounStart, nounEnd, quiet);
        Walk(context, from, [], AdjectiveJoiner.None, -1, readings);
        return readings;
    }

    /// <summary>
    /// The nouns with adjectives before them that start at the position, for a noun after other words, such as
    /// <c>final observation</c> in <c>with a final observation</c>. Each has at least one reading of its adjectives.
    /// </summary>
    /// <param name="start">The first token of the adjectives.</param>
    /// <param name="quiet">True to record no error about words that cannot be read.</param>
    private List<(SubjectNoun Noun, List<IReadOnlyList<AdjectiveCriterion>> Readings)> DescribedNouns(int start, bool quiet)
    {
        var found = new List<(SubjectNoun Noun, List<IReadOnlyList<AdjectiveCriterion>> Readings)>();
        foreach (var noun in Nouns(start).Where(n => n.From < n.NounStart))
        {
            Step();
            if (Adjectives(noun.Type, start, noun.NounStart, noun.Next, quiet) is { Count: > 0 } readings)
            {
                found.Add((noun, readings));
            }
        }

        return found;
    }

    // True for a word that starts something else, so that what follows it is another noun.
    private static bool EndsAdjectives(Token token) => AfterAdjectives.Any(token.Is);

    /// <summary>The draft with the criteria of adjectives, for its innermost noun.</summary>
    private Draft AddAdjectives(Draft draft, IReadOnlyList<AdjectiveCriterion> adjectives)
    {
        foreach (var adjective in adjectives)
        {
            var start = _tokens[adjective.From].Start;
            var length = _tokens[adjective.To - 1].End - start;
            draft = draft.Add(new ParsedCriterion(adjective.Criterion with { Steps = draft.Noun.Steps }, start, length, draft.Noun)
            {
                ValueStart = start,
                ValueLength = length,
            });
        }

        return draft;
    }

    private void Walk(AdjectiveContext context, int position, List<AdjectiveGroup> groups, AdjectiveJoiner joiner, int joinerAt, List<IReadOnlyList<AdjectiveCriterion>> readings)
    {
        Step();
        if (position == context.NounStart)
        {
            if (joiner != AdjectiveJoiner.None)
            {
                AdjectiveFail(context, MessageCodes.Incomplete, $"Give a word after \"{_tokens[joinerAt].Text}\".", joinerAt, joinerAt + 1);
            }
            else if (groups[^1].NeedsOr)
            {
                AdjectiveFail(context, MessageCodes.AndOrUnclear, "Write \"or\" before the last word for any of them.", groups[^1].From, groups[^1].To);
            }
            else
            {
                readings.Add([.. groups.Select(g => new AdjectiveCriterion(
                    new ParameterCriterion([], g.Parameter.Code, null, [.. g.Codes.Select(c => (SearchValue)new TokenValue(null, c))]),
                    g.From,
                    g.To))]);
            }

            return;
        }

        var token = _tokens[position];
        if (groups.Count > 0 && (token.Is("and") || token.Is("or") || token.Is(",")))
        {
            var next = (joiner, token.Text.ToLowerInvariant()) switch
            {
                (AdjectiveJoiner.None, "and") => AdjectiveJoiner.And,
                (AdjectiveJoiner.None, "or") => AdjectiveJoiner.Or,
                (AdjectiveJoiner.None, ",") => AdjectiveJoiner.Comma,
                (AdjectiveJoiner.Comma, "and") => AdjectiveJoiner.And,
                (AdjectiveJoiner.Comma, "or") => AdjectiveJoiner.Or,
                _ => (AdjectiveJoiner?)null,
            };
            if (next is { } read)
            {
                Walk(context, position + 1, groups, read, position, readings);
            }

            return;
        }

        var items = AdjectiveItems(context.Type, position, context.NounStart);
        if (items.Count == 0)
        {
            NoAdjective(context, position, joiner);
            return;
        }

        foreach (var (parameter, code, next, everyday) in items)
        {
            if (everyday)
            {
                var words = Original(position, next);
                AdjectiveFail(
                    context,
                    MessageCodes.NotAnAdjective,
                    $"\"{words}\" is not read as a code before a noun, because it is also an everyday word. Say which parameter it is, such as \"{FullFormAfter(context, position, next, parameter, "with", code)}\".",
                    position,
                    context.NounEnd,
                    joiner == AdjectiveJoiner.None ? [FullFormAfter(context, position, next, parameter, "with", code)] : []);
                continue;
            }

            Join(context, groups, joiner, joinerAt, parameter, code, position, next, readings);
        }
    }

    // One more adjective, joined to the ones before it.
    private void Join(AdjectiveContext context, List<AdjectiveGroup> groups, AdjectiveJoiner joiner, int joinerAt, ParameterDefinition parameter, string code, int from, int to, List<IReadOnlyList<AdjectiveCriterion>> readings)
    {
        var last = groups.Count > 0 ? groups[^1] : null;
        var same = last is not null && ReferenceEquals(last.Parameter, parameter);
        if (joiner is AdjectiveJoiner.Or or AdjectiveJoiner.Comma && same)
        {
            var merged = last! with { Codes = [.. last.Codes, code], To = to, NeedsOr = joiner == AdjectiveJoiner.Comma };
            Walk(context, to, [.. groups.Take(groups.Count - 1), merged], AdjectiveJoiner.None, -1, readings);
            return;
        }

        if (joiner == AdjectiveJoiner.Or)
        {
            AdjectiveFail(
                context,
                MessageCodes.OrNeedsFilter,
                $"\"or\" here joins codes of different parameters ({last!.Parameter.Code} and {parameter.Code}). Put the conditions after the noun, each with its parameter before its code, as in \"with {last.Parameter.Code.Replace('-', ' ')} ... or {parameter.Code.Replace('-', ' ')} ...\".",
                joinerAt,
                joinerAt + 1);
            return;
        }

        if (last is { NeedsOr: true })
        {
            AdjectiveFail(context, MessageCodes.AndOrUnclear, "Write \"or\" before the last word for any of them.", last.From, last.To);
            return;
        }

        // "final and amended observations": either or both? (R44)
        if (groups.FirstOrDefault(g => ReferenceEquals(g.Parameter, parameter)) is { } earlier)
        {
            var noun = Original(context.NounStart, context.NounEnd);
            var codes = string.Join(" and ", earlier.Codes.Append(code).Select(c => $"{parameter.Code.Replace('-', ' ')} {c}"));
            AdjectiveFail(
                context,
                MessageCodes.AndOrUnclear,
                $"It is not clear whether {Original(earlier.From, earlier.To)} and {Original(from, to)} are values that can each match, or conditions that must both match. Write \"or\" for either.",
                earlier.From,
                context.NounEnd,
                earlier.From == groups[0].From && to == context.NounStart && joiner != AdjectiveJoiner.Comma
                    ? [$"{Original(earlier.From, earlier.To)} or {Original(from, context.NounEnd)}", $"{noun} with {codes}"]
                    : []);
            return;
        }

        Walk(context, to, [.. groups, new AdjectiveGroup(parameter, [code], from, to, false)], AdjectiveJoiner.None, -1, readings);
    }

    // A word that is not an adjective of the type: "not final", or a word that is not a code.
    private void NoAdjective(AdjectiveContext context, int position, AdjectiveJoiner joiner)
    {
        var token = _tokens[position];
        if (token.Is("not") && position + 1 < context.NounStart)
        {
            // "not final observations": "observations whose status is not final".
            var items = AdjectiveItems(context.Type, position + 1, context.NounStart);
            var suggestions = joiner == AdjectiveJoiner.None
                ? items.Select(i => FullFormAfter(context, position, i.Next, i.Parameter, $"whose {i.Parameter.Code.Replace('-', ' ')} is not", i.Code, named: false)).ToList()
                : [];
            AdjectiveFail(
                context,
                MessageCodes.NotAnAdjective,
                "\"not\" before a noun is not read. Put the condition after the noun"
                    + (suggestions.Count > 0 ? $", such as \"{suggestions[0]}\"." : "."),
                position,
                context.NounEnd,
                suggestions);
            return;
        }

        if (token.Quoted || token.IsPunctuation || Vocabulary.IsReserved(token.Text) || !token.Text.Any(char.IsLetter))
        {
            return;
        }

        // An everyday word such as "other" or "all" is not likely a code of another parameter either.
        var likely = Vocabulary.IsNotAdjective(token.Text) ? [] : LikelyParameters
            .Select(c => _vocabulary.Definitions.Find(context.Type, c))
            .Where(p => p is { Type: ParameterType.Token, Codes.Count: 0 } && !IsBoolean(p))
            .Select(p => FullFormAfter(context, position, position + 1, p!, "with", token.Text))
            .ToList();
        // The span is the word, or the words up to the end of the noun that the suggestion replaces.
        var suggest = joiner == AdjectiveJoiner.None && likely.Count > 0;
        AdjectiveFail(
            context,
            MessageCodes.UnknownWord,
            $"\"{token.Text}\" is not a code that can describe {_vocabulary.Resources.Plural(context.Type)}. Words are not turned into codes: give a parameter and a code"
                + (likely.Count > 0 ? $", such as \"{likely[0]}\"." : ", such as \"with code SNOMED 123\"."),
            position,
            suggest ? context.NounEnd : position + 1,
            suggest ? likely : []);
    }

    // The words from a bad adjective to the end of the noun, said with the condition after the noun: "active patients
    // with gender other" for "other active patients".
    private string FullFormAfter(AdjectiveContext context, int from, int to, ParameterDefinition parameter, string lead, string code, bool named = true)
    {
        var rest = to < context.NounStart ? Original(to, context.NounStart) + " " : string.Empty;
        var name = named ? " " + parameter.Code.Replace('-', ' ') : string.Empty;
        return $"{rest}{Original(context.NounStart, context.NounEnd)} {lead}{name} {code}";
    }

    // The fixed codes and boolean names of the type at the position, before the noun: each parameter, the code, and
    // the position after its words.
    // Everyday is true for an everyday word that is not read as an adjective (R84): a code such as other, or a boolean
    // name such as type.
    private List<(ParameterDefinition Parameter, string Code, int Next, bool Everyday)> AdjectiveItems(string type, int position, int end)
    {
        var items = new List<(ParameterDefinition, string, int, bool)>();
        foreach (var parameter in _vocabulary.Definitions.ParametersFor(type).Where(p => p.Type == ParameterType.Token))
        {
            if (IsBoolean(parameter))
            {
                if (BooleanNameEnd(parameter.Code, position, end) is { } next)
                {
                    items.Add((parameter, "true", next, Vocabulary.IsNotAdjective(parameter.Code)));
                }
            }
            else if (parameter.Codes.Count > 0)
            {
                items.AddRange(FixedCodeMatches(parameter, position)
                    .Where(m => m.To <= end)
                    .Select(m => (parameter, m.Code, m.To, Vocabulary.IsNotAdjective(m.Code))));
            }
        }

        // "dead", "inactive" (R254). A type with a code of that name has the code.
        foreach (var (word, code, value) in TruthWords.Where(t => position < end && IsWord(position, t.Word)))
        {
            if (items.Count == 0 && _vocabulary.Definitions.Find(type, code) is { Type: ParameterType.Token } parameter && IsBoolean(parameter))
            {
                items.Add((parameter, value, position + 1, false));
            }
        }

        return items;
    }

    // The position after the words of a boolean parameter's name, such as "over the counter", or null.
    private int? BooleanNameEnd(string code, int position, int end)
    {
        var words = code.Split('-');
        if (position + words.Length > end)
        {
            return null;
        }

        for (var i = 0; i < words.Length; i++)
        {
            if (!_tokens[position + i].Is(words[i]))
            {
                return null;
            }
        }

        return position + words.Length;
    }

    private void AdjectiveFail(AdjectiveContext context, string code, string text, int from, int to, IReadOnlyList<string>? suggestions = null)
    {
        if (context.Quiet)
        {
            return;
        }

        // "a red observation" becomes "an observation with category red".
        if (from > 0 && suggestions is { Count: > 0 } && (IsWord(from - 1, "a") || IsWord(from - 1, "an")))
        {
            from--;
            suggestions = [.. suggestions.Select(s => $"{ResourceNames.Article(s)} {s}")];
        }

        Fail(context.From, Specific, Error(code, text, from, to, suggestions));
    }

    /// <summary>What adjectives are read for.</summary>
    /// <param name="Type">The type of the noun.</param>
    /// <param name="From">The first token of the adjectives.</param>
    /// <param name="NounStart">The first token of the noun.</param>
    /// <param name="NounEnd">The token after the noun.</param>
    /// <param name="Quiet">True to record nothing.</param>
    private sealed record AdjectiveContext(string Type, int From, int NounStart, int NounEnd, bool Quiet);
}
