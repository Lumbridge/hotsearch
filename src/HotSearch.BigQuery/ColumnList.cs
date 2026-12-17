namespace HotSearch.BigQuery;

/// <summary>
/// The columns of a dataset, as INFORMATION_SCHEMA.COLUMN_FIELD_PATHS lists them. With a list the translator checks
/// that every column it uses exists.
/// </summary>
public sealed class ColumnList
{
    private ColumnList()
    {
    }
}
