using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>
/// Checks a <c>_filter</c> expression against the definitions, as the R4 <c>_filter</c> page allows: the names on the
/// path, the operator for the type of the parameter, and the form of the value. <see cref="RequestValidator"/> calls it
/// for each <see cref="FilterCriterion"/>.
/// </summary>
/// <remarks>
/// A name is known when any type where it is has it, so a chain such as <c>subject.name</c> needs one target type with
/// <c>name</c>. An operator is refused only where the page's table of types says n/a; where the table has no row for
/// the operator, or an empty or doubtful cell, the operator is accepted, because a server can know more than the page
/// says. The walk uses a stack of its own, so a long chain or deep nesting is safe.
/// </remarks>
internal static class FilterChecks
{
    // Where a name is read: the types that it can be on (empty for any type), and the filter-only parameter whose
    // children the names are, or null.
    private sealed record Place(IReadOnlyList<string> Types, FilterOnlyParameter? Parent);

    // The operators of each type with a description in the table of the _filter page, best first.
    private static readonly Dictionary<ParameterType, FilterOperator[]> Allowed = new()
    {
        [ParameterType.String] = [FilterOperator.Eq, FilterOperator.Co, FilterOperator.Sw, FilterOperator.Ew, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge, FilterOperator.Le, FilterOperator.Pr],
        [ParameterType.Number] = [FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge, FilterOperator.Le, FilterOperator.Co, FilterOperator.Pr],
        [ParameterType.Date] = [FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge, FilterOperator.Le, FilterOperator.Co, FilterOperator.Po, FilterOperator.Pr],
        [ParameterType.Token] = [FilterOperator.Eq, FilterOperator.Ne, FilterOperator.In, FilterOperator.Ss, FilterOperator.Sb, FilterOperator.Pr],
        [ParameterType.Reference] = [FilterOperator.Re, FilterOperator.Pr],
        [ParameterType.Quantity] = [FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge, FilterOperator.Le, FilterOperator.Pr],
    };

    // The operators that the table of the _filter page marks n/a for each type. The rest are accepted.
    private static readonly Dictionary<ParameterType, FilterOperator[]> NotApplicable = new()
    {
        [ParameterType.String] = [FilterOperator.Po, FilterOperator.Ss, FilterOperator.Sb, FilterOperator.In, FilterOperator.Re],
        [ParameterType.Number] = [FilterOperator.Sw, FilterOperator.Ew, FilterOperator.Po, FilterOperator.Ss, FilterOperator.Sb, FilterOperator.In, FilterOperator.Re],
        [ParameterType.Date] = [FilterOperator.Sw, FilterOperator.Ew, FilterOperator.Ss, FilterOperator.Sb, FilterOperator.In, FilterOperator.Re],
        [ParameterType.Token] = [FilterOperator.Co, FilterOperator.Sw, FilterOperator.Ew, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge, FilterOperator.Le, FilterOperator.Re],
        [ParameterType.Reference] = [FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Co, FilterOperator.Sw, FilterOperator.Ew, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge, FilterOperator.Le, FilterOperator.Po, FilterOperator.Ss, FilterOperator.Sb, FilterOperator.In],
        [ParameterType.Quantity] = [FilterOperator.Sw, FilterOperator.Ew, FilterOperator.Po, FilterOperator.Ss, FilterOperator.Sb, FilterOperator.In, FilterOperator.Re],
    };

    // The operators whose value is a number, date or quantity of the parameter's type.
    private static readonly FilterOperator[] Comparisons =
    [
        FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Co, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge,
        FilterOperator.Le, FilterOperator.Ap, FilterOperator.Sa, FilterOperator.Eb, FilterOperator.Po,
    ];

    /// <summary>The problems of a filter, in a stable order.</summary>
    /// <param name="expression">The filter.</param>
    /// <param name="scopeTypes">The known types of the search; empty for any type.</param>
    /// <param name="definitions">The definitions of the version.</param>
    public static List<NameProblem> Check(FilterExpression expression, IReadOnlyList<string> scopeTypes, FhirDefinitions definitions)
    {
        var problems = new List<NameProblem>();
        var pending = new Stack<(FilterExpression? Expression, Place Place)>();
        pending.Push((expression, new Place(scopeTypes, null)));
        while (pending.Count > 0)
        {
            var (next, place) = pending.Pop();
            switch (next)
            {
                case FilterAnd and:
                    pending.Push((and.Right, place));
                    pending.Push((and.Left, place));
                    break;
                case FilterOr or:
                    pending.Push((or.Right, place));
                    pending.Push((or.Left, place));
                    break;
                case FilterNot not:
                    pending.Push((not.Inner, place));
                    break;
                case FilterTest test:
                    CheckTest(test, place, definitions, problems, pending);
                    break;
            }
        }

        return problems;
    }

