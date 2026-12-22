using System.Globalization;
using System.Text.RegularExpressions;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Result options (R75 to R83): sorting ("newest first", "sorted by status then date descending", "by relevance"), page
// size ("10 per page", "first 10"), "how many", summary ("summary only", "narrative only", "without narrative"),
// elements ("only identifier and name"), totals, contained resources, format ("as JSON") and "indented". Options belong
// to the whole search, and an option with one value can be given once.
internal sealed partial class EnglishParser
{
    // The sort words that use the type's date: true for newest first.
    private static readonly PhraseTable<bool> DateOrderWords = new(
    [
        ("newest first", true), ("latest first", true), ("most recent first", true),
        ("oldest first", false), ("earliest first", false),
    ]);

    // The order before the type: "latest observations", "the 10 most recent observations" (R256).
    private static readonly PhraseTable<bool> OrderBeforeWords = new(
    [
        ("newest", true), ("latest", true), ("most recent", true), ("oldest", false), ("earliest", false),
    ]);

    // The sort words that use _lastUpdated, which only text with "updated" does (R80).
    private static readonly PhraseTable<bool> UpdatedOrderWords = new(
    [
        ("last updated first", true), ("most recently updated first", true), ("recently updated first", true),
        ("latest updated first", true), ("least recently updated first", false),
    ]);

    // The direction after a sort key.
    private static readonly PhraseTable<bool> DirectionWords = new(
    [
        ("ascending", false), ("asc", false), ("in ascending order", false),
        ("descending", true), ("desc", true), ("in descending order", true),
    ]);

    // The direction after a key that is a number, quantity or date.
    private static readonly PhraseTable<bool> AmountOrderWords = new(
    [
        ("highest first", true), ("largest first", true), ("lowest first", false), ("smallest first", false),
    ]);

    private static readonly PhraseTable<string> SortWords = new([("sorted by", "sorted by"), ("sort by", "sort by"), ("ordered by", "ordered by"), ("order by", "order by")]);

    // Sort keys that are not parameter names.
    private static readonly PhraseTable<string> SortKeyWords = new(
    [
        ("last updated", "_lastUpdated"), ("date last updated", "_lastUpdated"), ("last update", "_lastUpdated"),
        ("relevance", "_score"),
    ]);

    // Between sort keys.
    private static readonly PhraseTable<string> ThenWords = new([("then", "then"), (", then", ", then"), ("and then", "and then"), (", and then", ", and then"), ("and", "and"), (",", ","), (", and", ", and")]);

    private static readonly PhraseTable<string> SummaryWords = new(
    [
        ("summary only", "true"), ("summaries only", "true"), ("only the summary", "true"), ("only summaries", "true"),
        ("narrative only", "text"), ("only the narrative", "text"), ("only narrative", "text"), ("text only", "text"),

        // Also the element text, so "only text" has both readings.
        ("only text", "text"), ("only the text", "text"),
        ("without narrative", "data"), ("without the narrative", "data"), ("without a narrative", "data"),
        ("with no narrative", "data"), ("no narrative", "data"),
        ("count only", "count"), ("only the count", "count"), ("only a count", "count"),
    ]);

    private static readonly PhraseTable<string> TotalWords = new(TotalPhrases());

    private static readonly PhraseTable<string> ContainedWords = new(
    [
        ("including contained resources", "both"), ("including the contained resources", "both"),
        ("including their contained resources", "both"), ("including any contained resources", "both"),
        ("with contained resources", "both"), ("with their contained resources", "both"),
        ("only contained resources", "true"), ("only the contained resources", "true"), ("contained resources only", "true"),

        // Also the element contained, so "only contained" has both readings.
        ("only contained", "true"), ("only the contained", "true"),
    ]);

    private static readonly PhraseTable<string> ContainedTypeWords = new(
    [
        ("returning the contained resource", "contained"), ("returning the contained resources", "contained"),
        ("returning contained resources", "contained"),
        ("returning the container", "container"), ("returning the containers", "container"),
        ("returning the container resource", "container"), ("returning the container resources", "container"),
        ("returning the containing resource", "container"), ("returning the containing resources", "container"),
    ]);

    private static readonly PhraseTable<string> FormatNames = new([("xml", "xml"), ("json", "json"), ("turtle", "ttl"), ("ttl", "ttl")]);

    private static readonly PhraseTable<bool> PrettyWords = new([("indented", true), ("pretty printed", true), ("pretty-printed", true), ("pretty", true)]);

    private static readonly PhraseTable<string> OnlyWords = new(
    [
        ("only", "only"), ("returning only", "returning only"), ("return only", "return only"),
        ("showing only", "showing only"), ("show only", "show only"),
    ]);

    private static readonly PhraseTable<string> PerPageWords = new(
    [
        ("per page", "per page"), ("results per page", "results per page"), ("resources per page", "resources per page"),
        ("a page", "a page"), ("to a page", "to a page"),
    ]);

    private static readonly PhraseTable<string> PageSizeWords = new(
    [
        ("page size", "page size"), ("page size of", "page size of"), ("a page size of", "a page size of"),
        ("with a page size of", "with a page size of"), ("pages of", "pages of"), ("in pages of", "in pages of"),
    ]);

    private static readonly PhraseTable<string> FirstWords = new([("first", "first"), ("the first", "the first")]);

    private static readonly PhraseTable<string> LastWords = new([("last", "last"), ("the last", "the last")]);

    private static readonly PhraseTable<string> ResultWords = new([("results", "results"), ("resources", "resources")]);

    private static readonly PhraseTable<string> MaxWords = new([("at most", "at most"), ("no more than", "no more than"), ("a maximum of", "a maximum of")]);

