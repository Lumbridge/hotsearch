using HotSearch.Definitions;

namespace HotSearch.Tests.English;

// Interpret gives the requests that Translate writes as FHIR queries. A sentence with no breakdown gives the same
// through both. The clock is 2026-12-15T09:00Z, in UTC.
public class InterpretTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    public static TheoryData<string> Sentences() =>
    [
        // The English in the README.
        "patients named Smith",
        "patients named Smith born after 1980",
        "patients named \"Smith, John\"",
        "conditions with code SNOMED 44054006",
        "patients with an observation with code LOINC 8867-4",
        "patients with an observation with code LOINC 8867-4 and value over 100",
        "observations for patient 23 sorted by date descending",
        "observations for patient 23, newest first",
        "diagnostic reports for patient 23 with status final including the performer",
        "medication requests with status active or completed, 10 per page",
        "encounters for patient 23 from 2024-01-01 to 2024-06-30",
        "patients without a gender",
        "patients with gender male or born after 1980",
        "pateints named Smith",
        "patients whose gender is not male",
        "patients born after 01/02/1980",
        "diabetic patients",

        // Result options.
        "observations newest first",
        "observations sorted by status then date descending then category",
        "first 10 patients",
        "how many patients",
        "patients, only identifier, active and link",
        "patients sorted by brithdate",
        "observations sorted by status and date after 2024",
        "patients named Smith, Jones or Only",
        "observations, procedures and encounters, newest first",
        "observations in the record of patient 23, oldest first",
        "first 0 patients",

        // An "or" that is refused with a suggestion. A bare value after "and" with two.
        "observations only issued or after 2020",
        "patients with gender male and female",

        // Text that gives nothing.
        "the weather tomorrow",
        "patients named " + new string('a', TranslatorOptions.DefaultMaxTextLength),
    ];

    [Theory]
    [MemberData(nameof(Sentences))]
    public void Interpret_gives_what_translate_gives(string text)
    {
        var translation = R4.Translate(text);
        var interpretation = R4.Interpret(text);

        Assert.Equal(translation.Outcome, interpretation.Outcome);
        Assert.Equal(translation.Request, interpretation.Request);
        Assert.Equal(Described(translation.Messages), Described(interpretation.Messages));
        Assert.Equal(translation.Readings.Count, interpretation.Readings.Count);
        foreach (var (reading, meaning) in translation.Readings.Zip(interpretation.Readings))
        {
            Assert.Equal(reading.English, meaning.English);
            Assert.Equal(reading.Request, meaning.Request);
            Assert.Equal(Described(reading.Messages), Described(meaning.Messages));
        }
    }

    [Fact]
    public void Interpret_null_throws() => Assert.Throws<ArgumentNullException>(() => R4.Interpret(null!));

    // The choice of readings keeps a breakdown only when the output is not a FHIR query.
    [Fact]
    public void A_breakdown_is_a_reading_only_for_other_outputs()
    {
        var breakdown = new Breakdown([new Grouping("gender", null, null)], [new Measure(MeasureKind.Count, null)], null);
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions { Breakdown = breakdown });
        var definitions = FhirDefinitions.For(FhirVersion.R4);

        var forQuery = SearchTranslator.Choose([(request, [], [])], definitions, () => throw new InvalidOperationException());
        var forOther = SearchTranslator.Choose([(request, [], [])], definitions, () => throw new InvalidOperationException(), forQuery: false);

        Assert.Equal(Outcome.Failed, forQuery.Outcome);
        Assert.Equal(MessageCodes.BreakdownNeedsSql, Assert.Single(forQuery.Messages).Code);
        Assert.Equal(Outcome.Success, forOther.Outcome);
        Assert.Equal(request, forOther.Request);
        Assert.Equal(request, Assert.Single(forOther.Readings).Request);
    }

    // A message holds its suggestions in a list, which a record compares by reference. This compares them by value.
    private static List<string> Described(IEnumerable<Message> messages) =>
        [.. messages.Select(m => $"{m.Severity} {m.Code} {m.Start} {m.Length} {m.Text} [{string.Join(" | ", m.Suggestions)}]")];
}
