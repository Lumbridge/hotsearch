namespace HotSearch.English;

/// <summary>The parser did more steps than <see cref="EnglishParser.StepLimit"/>.</summary>
internal sealed class TooComplexException : Exception
{
    public TooComplexException()
        : base("The text has too many possible readings.")
    {
    }

    public TooComplexException(string message)
        : base(message)
    {
    }

    public TooComplexException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Reads English into drafts of a request: a subject, then clauses in any order. Every parser returns all its results,
/// not the first, as <c>(value, next position)</c>; <see cref="Parse"/> gives each draft that reads the whole text.
/// One instance reads one text, on one thread.
/// </summary>
/// <remarks>
/// A clause family is a method with the <see cref="ClauseParser"/> signature in its own partial file, listed in
/// <see cref="_clauses"/> when it is about one noun, or in <see cref="_wholeClauses"/> when it is about the whole
/// request or chooses its noun itself. A parser that cannot read the text calls <see cref="Fail"/>; the message from
/// the furthest position is the one the caller sees.
/// </remarks>
internal sealed partial class EnglishParser
{
    /// <summary>The most steps for one text. Past it, <see cref="Parse"/> throws <see cref="TooComplexException"/>.</summary>
    public const int StepLimit = 100_000;

    // A message about a token that the parser expected to be something else.
    private const int General = 0;

    // A message that says what is wrong, such as a misspelt name.
    private const int Specific = 1;

    // A message about how clauses or values are joined, such as "or" between different parameters, which is the
    // reason the text cannot be read even where another message is also true.
    private const int Decisive = 2;

    private readonly Vocabulary _vocabulary;
    private readonly string _text;
    private readonly IReadOnlyList<Token> _tokens;
    private readonly ClauseParser[] _clauses;
    private readonly ClauseParser[] _wholeClauses;
    private readonly DateTimeOffset _now;
    private readonly DateOnly _today;
    private int _steps;
    private (int Position, int Priority, Message Message)? _failure;

    /// <param name="vocabulary">The words of the translator.</param>
    /// <param name="text">The original text.</param>
    /// <param name="tokens">The tokens of the text, at least one.</param>
    /// <param name="now">The time now, in the caller's time zone, for dates such as today and ages.</param>
    public EnglishParser(Vocabulary vocabulary, string text, IReadOnlyList<Token> tokens, DateTimeOffset now)
    {
        _vocabulary = vocabulary;
        _text = Tokenizer.Normalise(text);
        _tokens = tokens;
        _now = now;
        _today = DateOnly.FromDateTime(now.DateTime);

        // The clause families that run once, with every open noun still open. Includes, result options, the groups of a
        // breakdown and its top N are about the subject (R75). After a breakdown an include or a result option is an error
        // (R233).
        ClauseParser includes = (draft, position, afterConnector) => NotAfterBreakdown(IncludeClause, draft, position, afterConnector);
        ClauseParser options = (draft, position, afterConnector) => NotAfterBreakdown(OptionClause, draft, position, afterConnector);
        _wholeClauses =
        [
            AndNounClause, ScopeClause, (draft, position, afterConnector) => NotAfterBreakdown(PassThroughClause, draft, position, afterConnector),
            (draft, position, afterConnector) => OfSubject(includes, draft, position, afterConnector),
            (draft, position, afterConnector) => OfSubject(options, draft, position, afterConnector),
            .. If("by", (draft, position, afterConnector) => OfSubject(BreakdownClause, draft, position, afterConnector)),
            .. If("top", (draft, position, afterConnector) => OfSubject(TopClause, draft, position, afterConnector)),
            .. If("matching", MatchingFilterClause), .. If("either", EitherClause),
        ];

        // The clause families about one noun, which run for each open noun. A later task adds its parser here.
        // Comparisons come first, so that at a tie their message about a comparison word wins over "not a parameter".
        _clauses = [ComparisonClause, SimpleClause, MissingClause, WhoseClause, LinkClause, CommonClause, NearClause, BooleanClause,
            .. tokens.Any(StartsEveryday) ? (ClauseParser[])[EverydayClause] : [], .. If("(", BracketClause)];
        _hasOr = tokens.Any(t => t.Is("or"));

        // A clause family that always starts with one word, when the text has that word.
        ClauseParser[] If(string word, ClauseParser parser) => tokens.Any(t => t.Is(word)) ? [parser] : [];
    }

