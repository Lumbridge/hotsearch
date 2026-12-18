namespace HotSearch.Demo.Tool;

/// <summary>What a copy button copies.</summary>
public enum CopyKind
{
    /// <summary>The query, in the chosen form.</summary>
    Query,

    /// <summary>The server's address and the query.</summary>
    Url,

    /// <summary>A curl command.</summary>
    Curl,

    /// <summary>The English of a query.</summary>
    English,

    /// <summary>The SQL that follows the answer when both are chosen.</summary>
    Sql,
}

/// <summary>Which result is copied first.</summary>
public static class Copying
{
    /// <summary>
    /// What Ctrl+Enter copies: the URL when there is a server's address, else the query; for a query, its English or its
    /// SQL, as the answer shows. Null when the result has nothing to copy. Because it is worked out from the result of the text as it is now, a key
    /// pressed before the page has caught up copies the right thing.
    /// </summary>
    public static CopyKind? First(Direction direction, QueryForm form, Result result, bool hasAddress)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Kind != ResultKind.Done)
        {
            return null;
        }

        if (direction == Direction.ToEnglish)
        {
            return form == QueryForm.Sql
                ? result.Query is null ? null : CopyKind.Query
                : result.English is null ? null : CopyKind.English;
        }

        // SQL has no URL. A query written as SQL is copied as it is.
        return result.Query is null ? null : result.Search is not null && hasAddress ? CopyKind.Url : CopyKind.Query;
    }
}
