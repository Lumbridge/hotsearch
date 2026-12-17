using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>A criterion with the part of the text that gave it and the noun it belongs to.</summary>
/// <param name="Criterion">The criterion.</param>
/// <param name="Start">The position of the clause in the text.</param>
/// <param name="Length">The length of the clause.</param>
/// <param name="Noun">The noun the criterion belongs to. Criteria from the same noun have the same object.</param>
internal sealed record ParsedCriterion(Criterion Criterion, int Start, int Length, Noun Noun)
{
    /// <summary>The position of the parameter name, or -1 when the clause has none of its own, such as <c>named</c>.</summary>
    public int NameStart { get; init; } = -1;

    /// <summary>The length of the parameter name.</summary>
    public int NameLength { get; init; }

    /// <summary>The position of the value text, without a system name or <c>without a system</c>, or -1.</summary>
    public int ValueStart { get; init; } = -1;

    /// <summary>The length of the value text.</summary>
    public int ValueLength { get; init; }

    /// <summary>The type whose ids the values are, as in <c>for observation 5</c>, or null.</summary>
    public string? LinkType { get; init; }

    /// <summary>
    /// True for a criterion that <c>raw</c> gave, which says exactly what the text wrote: it is never part of a composite, of a
    /// list of values or of a filter (R210). It belongs to the subject, also when it has links of its own.
    /// </summary>
    public bool Raw { get; init; }

    /// <summary>
    /// For a <c>_filter</c> that an <c>or</c> in the text gave, the conditions in it, which are checked as ordinary conditions
    /// are; else null.
    /// </summary>
    public Condition? Conditions { get; init; }

    /// <summary>
    /// The error for an <c>or</c> that <c>_filter</c> cannot say (R143), or null. The criterion is then only a place for the
    /// conditions, and is never in a result.
    /// </summary>
    public Message? Refused { get; init; }

