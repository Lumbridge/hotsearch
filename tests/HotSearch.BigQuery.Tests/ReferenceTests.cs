using System.Text.RegularExpressions;

namespace HotSearch.BigQuery.Tests;

public class ReferenceTests
{
    private static string Where(string query)
    {
        var text = Sql.Query(query).Sql!.Readable;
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

    [Theory]
    [InlineData("Observation?subject=Patient/23", "WHERE t.subject.patientId = '23'")]
    [InlineData("Observation?patient=23", "WHERE t.subject.patientId = '23'")]
    public void A_reference_uses_the_typed_id(string query, string expected) =>
        Assert.EndsWith(expected, Sql.Query(query).Sql!.Readable);

    [Fact]
    public void A_reference_with_no_type_tries_each_target()
    {
        var text = Sql.Query("Observation?subject=23").Sql!.Readable;
        foreach (var field in new[] { "patientId", "groupId", "deviceId", "locationId" })
            Assert.Contains($"t.subject.{field} = '23'", text);
    }

    [Fact]
    public void A_reference_by_identifier_uses_its_identifier() =>
        Assert.Contains("t.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number'",
            Sql.Query("Observation?subject:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009").Sql!.Readable);

    [Fact]
    public void A_chain_joins_on_the_typed_id() =>
        Assert.Contains("EXISTS (SELECT 1 FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.id = t.subject.patientId AND ",
            Sql.Query("Observation?patient.family=Smith").Sql!.Readable);

    [Fact]
    public void Two_reverse_chains_stay_two_tests()
    {
        var text = Sql.Query("Patient?_has:Observation:patient:code=http://snomed.info/sct|364075005&_has:Observation:patient:status=final").Sql!.Readable;
        Assert.Equal(2, text.Split("FROM `my-project.fhir_export.Observation` AS").Length - 1);
    }

    [Fact]
    public void A_compartment_is_its_parameters_with_or()
    {
        var text = Sql.Query("Patient/23/Observation").Sql!.Readable;
        Assert.Contains("t.subject.patientId = '23'", text);
        Assert.Contains(".patientId = '23'", text[(text.IndexOf("performer", StringComparison.Ordinal))..]);
    }

    // Ruling E: "encounters with a condition" has three readings in the core. The brief's two-reading assertions use a
    // sentence that the core's LinkTests show with two: a reference and a _has. The next test has the brief's sentence.
    [Fact]
    public void Each_reading_gets_its_own_sql()
    {
        var result = Sql.English("observations for encounter 5");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(2, result.Readings.Count);
        Assert.All(result.Readings, r => Assert.NotNull(r.Sql));
    }

    [Fact]
    public void Each_reading_of_a_link_in_both_directions_gets_its_own_sql()
    {
        var result = Sql.English("encounters with a condition");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(
            [
                "EXISTS (SELECT 1 FROM UNNEST(t.diagnosis) AS c1 WHERE EXISTS (SELECT 1 FROM `my-project.fhir_export.Condition` AS t2 WHERE t2.id = c1.condition.conditionId AND t2.id IS NOT NULL))",
                "EXISTS (SELECT 1 FROM UNNEST(t.reasonReference) AS c1 WHERE EXISTS (SELECT 1 FROM `my-project.fhir_export.Condition` AS t2 WHERE t2.id = c1.conditionId AND t2.id IS NOT NULL))",
                "EXISTS (SELECT 1 FROM `my-project.fhir_export.Condition` AS t2 WHERE t2.encounter.encounterId = t.id AND t2.id IS NOT NULL)",
            ],
            result.Readings.Select(r => r.Sql!.Readable[(r.Sql.Readable.IndexOf("\nWHERE ", StringComparison.Ordinal) + 7)..]));
    }

    [Fact]
    public void Several_values_are_or() =>
        Assert.Equal("(t.subject.patientId = '1' OR t.subject.groupId = '2')", Where("Observation?subject=Patient/1,Group/2"));

    [Fact]
    public void A_type_modifier_uses_that_type_only() =>
        Assert.Equal("t.subject.patientId = '23'", Where("Observation?subject:Patient=23"));

    [Fact]
    public void An_absolute_url_compares_the_reference_as_written() =>
        Assert.Equal("t.subject.reference = 'https://other.example.org/fhir/Patient/23'",
            Where("Observation?subject=https://other.example.org/fhir/Patient/23"));

    [Theory]
    [InlineData("Observation?patient=Group/5", "patient")]
    [InlineData("Observation?subject=Medication/5", "subject")]
    [InlineData("Observation?subject:Medication=5", "subject")]
    public void A_type_that_the_parameter_cannot_refer_to_has_no_sql(string query, string code)
    {
        var message = NoSql(query);
        Assert.StartsWith(code + " has no SQL", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("5", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_with_a_version_has_no_sql()
    {
        var message = NoSql("Observation?subject=Patient/23/_history/2");
        Assert.StartsWith("subject has no SQL", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("23", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Observation?focus=Patient/23")]
    [InlineData("Observation?focus=23")]
    [InlineData("Observation?focus=https://other.example.org/fhir/Patient/23")]
    public void A_reference_to_any_type_by_id_or_url_has_no_sql(string query)
    {
        var message = NoSql(query);
        Assert.StartsWith("focus has no SQL", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("23", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_to_any_type_by_identifier_uses_its_identifier() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM UNNEST(t.focus) AS c1 WHERE c1.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number' AND c1.identifier.value = '9000000009')",
            Where("Observation?focus:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009"));

    [Fact]
    public void Above_on_a_reference_has_no_sql() =>
        Assert.StartsWith("subject:above has no SQL", NoSql("Observation?subject:above=Patient/23").Text, StringComparison.Ordinal);

    [Theory]
    [InlineData(
        "QuestionnaireResponse?questionnaire=https://example.org/fhir/Questionnaire/phq-9",
        "(t.questionnaire = 'https://example.org/fhir/Questionnaire/phq-9' OR STARTS_WITH(t.questionnaire, CONCAT('https://example.org/fhir/Questionnaire/phq-9', '|')))")]
    [InlineData(
        "QuestionnaireResponse?questionnaire=https://example.org/fhir/Questionnaire/phq-9|2",
        "t.questionnaire = 'https://example.org/fhir/Questionnaire/phq-9|2'")]
    public void A_canonical_is_found_by_its_url_and_version(string query, string expected) =>
        Assert.Equal(expected, Where(query));

    [Fact]
    public void A_canonical_by_id_has_no_sql() =>
        Assert.StartsWith("questionnaire has no SQL", NoSql("QuestionnaireResponse?questionnaire=Questionnaire/phq-9").Text, StringComparison.Ordinal);

    [Fact]
    public void A_chain_through_a_repeating_reference_unnests_it_first() =>
        Assert.StartsWith(
            "EXISTS (SELECT 1 FROM UNNEST(t.performer) AS c1 WHERE EXISTS (SELECT 1 FROM `my-project.fhir_export.Practitioner` AS t2 WHERE t2.id = c1.practitionerId AND ",
            Where("Observation?performer:Practitioner.name=Jones"));

    [Fact]
    public void A_chain_of_two_links_nests() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.id = t.subject.patientId AND EXISTS (SELECT 1 FROM `my-project.fhir_export.Organization` AS t3 WHERE t3.id = t2.managingOrganization.organizationId AND t3.active = TRUE))",
            Where("Observation?patient.organization.active=true"));

    [Fact]
    public void A_chain_with_several_targets_and_no_type_tries_each_type_that_has_the_parameter()
    {
        var where = Where("Observation?subject.name=Smith");
        Assert.StartsWith("(EXISTS (SELECT 1 FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.id = t.subject.patientId AND ", where);
        Assert.Contains(") OR EXISTS (SELECT 1 FROM `my-project.fhir_export.Location` AS t3 WHERE t3.id = t.subject.locationId AND ", where);
        Assert.EndsWith("))", where);

        // Group and Device have no name parameter.
        Assert.DoesNotContain("groupId", where);
        Assert.DoesNotContain("deviceId", where);
    }

    [Fact]
    public void A_chain_through_a_reference_to_any_type_has_no_sql() =>
        Assert.Contains("focus", NoSql("Observation?focus:Coverage.status=active").Text, StringComparison.Ordinal);

    [Fact]
    public void A_has_whose_path_has_several_targets_uses_the_typed_id_of_the_searched_type() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM `my-project.fhir_export.Observation` AS t2 WHERE t2.subject.patientId = t.id AND EXISTS (SELECT 1 FROM UNNEST(t2.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005'))",
            Where("Patient?_has:Observation:subject:code=http://snomed.info/sct|364075005"));

    [Fact]
    public void A_has_inside_a_has_nests() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM `my-project.fhir_export.Observation` AS t2 WHERE t2.subject.patientId = t.id AND EXISTS (SELECT 1 FROM `my-project.fhir_export.DiagnosticReport` AS t3 WHERE EXISTS (SELECT 1 FROM UNNEST(t3.result) AS c1 WHERE c1.observationId = t2.id) AND t3.status = 'final'))",
            Where("Patient?_has:Observation:patient:_has:DiagnosticReport:result:status=final"));

    [Fact]
    public void A_has_through_a_reference_to_any_type_has_no_sql() =>
        Assert.Contains("entity", NoSql("Observation?_has:AuditEvent:entity:agent=5").Text, StringComparison.Ordinal);

    [Fact]
    public void A_compartment_of_its_own_type_is_the_resource_itself() =>
        Assert.Equal("t.id = '5'", Where("Encounter/5/Encounter"));

    [Fact]
    public void A_compartment_parameter_with_no_sql_is_left_out_with_a_warning()
    {
        var result = Sql.Query("Patient/23/Composition");
        Assert.EndsWith(
            "WHERE (EXISTS (SELECT 1 FROM UNNEST(t.author) AS c1 WHERE c1.patientId = '23') OR EXISTS (SELECT 1 FROM UNNEST(t.attester) AS c2 WHERE c2.party.patientId = '23'))",
            result.Sql!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Contains("subject", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("23", warning.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compartment_with_no_parameter_left_has_no_sql()
    {
        var message = NoSql("Patient/23/Provenance");
        Assert.Contains("Patient", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("23", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compartment_of_all_types_has_no_sql() => NoSql("Patient/23/*");

    [Fact]
    public void A_compartment_and_the_conditions_are_joined_with_and() =>
        Assert.Equal(
            "SELECT t.*\nFROM `my-project.fhir_export.Observation` AS t\n"
            + "WHERE (t.subject.patientId = '23' OR EXISTS (SELECT 1 FROM UNNEST(t.performer) AS c1 WHERE c1.patientId = '23'))\n"
            + "  AND t.status = 'final'",
            Sql.Query("Patient/23/Observation?status=final").Sql!.Readable);

    [Fact]
    public void Aliases_are_unique_across_nested_tests()
    {
        var text = Sql.Query(
            "Patient/23/Observation?performer:Practitioner.identifier=https://fhir.nhs.uk/Id/sds-user-id|5"
            + "&_has:DiagnosticReport:result:code=http://snomed.info/sct|364075005&code=http://snomed.info/sct|364075005").Sql!.Readable;
        var aliases = Regex.Matches(text, @" AS ([tc][0-9]*)\b").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["t", "c1", "c2", "t2", "c3", "t3", "c4", "c5", "c6"], aliases);
    }
}
