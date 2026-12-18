using HotSearch.Definitions;
using HotSearch.English;
using HotSearch.Query;

namespace HotSearch;

/// <summary>
/// Translates plain English into FHIR searches for one FHIR version. An instance can be used from several threads at
/// once.
/// </summary>
public sealed class SearchTranslator
{
    /// <summary>The most readings that a translation gives.</summary>
    public const int MaxReadings = 32;

    private readonly FhirDefinitions _definitions;
    private readonly Vocabulary _vocabulary;
    private readonly TimeProvider _clock;
    private readonly int _maxTextLength;

    /// <summary>Makes a translator.</summary>
    /// <param name="version">The FHIR version of the searches.</param>
    /// <param name="options">The options, or null for the defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">The version is not a known value.</exception>
    /// <exception cref="ArgumentException">
    /// An option is null, a code system has a blank name or URL, an extra parameter is not valid, or the longest text is
    /// less than 1.
    /// </exception>
    public SearchTranslator(FhirVersion version, TranslatorOptions? options = null)
    {
        options ??= new TranslatorOptions();
        if (options.Clock is null || options.ExtraCodeSystems is null || options.ExtraParameters is null)
        {
            throw new ArgumentException("The clock, the extra code systems and the extra parameters cannot be null.", nameof(options));
        }

        if (options.MaxTextLength < 1)
        {
            throw new ArgumentException("The longest text must be at least 1 character.", nameof(options));
        }

        var definitions = FhirDefinitions.For(version);
        _definitions = options.ExtraParameters.Count > 0 ? definitions.WithParameters(options.ExtraParameters) : definitions;
        _vocabulary = new Vocabulary(_definitions, options);
        _clock = options.Clock;
        _maxTextLength = options.MaxTextLength;
    }

