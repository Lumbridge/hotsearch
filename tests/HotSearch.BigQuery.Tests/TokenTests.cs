using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

public class TokenTests
{
    [Fact]
    public void A_code_compares_the_column() =>
        Assert.EndsWith("WHERE t.gender = 'male'", Sql.Query("Patient?gender=male").Sql!.Readable);

    [Fact]
    public void A_codeable_concept_looks_in_each_coding() =>
        Assert.EndsWith(
            "WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005')",
            Sql.Query("Observation?code=http://snomed.info/sct|364075005").Sql!.Readable);

    [Theory]
    [InlineData("Observation?code=364075005", "c1.code = '364075005'", "system")]
    [InlineData("Observation?code=|364075005", "c1.system IS NULL AND c1.code = '364075005'", null)]
    [InlineData("Observation?code=http://snomed.info/sct|", "c1.system = 'http://snomed.info/sct'", "c1.code")]
    public void The_system_is_compared_only_as_written(string query, string expected, string? absent)
    {
        var text = Sql.Query(query).Sql!.Readable;
        Assert.Contains(expected, text);
        if (absent is not null) Assert.DoesNotContain(absent + " =", text);
    }

    [Fact]
    public void An_nhs_number_looks_in_each_identifier() =>
        Assert.Contains("FROM UNNEST(t.identifier) AS c1 WHERE c1.system = 'https://fhir.nhs.uk/Id/nhs-number' AND c1.value = '9000000009'",
            Sql.Query("Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009").Sql!.Readable);

    [Fact]
    public void Not_also_matches_records_with_no_value() =>
        Assert.EndsWith("WHERE NOT IFNULL(t.gender = 'male', FALSE)", Sql.Query("Patient?gender:not=male").Sql!.Readable);

    [Theory]
    [InlineData("Patient?gender:missing=true", "WHERE t.gender IS NULL")]
    [InlineData("Patient?identifier:missing=true", "WHERE ARRAY_LENGTH(t.identifier) = 0")]
    public void Missing_is_null_or_empty(string query, string expected) =>
        Assert.EndsWith(expected, Sql.Query(query).Sql!.Readable);

    [Fact]
    public void Either_value_is_or() =>
        Assert.EndsWith("WHERE (t.gender = 'male' OR t.gender = 'female')", Sql.Query("Patient?gender=male,female").Sql!.Readable);

    [Fact]
    public void Text_searches_the_text_and_each_display_like_a_string()
    {
        var text = Sql.Query("Condition?code:text=asthma").Sql!.Readable;
        Assert.Contains("NORMALIZE(t.code.text, NFD)", text);
        Assert.Contains("NORMALIZE(c1.display, NFD)", text);
    }

    [Fact]
    public void Of_type_matches_the_type_coding_and_the_value()
    {
        var text = Sql.Query("Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053").Sql!.Readable;
        Assert.Contains("c2.system = 'http://terminology.hl7.org/CodeSystem/v2-0203' AND c2.code = 'MR'", text);
        Assert.Contains("c1.value = '446053'", text);
    }

    [Fact]
    public void Not_on_two_paths_joins_them_with_and_and_each_passes_a_record_with_no_value()
    {
        var text = Sql.Query("DocumentReference?identifier:not=x").Sql!.Readable;
        Assert.Contains("t.masterIdentifier", text);
        Assert.Contains("t.identifier", text);
        Assert.Contains("NOT IFNULL(", text);
        Assert.Contains("NOT EXISTS (SELECT 1 FROM UNNEST(t.identifier)", text);
        Assert.Contains(") AND NOT EXISTS", text);
    }

    [Fact]
    public void Not_on_a_repeating_element_is_the_complement_of_the_match() =>
        Assert.EndsWith(
            "WHERE NOT EXISTS (SELECT 1 FROM UNNEST(t.category) AS c1 WHERE c1 = 'food')",
            Sql.Query("AllergyIntolerance?category:not=food").Sql!.Readable);

    [Fact]
    public void Not_on_a_codeable_concept_needs_no_null_guard() =>
        Assert.EndsWith(
            "WHERE NOT EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.code = 'x')",
            Sql.Query("Observation?code:not=x").Sql!.Readable);

    [Fact]
    public void Several_codes_in_one_coding_are_ored_inside_one_unnest() =>
        Assert.EndsWith(
            "WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE (c1.code = 'a' OR c1.code = 'b'))",
            Sql.Query("Observation?code=a,b").Sql!.Readable);

    [Fact]
    public void A_boolean_compares_with_true_or_false() =>
        Assert.EndsWith("WHERE t.active = TRUE", Sql.Query("Patient?active=true").Sql!.Readable);

    [Fact]
    public void A_boolean_that_is_not_true_or_false_is_a_message_and_never_a_throw()
    {
        var result = WriteTokens("Patient", "active", null, new TokenValue(null, "SECRETVALUE"));
        Assert.Null(result.Sql);
        var message = Assert.Single(result.Messages);
        Assert.Equal(BigQueryMessageCodes.NotInSql, message.Code);
        Assert.DoesNotContain("SECRETVALUE", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_that_is_not_a_token_is_a_message_and_never_a_throw()
    {
        var result = WriteTokens("Patient", "gender", Modifier.Not, new TextValue("SECRETVALUE"));
        Assert.Null(result.Sql);
        Assert.Equal(BigQueryMessageCodes.NotInSql, Assert.Single(result.Messages).Code);
    }

    [Fact]
    public void A_system_alone_on_a_concept_matches_any_code_in_it()
    {
        var result = WriteTokens("Observation", "code", null, new TokenValue("http://snomed.info/sct", null));
        Assert.EndsWith("WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct')", result.Sql!.Readable);
    }

    private static WriteResult WriteTokens(string type, string code, Modifier? modifier, params SearchValue[] values)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope(type),
            [new ParameterCriterion([], code, modifier, [.. values])], [], new ResultOptions());
        return new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
    }

