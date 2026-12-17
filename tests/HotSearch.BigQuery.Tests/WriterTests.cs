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

    [Fact]
    public void Links_list_the_columns_of_each_table_they_join()
    {
        var writer = new RequestWriter(R4, new BigQueryOptions(), FixedClock.Default);
        var chain = writer.Write(new SearchRequest(FhirVersion.R4, new TypeScope("Observation"),
            [new ParameterCriterion([new ChainStep("patient", null)], "gender", null, [new TokenValue(null, "male")])], [], new ResultOptions()));
        Assert.Equal([("Observation", "subject.patientId"), ("Patient", "id"), ("Patient", "gender")], chain.UsedColumns);

        var has = writer.Write(new SearchRequest(FhirVersion.R4, new TypeScope("Patient"),
            [new ParameterCriterion([new HasStep("Observation", "patient")], "status", null, [new TokenValue(null, "final")])], [], new ResultOptions()));
        Assert.Equal([("Patient", "id"), ("Observation", "subject.patientId"), ("Observation", "status")], has.UsedColumns);

        // A chain through a repeating reference is a semi-join on the row's id. It reads the row's table again.
        var semiJoin = writer.Write(new SearchRequest(FhirVersion.R4, new TypeScope("Observation"),
            [new ParameterCriterion([new ChainStep("performer", "Practitioner")], "active", null, [new TokenValue(null, "true")])], [], new ResultOptions()));
        Assert.Equal(
            [("Observation", "id"), ("Observation", "performer"), ("Practitioner", "id"), ("Observation", "performer.practitionerId"), ("Practitioner", "active")],
            semiJoin.UsedColumns);

        var compartment = writer.Write(new SearchRequest(FhirVersion.R4, new CompartmentScope("Encounter", "5", "Condition"), [], [], new ResultOptions()));
        Assert.Equal("SELECT t.*\nFROM `Condition` AS t\nWHERE t.encounter.encounterId = '5'", compartment.Sql!.Readable);
        Assert.Equal([("Condition", "encounter.encounterId")], compartment.UsedColumns);
    }

    [Fact]
    public void Missing_on_a_reference_lists_the_typed_id_it_tests()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Condition"),
            [new ParameterCriterion([], "patient", Modifier.Missing, [new BooleanValue(false)])], [], new ResultOptions());
        var result = new RequestWriter(R4, new BigQueryOptions(), FixedClock.Default).Write(request);
        Assert.Equal([("Condition", "subject.patientId"), ("Condition", "subject.reference")], result.UsedColumns);
    }

    // No R4 path narrows a reference to more than one type. A path made here does: each typed id and each type name.
    [Fact]
    public void Missing_on_a_reference_narrowed_to_several_types_tests_each()
    {
        var context = Context();
        context.MainTableAlias("Observation");
        var sql = new SqlText();
        ColumnPath path = new([new ColumnStep("subject", false, null)], "Reference", ["Patient", "Group"]);
        Assert.True(MissingSql.TryWrite(context, "t", [path], ParameterType.Reference, new ParameterCriterion([], "x", Modifier.Missing, [new BooleanValue(true)]), sql));
        Assert.Equal(
            "NOT (t.subject.patientId IS NOT NULL OR t.subject.groupId IS NOT NULL"
            + " OR IFNULL(REGEXP_CONTAINS(t.subject.reference, r'/(?:Patient|Group)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))",
            sql.ToQuery().Readable);
    }

    [Theory]
    [InlineData(null, "(a OR b)")]
    [InlineData(Modifier.Not, "(a AND b)")]
    public void Paths_are_alternatives_but_under_not_none_may_match(Modifier? modifier, string expected)
    {
        var (context, sql) = Start();
        Assert.True(RequestWriter.TryWritePaths(context, "t", [Path("a"), Path("b")], ParameterType.Date, Criterion(modifier), sql, Fake));
        Assert.Equal(expected, sql.ToQuery().Readable);
    }

    [Fact]
    public void A_path_left_out_is_taken_out_of_the_text_with_a_warning()
    {
        var (context, sql) = Start();
        Assert.True(RequestWriter.TryWritePaths(context, "t", [Path("a"), Path("b", "Timing"), Path("c")], ParameterType.Date, Criterion(null), sql, Fake));
        Assert.Equal("(a OR c)", sql.ToQuery().Readable);
        var message = Assert.Single(context.Messages);
        Assert.Equal((Severity.Warning, BigQueryMessageCodes.PartNotSearched), (message.Severity, message.Code));
        Assert.Contains("Timing", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_of_a_type_that_fhir_does_not_search_is_dropped_with_no_message()
    {
        var (context, sql) = Start();
        Assert.True(RequestWriter.TryWritePaths(context, "t", [Path("a"), Path("b", "string"), Path("c", "Age")], ParameterType.Date, Criterion(null), sql, Fake));
        Assert.Equal("(a)", sql.ToQuery().Readable);
        Assert.Empty(context.Messages);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("A", "A")]
    [InlineData("A,B", "A and B")]
    [InlineData("A,B,C", "A, B and C")]
    public void Left_out_types_are_listed_in_english(string names, string expected) =>
        Assert.Equal(expected, RequestWriter.NaturalList(names.Length == 0 ? [] : names.Split(',')));

    [Fact]
    public void A_path_left_out_does_not_count_as_a_used_column()
    {
        var (context, sql) = Start();
        PathWriter write = (c, row, path, _, s) =>
        {
            c.Use("Patient", path.Steps[0].Name);
            return path.Type == "Timing" ? c.LeaveOut() : Fake(c, row, path, null!, s);
        };
        Assert.True(RequestWriter.TryWritePaths(context, "t", [Path("a"), Path("b", "Timing"), Path("c")], ParameterType.Date, Criterion(null), sql, write));
        Assert.Equal([("Patient", "a"), ("Patient", "c")], context.UsedColumns);
    }

    [Fact]
    public void A_path_left_out_under_not_is_an_error()
    {
        var (context, sql) = Start();
        Assert.False(RequestWriter.TryWritePaths(context, "t", [Path("a"), Path("b", "Timing")], ParameterType.Date, Criterion(Modifier.Not), sql, Fake));
        Assert.Equal(BigQueryMessageCodes.NotInSql, Assert.Single(context.Messages).Code);
    }

    [Fact]
    public void When_every_path_is_left_out_there_is_no_sql()
    {
        var (context, sql) = Start();
        Assert.False(RequestWriter.TryWritePaths(context, "t", [Path("b", "Timing")], ParameterType.Date, Criterion(null), sql, Fake));
        Assert.Equal(BigQueryMessageCodes.NotInSql, Assert.Single(context.Messages).Code);
    }

    [Fact]
    public void A_writer_that_fails_without_an_error_still_leaves_the_request_without_sql()
    {
        var (context, sql) = Start();
        Assert.False(RequestWriter.TryWritePaths(context, "t", [Path("a")], ParameterType.Date, Criterion(null), sql, (_, _, _, _, _) => false));
        Assert.True(context.HasErrors);
        Assert.Equal("x has no SQL.", Assert.Single(context.Messages).Text);
    }

    [Fact]
    public void A_writer_that_writes_nothing_leaves_the_request_without_sql()
    {
        var (context, sql) = Start();
        Assert.False(RequestWriter.TryWritePaths(context, "t", [Path("a")], ParameterType.Date, Criterion(null), sql, (_, _, _, _, _) => true));
        Assert.True(context.HasErrors);
        Assert.Equal(BigQueryMessageCodes.NotInSql, Assert.Single(context.Messages).Code);
    }

    private static WriterContext Context() =>
        new(R4, FhirDefinitions.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default);

    private static (WriterContext Context, SqlText Sql) Start()
    {
        var context = Context();
        context.MainTableAlias("Patient");
        return (context, new SqlText());
    }

    private static ColumnPath Path(string name, string type = "dateTime") => new([new ColumnStep(name, false, null)], type, []);

    private static ParameterCriterion Criterion(Modifier? modifier) => new([], "x", modifier, [new TokenValue(null, "1")]);

    // Writes the path's field name. A Timing path is left out.
    private static bool Fake(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        if (path.Type == "Timing")
        {
            return context.LeaveOut();
        }

        sql.Sql(path.Steps[0].Name);
        return true;
    }
}
