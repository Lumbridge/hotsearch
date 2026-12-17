namespace HotSearch.BigQuery;

/// <summary>
/// The codes of the messages about the SQL. They are added to the core's <see cref="MessageCodes"/>. Each message has
/// position 0 and length 0, which means the whole request. Its text names parameters, modifiers and options, never a
/// value of the request.
/// </summary>
public static class BigQueryMessageCodes
{
    /// <summary>
    /// Error: a part of the request with no SQL. SQL on Google's tables cannot give it or it needs terminology.
    /// Examples are <c>_include</c>, <c>_content</c> and <c>:below</c> on a token.
    /// </summary>
    public const string NotInSql = "not-in-sql";

    /// <summary>Error: a column that the column list does not have.</summary>
    public const string MissingColumn = "missing-column";

    /// <summary>
    /// Error: an extension parameter whose value field is not known. Its expression names no value type and there is
    /// no column list.
    /// </summary>
    public const string UnknownValueField = "unknown-value-field";

    /// <summary>
    /// Warning: an extension column named with no column list. The name is the last segment of the URL. It assumes
    /// that no other extension URL on that element ends the same way. Google names each of two such extensions after
    /// its whole URL.
    /// </summary>
    public const string ExtensionNameAssumed = "extension-name-assumed";

    /// <summary>Note: <c>LIMIT</c> keeps only the first rows. FHIR's <c>_count</c> is a page size.</summary>
    public const string LimitNotPage = "limit-not-page";

    /// <summary>
    /// Note: a date is compared in UTC. A TIMESTAMP column, such as <c>meta.lastUpdated</c>, is compared with a date
    /// by its UTC date. A search time with no time zone is read as UTC.
    /// </summary>
    public const string UtcDates = "utc-dates";

    /// <summary>
    /// Note: a part that does not change the match, such as <c>_total</c>, is left out of the SQL. So is an include on
    /// a count.
    /// </summary>
    public const string LeftOut = "left-out";

    /// <summary>
    /// Warning: a parameter is searched without some of its columns, such as a Timing for a date. SQL cannot search
    /// them. Its other columns are searched.
    /// </summary>
    public const string PartNotSearched = "part-not-searched";

    /// <summary>
    /// Note: a search by <c>:identifier</c> on a reference that allows only some types, such as
    /// <c>patient:identifier</c> on Observation, finds a reference only when it says its type. A reference with an
    /// identifier and no type is not found.
    /// </summary>
    public const string UntypedReference = "untyped-reference";

    /// <summary>
    /// Note: a compartment search for the compartment's own type, such as <c>Patient/23/Patient</c>, does not find the
    /// compartment resource itself. In R4 that resource is not in its own compartment.
    /// </summary>
    public const string NotInOwnCompartment = "not-in-own-compartment";

    /// <summary>
    /// Note: a group whose parameter can have several values in one record, such as the codings of a code. A record
    /// counts once in each of its groups. The counts can add up to more than the records. A record with no value is in
    /// the row where the group is empty.
    /// </summary>
    public const string CountsInEachGroup = "counts-in-each-group";

    /// <summary>
    /// Note: a group by a reference uses the ids of the records that it refers to, such as <c>subject.patientId</c>. A
    /// reference that is not to a record in the dataset, such as an absolute URL, is in the row where the group is
    /// empty.
    /// </summary>
    public const string ReferenceNotGrouped = "reference-not-grouped";

    /// <summary>
    /// Note: a date too short for the part of a group, such as a year grouped by month, is in the row where the group
    /// is empty.
    /// </summary>
    public const string DateTooShort = "date-too-short";

    /// <summary>
    /// Note: a Period in a date group is grouped by its start. A Period with no start is in the row where the group is
    /// empty.
    /// </summary>
    public const string PeriodByStart = "period-by-start";

    /// <summary>Note: a Timing has no single date. It is in the row where the date group is empty.</summary>
    public const string TimingNotGrouped = "timing-not-grouped";

    /// <summary>
    /// Note: a value that is not a single number is left out of a measure. A Range, a Ratio and a SampledData are not.
    /// Nor is a quantity with a comparator, such as less than 5.
    /// </summary>
    public const string NotASingleNumber = "not-a-single-number";

    /// <summary>
    /// Note: a top N over a measure that is grouped by unit ranks the rows by their numbers whatever their unit. A
    /// unit named in the measure ranks the rows of one unit only.
    /// </summary>
    public const string RankedAcrossUnits = "ranked-across-units";

    /// <summary>
    /// Error: a measure of a parameter that can give several values for one record, such as
    /// <c>component-value-quantity</c>, with no condition that picks out a part. A condition on the same part, such as
    /// <c>component-code</c>, picks out the parts to measure.
    /// </summary>
    public const string MeasureNeedsPart = "measure-needs-part";
}
