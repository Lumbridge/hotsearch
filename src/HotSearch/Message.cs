namespace HotSearch;

/// <summary>How serious a message is.</summary>
public enum Severity
{
    /// <summary>Information. The result is still what was asked.</summary>
    Note,

    /// <summary>The result can be different from what was meant, or a server can reject it.</summary>
    Warning,

    /// <summary>The input is not valid. The part with the error is not used, or the result is not given.</summary>
    Error,
}

/// <summary>A problem or a note about the input.</summary>
/// <param name="Severity">How serious the message is.</param>
/// <param name="Code">A kebab-case id, one of the <see cref="MessageCodes"/>.</param>
/// <param name="Text">The message for people. The wording can change.</param>
/// <param name="Start">The position in the input of the part that the message is about.</param>
/// <param name="Length">The length of that part. 0 with a <paramref name="Start"/> of 0 means the whole input.</param>
/// <param name="Suggestions">Replacement text that could be meant, best first. Empty when there is none.</param>
public sealed record Message(Severity Severity, string Code, string Text, int Start, int Length, IReadOnlyList<string> Suggestions);

/// <summary>The codes of <see cref="Message"/>. They can change until version 1.0.</summary>
public static class MessageCodes
{
    /// <summary>Error: the path is a read of one resource, such as <c>Patient/23</c>, not a search.</summary>
    public const string NotASearch = "not-a-search";

    /// <summary>Error: a resource type that the version does not define.</summary>
    public const string UnknownResource = "unknown-resource";

    /// <summary>Error: a compartment type that is not a compartment.</summary>
    public const string NotACompartment = "not-a-compartment";

    /// <summary>Error: the compartment cannot contain the resource type.</summary>
    public const string NotInCompartment = "not-in-compartment";

    /// <summary>Error: a compartment id or reference id that is not a valid FHIR id.</summary>
    public const string BadId = "bad-id";

    /// <summary>Error: <c>_type</c> on a search that already names a type in its path.</summary>
    public const string TypeWithScope = "type-with-scope";

    /// <summary>
    /// A parameter, or a type in a parameter name, that the version does not define. A warning in a query, which is
    /// then passed through; an error in English.
    /// </summary>
    public const string UnknownParameter = "unknown-parameter";

    /// <summary>
    /// A parameter or option that another FHIR version has. A warning for a search parameter, which is then passed
    /// through as it is; an error for a result option, a scope or an include wildcard.
    /// </summary>
    public const string NotInVersion = "not-in-version";

    /// <summary>Error: a parameter name that cannot be read, such as <c>_has:Observation</c>.</summary>
    public const string BadName = "bad-name";

    /// <summary>Error: a modifier that FHIR does not define.</summary>
    public const string UnknownModifier = "unknown-modifier";

    /// <summary>Error: a modifier that the parameter type does not allow.</summary>
    public const string ModifierNotAllowed = "modifier-not-allowed";

    /// <summary>Error: a prefix on a parameter that is not a number, date or quantity.</summary>
    public const string PrefixNotAllowed = "prefix-not-allowed";

    /// <summary>Error: a system on a token whose element has no system, such as a ContactPoint.</summary>
    public const string PipeNotAllowed = "pipe-not-allowed";

    /// <summary>Error: a code that is not in the fixed list of codes of the element.</summary>
    public const string UnknownCode = "unknown-code";

    /// <summary>Warning: <c>:not</c> with several values, which matches almost everything.</summary>
    public const string NotWithList = "not-with-list";

    /// <summary>Error: a value that the parameter or modifier cannot take.</summary>
    public const string BadValue = "bad-value";

    /// <summary>Error: a date that is not in a FHIR date form, or is not a real date.</summary>
    public const string BadDate = "bad-date";

    /// <summary>Error: a number that is not a decimal number.</summary>
    public const string BadNumber = "bad-number";

    /// <summary>Error: a composite value with the wrong number of parts.</summary>
    public const string BadComposite = "bad-composite";

    /// <summary>Error: a <c>near</c> value with coordinates or a distance that are not valid.</summary>
    public const string BadNear = "bad-near";