    /// <summary>Reads one clause at a position, with every reading.</summary>
    /// <param name="draft">The draft so far.</param>
    /// <param name="position">The token index where the clause starts.</param>
    /// <param name="afterConnector">True after <c>and</c> or a comma, where a clause can start with a parameter name.</param>
    private delegate IEnumerable<(Draft Draft, int Next)> ClauseParser(Draft draft, int position, bool afterConnector);

    /// <summary>The steps so far. A parser that may take fewer than <see cref="StepLimit"/> starts with the others.</summary>
    public int Steps
    {
        get => _steps;
        set => _steps = value;
    }

    /// <summary>
    /// Each draft that reads the whole text, depth first. The work is limited by <see cref="StepLimit"/>; the stack does
    /// not grow with the length of the text.
    /// </summary>
    /// <exception cref="TooComplexException">The parse took too many steps.</exception>
    public IEnumerable<Draft> Parse()
    {
        var pending = new Stack<(Draft Draft, int Position, bool First)>();
        var subjects = Subjects();
        for (var i = subjects.Count - 1; i >= 0; i--)
        {
            pending.Push((subjects[i].Draft, subjects[i].Next, true));
        }

        var results = new List<(Draft Draft, int Next)>();
        while (pending.Count > 0)
        {
            Step();
            var (draft, position, first) = pending.Pop();
            if (position == _tokens.Count)
            {
                foreach (var complete in Complete(draft).Where(CompleteOptions))
                {
                    yield return complete;
                }

                continue;
            }

            results.Clear();

            // Straight after "(" or "either", a clause starts as it does after "and".
            if (draft.AtStart)
            {
                _atStart = true;
                Clauses(draft with { AtStart = false }, position, true, results);
                _atStart = false;
                PushAll(pending, results);
                continue;
            }

            if (first)
            {
                SubjectAfterSubject(draft, position, results);
            }

            if (!first && draft.List is null && (IsWord(position, "or") || (IsWord(position, ",") && IsWord(position + 1, "or"))))
            {
                draft = draft with { List = NoValues(position) };
            }

            // A list goes on with "or", "nor", a comma or "and not"; any other clause closes it first. After "or" or
            // "nor" only the list can go on.
            var listGoesOn = false;
            if (!first && draft.List is not null)
            {
                listGoesOn = ListClause(draft, position, results);
            }

            var closed = first || listGoesOn ? draft : Close(draft, position);
            if (closed is null || listGoesOn)
            {
                PushAll(pending, results);
                continue;
            }

            if (CloseBracket(closed, position, results))
            {
                PushAll(pending, results);
                continue;
            }

            var before = results.Count;
            Clauses(closed, position, false, results);
            Joined(results, before, JointKind.None, position);

            // Straight after the subject only a comma joins: "patients, summary only".
            if ((!first || _tokens[position].Is(",")) && Connector(position) is { } next)
            {
                if (next == _tokens.Count)
                {
                    Fail(next, Specific, Error(MessageCodes.Incomplete, "A clause should follow.", position, next));
                }
                else
                {
                    before = results.Count;
                    ConnectedClauses(closed, position, next, results);
                    Joined(results, before, KindOf(position), position);
                }
            }

            PushAll(pending, results);
        }
    }

    private static void PushAll(Stack<(Draft Draft, int Position, bool First)> pending, List<(Draft Draft, int Next)> results)
    {
        for (var i = results.Count - 1; i >= 0; i--)
        {
            pending.Push((results[i].Draft, results[i].Next, false));
        }
    }

    /// <summary>The message from the furthest position that the parse reached.</summary>
    public Message Failure() =>
        _failure?.Message ?? new Message(Severity.Error, MessageCodes.UnknownWord, "The text cannot be read.", 0, 0, []);