    /// <summary>Translates English into a search.</summary>
    /// <param name="text">The English, such as <c>patients named Smith</c>.</param>
    /// <returns>The search, the readings when the text can mean more than one, and the messages.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public Translation Translate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // A FHIR query for each reading (R232).
        var interpretation = Interpret(text, forQuery: true);
        List<Reading> readings = [.. interpretation.Readings.Select(r => new Reading(r.English, r.Request, QueryWriter.Write(r.Request), r.Messages) { Words = r.Words })];
        return new Translation(
            interpretation.Outcome,
            interpretation.Request,
            interpretation.Request is null ? null : readings[0].Query,
            readings.AsReadOnly(),
            interpretation.Messages)
        {
            Words = interpretation.Words,
        };
    }

    /// <summary>
    /// The requests that English means, before they are written as FHIR queries. For an output such as SQL. A request
    /// can have a breakdown here.
    /// </summary>
    /// <param name="text">The English, such as <c>patients named Smith</c>.</param>
    /// <returns>The request when there is one. The readings and the messages.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public Interpretation Interpret(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Interpret(text, forQuery: false);
    }

    // The requests of a text with English for each reading. ForQuery is true when the output is a FHIR query. The
    // validator then refuses a breakdown.
    private Interpretation Interpret(string text, bool forQuery)
    {
        var interpretation = Interpret(text, m => Gives(Replaced(text, m)), forQuery);
        if (interpretation.Readings.Count == 0)
        {
            return interpretation;
        }

        var english = EnglishWriter.Writer(_vocabulary, _maxTextLength).WriteAll([.. interpretation.Readings.Select(r => r.Request)]);
        return interpretation with
        {
            Readings = [.. interpretation.Readings.Zip(english, WithEnglish)],
            Words = WordRoles.Find(text, [.. interpretation.Readings.Select(r => r.Request)], _vocabulary),
        };
    }

    // True when the text with a suggestion gives a request as Interpret reads it. Translate and Interpret both use this
    // check. For a FHIR query a suggestion that leads to a breakdown is kept too. Its error then says that SQL answers it.
    private bool Gives(string text) => Interpret(text, null, forQuery: false).Outcome != Outcome.Failed;

    /// <summary>Explains a query in English, the opposite of <see cref="Translate(string)"/>.</summary>
    /// <param name="query">The query, such as <c>Patient?name=Smith</c>, or an absolute URL.</param>
    /// <returns>The English, the search, and the messages about the query.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    public Explanation Explain(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Length > _maxTextLength)
        {
            return new Explanation(null, null, [new Message(
                Severity.Error,
                MessageCodes.TooLong,
                $"The query is longer than {_maxTextLength} characters. Make it shorter.",
                _maxTextLength,
                query.Length - _maxTextLength,
                [])]);
        }

        var (request, messages) = QueryReader.Read(query, _definitions);
        if (request is null || messages.Any(m => m.Severity == Severity.Error))
        {
            return new Explanation(null, null, messages);
        }

        var english = EnglishWriter.WriteWith(request, _vocabulary, _maxTextLength);
        return new Explanation(english, request, english is null ? [.. messages, NoEnglish] : messages)
        {
            Words = english is null ? [] : WordRoles.Find(english, [request], _vocabulary),
        };
    }

    private static readonly Message NoEnglish = new(
        Severity.Warning, MessageCodes.NoEnglish, "No English was found that gives exactly this search, within the limits for its length and for the work to check it, so none is shown.", 0, 0, []);

    private RequestReading WithEnglish(RequestReading reading, string? english) =>
        english is not null
            ? reading with { English = english, Words = WordRoles.Find(english, [reading.Request], _vocabulary) }
            : reading with { Messages = [.. reading.Messages, NoEnglish] };

    /// <summary>
    /// What a text gives, as <see cref="Interpret(string)"/> reads it, until it is certain that it is not only the expected
    /// request. A breakdown is a request here too. Its English can then be checked.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="expected">The request that it should give.</param>
    /// <param name="vocabulary">The words of the translator.</param>
    /// <param name="now">The time now.</param>
    /// <param name="steps">The most steps of the parser to take. With none left, the text gives nothing.</param>
    internal static TextReading ReadBack(string text, SearchRequest expected, Vocabulary vocabulary, DateTimeOffset now, int steps)
    {
        var (tokens, error) = Tokenizer.Tokenize(text);
        if (error is not null || tokens.Count == 0)
        {
            return new TextReading(null, false, 0);
        }

        var before = Math.Max(EnglishParser.StepLimit - steps, 0);
        var parser = new EnglishParser(vocabulary, text, tokens, now) { Steps = before };
        var (found, plain) = (false, false);
        TextReading Read(SearchRequest? first, bool? isOnly) => new(first, isOnly, parser.Steps - before);
        try
        {
            foreach (var draft in parser.Parse().Select(d => RecordGrouping.Group(d, vocabulary, tokens).WithConditionsOnce()))
            {
                var request = draft.ToRequest(vocabulary.Definitions.Version);
                var criteria = draft.CriteriaInOrder();

                // Each condition of a draft is compared with the others, which takes work too.
                parser.Steps += criteria.Count * DraftWork;
                if (parser.Steps > EnglishParser.StepLimit)
                {
                    return Read(null, null);
                }

                var isExpected = request == expected;
                if ((found && isExpected && draft.ListCondition is not null)
                    || Problems(request, criteria, vocabulary.Definitions, forQuery: false).Exists(m => m.Severity == Severity.Error))
                {
                    continue;
                }

                if (criteria.Any(c => c.Refused is not null))
                {
                    return Read(null, false);
                }

                if (!isExpected)
                {
                    return Read(found ? expected : request, found ? false : null);
                }

                (found, plain) = (true, plain || draft.ListCondition is null);
            }
        }
        catch (TooComplexException)
        {
            // With fewer steps than the limit, it is not known what the text gives.
            return Read(null, before > 0 ? null : false);
        }

        return Read(found ? expected : null, found && plain);
    }

    // The steps of the parser that take as long as the checks of one condition of a draft.
    private const int DraftWork = 10;

    private static string Replaced(string text, Message message) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[0], text.AsSpan(message.Start + message.Length));

    // Keeps says whether to keep the suggestion of a message. It is null not to look. ForQuery is true when the output is a
    // FHIR query.
    private Interpretation Interpret(string text, Func<Message, bool>? keeps, bool forQuery)
    {
        if (text.Length > _maxTextLength)
        {
            return Failed(new Message(
                Severity.Error,
                MessageCodes.TooLong,
                $"The text is longer than {_maxTextLength} characters. Make it shorter.",
                _maxTextLength,
                text.Length - _maxTextLength,
                []));
        }

        return Interpret(text, keeps, _vocabulary, _clock.GetLocalNow(), forQuery);
    }

    private static Interpretation Interpret(
        string text, Func<Message, bool>? keeps, Vocabulary vocabulary, DateTimeOffset now, bool forQuery)
    {
        var (tokens, error) = Tokenizer.Tokenize(text);
        if (error is not null)
        {
            return Failed(error);
        }

        if (tokens.Count == 0)
        {
            return Failed(new Message(Severity.Error, MessageCodes.EmptyRequest, "Say what to find, such as patients named Smith.", 0, 0, []));
        }

        // Today is read once, so that every date of one translation uses the same day.
        var parser = new EnglishParser(vocabulary, text, tokens, now);
        try
        {
            // A reading that ends a list before a word that starts a condition is not a success alone (R127).
            var plain = new HashSet<SearchRequest>();
            var listConditions = new Dictionary<SearchRequest, Message>();
            // Each complete reading keeps the conditions on one record together before it is checked (design rule 4). Only then
            // is a condition that is there twice written once: in "component code X and component value over 5 and component
            // code X and component value under 10" each is a part of another component.
            var parses = parser.Parse().Select(d => RecordGrouping.Group(d, vocabulary, tokens).WithConditionsOnce()).Select(d =>
            {
                var request = d.ToRequest(vocabulary.Definitions.Version);
                if (d.ListCondition is null)
                {
                    plain.Add(request);
                }
                else
                {
                    listConditions.TryAdd(request, d.ListCondition);
                }

                return (request, d.MessagesInOrder(), d.CriteriaInOrder());
            });
            var interpretation = Choose(parses, vocabulary.Definitions, parser.Failure, keeps, forQuery);
            return interpretation is { Outcome: Outcome.Success, Request: { } chosen } && !plain.Contains(chosen)
                && listConditions.TryGetValue(chosen, out var listCondition)
                ? Failed(listCondition)
                : interpretation;
        }
        catch (TooComplexException)
        {
            return Failed(new Message(
                Severity.Error,
                MessageCodes.TooComplex,
                "The text has too many possible readings to check. Make it shorter, or put values in quotes.",
                0,
                0,
                []));
        }
    }

    /// <summary>
    /// Chooses the result from the complete parses: those that the validator rejects are dropped, and of equal requests
    /// the one with the fewest warnings is kept. Stops at <see cref="MaxReadings"/>, with a warning when another reading
    /// follows.
    /// </summary>
    /// <param name="parses">Each complete parse, with its messages from the parser.</param>
    /// <param name="definitions">The definitions, for the validator.</param>
    /// <param name="failure">The message when no parse is complete.</param>
    /// <param name="keeps">Says whether to keep the suggestion of an error. Null gives none.</param>
    /// <param name="forQuery">True when the output is a FHIR query. The validator then refuses a breakdown.</param>
    internal static Interpretation Choose(
        IEnumerable<(SearchRequest Request, IReadOnlyList<Message> Messages, IReadOnlyList<ParsedCriterion> Criteria)> parses,
        FhirDefinitions definitions,
        Func<Message> failure,
        Func<Message, bool>? keeps = null,
        bool forQuery = true)
    {
        var readings = new List<(SearchRequest Request, List<Message> Messages)>();
        var index = new Dictionary<SearchRequest, int>();
        IReadOnlyList<Message>? rejected = null;
        var rejectedErrors = int.MaxValue;
        Message? more = null;
        using var parse = parses.GetEnumerator();
        while (parse.MoveNext())
        {
            var (request, parserMessages, criteria) = parse.Current;
            var problems = Problems(request, criteria, definitions, forQuery);
            var errors = problems.Count(m => m.Severity == Severity.Error);
            if (errors > 0)
            {
                if (errors < rejectedErrors)
                {
                    (rejected, rejectedErrors) = (problems, errors);
                }

                continue;
            }

            // An "or" that cannot be said is the result, also when the text has another reading: that one could be a search for
            // something else (R143).
            if (criteria.FirstOrDefault(c => c.Refused is not null) is { Refused: { } refused, RefusedWithSuggestion: var suggested })
            {
                return Failed(keeps is null ? refused : suggested.FirstOrDefault(keeps) ?? refused);
            }

            var messages = parserMessages.Concat(problems).Distinct(MessageComparer.Instance).ToList();
            if (index.TryGetValue(request, out var i))
            {
                if (Warnings(messages) < Warnings(readings[i].Messages))
                {
                    readings[i] = (request, messages);
                }

                continue;
            }

            index[request] = readings.Count;
            readings.Add((request, messages));
            if (readings.Count == MaxReadings)
            {
                more = MoreReadings(parse, index, definitions, forQuery);
                break;
            }
        }

        if (readings.Count == 0)
        {
            return rejected is not null
                ? new Interpretation(Outcome.Failed, null, [], rejected)
                : Failed(failure());
        }

        if (readings is [var (chosen, its)])
        {
            return new Interpretation(Outcome.Success, chosen, [new RequestReading(string.Empty, chosen, [])], its.AsReadOnly());
        }

        // The messages that every reading has.
        var each = readings.Select(r => r.Messages.Select(RecordGrouping.WithoutQuery).ToHashSet(MessageComparer.Instance)).ToList();
        var shared = readings[0].Messages.Select(RecordGrouping.WithoutQuery).Where(m => each.TrueForAll(e => e.Contains(m))).ToList();
        var inAll = shared.ToHashSet(MessageComparer.Instance);
        var all = readings
            .Select(r => new RequestReading(string.Empty, r.Request, [.. r.Messages.Where(m => !inAll.Contains(RecordGrouping.WithoutQuery(m)))]))
            .ToList();
        if (more is not null && !inAll.Contains(more))
        {
            shared.Add(more);
        }

        return new Interpretation(Outcome.Ambiguous, null, all.AsReadOnly(), shared.AsReadOnly());

        static int Warnings(List<Message> messages) => messages.Count(m => m.Severity == Severity.Warning);
    }

    // A5: the warning that a reading past the last one shown is left out, or null when no other follows. When the look
    // for one reaches the limit of steps, it is not known, and the warning says that there can be more.
    private static Message? MoreReadings(
        IEnumerator<(SearchRequest Request, IReadOnlyList<Message> Messages, IReadOnlyList<ParsedCriterion> Criteria)> parse,
        Dictionary<SearchRequest, int> shown,
        FhirDefinitions definitions,
        bool forQuery)
    {
        string text;
        try
        {
            while (true)
            {
                if (!parse.MoveNext())
                {
                    return null;
                }

                var (request, _, criteria) = parse.Current;
                if (!shown.ContainsKey(request) && !Problems(request, criteria, definitions, forQuery).Exists(m => m.Severity == Severity.Error))
                {
                    text = $"The text has more readings than the {MaxReadings} shown.";
                    break;
                }
            }
        }
        catch (TooComplexException)
        {
            text = $"The text can have more readings than the {MaxReadings} shown.";
        }

        return new Message(Severity.Warning, MessageCodes.MoreReadings, text + " Say more, or put parts in brackets, to leave fewer.", 0, 0, []);
    }

    // The validator's messages, at their places in the text. The conditions in a filter that an "or" gave are checked as the
    // ordinary conditions they are in the text, those that must all match together. ForQuery is true when the output is a
    // FHIR query.
    private static List<Message> Problems(
        SearchRequest request, IReadOnlyList<ParsedCriterion> criteria, FhirDefinitions definitions, bool forQuery)
    {
        var groups = new List<IReadOnlyList<ParsedCriterion>> { criteria };
        if (criteria.Any(c => c.Conditions is not null))
        {
            groups = [[.. criteria.Where(c => c.Conditions is null)], .. criteria.SelectMany(c => c.Conditions?.Groups(around: false) ?? [])];
        }

        return
        [
            .. groups.SelectMany(group => RequestValidator
                .ValidateWithSources(
                    groups.Count == 1 ? request : request with { Criteria = [.. group.Select(c => c.Criterion)] }, definitions, strict: true, forQuery)
                .Select(m => Locate(m.Message, m.Source, group)))
                .Distinct(MessageComparer.Instance),
        ];
    }

    /// <summary>
    /// Gives a validator message the span of the criterion it is about: the name or the value when it is about that
    /// part, else the clause. A message about the whole request, or whose part has no span, keeps 0 and 0.
    /// </summary>
    private static Message Locate(Message message, MessageSource source, IReadOnlyList<ParsedCriterion> criteria)
    {
        if (source.Criterion < 0 || source.Criterion >= criteria.Count)
        {
            return message;
        }

        var parsed = criteria[source.Criterion];
        if (source.Step >= 0)
        {
            return LocateStep(message, parsed, source.Step);
        }

        var (start, length) = source.Part switch
        {
            MessagePart.Name when parsed.NameStart >= 0 => (parsed.NameStart, parsed.NameLength),
            MessagePart.Value when parsed.ValueStart >= 0 => (parsed.ValueStart, parsed.ValueLength),

            // A name inside the text of a filter.
            _ when parsed.Criterion is FilterCriterion && message.Suggestions.Count > 0 && parsed.ValueStart >= 0 => (-1, 0),

            // A suggestion replaces a part, so without that part's span there is no safe position.
            _ when message.Suggestions.Count > 0 => (0, 0),
            _ => (parsed.Start, parsed.Length),
        };
        return start < 0
            ? message with
            {
                Text = $"{message.Text} Names like it: {string.Join(", ", message.Suggestions)}.",
                Start = parsed.ValueStart,
                Length = parsed.ValueLength,
                Suggestions = [],
            }
            : message with { Start = start, Length = length };
    }

    // A message about one link of the path: at the words that name the linked resource, with suggestions that name its
    // type in English. The validator suggests code:Type.
    private static Message LocateStep(Message message, ParsedCriterion parsed, int step)
    {
        var noun = parsed.Noun;
        while (noun.Steps.Count > step + 1 && noun.Parent is { } parent)
        {
            noun = parent;
        }

        return noun.Hint is { } hint && noun.Steps.Count == step + 1
            ? message with
            {
                Start = hint.Start,
                Length = hint.Length,
                Suggestions = [.. message.Suggestions.Select(s => hint.Naming(s[(s.IndexOf(':', StringComparison.Ordinal) + 1)..]))],
            }
            : message with { Start = parsed.Start, Length = parsed.Length, Suggestions = [] };
    }

    private static Interpretation Failed(Message message) => new(Outcome.Failed, null, [], [message]);

    // Messages are equal when their fields and suggestions are equal.
    private sealed class MessageComparer : IEqualityComparer<Message>
    {
        public static readonly MessageComparer Instance = new();

        public bool Equals(Message? x, Message? y) =>
            ReferenceEquals(x, y)
            || (x is not null && y is not null && x with { Suggestions = [] } == y with { Suggestions = [] }
                && x.Suggestions.SequenceEqual(y.Suggestions, StringComparer.Ordinal));

        public int GetHashCode(Message obj) => HashCode.Combine(obj.Severity, obj.Code, obj.Text, obj.Start, obj.Length);
    }
}
