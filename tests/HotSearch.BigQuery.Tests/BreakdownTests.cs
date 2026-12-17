using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

// Counts by groups. GROUP BY and ORDER BY use column positions (R235). A record counts once in each of its groups
// (R236). A reference group uses the typed ids (R237).
public class BreakdownTests
{
    // Every message of a translation and of its readings.
    private static List<Message> Messages(BigQueryTranslation result) =>
        [.. result.Messages.Concat(result.Readings.SelectMany(r => r.Messages))];

    private static SqlQuery Success(string text, BigQueryOptions? options = null)
    {
        var result = Sql.English(text, options);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {string.Join("; ", Messages(result).Select(m => m.Code + " " + m.Text))}");
        return result.Sql!;
    }

    // The output names of the SELECT list, as written.
    private static List<string> OutputNames(string readable)
    {
        var start = readable.IndexOf("SELECT\n", StringComparison.Ordinal) + "SELECT\n".Length;
        var end = readable.IndexOf("\nFROM ", StringComparison.Ordinal);
        return [.. readable[start..end].Split('\n').Select(l => l.TrimEnd(',')).Select(l => l[(l.LastIndexOf(" AS ", StringComparison.Ordinal) + 4)..])];
    }

    [Fact]
    public void Count_by_gender()
    {
        var result = Sql.English("how many patients by gender");

        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Equal(
            "SELECT\n  t.gender AS gender,\n  COUNT(DISTINCT t.id) AS count\nFROM `my-project.fhir_export.Patient` AS t\nGROUP BY 1\nORDER BY 1 ASC NULLS LAST",
            result.Sql!.Readable);
        Assert.Empty(Messages(result));
    }

