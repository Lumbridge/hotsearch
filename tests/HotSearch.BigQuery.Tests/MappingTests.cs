using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class MappingTests
{
    // The spec's example, word for word.
    private const string Example = """
    { "mappings": [
      { "resource": "Patient", "parameter": "ethnic-category", "type": "token", "column": "Extension_UKCore_EthnicCategory.value.codeableConcept" },
      { "resource": "Patient", "parameter": "death-notification-status", "type": "token", "column": "Extension_UKCore_DeathNotificationStatus.deathNotificationStatus.value.codeableConcept" },
      { "resource": "Patient", "parameter": "death-notification-date", "type": "date", "column": "Extension_UKCore_DeathNotificationStatus.systemEffectiveDate.value.dateTime" } ] }
    """;

    private const string Columns = """
    table_name,field_path,data_type
    Patient,Score,FLOAT64
    Patient,Region,STRING
    Patient,Tags,ARRAY<STRING>
    Patient,Seen,TIMESTAMP
    Patient,Level,INT64
    Patient,Active,BOOL
    Patient,Home,"STRUCT<coding ARRAY<STRUCT<code STRING, display STRING, system STRING>>, text STRING>"
    Patient,Home.coding,"ARRAY<STRUCT<code STRING, display STRING, system STRING>>"
    Patient,Home.coding.code,STRING
    Patient,Home.coding.display,STRING
    Patient,Home.coding.system,STRING
    Patient,Home.text,STRING
    Patient,Thin,"STRUCT<coding ARRAY<STRUCT<code STRING, system STRING>>>"
    Patient,Thin.coding,"ARRAY<STRUCT<code STRING, system STRING>>"
    Patient,Thin.coding.code,STRING
    Patient,Thin.coding.system,STRING
    Patient,Who,"STRUCT<family STRING, given ARRAY<STRING>, prefix ARRAY<STRING>, suffix ARRAY<STRING>, text STRING>"
    Patient,Who.family,STRING
    Patient,Who.given,ARRAY<STRING>
    Patient,Who.prefix,ARRAY<STRING>
    Patient,Who.suffix,ARRAY<STRING>
    Patient,Who.text,STRING
    Patient,WhoThin,"STRUCT<family STRING>"
    Patient,WhoThin.family,STRING
    Patient,WhoFlat,"STRUCT<family STRING, given STRING, prefix ARRAY<STRING>, suffix ARRAY<STRING>, text STRING>"
    Patient,WhoFlat.family,STRING
    Patient,WhoFlat.given,STRING
    Patient,WhoFlat.prefix,ARRAY<STRING>
    Patient,WhoFlat.suffix,ARRAY<STRING>
    Patient,WhoFlat.text,STRING
    Patient,Place,"STRUCT<city STRING>"
    Patient,Place.city,STRING
    Patient,Weight,"STRUCT<code STRING, system STRING, unit STRING, value FLOAT64>"
    Patient,Weight.code,STRING
    Patient,Weight.system,STRING
    Patient,Weight.unit,STRING
    Patient,Weight.value,FLOAT64
    Patient,WeightThin,"STRUCT<unit STRING, value FLOAT64>"
    Patient,WeightThin.unit,STRING
    Patient,WeightThin.value,FLOAT64
    Patient,Extension_Flat,"STRUCT<value STRUCT<string STRING>>"
    Patient,Extension_Flat.value,"STRUCT<string STRING>"
    Patient,Extension_Flat.value.string,STRING
    Patient,Extension_Rep,"ARRAY<STRUCT<value ARRAY<STRUCT<string STRING>>>>"
    Patient,Extension_Rep.value,"ARRAY<STRUCT<string STRING>>"
    Patient,Extension_Rep.value.string,STRING
    Patient,Extension_Ok,"ARRAY<STRUCT<value STRUCT<string STRING>>>"
    Patient,Extension_Ok.value,"STRUCT<string STRING>"
    Patient,Extension_Ok.value.string,STRING
    Patient,Outer,"ARRAY<STRUCT<inner STRING>>"
    Patient,Outer.inner,STRING
    Patient,id,STRING
    """;

    private static BigQueryOptions With(string json, string? columns = null) => new()
    {
        Dataset = "d",
        Mappings = ColumnMappings.Parse(json),
        Columns = columns is null ? null : ColumnList.Parse(string.Join('\n', columns.Split('\n').Select(l => l.Trim()))),
    };

    private static string One(string parameter, string column, string? parameterType = null) =>
        $$"""{ "mappings": [ { "resource": "Patient", "parameter": "{{parameter}}", {{(parameterType is null ? "" : $"\"type\": \"{parameterType}\", ")}}"column": "{{column}}" } ] }""";

    [Theory]
    [InlineData("Patient?ethnic-category=A", "UNNEST(t.Extension_UKCore_EthnicCategory)")]
    [InlineData("Patient?death-notification-status=https://fhir.hl7.org.uk/CodeSystem/UKCore-DeathNotificationStatus|2", "UNNEST(t.Extension_UKCore_DeathNotificationStatus)")]
    [InlineData("Patient?death-notification-date=2024", "systemEffectiveDate")]
    [InlineData("patients with death notification status 2", "UNNEST(t.Extension_UKCore_DeathNotificationStatus)")]
    public void The_spec_example_mappings_work(string text, string expected)
    {
        var options = new BigQueryOptions { Dataset = "d", Mappings = ColumnMappings.Parse(Example) };
        var result = text.Contains('?') ? Sql.Query(text, options) : Sql.English(text, options);
        Assert.Contains(expected, result.Sql!.Readable);
    }

    [Fact]
    public void A_mapping_wins_over_the_layout()
    {
        var json = """{ "mappings": [ { "resource": "Patient", "parameter": "gender", "column": "Extension_Sex.value.code" } ] }""";
        var options = new BigQueryOptions { Dataset = "d", Mappings = ColumnMappings.Parse(json) };
        Assert.Contains("Extension_Sex", Sql.Query("Patient?gender=male", options).Sql!.Readable);
    }

    [Theory]
    [InlineData("""{ "mappings": [ { "resource": "Patinet", "parameter": "x", "type": "token", "column": "a.value.code" } ] }""", "Mapping 1:")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a.value.code" } ] }""", "Mapping 1:")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "gender", "type": "date", "column": "a.value.code" } ] }""", "Mapping 1:")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "type": "token", "column": "a.value.code" }, { "resource": "Patient", "parameter": "x", "type": "token", "column": "b.value.code" } ] }""", "Mapping 2:")]
    public void Bad_mappings_are_errors_when_the_translator_is_built(string json, string start) =>
        Assert.StartsWith(start, Assert.Throws<ArgumentException>(() => new BigQueryTranslator(FhirVersion.R4,
            new BigQueryOptions { Mappings = ColumnMappings.Parse(json) })).Message);

    [Fact]
    public void Json_of_the_wrong_shape_is_an_error() =>
        Assert.Throws<ArgumentException>(() => ColumnMappings.Parse("""[ "not", "mappings" ]"""));

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{ "other": [] }""")]
    [InlineData("""{ "mappings": {} }""")]
    [InlineData("""{ "mappings": [ 1 ] }""")]
    public void Other_text_is_an_argument_error(string json) =>
        Assert.Throws<ArgumentException>(() => ColumnMappings.Parse(json));

    [Fact]
    public void Null_text_is_a_null_error() => Assert.Throws<ArgumentNullException>(() => ColumnMappings.Parse(null!));

    [Theory]
    [InlineData("""{ "mappings": [ { "parameter": "x", "type": "token", "column": "a" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "type": "token", "column": "a" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "type": "token" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "type": "special", "column": "a" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "type": 3, "column": "a" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a b" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a`b" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a;b.value.code" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a..b" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "1a.value.code" } ] }""")]
    [InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a-b.value.code" } ] }""")]
    public void A_bad_item_is_an_error_when_the_file_is_read(string json) =>
        Assert.StartsWith("Mapping 1:", Assert.Throws<ArgumentException>(() => ColumnMappings.Parse(json)).Message);

    [Fact]
    public void A_good_file_is_read_in_order()
    {
        var items = ColumnMappings.Parse(Example).Items;
        Assert.Equal(3, items.Count);
        Assert.Equal(new ColumnMapping("Patient", "ethnic-category", ParameterType.Token, "Extension_UKCore_EthnicCategory.value.codeableConcept"), items[0]);
        Assert.Equal(ParameterType.Date, items[2].Type);
    }

    [Fact]
    public void A_reserved_word_is_quoted()
    {
        var text = Sql.Query("Patient?region=x", With(One("region", "order.value.code", "token"))).Sql!.Readable;
        Assert.Contains("`order`", text);
    }

    [Fact]
    public void A_core_path_takes_its_shape_from_the_layout()
    {
        var options = With("""{ "mappings": [ { "resource": "Patient", "parameter": "gender", "column": "gender" } ] }""");
        var result = Sql.Query("Patient?gender=male", options);
        Assert.Contains("t.gender", result.Sql!.Readable);
        Assert.DoesNotContain("UNNEST", result.Sql!.Readable);
    }

    [Fact]
    public void A_core_path_that_repeats_is_unnested()
    {
        var options = With("""{ "mappings": [ { "resource": "Patient", "parameter": "name", "column": "name.family" } ] }""");
        Assert.Contains("UNNEST(t.name)", Sql.Query("Patient?name=smith", options).Sql!.Readable);
    }

    [Fact]
    public void A_column_of_the_column_list_gets_its_shape_from_its_data_type()
    {
        var options = With(One("tag", "Tags", "token"), Columns);
        var text = Sql.Query("Patient?tag=a", options).Sql!.Readable;
        Assert.Contains("UNNEST(t.Tags)", text);
    }

    [Fact]
    public void A_struct_column_with_coding_is_a_token()
    {
        var options = With(One("home", "Home", "token"), Columns);
        Assert.Contains("t.Home.coding", Sql.Query("Patient?home=a", options).Sql!.Readable);
    }

    [Fact]
    public void A_nested_repeat_comes_from_the_data_type()
    {
        var options = With(One("inner", "Outer.inner", "string"), Columns);
        Assert.Contains("UNNEST(t.`Outer`) AS c1", Sql.Query("Patient?inner=a", options).Sql!.Readable);
    }

    [Theory]
    [InlineData("Score", "number", "Patient?score=gt2")]
    [InlineData("Level", "number", "Patient?level=2")]
    [InlineData("Region", "string", "Patient?region=north")]
    [InlineData("Region", "token", "Patient?region=north")]
    [InlineData("Region", "date", "Patient?region=2024")]
    [InlineData("Seen", "date", "Patient?seen=2024")]
    [InlineData("Active", "token", "Patient?active-flag=true")]
    public void The_column_types_that_fit_a_parameter(string column, string type, string query)
    {
        var name = query[(query.IndexOf('?') + 1)..query.IndexOf('=')];
        var result = Sql.Query(query, With(One(name, column, type), Columns));
        Assert.NotNull(result.Sql);
    }

    [Fact]
    public void A_token_on_a_float_column_is_an_error()
    {
        var error = Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("score", "Score", "token"), Columns)));
        Assert.StartsWith("Mapping 1:", error.Message);
        Assert.Contains("FLOAT64", error.Message);
    }

    [Fact]
    public void A_date_on_a_float_column_is_an_error() =>
        Assert.StartsWith("Mapping 1:", Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("score", "Score", "date"), Columns))).Message);

    [Fact]
    public void A_core_path_of_the_wrong_type_is_an_error() =>
        Assert.StartsWith("Mapping 1:", Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("x", "birthDate", "number")))).Message);

    [Fact]
    public void A_path_that_is_missing_from_the_column_list_is_an_error()
    {
        var error = Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("x", "Extension_Nothing.value.code", "token"), Columns)));
        Assert.StartsWith("Mapping 1:", error.Message);
        Assert.Contains("Extension_Nothing.value.code", error.Message);
    }

    [Fact]
    public void A_column_of_unknown_shape_needs_the_column_list()
    {
        var error = Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("x", "Region", "string"))));
        Assert.StartsWith("Mapping 1:", error.Message);
        Assert.Contains("column list", error.Message);
    }

    [Fact]
    public void A_reference_mapping_needs_a_reference_column()
    {
        Assert.StartsWith("Mapping 1:", Assert.Throws<ArgumentException>(() =>
            Sql.Translator(With(One("x", "Region", "reference"), Columns))).Message);
        Assert.StartsWith("Mapping 1:", Assert.Throws<ArgumentException>(() =>
            Sql.Translator(With(One("x", "Extension_Sex.value.reference", "reference")))).Message);
    }

    [Fact]
    public void A_reference_mapping_to_a_reference_column_works()
    {
        var options = With("""{ "mappings": [ { "resource": "Patient", "parameter": "organization", "column": "managingOrganization" } ] }""");
        Assert.Contains("managingOrganization", Sql.Query("Patient?organization=Organization/1", options).Sql!.Readable);
    }

    [Fact]
    public void A_new_parameter_can_be_sorted_by()
    {
        var options = With(One("region", "Region", "string"), Columns);
        var text = Sql.Query("Patient?_sort=region", options).Sql!.Readable;
        Assert.Contains("ORDER BY", text);
        Assert.Contains("Region", text);
    }

    [Theory]
    [InlineData("Thin", "token")]
    [InlineData("WhoThin", "string")]
    [InlineData("WhoFlat", "string")]
    [InlineData("Place", "string")]
    [InlineData("WeightThin", "quantity")]
    public void A_struct_that_lacks_a_field_the_sql_reads_is_an_error(string column, string type)
    {
        var error = Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("x", column, type), Columns)));
        Assert.StartsWith("Mapping 1:", error.Message);
        Assert.Contains("cannot compare", error.Message);
    }

    [Fact]
    public void A_struct_with_every_field_the_sql_reads_works()
    {
        Assert.NotNull(Sql.Query("Patient?x=a", With(One("x", "Who", "string"), Columns)).Sql);
        Assert.NotNull(Sql.Query("Patient?x=a", With(One("x", "Home", "token"), Columns)).Sql);
        Assert.NotNull(Sql.Query("Patient?x=gt5|http://unitsofmeasure.org|kg", With(One("x", "Weight", "quantity"), Columns)).Sql);
    }

    [Fact]
    public void A_null_list_of_extra_parameters_is_an_argument_error()
    {
        var options = With(One("region", "Region", "string"), Columns) with { Translator = new TranslatorOptions { ExtraParameters = null! } };
        Assert.Throws<ArgumentException>(() => new BigQueryTranslator(FhirVersion.R4, options));
    }

    [Theory]
    [InlineData("Extension_Flat.value.string")]
    [InlineData("Extension_Rep.value.string")]
    public void An_extension_path_must_repeat_as_the_column_list_says(string column)
    {
        var error = Assert.Throws<ArgumentException>(() => Sql.Translator(With(One("x", column, "string"), Columns)));
        Assert.StartsWith("Mapping 1:", error.Message);
    }

    [Fact]
    public void An_extension_path_that_matches_the_column_list_works() =>
        Assert.NotNull(Sql.Query("Patient?x=a", With(One("x", "Extension_Ok.value.string", "string"), Columns)).Sql);

    [Fact]
    public void A_new_reference_parameter_works()
    {
        var options = With(One("owner-org", "managingOrganization", "reference"));
        Assert.Contains("managingOrganization", Sql.Query("Patient?owner-org=Organization/1", options).Sql!.Readable);
    }

    [Fact]
    public void A_quantity_mapping_on_a_range_column_works()
    {
        var json = """{ "mappings": [ { "resource": "Observation", "parameter": "value-range", "type": "quantity", "column": "value.range" } ] }""";
        var text = Sql.Query("Observation?value-range=5.4", With(json)).Sql!.Readable;
        Assert.Contains("`range`.low.value", text);
        Assert.Contains("`range`.high.value", text);
    }

    [Fact]
    public void The_items_cannot_be_changed()
    {
        var items = ColumnMappings.Parse(Example).Items;
        Assert.False(items is List<ColumnMapping>);
        Assert.Throws<NotSupportedException>(() => ((IList<ColumnMapping>)items).Add(items[0]));
    }

    [Fact]
    public void A_new_parameter_does_not_leak_into_the_options_that_the_caller_holds()
    {
        var options = With(One("region", "Region", "string"), Columns);
        _ = Sql.Translator(options);
        Assert.Empty(options.Translator.ExtraParameters);
        Assert.Contains(new SearchTranslator(FhirVersion.R4, options.Translator).Explain("Patient?region=north").Messages,
            m => m.Code == MessageCodes.UnknownParameter);
    }

    [Fact]
    public void A_search_time_message_names_the_parameter_and_not_the_value()
    {
        var options = With(One("region", "Region", "string"), Columns);
        var result = Sql.Query("Patient?region:missing=zzz-secret", options);
        Assert.All(result.Messages, m => Assert.DoesNotContain("zzz-secret", m.Text));
    }

    [Fact]
    public void A_known_extra_parameter_can_be_remapped()
    {
        var extra = new ParameterDefinition("Patient", "region", ParameterType.String, "A test parameter.", null, false, false, ["string"], [], [], []);
        var options = With(One("region", "Region", "string"), Columns) with
        {
            Translator = new TranslatorOptions { ExtraParameters = [extra] },
        };
        Assert.Contains("Region", Sql.Query("Patient?region=a", options).Sql!.Readable);
    }
}
