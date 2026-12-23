namespace HotSearch.Tests.English;

// Modifiers, "not" and missing values. The clock is 2026-12-15T09:00Z, in UTC.
public class ModifierTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    private static Translation Translate(string text, SearchTranslator? translator = null) => (translator ?? R4).Translate(text);

    private static Translation Success(string text, SearchTranslator? translator = null)
    {
        var result = Translate(text, translator);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static string Query(string text, SearchTranslator? translator = null) => Success(text, translator).Query!.Readable;

    private static Message FailedWith(string text, string code, SearchTranslator? translator = null)
    {
        var result = Translate(text, translator);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.Equal(code, message.Code);
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    private static List<string> Readings(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Ambiguous, $"{text}: {result.Outcome} {Describe(result)}");
        return [.. result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal)];
    }

    private static string Describe(Translation result) =>
        result.Query?.Readable + " " + string.Join("; ", result.Readings.Select(r => r.Query.Readable)) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    private static string Replace(string text, Message message, int suggestion = 0) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[suggestion], text.AsSpan(message.Start + message.Length));

    private static SearchTranslator For(FhirVersion version) => new(version, new TranslatorOptions { Clock = FixedClock.Default });

    // The brief.
    [Theory]
    [InlineData("patients whose given name is exactly Eve", "Patient?given:exact=Eve")]
    [InlineData("patients whose given name contains eve", "Patient?given:contains=eve")]
    [InlineData("patients whose gender is not male", "Patient?gender:not=male")]
    [InlineData("patients whose gender is not male or female", "Patient?gender:not=male&gender:not=female")]
    [InlineData("patients whose gender is neither male nor female", "Patient?gender:not=male&gender:not=female")]
    [InlineData("patients born not on 1980-01-02", "Patient?birthdate=ne1980-01-02")]
    [InlineData("patients without a gender", "Patient?gender:missing=true")]
    [InlineData("patients with any gender", "Patient?gender:missing=false")]
    [InlineData("conditions with code text headache", "Condition?code:text=headache")]
    [InlineData(
        "conditions with code in value set http://acme.org/fhir/ValueSet/cardiac-conditions",
        "Condition?code:in=http://acme.org/fhir/ValueSet/cardiac-conditions")]
    [InlineData("conditions with code not in value set X", "Condition?code:not-in=X")]
    [InlineData("conditions with code under SNOMED 126851005", "Condition?code:below=http://snomed.info/sct|126851005")]
    [InlineData("value sets with url under http://acme.org/fhir/", "ValueSet?url:below=http://acme.org/fhir/")]
    [InlineData("procedures with location under 42", "Procedure?location:below=42")]
    [InlineData(
        "patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203|MR 446053",
        "Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053")]
    [InlineData(
        "observations with subject reference identifier http://acme.org/mrn|123456",
        "Observation?subject:identifier=http://acme.org/mrn|123456")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("patients whose gender is not male")]
    [InlineData("patients whose gender is not male or female")]
    [InlineData("patients whose gender is neither male nor female")]
    public void Not_on_a_token_has_a_note_that_it_includes_missing_values(string text)
    {
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal(("not-includes-missing", Severity.Note), (message.Code, message.Severity));
        Assert.Contains("with any gender", message.Suggestions[0], StringComparison.Ordinal);
        var fixedText = Replace(text, message);
        Assert.Empty(Success(fixedText).Messages);
        Assert.EndsWith("&gender:missing=false", Query(fixedText), StringComparison.Ordinal);
    }

    [Fact]
    public void The_not_note_spans_the_clause_and_its_suggestion_adds_with_any()
    {
        const string text = "patients whose gender is not male";
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal("whose gender is not male", At(text, message));
        Assert.Equal(["whose gender is not male and with any gender"], message.Suggestions);
        Assert.Equal("Patient?gender:not=male&gender:missing=false", Query(Replace(text, message)));
    }

    [Theory]
    [InlineData("patients born not on 1980-01-02")]
    [InlineData("observations with value not 5")]
    public void Not_on_an_ordered_value_has_no_note(string text) => Assert.Empty(Success(text).Messages);

    // R38: where the words go.
    [Theory]
    [InlineData("patients with given name exactly Eve", "Patient?given:exact=Eve")]
    [InlineData("patients with given name is exactly Eve", null)]
    [InlineData("patients named exactly Eve", "Patient?name:exact=Eve")]
    [InlineData("patients named Smith and given name exactly Eve", "Patient?name=Smith&given:exact=Eve")]
    [InlineData("patients named Smith and given name is exactly Eve", "Patient?name=Smith&given:exact=Eve")]
    [InlineData("patients with given name containing eve", "Patient?given:contains=eve")]
    [InlineData("patients with given name contains eve", "Patient?given:contains=eve")]
    [InlineData("patients named containing ev", "Patient?name:contains=ev")]
    [InlineData("patients whose name starts with Sm", "Patient?name=Sm")]
    [InlineData("patients named starting with Sm", "Patient?name=Sm")]
    [InlineData("patients with family starting with Sm", "Patient?family=Sm")]
    [InlineData("observations whose code text is headache", "Observation?code:text=headache")]
    [InlineData("observations whose code is text headache", "Observation?code:text=headache")]
    [InlineData("observations with code text \"chest pain\"", "Observation?code:text=chest pain")]
    [InlineData("patients whose given name is exactly \"Le Fay\"", "Patient?given:exact=Le Fay")]
    [InlineData("patients with gender text male", "Patient?gender:text=male")]
    public void Modifier_words_come_after_the_name_with_or_without_is_and_after_named(string english, string? query)
    {
        if (query is null)
        {
            Assert.Equal(Outcome.Failed, Translate(english).Outcome);
            return;
        }

        Assert.Equal(query, Query(english));
    }

    [Fact]
    public void Code_text_reads_with_no_quote_suggestion() => Assert.Empty(Success("observations with code text headache").Messages);

    [Theory]
    [InlineData("observations with code headache")]
    [InlineData("observations whose code is headache")]
    public void The_suggestion_of_word_used_as_code_translates(string text)
    {
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal("word-used-as-code", message.Code);
        var fixedText = Replace(text, message);
        Assert.Equal("Observation?code:text=headache", Query(fixedText));
        Assert.Empty(Success(fixedText).Messages);
    }

    [Theory]
    [InlineData("patients with gender exactly male", "exactly")]
    [InlineData("observations with code containing 123", "containing")]
    [InlineData("patients with birthdate exactly 1980", "exactly")]
    [InlineData("observations with subject text Smith", "text")]
    [InlineData("value sets with url containing acme", "containing")]
    [InlineData("patients with gender of type http://acme.org|X 1", "of type")]
    [InlineData("observations with code of type http://acme.org|X 1", "of type")]
    [InlineData("observations with code reference identifier 1", "reference identifier")]
    [InlineData("observations with code starting with 12", "starting with")]
    [InlineData("observations with value text high", "text")]
    public void A_modifier_that_the_parameter_does_not_allow_is_an_error(string text, string at)
    {
        var message = FailedWith(text, "modifier-not-allowed");
        Assert.Equal(at, At(text, message));
    }

    [Fact]
    public void The_modifier_error_says_what_can_be_used()
    {
        var message = FailedWith("patients with gender exactly male", "modifier-not-allowed");
        Assert.Contains("not", message.Text, StringComparison.Ordinal);
        Assert.Contains("text", message.Text, StringComparison.Ordinal);
        Assert.Contains("in value set", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FhirVersion.Stu3, "patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203|MR 446053")]
    [InlineData(FhirVersion.Stu3, "procedures with location under 42")]
    [InlineData(FhirVersion.Stu3, "observations with subject reference identifier http://acme.org/mrn|123456")]
    public void A_modifier_that_the_version_does_not_have_is_an_error(FhirVersion version, string text) =>
        FailedWith(text, "modifier-not-allowed", For(version));

    [Theory]
    [InlineData("value sets with url containing acme", "ValueSet?url:contains=acme")]
    [InlineData("observations with subject text Smith", "Observation?subject:text=Smith")]
    public void A_modifier_of_a_later_version_works_there(string text, string query) => Assert.Equal(query, Query(text, For(FhirVersion.R5)));

    [Theory]
    [InlineData("patients named Text", "Text")]
    [InlineData("patients named Exactly", "Exactly")]
    [InlineData("patients named Containing", "Containing")]
    [InlineData("patients named Contains", "Contains")]
    [InlineData("patients named Under", "Under")]
    [InlineData("patients named Below", "Below")]
    [InlineData("patients named Not", "Not")]
    [InlineData("patients named Either", "Either")]
    [InlineData("patients named Neither", "Neither")]
    [InlineData("observations with code text", "text")]
    public void A_modifier_word_with_no_value_after_it_suggests_quotes(string text, string word)
    {
        var message = FailedWith(text, "missing-value");
        Assert.Equal(word, At(text, message));
        Assert.Equal([$"\"{word}\""], message.Suggestions);
        Success(Replace(text, message));
    }

    [Theory]
    [InlineData("patients named \"Text\"", "Patient?name=Text")]
    [InlineData("patients named Starting", "Patient?name=Starting")]
    [InlineData("patients named Type", "Patient?name=Type")]
    [InlineData("patients named Reference", "Patient?name=Reference")]
    [InlineData("patients named Text and gender male", null)]
    public void Ordinary_names_still_work(string text, string? query)
    {
        if (query is null)
        {
            Assert.Equal(Outcome.Failed, Translate(text).Outcome);
            return;
        }

        Assert.Equal(query, Query(text));
    }

    // R39: under, below, above, over.
    [Theory]
    [InlineData("observations with value below 5", "Observation?value-quantity=lt5")]
    [InlineData("observations with value above 5", "Observation?value-quantity=gt5")]
    [InlineData("observations with value-quantity below 5 mg", "Observation?value-quantity=lt5||mg")]
    [InlineData("risk assessments with probability above 0.5", "RiskAssessment?probability=gt0.5")]
    [InlineData("patients aged above 60", "Patient?birthdate=le1965-12-15")]
    [InlineData("conditions with code below SNOMED 126851005", "Condition?code:below=http://snomed.info/sct|126851005")]
    [InlineData("conditions with code above SNOMED 126851005", "Condition?code:above=http://snomed.info/sct|126851005")]
    [InlineData("conditions whose code is under SNOMED 126851005", "Condition?code:below=http://snomed.info/sct|126851005")]
    [InlineData("value sets with url above http://acme.org/fhir/ValueSet/a/b", "ValueSet?url:above=http://acme.org/fhir/ValueSet/a/b")]
    [InlineData("procedures with location above 42", "Procedure?location:above=42")]
    [InlineData("procedures with location below Location/42", "Procedure?location:below=Location/42")]
    public void Under_below_and_above_are_hierarchy_on_codes_urls_and_references_and_comparisons_elsewhere(string text, string query) =>
        Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("conditions with code over SNOMED 126851005", "over")]
    [InlineData("value sets with url over http://acme.org/fhir/", "over")]
    [InlineData("procedures with location over 42", "over")]
    [InlineData("patients named under Smith", "under")]
    [InlineData("patients named below Smith", "below")]
    [InlineData("patients named above Smith", "above")]
    [InlineData("patients named over Smith", "over")]
    public void Over_on_codes_and_all_four_on_text_are_prefix_not_allowed(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "prefix-not-allowed")));

    [Fact]
    public void Under_on_a_urn_is_the_validator_error() =>
        FailedWith("value sets with url under urn:oid:1.2.3", "urn-not-allowed");

    // R40: not.
    [Theory]
    [InlineData("patients with gender not male", "Patient?gender:not=male")]
    [InlineData("patients whose gender is not male and not female", "Patient?gender:not=male&gender:not=female")]
    [InlineData("patients with gender not male nor female", "Patient?gender:not=male&gender:not=female")]
    [InlineData("patients whose gender is neither male or female", "Patient?gender:not=male&gender:not=female")]
    [InlineData("conditions with code not SNOMED 126851005", "Condition?code:not=http://snomed.info/sct|126851005")]
    [InlineData("observations with value not 5", "Observation?value-quantity=ne5")]
    [InlineData("observations with value not 5 mg", "Observation?value-quantity=ne5||mg")]
    [InlineData("risk assessments with probability not 0.5", "RiskAssessment?probability=ne0.5")]
    [InlineData("patients whose birthdate is not 1980-01-02", "Patient?birthdate=ne1980-01-02")]
    [InlineData("patients born not in 1980", "Patient?birthdate=ne1980")]
    [InlineData("patients born not on 1980-01-02 or 1980-01-03", "Patient?birthdate=ne1980-01-02&birthdate=ne1980-01-03")]
    [InlineData("patients born not on 1980-01-02 and not on 1980-01-03", "Patient?birthdate=ne1980-01-02&birthdate=ne1980-01-03")]
    [InlineData("immunizations with status not done", "Immunization?status=not-done")]
    [InlineData("immunizations with status not completed", "Immunization?status:not=completed")]
    [InlineData("patients with gender not male and with any gender", "Patient?gender:not=male&gender:missing=false")]
    public void Not(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("patients named not Smith", "not")]
    [InlineData("patients with family not Smith", "not")]
    [InlineData("value sets with url not http://acme.org/fhir/", "not")]
    [InlineData("observations with subject not Patient/1", "not")]
    public void Not_on_a_string_uri_or_reference_cannot_be_said(string text, string at)
    {
        var message = FailedWith(text, "modifier-not-allowed");
        Assert.Equal(at, At(text, message));
        Assert.Contains("cannot", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("conditions with code not text headache")]
    [InlineData("conditions with code not under SNOMED 126851005")]
    [InlineData("conditions with code not above SNOMED 126851005")]
    [InlineData("patients with gender not of type http://acme.org|X 1")]
    public void Not_with_another_modifier_is_an_error(string text) => FailedWith(text, "modifier-not-allowed");

    [Theory]
    [InlineData("observations with value not over 5", "not over 5", "at most 5")]
    [InlineData("observations with value not under 5", "not under 5", "at least 5")]
    [InlineData("observations with value not at least 5", "not at least 5", "under 5")]
    [InlineData("observations with value not at most 5", "not at most 5", "over 5")]
    [InlineData("observations with value not over 5 mg", "not over 5 mg", "at most 5 mg")]
    [InlineData("patients born not after 1980", "not after 1980", "on or before 1980")]
    [InlineData("patients born not before 1980", "not before 1980", "on or after 1980")]
    [InlineData("observations with value not between 4 and 6", "not between 4 and 6", "under 4 or over 6")]
    [InlineData("patients born not between 1980 and 1990", "not between 1980 and 1990", "before 1980 or after 1990")]
    public void Not_with_a_comparison_suggests_the_opposite(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "bad-value");
        Assert.Equal(at, At(text, message));
        Assert.Equal([suggestion], message.Suggestions);
        Success(Replace(text, message));
    }

    // R41: missing.
    [Theory]
    [InlineData("patients without an organization", "Patient?organization:missing=true")]
    [InlineData("patients without any gender", "Patient?gender:missing=true")]
    [InlineData("patients without gender", "Patient?gender:missing=true")]
    [InlineData("patients with no gender", "Patient?gender:missing=true")]
    [InlineData("patients having no gender", "Patient?gender:missing=true")]
    [InlineData("patients who have no gender", "Patient?gender:missing=true")]
    [InlineData("patients having any gender", "Patient?gender:missing=false")]
    [InlineData("patients without a birth date", "Patient?birthdate:missing=true")]
    [InlineData("patients without a DOB", "Patient?birthdate:missing=true")]
    [InlineData("patients with any family name", "Patient?family:missing=false")]
    [InlineData("patients named Smith and without a gender", "Patient?name=Smith&gender:missing=true")]
    [InlineData("patients without a gender and named Smith", "Patient?gender:missing=true&name=Smith")]
    [InlineData("observations with code 1234-5 without a system", "Observation?code=|1234-5")]
    [InlineData("observations with any LOINC code", "Observation?code=http://loinc.org|")]
    [InlineData("patients with any NHS number", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|")]
    public void Missing(string text, string query) => Assert.Equal(query, Query(text));

    // R41: "any X" after "and" or a comma, with no "with".
    [Theory]
    [InlineData(
        "active patients that have any address city and any address country",
        "Patient?active=true&address-city:missing=false&address-country:missing=false")]
    [InlineData("patients with gender male and any address city", "Patient?gender=male&address-city:missing=false")]
    [InlineData("patients with gender male, any address city", "Patient?gender=male&address-city:missing=false")]
    [InlineData("patients with gender male, and any address city", "Patient?gender=male&address-city:missing=false")]
    [InlineData("patients named Smith and any family name", "Patient?name=Smith&family:missing=false")]
    [InlineData("patients with any gender and any address city and family Smith", "Patient?gender:missing=false&address-city:missing=false&family=Smith")]
    [InlineData("patients with gender male and any NHS number", "Patient?gender=male&identifier=https://fhir.nhs.uk/Id/nhs-number|")]
    [InlineData("observations with status final and any LOINC code", "Observation?status=final&code=http://loinc.org|")]
    public void Any_after_and_or_a_comma(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    [Theory]
    [InlineData("patients with any gender and any gendr", "unknown-parameter", "gendr")]
    [InlineData("patients with gender male and any", "incomplete", "any")]
    public void Any_after_and_needs_a_parameter(string text, string code, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, code)));

    [Theory]
    [InlineData("patients with a gender", "with a gender", "with any gender")]
    [InlineData("patients named Smith with a birth date", "with a birth date", "with any birth date")]
    public void With_a_name_alone_suggests_with_any(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "missing-value");
        Assert.Equal(at, At(text, message));
        Assert.Equal([suggestion], message.Suggestions);
        Success(Replace(text, message));
    }

    [Fact]
    public void Without_a_system_on_a_type_with_a_system_parameter_has_both_readings() =>
        Assert.Equal(
            ["CodeSystem?code=1234-5&system:missing=true", "CodeSystem?code=|1234-5"],
            Readings("code systems with code 1234-5 without a system"));

    [Theory]
    [InlineData("patients without an NHS number")]
    [InlineData("observations without a value")]
    [InlineData("observations with any value")]
    public void A_missing_value_that_cannot_be_said_is_an_error(string text) => Assert.Equal(Outcome.Failed, Translate(text).Outcome);

    // R46: of type and reference identifier.
    [Theory]
    [InlineData("patients with identifier of type MR 446053", "MR")]
    [InlineData("patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203|MR", "http://terminology.hl7.org/CodeSystem/v2-0203|MR")]
    [InlineData("patients with identifier of type |MR 446053", "|MR")]
    [InlineData("patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203| 446053", "http://terminology.hl7.org/CodeSystem/v2-0203|")]
    [InlineData("patients with identifier of type", "of type")]
    public void Of_type_needs_the_system_the_code_and_the_value(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "missing-value")));

    [Theory]
    [InlineData(
        "observations with subject reference identifier NHS number 9434765919",
        "Observation?subject:identifier=https://fhir.nhs.uk/Id/nhs-number|9434765919")]
    [InlineData("observations with subject reference identifier 123456", "Observation?subject:identifier=123456")]
    [InlineData("observations with subject reference identifier LOINC 123456", "Observation?subject:identifier=http://loinc.org|123456")]
    [InlineData(
        "patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203|MR \"44 60\"",
        "Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|44 60")]
    public void Reference_identifier_takes_the_value_forms_of_a_token(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_clause_word_is_not_a_reference_identifier() =>
        FailedWith("observations with subject reference identifier born after 1980", "missing-value");
}
