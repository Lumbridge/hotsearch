namespace HotSearch.BigQuery.Tests;

// Date groups. A date is grouped as written. A TIMESTAMP is grouped in UTC. A Period is grouped by its start (R239).
public class GroupDateTests
{
    private static List<Message> Messages(BigQueryTranslation result) =>
        [.. result.Messages.Concat(result.Readings.SelectMany(r => r.Messages))];

    private static SqlQuery Success(string text)
    {
        var result = Sql.English(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {string.Join("; ", Messages(result).Select(m => m.Code + " " + m.Text))}");
        return result.Sql!;
    }

    private static void HasNotes(IEnumerable<Message> messages, params string[] codes)
    {
        var have = messages.Where(m => m.Severity == Severity.Note).Select(m => m.Code).ToList();
        foreach (var code in codes)
        {
            Assert.Contains(code, have);
        }
    }

    [Fact]
    public void By_gender_and_year_of_birth()
    {
        const string english = "how many patients born after 1980 by gender and year of birth";

        var readable = Success(english).Readable;

        Assert.Equal(
            "SELECT\n  t.gender AS gender,\n  IF(LENGTH(t.birthDate) >= 4, SUBSTR(t.birthDate, 1, 4), NULL) AS birthdate_year,\n  COUNT(DISTINCT t.id) AS count\nFROM `my-project.fhir_export.Patient` AS t"
            + Sql.Where("how many patients born after 1980")
            + "\nGROUP BY 1, 2\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST",
            readable);
    }

    [Fact]
    public void Encounters_by_month()
    {
        var result = Sql.English("how many encounters in 2024 by month");

        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Contains("IF(LENGTH(t.period.start) >= 7, SUBSTR(t.period.start, 1, 7), NULL) AS date_month", result.Sql!.Readable, StringComparison.Ordinal);
        HasNotes(result.Messages, BigQueryMessageCodes.PeriodByStart, BigQueryMessageCodes.DateTooShort);
    }

    // The types of one choice element are one column. A Timing has no value.
    [Fact]
    public void A_choice_of_dates_is_one_column()
    {
        var result = Sql.English("how many observations by month");

        Assert.Equal(Outcome.Success, result.Outcome);
        var readable = result.Sql!.Readable;
        Assert.Contains("COALESCE(IF(LENGTH(t.effective.dateTime) >= 7, SUBSTR(t.effective.dateTime, 1, 7), NULL), "
            + "IF(LENGTH(t.effective.period.start) >= 7, SUBSTR(t.effective.period.start, 1, 7), NULL), "
            + "FORMAT_TIMESTAMP('%Y-%m', t.effective.instant, 'UTC')) AS date_month", readable, StringComparison.Ordinal);
        Assert.DoesNotContain("UNNEST", readable, StringComparison.Ordinal);
        HasNotes(result.Messages, BigQueryMessageCodes.TimingNotGrouped, BigQueryMessageCodes.PeriodByStart,
            BigQueryMessageCodes.UtcDates, BigQueryMessageCodes.DateTooShort);
    }

    [Fact]
    public void Last_updated_by_day()
    {
        var result = Sql.English("how many patients by day of last updated");

        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Contains("FORMAT_TIMESTAMP('%Y-%m-%d', t.meta.lastUpdated, 'UTC')", result.Sql!.Readable, StringComparison.Ordinal);
        HasNotes(result.Messages, BigQueryMessageCodes.UtcDates);
    }

    [Fact]
    public void A_date_with_no_part()
    {
        var readable = Success("how many patients by birth date").Readable;

        Assert.Contains("t.birthDate AS birthdate,", readable, StringComparison.Ordinal);
    }

    [Fact]
    public void By_month_with_several_dates()
    {
        var result = Sql.English("how many patients by month");

        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(2, result.Readings.Count);
        Assert.All(result.Readings, r => Assert.NotNull(r.Sql));
        Assert.Contains(result.Readings, r => r.Sql!.Readable.Contains("SUBSTR(t.birthDate, 1, 7)", StringComparison.Ordinal));
        Assert.Contains(result.Readings, r => r.Sql!.Readable.Contains("SUBSTR(t.deceased.dateTime, 1, 7)", StringComparison.Ordinal));
    }
}
