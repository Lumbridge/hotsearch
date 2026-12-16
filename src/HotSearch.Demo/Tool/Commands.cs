namespace HotSearch.Demo.Tool;

/// <summary>A query as a URL, or as a curl command, for a server's address.</summary>
public static class Commands
{
    /// <summary>
    /// The address and the encoded query, or for a POST the address and the POST path. A search of all types is
    /// <c>[base]?...</c>, without a <c>/</c>.
    /// </summary>
    public static string Url(string address, SearchQuery query, bool post)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(query);
        var path = post ? query.PostPath : query.Encoded;
        return path.StartsWith('?') ? address + path : $"{address}/{path}";
    }

    /// <summary>
    /// A curl command that asks for JSON. A <c>'</c> is written <c>%27</c>, so that the single quotes work in bash, zsh and
    /// PowerShell 7 alike.
    /// </summary>
    public static string Curl(string address, SearchQuery query, bool post)
    {
        var url = Quote(Url(address, query, post));
        return post
            ? $"curl -X POST -H 'Accept: application/fhir+json' -H 'Content-Type: application/x-www-form-urlencoded' --data {Quote(query.PostBody)} {url}"
            : $"curl -H 'Accept: application/fhir+json' {url}";
    }

    private static string Quote(string text) => $"'{text.Replace("'", "%27", StringComparison.Ordinal)}'";
}
