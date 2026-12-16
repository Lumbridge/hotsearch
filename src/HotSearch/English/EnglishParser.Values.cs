using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>A warning about a value.</summary>
internal enum ValueWarning
{
    /// <summary>No warning.</summary>
    None,

    /// <summary>A plain word given as a code.</summary>
    WordAsCode,

    /// <summary>A name given as the id of a reference.</summary>
    WordAsId,

    /// <summary>A plain word after <c>value</c>, read as text where the type also has a coded value (R215).</summary>
    WordAsText,
}

/// <summary>A value that was read.</summary>
/// <param name="Value">The value.</param>
/// <param name="From">The first token of the value text, without a system name before it.</param>
/// <param name="To">The token after the value text, before any <c>without a system</c>.</param>
/// <param name="Next">The position after the value.</param>
/// <param name="Open">True when the value is one unquoted word, so a word after it can be part of it.</param>
/// <param name="Warning">A warning about the value.</param>
internal readonly record struct ValueParse(SearchValue Value, int From, int To, int Next, bool Open, ValueWarning Warning = ValueWarning.None)
{
    /// <summary>A second value of the same parameter, as its own criterion, such as the upper end of <c>between</c>.</summary>
    public SearchValue? Second { get; init; }

    /// <summary>The parameter that the value is for, when it is not the one named, such as value-quantity for <c>value</c>.</summary>
    public string? Code { get; init; }

    /// <summary>The order of day and month that the value needs, or <see cref="DateOrder.Unknown"/>.</summary>
    public DateOrder Order { get; init; }

    /// <summary>Notes about the value, such as how a date was read.</summary>
    public IReadOnlyList<Message> Notes { get; init; } = [];

    /// <summary>True for an age, such as <c>aged over 18</c>, whose values are birth dates.</summary>
    public bool IsAge { get; init; }

    /// <summary>The modifier, such as exact, or null.</summary>
    public Modifier? Modifier { get; init; }

    /// <summary>True after <c>not</c>: <c>:not</c> on a token, and <c>ne</c> already on a number, date or quantity.</summary>
    public bool Negated { get; init; }

    /// <summary>What a list that starts with this value needs: <c>or</c> after <c>either</c>, <c>nor</c> after <c>neither</c>.</summary>
    public ListNeeds Needs { get; init; }

    /// <summary>The first token after the name, <c>is</c> and modifier words, or -1 when that is <see cref="From"/>.</summary>
    public int Head { get; init; } = -1;

    /// <summary>A value of one token.</summary>
    public static ValueParse One(SearchValue value, int position, Token token, ValueWarning warning = ValueWarning.None) =>
        new(value, position, position + 1, position + 1, !token.Quoted, warning);
}

// Values by parameter type. Dates, numbers and quantities are read in EnglishParser.Comparisons.cs.
internal sealed partial class EnglishParser
{
    private static readonly string[] Booleans = ["true", "false"];

    private static readonly PhraseTable<string> NoSystemWords =
        new([("without a system", "without a system"), ("with no system", "with no system")]);

