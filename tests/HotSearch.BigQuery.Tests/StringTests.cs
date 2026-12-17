using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

public class StringTests
{
    private static string Fold(string term) =>
        $@"LOWER(REGEXP_REPLACE(NORMALIZE({term}, NFD), r'\pM', ''))";

    [Fact]
    public void A_name_starts_with_the_value_ignoring_case_and_accents() =>
        Assert.Contains("STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Zoë', NFD), r'\\pM', '')))",
            Sql.Query("Patient?family=Zoë").Sql!.Readable);

    [Fact]
    public void Exact_is_equality() =>
        Assert.Contains("c1.family = 'Le Fay'", Sql.Query("Patient?family:exact=Le%20Fay").Sql!.Readable);

    [Fact]
    public void Contains_looks_for_the_folded_text_and_takes_percent_and_underscore_as_they_are()
    {
        var sql = Sql.Query("Patient?family:contains=50%25_off").Sql!;
        Assert.Contains($"STRPOS({Fold("c1.family")}, {Fold("'50%_off'")}) > 0", sql.Readable);
        Assert.Equal("50%_off", sql.Parameters.Single().Value);
    }

    [Fact]
    public void Contains_folds_both_sides_the_same_way() =>
        Assert.Contains($"STRPOS({Fold("t.name")}, {Fold("'ZOË'")}) > 0",
            Sql.Query("Organization?name:contains=ZOË").Sql!.Readable);

    [Fact]
    public void A_value_with_a_quote_and_a_new_line_stays_in_its_literal() =>
        Assert.Contains(@"c1.family = 'O\'Brien\u000A'", Sql.Query("Patient?family:exact=O'Brien%0A").Sql!.Readable);

    [Fact]
    public void A_value_with_a_quote_is_a_parameter_in_the_other_text()
    {
        var sql = Sql.Query("Patient?family=O'Brien").Sql!;
        Assert.DoesNotContain("Brien", sql.Parameterized);
        Assert.Equal("O'Brien", sql.Parameters.Single().Value);
    }

    [Fact]
    public void A_plain_string_column_is_one_test() =>
        Assert.EndsWith($"WHERE STARTS_WITH({Fold("t.name")}, {Fold("'Acme'")})",
            Sql.Query("Account?name=Acme").Sql!.Readable);

    [Fact]
    public void Several_values_are_alternatives() =>
        Assert.EndsWith($"WHERE (STARTS_WITH({Fold("t.name")}, {Fold("'a'")}) OR STARTS_WITH({Fold("t.name")}, {Fold("'b'")}))",
            Sql.Query("Account?name=a,b").Sql!.Readable);

    [Fact]
    public void A_parameter_with_two_paths_searches_both()
    {
        var text = Sql.Query("Organization?name=Acme").Sql!.Readable;
        Assert.Contains($"STARTS_WITH({Fold("t.name")}, ", text);
        Assert.Contains("FROM UNNEST(t.alias) AS c1 WHERE STARTS_WITH(", text);
    }

    [Fact]
    public void A_name_searches_each_of_its_string_parts()
    {
        var text = Sql.Query("Patient?name=Smi").Sql!.Readable;
        Assert.Contains("FROM UNNEST(t.name) AS c1 WHERE (", text);
        foreach (var part in new[] { "c1.text", "c1.family" })
        {
            Assert.Contains($"STARTS_WITH({Fold(part)}, ", text);
        }

        foreach (var part in new[] { "given", "prefix", "suffix" })
        {
            Assert.Contains($"EXISTS (SELECT 1 FROM UNNEST(c1.{part}) AS ", text);
        }

        Assert.DoesNotContain("c1.use", text);
        Assert.DoesNotContain("c1.period", text);
    }

    [Fact]
    public void A_given_name_is_looked_for_in_each_given_value() =>
        Assert.Contains($"EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE STARTS_WITH({Fold("c2")}, {Fold("'Zo'")}))",
            Sql.Query("Patient?name=Zo").Sql!.Readable);

