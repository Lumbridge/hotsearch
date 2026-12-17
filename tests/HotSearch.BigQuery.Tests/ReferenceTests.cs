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

    // Ruling AE: every link is an uncorrelated semi-join.
    [Fact]
    public void A_chain_joins_on_the_typed_id() =>
        Assert.Contains("WHERE t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE ",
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

    // Ruling E: this sentence has two readings in the core, a reference and a _has. "encounters with a condition" has
    // three. The next test pins those.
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
                "t.id IN (SELECT t2.id FROM `my-project.fhir_export.Encounter` AS t2, UNNEST(t2.diagnosis) AS c1, `my-project.fhir_export.Condition` AS t3 WHERE t3.id = c1.condition.conditionId AND t3.id IS NOT NULL)",
                "t.id IN (SELECT t2.id FROM `my-project.fhir_export.Encounter` AS t2, UNNEST(t2.reasonReference) AS c1, `my-project.fhir_export.Condition` AS t3 WHERE t3.id = c1.conditionId AND t3.id IS NOT NULL)",
                "t.id IN (SELECT t2.encounter.encounterId FROM `my-project.fhir_export.Condition` AS t2 WHERE t2.encounter.encounterId IS NOT NULL AND t2.id IS NOT NULL)",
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

    // Ruling AC. patient on Observation is subject.where(resolve() is Patient). A subject that is a Group with the same
    // identifier must not match. The type names are parameters, like the other values from the layout.
    [Fact]
    public void An_identifier_on_a_narrowed_reference_also_needs_an_allowed_type()
    {
        var result = Sql.Query("Observation?patient:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009");
        Assert.EndsWith(
            "WHERE t.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number' AND t.subject.identifier.value = '9000000009'"
            + " AND (t.subject.patientId IS NOT NULL OR IFNULL(t.subject.type IN ('Patient'), FALSE))",
            result.Sql!.Readable);
        Assert.EndsWith("IFNULL(t.subject.type IN (@p3), FALSE))", result.Sql.Parameterized);
        var note = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.UntypedReference);
        Assert.Equal(Severity.Note, note.Severity);
        Assert.StartsWith("patient:identifier ", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("9000000009", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("nhs", note.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "Encounter?practitioner:identifier=https://fhir.nhs.uk/Id/sds-user-id|5",
        "EXISTS (SELECT 1 FROM UNNEST(t.participant) AS c1 WHERE c1.individual.identifier.system = 'https://fhir.nhs.uk/Id/sds-user-id' AND c1.individual.identifier.value = '5'"
        + " AND (c1.individual.practitionerId IS NOT NULL OR IFNULL(c1.individual.type IN ('Practitioner'), FALSE)))")]
    [InlineData(
        "Observation?patient:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009,https://fhir.nhs.uk/Id/nhs-number|9000000017",
        "(t.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number' AND t.subject.identifier.value = '9000000009'"
        + " OR t.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number' AND t.subject.identifier.value = '9000000017')"
        + " AND (t.subject.patientId IS NOT NULL OR IFNULL(t.subject.type IN ('Patient'), FALSE))")]
    [InlineData(
        "DiagnosticReport?result.patient:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009",
        "t.id IN (SELECT t2.id FROM `my-project.fhir_export.DiagnosticReport` AS t2, UNNEST(t2.result) AS c1, `my-project.fhir_export.Observation` AS t3 WHERE t3.id = c1.observationId"
        + " AND t3.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number' AND t3.subject.identifier.value = '9000000009'"
        + " AND (t3.subject.patientId IS NOT NULL OR IFNULL(t3.subject.type IN ('Patient'), FALSE)))")]
    public void An_identifier_on_a_narrowed_reference_tests_the_type_on_the_same_element(string query, string expected) =>
        Assert.Equal(expected, Where(query));

    [Fact]
    public void An_identifier_on_a_reference_that_allows_every_type_of_its_column_has_no_type_test()
    {
        var result = Sql.Query("Observation?subject:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009");
        Assert.EndsWith(
            "WHERE t.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number' AND t.subject.identifier.value = '9000000009'",
            result.Sql!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.UntypedReference);
    }

    // A URL's type segment must be one that the path allows.
    [Theory]
    [InlineData("Observation?patient=https://other.example.org/fhir/Patient/23", "t.subject.reference = 'https://other.example.org/fhir/Patient/23'")]
    [InlineData("Observation?patient=https://other.example.org/fhir/Patient/23/_history/2", "t.subject.reference = 'https://other.example.org/fhir/Patient/23/_history/2'")]
    [InlineData("Observation?subject=urn:uuid:9d7f1e2a-0b5c-4d3e-8f6a-1b2c3d4e5f60", "t.subject.reference = 'urn:uuid:9d7f1e2a-0b5c-4d3e-8f6a-1b2c3d4e5f60'")]
    public void A_url_to_an_allowed_type_compares_the_reference(string query, string expected) =>
        Assert.Equal(expected, Where(query));

    [Theory]
    [InlineData("Observation?patient=https://other.example.org/fhir/Group/23", "patient")]
    [InlineData("Observation?patient=https://other.example.org/fhir/Group/23/_history/2", "patient")]
    [InlineData("Observation?subject=https://other.example.org/fhir/Medication/23", "subject")]
    [InlineData("Observation?patient=urn:uuid:9d7f1e2a-0b5c-4d3e-8f6a-1b2c3d4e5f60", "patient")]
    [InlineData("Observation?patient=https://other.example.org/fhir/Thing/23", "patient")]
    public void A_url_to_a_type_that_the_path_cannot_refer_to_or_with_no_type_on_a_narrowed_path_has_no_sql(string query, string code)
    {
        var message = NoSql(query);
        Assert.StartsWith(code + " has no SQL", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("example", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("uuid", message.Text, StringComparison.Ordinal);
    }

    // patient on Observation is subject.where(resolve() is Patient). A subject has a patient when its typed id is set
    // or its absolute URL names the type Patient, as a URL value is read. A subject that is a Group has none.
    [Theory]
    [InlineData("Observation?patient:missing=false", "(t.subject.patientId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(t.subject.reference, r'/(?:Patient)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))")]
    [InlineData("Observation?patient:missing=true", "NOT (t.subject.patientId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(t.subject.reference, r'/(?:Patient)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))")]
    [InlineData(
        "Encounter?practitioner:missing=false",
        "EXISTS (SELECT 1 FROM UNNEST(t.participant) AS c1 WHERE (c1.individual.practitionerId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(c1.individual.reference, r'/(?:Practitioner)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE)))")]
    public void Missing_on_a_narrowed_reference_counts_an_absolute_url_to_an_allowed_type(string query, string expected) =>
        Assert.Equal(expected, Where(query));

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

    private static string StartsWith(string column, string value) =>
        $"STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE({column}, NFD), r'\\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('{value}', NFD), r'\\pM', '')))";

    // name on a type whose name is a HumanName: text, family and each given, prefix and suffix. c is the first alias.
    private static string HumanName(string row, int c, string value) =>
        $"EXISTS (SELECT 1 FROM UNNEST({row}.name) AS c{c} WHERE ({StartsWith($"c{c}.text", value)} OR {StartsWith($"c{c}.family", value)}"
        + $" OR EXISTS (SELECT 1 FROM UNNEST(c{c}.given) AS c{c + 1} WHERE {StartsWith($"c{c + 1}", value)})"
        + $" OR EXISTS (SELECT 1 FROM UNNEST(c{c}.prefix) AS c{c + 2} WHERE {StartsWith($"c{c + 2}", value)})"
        + $" OR EXISTS (SELECT 1 FROM UNNEST(c{c}.suffix) AS c{c + 3} WHERE {StartsWith($"c{c + 3}", value)})))";

    // name on Organization: name and each alias.
    private static string OrganizationName(string row, int c, string value) =>
        $"({StartsWith($"{row}.name", value)} OR EXISTS (SELECT 1 FROM UNNEST({row}.alias) AS c{c} WHERE {StartsWith($"c{c}", value)}))";

    // Ruling AD. BigQuery refuses another table inside a correlated subquery when it cannot de-correlate it. A table
    // inside an UNNEST of the outer row is such a case once the rest nests arrays, such as given inside name. A chain
    // through a repeating reference is a semi-join on the row's id. It refers to nothing outside.
    [Fact]
    public void A_chain_through_a_repeating_reference_is_a_semi_join_on_the_row_id() =>
        Assert.Equal(
            "t.id IN (SELECT t2.id FROM `my-project.fhir_export.Observation` AS t2, UNNEST(t2.performer) AS c1, `my-project.fhir_export.Practitioner` AS t3"
            + $" WHERE t3.id = c1.practitionerId AND {HumanName("t3", 2, "smith")})",
            Where("Observation?performer:Practitioner.name=smith"));

    [Fact]
    public void A_chain_through_a_repeating_reference_to_several_types_is_one_semi_join_for_each() =>
        Assert.Equal(
            "(t.id IN (SELECT t2.id FROM `my-project.fhir_export.Observation` AS t2, UNNEST(t2.performer) AS c1, `my-project.fhir_export.Practitioner` AS t3"
            + $" WHERE t3.id = c1.practitionerId AND {HumanName("t3", 2, "smith")})"
            + " OR t.id IN (SELECT t4.id FROM `my-project.fhir_export.Observation` AS t4, UNNEST(t4.performer) AS c6, `my-project.fhir_export.Organization` AS t5"
            + $" WHERE t5.id = c6.organizationId AND {OrganizationName("t5", 7, "smith")})"
            + " OR t.id IN (SELECT t6.id FROM `my-project.fhir_export.Observation` AS t6, UNNEST(t6.performer) AS c8, `my-project.fhir_export.Patient` AS t7"
            + $" WHERE t7.id = c8.patientId AND {HumanName("t7", 9, "smith")})"
            + " OR t.id IN (SELECT t8.id FROM `my-project.fhir_export.Observation` AS t8, UNNEST(t8.performer) AS c13, `my-project.fhir_export.RelatedPerson` AS t9"
            + $" WHERE t9.id = c13.relatedPersonId AND {HumanName("t9", 14, "smith")}))",
            Where("Observation?performer.name=smith"));

    [Fact]
    public void A_chain_through_a_repeating_reference_inside_a_chain_joins_on_the_inner_row_id() =>
        Assert.Equal(
            "t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE"
            + " (t2.id IN (SELECT t3.id FROM `my-project.fhir_export.Patient` AS t3, UNNEST(t3.generalPractitioner) AS c1, `my-project.fhir_export.Organization` AS t4"
            + $" WHERE t4.id = c1.organizationId AND {OrganizationName("t4", 2, "jones")})"
            + " OR t2.id IN (SELECT t5.id FROM `my-project.fhir_export.Patient` AS t5, UNNEST(t5.generalPractitioner) AS c3, `my-project.fhir_export.Practitioner` AS t6"
            + $" WHERE t6.id = c3.practitionerId AND {HumanName("t6", 4, "jones")})))",
            Where("Observation?patient.general-practitioner.name=jones"));

    [Theory]
    [InlineData(
        "Encounter?participant:Practitioner.active=true",
        "t.id IN (SELECT t2.id FROM `my-project.fhir_export.Encounter` AS t2, UNNEST(t2.participant) AS c1, `my-project.fhir_export.Practitioner` AS t3 WHERE t3.id = c1.individual.practitionerId AND t3.active = TRUE)")]
    [InlineData(
        "Claim?encounter.status=finished",
        "t.id IN (SELECT t2.id FROM `my-project.fhir_export.Claim` AS t2, UNNEST(t2.item) AS c1, UNNEST(c1.encounter) AS c2, `my-project.fhir_export.Encounter` AS t3 WHERE t3.id = c2.encounterId AND t3.status = 'finished')")]
    [InlineData(
        "Observation?patient.general-practitioner:Practitioner.active=true",
        "t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.id IN (SELECT t3.id FROM `my-project.fhir_export.Patient` AS t3, UNNEST(t3.generalPractitioner) AS c1, `my-project.fhir_export.Practitioner` AS t4 WHERE t4.id = c1.practitionerId AND t4.active = TRUE))")]
    [InlineData(
        "Patient?_has:Observation:patient:performer:Practitioner.active=true",
        "t.id IN (SELECT t2.subject.patientId FROM `my-project.fhir_export.Observation` AS t2 WHERE t2.subject.patientId IS NOT NULL AND t2.id IN (SELECT t3.id FROM `my-project.fhir_export.Observation` AS t3, UNNEST(t3.performer) AS c1, `my-project.fhir_export.Practitioner` AS t4 WHERE t4.id = c1.practitionerId AND t4.active = TRUE))")]
    [InlineData(
        "ImagingStudy?endpoint.status=active",
        "(t.id IN (SELECT t2.id FROM `my-project.fhir_export.ImagingStudy` AS t2, UNNEST(t2.endpoint) AS c1, `my-project.fhir_export.Endpoint` AS t3 WHERE t3.id = c1.endpointId AND t3.status = 'active')"
        + " OR t.id IN (SELECT t4.id FROM `my-project.fhir_export.ImagingStudy` AS t4, UNNEST(t4.series) AS c2, UNNEST(c2.endpoint) AS c3, `my-project.fhir_export.Endpoint` AS t5 WHERE t5.id = c3.endpointId AND t5.status = 'active'))")]
    public void Every_repeating_step_of_a_chain_is_an_unnest_in_the_semi_join(string query, string expected) =>
        Assert.Equal(expected, Where(query));

    [Theory]
    [InlineData(
        "Observation?patient.birthdate:missing=true",
        "t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.birthDate IS NULL)")]
    [InlineData(
        "Observation?patient.gender:not=male",
        "t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE NOT IFNULL(t2.gender = 'male', FALSE))")]
    public void Missing_and_not_inside_a_chain_are_written_on_the_linked_row(string query, string expected) =>
        Assert.Equal(expected, Where(query));

    [Fact]
    public void A_chain_of_two_links_nests() =>
        Assert.Equal(
            "t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.managingOrganization.organizationId IN (SELECT t3.id FROM `my-project.fhir_export.Organization` AS t3 WHERE t3.active = TRUE))",
            Where("Observation?patient.organization.active=true"));

    [Fact]
    public void A_chain_with_several_targets_and_no_type_tries_each_type_that_has_the_parameter()
    {
        var where = Where("Observation?subject.name=Smith");
        Assert.StartsWith("(t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE ", where);
        Assert.Contains(") OR t.subject.locationId IN (SELECT t3.id FROM `my-project.fhir_export.Location` AS t3 WHERE ", where);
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
            "t.id IN (SELECT t2.subject.patientId FROM `my-project.fhir_export.Observation` AS t2 WHERE t2.subject.patientId IS NOT NULL AND EXISTS (SELECT 1 FROM UNNEST(t2.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005'))",
            Where("Patient?_has:Observation:subject:code=http://snomed.info/sct|364075005"));

    [Fact]
    public void A_has_inside_a_has_nests() =>
        Assert.Equal(
            "t.id IN (SELECT t2.subject.patientId FROM `my-project.fhir_export.Observation` AS t2 WHERE t2.subject.patientId IS NOT NULL AND t2.id IN (SELECT c1.observationId FROM `my-project.fhir_export.DiagnosticReport` AS t3, UNNEST(t3.result) AS c1 WHERE c1.observationId IS NOT NULL AND t3.status = 'final'))",
            Where("Patient?_has:Observation:patient:_has:DiagnosticReport:result:status=final"));

    // A _has through a repeating source path selects the typed id from its UNNEST. Nothing in it refers to t.
    [Fact]
    public void A_has_through_a_repeating_reference_holding_a_chain_is_uncorrelated() =>
        Assert.Equal(
            "t.id IN (SELECT c1.patientId FROM `my-project.fhir_export.Observation` AS t2, UNNEST(t2.performer) AS c1 WHERE c1.patientId IS NOT NULL AND"
            + " (t2.id IN (SELECT t3.id FROM `my-project.fhir_export.Observation` AS t3, UNNEST(t3.performer) AS c2, `my-project.fhir_export.Practitioner` AS t4"
            + $" WHERE t4.id = c2.practitionerId AND {HumanName("t4", 3, "smith")})"
            + " OR t2.id IN (SELECT t5.id FROM `my-project.fhir_export.Observation` AS t5, UNNEST(t5.performer) AS c7, `my-project.fhir_export.Organization` AS t6"
            + $" WHERE t6.id = c7.organizationId AND {OrganizationName("t6", 8, "smith")})"
            + " OR t2.id IN (SELECT t7.id FROM `my-project.fhir_export.Observation` AS t7, UNNEST(t7.performer) AS c9, `my-project.fhir_export.Patient` AS t8"
            + $" WHERE t8.id = c9.patientId AND {HumanName("t8", 10, "smith")})"
            + " OR t2.id IN (SELECT t9.id FROM `my-project.fhir_export.Observation` AS t9, UNNEST(t9.performer) AS c14, `my-project.fhir_export.RelatedPerson` AS t10"
            + $" WHERE t10.id = c14.relatedPersonId AND {HumanName("t10", 15, "smith")})))",
            Where("Patient?_has:Observation:performer:performer.name=smith"));

    [Fact]
    public void A_has_with_several_source_paths_is_one_semi_join_for_each() =>
        Assert.Equal(
            "(t.id IN (SELECT c1.endpointId FROM `my-project.fhir_export.ImagingStudy` AS t2, UNNEST(t2.endpoint) AS c1 WHERE c1.endpointId IS NOT NULL AND t2.status = 'available')"
            + " OR t.id IN (SELECT c3.endpointId FROM `my-project.fhir_export.ImagingStudy` AS t3, UNNEST(t3.series) AS c2, UNNEST(c2.endpoint) AS c3 WHERE c3.endpointId IS NOT NULL AND t3.status = 'available'))",
            Where("Endpoint?_has:ImagingStudy:endpoint:status=available"));

    [Fact]
    public void A_has_through_a_reference_to_any_type_has_no_sql() =>
        Assert.Contains("entity", NoSql("Observation?_has:AuditEvent:entity:agent=5").Text, StringComparison.Ordinal);

    [Fact]
    public void A_compartment_of_its_own_type_is_the_resource_itself()
    {
        var result = Sql.Query("Encounter/5/Encounter");
        Assert.EndsWith("\nWHERE t.id = '5'", result.Sql!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.NotInOwnCompartment);
    }

    // R4's Patient compartment has link for Patient and no {def}. Patient/23/Patient does not find patient 23 itself.
    [Fact]
    public void A_compartment_with_no_def_does_not_find_its_own_resource_and_a_note_says_so()
    {
        var result = Sql.Query("Patient/23/Patient");
        Assert.EndsWith("\nWHERE EXISTS (SELECT 1 FROM UNNEST(t.link) AS c1 WHERE c1.other.patientId = '23')", result.Sql!.Readable);
        var note = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInOwnCompartment);
        Assert.Equal(Severity.Note, note.Severity);
        Assert.Contains("Patient", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("23", note.Text, StringComparison.Ordinal);
    }

    // Encounter's practitioner and participant are both participant.individual. The test is written once.
    [Fact]
    public void Two_compartment_parameters_on_the_same_field_give_one_test() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM UNNEST(t.participant) AS c1 WHERE c1.individual.practitionerId = '5')",
            Where("Practitioner/5/Encounter"));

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
        Assert.Equal(["t", "c1", "t2", "c2", "t3", "c3", "t4", "c4", "c5", "c6"], aliases);
    }
}
