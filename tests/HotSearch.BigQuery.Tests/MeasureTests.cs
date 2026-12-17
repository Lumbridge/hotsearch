using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

// Averages, smallest and largest values. A measure takes single numbers only. A quantity measure is grouped by unit
// unless the sentence names one (R240).
public class MeasureTests
{
    private const string Unit = ",\n  r.unit_system AS unit_system,\n  r.unit_code AS unit_code,\n  r.unit AS unit,\n";

    // Every message of a translation and of its readings.
    private static List<Message> Messages(BigQueryTranslation result) =>
        [.. result.Messages.Concat(result.Readings.SelectMany(r => r.Messages))];

    private static BigQueryTranslation Success(string text)
    {
        var result = Sql.English(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {string.Join("; ", Messages(result).Select(m => m.Code + " " + m.Text))}");
        return result;
    }

    // The output names of the outer SELECT list, as written.
    private static List<string> OutputNames(string readable)
    {
        var start = readable.IndexOf("SELECT\n", StringComparison.Ordinal) + "SELECT\n".Length;
        var end = readable.IndexOf("\nFROM ", StringComparison.Ordinal);
        return [.. readable[start..end].Split('\n').Select(l => l.TrimEnd(',')).Select(l => l[(l.LastIndexOf(" AS ", StringComparison.Ordinal) + 4)..])];
    }

    // The WHERE of English inside the inner query, whose lines are indented by two spaces.
    private static string InnerWhere(string english) => Sql.Where(english).Replace("\n", "\n  ", StringComparison.Ordinal);

    private static WriteResult Write(string type, Breakdown breakdown, params Criterion[] criteria) =>
        new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions { Dataset = Sql.Dataset }, FixedClock.Default)
            .Write(new SearchRequest(FhirVersion.R4, new TypeScope(type), [.. criteria], [], new ResultOptions { Breakdown = breakdown }));

    [Fact]
    public void Average_by_month()
    {
        var readable = Success("average value of observations with code SNOMED 364075005 by month").Sql!.Readable;

        Assert.StartsWith(
            "SELECT\n  r.date_month AS date_month" + Unit + "  AVG(r.value) AS average_value\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    COALESCE(IF(LENGTH(t.effective.dateTime) >= 7, ",
            readable);
        Assert.Contains(
            ", 'UTC')) AS date_month,\n"
            + "    IF(t.value.quantity.comparator IS NULL, t.value.quantity.value, NULL) AS value,\n"
            + "    t.value.quantity.system AS unit_system,\n    t.value.quantity.code AS unit_code,\n    t.value.quantity.unit AS unit\n"
            + "  FROM `my-project.fhir_export.Observation` AS t\n  WHERE ",
            readable);
        Assert.EndsWith(
            InnerWhere("observations with code SNOMED 364075005")
            + "\n) AS r\nGROUP BY 1, 2, 3, 4\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST, 4 ASC NULLS LAST",
            readable);
    }

    // A quantity measure with no named unit has a row for each unit. Values in mm[Hg] and in kPa are never averaged
    // together.
    [Theory]
    [InlineData("average value of observations", 0)]
    [InlineData("average value of observations by status", 1)]
    [InlineData("smallest and largest value of observations with code SNOMED 271649006 by patient", 1)]
    [InlineData("average value of observations by code", 2)]
    [InlineData("average length of encounters by class", 2)]
    [InlineData("largest onset age of conditions by month of onset date", 1)]
    public void Units_are_never_mixed(string text, int groups)
    {
        var readable = Success(text).Sql!.Readable;

        var names = OutputNames(readable);
        Assert.Equal(["unit_system", "unit_code", "unit"], names.Skip(groups).Take(3));
        var positions = string.Join(", ", Enumerable.Range(1, groups + 3));
        Assert.Contains("\nGROUP BY " + positions + "\nORDER BY ", readable, StringComparison.Ordinal);
        Assert.Matches(@"\n    t\.[a-zA-Z.]+\.system AS unit_system,\n    t\.[a-zA-Z.]+\.code AS unit_code,\n    t\.[a-zA-Z.]+\.unit AS unit\n", readable);
    }

