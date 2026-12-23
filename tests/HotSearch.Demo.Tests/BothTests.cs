namespace HotSearch.Demo.Tests;

// With both chosen, the answer is the FHIR query, or the English of a query, and the SQL after it.
public class BothTests
{
    private static Workbench Both(string text, Direction direction = Direction.ToQuery) =>
        new(FixedClock.Default) { Text = text, Direction = direction, AlsoSql = true };

    [Fact]
    public void English_gives_the_query_and_the_sql()
    {
        var result = Both("patients named Smith").Result;

        Assert.Equal(ResultKind.Done, result.Kind);
        Assert.Equal("Patient?name=Smith", result.Query);
        Assert.StartsWith("SELECT", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_gives_its_english_and_its_sql()
    {
        var result = Both("Patient?name=Smith", Direction.ToEnglish).Result;

        Assert.Equal("patients named Smith", result.English);
        Assert.StartsWith("SELECT", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_meaning_has_its_query_and_its_sql()
    {
        var result = Both("patients born after 01/02/1980").Result;

        Assert.Equal(2, result.Readings.Count);
        Assert.All(result.Readings, r =>
        {
            Assert.StartsWith("Patient?birthdate=gt1980-", r.Query, StringComparison.Ordinal);
            Assert.StartsWith("SELECT", r.Sql, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void A_breakdown_has_no_query_but_has_its_sql()
    {
        var result = Both("how many patients by gender").Result;

        Assert.Equal(ResultKind.Failed, result.Kind);
        Assert.Null(result.Query);
        Assert.StartsWith("SELECT", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_setup_says_why_there_is_no_sql()
    {
        var bench = Both("patients named Smith");
        bench.MappingsJson = "not json";
        var result = bench.Result;

        Assert.Equal("Patient?name=Smith", result.Query);
        Assert.Null(result.Sql);
        Assert.NotEmpty(result.SqlMessages);
    }

    [Fact]
    public void Without_both_there_is_no_sql_beside_the_query()
    {
        var result = new Workbench(FixedClock.Default) { Text = "patients named Smith" }.Result;

        Assert.Null(result.Sql);
    }

    [Theory]
    [InlineData(QueryForm.Readable, false, false)]
    [InlineData(QueryForm.Readable, true, true)]
    [InlineData(QueryForm.Post, true, true)]
    [InlineData(QueryForm.Sql, false, true)]
    public void The_sql_is_shown_alone_or_with_both(QueryForm form, bool alsoSql, bool expected) =>
        Assert.Equal(expected, new Workbench(FixedClock.Default) { Form = form, AlsoSql = alsoSql }.ShowsSql);

    [Fact]
    public void Sql_alone_is_not_both()
    {
        var bench = Both("patients named Smith");
        bench.Form = QueryForm.Sql;

        Assert.StartsWith("SELECT", bench.Result.Query, StringComparison.Ordinal);
        Assert.Null(bench.Result.Sql);
    }
}
