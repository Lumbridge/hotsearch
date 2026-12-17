namespace HotSearch.BigQuery.Tests;

public class MissingTypeTests
{
    private static string Where(string query)
    {
        var result = Sql.Query(query);
        Assert.Empty(result.Messages);
        var text = result.Sql!.Readable;
        return text[(text.IndexOf("\nWHERE ", StringComparison.Ordinal) + 7)..];
    }

    // FHIR does not search a string, an Age or a Range for a date. Nor an Attachment for a reference.
    [Theory]
    [InlineData("Immunization?date:missing=false", "t.occurrence.dateTime IS NOT NULL")]
    [InlineData("Immunization?date:missing=true", "t.occurrence.dateTime IS NULL")]
    [InlineData("Consent?source-reference:missing=false", "t.source.reference IS NOT NULL")]
    [InlineData("Procedure?date:missing=false", "(t.performed.dateTime IS NOT NULL OR t.performed.period IS NOT NULL)")]
    [InlineData("Procedure?date:missing=true", "(t.performed.dateTime IS NULL AND t.performed.period IS NULL)")]
    [InlineData(
        "CarePlan?activity-date:missing=false",
        "(EXISTS (SELECT 1 FROM UNNEST(t.activity) AS c1 WHERE c1.detail.scheduled.timing IS NOT NULL)"
        + " OR EXISTS (SELECT 1 FROM UNNEST(t.activity) AS c2 WHERE c2.detail.scheduled.period IS NOT NULL))")]
    public void Missing_counts_only_the_types_that_fhir_searches(string query, string expected) =>
        Assert.Equal(expected, Where(query));

    // FHIR searches a Timing for a date. SQL cannot. A Timing column that is present still counts.
    [Fact]
    public void A_timing_that_is_present_counts_as_a_value() =>
        Assert.Equal(
            "(t.effective.dateTime IS NOT NULL OR t.effective.period IS NOT NULL OR t.effective.timing IS NOT NULL"
            + " OR t.effective.instant IS NOT NULL)",
            Where("Observation?date:missing=false"));
}
