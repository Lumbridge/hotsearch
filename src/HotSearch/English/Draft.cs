using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>A criterion with the part of the text that gave it and the noun it belongs to.</summary>
/// <param name="Criterion">The criterion.</param>
/// <param name="Start">The position of the clause in the text.</param>
/// <param name="Length">The length of the clause.</param>
/// <param name="Noun">The id of the noun the criterion belongs to. The subject is <see cref="Draft.SubjectNoun"/>.</param>
internal sealed record ParsedCriterion(Criterion Criterion, int Start, int Length, int Noun)
{
    /// <summary>The position of the parameter name, or -1 when the clause has none of its own, such as <c>named</c>.</summary>
    public int NameStart { get; init; } = -1;

    /// <summary>The length of the parameter name.</summary>
    public int NameLength { get; init; }

    /// <summary>The position of the value text, without a system name or <c>without a system</c>, or -1.</summary>
    public int ValueStart { get; init; } = -1;

    /// <summary>The length of the value text.</summary>
    public int ValueLength { get; init; }
}

/// <summary>How a comparison clause compared, so that a comparison with no name after it can repeat it.</summary>
/// <param name="Parameter">The parameter, such as birthdate or value-quantity.</param>
/// <param name="IsAge">True for an age, such as <c>aged over 18</c>, which a repeat also reads as an age.</param>
/// <param name="OpenNote">
/// The note that a period such as <c>in the last 7 days</c> also matches later dates, while it is the newest message;
/// an upper limit by today that repeats the parameter takes it away.
/// </param>
/// <param name="Unit">The quantity of the clause when it has a unit, whose unit a repeat with no unit shares.</param>
/// <param name="Unitless">
/// The numbers with no unit of this comparison and the repeats straight before it, newest last, which a repeat with a
/// unit gives its unit to. Their criteria are the newest criteria of the draft.
/// </param>
internal sealed record LastComparison(
    ParameterDefinition Parameter, bool IsAge, Message? OpenNote, QuantityValue? Unit, IReadOnlyList<UnitlessValue> Unitless);

/// <summary>A value of a comparison that is a number with no unit.</summary>
/// <param name="From">The first token of the value.</param>
/// <param name="To">The token after the value.</param>
/// <param name="Criteria">The number of criteria it gave: two for <c>between</c>.</param>
internal sealed record UnitlessValue(int From, int To, int Criteria);

/// <summary>An immutable list that shares its tail, so each parse adds an item without a copy. Newest first.</summary>
/// <typeparam name="T">The item type.</typeparam>
internal sealed class Chain<T>(T head, Chain<T>? tail)
{
    public T Head { get; } = head;

    public Chain<T>? Tail { get; } = tail;

    /// <summary>The items, oldest first.</summary>
    public static List<T> InOrder(Chain<T>? chain)
    {
        var items = new List<T>();
        for (var node = chain; node is not null; node = node.Tail)
        {
            items.Add(node.Head);
        }

        items.Reverse();
        return items;
    }
}

/// <summary>A request as far as the parser has read it. A clause parser returns a new draft; drafts do not change.</summary>
/// <param name="Scope">Where the search runs.</param>
/// <param name="Types">The types of the subject, whose parameters the clauses name.</param>
/// <param name="Noun">The id of the noun that clauses now belong to.</param>
/// <param name="Nouns">The number of noun ids given out, so the next noun's id.</param>
/// <param name="Criteria">The criteria, newest first.</param>
/// <param name="Includes">The includes, newest first.</param>
/// <param name="Options">The result options.</param>
/// <param name="Messages">The warnings and notes of the parse, newest first.</param>
/// <param name="OpenValue">
/// The token index of an unquoted one-word value that ends the last clause, or -1. A word that cannot be read after it
/// gets a suggestion to quote both.
/// </param>
internal sealed record Draft(
    SearchScope Scope,
    IReadOnlyList<string> Types,
    int Noun,
    int Nouns,
    Chain<ParsedCriterion>? Criteria,
    Chain<Include>? Includes,
    ResultOptions Options,
    Chain<Message>? Messages,
    int OpenValue)
{
    /// <summary>The noun id of the subject.</summary>
    public const int SubjectNoun = 0;

    /// <summary>
    /// The order of day and month that dates such as 01/02/1980 use, once a date has settled it. Every such date of
    /// one request uses one order.
    /// </summary>
    public DateOrder DateOrder { get; init; }

    /// <summary>
    /// The comparison of the clause just read, or null. A comparison with no parameter name straight after it, such
    /// as the second half of <c>born after 1980 and before 1990</c>, repeats its parameter. Any other clause clears it.
    /// </summary>
    public LastComparison? LastComparison { get; init; }

    /// <summary>A draft for a search on one type.</summary>
    public static Draft ForType(string type) =>
        new(new TypeScope(type), [type], SubjectNoun, SubjectNoun + 1, null, null, new ResultOptions(), null, -1);

    /// <summary>The draft with one more criterion.</summary>
    public Draft Add(ParsedCriterion criterion) => this with { Criteria = new(criterion, Criteria) };

    /// <summary>The draft with one more message.</summary>
    public Draft Add(Message message) => this with { Messages = new(message, Messages) };

    /// <summary>The criteria, in the order of the text.</summary>
    public IReadOnlyList<ParsedCriterion> CriteriaInOrder() => Chain<ParsedCriterion>.InOrder(Criteria);

    /// <summary>The messages, in the order of the text.</summary>
    public IReadOnlyList<Message> MessagesInOrder() => Chain<Message>.InOrder(Messages);

    /// <summary>The request.</summary>
    public SearchRequest ToRequest(FhirVersion version) =>
        new(version, Scope, [.. CriteriaInOrder().Select(c => c.Criterion)], [.. Chain<Include>.InOrder(Includes)], Options);
}
