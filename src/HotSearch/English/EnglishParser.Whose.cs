using HotSearch.Definitions;

namespace HotSearch.English;

// "whose" and a reference parameter: "whose subject is a patient ...", "whose GP is named Jones", and possessives, as in
// "whose subject's GP's name is Jones". The link is always forward (R55). "whose gender is male" is in
// EnglishParser.Simple.cs.
internal sealed partial class EnglishParser
{
    // The words that can say something about a reference after "is", with no type.
    private static readonly string[] AfterIsWords = ["named", "born", "aged", "older", "younger"];

    // The most words of a parameter name before a possessive.
    private const int LongestName = 6;

    private List<(Draft Draft, int Next)> WhoseClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        var start = IsWord(position, "whose") ? position + 1 : afterConnector ? position : _tokens.Count;
        if (start == _tokens.Count)
        {
            return results;
        }

        // One step for each possessive, so that a long run of them needs no deeper stack.
        var pending = new Stack<(Draft Draft, int Position)>();
        pending.Push((draft, start));
        while (pending.Count > 0)
        {
            Step();
            var (owner, at) = pending.Pop();
            if (at == _tokens.Count)
            {
                Fail(at, Specific, Error(MessageCodes.Incomplete, $"Say something after \"{Original(position, at)}\", such as \"name is Smith\".", position, at));
                continue;
            }

            if (!ReferenceEquals(owner, draft))
            {
                results.AddRange(NameAndValue(owner, position, at, IsForm.Required));
            }

            foreach (var (parameter, _, end) in Names(owner, at))
            {
                if (parameter.Type == ParameterType.Reference && IsWords.Match(_tokens, end).Any())
                {
                    ReferenceIs(owner, parameter, position, at, end, results);
                }
            }

            foreach (var (parameter, end) in Possessives(owner, at))
            {
                if (Reachable(owner.Noun, parameter) is { Count: > 0 } targets)
                {
                    var from = _tokens[at].Start;
                    var hint = new TypeHint(from, _tokens[end - 1].End - from, Stem(at, end) + " is ", " whose");
                    pending.Push((OpenUntyped(owner, new NounStart(NounForm.Whose, position, end), parameter, targets, end, hint), end));
                }
            }
        }