    private void Clauses(Draft draft, int position, bool afterConnector, List<(Draft Draft, int Next)> results)
    {
        var token = _tokens[position];
        Fail(position, General, Error(
            MessageCodes.UnknownWord,
            $"\"{token.Text}\" cannot be read here."
            + (token.Is("(") ? " Brackets go around conditions, as in \"with (gender male or language FR)\", or a linked resource and what is said about it, as in \"for (patients named Smith)\"." : string.Empty),
            position,
            position + 1));
        if (!afterConnector && draft.OpenValue == position - 1 && IsPlainWord(position) && !Vocabulary.IsClauseStart(token.Text))
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownWord,
                $"\"{token.Text}\" cannot be read here. If it is part of the value before it, put both in quotes.",
                position - 1,
                position + 1,
                [Quote(position - 1, position + 1)]));
        }

        if (!afterConnector && draft.Noun.Parent is not null && position == draft.Noun.To && IsPlainWord(position))
        {
            ValueAfterNoun(draft.Noun, position);
        }

        EachNoun(draft, position, afterConnector, results);
    }

    // The results of one clause family at a position.
    private void Read(ClauseParser parser, Draft draft, int position, bool afterConnector, List<(Draft Draft, int Next)> results)
    {
        Step();
        foreach (var result in parser(draft, position, afterConnector))
        {
            Step();
            if (result.Next <= position)
            {
                throw new InvalidOperationException("A clause parser must read at least one token.");
            }

            // Only a comparison clause keeps a comparison to repeat, and only a clause with values starts a list; any
            // other clause clears them. Every clause ends a "whose" before it, unless EachNoun keeps it.
            var read = result.Draft;
            if (read.Whose is not null)
            {
                read = read with { Whose = null };
            }

            if (read.LastComparison is not null && ReferenceEquals(read.LastComparison, draft.LastComparison))
            {
                read = read with { LastComparison = null };
            }

            if (read.List is not null && ReferenceEquals(read.List, draft.List))
            {
                read = read with { List = null };
            }

            results.Add((read, result.Next));
        }
    }

    // "and", a comma, or a comma and "and": the position after it, or null.
    private int? Connector(int position)
    {
        if (_tokens[position].Is("and"))
        {
            return position + 1;
        }

        if (!_tokens[position].Is(","))
        {
            return null;
        }

        return position + 1 < _tokens.Count && _tokens[position + 1].Is("and") ? position + 2 : position + 1;
    }

    // The subject: an optional leading verb, then a resource type.
    private List<(Draft Draft, int Next)> Subjects()
    {
        var starts = new List<int> { 0 };

        // "all patients", "the patients named Smith" (R253).
        var filler = 0;
        while (IsWord(filler, "all") || IsWord(filler, "the"))
        {
            filler++;
        }

        if (filler > 0)
        {
            starts.Add(filler);
        }

        foreach (var (_, afterVerb) in Vocabulary.Verbs.Match(_tokens, 0))
        {
            var next = afterVerb;
            while (Vocabulary.VerbFillers.Match(_tokens, next).Any())
            {
                next++;
            }

            starts.Add(next);
        }

        var wordsAtStart = starts.Count > 1;
        var subjects = new List<(Draft, int)>();
        foreach (var start in starts)
        {
            // One type or several, with any adjectives, or every type (EnglishParser.Scopes.cs).
            var found = SubjectsAt(start);
            subjects.AddRange(found);
            if (found.Count == 0 && !(start == 0 && wordsAtStart))
            {
                UnknownSubject(start);
            }

            // Options before the type: "first 10 patients", "how many patients".
            subjects.AddRange(LeadingSubjects(start));
        }

        return subjects;
    }

    private void UnknownSubject(int position)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.Incomplete, "Say what to find, such as patients.", position - 1, position));
            return;
        }

        if (NearType(position))
        {
            return;
        }

        var token = _tokens[position];
        if (_vocabulary.Resources.Match(_tokens, position + 1).Any())
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownWord,
                $"\"{token.Text}\" cannot be read. Words that describe a resource are not turned into codes: give a parameter and a code, such as \"with code SNOMED 123\".",
                position,
                position + 1));
            return;
        }

        // A misspelt name can have several words, such as "diagnostc reports".
        var (end, suggestions) = (position + 1, (IReadOnlyList<string>)[]);
        for (var to = position + 1; to <= Math.Min(position + 3, _tokens.Count) && IsPlainWord(to - 1); to++)
        {
            var found = _vocabulary.Resources.Suggest(Original(position, to));
            if (found.Count > 0)
            {
                (end, suggestions) = (to, found);
                break;
            }
        }

        Fail(position, Specific, Error(
            MessageCodes.UnknownResource,
            $"\"{Original(position, end)}\" is not a resource type. Start with what to find, such as patients or observations.",
            position,
            end,
            suggestions));
    }

    // "doctors": a word near a type, which is never read as it (R252), and not a part of a longer name. True after
    // recording the error that suggests the type.
    private bool NearType(int position)
    {
        if (_vocabulary.Resources.Near(_tokens, position) is not var (suggestions, next) || !(EndsClause(next) || DescribesStraight(next)))
        {
            return false;
        }

        Fail(position, Specific, Error(
            MessageCodes.UnknownResource,
            $"\"{Original(position, next)}\" is not a resource type. The nearest is {string.Join(" or ", suggestions)}, which can be more or less than you mean.",
            position,
            next,
            suggestions));
        return true;
    }

    /// <summary>Counts one step of work.</summary>
    /// <exception cref="TooComplexException">The count passed <see cref="StepLimit"/>.</exception>
    private void Step()
    {
        if (++_steps > StepLimit)
        {
            throw new TooComplexException();
        }
    }

    /// <summary>
    /// Keeps the message if its position is the furthest so far, or if it is at the furthest position with a higher
    /// priority.
    /// </summary>
    private void Fail(int position, int priority, Message message)
    {
        if (Keeps(position, priority))
        {
            _failure = (position, priority, message);
        }
    }

    /// <summary>True when <see cref="Fail"/> would keep a message, so one that costs a lot to make need not be made.</summary>
    private bool Keeps(int position, int priority) =>
        _failure is not { } current || position > current.Position
        || (position == current.Position && priority > current.Priority);

    /// <summary>An error about the tokens from <paramref name="from"/> up to, not including, <paramref name="to"/>.</summary>
    private Message Error(string code, string text, int from, int to, IReadOnlyList<string>? suggestions = null) =>
        Message(Severity.Error, code, text, from, to, suggestions);

    private Message Message(Severity severity, string code, string text, int from, int to, IReadOnlyList<string>? suggestions = null)
    {
        var start = _tokens[from].Start;
        return new Message(severity, code, text, start, _tokens[to - 1].End - start, suggestions ?? []);
    }

    /// <summary>The text of the tokens, as written, between quotes.</summary>
    private string Quote(int from, int to) =>
        "\"" + Original(from, to).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    // The word as a value after a name such as "named": in quotes when it would be read as a keyword there.
    private string AsValue(int position) =>
        !_tokens[position].Quoted
        && (ModifierWords.Match(_tokens, position).Any() || IsWord(position, "either") || IsWord(position, "neither"))
            ? Quote(position, position + 1)
            : Original(position, position + 1);

    /// <summary>The text from the start of one token to the end of another, with plain characters.</summary>
    private string Original(int from, int to) => _text[_tokens[from].Start.._tokens[to - 1].End];

    private bool IsWord(int position, string word) => position < _tokens.Count && _tokens[position].Is(word);

    /// <summary>True for an unquoted word that can be a value: not a keyword, a bracket or a comma.</summary>
    private bool IsPlainWord(int position) =>
        position < _tokens.Count && !_tokens[position].Quoted && !_tokens[position].IsPunctuation
        && !Vocabulary.IsReserved(_tokens[position].Text);
}
