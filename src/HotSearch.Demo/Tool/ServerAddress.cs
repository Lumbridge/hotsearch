namespace HotSearch.Demo.Tool;

/// <summary>The address of a FHIR server, which goes in front of a query.</summary>
public static class ServerAddress
{
    /// <summary>
    /// The address without the spaces around it and the <c>/</c> at its end. Null when it is not an http or https
    /// address. Also null when it has a space, a user name, a query or a fragment.
    /// </summary>
    public static string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim().TrimEnd('/');
        return Read(trimmed) is { } uri && uri.UserInfo.Length == 0 ? trimmed : null;
    }

    /// <summary>What is wrong with an address. Null when it can be used or is blank.</summary>
    public static string? Problem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim().TrimEnd('/');
        return trimmed.Length == 0 ? null
            : Read(trimmed) is not { } uri ? "Write the whole address, starting with http:// or https://, without a ? or a #."
            : uri.UserInfo.Length > 0 ? "Leave out the user name and password: the address is kept in this browser."
            : null;
    }

    /// <summary>
    /// A short name for an address that <see cref="Normalize"/> gave: its host and its port unless it is the usual one.
    /// </summary>
    public static string Label(string address) => new Uri(address).Authority;

    private static Uri? Read(string trimmed) =>
        !trimmed.Any(char.IsWhiteSpace)
        && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0
        && !trimmed.Contains('?', StringComparison.Ordinal)
        && !trimmed.Contains('#', StringComparison.Ordinal)
            ? uri
            : null;
}