    /// <summary>Error: <c>:above</c> or <c>:below</c> on a URN.</summary>
    public const string UrnNotAllowed = "urn-not-allowed";

    /// <summary>
    /// Warning: a chain with no type, where several target types have the next parameter. An error in English when the
    /// type has to be known, because the types read the value differently or have different links.
    /// </summary>
    public const string ChainTargetUnclear = "chain-target-unclear";

    /// <summary>Error: a chain through <c>:identifier</c>, which does not refer to a resource.</summary>
    public const string ChainThroughIdentifier = "chain-through-identifier";

    /// <summary>Error: a chain through a parameter that is not a reference.</summary>
    public const string ChainNeedsReference = "chain-needs-reference";

    /// <summary>
    /// A type that the reference parameter cannot refer to. An error on a chain or an include; a warning on a
    /// reference value.
    /// </summary>
    public const string NotATarget = "not-a-target";

    /// <summary>
    /// Error: a <c>_has</c> whose reference parameter cannot refer to the type before it; in English, two types with no
    /// link, or a <c>via</c> that is not a link between them.
    /// </summary>
    public const string NoLink = "no-link";

    /// <summary>
    /// Warning: a <c>_has</c> after a chain, such as <c>patient._has:Encounter:patient:status</c>, in STU3 or R4. Only R5
    /// describes that form, so a server may refuse it. One for each request.
    /// </summary>
    public const string HasAfterChain = "has-after-chain";

    /// <summary>Warning: <c>:missing=true</c> and a value for the same parameter, which together match nothing.</summary>
    public const string MissingWithValue = "missing-with-value";

    /// <summary>Error: an include of a parameter that is not a reference.</summary>
    public const string IncludeNeedsReference = "include-needs-reference";

    /// <summary>
    /// Warning: an <c>_include</c> without <c>:iterate</c> from a type that the search does not find, such as
    /// <c>Condition?_include=Observation:patient</c>, which includes nothing.
    /// </summary>
    public const string IncludeOfOtherType = "include-of-other-type";

    /// <summary>Error: an include with <c>_summary=text</c>.</summary>
    public const string IncludeWithSummaryText = "include-with-summary-text";

    /// <summary>
    /// Warning: an include with <c>_summary=count</c>, as in <c>how many patients including their observations</c>. A count
    /// returns no resources, so the include brings in nothing.
    /// </summary>
    public const string IncludeWithCount = "include-with-count";

    /// <summary>Error: more than one <c>_query</c>.</summary>
    public const string OneQueryOnly = "one-query-only";

    /// <summary>Error: a parameter, or a link, that not every type of the search has.</summary>
    public const string NotSharedByTypes = "not-shared-by-types";

    /// <summary>Error: a result option that is given more than once.</summary>
    public const string RepeatedOption = "repeated-option";

    /// <summary>Error: a result option with a value that it cannot take.</summary>
    public const string BadOptionValue = "bad-option-value";

    /// <summary>Error: an <c>_elements</c> name that is not an element of the type.</summary>
    public const string UnknownElement = "unknown-element";

    /// <summary>Warning: a percent sign that is not followed by two hex digits, or bytes that are not UTF-8.</summary>
    public const string BadEncoding = "bad-encoding";

    /// <summary>Note: the query ends with a fragment after <c>#</c>, which is never sent to a server, so it is left out.</summary>
    public const string FragmentLeftOut = "fragment-left-out";

    /// <summary>Note: an empty value, which FHIR ignores, so it is left out.</summary>
    public const string EmptyValue = "empty-value";

    /// <summary>Error: the text is empty or blank.</summary>
    public const string EmptyRequest = "empty-request";

    /// <summary>Error: a quote that opens a value and has no closing quote.</summary>
    public const string UnclosedQuote = "unclosed-quote";

    /// <summary>Error: a word that cannot be read where it is.</summary>
    public const string UnknownWord = "unknown-word";

    /// <summary>Error: the text ends before a phrase is complete, such as after <c>with</c> or <c>and</c>.</summary>
    public const string Incomplete = "incomplete";

    /// <summary>
    /// Error: a phrase that needs a value has none: the text ends, or a keyword or a bracket comes next. For a keyword,
    /// the suggestion puts it in quotes.
    /// </summary>
    public const string MissingValue = "missing-value";