    /// <summary>
    /// The errors to give in place of <see cref="Refused"/> when their suggestion translates: each names one link between two
    /// types that are linked in both directions, or suggests a comma that ends what is said about a linked noun.
    /// </summary>
    public IReadOnlyList<Message> RefusedWithSuggestion { get; init; } = [];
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
    ParameterDefinition Parameter, bool IsAge, Message? OpenNote, QuantityValue? Unit, IReadOnlyList<UnitlessValue> Unitless)
{
    /// <summary>
    /// True when the comparison ended a list of several values joined with <c>or</c>. A comparison with no name after
    /// it, as in <c>after 2000 or before 1950 and after 1940</c>, is then unclear: either <c>and</c> or <c>or</c> can
    /// come first.
    /// </summary>
    public bool AfterOrList { get; init; }
}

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

    /// <summary>The number of items.</summary>
    public int Count { get; } = 1 + (tail?.Count ?? 0);

    /// <summary>The number of items of a chain that can be null.</summary>
    public static int CountOf(Chain<T>? chain) => chain?.Count ?? 0;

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
/// <param name="Noun">The innermost open noun, whose parameters the clauses name. Its parents are open too.</param>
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
    Noun Noun,
    int Nouns,
    Chain<ParsedCriterion>? Criteria,
    Chain<Include>? Includes,
    ResultOptions Options,
    Chain<Message>? Messages,
    int OpenValue)
{
    /// <summary>The types of <see cref="Noun"/>.</summary>
    public IReadOnlyList<string> Types => Noun.Types;

    /// <summary>The last noun that was opened, which can be closed, or null. <c>and an observation</c> is parallel to it.</summary>
    public Noun? LastNoun { get; init; }

    /// <summary>The noun of the last <c>with</c> clause since <see cref="LastNoun"/> was opened, or null.</summary>
    public Noun? With { get; init; }

    /// <summary>
    /// The noun that the last <c>whose</c> is about, while only names after <c>and</c> follow it, as in <c>whose status is
    /// final and code is X</c>; or null.
    /// </summary>
    public Noun? Whose { get; init; }

    /// <summary>The innermost open bracket, or null.</summary>
    public NounGroup? Group { get; init; }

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

    /// <summary>
    /// The values of the clause just read, which <c>or</c>, a comma, <c>nor</c> or <c>and not</c> can add to, or null.
    /// The parser core closes it before another clause, and clears it after any clause that did not start a list.
    /// </summary>
    public ListState? List { get; init; }

    /// <summary>
    /// How the clauses are joined, and the brackets around them, newest first: what <see cref="EitherOr"/> needs to say
    /// which conditions an <c>or</c> joins. Null in a text with no <c>or</c>.
    /// </summary>
    public Chain<Joint>? Joints { get; init; }

    /// <summary>True straight after the bracket of a group of conditions or <c>either</c>: a clause starts as it does after <c>and</c>.</summary>
    public bool AtStart { get; init; }

    /// <summary>
    /// The notes that <c>not</c> also finds resources with no value, with the parameter of each, newest first. A note
    /// is taken out at the end when the request also says <c>with any</c> for that parameter.
    /// </summary>
    public Chain<NotNote>? NotNotes { get; init; }

    /// <summary>True when <see cref="Noun"/> is the subject of a search of all types.</summary>
    public bool AllTypes => Noun.AllTypes;

    /// <summary>
    /// The token after the last include or result option, or 0. A noun after <c>and</c> goes on with its list, so it is
    /// not parallel to a noun before it.
    /// </summary>
    public int OptionEnd { get; init; }

    /// <summary>What the last include brought in, which <c>then including</c> straight after it starts from; or null.</summary>
    public IncludeState? LastInclude { get; init; }

    /// <summary>
    /// An error to give at the end unless a later clause settles it, such as <c>returning the container</c> with no
    /// <c>only contained resources</c>; or null.
    /// </summary>
    public Message? OpenOptionError { get; init; }

    /// <summary>
    /// The error to give when this reading, which ends a list before <c>and</c> or a comma and a word that is also a
    /// list item, is the only one (R127): the word then starts a condition, which the text may not mean. Or null.
    /// </summary>
    public Message? ListCondition { get; init; }

    /// <summary>
    /// The token of the word after <c>or</c> that can be in the list of the option before it, or -1. A true-or-false word
    /// there, as in <c>only name or active</c>, is not a condition: the list goes on with <c>and</c>.
    /// </summary>
    public int OrItemAt { get; init; } = -1;

    /// <summary>
    /// The dates that a sort key with no direction, a date group of a breakdown or the last element after <c>only</c>
    /// names, with the token after it; or null. A date with no name of its own straight after it can be about those
    /// dates (R169). For an element that no parameter searches, such as Observation.issued, the dates are empty, with
    /// the first token of the <c>only</c> clause and the element, and such a date is an error (R175).
    /// </summary>
    public (IReadOnlyList<ParameterDefinition> Dates, int End, int ListStart, string? Element)? NamedDates { get; init; }

    /// <summary>
    /// The measures that words before the subject gave, such as the count of <c>how many</c> or the average of <c>average
    /// value of</c>. Groups after <c>by</c> make them the measures of a breakdown (R233). With no groups, <c>how many</c> is
    /// <c>_summary=count</c>. Another measure is already a breakdown with no groups (R234).
    /// </summary>
    public ValueList<Measure> Measures { get; init; } = [];

    /// <summary>
    /// The first token of the subject, after a leading verb and words such as <c>only</c> or <c>how many</c>. With
    /// adjectives, it is the first of them.
    /// </summary>
    public int SubjectFrom { get; init; }

    /// <summary>A draft for a search on one type.</summary>
    public static Draft ForType(string type) => ForTypes(new TypeScope(type), [type]);

    /// <summary>A draft for a search with a subject of several types, or of any type when there are none.</summary>
    /// <param name="scope">Where the search runs.</param>
    /// <param name="types">The types of the subject.</param>
    /// <param name="all">True for a search of all types.</param>
    public static Draft ForTypes(SearchScope scope, IReadOnlyList<string> types, bool all = false) =>
        new(scope, new Noun(0, types) { AllTypes = all }, 1, null, null, new ResultOptions(), null, -1);

    /// <summary>
    /// The draft with other types for its subject, which must be its innermost noun. The criteria about the subject move
    /// to the new noun object, so that they still have the same one.
    /// </summary>
    public Draft WithSubjectTypes(IReadOnlyList<string> types)
    {
        var before = Noun;
        var subject = new Noun(before.Id, types) { AllTypes = before.AllTypes };
        var all = new List<ParsedCriterion>();
        for (var node = Criteria; node is not null; node = node.Tail)
        {
            all.Add(ReferenceEquals(node.Head.Noun, before) ? node.Head with { Noun = subject } : node.Head);
        }

        Chain<ParsedCriterion>? criteria = null;
        for (var i = all.Count - 1; i >= 0; i--)
        {
            criteria = new(all[i], criteria);
        }

        return this with { Noun = subject, Criteria = criteria, LastNoun = null, With = null, Whose = null, List = null };
    }

    /// <summary>The draft with one more criterion.</summary>
    public Draft Add(ParsedCriterion criterion) => this with { Criteria = new(criterion, Criteria) };

    /// <summary>The draft with one more message.</summary>
    public Draft Add(Message message) => this with { Messages = new(message, Messages) };

    /// <summary>The criteria, in the order of the text.</summary>
    public IReadOnlyList<ParsedCriterion> CriteriaInOrder() => Chain<ParsedCriterion>.InOrder(Criteria);

    /// <summary>
    /// The draft with each condition on one record that is there twice written once. What a filter or the text gives as it is
    /// stays.
    /// </summary>
    public Draft WithConditionsOnce()
    {
        var said = new HashSet<(Noun, Criterion)>();
        var all = CriteriaInOrder();
        var once = all.Where(c => c.Criterion is not ParameterCriterion || said.Add((c.Noun, c.Criterion))).ToList();
        return once.Count == all.Count ? this : this with { Criteria = once.Aggregate((Chain<ParsedCriterion>?)null, (chain, c) => new(c, chain)) };
    }

    /// <summary>The messages, in the order of the text.</summary>
    public IReadOnlyList<Message> MessagesInOrder() => Chain<Message>.InOrder(Messages);

    /// <summary>The request.</summary>
    public SearchRequest ToRequest(FhirVersion version) =>
        new(version, Scope, [.. CriteriaInOrder().Select(c => c.Criterion)], [.. Chain<Include>.InOrder(Includes)], Options);
}

