using HotSearch.Definitions;

namespace HotSearch.Tests.English;

// Breakdowns written in English (R233, R234). Each reading has English that gives it again and nothing else. The clock
// is 2026-12-15T09:00Z, in UTC.
public class BreakdownWriterTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    // With a parameter that a caller adds, as a mapping does.
    private static readonly SearchTranslator Mapped = new(FhirVersion.R4, new TranslatorOptions
    {
        Clock = FixedClock.Default,
        ExtraParameters = [new ParameterDefinition("Patient", "ethnic-category", ParameterType.Token, "A test parameter.", null, false, false, ["CodeableConcept"], [], [], [])],
    });

    private static string Describe(Interpretation result) =>
        string.Join("; ", result.Readings.Select(r => $"{r.Request} \"{r.English}\"")) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    // The sentences of the design, which must each work.
    [Theory]
    [InlineData("how many patients by gender", false)]
    [InlineData("how many patients born after 1980 by gender and year of birth", false)]
    [InlineData("how many encounters in 2024 by month", false)]
    [InlineData("how many conditions with clinical status active by code", false)]
    [InlineData("average value of observations with code SNOMED 364075005 by month", false)]
    [InlineData("how many patients with a condition with code SNOMED 44054006 by gender", false)]
    [InlineData("how many observations by patient, top 10", false)]
    [InlineData("smallest and largest value of observations with code SNOMED 271649006 by patient", false)]
    [InlineData("how many patients by ethnic category", true)]
    [InlineData("average component value of observations with component code SNOMED 271649006 by month", false)]
    public void Every_spec_sentence_reads_back(string text, bool mapped)
    {
        var translator = mapped ? Mapped : R4;
        var result = translator.Interpret(text);

        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        Assert.DoesNotContain(result.Messages, m => m.Code == MessageCodes.NoEnglish);
        var reading = Assert.Single(result.Readings);
        Assert.DoesNotContain(reading.Messages, m => m.Code == MessageCodes.NoEnglish);
        Assert.NotEmpty(reading.English);
        Assert.Equal(reading.Request, translator.Interpret(reading.English).Request);
    }

    [Theory]
    [InlineData("how many patients by gender")]
    [InlineData("how many observations by patient, top 10")]
    [InlineData("smallest and largest value of observations with code SNOMED 271649006 by patient")]
    public void The_english_is_the_sentence(string text) => Assert.Equal(text, Assert.Single(R4.Interpret(text).Readings).English);

    // Patient has two dates that "by month" can mean. Each reading names its own.
    [Fact]
    public void A_date_that_is_not_the_default_is_named()
    {
        var result = R4.Interpret("how many patients by month");

        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(
            ["how many patients by month of birth", "how many patients by month of death date"],
            result.Readings.Select(r => r.English).Order(StringComparer.Ordinal));
        foreach (var reading in result.Readings)
        {
            var again = R4.Interpret(reading.English);
            Assert.True(again.Outcome == Outcome.Success, $"{reading.English}: {again.Outcome} {Describe(again)}");
            Assert.Equal(reading.Request, Assert.Single(again.Readings).Request);
        }
    }

    // The forms of groups and measures: a date part of the only default date or of a named one, a date with no part,
    // a code system, a unit and a number with no groups.
    [Theory]
    [InlineData("how many patients by gender and year of birth")]
    [InlineData("how many patients by date of birth")]
    [InlineData("how many organizations by month of last updated")]
    [InlineData("how many conditions by day of onset date")]
    [InlineData("how many conditions by SNOMED code")]
    [InlineData("how many observations by LOINC code and month, top 5")]
    [InlineData("average value in mg/dL of observations by month")]
    [InlineData("largest probability of risk assessments")]
    public void Each_form_is_written_as_it_is_read(string text) => Assert.Equal(text, Assert.Single(R4.Interpret(text).Readings).English);
}