    /// <summary>Warning: a plain word given as a code, such as <c>code headache</c>. The suggestion searches the text of the code.</summary>
    public const string WordUsedAsCode = "word-used-as-code";

    /// <summary>
    /// Warning: a plain word after <c>value</c>, as in <c>observations with value positive</c>, which is searched as text
    /// with value-string, where the type also has a coded value, value-concept, whose codes the text does not search. The
    /// suggestion names the coded one, as in <c>value concept positive</c>.
    /// </summary>
    public const string ValueAsText = "value-as-text";

    /// <summary>Warning: a name given as an id, such as <c>for patient Smith</c>. The suggestion searches by name.</summary>
    public const string WordUsedAsId = "word-used-as-id";

    /// <summary>
    /// Warning: a parameter name of several words whose later word has a capital that the first does not, as in
    /// <c>address State Street</c>, which is read as address-state. The capital can begin the value of a shorter name:
    /// the suggestion puts the value in quotes after it, as in <c>address "State Street"</c>.
    /// </summary>
    public const string NameOrValue = "name-or-value";

    /// <summary>
    /// Warning: the text has more readings than are shown: past 32, or past the 16 choices of links for one include.
    /// </summary>
    public const string MoreReadings = "more-readings";

    /// <summary>Error: the text has too many possible readings to check.</summary>
    public const string TooComplex = "too-complex";

    /// <summary>Error: the text is longer than <see cref="TranslatorOptions.MaxTextLength"/> characters.</summary>
    public const string TooLong = "too-long";

    /// <summary>
    /// Error: a code system name on a parameter whose codes are a fixed list, or that is true or false, such as
    /// <c>gender LOINC male</c>. The suggestion is the code alone, or the closest codes.
    /// </summary>
    public const string SystemNotAllowed = "system-not-allowed";

    /// <summary>
    /// Note: how a date such as 01/02/1980, whose day and month could be either way round, was read. Every such date
    /// of a request is read the same way, so the note shows when another date settled the order.
    /// </summary>
    public const string DateOrder = "date-order";

    /// <summary>
    /// Note: a period such as <c>in the last 7 days</c> also matches later dates. The suggestion adds
    /// <c>up to today</c>.
    /// </summary>
    public const string IncludesLaterDates = "includes-later-dates";

    /// <summary>
    /// Note: a number with no unit took the unit of the number it is compared with, as in <c>between 4 and 6 mg</c> or
    /// <c>over 5 mg/dL and under 10</c>. The text says how the number was read.
    /// </summary>
    public const string UnitShared = "unit-shared";

    // Server check. The messages have position 0 and length 0, because the check works on a request, not on text.

    /// <summary>Warning: a resource type that the server's capability statement does not list.</summary>
    public const string ServerResource = "server-resource";

    /// <summary>
    /// Warning: a search parameter that the server's capability statement does not list for the type or at system
    /// level.
    /// </summary>
    public const string ServerParameter = "server-parameter";

    /// <summary>Warning: an include or reverse include that is not in the list of the server's capability statement.</summary>
    public const string ServerInclude = "server-include";

    /// <summary>
    /// Note: the server's capability statement does not say whether the server supports a part of the request, such
    /// as modifiers or chains. One note for each kind of part.
    /// </summary>
    public const string ServerNotStated = "server-not-stated";

    /// <summary>Warning: a part of the request that the server's documentation says it does not support.</summary>
    public const string ServerUnsupported = "server-unsupported";

    /// <summary>
    /// Warning: the server's capability statement is for another FHIR version than the request. It comes before the
    /// other messages of that statement.
    /// </summary>
    public const string ServerVersion = "server-version";

    /// <summary>Warning: a compartment that the server's capability statement does not list in <c>rest.compartment</c>.</summary>
    public const string ServerCompartment = "server-compartment";

    /// <summary>
    /// Note: <c>not</c> on a token, such as <c>gender:not=male</c>, also finds resources with no value. The suggestion
    /// adds <c>with any</c> and the name.
    /// </summary>
    public const string NotIncludesMissing = "not-includes-missing";