/// <summary>What a list still needs before it ends.</summary>
internal enum ListNeeds
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary><c>or</c> before the last value: after a comma, or after <c>either</c>.</summary>
    Or,

    /// <summary><c>nor</c> (or <c>or</c>) after <c>neither</c>.</summary>
    Nor,
}

/// <summary>How one more value of a list is read: the same way as the first.</summary>
/// <param name="Parameter">The parameter as named, such as the pseudo parameter of <c>value</c>.</param>
/// <param name="Modifier">The modifier of every value, such as exact, or null.</param>
/// <param name="Negated">
/// True after <c>not</c> or <c>neither</c>: each value is its own criterion, with <c>:not</c> on a token and <c>ne</c>
/// on a number, date or quantity.
/// </param>
internal sealed record ItemReader(ParameterDefinition Parameter, Modifier? Modifier, bool Negated)
{
    /// <summary>The identifier system that the name gave, such as for <c>NHS number</c>, or null.</summary>
    public string? IdentifierSystem { get; init; }

    /// <summary>The type that a link names, as in <c>for patient 23</c>, whose ids the values are; or null.</summary>
    public string? LinkType { get; init; }

    /// <summary>What the ids of <see cref="LinkType"/> become.</summary>
    public LinkIds LinkIds { get; init; }

    /// <summary>True for an age, such as <c>aged over 60</c>.</summary>
    public bool IsAge { get; init; }
}

/// <summary>The warning for a clause that is about a noun around the one it follows, or around what an include brings in.</summary>
/// <param name="Code">The code of the warning.</param>
/// <param name="Words">The words that the text quotes, or null for the whole clause.</param>
/// <param name="Text">The text after those words.</param>
/// <param name="AfterComma">True when the clause would be about the same noun after a comma, which the warning suggests.</param>
internal sealed record OuterClause(string Code, string? Words, string Text, bool AfterComma);