    /// <summary>The values of a parameter at the position.</summary>
    /// <param name="draft">The draft so far, whose order of day and month a date must keep.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="position">The position of the value.</param>
    /// <param name="identifierSystem">The system that the parameter name gave, such as NHS number, or null.</param>
    private List<ValueParse> Values(Draft draft, ParameterDefinition parameter, int position, string? identifierSystem)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give a value for {parameter.Code}.", position - 1, position));
            return [];
        }

        if (_valueGroups.TryGetValue(parameter, out var members))
        {
            return ValueGroupValues(draft, members, position);
        }

        return parameter.Type switch
        {
            ParameterType.Date or ParameterType.Number or ParameterType.Quantity =>
                ComparisonValues(draft, parameter, position, new ReadMode()),
            ParameterType.Token => TokenValues(parameter, position, identifierSystem),
            ParameterType.String or ParameterType.Uri => TextValues(position),
            ParameterType.Reference => ReferenceValues(parameter, position),
            _ => NotRead(parameter, position),
        };
    }

    private List<ValueParse> NotRead(ParameterDefinition parameter, int position)
    {
        Fail(position, Specific, Error(
            MessageCodes.BadValue,
            $"{parameter.Code} is a {parameter.Type.ToString().ToLowerInvariant()} parameter, which cannot be given this way.",
            position - 1,
            position));
        return [];
    }

    private List<ValueParse> TextValues(int position) =>
        ValueToken(position) is { } token ? [ValueParse.One(new TextValue(token.Text), position, token)] : [];

    private List<ValueParse> ReferenceValues(ParameterDefinition parameter, int position)
    {
        if (IdToken(position) is not { } token)
        {
            return [];
        }

        var read = ValueReader.Read(ForReader(token), parameter, null, null, _vocabulary.Definitions);
        if (read.Value is null)
        {
            Fail(position, Specific, Error(read.Code!, read.Text!, position, position + 1));
            return [];
        }

        var warning = read.Value is ReferenceValue reference && IsWordAsId(reference) ? ValueWarning.WordAsId : ValueWarning.None;
        return [ValueParse.One(read.Value, position, token, warning)];
    }

    /// <summary>True for an id with no type that has letters only, which is almost certainly a name.</summary>
    private static bool IsWordAsId(ReferenceValue reference) => reference.Type is null && reference.Id.All(char.IsAsciiLetter);

    private List<ValueParse> TokenValues(ParameterDefinition parameter, int position, string? identifierSystem)
    {
        if (identifierSystem is not null)
        {
            return IdToken(position) is { } token
                ? [ValueParse.One(new TokenValue(identifierSystem, token.Text), position, token)]
                : [];
        }

        // An identifier is an id too: "with identifier born after 1980" is not identifier=born (R50).
        if (parameter.Code == "identifier" && IdToken(position) is null)
        {
            return [];
        }

        var systems = _vocabulary.CodeSystems.Match(_tokens, position).ToList();
        if (systems.Count > 0 && HasFixedCodes(parameter))
        {
            SystemNotAllowed(parameter, position, systems.Max(s => s.Next));
            return [];
        }

        if (IsBoolean(parameter))
        {
            return BooleanValues(position);
        }

        if (systems.Count > 0)
        {
            return CodesOfSystems(parameter, systems);
        }

        if (parameter.Codes.Count > 0 && !(IsPlainWord(position) && _tokens[position].Text.Contains('|', StringComparison.Ordinal)))
        {
            return FixedCodes(parameter, position);
        }

        return PlainTokens(parameter, position);
    }

    private List<ValueParse> BooleanValues(int position)
    {
        if (ValueToken(position) is not { } token)
        {
            return [];
        }

        if (Booleans.FirstOrDefault(b => string.Equals(b, token.Text, StringComparison.OrdinalIgnoreCase)) is { } value)
        {
            return [ValueParse.One(new TokenValue(null, value), position, token) with { Open = false }];
        }

        Fail(position, Specific, Error(MessageCodes.UnknownCode, $"\"{token.Text}\" is not true or false.", position, position + 1, Booleans));
        return [];
    }

    /// <summary>True for a parameter whose codes are a fixed list, or that is true or false: a code system name is not allowed.</summary>
    private static bool HasFixedCodes(ParameterDefinition parameter) => parameter.Codes.Count > 0 || IsBoolean(parameter);

    // "gender LOINC male": a code system name where the codes are a fixed list. The suggestion is the code alone when
    // it is in the list, else the closest codes.
    private void SystemNotAllowed(ParameterDefinition parameter, int position, int systemEnd)
    {
        var codes = IsBoolean(parameter) ? Booleans : parameter.Codes;
        var text = $"{parameter.Code} takes only its own codes ({string.Join(", ", codes)}), so a code system cannot be named.";
        var matches = systemEnd == _tokens.Count ? []
            : IsBoolean(parameter)
                ? (Booleans.Any(b => string.Equals(b, _tokens[systemEnd].Text, StringComparison.OrdinalIgnoreCase)) ? [systemEnd + 1] : [])
                : FixedCodeMatches(parameter, systemEnd).Select(m => m.To).ToList();
        if (matches.Count > 0)
        {
            var end = matches.Max();
            Fail(systemEnd, Specific, Error(MessageCodes.SystemNotAllowed, text, position, end, [Original(systemEnd, end)]));
            return;
        }

        if (systemEnd == _tokens.Count || (!IsPlainWord(systemEnd) && !_tokens[systemEnd].Quoted))
        {
            Fail(systemEnd, Specific, Error(MessageCodes.SystemNotAllowed, text, position, systemEnd));
            return;
        }

        Fail(systemEnd, Specific, Error(
            MessageCodes.SystemNotAllowed,
            text,
            position,
            systemEnd + 1,
            IsBoolean(parameter) ? Booleans : Suggestions.For(_tokens[systemEnd].Text, codes)));
    }

    // "LOINC 1234-5": a code system name, then a code. A word that is part of a longer system name at the same
    // position, or that starts a system name, is not a code: "SNOMED CT" alone and "SNOMED SNOMED" have no code.
    private List<ValueParse> CodesOfSystems(ParameterDefinition parameter, List<(CodeSystem System, int Next)> systems)
    {
        var longest = systems.Max(s => s.Next);
        var values = new List<ValueParse>();
        foreach (var (system, next) in systems.Where(s => s.Next == longest))
        {
            if (next == _tokens.Count)
            {
                Fail(next, Specific, Error(MessageCodes.MissingValue, $"Give a {system.Name} code for {parameter.Code}.", next - 1, next));
            }
            else if (_vocabulary.CodeSystems.Match(_tokens, next).Any())
            {
                Fail(next, Specific, Error(
                    MessageCodes.MissingValue,
                    $"Give a {system.Name} code for {parameter.Code}. \"{_tokens[next].Text}\" is a code system name; to search for it as a code, put it in quotes.",
                    next,
                    next + 1,
                    [Quote(next, next + 1)]));
            }
            else if (ValueToken(next) is { } code)
            {
                values.Add(ValueParse.One(new TokenValue(system.Url, code.Text), next, code));
            }
        }

        return values;
    }

    // A code of a fixed list. Several words can give one code: "in progress" is in-progress.
    private List<ValueParse> FixedCodes(ParameterDefinition parameter, int position)
    {
        var values = FixedCodeMatches(parameter, position)
            .Select(m => new ValueParse(new TokenValue(null, m.Code), position, m.To, m.To, false))
            .ToList();
        if (values.Count == 0 && ValueToken(position) is { } unknown)
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownCode,
                $"\"{unknown.Text}\" is not a code of {parameter.Code}. The codes are {string.Join(", ", parameter.Codes)}.",
                position,
                position + 1,
                Suggestions.For(unknown.Text, parameter.Codes)));
        }

        return values;
    }

    // The codes of the fixed list that the words at the position give, each with the position after its words.
    private List<(string Code, int To)> FixedCodeMatches(ParameterDefinition parameter, int position)
    {
        var matches = new List<(string, int)>();
        var words = string.Empty;
        for (var i = position; i < _tokens.Count && i < position + 5; i++)
        {
            var token = _tokens[i];
            if (token.IsPunctuation || (token.Quoted && i > position))
            {
                break;
            }

            words += Key(token.Text);
            matches.AddRange(parameter.Codes.Where(code => Key(code) == words).Select(code => (code, i + 1)));
            if (token.Quoted)
            {
                break;
            }
        }

        return matches;

        static string Key(string text) =>
            text.Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace("_", string.Empty, StringComparison.Ordinal)
                .Replace(" ", string.Empty, StringComparison.Ordinal)
                .ToUpperInvariant();
    }

    // One word or a quoted value, with an optional "without a system". A word with a | in it is system|code.
    private List<ValueParse> PlainTokens(ParameterDefinition parameter, int position)
    {
        if (ValueToken(position) is not { } token)
        {
            return [];
        }

        if (!token.Quoted && token.Text.Contains('|', StringComparison.Ordinal))
        {
            var read = ValueReader.Read(ForReader(token), parameter, null, null, _vocabulary.Definitions);
            if (read.Value is null)
            {
                Fail(position, Specific, Error(read.Code!, read.Text!, position, position + 1));
                return [];
            }

            return [ValueParse.One(read.Value, position, token)];
        }

        var values = new List<ValueParse>
        {
            ValueParse.One(
                new TokenValue(null, token.Text), position, token, IsWordAsCode(parameter, token.Text) ? ValueWarning.WordAsCode : ValueWarning.None),
        };
        values.AddRange(NoSystemWords.Match(_tokens, position + 1)
            .Select(m => new ValueParse(new TokenValue(string.Empty, token.Text), position, position + 1, m.Next, false)));
        return values;
    }

    // A plain word of 4 or more letters given as a code of a code, Coding or CodeableConcept with no fixed list.
    // A code of one of the types that a chain can refer to is not such a word.
    private bool IsWordAsCode(ParameterDefinition parameter, string text) =>
        text.Length >= 4 && text.All(char.IsLetter) && parameter.Codes.Count == 0
        && !(_someCodes.TryGetValue(parameter, out var codes) && codes.Contains(text))
        && parameter.ElementTypes.Any(t => t is "code" or "Coding" or "CodeableConcept");

    private static bool IsBoolean(ParameterDefinition parameter) =>
        parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => t == "boolean");

    /// <summary>
    /// The token of a reference id at the position, as <see cref="ValueToken"/>, except that an unquoted word that
    /// starts a clause, such as <c>born</c> or <c>named</c>, is not an id (R50).
    /// </summary>
    private Token? IdToken(int position)
    {
        var token = _tokens[position];
        // A comparison word, such as "over", has its own message (R24).
        if (token.Quoted || !Vocabulary.IsClauseStart(token.Text) || ComparisonPhraseEnd(position) is not null)
        {
            return ValueToken(position);
        }

        Fail(position, Specific, Error(
            MessageCodes.MissingValue,
            $"\"{token.Text}\" starts a clause, so it is not read as an id. To use it as an id, put it in quotes.",
            position,
            position + 1,
            [Quote(position, position + 1)]));
        return null;
    }

    /// <summary>
    /// The token at the position when it can be a value: quoted and not empty, or a plain word. Else records why not
    /// and returns null.
    /// </summary>
    private Token? ValueToken(int position)
    {
        var token = _tokens[position];
        if (token.Quoted)
        {
            if (token.Text.Length > 0)
            {
                return token;
            }

            Fail(position, Specific, Error(MessageCodes.MissingValue, "The quotes are empty. Give a value.", position, position + 1));
            return null;
        }

        if (ComparisonPhraseEnd(position) is { } end)
        {
            ComparisonAsValue(position, end);
            return null;
        }

        if (IsPlainWord(position))
        {
            return token;
        }

        if (token.IsPunctuation)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, "Give a value here.", position, position + 1));
        }
        else
        {
            Fail(position, Specific, Error(
                MessageCodes.MissingValue,
                $"\"{token.Text}\" is a keyword, so it is not read as a value. To search for it, put it in quotes.",
                position,
                position + 1,
                [Quote(position, position + 1)]));
        }

        return null;
    }

    // The value with FHIR escapes for ValueReader. In an unquoted word a | separates parts; in quotes it is text.
    private static string ForReader(Token token) =>
        token.Quoted
            ? ValueEscaping.Escape(token.Text)
            : string.Join('|', token.Text.Split('|').Select(ValueEscaping.Escape));
}