    private static readonly PhraseTable<string> CountWords = new(
    [
        ("how many", "how many"), ("count", "count"), ("count of", "count of"), ("count all", "count all"),
        ("the count of", "the count of"), ("number of", "number of"), ("the number of", "the number of"),
    ]);

    // The elements that every resource has from Resource and DomainResource, none of which holds a date.
    private static readonly string[] BaseElements = ["id", "meta", "implicitRules", "language", "text", "contained", "extension", "modifierExtension"];

    // Parameters that FHIR cannot sort by, besides composite and special ones.
    private static readonly string[] UnsortableCodes = ["_has", "_type", "_list", "_filter", "_query", "_text", "_content"];

    private List<(Draft Draft, int Next)> OptionClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        SortClause(draft, position, results);
        PageClause(draft, position, results);
        MaxResultsClause(draft, position, results);
        PhraseOption(draft, position, SummaryWords, draft.Options.Summary is not null, "The summary", (o, v) => o with { Summary = v }, results);
        PhraseOption(draft, position, TotalWords, draft.Options.Total is not null, "The total", (o, v) => o with { Total = v }, results);
        ContainedClause(draft, position, results);
        FormatClause(draft, position, results);
        ElementsClause(draft, position, results);
        return results;
    }

    /// <summary>False, with the failure, when an option still needs another one at the end of the text.</summary>
    private bool CompleteOptions(Draft draft)
    {
        if (draft.OpenOptionError is { } error)
        {
            Fail(_tokens.Count, Decisive, error);
            return false;
        }

        // R233: groups need a measure.
        if (draft.Options.Breakdown is { Measures.Count: 0 })
        {
            NeedsMeasure(draft);
            return false;
        }

        return true;
    }

    // Options before the type: "how many patients", "first 10 patients", "at most 500 patients in total".
    private List<(Draft Draft, int Next)> LeadingSubjects(int start)
    {
        var results = new List<(Draft Draft, int Next)>();
        TopBeforeSubject(start);

        // "only final observations": only before the subject says nothing more than the subject.
        if (IsWord(start, "only") && start + 1 < _tokens.Count)
        {
            results.AddRange(SubjectsAt(start + 1));
        }

        // With groups after "by", the count is the measure of a breakdown (R233).
        foreach (var (_, next) in CountWords.Match(_tokens, start))
        {
            LeadType(next, false, d => d with { Options = d.Options with { Summary = "count" }, Measures = [new Measure(MeasureKind.Count, null)] }, results);
        }

        // "average value of observations": a measure of a number or a quantity of the subject (R234).
        MeasureLead(start, results);

        foreach (var (_, next) in FirstWords.Match(_tokens, start))
        {
            if (WholeNumber(next, "page size") is { } count)
            {
                var note = Message(
                    Severity.Note,
                    MessageCodes.PageSizeNotLimit,
                    $"{count} is the page size: the server gives {count} at a time, and more pages can follow.",
                    start,
                    next + 1);
                LeadType(next + 1, false, d => d.Add(note) with { Options = d.Options with { Count = count } }, results);
            }
        }

        OrderedSubjects(start, results);
        foreach (var (_, next) in LastWords.Match(_tokens, start))
        {
            if (WholeNumber(next, "number") is { } count)
            {
                foreach (var (_, end) in SubjectsAt(next + 1))
                {
                    Last(count, start, end, $"first {count} {Original(next + 1, end)} newest first");
                }
            }
        }

        foreach (var (_, next) in MaxWords.Match(_tokens, start))
        {
            if (WholeNumber(next, "limit") is not { } limit)
            {
                continue;
            }

            if (!_vocabulary.Definitions.Rules.HasParameter("_maxresults"))
            {
                foreach (var (_, end) in SubjectsAt(next + 1))
                {
                    MaxResultsNotInVersion(start, next + 1, InTotal(end) ? end + 2 : end);
                }

                continue;
            }

            LeadType(next + 1, true, d => d with { Options = d.Options with { MaxResults = limit } }, results);
        }

        return results;
    }

    // "latest observations for patient 23" is "newest first". A number before or after the order is a page size. One
    // resource, as in "the latest observation", is a page of one (R256).
    private void OrderedSubjects(int start, List<(Draft Draft, int Next)> results)
    {
        var numberFirst = IsNumberWord(start) && OrderBeforeWords.Match(_tokens, start + 1).Any();
        foreach (var (descending, afterOrder) in OrderBeforeWords.Match(_tokens, numberFirst ? start + 1 : start))
        {
            var numberAt = numberFirst ? start : IsNumberWord(afterOrder) ? afterOrder : -1;
            int? count = null;
            if (numberAt >= 0)
            {
                count = WholeNumber(numberAt, "page size");
                if (count is null)
                {
                    continue;
                }
            }

            var typeStart = numberAt == afterOrder ? afterOrder + 1 : afterOrder;
            var subjects = SubjectsAt(typeStart);
            if (subjects.Count == 0)
            {
                UnknownSubject(typeStart);
            }

            foreach (var (subject, next) in subjects)
            {
                var plural = Enumerable.Range(typeStart, next - typeStart).Any(i => _vocabulary.Resources.MatchPlural(_tokens, i).Any(p => p.Next == next));
                var size = count ?? (plural || subject.AllTypes ? null : 1);
                var basis = subject;
                if (size is not null)
                {
                    basis = subject.Add(Message(
                        Severity.Note,
                        MessageCodes.PageSizeNotLimit,
                        $"{size} is the page size: the server gives {size} at a time, and more pages can follow.",
                        start,
                        next)) with { Options = subject.Options with { Count = size } };
                }

                SortByDate(basis, descending, start, next, results);
            }
        }
    }

    // The type after options before it, and "in total" after it when the option is a limit.
    private void LeadType(int typeStart, bool total, Func<Draft, Draft> apply, List<(Draft Draft, int Next)> results)
    {
        // "count of the patients", "how many of the patients".
        foreach (var filler in new[] { "of", "all", "the" })
        {
            if (IsWord(typeStart, filler) && typeStart + 1 < _tokens.Count)
            {
                typeStart++;
            }
        }

        // One type or several, with adjectives, or everything (EnglishParser.Scopes.cs).
        var subjects = SubjectsAt(typeStart);
        if (subjects.Count == 0)
        {
            UnknownSubject(typeStart);
            return;
        }

        foreach (var (subject, next) in subjects)
        {
            var end = total && InTotal(next) ? next + 2 : next;
            results.Add((apply(subject), end));
        }
    }

    private bool InTotal(int position) => IsWord(position, "in") && IsWord(position + 1, "total");

    // "last 10": FHIR has no way to ask for the last results.
    private void Last(int count, int from, int to, string suggestion) =>
        Fail(to, Decisive, Error(
            MessageCodes.BadOptionValue,
            $"FHIR cannot return the last {count} results. Sort the newest first and take the first {count}.",
            from,
            to,
            [suggestion]));

    private void MaxResultsNotInVersion(int from, int to, int failAt)
    {
        var other = SearchPaths.OtherVersionWith("_maxresults", _vocabulary.Definitions.Version);
        Fail(failAt, Decisive, Error(
            MessageCodes.NotInVersion,
            $"A limit on the total number of results (_maxresults) is in {(other is { } v ? SearchPaths.VersionName(v) : "another version")}, not {SearchPaths.VersionName(_vocabulary.Definitions.Version)}. A page size such as \"10 per page\" is not a limit.",
            from,
            to));
    }

    /// <summary>A whole number over 0 at the position, or null with a failure.</summary>
    private int? WholeNumber(int position, string what)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give the {what}, such as 10.", position - 1, position));
            return null;
        }

        var token = _tokens[position];
        if (token.Quoted)
        {
            Fail(position, General, Error(MessageCodes.MissingValue, $"Give the {what} as a number, such as 10.", position, position + 1));
            return null;
        }

        if (int.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
        {
            return number;
        }

        if (IsNumberWord(position))
        {
            Fail(position, Decisive, Error(
                MessageCodes.BadOptionValue, $"The {what} must be a whole number from 1 to {int.MaxValue}.", position, position + 1));
            return null;
        }

        Fail(position, General, Error(MessageCodes.MissingValue, $"Give the {what} as a number, such as 10.", position, position + 1));
        return null;
    }

    // An unquoted number, whole or not, with a sign or not.
    private bool IsNumberWord(int position) =>
        position < _tokens.Count && !_tokens[position].Quoted
        && decimal.TryParse(_tokens[position].Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);

    // An option with one value given a second time (R75).
    private bool Repeated(bool given, string what, int from, int to)
    {
        if (!given)
        {
            return false;
        }

        Fail(to, Decisive, Error(MessageCodes.RepeatedOption, $"{what} is given more than once. Give it once.", from, to));
        return true;
    }

    private void PhraseOption(
        Draft draft, int position, PhraseTable<string> words, bool given, string what, Func<ResultOptions, string, ResultOptions> set, List<(Draft Draft, int Next)> results)
    {
        foreach (var (value, next) in words.Match(_tokens, position))
        {
            if (!Repeated(given, what, position, next))
            {
                results.Add((draft with { Options = set(draft.Options, value), OpenValue = -1 }, next));
            }
        }
    }

    private static IEnumerable<(string Phrase, string Value)> TotalPhrases()
    {
        (string Word, string Value)[] kinds = [("exact", "accurate"), ("accurate", "accurate"), ("estimated", "estimate"), ("approximate", "estimate")];
        foreach (var start in new[] { "with an", "with the", "with", "an", "the", string.Empty })
        {
            foreach (var (word, value) in kinds)
            {
                yield return ($"{start} {word} total", value);
            }
        }

        foreach (var none in new[] { "with no total", "without a total", "without the total", "without total", "no total" })
        {
            yield return (none, "none");
        }
    }

    // "10 per page", "page size 10", "first 10", and "last 10", which is an error.
    private void PageClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        if (IsNumberWord(position))
        {
            foreach (var (_, next) in PerPageWords.Match(_tokens, position + 1))
            {
                if (WholeNumber(position, "page size") is { } count && !Repeated(draft.Options.Count is not null, "The page size", position, next))
                {
                    results.Add((draft with { Options = draft.Options with { Count = count }, OpenValue = -1 }, next));
                }
            }
        }

        foreach (var (_, next) in PageSizeWords.Match(_tokens, position))
        {
            if (WholeNumber(next, "page size") is { } count && !Repeated(draft.Options.Count is not null, "The page size", position, next + 1))
            {
                results.Add((draft with { Options = draft.Options with { Count = count }, OpenValue = -1 }, next + 1));
            }
        }

        foreach (var (_, next) in FirstWords.Match(_tokens, position))
        {
            if (WholeNumber(next, "page size") is not { } count)
            {
                continue;
            }

            var end = next + 1;
            foreach (var (_, after) in ResultWords.Match(_tokens, end))
            {
                end = after;
            }

            if (Repeated(draft.Options.Count is not null, "The page size", position, end))
            {
                continue;
            }

            var note = Message(
                Severity.Note,
                MessageCodes.PageSizeNotLimit,
                $"{count} is the page size: the server gives {count} at a time, and more pages can follow.",
                position,
                end);
            results.Add((draft.Add(note) with { Options = draft.Options with { Count = count }, OpenValue = -1 }, end));
        }

        foreach (var (_, next) in LastWords.Match(_tokens, position))
        {
            // Only "last 10" at the end of a clause: "in the last 7 days" is a date.
            if (next < _tokens.Count && int.TryParse(_tokens[next].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                && (next + 1 == _tokens.Count || _tokens[next + 1].Is(",") || _tokens[next + 1].Is("and")))
            {
                Last(count, position, next + 1, $"first {count} newest first");
            }
        }
    }

    // "at most 500 in total": _maxresults, in R5.
    private void MaxResultsClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        foreach (var (_, next) in MaxWords.Match(_tokens, position))
        {
            if (next == _tokens.Count || !IsNumberWord(next))
            {
                continue;
            }

            var end = next + 1;
            foreach (var (_, after) in ResultWords.Match(_tokens, end))
            {
                end = after;
            }

            // Without "in total", "at most 500" is a comparison.
            if (!InTotal(end))
            {
                continue;
            }

            end += 2;
            if (WholeNumber(next, "limit") is not { } limit)
            {
                continue;
            }

            if (!_vocabulary.Definitions.Rules.HasParameter("_maxresults"))
            {
                MaxResultsNotInVersion(position, end, end);
                continue;
            }

            if (!Repeated(draft.Options.MaxResults is not null, "The limit", position, end))
            {
                results.Add((draft with { Options = draft.Options with { MaxResults = limit }, OpenValue = -1 }, end));
            }
        }
    }

    // "including contained resources", "only contained resources", "returning the contained resource".
    private void ContainedClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        foreach (var (value, next) in ContainedWords.Match(_tokens, position))
        {
            if (!Repeated(draft.Options.Contained is not null, "Which resources to return, contained or not,", position, next))
            {
                results.Add((draft with { Options = draft.Options with { Contained = value }, OpenValue = -1, OpenOptionError = null }, next));
            }
        }

        foreach (var (value, next) in ContainedTypeWords.Match(_tokens, position))
        {
            if (Repeated(draft.Options.ContainedType is not null, "Which resource to return for a contained one", position, next))
            {
                continue;
            }

            // A contained resource is returned only after "only contained resources" or "including contained resources".
            var open = draft.Options.Contained is null
                ? Error(
                    MessageCodes.BadOptionValue,
                    "Search results have no contained resources unless the text asks for them. Add \"only contained resources\" or \"including contained resources\".",
                    position,
                    next,
                    [$"only contained resources, {Original(position, next)}", $"including contained resources, {Original(position, next)}"])
                : null;
            results.Add((draft with { Options = draft.Options with { ContainedType = value }, OpenValue = -1, OpenOptionError = open }, next));
        }
    }

    // "as JSON", "as indented XML", "indented" (R83: "as" is a format only before XML, JSON or Turtle).
    private void FormatClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        if (IsWord(position, "as"))
        {
            var starts = new List<(bool Pretty, int Next)> { (false, position + 1) };
            starts.AddRange(PrettyWords.Match(_tokens, position + 1));
            var found = false;
            foreach (var (pretty, start) in starts)
            {
                foreach (var (format, next) in FormatNames.Match(_tokens, start))
                {
                    found = true;
                    if (Repeated(draft.Options.Format is not null, "The format", position, next)
                        || (pretty && Repeated(draft.Options.Pretty is not null, "Indenting", position, next)))
                    {
                        continue;
                    }

                    var options = draft.Options with { Format = format, Pretty = pretty ? true : draft.Options.Pretty };
                    results.Add((draft with { Options = options, OpenValue = -1 }, next));
                }
            }

            if (!found)
            {
                var to = Math.Min(position + 2, _tokens.Count);
                Fail(to, Specific, Error(MessageCodes.UnknownWord, "After \"as\" comes a format: XML, JSON or Turtle.", position, to, ["as JSON", "as XML", "as Turtle"]));
            }
        }

        foreach (var (_, next) in PrettyWords.Match(_tokens, position))
        {
            if (!Repeated(draft.Options.Pretty is not null, "Indenting", position, next))
            {
                results.Add((draft with { Options = draft.Options with { Pretty = true }, OpenValue = -1 }, next));
            }
        }
    }

    // "newest first", "last updated first", "by relevance", "sorted by status then date descending".
    private void SortClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        var given = draft.Options.Sort.Count > 0;
        foreach (var (descending, next) in DateOrderWords.Match(_tokens, position))
        {
            if (Repeated(given, "The sort order", position, next))
            {
                continue;
            }

            SortByDate(draft, descending, position, next, results);
        }

        // "newest" alone.
        if (!_tokens[position].Quoted && _tokens[position].Text.ToUpperInvariant() is "NEWEST" or "LATEST" or "OLDEST" or "EARLIEST"
            && !IsWord(position + 1, "first"))
        {
            var suggestion = $"{_tokens[position].Text} first";
            Fail(position + 1, Specific, Error(
                MessageCodes.UnknownWord, $"To sort, write \"{suggestion}\".", position, position + 1, [suggestion]));
        }

        foreach (var (descending, next) in UpdatedOrderWords.Match(_tokens, position))
        {
            if (!Repeated(given, "The sort order", position, next))
            {
                results.Add((Sorted(draft, [new SortKey("_lastUpdated", descending, null)]), next));
            }
        }

        var relevance = IsWord(position, "by") && IsWord(position + 1, "relevance") ? position + 2
            : IsWord(position, "most") && IsWord(position + 1, "relevant") && IsWord(position + 2, "first") ? position + 3
            : -1;
        if (relevance > 0 && !Repeated(given, "The sort order", position, relevance))
        {
            results.Add((Sorted(draft, [new SortKey("_score", false, null)]), relevance));
        }

        foreach (var (_, start) in SortWords.Match(_tokens, position))
        {
            if (!Repeated(given, "The sort order", position, start))
            {
                SortKeys(draft, position, start, results);
            }
        }
    }

    // The draft sorted by the date of its type, for each date that it can be (R80), from the words between two tokens.
    private void SortByDate(Draft draft, bool descending, int from, int to, List<(Draft Draft, int Next)> results)
    {
        var dates = DefaultDates(draft);
        if (dates.Count == 0)
        {
            var suggestion = descending ? "last updated first" : "least recently updated first";
            Fail(to, Specific, Error(
                MessageCodes.UnknownParameter,
                $"{Subject(draft)} has no date{(draft.Types.Count > 1 ? " that every type has as its date" : string.Empty)} to sort by. To sort by the time each was last changed, write \"{suggestion}\".",
                from,
                to,
                [suggestion]));
            return;
        }

        foreach (var date in dates)
        {
            var sorted = Sorted(draft, [new SortKey(date.Code, descending, null)]);
            results.Add((DateNote(draft, date, from, to) is { } note ? sorted.Add(note) : sorted, to));
        }
    }

    private static Draft Sorted(Draft draft, IEnumerable<SortKey> keys) =>
        draft with { Options = draft.Options with { Sort = new ValueList<SortKey>(keys) }, OpenValue = -1 };

    // The note that names the date used, when the type has other dates (R80).
    private Message? DateNote(Draft draft, ParameterDefinition date, int from, int to)
    {
        var others = OtherDates(draft, date);
        if (others.Count == 0)
        {
            return null;
        }

        return Message(
            Severity.Note,
            MessageCodes.SortDate,
            $"Sorted by {date.Code}. {(draft.Types.Count > 1 ? "Every type of the search" : draft.Types[0])} also has {string.Join(", ", others)}; to sort by one of them, write \"sorted by\" and its name.",
            from,
            to);
    }

    // The date parameters of the draft's types other than the one used, not counting _lastUpdated. For several types,
    // those that every type has (R111).
    private List<string> OtherDates(Draft draft, ParameterDefinition date) =>
        [.. _vocabulary.Definitions.ParametersFor(draft.Types[0])
            .Where(p => p.Type == ParameterType.Date && p.Code != "_lastUpdated" && p.Code != date.Code
                && FindParameter(draft, p.Code) is { Type: ParameterType.Date })
            .Select(p => p.Code)];

    // The keys after "sorted by": each key with an optional direction, joined by "then", "and" or a comma. Every
    // number of keys is a reading, so a clause can follow.
    private void SortKeys(Draft draft, int clauseStart, int start, List<(Draft Draft, int Next)> results)
    {
        var readings = new List<(Draft Draft, int Next)?>();
        var pending = new List<(List<SortKey> Keys, List<Message> Notes, int At, int Separator, int Before)> { ([], [], start, -1, -1) };
        while (pending.Count > 0)
        {
            var next = new List<(List<SortKey> Keys, List<Message> Notes, int At, int Separator, int Before)>();
            foreach (var (keys, notes, at, separator, before) in pending)
            {
                Step();
                foreach (var (key, note, end, date) in SortKeyReadings(draft, clauseStart, at))
                {
                    if (separator >= 0)
                    {
                        // R127: the reading that ends before "and" would start a condition with this key.
                        readings[before] = EndsBeforeItem(readings[before], ConditionInListError(draft, clauseStart, separator, at, end).Error);
                        if (ValueAfterListItem(end))
                        {
                            ConditionInList(draft, clauseStart, separator, at, end);
                            continue;
                        }
                    }

                    if (keys.Any(k => k.Code == key.Code))
                    {
                        Fail(end, Specific, Error(MessageCodes.RepeatedOption, $"{key.Code} is a sort key twice.", at, end));
                        continue;
                    }

                    List<SortKey> moreKeys = [.. keys, key];
                    List<Message> moreNotes = note is null ? notes : [.. notes, note];
                    var sorted = Sorted(draft, moreKeys) with { NamedDates = date is null ? null : ([date], end, -1, null) };
                    readings.Add(EndsBeforeOr(
                        (moreNotes.Aggregate(sorted, (d, m) => d.Add(m)), end), clauseStart, item => SortKeyReadings(draft, clauseStart, item).Select(k => k.Next)));
                    foreach (var (word, after) in ThenWords.Match(_tokens, end))
                    {
                        if (after < _tokens.Count)
                        {
                            next.Add((moreKeys, moreNotes, after, end, readings.Count - 1));
                        }
                        else if (word.EndsWith("then", StringComparison.Ordinal))
                        {
                            Fail(after, Specific, Error(MessageCodes.Incomplete, "Name the next sort key, such as \"then date\".", end, after));
                        }
                    }
                }
            }

            pending = next;
        }

        results.AddRange(readings.OfType<(Draft Draft, int Next)>());
    }

    // One sort key at the position, with its direction: the key, a note about the date used, the position after, and the
    // date parameter of a key that is a date with no direction after it (R169).
    private List<(SortKey Key, Message? Note, int Next, ParameterDefinition? Date)> SortKeyReadings(Draft draft, int clauseStart, int position)
    {
        var readings = new List<(SortKey Key, Message? Note, int Next, ParameterDefinition? Date)>();
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.Incomplete, "Name what to sort by, such as \"sorted by date\".", position - 1, position));
            return readings;
        }

        // "sorted by the date".
        if (IsWord(position, "the") && position + 1 < _tokens.Count)
        {
            position++;
        }

        var keys = new List<(ParameterDefinition? Parameter, string Code, Message? Note, int End)>();
        foreach (var (code, end) in SortKeyWords.Match(_tokens, position))
        {
            keys.Add((code == "_score" ? null : FindParameter(draft, code), code, null, end));
        }

        var names = Names(draft, position).Where(n => n.System is null).ToList();
        var longest = names.Count == 0 ? 0 : names.Max(n => n.Next);
        foreach (var (parameter, _, end) in names.Where(n => n.Next == longest))
        {
            if (Unsortable(parameter) is { } reason)
            {
                Fail(end, Decisive, Error(MessageCodes.CannotSort, $"FHIR cannot sort by {Original(position, end)}: {reason}.", position, end));
                continue;
            }

            keys.Add((parameter, parameter.Code, null, end));
        }

        // "date" on a type with no date parameter: the type's dates (R80).
        if (_tokens[position].Is("date") && FindParameter(draft, "date") is null && keys.Count == 0)
        {
            foreach (var date in DefaultDates(draft))
            {
                keys.Add((date, date.Code, DateNote(draft, date, position, position + 1), position + 1));
            }
        }

        if (keys.Count == 0)
        {
            if (names.Count == 0)
            {
                UnknownName(draft, clauseStart, position);
            }

            return readings;
        }

        foreach (var (parameter, code, note, end) in keys)
        {
            readings.Add((new SortKey(code, false, null), note, end, parameter is { Type: ParameterType.Date } ? parameter : null));

            // A direction, after a comma too: "sorted by date, newest first".
            var at = _tokens.Count > end && _tokens[end].Is(",") ? new[] { end, end + 1 } : [end];
            foreach (var start in at)
            {
                foreach (var (descending, next) in DirectionWords.Match(_tokens, start))
                {
                    readings.Add((new SortKey(code, descending, null), note, next, null));
                }

                OrderWords(DateOrderWords, parameter, code, start, position, end, true, note, readings);
                OrderWords(AmountOrderWords, parameter, code, start, position, end, false, note, readings);
            }
        }

        return readings;
    }

    // "newest first" after a date key, "highest first" after a number, quantity or date key.
    private void OrderWords(
        PhraseTable<bool> words, ParameterDefinition? parameter, string code, int start, int keyFrom, int keyTo, bool dateOnly, Message? note,
        List<(SortKey Key, Message? Note, int Next, ParameterDefinition? Date)> readings)
    {
        foreach (var (descending, next) in words.Match(_tokens, start))
        {
            var type = parameter?.Type;
            var fits = dateOnly ? type == ParameterType.Date : type is ParameterType.Date or ParameterType.Number or ParameterType.Quantity;
            if (fits)
            {
                readings.Add((new SortKey(code, descending, null), note, next, null));
                continue;
            }

            Fail(next, Decisive, Error(
                MessageCodes.BadValue,
                $"{Original(keyFrom, keyTo)} is not {(dateOnly ? "a date" : "a number or a date")}, so \"{Original(start, next)}\" cannot sort it. Write \"ascending\" or \"descending\".",
                start,
                next,
                ["descending", "ascending"]));
        }
    }

    // Why FHIR cannot sort by the parameter, or null.
    private string? Unsortable(ParameterDefinition parameter) =>
        _valueGroups.ContainsKey(parameter) ? "it stands for several parameters; name one, such as value-quantity"
        : parameter.Type == ParameterType.Composite ? "it is a composite of several values"
        : parameter.Type == ParameterType.Special || UnsortableCodes.Contains(parameter.Code, StringComparer.Ordinal) ? "it has no order"
        : null;

    // True when the token after a list item could be a value: a word that starts no clause, a number or quoted text.
    private bool ValueAfterListItem(int end) =>
        end < _tokens.Count
        && (_tokens[end].Quoted || ValueReader.IsNumber(_tokens[end].Text) || (IsPlainWord(end) && !Vocabulary.IsClauseStart(_tokens[end].Text)));

    // R115: in a list, a word after "and", a comma or "then" that is also a list item goes on with the list, so a value
    // after it does not start a condition. The error suggests a comma and "with".
    private void ConditionInList(Draft draft, int listStart, int separator, int item, int end)
    {
        var (error, to) = ConditionInListError(draft, listStart, separator, item, end);
        Fail(to, Decisive, error);
    }

    // The error of R115, and the position after the value.
    private (Message Error, int To) ConditionInListError(Draft draft, int listStart, int separator, int item, int end, string joiner = "")
    {
        var to = end;
        while (to < Math.Min(end + 4, _tokens.Count) && ValueAfterListItem(to))
        {
            to++;
        }

        // After "with", a true-or-false word needs its value.
        var condition = Original(item, to);
        var value = to == end && Names(draft, item).Any(n => n.Next == end && IsBoolean(n.Parameter)) ? " true" : string.Empty;
        var suggestion = $"{Original(listStart, separator)}, {joiner}with {condition}{value}";
        return (Error(
            MessageCodes.ConditionInList,
            $"\"{_tokens[item].Text}\" goes on with the list, so \"{condition}\" is not a condition. To add a condition, start it with \"with\", as in \"{suggestion}\".",
            listStart,
            to,
            [suggestion]), to);
    }

    // R127: the reading that ends a list before "and" or a comma and a list item would start a condition with the item.
    // It is kept, so that the text is ambiguous, but alone it is the error of R115.
    private static (Draft Draft, int Next)? EndsBeforeItem((Draft Draft, int Next)? reading, Message error) =>
        reading is { } r ? (r.Draft with { ListCondition = r.Draft.ListCondition ?? error }, r.Next) : reading;

    // "only name or gender": a list goes on with "and". A condition can start with the word after "or", but that reading too is
    // not a result alone (R127).
    private (Draft Draft, int Next) EndsBeforeOr((Draft Draft, int Next) reading, int listStart, Func<int, IEnumerable<int>> itemEnds)
    {
        var end = reading.Next;
        var or = IsWord(end, ",") ? end + 1 : end;
        if (!IsWord(or, "or") || or + 1 == _tokens.Count)
        {
            return reading;
        }

        var failure = _failure;
        var to = itemEnds(or + 1).DefaultIfEmpty(-1).Max();
        _failure = failure;
        if (to < 0)
        {
            return reading;
        }

        Fail(to, Decisive, OrAfterOption(or, suggest: true));
        var item = IsWord(or + 1, "the") ? or + 2 : or + 1;
        var (error, _) = ConditionInListError(reading.Draft, listStart, end, item, to, "or ");
        var (draft, next) = EndsBeforeItem(reading, error)!.Value;
        return (draft with { OrItemAt = item }, next);
    }

    private Message OrAfterOption(int or, bool suggest = false) =>
        Error(
            MessageCodes.UnknownWord,
            "\"or\" goes between two conditions, and what is before it here is about the whole search. A list of elements, sort keys or included resources goes on with \"and\".",
            or,
            or + 1,
            suggest ? ["and"] : []);

    // "only identifier, active and link": the elements to return (R82).
    private void ElementsClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        foreach (var (_, start) in OnlyWords.Match(_tokens, position))
        {
            if (start == _tokens.Count)
            {
                Fail(start, Specific, Error(MessageCodes.Incomplete, "Name the elements to return, such as \"only name and birth date\".", position, start));
                continue;
            }

            if (Repeated(draft.Options.Elements.Count > 0, "The elements to return", position, start))
            {
                continue;
            }

            var bare = start == position + 1;
            var readings = new List<(Draft Draft, int Next)?>();
            var pending = new List<(List<string> Elements, int At, int Separator, int[] Before)> { ([], start, -1, []) };
            while (pending.Count > 0)
            {
                var next = new List<(List<string> Elements, int At, int Separator, int[] Before)>();
                foreach (var (elements, at, separator, before) in pending)
                {
                    Step();
                    var item = IsWord(at, "the") ? at + 1 : at;
                    var found = ElementsAt(draft, item);
                    if (found.Count > 0 && separator >= 0)
                    {
                        // R127: the readings that end before "and" would start a condition with this element.
                        var error = ConditionInListError(draft, position, separator, item, found[0].Next).Error;
                        foreach (var index in before)
                        {
                            readings[index] = EndsBeforeItem(readings[index], error);
                        }
                    }

                    if (found.Count == 0)
                    {
                        UnknownElement(draft, elements.Count == 0 && item == start ? position : -1, item);
                        continue;
                    }

                    foreach (var (element, end) in found)
                    {
                        if (separator >= 0 && ValueAfterListItem(end))
                        {
                            ConditionInList(draft, position, separator, item, end);
                            continue;
                        }

                        if (end < _tokens.Count && IsPlainWord(end) && !Vocabulary.IsClauseStart(_tokens[end].Text) && !ValueReader.IsNumber(_tokens[end].Text))
                        {
                            Fail(end, Specific, Error(
                                MessageCodes.UnknownElement,
                                $"\"{_tokens[end].Text}\" is not an element. After \"only\" comes a list of elements, such as \"only name and birth date\".",
                                end,
                                end + 1));
                            continue;
                        }

                        // The same element twice is written once.
                        List<string> more = elements.Contains(element) ? elements : [.. elements, element];
                        var first = readings.Count;
                        var dates = ElementDates(draft, element);
                        var only = draft with
                        {
                            Options = draft.Options with { Elements = new ValueList<string>(more) },
                            OpenValue = -1,
                            NamedDates = dates.Count > 0 || !Searched(draft, element) ? (dates, end, position, element) : null,
                        };
                        readings.Add(EndsBeforeOr((only, end), position, next => ElementsAt(draft, IsWord(next, "the") ? next + 1 : next).Select(e => e.Next)));
                        if (bare && more.Count == 1)
                        {
                            readings.AddRange(OnlyAsCriterion(draft, position, item, end).Select(r => ((Draft, int)?)r));
                        }

                        int[] these = [.. Enumerable.Range(first, readings.Count - first)];
                        foreach (var (_, after) in ThenWords.Match(_tokens, end))
                        {
                            if (after < _tokens.Count && !_tokens[after - 1].Is("then"))
                            {
                                next.Add((more, after, end, these));
                            }
                            else if (after < _tokens.Count && ElementsAt(draft, IsWord(after, "the") ? after + 1 : after) is { Count: > 0 } then)
                            {
                                // "only name, then gender male": "then" does not join elements, and does not start a condition.
                                var thenItem = IsWord(after, "the") ? after + 1 : after;
                                foreach (var (_, thenEnd) in then.Where(t => ValueAfterListItem(t.Next)))
                                {
                                    ConditionInList(draft, position, end, thenItem, thenEnd);
                                }
                            }
                        }
                    }
                }

                pending = next;
            }

            results.AddRange(readings.OfType<(Draft Draft, int Next)>());
        }
    }

    // The elements that every type of the search has, so that _elements means the same for each.
    private List<string> SharedElements(Draft draft)
    {
        var shared = new HashSet<string>(_vocabulary.Definitions.RootElements(draft.Types[0]), StringComparer.Ordinal);
        foreach (var type in draft.Types.Skip(1))
        {
            shared.IntersectWith(_vocabulary.Definitions.RootElements(type));
        }

        return [.. _vocabulary.Definitions.RootElements(draft.Types[0]).Where(shared.Contains)];
    }

    // The date parameters of every type searched that search the element and nothing else, such as issued for
    // DiagnosticReport.issued and date for Observation.effective (R169).
    private List<ParameterDefinition> ElementDates(Draft draft, string element) =>
        [.. _vocabulary.Definitions.ParametersFor(draft.Types[0])
            .Where(p => p.Type == ParameterType.Date && FindParameter(draft, p.Code) is { Type: ParameterType.Date }
                && draft.Types.All(t => _vocabulary.Definitions.Find(t, p.Code) is { Expression: { } expression }
                    && expression.Split('|').All(part => SearchesElement(part.Trim(), t, element))))];

    // True when the element is known to be no date, or a parameter of every type searched searches it, so that its type
    // is known. The definitions give no type for an element that no parameter searches, such as Observation.issued, so
    // it can hold a date (R175); the elements of Resource and DomainResource hold none.
    private bool Searched(Draft draft, string element) =>
        BaseElements.Contains(element, StringComparer.Ordinal) || draft.Types.All(t => _vocabulary.Definitions.ParametersFor(t).Any(p => p.Expression is { } expression
            && expression.Split('|').Any(part => ElementPath().Match(part.Trim().TrimStart('(')) is { Success: true } path && path.Groups[1].Value == element)));

    // The first element of an expression path, such as code in Observation.code.coding or meta in Resource.meta.tag.
    [GeneratedRegex(@"^[A-Za-z]+\.([A-Za-z]+)")]
    private static partial Regex ElementPath();

    // True for an expression part that is the element of the type, such as Observation.effective,
    // Condition.onset.as(dateTime) or (Patient.deceased as dateTime).
    private static bool SearchesElement(string part, string type, string element)
    {
        var path = part.TrimStart('(').TrimEnd(')');
        var head = $"{type}.{element}";
        if (!path.StartsWith(head, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = path[head.Length..];
        return rest.Length == 0 || rest.StartsWith(" as ", StringComparison.Ordinal) || rest.StartsWith(".as(", StringComparison.Ordinal)
            || rest.StartsWith(".ofType(", StringComparison.Ordinal);
    }

    // The elements of the subject's types that the words at the position name, in any of the usual spellings:
    // birthDate, birthdate, birth date, birth-date; and a plural such as identifiers.
    private List<(string Element, int Next)> ElementsAt(Draft draft, int position)
    {
        var found = new List<(string Element, int Next)>();
        var elements = SharedElements(draft);
        var joined = string.Empty;
        for (var end = position; end < Math.Min(position + 4, _tokens.Count); end++)
        {
            var token = _tokens[end];
            if (token.IsPunctuation || (!token.Quoted && Vocabulary.IsReserved(token.Text)) || (token.Quoted && end > position))
            {
                break;
            }

            joined += token.Text.Replace("-", string.Empty, StringComparison.Ordinal);
            var match = elements.FirstOrDefault(e => string.Equals(e, joined, StringComparison.OrdinalIgnoreCase))
                ?? (joined.Length > 1 && joined.EndsWith('s')
                    ? elements.FirstOrDefault(e => string.Equals(e, joined[..^1], StringComparison.OrdinalIgnoreCase))
                    : null);
            if (match is not null)
            {
                found.Add((match, end + 1));
            }

            if (token.Quoted)
            {
                break;
            }
        }

        return found;
    }

    // "patients, only active": the element, and also "with active true" (R82).
    private IEnumerable<(Draft Draft, int Next)> OnlyAsCriterion(Draft draft, int clauseStart, int from, int to)
    {
        if (to < _tokens.Count && !_tokens[to].IsPunctuation && !_tokens[to].Is("and") && !_tokens[to].Is("or")
            && !(!_tokens[to].Quoted && Vocabulary.IsClauseStart(_tokens[to].Text)))
        {
            yield break;
        }

        foreach (var (parameter, system, next) in Names(draft, from))
        {
            if (next == to && system is null && IsTrueOrFalse(parameter))
            {
                var value = new ValueParse(new TokenValue(null, "true"), from, to, to, false);
                yield return (Criterion(draft, parameter.Code, value, clauseStart, from, to) with { List = null, OpenValue = -1 }, to);
            }
        }
    }

    // A parameter that is true or false, such as active, or that says whether a value exists, such as deceased.
    private static bool IsTrueOrFalse(ParameterDefinition parameter) =>
        IsBoolean(parameter)
        || (parameter.Type == ParameterType.Token && parameter.ElementTypes.Count == 0 && parameter.Codes.Count == 0
            && parameter.Expression is { } expression && expression.Contains(".exists()", StringComparison.Ordinal));

    // Words after "only" that are not an element. A code such as female suggests "with gender female" (R82).
    private void UnknownElement(Draft draft, int onlyFrom, int position)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.Incomplete, "Name an element to return, such as \"name\".", position - 1, position));
            return;
        }

        // A word that starts a clause, such as "only" again, is left to that clause.
        if (!IsPlainWord(position) && !_tokens[position].Quoted || (!_tokens[position].Quoted && Vocabulary.IsClauseStart(_tokens[position].Text)))
        {
            return;
        }

        var end = position + 1;
        while (end < Math.Min(position + 4, _tokens.Count) && IsPlainWord(end) && !Vocabulary.IsClauseStart(_tokens[end].Text)
            && !ValueReader.IsNumber(_tokens[end].Text))
        {
            end++;
        }

        var word = _tokens[position].Text;
        if (onlyFrom >= 0 && end == position + 1 && draft.Types.Count > 0)
        {
            var codes = _vocabulary.Definitions.ParametersFor(draft.Types[0])
                .Where(p => FindParameter(draft, p.Code) is { Type: ParameterType.Token } shared && shared.Codes.Contains(word, StringComparer.OrdinalIgnoreCase))
                .Select(p => $"with {p.Code} {word}")
                .ToList();
            if (codes.Count > 0)
            {
                Fail(end, Specific, Error(
                    MessageCodes.UnknownElement,
                    $"\"{word}\" is not an element but a code. To find {Plural(draft)} with it, write \"{codes[0]}\".",
                    onlyFrom,
                    end,
                    codes));
                return;
            }
        }

        var text = Original(position, end);
        var elements = SharedElements(draft);
        Fail(end, Specific, Error(
            MessageCodes.UnknownElement,
            $"\"{text}\" is not an element of {string.Join(" or ", draft.Types)}. After \"only\" comes a list of elements, such as \"only name and birth date\".",
            position,
            end,
            Suggestions.For(text.Replace(" ", string.Empty, StringComparison.Ordinal), elements)));
    }
}
