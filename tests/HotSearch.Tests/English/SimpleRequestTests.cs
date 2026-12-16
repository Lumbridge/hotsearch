using System.Diagnostics;
using HotSearch.Definitions;
using HotSearch.English;

namespace HotSearch.Tests.English;

public class SimpleRequestTests
{
    // The longest text is off: the tests of long texts check the parser itself.
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { MaxTextLength = int.MaxValue });

    private static Translation Translate(string text) => R4.Translate(text);

    private static Translation Success(string text, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text))}");
        return result;
    }

    private static Message FailedWith(string text, string code, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Request);
        Assert.Null(result.Query);
        Assert.Empty(result.Readings);
        var message = Assert.Single(result.Messages);
        Assert.Equal(code, message.Code);
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    [Theory]
    [InlineData("patients", "Patient")]
    [InlineData("Find diagnostic reports", "DiagnosticReport")]
    [InlineData("patients named Smith", "Patient?name=Smith")]
    [InlineData("patients with gender male", "Patient?gender=male")]
    [InlineData("patients whose family name is \"Le Fay\"", "Patient?family=Le Fay")]
    [InlineData("observations with code LOINC 1234-5", "Observation?code=http://loinc.org|1234-5")]
    [InlineData("observations with code 1234-5", "Observation?code=1234-5")]
    [InlineData("observations with code 1234-5 without a system", "Observation?code=|1234-5")]
    [InlineData("observations with any LOINC code", "Observation?code=http://loinc.org|")]
    [InlineData("patients with NHS number 9434765919", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9434765919")]
    [InlineData("observations for patient 23", "Observation?patient=23")]
    [InlineData("observations with subject Group/5", "Observation?subject=Group/5")]
    [InlineData("value sets with url http://acme.org/fhir/ValueSet/123", "ValueSet?url=http://acme.org/fhir/ValueSet/123")]
    [InlineData("patients named O'Brien", "Patient?name=O'Brien")]
    [InlineData("patients named \"Smith, John\"", "Patient?name=Smith\\, John")]
    [InlineData("patients named “Le Fay”", "Patient?name=Le Fay")]
    [InlineData("patients named May", "Patient?name=May")]
    public void Translates(string english, string query)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
    }

    [Theory]
    [InlineData("encounters with status in progress", "Encounter?status=in-progress")]
    [InlineData("encounters with status \"in progress\"", "Encounter?status=in-progress")]
    [InlineData("encounters with status on leave", "Encounter?status=onleave")]
    [InlineData("encounters with status entered in error", "Encounter?status=entered-in-error")]
    [InlineData("patients with gender Male", "Patient?gender=male")]
    [InlineData("patients with gender \"FEMALE\"", "Patient?gender=female")]
    [InlineData("patient named Smith", "Patient?name=Smith")]
    [InlineData("list", "List")]
    [InlineData("lists", "List")]
    [InlineData("list patients", "Patient")]
    [InlineData("show all patients", "Patient")]
    [InlineData("get the patients", "Patient")]
    [InlineData("find me all the patients", "Patient")]
    [InlineData("Search for patients.", "Patient")]
    [InlineData("PATIENTS NAMED Smith", "Patient?name=Smith")]
    [InlineData("episodes of care", "EpisodeOfCare")]
    [InlineData("people", "Person")]
    [InlineData("related people", "RelatedPerson")]
    [InlineData("DiagnosticReports", "DiagnosticReport")]
    [InlineData("patients with family name Smith", "Patient?family=Smith")]
    [InlineData("patients with surname Smith", "Patient?family=Smith")]
    [InlineData("patients with last name Smith", "Patient?family=Smith")]
    [InlineData("patients with given name Eve", "Patient?given=Eve")]
    [InlineData("patients with first name Eve", "Patient?given=Eve")]
    [InlineData("patients with GP Practitioner/5", "Patient?general-practitioner=Practitioner/5")]
    [InlineData("patients with general practitioner Practitioner/5", "Patient?general-practitioner=Practitioner/5")]
    [InlineData("patients with General-Practitioner Practitioner/5", "Patient?general-practitioner=Practitioner/5")]
    [InlineData("patients with id 23", "Patient?_id=23")]
    [InlineData("patients with _id 23", "Patient?_id=23")]
    [InlineData("patients with _ID 23", "Patient?_id=23")]
    [InlineData("patients with _source http://acme.org/a", "Patient?_source=http://acme.org/a")]
    [InlineData("patients having gender male", "Patient?gender=male")]
    [InlineData("patients who have gender male", "Patient?gender=male")]
    [InlineData("patients that have gender male", "Patient?gender=male")]
    [InlineData("patients whose gender is male", "Patient?gender=male")]
    [InlineData("patients whose gender are male", "Patient?gender=male")]
    [InlineData("patients with gender male and family Smith", "Patient?gender=male&family=Smith")]
    [InlineData("patients with gender male and with family Smith", "Patient?gender=male&family=Smith")]
    [InlineData("patients with gender male, family Smith", "Patient?gender=male&family=Smith")]
    [InlineData("patients with gender male, and family Smith", "Patient?gender=male&family=Smith")]
    [InlineData("patients named Smith with gender male", "Patient?name=Smith&gender=male")]
    [InlineData("patients named Smith and named Jones", "Patient?name=Smith&name=Jones")]
    [InlineData("patients whose gender is male and family is Smith", "Patient?gender=male&family=Smith")]
    [InlineData("patients with active true", "Patient?active=true")]
    [InlineData("patients with active False", "Patient?active=false")]
    [InlineData("patients with identifier NHS number 9434765919", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9434765919")]
    [InlineData("observations with code snomed ct 123", "Observation?code=http://snomed.info/sct|123")]
    [InlineData("observations with code RxNorm 123", "Observation?code=http://www.nlm.nih.gov/research/umls/rxnorm|123")]
    [InlineData("observations with code ICD-10 E11", "Observation?code=http://hl7.org/fhir/sid/icd-10|E11")]
    [InlineData("observations with code dm+d 123", "Observation?code=https://dmd.nhs.uk|123")]
    [InlineData("observations with code ucum mg", "Observation?code=http://unitsofmeasure.org|mg")]
    [InlineData("observations with code http://loinc.org|1234-5", "Observation?code=http://loinc.org|1234-5")]
    [InlineData("observations with code \"a|b\"", "Observation?code=a\\|b")]
    [InlineData("observations with code 1234-5 with no system", "Observation?code=|1234-5")]
    [InlineData("observations with code 1234–5", "Observation?code=1234-5")]
    [InlineData("observations for patient Patient/23", "Observation?patient=Patient/23")]
    [InlineData("observations for patient 23 with code 1234-5", "Observation?patient=23&code=1234-5")]
    [InlineData("patients named \"And\"", "Patient?name=And")]
    [InlineData("patients named 'Le Fay'", "Patient?name=Le Fay")]
    [InlineData("patients named \"say \\\"hi\\\"\"", "Patient?name=say \"hi\"")]
    [InlineData("patients named Smith's", "Patient?name=Smith's")]
    [InlineData("patients named Smith", "Patient?name=Smith")]
    public void Translates_more(string english, string query) => Assert.Equal(query, Success(english).Query!.Readable);

    [Fact]
    public void Success_has_one_reading_with_the_request_and_the_query()
    {
        var result = Success("patients named Smith");
        var reading = Assert.Single(result.Readings);
        Assert.Equal("patients named Smith", reading.English);
        Assert.Same(result.Request, reading.Request);
        Assert.Same(result.Query, reading.Query);
        Assert.Equal(new TypeScope("Patient"), result.Request!.Scope);
        Assert.Equal(new ParameterCriterion([], "name", null, [new TextValue("Smith")]), Assert.Single(result.Request.Criteria));
        Assert.Empty(result.Messages);
    }

    public static TheoryData<string> R4Types() => [.. FhirDefinitions.For(FhirVersion.R4).ResourceTypes];

    [Theory]
    [MemberData(nameof(R4Types))]
    public void Every_R4_type_translates_as_a_plural_subject(string type)
    {
        var names = new ResourceNames(FhirDefinitions.For(FhirVersion.R4).ResourceTypes);
        var plural = names.Plural(type);
        Assert.Equal(type, Success(plural).Query!.Readable);
        Assert.Equal(type, Success(type).Query!.Readable);
    }

    [Fact]
    public void A_misspelt_type_is_unknown_resource_with_suggestions()
    {
        var message = FailedWith("pateints named Smith", "unknown-resource");
        Assert.Equal((0, 8), (message.Start, message.Length));
        Assert.Equal("patients", message.Suggestions[0]);
    }

    [Fact]
    public void A_misspelt_type_after_a_verb_is_unknown_resource()
    {
        const string text = "list pateints";
        var message = FailedWith(text, "unknown-resource");
        Assert.Equal("pateints", At(text, message));
        Assert.Contains("patients", message.Suggestions);
    }

    [Fact]
    public void A_misspelt_type_of_two_words_is_suggested_whole()
    {
        const string text = "diagnostc reports with code 1234-5";
        var message = FailedWith(text, "unknown-resource");
        Assert.Equal("diagnostc reports", At(text, message));
        Assert.Equal("diagnostic reports", message.Suggestions[0]);
    }

    [Fact]
    public void Any_code_of_a_system_needs_a_parameter_name()
    {
        const string text = "observations with any LOINC";
        Assert.Equal("LOINC", At(text, FailedWith(text, "incomplete")));
    }

    [Fact]
    public void A_word_before_a_type_is_unknown_word_and_asks_for_a_code()
    {
        const string text = "diabetic patients";
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("diabetic", At(text, message));
        Assert.Contains("code", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" . ")]
    public void Empty_text_is_empty_request(string text)
    {
        var message = FailedWith(text, "empty-request");
        Assert.Equal((0, 0), (message.Start, message.Length));
    }

    [Fact]
    public void An_unclosed_quote_is_an_error()
    {
        var message = FailedWith("patients named \"Le Fay", "unclosed-quote");
        Assert.Equal((15, 1), (message.Start, message.Length));
    }

    [Fact]
    public void A_word_that_is_not_a_code_of_a_fixed_list_is_unknown_code()
    {
        const string text = "patients with gender mail";
        var message = FailedWith(text, "unknown-code");
        Assert.Equal("mail", At(text, message));
        Assert.Equal("male", message.Suggestions[0]);
    }

    [Theory]
    [InlineData("patients with gender LOINC male", "LOINC male", "male")]
    [InlineData("patients with gender loinc Male", "loinc Male", "Male")]
    [InlineData("patients with gender LOINC mail", "LOINC mail", "male")]
    [InlineData("patients with gender SNOMED CT female", "SNOMED CT female", "female")]
    [InlineData("patients whose gender is UCUM male", "UCUM male", "male")]
    [InlineData("encounters with status SNOMED in progress", "SNOMED in progress", "in progress")]
    [InlineData("patients with active LOINC true", "LOINC true", "true")]
    [InlineData("patients with active LOINC yes", "LOINC yes", "true")]
    public void A_named_code_system_on_a_fixed_list_is_an_error(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "system-not-allowed");
        Assert.Equal(at, At(text, message));
        Assert.Equal(suggestion, message.Suggestions[0]);
        Assert.Equal(text.Replace(at, suggestion, StringComparison.Ordinal), Replace(text, message));
    }

    [Fact]
    public void A_named_code_system_on_a_fixed_list_with_an_extra_system_is_an_error()
    {
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions
        {
            ExtraCodeSystems = new Dictionary<string, string> { ["Acme"] = "http://acme.org/codes" },
        });
        FailedWith("patients with gender Acme male", "system-not-allowed", translator);
    }

    [Theory]
    [InlineData("patients with any LOINC gender", "LOINC gender")]
    [InlineData("patients with any LOINC active", "LOINC active")]
    public void Any_code_of_a_system_on_a_fixed_list_is_an_error(string text, string at)
    {
        var message = FailedWith(text, "system-not-allowed");
        Assert.Equal(at, At(text, message));
    }

    [Fact]
    public void A_named_code_system_with_no_code_on_a_fixed_list_is_an_error()
    {
        const string text = "patients with gender LOINC";
        Assert.Equal("LOINC", At(text, FailedWith(text, "system-not-allowed")));
    }

    [Theory]
    [InlineData("patients with gender http://hl7.org/fhir/administrative-gender|male", "Patient?gender=http://hl7.org/fhir/administrative-gender|male")]
    [InlineData("observations with code LOINC 1234-5", "Observation?code=http://loinc.org|1234-5")]
    [InlineData("patients with NHS number X", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|X")]
    [InlineData("observations with any LOINC code", "Observation?code=http://loinc.org|")]
    public void A_whole_system_or_a_system_on_an_open_list_still_works(string text, string query) =>
        Assert.Equal(query, Success(text).Query!.Readable);

    [Theory]
    [InlineData("patients with active yes", "yes")]
    [InlineData("patients with active \"1\"", "\"1\"")]
    public void A_boolean_parameter_takes_true_or_false_only(string text, string word)
    {
        var message = FailedWith(text, "unknown-code");
        Assert.Equal(word, At(text, message));
        Assert.Equal(["true", "false"], message.Suggestions);
    }

    [Fact]
    public void A_word_used_as_a_code_is_a_warning_that_suggests_code_text()
    {
        const string text = "observations with code headache";
        var result = Success(text);
        Assert.Equal("Observation?code=headache", result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("word-used-as-code", Severity.Warning), (message.Code, message.Severity));
        Assert.Equal("code headache", At(text, message));
        Assert.Equal(["code text headache"], message.Suggestions);
        Assert.Equal("observations with code text headache", Replace(text, message));
    }

    [Fact]
    public void A_word_used_as_a_code_after_whose_keeps_the_is()
    {
        const string text = "observations whose code is headache";
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal("word-used-as-code", message.Code);
        Assert.Equal("observations whose code text is headache", Replace(text, message));
    }

    [Theory]
    [InlineData("patients with language French")]
    [InlineData("observations with code \"headache\"")]
    [InlineData("observations with category vitals")]
    public void Word_used_as_code_applies_to_codes_and_concepts(string text) =>
        Assert.Equal("word-used-as-code", Assert.Single(Success(text).Messages).Code);

    [Theory]
    [InlineData("observations with code abc")]
    [InlineData("observations with code head1")]
    [InlineData("observations with code LOINC abcd")]
    [InlineData("observations with code abcd without a system")]
    [InlineData("patients with identifier abcd")]
    [InlineData("patients with id abcd")]
    [InlineData("patients with phone abcd")]
    [InlineData("encounters with status planned")]
    public void Word_used_as_code_does_not_apply_elsewhere(string text) => Assert.Empty(Success(text).Messages);

    [Fact]
    public void A_keyword_as_a_value_is_failed_and_suggests_quotes()
    {
        const string text = "patients named and gender male";
        var message = FailedWith(text, "missing-value");
        Assert.Equal("and", At(text, message));
        Assert.Equal(["\"and\""], message.Suggestions);
    }

    [Theory]
    [InlineData("and")]
    [InlineData("or")]
    [InlineData("not")]
    [InlineData("with")]
    [InlineData("without")]
    [InlineData("whose")]
    [InlineData("having")]
    [InlineData("for")]
    [InlineData("in")]
    [InlineData("on")]
    [InlineData("of")]
    [InlineData("the")]
    [InlineData("a")]
    [InlineData("an")]
    [InlineData("is")]
    [InlineData("are")]
    [InlineData("AND")]
    public void Reserved_words_are_never_an_unquoted_value(string word)
    {
        Assert.True(Vocabulary.IsReserved(word));
        FailedWith($"patients named {word}", "missing-value");
        Assert.Equal($"Patient?name={word}", Success($"patients named \"{word}\"").Query!.Readable);
    }

    [Fact]
    public void May_is_not_reserved() => Assert.False(Vocabulary.IsReserved("May"));

    [Fact]
    public void A_word_after_an_unquoted_value_suggests_quotes_around_both()
    {
        const string text = "patients named Le Fay";
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("Le Fay", At(text, message));
        Assert.Equal(["\"Le Fay\""], message.Suggestions);
    }

    [Fact]
    public void A_misspelt_parameter_is_unknown_parameter_with_suggestions()
    {
        const string text = "patients with gendr male";
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal("gendr", At(text, message));
        Assert.Equal("gender", message.Suggestions[0]);
    }

    [Fact]
    public void A_misspelt_parameter_after_and_is_unknown_parameter()
    {
        const string text = "patients named Smith and gendr male";
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal("gendr", At(text, message));
    }

    [Fact]
    public void For_with_a_name_as_the_id_warns_and_suggests_named()
    {
        const string text = "observations for patient Smith";
        var result = Success(text);
        Assert.Equal("Observation?patient=Smith", result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code != "other-links");
        Assert.Equal(("word-used-as-id", Severity.Warning), (message.Code, message.Severity));
        Assert.Equal("patient Smith", At(text, message));
        Assert.Equal("observations for patients named Smith", Replace(text, message));
    }

    [Fact]
    public void For_is_not_read_with_an_id_of_another_type() => FailedWith("observations for patient Group/5", "bad-id");

    [Theory]
    [InlineData("date of birth")]
    [InlineData("birth date")]
    [InlineData("DOB")]
    [InlineData("birthdate")]
    public void Everyday_names_for_birthdate(string name)
    {
        var vocabulary = new Vocabulary(FhirDefinitions.For(FhirVersion.R4), new TranslatorOptions());
        var (tokens, _) = Tokenizer.Tokenize(name);
        var match = Assert.Single(vocabulary.Parameters.Match("Patient", tokens, 0), m => m.Next == tokens.Count);
        Assert.Equal("birthdate", match.Name.Code);
    }

    [Theory]
    [InlineData("patients with")]
    [InlineData("patients named")]
    [InlineData("patients named Smith and")]
    [InlineData("observations with code LOINC")]
    [InlineData("observations for patient")]
    [InlineData("find")]
    [InlineData("patients (named Smith")]
    [InlineData("patients named Smith or")]
    public void Unread_text_is_failed_with_one_error(string text)
    {
        var result = Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        var message = Assert.Single(result.Messages);
        Assert.Equal(Severity.Error, message.Severity);
        Assert.True(message.Length > 0);
    }

    [Theory]
    [InlineData("patients with phone a|b", "pipe-not-allowed", "a|b")]
    [InlineData("observations with subject \"patient 5\"", "bad-id", "\"patient 5\"")]
    [InlineData("patients named Smith and with phone a|b", "pipe-not-allowed", "a|b")]
    public void A_parse_that_the_validator_rejects_gives_the_validator_messages_at_the_criterion(string text, string code, string at)
    {
        var message = FailedWith(text, code);
        Assert.Equal(at, At(text, message));
    }

    [Fact]
    public void A_validator_message_with_a_suggestion_points_at_the_part_it_replaces()
    {
        var subject = Draft.ForType("Patient");
        var draft = subject.Add(new ParsedCriterion(
            new ParameterCriterion([], "gender", null, [new TokenValue("http://acme.org", "mail")]), 9, 30, subject.Noun)
        {
            NameStart = 14,
            NameLength = 6,
            ValueStart = 26,
            ValueLength = 4,
        });
        var result = SearchTranslator.Choose(
            [(draft.ToRequest(FhirVersion.R4), [], draft.CriteriaInOrder())],
            FhirDefinitions.For(FhirVersion.R4),
            () => throw new InvalidOperationException());
        var message = Assert.Single(result.Messages);
        Assert.Equal(("unknown-code", 26, 4), (message.Code, message.Start, message.Length));
    }

    [Fact]
    public void A_validator_message_about_the_whole_request_keeps_position_zero()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions { Count = -1 });
        var result = SearchTranslator.Choose([(request, [], [])], FhirDefinitions.For(FhirVersion.R4), () => throw new InvalidOperationException());
        Assert.Equal((0, 0), (Assert.Single(result.Messages).Start, Assert.Single(result.Messages).Length));
    }

    [Theory]
    [InlineData("observations with code SNOMED CT", "CT")]
    [InlineData("observations with code SNOMED SNOMED", "SNOMED")]
    [InlineData("observations with code LOINC", "LOINC")]
    public void A_word_of_a_system_name_is_not_a_code(string text, string at)
    {
        var message = FailedWith(text, "missing-value");
        Assert.Equal(at, text.Substring(message.Start, message.Length).Split(' ')[^1]);
    }

    [Theory]
    [InlineData("patients with address city")]
    [InlineData("patients with address use")]
    [InlineData("patients with family name")]
    [InlineData("patients with given name")]
    [InlineData("patients whose family name is")]
    [InlineData("patients with gender male and family name")]
    public void A_shorter_name_does_not_take_the_rest_of_a_longer_name_as_its_value(string text) =>
        FailedWith(text, "missing-value");

    [Theory]
    [InlineData("patients with address \"city\"", "Patient?address=city")]
    [InlineData("patients with address city Leeds", "Patient?address-city=Leeds")]
    [InlineData("patients with family name Smith", "Patient?family=Smith")]
    [InlineData("observations with code SNOMED CT 126851005", "Observation?code=http://snomed.info/sct|126851005")]
    [InlineData("observations with code SNOMED \"CT\"", "Observation?code=http://snomed.info/sct|CT")]
    [InlineData("encounters with status in progress", "Encounter?status=in-progress")]
    public void Longer_names_and_quoted_values_still_work(string text, string query) =>
        Assert.Equal(query, Success(text).Query!.Readable);

    // R214: a later word of a name with a capital that the first word does not have can begin the value.
    [Theory]
    [InlineData("patients with address State Street", "Patient?address-state=Street", "address State Street", "address \"State Street\"", "Patient?address=State Street")]
    [InlineData("patients with address City Road", "Patient?address-city=Road", "address City Road", "address \"City Road\"", "Patient?address=City Road")]
    [InlineData("patients with address Country Lane", "Patient?address-country=Lane", "address Country Lane", "address \"Country Lane\"", "Patient?address=Country Lane")]
    [InlineData("patients named Smith and address State Street", "Patient?name=Smith&address-state=Street", "address State Street", "address \"State Street\"", "Patient?name=Smith&address=State Street")]
    [InlineData("patients with family Name Smith", "Patient?family=Smith", "family Name Smith", "family \"Name Smith\"", "Patient?family=Name Smith")]
    public void A_capital_in_a_name_can_begin_the_value(string text, string query, string at, string suggestion, string quoted)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages);
        Assert.Equal(("name-or-value", Severity.Warning), (warning.Code, warning.Severity));
        Assert.Equal(at, At(text, warning));
        Assert.Equal([suggestion], warning.Suggestions);
        Assert.DoesNotContain(at.Split(' ')[^1], warning.Text, StringComparison.Ordinal);
        Assert.Equal(quoted, Success(Replace(text, warning)).Query!.Readable);
    }

    [Theory]
    [InlineData("patients with address state MA")]
    [InlineData("patients with Address State MA")]
    [InlineData("patients with address-state MA")]
    [InlineData("patients with address State \"Street\"")]
    [InlineData("patients whose address State is MA")]
    [InlineData("patients with general Practitioner Practitioner/5")]
    public void A_name_with_no_other_reading_has_no_warning(string text) =>
        Assert.DoesNotContain(Success(text).Messages, m => m.Code == "name-or-value");

    // R50: a clause word is not an id.
    [Theory]
    [InlineData("observations with subject born after 1980", "born")]
    [InlineData("observations with patient Born after 1980", "Born")]
    [InlineData("patients with general practitioner named Smith", "named")]
    [InlineData("patients with NHS number born after 1980", "born")]
    [InlineData("patients with identifier born after 1980", "born")]
    public void A_clause_word_is_not_an_id(string text, string at)
    {
        var message = FailedWith(text, "missing-value");
        Assert.Equal(at, At(text, message));
        Assert.Equal([$"\"{at}\""], message.Suggestions);
    }

    [Theory]
    [InlineData("observations for patient \"born\"", "Observation?patient=born")]
    [InlineData("observations with subject \"today\"", "Observation?subject=today")]
    [InlineData("patients named Born", "Patient?name=Born")]
    [InlineData("patients named \"born\"", "Patient?name=born")]
    [InlineData("patients with NHS number \"born\"", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|born")]
    [InlineData("observations for patient 23 today", "Observation?patient=23&date=2026-12-15")]
    public void A_clause_word_in_quotes_or_as_a_name_still_works(string text, string query)
    {
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });
        Assert.Equal(query, Success(text, translator).Query!.Readable);
    }

    [Theory]
    [InlineData("observations for patient 23 born after 1980")]
    [InlineData("observations for patient 23 aged over 60")]
    [InlineData("encounters for patient 23 born after 1980")]
    [InlineData("observations for patient 23 older than 60")]
    public void A_clause_after_an_id_is_not_read_into_the_id(string text) =>
        Assert.Equal(Outcome.Failed, Translate(text).Outcome);

    [Theory]
    [InlineData("patients with GP Smith", "with GP Smith", "with a GP named Smith")]
    [InlineData("observations with subject Smith", "with subject Smith", "with a subject named Smith")]
    [InlineData("patients with organization Acme", "with organization Acme", "with an organization named Acme")]
    public void A_name_given_as_a_reference_id_warns(string text, string at, string suggestion)
    {
        var result = Success(text);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("word-used-as-id", Severity.Warning), (message.Code, message.Severity));
        Assert.Equal(at, At(text, message));
        Assert.Equal([suggestion], message.Suggestions);
        Assert.Contains("id", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("patients with organization Organization/Acme")]
    [InlineData("patients with GP Practitioner/5")]
    [InlineData("observations with subject 23")]
    public void A_typed_or_numeric_reference_id_does_not_warn(string text) => Assert.Empty(Success(text).Messages);

    [Fact]
    public void Several_readings_are_ambiguous_with_only_the_shared_messages()
    {
        var extra = new ParameterDefinition("Patient", "family-name", ParameterType.String, "A test parameter.", null, false, false, ["string"], [], [], []);
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { ExtraParameters = [extra] });
        var result = translator.Translate("patients with family name Smith");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Null(result.Request);
        Assert.Null(result.Query);
        Assert.Equal(["Patient?family-name=Smith", "Patient?family=Smith"], result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal));
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Extra_parameters_are_names()
    {
        var extra = new ParameterDefinition("Patient", "favourite-colour", ParameterType.String, "A test parameter.", null, false, false, ["string"], [], [], []);
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { ExtraParameters = [extra] });
        Assert.Equal("Patient?favourite-colour=blue", Success("patients with favourite colour blue", translator).Query!.Readable);
    }

    [Fact]
    public void Extra_code_systems_match_in_any_case_with_spaces_and_win_over_built_in_names()
    {
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions
        {
            ExtraCodeSystems = new Dictionary<string, string> { ["Acme  Codes"] = "http://acme.org/codes", ["loinc"] = "http://acme.org/loinc" },
        });
        Assert.Equal("Observation?code=http://acme.org/codes|X1", Success("observations with code ACME codes X1", translator).Query!.Readable);
        Assert.Equal("Observation?code=http://acme.org/loinc|1234-5", Success("observations with code LOINC 1234-5", translator).Query!.Readable);
        Assert.Equal("Observation?code=http://loinc.org|1234-5", Success("observations with code LOINC 1234-5").Query!.Readable);
    }

    [Fact]
    public void Options_default_to_the_system_clock_and_nothing_extra()
    {
        var options = new TranslatorOptions();
        Assert.Same(TimeProvider.System, options.Clock);
        Assert.Empty(options.ExtraCodeSystems);
        Assert.Empty(options.ExtraParameters);
    }

    [Fact]
    public void Misuse_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SearchTranslator((FhirVersion)99));
        Assert.Throws<ArgumentNullException>(() => R4.Translate(null!));
        Assert.Throws<ArgumentException>(() => new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = null! }));
        Assert.Throws<ArgumentException>(() => new SearchTranslator(FhirVersion.R4, new TranslatorOptions { ExtraCodeSystems = null! }));
        Assert.Throws<ArgumentException>(() => new SearchTranslator(FhirVersion.R4, new TranslatorOptions { ExtraParameters = null! }));
        Assert.Throws<ArgumentException>(() => new SearchTranslator(FhirVersion.R4, new TranslatorOptions { MaxTextLength = 0 }));
        Assert.Throws<ArgumentException>(() => new SearchTranslator(FhirVersion.R4, new TranslatorOptions
        {
            ExtraCodeSystems = new Dictionary<string, string> { [" "] = "http://acme.org" },
        }));
    }

    [Fact]
    public void Each_parsed_criterion_has_its_span_and_noun()
    {
        const string text = "patients named Smith and gender male";
        var vocabulary = new Vocabulary(FhirDefinitions.For(FhirVersion.R4), new TranslatorOptions());
        var (tokens, _) = Tokenizer.Tokenize(text);
        var draft = Assert.Single(new EnglishParser(vocabulary, text, tokens, DateTimeOffset.UnixEpoch).Parse());
        var criteria = draft.CriteriaInOrder();
        Assert.Equal(["named Smith", "gender male"], criteria.Select(c => text.Substring(c.Start, c.Length)));
        Assert.All(criteria, c => Assert.Equal(draft.Noun, c.Noun));
    }

    [Fact]
    public void Equal_requests_keep_the_one_with_the_fewest_warnings()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions());
        var warning = new Message(Severity.Warning, "word-used-as-code", "w", 0, 1, []);
        var result = SearchTranslator.Choose(
            [(request, [warning], []), (request, [], [])],
            FhirDefinitions.For(FhirVersion.R4),
            () => throw new InvalidOperationException());
        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Readings_stop_at_32()
    {
        var parses = Enumerable.Range(0, 40).Select(i => (
            new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new ParameterCriterion([], "name", null, [new TextValue($"n{i}")])], [], new ResultOptions()),
            (IReadOnlyList<Message>)[],
            (IReadOnlyList<ParsedCriterion>)[]));
        var result = SearchTranslator.Choose(parses, FhirDefinitions.For(FhirVersion.R4), () => throw new InvalidOperationException());
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(32, result.Readings.Count);
        var more = Assert.Single(result.Messages);
        Assert.Equal(("more-readings", Severity.Warning), (more.Code, more.Severity));
        Assert.Contains("more readings than", more.Text, StringComparison.Ordinal);
    }

    // A5: the warning is given only when another reading is left out.
    [Theory]
    [InlineData(32, 0)]
    [InlineData(32, 8)]
    [InlineData(20, 0)]
    public void All_readings_shown_have_no_warning(int distinct, int repeated)
    {
        var parses = Enumerable.Range(0, distinct).Concat(Enumerable.Range(0, repeated)).Select(i => (
            new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new ParameterCriterion([], "name", null, [new TextValue($"n{i}")])], [], new ResultOptions()),
            (IReadOnlyList<Message>)[],
            (IReadOnlyList<ParsedCriterion>)[]));
        var result = SearchTranslator.Choose(parses, FhirDefinitions.For(FhirVersion.R4), () => throw new InvalidOperationException());
        Assert.Equal(distinct, result.Readings.Count);
        Assert.Empty(result.Messages);
    }

    // Past the 32nd, the look for one more can reach the limit of steps: the readings are shown, with the warning.
    [Fact]
    public void Readings_that_reach_the_limit_after_32_still_warn()
    {
        var result = SearchTranslator.Choose(Parses(), FhirDefinitions.For(FhirVersion.R4), () => throw new InvalidOperationException());
        Assert.Equal(32, result.Readings.Count);
        Assert.Equal("more-readings", Assert.Single(result.Messages).Code);

        static IEnumerable<(SearchRequest, IReadOnlyList<Message>, IReadOnlyList<ParsedCriterion>)> Parses()
        {
            for (var i = 0; i < 32; i++)
            {
                yield return (
                    new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new ParameterCriterion([], "name", null, [new TextValue($"n{i}")])], [], new ResultOptions()),
                    [],
                    []);
            }

            throw new TooComplexException();
        }
    }

    [Fact]
    public void A_text_with_more_than_32_readings_warns()
    {
        var text = "patients with " + string.Join(" and with ", Enumerable.Range(0, 6).Select(i => $"an observation with code C{i} and status final"));
        var result = Translate(text);
        Assert.Equal(32, result.Readings.Count);
        Assert.Contains(result.Messages, m => m.Code == "more-readings" && m.Severity == Severity.Warning);
    }

    [Fact]
    public void Random_text_never_throws_and_every_failure_has_an_error_inside_the_text()
    {
        string[] words =
        [
            "patients", "observations", "list", "find", "named", "with", "whose", "is", "and", ",", "for", "patient", "code",
            "LOINC", "gender", "male", "in", "progress", "\"", "'", "(", ")", "Smith", "any", "without", "a", "system", "23",
            "NHS", "number", "“", " ", "–", "?", ".", "Group/5", "a|b", "status", "encounters", "family", "name",
        ];
        var random = new Random(5);
        for (var i = 0; i < 3_000; i++)
        {
            var text = string.Join(random.Next(4) == 0 ? "" : " ", Enumerable.Range(0, random.Next(1, 12)).Select(_ => words[random.Next(words.Length)]));
            var result = Translate(text);
            Assert.All(result.Messages, m => Assert.InRange(m.Start + m.Length, 0, text.Length));
            if (result.Outcome == Outcome.Failed)
            {
                Assert.Contains(result.Messages, m => m.Severity == Severity.Error);
            }
            else
            {
                Assert.NotEmpty(result.Readings);
            }
        }
    }

    [Fact]
    public void When_every_parse_is_rejected_the_one_with_the_fewest_errors_is_given()
    {
        var two = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"),
            [new ParameterCriterion([], "gender", null, [new TokenValue(null, "x")]), new ParameterCriterion([], "phone", null, [new TokenValue("a", "b")])], [], new ResultOptions());
        var one = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"),
            [new ParameterCriterion([], "gender", null, [new TokenValue(null, "x")])], [], new ResultOptions());
        var result = SearchTranslator.Choose([(two, [], []), (one, [], [])], FhirDefinitions.For(FhirVersion.R4), () => throw new InvalidOperationException());
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Equal("unknown-code", Assert.Single(result.Messages).Code);
    }

    [Theory]
    [InlineData("patients named “Le Fay” and gendr male", "gendr")]
    [InlineData("“diabetic” patients", "“diabetic”")]
    [InlineData("patients with gender maile", "maile")]
    [InlineData("patients named Le Fay", "Le Fay")]
    [InlineData("observations for patient Smith", "patient Smith")]
    [InlineData("observations with code headache", "code headache")]
    [InlineData("patients named ‘Le Fay", "‘Le Fay")]
    public void Message_spans_point_at_the_original_text(string text, string expected)
    {
        var message = Assert.Single(Translate(text).Messages, m => m.Code != "other-links");
        Assert.Equal(expected, At(text, message));
    }

    [Theory]
    [InlineData("patients named \"Le Fay")]
    [InlineData("patients named “Le Fay")]
    public void An_unclosed_curly_quote_is_at_the_opening_quote(string text) =>
        Assert.Equal(15, FailedWith(text, "unclosed-quote").Start);

    [Fact]
    public void Repeated_words_return_quickly() =>
        Quick(string.Join(' ', Enumerable.Repeat("patients", 10_000)));

    [Fact]
    public void Many_opening_brackets_return_quickly() => Quick(new string('(', 10_000));

    [Fact]
    public void Many_and_clauses_return_quickly() =>
        Quick("patients with gender male" + string.Concat(Enumerable.Repeat(" and family Smith", 5_000)));

    [Fact]
    public void Too_much_work_is_too_complex()
    {
        var text = "patients named Smith" + string.Concat(Enumerable.Repeat(" and named Smith", 20_000));
        var message = FailedWith(text, "too-complex");
        Assert.Equal((0, 0), (message.Start, message.Length));
    }

    [Fact]
    public void A_translator_can_be_used_from_several_threads()
    {
        var translator = new SearchTranslator(FhirVersion.R4);
        string[] texts = ["patients named Smith", "observations with code LOINC 1234-5", "encounters with status in progress", "pateints"];
        var expected = texts.Select(t => translator.Translate(t).Query?.Readable).ToArray();
        Parallel.For(0, 400, i =>
        {
            var text = texts[i % texts.Length];
            Assert.Equal(expected[i % texts.Length], translator.Translate(text).Query?.Readable);
        });
    }

    private static void Quick(string text)
    {
        var watch = Stopwatch.StartNew();
        var result = Translate(text);
        watch.Stop();
        Assert.NotEqual(Outcome.Ambiguous, result.Outcome);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }

    private static string Replace(string text, Message message) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[0], text.AsSpan(message.Start + message.Length));
}
