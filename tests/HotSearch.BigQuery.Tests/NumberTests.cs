using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

public class NumberTests
{
    private const string Quantity = "t.value.quantity";

    private static string Where(string query)
    {
        var text = Sql.Query(query).Sql!.Readable;
        return text[(text.IndexOf("\nWHERE ", StringComparison.Ordinal) + 7)..];
    }

    [Fact]
    public void A_value_is_a_range_from_its_precision()
    {
        var text = Sql.Query("Observation?value-quantity=5.4|http://unitsofmeasure.org|mg").Sql!.Readable;
        Assert.Contains(">= 5.35", text);
        Assert.Contains("< 5.45", text);
        Assert.Contains("system = 'http://unitsofmeasure.org'", text);
        Assert.Contains("code = 'mg'", text);
    }

    [Fact]
    public void A_unit_with_no_system_matches_code_or_unit() =>
        Assert.Contains("(t.value.quantity.code = 'mg' OR t.value.quantity.unit = 'mg')", Sql.Query("Observation?value-quantity=5.4||mg").Sql!.Readable);

    [Fact]
    public void Approximately_is_ten_percent()
    {
        var text = Sql.Query("Observation?value-quantity=ap5.4").Sql!.Readable;
        Assert.Contains("4.86", text);
        Assert.Contains("5.94", text);
    }

    [Fact]
    public void Sampled_data_is_left_out_with_a_note() =>
        Assert.Contains(Sql.Query("Observation?value-quantity=5.4").Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);

    private const string Dec = "c1.probability.decimal";
    private const string Low = "c2.probability.`range`.low.value";
    private const string High = "c2.probability.`range`.high.value";

    private static string Decimal(string query)
    {
        var where = Where(query);
        var start = where.IndexOf("WHERE ", StringComparison.Ordinal) + 6;
        return where[start..where.IndexOf(") OR EXISTS", StringComparison.Ordinal)];
    }

    private static string RangePart(string query)
    {
        var where = Where(query);
        var start = where.LastIndexOf("WHERE ", StringComparison.Ordinal) + 6;
        return where[start..^2];
    }

    [Theory]
    [InlineData("5.4", $"({Dec} >= 5.35 AND {Dec} < 5.45)")]
    [InlineData("eq5.4", $"({Dec} >= 5.35 AND {Dec} < 5.45)")]
    [InlineData("ne5.4", $"({Dec} < 5.35 OR {Dec} >= 5.45)")]
    [InlineData("gt5.4", $"{Dec} >= 5.45")]
    [InlineData("lt5.4", $"{Dec} < 5.35")]
    [InlineData("ge5.4", $"{Dec} >= 5.35")]
    [InlineData("le5.4", $"{Dec} < 5.45")]
    [InlineData("sa5.4", $"{Dec} >= 5.45")]
    [InlineData("eb5.4", $"{Dec} < 5.35")]
    [InlineData("ap5.4", $"({Dec} <= 5.94 AND {Dec} >= 4.86)")]
    public void Every_prefix_on_a_plain_number(string value, string condition) =>
        Assert.Equal(condition, Decimal($"RiskAssessment?probability={value}"));

    [Theory]
    [InlineData("100", "99.5", "100.5")]
    [InlineData("1e2", "95", "105")]
    [InlineData("5.4", "5.35", "5.45")]
    [InlineData("-5.4", "-5.45", "-5.35")]
    [InlineData("-100", "-100.5", "-99.5")]
    [InlineData("1.5e-3", "0.001495", "0.001505")]
    public void The_bounds_follow_the_precision_of_the_text(string value, string from, string to) =>
        Assert.Equal($"({Dec} >= {from} AND {Dec} < {to})", Decimal($"RiskAssessment?probability={value}"));

    [Fact]
    public void A_negative_value_with_a_prefix() =>
        Assert.Equal($"{Dec} >= -5.45", Decimal("RiskAssessment?probability=ge-5.4"));

    [Fact]
    public void An_integer_column_is_compared_with_the_same_bounds() =>
        Assert.Equal(
            "EXISTS (SELECT 1 FROM UNNEST(t.variant) AS c1 WHERE (c1.`end` >= 2.5 AND c1.`end` < 3.5))",
            Where("MolecularSequence?variant-end=3"));

    [Fact]
    public void Several_values_are_ored() =>
        Assert.Equal(
            "((t.quantity.value >= 2.5 AND t.quantity.value < 3.5) OR (t.quantity.value >= 6.5 AND t.quantity.value < 7.5))",
            Where("ChargeItem?quantity=3,7"));

    [Fact]
    public void The_whole_condition_is_exact_for_a_quantity_with_a_system() =>
        Assert.Equal(
            "((t.value.quantity.value >= 5.35 AND t.value.quantity.value < 5.45 AND t.value.quantity.system = 'http://unitsofmeasure.org' AND t.value.quantity.code = 'mg'))",
            Where("Observation?value-quantity=5.4|http://unitsofmeasure.org|mg"));