    // A unit with a system compares the system and the code, as a quantity search does. A value with another code and
    // the unit text mm[Hg] is not in the average.
    [Fact]
    public void A_named_unit()
    {
        const string unit = "t.value.quantity.system = 'http://unitsofmeasure.org' AND t.value.quantity.code = 'mm[Hg]'";
        var result = Success("average value in UCUM mm[Hg] of observations with code SNOMED 271649006");

        var sql = result.Sql!;
        Assert.Equal(
            "SELECT\n  AVG(r.value) AS average_value\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    IF(t.value.quantity.comparator IS NULL, t.value.quantity.value, NULL) AS value\n"
            + "  FROM `my-project.fhir_export.Observation` AS t"
            + InnerWhere("observations with code SNOMED 271649006")
            + "\n    AND " + unit
            + "\n) AS r",
            sql.Readable);
        Assert.DoesNotContain("unit_system", sql.Readable, StringComparison.Ordinal);
        Assert.DoesNotContain("GROUP BY", sql.Readable, StringComparison.Ordinal);
        Assert.EndsWith("\n    AND t.value.quantity.system = @p3 AND t.value.quantity.code = @p4\n) AS r", sql.Parameterized);
        Assert.Equal(
            [new SqlParameter("p3", "STRING", "http://unitsofmeasure.org"), new SqlParameter("p4", "STRING", "mm[Hg]")],
            sql.Parameters.Skip(2));
        Assert.Contains(unit, Sql.Query("Observation?value-quantity=120|http://unitsofmeasure.org|mm[Hg]").Sql!.Readable, StringComparison.Ordinal);
    }

    // A unit with no system matches the code or the unit text, as a quantity search does.
    [Fact]
    public void A_named_unit_with_no_system()
    {
        const string unit = "(t.value.quantity.code = 'mmHg' OR t.value.quantity.unit = 'mmHg')";
        var readable = Success("average value in \"mmHg\" of observations").Sql!.Readable;

        Assert.EndsWith("\n  WHERE " + unit + "\n) AS r", readable);
        Assert.Contains(unit, Sql.Query("Observation?value-quantity=120||mmHg").Sql!.Readable, StringComparison.Ordinal);
    }

    [Fact]
    public void Smallest_and_largest_by_patient()
    {
        var readable = Success("smallest and largest value of observations with code SNOMED 271649006 by patient").Sql!.Readable;

        Assert.StartsWith(
            "SELECT\n  r.patient AS patient" + Unit + "  MIN(r.value) AS smallest_value,\n  MAX(r.value) AS largest_value\nFROM (\n"
            + "  SELECT DISTINCT\n    t.id AS id,\n    t.subject.patientId AS patient,\n",
            readable);
        Assert.Equal(["patient", "unit_system", "unit_code", "unit", "smallest_value", "largest_value"], OutputNames(readable));
    }

    [Fact]
    public void A_comparator_is_left_out()
    {
        var result = Success("average length of encounters");

        Assert.Equal(
            "SELECT\n  r.unit_system AS unit_system,\n  r.unit_code AS unit_code,\n  r.unit AS unit,\n  AVG(r.value) AS average_length\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    IF(t.length.comparator IS NULL, t.length.value, NULL) AS value,\n"
            + "    t.length.system AS unit_system,\n    t.length.code AS unit_code,\n    t.length.unit AS unit\n"
            + "  FROM `my-project.fhir_export.Encounter` AS t\n) AS r\n"
            + "GROUP BY 1, 2, 3\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST",
            result.Sql!.Readable);
        var note = Assert.Single(Messages(result));
        Assert.Equal((Severity.Note, BigQueryMessageCodes.NotASingleNumber), (note.Severity, note.Code));
        Assert.Contains("comparator", note.Text, StringComparison.Ordinal);
    }

    // A record with two equal codings has one row in its group. The inner query keeps each record and group once.
    [Fact]
    public void A_record_counts_once_in_each_group()
    {
        var result = Success("average value of observations by code");

        var readable = result.Sql!.Readable;
        Assert.Contains(
            "\nFROM (\n  SELECT DISTINCT\n    t.id AS id,\n    g1.system AS code_system,\n    g1.code AS code_code,\n"
            + "    IF(t.value.quantity.comparator IS NULL, t.value.quantity.value, NULL) AS value,\n",
            readable,
            StringComparison.Ordinal);
        Assert.Contains(
            "\n  FROM `my-project.fhir_export.Observation` AS t\n"
            + "  LEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT c1.system, c1.code FROM UNNEST(t.code.coding) AS c1 WHERE c1.system IS NOT NULL OR c1.code IS NOT NULL)) AS g1\n"
            + ") AS r\n",
            readable,
            StringComparison.Ordinal);
        Assert.Contains(Messages(result), m => m.Code == BigQueryMessageCodes.CountsInEachGroup);
    }

