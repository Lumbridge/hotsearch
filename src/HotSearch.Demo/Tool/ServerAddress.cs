namespace HotSearch.Demo.Tool;

/// <summary>The address of a FHIR server, which goes in front of a query.</summary>
public static class ServerAddress
{
    /// <summary>
    /// The address without the spaces around it and the <c>/</c> at its end, or null when it is not an http or https
    /// address, or has a space, a query or a fragment.
    /// </summary>
    public static string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim().TrimEnd('/');
        var usable = !trimmed.Any(char.IsWhiteSpace)
            && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0
            && !trimmed.Contains('?', StringComparison.Ordinal)
            && !trimmed.Contains('#', StringComparison.Ordinal);
        return usable ? trimmed : null;
    }
}
