using System.Globalization;
using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>A value that was read, or the reason it could not be.</summary>
/// <param name="Value">The value, or null when there is a problem.</param>
/// <param name="Code">The message code of the problem, or null.</param>
/// <param name="Text">The message text of the problem, or null.</param>
internal readonly record struct ValueResult(SearchValue? Value, string? Code, string? Text)
{
    public static ValueResult Ok(SearchValue value) => new(value, null, null);

    public static ValueResult Problem(string code, string text) => new(null, code, text);
}

/// <summary>
/// Reads one search value by the type of its parameter, and checks the forms of dates, numbers, ids and positions.
/// The English parser uses the same checks.
/// </summary>
internal static partial class ValueReader
{
    /// <summary>
    /// Reads one value, still with its FHIR escapes, as the parameter and modifier say. A comma has already split
    /// the values.
    /// </summary>
    /// <param name="item">The value, not empty, with its escapes.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="modifier">The modifier, or null.</param>
    /// <param name="typeModifier">A resource type written as a modifier, such as Patient in <c>subject:Patient</c>, or null.</param>
    /// <param name="definitions">The definitions, for the parts of a composite.</param>
    public static ValueResult Read(
        string item, ParameterDefinition parameter, Modifier? modifier, string? typeModifier, FhirDefinitions definitions)
    {
        if (modifier == Modifier.Missing)
        {
            return item switch
            {
                "true" => ValueResult.Ok(new BooleanValue(true)),
                "false" => ValueResult.Ok(new BooleanValue(false)),
                _ => ValueResult.Problem(MessageCodes.BadValue, ":missing takes true or false."),
            };
        }

        if (IsNear(parameter))
        {
            return ReadNear(item, definitions.Version);
        }

        if (modifier is Modifier.Text or Modifier.In or Modifier.NotIn or Modifier.CodeText or Modifier.TextAdvanced)
        {
            return ValueResult.Ok(new TextValue(ValueEscaping.Unescape(item)));
        }

        return parameter.Type switch
        {
            ParameterType.Token => modifier == Modifier.OfType ? ReadTypedIdentifier(item) : ReadToken(item),
            ParameterType.Reference => modifier == Modifier.Identifier ? ReadToken(item) : ReadReference(item, typeModifier),
            ParameterType.Number => ReadOrdered(item, IsNumber, MessageCodes.BadNumber, "is not a number"),
            ParameterType.Date => ReadOrdered(item, IsDate, MessageCodes.BadDate, "is not a FHIR date: use yyyy, yyyy-MM, yyyy-MM-dd or yyyy-MM-ddThh:mm[:ss], with Z or +hh:mm after a time"),
            ParameterType.Quantity => ReadQuantity(item),
            ParameterType.Composite => ReadComposite(item, parameter, definitions),
            _ => ValueResult.Ok(new TextValue(ValueEscaping.Unescape(item))),
        };
    }

    /// <summary>True for the Location <c>near</c> parameter, which has its own value form.</summary>
    public static bool IsNear(ParameterDefinition parameter) => parameter is { Resource: "Location", Code: "near" };

    /// <summary>True for a decimal number, which can have an exponent, such as <c>-5.4</c> or <c>1e2</c>.</summary>
    public static bool IsNumber(string text) => NumberPattern().IsMatch(text);

    /// <summary>
    /// True for a real date in the form <c>yyyy</c>, <c>yyyy-MM</c>, <c>yyyy-MM-dd</c> or
    /// <c>yyyy-MM-ddThh:mm[:ss[.fff]][Z|±hh:mm]</c>.
    /// </summary>
    public static bool IsDate(string text)
    {
        var match = DatePattern().Match(text);
        if (!match.Success)
        {
            return false;
        }

        int Group(int i) => match.Groups[i].Success ? int.Parse(match.Groups[i].ValueSpan, CultureInfo.InvariantCulture) : 0;
        var year = Group(1);
        if (year < 1)
        {
            return false;
        }

        if (match.Groups[2].Success && Group(2) is < 1 or > 12)
        {
            return false;
        }

        if (match.Groups[3].Success && (Group(3) < 1 || Group(3) > DateTime.DaysInMonth(year, Group(2))))
        {
            return false;
        }

        return Group(4) <= 23 && Group(5) <= 59 && Group(6) <= 59 && Group(8) <= 14 && Group(9) <= 59;
    }