    private static void CheckTest(
        FilterTest test, Place start, FhirDefinitions definitions, List<NameProblem> problems, Stack<(FilterExpression?, Place)> pending)
    {
        if (test.Path.Count == 0)
        {
            problems.Add(Error(MessageCodes.BadFilter, "A _filter test needs a parameter name."));
            return;
        }

        if (test.Path.FirstOrDefault(s => !FilterReader.IsName(s.Code)) is { } bad)
        {
            problems.Add(Error(
                MessageCodes.BadFilter,
                $"\"{bad.Code}\" cannot be a name in _filter. A name has only letters, digits, - and _, and does not start with a digit or -."));
            return;
        }

        if (test.Path[^1].Where is not null)
        {
            problems.Add(Error(MessageCodes.BadFilter, $"In _filter, the filter in brackets after {test.Path[^1].Code} needs a chained name after it."));
            return;
        }

        var place = start;
        for (var i = 0; i < test.Path.Count; i++)
        {
            var step = test.Path[i];
            var last = i == test.Path.Count - 1;
            if (!Resolve(step, last, place, definitions, problems, out var filterOnly, out var candidates))
            {
                return;
            }

            if (filterOnly is not null)
            {
                if (step.Where is null || last)
                {
                    problems.Add(Error(
                        MessageCodes.BadFilter,
                        $"{step.Code} is a name of {filterOnly.ResourceType} that only _filter has. It needs a filter in brackets and a chained name after it, such as {step.Code}[{filterOnly.Children[0].Name} eq x].{filterOnly.Children[^1].Name}."));
                    return;
                }

                place = new Place([filterOnly.ResourceType], filterOnly);
                pending.Push((step.Where, place));
                continue;
            }

            if (last)
            {
                CheckOperatorAndValue(test, step.Code, candidates, problems);
                return;
            }

            var references = candidates.Where(c => c.Type == ParameterType.Reference).ToList();
            if (references.Count == 0)
            {
                problems.Add(Error(MessageCodes.ChainNeedsReference, $"In _filter, {step.Code} is not a reference, so it cannot be chained."));
                return;
            }

            IReadOnlyList<string> targets = references.Any(r => r.Targets.Count == 0)
                ? []
                : [.. references.SelectMany(r => r.Targets).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            place = new Place(targets, null);
            if (step.Where is not null)
            {
                pending.Push((step.Where, place));
            }
        }
    }

    // Finds what a name is. False when the test cannot be checked further: a problem was added, or the page names a
    // parameter that the version does not have.
    private static bool Resolve(
        FilterPathStep step,
        bool last,
        Place place,
        FhirDefinitions definitions,
        List<NameProblem> problems,
        out FilterOnlyParameter? filterOnly,
        out List<ParameterDefinition> candidates)
    {
        filterOnly = null;
        candidates = [];
        var code = step.Code;
        var types = place.Types;
        if (place.Parent is { } parent)
        {
            var child = parent.Children.FirstOrDefault(c => c.Name == code);
            if (child.Name is null)
            {
                problems.Add(new NameProblem(
                    Severity.Warning,
                    MessageCodes.UnknownParameter,
                    $"In _filter, {code} is not a name that can follow {parent.Name} on {parent.ResourceType}. The names are {string.Join(", ", parent.Children.Select(c => c.Name))}. The filter is passed on as it is.",
                    Suggestions.For(code, parent.Children.Select(c => c.Name))));
                return false;
            }

            // A child can be another filter-only name, as event of item is item-event. A child with the parent's own
            // name, as code of characteristic on Group, is the parameter of that name.
            code = child.Parameter;
            types = [parent.ResourceType];
            filterOnly = code == parent.Name ? null : FilterOnly(code, types);
            if (filterOnly is not null)
            {
                return true;
            }

            // The page names the parameter with the case of its element, and some of its names are not in R4.
            candidates = [.. definitions.ParametersFor(parent.ResourceType).Where(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase))];
            return candidates.Count > 0;
        }

        candidates = [.. (types.Count > 0 ? types : definitions.ResourceTypes)
            .Select(t => definitions.Find(t, code))
            .OfType<ParameterDefinition>()
            .Distinct()];

        // A name that is both a parameter and a filter-only name, such as characteristic on Group, is the parameter
        // when it has no filter and no chained name.
        if (step.Where is not null || !last || candidates.Count == 0)
        {
            filterOnly = FilterOnly(code, types);
            if (filterOnly is not null)
            {
                return true;
            }
        }

        if (candidates.Count == 0)
        {
            var problem = NameReader.UnknownCode(code, types, definitions);
            problems.Add(problem with { Text = "In _filter, " + problem.Text.Replace("The parameter is", "The filter is", StringComparison.Ordinal) });
            return false;
        }

        return true;
    }

