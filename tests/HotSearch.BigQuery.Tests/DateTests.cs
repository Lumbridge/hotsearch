using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

public class DateTests
{
    private const string BirthDate = "t.birthDate";
    private const string Effective = "t.effective.dateTime";

    // The stored value's range as DateSql writes it: its first and its last day or microsecond.
    private static string FirstDay(string x) =>
        $"CASE LENGTH({x}) WHEN 4 THEN SAFE.PARSE_DATE('%Y', {x}) WHEN 7 THEN SAFE.PARSE_DATE('%Y-%m', {x}) "
        + $"ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)) END";

    private static string LastDay(string x) =>
        $"CASE LENGTH({x}) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', {x}), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', {x}), MONTH) "
        + $"ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)) END";

    private static string Time(string x) => $"SAFE.PARSE_TIMESTAMP('%Y-%m-%dT%H:%M:%E*S%Ez', REPLACE({x}, 'Z', '+00:00'))";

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

    [Fact]
    public void A_year_is_a_range_of_dates()
    {
        var text = Sql.Query("Patient?birthdate=1975").Sql!.Readable;
        Assert.Contains("DATE '1975-01-01'", text);
        Assert.Contains("DATE '1976-01-01'", text);
    }

    [Fact]
    public void A_period_uses_start_and_end() =>
        Assert.Contains("period.`end`", Sql.Query("Encounter?date=2024").Sql!.Readable);