    /// <summary>
    /// Error: <c>or</c> between conditions that only <c>_filter</c> can say, where it cannot say one of them, such as a
    /// condition on a resource that refers to this one; or <c>or</c> with no condition on one side. The text names the part.
    /// </summary>
    public const string OrNeedsFilter = "or-needs-filter";

    /// <summary>
    /// Warning: the search uses <c>_filter</c>, for an <c>or</c> that ordinary parameters cannot say or because the text has
    /// <c>matching filter</c>. Many servers do not support it.
    /// </summary>
    public const string FilterSupport = "filter-support";

    /// <summary>
    /// Warning: a quantity in a <c>_filter</c> that an <c>or</c> gave. FHIR gives no format for one, so the text says what was
    /// written: the number alone, or the number and its unit as in an ordinary parameter.
    /// </summary>
    public const string FilterQuantity = "filter-quantity";

    /// <summary>
    /// Error: <c>and</c> between values whose meaning is unclear, such as <c>language FR and NL</c>, or <c>and</c> and
    /// <c>or</c> on one parameter where either could come first. The suggestions say it each way.
    /// </summary>
    public const string AndOrUnclear = "and-or-unclear";

    /// <summary>
    /// Note: codes with no system after a system written in a value, as in <c>http://loinc.org|1 or 2</c> (R99), or after
    /// the name is said again (R108), have none.
    /// </summary>
    public const string SystemNotShared = "system-not-shared";

    /// <summary>Note: numbers with no unit did not take the unit of a group before or after the name was said again (R108).</summary>
    public const string UnitNotShared = "unit-not-shared";

    /// <summary>Note: ids with no type did not take the type of a group before the name was said again (R108).</summary>
    public const string TypeNotShared = "type-not-shared";

    /// <summary>Note: a code with no system took the code system named before it in a list, as in <c>LOINC 1234-5 or 5678-9</c>.</summary>
    public const string SystemShared = "system-shared";

    /// <summary>Note: an id with no type took the type named before it in a list, as in <c>subject Group/5 or 6</c>.</summary>
    public const string TypeShared = "type-shared";

    /// <summary>
    /// Warning: criteria of a parameter that does not repeat which together can never match, such as
    /// <c>gender=male&amp;gender=female</c> or <c>birthdate=lt1980&amp;birthdate=gt1990</c>, also through a chain whose
    /// every link does not repeat, as in <c>patient.gender=male&amp;patient.gender=female</c>.
    /// </summary>
    public const string NeverMatches = "never-matches";

    /// <summary>
    /// Error: a <c>_filter</c> that cannot be read, which is then passed through as it is. The text says what was
    /// expected and at which character of the filter. Also a filter made in code with a path that cannot be written, or
    /// a filter-only name, such as <c>related</c>, with no filter in brackets and chained name after it.
    /// </summary>
    public const string BadFilter = "bad-filter";

    /// <summary>Error: a <c>_filter</c> operator that the type of the parameter does not allow, such as <c>co</c> on a token.</summary>
    public const string BadFilterOperator = "bad-filter-operator";

    /// <summary>
    /// Note: a parameter that is passed to the server as it is, unchecked: a parameter of a named query, or one given
    /// with <c>raw</c>.
    /// </summary>
    public const string PassedThrough = "passed-through";

    /// <summary>
    /// Error: a <c>raw</c> parameter that is not one <c>name=value</c>: it has no <c>=</c>, no name, or a <c>&amp;</c>.
    /// For a <c>&amp;</c>, the suggestion gives one <c>raw</c> for each parameter.
    /// </summary>
    public const string BadRaw = "bad-raw";

    /// <summary>
    /// Error: a word before a noun that is not read as a code: an everyday word that is also a code, such as
    /// <c>other patients</c>, or <c>not</c>, as in <c>not final observations</c>. The suggestion gives the full form,
    /// such as <c>patients with gender other</c>.
    /// </summary>
    public const string NotAnAdjective = "not-an-adjective";

    /// <summary>
    /// Error: a code before one of several types, as in <c>female patients and practitioners</c>, which can mean two
    /// things where FHIR can say one. The suggestion puts the condition after the nouns.
    /// </summary>
    public const string AdjectiveOnSeveralTypes = "adjective-on-several-types";

