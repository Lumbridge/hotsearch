namespace HotSearch.Tests.English;

// Includes: "including their encounters", "including the patient", "then including ...". The clock is 2026-12-15T09:00Z.
public class IncludeTests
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
    [InlineData("patients including their encounters", "Patient?_revinclude=Encounter:patient")]
    [InlineData("medication requests including the patient", "MedicationRequest?_include=MedicationRequest:patient")]
    [InlineData("medication requests including their provenances via target", "MedicationRequest?_revinclude=Provenance:target")]
    [InlineData(
        "medication dispenses including the prescription, then including its intended performer",
        "MedicationDispense?_include=MedicationDispense:prescription&_include:iterate=MedicationRequest:intended-performer")]
    [InlineData("observations including the subject if it is a patient", "Observation?_include=Observation:subject:Patient")]
    [InlineData("observations including everything they refer to", "Observation?_include=Observation:*")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void An_include_that_links_both_ways_is_ambiguous() =>
        Assert.Equal(
            ["Condition?_include=Condition:encounter", "Condition?_revinclude=Encounter:diagnosis", "Condition?_revinclude=Encounter:reason-reference"],
            Readings("conditions including their encounters"));

    // R76: a singular word that is a reference parameter of the subject names that parameter.
    [Theory]
    [InlineData("conditions including the encounter", "Condition?_include=Condition:encounter")]
    [InlineData("conditions including its encounter", "Condition?_include=Condition:encounter")]
    [InlineData("observations including the performer", "Observation?_include=Observation:performer")]
    [InlineData("observations including their performers", "Observation?_include=Observation:performer")]
    [InlineData("patients including their GP", "Patient?_include=Patient:general-practitioner")]
    [InlineData("patients including the general practitioner", "Patient?_include=Patient:general-practitioner")]
    [InlineData("medication requests including the intended-performer", "MedicationRequest?_include=MedicationRequest:intended-performer")]
    [InlineData("observations including the patient", "Observation?_include=Observation:patient")]
    public void A_singular_name_of_a_reference_parameter_names_it(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("observations including their patients", "Observation?_include=Observation:patient")]
    [InlineData("observations including the practitioner", "Observation?_include=Observation:performer:Practitioner")]
    [InlineData("medication dispenses including the medication request", "MedicationDispense?_include=MedicationDispense:prescription")]
    public void A_type_name_uses_the_link_rules(string english, string query) => Assert.Equal(query, Query(english));

    // R114: "then including" starts from everything the include before it brought in, all its nouns together.
    [Theory]
    [InlineData(
        "observations including the patient and the encounter, then including their organizations",
        "Observation?_include=Observation:patient&_include=Observation:encounter&_include:iterate=Encounter:service-provider&_include:iterate=Patient:organization")]
    [InlineData(
        "encounters including the patient and the practitioner, then including its organization",
        "Encounter?_include=Encounter:patient&_include=Encounter:practitioner&_include:iterate=Patient:organization")]
    [InlineData(
        "patients including their encounters and their conditions, then including the participant",
        "Patient?_revinclude=Encounter:patient&_revinclude=Condition:patient&_include:iterate=Encounter:participant")]
    public void Then_including_starts_from_every_noun_before_it(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Then_including_after_the_encounter_and_the_subject_keeps_the_encounter()
    {
        var query = Query("observations including the encounter and the subject, then including its organization");
        Assert.Contains("_include:iterate=Encounter:service-provider", query, StringComparison.Ordinal);
        Assert.Contains("_include:iterate=Patient:organization", query, StringComparison.Ordinal);
        Assert.Contains("_include:iterate=Device:organization", query, StringComparison.Ordinal);
    }

    [Fact]
    public void The_order_of_the_nouns_before_then_including_does_not_change_the_iterates()
    {
        static string Iterates(string query) => string.Join("&", query.Split('&').Where(p => p.Contains(":iterate", StringComparison.Ordinal)));
        Assert.Equal(
            Iterates(Query("observations including the patient and the encounter, then including their organizations")),
            Iterates(Query("observations including the encounter and the patient, then including their organizations")));
    }

    // R126: after "then", a link from an included type to itself gives further readings: one without it, and one with
    // each self link added to the links of the other types.
    private static List<string> IterateSets(string text) =>
        [.. Readings(text)
            .Select(q => string.Join("&", q.Split('?', '&').Where(p => p.Contains(":iterate", StringComparison.Ordinal)).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void A_self_link_after_then_gives_further_readings() =>
        Assert.Equal(
            [
                "_include:iterate=Device:location",
                "_include:iterate=Device:location&_include:iterate=Location:partof",
                "_include:iterate=Device:location&_revinclude:iterate=Location:partof",
            ],
            IterateSets("observations including the subject, then including their locations"));

    [Fact]
    public void A_self_link_after_then_is_kept_beside_the_links_of_other_types() =>
        Assert.Equal(
            [
                "_include:iterate=Organization:partof&_include:iterate=PractitionerRole:organization",
                "_include:iterate=PractitionerRole:organization",
                "_include:iterate=PractitionerRole:organization&_revinclude:iterate=Organization:partof",
            ],
            IterateSets("patients including the general practitioner, then including their organizations"));

    [Theory]
    [InlineData("observations including the subject, then including their patients", "Patient:link")]
    [InlineData("observations including the subject and the encounter, then including their encounters", "Encounter:part-of")]
    [InlineData("observations including the encounter and the patient, then including their encounters", "Encounter:part-of")]
    [InlineData("observations including the performer, then including their organizations", "Organization:partof")]
    [InlineData("observations including the performer, then including the organization", "Organization:partof")]
    [InlineData("observations including the performer, then including its organization", "Organization:partof")]
    public void A_self_link_after_then_makes_the_include_ambiguous(string text, string link)
    {
        var sets = IterateSets(text);
        Assert.Contains(sets, s => !s.Contains(link, StringComparison.Ordinal));
        Assert.Contains(sets, s => s.Contains("_include:iterate=" + link, StringComparison.Ordinal));
    }

    [Fact]
    public void A_noun_that_brings_in_almost_any_type_still_needs_a_type_before_then_including() =>
        FailedWith("observations including the encounter and the focus, then including its subject", "include-needs-type");

    // R94: a parameter filtered with resolve() is Patient refers only to a Patient.
    [Fact]
    public void A_patient_parameter_refers_only_to_a_patient()
    {
        var query = Query("observations including their patients and groups");
        Assert.DoesNotContain("Observation:patient:Group", query, StringComparison.Ordinal);
        Assert.Equal("Observation?_include=Observation:patient&_include=Observation:subject:Group", query);
        Assert.Equal(
            "Observation?_include=Observation:patient&_include:iterate=Patient:general-practitioner",
            Query("observations including the patient, then including its general practitioner"));
        Assert.Equal(Outcome.Failed, Translate("observations including the patient, then including its members").Outcome);
        FailedWith("observations including the patient if it is a group", "not-a-target");
    }

    // R115: in a list of includes, "and" and a word that is also an include go on with the list.
    [Fact]
    public void An_include_after_and_with_a_value_is_an_error_that_suggests_with()
    {
        const string Text = "observations including the encounter and patient 123";
        var error = FailedWith(Text, "condition-in-list");
        Assert.Equal("including the encounter, with patient 123", error.Suggestions[0]);
        Assert.Equal(Outcome.Success, Translate(Replace(Text, error)).Outcome);
        FailedWith("observations including the encounter, patient 123", "condition-in-list");
    }

    [Fact]
    public void A_word_that_cannot_be_included_after_and_starts_a_condition() =>
        Assert.Equal("Observation?status=final&_include=Observation:encounter", Query("observations including the encounter and status final"));

    [Fact]
    public void Left_out_links_are_named_in_a_note()
    {
        const string Text = "observations including their patients";
        var note = Assert.Single(Success(Text).Messages);
        Assert.Equal(("other-links", Severity.Note), (note.Code, note.Severity));
        Assert.Equal("their patients", At(Text, note));
        Assert.Contains("focus", note.Text, StringComparison.Ordinal);
        Assert.Contains("performer", note.Text, StringComparison.Ordinal);
        Assert.Equal(["their patients via focus", "their patients via performer"], note.Suggestions);
        Assert.Equal("Observation?_include=Observation:performer:Patient", Query(Replace(Text, note, 1)));
    }

    [Fact]
    public void A_named_parameter_has_no_note_of_other_links() =>
        Assert.Empty(Success("observations including the patient").Messages);

    [Fact]
    public void Their_and_the_mean_the_same() =>
        Assert.Equal(Readings("conditions including the encounters"), Readings("conditions including their encounters"));

    // R76, R54: via picks from every link, both directions, any-target ones too.
    [Theory]
    [InlineData("conditions including their encounters via diagnosis", "Condition?_revinclude=Encounter:diagnosis")]
    [InlineData("conditions including their encounters via reason reference", "Condition?_revinclude=Encounter:reason-reference")]
    [InlineData("conditions including their encounters via reason-reference", "Condition?_revinclude=Encounter:reason-reference")]
    [InlineData("conditions including their encounters via encounter", "Condition?_include=Condition:encounter")]
    [InlineData("conditions including their encounters via evidence detail", "Condition?_include=Condition:evidence-detail:Encounter")]
    [InlineData("observations including their practitioners via performer", "Observation?_include=Observation:performer:Practitioner")]
    public void Via_names_the_link(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Via_a_link_in_both_directions_gives_both() =>
        Assert.Equal(
            ["Location?_include=Location:partof", "Location?_revinclude=Location:partof"],
            Readings("locations including their locations via partof"));

    [Fact]
    public void Via_a_parameter_that_is_not_a_link_lists_the_links()
    {
        const string Text = "conditions including their encounters via subject";
        var error = FailedWith(Text, "no-link");
        Assert.Equal("subject", At(Text, error));
        Assert.Contains("diagnosis", error.Suggestions);
        Assert.Contains("encounter", error.Suggestions);
    }

    [Fact]
    public void Types_that_are_not_linked_are_an_error()
    {
        const string Text = "patients including their value sets";
        Assert.Equal("value sets", At(Text, FailedWith(Text, "no-link")));
    }

    // R77: the target type.
    [Theory]
    [InlineData("observations including the subject if it is a group", "Observation?_include=Observation:subject:Group")]
    [InlineData("conditions including the encounter if it is an encounter", "Condition?_include=Condition:encounter:Encounter")]
    [InlineData("observations including the performer if it is a practitioner", "Observation?_include=Observation:performer:Practitioner")]
    public void If_it_is_a_type_writes_the_type(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void If_it_is_a_type_that_is_not_a_target_is_an_error()
    {
        const string Text = "observations including the subject if it is a practitioner";
        Assert.Equal("practitioner", At(Text, FailedWith(Text, "not-a-target")));
    }

    [Fact]
    public void A_reverse_include_never_has_a_target_type() =>
        Assert.Equal("Patient?_revinclude=Encounter:patient", Query("patients including their encounters"));

    // R78: then including.
    [Theory]
    [InlineData(
        "medication dispenses including the prescription then including its intended performer",
        "MedicationDispense?_include=MedicationDispense:prescription&_include:iterate=MedicationRequest:intended-performer")]
    [InlineData(
        "medication dispenses including the prescription and then including the requester",
        "MedicationDispense?_include=MedicationDispense:prescription&_include:iterate=MedicationRequest:requester")]
    [InlineData(
        "patients including their encounters, then including their conditions via diagnosis",
        "Patient?_revinclude=Encounter:patient&_include:iterate=Encounter:diagnosis:Condition")]
    [InlineData(
        "observations including the subject if it is a patient, then including the general practitioner",
        "Observation?_include=Observation:subject:Patient&_include:iterate=Patient:general-practitioner")]
    public void Then_including_iterates_on_what_was_included(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Then_including_writes_one_iterate_for_each_type_that_has_the_link() =>
        Assert.Contains(
            "MedicationDispense?_include=MedicationDispense:performer&_include:iterate=Device:organization&_include:iterate=Patient:organization&_include:iterate=PractitionerRole:organization",
            Readings("medication dispenses including the performer, then including its organization"));

    [Fact]
    public void Then_including_after_an_include_of_almost_any_type_asks_for_the_type()
    {
        const string Text = "observations including the focus, then including its subject";
        var error = FailedWith(Text, "include-needs-type");
        Assert.Contains("if it is a", error.Text, StringComparison.Ordinal);
        FailedWith("observations including everything they refer to, then including its subject", "include-needs-type");
    }

    [Fact]
    public void Then_including_a_link_that_none_of_the_included_types_has_is_an_error() =>
        FailedWith("medication dispenses including the prescription, then including its specimen", "no-link");

    [Fact]
    public void Then_including_with_nothing_included_before_is_an_error() =>
        Assert.Equal(Outcome.Failed, Translate("patients named Smith, then including their encounters").Outcome);

    [Theory]
    [InlineData("locations including the partof repeatedly", "Location?_include:iterate=Location:partof")]
    [InlineData("encounters including the part of repeatedly", "Encounter?_include:iterate=Encounter:part-of")]
    public void Repeatedly_iterates_a_link_from_a_type_to_itself(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Repeatedly_on_a_link_to_another_type_is_an_error() =>
        FailedWith("observations including the performer repeatedly", "no-link");

    // R79: everything that refers to them is not in R4.
    [Fact]
    public void Everything_that_refers_to_them_is_not_in_R4()
    {
        const string Text = "observations including everything that refers to them";
        Assert.Equal("everything that refers to them", At(Text, FailedWith(Text, "not-in-version")));
        Assert.Equal("Observation?_revinclude=*", Query(Text, For(FhirVersion.R5)));
    }

    // R75: includes go anywhere a clause can, and belong to the subject.
    [Theory]
    [InlineData("conditions including the encounter with code X", "Condition?code=X&_include=Condition:encounter")]
    [InlineData("conditions with code X including the encounter", "Condition?code=X&_include=Condition:encounter")]
    [InlineData("conditions with code X or Y including the encounter", "Condition?code=X,Y&_include=Condition:encounter")]
    [InlineData("conditions including the encounter, newest first", "Condition?_include=Condition:encounter&_sort=-recorded-date")]
    [InlineData("conditions with recorded date after 2020 including the encounter and the patient",
        "Condition?recorded-date=gt2020&_include=Condition:encounter&_include=Condition:patient")]
    [InlineData("patients including their GP and including their organization",
        "Patient?_include=Patient:general-practitioner&_include=Patient:organization")]
    public void Includes_go_anywhere(string english, string query)
    {
        var result = Translate(english);
        Assert.Contains(query, result.Readings.Select(r => r.Query.Readable));
    }

    [Fact]
    public void Summary_text_cannot_be_used_with_an_include() =>
        Assert.Equal(Outcome.Failed, Translate("conditions including the encounter, narrative only").Outcome);

    [Fact]
    public void Including_contained_resources_is_not_an_include() =>
        Assert.Equal("Medication?_contained=both", Query("medications including contained resources"));

    [Theory]
    [InlineData("patients including")]
    [InlineData("patients including their")]
    [InlineData("observations including the subject if it is a")]
    [InlineData("observations including the subject if it is a shoe")]
    [InlineData("conditions including their encounters via")]
    [InlineData("patients including their shoes")]
    [InlineData("patients including the name")]
    [InlineData("patients including everything")]
    [InlineData("medication dispenses including the prescription, then")]
    [InlineData("medication dispenses including the prescription, then including")]
    public void Incomplete_or_wrong_includes_fail(string text) =>
        Assert.Equal(Outcome.Failed, Translate(text).Outcome);

    [Fact]
    public void A_parameter_that_is_not_a_reference_is_not_included()
    {
        const string Text = "patients including the name";
        var error = FailedWith(Text, "include-needs-reference");
        Assert.Equal("name", At(Text, error));
    }

    [Fact]
    public void A_misspelt_include_suggests_the_links()
    {
        const string Text = "patients including their encountres";
        var error = Assert.Single(Translate(Text).Messages);
        Assert.Contains("encounters", error.Suggestions);
    }

    [Theory]
    [InlineData("patients named Including", "Patient?name=Including")]
    [InlineData("patients named Then", "Patient?name=Then")]
    [InlineData("patients named \"including\"", "Patient?name=including")]
    public void Names_that_are_include_words_still_work(string english, string query) => Assert.Equal(query, Query(english));

    // Found by trying phrases.
    [Theory]
    [InlineData("observations including the specimen, the device and the encounter",
        "Observation?_include=Observation:specimen&_include=Observation:device&_include=Observation:encounter")]
    [InlineData("observations including the specimen and the specimen", "Observation?_include=Observation:specimen")]
    [InlineData("patients including their encounters including their encounters", "Patient?_revinclude=Encounter:patient")]
    [InlineData("observations including the subjects", "Observation?_include=Observation:subject")]
    [InlineData("patients including their GPs", "Patient?_include=Patient:general-practitioner")]
    [InlineData("diagnostic reports including the results, then including their performers",
        "DiagnosticReport?_include=DiagnosticReport:result&_include:iterate=Observation:performer")]
    [InlineData("observations including the has-member repeatedly", "Observation?_include:iterate=Observation:has-member")]
    [InlineData("observations including the patient as XML", "Observation?_include=Observation:patient&_format=xml")]
    public void More_phrases(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void After_then_a_parameter_name_is_a_type_name_only_for_types_without_that_parameter() =>
        Assert.Contains(
            "Observation?_include=Observation:performer&_include:iterate=CareTeam:participant:Organization&_include:iterate=Patient:organization&_include:iterate=PractitionerRole:organization",
            Readings("observations including the performer, then including the organization"));

    [Fact]
    public void The_note_of_other_links_names_both_types() =>
        Assert.Contains(
            "Patient and Observation are also linked by focus and performer, which are not included.",
            Assert.Single(Success("patients including their observations").Messages).Text,
            StringComparison.Ordinal);

    [Fact]
    public void Via_a_left_out_link_works() =>
        Assert.Equal("Observation?_include=Observation:focus:Patient", Query("observations including their patients via focus"));
    // R79 with several types (Task 11): one include for each type that has the link, as in R114.
    [Fact]
    public void Several_types_each_include_by_their_own_link()
    {
        Assert.Contains(
            "?_type=Observation,Patient&_include=Observation:encounter&_revinclude=Encounter:patient",
            Readings("observations and patients including their encounters"));
        Assert.Equal(
            "?_type=Observation,Condition&_include=Observation:encounter&_include=Condition:encounter",
            Query("observations and conditions including the encounter"));
        Assert.Equal(
            "?_type=Observation,Condition,Procedure&_include=Observation:patient&_include=Condition:patient&_include=Procedure:patient",
            Query("observations, conditions and procedures including the patient"));
    }

    [Fact]
    public void A_type_of_several_that_lacks_the_link_is_named()
    {
        var error = FailedWith("observations and organizations including the specimen", "not-shared-by-types");
        Assert.Contains("Organization", error.Text, StringComparison.Ordinal);
    }

    // Includes on everything need a type.
    [Theory]
    [InlineData("everything including the patient")]
    [InlineData("everything in the record of patient 23 including their encounters")]
    [InlineData("everything updated since 2024 including the subject")]
    public void Everything_cannot_include(string text)
    {
        var error = FailedWith(text, "include-needs-type");
        Assert.Contains("observations in the record of patient 23 including the encounter", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compartment_search_of_one_type_includes() =>
        Assert.Equal("Patient/23/Observation?_include=Observation:encounter", Query("observations in the record of patient 23 including the encounter"));

    // An adjective on an included noun cannot be said in FHIR.
    [Theory]
    [InlineData("patients including the active conditions", "patients including the conditions")]
    [InlineData("patients including their active conditions", "patients including their conditions")]
    [InlineData("encounters including the final observations", "encounters including the observations")]
    public void An_adjective_on_an_included_noun_is_an_error(string text, string fixedText)
    {
        var error = FailedWith(text, "adjective-on-include");
        Assert.Equal(fixedText, Replace(text, error));
        Assert.NotEqual(Outcome.Failed, Translate(fixedText).Outcome);
    }

    [Fact]
    public void An_adjective_on_the_subject_goes_with_an_include() =>
        Assert.Equal("Patient?active=true&_include=Patient:general-practitioner", Query("active patients including their GP"));

    // R168: a _revinclude names no source type, so one chosen for one type of the search also brings in what refers to
    // the others by it. The query stays, with a warning for each such parameter.
    [Theory]
    [InlineData(
        "patients and practitioners including their observations",
        "?_type=Patient,Practitioner&_revinclude=Observation:patient&_revinclude=Observation:performer",
        "Observation:performer",
        "their observations via performer")]
    [InlineData(
        "patients and practitioners including their conditions",
        "?_type=Patient,Practitioner&_revinclude=Condition:patient&_revinclude=Condition:asserter",
        "Condition:asserter",
        "their conditions via asserter")]
    [InlineData(
        "patients and practitioners including their care plans",
        "?_type=Patient,Practitioner&_revinclude=CarePlan:patient&_revinclude=CarePlan:performer",
        "CarePlan:performer",
        "their care plans via performer")]
    [InlineData(
        "patients and practitioners including their provenances",
        "?_type=Patient,Practitioner&_revinclude=Provenance:patient&_revinclude=Provenance:agent",
        "Provenance:agent",
        "their provenances via agent")]
    [InlineData(
        "patients and related persons including their observations",
        "?_type=Patient,RelatedPerson&_revinclude=Observation:patient&_revinclude=Observation:performer",
        "Observation:performer",
        "their observations via performer")]
    public void A_reverse_include_for_one_type_warns_that_it_brings_in_more(string text, string query, string include, string suggestion)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Severity == Severity.Warning);
        Assert.Equal("include-brings-in-more", warning.Code);
        Assert.Contains(include + " also brings in", warning.Text, StringComparison.Ordinal);
        Assert.Contains("a patient", warning.Text, StringComparison.Ordinal);
        Assert.Equal(suggestion, Assert.Single(warning.Suggestions));

        // The note about other links never names a link that is in the query.
        var code = include.Split(':')[1];
        Assert.DoesNotContain(result.Messages, m => m.Code == "other-links" && m.Suggestions.Any(s => s.EndsWith(" via " + code, StringComparison.Ordinal)));

        // The suggestion translates to the include by that link alone, with no warning.
        var fixedResult = Success(Replace(text, warning));
        Assert.EndsWith("&_revinclude=" + include, fixedResult.Query!.Readable, StringComparison.Ordinal);
        Assert.DoesNotContain("&_revinclude=", fixedResult.Query!.Readable.Replace("&_revinclude=" + include, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain(fixedResult.Messages, m => m.Severity == Severity.Warning);
    }

    // After "then", each included type has its own :iterate, which has the same fault.
    [Fact]
    public void A_reverse_include_after_then_warns_that_it_brings_in_more()
    {
        var result = Success("care teams including the participant, then including their observations");
        var warning = Assert.Single(result.Messages, m => m.Severity == Severity.Warning);
        Assert.Equal("include-brings-in-more", warning.Code);
        Assert.Contains("Observation:performer also brings in", warning.Text, StringComparison.Ordinal);
        Assert.Contains("a patient", warning.Text, StringComparison.Ordinal);
    }

    // A6: an :iterate is for every resource of the result, also those searched, so a reverse one also brings in what
    // refers to those. "via" cannot help, so there is no suggestion.
    [Theory]
    [InlineData(
        "care plans including the performer then including their observations via focus",
        "CarePlan?_include=CarePlan:performer&_revinclude:iterate=Observation:focus",
        "Observation:focus",
        "a care plan")]
    [InlineData(
        "patients including their GP, then including their observations via performer",
        "Patient?_include=Patient:general-practitioner&_revinclude:iterate=Observation:performer",
        "Observation:performer",
        "a patient")]
    public void A_reverse_include_after_then_warns_that_it_is_for_the_whole_result(string text, string query, string include, string whose)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Severity == Severity.Warning);
        Assert.Equal("include-brings-in-more", warning.Code);
        Assert.Contains(include + " also brings in", warning.Text, StringComparison.Ordinal);
        Assert.Contains("whose " + include.Split(':')[1] + " is " + whose, warning.Text, StringComparison.Ordinal);
        Assert.Contains("every resource of the result", warning.Text, StringComparison.Ordinal);
        Assert.Empty(warning.Suggestions);
    }

    [Theory]
    [InlineData("medication requests including the medication, then including their manufacturer")]
    [InlineData("encounters including the patient, then including their observations")]
    public void An_include_after_then_that_cannot_refer_to_the_rest_has_no_warning(string text) =>
        Assert.DoesNotContain(Success(text).Messages, m => m.Code == "include-brings-in-more");

    // A7: a count returns no records, so an include brings in nothing.
    [Theory]
    [InlineData("how many patients including their observations", "Patient?_revinclude=Observation:patient&_summary=count")]
    [InlineData("patients including their observations, count only", "Patient?_revinclude=Observation:patient&_summary=count")]
    [InlineData("how many observations including the encounter", "Observation?_include=Observation:encounter&_summary=count")]
    public void An_include_with_a_count_warns(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Severity == Severity.Warning);
        Assert.Equal("include-with-count", warning.Code);
        Assert.Contains("count", warning.Text, StringComparison.Ordinal);
    }

    // A5: past 16 combinations of links, the readings that are left out are said.
    [Fact]
    public void Too_many_combinations_of_links_warn()
    {
        var result = Translate("care plans including the activity reference, then including their practitioners");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Contains(result.Messages, m => m.Code == "more-readings" && m.Severity == Severity.Warning);
    }

    [Fact]
    public void A_few_combinations_of_links_have_no_warning() =>
        Assert.DoesNotContain(
            Translate("observations including the performer, then including their organization").Readings.SelectMany(r => r.Messages),
            m => m.Code == "more-readings");

    // An _include names its source type, so it brings in nothing more; nor does one link that every type shares.
    [Theory]
    [InlineData("observations and conditions including the encounter")]
    [InlineData("observations and conditions including the patient")]
    [InlineData("patients and practitioners including their observations via performer")]
    [InlineData("patients and devices including their observations")]
    [InlineData("patients including their observations")]
    public void An_include_that_brings_in_only_what_it_says_has_no_warning(string text) =>
        Assert.DoesNotContain(Success(text).Messages, m => m.Severity == Severity.Warning);

    // A long list of includes or of types does not double its readings at each comma.
    [Fact]
    public void Long_lists_are_not_too_complex()
    {
        Assert.Equal(
            "Observation?_include=Observation:specimen&_include=Observation:device",
            Query("observations including the specimen" + string.Concat(Enumerable.Repeat(", the device", 30))));
        Assert.Equal("?_type=Observation,Device", Query("observations" + string.Concat(Enumerable.Repeat(", devices", 30))));
    }
}