    [Fact]
    public void A_date_only_search_on_last_updated_is_in_utc()
    {
        var result = Sql.Query("Patient?_lastUpdated=2024-01-10");
        Assert.Contains("meta.lastUpdated", result.Sql!.Readable);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.UtcDates);
    }

    [Fact]
    public void A_time_compares_instants() =>
        Assert.Contains("PARSE_TIMESTAMP", Sql.Query("Observation?date=ge2024-01-10T09:00:00Z").Sql!.Readable);

    [Fact]
    public void Born_after_1980_uses_the_end_of_both_ranges() =>
        Assert.Contains("DATE '1981-01-01'", Sql.English("patients born after 1980").Sql!.Readable);

    [Fact]
    public void The_spec_example_counts_patients_born_after_1980()
    {
        var text = Sql.Query("Patient?birthdate=gt1980&_summary=count").Sql!.Readable;
        Assert.StartsWith("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\nWHERE ", text);
        Assert.Contains("DATE '1981-01-01'", text);
    }

    public static TheoryData<string, string> Prefixes => new()
    {
        { "1975", $"({FirstDay(BirthDate)} >= DATE '1975-01-01' AND {LastDay(BirthDate)} < DATE '1976-01-01')" },
        { "eq1975", $"({FirstDay(BirthDate)} >= DATE '1975-01-01' AND {LastDay(BirthDate)} < DATE '1976-01-01')" },
        { "ne1975", $"({FirstDay(BirthDate)} < DATE '1975-01-01' OR {LastDay(BirthDate)} >= DATE '1976-01-01')" },
        { "gt1975", $"{LastDay(BirthDate)} >= DATE '1976-01-01'" },
        { "lt1975", $"{FirstDay(BirthDate)} < DATE '1975-01-01'" },
        { "ge1975", $"({FirstDay(BirthDate)} >= DATE '1975-01-01' OR {LastDay(BirthDate)} >= DATE '1976-01-01')" },
        { "le1975", $"({FirstDay(BirthDate)} < DATE '1975-01-01' OR {LastDay(BirthDate)} < DATE '1976-01-01')" },
        { "sa1975", $"{FirstDay(BirthDate)} >= DATE '1976-01-01'" },
        { "eb1975", $"{LastDay(BirthDate)} < DATE '1975-01-01'" },
        // 10% of the 18,978 days from 1975-01-01 to the clock's 2026-12-17, on each side, to whole days.
        { "ap1975", $"({FirstDay(BirthDate)} < DATE '1981-03-13' AND {LastDay(BirthDate)} >= DATE '1969-10-21')" },
    };

    [Theory]
    [MemberData(nameof(Prefixes))]
    public void Each_prefix_compares_the_stored_range_with_the_search_range(string value, string condition) =>
        Assert.EndsWith("\nWHERE " + condition, Sql.Query("Patient?birthdate=" + value).Sql!.Readable);

    [Fact]
    public void A_month_and_a_day_are_ranges_too()
    {
        Assert.Contains("< DATE '2024-03-01'", Sql.Query("Patient?birthdate=2024-02").Sql!.Readable);
        Assert.Contains("< DATE '2024-02-29'", Sql.Query("Patient?birthdate=2024-02-28").Sql!.Readable);
        Assert.Contains("< DATE '2025-01-01'", Sql.Query("Patient?birthdate=2024-12-31").Sql!.Readable);
    }

    [Fact]
    public void A_date_is_a_date_parameter_in_the_other_text()
    {
        var sql = Sql.Query("Patient?birthdate=gt1980").Sql!;
        Assert.EndsWith(" >= @p1", sql.Parameterized);
        Assert.Equal([new SqlParameter("p1", "DATE", "1981-01-01")], sql.Parameters);
    }

    [Fact]
    public void A_period_with_no_end_is_open_at_the_end()
    {
        var start = "t.period.start";
        var end = "t.period.`end`";
        Assert.EndsWith(
            $"\nWHERE ({LastDay(end)} >= DATE '2025-01-01' OR ({end} IS NULL AND {start} IS NOT NULL))",
            Sql.Query("Encounter?date=gt2024").Sql!.Readable);
        Assert.EndsWith(
            $"\nWHERE ({FirstDay(start)} < DATE '2024-01-01' OR ({start} IS NULL AND {end} IS NOT NULL))",
            Sql.Query("Encounter?date=lt2024").Sql!.Readable);
    }

    [Fact]
    public void A_period_is_contained_only_with_both_ends() =>
        Assert.EndsWith(
            $"\nWHERE ({FirstDay("t.period.start")} >= DATE '2024-01-01' AND {LastDay("t.period.`end`")} < DATE '2025-01-01')",
            Sql.Query("Encounter?date=2024").Sql!.Readable);

    [Fact]
    public void Not_equal_on_a_period_counts_an_open_end_as_a_value()
    {
        var start = "t.period.start";
        var end = "t.period.`end`";
        Assert.EndsWith(
            $"\nWHERE (({FirstDay(start)} < DATE '2024-01-01' OR ({start} IS NULL AND {end} IS NOT NULL))"
            + $" OR ({LastDay(end)} >= DATE '2025-01-01' OR ({end} IS NULL AND {start} IS NOT NULL)))",
            Sql.Query("Encounter?date=ne2024").Sql!.Readable);
    }

    [Fact]
    public void Approximately_overlaps_a_period_with_open_ends()
    {
        var text = Sql.Query("Encounter?date=ap2024-01-10").Sql!.Readable;
        Assert.Contains("OR (t.period.start IS NULL AND t.period.`end` IS NOT NULL)) AND (", text);
        Assert.EndsWith("OR (t.period.`end` IS NULL AND t.period.start IS NOT NULL)))", text);
    }

    [Fact]
    public void A_period_records_both_of_its_columns()
    {
        var used = Write("Encounter", "date", new OrderedValue(Prefix.Ne, "2024")).UsedColumns;
        Assert.Equal([("Encounter", "period.start"), ("Encounter", "period.end")], used);
    }

    [Fact]
    public void A_time_against_a_stored_date_compares_the_utc_day()
    {
        var result = Sql.Query("Patient?birthdate=lt2024-01-10T09:00:00Z");
        Assert.EndsWith($"\nWHERE {FirstInstant(BirthDate, time: false)} < TIMESTAMP '2024-01-10 09:00:00+00:00'", result.Sql!.Readable);
        Assert.DoesNotContain("PARSE_TIMESTAMP", result.Sql.Readable);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void A_time_against_a_stored_date_time_reads_each_precision()
    {
        var text = Sql.Query("Observation?date=2024-01-10T09:00:00Z").Sql!.Readable;
        Assert.Contains(
            $"({FirstInstant(Effective, time: true)} >= TIMESTAMP '2024-01-10 09:00:00+00:00'"
            + $" AND {LastInstant(Effective, time: true)} < TIMESTAMP '2024-01-10 09:00:01+00:00')",
            text);
    }

    [Fact]
    public void A_date_only_search_reads_a_stored_date_time_as_written()
    {
        var result = Sql.Query("Observation?date=2024-01-10");
        var text = result.Sql!.Readable;
        Assert.Contains($"({FirstDay(Effective)} >= DATE '2024-01-10' AND {LastDay(Effective)} < DATE '2024-01-11')", text);
        Assert.DoesNotContain($"REPLACE({Effective}", text);
        Assert.Contains("(t.effective.instant >= TIMESTAMP '2024-01-10 00:00:00+00:00' AND t.effective.instant < TIMESTAMP '2024-01-11 00:00:00+00:00')", text);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.UtcDates && m.Text == "date compares its timestamps by their UTC date.");
    }

    [Fact]
    public void A_timing_is_left_out_with_a_warning()
    {
        var result = Sql.Query("Observation?date=2024");
        Assert.DoesNotContain("timing", result.Sql!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Equal("date is searched without its Timing values. SQL cannot search them.", warning.Text);
    }

    [Fact]
    public void Values_that_are_not_dates_are_left_out_with_a_warning()
    {
        var result = Sql.Query("Procedure?date=2024");
        Assert.Contains("t.performed.dateTime", result.Sql!.Readable);
        Assert.Contains("t.performed.period.start", result.Sql.Readable);
        Assert.DoesNotContain("performed.string", result.Sql.Readable);
        Assert.DoesNotContain("performed.age", result.Sql.Readable);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched && m.Text.StartsWith("date is searched without its string", StringComparison.Ordinal));
    }

    [Fact]
    public void Last_updated_with_a_time_compares_instants_with_no_note()
    {
        var result = Sql.Query("Patient?_lastUpdated=gt2024-01-10T09:00:00+01:00");
        Assert.EndsWith("\nWHERE t.meta.lastUpdated >= TIMESTAMP '2024-01-10 08:00:01+00:00'", result.Sql!.Readable);
        Assert.Equal([new SqlParameter("p1", "TIMESTAMP", "2024-01-10 08:00:01+00:00")], result.Sql.Parameters);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Last_updated_on_a_day_is_that_utc_day()
    {
        var result = Sql.Query("Patient?_lastUpdated=2024-01-10");
        Assert.EndsWith(
            "\nWHERE (t.meta.lastUpdated >= TIMESTAMP '2024-01-10 00:00:00+00:00' AND t.meta.lastUpdated < TIMESTAMP '2024-01-11 00:00:00+00:00')",
            result.Sql!.Readable);
        var note = Assert.Single(result.Messages);
        Assert.Equal((Severity.Note, BigQueryMessageCodes.UtcDates, "_lastUpdated compares its timestamps by their UTC date.", 0, 0),
            (note.Severity, note.Code, note.Text, note.Start, note.Length));
    }

    [Theory]
    [InlineData("2024-01-10T09:00", "2024-01-10 09:00:00+00:00", "2024-01-10 09:01:00+00:00")]
    [InlineData("2024-01-10T09:00:00.5Z", "2024-01-10 09:00:00.500000+00:00", "2024-01-10 09:00:00.600000+00:00")]
    [InlineData("2024-01-10T09:00:00.123456Z", "2024-01-10 09:00:00.123456+00:00", "2024-01-10 09:00:00.123457+00:00")]
    [InlineData("2024-01-10T00:30:00+01:00", "2024-01-09 23:30:00+00:00", "2024-01-09 23:30:01+00:00")]
    [InlineData("2024-01-10T23:30:00-05:00", "2024-01-11 04:30:00+00:00", "2024-01-11 04:30:01+00:00")]
    public void A_time_is_a_range_by_its_own_precision(string value, string start, string end) =>
        Assert.EndsWith(
            $"\nWHERE (t.meta.lastUpdated >= TIMESTAMP '{start}' AND t.meta.lastUpdated < TIMESTAMP '{end}')",
            Sql.Query("Patient?_lastUpdated=" + value).Sql!.Readable);

    [Fact]
    public void A_time_with_no_time_zone_is_read_as_utc_with_a_note()
    {
        var result = Sql.Query("Patient?_lastUpdated=gt2024-01-10T09:00");
        Assert.EndsWith("\nWHERE t.meta.lastUpdated >= TIMESTAMP '2024-01-10 09:01:00+00:00'", result.Sql!.Readable);
        var note = Assert.Single(result.Messages);
        Assert.Equal((BigQueryMessageCodes.UtcDates, "_lastUpdated has a time with no time zone. It is read as UTC."), (note.Code, note.Text));
    }

    [Fact]
    public void Approximately_with_a_time_widens_by_a_tenth_of_the_time_to_now() =>
        // 1,072 days from 2024-01-10T09:00Z to the clock's 2026-12-17T09:00Z: 107.2 days on each side.
        Assert.EndsWith(
            "\nWHERE (t.meta.lastUpdated < TIMESTAMP '2024-04-26 13:48:01+00:00' AND t.meta.lastUpdated >= TIMESTAMP '2023-09-25 04:12:00+00:00')",
            Sql.Query("Patient?_lastUpdated=ap2024-01-10T09:00:00Z").Sql!.Readable);

    [Fact]
    public void Approximately_uses_the_translators_clock()
    {
        var options = new BigQueryOptions { Dataset = Sql.Dataset, Translator = new TranslatorOptions { Clock = new StoppedClock(new DateTimeOffset(2024, 1, 10, 9, 0, 0, TimeSpan.Zero)) } };
        // Now is the search value itself: no widening.
        Assert.EndsWith(
            "\nWHERE (t.meta.lastUpdated < TIMESTAMP '2024-01-10 09:00:01+00:00' AND t.meta.lastUpdated >= TIMESTAMP '2024-01-10 09:00:00+00:00')",
            Sql.Query("Patient?_lastUpdated=ap2024-01-10T09:00:00Z", options).Sql!.Readable);
    }

    [Fact]
    public void Several_values_are_alternatives() =>
        Assert.EndsWith(
            $"\nWHERE (({FirstDay(BirthDate)} >= DATE '1975-01-01' AND {LastDay(BirthDate)} < DATE '1976-01-01')"
            + $" OR {LastDay(BirthDate)} >= DATE '1991-01-01')",
            Sql.Query("Patient?birthdate=1975,gt1990").Sql!.Readable);

    [Fact]
    public void Values_with_and_without_a_time_each_keep_their_own_range()
    {
        var text = Sql.Query("Patient?_lastUpdated=2024-01-10,2024-01-12T09:00:00Z").Sql!.Readable;
        Assert.Contains("t.meta.lastUpdated < TIMESTAMP '2024-01-11 00:00:00+00:00')", text);
        Assert.Contains("t.meta.lastUpdated < TIMESTAMP '2024-01-12 09:00:01+00:00')", text);
    }

    [Fact]
    public void A_repeating_date_looks_in_each_repeat() =>
        Assert.StartsWith(
            $"EXISTS (SELECT 1 FROM UNNEST(t.target) AS c1 WHERE ({FirstDay("c1.due.date")} >= DATE '2024-01-01'",
            Sql.Query("Goal?target-date=2024").Sql!.Readable.Split("\nWHERE ")[1]);

    [Fact]
    public void An_instant_column_is_compared_as_it_is() =>
        Assert.EndsWith("\nWHERE t.start < TIMESTAMP '2024-01-10 09:00:00+00:00'",
            Sql.Query("Appointment?date=lt2024-01-10T09:00:00Z").Sql!.Readable);

    [Theory]
    [InlineData("ge", "t.start >= TIMESTAMP '2024-01-10 09:00:00+00:00'")]
    [InlineData("le", "t.start < TIMESTAMP '2024-01-10 09:00:01+00:00'")]
    [InlineData("ne", "(t.start < TIMESTAMP '2024-01-10 09:00:00+00:00' OR t.start >= TIMESTAMP '2024-01-10 09:00:01+00:00')")]
    public void An_instant_is_one_point_so_ge_and_le_need_one_comparison(string prefix, string condition) =>
        Assert.EndsWith("\nWHERE " + condition, Sql.Query($"Appointment?date={prefix}2024-01-10T09:00:00Z").Sql!.Readable);

    [Theory]
    [InlineData("9999", "<= DATE '9999-12-31')")]
    [InlineData("gt9999", "> DATE '9999-12-31'")]
    [InlineData("sa9999-12-31", "> DATE '9999-12-31'")]
    [InlineData("lt0001", "< DATE '0001-01-01'")]
    public void A_range_at_the_end_of_the_calendar_still_has_sql(string value, string end) =>
        Assert.EndsWith(end, Sql.Query("Patient?birthdate=" + value).Sql!.Readable);

    [Fact]
    public void A_time_past_the_end_of_the_calendar_in_utc_still_has_sql()
    {
        var text = Sql.Query("Patient?_lastUpdated=9999-12-31T23:00:00-05:00").Sql!.Readable;
        Assert.EndsWith("(t.meta.lastUpdated > TIMESTAMP '9999-12-31 23:59:59.999999+00:00' AND t.meta.lastUpdated <= TIMESTAMP '9999-12-31 23:59:59.999999+00:00')", text);
    }

    [Theory]
    [InlineData("Patient?birthdate=1975", "1975")]
    [InlineData("Patient?_lastUpdated=2024-01-10T09:00", "09:00")]
    [InlineData("Observation?date=2024-01-10", "2024")]
    public void Messages_never_repeat_a_value(string query, string value) =>
        Assert.All(Sql.Query(query).Messages, m => Assert.DoesNotContain(value, m.Text, StringComparison.Ordinal));

    public static TheoryData<SearchValue[], string> BadValues => new()
    {
        { [new OrderedValue(null, "SECRET")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(Prefix.Gt, "2024-13")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(null, "2023-02-29")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(null, "2024-01-10T24:00:00Z")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(null, "2024-01-10T09:00:00+15:00")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(null, "0000")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(null, "2024-01-10T09:00:00.1234567Z")], "birthdate has no SQL. SQL keeps times to the microsecond." },
        { [new TextValue("2024")], "birthdate has no SQL. It takes a date." },
        { [new OrderedValue(null, "1975"), new OrderedValue(null, "SECRET'")], "birthdate has no SQL. It takes a date." },
        { [], "birthdate has no SQL. It has no value." },
        { [new OrderedValue((Prefix)42, "1975")], "birthdate has no SQL. Its prefix is not known." },
    };

    [Fact]
    public void Eq_in_a_direct_request_is_the_same_as_no_prefix()
    {
        var none = Write("Patient", "birthdate", new OrderedValue(null, "1975")).Sql!;
        var eq = Write("Patient", "birthdate", new OrderedValue(Prefix.Eq, "1975")).Sql!;
        Assert.Equal(none.Readable, eq.Readable);
        Assert.Equal(none.Parameters, eq.Parameters);
    }

    [Theory]
    [MemberData(nameof(BadValues))]
    public void A_bad_value_in_a_direct_request_is_an_error_that_never_repeats_it(SearchValue[] values, string message)
    {
        var result = Write("Patient", "birthdate", values);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages);
        Assert.Equal((Severity.Error, BigQueryMessageCodes.NotInSql, message, 0, 0), (error.Severity, error.Code, error.Text, error.Start, error.Length));
    }

    [Fact]
    public void A_modifier_in_a_direct_request_is_an_error()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"),
            [new ParameterCriterion([], "birthdate", Modifier.Not, [new OrderedValue(null, "1975")])], [], new ResultOptions());
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
        Assert.Null(result.Sql);
        Assert.Equal("birthdate:not has no SQL.", Assert.Single(result.Messages).Text);
    }

    [Fact]
    public void Missing_is_still_written_centrally() =>
        Assert.EndsWith("\nWHERE t.period IS NULL", Sql.Query("Encounter?date:missing=true").Sql!.Readable);

    private static WriteResult Write(string type, string code, params SearchValue[] values)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope(type),
            [new ParameterCriterion([], code, null, [.. values])], [], new ResultOptions());
        return new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
    }

    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => now;
    }
}
