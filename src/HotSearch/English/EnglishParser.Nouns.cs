using HotSearch.Definitions;

namespace HotSearch.English;

// Noun phrases (R56): "with an observation", "with observations", "for patients", "referred to by an observation",
// "and an observation", and "with a GP", which names only the parameter. Each opens a noun, which later clauses can be
// about. Also "without an observation", which FHIR cannot say (R58). "whose subject is a patient" is in
// EnglishParser.Whose.cs, and the parameter that links a noun is chosen in EnglishParser.Links.cs.
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<string> ReferredWords = new([("referred to by", "referred to by")]);

    /// <summary>A noun phrase to read.</summary>
    /// <param name="Form">The form of its link.</param>
    /// <param name="From">The first token of the phrase, such as <c>with</c>.</param>
    /// <param name="Position">The token after the link words, where brackets, an article or the noun start.</param>
    /// <param name="Replaced">The noun of an open bracket that the new noun takes the place of, or null.</param>
    private readonly record struct NounStart(NounForm Form, int From, int Position, Noun? Replaced = null);

    // "with a T", "for Ts", "for T 23", "referred to by a T" and "without a T".
    private List<(Draft Draft, int Next)> LinkClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (IsWord(position, "without"))
        {
            Absence(draft, position, position + 1, afterConnector);
        }
        else if (ForEnd(position) is { } forEnd)
        {
            ForIds(draft, forEnd - 1, results);
            NounPhrase(draft, new NounStart(NounForm.For, position, forEnd), results);
        }

        foreach (var (_, next) in WithWords.Match(_tokens, position))
        {
            if (IsWord(next, "no"))
            {
                Absence(draft, position, next + 1, afterConnector);
            }
            else
            {
                NounPhrase(draft, new NounStart(NounForm.With, position, next), results);
            }
        }

        foreach (var (_, next) in ReferredWords.Match(_tokens, position))
        {
            NounPhrase(draft, new NounStart(NounForm.ReferredTo, position, next), results);
        }

        return results;
    }

    // The token after "for", or after "of", "at" and "belonging to" where they mean "for" (R258): "of" and "belonging to" before
    // a type, and "at" before a place. Else null.
    private int? ForEnd(int position)
    {
        if (IsWord(position, "for"))
        {
            return position + 1;
        }

        var place = IsWord(position, "at");
        var next = place || IsWord(position, "of") ? position + 1
            : IsWord(position, "belonging") && IsWord(position + 1, "to") ? position + 2
            : -1;
        if (next < 0)
        {
            return null;
        }

        var at = SkipBrackets(next);
        at = IsWord(at, "a") || IsWord(at, "an") ? at + 1 : at;
        return Nouns(at).Any(n => (!place || n.Type is "Location" or "Organization") && ReadableAdjectives(n)) ? next : null;
    }

    // "and an observation", with no "with" (R60): parallel to the last noun, so linked to the same parent. After a
    // "with" clause about a noun that another word brought in, as in "for patients with gender male and a specimen", it
    // can also go on with that clause.
    private List<(Draft Draft, int Next)> AndNounClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        var start = SkipBrackets(position);
        if (!afterConnector || _atStart || start == _tokens.Count)
        {
            return results;
        }

        var article = IsWord(start, "a") || IsWord(start, "an");
        var parallel = article && !OnlyConnectorsBetween(draft.OptionEnd, position) ? Parallel(draft, position) : [];
        foreach (var (basis, form, replaced) in parallel)
        {
            NounPhrase(basis, new NounStart(form, position, position, replaced), results);
        }

        if (results.Count > 0)
        {
            return results;
        }

        // With "with" it can be about any open noun, as in "an encounter with status finished and with a location".
        foreach (var (type, next) in NounsAt(start))
        {
            if (parallel.Count == 0 || _open.Any(n => n.Types.Any(t => LinkResolver.AllLinks(_vocabulary.Definitions, t, type).Count > 0)))
            {
                Fail(next, Decisive, Error(
                    MessageCodes.UnknownWord,
                    $"\"{Original(start, next)}\" cannot be read here. To say that there is one, write \"with\" before it.",
                    start,
                    next,
                    [$"with {Original(start, next)}"]));
            }
        }

        return results;
    }

    // The nouns that a phrase with no "with" or "for" can name: "an observation", "observations", "a final observation"
    // and "final observations", each with the token after it.
    private List<(string Type, int Next)> NounsAt(int start)
    {
        var article = IsWord(start, "a") || IsWord(start, "an");
        var at = article ? start + 1 : start;
        return
        [
            .. article ? _vocabulary.Resources.Match(_tokens, at) : _vocabulary.Resources.MatchPlural(_tokens, at),
            .. DescribedNouns(at, quiet: true)
                .Where(d => article || _vocabulary.Resources.MatchPlural(_tokens, d.Noun.NounStart).Any(p => p.Next == d.Noun.Next))
                .Select(d => (d.Noun.Type, d.Noun.Next)),
        ];
    }

    // The drafts that "and an observation" can add to, each with its parent as the innermost noun.
    private List<(Draft Draft, NounForm Form, Noun? Replaced)> Parallel(Draft draft, int position)
    {
        var found = new List<(Draft Draft, NounForm Form, Noun? Replaced)>();
        var last = draft.LastNoun;
        if (last is { Form: not NounForm.Whose })
        {
            if (draft.Group is { Conditions: false } group && ReferenceEquals(last, group.Floor))
            {
                // "with (an observation and an encounter)": the new noun takes the place of the bracket's noun.
                if (CloseTo(draft, last, position) is { } inner && CloseNoun(inner, position) is { } outside)
                {
                    found.Add((outside, last.Form, last));
                }
            }
            else
            {
                // A comma can have closed the parent too. Then it is the nearest noun around it that is open.
                var parent = last.Parent!;
                while (!IsOpen(draft, parent) && parent.Parent is { } next)
                {
                    Step();
                    parent = next;
                }

                if (IsOpen(draft, parent) && CloseTo(draft, parent, position) is { } basis)
                {
                    found.Add((basis, last.Form, null));
                }
            }
        }

        if (last is null or { Form: NounForm.For or NounForm.Whose } && draft.With is { } with && IsOpen(draft, with)
            && !found.Any(f => ReferenceEquals(f.Draft.Noun, with)) && CloseTo(draft, with, position) is { } same)
        {
            found.Add((same, NounForm.With, null));
        }

        return found;
    }

    // The nouns that a phrase can open: after any brackets, "a T", "any T", "Ts", or "a P" where P is a reference
    // parameter.
    private void NounPhrase(Draft draft, NounStart start, List<(Draft Draft, int Next)> results)
    {
        var bracketed = SkipBrackets(start.Position);
        var article = IsWord(bracketed, "a") || IsWord(bracketed, "an");
        var any = IsWord(bracketed, "any");
        var at = article || any ? bracketed + 1 : bracketed;

        // "with" and a word that is not a noun starts another kind of clause.
        var certain = start.Form != NounForm.With || article || bracketed > start.Position;
        if (at == _tokens.Count)
        {
            if (certain)
            {
                Fail(at, Specific, Error(MessageCodes.Incomplete, "Say what the resource is, such as \"an observation\" or \"patients\".", start.From, at));
            }

            return;
        }

        var types = (article || any ? _vocabulary.Resources.Match(_tokens, at) : _vocabulary.Resources.MatchPlural(_tokens, at)).ToList();
        var names = (article || any) && start.Form != NounForm.ReferredTo ? Names(draft, at) : [];
        foreach (var (type, next) in types)
        {
            // "with any specimen" has a value for specimen (R41).
            if (any && names.Any(n => n.Next == next))
            {
                continue;
            }

            // "a care team" is the type, also when a parameter has that name and refers to other types (R56). This error
            // comes first, so it is kept over the general one.
            if (names.FirstOrDefault(n => n.Next == next && n.Parameter.Type == ParameterType.Reference).Parameter is { } parameter
                && SharedLinks(draft.Noun, type).Count == 0)
            {
                OtherTypes(draft, type, parameter, bracketed, next);
            }

            Typed(draft, start, at, type, next, [], results);
        }

        // "with a final observation". A longer name than the adjectives is that name: "a general practitioner".
        var taken = types.Select(t => t.Next).Concat(names.Select(n => n.Next)).DefaultIfEmpty(at).Max();
        var described = DescribedNouns(at, quiet: types.Count > 0 || taken > at + 1);
        foreach (var (noun, readings) in described)
        {
            if (!article && !any && !_vocabulary.Resources.MatchPlural(_tokens, noun.NounStart).Any(p => p.Next == noun.Next))
            {
                OneWithAdjective(start, noun);
                continue;
            }

            foreach (var adjectives in readings)
            {
                Typed(draft, start, noun.NounStart, noun.Type, noun.Next, adjectives, results);
            }
        }

        if (article)
        {
            DescribedParameter(draft, start, bracketed, at, results);

            foreach (var (parameter, _, next) in names)
            {
                if (parameter.Type == ParameterType.Reference && !types.Any(t => t.Next == next) && Reachable(draft.Noun, parameter) is { Count: > 0 } targets)
                {
                    var from = _tokens[bracketed].Start;
                    var hint = new TypeHint(from, _tokens[next - 1].End - from, string.Empty, " via " + Original(at, next));
                    results.Add((OpenUntyped(draft, start, parameter, targets, next, hint), next));
                }
            }
        }

        if (types.Count == 0 && names.Count == 0 && certain && (start.Form != NounForm.For || !_vocabulary.Resources.Match(_tokens, at).Any()))
        {
            UnknownNoun(draft, at, start.Form != NounForm.ReferredTo);
        }
    }

    // "claims with a care team": no claim is linked to a CareTeam, and its parameter care-team refers to other types.
    private void OtherTypes(Draft draft, string type, ParameterDefinition parameter, int articleAt, int next)
    {
        var suggestions = Reachable(draft.Noun, parameter).Take(Query.Suggestions.Limit)
            .Select(t => $"{ResourceNames.WithArticle(t)} via {Original(articleAt + 1, next)}")
            .ToList();
        if (suggestions.Count > 0)
        {
            Fail(next, Specific, Error(
                MessageCodes.NoLink,
                $"No parameter links {TypeWords(draft.Noun)} to {type}. {parameter.Code} refers to {Some(Reachable(draft.Noun, parameter))}: to use it, name the type, such as \"{suggestions[0]}\".",
                articleAt,
                next,
                suggestions));
        }
    }

    // "with final observation", "for female patient 23": one resource with an adjective and no article.
    private void OneWithAdjective(NounStart start, SubjectNoun noun)
    {
        var (words, resource) = (Original(noun.From, noun.Next), Original(noun.NounStart, noun.Next));
        if (start.Form == NounForm.For && noun.Next < _tokens.Count && !_tokens[noun.Next].IsPunctuation
            && (_tokens[noun.Next].Quoted || !(Vocabulary.IsReserved(_tokens[noun.Next].Text) || Vocabulary.IsClauseStart(_tokens[noun.Next].Text))))
        {
            Fail(noun.Next, Specific, Error(
                MessageCodes.UnknownResource,
                $"An id gives one {noun.Type} already, so nothing else is said before it. Write \"for {resource} {Original(noun.Next, noun.Next + 1)}\".",
                noun.From,
                noun.Next,
                [resource]));
            return;
        }

        var one = $"{ResourceNames.Article(words)} {words}";
        Fail(noun.Next, Specific, Error(
            MessageCodes.UnknownResource,
            $"Write \"{one}\" or \"{Original(noun.From, noun.NounStart)} {_vocabulary.Resources.Plural(noun.Type)}\" for any one.",
            noun.From,
            noun.Next,
            [one]));
    }

    // "with an active GP": a parameter with an adjective. Adjectives are codes of one type, so when the parameter can
    // refer to several the type must be named.
    private void DescribedParameter(Draft draft, NounStart start, int articleAt, int at, List<(Draft Draft, int Next)> results)
    {
        if (start.Form == NounForm.ReferredTo)
        {
            return;
        }

        for (var nameAt = at + 1; nameAt < _tokens.Count && nameAt <= at + MaxAdjectiveWords && !EndsAdjectives(_tokens[nameAt - 1]); nameAt++)
        {
            foreach (var (parameter, _, next) in Names(draft, nameAt))
            {
                // A word that is also a type is the type (R56).
                if (parameter.Type != ParameterType.Reference || _vocabulary.Resources.Match(_tokens, nameAt).Any(t => t.Next == next))
                {
                    continue;
                }

                var targets = Reachable(draft.Noun, parameter);
                var types = targets.Where(t => Adjectives(t, at, nameAt, next, quiet: true).Count > 0).ToList();
                if (types.Count == 0)
                {
                    continue;
                }

                var (from, words, name) = (_tokens[articleAt].Start, Original(at, nameAt), Original(nameAt, next));
                if (targets.Count == 1)
                {
                    var hint = new TypeHint(from, _tokens[next - 1].End - from, string.Empty, " via " + name);
                    foreach (var adjectives in Adjectives(targets[0], at, nameAt, next, quiet: true))
                    {
                        results.Add((AddAdjectives(OpenUntyped(draft, start, parameter, targets, next, hint), adjectives), next));
                    }

                    continue;
                }

                var suggestions = types.Take(Query.Suggestions.Limit)
                    .Select(t => $"{ResourceNames.Article(words)} {words} {string.Join(' ', ResourceNames.Words(t))} via {name}")
                    .ToList();
                Fail(next, Specific, Error(
                    MessageCodes.AdjectiveOnSeveralTypes,
                    $"{parameter.Code} can refer to {Some(targets)}, and \"{words}\" is a code of one type. Name the type, such as \"{suggestions[0]}\".",
                    articleAt,
                    next,
                    suggestions));
            }
        }
    }

    // The position after any opening brackets.
    private int SkipBrackets(int position)
    {
        while (IsWord(position, "("))
        {
            position++;
        }

        return position;
    }

    // A word where a resource type should be.
    // A parameter such as "a GP" can be a noun too, when parameters is true.
    private void UnknownNoun(Draft draft, int position, bool parameters = true)
    {
        if (!Keeps(position, Specific))
        {
            return;
        }

        var token = _tokens[position];
        if (!IsPlainWord(position))
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownResource,
                $"\"{token.Text}\" is not a resource type." + (token.Is("(") ? " Put the bracket before \"a\" or \"an\"." : string.Empty),
                position,
                position + 1));
            return;
        }

        // "referred to by observation"
        var singular = _vocabulary.Resources.Match(_tokens, position).ToList();
        if (singular.Count > 0)
        {
            var (resource, next) = singular.MaxBy(s => s.Next);
            var words = Original(position, next);
            var one = $"{ResourceNames.Article(words)} {words}";
            Fail(position, Specific, Error(
                MessageCodes.UnknownResource,
                $"Write \"{one}\" or \"{_vocabulary.Resources.Plural(resource)}\" for any {resource}.",
                position,
                next,
                [one]));
            return;
        }

        // "for Device/5"
        if (token.Text.Split('/') is [var type, { Length: > 0 } id] && _vocabulary.Definitions.ResourceTypes.Contains(type))
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownResource,
                $"\"{token.Text}\" is not a resource type. Write the type and the id apart.",
                position,
                position + 1,
                [$"{string.Join(' ', ResourceNames.Words(type))} {id}"]));
            return;
        }

        if (NearType(position))
        {
            return;
        }

        for (var to = position + 1; to <= Math.Min(position + 3, _tokens.Count) && IsPlainWord(to - 1); to++)
        {
            if (_vocabulary.Resources.Suggest(Original(position, to)) is { Count: > 0 } found)
            {
                Fail(position, Specific, Error(
                    MessageCodes.UnknownResource, $"\"{Original(position, to)}\" is not a resource type.", position, to, found));
                return;
            }
        }

        Fail(position, Specific, Error(
            MessageCodes.UnknownResource,
            $"\"{token.Text}\" is not a resource type" + (parameters ? $", or a parameter of {TypeWords(draft.Noun)} that refers to a resource." : "."),
            position,
            position + 1,
            parameters ? Query.Suggestions.For(token.Text, ReferencesOf(draft.Noun)) : null));
    }

    private IEnumerable<string> ReferencesOf(Noun noun) =>
        noun.Types
            .SelectMany(_vocabulary.Definitions.ParametersFor)
            .Where(p => p.Type == ParameterType.Reference)
            .Select(p => p.Code.Replace('-', ' '));

    // "without an observation", "with no observations": FHIR cannot search for it (R58), unless the noun has a parameter
    // of that name, which MissingClause reads.
    private void Absence(Draft draft, int from, int position, bool afterConnector)
    {
        if (Articles.Any(a => IsWord(position, a)))
        {
            position++;
        }

        var types = _vocabulary.Resources.Match(_tokens, position)
            .Concat(DescribedNouns(position, quiet: true).Select(d => (d.Noun.Type, d.Noun.Next)))
            .ToList();
        if (types.Count == 0)
        {
            return;
        }

        var end = types.Max(t => t.Next);
        if (Names(draft, position).Any(n => n.Next == end))
        {
            return;
        }

        // "observations for patients without an encounter" is about the patients. An observation can have no encounter,
        // but that is not what the text says, so it needs a comma.
        _blocked = types.Any(t => t.Next == end && draft.Types.Any(own => LinkResolver.AllLinks(_vocabulary.Definitions, own, t.Type).Count > 0));
        var text = $"FHIR cannot search for {Plural(draft)} that have no {Original(position, end)}.";
        var before = afterConnector ? from - 1 : from;
        var floor = _open[^1];
        if (before > 0 && !ReferenceEquals(floor, draft.Noun) && !_tokens[before].Is(",") && !_tokens[before - 1].Is(",")
            && NamesOf(floor, position).Any(n => n.Next == end))
        {
            Fail(end, Decisive, Error(
                MessageCodes.CannotSearchForAbsence,
                $"{text} To find {PluralOf(floor)} that have none, put a comma before \"{Original(from, end)}\".",
                before - 1,
                end,
                [$"{Original(before - 1, before)}, {Original(from, end)}"]));
            return;
        }

        Fail(end, Decisive, Error(MessageCodes.CannotSearchForAbsence, text, from, end));
    }
}
