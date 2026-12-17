using HotSearch.Definitions;

namespace HotSearch.English;

// Breakdowns (R233): "how many patients by gender and address city". The groups after "by" are parameters of the
// subject, named as a filter names them. Groups need a measure, such as the count of "how many". A breakdown is about
// one resource type. It has no sort, page size, include or other result option. "by" straight after "sorted" or
// "ordered" is a sort. "by month" groups a date by a part of it: the date that "newest first" uses or the date named
// after "of". "by SNOMED code" groups only the codes of that system. "top 10" after the groups keeps the largest.
internal sealed partial class EnglishParser
{
    // Between groups.
    private static readonly PhraseTable<string> GroupJoiners = new([("and", "and"), (",", ","), (", and", ", and")]);

    // The parts of a date that a group can be.
    private static readonly PhraseTable<DatePart> DateParts = new([("year", DatePart.Year), ("month", DatePart.Month), ("day", DatePart.Day)]);

    // "by gender and address city": the groups, for each number of them.
    private List<(Draft Draft, int Next)> BreakdownClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (!IsWord(position, "by") || IsSortBy(position)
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
        var pending = new List<(List<Grouping> Groups, List<Message> Notes, int At, int Separator, int Before)> { ([], [], clauseStart + 1, -1, -1) };
        while (pending.Count > 0)
        {
            var next = new List<(List<Grouping> Groups, List<Message> Notes, int At, int Separator, int Before)>();
            foreach (var (groups, notes, at, separator, before) in pending)
            {
                Step();
                foreach (var (group, note, end, date) in GroupReadings(draft, clauseStart, at))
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
                    List<Message> moreNotes = note is null ? notes : [.. notes, note];
                    var grouped = moreNotes.Aggregate(Grouped(draft, more, date, end), (d, m) => d.Add(m));
                    readings.Add(EndsBeforeOr((grouped, end), clauseStart, item => GroupReadings(draft, clauseStart, item).Select(g => g.Next)));
                    foreach (var (_, after) in GroupJoiners.Match(_tokens, end))
                    {
                        if (after < _tokens.Count)
                        {
                            next.Add((more, moreNotes, after, end, readings.Count - 1));
                        }
                    }
                }
            }

            pending = next;
        }

