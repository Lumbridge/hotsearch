using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class ExtensionTests
{
    private const string Ethnic = "https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-EthnicCategory";
    private const string Death = "https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-DeathNotificationStatus";

    static ParameterDefinition Extra(string code, ParameterType type, string expression) =>
        new("Patient", code, type, "A test parameter.", expression, true, false, ["CodeableConcept"], [], [], []);

    private static BigQueryOptions With(ParameterDefinition parameter, string? columns = null) => new()
    {
        Dataset = "d",
        Translator = new TranslatorOptions { ExtraParameters = [parameter] },
        Columns = columns is null ? null : ColumnList.Parse(Fixture.Text(columns)),
    };

    [Fact]
    public void A_named_value_type_needs_no_column_list()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').value.ofType(CodeableConcept)"));
        Assert.Contains("UNNEST(t.Extension_UKCore_EthnicCategory)", Sql.Query("Patient?ethnic-category=http://example.org/codes|A", options).Sql!.Readable);
    }

    [Fact]
    public void Without_a_value_type_or_a_column_list_it_is_an_error()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').value"));
        var result = Sql.Query("Patient?ethnic-category=A", options);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.UnknownValueField);
        Assert.Equal(Severity.Error, error.Severity);
        Assert.Contains("ethnic-category", error.Text);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }

    [Fact]
    public void A_nested_extension_is_a_nested_column()
    {
        var options = With(Extra("death-notification-status", ParameterType.Token,
            $"Patient.extension('{Death}').extension('deathNotificationStatus').value"), "uk-core-columns.csv");
        var text = Sql.Query("Patient?death-notification-status=https://fhir.hl7.org.uk/CodeSystem/UKCore-DeathNotificationStatus|2", options).Sql!.Readable;
        Assert.Contains("UNNEST(t.Extension_UKCore_DeathNotificationStatus)", text);
        Assert.Contains(".deathNotificationStatus)", text);
    }

    [Fact]
    public void The_where_form_gives_the_same_column()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension.where(url = '{Ethnic}').value as CodeableConcept"));
        var text = Sql.Query("Patient?ethnic-category=A", options).Sql!.Readable;
        Assert.Contains("UNNEST(t.Extension_UKCore_EthnicCategory)", text);
        Assert.Contains(".value.codeableConcept.coding", text);
    }

    [Theory]
    [InlineData("value.as(CodeableConcept)")]
    [InlineData("value.ofType(CodeableConcept)")]
    [InlineData("value as CodeableConcept")]
    public void The_value_type_can_be_written_three_ways(string value)
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').{value}"));
        Assert.Contains("value.codeableConcept.coding", Sql.Query("Patient?ethnic-category=A", options).Sql!.Readable);
    }

    [Fact]
    public void Without_a_value_type_the_column_list_gives_the_fields_that_fit()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').value"), "uk-core-columns.csv");
        Assert.Contains("value.codeableConcept.coding", Sql.Query("Patient?ethnic-category=A", options).Sql!.Readable);
    }

    [Fact]
    public void A_column_list_with_no_field_that_fits_is_an_error()
    {
        var options = With(Extra("ethnic-category", ParameterType.Date, $"Patient.extension('{Ethnic}').value"), "uk-core-columns.csv");
        Assert.Contains(Sql.Query("Patient?ethnic-category=2020-01-01", options).Messages, m => m.Code == BigQueryMessageCodes.UnknownValueField);
    }

    [Fact]
    public void A_date_reads_a_sub_extension()
    {
        var options = With(Extra("death-notified", ParameterType.Date,
            $"Patient.extension('{Death}').extension('systemEffectiveDate').value"), "uk-core-columns.csv");
        var result = Sql.Query("Patient?death-notified=2020-03-04", options);
        var text = result.Sql!.Readable;
        Assert.Contains("UNNEST(t.Extension_UKCore_DeathNotificationStatus)", text);
        Assert.Contains(".systemEffectiveDate)", text);
        Assert.Contains(".value.dateTime", text);
        Assert.DoesNotContain(result.Messages, m => m.Severity == Severity.Error);
    }

    [Fact]
    public void An_extension_on_a_complex_element_is_a_field_of_its_struct()
    {
        var options = With(Extra("nhs-verification", ParameterType.Token,
            "Patient.identifier.extension('https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-NHSNumberVerificationStatus').value"),
            "uk-core-columns.csv");
        var result = Sql.Query("Patient?nhs-verification=01", options);
        Assert.Contains("UNNEST(t.identifier)", result.Sql!.Readable);
        Assert.Contains(".Extension_UKCore_NHSNumberVerificationStatus)", result.Sql.Readable);
        Assert.Contains(("Patient", "identifier.Extension_UKCore_NHSNumberVerificationStatus.value.codeableConcept.coding.code"),
            Used(options, "Patient?nhs-verification=01"));
    }

    [Fact]
    public void An_extension_on_a_primitive_is_in_a_column_with_a_leading_underscore()
    {
        var options = With(Extra("birth-time", ParameterType.Date,
            "Patient.birthDate.extension('http://hl7.org/fhir/StructureDefinition/patient-birthTime').value.ofType(dateTime)"));
        var result = Sql.Query("Patient?birth-time=2020-03-04", options);
        Assert.Contains("UNNEST(t._birthDate.patient_birthTime)", result.Sql!.Readable);
        Assert.Contains(".value.dateTime", result.Sql.Readable);
    }

    [Fact]
    public void A_clashing_extension_takes_the_whole_url_name_the_column_list_has()
    {
        var options = With(Extra("shared-a", ParameterType.String,
            "Patient.extension('http://example.org/a/shared-name').value.ofType(string)"), "clash-columns.csv");
        var result = Sql.Query("Patient?shared-a=abc", options);
        Assert.Contains("UNNEST(t.example_org_a_shared_name)", result.Sql!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Severity != Severity.Note);
    }

    [Fact]
    public void An_integer_extension_works_on_a_float_column()
    {
        var options = With(Extra("shared-b", ParameterType.Number,
            "Patient.extension('http://example.org/b/shared-name').value.ofType(integer)"), "clash-columns.csv");
        var result = Sql.Query("Patient?shared-b=gt5", options);
        Assert.Contains("UNNEST(t.example_org_b_shared_name)", result.Sql!.Readable);
        Assert.Contains(".value.integer", result.Sql.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Severity != Severity.Note);
    }

    [Fact]
    public void An_integer_extension_is_found_by_the_column_list_too()
    {
        var options = With(Extra("shared-b", ParameterType.Number,
            "Patient.extension('http://example.org/b/shared-name').value"), "clash-columns.csv");
        Assert.Contains(".value.integer", Sql.Query("Patient?shared-b=5", options).Sql!.Readable);
    }

    [Fact]
    public void A_short_name_with_no_column_list_has_a_warning()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').value.ofType(CodeableConcept)"));
        var result = Sql.Query("Patient?ethnic-category=A", options);
        var warning = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.ExtensionNameAssumed);
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Equal((0, 0), (warning.Start, warning.Length));
        Assert.Contains("ethnic-category", warning.Text);
        Assert.Contains("no other extension URL", warning.Text);
    }

    [Fact]
    public void With_a_column_list_there_is_no_warning()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').value.ofType(CodeableConcept)"), "uk-core-columns.csv");
        Assert.DoesNotContain(Sql.Query("Patient?ethnic-category=A", options).Messages, m => m.Code == BigQueryMessageCodes.ExtensionNameAssumed);
    }

    [Fact]
    public void A_column_the_list_does_not_have_is_a_missing_column_error()
    {
        var options = With(Extra("shared-a", ParameterType.String,
            "Patient.extension('http://example.org/a/shared-name').value.ofType(string)"), "uk-core-columns.csv");
        Assert.Contains(Sql.Query("Patient?shared-a=abc", options).Messages, m => m.Code == BigQueryMessageCodes.MissingColumn);
    }

    [Fact]
    public void A_short_name_that_is_a_core_element_has_no_sql()
    {
        var options = With(Extra("sex-extension", ParameterType.Token,
            "Patient.extension('http://example.org/StructureDefinition/gender').value.ofType(code)"));
        var result = Sql.Query("Patient?sex-extension=male", options);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        Assert.Contains("sex-extension", error.Text);
    }

    [Theory]
    [InlineData("Patient.extension('http://example.org/x').value.first()")]
    [InlineData("Patient.name.family")]
    [InlineData("Patient.extension('http://example.org/x').value.ofType(NoSuchType)")]
    [InlineData("Patient.nothing.extension('http://example.org/x').value.ofType(string)")]
    [InlineData("Patient.extension(1).value.ofType(string)")]
    [InlineData("Patient.extension('http://example.org/a/shared-name').value.ofType(string) | Patient.name.family")]
    public void Any_other_expression_has_no_sql_and_names_the_parameter(string expression)
    {
        var options = With(Extra("odd", ParameterType.String, expression));
        var result = Sql.Query("Patient?odd=abc", options);
        Assert.Null(result.Sql);
        var error = Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
        Assert.Contains("odd", error.Text);
    }

    [Fact]
    public void A_union_gives_one_path_for_each_extension()
    {
        var options = With(Extra("shared", ParameterType.String,
            "Patient.extension('http://example.org/a/shared-name').value.ofType(string)"
            + " | Patient.extension('http://example.org/other').value.ofType(string)"));
        var text = Sql.Query("Patient?shared=abc", options).Sql!.Readable;
        Assert.Contains("UNNEST(t.shared_name)", text);
        Assert.Contains("UNNEST(t.other)", text);
        Assert.Contains(" OR ", text);
    }

    [Fact]
    public void Several_value_fields_are_ORed()
    {
        var options = With(Extra("shared", ParameterType.Token, "Patient.extension('http://example.org/a/shared-name').value"),
            "clash-columns.csv");
        // The clash fixture has a string and no CodeableConcept below this extension. Token accepts a string.
        var result = Sql.Query("Patient?shared=abc", options);
        Assert.Contains(".value.string", result.Sql!.Readable);
    }

    [Fact]
    public void A_built_in_parameter_keeps_its_layout_columns()
    {
        var options = With(Extra("ethnic-category", ParameterType.Token, $"Patient.extension('{Ethnic}').value.ofType(CodeableConcept)"));
        Assert.EndsWith("WHERE t.gender = 'male'", Sql.Query("Patient?gender=male", options).Sql!.Readable);
    }

    [Fact]
    public void Resolve_gives_paths_in_the_shape_the_writers_read()
    {
        var columns = ExtensionPaths.Resolve(Extra("ethnic-category", ParameterType.Token,
            $"Patient.extension('{Ethnic}').value.ofType(CodeableConcept)"), null);
        var path = Assert.Single(columns.Paths!);
        Assert.Equal("CodeableConcept", path.Type);
        Assert.Equal([("Extension_UKCore_EthnicCategory", true), ("value", false), ("codeableConcept", false)],
            path.Steps.Select(s => (s.Name, s.Repeats)));
    }

    private static IReadOnlyList<(string Table, string FieldPath)> Used(BigQueryOptions options, string query)
    {
        var translator = Sql.Translator(options);
        var request = translator.TranslateQuery(query).Request!;
        var writer = new Writing.RequestWriter(Layout.For(FhirVersion.R4), options, FixedClock.Default);
        return writer.Write(request).UsedColumns;
    }

    [Fact]
    public void A_quantity_extension_uses_its_comparator_when_the_column_list_has_one()
    {
        const string Url = "http://example.org/StructureDefinition/dose-given";
        var list = ColumnList.Parse(
            "table_name,field_path,data_type\n"
            + "Patient,dose_given,\"ARRAY<STRUCT<value STRUCT<quantity STRUCT<code STRING, comparator STRING, system STRING, value FLOAT64>>>>\"\n"
            + "Patient,dose_given.value,\"STRUCT<quantity STRUCT<code STRING, comparator STRING, system STRING, value FLOAT64>>\"\n"
            + "Patient,dose_given.value.quantity,\"STRUCT<code STRING, comparator STRING, system STRING, value FLOAT64>\"\n"
            + "Patient,dose_given.value.quantity.code,STRING\n"
            + "Patient,dose_given.value.quantity.comparator,STRING\n"
            + "Patient,dose_given.value.quantity.system,STRING\n"
            + "Patient,dose_given.value.quantity.value,FLOAT64\n");
        var options = With(Extra("dose", ParameterType.Quantity, $"Patient.extension('{Url}').value.ofType(Quantity)")) with { Columns = list };
        var result = Sql.Query("Patient?dose=5", options);
        Assert.Contains("UNNEST(t.dose_given)", result.Sql!.Readable);
        Assert.Contains("value.quantity.comparator", result.Sql.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Severity == Severity.Error);
    }
}
