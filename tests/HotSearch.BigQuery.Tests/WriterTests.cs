using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class WriterTests
{
    private static readonly Layout R4 = Layout.For(FhirVersion.R4);

    [Fact]
    public void Aliases_are_numbered_in_the_order_of_writing()
    {
        var context = Context();
        Assert.Equal("t", context.MainTableAlias("Observation"));
        Assert.Equal("c1", context.NextUnnestAlias("t", "code.coding"));
        Assert.Equal("t2", context.NextTableAlias("Patient"));
        Assert.Equal("c2", context.NextUnnestAlias("t2", "name"));
        Assert.Equal("t3", context.NextTableAlias("Encounter"));
        Assert.Equal("Patient", context.TableOf("c2"));
    }

    [Fact]
    public void A_column_under_an_unnest_is_recorded_with_its_whole_path()
    {
        var context = Context();
        var row = context.MainTableAlias("Observation");
        var coding = context.NextUnnestAlias(row, "code.coding");
        var patient = context.NextTableAlias("Patient");
        var name = context.NextUnnestAlias(patient, "name");
        var sql = new SqlText();
        context.Column(sql, coding, "system").Sql(" ");
        context.Column(sql, name, "period.end").Sql(" ");
        context.Column(sql, row, "code.coding");
        Assert.Equal("c1.system c2.period.`end` t.code.coding", sql.ToQuery().Readable);
        Assert.Equal(
            [("Observation", "code.coding.system"), ("Patient", "name.period.end"), ("Observation", "code.coding")],
            context.UsedColumns);
    }

    [Fact]
    public void Messages_are_about_the_whole_request_and_each_is_given_once()
    {
        var context = Context();
        Assert.False(context.Error(BigQueryMessageCodes.NotInSql, "x has no SQL."));
        Assert.False(context.Error(BigQueryMessageCodes.NotInSql, "x has no SQL."));
        context.Note(BigQueryMessageCodes.LeftOut, "y is left out.");
        Assert.Equal(
            [(Severity.Error, BigQueryMessageCodes.NotInSql, 0, 0), (Severity.Note, BigQueryMessageCodes.LeftOut, 0, 0)],
            context.Messages.Select(m => (m.Severity, m.Code, m.Start, m.Length)));
        Assert.True(context.HasErrors);
    }

    [Fact]
    public void An_extra_parameter_does_not_take_the_layout_columns_of_the_built_in_one()
    {
        var gender = new ParameterDefinition("Patient", "gender", ParameterType.Token, "A test parameter.",
            "Patient.extension('https://example.org/StructureDefinition/sex').value", false, false, ["code"], [], [], []);
        var options = new BigQueryOptions { Translator = new TranslatorOptions { ExtraParameters = [gender] } };
        var context = new WriterContext(R4, FhirDefinitions.For(FhirVersion.R4).WithParameters([gender]), options, FixedClock.Default);
        Assert.NotNull(Context().Paths("Patient", "gender"));
        Assert.NotSame(R4.Parameter("Patient", "gender"), context.Paths("Patient", "gender"));
    }

    [Fact]
    public void A_request_lists_the_columns_it_uses()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"),
            [new ParameterCriterion([], "_id", null, [new TokenValue(null, "23")])], [], new ResultOptions());
        var result = new RequestWriter(R4, new BigQueryOptions(), FixedClock.Default).Write(request);
        Assert.Equal("SELECT t.*\nFROM `Patient` AS t\nWHERE t.id = '23'", result.Sql!.Readable);
        Assert.Equal([("Patient", "id")], result.UsedColumns);
    }

    private static WriterContext Context() =>
        new(R4, FhirDefinitions.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default);
}
