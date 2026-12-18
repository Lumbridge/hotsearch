using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

// _filter is its tree in the WHERE. Each test is written by its type's writer (R242).
public class FilterTests
{
    // The readable SQL of a query after "WHERE ".
    private static string Where(string query)
    {
        var translation = Sql.Query(query);
        Assert.True(translation.Sql is not null, string.Join(" ", translation.Messages.Select(m => m.Text)));
        var readable = translation.Sql!.Readable;
        var start = readable.IndexOf("\nWHERE ", StringComparison.Ordinal);
        Assert.True(start >= 0, readable);
        return readable[(start + "\nWHERE ".Length)..];
    }

    private static Message NotInSql(string query)
    {
        var translation = Sql.Query(query);
        Assert.Null(translation.Sql);
        return Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }

    [Fact]
    public void Or_of_two_parameters() =>
        Assert.Equal(
            $"({Where("Patient?name=Smith")} OR {Where("Patient?birthdate=gt1980")})",
            Where("Patient?_filter=name sw \"Smith\" or birthdate gt 1980"));

    [Fact]
    public void And_of_two_parameters() =>
        Assert.Equal(
            $"({Where("Patient?name=Smith")} AND {Where("Patient?birthdate=gt1980")})",
            Where("Patient?_filter=name sw \"Smith\" and birthdate gt 1980"));

    [Fact]
    public void English_or_gives_sql()
    {
        var translation = Sql.English("patients named Smith or born after 1980");
        Assert.Equal(Outcome.Success, translation.Outcome);
        Assert.NotNull(translation.Sql);
        Assert.DoesNotContain(translation.Messages, m => m.Code is MessageCodes.FilterSupport or MessageCodes.FilterQuantity);
        Assert.DoesNotContain(translation.Readings.SelectMany(r => r.Messages), m => m.Code is MessageCodes.FilterSupport or MessageCodes.FilterQuantity);
    }

    [Fact]
    public void English_quantity_in_a_filter_has_no_server_warning()
    {
        var translation = Sql.English("observations with value over 10 or between 2 and 4");
        Assert.NotNull(translation.Sql);
        Assert.DoesNotContain(translation.Messages, m => m.Code is MessageCodes.FilterSupport or MessageCodes.FilterQuantity);
    }

    // Review Focus: a patient with no birth date matches not (birthdate gt 1980), as in FHIR.
    [Fact]
    public void Not_keeps_a_record_with_no_value() =>
        Assert.Equal(
            $"NOT IFNULL({Where("Patient?birthdate=gt1980")}, FALSE)",
            Where("Patient?_filter=not (birthdate gt 1980)"));

    [Fact]
    public void A_filter_is_one_condition_with_the_others() =>
        Assert.Equal(
            $"{Where("Patient?gender=male")}\n  AND ({Where("Patient?name=Smith")} OR {Where("Patient?birthdate=gt1980")})",
            Where("Patient?gender=male&_filter=name sw \"Smith\" or birthdate gt 1980"));

    [Fact]
    public void Starts_with_and_contains()
    {
        Assert.Equal(Where("Patient?name=Smith"), Where("Patient?_filter=name sw \"Smith\""));
        Assert.Equal(Where("Patient?name:contains=mit"), Where("Patient?_filter=name co \"mit\""));
    }

    [Theory]
    [InlineData("ap")]
    [InlineData("ge")]
    [InlineData("ne")]
    [InlineData("eb")]
    public void Number_prefixes(string op) =>
        Assert.Equal(Where($"Observation?value-quantity={op}5.4"), Where($"Observation?_filter=value-quantity {op} 5.4"));

    [Fact]
    public void A_number_parameter_takes_its_prefix() =>
        Assert.Equal(Where("RiskAssessment?probability=lt0.5"), Where("RiskAssessment?_filter=probability lt 0.5"));

    [Fact]
    public void Quantity_with_a_unit_alias() =>
        Assert.Equal(
            Where("Observation?value-quantity=gt5|http://unitsofmeasure.org|mm[Hg]"),
            Where("Observation?_filter=value-quantity gt \"5|ucum|mm[Hg]\""));

    [Fact]
    public void Date_prefixes() =>
        Assert.Equal(Where("Patient?birthdate=sa2000-01"), Where("Patient?_filter=birthdate sa 2000-01"));

