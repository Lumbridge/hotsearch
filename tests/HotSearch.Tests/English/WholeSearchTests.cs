using HotSearch.Definitions;

namespace HotSearch.Tests.English;

// Includes and result options with linked nouns. They are about the subject (R75), whatever noun is open, and a clause
// after them can still be about an open noun (R59).
public class WholeSearchTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    private static Translation Translate(string text) => R4.Translate(text);

    private static Translation Success(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {string.Join("; ", result.Readings.Select(r => r.Query.Readable))} {string.Join(" ", result.Messages.Select(m => m.Code + " " + m.Text))}");
        return result;
    }

    private static string Query(string text) => Success(text).Query!.Readable;

    private static string[] Readings(string text) => [.. Translate(text).Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal)];

    private static Message FailedWith(string text, string code)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {string.Join("; ", result.Readings.Select(r => r.Query.Readable))}");
        var message = Assert.Single(result.Messages);
        Assert.Equal(code, message.Code);
        return message;
    }

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    private static string Replace(string text, Message message, int suggestion = 0) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[suggestion], text.AsSpan(message.Start + message.Length));

    // 1. Options and includes are about the subject.
    [Theory]
    [InlineData("observations for patients named Smith, newest first", "Observation?patient.name=Smith&_sort=-date")]
    [InlineData("observations for patients named Smith newest first", "Observation?patient.name=Smith&_sort=-date")]
    [InlineData("patients with an observation with code X last updated first", "Patient?_has:Observation:patient:code=X&_sort=-_lastUpdated")]
    [InlineData("how many observations for patients named Smith", "Observation?patient.name=Smith&_summary=count")]
    [InlineData("observations for patients named Smith, count only", "Observation?patient.name=Smith&_summary=count")]
    [InlineData("first 10 patients with a final observation", "Patient?_has:Observation:patient:status=final&_count=10")]
    [InlineData("patients with a final observation 10 per page", "Patient?_has:Observation:patient:status=final&_count=10")]
    [InlineData("observations for patients named Smith including the encounter", "Observation?patient.name=Smith&_include=Observation:encounter")]
    [InlineData("observations for patients named Smith, including the encounter", "Observation?patient.name=Smith&_include=Observation:encounter")]
    [InlineData("observations for patients named Smith sorted by status", "Observation?patient.name=Smith&_sort=status")]
    [InlineData("patients with an observation with code X sorted by birthdate descending", "Patient?_has:Observation:patient:code=X&_sort=-birthdate")]
    [InlineData("patients with an observation with code X only name and birth date", "Patient?_has:Observation:patient:code=X&_elements=name,birthDate")]
    [InlineData("observations, conditions and procedures for patients named Smith", "?_type=Observation,Condition,Procedure&patient.name=Smith")]
    [InlineData("observations and conditions for patients named Smith last updated first", "?_type=Observation,Condition&patient.name=Smith&_sort=-_lastUpdated")]
    [InlineData("patients, first 10, with an observation with code X", "Patient?_has:Observation:patient:code=X&_count=10")]
    [InlineData("patients with an observation with code X as JSON", "Patient?_has:Observation:patient:code=X&_format=json")]
    public void An_option_after_a_linked_noun_is_about_the_search(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Only_and_a_true_or_false_name_is_about_the_search() => Assert.Equal(
        ["Patient?_has:Observation:patient:_id:missing=false&_elements=active", "Patient?active=true&_has:Observation:patient:_id:missing=false"],
        Readings("patients with an observation only active"));

    [Fact]
    public void An_option_on_a_linked_noun_that_can_be_linked_two_ways_keeps_both() => Assert.Equal(
        ["Encounter?_has:Observation:encounter:_id:missing=false&_sort=-date", "Encounter?reason-reference:Observation._id:missing=false&_sort=-date"],
        Readings("encounters with an observation newest first"));

    // The note on the date names the dates of the subject.
    [Fact]
    public void The_note_on_the_sort_date_is_about_the_subject()
    {
        var note = Assert.Single(Success("diagnostic reports for patients named Smith newest first").Messages, m => m.Code == "sort-date");
        Assert.Contains("DiagnosticReport also has issued", note.Text, StringComparison.Ordinal);
    }

    // An option closes no noun, so a clause after it is read as it would be without the option (R59).
    [Theory]
    [InlineData("observations for patients newest first named Smith", "Observation?patient.name=Smith&_sort=-date")]
    [InlineData("patients with an observation 10 per page with code X", "Patient?_has:Observation:patient:code=X&_count=10")]
    [InlineData("patients with an observation including their encounters with code X", "Patient?_has:Observation:patient:code=X&_revinclude=Encounter:patient")]
    [InlineData("patients with an observation 10 per page and named Smith", "Patient?_has:Observation:patient:_id:missing=false&name=Smith&_count=10")]
    [InlineData("patients with an observation with code X 10 per page and status final", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:status=final&_count=10")]
    public void A_clause_after_an_option_can_be_about_an_open_noun(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_clause_after_an_option_that_fits_two_nouns_is_ambiguous() => Assert.Equal(
        ["Patient?_has:Observation:patient:_id:missing=false&identifier=5&_count=10", "Patient?_has:Observation:patient:identifier=5&_count=10"],
        Readings("patients with an observation 10 per page with identifier 5"));

    // A name of the subject only, or of the linked resource only, is read for the subject in the messages too.
    [Theory]
    [InlineData("observations for patients sorted by birthdate", "unknown-parameter", "birthdate", "Observation", "Patient")]
    [InlineData("observations for patients only birth date", "unknown-element", "birth date", "Observation", "Patient")]
    public void A_key_or_element_of_the_linked_resource_is_an_error(string text, string code, string at, string names, string not)
    {
        var message = FailedWith(text, code);
        Assert.Equal(at, At(text, message));
        Assert.Contains(names, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(not, message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("observations for (patients named Smith newest first)", "newest first")]
    [InlineData("observations for (patients named Smith, first 10)", "first 10")]
    [InlineData("observations for (patients named Smith including their encounters)", "including their encounters")]
    [InlineData("observations for (patients named Smith including the GP)", "including the GP")]
    [InlineData("observations for (patients sorted by birthdate)", "sorted by birthdate")]
    [InlineData("observations for (patients named Smith sorted by status)", "sorted by status")]
    [InlineData("patients with (an observation with an exact total)", "with an exact total")]
    [InlineData("patients with (an observation, only status) and named Smith", "only status")]
    public void An_option_in_the_brackets_of_a_linked_noun_is_an_error(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "scope-conflict")));

    // 2. "their" after a linked noun (R184).
    [Theory]
    [InlineData("observations for patients named Smith including their device", "observations", "patient", "Observation?patient.name=Smith&_include=Observation:device")]
    [InlineData("conditions for patients named Smith including their encounter", "conditions", "patient", "Condition?patient.name=Smith&_include=Condition:encounter")]
    [InlineData("patients with an observation with code X including their encounters", "patients", "observation", "Patient?_has:Observation:patient:code=X&_revinclude=Encounter:patient")]
    [InlineData("conditions for patients named Smith including the asserter and their encounter", "conditions", "patient", "Condition?patient.name=Smith&_include=Condition:asserter&_include=Condition:encounter")]
    public void Their_that_can_be_about_a_linked_noun_warns(string text, string subject, string noun, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "include-of-subject");
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Contains($"is about the {subject} here, not about the {noun}", warning.Text, StringComparison.Ordinal);
        Assert.StartsWith("including ", At(text, warning), StringComparison.Ordinal);

        // After a comma the linked noun is closed, so the same query has no warning about it. One about the include before
        // it can stay (R213).
        var plain = Success(Replace(text, warning));
        Assert.Equal(query, plain.Query!.Readable);
        Assert.DoesNotContain(plain.Messages, m => m.Code == "include-of-subject" && !m.Text.Contains("not about the included ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("their")]
    [InlineData("its")]
    [InlineData("his")]
    [InlineData("her")]
    [InlineData("all their")]
    public void Every_word_for_whose_warns(string word) =>
        Assert.Contains(Success($"conditions for patients named Smith including {word} encounter").Messages, m => m.Code == "include-of-subject");

    [Theory]
    [InlineData("conditions for patients named Smith, including their encounter")]
    [InlineData("conditions for patients named Smith including the encounter")]
    [InlineData("patients with an observation with code X, including the encounter")]
    [InlineData("patients with (an observation with code X) including the encounter")]
    [InlineData("patients with a claim including the organization")]
    [InlineData("patients including the encounter")]

    // With no word for whose, every one is meant.
    [InlineData("patients with an observation with code X including encounters")]
    [InlineData("patients with an observation with code X including all encounters")]
    [InlineData("conditions for (patients named Smith) including their encounter")]
    [InlineData("conditions including their encounter")]
    [InlineData("conditions with a stage including their encounter")]
    [InlineData("conditions for patients named Smith including the patient, then including their encounters")]
    [InlineData("observations for patients named Smith including their has-member")]
    public void Their_that_is_plainly_about_the_subject_does_not_warn(string text)
    {
        var result = Translate(text);
        Assert.DoesNotContain(result.Messages, m => m.Code == "include-of-subject");
    }

    // So does "the", when the words are not the name of a link of what is searched for (R192).
    [Theory]
    [InlineData("patients with an observation with code X including the encounter", "the encounter", "patients", "observation", "Patient?_has:Observation:patient:code=X&_revinclude=Encounter:patient", "including all their observations via patient, then including the encounter")]
    [InlineData("patients with an observation with code X including the specimen", "the specimen", "patients", "observation", "Patient?_has:Observation:patient:code=X&_revinclude=Specimen:patient", "including all their observations via patient, then including the specimen")]
    [InlineData("patients with a condition with code X including the encounter", "the encounter", "patients", "condition", "Patient?_has:Condition:patient:code=X&_revinclude=Encounter:patient", "including all their conditions via patient, then including the encounter")]
    [InlineData("patients with an observation with code X including all of the encounters", "all of the encounters", "patients", "observation", "Patient?_has:Observation:patient:code=X&_revinclude=Encounter:patient", "including all their observations via patient, then including all of the encounters")]
    [InlineData("observations for patients named Smith including the organization", "the organization", "observations", "patient", "Observation?patient.name=Smith&_include=Observation:performer:Organization", "including the patient, then including the organization")]
    [InlineData("encounters for patients named Smith including the organization", "the organization", "encounters", "patient", "Encounter?patient.name=Smith&_include=Encounter:service-provider", "including the patient, then including the organization")]
    [InlineData("encounters for patient 23 including the organization", "the organization", "encounters", "patient", "Encounter?patient=23&_include=Encounter:service-provider", "including the patient, then including the organization")]
    public void The_that_can_be_about_a_linked_noun_warns(string text, string words, string subject, string noun, string query, string through)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "include-of-subject");
        Assert.Equal("including " + words, At(text, warning));
        Assert.Equal(
            $"\"{words}\" is about the {subject} here, not about the {noun}. To include those of every {noun} linked to the {subject}, and not only of those that match, write \"{through}\".",
            warning.Text);
        Assert.Equal([", including " + words, through], warning.Suggestions);
        var plain = Success(Replace(text, warning));
        Assert.Equal(query, plain.Query!.Readable);
        Assert.DoesNotContain(plain.Messages, m => m.Code == "include-of-subject");
        Assert.NotEqual(Outcome.Failed, Translate(Replace(text, warning, 1)).Outcome);
    }

    [Fact]
    public void The_in_the_list_of_an_include_warns() =>
        Assert.Contains(
            Success("patients with an observation with code X including the GP and the encounter").Messages,
            m => m.Code == "include-of-subject" && m.Text.StartsWith("\"the encounter\" is about the patients here", StringComparison.Ordinal));

    // Every type searched needs a link of that name: a practitioner has no "organization" of its own.
    [Theory]
    [InlineData("conditions and observations for patients named Smith including the encounter", false)]
    [InlineData("patients and practitioners with an observation via performer including the encounter", true)]
    public void The_on_several_types_needs_the_link_on_each(string text, bool warns) =>
        Assert.Equal(warns, Success(text).Messages.Any(m => m.Code == "include-of-subject"));

    // A resource given by its id is a linked resource too.
    [Theory]
    [InlineData("conditions for patient 23 including their encounter", true)]
    [InlineData("conditions for patient 23 and including their encounter", true)]
    [InlineData("conditions for patient 23, including their encounter", false)]
    [InlineData("conditions for patient 23 including the encounter", false)]
    public void Their_after_an_id_warns(string text, bool warns) =>
        Assert.Equal(warns, Success(text).Messages.Any(m => m.Code == "include-of-subject"));

    // The other meaning is the second suggestion.
    [Fact]
    public void Their_suggests_the_include_of_the_linked_noun_too()
    {
        const string text = "conditions for patients named Smith including their encounter";
        var warning = Assert.Single(Success(text).Messages, m => m.Code == "include-of-subject");
        Assert.Equal("including the patient, then including their encounter", warning.Suggestions[1]);
        Assert.Contains("Condition?patient.name=Smith&_include=Condition:patient&_revinclude:iterate=Encounter:patient", Readings(Replace(text, warning, 1)));
    }

    // Each reading of an ambiguous include has the warning, so the result has it.
    [Fact]
    public void Their_warns_on_every_reading()
    {
        var result = Translate("observations for patients named Smith including their encounters");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Contains(result.Messages, m => m.Code == "include-of-subject");
        Assert.Equal(
            ["Observation?patient.name=Smith&_include=Observation:encounter", "Observation?patient.name=Smith&_revinclude=Encounter:reason-reference"],
            Readings("observations for patients named Smith including their encounters"));
    }

    [Theory]
    [InlineData("observations for patients named Smith including their GP", "including the patient, then including their GP", "Observation?patient.name=Smith&_include=Observation:patient&_include:iterate=Patient:general-practitioner")]
    [InlineData("observations for patients named Smith including the GP", "including the patient, then including the GP", "Observation?patient.name=Smith&_include=Observation:patient&_include:iterate=Patient:general-practitioner")]
    [InlineData("observations whose subject is a patient named Smith including his GP", "including the subject if it is a patient, then including his GP", "Observation?subject:Patient.name=Smith&_include=Observation:subject:Patient&_include:iterate=Patient:general-practitioner")]
    public void An_include_that_only_the_linked_noun_has_says_so(string text, string suggestion, string query)
    {
        var message = FailedWith(text, "no-link");
        Assert.Equal(
            $"An include starts from what the search finds, and Observation has no link to \"GP\". The patient has one. To include that of every patient linked to the observations, and not only of those that match, write \"{suggestion}\".",
            message.Text);
        Assert.Equal([suggestion], message.Suggestions);
        Assert.Equal(query, Query(Replace(text, message)));
    }

    [Fact]
    public void An_include_of_a_noun_linked_from_behind_names_the_link()
    {
        const string text = "patients with an observation with code X including their has-member";
        var message = FailedWith(text, "no-link");
        Assert.Equal("including all their observations via patient, then including their has-member", Assert.Single(message.Suggestions));
        Assert.Equal(
            "Patient?_has:Observation:patient:code=X&_revinclude=Observation:patient&_include:iterate=Observation:has-member",
            Query(Replace(text, message)));
    }

    // The suggestions close the linked noun, so they are given only where nothing after the include can be about it.
    [Theory]
    [InlineData("conditions for patients named Smith including their encounter 10 per page named Jones", 0)]
    [InlineData("conditions for patients named Smith including their encounter and named Jones", 0)]
    [InlineData("observations for patients including their GP named Jones", 0)]
    [InlineData("conditions for patients named Smith including their encounter 10 per page", 2)]
    [InlineData("conditions for patients named Smith including their encounter and including the asserter", 2)]
    [InlineData("conditions for patients named Smith including their encounter, last updated first and as JSON", 2)]
    [InlineData("observations for patients named Smith including their GP and newest first", 1)]
    public void An_include_of_a_linked_noun_is_suggested_only_where_it_translates(string text, int count)
    {
        var message = Assert.Single(Translate(text).Messages, m => m.Code is "include-of-subject" or "no-link");
        Assert.Equal(count, message.Suggestions.Count);
        Assert.All(Enumerable.Range(0, count), i => Assert.NotEqual(Outcome.Failed, Translate(Replace(text, message, i)).Outcome));
    }

    // R213: "their" and "the" after another include can be about what that one brings in.
    [Theory]
    [InlineData("observations including the encounter and its location", "observations", "the included encounter", "Observation?_include=Observation:encounter&_include=Observation:subject:Location", "including the encounter, then including its location")]
    [InlineData("encounters including the participant and their organization", "encounters", "the included practitioner role", "Encounter?_include=Encounter:participant&_include=Encounter:service-provider", "including the participant, then including their organization")]
    [InlineData("patients including their encounters and their practitioners", "patients", "the included encounter", "Patient?_revinclude=Encounter:patient&_include=Patient:general-practitioner:Practitioner", "including their encounters, then including their practitioners")]
    [InlineData("observations including the encounter and the location", "observations", "the included encounter", "Observation?_include=Observation:encounter&_include=Observation:subject:Location", "including the encounter, then including the location")]
    [InlineData("observations including the encounter, its location", "observations", "the included encounter", "Observation?_include=Observation:encounter&_include=Observation:subject:Location", "including the encounter, then including its location")]
    [InlineData("observations including the encounter and including its location", "observations", "the included encounter", "Observation?_include=Observation:encounter&_include=Observation:subject:Location", "then including its location")]
    [InlineData("observations including the encounter, including its location", "observations", "the included encounter", "Observation?_include=Observation:encounter&_include=Observation:subject:Location", "then including its location")]
    public void Their_after_another_include_warns(string text, string subject, string included, string query, string through)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "include-of-subject");
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Contains($"is about the {subject} here, not about {included}.", warning.Text, StringComparison.Ordinal);
        Assert.Equal([through], warning.Suggestions);
        var other = Translate(Replace(text, warning));
        Assert.NotEqual(Outcome.Failed, other.Outcome);
        Assert.All(other.Readings, r => Assert.Contains(":iterate=", r.Query.Readable, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("observations including the encounter and the patient")]
    [InlineData("observations including the encounter and locations")]
    [InlineData("observations including the specimen and their encounter")]
    [InlineData("observations including the encounter, then including its location")]
    [InlineData("patients including their encounters and the GP")]
    public void Their_that_the_include_before_does_not_have_does_not_warn(string text) =>
        Assert.DoesNotContain(Success(text).Messages, m => m.Code == "include-of-subject");

    // What comes after would be about the include too, so there is no suggestion.
    [Theory]
    [InlineData("observations including the encounter and its location and the patient")]
    [InlineData("observations including the encounter, its location, the patient")]
    [InlineData("observations including the focus and their encounter")]
    public void Their_after_another_include_has_a_suggestion_only_where_it_says_the_other_meaning(string text)
    {
        var warning = Assert.Single(Success(text).Messages, m => m.Code == "include-of-subject");
        Assert.Empty(warning.Suggestions);
    }

    // After "then", the first of two nouns can have the second.
    [Fact]
    public void Their_in_a_list_after_then_warns()
    {
        var warning = Assert.Single(
            Success("observations including the encounter, then including the participant and their organization").Messages, m => m.Code == "include-of-subject");
        Assert.Contains("is about the encounters here, not about the included practitioner role.", warning.Text, StringComparison.Ordinal);
        Assert.Equal(["then including the participant, then including their organization"], warning.Suggestions);
    }

    // 3. "with" and an option is never a noun, and a noun is never an option.
    [Theory]
    [InlineData("patients with an observation with code X with an exact total", "Patient?_has:Observation:patient:code=X&_total=accurate")]
    [InlineData("patients with an observation with code X with contained resources", "Patient?_has:Observation:patient:code=X&_contained=both")]
    [InlineData("patients with an observation with code X with no total", "Patient?_has:Observation:patient:code=X&_total=none")]
    [InlineData("patients with an observation with an estimated total", "Patient?_has:Observation:patient:_id:missing=false&_total=estimate")]
    [InlineData("patients with an exact total with an observation with code X", "Patient?_has:Observation:patient:code=X&_total=accurate")]
    [InlineData("patients with an account with status active", "Patient?_has:Account:patient:status=active")]
    public void With_and_an_option_is_not_a_noun(string text, string query) => Assert.Equal(query, Query(text));

    // 4. A noun after "and" goes on with the list of an option, so it needs "with" (R127, R150).
    [Theory]
    [InlineData("patients, only name and an observation with code X", "an observation")]
    [InlineData("patients with a condition only name and an observation with code X", "an observation")]
    [InlineData("observations sorted by status and an encounter with status finished", "an encounter")]
    [InlineData("patients with a condition sorted by name and an observation with code X", "an observation")]
    [InlineData("patients with a condition with code Y including their encounters and an observation with code X", "an observation")]
    [InlineData("patients with a condition with code Y 10 per page and an observation with code X", "an observation")]
    public void A_noun_after_an_option_needs_with(string text, string at)
    {
        var message = FailedWith(text, "unknown-word");
        Assert.Equal(at, At(text, message));
        Assert.Equal("with " + at, Assert.Single(message.Suggestions));
        Assert.NotEqual(Outcome.Failed, Translate(Replace(text, message)).Outcome);
    }

    [Theory]
    [InlineData("patients only name or practitioner with id 5", "unknown-word", "or", 19)]
    [InlineData("patients sorted by name or patient with id 5", "unknown-word", "or", 24)]
    [InlineData("patients with an observation only name or patient named Smith", "unknown-word", "or", 39)]
    [InlineData("patients with an observation only name, observation with code X", "unknown-element", "observation", 40)]
    public void A_type_word_in_the_list_of_an_option_is_an_error(string text, string code, string at, int start)
    {
        var message = FailedWith(text, code);
        Assert.Equal(at, At(text, message));
        Assert.Equal(start, message.Start);
    }

    // 5. A date with no name after a sort key or an element is about that key or element, the main date of the subject,
    // or the date of an open noun (R61, R169, R175).
    [Theory]
    [InlineData("diagnostic reports for patients named Smith sorted by issued after 2024", "DiagnosticReport?patient.name=Smith&date=gt2024&_sort=issued", "DiagnosticReport?patient.name=Smith&issued=gt2024&_sort=issued")]
    [InlineData("diagnostic reports for patients named Smith only issued after 2024", "DiagnosticReport?patient.name=Smith&date=gt2024&_elements=issued", "DiagnosticReport?patient.name=Smith&issued=gt2024&_elements=issued")]
    [InlineData("patients with an observation with code X sorted by birthdate after 2024", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:date=gt2024&_sort=birthdate", "Patient?_has:Observation:patient:code=X&birthdate=gt2024&_sort=birthdate")]
    public void A_date_after_a_sort_key_or_element_is_ambiguous(string text, string first, string second) => Assert.Equal([first, second], Readings(text));

    [Fact]
    public void A_date_after_the_key_of_the_main_date_is_that_date() => Assert.Equal(
        "Observation?patient.name=Smith&date=gt2024&_sort=date", Query("observations for patients named Smith sorted by date after 2024"));

    [Fact]
    public void A_key_that_the_subject_lacks_is_an_error() =>
        Assert.Contains("Observation", FailedWith("observations for patients sorted by issued after 2024", "unknown-parameter").Text, StringComparison.Ordinal);

    [Fact]
    public void A_date_after_an_element_with_no_search_parameter_is_an_error()
    {
        const string text = "observations for patients named Smith only issued after 2024";
        var message = FailedWith(text, "condition-in-list");
        Assert.Equal("Observation?patient.name=Smith&date=gt2024&_elements=issued", Query(Replace(text, message)));
    }

    // 6. A comma closes nouns, and separates types and options.
    [Theory]
    [InlineData("patients with an observation, 10 per page, with code X", "code", 48)]
    [InlineData("observations for patients, newest first, named Smith", "named", 41)]
    public void A_comma_before_an_option_closes_the_noun(string text, string at, int start)
    {
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal(at, At(text, message));
        Assert.Equal(start, message.Start);
    }

    [Fact]
    public void Options_between_commas_keep_the_search() => Assert.Equal(
        "Patient?name=Smith&_has:Observation:patient:code=X&_sort=-_lastUpdated&_count=10",
        Query("patients named Smith, first 10, last updated first, with an observation with code X"));

    // A comma separates types too, so a word before one of them is not a reason to suggest a linked noun.
    [Theory]
    [InlineData("patients, female practitioners", "patients, female practitioners")]
    [InlineData("observations, completed procedures, newest first", "observations, completed procedures")]
    public void A_described_type_after_a_comma_is_one_of_several_types(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "adjective-on-several-types")));

    // Every type of the subject is searched, so a word that is a code of one of them only still warns. A link refers to
    // any one of its types, so there the word is a code.
    [Theory]
    [InlineData("accounts and immunization recommendations with status active", true)]
    [InlineData("conditions and adverse events with severity mild", true)]
    [InlineData("accounts with status active", false)]
    public void A_code_of_one_type_of_the_subject_warns(string text, bool warns) =>
        Assert.Equal(warns, Success(text).Messages.Any(m => m.Code == "word-used-as-code"));

    // 7. One note about other links, for a noun and for an include.
    [Fact]
    public void The_note_about_other_links_says_what_it_is_about()
    {
        var notes = Success("patients with an observation with code X, including their observations").Messages.Where(m => m.Code == "other-links").ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal(
            "Patient and Observation are also linked by focus and performer, which are not searched. To use one, name it, such as \"observation via focus\".",
            notes[0].Text);
        Assert.Equal(
            "Patient and Observation are also linked by focus and performer, which are not included. To use one, name it, such as \"their observations via focus\".",
            notes[1].Text);
        Assert.Equal(["their observations via focus", "their observations via performer"], notes[1].Suggestions);
    }

    // 8. "via" belongs to the nearest word that takes one.
    [Theory]
    [InlineData("patients referred to by an observation with code X including the GP", "Patient?_has:Observation:patient:code=X&_include=Patient:general-practitioner")]
    [InlineData("patients referred to by an observation via performer with code X including their encounters via patient", "Patient?_has:Observation:performer:code=X&_revinclude=Encounter:patient")]
    [InlineData("patients with an observation via performer including their observations via focus", "Patient?_has:Observation:performer:_id:missing=false&_revinclude=Observation:focus")]
    [InlineData("patients with an observation including their observations via performer", "Patient?_has:Observation:patient:_id:missing=false&_revinclude=Observation:performer")]
    [InlineData("observations whose subject is a patient including the encounter", "Observation?subject:Patient._id:missing=false&_include=Observation:encounter")]
    [InlineData("observations whose subject is a patient named Smith including the device", "Observation?subject:Patient.name=Smith&_include=Observation:device")]
    public void Via_belongs_to_the_nearest_word_that_takes_one(string text, string query) => Assert.Equal(query, Query(text));

    // A parameter passed as it is names the English of the search, not of the linked noun.
    [Fact]
    public void A_held_parameter_after_a_linked_noun_suggests_the_option_of_the_search()
    {
        const string text = "observations for patients named Smith raw \"_sort=-status\"";
        var message = Assert.Single(Translate(text).Messages);
        Assert.Equal("Observation?patient.name=Smith&_sort=-status", Query(Replace(text, message)));
    }

    // R183: a type word at the end of a list, before a comma and a clause.
    [Theory]
    [InlineData("patients named Smith or practitioner, born after 1980", "practitioner", "Patient?name=Smith,practitioner&birthdate=gt1980")]
    [InlineData("patients named Smith or practitioner, and gender male", "practitioner", "Patient?name=Smith,practitioner&gender=male")]
    [InlineData("patients named Smith or patient, with id 5", "patient", "Patient?name=Smith,patient&_id=5")]
    [InlineData("patients named Smith or practitioner, 10 per page", "practitioner", "Patient?name=Smith,practitioner&_count=10")]
    [InlineData("observations with code X and not procedure, with status final", "procedure", "Observation?code=X&code:not=procedure&status=final")]

    // In brackets the clause after the comma is about the noun of the bracket.
    [InlineData("claims for (patients named Smith or practitioner, gender male)", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male")]
    [InlineData("claims for (patients named Smith or practitioner, birthdate 1980)", "practitioner", "Claim?patient.name=Smith,practitioner&patient.birthdate=1980")]
    [InlineData("claims for (patients with family name Person or Group, gender male)", "Group", "Claim?patient.family=Person,Group&patient.gender=male")]
    [InlineData("claims for (patients named Smith or practitioner, gender male), newest first", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male&_sort=-created")]
    [InlineData("claims for (patients named Smith or practitioner, gender male) 10 per page", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male&_count=10")]
    [InlineData("claims for (encounters with (a location named Smith or practitioner, address city Leeds))", "practitioner", "Claim?encounter.location.name=Smith,practitioner&encounter.location.address-city=Leeds")]
    [InlineData("claims for (encounters with (a practitioner named Smith or patient, gender male))", "patient", "Claim?encounter.practitioner.name=Smith,patient&encounter.practitioner.gender=male")]
    [InlineData("claims for ((patients named Smith or practitioner, gender male))", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male")]
    [InlineData("claims for (patients with an observation with code X or encounter, gender male)", "encounter", "Claim?patient._has:Observation:patient:code=X,encounter&patient.gender=male")]
    public void A_type_word_before_a_comma_and_a_clause_warns(string text, string word, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "type-used-as-value");
        Assert.Equal(word, At(text, warning));
        var quoted = Success(Replace(text, warning));
        Assert.Equal(query, quoted.Query!.Readable);
        Assert.DoesNotContain(quoted.Messages, m => m.Code == "type-used-as-value");
    }

    [Theory]
    [InlineData("patients named practitioner, Smith or Jones", "Patient?name=practitioner,Smith,Jones")]
    [InlineData("patients named Smith, practitioner, or Jones", "Patient?name=Smith,practitioner,Jones")]
    [InlineData("patients named Smith or practitioner", "Patient?name=Smith,practitioner")]
    [InlineData("patients named Smith, practitioner, 5 or 6", "Patient?name=Smith,practitioner,5,6")]
    [InlineData("patients named Smith, practitioner, gender or language", "Patient?name=Smith,practitioner,gender,language")]
    [InlineData("groups with type person or practitioner, with code X", "Group?type=person,practitioner&code=X")]
    [InlineData("claims for (patients named Smith or practitioner)", "Claim?patient.name=Smith,practitioner")]
    [InlineData("claims for (patients named Smith, practitioner, gender or language)", "Claim?patient.name=Smith,practitioner,gender,language")]
    public void A_type_word_with_no_clause_after_it_does_not_warn(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == "type-used-as-value");
    }
}