    /// <summary>
    /// Error: a type that is twice in the list of types to search, as in <c>patients or patients with gender female</c>, which
    /// is not the same as the type once. A warning where the text is only a list of types, as <c>patients, observations,
    /// patients</c> is: each type is then read once.
    /// </summary>
    public const string RepeatedType = "repeated-type";

    /// <summary>
    /// Error: a search in two compartments, or in a compartment twice; or a clause about the whole search, such as <c>in
    /// the record of patient 23</c>, where the text can be, or must be, about a linked resource.
    /// </summary>
    public const string ScopeConflict = "scope-conflict";

    /// <summary>
    /// Note: about the distance of <c>near</c>: none was given, so the server decides it; or a unit was written as its
    /// UCUM code, such as miles as <c>[mi_i]</c>.
    /// </summary>
    public const string NearDistance = "near-distance";

    /// <summary>
    /// Warning: a code that some of the types searched cannot have, as <c>status=final</c> on Observation and Procedure,
    /// whose status has no final. The query is given; the text names the types that cannot match.
    /// </summary>
    public const string CannotMatchOnType = "cannot-match-on-type";

    /// <summary>
    /// Warning: the name of a resource type as a value of a list, before <c>with</c>, as in <c>patients named Smith or
    /// practitioner with id 5</c>. The suggestion puts it in quotes, which is the same value with no warning.
    /// </summary>
    public const string TypeUsedAsValue = "type-used-as-value";

    /// <summary>
    /// Warning: <c>named</c> or <c>whose ... is</c> after a resource that cannot be searched by that, as in <c>patients
    /// with an observation named Smith</c> and <c>patients with an observation whose gender is male</c>, is read as that of
    /// one before it. So are these words, <c>born</c> and an age after an include, as in <c>patients including their
    /// encounters born after 1980</c>. The suggestion says that plainly, with a comma.
    /// </summary>
    public const string ClauseOfOuter = "clause-of-outer";

    /// <summary>
    /// Note: other parameters also link the two types and are not used, such as performer for <c>observations for
    /// patients</c> and for <c>observations including their patients</c>, which use patient. Each suggestion names one
    /// with <c>via</c>.
    /// </summary>
    public const string OtherLinks = "other-links";

    /// <summary>
    /// Warning: <c>their</c> in an include after a linked resource that has the link too, as in <c>conditions for patients
    /// named Smith including their encounter</c>, is read as that of the resources searched for. So is <c>the</c> before
    /// words that are not the name of a link of those, as in <c>patients with an observation including the encounter</c>.
    /// The suggestions say that plainly, with a comma, and the nearest to the other meaning, with <c>then including</c>:
    /// that brings in those of every linked resource, and not only of those that match. Both words can also follow another
    /// include that has the link too, as in <c>observations including the encounter and its location</c>; the suggestion
    /// then says the other meaning with <c>then including</c>, unless more of the list follows.
    /// </summary>
    public const string IncludeOfSubject = "include-of-subject";

    /// <summary>
    /// Warning: a <c>_revinclude</c> chosen for one type of the search that can also refer to another type of it, by a
    /// link not chosen for that type. A <c>_revinclude</c> names no source type, so it is for every type searched:
    /// <c>patients and practitioners including their observations</c> gives <c>_revinclude=Observation:performer</c>
    /// for the practitioners, which also brings in the observations whose performer is a patient. When the parameter
    /// links every type searched, the suggestion names it with <c>via</c>. A <c>:iterate</c> after <c>then</c> is for every
    /// resource of the result, those searched too: <c>care plans including the performer, then including their
    /// observations via focus</c> also brings in the observations whose focus is a care plan, which no <c>via</c> helps.
    /// </summary>
    public const string IncludeBringsInMore = "include-brings-in-more";

    /// <summary>Note: <c>first 10</c> is the page size (<c>_count</c>), not a limit: more pages can follow.</summary>
    public const string PageSizeNotLimit = "page-size-not-limit";

    /// <summary>Note: <c>newest first</c> sorted by one of several dates of the type. The text names the date used and the others.</summary>
    public const string SortDate = "sort-date";

