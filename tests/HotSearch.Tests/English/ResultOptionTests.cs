namespace HotSearch.Tests.English;

// Result options: sorting, page size, summary, elements, totals, contained resources and format. The clock is
// 2026-12-15T09:00Z, in UTC.
public class ResultOptionTests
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
    [InlineData("observations newest first", "Observation?_sort=-date")]
    [InlineData("observations sorted by status then date descending then category", "Observation?_sort=status,-date,category")]
    [InlineData("observations by relevance", "Observation?_sort=_score")]
    [InlineData("patients 10 per page", "Patient?_count=10")]
    [InlineData("first 10 patients", "Patient?_count=10")]
    [InlineData("how many patients", "Patient?_summary=count")]
    [InlineData("patients, summary only", "Patient?_summary=true")]
    [InlineData("patients, narrative only", "Patient?_summary=text")]
    [InlineData("patients without narrative", "Patient?_summary=data")]
    [InlineData("patients, only identifier, active and link", "Patient?_elements=identifier,active,link")]
    [InlineData("patients with an exact total", "Patient?_total=accurate")]
    [InlineData("patients with an estimated total", "Patient?_total=estimate")]
    [InlineData("patients with no total", "Patient?_total=none")]
    [InlineData("medications including contained resources", "Medication?_contained=both")]
    [InlineData("medications, only contained resources", "Medication?_contained=true")]
    [InlineData(
        "medications, only contained resources, returning the contained resource",
        "Medication?_contained=true&_containedType=contained")]
    [InlineData("patients as XML", "Patient?_format=xml")]
    [InlineData("patients as JSON, indented", "Patient?_format=json&_pretty=true")]
    [InlineData("patients, only birth date", "Patient?_elements=birthDate")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Newest_first_with_several_dates_is_ambiguous() =>
        Assert.Equal(
            ["Condition?_sort=-abatement-date", "Condition?_sort=-onset-date", "Condition?_sort=-recorded-date"],
            Readings("conditions newest first"));

    // R116: on MedicationRequest, date is when to take the medicine, so it is not the default date.
    [Theory]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.Stu3)]
    public void Medication_requests_newest_first_is_ambiguous(FhirVersion version)
    {
        var result = For(version).Translate("medication requests newest first");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(
            ["MedicationRequest?_sort=-authoredon", "MedicationRequest?_sort=-date"],
            result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void First_has_a_note_that_it_is_a_page_size()
    {
        const string Text = "first 10 patients";
        var note = Assert.Single(Success(Text).Messages);
        Assert.Equal(("page-size-not-limit", Severity.Note), (note.Code, note.Severity));
        Assert.Equal("first 10", At(Text, note));
        Assert.Empty(Success("patients 10 per page").Messages);
    }

    [Fact]
    public void An_unknown_element_is_an_error()
    {
        const string Text = "patients, only shoe size";
        Assert.Equal("shoe size", At(Text, FailedWith(Text, "unknown-element")));
    }

    [Fact]
    public void At_most_in_total_is_not_in_R4()
    {
        const string Text = "at most 500 patients in total";
        FailedWith(Text, "not-in-version");
        Assert.Equal("Patient?_maxresults=500", Query(Text, For(FhirVersion.R5)));
        Assert.Equal("Patient?_maxresults=500", Query("patients, at most 500 in total", For(FhirVersion.R5)));
        FailedWith("patients, at most 500 in total", "not-in-version");
    }

    // R75: an option with one value given twice.
    [Theory]
    [InlineData("first 10 patients, 20 per page")]
    [InlineData("patients 10 per page, 10 per page")]
    [InlineData("how many patients, summary only")]
    [InlineData("patients, summary only, without narrative")]
    [InlineData("patients with an exact total and no total")]
    [InlineData("patients as XML, as JSON")]
    [InlineData("observations newest first, sorted by status")]
    [InlineData("patients, only name, only gender")]
    [InlineData("medications including contained resources, only contained resources")]
    public void An_option_given_twice_is_an_error(string text) => FailedWith(text, "repeated-option");

    [Theory]
    [InlineData("patients named Smith, 10 per page", "Patient?name=Smith&_count=10")]
    [InlineData("patients 10 per page named Smith", "Patient?name=Smith&_count=10")]
    [InlineData("patients with gender male or female, sorted by birth date", "Patient?gender=male,female&_sort=birthdate")]
    [InlineData("patients whose gender is not male, 5 per page", "Patient?gender:not=male&_count=5")]
    [InlineData("observations with value over 5 mg, newest first", "Observation?value-quantity=gt5||mg&_sort=-date")]
    [InlineData("observations after 2020 newest first", "Observation?date=gt2020&_sort=-date")]
    [InlineData("show me the first 10 patients named Smith", "Patient?name=Smith&_count=10")]
    [InlineData("find the first 5 observations, oldest first", "Observation?_sort=date&_count=5")]
    [InlineData("how many observations with code 1234-5", "Observation?code=1234-5&_summary=count")]
    [InlineData("patients as JSON, indented, 20 per page", "Patient?_count=20&_format=json&_pretty=true")]
    public void Options_mix_with_clauses(string english, string query) => Assert.Equal(query, Query(english));

    // R80: sorting.
    [Theory]
    [InlineData("observations oldest first", "Observation?_sort=date")]
    [InlineData("observations latest first", "Observation?_sort=-date")]
    [InlineData("observations, most recent first", "Observation?_sort=-date")]
    [InlineData("observations earliest first", "Observation?_sort=date")]
    [InlineData("observations sorted by date newest first", "Observation?_sort=-date")]
    [InlineData("observations sorted by date, oldest first", "Observation?_sort=date")]
    [InlineData("observations sorted by date", "Observation?_sort=date")]
    [InlineData("observations sorted by date ascending", "Observation?_sort=date")]
    [InlineData("observations ordered by code", "Observation?_sort=code")]
    [InlineData("patients sorted by birth date descending", "Patient?_sort=-birthdate")]
    [InlineData("patients sorted by family name then given name", "Patient?_sort=family,given")]
    [InlineData("patients sort by DOB", "Patient?_sort=birthdate")]
    [InlineData("patients last updated first", "Patient?_sort=-_lastUpdated")]
    [InlineData("patients most recently updated first", "Patient?_sort=-_lastUpdated")]
    [InlineData("patients sorted by last updated", "Patient?_sort=_lastUpdated")]
    [InlineData("organizations sorted by name", "Organization?_sort=name")]
    [InlineData("patients sorted by relevance", "Patient?_sort=_score")]
    [InlineData("patients sorted by id", "Patient?_sort=_id")]
    public void Sorts(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Newest_first_names_the_date_when_the_type_has_others()
    {
        const string Text = "observations newest first";
        var note = Assert.Single(Success(Text).Messages);
        Assert.Equal(("sort-date", Severity.Note), (note.Code, note.Severity));
        Assert.Equal("newest first", At(Text, note));
        Assert.Contains("value-date", note.Text, StringComparison.Ordinal);
        Assert.Empty(Success("medication dispenses sorted by whenhandedover").Messages);
    }

    [Fact]
    public void Newest_first_with_one_date_has_no_note() =>
        Assert.Empty(Success("value sets newest first").Messages);

    [Fact]
    public void Patients_newest_first_is_ambiguous() =>
        Assert.Equal(["Patient?_sort=-birthdate", "Patient?_sort=-death-date"], Readings("patients newest first"));

    [Fact]
    public void Newest_first_never_uses_last_updated_without_updated()
    {
        const string Text = "organizations newest first";
        var error = FailedWith(Text, "unknown-parameter");
        Assert.Equal("newest first", At(Text, error));
        Assert.Equal("last updated first", error.Suggestions[0]);
        Assert.Equal("Organization?_sort=-_lastUpdated", Query(Replace(Text, error)));
    }

    [Theory]
    [InlineData("locations sorted by near", "near")]
    [InlineData("observations sorted by code value quantity", "code value quantity")]
    [InlineData("patients sorted by _has", "_has")]
    public void A_key_that_cannot_be_sorted_is_an_error(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "cannot-sort")));

    [Fact]
    public void Sort_by_an_unknown_name_suggests_names()
    {
        const string Text = "patients sorted by brithdate";
        var error = FailedWith(Text, "unknown-parameter");
        Assert.Equal("brithdate", At(Text, error));
        Assert.Contains("birthdate", error.Suggestions);
    }

    [Fact]
    public void Newest_first_on_a_key_that_is_not_a_date_is_an_error() =>
        FailedWith("observations sorted by status newest first", "bad-value");

    [Fact]
    public void Sort_by_relevance_is_in_every_version()
    {
        Assert.Equal("Observation?_sort=_score", Query("observations by relevance", For(FhirVersion.Stu3)));
        Assert.Equal("Observation?_sort=_score", Query("observations by relevance", For(FhirVersion.R5)));
    }

    // R81: page size.
    [Theory]
    [InlineData("patients, first 10", "Patient?_count=10")]
    [InlineData("the first 10 patients", "Patient?_count=10")]
    [InlineData("patients, 25 results per page", "Patient?_count=25")]
    [InlineData("patients, page size 25", "Patient?_count=25")]
    [InlineData("patients in pages of 25", "Patient?_count=25")]
    public void Page_sizes(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("patients 0 per page")]
    [InlineData("patients -5 per page")]
    [InlineData("patients 2.5 per page")]
    [InlineData("first 0 patients")]
    [InlineData("first 1.5 patients")]
    public void A_page_size_must_be_a_whole_number_over_zero(string text) => FailedWith(text, "bad-option-value");

    [Fact]
    public void Last_is_an_error_that_suggests_first_newest_first()
    {
        const string Text = "last 10 observations";
        var error = FailedWith(Text, "bad-option-value");
        Assert.Equal("first 10 observations newest first", error.Suggestions[0]);
        Assert.Equal("Observation?_sort=-date&_count=10", Query(Replace(Text, error)));
    }

    // R82: only.
    [Theory]
    [InlineData("patients, only name", "Patient?_elements=name")]
    [InlineData("patients, returning only name and birth date", "Patient?_elements=name,birthDate")]
    [InlineData("patients showing only identifier and name", "Patient?_elements=identifier,name")]
    [InlineData("patients, only birthDate", "Patient?_elements=birthDate")]
    [InlineData("patients, only birthdate", "Patient?_elements=birthDate")]
    [InlineData("patients, only general practitioner", "Patient?_elements=generalPractitioner")]
    [InlineData("patients, only managing-organization", "Patient?_elements=managingOrganization")]
    [InlineData("patients, only the name and the gender", "Patient?_elements=name,gender")]
    [InlineData("patients, only name, gender and address, 10 per page", "Patient?_count=10&_elements=name,gender,address")]
    [InlineData("patients, returning only active", "Patient?_elements=active")]
    public void Only_gives_elements(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Only_and_a_word_that_is_not_an_element_is_an_error()
    {
        const string Text = "patients, only name Smith";
        Assert.Equal(Outcome.Failed, Translate(Text).Outcome);
    }

    [Fact]
    public void Only_and_a_boolean_parameter_is_ambiguous() =>
        Assert.Equal(["Patient?_elements=active", "Patient?active=true"], Readings("patients, only active"));

    [Fact]
    public void Only_and_a_code_suggests_a_parameter()
    {
        const string Text = "patients, only female";
        var error = FailedWith(Text, "unknown-element");
        Assert.Equal("only female", At(Text, error));
        Assert.Equal("with gender female", error.Suggestions[0]);
        Assert.Equal("Patient?gender=female", Query(Replace(Text, error)));
    }

    [Fact]
    public void An_unknown_element_suggests_elements()
    {
        const string Text = "patients, only brithDate";
        Assert.Contains("birthDate", FailedWith(Text, "unknown-element").Suggestions);
    }

    // R115: in an "only" list, "and", a comma or "then" and a word that is also an element never start a condition.
    [Fact]
    public void Only_and_an_element_with_a_value_is_an_error_that_suggests_with()
    {
        const string Text = "patients, only name and gender male";
        var error = FailedWith(Text, "condition-in-list");
        Assert.Equal("only name, with gender male", error.Suggestions[0]);
        Assert.Equal("Patient?gender=male&_elements=name", Query(Replace(Text, error)));
    }

    [Theory]
    [InlineData("observations, only code and status final")]
    [InlineData("patients, only name and identifier 123")]
    [InlineData("patients, only name, gender male")]
    [InlineData("patients, only name, then gender male")]
    [InlineData("patients, only name then gender male")]
    [InlineData("patients sorted by birthdate and gender male")]
    [InlineData("observations sorted by date and status final")]
    [InlineData("observations sorted by date, status final")]
    [InlineData("observations sorted by date then status final")]
    public void A_list_item_with_a_value_is_an_error(string text) => FailedWith(text, "condition-in-list");

    [Fact]
    public void A_sort_key_with_a_value_suggests_with()
    {
        const string Text = "observations sorted by date and status final";
        var error = FailedWith(Text, "condition-in-list");
        Assert.Equal("sorted by date, with status final", error.Suggestions[0]);
        Assert.Equal("Observation?status=final&_sort=date", Query(Replace(Text, error)));
    }

    // R127: a word after "and" or a comma that can be a list item and start a condition keeps both readings.
    [Theory]
    [InlineData("observations sorted by status and date after 2024", "Observation?date=gt2024&_sort=status", "Observation?date=gt2024&_sort=status,date")]
    [InlineData("observations sorted by status, date after 2024", "Observation?date=gt2024&_sort=status", "Observation?date=gt2024&_sort=status,date")]
    [InlineData("encounters sorted by status and date after 2024", "Encounter?date=gt2024&_sort=status", "Encounter?date=gt2024&_sort=status,date")]
    public void A_list_item_that_can_start_a_condition_keeps_both_readings(string text, string condition, string item) =>
        Assert.Equal([condition, item], Readings(text));

    [Fact]
    public void Only_and_an_element_that_can_start_a_condition_keeps_both_readings() =>
        Assert.Contains("Patient?birthdate=gt1980&_elements=name", Readings("patients, only name and birth date after 1980"));

    [Theory]
    [InlineData("patients, only name and gender", "Patient?_elements=name,gender")]
    [InlineData("observations, only status", "Observation?_elements=status")]
    [InlineData("observations sorted by date and status", "Observation?_sort=date,status")]
    public void A_list_item_with_no_value_stays_in_the_list(string english, string query) => Assert.Equal(query, Query(english));

    // R83: look-alikes.
    [Theory]
    [InlineData("patients without narrative", "Patient?_summary=data")]
    [InlineData("patients without a gender", "Patient?gender:missing=true")]
    [InlineData("patients with no total", "Patient?_total=none")]
    [InlineData("patients without a total", "Patient?_total=none")]
    [InlineData("patients as turtle", "Patient?_format=ttl")]
    public void Look_alikes(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void As_is_only_a_format_before_a_format_name() =>
        Assert.Equal(Outcome.Failed, Translate("patients as shoes").Outcome);

    [Theory]
    [InlineData("medications returning the contained resource")]
    [InlineData("medications returning the container")]
    public void Contained_type_alone_is_an_error(string text) => FailedWith(text, "bad-option-value");

    [Theory]
    [InlineData("medications including contained resources, returning the container", "Medication?_contained=both&_containedType=container")]
    [InlineData("medications with contained resources", "Medication?_contained=both")]
    public void Contained(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void How_many_with_include_and_sort()
    {
        Assert.Equal("Patient?_revinclude=Encounter:patient&_summary=count", Query("how many patients including their encounters"));
        Assert.Equal("Patient?_summary=count", Query("count of patients"));
        Assert.Equal("Patient?_summary=count", Query("the number of patients"));
    }

    // Names that are also option words.
    [Theory]
    [InlineData("patients named First", "Patient?name=First")]
    [InlineData("patients named Only", "Patient?name=Only")]
    [InlineData("patients named Page", "Patient?name=Page")]
    [InlineData("patients named Newest", "Patient?name=Newest")]
    [InlineData("patients named Summary", "Patient?name=Summary")]
    [InlineData("patients named \"first\"", "Patient?name=first")]
    [InlineData("patients named First, newest first", "Patient?name=First&_sort=-birthdate")]
    public void Names_that_are_option_words(string english, string query)
    {
        var result = Translate(english);
        Assert.Contains(query, result.Readings.Select(r => r.Query.Readable));
    }

    [Theory]
    [InlineData("patients named Smith newest")]
    [InlineData("patients named Smith sorted")]
    [InlineData("patients named Smith only")]
    public void Option_words_do_not_get_the_quote_suggestion(string text)
    {
        var result = Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.DoesNotContain(result.Messages, m => m.Suggestions.Any(s => s.StartsWith("\"Smith", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("patients sorted by")]
    [InlineData("patients newest")]
    [InlineData("patients 10 per")]
    [InlineData("first patients")]
    [InlineData("first ten patients")]
    [InlineData("how many")]
    [InlineData("how many patients, sorted by name then")]
    [InlineData("patients, only")]
    [InlineData("patients as")]
    [InlineData("patients with an exact")]
    [InlineData("at most 500")]
    public void Incomplete_options_fail(string text) => Assert.Equal(Outcome.Failed, Translate(text).Outcome);

    // Found by trying phrases.
    [Theory]
    [InlineData("count of the patients", "Patient?_summary=count")]
    [InlineData("show me how many patients", "Patient?_summary=count")]
    [InlineData("patients sorted by the birth date", "Patient?_sort=birthdate")]
    [InlineData("patients sorted by gender, family", "Patient?_sort=gender,family")]
    [InlineData("patients sorted by birth date, newest first", "Patient?_sort=-birthdate")]
    [InlineData("observations sorted by date newest first then status", "Observation?_sort=-date,status")]
    [InlineData("observations sorted by value quantity highest first", "Observation?_sort=-value-quantity")]
    [InlineData("patients sorted by relevance descending", "Patient?_sort=-_score")]
    [InlineData("patients, first name Smith", "Patient?given=Smith")]
    [InlineData("patients, last name Smith", "Patient?family=Smith")]
    [InlineData("patients, only name, gender, name", "Patient?_elements=name,gender")]
    [InlineData("patients, only identifiers", "Patient?_elements=identifier")]
    [InlineData("patients, text only", "Patient?_summary=text")]
    [InlineData("patients with exact total", "Patient?_total=accurate")]
    [InlineData("patients, no total", "Patient?_total=none")]
    [InlineData("patients as indented JSON", "Patient?_format=json&_pretty=true")]
    [InlineData("patients, pretty printed", "Patient?_pretty=true")]
    public void More_phrases(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("medications, only contained", "Medication?_contained=true", "Medication?_elements=contained")]
    [InlineData("patients, only text", "Patient?_elements=text", "Patient?_summary=text")]
    [InlineData("patients, only deceased", "Patient?_elements=deceased", "Patient?deceased=true")]
    public void Only_and_a_word_that_is_also_an_option_or_a_flag_is_ambiguous(string text, string first, string second) =>
        Assert.Equal([first, second], Readings(text));

    [Fact]
    public void A_date_word_alone_suggests_first()
    {
        const string Text = "patients named Smith newest";
        var error = FailedWith(Text, "unknown-word");
        Assert.Equal("newest", At(Text, error));
        Assert.Equal("newest first", error.Suggestions[0]);
    }

    [Fact]
    public void Then_at_the_end_of_a_sort_asks_for_the_next_key()
    {
        const string Text = "patients sorted by birthdate then";
        Assert.Contains("sort key", FailedWith(Text, "incomplete").Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("observations sorted by value", "value")]
    [InlineData("observations sorted by date then date", "date")]
    public void Keys_that_cannot_be_used(string text, string at)
    {
        var result = Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Equal(at, At(text, Assert.Single(result.Messages)));
    }

    [Fact]
    public void A_page_size_that_is_too_big_is_an_error() =>
        FailedWith("patients, 1000000000000 per page", "bad-option-value");

    [Fact]
    public void Limits_in_R5()
    {
        var r5 = For(FhirVersion.R5);
        Assert.Equal("Patient?_count=10&_maxresults=500", Query("at most 500 patients in total, 10 per page", r5));
        Assert.Equal("Observation?value-quantity=gt5&_maxresults=500", Query("observations with value over 5, at most 500 in total", r5));
        Assert.Equal(Outcome.Failed, Translate("patients, at most 500 in total, at most 20 in total", r5).Outcome);
    }

    [Theory]
    [InlineData("patients named Smith or First", "First")]
    [InlineData("patients named Smith or Page", "Page")]
    [InlineData("patients named Smith, Jones or Only", "Only")]
    public void An_option_word_in_a_list_suggests_quotes(string text, string word)
    {
        var error = FailedWith(text, "missing-value");
        Assert.Equal(word, At(text, error));
        Assert.Equal($"\"{word}\"", error.Suggestions[0]);
        Assert.Equal(Outcome.Success, Translate(Replace(text, error)).Outcome);
    }

    [Theory]
    [InlineData("patients, named Smith", "Patient?name=Smith")]
    [InlineData("patients, 10 per page", "Patient?_count=10")]
    public void A_comma_can_follow_the_subject(string english, string query) => Assert.Equal(query, Query(english));
    // Result options on several types, everything and compartments (Task 11).
    [Theory]
    [InlineData("observations, procedures and encounters, newest first", "?_type=Observation,Procedure,Encounter&_sort=-date")]
    [InlineData("observations and procedures newest first", "?_type=Observation,Procedure&_sort=-date")]
    [InlineData("observations and conditions last updated first", "?_type=Observation,Condition&_sort=-_lastUpdated")]
    [InlineData("observations and conditions, first 10", "?_type=Observation,Condition&_count=10")]
    [InlineData("observations and conditions, only code and subject", "?_type=Observation,Condition&_elements=code,subject")]
    [InlineData("how many observations and conditions", "?_type=Observation,Condition&_summary=count")]
    [InlineData("first 10 patients and practitioners", "?_type=Patient,Practitioner&_count=10")]
    [InlineData("first 10 final observations", "Observation?status=final&_count=10")]
    [InlineData("how many final observations", "Observation?status=final&_summary=count")]
    [InlineData("everything updated since 2024, last updated first", "?_lastUpdated=ge2024&_sort=-_lastUpdated")]
    [InlineData("everything in the record of patient 23, first 10", "Patient/23/*?_count=10")]
    [InlineData("everything, only id", "?_elements=id")]
    [InlineData("observations in the record of patient 23, oldest first", "Patient/23/Observation?_sort=date")]
    [InlineData("observations, newest first", "Observation?_sort=-date")]
    [InlineData("final observations newest first", "Observation?status=final&_sort=-date")]
    [InlineData("only final observations", "Observation?status=final")]
    [InlineData("observations last updated after 2024", "Observation?_lastUpdated=gt2024")]
    [InlineData("observations newest first, raw \"foo=bar\"", "Observation?foo=bar&_sort=-date")]
    [InlineData("observations, first 10, raw \"foo=bar\"", "Observation?foo=bar&_count=10")]
    public void Options_with_scopes(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Newest_first_on_types_with_no_shared_default_date_names_the_search()
    {
        const string Text = "observations and conditions newest first";
        var error = FailedWith(Text, "unknown-parameter");
        Assert.StartsWith("A search of Condition and Observation", error.Text, StringComparison.Ordinal);
        Assert.Equal("?_type=Observation,Condition&_sort=-_lastUpdated", Query(Replace(Text, error)));
        var everything = FailedWith("everything updated since 2024, newest first", "unknown-parameter");
        Assert.StartsWith("A search of all types", everything.Text, StringComparison.Ordinal);
        Assert.Contains("Procedure", FailedWith("observations, conditions and procedures, newest first", "unknown-parameter").Text, StringComparison.Ordinal);
    }

    // R116 with several types: MedicationRequest has two default dates, so date alone is not the date of every type.
    [Theory]
    [InlineData("observations and medication requests newest first")]
    [InlineData("medication requests and procedures newest first")]
    [InlineData("observations and medication requests after 2024")]
    public void A_date_that_one_type_reads_two_ways_is_not_shared(string text) => FailedWith(text, "unknown-parameter");

    [Fact]
    public void Only_gives_elements_that_every_type_has() =>
        FailedWith("observations and conditions, only value", "unknown-element");

    [Fact]
    public void Sorted_by_date_then_last_updated_after_is_not_a_sort_alone()
    {
        var readings = Readings("observations sorted by date, last updated after 2024");
        Assert.Contains("Observation?_lastUpdated=gt2024&_sort=date", readings);
    }

    // R112: a raw result option is refused; its suggestion is the English phrase, which translates.
    [Theory]
    [InlineData("_count=10")]
    [InlineData("_sort=-date")]
    [InlineData("_sort=status,-date")]
    [InlineData("_sort=_lastUpdated")]
    [InlineData("_elements=code,status")]
    [InlineData("_summary=true")]
    [InlineData("_summary=text")]
    [InlineData("_summary=data")]
    [InlineData("_summary=count")]
    [InlineData("_total=none")]
    [InlineData("_total=accurate")]
    [InlineData("_total=estimate")]
    [InlineData("_contained=true")]
    [InlineData("_contained=both")]
    [InlineData("_format=json")]
    [InlineData("_format=xml")]
    [InlineData("_pretty=true")]
    [InlineData("_include=Observation:patient")]
    [InlineData("_include=Observation:subject:Patient")]
    [InlineData("_revinclude=Provenance:target")]
    [InlineData("_include=Observation:performer:Organization")]
    [InlineData("_sort=_score")]
    public void A_raw_result_option_suggests_the_english(string parameter)
    {
        foreach (var text in new[] { $"observations raw \"{parameter}\"", $"observations raw {parameter}", $"observations, raw \"{parameter}\"" })
        {
            var error = FailedWith(text, "bad-raw");
            var english = Replace(text, error);
            Assert.DoesNotContain("raw", english, StringComparison.Ordinal);
            Assert.Contains(parameter, Query(english), StringComparison.Ordinal);
        }
    }

    // A raw option that is not valid has no suggestion.
    [Theory]
    [InlineData("observations raw \"_include=Observation:subject:Medication\"")]
    [InlineData("observations raw \"_count=0\"")]
    [InlineData("observations raw \"_sort:desc=code\"")]
    public void A_raw_option_that_is_not_valid_has_no_suggestion(string text)
    {
        var error = FailedWith(text, "bad-raw");
        Assert.Empty(error.Suggestions);
        Assert.DoesNotContain("Write", error.Text, StringComparison.Ordinal);
    }

    // A raw include whose source is not the one type searched, or an option whose English would read as something else, is
    // read as it is (R157).
    [Theory]
    [InlineData("conditions raw \"_include=Observation:patient\"", "Condition?_include=Observation:patient")]
    [InlineData("observations and conditions raw \"_include=Observation:patient\"", "?_type=Observation,Condition&_include=Observation:patient")]
    [InlineData("observations raw \"_include=Observation:nonsense\"", "Observation?_include=Observation:nonsense")]
    [InlineData("patients raw \"_revinclude=Observation:has-member\"", "Patient?_revinclude=Observation:has-member")]
    [InlineData("observations raw \"_sort=relevance\"", "Observation?_sort=relevance")]
    [InlineData("observations raw \"_sort=nonsense\"", "Observation?_sort=nonsense")]
    [InlineData("observations raw \"_sort=code,relevance\"", "Observation?_sort=code,relevance")]
    public void A_raw_option_with_no_english_of_the_same_meaning_is_read(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_raw_include_names_a_type_with_an() =>
        Assert.Contains("if it is an organization", FailedWith("observations raw \"_include=Observation:performer:Organization\"", "bad-raw").Text, StringComparison.Ordinal);

    // R169: a date with no name straight after a sort key that is a date, not the main one, can be about either.
    [Theory]
    [InlineData(
        "observations sorted by last updated after 2024",
        "Observation?_lastUpdated=gt2024&_sort=_lastUpdated",
        "Observation?date=gt2024&_sort=_lastUpdated")]
    [InlineData(
        "observations sorted by code then last updated after 2024",
        "Observation?_lastUpdated=gt2024&_sort=code,_lastUpdated",
        "Observation?date=gt2024&_sort=code,_lastUpdated")]
    [InlineData(
        "diagnostic reports sorted by issued after 2024",
        "DiagnosticReport?date=gt2024&_sort=issued",
        "DiagnosticReport?issued=gt2024&_sort=issued")]
    [InlineData(
        "observations sorted by last updated in 2024",
        "Observation?_lastUpdated=2024&_sort=_lastUpdated",
        "Observation?date=2024&_sort=_lastUpdated")]
    [InlineData(
        "diagnostic reports, only issued after 2024",
        "DiagnosticReport?date=gt2024&_elements=issued",
        "DiagnosticReport?issued=gt2024&_elements=issued")]
    public void A_date_after_a_sort_key_that_is_a_date_is_ambiguous(string text, string first, string second) =>
        Assert.Equal([first, second], Readings(text));

    // The key is the main date, the type has none, a direction ends the key, or a comma does: one reading.
    [Theory]
    [InlineData("observations sorted by date after 2024", "Observation?date=gt2024&_sort=date")]
    [InlineData("conditions sorted by onset date after 2024", "Condition?onset-date=gt2024&_sort=onset-date")]
    [InlineData("patients sorted by birthdate after 2000", "Patient?birthdate=gt2000&_sort=birthdate")]
    [InlineData("medication requests sorted by authoredon after 2024", "MedicationRequest?authoredon=gt2024&_sort=authoredon")]
    [InlineData("diagnostic reports sorted by issued descending after 2024", "DiagnosticReport?date=gt2024&_sort=-issued")]
    [InlineData("diagnostic reports sorted by issued newest first after 2024", "DiagnosticReport?date=gt2024&_sort=-issued")]
    [InlineData("diagnostic reports newest first after 2024", "DiagnosticReport?date=gt2024&_sort=-date")]
    [InlineData("observations sorted by last updated, after 2024", "Observation?date=gt2024&_sort=_lastUpdated")]
    [InlineData("observations, only effective after 2024", "Observation?date=gt2024&_elements=effective")]
    public void A_date_after_a_sort_key_has_one_reading_when_both_are_the_same(string text, string query) =>
        Assert.Equal(query, Query(text));

    // R175: a date straight after an element of "only" that no parameter searches, such as Observation.issued, is an
    // error; the suggestion names the main date.
    [Theory]
    [InlineData("observations, only issued after 2024", "observations, only issued, with date after 2024", "Observation?date=gt2024&_elements=issued")]
    [InlineData(
        "observations, only code and issued after 2024",
        "observations, only code and issued, with date after 2024",
        "Observation?date=gt2024&_elements=code,issued")]
    [InlineData("observations, only issued in 2024", "observations, only issued, with date in 2024", "Observation?date=2024&_elements=issued")]
    public void A_date_after_an_element_that_cannot_be_searched_is_an_error(string text, string fixedText, string query)
    {
        var error = FailedWith(text, "condition-in-list");
        Assert.Contains("cannot be searched by date", error.Text, StringComparison.Ordinal);
        Assert.Equal(fixedText, Replace(text, error));
        Assert.Equal(query, Query(fixedText));
    }

    [Fact]
    public void A_date_after_an_element_that_cannot_be_searched_on_a_type_with_no_main_date_has_no_suggestion() =>
        Assert.Empty(FailedWith("conditions, only note after 2024", "condition-in-list").Suggestions);

    // A code is no date, and a comma ends the list.
    [Theory]
    [InlineData("observations, only code after 2024", "Observation?date=gt2024&_elements=code")]
    [InlineData("observations, only issued, after 2024", "Observation?date=gt2024&_elements=issued")]
    public void A_date_after_an_element_that_is_no_date_uses_the_main_date(string text, string query) =>
        Assert.Equal(query, Query(text));

    // The elements of every resource, such as text, hold no date.
    [Fact]
    public void A_date_after_text_keeps_both_readings_of_only_text() =>
        Assert.Equal(["Encounter?date=gt2024&_elements=text", "Encounter?date=gt2024&_summary=text"], Readings("encounters, only text after 2024"));
}
