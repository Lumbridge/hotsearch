using HotSearch.Definitions;

namespace HotSearch.English;

// Breakdowns (R233): "how many patients by gender and address city". The groups after "by" are parameters of the
// subject, named as a filter names them. Groups need a measure, such as the count of "how many". A breakdown is about
// one resource type. It has no sort, page size, include or other result option. "by" straight after "sorted" or
// "ordered" is a sort.
internal sealed partial class EnglishParser
{
    // Between groups.
    private static readonly PhraseTable<string> GroupJoiners = new([("and", "and"), (",", ","), (", and", ", and")]);

    // The words before "by" in a sort.
    private static readonly string[] SortVerbs = ["sorted", "sort", "ordered", "order"];

    // "by gender and address city": the groups, for each number of them.
    private List<(Draft Draft, int Next)> BreakdownClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (!IsWord(position, "by") || (position > 0 && SortVerbs.Any(v => IsWord(position - 1, v)))
            || Repeated(draft.Options.Breakdown is not null, "What to group by", position, position + 1))
        {
            return results;
        }

        Groups(draft, position, results);
        if (results.Count > 0 && NotWithBreakdown(draft) is { } reason)
        {
            var end = results.Max(r => r.Next);
            Fail(end, Decisive, Error(MessageCodes.NotWithBreakdown, reason, position, end));
            results.Clear();
        }

