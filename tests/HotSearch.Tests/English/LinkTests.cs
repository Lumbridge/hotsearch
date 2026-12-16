using System.Diagnostics;
using HotSearch.Definitions;
using HotSearch.English;
using HotSearch.Query;

namespace HotSearch.Tests.English;

// Chains and reverse chains: which link, which direction, which phrases make a noun, and what a noun alone means. The
// clock is 2026-12-15T09:00Z, in UTC. Which noun a clause belongs to is in AttachmentTests.
public class LinkTests
{
    // The longest text is off: the tests of long texts check the parser itself.
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, MaxTextLength = int.MaxValue });
    private static readonly string[] NamedTypes = ["Patient", "Practitioner", "Organization", "Location", "Encounter"];

    private static Translation Translate(string text) => R4.Translate(text);

    private static Translation Success(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static string Query(string text) => Success(text).Query!.Readable;

    private static List<string> Readings(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Ambiguous, $"{text}: {result.Outcome} {Describe(result)}");
        return [.. result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal)];
    }

    private static Message FailedWith(string text, string code)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.True(code == message.Code, $"{text}: {message.Code} {message.Text}");
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    private static string Describe(Translation result) =>
        result.Query?.Readable + " " + string.Join("; ", result.Readings.Select(r => r.Query.Readable)) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    private static string Replace(string text, Message message, int suggestion = 0) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[suggestion], text.AsSpan(message.Start + message.Length));

    // The brief.
    [Theory]
    [InlineData("observations for patients named Smith", "Observation?patient.name=Smith")]
    [InlineData("diagnostic reports whose subject's name is peter", "DiagnosticReport?subject.name=peter")]
    [InlineData("diagnostic reports whose subject is a patient named peter", "DiagnosticReport?subject:Patient.name=peter")]
    [InlineData("observations for patients whose GP is a practitioner named Jones", "Observation?patient.general-practitioner:Practitioner.name=Jones")]
    [InlineData("patients with an observation with code 1234-5", "Patient?_has:Observation:patient:code=1234-5")]
    [InlineData("patients with an observation with code 123 or 456", "Patient?_has:Observation:patient:code=123,456")]
    [InlineData("patients with an observation via performer with code 123", "Patient?_has:Observation:performer:code=123")]
    [InlineData("patients with an observation with an audit event via entity with agent MyUserId", "Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=MyUserId")]
    [InlineData("observations for practitioner 5", "Observation?performer=Practitioner/5")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("observations for patients named Smith", "patients", "focus", "performer")]
    [InlineData("observations for practitioner 5", "practitioner 5", "focus")]
    [InlineData("observations for patient 23", "patient 23", "focus", "performer")]
    public void A_note_names_the_links_that_were_left_out(string text, string at, params string[] names)
    {
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal(("other-links", Severity.Note), (message.Code, message.Severity));
        Assert.Equal(at, At(text, message));
        Assert.Equal(names.Select(n => $"{at} via {n}"), message.Suggestions);
        Assert.All(names, n => Assert.Contains(n, message.Text, StringComparison.Ordinal));
        Assert.DoesNotContain("subject", message.Text, StringComparison.Ordinal);
        for (var i = 0; i < names.Length; i++)
        {
            var other = Replace(text, message, i);
            Assert.Contains(names[i], Query(other), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_chain_with_no_type_warns_when_several_types_have_the_parameter()
    {
        const string text = "diagnostic reports whose subject's name is peter";
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal(("chain-target-unclear", Severity.Warning), (message.Code, message.Severity));
        Assert.Equal("subject's", At(text, message));
        Assert.Contains("DiagnosticReport?subject:Patient.name=peter", message.Suggestions.Select((_, i) => Query(Replace(text, message, i))));
    }

    [Fact]
    public void Practitioners_with_a_task_is_ambiguous() =>
        Assert.Equal(
            ["Practitioner?_has:Task:owner:_id:missing=false", "Practitioner?_has:Task:requester:_id:missing=false"],
            Readings("practitioners with a task"));

    [Fact]
    public void Encounters_with_a_condition_has_a_reading_for_each_direction() =>
        Assert.Equal(
            ["Encounter?_has:Condition:encounter:code=X", "Encounter?diagnosis:Condition.code=X", "Encounter?reason-reference:Condition.code=X"],
            Readings("encounters with a condition with code X"));

    [Fact]
    public void Patients_without_an_observation_cannot_be_searched() =>
        Assert.Equal("without an observation", At("patients without an observation", FailedWith("patients without an observation", "cannot-search-for-absence")));

    [Fact]
    public void Types_with_no_link_fail() =>
        Assert.Equal("value set", At("patients with a value set", FailedWith("patients with a value set", "no-link")));

    // R51: any-target links.
    [Theory]
    [InlineData("diagnostic reports with an observation with value over 5", "DiagnosticReport?result.value-quantity=gt5")]
    [InlineData("observations with a coverage with status active", "Observation?focus:Coverage.status=active")]
    public void An_any_target_link_counts_only_when_there_is_no_other(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Types_linked_only_by_any_target_links_have_all_of_them() =>
        Assert.Equal(
            ["Observation?_has:AuditEvent:entity:agent=5", "Observation?focus:AuditEvent.agent=5"],
            Readings("observations with an audit event with agent 5"));

    // R53: the type is written only when the parameter can refer to several.
    [Theory]
    [InlineData("observations for patients with gender male", "Observation?patient.gender=male")]
    [InlineData("observations for practitioners named Jones", "Observation?performer:Practitioner.name=Jones")]
    [InlineData("medication requests for patient 23", "MedicationRequest?patient=23")]
    [InlineData("medication requests for patients named Smith", "MedicationRequest?patient.name=Smith")]
    [InlineData("observations with a specimen with type X", "Observation?specimen.type=X")]
    public void A_link_has_a_type_only_when_it_can_refer_to_several(string text, string query) => Assert.Equal(query, Query(text));

    // R54: via.
    [Theory]
    [InlineData("observations for patients via performer named Smith", "Observation?performer:Patient.name=Smith")]
    [InlineData("observations for patients via subject named Smith", "Observation?subject:Patient.name=Smith")]
    [InlineData("observations for patient 23 via performer", "Observation?performer=Patient/23")]
    [InlineData("observations for patient 23 via focus with code X", "Observation?focus=Patient/23&code=X")]
    [InlineData("practitioners with a task via based on", "Practitioner?_has:Task:based-on:_id:missing=false")]
    [InlineData("practitioners with a task via based-on with status accepted", "Practitioner?_has:Task:based-on:status=accepted")]
    [InlineData("practitioners with a task via owner with status accepted", "Practitioner?_has:Task:owner:status=accepted")]
    [InlineData("patients with a practitioner via GP named Jones", "Patient?general-practitioner:Practitioner.name=Jones")]
    [InlineData("encounters with a condition via encounter with code X", "Encounter?_has:Condition:encounter:code=X")]
    [InlineData("patients with observations via performer with code X", "Patient?_has:Observation:performer:code=X")]
    public void Via_names_the_link(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == "other-links");
    }

    [Theory]
    [InlineData("patients with an observation via encounter", "encounter", "focus", "patient", "performer", "subject")]
    [InlineData("observations for patients via specimen named Smith", "specimen", "focus", "patient", "performer", "subject")]
    [InlineData("practitioners with a task via ownr", "ownr", "based-on", "focus", "owner", "requester", "subject")]
    [InlineData("observations for patient 23 via encounter", "encounter", "focus", "patient", "performer", "subject")]
    public void A_via_that_is_not_a_link_lists_the_links(string text, string at, params string[] links)
    {
        var message = FailedWith(text, "no-link");
        Assert.Equal(at, At(text, message));
        Assert.Contains(string.Join(", ", links), message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Via_with_no_name_is_incomplete() => FailedWith("patients with an observation via", "incomplete");

    [Fact]
    public void Via_a_link_in_both_directions_has_both_readings() =>
        Assert.Equal(
            ["Observation?_has:Observation:has-member:code=X", "Observation?has-member:Observation.code=X"],
            Readings("observations with (an observation via has-member with code X)"));

    // R55: every direction and parameter has a form with one reading.
    [Theory]
    [InlineData("encounters whose diagnosis is a condition with code X", "Encounter?diagnosis:Condition.code=X")]
    [InlineData("encounters whose reason reference is a condition with code X", "Encounter?reason-reference:Condition.code=X")]
    [InlineData("encounters referred to by a condition with code X", "Encounter?_has:Condition:encounter:code=X")]
    [InlineData("encounters referred to by a condition via evidence detail with code X", "Encounter?_has:Condition:evidence-detail:code=X")]
    [InlineData("observations whose has-member is (an observation with code X)", "Observation?has-member:Observation.code=X")]
    [InlineData("observations referred to by (an observation via has-member with code X)", "Observation?_has:Observation:has-member:code=X")]
    [InlineData("observations referred to by (observations via derived-from with code X)", "Observation?_has:Observation:derived-from:code=X")]
    [InlineData("diagnostic reports referred to by (an observation with code X)", "DiagnosticReport?_has:Observation:focus:code=X")]
    [InlineData("patients whose link is a patient named Smith", "Patient?link:Patient.name=Smith")]
    [InlineData("patients referred to by a patient named Smith", "Patient?_has:Patient:link:name=Smith")]
    [InlineData("practitioners referred to by a task via owner", "Practitioner?_has:Task:owner:_id:missing=false")]
    [InlineData("observations whose performer is a practitioner", "Observation?performer:Practitioner._id:missing=false")]
    [InlineData("observations whose specimen is a specimen", "Observation?specimen:missing=false")]
    public void A_phrase_that_fixes_the_direction_has_one_reading(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Referred_to_by_with_no_reverse_link_fails() => FailedWith("observations referred to by a patient", "no-link");

    [Fact]
    public void Whose_parameter_is_a_type_that_it_cannot_refer_to_fails()
    {
        const string text = "observations whose subject is a medication with code X";
        var message = FailedWith(text, "not-a-target");
        Assert.Equal("medication", At(text, message));
        Assert.Contains("Device, Group, Location, Patient", message.Text, StringComparison.Ordinal);
    }

    // R93, R94 and R96: for T ID.
    [Theory]
    [InlineData("observations for group 5", "Observation?subject=Group/5")]
    [InlineData("groups for patient 23", "Group?member=Patient/23")]
    [InlineData("patients for practitioner 5", "Patient?general-practitioner=Practitioner/5")]
    [InlineData("patients for observation 5", "Patient?_has:Observation:patient:_id=5")]
    [InlineData("patients for observation Observation/5", "Patient?_has:Observation:patient:_id=5")]
    [InlineData("practitioners for patient 23", "Practitioner?_has:Patient:general-practitioner:_id=23")]
    [InlineData("observations for practitioner 5 or 6", "Observation?performer=Practitioner/5,Practitioner/6")]
    [InlineData("observations for practitioner 5 or for practitioner 6", "Observation?performer=Practitioner/5,Practitioner/6")]
    [InlineData("patients for observation 5 or 6", "Patient?_has:Observation:patient:_id=5,6")]
    [InlineData("patients for observation 5 or for observation 6", "Patient?_has:Observation:patient:_id=5,6")]
    [InlineData("patients for observation 5 named Smith", "Patient?_has:Observation:patient:_id=5&name=Smith")]
    [InlineData("patients with (an observation for practitioner 5)", "Patient?_has:Observation:patient:performer=Practitioner/5")]
    public void For_a_type_and_an_id_uses_the_link_rules(string text, string query) => Assert.Equal(query, Query(text));

    // "referred to by" uses a parameter of the other type, so the note names no parameter of this one.
    [Fact]
    public void The_note_after_referred_to_by_names_only_links_that_via_can_use()
    {
        Assert.Equal("diagnostic report via focus", Assert.Single(Success("observations with a diagnostic report").Messages, m => m.Code == "other-links").Suggestions[0]);
        Assert.DoesNotContain(Success("observations referred to by a diagnostic report").Messages, m => m.Code == "other-links");
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var names = new ResourceNames(definitions.ResourceTypes);
        var bad = new List<string>();
        var checkedNotes = 0;
        foreach (var from in definitions.ResourceTypes)
        {
            foreach (var to in definitions.ResourceTypes.Where(t => LinkResolver.AllLinks(definitions, from, t).Any(l => l.Reverse)))
            {
                var text = $"{names.Plural(from)} referred to by {ResourceNames.WithArticle(to)} with _id 5";
                var result = Translate(text);
                if (result.Outcome == Outcome.Failed)
                {
                    bad.Add($"{text}: {Describe(result)}");
                }

                foreach (var message in result.Messages.Where(m => m.Code == "other-links"))
                {
                    checkedNotes++;
                    bad.AddRange(message.Suggestions.Select((_, i) => Replace(text, message, i)).Where(s => Translate(s).Outcome == Outcome.Failed));
                }
            }
        }

        Assert.Empty(bad);
        Assert.NotEqual(0, checkedNotes);
    }

    // R149: every query reads back as the same request, with no message that the translation did not give.
    [Theory]
    [InlineData("observations for patients with an encounter")]
    [InlineData("encounters for patients with a condition with code X")]
    [InlineData("observations whose subject is a patient with a condition")]
    [InlineData("observations for patients whose GP is a practitioner with a practitioner role with code X")]
    [InlineData("observations for patients with an encounter with an observation with code X")]
    [InlineData("patients with an observation with a specimen with a patient with an encounter with status planned")]
    [InlineData("observations for patients referred to by an encounter via patient with status planned")]
    [InlineData("observations and encounters for patients with a planned encounter")]
    public void A_has_after_a_chain_reads_back(string text)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var result = new SearchTranslator(version, new TranslatorOptions { Clock = FixedClock.Default }).Translate(text);
            Assert.NotEqual(Outcome.Failed, result.Outcome);
            foreach (var reading in result.Readings)
            {
                var (request, messages) = QueryReader.Read(reading.Query.Readable, FhirDefinitions.For(version));
                Assert.Equal(reading.Request, request);
                var own = RequestValidator.Validate(reading.Request, FhirDefinitions.For(version)).Select(m => m.Code).ToList();
                Assert.All(messages, m => Assert.Contains(m.Code, own));
            }

            if (result.Outcome == Outcome.Success)
            {
                Assert.Equal(version == FhirVersion.R5 ? 0 : 1, result.Messages.Count(m => m.Code == "has-after-chain"));
            }
        }
    }

    [Fact]
    public void For_a_type_and_an_id_is_ambiguous_when_the_links_are() =>
        Assert.Equal(["Task?owner=Practitioner/5", "Task?requester=Practitioner/5"], Readings("tasks for practitioner 5"));

    [Fact]
    public void For_a_type_and_an_id_never_chooses_a_direction_silently() =>
        Assert.Equal(["Observation?_has:Encounter:reason-reference:_id=5", "Observation?encounter=5"], Readings("observations for encounter 5"));

    [Theory]
    [InlineData("patients for value set 5")]
    [InlineData("patients for value sets with url http://a.org/")]
    public void For_types_with_no_link_fails(string text) => FailedWith(text, "no-link");

    // R56: which phrases make a noun.
    [Theory]
    [InlineData("patients with observations with code X")]
    [InlineData("patients who have an observation with code X")]
    [InlineData("patients that have an observation with code X")]
    [InlineData("patients having an observation with code X")]
    [InlineData("patients for an observation with code X")]
    [InlineData("patients for observations with code X")]
    [InlineData("patients with an observation whose code is X")]
    [InlineData("patients referred to by an observation with code X")]
    [InlineData("patients with an Observation with code X")]
    [InlineData("patients WITH AN observation WITH code X")]
    public void Phrases_for_a_linked_observation(string text) => Assert.Equal("Patient?_has:Observation:patient:code=X", Query(text));

    [Theory]
    [InlineData("patients with a GP named Jones", "Patient?general-practitioner.name=Jones")]
    [InlineData("patients with a general practitioner named Jones", "Patient?general-practitioner.name=Jones")]
    [InlineData("patients whose GP is named Jones", "Patient?general-practitioner.name=Jones")]
    [InlineData("patients whose GP's name is Jones", "Patient?general-practitioner.name=Jones")]
    [InlineData("patients whose general practitioner's name is Jones", "Patient?general-practitioner.name=Jones")]
    [InlineData("observations whose subject is born after 1980", "Observation?subject.birthdate=gt1980")]
    [InlineData("observations whose patient's GP's name is Jones", "Observation?patient.general-practitioner.name=Jones")]
    [InlineData("observations whose patient's name is Smith", "Observation?patient.name=Smith")]
    [InlineData("encounters whose service provider's name is Acme", "Encounter?service-provider.name=Acme")]
    [InlineData("claims whose care team's name is Jones", "Claim?care-team.name=Jones")]
    public void A_reference_parameter_makes_a_chain(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("patients with a GP named Jones", "a GP")]
    [InlineData("patients whose GP is named Jones", "GP is")]
    [InlineData("patients whose GP's name is Jones", "GP's")]
    public void A_chain_with_no_type_suggests_the_type(string text, string at)
    {
        var message = Assert.Single(Success(text).Messages);
        Assert.Equal("chain-target-unclear", message.Code);
        Assert.Equal(at, At(text, message));
        Assert.Equal(
            ["Patient?general-practitioner:Organization.name=Jones", "Patient?general-practitioner:Practitioner.name=Jones"],
            message.Suggestions.Select((_, i) => Query(Replace(text, message, i))));
    }

    [Theory]
    [InlineData("observations with specimen 5", "Observation?specimen=5")]
    [InlineData("observations with encounter 5", "Observation?encounter=5")]
    [InlineData("observations with a specimen", "Observation?specimen:missing=false")]
    [InlineData("diagnostic reports with media 5", "DiagnosticReport?media=5")]
    public void A_word_that_is_a_type_and_a_parameter_is_a_noun_after_an_article(string text, string query) => Assert.Equal(query, Query(text));

    // The care team of a Claim is not a CareTeam, so "a care team" is linked to no claim.
    [Theory]
    [InlineData("claims with a care team with id 5", "a care team")]
    [InlineData("claims with a care team named Jones", "a care team")]
    [InlineData("claims with a care team", "a care team")]
    [InlineData("claims with an active care team named Jones", "care team")]
    public void A_word_that_is_a_type_and_a_parameter_for_other_types_is_the_type(string text, string at)
    {
        var message = FailedWith(text, "no-link");
        Assert.Equal(at, At(text, message));
        Assert.Contains("CareTeam", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_that_the_parameter_of_its_name_cannot_refer_to_suggests_those_it_can()
    {
        const string text = "claims with a care team whose id is 5";
        var message = FailedWith(text, "no-link");
        Assert.Equal(
            [
                "Claim?care-team:Organization._id=5",
                "Claim?care-team:Practitioner._id=5",
                "Claim?care-team:PractitionerRole._id=5",
            ],
            message.Suggestions.Select((_, i) => Query(Replace(text, message, i))));
    }

    [Theory]
    [InlineData("patients with a GP", "with any GP")]
    [InlineData("patients with a GP and named Smith", "with any GP")]
    public void A_reference_parameter_with_nothing_after_it_is_an_error(string text, string suggestion) =>
        Assert.Equal([suggestion], FailedWith(text, "missing-value").Suggestions);

    [Fact]
    public void A_clause_of_whose_is_does_not_go_to_another_noun() =>
        Assert.Equal(Outcome.Failed, Translate("patients whose organization is born after 1980").Outcome);

    [Theory]
    [InlineData("patients with an observaton with code X", "observaton", "observation")]
    [InlineData("observations for patiens named Smith", "patiens", "patients")]
    public void A_misspelt_noun_has_a_suggestion(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "unknown-resource");
        Assert.Equal(at, At(text, message));
        Assert.Contains(suggestion, message.Suggestions);
    }

    [Theory]
    [InlineData("patients with observation with code X", "observation")]
    [InlineData("patients with an encounter with status finished and observation with code X", "observation")]
    public void A_noun_with_no_article_suggests_one(string text, string at)
    {
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal(at, At(text, message));
        Assert.Equal(["an observation"], message.Suggestions);
        Assert.NotEqual(Outcome.Failed, Translate(Replace(text, message)).Outcome);
    }

    // R57: a noun with nothing after it.
    [Theory]
    [InlineData("patients with an observation", "Patient?_has:Observation:patient:_id:missing=false", "with an observation")]
    [InlineData("patients with any observation", "Patient?_has:Observation:patient:_id:missing=false", "with any observation")]
    [InlineData("patients with observations and gender male", "Patient?_has:Observation:patient:_id:missing=false&gender=male", "with observations")]
    [InlineData("observations for practitioners", "Observation?performer:Practitioner._id:missing=false", "for practitioners")]
    [InlineData("patients with an observation with an audit event via entity", "Patient?_has:Observation:patient:_has:AuditEvent:entity:_id:missing=false", "with an audit event via entity")]
    public void A_noun_alone_means_that_one_exists(string text, string query, string at)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code == "exists-by-id");
        Assert.Equal(Severity.Note, message.Severity);
        Assert.Equal(at, At(text, message));
    }

    [Theory]
    [InlineData("observations for patients", "Observation?patient:missing=false")]
    [InlineData("observations with a specimen and status final", "Observation?specimen:missing=false&status=final")]
    [InlineData("patients with an organization and named Smith", "Patient?organization:missing=false&name=Smith")]
    public void A_noun_alone_with_one_target_type_needs_no_id(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == "exists-by-id");
    }

    // R58: absence.
    [Theory]
    [InlineData("patients without observations", "without observations")]
    [InlineData("patients without any observations", "without any observations")]
    [InlineData("patients with no observations", "with no observations")]
    [InlineData("patients who have no encounter", "who have no encounter")]
    [InlineData("patients named Smith and without a condition", "without a condition")]
    [InlineData("patients without a value set", "without a value set")]
    [InlineData("encounters for patients without an observation", "without an observation")]
    public void Absence_of_a_linked_record_cannot_be_searched(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "cannot-search-for-absence")));

    [Theory]
    [InlineData("observations without a specimen", "Observation?specimen:missing=true")]
    [InlineData("patients with an observation without a specimen", "Patient?_has:Observation:patient:specimen:missing=true")]
    [InlineData("observations with no encounter", "Observation?encounter:missing=true")]
    public void Absence_of_a_parameter_is_missing(string text, string query) => Assert.Equal(query, Query(text));

    // R62: the errors of R50 go away, and the suggestions of word-used-as-id work.
    [Theory]
    [InlineData("observations for patients born after 1980", "Observation?patient.birthdate=gt1980")]
    [InlineData("encounters for patients born after 1980", "Encounter?patient.birthdate=gt1980")]
    [InlineData("observations for patients aged over 60", "Observation?patient.birthdate=le1965-12-15")]
    [InlineData("observations for patients older than 60", "Observation?patient.birthdate=le1965-12-15")]
    [InlineData("observations for a patient born after 1980", "Observation?patient.birthdate=gt1980")]
    public void Clauses_after_for(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("observations for patient born after 1980", "patient", "observations for a patient born after 1980")]
    [InlineData("observations for patient aged over 60", "patient", "observations for a patient aged over 60")]
    [InlineData("observations for patient today", "patient", "observations for a patient today")]
    [InlineData("observations for patient older than 60", "patient", "observations for a patient older than 60")]
    [InlineData("observations for patient named Smith", "patient", "observations for a patient named Smith")]
    [InlineData("observations for patient", "patient", "observations for a patient")]
    [InlineData("observations for Device/5", "Device/5", "observations for device 5")]
    [InlineData("observations for patients gender male", "patients gender", "observations for patients with gender male")]
    [InlineData("observations for patient gender male", "patient gender", "observations for a patient with gender male")]
    [InlineData("patients referred to by observation with code X", "observation", "patients referred to by an observation with code X")]
    [InlineData("patients referred to by encounter", "encounter", "patients referred to by an encounter")]
    [InlineData("observations for patient 23 and practitioner 5", "practitioner", "observations for patient 23 and for practitioner 5")]
    [InlineData("patients with a practitioner Jones", "Jones", "patients with a practitioner named Jones")]
    [InlineData("patients with a GP Jones", "Jones", "patients with a GP named Jones")]
    public void An_id_or_a_noun_in_the_wrong_form_suggests_the_right_one(string text, string at, string suggested)
    {
        var result = Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        var message = Assert.Single(result.Messages);
        Assert.Equal(at, At(text, message));
        Assert.Equal(suggested, Replace(text, message));
        Success(suggested);
    }

    // R151: what is suggested here can be about the observation or the patients.
    [Fact]
    public void An_id_in_the_wrong_form_after_a_linked_noun_suggests_an_ambiguous_text()
    {
        const string text = "patients with an observation with practitioner 5";
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal("with practitioner", At(text, message));
        Assert.Equal("patients with an observation for practitioner 5", Replace(text, message));
    }

    [Fact]
    public void For_an_id_after_a_linked_noun_is_ambiguous()
    {
        var result = Translate("patients with an observation for practitioner 5");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(
            [
                "Patient?_has:Observation:patient:performer=Practitioner/5",
                "Patient?_has:Observation:patient:_id:missing=false&general-practitioner=Practitioner/5",
            ],
            result.Readings.Select(r => r.Query.Readable));
    }

    [Theory]
    [InlineData("patients referred to by a dog", "dog")]
    [InlineData("practitioners with a GP role", "GP")]
    [InlineData("patients with an observation namd Smith", "namd")]
    public void A_word_that_cannot_be_a_noun_gets_no_suggestion_that_fails(string text, string at)
    {
        var message = Assert.Single(Translate(text).Messages);
        Assert.Equal(at, At(text, message));
        Assert.Empty(message.Suggestions);
    }

    // With no type named, the code can be one of any type that the parameter refers to.
    [Theory]
    [InlineData("appointments whose actor's status is suspended", "Appointment?actor.status=suspended")]
    [InlineData("appointments with an actor with status active or suspended", "Appointment?actor.status=active,suspended")]
    [InlineData("communications whose recipient's type is prov", "Communication?recipient.type=prov")]
    [InlineData("observations whose focus's status is final", "Observation?focus.status=final")]
    public void An_untyped_chain_takes_the_codes_of_every_type(string text, string query) => Assert.Contains(query, All(text));

    // Some types that a focus can refer to take any code as a status, but "final" is a code of others.
    [Theory]
    [InlineData("observations whose focus's status is final", false)]
    [InlineData("observations whose focus's status is banana", true)]
    public void A_code_of_one_type_is_not_a_word_used_as_a_code(string text, bool warns) =>
        Assert.Equal(warns, Success(text).Messages.Any(m => m.Code == "word-used-as-code"));

    [Fact]
    public void An_untyped_chain_refuses_a_code_of_no_type()
    {
        var message = FailedWith("appointments whose actor's status is suspendd", "unknown-code");
        Assert.Equal(["suspended"], message.Suggestions);
        FailedWith("appointments whose actor is (a device with status suspended)", "unknown-code");
    }

    private static IEnumerable<string> All(string text) =>
        Translate(text) is { Outcome: Outcome.Success, Query: { } query } ? [query.Readable] : Translate(text).Readings.Select(r => r.Query.Readable);

    // A word that comes before a value is quoted in the text that searches by name.
    [Theory]
    [InlineData("observations for patients containing", "Observation?patient.name=containing")]
    public void A_keyword_used_as_an_id_is_quoted_as_a_name(string text, string query)
    {
        var message = Assert.Single(Success(text).Messages, m => m.Code == "word-used-as-id");
        Assert.Equal(query, Query(Replace(text, message)));
    }

    // "either" starts conditions, so it is not an id.
    [Theory]
    [InlineData("observations for patient either")]
    [InlineData("observations for patient either with status final or with code X")]
    public void Either_is_not_an_id(string text) =>
        Assert.Equal("observations for a patient", text[..FailedWith(text, "missing-value").Start] + FailedWith(text, "missing-value").Suggestions[0]);

    [Fact]
    public void The_note_about_a_shared_type_has_the_right_article() =>
        Assert.Contains(Success("patients for observation 5 or 6").Messages, m => m.Text.Contains("id of an Observation", StringComparison.Ordinal));

    [Theory]
    [InlineData("patients with GP Smith", "patients with a GP named Smith", "Patient?general-practitioner.name=Smith")]
    [InlineData("patients named Jones and GP Smith", "patients named Jones and with a GP named Smith", "Patient?name=Jones&general-practitioner.name=Smith")]
    [InlineData("patients whose GP is Smith", "patients whose GP is named Smith", "Patient?general-practitioner.name=Smith")]
    [InlineData("observations for patient Smith", "observations for patients named Smith", "Observation?patient.name=Smith")]
    [InlineData("observations for practitioner Smith via focus", "observations for practitioners via focus named Smith", "Observation?focus:Practitioner.name=Smith")]
    [InlineData("organizations with endpoint Acme", "organizations whose endpoint is named Acme", "Organization?endpoint.name=Acme")]
    public void A_word_used_as_an_id_suggests_a_name(string text, string suggested, string query)
    {
        var message = Assert.Single(Success(text).Messages, m => m.Code == "word-used-as-id");
        Assert.Equal(suggested, Replace(text, message));
        Assert.Equal(query, Query(suggested));
    }

    [Theory]
    [InlineData("observations for encounter Smith via encounter")]
    [InlineData("observations with encounter Smith")]
    [InlineData("observations for patient 23 or Smith")]
    public void A_word_used_as_an_id_has_no_suggestion_where_none_works(string text) =>
        Assert.Empty(Assert.Single(Success(text).Messages, m => m.Code == "word-used-as-id").Suggestions);

    [Fact]
    public void Every_suggestion_of_word_used_as_id_translates()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var names = new ResourceNames(definitions.ResourceTypes);
        var bad = new List<string>();
        foreach (var type in definitions.ResourceTypes)
        {
            var texts = definitions.ParametersFor(type).Where(p => p.Type == ParameterType.Reference).Select(p => $"{names.Plural(type)} with {p.Code} Smith")
                .Concat(NamedTypes.Select(t => $"{names.Plural(type)} for {t} Smith"));
            foreach (var text in texts)
            {
                var result = Translate(text);
                foreach (var message in result.Messages.Where(m => m.Code == "word-used-as-id" && m.Suggestions.Count > 0))
                {
                    var suggested = Replace(text, message);
                    if (Translate(suggested) is not { Outcome: Outcome.Success } read || !read.Query!.Readable.Contains("name=Smith", StringComparison.Ordinal))
                    {
                        bad.Add(suggested);
                    }
                }
            }
        }

        Assert.Empty(bad);
    }

    // Every link of every pair has a phrase with one reading, for the English writer.
    [Fact]
    public void Every_link_has_a_phrase_with_one_reading()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var names = new ResourceNames(definitions.ResourceTypes);
        string[] types = ["Patient", "Observation", "Encounter", "Condition", "Practitioner", "Task", "Group", "Organization", "AuditEvent", "Claim"];
        var bad = new List<string>();
        foreach (var from in types)
        {
            foreach (var to in types)
            {
                foreach (var link in LinkResolver.AllLinks(definitions, from, to))
                {
                    var code = link.Parameter.Code;
                    var text = link.Reverse
                        ? $"{names.Plural(from)} referred to by (a {to} via {code} with _id 5)"
                        : $"{names.Plural(from)} whose {code} is (a {to} with _id 5)";
                    var result = Translate(text);
                    var start = link.Reverse ? $"{from}?_has:{to}:{code}:_id=5" : $"{from}?{code}";
                    if (result.Outcome != Outcome.Success || !result.Query!.Readable.StartsWith(start, StringComparison.Ordinal) || !result.Query.Readable.EndsWith("_id=5", StringComparison.Ordinal))
                    {
                        bad.Add($"{text}: {Describe(result)}");
                    }
                }
            }
        }

        Assert.Empty(bad);
    }

    // The limits.
    [Fact]
    public void Deep_nesting_is_quick_and_does_not_overflow()
    {
        string[] texts =
        [
            "patients with " + string.Join(" with ", Enumerable.Repeat("an observation via subject with a patient via subject", 25)),
            "patients " + string.Concat(Enumerable.Repeat("with (an observation for (a patient ", 100)) + new string(')', 200),
            "patients " + string.Concat(Enumerable.Repeat("with (an observation for (a patient ", 5_000)),
            "patients with " + new string('(', 10_000) + "an observation" + new string(')', 10_000),
            "patients whose " + string.Concat(Enumerable.Repeat("link's ", 5_000)) + "name is Smith",
            "observations for patients named " + string.Join(" or ", Enumerable.Range(0, 2_000).Select(i => $"N{i}")),
            "observations for patients with identifier " + string.Join(" or identifier ", Enumerable.Range(0, 1_000)),
            "patients with an observation " + string.Concat(Enumerable.Repeat("and with an observation ", 50)) + "and gendr male",
        ];
        foreach (var text in texts)
        {
            var watch = Stopwatch.StartNew();
            Translate(text);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{text[..60]} took {watch.Elapsed}.");
        }
    }
}
