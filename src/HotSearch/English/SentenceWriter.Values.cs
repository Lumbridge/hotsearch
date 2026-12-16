using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.English;

// The words of a condition on one parameter, and of its values.
internal sealed partial class SentenceWriter
{
    // Words that mean something to the parser before a value or in place of one, so a value that is one of them gets quotes.
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "any", "all", "exactly", "contains", "containing", "starts", "begins", "beginning", "text", "now", "everything", "true", "false",
    };

    private Phrase? ConditionWords(IReadOnlyList<string> types, IReadOnlyList<ParameterCriterion> own, Explicit level)
    {
        var first = own[0];
        if (Parameter(types, first.Code) is not { } parameter || own.Any(c => c.Values.Count == 0))
        {
            return null;
        }

        if (first.Modifier == Modifier.Missing)
        {
            var called = level.HasFlag(Explicit.Codes) ? first.Code : Name(first.Code);
            return first.Values is not [BooleanValue { Value: var missing }] ? null
                : missing ? new Phrase($"without {ResourceNames.Article(called)} {called}")
                : new Phrase($"with any {called}") { With = true };
        }

        if (parameter.Type == ParameterType.Composite)
        {
            return CompositeWords(types, parameter, first, level);
        }

        if (first.Values is [NearValue near])
        {
            return NearWords(near);
        }

        var hasOr = own.Any(c => c.Values.Count > 1);
        if (!level.HasFlag(Explicit.Codes) && Everyday(types, parameter, own, level) is { } everyday)
        {
            return everyday with { HasOr = hasOr };
        }

        return NameAndValue(types, own, level) is { } said ? new Phrase($"with {said.Name} {said.Value}") { With = true, HasOr = hasOr } : null;
    }

    // "female", "final", "active": the first condition on a noun, as a word before it.
    private string? Adjective(IReadOnlyList<string> types, Node node)
    {
        if (types.Count != 1 || node is not Conditions { Own: [{ Modifier: null, Values: [TokenValue { System: null, Code: { } code }] } own] }
            || Parameter(types, own.Code) is not { } parameter)
        {
            return null;
        }

        var word = IsTrueOrFalse(parameter) ? (code == "true" ? own.Code : null)
            : own.Code is "gender" or "status" && parameter.Codes.Contains(code, StringComparer.Ordinal) ? code
            : null;
        return word is not null && word.All(char.IsAsciiLetterLower) && !Vocabulary.IsNotAdjective(word) ? word : null;
    }

    private static bool IsTrueOrFalse(ParameterDefinition parameter) => parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => t == "boolean");

    // The phrases that a person says in place of "with" and the name of the parameter.
    private Phrase? Everyday(IReadOnlyList<string> types, ParameterDefinition parameter, IReadOnlyList<ParameterCriterion> own, Explicit level)
    {
        var first = own[0];
        if (parameter.Type == ParameterType.Date)
        {
            var verb = parameter.Code switch { "birthdate" => "born", "_lastUpdated" => "updated", _ => null };
            return verb is null || own.Any(c => c.Modifier is not null || c.Values.Any(v => v is not OrderedValue { Prefix: not Prefix.Ne })) ? null
                : Range(own) is { } range ? new Phrase($"{verb} {range}")
                : new Phrase($"{verb} {string.Join(" and ", own.Select(c => List([.. c.Values.Select(v => Date((OrderedValue)v, named: false))], "or")))}");
        }

        if (own.Count > 1)
        {
            return null;
        }

        if (parameter.Type == ParameterType.Reference && first.Modifier is null)
        {
            return LinkedIds(types, parameter, first);
        }

        if (parameter.Code == "_list" && first is { Modifier: null, Values: [var list] }
            && (list is TextValue text ? text.Text : (list as TokenValue)?.Code) is { } name && name.StartsWith("$current-", StringComparison.Ordinal))
        {
            return new Phrase($"in the current {name["$current-".Length..].Replace('-', ' ')} list");
        }

        var lead = (parameter.Code, first.Modifier) switch
        {
            ("name", null) when parameter.Type == ParameterType.String => "named",
            ("name", Modifier.Exact) when parameter.Type == ParameterType.String => "named",
            ("_tag", null) => "tagged",
            ("_security", null) => "with security label",
            ("_profile", null) => "conforming to",
            ("_source", null) => "from source",
            ("_content", null) => "mentioning",
            ("_text", null) => "with narrative mentioning",
            ("_list", null) => "in list",
            _ => null,
        };
        if (lead is not null && Values(parameter, first, level) is { } values)
        {
            return new Phrase($"{lead} {values}") { With = lead.StartsWith("with ", StringComparison.Ordinal) };
        }

        // "with NHS number 943...", "with any LOINC code".
        if (first is { Modifier: null, Values: [TokenValue { System: { Length: > 0 } url } token] } && !level.HasFlag(Explicit.Systems) && SystemNamed(url) is { } system)
        {
            var called = system.IsIdentifierSystem && parameter.Code == "identifier" ? system.Name : null;
            return token.Code is null
                ? called is not null || parameter.Code == "code" ? new Phrase($"with any {called ?? system.Name + " code"}") { With = true } : null
                : called is not null ? new Phrase($"with {called} {Text(token.Code, level)}") { With = true } : null;
        }

        return null;
    }

    // "for patient 23": a reference to a patient by the link that "for" means.
    private Phrase? LinkedIds(IReadOnlyList<string> types, ParameterDefinition parameter, ParameterCriterion criterion)
    {
        var targets = LinkResolver.Targets(_definitions, types, parameter.Code);
        var ids = criterion.Values.OfType<ReferenceValue>().Where(r => r.Version is null && (r.Type is null ? targets is ["Patient"] : r.Type == "Patient" && targets.Count > 1)).ToList();
        return ids.Count == criterion.Values.Count && IsTheLink(types, "Patient", parameter.Code, reverse: false)
            ? new Phrase($"for patient {List([.. ids.Select(r => r.Id)], "or")}")
            : null;
    }

    private (string Name, string Value)? NameAndValue(IReadOnlyList<string> types, IReadOnlyList<ParameterCriterion> own, Explicit level)
    {
        var code = own[0].Code;
        if (Parameter(types, code) is not { } parameter)
        {
            return null;
        }

        var group = level.HasFlag(Explicit.Codes) ? null : ValueGroup(types, parameter, own);

        // After "value" only quotes say that the value is a string.
        var values = group is not null && parameter.Type == ParameterType.String ? level | Explicit.Quotes : level;
        var said = Range(own) is { } range ? [range] : own.Select(c => Values(parameter, c, values)).ToList();
        return said.Contains(null) ? null : (level.HasFlag(Explicit.Codes) ? code : group ?? Name(code), string.Join(" and ", said));
    }

    /// <summary>The everyday name of a parameter, such as <c>family name</c>, or its code with spaces.</summary>
    private static string Name(string code) => ParameterNames.Spoken(code) ?? (code.StartsWith('_') ? code : code.Replace('-', ' '));

    // "value" for value-quantity, when the kind of the value says which parameter it is.
    private string? ValueGroup(IReadOnlyList<string> types, ParameterDefinition parameter, IReadOnlyList<ParameterCriterion> own)
    {
        var group = ParameterNames.ValueGroups.FirstOrDefault(g => ParameterNames.ValueSuffixes.Any(s => parameter.Code == $"{g}-{s}"));
        return group is null || own[0].Modifier is not null || types.Any(t => _definitions.Find(t, group) is not null)
            || (parameter.Type == ParameterType.Token && own.Any(c => c.Values.Any(v => v is not TokenValue { System: not null })))
            ? null
            : group.Replace('-', ' ');
    }

    // "between 1980 and 1990", "between 4 and 6 mg"
    private string? Range(IReadOnlyList<ParameterCriterion> own) => own switch
    {
        [{ Modifier: null, Values: [OrderedValue { Prefix: Prefix.Ge } low] }, { Values: [OrderedValue { Prefix: Prefix.Le } high] }] => $"between {low.Literal} and {high.Literal}",
        [{ Modifier: null, Values: [QuantityValue { Prefix: Prefix.Ge } low] }, { Values: [QuantityValue { Prefix: Prefix.Le } high] }]
            when low.System == high.System && low.Unit == high.Unit && Quantity(high, Explicit.None) is { } top => $"between {low.Number} and {top}",
        _ => null,
    };

    private static Prefix? PrefixOf(SearchValue value) => value switch
    {
        OrderedValue ordered => ordered.Prefix,
        QuantityValue quantity => quantity.Prefix,
        _ => null,
    };

    // The values of a criterion with "or" between them, after the words of its modifier; or null when English cannot say them.
    private string? Values(ParameterDefinition parameter, ParameterCriterion criterion, Explicit level)
    {
        var lead = criterion.Modifier switch
        {
            null => string.Empty,
            Modifier.Exact => "exactly ",
            Modifier.Contains => "containing ",
            Modifier.Text => "text ",
            Modifier.Not when criterion.Values.Count == 1 => "not ",
            Modifier.Below => "under ",
            Modifier.Above => "above ",
            Modifier.In => "in value set ",
            Modifier.NotIn => "not in value set ",
            Modifier.OfType => "of type ",
            Modifier.Identifier => "reference identifier ",
            _ => null,
        };
        if (lead is null)
        {
            return null;
        }

        var items = new List<string>();
        string? system = null;
        var urls = level.HasFlag(Explicit.Systems) || SystemsDiffer(criterion.Values);
        foreach (var value in criterion.Values)
        {
            var item = value switch
            {
                TextValue text => Text(text.Text, level),
                TokenValue token => Token(parameter, token, criterion.Values.Count == 1, urls, level, ref system),
                OrderedValue ordered when parameter.Type == ParameterType.Date => Date(ordered, named: true),
                OrderedValue ordered => Compared(ordered.Prefix, date: false) + ordered.Literal,
                QuantityValue quantity => Quantity(quantity, level) is { } number ? Compared(quantity.Prefix, date: false) + number : null,
                ReferenceValue reference => Reference(reference),
                UrlReferenceValue url => Address(url.Version is null ? url.Url : $"{url.Url}|{url.Version}", level),
                TypedIdentifierValue typed => TypedIdentifier(typed, level),
                _ => null,
            };
            if (item is null)
            {
                return null;
            }

            items.Add(item);
        }

        return lead + List(items, "or");
    }

    // True when codes of a system that has a name stand beside others: the name would be given to the codes after it too.
    private bool SystemsDiffer(ValueList<SearchValue> values) =>
        values.Count > 1 && values.Any(v => v is TokenValue { System.Length: > 0 } t && SystemNamed(t.System) is not null)
        && values.Any(v => v is TokenValue t && (string.IsNullOrEmpty(t.System) || t.Code is null || SystemNamed(t.System) is null));

    private string? Token(ParameterDefinition parameter, TokenValue token, bool alone, bool urls, Explicit level, ref string? system)
    {
        switch (token)
        {
            case { System: null, Code: { } code }:
                return IsTrueOrFalse(parameter) || (parameter.Codes.Contains(code, StringComparer.Ordinal) && !level.HasFlag(Explicit.Quotes)) ? code : Text(code, level);
            case { System: "", Code: { } code }:
                return alone && !urls ? $"{Text(code, level)} without a system" : IsSimple(code) ? $"|{code}" : null;
            case { System: { } url, Code: null }:
                return IsSimple(url) ? $"{url}|" : null;
            case { System: { } url, Code: { } code }:
                if (!urls && SystemNamed(url) is { } named)
                {
                    var same = system == url;
                    system = url;
                    return same ? Text(code, level) : $"{named.Name} {Text(code, level)}";
                }

                return IsSimple(url) && IsSimple(code) ? $"{url}|{code}" : null;
            default:
                return null;
        }
    }

    private string? TypedIdentifier(TypedIdentifierValue typed, Explicit level) =>
        !level.HasFlag(Explicit.Systems) && SystemNamed(typed.System) is { } named ? $"{named.Name} {Text(typed.Code, level)} {Text(typed.Value, level)}"
        : IsSimple(typed.System) && IsSimple(typed.Code) ? $"{typed.System}|{typed.Code} {Text(typed.Value, level)}"
        : null;

    private CodeSystem? SystemNamed(string url) => vocabulary.CodeSystems.All.FirstOrDefault(s => s.Url == url);

    private string? Quantity(QuantityValue quantity, Explicit level)
    {
        switch (quantity)
        {
            case { System: null, Unit: null }:
                return quantity.Number;
            case { System: null, Unit: { } unit }:
                return $"{quantity.Number} {(Vocabulary.IsUnitWord(unit) && IsSimple(unit) && !level.HasFlag(Explicit.Quotes) ? unit : Quoted(unit))}";
            case { Unit: { } unit } when !level.HasFlag(Explicit.Systems) && SystemNamed(quantity.System) is { } named:
                return $"{quantity.Number} {named.Name} {(IsSimple(unit) && !Vocabulary.IsReserved(unit) && !Vocabulary.IsClauseStart(unit) ? unit : Quoted(unit))}";
            default:
                return IsSimple(quantity.System!) && IsSimple(quantity.Unit ?? "x") ? $"{quantity.Number}|{quantity.System}|{quantity.Unit}" : null;
        }
    }

    private static string Reference(ReferenceValue reference) =>
        (reference.Type is null ? string.Empty : reference.Type + "/") + reference.Id + (reference.Version is null ? string.Empty : "/_history/" + reference.Version);

    // "after 1980", "on or after 1980-01-02", "in 1980". After the name of the parameter a whole date needs no word.
    private static string Date(OrderedValue date, bool named) =>
        date.Prefix is not null ? Compared(date.Prefix, date: true) + date.Literal
        : YearOrMonth().IsMatch(date.Literal) ? $"in {date.Literal}"
        : named ? date.Literal
        : $"on {date.Literal}";

    private static string Compared(Prefix? prefix, bool date) => prefix switch
    {
        Prefix.Ne => "not ",
        Prefix.Gt => date ? "after " : "over ",
        Prefix.Lt => date ? "before " : "under ",
        Prefix.Ge => date ? "on or after " : "at least ",
        Prefix.Le => date ? "on or before " : "at most ",
        Prefix.Sa => "starting after ",
        Prefix.Eb => "ending before ",
        Prefix.Ap => date ? "around " : "about ",
        _ => string.Empty,
    };

    // A composite as its parts on one noun: "with code X and value over 5" (R158). Several values are every combination of the
    // values of the parts.
    private Phrase? CompositeWords(IReadOnlyList<string> types, ParameterDefinition parameter, ParameterCriterion criterion, Explicit level)
    {
        if (criterion.Modifier is not null || parameter.Components.Count == 0
            || criterion.Values.Any(v => v is not CompositeValue c || c.Parts.Count != parameter.Components.Count))
        {
            return null;
        }

        var parts = parameter.Components
            .Select((c, i) => new ParameterCriterion([], c.Code, null, [.. criterion.Values.Select(v => ((CompositeValue)v).Parts[i]).Distinct()]))
            .ToList();
        if (parts.Aggregate(1L, (n, p) => n * p.Values.Count) != criterion.Values.Count)
        {
            return null;
        }

        var said = new List<string>();
        foreach (var part in parts)
        {
            if (NameAndValue(types, [part], level) is not { } words)
            {
                return null;
            }

            said.Add($"{words.Name} {words.Value}");
        }

        return new Phrase($"with {string.Join(" and ", said)}") { With = true, HasOr = criterion.Values.Count > 1 };
    }

    private static Phrase? NearWords(NearValue near) => near switch
    {
        { Distance: null, Units: null } => new Phrase($"near {near.Latitude},{near.Longitude}"),
        { Distance: { } distance, Units: { } units } => new Phrase($"within {distance} {(units == "[mi_i]" ? "miles" : units)} of {near.Latitude},{near.Longitude}"),
        _ => null,
    };

    // A value as it is, when it is plainly a value, and else in quotes.
    private string Text(string text, Explicit level) => !level.HasFlag(Explicit.Quotes) && IsPlain(text) ? text : Quoted(text);

    private static string Address(string url, Explicit level) => !level.HasFlag(Explicit.Quotes) && IsSimple(url) ? url : Quoted(url);

    private static string Quoted(string text) => $"\"{text.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

    // True for a value that no one reads as a keyword, a unit, a month, or the name of a type, a parameter or a code system.
    private bool IsPlain(string text)
    {
        if (!IsSimple(text) || text.Contains('|', StringComparison.Ordinal) || text.Contains('=', StringComparison.Ordinal)
            || Keywords.Contains(text) || Vocabulary.IsReserved(text) || Vocabulary.IsClauseStart(text) || DateWords.IsMonth(text)
            || (text.All(char.IsLetter) && Vocabulary.IsUnitWord(text)))
        {
            return false;
        }

        return !vocabulary.IsParameterCode(text)
            && !vocabulary.Resources.Match([new Token(text, 0, text.Length, false)], 0).Any()
            && !vocabulary.CodeSystems.All.Any(s => string.Equals(s.Name.Split(' ')[0], text, StringComparison.OrdinalIgnoreCase));
    }

    // True for text that stays one word with no quotes: no space, and no bracket, quote or other mark at either end.
    private static bool IsSimple(string text) => SimpleWord().IsMatch(text);

    [GeneratedRegex(@"^[\p{L}\p{N}$_](?:[\p{L}\p{N}\p{M}._/:|$#@&*%'+=~;?-]*[\p{L}\p{N}\p{M}_/%*+-])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleWord();

    [GeneratedRegex(@"^[0-9]{4}(-[0-9]{2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex YearOrMonth();
}
