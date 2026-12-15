namespace HotSearch.Servers;

/// <summary>
/// What a FHIR server supports, for checking a <see cref="SearchRequest"/> before it is sent. A profile comes from a
/// server's capability statement, or is built in. Instances do not change and are safe to share between threads.
/// </summary>
public sealed class ServerProfile
{
    private readonly IReadOnlyList<ServerRules> _parts;

    private ServerProfile(IReadOnlyList<ServerRules> parts)
    {
        _parts = parts;
    }

    /// <summary>
    /// A profile from the JSON of a server's CapabilityStatement, as its <c>metadata</c> endpoint returns it. The
    /// statement's <c>rest</c> entry in server mode says which resource types, search parameters, includes and
    /// compartments (<c>rest.compartment</c>) the server supports. What the statement leaves out is not stated, and
    /// gives a note when the request uses it. When its <c>fhirVersion</c> is a version in HL7's list of versions of
    /// another release than the request's, the check warns first; a version that is not in that list is ignored.
    /// </summary>
    /// <param name="json">The capability statement.</param>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The text is not JSON, or not a CapabilityStatement with a <c>rest</c> entry in server mode. The message does not
    /// contain the text.
    /// </exception>
    public static ServerProfile FromCapabilityStatement(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return new([CapabilityRules.Parse(json)]);
    }

    /// <summary>
    /// The built-in profile of the Google Cloud Healthcare API for one FHIR version, from Google's documentation. It
    /// warns about the parts of a search that the documentation says the API does not support.
    /// </summary>
    /// <param name="version">The FHIR version of the FHIR store. The requests checked must have this version.</param>
    /// <exception cref="ArgumentOutOfRangeException">The version is not a known value.</exception>
    public static ServerProfile GoogleCloudHealthcare(FhirVersion version)
    {
        if (!Enum.IsDefined(version))
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown FHIR version.");
        }

        return new([GoogleRules.For(version)]);
    }

    /// <summary>
    /// A profile that has the limits of both profiles, such as a capability statement and the built-in profile of the
    /// same server. A request passes only if both allow it.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is null.</exception>
    public ServerProfile With(ServerProfile other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new([.. _parts, .. other._parts]);
    }

    /// <summary>Checks a request against the profile.</summary>
    /// <param name="request">The request.</param>
    /// <param name="asPost">True when the request is sent as a POST <c>_search</c> with a form body.</param>
    /// <returns>
    /// The warnings and notes, in the order of the parts of the request that they are about, each once. Each has
    /// position 0 and length 0, which means the whole request. The text names parameters and resource types, never a
    /// value of the request.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    /// <exception cref="ArgumentException">A built-in profile in this profile is for another FHIR version than the request.</exception>
    public IReadOnlyList<Message> Check(SearchRequest request, bool asPost = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        var found = new List<Found>();
        foreach (var part in _parts)
        {
            part.Check(request, asPost, found);
        }

        var seen = new HashSet<(Severity, string, string)>();
        return
        [
            .. found
                .OrderBy(f => f.Position)
                .Select(f => f.Message)
                .Where(m => seen.Add((m.Severity, m.Code, m.Text))),
        ];
    }
}

/// <summary>A message, and where in the request the part it is about is: see <see cref="Positions"/>.</summary>
internal readonly record struct Found(int Position, Message Message);

/// <summary>One set of server limits. A <see cref="ServerProfile"/> has one or more.</summary>
internal abstract class ServerRules
{
    /// <summary>Adds a message for each part of the request that breaks a limit. Order and repeats do not matter.</summary>
    public abstract void Check(SearchRequest request, bool asPost, List<Found> found);

    protected static Found Make(int position, Severity severity, string code, string text) =>
        new(position, new Message(severity, code, text, 0, 0, []));
}

/// <summary>
/// Orders the messages: first those about the server's statement as a whole, then the parts of a request: the scope,
/// each criterion, each include, the result options, then the way it is sent.
/// </summary>
internal readonly struct Positions(SearchRequest request)
{
    public static int Statement => -1;

    public static int Scope => 0;

    public static int Criterion(int index) => 1 + index;

    public int Include(int index) => 1 + request.Criteria.Count + index;

    public int Options => 1 + request.Criteria.Count + request.Includes.Count;

    public int Sending => Options + 1;
}
