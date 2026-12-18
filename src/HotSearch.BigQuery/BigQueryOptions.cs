namespace HotSearch.BigQuery;

/// <summary>The options of a <see cref="BigQueryTranslator"/>.</summary>
public sealed record BigQueryOptions
{
    /// <summary>
    /// The dataset of the tables, as project.dataset or dataset. Null writes bare table names such as Patient. The
    /// query job must then set a default dataset.
    /// </summary>
    public string? Dataset { get; init; }

    /// <summary>
    /// Columns for search parameters, which win over the columns the translator would choose. Null for none.
    /// </summary>
    public ColumnMappings? Mappings { get; init; }

    /// <summary>The columns of the dataset. With a list every column the SQL uses is checked. Null for none.</summary>
    public ColumnList? Columns { get; init; }

    /// <summary>
    /// Which tables the SQL reads: an export's tables or a stream's views of current versions. The default is
    /// <see cref="BigQuerySource.Export"/>.
    /// </summary>
    public BigQuerySource Source { get; init; } = BigQuerySource.Export;

    /// <summary>The options of the core translator, such as the clock and extra search parameters.</summary>
    public TranslatorOptions Translator { get; init; } = new();
}
