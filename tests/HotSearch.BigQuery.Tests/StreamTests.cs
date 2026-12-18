using System.Text.RegularExpressions;

namespace HotSearch.BigQuery.Tests;

public partial class StreamTests
{
    private static readonly BigQueryOptions Export = new() { Dataset = Sql.Dataset };
    private static readonly BigQueryOptions Stream = new() { Dataset = Sql.Dataset, Source = BigQuerySource.Stream };

    // The test that an element of meta.tag is not one of the tags that Google's stream adds (R248).
    private static string Own(string alias) =>
        $"NOT ({alias}.system IS NULL AND IFNULL({alias}.code IN ('CREATE', 'UPDATE', 'DELETE'), FALSE))";

    [GeneratedRegex(@"`my-project\.fhir_export\.(\w+)`")]
    private static partial Regex TableName();

    private static List<string> Tables(string readable) =>
        [.. TableName().Matches(readable).Select(m => m.Groups[1].Value)];

    [Fact]
    public void Stream_reads_the_view()
    {
        var stream = Sql.Query("Patient?gender=male", Stream).Sql!.Readable;
        var export = Sql.Query("Patient?gender=male", Export).Sql!.Readable;
        Assert.Contains("\nFROM `my-project.fhir_export.PatientView` AS t\n", stream);
        Assert.Equal(export.Replace("`my-project.fhir_export.Patient`", "`my-project.fhir_export.PatientView`"), stream);
    }

    [Theory]
    [InlineData("Observation?subject:Patient.gender=male", 2)]
    [InlineData("Patient?_has:Observation:subject:code=1234", 2)]
    [InlineData("Patient/23/Observation", 1)]
    [InlineData("Observation?_filter=subject.gender eq male", 2)]
    public void Every_table_is_a_view(string query, int tables)
    {
        var stream = Sql.Query(query, Stream).Sql!;
        var export = Sql.Query(query, Export).Sql!;
        var names = Tables(stream.Readable);
        Assert.Equal(tables, names.Count);
        Assert.All(names, n => Assert.EndsWith("View", n));
        Assert.Equal(Tables(export.Readable).Select(n => n + "View"), names);
        Assert.Equal(Tables(stream.Readable), Tables(stream.Parameterized));
    }

    [Fact]
    public void A_breakdown_reads_the_view()
    {
        var stream = Sql.English("how many patients by gender", Stream).Sql!.Readable;
        var export = Sql.English("how many patients by gender", Export).Sql!.Readable;
        Assert.Equal(["PatientView"], Tables(stream));
        Assert.Equal(export.Replace("`my-project.fhir_export.Patient`", "`my-project.fhir_export.PatientView`"), stream);
    }

    [Fact]
    public void A_view_without_a_dataset_is_its_name_alone()
    {
        var sql = Sql.Query("Patient?gender=male", new BigQueryOptions { Source = BigQuerySource.Stream }).Sql!.Readable;
        Assert.Contains("\nFROM `PatientView` AS t\n", sql);
    }

    [Theory]
    [InlineData("Patient?gender=male")]
    [InlineData("Observation?subject:Patient.gender=male&_sort=-date")]
    [InlineData("Patient?_tag=x")]
    [InlineData("Patient?_tag:missing=true")]
    [InlineData("Patient/23/Observation")]
    public void Export_is_unchanged(string query)
    {
        var byDefault = Sql.Query(query, Export);
        var named = Sql.Query(query, Export with { Source = BigQuerySource.Export });
        Assert.Equal(BigQuerySource.Export, new BigQueryOptions().Source);
        Assert.Equal(byDefault.Sql!.Readable, named.Sql!.Readable);
        Assert.Equal(byDefault.Sql.Parameterized, named.Sql.Parameterized);
        Assert.Equal(byDefault.Sql.Parameters, named.Sql.Parameters);
        Assert.DoesNotContain("View`", byDefault.Sql!.Readable);
        Assert.DoesNotContain("CREATE", byDefault.Sql.Readable);
    }

    [Fact]
    public void Export_of_a_tag_is_as_before()
    {
        Assert.Equal(
            "SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\n"
            + "WHERE EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE c1.code = 'x')",
            Sql.Query("Patient?_tag=x&_summary=count", Export).Sql!.Readable);
    }

    [Fact]
    public void Stream_leaves_out_deleted_resources()
    {
        // The view leaves out a resource whose latest version is a delete. The SQL adds no condition (R248).
        Assert.Equal(
            "SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.PatientView` AS t",
            Sql.Query("Patient?_summary=count", Stream).Sql!.Readable);
        Assert.Equal(
            "SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.PatientView` AS t\nWHERE t.gender = 'male'",
            Sql.Query("Patient?gender=male&_summary=count", Stream).Sql!.Readable);
        Assert.DoesNotContain("DELETE", Sql.Query("Observation?subject:Patient.gender=male", Stream).Sql!.Readable);
    }