        results.AddRange(readings.OfType<(Draft Draft, int Next)>());
    }

    // The draft with the groups. A measure that words before the subject gave becomes the breakdown's. Its summary,
    // the count of "how many", is then not a result option. A date with no name straight after a date group can be about
    // that date, as after a date sort key (R169).
    private static Draft Grouped(Draft draft, List<Grouping> groups, ParameterDefinition? date, int end) =>
        draft with
        {
            Options = draft.Options with { Summary = null, Breakdown = new Breakdown(new ValueList<Grouping>(groups), draft.Measures, null) },
            OpenValue = -1,
            NamedDates = date is null ? null : ([date], end, -1, null),
        };

    // One group at the position: a parameter of the subject by its name, as a filter names it; a part of a date, as in
    // "month" or "year of birth"; or a token parameter after the name of a code system, as in "SNOMED code". Each has the
    // position after it. A part of a date that the text does not name has a note that names it. A date group has its
    // date parameter.
    private List<(Grouping Group, Message? Note, int Next, ParameterDefinition? Date)> GroupReadings(Draft draft, int clauseStart, int position)
    {
        var readings = new List<(Grouping Group, Message? Note, int Next, ParameterDefinition? Date)>();
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.Incomplete, "Name what to group by, such as \"by gender\".", position - 1, position));
            return readings;
        }

        // "by the gender".
        if (IsWord(position, "the") && position + 1 < _tokens.Count)
        {
            position++;
        }

        var parts = DateParts.Match(_tokens, position).ToList();
        foreach (var (part, next) in parts)
        {
            DatePartReadings(draft, clauseStart, position, part, next, readings);
        }

        if (parts.Count > 0)
        {
            return readings;
        }

        // "SNOMED code": only the codes of that system.
        var systems = false;
        foreach (var (system, next) in _vocabulary.CodeSystems.Match(_tokens, position))
        {
            foreach (var (parameter, end) in GroupNames(draft, next))
            {
                systems = true;
                if (Ungroupable(parameter, ParameterType.Token) is { } reason)
                {
                    Fail(end, Decisive, Error(MessageCodes.CannotGroup, $"Records cannot be grouped by {Original(position, end)}. {reason}", position, end));
                    continue;
                }

                readings.Add((new Grouping(parameter.Code, null, system.Url), null, end, null));
            }
        }

        var names = GroupNames(draft, position);
        foreach (var (parameter, end) in names)
        {
            if (Ungroupable(parameter) is { } reason)
            {
                Fail(end, Decisive, Error(MessageCodes.CannotGroup, $"Records cannot be grouped by {Original(position, end)}. {reason}", position, end));
                continue;
            }

            readings.Add((new Grouping(parameter.Code, null, null), null, end, parameter.Type == ParameterType.Date ? parameter : null));
        }

        if (names.Count > 0 || systems)
        {
            return readings;
        }

        var all = Names(draft, position);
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

    // "month", "year of birth", "day of onset date": a part of a date. With no date named, the date is the one that "newest
    // first" uses (R80). Several give a reading each. A note names the date where "newest first" has one.
    private void DatePartReadings(
        Draft draft, int clauseStart, int position, DatePart part, int next, List<(Grouping Group, Message? Note, int Next, ParameterDefinition? Date)> readings)
    {
        if (!IsWord(next, "of"))
        {
            var dates = DefaultDates(draft);
            if (dates.Count == 0)
            {
                // Several types have no date in common. They cannot have a breakdown anyway.
                var words = $"{Original(position, next)} of last updated";
                Fail(next, Decisive, NotWithBreakdown(draft) is { } reason
                    ? Error(MessageCodes.NotWithBreakdown, reason, clauseStart, next)
                    : Error(
                        MessageCodes.CannotGroup,
                        $"{Subject(draft)} has no date to group by. To group by the time each was last changed, write \"{words}\".",
                        clauseStart,
                        next,
                        [$"{Original(clauseStart, position)} {words}"]));
            }

            foreach (var date in dates)
            {
                readings.Add((new Grouping(date.Code, part, null), GroupDateNote(draft, date, part, position, next), next, date));
            }

            return;
        }

        var at = next + 1;
        if (at == _tokens.Count)
        {
            Fail(at, Specific, Error(MessageCodes.Incomplete, "Name the date after \"of\", such as \"by month of last updated\".", next, at));
            return;
        }

        // "year of birth".
        var birth = IsWord(at, "birth") && FindParameter(draft, "birthdate") is { Type: ParameterType.Date } birthdate ? birthdate : null;
        if (birth is not null)
        {
            readings.Add((new Grouping(birth.Code, part, null), null, at + 1, birth));
        }

        var names = GroupNames(draft, at);
        foreach (var (parameter, end) in names)
        {
            if (Ungroupable(parameter, ParameterType.Date) is { } reason)
            {
                Fail(end, Decisive, Error(MessageCodes.CannotGroup, $"Records cannot be grouped by {Original(position, end)}. {reason}", position, end));
                continue;
            }

            readings.Add((new Grouping(parameter.Code, part, null), null, end, parameter));
        }

        if (names.Count == 0 && birth is null)
        {
            UnknownName(draft, clauseStart, at);
        }
    }

    // The note that names the date of a part with no date named, where the type has other dates. It is given where "newest
    // first" gives its note (R80).
    private Message? GroupDateNote(Draft draft, ParameterDefinition date, DatePart part, int from, int to)
    {
        var others = OtherDates(draft, date);
        var word = part switch { DatePart.Year => "year", DatePart.Month => "month", _ => "day" };
        return others.Count == 0 ? null : Message(
            Severity.Note,
            MessageCodes.GroupDate,
            $"Grouped by {word} of {date.Code}. {draft.Types[0]} also has {string.Join(", ", others)}. To group by one of them, write \"by {word} of\" and its name.",
            from,
            to);
    }

    // The parameters of the subject that the words at the position name, as a filter names them, with the position after
    // them: the longest names. "last updated" names _lastUpdated, as in a sort. The name of a system of identifiers, such
    // as "NHS number", names none.
    private List<(ParameterDefinition Parameter, int Next)> GroupNames(Draft draft, int position)
    {
        var names = Names(draft, position).Where(n => n.System is null).Select(n => (n.Parameter, n.Next)).ToList();
        foreach (var (code, next) in SortKeyWords.Match(_tokens, position))
        {
            if (FindParameter(draft, code) is { Type: ParameterType.Date } date)
            {
                names.Add((date, next));
            }
        }

        var longest = names.Count == 0 ? 0 : names.Max(n => n.Next);
        return [.. names.Where(n => n.Next == longest)];
    }

    // Why records cannot be grouped by the parameter. Null when they can. Groups are token, string, date, reference and
    // uri parameters. A number or quantity is measured. With a type, the parameter must be of that type: a year, month or
    // day is a part of a date. A code system names the codes of a token parameter.
    private string? Ungroupable(ParameterDefinition parameter, ParameterType? type = null)
    {
        if (_valueGroups.TryGetValue(parameter, out var members))
        {
            var one = members.FirstOrDefault(m => Ungroupable(m, type) is null) ?? members[0];
            return $"It stands for several parameters. Name one, such as {one.Code}.";
        }

        if (parameter.Code is "_text" or "_content")
        {
            return "It searches the text of each record. It has no values to group by.";
        }

        if (parameter.Code == "_query")
        {
            return "It names a query of the server. It has no values to group by.";
        }

        if (type is { } only && parameter.Type != only)
        {
            return only == ParameterType.Date
                ? "A year, month or day is a part of a date. Name a date after \"of\"."
                : "A code system is named only before a parameter with codes.";
        }

        return parameter.Type switch
        {
            ParameterType.Token or ParameterType.String or ParameterType.Date or ParameterType.Reference or ParameterType.Uri => null,
            ParameterType.Number or ParameterType.Quantity => "A number or quantity is measured with average, smallest or largest. It is not a group.",
            ParameterType.Composite => "It is a composite of several values.",
            _ => "It has no values of its own to group by.",
        };
    }

    // "top 10" after the groups: only the groups with the largest measure. With no groups before it, it is an error.
    private List<(Draft Draft, int Next)> TopClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (!IsWord(position, "top") || !IsNumberWord(position + 1) || WholeNumber(position + 1, "number of groups") is not { } top)
        {
            return results;
        }

        var next = position + 2;
        if (draft.Options.Breakdown is not { } breakdown)
        {
            TopWithNoGroups(top, position, next, draft.SubjectFrom, draft.Measures.Count > 0);
        }
        else if (!Repeated(breakdown.Top is not null, "The number of groups", position, next))
        {
            results.Add((draft with { Options = draft.Options with { Breakdown = breakdown with { Top = top } }, OpenValue = -1 }, next));
        }

        return results;
    }

    // "top 10 patients": before the subject, there are no groups yet.
    private void TopBeforeSubject(int start)
    {
        if (IsWord(start, "top") && IsNumberWord(start + 1) && WholeNumber(start + 1, "number of groups") is { } top)
        {
            TopWithNoGroups(top, start, start + 2, start + 2, false);
        }
    }

    // "top 10" with no groups before it. With no "by" after it either, "first 10" is a page size. Where "by" follows, the
    // suggestion moves "top 10" after the groups. It puts "how many" before the subject when nothing is measured yet. It
    // is given only when that text reads.
    private void TopWithNoGroups(int top, int from, int to, int subjectFrom, bool measured)
    {
        if (!Keeps(to, Decisive))
        {
            return;
        }

        const string Largest = "\"top\" with a number keeps the largest groups of a breakdown. It comes after \"by\" and the groups.";
        if (!GroupsFollow(to))
        {
            Fail(to, Decisive, Error(
                MessageCodes.BadOptionValue, $"{Largest} For a page size, write \"first\" and the number.", from, to, [$"first {top}"]));
            return;
        }

        var moved = $"{Original(IsWord(to, ",") ? to + 1 : to, _tokens.Count)}, top {top}";
        var (start, suggestion) = measured ? (from, moved)
            : (0, subjectFrom < from ? $"how many {Original(subjectFrom, from)} {moved}" : $"how many {moved}");
        var text = measured ? Largest : $"{Largest} Groups need something to compute for each one, such as \"how many\" before the subject.";
        Fail(to, Decisive, Reads(_text[.._tokens[start].Start] + suggestion)
            ? Error(MessageCodes.BadOptionValue, text, start, _tokens.Count, [suggestion])
            : Error(MessageCodes.BadOptionValue, text, from, to));
    }

    // True when "by" after the position starts groups: it is not in "sorted by" or "by relevance", which sort.
    private bool GroupsFollow(int position)
    {
        for (var at = position; at < _tokens.Count; at++)
        {
            if (IsWord(at, "by") && !IsSortBy(at) && !IsWord(at + 1, "relevance"))
            {
                return true;
            }
        }

        return false;
    }

    // True when the "by" at the position ends a sort phrase, such as "sorted by".
    private bool IsSortBy(int position) => position > 0 && SortWords.Match(_tokens, position - 1).Any(s => s.Next == position + 1);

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

    // "patients by gender": groups with no measure. The error suggests "how many" before the subject (R233). It replaces
    // the words before the subject too, such as a leading verb.
    private void NeedsMeasure(Draft draft) =>
        Fail(_tokens.Count, Decisive, Error(
            MessageCodes.BreakdownNeedsMeasure,
            "Groups need something to compute for each one. To count the records in each group, start with \"how many\".",
            0,
            _tokens.Count,
            [$"how many {Original(draft.SubjectFrom, _tokens.Count)}"]));
}
