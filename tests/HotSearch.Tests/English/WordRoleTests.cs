namespace HotSearch.Tests.English;

// Each word of the English that gives a part of the search has the role of that part: the type, a parameter name, a
// prefix or a value. Other words have none.
public class WordRoleTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    [Theory]
    [InlineData("patients named Smith born after 1980", "patients:Type named:Name Smith:Value born:Name after:Prefix 1980:Value")]
    [InlineData("conditions with code SNOMED 44054006", "conditions:Type code:Name SNOMED:Value 44054006:Value")]
    [InlineData("observations for patients named Smith", "observations:Type patients:Type named:Name Smith:Value")]
    [InlineData("patients with gender male or born after 1980", "patients:Type gender:Name male:Value born:Name after:Prefix 1980:Value")]
    [InlineData("medication requests with status active or completed", "medication requests:Type status:Name active:Value completed:Value")]
    [InlineData("encounters for patient 23 from 2024-01-01 to 2024-06-30",
        "encounters:Type patient:Name 23:Value from:Prefix 2024-01-01:Value 2024-06-30:Value")]
    [InlineData("locations within 10 km of 52.48,-1.89", "locations:Type 10:Value km:Value 52.48,-1.89:Value")]
    [InlineData("patients with an observation with code LOINC 8867-4 and value over 100",
        "patients:Type observation:Type code:Name LOINC:Value 8867-4:Value value:Name over:Prefix 100:Value")]
    [InlineData("procedures in the record of patient 23", "procedures:Type patient:Type 23:Value")]
    [InlineData("patients named \"Smith, John\"", "patients:Type named:Name \"Smith, John\":Value")]
    [InlineData("Patients Named smith", "Patients:Type Named:Name smith:Value")]
    public void Each_word_has_the_role_of_its_part(string text, string expected)
    {
        var translation = R4.Translate(text);

        Assert.Equal(expected, Show(text, translation.Words));
    }

    [Fact]
    public void Text_with_two_meanings_has_the_words_that_both_share()
    {
        const string text = "patients born after 01/02/1980";
        var translation = R4.Translate(text);

        Assert.Equal(Outcome.Ambiguous, translation.Outcome);
        Assert.Equal("patients:Type born:Name after:Prefix 01/02/1980:Value", Show(text, translation.Words));
    }

    [Fact]
    public void Text_that_fails_has_no_words()
    {
        Assert.Empty(R4.Translate("pateints named Smith").Words);
    }

    [Fact]
    public void A_breakdown_has_its_words_too()
    {
        const string text = "how many patients by gender";

        Assert.Equal("patients:Type gender:Name", Show(text, R4.Interpret(text).Words));
    }

    [Fact]
    public void A_word_that_names_nothing_in_the_search_has_no_role()
    {
        // "observations" is a type that the text names, but "with" and "and" give nothing.
        const string text = "patients with an observation";

        Assert.Equal("patients:Type observation:Type", Show(text, R4.Translate(text).Words));
    }

    [Fact]
    public void The_english_of_a_query_has_its_words()
    {
        var explanation = R4.Explain("Patient?name=Smith&birthdate=gt1980");

        Assert.Equal("patients:Type named:Name Smith:Value born:Name after:Prefix 1980:Value", Show(explanation.English!, explanation.Words));
    }

    [Fact]
    public void A_query_with_an_error_has_no_words() => Assert.Empty(R4.Explain("Nope?name=Smith").Words);

    [Fact]
    public void Each_reading_has_the_words_of_its_english()
    {
        var translation = R4.Translate("patients with surname Smith");
        var reading = Assert.Single(translation.Readings);

        Assert.Equal("patients:Type family name:Name Smith:Value", Show(reading.English, reading.Words));
    }

    [Fact]
    public void Each_meaning_has_the_words_of_its_english()
    {
        var translation = R4.Translate("patients born after 01/02/1980");

        Assert.All(translation.Readings, r => Assert.Contains("born:Name after:Prefix", Show(r.English, r.Words), StringComparison.Ordinal));
    }

    private static string Show(string text, IReadOnlyList<WordSpan> words) =>
        string.Join(' ', words.Select(w => $"{text.Substring(w.Start, w.Length)}:{w.Role}"));
}