    [Theory]
    [InlineData("Patient?_tag=x", "EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND c1.code = 'x')")]
    [InlineData("Patient?_tag=|CREATE", "EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND c1.system IS NULL AND c1.code = 'CREATE')")]
    [InlineData("Patient?_tag:not=x", "NOT EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND c1.code = 'x')")]
    [InlineData("Patient?_tag:missing=true", "NOT EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1})")]
    [InlineData("Patient?_tag:missing=false", "EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1})")]
    [InlineData("Patient?_filter=_tag eq x", "EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND LOWER(c1.code) = LOWER('x'))")]
    [InlineData("Patient?_filter=_tag pr false", "NOT EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1})")]
    public void Stream_tags_are_not_the_users(string query, string where)
    {
        var sql = Sql.Query(query + "&_summary=count", Stream).Sql!;
        Assert.Equal(
            "SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.PatientView` AS t\nWHERE " + where.Replace("{c1}", Own("c1")),
            sql.Readable);

        // The codes are constants of the code. They are never parameters.
        Assert.Contains(Own("c1"), sql.Parameterized);
        Assert.DoesNotContain(sql.Parameters, p => p.Value is "CREATE" or "UPDATE" or "DELETE" && !query.Contains(p.Value));
    }

    [Theory]
    [InlineData("Patient?_filter=_tag ne http://example.org/tags|x", "EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND (c1.system IS NOT NULL AND c1.code IS NOT NULL AND NOT IFNULL(LOWER(c1.system) = LOWER('http://example.org/tags') AND LOWER(c1.code) = LOWER('x'), FALSE)))")]
    [InlineData("Patient?_filter=not (_tag eq http://example.org/tags|x)", "NOT IFNULL(EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND LOWER(c1.system) = LOWER('http://example.org/tags') AND LOWER(c1.code) = LOWER('x')), FALSE)")]
    [InlineData("Patient?_tag:text=x", "EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1 WHERE {c1} AND STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.display, NFD), r'\\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('x', NFD), r'\\pM', ''))))")]
    public void Stream_tags_are_not_the_users_in_other_tests(string query, string where)
    {
        var sql = Sql.Query(query + "&_summary=count", Stream).Sql!;
        Assert.Equal(
            "SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.PatientView` AS t\nWHERE " + where.Replace("{c1}", Own("c1")),
            sql.Readable);
        Assert.Contains(Own("c1"), sql.Parameterized);
    }

    [Fact]
    public void Stream_tags_are_not_the_users_in_a_chain()
    {
        var sql = Sql.Query("Observation?subject:Patient._tag=x", Stream).Sql!.Readable;
        Assert.Contains($"EXISTS (SELECT 1 FROM UNNEST(t2.meta.tag) AS c1 WHERE {Own("c1")} AND c1.code = 'x')", sql);
    }

    [Fact]
    public void Stream_tags_are_not_the_users_in_a_group()
    {
        var stream = Sql.English("how many patients by _tag", Stream).Sql!.Readable;
        var export = Sql.English("how many patients by _tag", Export).Sql!.Readable;
        Assert.Contains("FROM UNNEST(t.meta.tag) AS c1 WHERE c1.system IS NOT NULL OR c1.code IS NOT NULL)", export);
        Assert.Contains($"FROM UNNEST(t.meta.tag) AS c1 WHERE {Own("c1")} AND (c1.system IS NOT NULL OR c1.code IS NOT NULL))", stream);
        Assert.Equal(
            export
                .Replace("`my-project.fhir_export.Patient`", "`my-project.fhir_export.PatientView`")
                .Replace("AS c1 WHERE c1.system IS NOT NULL OR c1.code IS NOT NULL)", $"AS c1 WHERE {Own("c1")} AND (c1.system IS NOT NULL OR c1.code IS NOT NULL))"),
            stream);
    }

    [Fact]
    public void Stream_tags_are_not_the_users_in_a_sort()
    {
        var sql = Sql.Query("Patient?_sort=_tag", Stream).Sql!.Readable;
        Assert.Contains($"(SELECT MIN(c1.code) FROM UNNEST(t.meta.tag) AS c1 WHERE {Own("c1")}) ASC NULLS LAST", sql);
    }

    [Fact]
    public void A_column_list_of_views()
    {
        var columns = ColumnList.Parse("table_name,field_path,data_type\nPatientView,id,STRING\nPatientView,gender,STRING\n");
        var stream = Sql.Query("Patient?gender=male&_summary=count", Stream with { Columns = columns });
        Assert.Equal(Outcome.Success, stream.Outcome);

        var export = Sql.Query("Patient?gender=male&_summary=count", Export with { Columns = columns });
        Assert.Equal(Outcome.Failed, export.Outcome);
        Assert.Contains(export.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn);
    }

    [Fact]
    public void A_missing_column_of_a_view_names_the_view()
    {
        var columns = ColumnList.Parse("table_name,field_path,data_type\nPatient,gender,STRING\nPatientView,id,STRING\n");
        var stream = Sql.Query("Patient?gender=male&_summary=count", Stream with { Columns = columns });
        var message = Assert.Single(stream.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn);
        Assert.Equal("The column list has no gender in the PatientView table.", message.Text);
    }

    [Fact]
    public void A_source_outside_the_enum_throws() =>
        Assert.Throws<ArgumentException>(() => new BigQueryTranslator(FhirVersion.R4, new BigQueryOptions { Source = (BigQuerySource)7 }));
}