    [Fact]
    public void Top_orders_by_the_first_measure()
    {
        var sql = Success("average value of observations by patient, top 5").Sql!;

        Assert.Equal(["patient", "unit_system", "unit_code", "unit", "average_value"], OutputNames(sql.Readable));
        Assert.EndsWith(
            "\n) AS r\nGROUP BY 1, 2, 3, 4\nORDER BY 5 DESC, 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST, 4 ASC NULLS LAST\nLIMIT 5",
            sql.Readable);
        Assert.EndsWith("\nLIMIT @p1", sql.Parameterized);
    }

    // A SampledData is not a single number. The rest of value-quantity is measured.
    [Fact]
    public void A_sampled_data_is_left_out()
    {
        var result = Success("average value of observations");

        Assert.DoesNotContain("sampledData", result.Sql!.Readable, StringComparison.Ordinal);
        var notes = Messages(result).Where(m => m.Code == BigQueryMessageCodes.NotASingleNumber).ToList();
        Assert.All(notes, n => Assert.Equal(Severity.Note, n.Severity));
        Assert.Contains(notes, n => n.Text.Contains("SampledData", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Text.Contains("comparator", StringComparison.Ordinal));
    }

    // Condition onset-age is an Age or a Range. The Range is left out.
    [Fact]
    public void A_range_is_left_out()
    {
        var result = Success("average onset age of conditions");

        var readable = result.Sql!.Readable;
        Assert.Contains("\n    IF(t.onset.age.comparator IS NULL, t.onset.age.value, NULL) AS value,\n    t.onset.age.system AS unit_system,\n", readable, StringComparison.Ordinal);
        Assert.DoesNotContain("range", readable, StringComparison.Ordinal);
        Assert.Contains(Messages(result), m => m is { Severity: Severity.Note, Code: BigQueryMessageCodes.NotASingleNumber } && m.Text.Contains("Range", StringComparison.Ordinal));
    }

    // A number has no unit. It needs no unit group.
    [Fact]
    public void A_number_has_no_unit()
    {
        var result = Success("average factor override of charge items");

        Assert.Equal(
            "SELECT\n  AVG(r.value) AS average_factor_override\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    t.factorOverride AS value\n  FROM `my-project.fhir_export.ChargeItem` AS t\n) AS r",
            result.Sql!.Readable);
        Assert.Empty(Messages(result));
    }

    [Fact]
    public void Money_is_grouped_by_currency()
    {
        var result = Success("largest price override of charge items");

        Assert.Equal(
            "SELECT\n  r.currency AS currency,\n  MAX(r.value) AS largest_price_override\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    t.priceOverride.value AS value,\n    t.priceOverride.currency AS currency\n"
            + "  FROM `my-project.fhir_export.ChargeItem` AS t\n) AS r\nGROUP BY 1\nORDER BY 1 ASC NULLS LAST",
            result.Sql!.Readable);
        Assert.Empty(Messages(result));
    }

    [Fact]
    public void A_named_currency()
    {
        var readable = Success("average price override in \"GBP\" of charge items").Sql!.Readable;

        Assert.EndsWith("\n  WHERE t.priceOverride.currency = 'GBP'\n) AS r", readable);
        Assert.DoesNotContain("AS currency", readable, StringComparison.Ordinal);
    }

    // A record can have several components. A condition on the component picks out the ones to measure (R241).
    // UK Core: a blood pressure panel holds the systolic pressure (SNOMED CT 271649006) in a component.
    [Fact]
    public void Average_component_value()
    {
        var sql = Success("average component value of observations with component code SNOMED 271649006 by month").Sql!;

        var readable = sql.Readable;
        Assert.StartsWith(
            "SELECT\n  r.date_month AS date_month" + Unit + "  AVG(r.value) AS average_component_value\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    m1_part AS part,\n    COALESCE(IF(LENGTH(t.effective.dateTime) >= 7, ",
            readable);
        Assert.Contains(
            ", 'UTC')) AS date_month,\n"
            + "    IF(m1.value.quantity.comparator IS NULL, m1.value.quantity.value, NULL) AS value,\n"
            + "    m1.value.quantity.system AS unit_system,\n    m1.value.quantity.code AS unit_code,\n    m1.value.quantity.unit AS unit\n"
            + "  FROM `my-project.fhir_export.Observation` AS t\n"
            + "  CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part\n  WHERE ",
            readable);
        Assert.EndsWith(
            InnerWhere("observations with component code SNOMED 271649006")
            + "\n    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE c3.system = 'http://snomed.info/sct' AND c3.code = '271649006')"
            + "\n) AS r\nGROUP BY 1, 2, 3, 4\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST, 4 ASC NULLS LAST",
            readable);
        Assert.Contains("\n    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE c3.system = @p3 AND c3.code = @p4)\n) AS r\n", sql.Parameterized, StringComparison.Ordinal);
    }

    // Each picked part counts. Two components with the same value are two rows of the inner query: its part number
    // keeps them apart. A component that the condition does not pick, such as the diastolic pressure, is never measured.
    [Fact]
    public void Only_the_picked_parts_are_measured()
    {
        var result = Success("average component value of observations with component code SNOMED 271649006");

        Assert.Equal(
            "SELECT\n  r.unit_system AS unit_system,\n  r.unit_code AS unit_code,\n  r.unit AS unit,\n  AVG(r.value) AS average_component_value\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    m1_part AS part,\n"
            + "    IF(m1.value.quantity.comparator IS NULL, m1.value.quantity.value, NULL) AS value,\n"
            + "    m1.value.quantity.system AS unit_system,\n    m1.value.quantity.code AS unit_code,\n    m1.value.quantity.unit AS unit\n"
            + "  FROM `my-project.fhir_export.Observation` AS t\n"
            + "  CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part\n"
            + "  WHERE EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE EXISTS (SELECT 1 FROM UNNEST(c1.code.coding) AS c2 WHERE c2.system = 'http://snomed.info/sct' AND c2.code = '271649006'))\n"
            + "    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE c3.system = 'http://snomed.info/sct' AND c3.code = '271649006')\n"
            + ") AS r\nGROUP BY 1, 2, 3\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST",
            result.Sql!.Readable);
        Assert.Contains(Messages(result), m => m.Code == BigQueryMessageCodes.NotASingleNumber && m.Text.Contains("SampledData", StringComparison.Ordinal));
    }

    // English with a component code and a component value is one composite condition. Both parts are on the same
    // component. That component is the one measured.
    [Fact]
    public void A_composite_condition_picks_out_a_part()
    {
        var readable = Success("average component value of observations with component code SNOMED 271649006 and component value over 100").Sql!.Readable;

        Assert.Contains("\n  CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part\n", readable, StringComparison.Ordinal);
        Assert.EndsWith(
            InnerWhere("observations with component code SNOMED 271649006 and component value over 100")
            + "\n    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE c3.system = 'http://snomed.info/sct' AND c3.code = '271649006')"
            + " AND CASE WHEN m1.value.quantity.comparator IS NULL THEN m1.value.quantity.value > 100"
            + " WHEN m1.value.quantity.comparator = '<' THEN m1.value.quantity.value > 100"
            + " WHEN m1.value.quantity.comparator = '<=' THEN m1.value.quantity.value > 100"
            + " WHEN m1.value.quantity.comparator = '>=' THEN m1.value.quantity.value IS NOT NULL"
            + " WHEN m1.value.quantity.comparator = '>' THEN m1.value.quantity.value IS NOT NULL ELSE FALSE END"
            + "\n) AS r\nGROUP BY 1, 2, 3\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST",
            readable);
    }

    // A unit named in the measure is compared on the picked part.
    [Fact]
    public void A_named_unit_on_a_picked_part()
    {
        var readable = Success("average component value in UCUM mm[Hg] of observations with component code SNOMED 271649006").Sql!.Readable;

        Assert.EndsWith(
            "\n    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE c3.system = 'http://snomed.info/sct' AND c3.code = '271649006')"
            + "\n    AND m1.value.quantity.system = 'http://unitsofmeasure.org' AND m1.value.quantity.code = 'mm[Hg]'\n) AS r",
            readable);
        Assert.DoesNotContain("unit_system", readable, StringComparison.Ordinal);
    }

    // A record can have several components. With no condition on a component, which of them to measure is not known.
    // The message names a parameter to use and never a value. No suggestion is given: it would need a value.
    [Theory]
    [InlineData("average component value of observations")]
    [InlineData("average component value of observations with code SNOMED 75367002 by month")]
    public void A_part_needs_a_condition(string text)
    {
        var result = Sql.English(text);

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(BigQueryMessageCodes.MeasureNeedsPart, error.Code);
        Assert.Equal(
            "A record can have several values of component-value-quantity. Add a condition that picks out the part to measure, such as with component code.",
            error.Text);
        Assert.DoesNotContain("75367002", error.Text, StringComparison.Ordinal);
        Assert.Empty(error.Suggestions);
    }

    // Only a plain condition picks out a part. A modifier changes what the condition says about the component.
    [Theory]
    [InlineData(Modifier.Not)]
    [InlineData(Modifier.Missing)]
    public void A_condition_with_a_modifier_picks_out_no_part(Modifier modifier)
    {
        SearchValue value = modifier == Modifier.Missing ? new BooleanValue(false) : new TokenValue("http://snomed.info/sct", "271649006");
        var breakdown = new Breakdown([], [new Measure(MeasureKind.Average, "component-value-quantity")], null);

        var result = Write("Observation", breakdown, new ParameterCriterion([], "component-code", modifier, [value]));

        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(
            (BigQueryMessageCodes.MeasureNeedsPart,
                "A record can have several values of component-value-quantity. A condition with a modifier picks out no part. "
                + "Add a condition that picks out the part to measure, such as with component code."),
            (error.Code, error.Text));
    }

    // Two conditions on the part would both have to hold on one component. A panel with a component of each code would
    // then give no rows and no message.
    [Fact]
    public void Several_conditions_on_the_part_are_not_in_sql()
    {
        var result = Sql.English("average component value of observations with component code SNOMED 271649006 and with component code SNOMED 72313002");

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(
            (BigQueryMessageCodes.NotInSql,
                "A measure of component-value-quantity has no SQL with several conditions on its parts. Only one condition may "
                + "pick out the parts. To measure the parts with any of several codes, join the codes with \"or\" in one condition."),
            (error.Code, error.Text));
        Assert.Empty(error.Suggestions);
    }

    // The values of one condition are alternatives. Each part with any of them counts.
    [Fact]
    public void One_condition_with_or_picks_out_each_part()
    {
        var readable = Success("average component value of observations with component code SNOMED 271649006 or 72313002").Sql!.Readable;

        Assert.Contains(
            "\n    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE (c3.system = 'http://snomed.info/sct' AND c3.code = '271649006'"
            + " OR c3.system = 'http://snomed.info/sct' AND c3.code = '72313002'))\n) AS r\n",
            readable,
            StringComparison.Ordinal);
    }

    // A count next to a measure over parts counts the records with a picked part. A record with two picked parts counts
    // once.
    [Fact]
    public void A_count_with_an_average_over_parts()
    {
        var breakdown = new Breakdown([], [new Measure(MeasureKind.Count, null), new Measure(MeasureKind.Average, "component-value-quantity")], null);

        var result = Write("Observation", breakdown, new ParameterCriterion([], "component-code", null, [new TokenValue("http://snomed.info/sct", "271649006")]));

        Assert.StartsWith(
            "SELECT\n  r.unit_system AS unit_system,\n  r.unit_code AS unit_code,\n  r.unit AS unit,\n"
            + "  COUNT(DISTINCT r.id) AS count,\n  AVG(r.value) AS average_component_value\n"
            + "FROM (\n  SELECT DISTINCT\n    t.id AS id,\n    m1_part AS part,\n",
            result.Sql!.Readable);
        Assert.Contains("\n  CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part\n", result.Sql.Readable, StringComparison.Ordinal);
    }

    // A group by a parameter on the measured part would group each record by the codes of all its components. The
    // value of the picked part would then be in the row of another component's code.
    [Theory]
    [InlineData("average component value of observations with component code SNOMED 271649006 by component code", "component-code")]
    [InlineData("average component value of observations with component code SNOMED 271649006 by combo code", "combo-code")]
    public void A_group_on_the_measured_part_is_not_in_sql(string text, string group)
    {
        var result = Sql.English(text);

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(
            (BigQueryMessageCodes.NotInSql, $"A group by {group} on the measured part of component-value-quantity has no SQL. It would group by every part of a record."),
            (error.Code, error.Text));
        Assert.DoesNotContain("271649006", error.Text, StringComparison.Ordinal);
    }

    // A group on the record, such as its code, is not on the part.
    [Fact]
    public void A_group_on_the_record_keeps_a_picked_part()
    {
        var readable = Success("average component value of observations with component code SNOMED 271649006 by code").Sql!.Readable;

        Assert.Contains("\n  CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part\n  LEFT JOIN UNNEST(", readable, StringComparison.Ordinal);
        Assert.Contains("\n    t.id AS id,\n    m1_part AS part,\n    g1.system AS code_system,\n", readable, StringComparison.Ordinal);
    }

    // combo-value-quantity is the observation's own value or the value of a component. A record can have both.
    [Fact]
    public void A_mixed_parameter_is_not_in_sql()
    {
        var result = Sql.English("average combo value of observations with combo code SNOMED 271649006");

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(
            (BigQueryMessageCodes.NotInSql, "A measure of combo-value-quantity has no SQL. It mixes a value of the record with values of its parts."),
            (error.Code, error.Text));
    }

    // A count next to another measure counts the records of each group in the inner query.
    [Fact]
    public void A_count_with_an_average()
    {
        var breakdown = new Breakdown([new Grouping("status", null, null)], [new Measure(MeasureKind.Count, null), new Measure(MeasureKind.Average, "value-quantity")], null);

        var result = Write("Observation", breakdown);

        Assert.StartsWith(
            "SELECT\n  r.status AS status" + Unit + "  COUNT(DISTINCT r.id) AS count,\n  AVG(r.value) AS average_value\nFROM (\n",
            result.Sql!.Readable);
    }

    // One inner value column holds the values of one parameter in one unit. Condition onset-age and abatement-age are
    // each one Age for a record.
    [Theory]
    [InlineData("onset-age", "a")]
    [InlineData("abatement-age", null)]
    public void Measures_of_one_parameter_in_one_unit_only(string code, string? unit)
    {
        var breakdown = new Breakdown([], [new Measure(MeasureKind.Smallest, "onset-age"), new Measure(MeasureKind.Largest, code, null, unit)], null);

        var result = Write("Condition", breakdown);

        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(
            (BigQueryMessageCodes.NotInSql, "A breakdown has SQL only for measures of one parameter in one unit."),
            (error.Code, error.Text));
    }

    // A kind that MeasureKind does not have is an error, never an exception.
    [Fact]
    public void A_measure_of_a_kind_that_is_not_known_is_not_in_sql()
    {
        var breakdown = new Breakdown([new Grouping("status", null, null)], [new Measure((MeasureKind)99, "value-quantity")], 5);

        var result = Write("Observation", breakdown);

        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal((BigQueryMessageCodes.NotInSql, "A measure of a kind that is not known has no SQL."), (error.Code, error.Text));
    }

    // A top N over unit groups ranks numbers of different units against each other. A named unit or a number has one
    // unit only.
    [Theory]
    [InlineData("average value of observations by patient, top 5", true)]
    [InlineData("smallest and largest value of observations by code, top 3", true)]
    [InlineData("largest price override of charge items by code, top 3", true)]
    [InlineData("average value in UCUM mm[Hg] of observations by patient, top 5", false)]
    [InlineData("average factor override of charge items by code, top 3", false)]
    [InlineData("average value of observations by patient", false)]
    public void A_top_over_units_has_a_note(string text, bool note)
    {
        var notes = Messages(Success(text)).Where(m => m.Code == BigQueryMessageCodes.RankedAcrossUnits).ToList();

        if (!note)
        {
            Assert.Empty(notes);
            return;
        }

        var only = Assert.Single(notes);
        Assert.Equal(Severity.Note, only.Severity);
        Assert.Equal("The top rows are ranked by their numbers whatever their unit. A unit named in the measure ranks one unit only.", only.Text);
    }
}
