namespace HotSearch;

/// <summary>
/// One search, as a value that the query reader, the English parser, the English writer and the server check share.
/// </summary>
/// <param name="Version">The FHIR version of the search.</param>
/// <param name="Scope">Where the search runs.</param>
/// <param name="Criteria">The conditions, in the order they are written.</param>
/// <param name="Includes">The includes and reverse includes.</param>
/// <param name="Options">The options for the result.</param>
public sealed record SearchRequest(
    FhirVersion Version, SearchScope Scope, ValueList<Criterion> Criteria, ValueList<Include> Includes, ResultOptions Options);

/// <summary>A search as a query.</summary>
/// <param name="Readable">The query for people. Only <c>%</c>, <c>&amp;</c>, <c>#</c> and <c>+</c> are percent-encoded in values.</param>
/// <param name="Encoded">The query with every value percent-encoded.</param>
/// <param name="PostPath">The path for a POST search, such as <c>Observation/_search</c>.</param>
/// <param name="PostBody">The form body for a POST search.</param>
public sealed record SearchQuery(string Readable, string Encoded, string PostPath, string PostBody);
