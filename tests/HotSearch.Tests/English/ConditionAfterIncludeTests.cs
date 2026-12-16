using HotSearch.Definitions;
using HotSearch.English;

namespace HotSearch.Tests.English;

// A condition straight after an include (R190): FHIR cannot put one on what an include brings in. The clock is
// 2026-12-15T09:00Z.
public class ConditionAfterIncludeTests
{
    private const string OnInclude = "condition-on-include";
    private const string AfterInclude = "condition-after-include";
    private const string OfOuter = "clause-of-outer";

    // The longest text is off: the tests of long texts check the parser itself.
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, MaxTextLength = int.MaxValue });

    private static Translation Translate(string text) => R4.Translate(text);

    private static Translation Success(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static string Query(string text) => Success(text).Query!.Readable;

    private static Message FailedWith(string text, string code)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.True(code == message.Code, $"{text}: {message.Code} {message.Text}");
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

    private static string Replace(string text, Message message) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[0], text.AsSpan(message.Start + message.Length));

    private static void HasNoneOfThese(Translation result) =>
        Assert.DoesNotContain(result.Messages, m => m.Code is OnInclude or AfterInclude or OfOuter);

    // The words describe what they follow, and what the include brings in has what they ask for.
    [Theory]
    [InlineData("patients including the GP named Smith", "named Smith", "named", "the included resources", "patient", "Patient?name=Smith&_include=Patient:general-practitioner")]
    [InlineData("patients including the GP and named Smith", "and named Smith", "named", "the included resources", "patient", "Patient?name=Smith&_include=Patient:general-practitioner")]
    [InlineData("patients including the GP named Smith or Jones", "named Smith", "named", "the included resources", "patient", "Patient?name=Smith,Jones&_include=Patient:general-practitioner")]
    [InlineData("patients including the organization named exactly Acme with gender male", "named exactly Acme", "named", "the included organization", "patient", "Patient?name:exact=Acme&gender=male&_include=Patient:organization")]
    [InlineData("patients including the GP whose gender is male", "whose gender is male", "whose gender", "the included resources", "patient", "Patient?gender=male&_include=Patient:general-practitioner")]
    [InlineData("patients including the link born after 1980", "born after 1980", "born", "the included resources", "patient", "Patient?birthdate=gt1980&_include=Patient:link")]
    [InlineData("patients including the link aged over 60", "aged over 60", "aged", "the included resources", "patient", "Patient?birthdate=le1965-12-15&_include=Patient:link")]
    [InlineData("patients including the link older than 60", "older than 60", "older", "the included resources", "patient", "Patient?birthdate=le1965-12-15&_include=Patient:link")]
    [InlineData("patients including the link younger than 60", "younger than 60", "younger", "the included resources", "patient", "Patient?birthdate=gt1966-12-15&_include=Patient:link")]
    [InlineData("conditions including the encounter whose subject is Patient/5", "whose subject is Patient/5", "whose subject", "the included encounter", "condition", "Condition?subject=Patient/5&_include=Condition:encounter")]
    [InlineData("conditions including the encounter whose subject's name is Smith", "whose subject's name is Smith", "whose subject", "the included encounter", "condition", "Condition?subject.name=Smith&_include=Condition:encounter")]
    [InlineData("patients with an observation including the GP named Smith", "named Smith", "named", "the included resources", "patient", "Patient?_has:Observation:patient:_id:missing=false&name=Smith&_include=Patient:general-practitioner")]

    // Any noun of the include, and the last include.
    [InlineData("patients including the GP and the encounters named Smith", "named Smith", "named", "the included resources", "patient", "Patient?name=Smith&_include=Patient:general-practitioner&_revinclude=Encounter:patient")]
    [InlineData("patients including the encounters including the organization named Smith", "named Smith", "named", "the included organization", "patient", "Patient?name=Smith&_revinclude=Encounter:patient&_include=Patient:organization")]
    public void A_description_of_what_an_include_brings_in_is_an_error(string text, string at, string words, string what, string owner, string query)
    {
        var message = FailedWith(text, OnInclude);
        Assert.Equal(at, At(text, message));
        Assert.Equal(
            $"\"{words}\" straight after an include is about {what}, but an include brings in every linked resource and cannot have a condition. To say it about the {owner}, put a comma before it.",
            message.Text);
        Assert.Equal([", " + at], message.Suggestions);
        var comma = Success(Replace(text, message));
        Assert.Equal(query, comma.Query!.Readable);
        HasNoneOfThese(comma);
    }

    // After a comma the clause would be about the subject, which does not have it or has no such value; or the rest of
    // the text does not read.
    [Theory]
    [InlineData("encounters with a practitioner including the patient named Smith", "named Smith", "named", "the included patient")]
    [InlineData("observations including the patient named Smith", "named Smith", "named", "the included patient")]
    [InlineData("observations including the patient born after 1980", "born after 1980", "born", "the included patient")]
    [InlineData("observations including the patient whose gender is male", "whose gender is male", "whose gender", "the included patient")]
    [InlineData("observations including the encounter whose status is arrived", "whose status is arrived", "whose status", "the included encounter")]
    [InlineData("observations including the subject if it is a patient named Smith", "named Smith", "named", "the included patient")]
    [InlineData("observations including the subject named Smith", "named Smith", "named", "the included resources")]
    [InlineData("observations including the focus named Smith", "named Smith", "named", "the included resources")]
    [InlineData("observations including everything they refer to named Smith", "named Smith", "named", "the included resources")]
    [InlineData("observations including the encounter, then including its location named Ward", "named Ward", "named", "the included location")]
    [InlineData("patients with an observation including the GP named Smith with code X", "named Smith", "named", "the included resources")]
    [InlineData("patients including the GP named Smith with foo X", "named Smith", "named", "the included resources")]
    [InlineData("patients including the GP named", "named", "named", "the included resources")]

    // A procedure's location is a reference, and that of a document reference a URI.
    [InlineData("procedures including the reason reference whose location is 5 with foo X", "whose location is 5", "whose location", "the included resources")]
    public void The_comma_is_suggested_only_when_that_translates(string text, string at, string words, string what)
    {
        var message = FailedWith(text, OnInclude);
        Assert.Equal(at, At(text, message));
        Assert.Equal($"\"{words}\" straight after an include is about {what}, but an include brings in every linked resource and cannot have a condition.", message.Text);
        Assert.Empty(message.Suggestions);
    }

    // The value is one that only the subject has, and the words still describe the encounter.
    [Fact]
    public void A_value_that_only_the_subject_has_does_not_change_what_the_words_describe()
    {
        const string text = "observations including the encounter whose status is final";
        var message = FailedWith(text, OnInclude);
        Assert.Equal("whose status", At(text, message));
        Assert.Equal("Observation?status=final&_include=Observation:encounter", Query(Replace(text, message)));
    }

    // What the include brings in does not have it, so the clause is about an open noun, with the warning of R173.
    [Theory]
    [InlineData("patients including their encounters named Smith", "named Smith", "named", "name", "an encounter", "Patient?name=Smith&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters and named Smith", "and named Smith", "named", "name", "an encounter", "Patient?name=Smith&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters named Smith or Jones", "named Smith or Jones", "named", "name", "an encounter", "Patient?name=Smith,Jones&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters whose gender is male", "whose gender is male", "whose gender", "gender", "an encounter", "Patient?gender=male&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters born after 1980", "born after 1980", "born", "birth date", "an encounter", "Patient?birthdate=gt1980&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters born after 1980 and before 1990", "born after 1980", "born", "birth date", "an encounter", "Patient?birthdate=gt1980&birthdate=lt1990&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters aged over 60", "aged over 60", "aged", "age", "an encounter", "Patient?birthdate=le1965-12-15&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters older than 60", "older than 60", "older", "age", "an encounter", "Patient?birthdate=le1965-12-15&_revinclude=Encounter:patient")]
    [InlineData("patients including their encounters younger than 60", "younger than 60", "younger", "age", "an encounter", "Patient?birthdate=gt1966-12-15&_revinclude=Encounter:patient")]
    [InlineData("patients including the GP born after 1980", "born after 1980", "born", "birth date", "the included resources", "Patient?birthdate=gt1980&_include=Patient:general-practitioner")]
    [InlineData("patients including the organization born after 1980", "born after 1980", "born", "birth date", "an organization", "Patient?birthdate=gt1980&_include=Patient:organization")]

    // It follows the encounters, not the observation.
    [InlineData("patients with an observation including their encounters named Smith", "named Smith", "named", "name", "an encounter", "Patient?_has:Observation:patient:_id:missing=false&name=Smith&_revinclude=Encounter:patient")]
    public void A_description_that_the_included_type_lacks_warns(string text, string at, string words, string name, string other, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code is AfterInclude);
        var message = Assert.Single(result.Messages, m => m.Code == OfOuter);
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(at, At(text, message));
        Assert.Equal($"\"{words}\" is read as the {name} of the patient, because {other} cannot be searched by {name}.", message.Text);
        Assert.Equal([", " + at], message.Suggestions);
        var comma = Success(Replace(text, message));
        Assert.Equal(query, comma.Query!.Readable);
        HasNoneOfThese(comma);
    }

    // Any other condition stays on the open nouns, and what the include brings in has it too.
    [Theory]
    [InlineData("observations including the encounter with status final", "with status final", "observation", "encounter", "Observation?status=final&_include=Observation:encounter")]
    [InlineData("observations including the encounter with status final or amended", "with status final or amended", "observation", "encounter", "Observation?status=final,amended&_include=Observation:encounter")]
    [InlineData("observations including the encounter with status not final", "with status not final", "observation", "encounter", "Observation?status:not=final&_include=Observation:encounter")]
    [InlineData("observations including the encounter without status", "without status", "observation", "encounter", "Observation?status:missing=true&_include=Observation:encounter")]
    [InlineData("observations including the encounter with any status", "with any status", "observation", "encounter", "Observation?status:missing=false&_include=Observation:encounter")]
    [InlineData("observations including the encounter with id 5", "with id 5", "observation", "encounter", "Observation?_id=5&_include=Observation:encounter")]
    [InlineData("observations including the encounter after 2020", "after 2020", "observation", "encounter", "Observation?date=gt2020&_include=Observation:encounter")]
    [InlineData("observations including the encounter after 2020 and before 2022", "after 2020", "observation", "encounter", "Observation?date=gt2020&date=lt2022&_include=Observation:encounter")]
    [InlineData("observations including the encounter in the last 7 days", "in the last 7 days", "observation", "encounter", "Observation?date=ge2026-12-08&_include=Observation:encounter")]
    [InlineData("observations including the encounter updated since 2020", "updated since 2020", "observation", "encounter", "Observation?_lastUpdated=ge2020&_include=Observation:encounter")]
    [InlineData("observations including the encounter tagged vip", "tagged vip", "observation", "encounter", "Observation?_tag=vip&_include=Observation:encounter")]
    [InlineData("observations including the encounter not tagged vip", "not tagged vip", "observation", "encounter", "Observation?_tag:not=vip&_include=Observation:encounter")]
    [InlineData("observations including the encounter in list 42", "in list 42", "observation", "encounter", "Observation?_list=42&_include=Observation:encounter")]
    [InlineData("observations including the encounter for patient 5", "for patient 5", "observation", "encounter", "Observation?patient=5&_include=Observation:encounter")]
    [InlineData("observations including the encounter for patients named Smith", "for patients", "observation", "encounter", "Observation?patient.name=Smith&_include=Observation:encounter")]
    [InlineData("observations including the encounter for (patients named Smith)", "for (patients", "observation", "encounter", "Observation?patient.name=Smith&_include=Observation:encounter")]
    [InlineData("observations including the patient with identifier 5", "with identifier 5", "observation", "patient", "Observation?identifier=5&_include=Observation:patient")]
    [InlineData("patients including the organization with name Acme", "with name Acme", "patient", "organization", "Patient?name=Acme&_include=Patient:organization")]
    [InlineData("observations including the subject if it is a patient with identifier 5", "with identifier 5", "observation", "patient", "Observation?identifier=5&_include=Observation:subject:Patient")]
    public void A_condition_that_the_included_type_has_too_warns(string text, string at, string owner, string included, string query)
    {
        var message = Warns(text, at, query);
        Assert.Equal(
            $"\"{at}\" is read as about the {owner}, not about the included {included}: an include brings in every linked resource and cannot have a condition.",
            message.Text);
    }

    [Theory]
    [InlineData("observations including the focus with status final", "with status final", "Observation?status=final&_include=Observation:focus")]
    [InlineData("observations including everything they refer to with status final", "with status final", "Observation?status=final&_include=Observation:*")]
    [InlineData("observations including the subject with identifier 5", "with identifier 5", "Observation?identifier=5&_include=Observation:subject")]
    [InlineData("observations including the encounter and the patient with status final", "with status final", "Observation?status=final&_include=Observation:encounter&_include=Observation:patient")]
    public void A_condition_after_an_include_of_several_types_warns(string text, string at, string query)
    {
        var message = Warns(text, at, query);
        Assert.Equal(
            $"\"{at}\" is read as about the observation, not about the included resources: an include brings in every linked resource and cannot have a condition.",
            message.Text);
    }

    private static Message Warns(string text, string at, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code is OfOuter);
        var message = Assert.Single(result.Messages, m => m.Code == AfterInclude);
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(at, At(text, message));
        Assert.Equal([", " + at], message.Suggestions);
        var comma = Success(Replace(text, message));
        Assert.Equal(query, comma.Query!.Readable);
        HasNoneOfThese(comma);
        return message;
    }

    // A comma would move the condition to the subject.
    [Fact]
    public void A_condition_that_a_comma_would_move_has_no_suggestion()
    {
        const string text = "patients with an observation including their encounters with status final";
        var result = Success(text);
        Assert.Equal("Patient?_has:Observation:patient:status=final&_revinclude=Encounter:patient", result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code == AfterInclude);
        Assert.Equal(
            "\"with status final\" is read as about the observation, not about the included encounter: an include brings in every linked resource and cannot have a condition.",
            message.Text);
        Assert.Empty(message.Suggestions);
    }

    [Theory]

    // What the include brings in does not have it.
    [InlineData("conditions including the encounter with code X")]
    [InlineData("observations including the patient after 2020")]
    [InlineData("observations including the patient with status final")]
    [InlineData("observations including the encounter with a device")]
    [InlineData("encounters including the appointment with location period after 2020")]
    [InlineData("observations including the subject if it is a patient with status final")]

    // After a comma the clause is about the subject.
    [InlineData("patients including the GP, named Smith")]
    [InlineData("patients including the GP, and named Smith")]
    [InlineData("patients including the GP, whose gender is male")]
    [InlineData("observations including the encounter, with status final")]
    [InlineData("observations including the encounter, and with status final")]
    [InlineData("patients including their encounters, named Smith")]

    // "and" and words that do not describe.
    [InlineData("observations including the encounter and with status final")]
    [InlineData("observations including the encounter and after 2020")]
    [InlineData("observations including the encounter and updated since 2020")]
    [InlineData("observations including the encounter and for patient 5")]

    // Not conditions, and a clause that comes after one.
    [InlineData("observations including the encounter newest first")]
    [InlineData("observations including the encounter 10 per page")]
    [InlineData("observations including the encounter only status")]
    [InlineData("observations including the encounter including the patient")]
    [InlineData("observations including the encounter then including its location")]
    [InlineData("observations including the encounter in the record of patient 23")]
    [InlineData("observations including the encounter newest first with status final")]
    [InlineData("patients including the GP 10 per page named Smith")]

    // The include is not straight before.
    [InlineData("observations with status final including the encounter")]
    [InlineData("patients named Smith including the GP")]
    [InlineData("patients including their encounters with gender male named Smith")]
    public void Nothing_is_said_about_any_other_clause(string text) => HasNoneOfThese(Success(text));

    // Only a birth or death date can be that of a patient, as for a linked patient (R61).
    [Fact]
    public void A_birth_or_death_date_can_be_that_of_the_included_type()
    {
        const string text = "patients including the link after 1980";
        var result = Translate(text);
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal("after 1980", At(text, Assert.Single(result.Messages, m => m.Code == AfterInclude)));
    }

    // Each reading has the warning that is true for it.
    [Fact]
    public void Each_reading_says_whose_the_condition_is()
    {
        const string text = "observations for patients named Smith including the encounter with identifier 5";
        Assert.Equal(
            [
                "Observation?patient.name=Smith&identifier=5&_include=Observation:encounter",
                "Observation?patient.name=Smith&patient.identifier=5&_include=Observation:encounter",
            ],
            Readings(text));
        var vocabulary = new Vocabulary(FhirDefinitions.For(FhirVersion.R4), new TranslatorOptions());
        var (tokens, _) = Tokenizer.Tokenize(text);
        var warnings = new EnglishParser(vocabulary, text, tokens, FixedClock.Default.GetUtcNow()).Parse()
            .Select(d => Assert.Single(d.MessagesInOrder(), m => m.Code == AfterInclude)).ToList();
        Assert.Equal(
            [
                ("\"with identifier 5\" is read as about the patient, not about the included encounter: an include brings in every linked resource and cannot have a condition.", 0),
                ("\"with identifier 5\" is read as about the observation, not about the included encounter: an include brings in every linked resource and cannot have a condition.", 1),
            ],
            warnings.Select(w => (w.Text, w.Suggestions.Count)));
        Assert.Equal("Observation?patient.name=Smith&identifier=5&_include=Observation:encounter", Query(Replace(text, warnings[1])));
    }

    [Fact]
    public void Long_texts_are_not_too_complex()
    {
        var text = "patients" + string.Concat(Enumerable.Repeat(" including the GP named Smith", 300));
        Assert.Equal(OnInclude, Assert.Single(Translate(text).Messages).Code);
        text = "observations" + string.Concat(Enumerable.Repeat(" including the encounter with status final", 100));
        Assert.Equal(100, Success(text).Messages.Count(m => m.Code == AfterInclude));
    }
}