/// <summary>
/// The values of the clause just read, as a list that <c>or</c> can add to. The list's criteria are the newest of the
/// draft: one criterion with every value, or one for each value when <see cref="ItemReader.Negated"/>.
/// </summary>
/// <param name="Reader">How a value is read.</param>
/// <param name="Code">The parameter code of the criteria.</param>
/// <param name="ClauseStart">The first token of the clause.</param>
/// <param name="HeadFrom">The first token of the words before the values: the name, or a word such as <c>named</c>.</param>
/// <param name="HeadTo">The first token of the first value, after any <c>is</c> and modifier words.</param>
/// <param name="NameFrom">The first token of the parameter name, or -1.</param>
/// <param name="NameTo">The token after the name.</param>
internal sealed record ListState(ItemReader Reader, string Code, int ClauseStart, int HeadFrom, int HeadTo, int NameFrom, int NameTo)
{
    /// <summary>The number of criteria of the draft before the list's.</summary>
    public int Start { get; init; }

    /// <summary>The number of the draft's newest criteria that are this list's.</summary>
    public int Criteria { get; init; } = 1;

    /// <summary>The number of values.</summary>
    public int Values { get; init; } = 1;

    /// <summary>The token after the last value.</summary>
    public int End { get; init; }

    /// <summary>What the list needs before it ends.</summary>
    public ListNeeds Needs { get; init; }

    /// <summary>
    /// For a clause that can seem to be about the resource it follows, such as <c>named</c> after one that cannot be
    /// searched by that (R173, R189), or a condition after an include (R190): the warning that it is about an outer noun,
    /// which is given when the list ends. Else null.
    /// </summary>
    public OuterClause? Outer { get; init; }

    /// <summary>False for a clause that takes no values, such as <c>without a gender</c>: only a clause can follow <c>or</c>.</summary>
    public bool TakesValues { get; init; } = true;

    /// <summary>True for a comparison with no name after <c>and</c>, as <c>before 1990</c> in <c>after 1980 and before 1990</c>.</summary>
    public bool Repeated { get; init; }

    /// <summary>
    /// True after <c>or not</c> and a value, as in <c>male or not female</c>: whether one more value after <c>or</c> is
    /// also negated is unclear.
    /// </summary>
    public bool AfterOrNot { get; init; }

    /// <summary>True when a number before this one, joined with <c>or</c>, has no unit, so a unit after it is unclear.</summary>
    public bool UnitlessBefore { get; init; }

    /// <summary>True when a value is a range, such as <c>between 4 and 6</c>, which one value of a list cannot be.</summary>
    public bool Range { get; init; }

    /// <summary>The comparison words of the last value, such as <c>after</c>, or null.</summary>
    public string? Compared { get; init; }

    /// <summary>The code system that was named, which the codes after it with none share; or null.</summary>
    public CodeSystemName? System { get; init; }

    /// <summary>
    /// True when the last system was written in a value, such as <c>http://loinc.org|1234-5</c>: it is that value's own,
    /// so the codes after it with none have no system (R99).
    /// </summary>
    public bool Written { get; init; }

    /// <summary>The first and next token of the codes with no system after a written system, for one note; or null.</summary>
    public (int From, int To)? NotShared { get; init; }

    /// <summary>Whether <c>without a system</c> covers the other codes of the list (R101).</summary>
    public NoSystemShare NoSystem { get; init; }

    /// <summary>The parts that a value of this list has: a system, a unit, a type.</summary>
    public Parts Had { get; init; }

    /// <summary>
    /// The parts that a value had before the condition was said again, as in <c>code LOINC 1234-5 or code 5678-9</c>: they
    /// are not shared (R108).
    /// </summary>
    public Parts Earlier { get; init; }

    /// <summary>The first and next token of the ids with no type when one had it before the condition was said again, or null.</summary>
    public (int From, int To)? TypeNotShared { get; init; }

