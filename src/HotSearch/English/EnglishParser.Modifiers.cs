using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>What a modifier phrase does.</summary>
internal enum ModifierKind
{
    /// <summary><c>exactly</c>: <c>:exact</c>.</summary>
    Exact,

    /// <summary><c>contains</c>, <c>containing</c>: <c>:contains</c>.</summary>
    Contains,

    /// <summary><c>starts with</c>: the plain search of a string.</summary>
    StartsWith,

    /// <summary><c>text</c>: <c>:text</c>.</summary>
    Text,

    /// <summary><c>under</c>, <c>below</c>: <c>:below</c> on a token, uri or reference.</summary>
    Below,

    /// <summary><c>above</c>: <c>:above</c> on a token, uri or reference.</summary>
    Above,

    /// <summary><c>in value set</c>: <c>:in</c>.</summary>
    In,

    /// <summary><c>not in value set</c>: <c>:not-in</c>.</summary>
    NotIn,

    /// <summary><c>of type</c>: <c>:of-type</c>.</summary>
    OfType,

    /// <summary><c>reference identifier</c>: <c>:identifier</c>.</summary>
    Identifier,
}

/// <summary>A modifier phrase, such as <c>exactly</c>.</summary>
/// <param name="Kind">What it does.</param>
/// <param name="Modifier">The modifier it gives, or null for the plain search.</param>
/// <param name="Verb">True when it can stand for <c>is</c>, as in <c>whose name contains eve</c>.</param>
internal sealed record ModifierWord(ModifierKind Kind, Modifier? Modifier, bool Verb);

