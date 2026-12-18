namespace HotSearch.Demo.Tool;

/// <summary>The short lines that name the answer and the settings.</summary>
public static class Labels
{
    private const string Between = " · ";

    /// <summary>
    /// The caption over the answer: <c>FHIR query</c>, <c>BigQuery SQL</c> or <c>In English</c>. The version follows
    /// when it is not R4, as in <c>FHIR query · R5</c>.
    /// </summary>
    public static string Caption(Direction direction, QueryForm form, FhirVersion version)
    {
        var answer = direction == Direction.ToEnglish ? "In English" : form == QueryForm.Sql ? "BigQuery SQL" : "FHIR query";
        return version == FhirVersion.R4 ? answer : answer + Between + Name(version);
    }

    /// <summary>
    /// What follows <c>Settings:</c> in the summary of the fold: the version, the form, the server and the Google check
    /// when it is on, as in <c>R4 · readable · no server</c>. The form is <c>BigQuery SQL (needs a fix)</c> when the
    /// BigQuery setup has a problem.
    /// </summary>
    /// <param name="version">The FHIR version.</param>
    /// <param name="form">How the query is written.</param>
    /// <param name="server">The label of the server. Null when there is none.</param>
    /// <param name="google">True when the query is checked against the Google Cloud Healthcare API.</param>
    /// <param name="sqlProblem">True when the BigQuery setup has a problem.</param>
    public static string Summary(FhirVersion version, QueryForm form, string? server, bool google, bool sqlProblem)
    {
        string?[] parts = [Name(version), Name(form, sqlProblem), server ?? "no server", google ? "Google check" : null];
        return string.Join(Between, parts.OfType<string>());
    }

    private static string Name(FhirVersion version) => version.ToString().ToUpperInvariant();

    private static string Name(QueryForm form, bool sqlProblem) => form switch
    {
        QueryForm.Encoded => "encoded",
        QueryForm.Post => "POST",
        QueryForm.Sql => sqlProblem ? "BigQuery SQL (needs a fix)" : "BigQuery SQL",
        _ => "readable",
    };
}
