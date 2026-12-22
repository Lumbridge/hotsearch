using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Everyday clauses that say what another clause already says: "who are female", "that are not final" and "in progress"
// (R254); "patients over 65" (R255); "recorded in 2023", "who died in 2023" (R257); and "performed by practitioner 12"
// (R258).
internal sealed partial class EnglishParser
{
    private static readonly string[] RelativeWords = ["who", "that", "which"];

    private static readonly PhraseTable<bool> StateLeads = new(Leads(["is", "are"]));

    // Before a verb such as "recorded": nothing, or "that were".
    private static readonly PhraseTable<bool> PassiveLeads = new(Leads(["is", "are", "was", "were", "has been", "have been"]));

    // Before a verb such as "started" or "died": nothing, "that", or "who have".
    private static readonly PhraseTable<bool> ActiveLeads = new(Leads(["has", "have"]).Concat(RelativeWords.Select(r => (r, true))));

    /// <summary>What a verb asks of a type.</summary>
    /// <param name="Word">The verb.</param>
    /// <param name="Type">The type.</param>
    /// <param name="Date">The date parameter for the verb and a date, or null.</param>
    /// <param name="By">The reference parameter for the verb and <c>by</c>, or null.</param>
    /// <param name="Near">True when FHIR has no search for the time of the verb itself, so a note names the date used.</param>
    private sealed record VerbUse(string Word, string Type, string? Date, string? By = null, bool Near = false);

    // Each verb has the date or the person that FHIR's own definition of the parameter gives it. A verb that FHIR has no
    // parameter for, such as "diagnosed", is not here. A verb that is itself a date parameter, such as "issued" on
    // DiagnosticReport, needs no line (DateNamed).
    private static readonly VerbUse[] VerbUses =
    [
        new("recorded", "Condition", "recorded-date"),
        new("recorded", "AllergyIntolerance", "date", "recorder"),
        new("recorded", "Observation", "date", Near: true),
        new("started", "Condition", "onset-date"),
        new("started", "Goal", "start-date"),
        new("taken", "Observation", "date", "performer"),
        new("performed", "Observation", "date", "performer"),
        new("performed", "Procedure", "date", "performer"),
        new("performed", "ImagingStudy", null, "performer"),
        new("given", "Immunization", "date", "performer"),
        new("administered", "Immunization", "date", "performer"),
        new("given", "MedicationAdministration", "effective-time", "performer"),
        new("administered", "MedicationAdministration", "effective-time", "performer"),
        new("issued", "MedicationRequest", "authoredon", "requester"),
        new("authored", "MedicationRequest", "authoredon", "requester"),
        new("ordered", "MedicationRequest", "authoredon", "requester"),
        new("prescribed", "MedicationRequest", "authoredon", "requester"),
        new("requested", "MedicationRequest", "authoredon", "requester"),
        new("written", "MedicationRequest", "authoredon", "requester"),
        new("authored", "ServiceRequest", "authored", "requester"),
        new("ordered", "ServiceRequest", "authored", "requester"),
        new("requested", "ServiceRequest", "authored", "requester"),
        new("authored", "Task", "authored-on", "requester"),
        new("created", "Task", "authored-on", "requester"),
        new("requested", "Task", "authored-on", "requester"),
        new("created", "DocumentReference", "date"),
        new("authored", "DocumentReference", null, "author"),
        new("written", "DocumentReference", null, "author"),
        new("scheduled", "Appointment", "date"),
    ];

    // The words for a parameter that is true or false: "dead patients", "inactive patients".
    internal static readonly (string Word, string Code, string Value)[] TruthWords =
    [
        ("dead", "deceased", "true"), ("living", "deceased", "false"), ("alive", "deceased", "false"), ("inactive", "active", "false"),
    ];

    /// <summary>The verbs, each with the parameters that it can give.</summary>
    internal static IReadOnlyList<(string Word, string Code)> VerbCodes { get; } =
    [
        .. VerbUses.SelectMany(v => new[] { v.Date, v.By }.OfType<string>().Select(code => (v.Word, code))).Distinct(),
        ("died", "death-date"), ("died", "deceased"),
    ];

    // The parameter that "performed by" gives, while the noun after "by" is read.
    private string? _byLink;

    private static IEnumerable<(string Phrase, bool Value)> Leads(string[] verbs) =>
        RelativeWords.SelectMany(r => verbs.Select(v => ($"{r} {v}", true)));

    // True for words that describe only the noun straight before them: "who are active", "recorded in 2023", "of
    // practitioner 12". "At" can go on about an outer noun, as "for" can.
    private bool DescribesStraight(int position) =>
        IsWord(position, "of") || (RelativeWords.Any(r => IsWord(position, r)) && !WithWords.Match(_tokens, position).Any())
        || VerbCodes.Any(v => IsWord(position, v.Word));