// Modifier words between a parameter name and its values (R38 to R40, R46): "exactly", "containing", "text", "not",
// "under", "in value set", "of type", "reference identifier", and "either" and "neither" before a list.
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<ModifierWord> ModifierWords = new(
    [
        ("exactly", new ModifierWord(ModifierKind.Exact, Modifier.Exact, false)),
        ("contains", new ModifierWord(ModifierKind.Contains, Modifier.Contains, true)),
        ("containing", new ModifierWord(ModifierKind.Contains, Modifier.Contains, false)),
        ("starts with", new ModifierWord(ModifierKind.StartsWith, null, true)),
        ("starting with", new ModifierWord(ModifierKind.StartsWith, null, false)),
        ("begins with", new ModifierWord(ModifierKind.StartsWith, null, true)),
        ("beginning with", new ModifierWord(ModifierKind.StartsWith, null, false)),
        ("text", new ModifierWord(ModifierKind.Text, Modifier.Text, false)),
        ("under", new ModifierWord(ModifierKind.Below, Modifier.Below, false)),
        ("below", new ModifierWord(ModifierKind.Below, Modifier.Below, false)),
        ("above", new ModifierWord(ModifierKind.Above, Modifier.Above, false)),
        ("in value set", new ModifierWord(ModifierKind.In, Modifier.In, false)),
        ("in the value set", new ModifierWord(ModifierKind.In, Modifier.In, false)),
        ("not in value set", new ModifierWord(ModifierKind.NotIn, Modifier.NotIn, false)),
        ("not in the value set", new ModifierWord(ModifierKind.NotIn, Modifier.NotIn, false)),
        ("of type", new ModifierWord(ModifierKind.OfType, Modifier.OfType, false)),
        ("reference identifier", new ModifierWord(ModifierKind.Identifier, Modifier.Identifier, false)),
    ]);

    // The English for each modifier, for the message that says what can be used.
    private static readonly (Modifier Modifier, string Words)[] ModifierEnglish =
    [
        (Modifier.Exact, "exactly"), (Modifier.Contains, "containing"), (Modifier.Text, "text"), (Modifier.Not, "not"),
        (Modifier.Below, "under"), (Modifier.Above, "above"), (Modifier.In, "in value set"), (Modifier.NotIn, "not in value set"),
        (Modifier.OfType, "of type"), (Modifier.Identifier, "reference identifier"),
    ];

    /// <summary>
    /// The words before a value: <c>is</c>, <c>not</c> or <c>neither</c>, a modifier phrase (also before <c>is</c>), and
    /// <c>either</c>.
    /// </summary>
    /// <param name="Next">The position of the value.</param>
    /// <param name="IsRead">True when <c>is</c> or <c>are</c> was read.</param>
    /// <param name="NotAt">The position of <c>not</c> or <c>neither</c>, or -1.</param>
    /// <param name="Needs">What the list needs: <c>or</c> after <c>either</c>, <c>nor</c> after <c>neither</c>.</param>
    /// <param name="Word">The modifier phrase, or null.</param>
    /// <param name="WordFrom">The first token of the phrase, or -1.</param>
    /// <param name="WordTo">The token after the phrase.</param>
    /// <param name="EitherAt">The position of <c>either</c>, or -1.</param>
    private readonly record struct Lead(int Next, bool IsRead, int NotAt, ListNeeds Needs, ModifierWord? Word, int WordFrom, int WordTo, int EitherAt)
    {
        /// <summary>The first keyword of the lead, or -1 for none.</summary>
        public int FirstKeyword => new[] { NotAt, WordFrom, EitherAt }.Where(i => i >= 0).DefaultIfEmpty(-1).Min();
    }

    /// <summary>
    /// The values after a parameter name or <c>named</c>, with the words that can come before them: <c>is</c> as the form
    /// says, <c>not</c>, <c>neither</c>, a modifier phrase and <c>either</c>. A keyword where a value starts is not read as
    /// a value (R38), except as a word of a fixed code such as <c>not done</c>.
    /// </summary>
    /// <param name="draft">The draft so far.</param>
    /// <param name="parameter">The parameter, or the pseudo parameter of <c>value</c>.</param>
    /// <param name="nameFrom">The first token of the name, or of <c>named</c>.</param>
    /// <param name="position">The position after the name.</param>
    /// <param name="identifierSystem">The system that the name gave, such as for NHS number, or null.</param>
    /// <param name="isForm">Whether <c>is</c> can or must come before the value.</param>
    private List<ValueParse> ModifiedValues(Draft draft, ParameterDefinition parameter, int nameFrom, int position, string? identifierSystem, IsForm isForm)
    {
        var group = _valueGroups.ContainsKey(parameter);
        var leads = Leads(parameter, group, position, isForm);
        if (isForm == IsForm.Required)
        {
            leads = [.. leads.Where(l => l.IsRead || (l.Word is { Verb: true } && l.NotAt < 0 && l.WordFrom == position))];
            if (leads.Count == 0)
            {
                Fail(position, General, position < _tokens.Count
                    ? Error(MessageCodes.UnknownWord, $"Write \"is\" after {Original(nameFrom, position)}.", position, position + 1)
                    : Error(MessageCodes.Incomplete, $"Write \"is\" and a value after {Original(nameFrom, position)}.", position - 1, position));
                return [];
            }
        }

        var keywords = leads.SelectMany(l => new[] { l.NotAt, l.WordFrom, l.EitherAt }).Where(i => i >= 0).ToHashSet();
        var results = new List<ValueParse>();
        foreach (var lead in leads)
        {
            var plain = lead.FirstKeyword < 0;
            if (keywords.Contains(lead.Next) && !(parameter.Type == ParameterType.Token && !group && FixedCodeMatches(parameter, lead.Next).Count > 0))
            {
                continue;
            }

            if (lead.Next == _tokens.Count && !plain)
            {
                var from = lead.FirstKeyword;
                Fail(lead.Next, Specific, Error(
                    MessageCodes.MissingValue,
                    $"\"{Original(from, lead.Next)}\" is a keyword here, so it is not read as a value. To search for it, put it in quotes.",
                    from,
                    lead.Next,
                    [Quote(from, lead.Next)]));
                continue;
            }

            if (LeadProblem(parameter, group, lead))
            {
                continue;
            }

            var modifier = lead.Word?.Modifier;
            var reader = new ItemReader(parameter, modifier, false) { IdentifierSystem = identifierSystem };
            foreach (var value in ReadItem(draft, reader, lead.Next))
            {
                var item = value with { Modifier = modifier, Needs = lead.Needs, Head = lead.Next };
                if (lead.NotAt < 0)
                {
                    results.Add(item);
                }
                else if (Negate(item, group ? FindParameter(draft, value.Code!) ?? parameter : parameter, lead.NotAt) is { } negative)
                {
                    results.Add(negative);
                }
            }
        }

        return results;
    }

    // Every reading of the words before a value.
    private List<Lead> Leads(ParameterDefinition parameter, bool group, int position, IsForm isForm)
    {
        var start = new Lead(position, false, -1, ListNeeds.None, null, -1, -1, -1);
        if (isForm != IsForm.None && IsWords.Match(_tokens, position).Any())
        {
            start = start with { Next = position + 1, IsRead = true };
        }

        var nots = new List<Lead> { start };
        if (IsWord(start.Next, "not"))
        {
            nots.Add(start with { Next = start.Next + 1, NotAt = start.Next });
        }
        else if (IsWord(start.Next, "neither"))
        {
            nots.Add(start with { Next = start.Next + 1, NotAt = start.Next, Needs = ListNeeds.Nor });
        }

        var leads = new List<Lead>();
        foreach (var lead in nots)
        {
            leads.Add(lead);
            foreach (var (word, next) in ModifierWords.Match(_tokens, lead.Next))
            {
                // Under, below and above compare numbers, dates and quantities, and are prefix-not-allowed on a
                // string (R39).
                if (word.Kind is ModifierKind.Below or ModifierKind.Above
                    && (group || parameter.Type is not (ParameterType.Token or ParameterType.Uri or ParameterType.Reference)))
                {
                    continue;
                }

                var withWord = lead with { Next = next, Word = word, WordFrom = lead.Next, WordTo = next };
                leads.Add(withWord);
                if (isForm != IsForm.None && !lead.IsRead && IsWords.Match(_tokens, next).Any())
                {
                    leads.Add(withWord with { Next = next + 1, IsRead = true });
                }
            }
        }

        foreach (var lead in leads.ToList())
        {
            if (lead.Needs == ListNeeds.None && IsWord(lead.Next, "either"))
            {
                leads.Add(lead with { Next = lead.Next + 1, Needs = ListNeeds.Or, EitherAt = lead.Next });
            }
        }

        return leads;
    }

    // True when the words cannot be used on the parameter, after recording why.
    private bool LeadProblem(ParameterDefinition parameter, bool group, Lead lead)
    {
        if (lead.Word is { } word && lead.NotAt >= 0 && word.Kind != ModifierKind.NotIn)
        {
            Fail(lead.Next, Specific, Error(
                MessageCodes.ModifierNotAllowed,
                $"\"not\" cannot be used with \"{Original(lead.WordFrom, lead.WordTo)}\".",
                lead.NotAt,
                lead.WordTo));
            return true;
        }

        if (lead.Word is { } modifierWord && !Allows(modifierWord, parameter, group))
        {
            Fail(lead.Next, Specific, Error(
                MessageCodes.ModifierNotAllowed,
                $"\"{Original(lead.WordFrom, lead.WordTo)}\" cannot be used on {parameter.Code} in {SearchPaths.VersionName(_vocabulary.Definitions.Version)}. {WhatCanBeUsed(parameter, group)}",
                lead.WordFrom,
                lead.WordTo));
            return true;
        }

        if (lead.NotAt >= 0 && !group && parameter.Type is ParameterType.String or ParameterType.Uri or ParameterType.Reference)
        {
            NotCannotBeSaid(parameter, lead.NotAt, lead.Next);
            return true;
        }

        return false;
    }

    // "named not Smith": a string, uri or reference has no :not.
    private void NotCannotBeSaid(ParameterDefinition parameter, int notAt, int failAt) =>
        Fail(failAt, Specific, Error(
            MessageCodes.ModifierNotAllowed,
            $"FHIR {SearchPaths.VersionName(_vocabulary.Definitions.Version)} cannot search for a {parameter.Code} that is not a value: a {parameter.Type.ToString().ToLowerInvariant()} parameter has no \"not\".",
            notAt,
            notAt + 1));

    private bool Allows(ModifierWord word, ParameterDefinition parameter, bool group)
    {
        if (group)
        {
            return false;
        }

        return word.Kind == ModifierKind.StartsWith
            ? parameter.Type == ParameterType.String
            : _vocabulary.Definitions.Rules.Allows(word.Modifier!.Value, parameter);
    }

    // "On gender you can use: not, text, ...".
    private string WhatCanBeUsed(ParameterDefinition parameter, bool group)
    {
        if (group)
        {
            return $"Name the kind of value, such as {parameter.Code}-quantity or {parameter.Code}-concept.";
        }

        var words = new List<string>();
        if (parameter.Type is ParameterType.Number or ParameterType.Date or ParameterType.Quantity)
        {
            words.AddRange(["not", "over", "under", "at least", "at most", "between"]);
        }
        else
        {
            words.AddRange(ModifierEnglish.Where(m => _vocabulary.Definitions.Rules.Allows(m.Modifier, parameter)).Select(m => m.Words));
        }

        if (parameter.Type == ParameterType.String)
        {
            words.Add("starting with");
        }

        words.AddRange(["with any", "without"]);
        return $"On {parameter.Code} you can use: {string.Join(", ", words)}.";
    }

    /// <summary>
    /// The values of one item of a list, or of the first value after its modifier words, read as the reader says. No
    /// modifier, <c>not</c> or <c>either</c> words are read here.
    /// </summary>
    private List<ValueParse> ReadItem(Draft draft, ItemReader reader, int position)
    {
        var parameter = reader.Parameter;
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give a value for {parameter.Code}.", position - 1, position));
            return [];
        }

        if (reader.LinkType is { } type)
        {
            return IdToken(position) is { } token && ReadId(type, reader.LinkIds, token, position) is { } id
                ? [ValueParse.One(id, position, token, IsNameAsId(token) ? ValueWarning.WordAsId : ValueWarning.None)]
                : [];
        }

        if (reader.IsAge)
        {
            return AgeValues(position, false);
        }

        return reader.Modifier switch
        {
            Modifier.Exact or Modifier.Contains or Modifier.Text or Modifier.In or Modifier.NotIn => TextValues(position),
            Modifier.OfType => OfTypeValues(position),
            Modifier.Identifier => IdentifierValues(parameter, position),
            Modifier.Below or Modifier.Above => parameter.Type switch
            {
                ParameterType.Token => TokenValues(parameter, position, null),
                ParameterType.Reference => ReferenceValues(parameter, position),
                _ => TextValues(position),
            },
            _ => Values(draft, parameter, position, reader.IdentifierSystem),
        };
    }

    /// <summary>
    /// The value after <c>not</c>: <c>:not</c> on a token, <c>ne</c> on a number, date or quantity. A comparison or a
    /// range after <c>not</c> is an error that suggests the opposite (R40); null then.
    /// </summary>
    private ValueParse? Negate(ValueParse value, ParameterDefinition parameter, int notAt)
    {
        // R87: never ne on _lastUpdated (EnglishParser.Common.cs).
        if (parameter.Code == "_lastUpdated")
        {
            NotUpdated(value, notAt, string.Empty);
            return null;
        }

        if (parameter.Type is ParameterType.String or ParameterType.Uri or ParameterType.Reference)
        {
            NotCannotBeSaid(parameter, notAt, value.From);
            return null;
        }

        if (parameter.Type is not (ParameterType.Number or ParameterType.Date or ParameterType.Quantity))
        {
            return value with { Modifier = Modifier.Not, Negated = true };
        }

        var prefix = PrefixOf(value.Value);
        if (value.Second is not null || prefix is not null)
        {
            NotCompared(value, parameter, prefix, notAt);
            return null;
        }

        return value with { Value = WithPrefix(value.Value, Prefix.Ne), Negated = true };
    }

    // "not over 5": suggest "at most 5". "not between 4 and 6": suggest "under 4 or over 6".
    private void NotCompared(ValueParse value, ParameterDefinition parameter, Prefix? prefix, int notAt)
    {
        var date = parameter.Type == ParameterType.Date;
        string? suggestion = null;
        if (value.Second is not null)
        {
            var joiner = Enumerable.Range(value.From, Math.Max(0, value.To - value.From)).FirstOrDefault(i => IsWord(i, "and") || IsWord(i, "to"), -1);
            if (joiner > value.From && joiner + 1 < value.To)
            {
                suggestion = $"{(date ? "before" : "under")} {Original(value.From, joiner)} or {(date ? "after" : "over")} {Original(joiner + 1, value.To)}";
            }
        }
        else
        {
            var words = prefix switch
            {
                Prefix.Gt => date ? "on or before" : "at most",
                Prefix.Lt => date ? "on or after" : "at least",
                Prefix.Ge => date ? "before" : "under",
                Prefix.Le => date ? "after" : "over",
                _ => null,
            };
            suggestion = words is null ? null : $"{words} {Original(value.From, value.To)}";
        }

        Fail(value.Next, Specific, Error(
            MessageCodes.BadValue,
            suggestion is null
                ? "\"not\" cannot be used with a comparison or a range. Say the comparison that is meant."
                : $"\"not\" cannot be used with a comparison or a range. Say the opposite: {suggestion}.",
            notAt,
            value.Next,
            suggestion is null ? [] : [suggestion]));
    }

    // "of type http://terminology.hl7.org/CodeSystem/v2-0203|MR 446053": the system and code of the type, then the
    // value. R4 needs all three (R46).
    private List<ValueParse> OfTypeValues(int position)
    {
        const string Example = "such as http://terminology.hl7.org/CodeSystem/v2-0203|MR 446053";
        var token = _tokens[position];
        string system;
        string code;
        int next;
        if (_vocabulary.CodeSystems.Match(_tokens, position).ToList() is { Count: > 0 } systems)
        {
            var longest = systems.Max(s => s.Next);
            if (longest == _tokens.Count || ValueToken(longest) is not { } codeToken)
            {
                Fail(longest, Specific, Error(MessageCodes.MissingValue, $"Give the code of the identifier type and the value, {Example}.", position, longest));
                return [];
            }

            (system, code, next) = (systems.First(s => s.Next == longest).System.Url, codeToken.Text, longest + 1);
        }
        else if (!token.Quoted && !token.IsPunctuation && token.Text.Split('|') is { Length: 2 or 3 } parts)
        {
            if (parts.Any(p => p.Length == 0))
            {
                Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give the system, the code and the value of the identifier type, {Example}.", position, position + 1));
                return [];
            }

            if (parts.Length == 3)
            {
                return [ValueParse.One(new TypedIdentifierValue(parts[0], parts[1], parts[2]), position, token) with { Open = false }];
            }

            (system, code, next) = (parts[0], parts[1], position + 1);
        }
        else
        {
            Fail(position, Specific, Error(
                MessageCodes.MissingValue, $"Give the system and the code of the identifier type, then the value, {Example}.", position, position + 1));
            return [];
        }

        if (next == _tokens.Count)
        {
            Fail(next, Specific, Error(MessageCodes.MissingValue, $"Give the value of the identifier after its type, {Example}.", position, next));
            return [];
        }

        return IdToken(next) is { } valueToken
            ? [new ValueParse(new TypedIdentifierValue(system, code, valueToken.Text), position, next + 1, next + 1, !valueToken.Quoted)]
            : [];
    }

    // "reference identifier NHS number 9434765919", "reference identifier http://acme.org/mrn|123456" or
    // "reference identifier 123456": the value forms of a token (R46).
    private List<ValueParse> IdentifierValues(ParameterDefinition parameter, int position)
    {
        if (_vocabulary.CodeSystems.Match(_tokens, position).ToList() is { Count: > 0 } systems)
        {
            var longest = systems.Max(s => s.Next);
            if (longest == _tokens.Count)
            {
                Fail(longest, Specific, Error(MessageCodes.MissingValue, "Give the identifier after the system.", longest - 1, longest));
                return [];
            }

            var url = systems.First(s => s.Next == longest).System.Url;
            return IdToken(longest) is { } idToken
                ? [new ValueParse(new TokenValue(url, idToken.Text), longest, longest + 1, longest + 1, !idToken.Quoted)]
                : [];
        }

        if (IdToken(position) is not { } token)
        {
            return [];
        }

        if (!token.Quoted && token.Text.Contains('|', StringComparison.Ordinal))
        {
            var read = ValueReader.Read(ForReader(token), parameter, Modifier.Identifier, null, _vocabulary.Definitions);
            if (read.Value is null)
            {
                Fail(position, Specific, Error(read.Code!, read.Text!, position, position + 1));
                return [];
            }

            return [ValueParse.One(read.Value, position, token)];
        }

        return [ValueParse.One(new TokenValue(null, token.Text), position, token)];
    }
}