    /// <summary>Which date a verb such as recorded is read as, where FHIR has no search for the time of the verb itself.</summary>
    public const string VerbDate = "verb-date";

    /// <summary>Error: a sort key that cannot be sorted, such as a composite or special parameter.</summary>
    public const string CannotSort = "cannot-sort";

    /// <summary>
    /// Error: an include that needs a type: <c>then including</c> after an include that can bring in almost any type,
    /// where the text asks for <c>if it is a ...</c> on the include before it; or an include on a search of all types.
    /// </summary>
    public const string IncludeNeedsType = "include-needs-type";

    /// <summary>
    /// Error: in a list after <c>only</c>, <c>sorted by</c> or <c>including</c>, a word after <c>and</c>, a comma or
    /// <c>then</c> that is also a list item, with a value after it. The suggestion starts a condition with <c>with</c>.
    /// </summary>
    public const string ConditionInList = "condition-in-list";

    /// <summary>
    /// Error: an adjective on an included noun, as in <c>including the active conditions</c>: an include brings in
    /// every linked resource, so FHIR cannot say it. The suggestion is the noun alone.
    /// </summary>
    public const string AdjectiveOnInclude = "adjective-on-include";

    /// <summary>
    /// Error: words straight after an include that describe what it brings in, as in <c>patients including the GP named
    /// Smith</c>. An include brings in every linked resource, so FHIR cannot say it. The suggestion, when it translates,
    /// is the words after a comma, which are about the resource searched for.
    /// </summary>
    public const string ConditionOnInclude = "condition-on-include";

    /// <summary>
    /// Warning: a condition straight after an include that what it brings in could have too, as in <c>observations
    /// including the encounter with status final</c>, is read as about the resource before the include. The suggestion says
    /// that plainly, with a comma.
    /// </summary>
    public const string ConditionAfterInclude = "condition-after-include";

    /// <summary>
    /// Note: a linked resource with nothing said about it, as in <c>practitioners with a task</c>, is searched for with
    /// <c>_id:missing=false</c>, which some servers may not support.
    /// </summary>
    public const string ExistsById = "exists-by-id";

    /// <summary>Error: FHIR cannot search for resources that no other resource refers to, as in <c>patients without an observation</c>.</summary>
    public const string CannotSearchForAbsence = "cannot-search-for-absence";

    /// <summary>
    /// Warning: conditions that the text puts on one linked resource are written apart, as two <c>_has</c> or two
    /// chains that can repeat, and no composite says them, so each can match a different resource (design rule 4).
    /// </summary>
    public const string MayMatchDifferentRecords = "may-match-different-records";

    /// <summary>
    /// Warning: no English was found that gives exactly this search, or it would be too long or take too much work to check, so
    /// none is shown. The search itself is right.
    /// </summary>
    public const string NoEnglish = "no-english";

    /// <summary>
    /// Error: a breakdown (counts or averages by group) cannot be written as a FHIR query. SQL output can answer it.
    /// </summary>
    public const string BreakdownNeedsSql = "breakdown-needs-sql";

    /// <summary>
    /// Error: groups with no measure, as in <c>patients by gender</c>. A breakdown says what to compute for each group,
    /// such as <c>how many</c> (R233).
    /// </summary>
    public const string BreakdownNeedsMeasure = "breakdown-needs-measure";

    /// <summary>
    /// Error: a parameter that cannot be a group, such as a number, a quantity or a composite. Also a group named twice
    /// (R233).
    /// </summary>
    public const string CannotGroup = "cannot-group";

    /// <summary>
    /// Error: a breakdown with a sort, a page size, an include, another result option or several resource types (R233).
    /// </summary>
    public const string NotWithBreakdown = "not-with-breakdown";

    /// <summary>
    /// Note: <c>by month</c> with no date named grouped by one of several dates of the type. The text names the date used
    /// and the others. It is given where <c>newest first</c> gives <see cref="SortDate"/>.
    /// </summary>
    public const string GroupDate = "group-date";

    /// <summary>
    /// Error: average, smallest or largest of a parameter that is not a number or a quantity, as in <c>average gender of
    /// patients</c> (R234).
    /// </summary>
    public const string CannotMeasure = "cannot-measure";
}