        return results;
    }

    // The groups after "by", joined by "and" or a comma. Every number of groups is a reading. A clause can then follow. As
    // in a list of sort keys, a group after "and" or a comma goes on with the list (R115, R127).
    private void Groups(Draft draft, int clauseStart, List<(Draft Draft, int Next)> results)
    {
        var readings = new List<(Draft Draft, int Next)?>();
        var pending = new List<(List<Grouping> Groups, int At, int Separator, int Before)> { ([], clauseStart + 1, -1, -1) };
        while (pending.Count > 0)
        {
            var next = new List<(List<Grouping> Groups, int At, int Separator, int Before)>();
            foreach (var (groups, at, separator, before) in pending)
            {
                Step();
                foreach (var (group, end) in GroupReadings(draft, clauseStart, at))
                {
                    if (separator >= 0)
                    {
                        // R127: the reading that ends before "and" would start a condition with this group.
                        readings[before] = EndsBeforeItem(readings[before], ConditionInListError(draft, clauseStart, separator, at, end).Error);
                        if (ValueAfterListItem(end))
                        {
                            ConditionInList(draft, clauseStart, separator, at, end);
                            continue;
                        }
                    }

                    if (groups.Exists(g => g.Code == group.Code))
                    {
                        Fail(end, Decisive, Error(MessageCodes.CannotGroup, $"{group.Code} is a group twice. Name each group once.", at, end));
                        continue;
                    }

                    List<Grouping> more = [.. groups, group];
                    readings.Add(EndsBeforeOr((Grouped(draft, more), end), clauseStart, item => GroupReadings(draft, clauseStart, item).Select(g => g.Next)));
                    foreach (var (_, after) in GroupJoiners.Match(_tokens, end))
                    {
                        if (after < _tokens.Count)
                        {
                            next.Add((more, after, end, readings.Count - 1));
                        }
                    }
                }
            }

            pending = next;
        }

        results.AddRange(readings.OfType<(Draft Draft, int Next)>());
    }

    // The draft with the groups. A measure that words before the subject gave becomes the breakdown's. Its summary,
    // the count of "how many", is then not a result option.
    private static Draft Grouped(Draft draft, List<Grouping> groups) =>
        draft with
        {
            Options = draft.Options with { Summary = null, Breakdown = new Breakdown(new ValueList<Grouping>(groups), draft.Measures, null) },
            OpenValue = -1,
        };

    // One group at the position: a parameter of the subject by its name, as a filter names it.
    private List<(Grouping Group, int Next)> GroupReadings(Draft draft, int clauseStart, int position)
    {
        var readings = new List<(Grouping Group, int Next)>();
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.Incomplete, "Name what to group by, such as \"by gender\".", position - 1, position));
            return readings;
        }

        var all = Names(draft, position);
        var names = all.Where(n => n.System is null).ToList();
        if (names.Count == 0)
        {
            if (all.Count == 0)
            {
                UnknownName(draft, clauseStart, position);
                return readings;
            }

            // "by NHS number" names identifier with a system.
            var to = all.Max(n => n.Next);
            Fail(to, Decisive, Error(
                MessageCodes.CannotGroup, $"Records cannot be grouped by {Original(position, to)}. It is a system of identifiers, not a parameter.", position, to));
            return readings;
        }

        var longest = names.Max(n => n.Next);
        foreach (var (parameter, _, end) in names.Where(n => n.Next == longest))
        {
            if (Ungroupable(parameter) is { } reason)
            {
                Fail(end, Decisive, Error(MessageCodes.CannotGroup, $"Records cannot be grouped by {Original(position, end)}. {reason}", position, end));
                continue;
            }

            readings.Add((new Grouping(parameter.Code, null, null), end));
        }

        return readings;
    }

    // Why records cannot be grouped by the parameter. Null when they can. Groups are token, string, date, reference and
    // uri parameters. A number or quantity is measured.
    private string? Ungroupable(ParameterDefinition parameter)
    {
        if (_valueGroups.TryGetValue(parameter, out var members))
        {
            var one = members.FirstOrDefault(m => Ungroupable(m) is null) ?? members[0];
            return $"It stands for several parameters. Name one, such as {one.Code}.";
        }

        return parameter.Type switch
        {
            ParameterType.Token or ParameterType.String or ParameterType.Date or ParameterType.Reference or ParameterType.Uri => null,
            ParameterType.Number or ParameterType.Quantity => "A number or quantity is measured with average, smallest or largest. It is not a group.",
            ParameterType.Composite => "It is a composite of several values.",
            _ => "It has no values of its own to group by.",
        };
    }

    // Why the draft cannot have a breakdown: it has several types, an include or another result option. Null when it can.
    // The count of "how many" before the subject is the breakdown's measure.
    private static string? NotWithBreakdown(Draft draft)
    {
        if (draft.AllTypes || draft.Types.Count != 1)
        {
            return "A breakdown is about one resource type. Count each type on its own.";
        }

        if (draft.Includes is not null)
        {
            return CannotHave("an include");
        }

        var options = draft.Options with { Summary = draft.Measures.Count > 0 ? null : draft.Options.Summary };
        return OptionIn(options) is { } option ? CannotHave(option) : null;
    }

    // An include or a result option after a breakdown is an error that names it (R233). It is read without the breakdown
    // to find what it is. A clause that adds neither, such as "only active" read as a condition, stays.
    private IEnumerable<(Draft Draft, int Next)> NotAfterBreakdown(ClauseParser parser, Draft draft, int position, bool afterConnector)
    {
        if (draft.Options.Breakdown is not { } breakdown)
        {
            return parser(draft, position, afterConnector);
        }

        var plain = draft with { Options = draft.Options with { Breakdown = null } };
        var results = new List<(Draft Draft, int Next)>();
        foreach (var (read, next) in parser(plain, position, afterConnector))
        {
            if (read.Options == plain.Options && ReferenceEquals(read.Includes, plain.Includes))
            {
                results.Add((read with { Options = read.Options with { Breakdown = breakdown } }, next));
                continue;
            }

            // "first 10" is a page size. "top 10" keeps the largest groups.
            var top = read.Options.Count is { } count && plain.Options.Count is null ? $"top {count}" : null;
            var reason = !ReferenceEquals(read.Includes, plain.Includes) ? CannotHave("an include")
                : CannotHave(OptionIn(read.Options with { Breakdown = null }) ?? "another result option");
            Fail(next, Decisive, Error(MessageCodes.NotWithBreakdown, reason, position, next, top is null ? null : [top]));
        }

        return results;
    }

    private static string CannotHave(string what) =>
        what == "a page size"
            ? "A breakdown cannot have a page size. To keep only the largest groups, write \"top\" and a number."
            : $"A breakdown cannot have {what}.";

    // The first result option that is set, in words. Null when none is.
    private static string? OptionIn(ResultOptions options) =>
        options.Sort.Count > 0 ? "a sort order"
        : options.Count is not null ? "a page size"
        : options.MaxResults is not null ? "a limit on the number of results"
        : options.Summary is not null ? "a summary"
        : options.Elements.Count > 0 ? "a list of elements to return"
        : options.Total is not null ? "a total"
        : options.Contained is not null || options.ContainedType is not null ? "contained resources"
        : options.Format is not null ? "a format"
        : options.Pretty is not null ? "indenting"
        : options.Graph is not null ? "a graph"
        : options.Score is not null ? "a score"
        : null;

    // "patients by gender": groups with no measure. The error suggests "how many" before the subject (R233).
    private void NeedsMeasure()
    {
        // The subject starts after a leading verb such as "find". It also starts after "only".
        var from = 0;
        foreach (var (_, afterVerb) in Vocabulary.Verbs.Match(_tokens, 0))
        {
            from = Math.Max(from, afterVerb);
        }

        while (from > 0 && from < _tokens.Count && Vocabulary.VerbFillers.Match(_tokens, from).Any())
        {
            from++;
        }

        var subject = IsWord(from, "only") && from + 1 < _tokens.Count ? from + 1 : from;
        Fail(_tokens.Count, Decisive, Error(
            MessageCodes.BreakdownNeedsMeasure,
            "Groups need something to compute for each one. To count the records in each group, start with \"how many\".",
            from,
            _tokens.Count,
            [$"how many {Original(subject, _tokens.Count)}"]));
    }
}
