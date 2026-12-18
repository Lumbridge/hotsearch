namespace HotSearch.BigQuery;

/// <summary>Which tables of Google's BigQuery data the SQL reads.</summary>
public enum BigQuerySource
{
    /// <summary>The tables of an export. Each table is named after its resource type, such as Patient.</summary>
    Export,

    /// <summary>
    /// The views of a stream. Each holds the current version of each resource. It is named after its resource type
    /// followed by View, such as PatientView (R247).
    /// </summary>
    Stream,
}
