namespace HotSearch.BigQuery;

/// <summary>The options of a <see cref="BigQueryTranslator"/>.</summary>
public sealed record BigQueryOptions
{
    /// <summary>
    /// The dataset of the tables, as project.dataset or dataset. Null writes each table name alone, for a job that
    /// sets a default dataset.
    /// </summary>
    public string? Dataset { get; init; }

    /// <summary>
    /// Columns for search parameters, which win over the columns the translator would choose. Null for none.
    /// </summary>
    public ColumnMappings? Mappings { get; init; }

    /// <summary>The columns of the dataset. With a list every column the SQL uses is checked. Null for none.</summary>
    public ColumnList? Columns { get; init; }

    /// <summary>The options of the core translator, such as the clock and extra search parameters.</summary>
    public TranslatorOptions Translator { get; init; } = new();
}
