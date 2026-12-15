using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>A value that was read.</summary>
/// <param name="Value">The value.</param>
/// <param name="Next">The position after the value.</param>
/// <param name="Open">True when the value is one unquoted word, so a word after it can be part of it.</param>
/// <param name="WordAsCode">True when a plain word is given as a code, which gets a warning.</param>
internal readonly record struct ValueParse(SearchValue Value, int Next, bool Open, bool WordAsCode);

// Values by parameter type. Dates, numbers and quantities are added by a later task.
internal sealed partial class EnglishParser
{
    private static readonly string[] Booleans = ["true", "false"];

    private static readonly PhraseTable<string> NoSystemWords =
        new([("without a system", "without a system"), ("with no system", "with no system")]);

    /// <summary>The values of a parameter at the position.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <param name="position">The position of the value.</param>
    /// <param name="identifierSystem">The system that the parameter name gave, such as NHS number, or null.</param>
    private List<ValueParse> Values(ParameterDefinition parameter, int position, string? identifierSystem)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give a value for {parameter.Code}.", position - 1, position));
            return [];
        }

        return parameter.Type switch
        {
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
        ValueToken(position) is { } token ? [new ValueParse(new TextValue(token.Text), position + 1, !token.Quoted, false)] : [];

    private List<ValueParse> ReferenceValues(ParameterDefinition parameter, int position)
    {
        if (ValueToken(position) is not { } token)
        {
            return [];
        }

        var read = ValueReader.Read(ForReader(token), parameter, null, null, _vocabulary.Definitions);
        if (read.Value is null)
        {
            Fail(position, Specific, Error(read.Code!, read.Text!, position, position + 1));
            return [];
        }

        return [new ValueParse(read.Value, position + 1, !token.Quoted, false)];
    }

    private List<ValueParse> TokenValues(ParameterDefinition parameter, int position, string? identifierSystem)
    {
        if (identifierSystem is not null)
        {
            return ValueToken(position) is { } token
                ? [new ValueParse(new TokenValue(identifierSystem, token.Text), position + 1, !token.Quoted, false)]
                : [];
        }

        if (IsBoolean(parameter))
        {
            return BooleanValues(position);
        }

        var systems = _vocabulary.CodeSystems.Match(_tokens, position).ToList();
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
            return [new ValueParse(new TokenValue(null, value), position + 1, false, false)];
        }

        Fail(position, Specific, Error(MessageCodes.UnknownCode, $"\"{token.Text}\" is not true or false.", position, position + 1, Booleans));
        return [];
    }

    // "LOINC 1234-5": a code system name, then a code.
    private List<ValueParse> CodesOfSystems(ParameterDefinition parameter, List<(CodeSystem System, int Next)> systems)
    {
        var values = new List<ValueParse>();
        foreach (var (system, next) in systems)
        {
            if (next == _tokens.Count)
            {
                Fail(next, Specific, Error(MessageCodes.MissingValue, $"Give a {system.Name} code for {parameter.Code}.", next - 1, next));
            }
            else if (ValueToken(next) is { } code)
            {
                values.Add(new ValueParse(new TokenValue(system.Url, code.Text), next + 1, !code.Quoted, false));
            }
        }

        return values;
    }

    // A code of a fixed list. Several words can give one code: "in progress" is in-progress.
    private List<ValueParse> FixedCodes(ParameterDefinition parameter, int position)
    {
        var values = new List<ValueParse>();
        var words = string.Empty;
        for (var i = position; i < _tokens.Count && i < position + 5; i++)
        {
            var token = _tokens[i];
            if (token.IsPunctuation || (token.Quoted && i > position))
            {
                break;
            }

            words += Key(token.Text);
            values.AddRange(parameter.Codes
                .Where(code => Key(code) == words)
                .Select(code => new ValueParse(new TokenValue(null, code), i + 1, false, false)));
            if (token.Quoted)
            {
                break;
            }
        }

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

            return [new ValueParse(read.Value, position + 1, true, false)];
        }

        var values = new List<ValueParse>
        {
            new(new TokenValue(null, token.Text), position + 1, !token.Quoted, IsWordAsCode(parameter, token.Text)),
        };
        values.AddRange(NoSystemWords.Match(_tokens, position + 1)
            .Select(m => new ValueParse(new TokenValue(string.Empty, token.Text), m.Next, false, false)));
        return values;
    }

    // A plain word of 4 or more letters given as a code of a code, Coding or CodeableConcept with no fixed list.
    private static bool IsWordAsCode(ParameterDefinition parameter, string text) =>
        text.Length >= 4 && text.All(char.IsLetter) && parameter.Codes.Count == 0
        && parameter.ElementTypes.Any(t => t is "code" or "Coding" or "CodeableConcept");

    private static bool IsBoolean(ParameterDefinition parameter) =>
        parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => t == "boolean");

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