    [Theory]
    [InlineData("Patient?gender=http://hl7.org/fhir/administrative-gender|male")]
    [InlineData("Patient?gender=|male")]
    public void A_system_on_a_plain_code_is_not_in_sql(string query)
    {
        var result = Sql.Query(query);
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql && m.Text.StartsWith("gender", StringComparison.Ordinal)
            || m.Code == BigQueryMessageCodes.NotInSql && m.Text.StartsWith("active", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Observation?code:in=http://x")]
    [InlineData("Observation?code:below=364075005")]
    [InlineData("Observation?code:above=364075005")]
    [InlineData("Observation?code:not-in=http://x")]
    public void Terminology_modifiers_have_no_sql(string query)
    {
        var result = Sql.Query(query);
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql && m.Text.StartsWith("code:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_phone_number_looks_in_the_telecom_with_that_system() =>
        Assert.EndsWith(
            "WHERE EXISTS (SELECT 1 FROM UNNEST(t.telecom) AS c1 WHERE c1.system = 'phone' AND c1.value = '01234')",
            Sql.Query("Patient?phone=01234").Sql!.Readable);

    [Fact]
    public void A_coding_compares_its_system_and_code() =>
        Assert.EndsWith(
            "WHERE EXISTS (SELECT 1 FROM UNNEST(t.meta.security) AS c1 WHERE c1.system = 'http://x' AND c1.code = 'y')",
            Sql.Query("Patient?_security=http://x|y").Sql!.Readable);

    [Fact]
    public void A_uri_compares_exactly() =>
        Assert.EndsWith("OR t.event.uri = 'http://x')",
            Sql.Query("MessageDefinition?event=http://x").Sql!.Readable);

    [Fact]
    public void Text_on_an_identifier_has_no_sql()
    {
        var result = Sql.Query("Patient?identifier:text=x");
        Assert.Null(result.Sql);
    }

    [Fact]
    public void Of_type_on_a_code_has_no_sql()
    {
        var result = Sql.Query("Observation?code:of-type=a|b|c");
        Assert.Null(result.Sql);
    }

    [Fact]
    public void A_value_with_a_quote_stays_in_the_parameter()
    {
        var result = Sql.Query(@"Patient?identifier=a\'b");
        Assert.Equal("a'b", Assert.Single(result.Sql!.Parameters).Value);
        Assert.Contains("@p1", result.Sql.Parameterized);
    }

    [Fact]
    public void Messages_never_repeat_the_value()
    {
        var result = Sql.Query("Patient?gender=SECRETVALUE|male");
        Assert.All(result.Messages, m => Assert.DoesNotContain("SECRETVALUE", m.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_system_alone_still_needs_the_element()
    {
        Assert.EndsWith("WHERE t.identifier IS NOT NULL AND t.identifier.system IS NULL",
            Sql.Query("Composition?identifier=|").Sql!.Readable);
        Assert.EndsWith("WHERE NOT IFNULL(t.identifier IS NOT NULL AND t.identifier.system IS NULL, FALSE)",
            Sql.Query("Composition?identifier:not=|").Sql!.Readable);
    }

    [Fact]
    public void An_empty_system_alone_on_a_coding_needs_the_coding() =>
        Assert.EndsWith("WHERE t.type IS NOT NULL AND t.type.system IS NULL", Sql.Query("AuditEvent?type=|").Sql!.Readable);

    [Fact]
    public void An_empty_system_alone_under_an_unnest_needs_the_struct_and_not_the_element()
    {
        var text = Sql.Query("AuditEvent?entity-role=|").Sql!.Readable;
        Assert.Contains("AS c1 WHERE c1.role IS NOT NULL AND c1.role.system IS NULL", text);
    }

    [Fact]
    public void An_empty_system_alone_on_a_concept_needs_only_the_coding() =>
        Assert.EndsWith("AS c1 WHERE c1.system IS NULL)", Sql.Query("Observation?code=|").Sql!.Readable);

    [Fact]
    public void A_token_on_a_string_ignores_case() =>
        Assert.EndsWith("WHERE LOWER(t.batch.lotNumber) = LOWER('Ab1')", Sql.Query("Medication?lot-number=Ab1").Sql!.Readable);

    [Fact]
    public void An_id_stays_case_sensitive_under_not() =>
        Assert.EndsWith("WHERE NOT IFNULL(t.id = 'Ab', FALSE)", Sql.Query("Patient?_id:not=Ab").Sql!.Readable);

    [Fact]
    public void A_code_stays_case_sensitive() =>
        Assert.EndsWith("WHERE t.gender = 'Male'", WriteTokens("Patient", "gender", null, new TokenValue(null, "Male")).Sql!.Readable);

    [Fact]
    public void Text_on_an_identifier_names_only_the_parameter()
    {
        var message = Assert.Single(Sql.Query("Patient?identifier:text=x").Messages);
        Assert.Equal("identifier:text has no SQL.", message.Text);
    }

    [Theory]
    [InlineData("\u0301")]
    [InlineData("\u0301\u0302")]
    public void Text_with_only_marks_has_no_sql(string value)
    {
        var result = WriteTokens("Observation", "code", Modifier.Text, new TextValue(value));
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(BigQueryMessageCodes.NotInSql, error.Code);
        Assert.DoesNotContain(value, error.Text, StringComparison.Ordinal);
    }
}
