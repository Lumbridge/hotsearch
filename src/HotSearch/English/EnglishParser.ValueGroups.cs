using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// "value", which stands for value-quantity, value-date, value-concept or value-string, chosen by the shape of the value.
internal sealed partial class EnglishParser
{
    // The pseudo parameters for "value", with the value parameters that each stands for.
    private readonly Dictionary<ParameterDefinition, IReadOnlyList<ParameterDefinition>> _valueGroups = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Types, string Code), ParameterDefinition?> _valueGroupsByName = [];

    /// <summary>
    /// The pseudo parameter that <c>value</c>, <c>component value</c> or <c>combo value</c> names on the draft's types,
    /// or null when the code is not one of them or the types have none of its parameters.
    /// </summary>
    private ParameterDefinition? ValueGroup(Draft draft, string code)
    {
        if (!ParameterNames.ValueGroups.Contains(code) || draft.Types.Count == 0)
        {
            return null;
        }

        var key = (string.Join(',', draft.Types), code);
        if (!_valueGroupsByName.TryGetValue(key, out var group))
        {
            var members = ParameterNames.ValueSuffixes
                .Select(s => FindParameter(draft, $"{code}-{s}"))
                .OfType<ParameterDefinition>()
                .ToList();
            group = members.Count == 0
                ? null
                : new ParameterDefinition(draft.Types[0], code, ParameterType.Special, "The value parameters.", null, false, false, [], [], [], []);
            if (group is not null)
            {
                _valueGroups[group] = members;
            }

            _valueGroupsByName[key] = group;
        }

        return group;
    }

    // "value": the value parameter that the shape of the value gives. A number, with or without a unit, is the
    // quantity; another date form is the date; a code system or a | is the concept; quotes or letters are the string;
    // a word with letters and digits can be the string or the code.
    /// <param name="draft">The draft.</param>
    /// <param name="members">The value parameters of the group.</param>
    /// <param name="position">The position of the value.</param>
    /// <param name="quiet">True for a repeat with no name, where "in" or "on" with no date can start another clause.</param>
    private List<ValueParse> ValueGroupValues(Draft draft, IReadOnlyList<ParameterDefinition> members, int position, bool quiet = false)
    {
        var group = members[0].Code[..members[0].Code.LastIndexOf('-')];
        ParameterDefinition? Member(string suffix) => members.FirstOrDefault(m => m.Code == $"{group}-{suffix}");
        var (quantity, date, concept, text) = (Member("quantity"), Member("date"), Member("concept"), Member("string"));
        var results = new List<ValueParse>();

        void Read(ParameterDefinition? member, string kind, Func<ParameterDefinition, List<ValueParse>> read)
        {
            if (member is null)
            {
                Fail(position, Specific, Error(MessageCodes.BadValue, $"There is no {group} parameter for a {kind}.", position, position + 1));
                return;
            }

            results.AddRange(read(member).Select(v => v with { Code = member.Code }));
        }

        var words = PhraseMatches(position);
        if (words.Count > 0)
        {
            var shapes = words.Select(w => (w.Word, Shape: w.Next == _tokens.Count ? ValueShape.Other : Shape(w.Next, w.Joined))).ToList();
            var numbers = shapes.Any(s => s.Shape == ValueShape.Number && s.Word.Kind != CompareKind.OnDate);
            var dates = shapes.Any(s => s.Shape == ValueShape.Date || s.Word.Kind == CompareKind.OnDate);
            if (numbers)
            {
                Read(quantity, "quantity", m => ComparisonValues(draft, m, position, new ReadMode(NeedPhrase: true, Quiet: quiet)));
            }

            if (dates)
            {
                Read(date, "date", m => ComparisonValues(draft, m, position, new ReadMode(NeedPhrase: true, NotBareNumber: true, Quiet: quiet)));
            }

            if (!numbers && !dates)
            {
                var at = words.Max(w => w.Joined is null ? w.Next : w.Next + 1);
                Fail(at, Specific, at == _tokens.Count
                    ? Error(MessageCodes.MissingValue, $"Give a number or a date to compare {group} with.", at - 1, at)
                    : Error(MessageCodes.BadValue, $"Compare {group} with a number or a date, such as \"{group} over 5.4 mg\".", at, at + 1));
            }

            return results;
        }

        var token = _tokens[position];
        if (token.Quoted)
        {
            Read(text, "string", _ => TextValues(position));
            return results;
        }

        if (token.Text.Contains('|', StringComparison.Ordinal))
        {
            var parts = token.Text.Split('|');
            if (parts.Length == 3 && ValueReader.IsNumber(parts[0]))
            {
                Read(quantity, "quantity", m => ComparisonValues(draft, m, position, new ReadMode()));
            }
            else
            {
                Read(concept, "code", m => TokenValues(m, position, null));
            }

            return results;
        }

        if (_vocabulary.CodeSystems.Match(_tokens, position).Any())
        {
            Read(concept, "code", m => TokenValues(m, position, null));
            return results;
        }

        if (IsQueryForm(quantity ?? members[0], position, token.Text))
        {
            return results;
        }

        switch (Shape(position, null))
        {
            case ValueShape.Date:
                Read(date, "date", m => ComparisonValues(draft, m, position, new ReadMode(NotBareNumber: true)));
                break;
            case ValueShape.Number:
                Read(quantity, "quantity", m => ComparisonValues(draft, m, position, new ReadMode()));
                break;
            default:
                Read(text, "string", _ => TextValues(position));
                if (token.Text.Any(char.IsAsciiDigit))
                {
                    Read(concept, "code", m => TokenValues(m, position, null));
                }

                break;
        }

        return results;
    }

    private enum ValueShape
    {
        Other,
        Number,
        Date,
    }

    // The shape of an unquoted value: a number (also 1980, 5.4mg and 1,000), a date (also one with a problem, such as
    // 2 Jan with no year), or other.
    private ValueShape Shape(int position, string? rest)
    {
        var token = _tokens[position];
        if (rest is null && (token.Quoted || token.IsPunctuation))
        {
            return ValueShape.Other;
        }

        var text = rest ?? token.Text;
        if (DateWords.UnclearPeriod(_tokens, position) is not null)
        {
            return ValueShape.Date;
        }

        if (text.Split('|') is [var first, _, _] && ValueReader.IsNumber(first))
        {
            return ValueShape.Number;
        }

        var (readings, problem) = DateWords.Read(_tokens, position, text, _today);
        var number = ValueReader.IsNumber(text) || JoinedUnit().IsMatch(text) || Thousands().IsMatch(text);
        if (readings.Count > 0)
        {
            return readings.All(r => r.Next == position + 1) && number ? ValueShape.Number : ValueShape.Date;
        }

        // "2 Jan" with no year is a date with a problem, not 2 Jan as a quantity.
        if (number && (problem is null || problem.To == position + 1))
        {
            return ValueShape.Number;
        }

        return problem is not null && !text.All(char.IsLetter) ? ValueShape.Date : ValueShape.Other;
    }
}
