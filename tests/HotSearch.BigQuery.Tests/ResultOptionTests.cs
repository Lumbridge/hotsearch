using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class ResultOptionTests
{
    private const string From = "\nFROM `my-project.fhir_export.Patient` AS t";

    // The first and the last TIMESTAMP that BigQuery holds.
    private const string FirstTimestamp = "TIMESTAMP '0001-01-01 00:00:00 UTC'";
    private const string LastTimestamp = "TIMESTAMP '9999-12-31 23:59:59.999999 UTC'";

    // A stored date or dateTime as a TIMESTAMP: the first or the last microsecond of its range, as DateSql writes it.
    // A date has no time.
    private static string Time(string x) => $"SAFE.PARSE_TIMESTAMP('%Y-%m-%dT%H:%M:%E*S%Ez', REPLACE({x}, 'Z', '+00:00'))";

    private static string FirstInstant(string x, bool time = true) =>
        $"CASE LENGTH({x}) WHEN 4 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y', {x}), 'UTC') WHEN 7 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y-%m', {x}), 'UTC') "
        + (time
            ? $"WHEN 10 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC') ELSE {Time(x)} END"
            : $"ELSE TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC') END");

    private static string LastInstant(string x, bool time = true) =>
        $"CASE LENGTH({x}) "
        + $"WHEN 4 THEN TIMESTAMP_ADD(TIMESTAMP(LAST_DAY(SAFE.PARSE_DATE('%Y', {x}), YEAR), 'UTC'), INTERVAL 86399999999 MICROSECOND) "
        + $"WHEN 7 THEN TIMESTAMP_ADD(TIMESTAMP(LAST_DAY(SAFE.PARSE_DATE('%Y-%m', {x}), MONTH), 'UTC'), INTERVAL 86399999999 MICROSECOND) "
        + (time
            ? $"WHEN 10 THEN TIMESTAMP_ADD(TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC'), INTERVAL 86399999999 MICROSECOND) "
              + $"ELSE TIMESTAMP_ADD({Time(x)}, INTERVAL (CAST(POW(10, 6 - LEAST(IFNULL(LENGTH(REGEXP_EXTRACT({x}, r'\\.([0-9]+)')), 0), 6)) AS INT64) - 1) MICROSECOND) END"
            : $"ELSE TIMESTAMP_ADD(TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR({x}, 1, 10)), 'UTC'), INTERVAL 86399999999 MICROSECOND) END");

    // A Period's end going down. With a start and no end it is ongoing: it sorts after every stored value.
    private static string PeriodEnd(string period) =>
        $"IF({period}.`end` IS NULL AND {period}.start IS NOT NULL, {LastTimestamp}, {LastInstant(period + ".`end`")})";

    [Theory]
    [InlineData("Patient?_sort=gender", "ORDER BY t.gender ASC")]
    [InlineData("Patient?_sort=-gender", "ORDER BY t.gender DESC")]
    [InlineData("Patient?_count=10", "LIMIT 10")]
    public void Options_become_clauses(string query, string expected) =>
        Assert.Contains(expected, Sql.Query(query).Sql!.Readable);

    [Fact]
    public void A_page_size_is_a_limit_with_a_note() =>
        Assert.Contains(Sql.Query("Patient?_count=10").Messages, m => m.Code == BigQueryMessageCodes.LimitNotPage);

    [Fact]
    public void Elements_select_columns() =>
        Assert.StartsWith("SELECT t.id, t.identifier, t.name\n", Sql.Query("Patient?_elements=identifier,name").Sql!.Readable);

    [Fact]
    public void Several_types_count_one_row_each() =>
        Assert.Equal(
            "SELECT 'Patient' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\nUNION ALL\nSELECT 'Observation' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Observation` AS t",
            Sql.Query("?_type=Patient,Observation&_summary=count").Sql!.Readable);

    [Theory]
    [InlineData("?_type=Patient,Observation")]
    [InlineData("?_lastUpdated=2024")]
    [InlineData("Patient/23/*")]
    public void Records_of_several_types_have_no_sql(string query) =>
        Assert.Contains(Sql.Query(query).Messages, m => m.Code == BigQueryMessageCodes.NotInSql);

    [Theory]
    [InlineData("Patient?_sort=family", "(SELECT MIN(c1.family) FROM UNNEST(t.name) AS c1) ASC NULLS LAST")]
    [InlineData("Patient?_sort=-family", "(SELECT MAX(c1.family) FROM UNNEST(t.name) AS c1) DESC NULLS LAST")]
    // A HumanName sorts by its family name. A repeating part of the path nests its UNNEST.
    [InlineData("Patient?_sort=name", "(SELECT MIN(c1.family) FROM UNNEST(t.name) AS c1) ASC NULLS LAST")]
    [InlineData("Patient?_sort=-given", "(SELECT MAX(c2) FROM UNNEST(t.name) AS c1, UNNEST(c1.given) AS c2) DESC NULLS LAST")]
    // A step condition goes in the WHERE of the subquery.
    [InlineData("Patient?_sort=phone", "(SELECT MIN(c1.value) FROM UNNEST(t.telecom) AS c1 WHERE c1.system = 'phone') ASC NULLS LAST")]
    [InlineData("Patient?_sort=identifier", "(SELECT MIN(c1.value) FROM UNNEST(t.identifier) AS c1) ASC NULLS LAST")]
    [InlineData("Patient?_sort=gender", "t.gender ASC NULLS LAST")]
    [InlineData("Patient?_sort=-active", "t.active DESC NULLS LAST")]
    [InlineData("Patient?_sort=-_id", "t.id DESC NULLS LAST")]
    [InlineData("Patient?_sort=_tag", "(SELECT MIN(c1.code) FROM UNNEST(t.meta.tag) AS c1) ASC NULLS LAST")]
    [InlineData("Patient?_sort=_profile", "(SELECT MIN(c1) FROM UNNEST(t.meta.profile) AS c1) ASC NULLS LAST")]
    [InlineData("Patient?_sort=address", "(SELECT MIN(c1.text) FROM UNNEST(t.address) AS c1) ASC NULLS LAST")]
    public void A_repeating_path_sorts_by_its_lowest_value_going_up_and_its_highest_going_down(string query, string key) =>
        Assert.Equal($"SELECT t.*{From}\nORDER BY {key}", Sql.Query(query).Sql!.Readable);

    [Fact]
    public void A_codeable_concept_sorts_by_the_codes_of_its_codings() =>
        Assert.EndsWith(
            "\nORDER BY (SELECT MIN(c1.code) FROM UNNEST(t.code.coding) AS c1) ASC NULLS LAST",
            Sql.Query("Observation?_sort=code").Sql!.Readable);

    [Fact]
    public void A_dated_choice_sorts_by_the_latest_end_of_its_types_going_down()
    {
        var result = Sql.Query("Observation?_sort=-date");
        Assert.Equal(
            "SELECT t.*\nFROM `my-project.fhir_export.Observation` AS t\nORDER BY (SELECT MAX(v) FROM UNNEST(["
            + LastInstant("t.effective.dateTime") + ", " + PeriodEnd("t.effective.period") + ", t.effective.instant"
            + "]) AS v) DESC NULLS LAST",
            result.Sql!.Readable);

        // A Timing has no point to sort by. A record with one sorts last.
        var warning = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.StartsWith("_sort by date ", warning.Text, StringComparison.Ordinal);
    }

    // A Period with an end and no start began before any stored value. With neither it has no value and sorts last.
    [Fact]
    public void A_period_sorts_by_its_start_going_up() =>
        Assert.Equal(
            "SELECT t.*\nFROM `my-project.fhir_export.Encounter` AS t\nORDER BY "
            + $"IF(t.period.start IS NULL AND t.period.`end` IS NOT NULL, {FirstTimestamp}, {FirstInstant("t.period.start")}) ASC NULLS LAST",
            Sql.Query("Encounter?_sort=date").Sql!.Readable);

    // An encounter in progress has a start and no end. Newest first puts it first.
    [Fact]
    public void A_period_sorts_by_its_end_going_down() =>
        Assert.Equal(
            "SELECT t.*\nFROM `my-project.fhir_export.Encounter` AS t\nORDER BY " + PeriodEnd("t.period") + " DESC NULLS LAST",
            Sql.Query("Encounter?_sort=-date").Sql!.Readable);

    // A partial date is a range like a dateTime. 1975 sorts before 1975-06-15 going up and after it going down.
    [Theory]
    [InlineData("Patient?_sort=birthdate", false)]
    [InlineData("Patient?_sort=-birthdate", true)]
    public void A_date_sorts_by_its_start_going_up_and_its_end_going_down(string query, bool descending) =>
        Assert.Equal(
            $"SELECT t.*{From}\nORDER BY "
            + (descending ? LastInstant("t.birthDate", time: false) + " DESC" : FirstInstant("t.birthDate", time: false) + " ASC") + " NULLS LAST",
            Sql.Query(query).Sql!.Readable);

    [Fact]
    public void A_date_time_sorts_by_its_start_going_up() =>
        Assert.EndsWith(
            "\nORDER BY " + FirstInstant("t.recordedDate") + " ASC NULLS LAST",
            Sql.Query("Condition?_sort=recorded-date").Sql!.Readable);

    [Fact]
    public void Several_keys_sort_in_order()
    {
        var sql = Sql.Query("Patient?_sort=birthdate,-_lastUpdated").Sql!;
        Assert.Equal($"SELECT t.*{From}\nORDER BY {FirstInstant("t.birthDate", time: false)} ASC NULLS LAST, t.meta.lastUpdated DESC NULLS LAST", sql.Readable);
        Assert.Empty(sql.Parameters);
    }

    [Theory]
    // A Range sorts by its low end going up and its high end going down. Each type is its own UNNEST.
    [InlineData("RiskAssessment?_sort=probability",
        "(SELECT MIN(v) FROM UNNEST([(SELECT MIN(c1.probability.decimal) FROM UNNEST(t.prediction) AS c1), "
        + "(SELECT MIN(c2.probability.`range`.low.value) FROM UNNEST(t.prediction) AS c2)]) AS v) ASC NULLS LAST")]
    [InlineData("RiskAssessment?_sort=-probability",
        "(SELECT MAX(v) FROM UNNEST([(SELECT MAX(c1.probability.decimal) FROM UNNEST(t.prediction) AS c1), "
        + "(SELECT MAX(c2.probability.`range`.high.value) FROM UNNEST(t.prediction) AS c2)]) AS v) DESC NULLS LAST")]
    [InlineData("Observation?_sort=value-quantity", "t.value.quantity.value ASC NULLS LAST")]
    public void Numbers_and_quantities_sort_by_their_value(string query, string key) =>
        Assert.EndsWith("\nORDER BY " + key, Sql.Query(query).Sql!.Readable);

    [Fact]
    public void A_sort_after_conditions_takes_the_next_alias()
    {
        var sql = Sql.Query("Patient?family=Smith&_sort=family").Sql!;
        Assert.EndsWith("\nORDER BY (SELECT MIN(c2.family) FROM UNNEST(t.name) AS c2) ASC NULLS LAST", sql.Readable);
        Assert.Contains("AS c1 WHERE", sql.Readable);
    }

    [Fact]
    public void A_step_condition_with_no_repeat_is_an_if()
    {
        var context = new WriterContext(Layout.For(FhirVersion.R4), FhirDefinitions.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default);
        var row = context.MainTableAlias("Patient");
        var sql = new SqlText();
        ColumnStep[] steps = [new("contact", false, new StepCondition("gender", "female")), new("name", false, null), new("family", false, null)];
        SortSql.WritePath(context, sql, row, steps, "MIN", (r, field) => context.Column(sql, r, field));
        Assert.Equal("IF(t.contact.gender = 'female', t.contact.name.family, NULL)", sql.ToQuery().Readable);
    }

    [Theory]
    [InlineData("Observation?_sort=subject", "subject")]
    [InlineData("Observation?_sort=code-value-quantity", "code-value-quantity")]
    // Group.characteristic.value is a CodeableConcept or a boolean. They have no common order.
    [InlineData("Group?_sort=value", "value")]
    // phonetic orders names by how they sound.
    [InlineData("Patient?_sort=phonetic", "phonetic")]
    public void A_sort_that_sql_cannot_give_exactly_has_no_sql(string query, string code)
    {
        var result = Sql.Query(query);
        Assert.Equal(Outcome.Failed, result.Outcome);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        Assert.StartsWith($"_sort by {code} has no SQL.", error.Text, StringComparison.Ordinal);
        Assert.Equal((0, 0), (error.Start, error.Length));
    }

    [Fact]
    public void The_smaller_limit_wins()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions { Count = 10, MaxResults = 5 });
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions { Dataset = Sql.Dataset }, FixedClock.Default).Write(request);
        Assert.Equal($"SELECT t.*{From}\nLIMIT 5", result.Sql!.Readable);
        Assert.Equal($"SELECT t.*{From}\nLIMIT @p1", result.Sql.Parameterized);
        Assert.Equal([new SqlParameter("p1", "INT64", "5")], result.Sql.Parameters);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.LimitNotPage && m.Severity == Severity.Note);
    }

    [Fact]
    public void A_maximum_alone_is_a_limit_with_no_note()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions { MaxResults = 50 });
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions { Dataset = Sql.Dataset }, FixedClock.Default).Write(request);
        Assert.Equal($"SELECT t.*{From}\nLIMIT 50", result.Sql!.Readable);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void A_limit_comes_after_the_sort()
    {
        var sql = Sql.Query("Patient?gender=female&_sort=gender&_count=10").Sql!;
        Assert.EndsWith("\nORDER BY t.gender ASC NULLS LAST\nLIMIT @p2", sql.Parameterized);
        Assert.Equal(new SqlParameter("p2", "INT64", "10"), sql.Parameters[^1]);
    }

    [Theory]
    [InlineData("Patient?_sort=birthdate&_summary=count", "_sort")]
    [InlineData("Patient?_count=10&_summary=count", "_count")]
    [InlineData("Patient?_elements=name&_summary=count", "_elements")]
    public void An_option_that_does_not_change_a_count_is_left_out_with_a_note(string query, string option)
    {
        var result = Sql.Query(query);
        Assert.Equal($"SELECT COUNT(*) AS count{From}", result.Sql!.Readable);
        var note = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.LeftOut);
        Assert.Equal(Severity.Note, note.Severity);
        Assert.StartsWith(option + " ", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.LimitNotPage);
    }

    [Fact]
    public void A_maximum_on_a_count_is_left_out_with_a_note()
    {
        // R4's core refuses _maxresults. The writer is called with the request itself.
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions { Summary = "count", MaxResults = 5 });
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions { Dataset = Sql.Dataset }, FixedClock.Default).Write(request);
        Assert.Equal($"SELECT COUNT(*) AS count{From}", result.Sql!.Readable);
        Assert.Empty(result.Sql.Parameters);
        var note = Assert.Single(result.Messages);
        Assert.Equal((Severity.Note, BigQueryMessageCodes.LeftOut), (note.Severity, note.Code));
        Assert.StartsWith("_maxresults ", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_count_of_several_types_fails_when_one_type_has_no_sql()
    {
        // AllergyIntolerance.patient is a column. Composition.patient is subject.where(resolve() is Patient) on a
        // reference to any type: it has none.
        Assert.NotNull(Sql.Query("AllergyIntolerance?patient=Patient/23&_summary=count").Sql);
        var result = Sql.Query("?_type=AllergyIntolerance,Composition&patient=Patient/23&_summary=count");
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        Assert.StartsWith("patient has no SQL.", Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_type_of_a_count_has_its_own_conditions()
    {
        var result = Sql.Query("?_type=Patient,Observation&_lastUpdated=gt2024-01-01&_summary=count");
        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Equal(
            "SELECT 'Patient' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\n"
            + "WHERE t.meta.lastUpdated >= TIMESTAMP '2024-01-02 00:00:00+00:00'\n"
            + "UNION ALL\n"
            + "SELECT 'Observation' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Observation` AS t\n"
            + "WHERE t.meta.lastUpdated >= TIMESTAMP '2024-01-02 00:00:00+00:00'",
            result.Sql!.Readable);
        Assert.Equal(["p1", "p2"], result.Sql.Parameters.Select(p => p.Name));
        Assert.Contains("\nWHERE t.meta.lastUpdated >= @p2", result.Sql.Parameterized);
    }

    [Fact]
    public void Each_type_of_a_count_takes_its_own_aliases() =>
        Assert.Equal(
            "SELECT 'Patient' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\n"
            + "WHERE EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE c1.code = 'x')\n"
            + "UNION ALL\n"
            + "SELECT 'Practitioner' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Practitioner` AS t\n"
            + "WHERE EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c2 WHERE c2.code = 'x')",
            Sql.Query("?_type=Patient,Practitioner&_tag=x&_summary=count").Sql!.Readable);

    [Fact]
    public void A_count_of_one_type_in_type_has_its_row() =>
        Assert.Equal(
            $"SELECT 'Patient' AS type, COUNT(*) AS count{From}",
            Sql.Query("?_type=Patient&_summary=count").Sql!.Readable);

    [Fact]
    public void Records_of_one_type_in_type_are_a_search_of_that_type() =>
        Assert.Equal($"SELECT t.*{From}\nORDER BY t.gender ASC NULLS LAST", Sql.Query("?_type=Patient&_sort=gender").Sql!.Readable);

    [Fact]
    public void A_count_of_every_type_has_no_sql() =>
        Assert.Contains(Sql.Query("?_summary=count").Messages, m => m.Code == BigQueryMessageCodes.NotInSql);

    [Fact]
    public void Options_on_a_count_of_several_types_are_left_out_with_a_note()
    {
        var result = Sql.Query("?_type=Patient,Observation&_summary=count&_sort=_lastUpdated&_count=5");
        Assert.DoesNotContain("ORDER BY", result.Sql!.Readable, StringComparison.Ordinal);
        Assert.DoesNotContain("LIMIT", result.Sql.Readable, StringComparison.Ordinal);
        Assert.Equal(["_sort", "_count"], result.Messages.Where(m => m.Code == BigQueryMessageCodes.LeftOut).Select(m => m.Text.Split(' ')[0]));
    }

    [Fact]
    public void Elements_select_the_id_and_each_named_column() =>
        Assert.Equal("SELECT t.id, t.deceased, t.name" + From, Sql.Query("Patient?_elements=deceased,name").Sql!.Readable);

    [Fact]
    public void Elements_name_each_column_once() =>
        Assert.Equal("SELECT t.id, t.name" + From, Sql.Query("Patient?_elements=id,name,Patient.name").Sql!.Readable);

    [Theory]
    // Google's tables keep extensions in columns named after them, not in one extension column.
    [InlineData("Patient?_elements=name,extension")]
    [InlineData("Patient?_elements=Observation.code")]
    public void An_element_with_no_column_has_no_sql(string query)
    {
        var result = Sql.Query(query);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        Assert.StartsWith("_elements ", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("extension", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("code", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_request_lists_the_columns_its_sort_and_elements_use()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [],
            new ResultOptions { Elements = ["gender"], Sort = [new SortKey("family", false, null)] });
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
        Assert.Equal([("Patient", "id"), ("Patient", "gender"), ("Patient", "name.family"), ("Patient", "name")], result.UsedColumns);
    }

    [Fact]
    public void Bad_options_never_throw()
    {
        var writer = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default);
        foreach (var options in new[]
        {
            new ResultOptions { Count = -1 },
            new ResultOptions { MaxResults = int.MinValue },
            new ResultOptions { Elements = ["", "a.b.c", "name`x", "Patient."] },
            new ResultOptions { Sort = [new SortKey("", false, null), new SortKey("no-such", true, null), new SortKey("family", false, Modifier.Text)] },
        })
        {
            var result = writer.Write(new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], options));
            Assert.Null(result.Sql);
            Assert.All(result.Messages, m => Assert.Equal((BigQueryMessageCodes.NotInSql, 0, 0), (m.Code, m.Start, m.Length)));
        }
    }
}