    /// <summary>The resource type that was named, which the ids after it with none share; or null.</summary>
    public string? Type { get; init; }

    /// <summary>The last quantity with a unit, whose unit the numbers after it with none share; or null.</summary>
    public QuantityValue? Unit { get; init; }

    /// <summary>
    /// The numbers with no unit since the last unit, or null. They take the unit after them, or the one before them in
    /// <see cref="Unit"/> (R100).
    /// </summary>
    public UnitRun? Unitless { get; init; }
}

/// <summary>The parts that values of a list can share.</summary>
[Flags]
internal enum Parts
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>A code system.</summary>
    System = 1,

    /// <summary>A unit.</summary>
    Unit = 2,

    /// <summary>A resource type.</summary>
    Type = 4,
}

/// <summary>Numbers of a list with no unit, one after another.</summary>
/// <param name="Index">The index of the first, among the list's values, oldest first.</param>
/// <param name="From">Its first token.</param>
/// <param name="To">The token after the last.</param>
internal sealed record UnitRun(int Index, int From, int To);

/// <summary>Whether <c>without a system</c> on one code of a list covers its other codes (R101).</summary>
internal enum NoSystemShare
{
    /// <summary>No code was given without a system.</summary>
    None,

    /// <summary>The first value was given without a system, and no code with no system has followed yet.</summary>
    Pending,

    /// <summary>Every code of the list with no system is without a system.</summary>
    Shared,

    /// <summary>Only the codes that say so are without a system.</summary>
    NotShared,
}

/// <summary>A code system as the text named it.</summary>
/// <param name="Url">The system URL.</param>
/// <param name="Name">The name as written, such as LOINC.</param>
internal sealed record CodeSystemName(string Url, string Name);

/// <summary>What joins a clause to the one before it, or a bracket.</summary>
internal enum JointKind
{
    /// <summary>Nothing: <c>patients named Smith born after 1980</c>.</summary>
    None,

    /// <summary><c>and</c>.</summary>
    And,

    /// <summary>A comma.</summary>
    Comma,

    /// <summary>A comma and <c>and</c>.</summary>
    CommaAnd,

    /// <summary><c>or</c>.</summary>
    Or,

    /// <summary>A comma and <c>or</c>.</summary>
    CommaOr,

    /// <summary>An opening bracket.</summary>
    Open,

    /// <summary>A closing bracket.</summary>
    Close,

    /// <summary><c>either</c> before a clause.</summary>
    Either,

    /// <summary>
    /// The clause at this place is a result option or an include: it is about the whole search, and never part of an <c>or</c>
    /// (R186). It has the joint of any clause too.
    /// </summary>
    Search,
}

/// <summary>What joins a clause to the one before it, or a bracket, at its place in the text.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="At">
/// The token of <c>and</c>, <c>or</c>, the comma, the bracket or <c>either</c>; with nothing between the clauses, the first
/// token of the clause. <c>or</c> after a comma is at <c>or</c>.
/// </param>
internal sealed record Joint(JointKind Kind, int At)
{
    /// <summary>For <c>or</c> and the subject said again, as in <c>or patients</c>, the token after that noun; else -1 (R185).</summary>
    public int SubjectTo { get; init; } = -1;

    /// <summary>For a result option or an include, the token after it; else -1.</summary>
    public int SearchTo { get; init; } = -1;

    /// <summary>
    /// True when a clause straight after that noun can also be about the side before, as in <c>female patients or male
    /// patients born after 1980</c>; else it is about its own side only.
    /// </summary>
    public bool AboutBoth { get; init; }
}

/// <summary>A note to give at the end that <c>not</c> also finds resources with no value.</summary>
/// <param name="From">The first token of the clause.</param>
/// <param name="To">The token after it.</param>
/// <param name="Name">The parameter name as written, for the suggestion.</param>
/// <param name="Code">The parameter, whose <c>:missing=false</c> takes the note away.</param>
/// <param name="Noun">The noun that the clause is about. Only a criterion about the same noun takes the note away.</param>
internal sealed record NotNote(int From, int To, string Name, string Code, Noun Noun);
