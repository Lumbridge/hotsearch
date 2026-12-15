using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>A phrase for a common parameter, such as <c>tagged</c> for <c>_tag</c>.</summary>
/// <param name="Code">The common parameter.</param>
/// <param name="Own">The type's own parameter that the phrase also names, when the type has it, such as source; or null.</param>
internal sealed record CommonPhrase(string Code, string? Own);

// Common parameters (R86, R87, R89): "updated since X", "tagged X", "with security label X", "conforming to X",
// "with profile X", "from source X", "mentioning X", "with narrative mentioning X", "in list 42" and "in the current
// allergies list". Lists and "not" work as the parameter type allows, through the code of the simple clauses.
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<CommonPhrase> CommonPhrases = new(
    [
        ("tagged", new CommonPhrase("_tag", null)),
        ("tagged with", new CommonPhrase("_tag", null)),
        ("with tag", new CommonPhrase("_tag", null)),
        ("with security label", new CommonPhrase("_security", null)),
        ("conforming to", new CommonPhrase("_profile", null)),
        ("conforming to profile", new CommonPhrase("_profile", null)),
        ("with profile", new CommonPhrase("_profile", null)),
        ("from source", new CommonPhrase("_source", "source")),
        ("mentioning", new CommonPhrase("_content", null)),
        ("with narrative mentioning", new CommonPhrase("_text", null)),
    ]);

    // The functional lists of FHIR (R89), by their names in English.
    private static readonly PhraseTable<string> FunctionalLists = new(
    [
        ("current allergies", "$current-allergies"),
        ("current allergy", "$current-allergies"),
        ("current drug allergies", "$current-drug-allergies"),
        ("current drug allergy", "$current-drug-allergies"),
        ("current medications", "$current-medications"),
        ("current medication", "$current-medications"),
        ("current problems", "$current-problems"),
        ("current problem", "$current-problems"),
    ]);

    private static readonly string[] FunctionalListNames =
        ["current allergies", "current drug allergies", "current medications", "current problems"];

    private List<(Draft Draft, int Next)> CommonClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        var notAt = IsWord(position, "not") ? position : -1;
        var start = notAt < 0 ? position : position + 1;
        foreach (var (phrase, next) in CommonPhrases.Match(_tokens, start))
        {
            results.AddRange(Common(draft, position, notAt, next, phrase.Code));
            if (phrase.Own is { } own && notAt < 0 && FindParameter(draft, own) is { } parameter)
            {
                // "from source X" on a type with a source parameter: both readings (R86).
                foreach (var value in ModifiedValues(draft, parameter, start, next, null, IsForm.None))
                {
                    results.Add((Criterion(draft, parameter.Code, value, position, -1, -1), value.Next));
                }
            }
        }

        if (IsWord(start, "updated") || (IsWord(start, "last") && IsWord(start + 1, "updated")))
        {
            results.AddRange(Updated(draft, position, notAt, IsWord(start, "last") ? start + 2 : start + 1));
        }

        if (IsWord(start, "in"))
        {
            results.AddRange(InList(draft, position, notAt, start + 1));
        }

        return results;
    }

    // The common parameter of the draft's types, or null after recording why not.
    private ParameterDefinition? Common(Draft draft, string code, int from, int to)
    {
        if (FindParameter(draft, code) is { } parameter)
        {
            return parameter;
        }

        if (Lacking(draft, code) is { } lacking)
        {
            NotShared(draft, code, lacking, from, to);
        }
        else
        {
            var other = SearchPaths.OtherVersionWith(code, _vocabulary.Definitions.Version);
            Fail(to, Specific, Error(
                MessageCodes.NotInVersion,
                $"{code} is not in {SearchPaths.VersionName(_vocabulary.Definitions.Version)}" + (other is { } v ? $"; it is in {SearchPaths.VersionName(v)}." : "."),
                from,
                to));
        }

        return null;
    }

    // "tagged needs-review", "not tagged needs-review", "conforming to http://...": the values of the parameter.
    private List<(Draft Draft, int Next)> Common(Draft draft, int clauseStart, int notAt, int position, string code)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (Common(draft, code, clauseStart, position) is not { } parameter)
        {
            return results;
        }

        // R5 gives _content and _text the type special: one text value.
        if (parameter.Type == ParameterType.Special)
        {
            if (notAt >= 0)
            {
                NotCannotBeSaid(parameter, notAt, position);
            }
            else if (position == _tokens.Count)
            {
                Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give a value for {code}.", position - 1, position));
            }
            else
            {
                foreach (var value in TextValues(position))
                {
                    results.Add((Criterion(draft, code, value, clauseStart, -1, -1) with { List = null }, value.Next));
                }
            }

            return results;
        }

        foreach (var value in ModifiedValues(draft, parameter, clauseStart, position, null, IsForm.None))
        {
            if (notAt < 0)
            {
                results.Add((Criterion(draft, code, value, clauseStart, -1, -1), value.Next));
                continue;
            }

            if (value.Negated || value.Modifier is not null)
            {
                Fail(value.Next, Specific, Error(
                    MessageCodes.ModifierNotAllowed,
                    $"\"not\" cannot be used with \"{Original(position, value.From)}\".",
                    notAt,
                    value.From));
                continue;
            }

            // "not tagged X": _tag:not=X, which a list of values gives each to its own criterion.
            if (Negate(value, parameter, notAt) is { } negative)
            {
                results.Add((Criterion(draft, code, negative, clauseStart, -1, -1, new ItemReader(parameter, null, true)), negative.Next));
            }
        }

        return results;
    }

    // "updated since 2020": _lastUpdated with every date comparison, or a day alone (R87). "not updated ..." is an
    // error: the last update hides the ones before it.
    private List<(Draft Draft, int Next)> Updated(Draft draft, int clauseStart, int notAt, int position)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (Common(draft, "_lastUpdated", clauseStart, position) is not { } parameter)
        {
            return results;
        }

        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, "Give a date after updated, such as \"updated since 2020\".", clauseStart, position));
            return results;
        }

        // "updated not since 2020" is read by Negate, which gives the same error.
        var negated = IsWord(position, "not") || IsWord(position, "neither");
        var start = negated ? position + 1 : position;
        foreach (var value in start < _tokens.Count ? ComparisonValues(draft, parameter, start, new ReadMode()) : [])
        {
            if (notAt >= 0)
            {
                NotUpdated(value, notAt, "updated ");
            }
            else if ((negated ? Negate(value, parameter, position) : value) is { } read)
            {
                results.Add((Criterion(draft, parameter.Code, read with { Head = start }, clauseStart, position - 1, position), read.Next));
            }
        }

        return results;
    }

    /// <summary>
    /// The error for <c>not</c> with <c>updated</c> (R87). FHIR keeps only the time of the last update, so
    /// <c>_lastUpdated=ne2020</c> also finds a resource that was updated in 2020 and again later. The suggestion
    /// says the opposite comparison, as <c>updated before 2020</c> for <c>not updated since 2020</c>.
    /// </summary>
    /// <param name="value">The value after <c>not</c>.</param>
    /// <param name="notAt">The position of <c>not</c>.</param>
    /// <param name="lead">The words that the suggestion starts with, such as <c>updated </c>.</param>
    private void NotUpdated(ValueParse value, int notAt, string lead)
    {
        var words = value.Second is null
            ? PrefixOf(value.Value) switch
            {
                Prefix.Gt => "on or before",
                Prefix.Lt => "on or after",
                Prefix.Ge => "before",
                Prefix.Le => "after",
                _ => null,
            }
            : null;
        var literal = value.Value is OrderedValue ordered ? ordered.Literal : null;
        var suggestion = words is null || literal is null
            ? null
            : $"{lead}{words} {literal}";
        Fail(value.Next, Specific, Error(
            MessageCodes.BadValue,
            "FHIR keeps only the time of the last update, so \"not\" cannot be used with \"updated\": a resource that was updated then and again later would be found."
                + (suggestion is null ? " Say when it was last updated, such as \"updated before 2020\"." : $" Say the opposite: {suggestion}."),
            notAt,
            value.Next,
            suggestion is null ? [] : [suggestion]));
    }

    // "in list 42", "in the current allergies list" and "in my current problems list" (R89). "not in list 42" is an
    // error: FHIR cannot say it.
    private List<(Draft Draft, int Next)> InList(Draft draft, int clauseStart, int notAt, int position)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (IsWord(position, "list"))
        {
            if (notAt < 0 && Common(draft, "_list", clauseStart, position + 1) is not null)
            {
                results.AddRange(ListId(draft, clauseStart, position + 1));
            }
            else if (notAt >= 0)
            {
                NotInList(clauseStart, position + 1);
            }

            return results;
        }

        var nameStart = IsWord(position, "the") || IsWord(position, "my") ? position + 1 : position;
        if (!IsWord(nameStart, "current"))
        {
            return results;
        }

        var listAt = Enumerable.Range(nameStart + 1, 4).FirstOrDefault(i => IsWord(i, "list"), -1);
        if (listAt < 0)
        {
            return results;
        }

        if (notAt >= 0)
        {
            NotInList(clauseStart, listAt + 1);
            return results;
        }

        var names = FunctionalLists.Match(_tokens, nameStart).Where(m => m.Next == listAt).ToList();
        if (names.Count == 0)
        {
            Fail(listAt + 1, Specific, Error(
                MessageCodes.BadValue,
                $"\"{Original(nameStart, listAt)}\" is not a list that FHIR names. The lists are the {string.Join(", ", FunctionalListNames)} lists; for another list, give its id, such as \"in list 42\".",
                nameStart,
                listAt,
                Query.Suggestions.For(Original(nameStart, listAt), FunctionalListNames)));
            return results;
        }

        if (Common(draft, "_list", clauseStart, listAt + 1) is null)
        {
            return results;
        }

        var value = new ValueParse(new TextValue(names[0].Value), nameStart, listAt, listAt + 1, false);
        results.Add((Criterion(draft, "_list", value, clauseStart, -1, -1) with { List = null }, listAt + 1));
        return results;
    }

    // "in list 42": the id of a List.
    private List<(Draft Draft, int Next)> ListId(Draft draft, int clauseStart, int position)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, "Give the id of the list, such as \"in list 42\".", clauseStart, position));
            return [];
        }

        if (IdToken(position) is not { } token || ReadId("List", token, position) is not { } reference)
        {
            return [];
        }

        var value = ValueParse.One(new TextValue(reference.Id), position, token, IsWordAsId(reference) ? ValueWarning.WordAsId : ValueWarning.None);
        var result = Criterion(draft, "_list", value, clauseStart, -1, -1) with { List = null, OpenValue = -1 };
        if (value.Warning == ValueWarning.WordAsId)
        {
            result = result.Add(Message(
                Severity.Warning, MessageCodes.WordUsedAsId, $"\"{token.Text}\" is read as the id of a list, not as its name.", position, position + 1));
        }

        return [(result, position + 1)];
    }

    private void NotInList(int clauseStart, int to) =>
        Fail(to, Specific, Error(
            MessageCodes.ModifierNotAllowed,
            "FHIR cannot search for resources that are not in a list: _list has no \"not\".",
            clauseStart,
            to));
}
