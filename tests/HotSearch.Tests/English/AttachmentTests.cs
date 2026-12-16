using HotSearch.Definitions;
using HotSearch.English;

namespace HotSearch.Tests.English;

// Which noun a clause belongs to: the open nouns, commas, brackets, "and a T", dates with no name, and the noun ids. The
// clock is 2026-12-15T09:00Z, in UTC.
public class AttachmentTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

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
        return message;
    }

    private static string Describe(Translation result) =>
        result.Query?.Readable + " " + string.Join("; ", result.Readings.Select(r => r.Query.Readable)) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    private static string Replace(string text, Message message, int suggestion = 0) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[suggestion], text.AsSpan(message.Start + message.Length));

    private static Draft Parse(string text) => Assert.Single(ParseAll(text));

    private static List<Draft> ParseAll(string text)
    {
        var vocabulary = new Vocabulary(FhirDefinitions.For(FhirVersion.R4), new TranslatorOptions());
        var (tokens, _) = Tokenizer.Tokenize(text);
        return [.. new EnglishParser(vocabulary, text, tokens, FixedClock.Default.GetUtcNow()).Parse()];
    }

    // The brief.
    [Fact]
    public void A_parameter_of_two_open_nouns_is_ambiguous() =>
        Assert.Equal(
            ["Observation?patient.name=Smith&identifier=X", "Observation?patient.name=Smith&patient.identifier=X"],
            Readings("observations for patients named Smith with identifier X"));

    [Theory]
    [InlineData("observations for patients named Smith, with identifier X", "Observation?patient.name=Smith&identifier=X")]
    [InlineData("observations for (patients named Smith with identifier X)", "Observation?patient.name=Smith&patient.identifier=X")]
    [InlineData("patients with an observation with code X and status final", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:status=final")]
    public void Translates(string text, string query) => Assert.Equal(query, Query(text));

    // R59: open nouns.
    [Theory]
    [InlineData("patients with an observation with code X and gender male", "Patient?_has:Observation:patient:code=X&gender=male")]
    [InlineData("patients with an observation with gender male", "Patient?_has:Observation:patient:_id:missing=false&gender=male")]
    [InlineData("observations for patients named Smith with status final", "Observation?patient.name=Smith&status=final")]
    [InlineData("observations for patients named Smith or Jones with status final or amended", "Observation?patient.name=Smith,Jones&status=final,amended")]
    [InlineData("patients with an observation with code X, Y or Z and status final", "Patient?_has:Observation:patient:code=X,Y,Z&_has:Observation:patient:status=final")]
    [InlineData("observations for patients named Smith, Jones or Brown, with status final", "Observation?patient.name=Smith,Jones,Brown&status=final")]
    [InlineData("patients with an observation with code X, named Smith", "Patient?_has:Observation:patient:code=X&name=Smith")]
    [InlineData("patients with an observation with code X, and named Smith", "Patient?_has:Observation:patient:code=X&name=Smith")]
    public void A_clause_goes_to_the_open_noun_that_has_the_parameter(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_clause_of_an_outer_noun_closes_the_nouns_inside_it() =>
        Assert.Equal("gender", At(
            "observations for patients named Smith with status final and gender male",
            FailedWith("observations for patients named Smith with status final and gender male", "unknown-parameter")));

    [Fact]
    public void A_clause_straight_after_a_noun_can_still_belong_to_another() =>
        Assert.Equal(
            ["Observation?patient.identifier=X", "Observation?patient:missing=false&identifier=X"],
            Readings("observations for patients with identifier X"));

    // Words that describe the noun straight before them.
    [Theory]
    [InlineData("patients with a practitioner named Jones", "Patient?general-practitioner:Practitioner.name=Jones")]
    [InlineData("patients with a practitioner whose name is Jones", "Patient?general-practitioner:Practitioner.name=Jones")]
    [InlineData("observations for patients whose identifier is X", "Observation?patient.identifier=X")]
    [InlineData("patients with an observation born after 1980", "Patient?_has:Observation:patient:_id:missing=false&birthdate=gt1980")]
    public void Some_words_describe_the_noun_before_them(string text, string query) => Assert.Equal(query, Query(text));

    // R151: "for" can also go on about an outer noun that is linked to the type.
    [Theory]
    [InlineData(
        "encounters with a practitioner for patient 5",
        "Encounter?practitioner._has:Patient:general-practitioner:_id=5", "Encounter?practitioner:missing=false&patient=5")]
    [InlineData(
        "observations with a device for patient 5",
        "Observation?device:Device._id:missing=false&patient=5", "Observation?device:Device.patient=5")]
    [InlineData(
        "encounters with a service provider for patient 5",
        "Encounter?service-provider._has:Patient:organization:_id=5", "Encounter?service-provider:missing=false&patient=5")]
    [InlineData(
        "encounters with a practitioner for patients named Smith",
        "Encounter?practitioner._has:Patient:general-practitioner:name=Smith", "Encounter?practitioner:missing=false&patient.name=Smith")]
    [InlineData(
        "observations for patients for organization 7",
        "Observation?patient.organization=7", "Observation?patient:missing=false&performer=Organization/7")]
    public void For_after_a_noun_can_be_about_an_outer_noun(string text, params string[] readings) =>
        Assert.Equal(readings, Readings(text));

    // No outer noun is linked to the type, or the noun is closed or in brackets.
    [Theory]
    [InlineData("practitioners with a practitioner role for healthcare service 5", "Practitioner?_has:PractitionerRole:practitioner:service=5")]
    [InlineData("encounters with (a practitioner for patient 5)", "Encounter?practitioner._has:Patient:general-practitioner:_id=5")]
    [InlineData("encounters with a practitioner, for patient 5", "Encounter?practitioner:missing=false&patient=5")]
    [InlineData("encounters for patient 5 with a practitioner", "Encounter?patient=5&practitioner:missing=false")]
    public void For_after_a_noun_is_clear_where_one_noun_can_have_it(string text, string query) => Assert.Equal(query, Query(text));

    // R212: after "for patients", so can "with a practitioner".
    [Theory]
    [InlineData(
        "encounters for female patients with a practitioner named Jones",
        "Encounter?patient.gender=female&patient.general-practitioner:Practitioner.name=Jones", "Encounter?patient.gender=female&practitioner.name=Jones")]
    [InlineData(
        "encounters for patients with a practitioner named Jones",
        "Encounter?patient.general-practitioner:Practitioner.name=Jones", "Encounter?patient:missing=false&practitioner.name=Jones")]
    [InlineData(
        "encounters for a female patient with an active practitioner",
        "Encounter?patient.gender=female&patient.general-practitioner:Practitioner.active=true", "Encounter?patient.gender=female&practitioner.active=true")]
    [InlineData(
        "observations for patients with an encounter",
        "Observation?patient._has:Encounter:patient:_id:missing=false",
        "Observation?patient:missing=false&_has:Encounter:reason-reference:_id:missing=false",
        "Observation?patient:missing=false&encounter:missing=false")]

    // Something is said about the observation, so the specimen can be the patient's.
    [InlineData(
        "patients with a final observation with a specimen with type X",
        "Patient?_has:Observation:patient:status=final&_has:Observation:patient:specimen.type=X", "Patient?_has:Observation:patient:status=final&_has:Specimen:patient:type=X")]
    public void With_after_a_noun_can_be_about_an_outer_noun(string text, params string[] readings)
    {
        Assert.Equal(readings, Readings(text));
        foreach (var reading in Translate(text).Readings)
        {
            Assert.Equal(reading.Query.Readable, Query(reading.English));
        }
    }

    [Theory]
    [InlineData("patients with an observation with a specimen", "Patient?_has:Observation:patient:specimen:missing=false")]
    [InlineData("encounters for female patients with a GP named Jones", "Encounter?patient.gender=female&patient.general-practitioner.name=Jones")]
    [InlineData("encounters for female patients named Jones", "Encounter?patient.gender=female&patient.name=Jones")]
    [InlineData("patients with an active practitioner named Jones", "Patient?general-practitioner:Practitioner.active=true&general-practitioner:Practitioner.name=Jones")]
    [InlineData("encounters for female patients whose GP is a practitioner named Jones", "Encounter?patient.gender=female&patient.general-practitioner:Practitioner.name=Jones")]
    [InlineData("encounters for (female patients with a practitioner named Jones)", "Encounter?patient.gender=female&patient.general-practitioner:Practitioner.name=Jones")]
    [InlineData("encounters for (female patients) with a practitioner named Jones", "Encounter?patient.gender=female&practitioner.name=Jones")]
    public void With_after_a_noun_is_clear_where_one_noun_can_have_it(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("patients with an observation with code X, status final", "X, status", "X and status")]
    [InlineData("patients with an observation with code X, and status final", "X, and status", "X and status")]
    [InlineData("patients with an observation with code X, with status final", "X, with", "X and with")]
    [InlineData("observations for patients with gender male, named Smith", "male, named", "male and named")]
    public void A_clause_after_a_comma_that_only_the_closed_noun_has_says_so(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal(at, At(text, message));
        Assert.Equal([suggestion], message.Suggestions);
        Assert.Contains("comma", message.Text, StringComparison.Ordinal);
        Success(Replace(text, message));
    }

    // Brackets.
    [Theory]
    [InlineData("patients with (an observation with code X and identifier Y) and identifier Z", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:identifier=Y&identifier=Z")]
    [InlineData("patients with (an observation with code X, identifier Y), identifier Z", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:identifier=Y&identifier=Z")]
    [InlineData("observations for (patients) with identifier X", "Observation?patient:missing=false&identifier=X")]
    [InlineData("observations for (a patient named Smith)", "Observation?patient.name=Smith")]
    [InlineData("observations for ((patients named Smith) with identifier X)", "Observation?patient.name=Smith&patient.identifier=X")]
    [InlineData("encounters whose diagnosis is (a condition with identifier X)", "Encounter?diagnosis:Condition.identifier=X")]
    [InlineData("patients referred to by (an observation via performer with identifier X)", "Patient?_has:Observation:performer:identifier=X")]
    [InlineData("patients with (an observation with (an audit event via entity with agent 5) and code X)", "Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=5&_has:Observation:patient:code=X")]
    [InlineData("patients with (an observation with code X and an observation with code Y)", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:code=Y")]
    [InlineData("patients with gender male and (an observation with code X)", "Patient?gender=male&_has:Observation:patient:code=X")]
    public void Brackets_group_a_noun(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_clause_in_brackets_does_not_go_outside_them() =>
        Assert.Equal("gender", At(
            "patients with (an observation with code X and gender male)",
            FailedWith("patients with (an observation with code X and gender male)", "unknown-parameter")));

    [Theory]
    [InlineData("observations for (patients named Smith", "incomplete", "(")]
    [InlineData("observations for patients named Smith)", "unknown-word", ")")]
    [InlineData("observations for ()", "unknown-resource", ")")]
    [InlineData("observations for (", "incomplete", "(")]
    public void Bad_brackets_fail(string text, string code, string at) => Assert.Equal(at, At(text, FailedWith(text, code))[^1..]);

    // R60: and a noun.
    [Theory]
    [InlineData("patients with an observation with code X and an observation with code Y", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:code=Y")]
    [InlineData("patients with an observation with code X, an observation with code Y and an observation with code Z", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:code=Y&_has:Observation:patient:code=Z")]
    [InlineData("patients with an observation and an encounter", "Patient?_has:Observation:patient:_id:missing=false&_has:Encounter:patient:_id:missing=false")]
    [InlineData("patients with an observation with a specimen with type X and an encounter via encounter with status finished", "Patient?_has:Observation:patient:specimen.type=X&_has:Observation:patient:encounter.status=finished")]
    [InlineData("patients with an observation with a specimen with type X, and an encounter with status finished", "Patient?_has:Observation:patient:specimen.type=X&_has:Encounter:patient:status=finished")]
    [InlineData("observations for patients named Smith and a practitioner named Jones", "Observation?patient.name=Smith&performer:Practitioner.name=Jones")]
    [InlineData("patients with an observation with code X and named Smith and an encounter with status finished", "Patient?_has:Observation:patient:code=X&name=Smith&_has:Encounter:patient:status=finished")]
    [InlineData("patients with gender male and an observation with code X", "Patient?gender=male&_has:Observation:patient:code=X")]
    [InlineData("patients with an encounter with status finished and a GP named Jones", "Patient?_has:Encounter:patient:status=finished&general-practitioner.name=Jones")]
    [InlineData("patients referred to by an observation with code X and an encounter with status finished", "Patient?_has:Observation:patient:code=X&_has:Encounter:patient:status=finished")]
    public void And_a_noun_is_parallel_to_the_last(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void And_with_a_noun_can_belong_to_any_open_noun()
    {
        var readings = Readings("patients with an observation with code X and with an observation with code Y");
        Assert.Contains("Patient?_has:Observation:patient:code=X&_has:Observation:patient:code=Y", readings);
        Assert.Contains("Patient?_has:Observation:patient:code=X&_has:Observation:patient:derived-from:Observation.code=Y", readings);
    }

    [Fact]
    public void And_a_noun_after_with_on_a_noun_of_for_can_be_on_either() =>
        Assert.Equal(
            ["Observation?patient.gender=male&patient._has:Specimen:patient:type=X", "Observation?patient.gender=male&specimen.type=X"],
            Readings("observations for patients with gender male and a specimen with type X"));

    [Theory]
    [InlineData("patients named Smith and an observation with code X")]
    [InlineData("diagnostic reports whose subject is a patient named Smith and an observation with code X")]
    public void And_a_noun_with_nothing_to_be_parallel_to_suggests_with(string text)
    {
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("an observation", At(text, message));
        Assert.Equal(["with an observation"], message.Suggestions);
        Assert.NotEqual(Outcome.Failed, Translate(Replace(text, message)).Outcome);
    }

    // With nothing said about the patients yet, "and" would end the part about them too.
    [Fact]
    public void A_comma_straight_after_a_noun_is_replaced_by_with()
    {
        const string text = "observations for patients, gender male";
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal("patients, gender", At(text, message));
        Assert.Equal("Observation?patient.gender=male", Query(Replace(text, message)));
    }

    [Theory]
    [InlineData("observations with code X or starting with Y")]
    [InlineData("patients with an observation with code X or starting with Y")]
    [InlineData("patients with GP 5 or starting with 6")]
    public void Starting_with_after_or_is_checked_like_the_first_value(string text) =>
        Assert.Equal("starting with", At(text, FailedWith(text, "modifier-not-allowed")));

    // Parallel to the encounter, it would be linked to the patient, which no parameter does.
    [Fact]
    public void And_a_noun_that_only_an_open_noun_is_linked_to_suggests_with()
    {
        const string text = "patients with an encounter with status finished and a location named Ward";
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("a location", At(text, message));
        Assert.Equal("Patient?_has:Encounter:patient:status=finished&_has:Encounter:patient:location.name=Ward", Query(Replace(text, message)));
    }

    [Theory]
    [InlineData("patients with an observation with code X or a condition with code Y")]
    [InlineData("patients with an observation with code X or status final")]
    [InlineData("patients with an observation with code X or named Smith")]
    [InlineData("patients with an observation or a condition")]
    [InlineData("observations for patients or practitioners")]
    [InlineData("observations whose subject is a patient or a group")]
    [InlineData("observations for patients named Smith or patients named Jones")]
    [InlineData("encounters for patients named Smith or practitioners named Jones")]
    [InlineData("diagnostic reports for patients named Smith or encounters")]
    [InlineData("patients with an observation with code X or observations with code Y")]
    [InlineData("observations for patient 5 or patients named Jones")]
    [InlineData("observations for patients with gender male or female patients")]
    [InlineData("observations for patients named Smith or female patients named Jones")]
    [InlineData("observations for patients named Smith or (patients named Jones)")]
    public void Or_between_nouns_or_their_clauses_is_an_error(string text) => FailedWith(text, "or-needs-filter");

    [Theory]
    [InlineData("observations for patients named Smith or for patients named Jones", "Observation?patient.name=Smith,Jones")]
    [InlineData("observations for patients named Smith or a female patient named Jones", "Observation?_filter=patient.name sw \"Smith\" or (patient.gender eq female and patient.name sw \"Jones\")")]
    public void Or_between_the_same_links_is_about_each(string text, string query) => Assert.Equal(query, Query(text));

    // Both identifiers are of the observation, or both of the patient. "and" is near, so it can join first (R198).
    [Fact]
    public void Or_and_the_same_parameter_stays_on_its_noun() =>
        Assert.Equal(
            [
                "Observation?_filter=(patient.gender eq male and identifier eq X) or identifier eq Y",
                "Observation?_filter=(patient.gender eq male and patient.identifier eq X) or patient.identifier eq Y",
                "Observation?patient.gender=male&identifier=X,Y",
                "Observation?patient.gender=male&patient.identifier=X,Y",
            ],
            Readings("observations for patients with gender male and identifier X or identifier Y"));

    // R61: dates with no name.
    [Theory]
    [InlineData("observations for patients named Smith after 2020", "Observation?patient.name=Smith&date=gt2020")]
    [InlineData("patients with an observation after 2020", "Patient?_has:Observation:patient:date=gt2020")]
    [InlineData("patients with an observation with code X after 2020", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:date=gt2020")]
    [InlineData("observations for patients after 2020", "Observation?patient:missing=false&date=gt2020")]
    [InlineData("patients with an observation with value over 5 after 2020", "Patient?_has:Observation:patient:value-quantity=gt5&_has:Observation:patient:date=gt2020")]
    [InlineData("patients with an observation today", "Patient?_has:Observation:patient:date=2026-12-15")]
    [InlineData("observations for patients born after 1980 and before 1990", "Observation?patient.birthdate=gt1980&patient.birthdate=lt1990")]
    [InlineData("observations for patients born after 1980, before 1990", "Observation?patient.birthdate=gt1980&date=lt1990")]
    [InlineData("patients with an observation with value over 5 and under 10", "Patient?_has:Observation:patient:value-quantity=gt5&_has:Observation:patient:value-quantity=lt10")]
    [InlineData("observations whose subject's name is Smith after 2020", "Observation?subject.name=Smith&date=gt2020")]
    public void A_date_with_no_name_goes_to_the_noun_with_one_clear_date(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_date_with_no_name_is_ambiguous_when_two_nouns_have_one() =>
        Assert.Equal(
            ["Observation?encounter.date=gt2020", "Observation?encounter:missing=false&date=gt2020"],
            Readings("observations whose encounter is an encounter after 2020"));

    // A date with no "and" before it, or a date after an age, can be the date of the outer noun too.
    [Theory]
    [InlineData("observations for patients born after 1980 after 2020", "Observation?patient.birthdate=gt1980&date=gt2020", "Observation?patient.birthdate=gt1980&patient.birthdate=gt2020")]
    [InlineData("procedures for patients aged 18 and over and in 2023", "Procedure?patient.birthdate=le2008-12-15&date=2023", "Procedure?patient.birthdate=le2008-12-15&patient.birthdate=2023")]
    public void A_date_after_a_date_of_an_inner_noun_can_be_ambiguous(string text, params string[] readings) =>
        Assert.Equal(readings, Readings(text));

    [Fact]
    public void Nouns_with_several_dates_are_used_only_when_none_has_one_clear_date() =>
        Assert.Equal(
            [
                "Condition?patient.name=Smith&abatement-date=gt2020",
                "Condition?patient.name=Smith&onset-date=gt2020",
                "Condition?patient.name=Smith&recorded-date=gt2020",
            ],
            Readings("conditions for patients named Smith after 2020"));

    [Fact]
    public void A_comparison_after_an_or_list_stays_unclear_on_its_noun() =>
        FailedWith("observations for patients born after 2000 or before 1950 and after 1940", "and-or-unclear");

    // "without an encounter" after patients is about the patients, which FHIR cannot say.
    [Fact]
    public void Absence_does_not_go_silently_to_an_outer_noun()
    {
        const string text = "observations for patients without an encounter";
        var message = FailedWith(text, "cannot-search-for-absence");
        Assert.Equal("Observation?patient:missing=false&encounter:missing=true", Query(Replace(text, message)));
    }

    // Notes and warnings about the noun they belong to.
    [Fact]
    public void Not_on_a_linked_noun_names_its_type()
    {
        var message = Assert.Single(Success("patients with an observation with status not final").Messages, m => m.Code != "other-links");
        Assert.Equal("not-includes-missing", message.Code);
        Assert.Contains("observations with no status", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void With_any_on_another_noun_does_not_take_away_the_note_of_not() =>
        Assert.Contains(
            Success("patients with (an observation with status not final) and (an observation with any status)").Messages,
            m => m.Code == "not-includes-missing");

    [Fact]
    public void Two_records_can_have_a_value_and_no_value() =>
        Assert.DoesNotContain(
            Success("patients with (an observation without a code) and (an observation with code X)").Messages,
            m => m.Code == "missing-with-value");

    // R173: "named" after a noun with no name goes to an outer noun, and never silently. The comma form is the same
    // search without the warning.
    [Theory]
    [InlineData("patients with an observation named Smith", "named Smith", "patient", "an observation")]
    [InlineData("patients with an observation with code X named Smith", "named Smith", "patient", "an observation")]
    [InlineData("patients with an observation with a specimen named Smith", "named Smith", "patient", "a specimen")]
    [InlineData("patients with a final observation named Smith", "named Smith", "patient", "an observation")]
    [InlineData("patients with observations named Smith", "named Smith", "patient", "an observation")]
    [InlineData("patients referred to by an encounter named Smith", "named Smith", "patient", "an encounter")]
    [InlineData("claims for (patients with a care team named Jones)", "named Jones", "patient", "a care team")]
    [InlineData("patients with an observation named exactly Smith", "named exactly Smith", "patient", "an observation")]
    [InlineData("patients with an observation named Smith or Jones", "named Smith or Jones", "patient", "an observation")]
    [InlineData("patients with an observation named Smith with gender male", "named Smith", "patient", "an observation")]
    [InlineData("patients with an observation with code X and named Smith", "and named Smith", "patient", "an observation")]
    [InlineData("patients with an observation with code \"and\" named Smith", "named Smith", "patient", "an observation")]
    [InlineData("patients and practitioners with an observation via performer named Smith", "named Smith", "patient or practitioner", "an observation")]
    public void A_name_after_a_noun_with_no_name_warns(string text, string at, string owner, string nameless)
    {
        var result = Success(text);
        var message = Assert.Single(result.Messages, m => m.Code == "clause-of-outer");
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(at, At(text, message));
        Assert.Equal($"\"named\" is read as the name of the {owner}, because {nameless} cannot be searched by name.", message.Text);
        Assert.Equal([", " + at], message.Suggestions);
        var comma = Success(Replace(text, message));
        Assert.Equal(result.Query!.Readable, comma.Query!.Readable);
        Assert.DoesNotContain(comma.Messages, m => m.Code == "clause-of-outer");
    }

    // A comma would end the part about the patients too, and a claim has no name.
    [Theory]
    [InlineData("claims for patients named Smith with a care team named Jones", "a care team", "Claim?patient.name=Smith&patient._has:CareTeam:patient:_id:missing=false&patient.name=Jones")]
    [InlineData("claims for patients with a care team named Jones", "a care team", "Claim?patient._has:CareTeam:patient:_id:missing=false&patient.name=Jones")]
    public void A_name_that_a_comma_would_move_warns_with_no_suggestion(string text, string nameless, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code == "clause-of-outer");
        Assert.Equal("named Jones", At(text, message));
        Assert.Equal($"\"named\" is read as the name of the patient, because {nameless} cannot be searched by name.", message.Text);
        Assert.Empty(message.Suggestions);
    }

    [Theory]
    [InlineData("patients with an observation, named Smith")]
    [InlineData("patients with an observation with code X, named Smith")]
    [InlineData("patients with an observation with code X, and named Smith")]
    [InlineData("patients with (an observation with code X) named Smith")]
    [InlineData("patients with (an observation) named Smith")]
    [InlineData("patients with an observation and named Smith")]
    [InlineData("patients for observation 5, named Smith")]
    [InlineData("patients for observation 5 and named Smith")]
    [InlineData("patients named Smith with an observation")]
    [InlineData("patients with an organization named Acme")]
    [InlineData("observations for patients named Smith")]

    // Something about the patients came between.
    [InlineData("patients with an observation with gender male named Smith")]

    // The first name already closed the observation, so only that one warns.
    [InlineData("patients with an observation named Smith and named Jones", 1)]

    // Other ways to say a name, and words that can only be about a person.
    [InlineData("patients with an observation with name Smith")]
    [InlineData("patients with an observation born after 1980")]
    [InlineData("patients with an observation aged over 60")]
    [InlineData("patients with an observation older than 60")]
    [InlineData("patients with an observation younger than 60")]
    public void A_name_that_is_plainly_about_its_noun_does_not_warn(string text, int warnings = 0) =>
        Assert.Equal(warnings, Success(text).Messages.Count(m => m.Code == "clause-of-outer"));

    // "whose P" after a noun that has no P is about a noun around it, with the same warning (R189).
    [Theory]
    [InlineData("patients with an observation whose name is Smith", "whose name is Smith", "name", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&name=Smith")]
    [InlineData("encounters with a practitioner whose status is finished", "whose status is finished", "status", "encounter", "a practitioner", "Encounter?practitioner:missing=false&status=finished")]
    [InlineData("patients with an observation whose gender is male", "whose gender is male", "gender", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&gender=male")]
    [InlineData("patients with an encounter whose birth date is 1980", "whose birth date is 1980", "birth date", "patient", "an encounter", "Patient?_has:Encounter:patient:_id:missing=false&birthdate=1980")]
    [InlineData("patients with an encounter whose birth date is after 1980", "whose birth date is after 1980", "birth date", "patient", "an encounter", "Patient?_has:Encounter:patient:_id:missing=false&birthdate=gt1980")]
    [InlineData("patients with a care team whose name is Jones", "whose name is Jones", "name", "patient", "a care team", "Patient?_has:CareTeam:patient:_id:missing=false&name=Jones")]
    [InlineData("patients with an observation whose name contains eve", "whose name contains eve", "name", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&name:contains=eve")]
    [InlineData("patients with an observation whose name is Smith or Jones", "whose name is Smith or Jones", "name", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&name=Smith,Jones")]
    [InlineData("patients with an observation with code X and whose gender is male", "and whose gender is male", "gender", "patient", "an observation", "Patient?_has:Observation:patient:code=X&gender=male")]
    [InlineData("patients with an observation whose gender is male 10 per page", "whose gender is male", "gender", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&gender=male&_count=10")]
    [InlineData("claims for (patients with a care team whose gender is male)", "whose gender is male", "gender", "patient", "a care team", "Claim?patient._has:CareTeam:patient:_id:missing=false&patient.gender=male")]

    // The clause opens a noun, so the warning is about the words that say whose it is.
    [InlineData("patients with an observation whose GP is a practitioner named Jones", "whose GP is a practitioner", "GP", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&general-practitioner:Practitioner.name=Jones")]
    [InlineData("patients with an observation whose GP is (a practitioner named Jones)", "whose GP is (a practitioner", "GP", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&general-practitioner:Practitioner.name=Jones")]
    [InlineData("patients with an observation whose GP is named Jones", "whose GP is", "GP", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&general-practitioner.name=Jones")]
    [InlineData("patients with an observation whose general practitioner's gender is male", "whose general practitioner's gender is male", "general practitioner", "patient", "an observation", "Patient?_has:Observation:patient:_id:missing=false&general-practitioner.gender=male")]
    [InlineData("patients with an observation with code X and whose GP is Practitioner/5", "and whose GP is Practitioner/5", "GP", "patient", "an observation", "Patient?_has:Observation:patient:code=X&general-practitioner=Practitioner/5")]
    public void A_whose_after_a_noun_that_lacks_it_warns(string text, string at, string name, string owner, string other, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code == "clause-of-outer");
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(at, At(text, message));
        Assert.Equal($"\"whose {name}\" is read as the {name} of the {owner}, because {other} cannot be searched by {name}.", message.Text);
        Assert.Equal([", " + at], message.Suggestions);
        var comma = Success(Replace(text, message));
        Assert.Equal(query, comma.Query!.Readable);
        Assert.DoesNotContain(comma.Messages, m => m.Code == "clause-of-outer");
    }

    [Theory]
    [InlineData("patients with an observation, whose gender is male")]
    [InlineData("patients with an observation with code X, and whose gender is male")]
    [InlineData("patients with (an observation with code X) whose gender is male")]
    [InlineData("patients with an observation and whose gender is male")]
    [InlineData("encounters for patient 23, whose status is finished")]
    [InlineData("patients whose gender is male with an observation")]

    // The noun has it.
    [InlineData("patients with an observation whose status is final")]
    [InlineData("patients with an organization whose name is Acme")]
    [InlineData("patients with an observation whose encounter is an encounter with status finished")]
    [InlineData("observations whose subject's name is Smith")]
    [InlineData("encounters for patient 23 whose GP is named Jones", -1)]

    // "with" is silent.
    [InlineData("patients with an observation with gender male")]
    [InlineData("patients with an observation with birth date 1980")]

    // The first clause closed the observation, so only that one warns.
    [InlineData("patients with an observation whose gender is male and whose name is Smith", 1)]
    [InlineData("patients with an observation named Smith whose gender is male", 1)]
    public void A_whose_that_is_plainly_about_its_noun_does_not_warn(string text, int warnings = 0)
    {
        var result = Translate(text);
        Assert.Equal(warnings < 0 ? Outcome.Failed : Outcome.Success, result.Outcome);
        Assert.Equal(Math.Max(warnings, 0), result.Messages.Count(m => m.Code == "clause-of-outer"));
    }

    // A comma would end the part about the patients too.
    [Fact]
    public void A_whose_that_a_comma_would_move_warns_with_no_suggestion()
    {
        const string text = "claims for patients with a care team whose gender is male";
        var message = Assert.Single(Success(text).Messages, m => m.Code == "clause-of-outer");
        Assert.Equal("\"whose gender\" is read as the gender of the patient, because a care team cannot be searched by gender.", message.Text);
        Assert.Empty(message.Suggestions);
    }

    // A resource given by its id needs no description, so "named" and "whose" after it are about the one around it (R191).
    [Theory]
    [InlineData("patients for observation 5 named Smith", "Patient?_has:Observation:patient:_id=5&name=Smith")]
    [InlineData("patients for observation 5 or 6 named Smith", "Patient?_has:Observation:patient:_id=5,6&name=Smith")]
    [InlineData("patients for observation 5 via patient named Smith", "Patient?_has:Observation:patient:_id=5&name=Smith")]
    [InlineData("claims for patients for observation 5 named Jones", "Claim?patient._has:Observation:patient:_id=5&patient.name=Jones")]
    [InlineData("encounters for patient 23 whose status is finished", "Encounter?patient=23&status=finished")]
    [InlineData("patients for observation 5 whose gender is male", "Patient?_has:Observation:patient:_id=5&gender=male")]
    [InlineData("patients with an observation with id 5 with code X named Smith", "Patient?_has:Observation:patient:_id=5&_has:Observation:patient:code=X&name=Smith")]
    [InlineData("claims for (patients for observation 5 named Jones)", "Claim?patient._has:Observation:patient:_id=5&patient.name=Jones")]

    // The id can be that of the patient too, who then is the one named.
    [InlineData("patients with an observation with id 5 named Smith", "Patient?_has:Observation:patient:_id:missing=false&_id=5&name=Smith", "Patient?_has:Observation:patient:_id=5&name=Smith")]
    [InlineData("patients with an observation with id 5 or 6 named Smith", "Patient?_has:Observation:patient:_id:missing=false&_id=5,6&name=Smith", "Patient?_has:Observation:patient:_id=5,6&name=Smith")]
    [InlineData("patients with an observation with id 5 whose gender is male", "Patient?_has:Observation:patient:_id:missing=false&_id=5&gender=male", "Patient?_has:Observation:patient:_id=5&gender=male")]
    [InlineData("patients with an observation with id 5 and whose gender is male", "Patient?_has:Observation:patient:_id:missing=false&_id=5&gender=male", "Patient?_has:Observation:patient:_id=5&gender=male")]
    [InlineData("encounters with a patient with id 5 whose status is finished", "Encounter?patient._id=5&status=finished", "Encounter?patient:missing=false&_id=5&status=finished")]
    public void A_clause_after_a_resource_given_by_its_id_does_not_warn(string text, params string[] queries)
    {
        Assert.Equal(queries, queries.Length == 1 ? [Query(text)] : Readings(text));
        Assert.DoesNotContain(ParseAll(text).SelectMany(d => d.MessagesInOrder()), m => m.Code == "clause-of-outer");
    }

    // An id that is not straight after the resource, or no id of its own, is one more condition on it.
    [Theory]
    [InlineData("patients with an observation with code X with id 5 named Smith")]
    [InlineData("patients with an observation with any id named Smith")]
    [InlineData("patients with an observation with id not 5 named Smith")]
    public void A_clause_after_a_resource_with_another_condition_on_its_id_warns(string text) =>
        Assert.Single(ParseAll(text).SelectMany(d => d.MessagesInOrder()), m => m.Code == "clause-of-outer");

    // The resource around one given by its id is the one that a description would be about.
    [Fact]
    public void The_resource_around_one_given_by_its_id_can_lack_the_name()
    {
        var drafts = ParseAll("practitioners with an encounter with an observation with id 5 with code X named Jones");
        Assert.NotEmpty(drafts);
        Assert.All(drafts, d => Assert.Equal(
            "\"named\" is read as the name of the practitioner, because an encounter cannot be searched by name.",
            Assert.Single(d.MessagesInOrder(), m => m.Code == "clause-of-outer").Text));
    }

    // "and gender is male" after "whose status is final" is still under "whose" (R189).
    [Theory]
    [InlineData("patients with an observation whose status is final and gender is male", "and gender is male", "gender", "an observation", "Patient?_has:Observation:patient:status=final&gender=male")]
    [InlineData("patients with an observation whose status is final and gender male", "and gender male", "gender", "an observation", "Patient?_has:Observation:patient:status=final&gender=male")]
    [InlineData("patients with an observation whose status is final and code is X and gender is male", "and gender is male", "gender", "an observation", "Patient?_has:Observation:patient:status=final&_has:Observation:patient:code=X&gender=male")]
    [InlineData("patients with an observation with code X whose status is final and name is Smith or Jones", "and name is Smith or Jones", "name", "an observation", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:status=final&name=Smith,Jones")]
    [InlineData("patients with an encounter whose status is finished and birth date is after 1980", "and birth date is after 1980", "birth date", "an encounter", "Patient?_has:Encounter:patient:status=finished&birthdate=gt1980")]
    [InlineData("patients with an observation whose status is final and GP is Practitioner/5", "and GP is Practitioner/5", "GP", "an observation", "Patient?_has:Observation:patient:status=final&general-practitioner=Practitioner/5")]
    [InlineData("patients with an observation whose status is final and GP's gender is male", "and GP's gender is male", "GP", "an observation", "Patient?_has:Observation:patient:status=final&general-practitioner.gender=male")]
    public void A_second_part_under_whose_warns(string text, string at, string name, string other, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code == "clause-of-outer");
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(at, At(text, message));
        Assert.Equal($"\"{name}\" is read as the {name} of the patient, because {other} cannot be searched by {name}.", message.Text);
        Assert.Equal([", " + at], message.Suggestions);
        var comma = Success(Replace(text, message));
        Assert.Equal(query, comma.Query!.Readable);
        Assert.DoesNotContain(comma.Messages, m => m.Code == "clause-of-outer");
    }

    // Each part that the noun of the "whose" lacks says so.
    [Fact]
    public void Every_part_under_whose_has_its_own_warning()
    {
        const string text = "patients with an observation whose status is final and gender is male and birth date is 1980";
        Assert.Equal(
            ["and gender is male", "and birth date is 1980"],
            Success(text).Messages.Where(m => m.Code == "clause-of-outer").Select(m => At(text, m)));
    }

    [Theory]

    // The noun of the "whose" has it.
    [InlineData("patients with an observation whose status is final and code is X")]
    [InlineData("encounters whose status is finished and class is AMB")]

    // The first part already says that "whose" is about the patient, or is plainly about the patient.
    [InlineData("patients with an observation whose gender is male and birth date is 1980", 1)]
    [InlineData("patients with an observation, whose gender is male and birth date is 1980")]

    // No longer under "whose".
    [InlineData("patients with an observation whose status is final, gender is male")]
    [InlineData("patients with an observation whose status is final, and gender is male")]
    [InlineData("patients with an observation whose status is final and with gender male")]
    [InlineData("patients with an observation whose status is final with code X and gender is male")]
    [InlineData("patients with an observation whose status is final 10 per page and gender is male")]
    [InlineData("patients with (an observation whose status is final) and gender is male")]
    [InlineData("patients with an observation with status final and gender is male")]
    public void A_second_part_that_is_plainly_about_its_noun_does_not_warn(string text, int warnings = 0) =>
        Assert.Equal(warnings, Success(text).Messages.Count(m => m.Code == "clause-of-outer"));

    // Each reading has the warning that is true for it.
    [Fact]
    public void Each_reading_of_a_whose_has_its_own_warning()
    {
        var warnings = ParseAll("organizations with a patient with an observation whose name is Smith")
            .Select(d => Assert.Single(d.MessagesInOrder(), m => m.Code == "clause-of-outer")).ToList();
        Assert.Equal(
            [
                ("\"whose name\" is read as the name of the patient, because an observation cannot be searched by name.", 0),
                ("\"whose name\" is read as the name of the organization, because an observation cannot be searched by name.", 1),
            ],
            warnings.Select(w => (w.Text, w.Suggestions.Count)));
    }

    // Both readings are about the practitioners' name, so the warning is true for both.
    [Fact]
    public void Readings_that_share_the_name_share_its_warning()
    {
        const string text = "practitioners with a task named Jones";
        var result = Translate(text);
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        var message = Assert.Single(result.Messages, m => m.Code == "clause-of-outer");
        Assert.Equal("\"named\" is read as the name of the practitioner, because a task cannot be searched by name.", message.Text);
        Assert.Equal(Readings(text), Readings(Replace(text, message)));
    }

    // Each reading has the warning that is true for it. A translation gives only those that its readings share.
    [Fact]
    public void Each_reading_of_a_name_has_its_own_warning()
    {
        const string text = "organizations with a patient with an observation named Smith";
        var warnings = ParseAll(text).Select(d => Assert.Single(d.MessagesInOrder(), m => m.Code == "clause-of-outer")).ToList();
        Assert.Equal(
            [
                ("\"named\" is read as the name of the patient, because an observation cannot be searched by name.", 0),
                ("\"named\" is read as the name of the organization, because an observation cannot be searched by name.", 1),
            ],
            warnings.Select(w => (w.Text, w.Suggestions.Count)));
        Assert.Equal("Organization?_has:Patient:organization:_has:Observation:patient:_id:missing=false&name=Smith", Query(Replace(text, warnings[1])));
        Assert.Equal(2, Readings(text).Count);
    }

    // R5: each criterion keeps its noun, and each noun its parent.
    [Fact]
    public void Criteria_keep_the_noun_they_came_from()
    {
        var draft = Parse("patients with (an observation with code X and status final and an observation with code Y), named Smith");
        var nouns = draft.CriteriaInOrder().Select(c => c.Noun).ToList();
        Assert.Equal([1, 1, 2, 0], nouns.Select(n => n.Id));
        Assert.Same(nouns[0], nouns[1]);
        Assert.Same(nouns[3], nouns[0].Parent);
        Assert.Same(nouns[3], nouns[2].Parent);
        Assert.Null(nouns[3].Parent);
        Assert.Equal("patient", nouns[0].Link!.Code);
    }

    [Theory]
    [InlineData("patients with an observation with codee X", "codee")]
    [InlineData("observations for patients named Smith with statuss final", "statuss")]
    public void A_misspelt_parameter_names_the_open_nouns(string text, string at)
    {
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal(at, At(text, message));
        Assert.Contains("Patient", message.Text, StringComparison.Ordinal);
        Assert.Contains("Observation", message.Text, StringComparison.Ordinal);
        Assert.Contains(at[..^1], message.Suggestions);
    }
}
