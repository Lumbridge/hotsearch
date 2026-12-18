using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

// Dates in _filter (R244). A path left out under a not is an error (R245).
public class FilterDateTests
{
    private const string Start = "t.period.start";
    private const string End = "t.period.`end`";
    private const string Ethnic = "https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-EthnicCategory";

    // The stored value's range as DateSql writes it: its first and its last day.
    private static string FirstDay(string x) =>
        $"CASE LENGTH({x}) WHEN 4 THEN SAFE.PARSE_DATE('%Y', {x}) WHEN 7 THEN SAFE.PARSE_DATE('%Y-%m', {x}) "
        + $"ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)) END";

    private static string LastDay(string x) =>
        $"CASE LENGTH({x}) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', {x}), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', {x}), MONTH) "
        + $"ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)) END";

    private static string Time(string x) => $"SAFE.PARSE_TIMESTAMP('%Y-%m-%dT%H:%M:%E*S%Ez', REPLACE({x}, 'Z', '+00:00'))";

    // The stored value's range in microseconds: its first and its last microsecond. A dateTime reads its time.
    private static string FirstInstant(string x, bool time) =>
        $"CASE LENGTH({x}) WHEN 4 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y', {x}), 'UTC') WHEN 7 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y-%m', {x}), 'UTC') "
        + (time
            ? $"WHEN 10 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC') ELSE {Time(x)} END"
            : $"ELSE TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC') END");

    private static string LastInstant(string x, bool time) =>
        $"CASE LENGTH({x}) "
        + $"WHEN 4 THEN TIMESTAMP_ADD(TIMESTAMP(LAST_DAY(SAFE.PARSE_DATE('%Y', {x}), YEAR), 'UTC'), INTERVAL 86399999999 MICROSECOND) "
        + $"WHEN 7 THEN TIMESTAMP_ADD(TIMESTAMP(LAST_DAY(SAFE.PARSE_DATE('%Y-%m', {x}), MONTH), 'UTC'), INTERVAL 86399999999 MICROSECOND) "
        + (time
            ? $"WHEN 10 THEN TIMESTAMP_ADD(TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC'), INTERVAL 86399999999 MICROSECOND) "
              + $"ELSE TIMESTAMP_ADD({Time(x)}, INTERVAL (CAST(POW(10, 6 - LEAST(IFNULL(LENGTH(REGEXP_EXTRACT({x}, r'\\.([0-9]+)')), 0), 6)) AS INT64) - 1) MICROSECOND) END"
            : $"ELSE TIMESTAMP_ADD(TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC'), INTERVAL 86399999999 MICROSECOND) END");

    private static BigQueryTranslation Query(string query, BigQueryOptions? options = null)
    {
        var translation = Sql.Query(query, options);
        Assert.True(translation.Sql is not null, string.Join(" ", translation.Messages.Select(m => m.Text)));
        return translation;
    }

    // The readable SQL of a query after "WHERE ".
    private static string Where(BigQueryTranslation translation)
    {
        var readable = translation.Sql!.Readable;
        var start = readable.IndexOf("\nWHERE ", StringComparison.Ordinal);
        Assert.True(start >= 0, readable);
        return readable[(start + "\nWHERE ".Length)..];
    }

    private static string Where(string query) => Where(Query(query));

    private static Message NotInSql(string query, BigQueryOptions? options = null)
    {
        var translation = Sql.Query(query, options);
        Assert.Null(translation.Sql);
        return Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }

    [Fact]
    public void Eq_is_the_same_precision()
    {
        var translation = Query("Patient?_filter=birthdate eq 1980");
        Assert.Equal("t.birthDate = '1980'", Where(translation));
        Assert.Empty(translation.Messages);
    }

    [Fact]
    public void Ne_is_eq_negated_on_a_value() =>
        Assert.Equal("t.birthDate <> '1980-02'", Where("Patient?_filter=birthdate ne 1980-02"));

