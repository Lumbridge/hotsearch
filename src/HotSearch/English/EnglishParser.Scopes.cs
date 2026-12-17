using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Where a search runs (R85, R88): one type, several types ("observations and conditions"), every type ("everything"),
// and a compartment ("procedures in the record of patient 23"). Adjectives before a noun are in
// EnglishParser.Adjectives.cs.
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<string> EverythingWords =
        new([("everything", "everything"), ("all resources", "all resources"), ("all resource types", "all resource types")]);

    private static readonly PhraseTable<string> TypeJoiners =
        new([("and", "and"), ("or", "or"), (",", ","), (", and", ", and"), (", or", ", or")]);

    private static readonly PhraseTable<string> RecordWords =
        new([("in the record of", "in the record of"), ("in the compartment of", "in the compartment of")]);

    /// <summary>A resource type in the subject, with the adjectives before it.</summary>
    /// <param name="Type">The resource type.</param>
    /// <param name="From">The first token of the adjectives, or of the noun when there are none.</param>
    /// <param name="NounStart">The first token of the noun.</param>
    /// <param name="Next">The token after the noun.</param>
    private readonly record struct SubjectNoun(string Type, int From, int NounStart, int Next);

    // The subjects that start at the position: every type, or one or more types joined by "and", "or" or commas, each
    // with any adjectives.
    private List<(Draft Draft, int Next)> SubjectsAt(int start)
    {
        var subjects = new List<(Draft Draft, int Next)>();
        foreach (var (_, next) in EverythingWords.Match(_tokens, start))
        {
            subjects.Add((Draft.ForTypes(new AllTypesScope([]), _vocabulary.Definitions.ResourceTypes, all: true), next));

            // "everything of type observation" is ?_type=Observation, where "observations" is Observation.
            if (IsWord(next, "of") && IsWord(next + 1, "type"))
            {
                subjects.AddRange(_vocabulary.Resources.Match(_tokens, next + 2).Select(m => (Draft.ForTypes(new AllTypesScope([m.Type]), [m.Type]), m.Next)));
            }
        }

        // Each run of nouns, one noun longer each time.
        var runs = new List<List<SubjectNoun>>();
        foreach (var noun in Nouns(start))
        {
            runs.Add([noun]);
        }

        // A run of several nouns with adjectives that cannot be read gives nothing (AdjectiveOnSeveralTypes), so it
        // is not made longer. Otherwise each comma of "observations, devices, devices" would double the runs, as
        // "devices ," would be read as adjectives of the next noun.
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (!ReadableAdjectives(run[^1]))
            {
                continue;
            }

            if (HasTypeTwice(run))
            {
                // No longer list can be read either, unless the text is only the list.
                if (OnlyTypes(run) is { } read)
                {
                    subjects.Add((read, _tokens.Count));
                }
                else
                {
                    RepeatedType(run);
                }

                continue;
            }

            foreach (var (_, after) in TypeJoiners.Match(_tokens, run[^1].Next))
            {
                foreach (var noun in Nouns(after).Where(ReadableAdjectives))
                {
                    runs.Add([.. run, noun]);
                }
            }

            Step();
        }

        foreach (var run in runs)
        {
            if (run.Count == 1)
            {
                var noun = run[0];
                foreach (var adjectives in Adjectives(noun.Type, noun.From, noun.NounStart, noun.Next))
                {
                    subjects.Add((AddAdjectives(Draft.ForType(noun.Type), adjectives), noun.Next));
                }

                continue;
            }

            if (HasTypeTwice(run))
            {
                continue;
            }

            if (run.Any(n => n.From < n.NounStart))
            {
                AdjectiveOnSeveralTypes(run);
                continue;
            }

            var types = run.Select(n => n.Type).ToList();
            subjects.Add((Draft.ForTypes(new AllTypesScope([.. types]), types), run[^1].Next));
        }

        return [.. subjects.Select(s => (s.Draft with { SubjectFrom = start }, s.Next))];
    }

    // True when the noun has no adjectives, or adjectives that can be read.
    private bool ReadableAdjectives(SubjectNoun noun) =>
        noun.From == noun.NounStart || Adjectives(noun.Type, noun.From, noun.NounStart, noun.Next, quiet: true).Count > 0;

    // True when the last type of the list is in it before. Only the last can be, because a list with a type twice is not
    // made longer.
    private static bool HasTypeTwice(List<SubjectNoun> run) => run.Take(run.Count - 1).Any(n => n.Type == run[^1].Type);

    // "observations, devices, devices": a list of two or more types with only commas, which the last type of the run repeats,
    // and nothing else up to the end of the text. Then nothing that the text says is lost when each type is read once, and a
    // warning says that it is. Else null.
    private Draft? OnlyTypes(List<SubjectNoun> run)
    {
        if (run.Exists(n => n.From < n.NounStart) || run.Skip(1).Any(n => !IsWord(n.From - 1, ",")))
        {
            return null;
        }

        var types = run.Select(n => n.Type).ToList();
        for (var position = run[^1].Next; position < _tokens.Count;)
        {
            Step();
            if (!IsWord(position, ",") || _vocabulary.Resources.Match(_tokens, position + 1).OrderBy(m => m.Next).LastOrDefault() is not { Type: not null } last)
            {
                return null;
            }

            types.Add(last.Type);
            position = last.Next;
        }

        types = [.. types.Distinct(StringComparer.Ordinal)];
        if (types.Count < 2)
        {
            return null;
        }

        return Draft.ForTypes(new AllTypesScope([.. types]), types).Add(Message(
            Severity.Warning,
            MessageCodes.RepeatedType,
            $"This list of types has {_vocabulary.Resources.Plural(run[^1].Type)} in it twice. Each type is read once.",
            run[^1].From,
            run[^1].Next));
    }

    // "patients or patients with gender female": by R185 that is all patients or the female ones, so the type is never read as
    // if it were there once. "female patients or patients born after 1980" is not a list of types: something is said on both
    // sides, and the subject is said again (EnglishParser.EitherOr.cs).
    private void RepeatedType(List<SubjectNoun> run)
    {
        if (run is [{ } first, { } second] && first.From < first.NounStart && IsWord(second.From - 1, "or") && SaysSomething(second.From < second.NounStart, second.Next))
        {
            return;
        }

        // As for an adjective before several types, other words before a noun fail in other ways.
        if (run.Any(n => n.From < n.NounStart && Adjectives(n.Type, n.From, n.NounStart, n.Next, quiet: true).Count == 0))
        {
            return;
        }

        Fail(run[^1].Next, Decisive, Error(
            MessageCodes.RepeatedType,
            $"This list of types has {_vocabulary.Resources.Plural(run[^1].Type)} in it twice. Write each type once, and what you say about it after it.",
            run[0].From,
            run[^1].Next));
    }

    // "female patients and practitioners": female can belong to the patients only or to both, and FHIR can say only
    // the second. The suggestion says it after the nouns, when the adjectives come before the first noun only.
    private void AdjectiveOnSeveralTypes(List<SubjectNoun> run)
    {
        // Only adjectives that can be read: other words before a noun are not adjectives, and fail in other ways.
        if (run.Any(n => n.From < n.NounStart && Adjectives(n.Type, n.From, n.NounStart, n.Next, quiet: true).Count == 0))
        {
            return;
        }

        var first = run[0];
        var end = run[^1].Next;
        IReadOnlyList<string> suggestions = [];
        if (run.Skip(1).All(n => n.From == n.NounStart))
        {
            var readings = Adjectives(first.Type, first.From, first.NounStart, first.Next, quiet: true);
            suggestions =
            [
                .. readings.Select(r => Original(first.NounStart, end) + " " + string.Join(" and ", r.Select(c => FullForm(c.Criterion)))).Distinct(),
            ];
        }

        Fail(end, Decisive, Error(
            MessageCodes.AdjectiveOnSeveralTypes,
            "A word before one of several types can describe that type alone or all of them, and FHIR can say only the second. "
                + (suggestions.Count > 0 ? $"If it is meant for all of them, write \"{suggestions[0]}\"." : "Search each type on its own."),
            first.From,
            end,
            suggestions));
    }

    // The condition of an adjective as words after a noun: "with gender female", or "with status final or amended".
    private static string FullForm(ParameterCriterion criterion)
    {
        var codes = criterion.Values.Select(v => v is TokenValue { Code: { } code } ? code : string.Empty);
        return $"with {criterion.Code.Replace('-', ' ')} {string.Join(" or ", codes)}";
    }

    // "procedures in the record of patient 23": the compartment. It is where the whole search runs, whatever nouns are
    // open.
    private IEnumerable<(Draft Draft, int Next)> ScopeClause(Draft draft, int position, bool afterConnector)
    {
        foreach (var (_, nounStart) in RecordWords.Match(_tokens, position))
        {
            if (InBrackets(draft, position, nounStart))
            {
                continue;
            }

            if (nounStart == _tokens.Count)
            {
                Fail(nounStart, Specific, Error(MessageCodes.Incomplete, "Say whose record, such as \"in the record of patient 23\".", position, nounStart));
                continue;
            }

            var nouns = _vocabulary.Resources.Match(_tokens, nounStart).ToList();
            if (nouns.Count == 0)
            {
                Fail(nounStart, Specific, Error(
                    MessageCodes.NotACompartment,
                    $"\"{_tokens[nounStart].Text}\" is not a compartment. The compartments are {string.Join(", ", Compartments())}.",
                    nounStart,
                    nounStart + 1,
                    Suggestions.For(_tokens[nounStart].Text, [.. Compartments().Select(c => _vocabulary.Resources.Plural(c))])));
                continue;
            }

            foreach (var (compartment, idStart) in nouns)
            {
                if (Compartment(draft, compartment, position, nounStart, idStart) is { } result)
                {
                    yield return result;
                }
            }
        }
    }

    private (Draft Draft, int Next)? Compartment(Draft draft, string compartment, int clauseStart, int nounStart, int idStart)
    {
        if (!SearchPaths.IsCompartment(compartment, _vocabulary.Definitions))
        {
            Fail(idStart, Specific, Error(
                MessageCodes.NotACompartment,
                $"{compartment} is not a compartment in {SearchPaths.VersionName(_vocabulary.Definitions.Version)}. The compartments are {string.Join(", ", Compartments())}.",
                nounStart,
                idStart));
            return null;
        }

        // "in the record of patients named Smith": no id. The link says that.
        if (idStart == _tokens.Count || (!_tokens[idStart].Quoted && (_tokens[idStart].IsPunctuation
            || Vocabulary.IsReserved(_tokens[idStart].Text) || Vocabulary.IsClauseStart(_tokens[idStart].Text))))
        {
            var plural = _vocabulary.Resources.Plural(compartment);
            Fail(idStart, Specific, Error(
                MessageCodes.MissingValue,
                $"Give the id of the {compartment} whose record to search, such as \"in the record of {compartment.ToLowerInvariant()} 23\". To find the resources of {plural} by other details, write \"for {plural} ...\".",
                clauseStart,
                idStart,
                idStart == _tokens.Count ? [] : [$"for {plural}"]));
            return null;
        }

        if (IdToken(idStart) is not { } token || ReadId(compartment, token, idStart) is not { } reference)
        {
            return null;
        }

        var next = idStart + 1;
        if (RecordOfInnerNoun(draft, compartment, clauseStart, next))
        {
            return null;
        }

        Draft result;
        switch (draft.Scope)
        {
            case CompartmentScope:
                Fail(next, Specific, Error(
                    MessageCodes.ScopeConflict,
                    "A search can be in one compartment only. Search each record on its own.",
                    clauseStart,
                    next));
                return null;
            case AllTypesScope when draft.AllTypes:
                // "everything in the record of patient 23": every type of the compartment.
                result = draft.WithSubjectTypes([.. _vocabulary.Definitions.ResourceTypes.Where(t => _vocabulary.Definitions.IsInCompartment(compartment, t))]) with
                {
                    Scope = new CompartmentScope(compartment, reference.Id, null),
                };
                break;
            case AllTypesScope all:
                Fail(next, Specific, Error(
                    MessageCodes.TypeWithScope,
                    $"A search in a compartment is of one type or of every type, so {string.Join(", ", all.Types)} cannot be searched together in the record of a {compartment}. Search each type on its own.",
                    clauseStart,
                    next));
                return null;
            case TypeScope type when !_vocabulary.Definitions.IsInCompartment(compartment, type.ResourceType):
                Fail(next, Specific, Error(
                    MessageCodes.NotInCompartment,
                    $"The {compartment} compartment cannot contain {type.ResourceType}, so {_vocabulary.Resources.Plural(type.ResourceType)} cannot be searched in the record of a {compartment}.",
                    clauseStart,
                    next));
                return null;
            case TypeScope type:
                result = draft with { Scope = new CompartmentScope(compartment, reference.Id, type.ResourceType) };
                break;
            default:
                return null;
        }

        if (IsWordAsId(reference))
        {
            var plural = _vocabulary.Resources.Plural(compartment);
            result = result.Add(Message(
                Severity.Warning,
                MessageCodes.WordUsedAsId,
                $"\"{token.Text}\" is used as the id of a {compartment}. To find the resources of {plural} by name, write \"for {plural} named {token.Text}\".",
                clauseStart,
                next,
                [$"for {plural} named {Original(idStart, next)}"]));
        }

        // An id has no spaces, so a word after it is never part of it.
        return (result with { OpenValue = -1 }, next);
    }

    // "observations with a specimen in the record of patient 23": the specimen can be what is in the record, and FHIR
    // cannot say that. A comma before the words makes them about the search.
    private bool RecordOfInnerNoun(Draft draft, string compartment, int clauseStart, int next)
    {
        var subject = SubjectOf(draft);
        for (var noun = draft.Noun; !ReferenceEquals(noun, subject); noun = noun.Parent!)
        {
            Step();

            // The types of "everything" change with the compartment, so nothing inside it can stay open.
            if (!subject.AllTypes && !noun.Types.Any(t => _vocabulary.Definitions.IsInCompartment(compartment, t)))
            {
                continue;
            }

            var last = clauseStart - (IsWord(clauseStart - 1, "and") ? 2 : 1);
            Fail(next, Decisive, Error(
                MessageCodes.ScopeConflict,
                $"\"{Original(clauseStart, next)}\" can be about {NounWords(noun)}, and FHIR can say only where the whole search runs. Put a comma before it if it is about {PluralOf(subject)}.",
                last,
                next,
                [$"{Original(last, last + 1)}, {Original(clauseStart, next)}"]));
            return true;
        }

        return false;
    }

    // The compartments of the version, such as Patient.
    private List<string> Compartments() =>
        [.. _vocabulary.Definitions.ResourceTypes.Where(t => SearchPaths.IsCompartment(t, _vocabulary.Definitions))];

    // Why a parameter that some types of the noun have is not shared by all of them (R88, R111): a type that lacks it,
    // or how the types read it differently; or null. The text is the same in any order of the types.
    private string? NotSharedReason(Noun noun, string code)
    {
        if (noun.Types.Count < 2 || noun.AnyType)
        {
            return null;
        }

        var (_, lacking, difference) = SearchPaths.Shared(noun.Types, code, _vocabulary.Definitions);
        return lacking is not null ? $"{code} is not a parameter of {lacking}."
            : difference;
    }

    private void NotShared(string reason, int from, int to) =>
        Fail(to, Specific, Error(
            MessageCodes.NotSharedByTypes,
            $"{reason} A search of several types can use only the parameters that every type has and reads the same way.",
            from,
            to));

    // True, after recording why, when a parameter of some types of the noun cannot be read for the noun: not every type
    // of the search has it or reads it the same way (R111), or the text must say which type a link leads to (R132).
    private bool CannotRead(Noun noun, string code, int from, int to)
    {
        if (NotSharedReason(noun, code) is { } reason)
        {
            NotShared(reason, from, to);
            return true;
        }

        if (!noun.AnyType || SearchPaths.Shared(noun.Types, code, _vocabulary.Definitions, every: false).Difference is not { } difference)
        {
            return false;
        }

        // The error is at the words that name the link, where the suggestions name the type.
        var having = noun.Types.Where(t => _vocabulary.Definitions.Find(t, code) is not null).ToList();
        var text = $"{noun.Link!.Code} can refer to several types. {difference} Say which type it is.";
        Fail(to, Specific, noun.Hint is { } hint
            ? new Message(
                Severity.Error, MessageCodes.ChainTargetUnclear, text, hint.Start, hint.Length, [.. having.Take(Suggestions.Limit).Select(hint.Naming)])
            : Error(MessageCodes.ChainTargetUnclear, text, from, to));
        return true;
    }
}