    /// <summary>
    /// The time span that a date covers, in UTC: a year, a month, a day, a minute or a second. A date with no time zone
    /// is read as UTC. Null when it is not a real date or the span leaves the calendar.
    /// </summary>
    public static (DateTime Start, DateTime End)? DateSpan(string text)
    {
        if (!IsDate(text))
        {
            return null;
        }

        var match = DatePattern().Match(text);
        int Group(int i) => match.Groups[i].Success ? int.Parse(match.Groups[i].ValueSpan, CultureInfo.InvariantCulture) : 0;
        try
        {
            var start = new DateTime(Group(1), Math.Max(1, Group(2)), Math.Max(1, Group(3)), Group(4), Group(5), Group(6), DateTimeKind.Utc);
            if (match.Groups[7].Success && match.Groups[7].Value != "Z")
            {
                var offset = new TimeSpan(Group(8), Group(9), 0);
                start = match.Groups[7].Value[0] == '-' ? start + offset : start - offset;
            }

            var end = match.Groups[6].Success ? start.AddSeconds(1)
                : match.Groups[5].Success ? start.AddMinutes(1)
                : match.Groups[3].Success ? start.AddDays(1)
                : match.Groups[2].Success ? start.AddMonths(1)
                : start.AddYears(1);
            return (start, end);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>True for a FHIR id: 1 to 64 letters, digits, hyphens and full stops.</summary>
    public static bool IsId(string text) => IdPattern().IsMatch(text);

    /// <summary>The problem with a position, or null when it is valid.</summary>
    public static string? NearProblem(NearValue near)
    {
        if (!TryCoordinate(near.Latitude, 90))
        {
            return "The latitude must be a number from -90 to 90.";
        }

        if (!TryCoordinate(near.Longitude, 180))
        {
            return "The longitude must be a number from -180 to 180.";
        }

        if (near.Distance is not null && !IsNumber(near.Distance))
        {
            return "The distance must be a number.";
        }

        return null;
    }

    /// <summary>
    /// Splits a prefix from a number or date. The prefix is the first two letters when a digit, a minus or a full
    /// stop follows them. <c>eq</c> is read as no prefix.
    /// </summary>
    /// <returns>False when the two letters are not a prefix.</returns>
    public static bool TrySplitPrefix(string text, out Prefix? prefix, out string literal)
    {
        prefix = null;
        literal = text;
        if (text.Length < 3 || !char.IsAsciiLetter(text[0]) || !char.IsAsciiLetter(text[1])
            || !(char.IsAsciiDigit(text[2]) || text[2] is '-' or '.'))
        {
            return true;
        }

        if (SyntaxNames.ParsePrefix(text[..2]) is not { } parsed)
        {
            return false;
        }

        prefix = parsed == Prefix.Eq ? null : parsed;
        literal = text[2..];
        return true;
    }

    private static ValueResult ReadOrdered(string item, Func<string, bool> isValid, string code, string problem)
    {
        var text = ValueEscaping.Unescape(item);
        if (!TrySplitPrefix(text, out var prefix, out var literal) || !isValid(literal))
        {
            return ValueResult.Problem(code, $"\"{text}\" {problem}.");
        }

        return ValueResult.Ok(new OrderedValue(prefix, literal));
    }

    private static ValueResult ReadToken(string item)
    {
        var parts = ValueEscaping.Split(item, '|');
        return parts.Count switch
        {
            1 => ValueResult.Ok(new TokenValue(null, ValueEscaping.Unescape(parts[0]))),
            2 => ValueResult.Ok(new TokenValue(
                ValueEscaping.Unescape(parts[0]),
                parts[1].Length == 0 ? null : ValueEscaping.Unescape(parts[1]))),
            _ => ValueResult.Problem(MessageCodes.BadValue, "A token has at most two parts: system|code. Write \\| for a | in a value."),
        };
    }

    private static ValueResult ReadTypedIdentifier(string item)
    {
        var parts = ValueEscaping.Split(item, '|');
        return parts.Count == 3
            ? ValueResult.Ok(new TypedIdentifierValue(
                ValueEscaping.Unescape(parts[0]), ValueEscaping.Unescape(parts[1]), ValueEscaping.Unescape(parts[2])))
            : ValueResult.Problem(MessageCodes.BadValue, ":of-type takes three parts: system|code|value.");
    }

    private static ValueResult ReadReference(string item, string? typeModifier)
    {
        if (item.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
            || item.StartsWith("https:", StringComparison.OrdinalIgnoreCase)
            || item.StartsWith("urn:", StringComparison.OrdinalIgnoreCase))
        {
            if (typeModifier is not null)
            {
                return ValueResult.Problem(MessageCodes.BadValue, $"With :{typeModifier}, give an id, not a URL.");
            }

            var parts = ValueEscaping.Split(item, '|');
            return parts.Count switch
            {
                1 => ValueResult.Ok(new UrlReferenceValue(ValueEscaping.Unescape(parts[0]), null)),
                2 when parts[1].Length > 0 => ValueResult.Ok(
                    new UrlReferenceValue(ValueEscaping.Unescape(parts[0]), ValueEscaping.Unescape(parts[1]))),
                _ => ValueResult.Problem(MessageCodes.BadValue, "A URL reference is url or url|version."),
            };
        }

        var text = ValueEscaping.Unescape(item);
        var match = ReferencePattern().Match(text);
        if (!match.Success)
        {
            return typeModifier is null
                ? ValueResult.Ok(new UrlReferenceValue(text, null))
                : ValueResult.Problem(MessageCodes.BadValue, $"With :{typeModifier}, give an id.");
        }

        var type = match.Groups[1].Success ? match.Groups[1].Value : null;
        var version = match.Groups[3].Success ? match.Groups[3].Value : null;
        if (typeModifier is not null)
        {
            if (type is not null && type != typeModifier)
            {
                return ValueResult.Problem(MessageCodes.BadValue, $"The value is a {type}, but the modifier says {typeModifier}.");
            }

            type = typeModifier;
        }

        return ValueResult.Ok(new ReferenceValue(type, match.Groups[2].Value, version));
    }

    private static ValueResult ReadQuantity(string item)
    {
        var parts = ValueEscaping.Split(item, '|');
        if (parts.Count is not (1 or 3))
        {
            return ValueResult.Problem(MessageCodes.BadValue, "A quantity is number, or number|system|unit.");
        }

        var text = ValueEscaping.Unescape(parts[0]);
        if (!TrySplitPrefix(text, out var prefix, out var number) || !IsNumber(number))
        {
            return ValueResult.Problem(MessageCodes.BadNumber, $"\"{text}\" is not a number.");
        }

        if (parts.Count == 1)
        {
            return ValueResult.Ok(new QuantityValue(prefix, number, null, null));
        }

        return ValueResult.Ok(new QuantityValue(
            prefix,
            number,
            parts[1].Length == 0 ? null : ValueEscaping.Unescape(parts[1]),
            parts[2].Length == 0 ? null : ValueEscaping.Unescape(parts[2])));
    }

    private static ValueResult ReadComposite(string item, ParameterDefinition parameter, FhirDefinitions definitions)
    {
        var parts = ValueEscaping.Split(item, '$');
        if (parts.Count != parameter.Components.Count || parts.Any(p => p.Length == 0))
        {
            return ValueResult.Problem(
                MessageCodes.BadComposite,
                $"{parameter.Code} takes {parameter.Components.Count} parts joined with $: "
                + string.Join('$', parameter.Components.Select(c => c.Code)) + ".");
        }

        var values = new List<SearchValue>();
        for (var i = 0; i < parts.Count; i++)
        {
            var component = definitions.Find(parameter.Resource, parameter.Components[i].Code);
            var result = component is null || component.Type == ParameterType.Composite
                ? ValueResult.Ok(new TextValue(ValueEscaping.Unescape(parts[i])))
                : Read(parts[i], component, null, null, definitions);
            if (result.Value is null)
            {
                return result;
            }

            values.Add(result.Value);
        }

        return ValueResult.Ok(new CompositeValue([.. values]));
    }

    private static ValueResult ReadNear(string item, FhirVersion version)
    {
        var stu3 = version == FhirVersion.Stu3;
        var parts = ValueEscaping.Split(item, stu3 ? ':' : '|').Select(ValueEscaping.Unescape).ToList();
        if (stu3 ? parts.Count != 2 : parts.Count is < 2 or > 4)
        {
            return ValueResult.Problem(
                MessageCodes.BadNear,
                stu3 ? "near is latitude:longitude in STU3." : "near is latitude|longitude|distance|units.");
        }

        var near = new NearValue(
            parts[0],
            parts[1],
            parts.Count > 2 && parts[2].Length > 0 ? parts[2] : null,
            parts.Count > 3 && parts[3].Length > 0 ? parts[3] : null);
        return NearProblem(near) is { } problem ? ValueResult.Problem(MessageCodes.BadNear, problem) : ValueResult.Ok(near);
    }

    private static bool TryCoordinate(string text, double limit) =>
        IsNumber(text)
        && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && Math.Abs(value) <= limit;

    [GeneratedRegex(@"^[+-]?([0-9]+(\.[0-9]+)?|\.[0-9]+)([eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(
        @"^([0-9]{4})(?:-([0-9]{2})(?:-([0-9]{2})(?:T([0-9]{2}):([0-9]{2})(?::([0-9]{2})(?:\.[0-9]+)?)?(Z|[+-]([0-9]{2}):([0-9]{2}))?)?)?)?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"^[A-Za-z0-9\-.]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^(?:([A-Z][A-Za-z]*)/)?([^/]+)(?:/_history/([^/]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();
}