        return results;
    }

    // A clause that was read for the draft's noun with a name at a position: after "whose", or after "and" while the clauses
    // are still under the "whose" of a noun, as in "whose status is final and gender is male". It has the warning when it
    // is about a noun around the one that the "whose" is about (R189).
    private Draft UnderWhose(Draft draft, int position, int start, Noun? noun, Draft read)
    {
        var list = read.List is { } given && given.ClauseStart == position ? given : null;

        // The name is that of the value, or that of the link, which can end in a possessive.
        var end = list is null || start == _tokens.Count ? -1
            : list.NameFrom == start ? list.NameTo
            : Names(draft, start).Select(n => n.Next).Concat(Possessives(draft, start).Select(p => p.Next)).Where(e => e <= list.End).DefaultIfEmpty(-1).Max();
        if (end < 0)
        {
            return noun is null ? read with { Whose = draft.Noun } : read;
        }

        var name = Stem(start, end);
        var last = _tokens[end - 1];
        Token[] words = [.. _tokens.Skip(start).Take(end - 1 - start), Tokenizer.PossessiveStem(last) is { } stem ? last with { Text = stem } : last];
        var outer = AboutOuter(
            draft, draft.Noun, noun ?? Described(draft), noun is null ? $"whose {name}" : name, name, n => NamesOf(n, words, 0).Any(x => x.Next == words.Length));
        return read with { Whose = noun ?? draft.Noun, List = outer is null ? list : list! with { Outer = outer } };
    }

    // "P is a T", and "P is named ..." with no type.
    private void ReferenceIs(Draft draft, ParameterDefinition parameter, int clauseStart, int nameAt, int isAt, List<(Draft Draft, int Next)> results)
    {
        var position = isAt + 1;
        var targets = Reachable(draft.Noun, parameter);
        if (AfterIsWords.Any(w => IsWord(position, w)) && targets.Count > 0)
        {
            var from = _tokens[nameAt].Start;
            var hint = new TypeHint(from, _tokens[isAt].End - from, Original(nameAt, position) + " ", string.Empty);
            results.Add((OpenUntyped(draft, new NounStart(NounForm.Whose, clauseStart, position), parameter, targets, position, hint), position));
            return;
        }

        var at = SkipBrackets(position);
        if (!IsWord(at, "a") && !IsWord(at, "an"))
        {
            return;
        }

        at++;
        if (at == _tokens.Count)
        {
            Fail(at, Specific, Error(
                MessageCodes.Incomplete, $"Say what the {parameter.Code} is. It can be {Some(targets)}.", nameAt, at));
            return;
        }

        // "a practitioner", and "an active practitioner".
        var types = _vocabulary.Resources.Match(_tokens, at).Select(m => (m.Type, m.Next, Adjectives: (IReadOnlyList<AdjectiveCriterion>)[])).ToList();
        types.AddRange(DescribedNouns(at, quiet: types.Count > 0).SelectMany(d => d.Readings.Select(r => (d.Noun.Type, d.Noun.Next, r))));
        if (types.Count == 0)
        {
            UnknownNoun(draft, at);
        }

        foreach (var (type, next, adjectives) in types)
        {
            if (targets.Contains(type, StringComparer.Ordinal))
            {
                var opened = Open(draft, new NounStart(NounForm.Whose, clauseStart, position), type, new LinkChoice(parameter, false, []), next);
                results.Add((AddAdjectives(opened, adjectives), next));
                continue;
            }

            Fail(next, Specific, Error(
                MessageCodes.NotATarget,
                $"{parameter.Code} cannot refer to {ResourceNames.WithArticle(type)}. It can refer to {Some(targets)}.",
                at,
                next));
        }
    }

    // The reference parameters whose name starts at the position and ends in a possessive, such as "general
    // practitioner's", each with the token after it.
    private List<(ParameterDefinition Parameter, int Next)> Possessives(Draft draft, int position)
    {
        var found = new List<(ParameterDefinition Parameter, int Next)>();
        var words = new List<Token>();
        for (var i = position; i < _tokens.Count && i < position + LongestName && !_tokens[i].Quoted && !_tokens[i].IsPunctuation; i++)
        {
            if (Tokenizer.PossessiveStem(_tokens[i]) is not { } stem)
            {
                words.Add(_tokens[i]);
                continue;
            }

            words.Add(_tokens[i] with { Text = stem });
            var names = NamesOf(draft.Noun, words, 0).Where(n => n.Next == words.Count).ToList();
            found.AddRange(names.Where(n => n.Parameter.Type == ParameterType.Reference).Select(n => (n.Parameter, i + 1)));
            if (names.Count == 0 && Keeps(i + 1, Specific)
                && !draft.Types.SelectMany(t => _vocabulary.Parameters.Match(t, words, 0)).Any(n => n.Next == words.Count && CannotRead(draft.Noun, n.Name.Code, position, i + 1)))
            {
                var name = Stem(position, i + 1);
                Fail(i + 1, Specific, Error(
                    MessageCodes.UnknownParameter,
                    $"\"{name}\" is not a parameter of {TypeWords(draft.Noun)}.",
                    position,
                    i + 1,
                    [.. Query.Suggestions.For(name, PhrasesOf(draft.Noun)).Select(s => s + "'s")]));
            }
            else if (names.Count > 0 && found.Count == 0)
            {
                Fail(i + 1, Specific, Error(
                    MessageCodes.ChainNeedsReference,
                    $"{names[0].Parameter.Code} is a value, not another resource, so it has no parameters of its own.",
                    position,
                    i + 1));
            }

            break;
        }

        return found;
    }

    // The text of a possessive name without its ending.
    private string Stem(int from, int to)
    {
        var text = Original(from, to);
        var last = _tokens[to - 1];
        return Tokenizer.PossessiveStem(last) is { } stem ? text[..(text.Length - last.Text.Length + stem.Length)] : text;
    }
}
