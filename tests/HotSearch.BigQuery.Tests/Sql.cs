namespace HotSearch.BigQuery.Tests;

/// <summary>
/// Translators for the tests: R4, with the dataset my-project.fhir_export unless options are given. The clock is fixed
/// at 2026-12-17 unless the options set their own.
/// </summary>
/// <remarks>
/// The class has the name of the namespace HotSearch.BigQuery.Sql. Inside this namespace the class wins name lookup.
/// </remarks>
internal static class Sql
{
    public const string Dataset = "my-project.fhir_export";

    public static BigQueryTranslator Translator(BigQueryOptions? options = null) =>
        new(FhirVersion.R4, WithClock(options ?? new BigQueryOptions { Dataset = Dataset }));

    public static BigQueryTranslation Query(string query, BigQueryOptions? options = null) =>
        Translator(options).TranslateQuery(query);

    public static BigQueryTranslation English(string text, BigQueryOptions? options = null) =>
        Translator(options).Translate(text);

    /// <summary>The readable SQL of English from its WHERE to the end, such as the WHERE of a breakdown's sentence without it.</summary>
    public static string Where(string english, BigQueryOptions? options = null)
    {
        var readable = English(english, options).Sql!.Readable;
        var start = readable.IndexOf("\nWHERE ", StringComparison.Ordinal);
        Assert.True(start >= 0, readable);
        return readable[start..];
    }

    private static BigQueryOptions WithClock(BigQueryOptions options) =>
        options.Translator.Clock == TimeProvider.System
            ? options with { Translator = options.Translator with { Clock = FixedClock.Default } }
            : options;
}