    // True for a word that can start one of these clauses. A text with none does not look for them.
    private static bool StartsEveryday(Token token) =>
        !token.Quoted && (token.Is("in") || token.Is("on") || token.Is("sent") || RelativeWords.Any(token.Is)
            || token.Text.EndsWith("ed", StringComparison.OrdinalIgnoreCase) || VerbCodes.Any(v => token.Is(v.Word)));

    private List<(Draft Draft, int Next)> EverydayClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (draft.Noun.Types.Count == 1 && StartsEveryday(_tokens[position]))
        {
            StateClause(draft, position, results);
            VerbClause(draft, position, results);
        }

        return results;
    }

    // "who are female", "that are not final", "encounters in progress".
    private void StateClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        foreach (var (_, next) in StateLeads.Match(_tokens, position))
        {
            if (next == _tokens.Count)
            {
                Fail(next, Specific, Error(MessageCodes.Incomplete, $"Say something after \"{Original(position, next)}\".", position, next));
                continue;
            }

            State(draft, position, next, -1, results);
            if (IsWord(next, "not") && next + 1 < _tokens.Count)
            {
                State(draft, position, next + 1, next, results);
            }
        }

        // A code of two words or more that starts with "in" or "on" says the state by itself.
        if (IsWord(position, "in") || IsWord(position, "on"))
        {
            foreach (var parameter in _vocabulary.Definitions.ParametersFor(draft.Types[0]).Where(p => p.Type == ParameterType.Token && p.Codes.Count > 0))
            {
                foreach (var (code, to) in FixedCodeMatches(parameter, position).Where(m => m.To > position + 1))
                {
                    var value = new ValueParse(new TokenValue(null, code), position, to, to, false);
                    results.Add((Criterion(draft, parameter.Code, value, position, -1, -1, new ItemReader(parameter, null, false)), to));
                }
            }
        }
    }

    // The codes and true-or-false names at a position, after "who are" or "who are not".
    private void State(Draft draft, int clauseStart, int position, int notAt, List<(Draft Draft, int Next)> results)
    {
        var type = draft.Types[0];
        var items = AdjectiveItems(type, position, _tokens.Count);
        if (items.Count == 0 && IsPlainWord(position) && _tokens[position].Text.Any(char.IsLetter))
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownWord,
                $"\"{_tokens[position].Text}\" is not a code that can describe {_vocabulary.Resources.Plural(type)}. Words are not turned into codes: give a parameter and a code, such as \"with code SNOMED 123\".",
                position,
                position + 1));
        }

        foreach (var (parameter, code, next, everyday) in items)
        {
            if (everyday)
            {
                var name = parameter.Code.Replace('-', ' ');
                var full = notAt < 0 ? $"with {name} {code}" : $"whose {name} is not {code}";
                Fail(position, Specific, Error(
                    MessageCodes.NotAnAdjective,
                    $"\"{Original(position, next)}\" is also an everyday word, so it is not read as a code here. Say which parameter it is, such as \"{full}\".",
                    clauseStart,
                    next,
                    [full]));
                continue;
            }

            // "deceased before 2020" is about another parameter.
            var truth = IsBoolean(parameter);
            if (truth && StartsUnnamed(next))
            {
                continue;
            }

            var value = new ValueParse(new TokenValue(null, code), position, next, next, false);
            if ((notAt < 0 ? value : Negate(value, parameter, notAt)) is { } read)
            {
                var result = Criterion(draft, parameter.Code, read, clauseStart, -1, -1, new ItemReader(parameter, null, notAt >= 0));
                results.Add((truth ? result with { List = result.List! with { TakesValues = false } } : result, next));
            }
        }
    }

    // "patients over 65": an age, straight after a noun with a birth date and nothing that is an amount, or anywhere when no
    // other noun is open. A number past any age, such as 1980, is not one.
    private List<(Draft Draft, int Next)> NamelessAge(Draft draft, int position, List<(CompareWord Word, int Next, string? Joined)> words)
    {
        const long Oldest = 150;
        if (draft.LastComparison is not null || draft.Noun.AnyType || !words.Any(w => w.Word.AgeWord)
            || (draft.Noun.Parent is not null && position != draft.Noun.To)
            || FindParameter(draft, "birthdate") is not { Type: ParameterType.Date } birthdate
            || draft.Types.Any(t => _vocabulary.Definitions.ParametersFor(t).Any(p => p.Type is ParameterType.Number or ParameterType.Quantity))
            || words.Any(w => long.TryParse(w.Joined ?? (w.Next < _tokens.Count ? _tokens[w.Next].Text : null), out var years) && years > Oldest))
        {
            return [];
        }

        return [.. AgeValues(position, true).Select(v => (Criterion(draft, birthdate.Code, v with { Head = position }, position, -1, -1), v.Next))];
    }

    // "recorded in 2023", "that were performed by practitioner 12", "that started in 2023", "who have died in 2023".
    private void VerbClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        foreach (var at in VerbsAfter(PassiveLeads, position))
        {
            foreach (var use in UsesOf(draft.Types[0], _tokens[at].Text))
            {
                Verb(draft, position, at, use, results);
            }
        }

        foreach (var at in VerbsAfter(ActiveLeads, position))
        {
            if (IsWord(at, "died"))
            {
                Died(draft, position, at, results);
            }
            else if (at > position && IsWord(at, "started"))
            {
                foreach (var use in UsesOf(draft.Types[0], "started"))
                {
                    Verb(draft, position, at, use, results);
                }
            }
        }
    }

    // The position itself, and the positions after a lead there, where a verb can be.
    private IEnumerable<int> VerbsAfter(PhraseTable<bool> leads, int position) =>
        leads.Match(_tokens, position).Select(m => m.Next).Append(position).Where(p => p < _tokens.Count && !_tokens[p].Quoted);

    private List<VerbUse> UsesOf(string type, string word)
    {
        var uses = VerbUses.Where(v => v.Type == type && string.Equals(v.Word, word, StringComparison.OrdinalIgnoreCase)).ToList();
        return uses.Count > 0 ? uses
            : DateNamed(type, word) is { } date ? [new VerbUse(word, type, date.Code)]
            : [];
    }

    // The date parameter whose name is a verb, such as issued, collected or sent.
    private ParameterDefinition? DateNamed(string type, string word)
    {
        var verb = word.ToLowerInvariant();
        return (verb.EndsWith("ed", StringComparison.Ordinal) || verb == "sent")
            && _vocabulary.Definitions.Find(type, verb) is { Type: ParameterType.Date } date ? date : null;
    }

    private void Verb(Draft draft, int clauseStart, int verbAt, VerbUse use, List<(Draft Draft, int Next)> results)
    {
        var start = verbAt + 1;
        if (IsWord(start, "by"))
        {
            By(draft, clauseStart, start, use, results);
            return;
        }

        if (use.Date is not { } code || FindParameter(draft, code) is not { } parameter)
        {
            return;
        }

        var verb = _tokens[verbAt].Text;
        if (start == _tokens.Count)
        {
            Fail(start, Specific, Error(MessageCodes.MissingValue, $"Give a date after {verb}, such as \"{verb} after 2020\".", clauseStart, start));
            return;
        }

        foreach (var value in ComparisonValues(draft, parameter, start, new ReadMode()))
        {
            var result = Criterion(draft, parameter.Code, value with { Head = start }, clauseStart, verbAt, start);
            if (use.Near)
            {
                result = result.Add(Message(
                    Severity.Note,
                    MessageCodes.VerbDate,
                    $"\"{verb}\" is read as {parameter.Code}, the time that the {string.Join(' ', ResourceNames.Words(use.Type))} is about. FHIR has no search for the time it was {verb}.",
                    verbAt,
                    start));
            }

            results.Add((result, value.Next));
        }
    }

    // "performed by practitioner 12" and "performed by a practitioner named Jones": the link that the verb names.
    private void By(Draft draft, int clauseStart, int byAt, VerbUse use, List<(Draft Draft, int Next)> results)
    {
        if (use.By is not { } link || FindParameter(draft, link) is not { Type: ParameterType.Reference })
        {
            Fail(byAt + 1, Specific, Error(
                MessageCodes.UnknownParameter,
                $"\"{Original(byAt - 1, byAt + 1)}\" cannot be read: no parameter of {use.Type} is known for it.",
                clauseStart,
                byAt + 1));
            return;
        }

        _byLink = link;
        ForIds(draft, byAt, results);
        NounPhrase(draft, new NounStart(NounForm.For, clauseStart, byAt + 1), results);
        _byLink = null;
    }

    // "who died in 2023" is the date of death. "Who died" alone is deceased.
    private void Died(Draft draft, int clauseStart, int at, List<(Draft Draft, int Next)> results)
    {
        var next = at + 1;
        if (next < _tokens.Count && StartsUnnamed(next))
        {
            if (FindParameter(draft, "death-date") is { Type: ParameterType.Date } date)
            {
                results.AddRange(ComparisonValues(draft, date, next, new ReadMode())
                    .Select(v => (Criterion(draft, date.Code, v with { Head = next }, clauseStart, at, next), v.Next)));
            }
        }
        else if (EndsClause(next) && FindParameter(draft, "deceased") is { } deceased && IsBoolean(deceased))
        {
            var result = Criterion(draft, deceased.Code, new ValueParse(new TokenValue(null, "true"), at, next, next, false), clauseStart, -1, -1);
            results.Add((result with { List = result.List! with { TakesValues = false } }, next));
        }
    }
}
