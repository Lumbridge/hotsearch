namespace HotSearch.BigQuery.Tests;

public class ColumnListTests
{
    private const string Header = "table_name,field_path,data_type\n";

    [Fact]
    public void Csv_and_json_give_the_same_list()
    {
        var csv = ColumnList.Parse("table_name,field_path,data_type\n\"Patient\",\"gender\",\"STRING\"\n");
        var json = ColumnList.Parse("""[{"table_name":"Patient","field_path":"gender","data_type":"STRING"}]""");
        Assert.Equal("STRING", csv.TypeOf("Patient", "gender"));
        Assert.Equal("STRING", json.TypeOf("Patient", "gender"));
    }

    [Fact]
    public void A_list_without_the_header_is_an_error() =>
        Assert.Contains("line 1", Assert.Throws<ArgumentException>(() => ColumnList.Parse("Patient,gender,STRING")).Message);

    [Fact]
    public void A_column_missing_from_the_list_is_an_error()
    {
        var columns = ColumnList.Parse("table_name,field_path,data_type\nPatient,id,STRING\n");
        var result = Sql.Query("Patient?gender=male", new BigQueryOptions { Dataset = "d", Columns = columns });
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn && m.Text.Contains("gender"));
    }

    [Fact]
    public void A_reading_without_sql_keeps_the_others()
    {
        // "newest first" on Condition has a reading for each of its dates (core rule 8). Only one date is in the list.
        var columns = ColumnList.Parse("table_name,field_path,data_type\nCondition,id,STRING\nCondition,recordedDate,STRING\n");
        var result = Sql.English("conditions newest first", new BigQueryOptions { Dataset = "d", Columns = columns });
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Contains(result.Readings, r => r.Sql is not null);
        Assert.Contains(result.Readings, r => r.Sql is null && r.Messages.Any(m => m.Code == BigQueryMessageCodes.MissingColumn));
    }

    [Fact]
    public void A_quoted_struct_type_keeps_its_commas_and_brackets()
    {
        var type = "ARRAY<STRUCT<code STRING, system STRING, `end` STRUCT<a INT64, b STRING>>>";
        var columns = ColumnList.Parse(Header + $"Patient,\"name\",\"{type}\"\n\"Patient\",\"na\"\"me\",STRING\n");
        Assert.Equal(type, columns.TypeOf("Patient", "name"));
        Assert.True(columns.Has("Patient", "na\"me"));
    }

    [Fact]
    public void Lines_can_end_with_cr_lf_and_blank_lines_are_skipped()
    {
        var columns = ColumnList.Parse("table_name,field_path,data_type\r\n\r\nPatient,id,STRING\r\n\r\nPatient,gender,STRING\r\n");
        Assert.Equal(["id", "gender"], columns.FieldPaths("Patient"));
        Assert.Equal("STRING", columns.TypeOf("Patient", "gender"));
    }

    [Fact]
    public void A_byte_order_mark_is_ignored()
    {
        Assert.True(ColumnList.Parse("\uFEFF" + Header + "Patient,id,STRING").Has("Patient", "id"));
        Assert.True(ColumnList.Parse("\uFEFF[{\"table_name\":\"Patient\",\"field_path\":\"id\",\"data_type\":\"STRING\"}]").Has("Patient", "id"));
    }

    [Fact]
    public void The_header_ignores_case_quotes_and_spaces() =>
        Assert.True(ColumnList.Parse("\"Table_Name\", FIELD_PATH ,\"data_type\"\nPatient,id,STRING").Has("Patient", "id"));

    [Fact]
    public void Names_are_case_sensitive_and_an_unknown_table_has_no_paths()
    {
        var columns = ColumnList.Parse(Header + "Patient,name.family,STRING\nPatient,id,STRING\n");
        Assert.True(columns.Has("Patient", "name.family"));
        Assert.False(columns.Has("Patient", "name.Family"));
        Assert.False(columns.Has("patient", "id"));
        Assert.Null(columns.TypeOf("Patient", "nothing"));
        Assert.Equal(["name.family", "id"], columns.FieldPaths("Patient"));
        Assert.Empty(columns.FieldPaths("Observation"));
    }

    [Fact]
    public void The_whole_r4_export_list_reads()
    {
        var columns = ColumnList.Parse(Fixture.Text("r4-columns.csv"));
        var rows = Fixture.Columns("r4-columns.csv");
        Assert.All(rows.Take(2000), r => Assert.Equal(r.DataType, columns.TypeOf(r.Table, r.FieldPath)));
    }

    [Theory]
    [InlineData("table_name,field_path,data_type\nPatient,id,STRING\nPatient,gender\n", "line 3")]
    [InlineData("table_name,field_path,data_type\n\nPatient,id,STRING\nPatient,a,b,c\n", "line 4")]
    [InlineData("table_name,field_path,data_type\nPatient,,STRING\n", "line 2")]
    [InlineData("table_name,field_path,data_type\n,id,STRING\n", "line 2")]
    [InlineData("table_name,field_path,data_type\nPatient,\"id,STRING\n", "line 2")]
    [InlineData("table_name,field_path,data_type\nPatient,\"id\"x,STRING\n", "line 2")]
    [InlineData("table_name,field_path\nPatient,id\n", "line 1")]
    [InlineData("", "line 1")]
    public void A_bad_csv_line_is_named(string text, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() => ColumnList.Parse(text));
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData("""[{"table_name":"Patient","field_path":"id","data_type":"STRING"},{"table_name":"Patient","data_type":"STRING"}]""", "item 2")]
    [InlineData("""[{"table_name":"Patient","field_path":5,"data_type":"STRING"}]""", "item 1")]
    [InlineData("""[{"table_name":"Patient","field_path":"","data_type":"STRING"}]""", "item 1")]
    [InlineData("""[1]""", "item 1")]
    [InlineData("""[{"table_name":""", "JSON")]
    public void A_bad_json_item_is_named(string text, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() => ColumnList.Parse(text));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Extra_json_keys_are_ignored() =>
        Assert.Equal("STRING", ColumnList.Parse("""[{"table_name":"Patient","field_path":"id","data_type":"STRING","x":1}]""").TypeOf("Patient", "id"));

    [Fact]
    public void Null_text_is_an_argument_null_exception() =>
        Assert.Throws<ArgumentNullException>(() => ColumnList.Parse(null!));

    [Fact]
    public void A_complete_list_is_no_error()
    {
        var result = Sql.Query("Observation?patient.name=smith&date=2024", WithFixture());
        Assert.NotNull(result.Sql);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn);
    }

    [Fact]
    public void A_column_of_a_chain_target_table_is_checked_against_that_table()
    {
        var result = Sql.Query("Observation?patient.name=smith", WithFixture(without: "Patient,name,"));
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn && m.Text.Contains("Patient") && m.Text.Contains("name"));
    }

    [Fact]
    public void A_column_of_a_has_source_table_is_checked_against_that_table()
    {
        var result = Sql.Query("Patient?_has:Observation:patient:code=http://loinc.org|8867-4", WithFixture(without: "Observation,code"));
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn && m.Text.Contains("code.coding.code"));
        Assert.Contains("Observation", error.Text);
        Assert.Equal((Severity.Error, 0, 0), (error.Severity, error.Start, error.Length));
    }

    [Fact]
    public void A_path_that_the_sql_leaves_out_is_not_checked()
    {
        // The date of an Observation also has a Timing. SQL cannot search it. The list has no timing column.
        var result = Sql.Query("Observation?date=2024", WithFixture(without: "Observation,effective.timing"));
        Assert.NotNull(result.Sql);
        Assert.DoesNotContain("timing", result.Sql.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
    }

    [Fact]
    public void A_count_of_several_types_checks_each_branch_against_its_own_table()
    {
        var all = WithFixture();
        Assert.NotNull(Sql.Query("?_type=Patient,Observation&_lastUpdated=gt2024-01-01&_summary=count", all).Sql);

        var result = Sql.Query("?_type=Patient,Observation&_lastUpdated=gt2024-01-01&_summary=count", WithFixture(without: "Observation,meta.lastUpdated"));
        Assert.Null(result.Sql);
        var errors = result.Messages.Where(m => m.Code == BigQueryMessageCodes.MissingColumn).ToList();
        Assert.All(errors, e => Assert.Contains("Observation", e.Text));
        Assert.NotEmpty(errors);
    }

    // The R4 columns of Google's export without the lines that start with a prefix, as a list.
    private static BigQueryOptions WithFixture(string? without = null)
    {
        var lines = Fixture.Text("r4-columns.csv").Split('\n').Where(l => without is null || !l.StartsWith(without, StringComparison.Ordinal));
        return new BigQueryOptions { Dataset = Sql.Dataset, Columns = ColumnList.Parse(string.Join('\n', lines)) };
    }
}