    [Fact]
    public void Several_values_of_a_name_are_in_each_part()
    {
        var text = Sql.Query("Patient?name:exact=A,B").Sql!.Readable;
        Assert.Contains("(c1.text = 'A' OR c1.text = 'B') OR (c1.family = 'A' OR c1.family = 'B') OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE (c2 = 'A' OR c2 = 'B'))", text);
    }

    [Fact]
    public void An_address_searches_each_of_its_string_parts()
    {
        var text = Sql.Query("Patient?address=Leeds").Sql!.Readable;
        Assert.Contains("FROM UNNEST(t.address) AS c1 WHERE (", text);
        foreach (var part in new[] { "c1.text", "c1.city", "c1.district", "c1.state", "c1.postalCode", "c1.country" })
        {
            Assert.Contains($"STARTS_WITH({Fold(part)}, ", text);
        }

        Assert.Contains("EXISTS (SELECT 1 FROM UNNEST(c1.line) AS c2 WHERE ", text);
        Assert.DoesNotContain("c1.use", text);
        Assert.DoesNotContain("c1.type", text);
    }

    [Fact]
    public void An_address_that_does_not_repeat_is_searched_under_its_column() =>
        Assert.Contains($"STARTS_WITH({Fold("t.address.city")}, ", Sql.Query("Location?address=Leeds").Sql!.Readable);

    [Fact]
    public void A_postcode_is_one_part() =>
        Assert.Contains($"STARTS_WITH({Fold("c1.postalCode")}, {Fold("'LS1'")})", Sql.Query("Patient?address-postalcode=LS1").Sql!.Readable);

    [Fact]
    public void A_nested_string_looks_in_each_repeat()
    {
        var text = Sql.Query("AuditEvent?agent-name=Smith").Sql!.Readable;
        Assert.Contains("EXISTS (SELECT 1 FROM UNNEST(t.agent) AS c1 WHERE STARTS_WITH(", text);
    }

    [Theory]
    [InlineData("Patient?phonetic=Smith", "phonetic has no SQL. It needs a sounds-like match.")]
    [InlineData("Patient?family:text=Smith", "family:text has no SQL.")]
    public void What_SQL_cannot_do_is_an_error_that_names_the_parameter(string query, string message)
    {
        var result = Sql.Query(query);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal(BigQueryMessageCodes.NotInSql, error.Code);
        Assert.Equal(message, error.Text);
    }

