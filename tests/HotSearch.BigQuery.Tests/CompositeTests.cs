using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class CompositeTests
{
    private static readonly Layout R4 = Layout.For(FhirVersion.R4);

    private static string Where(string query) => Where(Sql.Query(query));

    private static string Where(BigQueryTranslation result)
    {
        Assert.True(result.Sql is not null, string.Join(" ", result.Messages.Select(m => m.Text)));
        var text = result.Sql!.Readable;
        return text[(text.IndexOf("\nWHERE ", StringComparison.Ordinal) + 7)..];
    }

    private static Message NoSql(string query)
    {
        var result = Sql.Query(query);
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        var message = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        Assert.Equal(Severity.Error, message.Severity);
        Assert.Equal((0, 0), (message.Start, message.Length));
        return message;
    }

    // A SNOMED CT code in the CodeableConcept code under a row.
    private static string Snomed(string row, string alias, string code) =>
        $"EXISTS (SELECT 1 FROM UNNEST({row}.code.coding) AS {alias} WHERE {alias}.system = 'http://snomed.info/sct' AND {alias}.code = '{code}')";

    // gt on a Quantity that may have a comparator.
    private static string Above(string quantity, string number) =>
        $"CASE WHEN {quantity}.comparator IS NULL THEN {quantity}.value > {number} "
        + $"WHEN {quantity}.comparator = '<' THEN {quantity}.value > {number} "
        + $"WHEN {quantity}.comparator = '<=' THEN {quantity}.value > {number} "
        + $"WHEN {quantity}.comparator = '>=' THEN {quantity}.value IS NOT NULL "
        + $"WHEN {quantity}.comparator = '>' THEN {quantity}.value IS NOT NULL ELSE FALSE END";

    [Fact]
    public void Both_parts_are_on_the_same_component()
    {
        var text = Sql.Query("Observation?component-code-value-quantity=http://snomed.info/sct|271649006$gt100").Sql!.Readable;
        Assert.Equal(1, text.Split("UNNEST(t.component)").Length - 1);
        Assert.Contains("> 100", text);
    }

    [Fact]
    public void Parts_on_the_root_are_and() =>
        Assert.Contains("AND", Sql.Query("Observation?code-value-quantity=http://snomed.info/sct|364075005$gt100").Sql!.Readable);

    [Fact]
    public void The_parts_of_a_component_are_inside_one_exists_over_it() =>
        Assert.Equal(
            $"EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE {Snomed("c1", "c2", "271649006")} AND {Above("c1.value.quantity", "100")})",
            Where("Observation?component-code-value-quantity=http://snomed.info/sct|271649006$gt100"));

    [Fact]
    public void The_parts_of_the_resource_itself_are_joined_on_the_table_row() =>
        Assert.Equal(
            $"{Snomed("t", "c1", "364075005")} AND {Above("t.value.quantity", "100")}",
            Where("Observation?code-value-quantity=http://snomed.info/sct|364075005$gt100"));

    [Fact]
    public void A_composite_on_the_resource_and_its_components_is_the_or_of_both() =>
        // combo-code-value-quantity is Observation | Observation.component. Each element takes both parts.
        Assert.Equal(
            $"(({Snomed("t", "c1", "271649006")} AND {Above("t.value.quantity", "100")}) OR "
            + $"EXISTS (SELECT 1 FROM UNNEST(t.component) AS c2 WHERE {Snomed("c2", "c3", "271649006")} AND {Above("c2.value.quantity", "100")}))",
            Where("Observation?combo-code-value-quantity=http://snomed.info/sct|271649006$gt100"));

    [Fact]
    public void Two_values_are_the_or_of_their_parts_on_one_component() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE "
            + $"(({Snomed("c1", "c2", "271649006")} AND {Above("c1.value.quantity", "140")}) OR "
            + $"({Snomed("c1", "c3", "271650006")} AND {Above("c1.value.quantity", "90")})))",
            Where("Observation?component-code-value-quantity=http://snomed.info/sct|271649006$gt140,http://snomed.info/sct|271650006$gt90"));

    [Fact]
    public void Two_composite_criteria_may_match_two_components() =>
        Assert.Equal(
            $"EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE {Snomed("c1", "c2", "271649006")} AND {Above("c1.value.quantity", "140")})\n"
            + $"  AND EXISTS (SELECT 1 FROM UNNEST(t.component) AS c3 WHERE {Snomed("c3", "c4", "271650006")} AND {Above("c3.value.quantity", "90")})",
            Where("Observation?component-code-value-quantity=http://snomed.info/sct|271649006$gt140"
                + "&component-code-value-quantity=http://snomed.info/sct|271650006$gt90"));

    [Fact]
    public void A_systolic_blood_pressure_above_140_is_found_on_its_component() =>
        // UK Core: a blood pressure panel holds the systolic pressure (SNOMED CT 271649006) in a component, in mm[Hg].
        Assert.Equal(
            $"EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE {Snomed("c1", "c2", "271649006")} AND "
            + $"({Above("c1.value.quantity", "140")} AND c1.value.quantity.system = 'http://unitsofmeasure.org' AND c1.value.quantity.code = 'mm[Hg]'))",
            Where("Observation?component-code-value-quantity=http://snomed.info/sct|271649006$gt140|http://unitsofmeasure.org|mm[Hg]"));

    [Fact]
    public void English_about_a_component_puts_both_parts_on_one_component() =>
        Assert.Equal(
            $"EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE {Snomed("c1", "c2", "271649006")} AND {Above("c1.value.quantity", "140")})",
            Where(Sql.English("observations with component code http://snomed.info/sct|271649006 and component value over 140")));

    [Fact]
    public void A_component_with_several_paths_is_the_or_of_them() =>
        // context-quantity is value.as(Quantity) | value.as(Range) on a UsageContext.
        Assert.Equal(
            "EXISTS (SELECT 1 FROM UNNEST(t.useContext) AS c1 WHERE c1.code.system = 'http://terminology.hl7.org/CodeSystem/usage-context-type' AND c1.code.code = 'age' AND "
            + "(CASE WHEN c1.value.quantity.comparator IS NULL THEN c1.value.quantity.value > 18 "
            + "WHEN c1.value.quantity.comparator = '<' THEN c1.value.quantity.value > 18 "
            + "WHEN c1.value.quantity.comparator = '<=' THEN c1.value.quantity.value > 18 "
            + "WHEN c1.value.quantity.comparator = '>=' THEN c1.value.quantity.value IS NOT NULL "
            + "WHEN c1.value.quantity.comparator = '>' THEN c1.value.quantity.value IS NOT NULL ELSE FALSE END OR "
            + "(c1.value.`range`.high.value > 18 OR (c1.value.`range`.high.value IS NULL AND c1.value.`range`.low.value IS NOT NULL))))",
            Where("PlanDefinition?context-type-quantity=http://terminology.hl7.org/CodeSystem/usage-context-type|age$gt18"));

    [Fact]
    public void A_component_with_no_column_gives_the_composite_no_sql() =>
        // The chromosome part is %resource.referenceSeq.chromosome: on the resource, not on the variant. It is never
        // written on the variant.
        Assert.Equal(
            "chromosome-variant-coordinate has no SQL. Google's tables have no column for %resource.referenceSeq.chromosome.",
            NoSql("MolecularSequence?chromosome-variant-coordinate=7$gt100$lt200").Text);

    [Fact]
    public void A_part_that_its_writer_refuses_gives_the_composite_no_sql() =>
        // Combining marks alone leave nothing to search once they are folded away.
        Assert.Equal(
            "code-value-string has no SQL. It has an empty value.",
            NoSql("Observation?code-value-string=http://snomed.info/sct|364075005$\u0301").Text);

    [Fact]
    public void A_part_on_an_element_type_that_its_writer_does_not_search_is_left_out_with_a_warning()
    {
        // characteristic-value's value part is a token on Group.characteristic.value: a CodeableConcept, a boolean, a
        // Quantity, a Range or a Reference. A token searches the first two.
        var result = Sql.Query("Group?characteristic-value=http://snomed.info/sct|263495000$true");
        var text = result.Sql!.Readable;
        Assert.Equal(
            "EXISTS (SELECT 1 FROM UNNEST(t.characteristic) AS c1 WHERE "
            + "EXISTS (SELECT 1 FROM UNNEST(c1.code.coding) AS c2 WHERE c2.system = 'http://snomed.info/sct' AND c2.code = '263495000') AND "
            + "(EXISTS (SELECT 1 FROM UNNEST(c1.value.codeableConcept.coding) AS c3 WHERE c3.code = 'true') OR c1.value.boolean = TRUE))",
            text[(text.IndexOf("\nWHERE ", StringComparison.Ordinal) + 7)..]);
        var warning = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
        Assert.Equal("characteristic-value is searched without its Quantity and Range and Reference values. SQL cannot search them.", warning.Text);
    }

    [Theory]
    [InlineData("Observation", "component-code-value-quantity", true, "ARRAY_LENGTH(t.component) = 0")]
    [InlineData("Observation", "component-code-value-quantity", false, "ARRAY_LENGTH(t.component) > 0")]
    [InlineData("MolecularSequence", "chromosome-window-coordinate", true, "t.referenceSeq IS NULL")]
    public void Missing_is_written_from_the_composite_element(string type, string code, bool missing, string expected)
    {
        // R4 has no :missing on a composite. A request built in code can still have it.
        Assert.Equal(Outcome.Failed, Sql.Query($"{type}?{code}:missing={(missing ? "true" : "false")}").Outcome);
        var text = Write(type, new ParameterCriterion([], code, Modifier.Missing, [new BooleanValue(missing)])).Sql!.Readable;
        Assert.Equal(expected, text[(text.IndexOf("\nWHERE ", StringComparison.Ordinal) + 7)..]);
    }

    [Fact]
    public void Missing_on_a_composite_of_the_resource_itself_has_no_sql()
    {
        var result = Write("Observation", new ParameterCriterion([], "code-value-quantity", Modifier.Missing, [new BooleanValue(true)]));
        Assert.Null(result.Sql);
        Assert.Equal("code-value-quantity:missing has no SQL. Its column is the whole resource.", Assert.Single(result.Messages).Text);
    }

    [Fact]
    public void A_composite_inside_a_chain_is_written_on_the_target_row()
    {
        var text = Where("DiagnosticReport?result.component-code-value-quantity=http://snomed.info/sct|271649006$gt140");
        Assert.StartsWith("t.id IN (SELECT ", text, StringComparison.Ordinal);
        Assert.Contains($"EXISTS (SELECT 1 FROM UNNEST(t3.component) AS c2 WHERE {Snomed("c2", "c3", "271649006")} AND {Above("c2.value.quantity", "140")})", text);
    }

    [Fact]
    public void A_modifier_on_a_composite_has_no_sql()
    {
        var result = Write("Observation", new ParameterCriterion([], "component-code-value-quantity", Modifier.Exact,
            [new CompositeValue([new TokenValue("http://snomed.info/sct", "271649006"), new QuantityValue(Prefix.Gt, "140", null, null)])]));
        Assert.Null(result.Sql);
        var message = Assert.Single(result.Messages);
        Assert.Equal("component-code-value-quantity has no SQL with a modifier other than :missing.", message.Text);
    }

    [Theory]
    [MemberData(nameof(BadValues))]
    public void A_value_without_one_part_for_each_component_has_no_sql(SearchValue value)
    {
        var result = Write("Observation", new ParameterCriterion([], "component-code-value-quantity", null, [value]));
        Assert.Null(result.Sql);
        var message = Assert.Single(result.Messages);
        Assert.Equal((Severity.Error, BigQueryMessageCodes.NotInSql, 0, 0), (message.Severity, message.Code, message.Start, message.Length));
        Assert.Equal("component-code-value-quantity has no SQL. It needs a value with one part for each component.", message.Text);
    }

    public static TheoryData<SearchValue> BadValues() => new()
    {
        new CompositeValue([new TokenValue("http://snomed.info/sct", "271649006")]),
        new TokenValue("http://snomed.info/sct", "271649006"),
        new CompositeValue([new TokenValue(null, "a'b"), new TokenValue(null, "x"), new TokenValue(null, "y")]),
    };

    [Fact]
    public void A_part_value_of_the_wrong_kind_names_the_composite_and_never_the_value()
    {
        var result = Write("Observation", new ParameterCriterion([], "component-code-value-quantity", null,
            [new CompositeValue([new TokenValue("http://snomed.info/sct", "271649006"), new TextValue("high'er")])]));
        Assert.Null(result.Sql);
        var message = Assert.Single(result.Messages);
        Assert.Equal("component-code-value-quantity has no SQL. It takes a number.", message.Text);
        Assert.DoesNotContain("high", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_composite_lists_the_columns_of_its_parts_with_their_whole_paths()
    {
        var result = Write("Observation", new ParameterCriterion([], "component-code-value-quantity", null,
            [new CompositeValue([new TokenValue("http://snomed.info/sct", "271649006"), new QuantityValue(Prefix.Gt, "140", null, null)])]));
        Assert.Equal(
            [
                ("Observation", "component"), ("Observation", "component.code.coding"), ("Observation", "component.code.coding.system"),
                ("Observation", "component.code.coding.code"), ("Observation", "component.value.quantity.comparator"),
                ("Observation", "component.value.quantity.value"),
            ],
            result.UsedColumns);
    }

    // The writers of the parts take an UNNEST row. They read the shape of the element, not of the table.

    [Fact]
    public void A_quantity_part_reads_the_comparator_of_its_element()
    {
        // Group has no value column. Group.characteristic.value.quantity has a comparator.
        var (context, sql, row) = Element("Group", "characteristic");
        Assert.True(NumberSql.TryWrite(context, row, Path("Quantity", "value", "quantity"), Criterion("value", new QuantityValue(Prefix.Gt, "5", null, null)), sql));
        Assert.StartsWith("CASE WHEN c1.value.quantity.comparator IS NULL THEN c1.value.quantity.value > 5 ", sql.ToQuery().Readable, StringComparison.Ordinal);
    }

    [Fact]
    public void A_simple_quantity_part_has_no_comparator_on_its_element()
    {
        // MedicationRequest.dosageInstruction.doseAndRate.dose.quantity is a SimpleQuantity.
        var (context, sql, row) = Element("MedicationRequest", "dosageInstruction");
        var path = new ColumnPath([new ColumnStep("doseAndRate", true, null), new ColumnStep("dose", false, null), new ColumnStep("quantity", false, null)], "Quantity", []);
        Assert.True(NumberSql.TryWrite(context, row, path, Criterion("dose", new QuantityValue(Prefix.Gt, "5", null, null)), sql));
        Assert.Equal("EXISTS (SELECT 1 FROM UNNEST(c1.doseAndRate) AS c2 WHERE c2.dose.quantity.value > 5)", sql.ToQuery().Readable);
    }

    [Fact]
    public void A_reference_part_reads_the_typed_ids_of_its_element()
    {
        // Encounter.participant.individual allows every type that its column has. :identifier needs no type test.
        var (context, sql, row) = Element("Encounter", "participant");
        var path = new ColumnPath([new ColumnStep("individual", false, null)], "Reference", ["Practitioner", "PractitionerRole", "RelatedPerson"]);
        var criterion = new ParameterCriterion([], "participant", Modifier.Identifier, [new TokenValue("https://fhir.nhs.uk/Id/sds-user-id", "123")]);
        Assert.True(ReferenceSql.TryWrite(context, row, path, criterion, sql));
        Assert.Equal(
            "c1.individual.identifier.system = 'https://fhir.nhs.uk/Id/sds-user-id' AND c1.individual.identifier.value = '123'",
            sql.ToQuery().Readable);
    }

    [Fact]
    public void A_date_part_records_the_whole_path_of_its_element()
    {
        var (context, sql, row) = Element("Encounter", "location");
        Assert.True(DateSql.TryWrite(context, row, Path("Period", "period"), Criterion("location-period", new OrderedValue(Prefix.Ge, "2026-01-01")), sql));
        Assert.Contains("c1.period.`end`", sql.ToQuery().Readable, StringComparison.Ordinal);
        Assert.Contains(("Encounter", "location.period.end"), context.UsedColumns);
    }

    [Fact]
    public void A_string_part_records_the_whole_path_of_its_element()
    {
        var (context, sql, row) = Element("Patient", "contact");
        Assert.True(StringSql.TryWrite(context, row, Path("HumanName", "name"), Criterion("contact", new TextValue("Smith")), sql));
        Assert.Contains("UNNEST(c1.name.given) AS c2", sql.ToQuery().Readable, StringComparison.Ordinal);
        Assert.Contains(("Patient", "contact.name.given"), context.UsedColumns);
    }

    [Fact]
    public void A_uri_part_records_the_whole_path_of_its_element()
    {
        var (context, sql, row) = Element("ValueSet", "compose.include");
        Assert.True(UriSql.TryWrite(context, row, Path("uri", "system"), Criterion("reference", new TextValue("http://snomed.info/sct")), sql));
        Assert.Equal("c1.system = 'http://snomed.info/sct'", sql.ToQuery().Readable);
        Assert.Contains(("ValueSet", "compose.include.system"), context.UsedColumns);
    }

    private static WriteResult Write(string type, ParameterCriterion criterion) =>
        new RequestWriter(R4, new BigQueryOptions(), FixedClock.Default)
            .Write(new SearchRequest(FhirVersion.R4, new TypeScope(type), [criterion], [], new ResultOptions()));

    // A context with an UNNEST row over a repeating element of a table, as the walk of a composite gives it.
    private static (WriterContext Context, SqlText Sql, string Row) Element(string type, string element)
    {
        var context = new WriterContext(R4, FhirDefinitions.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default);
        var table = context.MainTableAlias(type);
        return (context, new SqlText(), context.NextUnnestAlias(table, element));
    }

    private static ColumnPath Path(string type, params string[] names) =>
        new([.. names.Select(n => new ColumnStep(n, false, null))], type, []);

    private static ParameterCriterion Criterion(string code, SearchValue value) => new([], code, null, [value]);
}