    // A condition with two codings counts once in each of their groups and never twice in one.
    [Fact]
    public void Count_by_code_counts_each_coding_once()
    {
        var result = Sql.English("how many conditions by code");

        Assert.Equal(
            "SELECT\n  g1.system AS code_system,\n  g1.code AS code_code,\n  COUNT(DISTINCT t.id) AS count\n"
            + "FROM `my-project.fhir_export.Condition` AS t\n"
            + "LEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT c1.system, c1.code FROM UNNEST(t.code.coding) AS c1 WHERE c1.system IS NOT NULL OR c1.code IS NOT NULL)) AS g1\n"
            + "GROUP BY 1, 2\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST",
            result.Sql!.Readable);
        var note = Assert.Single(Messages(result));
        Assert.Equal((Severity.Note, BigQueryMessageCodes.CountsInEachGroup), (note.Severity, note.Code));
        Assert.Contains("code", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void By_snomed_code()
    {
        var sql = Success("how many conditions by SNOMED code");

        Assert.Contains(
            "\nLEFT JOIN UNNEST(ARRAY(SELECT c1.code FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code IS NOT NULL)) AS g1\n",
            sql.Readable);
        Assert.StartsWith("SELECT\n  g1 AS code,\n  COUNT(DISTINCT t.id) AS count\n", sql.Readable);
        Assert.Contains("WHERE c1.system = @p1 AND", sql.Parameterized);
        Assert.Equal([new SqlParameter("p1", "STRING", "http://snomed.info/sct")], sql.Parameters);
    }

    [Fact]
    public void Groups_after_conditions()
    {
        var sql = Success("how many conditions with clinical status active by code").Readable;

        Assert.EndsWith(
            " AS g1" + Sql.Where("how many conditions with clinical status active") + "\nGROUP BY 1, 2\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST",
            sql);
    }

    [Fact]
    public void By_patient_top_10()
    {
        var result = Sql.English("how many observations by patient, top 10");

        Assert.Equal(
            "SELECT\n  t.subject.patientId AS patient,\n  COUNT(DISTINCT t.id) AS count\nFROM `my-project.fhir_export.Observation` AS t\n"
            + "GROUP BY 1\nORDER BY 2 DESC, 1 ASC NULLS LAST\nLIMIT 10",
            result.Sql!.Readable);
        Assert.EndsWith("\nLIMIT @p1", result.Sql.Parameterized);
        Assert.Equal([new SqlParameter("p1", "INT64", "10")], result.Sql.Parameters);
        var note = Assert.Single(Messages(result));
        Assert.Equal((Severity.Note, BigQueryMessageCodes.ReferenceNotGrouped), (note.Severity, note.Code));
    }

    // Condition.subject can be a Patient or a Group. Each row says which. A condition has one subject. It is in one
    // group only and needs no counts-in-each-group note.
    [Fact]
    public void A_reference_to_several_types_has_the_type_and_the_id()
    {
        var result = Sql.English("how many conditions by subject");

        var sql = result.Sql!.Readable;
        Assert.StartsWith("SELECT\n  g1.type AS subject_type,\n  g1.id AS subject_id,\n  COUNT(DISTINCT t.id) AS count\n", sql);
        Assert.Contains(
            "\nLEFT JOIN UNNEST(ARRAY_CONCAT("
            + "IF(t.subject.patientId IS NULL, [], [STRUCT('Patient' AS type, t.subject.patientId AS id)]), "
            + "IF(t.subject.groupId IS NULL, [], [STRUCT('Group' AS type, t.subject.groupId AS id)]))) AS g1\n",
            sql);
        Assert.Equal(BigQueryMessageCodes.ReferenceNotGrouped, Assert.Single(Messages(result)).Code);
    }

    // The type of a typed id is a value: a parameter in the parameterized form.
    [Fact]
    public void A_type_inside_a_struct_is_a_parameter()
    {
        var sql = Success("how many patients by general practitioner");

        Assert.Contains(
            "ARRAY(SELECT AS STRUCT @p1 AS type, c1.organizationId AS id FROM UNNEST(t.generalPractitioner) AS c1 WHERE c1.organizationId IS NOT NULL)",
            sql.Parameterized);
        Assert.Equal(
            [new SqlParameter("p1", "STRING", "Organization"), new SqlParameter("p2", "STRING", "Practitioner"), new SqlParameter("p3", "STRING", "PractitionerRole")],
            sql.Parameters);
    }

    // A canonical of a reference parameter is grouped by its text as it is stored. It is not a typed id.
    [Fact]
    public void A_canonical_is_grouped_by_its_text()
    {
        var result = Sql.English("how many questionnaire responses by questionnaire");

        Assert.StartsWith("SELECT\n  t.questionnaire AS questionnaire,\n", result.Sql!.Readable);
        Assert.Empty(Messages(result));
    }

    // A value whose every output field is NULL is left out. Its record would be in the row with no value as well as in
    // its other groups. A coding with only a display is one. A step condition on an output field keeps that field set.
    [Theory]
    [InlineData("how many conditions by code", "FROM UNNEST(t.code.coding) AS c1 WHERE c1.system IS NOT NULL OR c1.code IS NOT NULL)")]
    [InlineData("how many patients by language",
        "FROM UNNEST(t.communication) AS c1, UNNEST(c1.language.coding) AS c2 WHERE c2.system IS NOT NULL OR c2.code IS NOT NULL)")]
    [InlineData("how many patients by phone", "FROM UNNEST(t.telecom) AS c1 WHERE c1.system = 'phone')")]
    [InlineData("how many document references by identifier",
        "IF(t.masterIdentifier.system IS NULL AND t.masterIdentifier.value IS NULL, [], [STRUCT(")]
    public void A_value_with_no_output_field_is_left_out(string text, string expected) =>
        Assert.Contains(expected, Success(text).Readable);

    // A step condition on a field that is not an output field leaves the test of the output fields in brackets. The R4
    // layout has none. The paths are made here.
    [Theory]
    [InlineData(true, "ARRAY(SELECT AS STRUCT c1.system, c1.value FROM UNNEST(t.telecom) AS c1 WHERE c1.use = 'home' AND (c1.system IS NOT NULL OR c1.value IS NOT NULL))")]
    [InlineData(false, "IF(t.telecom.use = 'home' AND (t.telecom.system IS NOT NULL OR t.telecom.value IS NOT NULL), [STRUCT(t.telecom.system AS system, t.telecom.value AS value)], [])")]
    public void A_step_condition_keeps_the_test_of_the_output_fields(bool repeats, string expected)
    {
        var context = new WriterContext(Layout.For(FhirVersion.R4), FhirDefinitions.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default);
        var row = context.MainTableAlias("Patient");
        var path = new ColumnPath([new ColumnStep("telecom", repeats, new StepCondition("use", "home"))], "ContactPoint", []);
        var leaf = new GroupSql.Leaf([], [new("system", "system"), new("value", "value")], "Identifier");
        var sql = new global::HotSearch.BigQuery.Sql.SqlText();

        GroupSql.WriteValues(context, row, new GroupSql.Group("home-phone", [(path, leaf)], GroupSql.Form.Join), sql);

        Assert.Equal(expected, sql.ToQuery().Readable);
    }

    // A record has one class. A code system makes a join but not a group that repeats.
    [Fact]
    public void A_code_system_on_a_single_coding_needs_no_note()
    {
        var result = Sql.English("how many encounters by SNOMED class");

        Assert.Contains(
            "\nLEFT JOIN UNNEST(IF(t.class.system = 'http://snomed.info/sct' AND t.class.code IS NOT NULL, [t.class.code], [])) AS g1\n",
            result.Sql!.Readable);
        Assert.Empty(Messages(result));
    }

    // The types of one choice element are one column. A value that repeats is joined with NULL left out. Paths that a
    // record can both have are joined in one array.
    [Theory]
    [InlineData("how many observations by value string", "\n  COALESCE(t.value.string, t.value.codeableConcept.text) AS value_string,\n")]
    [InlineData("how many patients by address city",
        "\nLEFT JOIN UNNEST(ARRAY(SELECT c1.city FROM UNNEST(t.address) AS c1 WHERE c1.city IS NOT NULL)) AS g1\n")]
    [InlineData("how many document references by identifier",
        "\nLEFT JOIN UNNEST(ARRAY_CONCAT("
        + "IF(t.masterIdentifier.system IS NULL AND t.masterIdentifier.value IS NULL, [], [STRUCT(t.masterIdentifier.system AS system, t.masterIdentifier.value AS value)]), "
        + "ARRAY(SELECT AS STRUCT c1.system, c1.value FROM UNNEST(t.identifier) AS c1 WHERE c1.system IS NOT NULL OR c1.value IS NOT NULL))) AS g1\n")]
    public void Each_form_of_a_group(string text, string expected) => Assert.Contains(expected, Success(text).Readable);

    [Fact]
    public void By_ethnic_category_with_a_mapping()
    {
        const string mapping = """
        { "mappings": [
          { "resource": "Patient", "parameter": "ethnic-category", "type": "token", "column": "Extension_UKCore_EthnicCategory.value.codeableConcept" } ] }
        """;

        // The column list has the id and the mapping's columns, nothing else.
        const string columns = """
        table_name,field_path,data_type
        Patient,id,STRING
        Patient,Extension_UKCore_EthnicCategory,"ARRAY<STRUCT<value STRUCT<codeableConcept STRUCT<coding ARRAY<STRUCT<code STRING, system STRING>>>>>>"
        Patient,Extension_UKCore_EthnicCategory.value,"STRUCT<codeableConcept STRUCT<coding ARRAY<STRUCT<code STRING, system STRING>>>>"
        Patient,Extension_UKCore_EthnicCategory.value.codeableConcept,"STRUCT<coding ARRAY<STRUCT<code STRING, system STRING>>>"
        Patient,Extension_UKCore_EthnicCategory.value.codeableConcept.coding,"ARRAY<STRUCT<code STRING, system STRING>>"
        Patient,Extension_UKCore_EthnicCategory.value.codeableConcept.coding.code,STRING
        Patient,Extension_UKCore_EthnicCategory.value.codeableConcept.coding.system,STRING
        """;
        var options = new BigQueryOptions
        {
            Dataset = Sql.Dataset,
            Mappings = ColumnMappings.Parse(mapping),
            Columns = ColumnList.Parse(string.Join('\n', columns.Split('\n').Select(l => l.Trim()))),
        };

        var result = Sql.English("how many patients by ethnic category", options);

        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Contains(
            "\nLEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT c2.system, c2.code FROM UNNEST(t.Extension_UKCore_EthnicCategory) AS c1, "
            + "UNNEST(c1.value.codeableConcept.coding) AS c2 WHERE c2.system IS NOT NULL OR c2.code IS NOT NULL)) AS g1\n",
            result.Sql!.Readable);
        Assert.Equal(["ethnic_category_system", "ethnic_category_code", "count"], OutputNames(result.Sql.Readable));
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn);
    }

    [Fact]
    public void A_name_is_not_grouped()
    {
        var result = Sql.English("how many patients by name");

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        Assert.Equal(Severity.Error, error.Severity);
        Assert.Contains("family", error.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("how many patients by birth date")]
    [InlineData("how many patients by year of birth")]
    public void A_date_group_has_no_sql(string text)
    {
        var result = Sql.English(text);

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        Assert.Equal(BigQueryMessageCodes.NotInSql, Assert.Single(result.Messages, m => m.Severity == Severity.Error).Code);
    }

    // English gives a breakdown of one type only. A request of several types made in code is an error.
    [Fact]
    public void A_breakdown_of_several_types_has_no_sql()
    {
        var breakdown = new Breakdown([new Grouping("_id", null, null)], [new Measure(MeasureKind.Count, null)], null);
        var request = new SearchRequest(FhirVersion.R4, new AllTypesScope(["Patient", "Practitioner"]), [], [], new ResultOptions { Breakdown = breakdown });

        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);

        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages);
        Assert.Equal((Severity.Error, BigQueryMessageCodes.NotInSql), (error.Severity, error.Code));
        Assert.Equal("A breakdown of several types has no SQL. Count each type on its own.", error.Text);
    }