    private static WriteResult Write(string type, string code, Modifier? modifier, params SearchValue[] values)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope(type),
            [new ParameterCriterion([], code, modifier, [.. values])], [], new ResultOptions());
        return new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
    }

    [Fact]
    public void Direct_requests_never_throw_or_repeat_a_value()
    {
        foreach (var values in new SearchValue[][] { [new TokenValue(null, "SECRET")], [new TextValue(string.Empty)], [new TextValue("\u0301")], [] })
        {
            var result = Write("Organization", "name", null, values);
            Assert.Null(result.Sql);
            Assert.DoesNotContain(result.Messages, m => m.Text.Contains("SECRET", StringComparison.Ordinal));
            Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        }
    }

    [Fact]
    public void Used_columns_include_the_parts_of_a_name()
    {
        var used = Write("Patient", "name", null, new TextValue("A")).UsedColumns;
        Assert.Contains(("Patient", "name.given"), used);
        Assert.Contains(("Patient", "name.family"), used);
    }

    [Fact]
    public void A_uri_is_compared_as_it_is() =>
        Assert.EndsWith("WHERE t.url = 'http://example.org/fhir/ValueSet/x'", Sql.Query("ValueSet?url=http://example.org/fhir/ValueSet/x").Sql!.Readable);

    [Fact]
    public void A_uri_below_is_a_prefix_test() =>
        Assert.Contains("STARTS_WITH(t.url, 'http://example.org/fhir/')", Sql.Query("ValueSet?url:below=http://example.org/fhir/").Sql!.Readable);

    [Fact]
    public void A_uri_below_without_a_slash_stops_at_a_segment() =>
        Assert.EndsWith("WHERE (t.url = 'http://example.org/fhir' OR STARTS_WITH(t.url, CONCAT('http://example.org/fhir', '/')))",
            Sql.Query("ValueSet?url:below=http://example.org/fhir").Sql!.Readable);

    [Fact]
    public void A_uri_above_is_a_prefix_of_the_value_on_a_segment() =>
        Assert.EndsWith("WHERE (t.url = 'http://example.org/fhir/ValueSet/x' OR STARTS_WITH('http://example.org/fhir/ValueSet/x', IF(ENDS_WITH(t.url, '/'), t.url, CONCAT(t.url, '/'))))",
            Sql.Query("ValueSet?url:above=http://example.org/fhir/ValueSet/x").Sql!.Readable);

    [Fact]
    public void Several_uris_are_alternatives() =>
        Assert.EndsWith("WHERE (t.url = 'http://a' OR t.url = 'http://b')", Sql.Query("ValueSet?url=http://a,http://b").Sql!.Readable);

    [Fact]
    public void A_profile_is_looked_for_in_each_profile() =>
        Assert.EndsWith("WHERE EXISTS (SELECT 1 FROM UNNEST(t.meta.profile) AS c1 WHERE c1 = 'http://example.org/p')",
            Sql.Query("Patient?_profile=http://example.org/p").Sql!.Readable);

    [Fact]
    public void A_url_column_is_a_uri_column() =>
        Assert.EndsWith("WHERE t.channel.endpoint = 'https://example.org/hook'", Sql.Query("Subscription?url=https://example.org/hook").Sql!.Readable);

    [Fact]
    public void A_uri_with_a_quote_stays_in_its_literal() =>
        Assert.EndsWith(@"WHERE t.url = 'http://a\'b'", Sql.Query("ValueSet?url=http://a'b").Sql!.Readable);

    [Fact]
    public void Uri_contains_has_no_sql()
    {
        var result = Write("ValueSet", "url", Modifier.Contains, new TextValue("x"));
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m is { Code: BigQueryMessageCodes.NotInSql, Text: "url:contains has no SQL." });
    }

    [Fact]
    public void Not_on_a_string_has_no_sql()
    {
        var result = Write("Organization", "name", Modifier.Not, new TextValue("x"));
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m is { Code: BigQueryMessageCodes.NotInSql, Text: "name:not has no SQL." });
    }

    [Theory]
    [InlineData("Patient?family:missing=true")]
    [InlineData("ValueSet?url:missing=false")]
    public void Missing_is_central(string query) =>
        Assert.NotNull(Sql.Query(query).Sql);

    [Fact]
    public void A_profile_below_also_matches_each_version()
    {
        var sql = Sql.Query("Patient?_profile:below=https://fhir.hl7.org.uk/StructureDefinition/UKCore-Patient").Sql!;
        Assert.EndsWith("WHERE EXISTS (SELECT 1 FROM UNNEST(t.meta.profile) AS c1 WHERE (c1 = 'https://fhir.hl7.org.uk/StructureDefinition/UKCore-Patient' OR STARTS_WITH(c1, CONCAT('https://fhir.hl7.org.uk/StructureDefinition/UKCore-Patient', '/')) OR STARTS_WITH(c1, CONCAT('https://fhir.hl7.org.uk/StructureDefinition/UKCore-Patient', '|'))))",
            sql.Readable);
    }

    [Theory]
    [InlineData("below", "https://example.org/p|1")]
    [InlineData("above", "https://example.org/p")]
    [InlineData("above", "https://example.org/p|1")]
    public void A_profile_below_with_a_version_or_above_has_no_sql(string modifier, string value)
    {
        var result = Write("Patient", "_profile", modifier == "below" ? Modifier.Below : Modifier.Above, new TextValue(value));
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Severity == Severity.Error);
        Assert.Equal($"_profile:{modifier} has no SQL. A canonical has versions.", error.Text);
        Assert.DoesNotContain("example.org", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_url_below_is_not_changed_by_versions() =>
        Assert.DoesNotContain("'|'", Sql.Query("ValueSet?url:below=http://example.org/fhir").Sql!.Readable);
}