    [Fact]
    public void Eq_with_a_time()
    {
        var translation = Query("Observation?_filter=date eq 2024-01-10T09:10:00Z");
        var where = Where(translation);
        Assert.Contains("REPLACE(t.effective.dateTime, 'Z', '+00:00') = '2024-01-10T09:10:00+00:00'", where, StringComparison.Ordinal);
        Assert.Contains(
            "(t.effective.instant >= TIMESTAMP '2024-01-10 09:10:00+00:00' AND t.effective.instant < TIMESTAMP '2024-01-10 09:10:01+00:00')",
            where,
            StringComparison.Ordinal);
        Assert.DoesNotContain("period", where, StringComparison.Ordinal);
        Assert.DoesNotContain("timing", where, StringComparison.Ordinal);
        var warning = Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
        Assert.Equal((Severity.Warning, "date is searched without its Period and Timing values. SQL cannot search them."), (warning.Severity, warning.Text));
        var note = Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.UtcDates);
        Assert.Equal(Severity.Note, note.Severity);
    }

    [Fact]
    public void Plus_zero_is_the_same_as_z() =>
        Assert.Contains(
            "REPLACE(t.effective.dateTime, 'Z', '+00:00') = '2024-01-10T09:10:00+00:00'",
            Where("Observation?_filter=date eq 2024-01-10T09:10:00+00:00"),
            StringComparison.Ordinal);

    [Fact]
    public void Eq_on_a_timestamp()
    {
        var translation = Query("Patient?_filter=_lastUpdated eq 2024-01-10");
        Assert.Equal("DATE(t.meta.lastUpdated) = DATE '2024-01-10'", Where(translation));
        var note = Assert.Single(translation.Messages);
        Assert.Equal((Severity.Note, BigQueryMessageCodes.UtcDates), (note.Severity, note.Code));
    }

    [Fact]
    public void Eq_on_a_timestamp_at_a_month_and_a_year()
    {
        Assert.Equal("DATE_TRUNC(DATE(t.meta.lastUpdated), MONTH) = DATE '2024-02-01'", Where("Patient?_filter=_lastUpdated eq 2024-02"));
        Assert.Equal("DATE_TRUNC(DATE(t.meta.lastUpdated), YEAR) <> DATE '2024-01-01'", Where("Patient?_filter=_lastUpdated ne 2024"));
    }

    [Fact]
    public void Eq_on_a_period_alone_has_no_sql() =>
        Assert.Equal("date has no SQL. SQL cannot search its Period values.", NotInSql("Encounter?_filter=date eq 2024").Text);

    // co is in microseconds. A stored time is its own range. A Period from 12:00 to 13:00 does not contain the day.
    [Fact]
    public void Contains() =>
        Assert.Equal(
            $"(({FirstInstant(Start, time: true)} < TIMESTAMP '2024-01-10 00:00:00.000001+00:00' OR ({Start} IS NULL AND {End} IS NOT NULL))"
            + $" AND ({LastInstant(End, time: true)} >= TIMESTAMP '2024-01-10 23:59:59.999999+00:00' OR ({End} IS NULL AND {Start} IS NOT NULL)))",
            Where("Encounter?_filter=date co 2024-01-10"));

    // Review: a stored dateTime with a time is read with its time. 2024-01-10T09:00:00Z starts after midnight. It does
    // not contain the day. A stored 2024-01-10 is the whole day: its first point is midnight and its last 23:59:59.999999.
    [Fact]
    public void Contains_reads_a_stored_time_exactly()
    {
        var where = Where("Observation?_filter=date co 2024-01-10");
        Assert.Contains(
            $"({FirstInstant("t.effective.dateTime", time: true)} < TIMESTAMP '2024-01-10 00:00:00.000001+00:00'"
            + $" AND {LastInstant("t.effective.dateTime", time: true)} >= TIMESTAMP '2024-01-10 23:59:59.999999+00:00')",
            where,
            StringComparison.Ordinal);
        Assert.DoesNotContain("SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.effective.dateTime, 1, 10)) <", where, StringComparison.Ordinal);
    }

    [Fact]
    public void Contains_with_a_time() =>
        Assert.Contains(
            $"({FirstInstant("t.effective.dateTime", time: true)} < TIMESTAMP '2024-01-10 09:10:00.000001+00:00'"
            + $" AND {LastInstant("t.effective.dateTime", time: true)} >= TIMESTAMP '2024-01-10 09:10:59.999999+00:00')",
            Where("Observation?_filter=date co 2024-01-10T09:10Z"),
            StringComparison.Ordinal);

    [Fact]
    public void Overlaps_with_a_time() =>
        Assert.Contains(
            $"({FirstInstant("t.effective.dateTime", time: true)} < TIMESTAMP '2024-01-10 09:11:00+00:00'"
            + $" AND {LastInstant("t.effective.dateTime", time: true)} >= TIMESTAMP '2024-01-10 09:10:00+00:00')",
            Where("Observation?_filter=date po 2024-01-10T09:10Z"),
            StringComparison.Ordinal);

    // A Period with no end is open at the end: it can contain the value and overlap it. It needs a start.
    [Fact]
    public void A_period_with_no_end_is_open()
    {
        var open = $"OR ({End} IS NULL AND {Start} IS NOT NULL))";
        Assert.EndsWith($"{LastInstant(End, time: true)} >= TIMESTAMP '2024-12-31 23:59:59.999999+00:00' {open})", Where("Encounter?_filter=date co 2024"));
        Assert.EndsWith($"{LastDay(End)} >= DATE '2024-01-01' {open})", Where("Encounter?_filter=date po 2024"));
    }

    [Fact]
    public void Overlaps() =>
        Assert.Equal(
            $"(({FirstDay(Start)} < DATE '2025-01-01' OR ({Start} IS NULL AND {End} IS NOT NULL))"
            + $" AND ({LastDay(End)} >= DATE '2024-01-01' OR ({End} IS NULL AND {Start} IS NOT NULL)))",
            Where("Encounter?_filter=date po 2024"));

    [Fact]
    public void Contains_on_a_date() =>
        Assert.Equal(
            $"({FirstInstant("t.birthDate", time: false)} < TIMESTAMP '1980-02-01 00:00:00.000001+00:00'"
            + $" AND {LastInstant("t.birthDate", time: false)} >= TIMESTAMP '1980-02-29 23:59:59.999999+00:00')",
            Where("Patient?_filter=birthdate co 1980-02"));

    // A TIMESTAMP keeps no precision. It cannot contain a range.
    [Fact]
    public void Contains_leaves_out_an_instant()
    {
        var translation = Query("Observation?_filter=date co 2024-01-10");
        Assert.DoesNotContain("effective.instant", Where(translation), StringComparison.Ordinal);
        var warning = Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
        Assert.Equal("date is searched without its Timing and instant values. SQL cannot search them.", warning.Text);
    }

    [Fact]
    public void Overlaps_an_instant() =>
        Assert.Contains(
            "(t.effective.instant < TIMESTAMP '2024-01-11 00:00:00+00:00' AND t.effective.instant >= TIMESTAMP '2024-01-10 00:00:00+00:00')",
            Where("Observation?_filter=date po 2024-01-10"),
            StringComparison.Ordinal);

    [Fact]
    public void Ne_on_a_timestamp_with_a_time() =>
        Assert.Equal(
            "(t.meta.lastUpdated < TIMESTAMP '2024-01-10 08:10:00+00:00' OR t.meta.lastUpdated >= TIMESTAMP '2024-01-10 08:11:00+00:00')",
            Where("Patient?_filter=_lastUpdated ne 2024-01-10T09:10+01:00"));

    // Review Focus: a path left out finds fewer records. Under a not it would find more.
    [Fact]
    public void A_left_out_path_under_not_is_an_error()
    {
        Assert.Equal(
            "_filter has no SQL for date under not. SQL cannot search its Period values.",
            NotInSql("Observation?_filter=not (date eq 2024-01-10)").Text);
        var translation = Query("Observation?_filter=not (not (date eq 2024-01-10))");
        Assert.Contains(translation.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
    }

    [Fact]
    public void A_left_out_path_under_not_in_an_or_is_an_error() =>
        NotInSql("Observation?_filter=status eq final or not (date eq 2024-01-10)");

    [Fact]
    public void A_note_under_not_is_allowed()
    {
        var translation = Query("Patient?_filter=not (_lastUpdated eq 2024-01-10)");
        Assert.Equal("NOT IFNULL(DATE(t.meta.lastUpdated) = DATE '2024-01-10', FALSE)", Where(translation));
        Assert.Contains(translation.Messages, m => m.Code == BigQueryMessageCodes.UtcDates);
    }

    [Fact]
    public void Contains_on_a_period_under_not_gives_sql() =>
        Assert.StartsWith("NOT IFNULL(((", Where("Encounter?_filter=not (date co 2024)"));

    // Any warning means fewer matches. Under a not it would mean more.
    [Fact]
    public void A_warning_under_not_is_an_error()
    {
        var options = Extension();
        Assert.Contains(Query("Patient?_filter=ethnic-category eq A", options).Messages, m => m.Code == BigQueryMessageCodes.ExtensionNameAssumed);
        var error = NotInSql("Patient?_filter=not (ethnic-category eq A)", options);
        Assert.Equal("_filter has no SQL for ethnic-category under not. Its SQL has a warning. Under not it could find more.", error.Text);
    }

    // The warning was given for the first test. The second test under not still sees it.
    [Fact]
    public void A_warning_given_before_still_counts_under_not() =>
        NotInSql("Patient?_filter=ethnic-category eq A and not (ethnic-category eq B)", Extension());

    private static BigQueryOptions Extension() => new()
    {
        Dataset = "d",
        Translator = new TranslatorOptions
        {
            ExtraParameters =
            [
                new ParameterDefinition("Patient", "ethnic-category", ParameterType.Token, "A test parameter.",
                    $"Patient.extension('{Ethnic}').value.ofType(CodeableConcept)", true, false, ["CodeableConcept"], [], [], []),
            ],
        },
    };
}
