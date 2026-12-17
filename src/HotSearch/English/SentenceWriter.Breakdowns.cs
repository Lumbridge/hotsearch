using HotSearch.Definitions;

namespace HotSearch.English;

// Breakdowns (R233, R234), in the forms that the parser reads. The measures come before the subject: "how many patients"
// or "smallest and largest value in mg/dL of observations". The groups come after the conditions: "by gender and year of
// birth". "top 10" follows them.
internal sealed partial class SentenceWriter
{
    // The words before the subject that say the measures, with the options that they give with the subject alone. Null when
    // English cannot say them. A measure other than a count is read back with the subject alone. When its nicest words do
    // not give it, a unit in quotes and the parameter's code are tried.
    private (string Words, ResultOptions Options)? Lead(SearchRequest request, Breakdown breakdown, string subject)
    {
        if (breakdown.Groups.Count == 0 && breakdown.Top is not null)
        {
            return null;
        }

        if (breakdown.Measures is [{ Kind: MeasureKind.Count, Code: null, UnitSystem: null, Unit: null }])
        {
            return breakdown.Groups.Count == 0 ? null : ("how many ", new ResultOptions { Summary = "count" });
        }

        if (breakdown.Measures is not [{ Code: { } code } first, ..] || breakdown.Measures.Any(m => m with { Kind = first.Kind } != first))
        {
            return null;
        }

        var kinds = breakdown.Measures.Select(m => m.Kind).ToList();
        var words = kinds switch
        {
            [MeasureKind.Average] => "average",
            [MeasureKind.Smallest] => "smallest",
            [MeasureKind.Largest] => "largest",
            [MeasureKind.Smallest, MeasureKind.Largest] => "smallest and largest",
            _ => null,
        };
        if (words is null)
        {
            return null;
        }

        var options = new ResultOptions { Breakdown = breakdown with { Groups = [], Top = null } };
        var alone = request with { Criteria = [], Includes = [], Options = options };
        var types = Types(request.Scope);
        var tried = new List<string>();
        foreach (var level in (Explicit[])[Explicit.None, Explicit.Quotes, Explicit.Codes, Explicit.Codes | Explicit.Quotes])
        {
            if (UnitWords(first, level) is not { } unit)
            {
                return null;
            }

            var lead = $"{words} {MeasuredName(types, code, level)}{unit} of ";
            if (!tried.Contains(lead))
            {
                tried.Add(lead);
                if (Same(lead + subject, alone))
                {
                    return (lead, options);
                }
            }
        }

        return null;
    }

    // "value" for value-quantity and "component value" for component-value-quantity, as the parser reads them in a
    // measure. Else the parameter's name.
    private string MeasuredName(IReadOnlyList<string> types, string code, Explicit level)
    {
        if (level.HasFlag(Explicit.Codes))
        {
            return code;
        }

        var group = ParameterNames.ValueGroups.FirstOrDefault(g => code == $"{g}-quantity");
        return group is not null && !types.Any(t => _definitions.Find(t, group) is not null) ? group.Replace('-', ' ') : Name(code);
    }

    // " in UCUM mm[Hg]", " in mg": the unit that the measure keeps, as a quantity value says it. Empty when it keeps every
    // unit. Null when English cannot say it.
    private string? UnitWords(Measure measure, Explicit level)
    {
        if (measure.Unit is not { } unit)
        {
            return measure.UnitSystem is null ? string.Empty : null;
        }

        var plain = !level.HasFlag(Explicit.Quotes) && IsSimple(unit);
        if (measure.UnitSystem is not { } url)
        {
            return $" in {(plain && Vocabulary.IsUnitWord(unit) ? unit : Quoted(unit))}";
        }

        return SystemNamed(url) is { } system
            ? $" in {system.Name} {(plain && !Vocabulary.IsReserved(unit) && !Vocabulary.IsClauseStart(unit) ? unit : Quoted(unit))}"
            : null;
    }

    // The groups and the number of them to keep, after the conditions.
    private Part BreakdownPart(SearchRequest request, Breakdown breakdown) => new(
        PartKind.Breakdown,
        r => r with { Options = r.Options with { Summary = null, Breakdown = breakdown } },
        level => GroupWords(Types(request.Scope), breakdown, level.HasFlag(Explicit.Codes)) is { } words ? new Phrase(words) : null,
        () => []);

    // "by gender and year of birth, top 10". Null when a group has no words.
    private string? GroupWords(IReadOnlyList<string> types, Breakdown breakdown, bool codes)
    {
        var said = new List<string>();
        foreach (var group in breakdown.Groups)
        {
            if (GroupWords(types, group, codes) is not { } words)
            {
                return null;
            }

            said.Add(words);
        }

        var top = breakdown.Top is { } count ? $", top {Number(count)}" : string.Empty;
        return $"by {string.Join(" and ", said)}{top}";
    }

    // A part of the type's only default date is the part alone: "month" (R80). Another date is named after "of", with
    // birthdate as "birth". A system is named before the parameter: "SNOMED code".
    private string? GroupWords(IReadOnlyList<string> types, Grouping group, bool codes)
    {
        var name = codes ? group.Code : group.Code == "_lastUpdated" ? "last updated" : Name(group.Code);
        if (group.Part is { } part)
        {
            var word = part switch { DatePart.Year => "year", DatePart.Month => "month", _ => "day" };
            return group.System is not null ? null
                : !codes && types is [var type] && DefaultDate.For(_definitions, type) is [var only] && only.Code == group.Code ? word
                : !codes && group.Code == "birthdate" ? $"{word} of birth"
                : $"{word} of {name}";
        }

        if (group.System is not { } url)
        {
            return name;
        }

        return SystemNamed(url) is { } system ? $"{system.Name} {name}" : null;
    }
}