    private static FilterOnlyParameter? FilterOnly(string name, IReadOnlyList<string> types) =>
        FilterReader.FilterOnlyParameters.FirstOrDefault(f => f.Name == name && (types.Count == 0 || types.Contains(f.ResourceType, StringComparer.Ordinal)));

    private static void CheckOperatorAndValue(FilterTest test, string code, List<ParameterDefinition> candidates, List<NameProblem> problems)
    {
        var fitting = candidates.Where(c => !NotApplicable.TryGetValue(c.Type, out var refused) || !refused.Contains(test.Operator)).ToList();
        var opName = FilterReader.OperatorName(test.Operator);
        if (fitting.Count == 0)
        {
            var type = candidates[0].Type;
            var allowed = Allowed[type].Select(FilterReader.OperatorName).ToList();
            problems.Add(Error(
                MessageCodes.BadFilterOperator,
                $"In _filter, {opName} cannot be used on {code}, which is a {TypeName(type)} parameter. The _filter page allows {string.Join(", ", allowed)} on a {TypeName(type)}.",
                [.. allowed.Take(Suggestions.Limit)]));
            return;
        }

        List<NameProblem>? first = null;
        foreach (var parameter in fitting)
        {
            var found = ValueProblems(test, parameter);
            if (found.Count == 0)
            {
                return;
            }

            first ??= found;
        }

        problems.AddRange(first!);
    }

    private static List<NameProblem> ValueProblems(FilterTest test, ParameterDefinition parameter)
    {
        var value = test.Value;
        if (test.Operator == FilterOperator.Pr)
        {
            return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)
                ? []
                : [Error(MessageCodes.BadValue, $"In _filter, pr takes true or false, not \"{value}\".")];
        }

        var comparison = Comparisons.Contains(test.Operator);
        switch (parameter.Type)
        {
            case ParameterType.Date when comparison && !ValueReader.IsDate(value):
                return [Error(MessageCodes.BadDate, $"In _filter, \"{value}\" is not a FHIR date for {parameter.Code}: use yyyy, yyyy-MM, yyyy-MM-dd or yyyy-MM-ddThh:mm[:ss], with Z or +hh:mm after a time.")];
            case ParameterType.Number when comparison && !ValueReader.IsNumber(value):
                return [Error(MessageCodes.BadNumber, $"In _filter, \"{value}\" is not a number for {parameter.Code}.")];
            case ParameterType.Quantity when comparison:
                var parts = ValueEscaping.Split(value, '|');
                if (parts.Count is not (1 or 3))
                {
                    return [Error(MessageCodes.BadValue, $"In _filter, a quantity for {parameter.Code} is number, or number|system|unit.")];
                }

                return ValueReader.IsNumber(ValueEscaping.Unescape(parts[0]))
                    ? []
                    : [Error(MessageCodes.BadNumber, $"In _filter, \"{ValueEscaping.Unescape(parts[0])}\" is not a number for {parameter.Code}.")];
            case ParameterType.Token when test.Operator is FilterOperator.Eq or FilterOperator.Ne or FilterOperator.Ss or FilterOperator.Sb:
                var token = ValueEscaping.Split(value, '|');
                if (token.Count > 2)
                {
                    return [Error(MessageCodes.BadValue, "In _filter, a token has at most two parts: system|code. Write \\| for a | in a value.")];
                }

                // Values are never case sensitive, so a code matches in any case.
                var codeText = ValueEscaping.Unescape(token[^1]);
                if (parameter.Codes.Count > 0 && codeText.Length > 0 && !parameter.Codes.Contains(codeText, StringComparer.OrdinalIgnoreCase))
                {
                    return [Error(
                        MessageCodes.UnknownCode,
                        $"In _filter, \"{codeText}\" is not a code of {parameter.Code}. The codes are {string.Join(", ", parameter.Codes)}.",
                        Suggestions.For(codeText, parameter.Codes))];
                }

                return [];
            default:
                return [];
        }
    }

    private static string TypeName(ParameterType type) => type switch
    {
        ParameterType.String => "string",
        ParameterType.Number => "number",
        ParameterType.Date => "date",
        ParameterType.Token => "token",
        ParameterType.Reference => "reference",
        ParameterType.Quantity => "quantity",
        _ => type.ToString(),
    };

    private static NameProblem Error(string code, string text, IReadOnlyList<string>? suggestions = null) =>
        new(Severity.Error, code, text, suggestions ?? []);
}