    // A code that is not a column name becomes one. A reserved word is quoted.
    [Theory]
    [InlineData("9-x", "_9_x")]
    [InlineData("from", "`from`")]
    [InlineData("a.b", "a_b")]
    public void Every_name_is_a_field(string code, string name)
    {
        var extra = new ParameterDefinition("Patient", code, ParameterType.Token, "A test parameter.",
            "Patient.extension('https://example.org/StructureDefinition/x').value.ofType(code)", false, false, ["code"], [], [], []);
        var options = new BigQueryOptions { Dataset = Sql.Dataset, Translator = new TranslatorOptions { ExtraParameters = [extra] } };

        var sql = Success($"how many patients by {code}", options).Readable;

        var names = OutputNames(sql);
        Assert.Equal([name, "count"], names);
        Assert.All(names, n => Assert.True(global::HotSearch.BigQuery.Sql.Names.IsField(n.Trim('`')), n));
    }

    // Each reading of 01/02/1980 has its own date and its own SQL.
    [Fact]
    public void Readings_keep_their_own_sql()
    {
        var result = Sql.English("how many patients born after 01/02/1980 by gender");

        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(2, result.Readings.Count);
        Assert.All(result.Readings, r => Assert.StartsWith(
            "SELECT\n  t.gender AS gender,\n  COUNT(DISTINCT t.id) AS count\nFROM `my-project.fhir_export.Patient` AS t\nWHERE ",
            r.Sql!.Readable));
        Assert.Equal(2, result.Readings.Select(r => r.Sql!.Readable).Distinct().Count());
        Assert.All(result.Readings, r => Assert.NotNull(r.Request.Options.Breakdown));
        Assert.All(result.Readings, r => Assert.StartsWith("how many patients born after ", r.English, StringComparison.Ordinal));
        Assert.DoesNotContain(Messages(result), m => m.Code == MessageCodes.NoEnglish);
    }
}