    [Fact]
    public void Reference_re() =>
        Assert.Equal(Where("Observation?subject=Patient/123"), Where("Observation?_filter=subject re Patient/123"));

    [Fact]
    public void Present()
    {
        Assert.Equal("t.gender IS NULL", Where("Patient?_filter=gender pr false"));
        Assert.Equal("t.gender IS NOT NULL", Where("Patient?_filter=gender pr true"));
    }

    [Theory]
    [InlineData("ss")]
    [InlineData("sb")]
    [InlineData("in")]
    [InlineData("ni")]
    public void Terminology_has_no_sql(string op)
    {
        var error = NotInSql($"Condition?_filter=code {op} x");
        Assert.Equal($"_filter has no SQL for {op} on code. It needs terminology.", error.Text);
        Assert.DoesNotContain("x", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void String_order_has_no_sql() =>
        Assert.StartsWith("_filter has no SQL for gt on name.", NotInSql("Patient?_filter=name gt \"a\"").Text);

    [Fact]
    public void Contains_on_a_number_has_no_sql() =>
        Assert.StartsWith("_filter has no SQL for co on value-quantity.", NotInSql("Observation?_filter=value-quantity co 5").Text);

    [Fact]
    public void A_test_the_table_does_not_have_has_no_sql() =>
        Assert.Equal("_filter has no SQL for po on gender.", NotInSql("Patient?_filter=gender po male").Text);

    [Fact]
    public void A_chain_has_no_sql_yet() =>
        Assert.StartsWith("_filter has no SQL for subject.name.", NotInSql("Observation?_filter=subject.name sw \"Smith\"").Text);

    [Fact]
    public void A_test_with_no_sql_under_or_fails_the_whole_filter() =>
        NotInSql("Patient?_filter=name sw \"Smith\" or gender ss male");

    [Fact]
    public void String_eq_folds_case_and_accents()
    {
        var where = Where("Patient?_filter=family eq \"Zoë\"");
        Assert.Contains("EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE ", where, StringComparison.Ordinal);
        Assert.Contains(
            @"LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')) = LOWER(REGEXP_REPLACE(NORMALIZE('Zoë', NFD), r'\pM', ''))",
            where,
            StringComparison.Ordinal);
    }

    [Fact]
    public void String_ew()
    {
        var where = Where("Patient?_filter=family ew \"son\"");
        Assert.Contains(
            @"ENDS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('son', NFD), r'\pM', '')))",
            where,
            StringComparison.Ordinal);
    }

    [Fact]
    public void String_ne_on_each_part_of_a_name()
    {
        var where = Where("Patient?_filter=name ne \"Smith\"");
        Assert.Contains(
            @"LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))",
            where,
            StringComparison.Ordinal);
        Assert.Contains("UNNEST(c1.given) AS c2 WHERE LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD)", where, StringComparison.Ordinal);
    }

    [Fact]
    public void Token_eq_ignores_case()
    {
        Assert.Equal("LOWER(t.gender) = LOWER('male')", Where("Patient?_filter=gender eq male"));
        Assert.Contains(
            "LOWER(c1.system) = LOWER('http://snomed.info/sct') AND LOWER(c1.code) = LOWER('44054006')",
            Where("Condition?_filter=code eq snomed|44054006"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void English_or_with_a_token()
    {
        var translation = Sql.English("patients with gender male or born after 1980");
        Assert.True(translation.Outcome == Outcome.Success, string.Join(" ", translation.Messages.Select(m => m.Text)));
        Assert.NotNull(translation.Sql);
    }

    [Fact]
    public void Id_keeps_its_case() =>
        Assert.Contains("t.id = 'Ab1'", Where("Patient?_filter=_id eq Ab1"), StringComparison.Ordinal);

    // Review Focus: ne needs a value. A patient with no gender does not match.
    [Fact]
    public void Ne_needs_a_value() =>
        Assert.Equal(
            "(t.gender IS NOT NULL AND NOT IFNULL(LOWER(t.gender) = LOWER('male'), FALSE))",
            Where("Patient?_filter=gender ne male"));

    // Review Focus: a condition with codings A and B matches code ne A. A coding with no code is not unequal.
    [Fact]
    public void Ne_matches_another_coding() =>
        Assert.Contains(
            "EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE (c1.code IS NOT NULL AND NOT IFNULL(LOWER(c1.code) = LOWER('44054006'), FALSE)))",
            Where("Condition?_filter=code ne 44054006"),
            StringComparison.Ordinal);

    // ne needs a value in every part that it compares. A coding with a system and no code does not match.
    [Fact]
    public void Ne_needs_the_system_and_the_code() =>
        Assert.Contains(
            "(c1.system IS NOT NULL AND c1.code IS NOT NULL AND NOT IFNULL(LOWER(c1.system) = LOWER('http://snomed.info/sct') AND LOWER(c1.code) = LOWER('44054006'), FALSE))",
            Where("Condition?_filter=code ne snomed|44054006"),
            StringComparison.Ordinal);

    // On a single Coding the guard is on the compared parts, not on the Coding.
    [Fact]
    public void Ne_on_a_single_coding_needs_its_parts() =>
        Assert.Equal(
            "(t.class.system IS NOT NULL AND t.class.code IS NOT NULL AND NOT IFNULL(LOWER(t.class.system) = LOWER('http://example.org/act') AND LOWER(t.class.code) = LOWER('AMB'), FALSE))",
            Where("Encounter?_filter=class ne http://example.org/act|AMB"));

    [Fact]
    public void Ne_on_an_identifier_needs_a_value() =>
        Assert.Contains(
            "EXISTS (SELECT 1 FROM UNNEST(t.identifier) AS c1 WHERE (c1.system IS NOT NULL AND c1.value IS NOT NULL AND NOT IFNULL(",
            Where("Patient?_filter=identifier ne https://fhir.nhs.uk/Id/nhs-number|9000000009"),
            StringComparison.Ordinal);

    [Fact]
    public void Uri_ne()
    {
        Assert.Contains("t.url <> 'http://a'", Where("ValueSet?_filter=url ne http://a"), StringComparison.Ordinal);
        Assert.Equal(Where("ValueSet?url=http://a"), Where("ValueSet?_filter=url eq http://a"));
        Assert.StartsWith("_filter has no SQL for sw on url.", NotInSql("ValueSet?_filter=url sw http://a").Text);
    }

    [Fact]
    public void Deep_brackets()
    {
        var filter = string.Concat(Enumerable.Repeat("not (", 100)) + "gender pr true" + new string(')', 100);
        var where = Where("Patient?_filter=" + filter);
        Assert.StartsWith(string.Concat(Enumerable.Repeat("NOT IFNULL(", 100)) + "t.gender IS NOT NULL", where, StringComparison.Ordinal);
    }

    [Fact]
    public void A_deep_tree_built_in_code_does_not_overflow()
    {
        FilterExpression expression = Test("gender", FilterOperator.Pr, "true");
        for (var i = 0; i < 100_000; i++)
        {
            expression = i % 2 == 0 ? new FilterNot(expression) : new FilterOr(expression, Test("gender", FilterOperator.Pr, "false"));
        }

        Assert.NotNull(Write(expression).Sql);
    }

    [Fact]
    public void Values_stay_in_literals()
    {
        const string Sentinel = "zzsentinelzz";
        var shape = Write(Test("name", FilterOperator.Sw, Sentinel)).Sql!.Readable;
        Assert.Contains(SqlText.Quote(Sentinel), shape, StringComparison.Ordinal);
        var random = new Random(23);
        for (var i = 0; i < 2_000; i++)
        {
            var value = new string([.. Enumerable.Range(0, random.Next(1, 20)).Select(_ => (char)random.Next(0, 0x3000))]);
            var result = Write(Test("name", FilterOperator.Sw, value));
            if (result.Sql is not { } sql)
            {
                // Marks alone fold to nothing. The string writer refuses them.
                Assert.Equal("name has no SQL. It has an empty value.", Assert.Single(result.Messages).Text);
                continue;
            }

            Assert.Equal(shape.Replace(SqlText.Quote(Sentinel), SqlText.Quote(value), StringComparison.Ordinal), sql.Readable);
            Assert.All(sql.Parameters, p => Assert.Equal(value, p.Value));
        }
    }

    [Theory]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "snomed|271649006", "http://snomed.info/sct", "271649006")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "loinc|8480-6", "http://loinc.org", "8480-6")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "rxnorm|1", "http://www.nlm.nih.gov/research/umls/rxnorm", "1")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "|male", "", "male")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "http://snomed.info/sct|", "http://snomed.info/sct", null)]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "male", null, "male")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, @"a\|b", null, "a|b")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, @"s|a\,b\$c\\d", "s", @"a,b$c\d")]
    public void Token_values(ParameterType type, FilterOperator op, string text, string? system, string? code) =>
        Assert.Equal(new TokenValue(system, code), FilterValues.Read(type, op, text));

    [Fact]
    public void Other_values()
    {
        Assert.Equal(new TextValue("Smith"), FilterValues.Read(ParameterType.String, FilterOperator.Sw, "Smith"));
        Assert.Equal(new TextValue("http://example.org"), FilterValues.Read(ParameterType.Uri, FilterOperator.Eq, "http://example.org"));
        Assert.Equal(new OrderedValue(Prefix.Ge, "1980"), FilterValues.Read(ParameterType.Date, FilterOperator.Ge, "1980"));
        Assert.Equal(new OrderedValue(Prefix.Ap, "5.4"), FilterValues.Read(ParameterType.Number, FilterOperator.Ap, "5.4"));
        Assert.Equal(new QuantityValue(Prefix.Gt, "5", null, null), FilterValues.Read(ParameterType.Quantity, FilterOperator.Gt, "5"));
        Assert.Equal(
            new QuantityValue(Prefix.Lt, "5", "http://unitsofmeasure.org", "mg"),
            FilterValues.Read(ParameterType.Quantity, FilterOperator.Lt, "5|ucum|mg"));
        Assert.Equal(new ReferenceValue("Patient", "123", null), FilterValues.Read(ParameterType.Reference, FilterOperator.Re, "Patient/123"));
        Assert.Equal(new ReferenceValue("Patient", "123", "2"), FilterValues.Read(ParameterType.Reference, FilterOperator.Re, "Patient/123/_history/2"));
        Assert.Equal(new ReferenceValue(null, "123", null), FilterValues.Read(ParameterType.Reference, FilterOperator.Re, "123"));
        Assert.Equal(
            new UrlReferenceValue("https://example.org/fhir/Patient/123", "2"),
            FilterValues.Read(ParameterType.Reference, FilterOperator.Re, "https://example.org/fhir/Patient/123/_history/2"));
        Assert.Equal(
            new UrlReferenceValue("https://example.org/fhir/Patient/123", null),
            FilterValues.Read(ParameterType.Reference, FilterOperator.Re, "https://example.org/fhir/Patient/123"));
        Assert.Equal(new BooleanValue(false), FilterValues.Read(ParameterType.Token, FilterOperator.Pr, "true"));
        Assert.Equal(new BooleanValue(true), FilterValues.Read(ParameterType.Date, FilterOperator.Pr, "FALSE"));
    }

    [Theory]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "a|b|c")]
    [InlineData(ParameterType.Token, FilterOperator.Eq, "")]
    [InlineData(ParameterType.Quantity, FilterOperator.Gt, "5|mg")]
    [InlineData(ParameterType.Reference, FilterOperator.Re, "Patient/1/2")]
    [InlineData(ParameterType.Reference, FilterOperator.Re, "")]
    [InlineData(ParameterType.String, FilterOperator.Pr, "yes")]
    [InlineData(ParameterType.Composite, FilterOperator.Eq, "a$b")]
    public void Values_with_no_form(ParameterType type, FilterOperator op, string text) =>
        Assert.Null(FilterValues.Read(type, op, text));

    [Fact]
    public void A_value_with_no_form_is_an_error_that_does_not_repeat_it()
    {
        var error = NotInSql("Observation?_filter=subject re Patient/qqq/2");
        Assert.DoesNotContain("qqq", error.Text, StringComparison.Ordinal);
    }

    private static FilterTest Test(string code, FilterOperator op, string value) =>
        new([new FilterPathStep(code, null)], op, value, true);

    private static WriteResult Write(FilterExpression expression)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(expression)], [], new ResultOptions());
        return new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
    }
}