    [Fact]
    public void Ne_with_a_unit_keeps_its_or_inside_brackets() =>
        Assert.Equal(
            "((t.length.value < 5.35 OR t.length.value >= 5.45) AND (t.length.code = 'd' OR t.length.unit = 'd'))",
            Where("Encounter?length=ne5.4||d"));

    [Fact]
    public void A_range_target_overlaps_the_search_range_and_is_open_at_a_missing_end()
    {
        Assert.Equal($"({High} >= 5.45 OR ({High} IS NULL AND {Low} IS NOT NULL))", RangePart("RiskAssessment?probability=gt5.4"));
        Assert.Equal($"({Low} >= 5.35 AND {High} < 5.45)", RangePart("RiskAssessment?probability=5.4"));
        Assert.Equal($"({Low} < 5.35 OR ({Low} IS NULL AND {High} IS NOT NULL))", RangePart("RiskAssessment?probability=lt5.4"));
        Assert.Equal($"{Low} >= 5.45", RangePart("RiskAssessment?probability=sa5.4"));
        Assert.Equal($"{High} < 5.35", RangePart("RiskAssessment?probability=eb5.4"));
        Assert.Equal(
            $"(({Low} <= 5.94 OR ({Low} IS NULL AND {High} IS NOT NULL)) AND ({High} >= 4.86 OR ({High} IS NULL AND {Low} IS NOT NULL)))",
            RangePart("RiskAssessment?probability=ap5.4"));
    }

    [Fact]
    public void Money_compares_its_currency()
    {
        var where = Where("Invoice?totalgross=5.4||GBP");
        Assert.Equal("(t.totalGross.value >= 5.35 AND t.totalGross.value < 5.45 AND t.totalGross.currency = 'GBP')", where);
        Assert.Equal(where, Where("Invoice?totalgross=5.4|urn:iso:std:iso:4217|GBP"));
        Assert.Equal("t.totalGross.value >= 5.35 AND t.totalGross.value < 5.45", Where("Invoice?totalgross=5.4").Trim('(', ')'));
    }

    [Fact]
    public void Money_with_another_system_has_no_sql()
    {
        var result = Sql.Query("Invoice?totalgross=5.4|http://unitsofmeasure.org|GBP");
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql && m.Text.StartsWith("totalgross has no SQL.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_system_with_no_code_has_no_sql()
    {
        var result = Sql.Query("Observation?value-quantity=5.4|http://unitsofmeasure.org|");
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }

    [Theory]
    [InlineData("1e400")]
    [InlineData("99999999999999999999999999999")]
    [InlineData("1e-40")]
    public void A_value_too_large_for_decimal_is_an_error_that_names_the_parameter(string value)
    {
        var result = Write("RiskAssessment", "probability", new OrderedValue(null, value));
        Assert.Null(result.Sql);
        var message = Assert.Single(result.Messages);
        Assert.Equal(BigQueryMessageCodes.NotInSql, message.Code);
        Assert.StartsWith("probability has no SQL.", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(value, message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("e5")]
    public void A_bad_number_in_a_direct_request_is_an_error(string value)
    {
        var result = Write("RiskAssessment", "probability", new OrderedValue(null, value));
        Assert.Null(result.Sql);
        Assert.Equal("probability has no SQL. It is a number that SQL cannot hold here.", Assert.Single(result.Messages).Text);
    }

    [Fact]
    public void A_text_value_and_a_bad_prefix_in_a_direct_request_are_errors()
    {
        Assert.Equal("probability has no SQL. It takes a number.", Assert.Single(Write("RiskAssessment", "probability", new TextValue("5")).Messages).Text);
        Assert.Equal("probability has no SQL. Its prefix is not known.", Assert.Single(Write("RiskAssessment", "probability", new OrderedValue((Prefix)99, "5")).Messages).Text);
    }

    [Fact]
    public void A_unit_on_a_plain_number_has_no_sql()
    {
        var result = Write("RiskAssessment", "probability", new QuantityValue(null, "5", null, "mg"));
        Assert.Null(result.Sql);
        Assert.Equal("probability has no SQL. A number has no unit to compare.", Assert.Single(result.Messages).Text);
    }

    [Fact]
    public void A_modifier_in_a_direct_request_is_an_error()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("RiskAssessment"),
            [new ParameterCriterion([], "probability", Modifier.Not, [new OrderedValue(null, "5")])], [], new ResultOptions());
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
        Assert.Null(result.Sql);
        Assert.Equal("probability:not has no SQL.", Assert.Single(result.Messages).Text);
    }

    [Fact]
    public void Values_stay_in_parameters()
    {
        var result = Sql.Query("Observation?value-quantity=5.4||mg").Sql!;
        Assert.DoesNotContain("5.35", result.Parameterized, StringComparison.Ordinal);
        Assert.DoesNotContain("'mg'", result.Parameterized, StringComparison.Ordinal);
        Assert.Contains(result.Parameters, p => p.Type == "FLOAT64");
    }

    private static WriteResult Write(string type, string code, params SearchValue[] values)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope(type),
            [new ParameterCriterion([], code, null, [.. values])], [], new ResultOptions());
        return new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
    }
}
