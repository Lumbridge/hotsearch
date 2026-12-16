using System.Diagnostics;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.English;

// Design rule 5: "or" between conditions that one parameter cannot hold, which only _filter can say, and "matching
// filter". The clock is 2026-12-15T09:00Z, in UTC.
public class FilterPhraseTests
{
    private const string Support = "filter-support";

    // The longest text is off: the tests of long texts check the parser itself.
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, MaxTextLength = int.MaxValue });

    private static Translation Translate(string text) => R4.Translate(text);

    private static Translation Success(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        CheckRoundTrip(text, result);
        return result;
    }

    private static string Query(string text) => Success(text).Query!.Readable;

    // The query of a text that needs _filter, which always has the warning.
    private static string Filtered(string text)
    {
        var result = Success(text);
        Assert.Equal(Severity.Warning, Assert.Single(result.Messages, m => m.Code == Support).Severity);
        return result.Query!.Readable;
    }

    private static List<string> Readings(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Ambiguous, $"{text}: {result.Outcome} {Describe(result)}");
        CheckRoundTrip(text, result);
        return [.. result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal)];
    }

    // One reading or several.
    private static List<string> OneOrMore(string text)
    {
        var result = Translate(text);
        Assert.True(result.Outcome != Outcome.Failed, $"{text}: {Describe(result)}");
        CheckRoundTrip(text, result);
        return [.. result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal)];
    }

    private static string WithoutBrackets(string text) =>
        text.Replace("(", string.Empty, StringComparison.Ordinal).Replace(")", string.Empty, StringComparison.Ordinal);

    private static Message FailedWith(string text, string code)
    {
        var result = Translate(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.Equal(code, message.Code);
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    // Every filter reads back as the same expression, every query as the same request, and "matching filter" with the
    // text of a filter gives that filter again.
    private static void CheckRoundTrip(string text, Translation result)
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        foreach (var reading in result.Readings)
        {
            var filters = reading.Request.Criteria.OfType<FilterCriterion>().ToList();
            if (filters.Count > 0)
            {
                Assert.Equal(reading.Request, QueryReader.Read(reading.Query.Encoded, definitions).Request);
            }

            foreach (var filter in filters)
            {
                var written = FilterWriter.Write(filter.Expression);
                var (read, problem) = FilterReader.Read(written);
                Assert.True(problem is null, $"{text}: {problem?.Text}");
                Assert.Equal(filter.Expression, read);
                if (reading.Request.Scope is TypeScope scope)
                {
                    var again = R4.Translate($"{string.Join(' ', ResourceNames(scope.ResourceType))} matching filter ({written})");
                    Assert.Equal(filter, Assert.Single(Assert.IsType<SearchRequest>(again.Request).Criteria));
                }
            }
        }
    }

    private static IEnumerable<string> ResourceNames(string type) => HotSearch.English.ResourceNames.Words(type);

    private static string Describe(Translation result) =>
        result.Query?.Readable + " " + string.Join("; ", result.Readings.Select(r => r.Query.Readable)) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    private static string Replace(string text, Message message, int suggestion = 0) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[suggestion], text.AsSpan(message.Start + message.Length));

    // The brief.
    [Theory]
    [InlineData("patients whose gender is male or born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980")]
    [InlineData("patients matching filter (name co \"pet\")", "Patient?_filter=name co \"pet\"")]
    [InlineData("patients with gender male or language FR, and active", "Patient?_filter=gender eq male or language eq FR&active=true")]
    public void Brief(string text, string query) => Assert.Equal(query, Filtered(text));

    [Fact]
    public void Brief_the_warning_about_one_practitioner_suggests_the_filter()
    {
        var result = Success("patients whose GP is (a practitioner named Joe with address state MN)");
        Assert.Equal("Patient?general-practitioner:Practitioner.name=Joe&general-practitioner:Practitioner.address-state=MN", result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "may-match-different-records");
        Assert.Equal(["Patient?_filter=general-practitioner[name sw \"Joe\"].address-state sw \"MN\""], warning.Suggestions);
        Assert.Contains("query", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Joe", warning.Text, StringComparison.Ordinal);
    }

    // R74 and R186: "and", or nothing, after an "or" part has both readings. Brackets and a comma settle it.
    [Theory]
    [InlineData(
        "patients with gender male or language FR and active",
        "Patient?_filter=gender eq male or (language eq FR and active eq true)", "Patient?_filter=gender eq male or language eq FR&active=true")]
    [InlineData(
        "patients with gender male or language FR born after 1980",
        "Patient?_filter=gender eq male or (language eq FR and birthdate gt 1980)", "Patient?_filter=gender eq male or language eq FR&birthdate=gt1980")]
    [InlineData(
        "patients with gender male and language FR or born after 1980",
        "Patient?_filter=(gender eq male and language eq FR) or birthdate gt 1980", "Patient?gender=male&_filter=language eq FR or birthdate gt 1980")]
    public void And_with_or_has_both_readings(string text, params string[] readings) => Assert.Equal(readings, Readings(text));

    [Theory]
    [InlineData("patients with (gender male or language FR) and active", "Patient?_filter=gender eq male or language eq FR&active=true")]
    [InlineData("patients (with gender male or language FR) and active", "Patient?_filter=gender eq male or language eq FR&active=true")]
    [InlineData("patients with gender male or (language FR and active)", "Patient?_filter=gender eq male or (language eq FR and active eq true)")]
    [InlineData("patients whose (gender is male or language is FR) and born after 1980", "Patient?_filter=gender eq male or language eq FR&birthdate=gt1980")]
    [InlineData("patients born after 1980 and (named Smith or with gender male)", "Patient?birthdate=gt1980&_filter=name sw \"Smith\" or gender eq male")]
    [InlineData("patients with ((gender male or (language FR and active)))", "Patient?_filter=gender eq male or (language eq FR and active eq true)")]
    [InlineData("patients with (gender male and language FR) or (named Smith and born after 1980)", "Patient?_filter=(gender eq male and language eq FR) or (name sw \"Smith\" and birthdate gt 1980)")]
    public void Brackets_settle_the_order(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData("patients with gender male or language FR, born after 1980", "Patient?_filter=gender eq male or language eq FR&birthdate=gt1980")]
    [InlineData("patients named Smith, and with gender male or language FR", "Patient?name=Smith&_filter=gender eq male or language eq FR")]
    [InlineData("patients named Smith and with gender male, or with language FR", "Patient?_filter=(name sw \"Smith\" and gender eq male) or language eq FR")]
    public void A_comma_ends_the_part_before_it(string text, string query) => Assert.Equal(query, Filtered(text));

    [Fact]
    public void Commas_before_or_can_be_a_list() =>
        Assert.Equal(
            ["Patient?_filter=gender eq male or language eq FR or birthdate gt 1980", "Patient?gender=male&_filter=language eq FR or birthdate gt 1980"],
            Readings("patients with gender male, language FR or born after 1980"));

    [Theory]
    [InlineData("patients with either gender male or language FR", "Patient?_filter=gender eq male or language eq FR")]
    [InlineData("patients either named Smith or born after 1980", "Patient?_filter=name sw \"Smith\" or birthdate gt 1980")]
    [InlineData("patients with language FR and either gender male or active", "Patient?language=FR&_filter=gender eq male or active eq true")]
    [InlineData("patients with either gender male and active or language FR", "Patient?_filter=(gender eq male and active eq true) or language eq FR")]
    [InlineData("patients with either gender male or gender female", "Patient?gender=male,female")]
    public void Either_starts_the_or_part(string text, string query) => Assert.Equal(query, Query(text));

    // After "or" and a value too, "either" is never the next value, and the part before it is not one side of its "or".
    [Theory]
    [InlineData("patients named Smith or either with gender male or active", "Patient?_filter=name sw \"Smith\" or gender eq male or active eq true")]
    [InlineData("patients with address city Boston, either active or named Smith", "Patient?address-city=Boston&_filter=active eq true or name sw \"Smith\"")]
    public void Either_after_a_value_is_not_a_value(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData("patients with either gender male and active")]
    [InlineData("observations with code X or either with status final")]
    public void Either_with_no_or_is_an_error(string text) => Assert.Equal("either", At(text, FailedWith(text, "and-or-unclear")));

    // R142: only for what ordinary parameters cannot say.
    [Theory]
    [InlineData("patients with gender male or gender female", "Patient?gender=male,female")]
    [InlineData("patients with gender male or with gender female, and active", "Patient?gender=male,female&active=true")]
    [InlineData("patients with (gender male or gender female) and active", "Patient?gender=male,female&active=true")]
    [InlineData("patients named Smith or patients named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients with name exactly Smith or patients with name exactly Jones", "Patient?name:exact=Smith,Jones")]
    [InlineData("observations for patients named Smith or for patients named Jones", "Observation?patient.name=Smith,Jones")]
    [InlineData("patients with an observation with code X or with an observation with code Y", "Patient?_has:Observation:patient:code=X,Y")]
    public void What_ordinary_parameters_can_say_has_no_filter(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == Support);
    }

    // R143: the whole text is an error that names the part, and never one with a part left out.
    [Theory]
    [InlineData("patients with an observation with code X or named Smith", "_has")]
    [InlineData("patients named Smith or with an observation with code X", "_has")]
    [InlineData("patients whose GP is a practitioner named Joe or with gender male", "general-practitioner")]
    [InlineData("patients whose GP's name is Joe or with gender male", "general-practitioner")]
    [InlineData("patients with gender text unknown or named Smith", ":text")]
    [InlineData("patients with given name Eve or given name exactly Adam", ":exact")]
    [InlineData("observations with subject reference identifier 5 or with status final", ":identifier")]
    [InlineData("patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203|MR 446053 or named Smith", ":of-type")]
    [InlineData("locations near 52.48,-1.89 or named Ward", "near")]
    [InlineData("observations in list 42 or with status final", "_list")]
    [InlineData("patients raw \"a=b\" or named Smith", "a raw parameter")]
    [InlineData("patients named Smith or raw \"a=b\"", "a raw parameter")]
    [InlineData("observations mentioning asthma or with status final", "_content")]
    [InlineData("value sets with url under http://acme.org/ or above http://acme.org/a/b", ":below")]
    [InlineData("patients with phonetic Smyth or born after 1980", "phonetic")]
    public void A_part_that_a_filter_cannot_say_is_an_error(string text, string named)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Contains(named, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("not supported yet", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("procedures in the record of patient 23 or with status completed")]
    [InlineData("procedures with status completed or in the record of patient 23")]
    public void A_clause_about_the_whole_search_cannot_be_part_of_an_or(string text) => FailedWith(text, "or-needs-filter");

    // The parts outside the "or" can be anything.
    [Fact]
    public void Parts_outside_the_or_stay_ordinary() =>
        Assert.Equal(
            "Patient?_filter=gender eq male or language eq FR&_has:Observation:patient:code=X",
            Filtered("patients with gender male or language FR, and with an observation with code X"));

    // R144: "not" also finds those with no value.
    [Fact]
    public void Not_is_a_filter_that_also_finds_a_missing_value()
    {
        const string text = "patients with gender not male or born after 1980";
        Assert.Equal("Patient?_filter=not (gender eq male) or birthdate gt 1980", Filtered(text));
        var note = Assert.Single(Success(text).Messages, m => m.Code == "not-includes-missing");
        Assert.Equal("Patient?_filter=(not (gender eq male) and gender pr true) or birthdate gt 1980", Filtered(Replace(text, note)));
    }

    [Theory]
    [InlineData("patients with gender male or not female", "Patient?_filter=gender eq male or not (gender eq female)")]
    [InlineData("patients with gender not male or not female", "Patient?_filter=not (gender eq male) or not (gender eq female)")]
    [InlineData("patients with gender neither male nor female or named Smith", "Patient?_filter=(not (gender eq male) and not (gender eq female)) or name sw \"Smith\"")]
    [InlineData("patients without a gender or named Smith", "Patient?_filter=gender pr false or name sw \"Smith\"")]
    [InlineData("patients with any gender or named Smith", "Patient?_filter=gender pr true or name sw \"Smith\"")]
    [InlineData("patients without a birth date or born before 1900", "Patient?_filter=birthdate pr false or birthdate lt 1900")]
    public void Not_and_missing_in_a_filter(string text, string query) => Assert.Equal(query, Filtered(text));

    // The other values and modifiers.
    [Theory]
    [InlineData("patients with given name Eve or family name Smith", "Patient?_filter=given sw \"Eve\" or family sw \"Smith\"")]
    [InlineData("patients with name containing \"O Neil\" or gender male", "Patient?_filter=name co \"O Neil\" or gender eq male")]
    [InlineData("observations with code LOINC 1234-5 or status final", "Observation?_filter=code eq http://loinc.org|1234-5 or status eq final")]
    [InlineData("conditions with code under SNOMED 123 or clinical status active", "Condition?_filter=code ss http://snomed.info/sct|123 or clinical-status eq active")]
    [InlineData("conditions with code above SNOMED 123 or clinical status active", "Condition?_filter=code sb http://snomed.info/sct|123 or clinical-status eq active")]
    [InlineData("conditions with code in value set http://a.org/vs or clinical status active", "Condition?_filter=code in http://a.org/vs or clinical-status eq active")]
    [InlineData("conditions with code not in value set http://a.org/vs or clinical status active", "Condition?_filter=code ni http://a.org/vs or clinical-status eq active")]
    [InlineData("patients with gender male or female or named Smith or Jones", "Patient?_filter=gender eq male or gender eq female or name sw \"Smith\" or name sw \"Jones\"")]
    [InlineData("observations for patient 23 or with status final", "Observation?_filter=patient re Patient/23 or status eq final")]
    [InlineData("value sets with url http://a.org/vs or status draft", "ValueSet?_filter=url eq http://a.org/vs or status eq draft")]
    [InlineData("patients updated since 2024 or tagged vip", "Patient?_filter=_lastUpdated ge 2024 or _tag eq vip")]
    public void Values_in_a_filter(string text, string query) => Assert.Equal(query, Filtered(text));

    // R188: "gt" and the others compare as the prefixes do. "eq" and "ne" need the same precision, so they are used only
    // where that is no difference.
    [Theory]
    [InlineData("patients born between 1980 and 1990 or after 2000", "Patient?_filter=(birthdate ge 1980 and birthdate le 1990) or birthdate gt 2000")]
    [InlineData("patients born after 2000 or between 1950 and 1960", "Patient?_filter=birthdate gt 2000 or (birthdate ge 1950 and birthdate le 1960)")]
    [InlineData("patients born on 1980-01-02 or named Smith", "Patient?_filter=birthdate eq 1980-01-02 or name sw \"Smith\"")]
    [InlineData("patients aged 60 or 70", "Patient?_filter=(birthdate gt 1965-12-15 and birthdate le 1966-12-15) or (birthdate gt 1955-12-15 and birthdate le 1956-12-15)")]
    [InlineData("observations with value over 5 mg or status final", "Observation?_filter=value-quantity gt 5||mg or status eq final")]
    [InlineData("observations with value over 10 mg or between 2 and 4", "Observation?_filter=value-quantity gt 10||mg or (value-quantity ge 2||mg and value-quantity le 4||mg)")]
    [InlineData("observations with value over 10 or between 2 and 4 mg", "Observation?_filter=value-quantity gt 10||mg or (value-quantity ge 2||mg and value-quantity le 4||mg)")]
    [InlineData("observations after 2020 or with status final", "Observation?_filter=date gt 2020 or status eq final")]
    [InlineData("observations with status final or after 2020", "Observation?_filter=status eq final or date gt 2020")]
    public void Dates_and_amounts_in_a_filter(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData("patients born in 1980 or named Smith")]
    [InlineData("patients born not on 1980-01 or named Smith")]
    [InlineData("observations on 2020-01-02 or with status final")]
    [InlineData("observations with value 5 mg or status final")]
    [InlineData("risk assessments with probability 0.5 or date after 2020")]
    public void Equal_means_something_else_in_a_filter(string text)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Contains("precision", message.Text, StringComparison.Ordinal);
        Assert.Contains("between", message.Text, StringComparison.Ordinal);
    }

    // R145: linked records.
    [Theory]
    [InlineData("observations for patients named Smith or born after 1980", "Observation?_filter=patient.name sw \"Smith\" or patient.birthdate gt 1980")]
    [InlineData("observations with status final or for patients named Smith", "Observation?_filter=status eq final or patient.name sw \"Smith\"")]
    [InlineData("observations for patients named Smith or status final", "Observation?_filter=patient.name sw \"Smith\" or status eq final")]
    [InlineData("observations with status final or for patients named Smith and born after 1980", "Observation?_filter=status eq final or (patient.name sw \"Smith\" and patient.birthdate gt 1980)")]
    [InlineData("observations with status final or for female patients named Smith or born after 1980", "Observation?_filter=status eq final or (patient.gender eq female and (patient.name sw \"Smith\" or patient.birthdate gt 1980))")]
    [InlineData("observations for female patients named Smith or born after 1980", "Observation?patient.gender=female&_filter=patient.name sw \"Smith\" or patient.birthdate gt 1980")]
    [InlineData("observations for patients (named Smith or born after 1980) and with status final", "Observation?_filter=patient.name sw \"Smith\" or patient.birthdate gt 1980&status=final")]
    [InlineData("observations for (patients named Smith or born after 1980) with status final", "Observation?_filter=patient.name sw \"Smith\" or patient.birthdate gt 1980&status=final")]
    public void Linked_records_use_a_path(string text, string query) => Assert.Equal(query, Filtered(text));

    [Fact]
    public void Two_conditions_on_one_record_that_can_repeat_use_one_bracket() =>
        Assert.Equal(
            "Appointment?_filter=status eq booked or patient[name sw \"Smith\"].birthdate gt 1980",
            Filtered("appointments with status booked or for patients named Smith and born after 1980"));

    // FHIR finds a record with no patient for "not (patient.gender eq male)".
    [Fact]
    public void Not_about_a_linked_record_alone_is_an_error() =>
        FailedWith("observations for patients with gender not male or with status final", "or-needs-filter");

    // R185: the subject said again.
    [Theory]
    [InlineData("patients with gender male or patients born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980")]
    [InlineData("patients with gender male or a patient born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980")]
    [InlineData("patients with gender male, or patients born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980")]
    [InlineData("patients with gender male or female patients named Jones", "Patient?_filter=gender eq male or (gender eq female and name sw \"Jones\")")]
    [InlineData("patients with gender not male or patients named Jones", "Patient?_filter=not (gender eq male) or name sw \"Jones\"")]
    public void The_subject_said_again_changes_nothing(string text, string query) => Assert.Equal(query, Filtered(text));

    [Fact]
    public void A_word_before_the_first_subject_can_be_about_both() =>
        Assert.Equal(
            ["Patient?_filter=(gender eq female and name sw \"Smith\") or name sw \"Jones\"", "Patient?gender=female&name=Smith,Jones"],
            Readings("female patients named Smith or patients named Jones"));

    // A word before the subject is a condition too, so the subject can be said again straight after it.
    [Theory]
    [InlineData("female patients or patients born after 1980", "Patient?_filter=gender eq female or birthdate gt 1980")]
    [InlineData("female patients, or patients born after 1980", "Patient?_filter=gender eq female or birthdate gt 1980")]
    [InlineData("find female patients or a patient born after 1980", "Patient?_filter=gender eq female or birthdate gt 1980")]
    [InlineData("female patient or patient born after 1980", "Patient?_filter=gender eq female or birthdate gt 1980")]
    [InlineData("female patients or patients born after 1980, and named Smith", "Patient?_filter=gender eq female or birthdate gt 1980&name=Smith")]
    [InlineData("female patients or patients born after 1980 or named Smith", "Patient?_filter=gender eq female or birthdate gt 1980 or name sw \"Smith\"")]
    [InlineData("female patients or active patients or patients named Smith", "Patient?_filter=gender eq female or active eq true or name sw \"Smith\"")]
    [InlineData("final observations or observations for patients named Smith", "Observation?_filter=status eq final or patient.name sw \"Smith\"")]
    [InlineData("female patients or active patients, born after 1980", "Patient?_filter=gender eq female or active eq true&birthdate=gt1980")]
    [InlineData("patients named Smith or female patients", "Patient?_filter=name sw \"Smith\" or gender eq female")]
    [InlineData("patients named Smith or female patients, and born after 1980", "Patient?_filter=name sw \"Smith\" or gender eq female&birthdate=gt1980")]
    [InlineData("final observations, or amended observations with code 1234", "Observation?_filter=status eq final or (status eq amended and code eq 1234)")]
    [InlineData("female patients or patients (born after 1980)", "Patient?_filter=gender eq female or birthdate gt 1980")]
    [InlineData("patients named Smith or patients (with gender male and born after 1980)", "Patient?_filter=name sw \"Smith\" or (gender eq male and birthdate gt 1980)")]
    public void A_word_before_the_subject_is_one_side_of_the_or(string text, string query) => Assert.Equal(query, Filtered(text));

    // The message is about the word that cannot be read, not about the "or".
    [Theory]
    [InlineData("female patients or foo patients", "unknown-word", "\"foo\"")]
    [InlineData("female patients or other patients born after 1980", "not-an-adjective", "\"other\"")]
    public void A_word_that_cannot_describe_the_subject_said_again_is_named(string text, string code, string part) =>
        Assert.StartsWith(part, FailedWith(text, code).Text, StringComparison.Ordinal);

    [Theory]
    [InlineData("female patients or male patients", "Patient?gender=female,male")]
    [InlineData("final observations or amended observations", "Observation?status=final,amended")]
    [InlineData("female patients or patients with gender male", "Patient?gender=female,male")]
    public void Words_of_one_parameter_before_the_subject_are_a_list(string text, string query) => Assert.Equal(query, Query(text));

    // After two nouns with a word before each, what follows can be about both or about the second.
    [Theory]
    [InlineData(
        "female patients or male patients born after 1980",
        "Patient?_filter=gender eq female or (gender eq male and birthdate gt 1980)", "Patient?gender=female,male&birthdate=gt1980")]
    [InlineData(
        "final observations or amended observations with code 1234",
        "Observation?_filter=status eq final or (status eq amended and code eq 1234)", "Observation?status=final,amended&code=1234")]
    [InlineData(
        "female patients or patients born after 1980 and named Smith",
        "Patient?_filter=gender eq female or (birthdate gt 1980 and name sw \"Smith\")", "Patient?_filter=gender eq female or birthdate gt 1980&name=Smith")]
    public void What_follows_the_subject_said_again_can_be_about_both(string text, params string[] readings) => Assert.Equal(readings, Readings(text));

    [Theory]
    [InlineData("patients named Smith or practitioners named Jones")]
    [InlineData("observations with code X or diagnostic reports with code Y")]
    public void Another_type_after_or_is_an_error(string text) =>
        Assert.Contains("types", FailedWith(text, "or-needs-filter").Text, StringComparison.Ordinal);

    [Theory]
    [InlineData("patients named Smith or patients")]
    [InlineData("patients named Smith or patients and born after 1980")]
    public void The_subject_said_again_needs_a_condition(string text) => FailedWith(text, "or-needs-filter");

    // R187: one filter for each "or" part, in the order of the text.
    [Fact]
    public void Two_or_parts_are_two_filters() =>
        Assert.Equal(
            "Patient?_filter=gender eq male or birthdate gt 1980&_filter=active eq true or language eq FR",
            Filtered("patients with (gender male or born after 1980) and (active or language FR)"));

    // R148: matching filter.
    [Theory]
    [InlineData("patients matching filter (gender eq male or birthdate gt 1980)", "Patient?_filter=gender eq male or birthdate gt 1980")]
    [InlineData("patients matching filter (name co \"a) or (b\") and active", "Patient?_filter=name co \"a) or (b\"&active=true")]
    [InlineData("patients named Smith matching filter (not (gender eq male))", "Patient?name=Smith&_filter=not (gender eq male)")]
    [InlineData("observations matching filter (patient[name co \"x\"].birthdate gt 1980)", "Observation?_filter=patient[name co \"x\"].birthdate gt 1980")]
    [InlineData("patients matching filter (gender eq male and active eq true) or named Smith", "Patient?_filter=(gender eq male and active eq true) or name sw \"Smith\"")]
    public void Matching_filter_takes_the_filter_as_it_is(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData("patients matching filter (name xx \"pet\")", "xx", "bad-filter")]
    [InlineData("patients matching filter (gender eq male or )", ")", "bad-filter")]
    [InlineData("patients matching filter ()", ")", "bad-filter")]
    [InlineData("patients matching filter (name co \"pet\"", "(", "incomplete")]
    [InlineData("patients matching filter (name co \"pet)", "\"", "unclosed-quote")]
    [InlineData("patients matching filter name co \"pet\"", "matching filter", "bad-filter")]
    public void A_filter_that_cannot_be_read_is_an_error_at_its_position(string text, string at, string code)
    {
        var message = FailedWith(text, code);
        Assert.Equal(at, At(text, message));
    }

    [Theory]
    [InlineData("patients matching filter (nme co \"pet\")", "unknown-parameter")]
    [InlineData("patients matching filter (gender co \"pet\")", "bad-filter-operator")]
    public void Hotsearch_checks_the_filter(string text, string code)
    {
        var message = Assert.Single(Translate(text).Messages, m => m.Code == code);
        Assert.Equal(text[(text.IndexOf('(', StringComparison.Ordinal) + 1)..^1], At(text, message));
        Assert.Empty(message.Suggestions);
    }

    // A message that is not about "or".
    [Fact]
    public void And_not_with_a_comparison_is_not_about_or()
    {
        var message = FailedWith("observations with value not 5 and not after 2020", "bad-value");
        Assert.DoesNotContain("\"or\"", message.Text, StringComparison.Ordinal);
        Assert.Contains("on or before 2020", message.Text, StringComparison.Ordinal);
    }

    // Phrases that were tried, each judged by what a careful person would mean.
    [Theory]
    [InlineData("patients (named Smith)", "Patient?name=Smith")]
    [InlineData("patients with gender male and deceased", "Patient?gender=male&deceased=true")]
    [InlineData("patients born before 1950 or after 2000", "Patient?birthdate=lt1950,gt2000")]
    [InlineData("encounters with a location named Ward or with a location named Hall", "Encounter?location.name=Ward,Hall")]
    [InlineData("patients with an organization named Acme or named Smith", "Patient?organization.name=Acme,Smith")]
    public void Phrases_that_were_tried_with_no_filter(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("patients with gender male, or language FR, and born after 1980", "Patient?_filter=gender eq male or language eq FR&birthdate=gt1980")]
    [InlineData("patients with gender male, or language FR and born after 1980", "Patient?_filter=gender eq male or (language eq FR and birthdate gt 1980)")]
    [InlineData("patients with (gender male and (language FR or born after 1980)) or active", "Patient?_filter=(gender eq male and (language eq FR or birthdate gt 1980)) or active eq true")]
    [InlineData("patients with either gender male and language FR or born after 1980", "Patient?_filter=(gender eq male and language eq FR) or birthdate gt 1980")]
    [InlineData("patients with (gender not male and with any gender) or born after 1980", "Patient?_filter=(not (gender eq male) and gender pr true) or birthdate gt 1980")]
    [InlineData("patients with gender male or older than 60", "Patient?_filter=gender eq male or birthdate le 1965-12-15")]
    [InlineData("observations with value between 2 and 3 or over 5 mg", "Observation?_filter=(value-quantity ge 2||mg and value-quantity le 3||mg) or value-quantity gt 5||mg")]
    [InlineData("observations with code LOINC 1234-5 or category 8", "Observation?_filter=code eq http://loinc.org|1234-5 or category eq 8")]
    [InlineData("observations for patients named Smith, or with identifier 5", "Observation?_filter=patient.name sw \"Smith\" or identifier eq 5")]
    [InlineData("observations for male patients named Smith or born after 1980 or with status final", "Observation?_filter=(patient.gender eq male and (patient.name sw \"Smith\" or patient.birthdate gt 1980)) or status eq final")]
    [InlineData("observations for male patients named Smith, or with status final", "Observation?_filter=(patient.gender eq male and patient.name sw \"Smith\") or status eq final")]
    [InlineData("appointments with (a male patient named Smith or born after 1980) or with status booked", "Appointment?_filter=patient[name sw \"Smith\" or birthdate gt 1980].gender eq male or status eq booked")]
    [InlineData("encounters for patients whose organization is named Acme or with status finished", "Encounter?_filter=patient.organization.name sw \"Acme\" or status eq finished")]
    [InlineData("observations in the record of patient 23 with code X or status final", "Patient/23/Observation?_filter=code eq X or status eq final")]
    [InlineData("patients or practitioners named Smith or with gender male", "?_type=Patient,Practitioner&_filter=name sw \"Smith\" or gender eq male")]
    [InlineData("everything with id 5 or tagged x", "?_filter=_id eq 5 or _tag eq x")]
    [InlineData("patients with identifier \"a|b\" or with gender male", "Patient?_filter=identifier eq a\\|b or gender eq male")]
    [InlineData("patients with name \"a\\\"b\" or with gender male", "Patient?_filter=name sw \"a\\\"b\" or gender eq male")]
    [InlineData("patients matching filter(name co \"pet\")", "Patient?_filter=name co \"pet\"")]
    public void Phrases_that_were_tried_with_a_filter(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData("patients with ()", "incomplete", "()")]
    [InlineData("patients with not (gender male or born after 1980)", "unknown-word", "not")]
    [InlineData("conditions in list 42 or 43", "unknown-word", "43")]
    [InlineData("patients with gender not male nor born after 1980", "and-or-unclear", "nor")]
    [InlineData("patients with gender male or not female or other", "and-or-unclear", "or")]
    [InlineData("observations for patients named Smith matching filter (status eq final)", "scope-conflict", "matching filter")]
    public void Phrases_that_were_tried_and_fail(string text, string code, string at) => Assert.Equal(at, At(text, FailedWith(text, code)));

    // A noun phrase after "or" needs its "for" again.
    [Fact]
    public void A_linked_noun_after_or_says_what_to_write() =>
        Assert.Contains("\"for\"", FailedWith("observations for patients named Smith or patients born after 1980", "or-needs-filter").Text, StringComparison.Ordinal);

    // Design rule 4: a filter outside the bracket can match another record, and the suggestion has one filter for both.
    [Fact]
    public void A_filter_about_a_record_counts_as_one_condition_on_it()
    {
        var result = Success("appointments with (a patient (named Smith) and (with gender male or born after 1980))");
        Assert.Equal("Appointment?patient.name=Smith&_filter=patient.gender eq male or patient.birthdate gt 1980", result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "may-match-different-records");
        Assert.Equal(["Appointment?_filter=patient[gender eq male or birthdate gt 1980].name sw \"Smith\""], warning.Suggestions);
    }

    [Fact]
    public void Repeats_of_an_element_are_checked_inside_a_filter() =>
        Assert.Contains(
            Success("observations with (component code X and component value over 5) or with status final").Messages,
            m => m.Code == "may-match-different-records" && m.Suggestions.Count == 0);

    // The warning is at the "or" that the filter is for.
    [Fact]
    public void The_warning_is_at_the_filter()
    {
        const string text = "patients or practitioners matching filter (name co \"pet\")";
        Assert.Equal("matching filter", At(text, Assert.Single(Success(text).Messages)));
    }

    // R197: the page gives no format for a quantity, so each one has a message of its own that says what was written.
    [Theory]
    [InlineData("observations with value over 5 or status final", "with no unit")]
    [InlineData("observations with value over 5 mg or status final", "number|system|unit")]
    [InlineData("observations with value between 2 and 4 mg or over 10 mg", "number|system|unit")]
    [InlineData("observations with status final or value between 2 and 4", "with no unit")]
    public void A_quantity_in_a_filter_has_a_warning(string text, string said)
    {
        var messages = Success(text).Messages;
        Assert.DoesNotContain("unit", Assert.Single(messages, m => m.Code == Support).Text, StringComparison.Ordinal);
        var quantities = messages.Where(m => m.Code == "filter-quantity").ToList();
        Assert.Equal(text.Contains("between 2 and 4 mg", StringComparison.Ordinal) ? 2 : 1, quantities.Count);
        Assert.All(quantities, m =>
        {
            Assert.Equal(Severity.Warning, m.Severity);
            Assert.Contains(said, m.Text, StringComparison.Ordinal);
            Assert.Matches("[0-9]", At(text, m));
            Assert.DoesNotMatch("[0-9]", m.Text);
        });
    }

    // One with a unit and one with none, in one list.
    [Theory]
    [InlineData("observations with value over 5 mg or value under 2 or status final", 2)]
    [InlineData("observations with (value over 5 or status final), and value over 6 mg", 1)]
    [InlineData("observations with code X or status final, and value over 6 mg", 0)]
    [InlineData("observations with value over 5 mg", 0)]
    [InlineData("risk assessments with probability over 0.5 or date after 2020", 0)]
    public void Only_a_quantity_in_a_filter_has_the_warning(string text, int count) =>
        Assert.Equal(count, Success(text).Messages.Count(m => m.Code == "filter-quantity"));

    // A warning that each reading has is in an ambiguous result too.
    [Theory]
    [InlineData("observations with value over 5 or status final and category vital-signs", 1)]
    [InlineData("observations with value over 5 mg or status final and category vital-signs", 1)]
    [InlineData("observations with category vital-signs or status final and value over 6", 0)]
    public void An_ambiguous_result_keeps_the_warnings_that_are_shared(string text, int quantities)
    {
        var result = Translate(text);
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Single(result.Messages, m => m.Code == Support);
        Assert.Equal(quantities, result.Messages.Count(m => m.Code == "filter-quantity"));
    }

    // The suggested query of R147 can have a quantity too.
    [Theory]
    [InlineData("diagnostic reports with a result with status final and value over 5 mg", true)]
    [InlineData("diagnostic reports with a result with status final and method x", false)]
    public void The_suggested_filter_says_that_a_quantity_has_no_format(string text, bool said) =>
        Assert.Equal(said, Assert.Single(Success(text).Messages, m => m.Code == "may-match-different-records").Text.Contains("quantity in _filter", StringComparison.Ordinal));

    // The query has a type only when the text says it.
    [Theory]
    [InlineData("patients whose GP is (a practitioner named Joe with address state MN)", true)]
    [InlineData("patients whose GP's name is Joe and whose GP's address state is MN", false)]
    [InlineData("appointments whose patient's name is Joe and whose patient's gender is male", false)]
    [InlineData("observations whose performer's gender is male and whose performer is a practitioner named X", true)]
    [InlineData("patients whose GP is a practitioner named Joe and whose GP's address state is MN", true)]
    public void The_suggested_filter_says_that_the_type_is_left_out(string text, bool said) =>
        Assert.Equal(said, Assert.Single(Success(text).Messages, m => m.Code == "may-match-different-records").Text.Contains("name the type", StringComparison.Ordinal));

    [Theory]
    [InlineData("observations with code X or not diabetes")]
    [InlineData("observations with code X and not diabetes")]
    [InlineData("observations with code X or under diabetes")]
    [InlineData("observations with code not X and not diabetes")]
    public void A_word_as_a_code_has_its_warning_after_or_and_not(string text) =>
        Assert.Equal("diabetes", At(text, Assert.Single(Success(text).Messages, m => m.Code == "word-used-as-code")));

    // The reason is the one that applies.
    [Fact]
    public void Not_on_a_number_that_repeats_says_that_it_repeats()
    {
        var message = FailedWith("molecular sequences with variant start not 100 or type dna", "or-needs-filter");
        Assert.Contains("variant-start", message.Text, StringComparison.Ordinal);
        Assert.Contains("several values", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("precision", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("observations with an encounter with status finished or status final", "Observation?_filter=encounter.status eq finished or status eq final")]
    [InlineData("observations for encounters with status finished or with status final", "Observation?_filter=encounter.status eq finished or status eq final")]
    [InlineData("observations with (an encounter with status finished) or with status final", "Observation?_filter=encounter.status eq finished or status eq final")]
    public void A_link_in_two_directions_is_named_with_the_text_for_the_other(string text, string query)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Contains("reason-reference", message.Text, StringComparison.Ordinal);
        Assert.Contains("via encounter", message.Text, StringComparison.Ordinal);
        Assert.EndsWith("via encounter", Assert.Single(message.Suggestions), StringComparison.Ordinal);
        Assert.Equal(query, Filtered(Replace(text, message)));
    }

    // No text for the other direction when it would fail too, when there is none, or when the text says which one.
    [Theory]
    [InlineData("observations with an encounter with a service request with status active or with status final", "to the encounter by encounter")]
    [InlineData("observations with an encounter via reason-reference with status finished or status final", "reason-reference")]
    [InlineData("observations referred to by an encounter with status finished or with status final", "reason-reference")]
    [InlineData("patients with an observation with code X or named Smith", "an observation")]
    public void A_link_that_only_has_can_say_is_named(string text, string named)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Contains("_has", message.Text, StringComparison.Ordinal);
        Assert.Contains(named, message.Text, StringComparison.Ordinal);
        Assert.Empty(message.Suggestions);
        Assert.Equal("or", At(text, message));
    }

    // Long texts end quickly: with one reading, or with an error when there are too many.
    [Fact]
    public void Long_texts_return_quickly()
    {
        string[] clauses = ["gender male", "language FR", "born after 1980", "named Smith"];
        string Joined(int count, Func<int, string> joiner) =>
            "patients with " + string.Concat(Enumerable.Range(0, count).Select(i => (i == 0 ? string.Empty : joiner(i)) + clauses[i % clauses.Length]));
        var nested = Enumerable.Range(1, 50).Aggregate(clauses[0], (text, i) => $"({text}) {(i % 2 == 1 ? "or" : "and")} {clauses[i % clauses.Length]}");
        var watch = Stopwatch.StartNew();
        Filtered(Joined(20, _ => " or "));
        FailedWith(Joined(20, i => i % 2 == 1 ? " or " : " and "), "and-or-unclear");
        Filtered(Joined(20, i => i % 2 == 1 ? " or " : ", and "));
        Filtered("patients with " + nested);
        FailedWith("patients with " + new string('(', 500) + Joined(4, _ => " or "), "incomplete");
        Filtered("patients with gender male or matching filter (" + string.Join(" or ", Enumerable.Repeat("name co \"pet\"", 20_000)) + ")");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }

    // Options and includes are about the whole search (R75, R186): before, between and after the parts of an "or".
    [Theory]
    [InlineData("patients with gender male or born after 1980 sorted by name", "&_sort=name")]
    [InlineData("patients with gender male or born after 1980, first 10", "&_count=10")]
    [InlineData("patients with gender male or born after 1980 including the GP", "&_include=Patient:general-practitioner")]
    [InlineData("how many patients with gender male or born after 1980", "&_summary=count")]
    [InlineData("patients with gender male or born after 1980 only name and gender", "&_elements=name,gender")]
    [InlineData("patients sorted by name with gender male or born after 1980", "&_sort=name")]
    [InlineData("patients with gender male sorted by name or born after 1980", "&_sort=name")]
    [InlineData("patients with gender male, sorted by name, or born after 1980", "&_sort=name")]
    [InlineData("patients with gender male first 10 or born after 1980", "&_count=10")]
    [InlineData("patients with gender male including the GP or born after 1980", "&_include=Patient:general-practitioner")]
    [InlineData("patients with gender male only name or born after 1980", "&_elements=name")]
    [InlineData("patients with gender male only name and gender or born after 1980", "&_elements=name,gender")]
    [InlineData("patients with gender male sorted by name, first 10, or born after 1980", "&_sort=name&_count=10")]
    [InlineData("patients with (gender male or born after 1980) sorted by name", "&_sort=name")]
    [InlineData("patients with either gender male sorted by name or born after 1980", "&_sort=name")]
    [InlineData("male patients sorted by name or patients born after 1980", "&_sort=name")]
    [InlineData("patients with gender male or patients sorted by name born after 1980", "&_sort=name")]
    [InlineData("patients with gender male or patients sorted by name first 10 born after 1980", "&_sort=name&_count=10")]
    [InlineData("patients matching filter (gender eq male or birthdate gt 1980) sorted by name", "&_sort=name")]
    public void Options_and_includes_are_no_part_of_an_or(string text, string options) =>
        Assert.Equal("Patient?_filter=gender eq male or birthdate gt 1980" + options, Filtered(text));

    // The readings are those of the text without the option.
    [Theory]
    [InlineData("patients with gender male{0} and with language FR or born after 1980")]
    [InlineData("patients with gender male and with language FR{0} or born after 1980")]
    [InlineData("patients with gender male or born after 1980{0} and with language FR")]
    [InlineData("patients with gender male or born after 1980{0} with language FR")]
    [InlineData("patients with gender male or born after 1980{0}, with language FR")]
    [InlineData("patients with gender male, with language FR{0} or born after 1980")]
    [InlineData("patients with gender male, with language FR{0}, or born after 1980")]
    [InlineData("patients with gender male or with gender female{0} or born after 1980")]
    [InlineData("female patients{0} or male patients born after 1980")]
    [InlineData("female patients or male patients{0} or active patients born after 1980")]
    [InlineData("female patients or male patients{0} born after 1980")]
    [InlineData("female patients{0} born after 1980 or patients named Jones")]
    [InlineData("observations with status final or for patients{0} named Smith")]
    [InlineData("observations with status final or for patients{0} named Smith and born after 1980")]
    [InlineData("observations for patients named Smith{0} or born after 1980")]
    [InlineData("observations for patients named Smith{0}, or with status final")]
    [InlineData("observations for patients{0} or with status final")]
    public void An_option_between_conditions_changes_no_reading(string text)
    {
        static string Plain(string text) => text.Replace("{0}", string.Empty, StringComparison.Ordinal);
        static string Criteria(string query) => query.Replace("&_count=10", string.Empty, StringComparison.Ordinal).Replace("&_sort=_id", string.Empty, StringComparison.Ordinal);
        static List<string> All(string text) =>
            [.. Translate(text).Readings.Select(r => Criteria(r.Query.Readable)).Order(StringComparer.Ordinal)];

        var expected = All(Plain(text));
        Assert.NotEmpty(expected);
        foreach (var option in (string[])[" first 10", " sorted by _id", " sorted by _id first 10"])
        {
            var with = text.Replace("{0}", option, StringComparison.Ordinal);
            CheckRoundTrip(with, Translate(with));
            Assert.True(expected.SequenceEqual(All(with), StringComparer.Ordinal), $"{with}: {Describe(Translate(with))}");
        }
    }

    // A comma before an option can be the option's own, or end the part before it.
    [Theory]
    [InlineData(
        "patients with gender male and with language FR, sorted by name or born after 1980",
        "Patient?_filter=(gender eq male and language eq FR) or birthdate gt 1980&_sort=name", "Patient?gender=male&_filter=language eq FR or birthdate gt 1980&_sort=name")]
    [InlineData(
        "patients with gender male or born after 1980, sorted by name and with language FR",
        "Patient?_filter=gender eq male or (birthdate gt 1980 and language eq FR)&_sort=name", "Patient?_filter=gender eq male or birthdate gt 1980&language=FR&_sort=name")]
    [InlineData(
        "patients with gender male, with language FR, sorted by name or born after 1980",
        "Patient?_filter=(gender eq male and language eq FR) or birthdate gt 1980&_sort=name",
        "Patient?_filter=gender eq male or language eq FR or birthdate gt 1980&_sort=name",
        "Patient?gender=male&_filter=language eq FR or birthdate gt 1980&_sort=name")]
    public void A_comma_before_an_option_can_be_its_own(string text, params string[] readings) => Assert.Equal(readings, Readings(text));

    // An option is never one side of an "or", and the message says why.
    [Theory]
    [InlineData("patients named Smith or sorted by name", "after")]
    [InlineData("patients named Smith, or first 10", "after")]
    [InlineData("patients named Smith or newest first", "after")]
    [InlineData("patients named Smith or only name", "after")]
    [InlineData("patients named Smith or including the GP", "after")]
    [InlineData("patients named Smith or summary only", "after")]
    [InlineData("patients named Smith or sorted by name or born after 1980", "after")]
    [InlineData("patients named Smith or patients sorted by name", "after")]
    [InlineData("patients with either gender male or sorted by name", "after")]
    [InlineData("observations with value over 5 or 10 per page", "after")]
    [InlineData("patients sorted by name or born after 1980", "before")]
    [InlineData("patients first 10 or named Smith", "before")]
    [InlineData("patients including the GP or named Smith", "before")]
    [InlineData("patients with either sorted by name or born after 1980", "before")]
    [InlineData("female patients sorted by name or born after 1980", "before")]
    public void An_option_is_never_a_side_of_an_or(string text, string side)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Equal("or", At(text, message));
        Assert.Contains("whole search", message.Text, StringComparison.Ordinal);
        Assert.Contains($"What is {side} this \"or\"", message.Text, StringComparison.Ordinal);
        if (side == "after")
        {
            Assert.Equal(text.IndexOf(" or ", StringComparison.Ordinal) + 1, message.Start);
        }
    }

    [Fact]
    public void Whose_record_to_search_is_no_side_of_an_or() =>
        Assert.Contains("whose record", FailedWith("patients with gender male in the record of patient 23 or born after 1980", "or-needs-filter").Text, StringComparison.Ordinal);

    // The list of an option goes on with "and".
    [Theory]
    [InlineData("patients only name or gender", "Patient?_elements=name,gender")]
    [InlineData("patients only name, gender or birth date", "Patient?_elements=name,gender,birthDate")]
    [InlineData("patients only name, gender, or birth date", "Patient?_elements=name,gender,birthDate")]
    [InlineData("patients sorted by name or birthdate", "Patient?_sort=name,birthdate")]
    [InlineData("patients including the GP or the organization", "Patient?_include=Patient:general-practitioner&_include=Patient:organization")]
    [InlineData("patients named Smith including the GP or the organization", "Patient?name=Smith&_include=Patient:general-practitioner&_include=Patient:organization")]
    public void Or_in_the_list_of_an_option_is_an_error(string text, string query)
    {
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("or", At(text, message));
        Assert.Equal(["and"], message.Suggestions);
        Assert.Equal(query, Query(Replace(text, message)));
    }

    // With "and", a true or false word can be a condition too (R127).
    [Theory]
    [InlineData("patients with gender male only name or active", "Patient?gender=male&_elements=name,active", "Patient?gender=male&active=true&_elements=name")]
    [InlineData("patients with gender male sorted by name or active", "Patient?gender=male&_sort=name,active", "Patient?gender=male&active=true&_sort=name")]
    public void Or_before_a_true_or_false_word_in_the_list_of_an_option_is_an_error(string text, params string[] readings)
    {
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("or", At(text, message));
        Assert.Equal(["and"], message.Suggestions);
        Assert.Equal(readings.Order(StringComparer.Ordinal), Readings(Replace(text, message)));
    }

    // A word after "or" that can go on with the list is not the start of a condition without a word (R115, R127).
    [Theory]
    [InlineData("patients with gender not male only name or gender female", "only name or gender female", "Patient?_filter=not (gender eq male) or gender eq female&_elements=name")]
    [InlineData("patients with language FR sorted by name or gender female", "sorted by name or gender female", "Patient?_filter=language eq FR or gender eq female&_sort=name")]
    [InlineData("patients with language FR sorted by name, or birthdate after 1980", "sorted by name, or birthdate", "Patient?_filter=language eq FR or birthdate gt 1980&_sort=name")]
    [InlineData("patients with language FR including the GP or organization X", "including the GP or organization X", "Patient?_filter=language eq FR or organization re Organization/X&_include=Patient:general-practitioner")]
    public void A_word_of_the_list_after_or_needs_with(string text, string at, string query)
    {
        var message = FailedWith(text, "condition-in-list");
        Assert.Equal(at, At(text, message));
        Assert.Equal(query, Success(Replace(text, message)).Query!.Readable);
    }

    // "only active" is the element, and also the condition (R82).
    [Theory]
    [InlineData(
        "patients with gender male only active or born after 1980",
        "Patient?_filter=(gender eq male and active eq true) or birthdate gt 1980",
        "Patient?_filter=gender eq male or birthdate gt 1980&_elements=active",
        "Patient?gender=male&_filter=active eq true or birthdate gt 1980")]
    public void Only_and_a_true_or_false_word_has_both_readings(string text, params string[] readings) => Assert.Equal(readings, Readings(text));

    [Theory]
    [InlineData("patients, only active or born after 1980")]
    [InlineData("patients only active, or born after 1980")]
    public void An_element_is_no_side_of_an_or(string text) => Assert.Equal("Patient?_filter=active eq true or birthdate gt 1980", Filtered(text));

    // R127: a true or false word after "and" or a comma can go on with the list of an option, and can be a condition.
    [Theory]
    [InlineData("patients only name and active", "Patient?_elements=name,active", "Patient?active=true&_elements=name")]
    [InlineData("patients only name, active", "Patient?_elements=name,active", "Patient?active=true&_elements=name")]
    [InlineData("patients sorted by name and active", "Patient?_sort=name,active", "Patient?active=true&_sort=name")]
    [InlineData("patients with language FR sorted by name and active", "Patient?language=FR&_sort=name,active", "Patient?language=FR&active=true&_sort=name")]
    [InlineData("patients with language FR only name, gender and active", "Patient?language=FR&_elements=name,gender,active", "Patient?language=FR&active=true&_elements=name,gender")]
    [InlineData("patients only name and active and born after 1980", "Patient?birthdate=gt1980&_elements=name,active", "Patient?active=true&birthdate=gt1980&_elements=name")]
    [InlineData(
        "patients with language FR or born after 1980 only name and active",
        "Patient?_filter=language eq FR or (birthdate gt 1980 and active eq true)&_elements=name",
        "Patient?_filter=language eq FR or birthdate gt 1980&_elements=name,active",
        "Patient?_filter=language eq FR or birthdate gt 1980&active=true&_elements=name")]
    public void A_true_or_false_word_after_the_list_of_an_option_can_be_a_condition(string text, params string[] readings) =>
        Assert.Equal(readings.Order(StringComparer.Ordinal), Readings(text));

    [Theory]
    [InlineData("patients with language FR first 10 and active", "Patient?language=FR&active=true&_count=10")]
    [InlineData("patients only name, with active true", "Patient?active=true&_elements=name")]
    [InlineData("patients only active and name", "Patient?_elements=active,name")]
    public void A_true_or_false_word_that_can_be_one_thing_has_one_reading(string text, string query) => Assert.Equal(query, Query(text));

    // A condition that is there twice for one record is written once.
    [Theory]
    [InlineData("patients, only name and active true, sorted by name and active", "Patient?active=true&_sort=name&_elements=name", "Patient?active=true&_sort=name,active&_elements=name")]
    [InlineData("patients sorted by name and active, with active true", "Patient?active=true&_sort=name", "Patient?active=true&_sort=name,active")]
    [InlineData("active patients sorted by name and active", "Patient?active=true&_sort=name", "Patient?active=true&_sort=name,active")]
    [InlineData("patients with gender male and gender male", "Patient?gender=male")]
    [InlineData("observations for patients named Smith and named Smith", "Observation?patient.name=Smith")]
    [InlineData("patients with gender male and gender female and gender male", "Patient?gender=male&gender=female")]
    public void A_condition_that_is_there_twice_is_written_once(string text, params string[] readings) =>
        Assert.Equal(readings.Order(StringComparer.Ordinal), OneOrMore(text));

    // Two records, the parts of two components, and what is passed as it is stay as they are.
    [Theory]
    [InlineData("patients with an organization named Acme and an organization named Acme", "Patient?organization.name=Acme&organization.name=Acme")]
    [InlineData("patients raw \"a=1\" and raw \"a=1\"", "Patient?a=1&a=1")]
    [InlineData(
        "observations with component code X and component value over 5 and component code X and component value under 10",
        "Observation?component-code-value-quantity=X$gt5&component-code-value-quantity=X$lt10")]
    public void Conditions_that_are_not_about_one_record_stay(string text, string query) => Assert.Equal(query, Query(text));

    // The adjectives of a noun with more conditions after "or" are about both sides, and here nothing else is said on the
    // side of the noun. That is no reading, as in "claims for male patients or named Smith". The adjectives of the noun
    // around it, which are also said of both sides, do not change that: the "or" is never lost.
    [Theory]
    [InlineData("claims for male patients or named Smith")]
    [InlineData("claims for female patients and with an active organization or with type prov")]
    [InlineData("observations for female patients and with an active organization or with type prov")]
    [InlineData("observations for female patients and with an active organization or partof 5")]
    public void An_or_with_only_a_noun_on_one_side_is_an_error(string text) => Assert.Equal("or", At(text, FailedWith(text, "and-or-unclear")));

    [Theory]
    [InlineData("observations for male patients and for male patients and for male patients or active")]
    [InlineData("claims for male patients and for male patients and for male patients or born after 1980")]
    [InlineData("accounts for male patients and for male patients and for male patients and for male patients or active")]
    public void An_or_with_only_nouns_on_one_side_is_an_error(string text) => Assert.Equal("or", At(text, FailedWith(text, "or-needs-filter")));

    [Theory]
    [InlineData(
        "encounters for female patients and with an active organization or named Acme",
        "Encounter?patient.gender=female&_filter=patient.organization.active eq true or patient.name sw \"Acme\"")]
    [InlineData(
        "claims for female patients and with an active organization or named Acme",
        "Claim?patient.gender=female&_filter=patient.organization.active eq true or patient.name sw \"Acme\"")]
    public void An_or_after_two_nouns_is_never_lost(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData(
        "encounters for female patients and with an active organization or with type prov",
        "Encounter?patient.gender=female&_filter=patient.organization.active eq true or type eq prov",
        "Encounter?_filter=(patient.gender eq female and patient.organization.active eq true) or type eq prov",
        "Encounter?patient.gender=female&_filter=service-provider.active eq true or type eq prov",
        "Encounter?_filter=(patient.gender eq female and service-provider.active eq true) or type eq prov")]
    public void An_or_after_two_nouns_is_in_every_reading(string text, params string[] readings) =>
        Assert.Equal(readings.Order(StringComparer.Ordinal), OneOrMore(text));

    // The condition is never a result alone: where the list has the word already, and where the "or" needs a condition before it.
    [Theory]
    [InlineData("patients sorted by active, name and active", "Patient?active=true&_sort=active,name")]
    [InlineData("patients only name and active or born after 1980", "Patient?_filter=active eq true or birthdate gt 1980&_elements=name")]
    public void A_true_or_false_word_that_can_only_be_a_condition_after_a_list_is_an_error(string text, string query) =>
        Assert.Equal(query, Query(Replace(text, FailedWith(text, "condition-in-list"))));

    // R203: "and" and "or" between a date key or element and a date with no name say no more than no word between.
    [Theory]
    [InlineData("diagnostic reports sorted by issued and after 2024", "DiagnosticReport?date=gt2024&_sort=issued", "DiagnosticReport?issued=gt2024&_sort=issued")]
    [InlineData(
        "diagnostic reports with status final sorted by issued and after 2024",
        "DiagnosticReport?status=final&date=gt2024&_sort=issued", "DiagnosticReport?status=final&issued=gt2024&_sort=issued")]
    [InlineData(
        "diagnostic reports with status final sorted by issued or after 2024",
        "DiagnosticReport?_filter=status eq final or date gt 2024&_sort=issued", "DiagnosticReport?_filter=status eq final or issued gt 2024&_sort=issued")]
    [InlineData(
        "diagnostic reports with status final sorted by code then issued and in 2024",
        "DiagnosticReport?status=final&date=2024&_sort=code,issued", "DiagnosticReport?status=final&issued=2024&_sort=code,issued")]
    [InlineData(
        "diagnostic reports with status final only issued or after 2024",
        "DiagnosticReport?_filter=status eq final or date gt 2024&_elements=issued", "DiagnosticReport?_filter=status eq final or issued gt 2024&_elements=issued")]
    [InlineData(
        "diagnostic reports only code and issued and after 2024",
        "DiagnosticReport?date=gt2024&_elements=code,issued", "DiagnosticReport?issued=gt2024&_elements=code,issued")]
    [InlineData(
        "observations with code X sorted by last updated or after 2020",
        "Observation?_filter=code eq X or _lastUpdated gt 2020&_sort=_lastUpdated", "Observation?_filter=code eq X or date gt 2020&_sort=_lastUpdated")]
    [InlineData(
        "diagnostic reports for patients named Smith sorted by issued and after 2024",
        "DiagnosticReport?patient.name=Smith&date=gt2024&_sort=issued", "DiagnosticReport?patient.name=Smith&issued=gt2024&_sort=issued")]
    [InlineData("diagnostic reports sorted by issued (after 2024)", "DiagnosticReport?date=gt2024&_sort=issued", "DiagnosticReport?issued=gt2024&_sort=issued")]
    [InlineData(
        "diagnostic reports sorted by issued and (after 2024 or with status final)",
        "DiagnosticReport?_filter=date gt 2024 or status eq final&_sort=issued", "DiagnosticReport?_filter=issued gt 2024 or status eq final&_sort=issued")]
    [InlineData(
        "diagnostic reports sorted by issued and either after 2024 or with status final",
        "DiagnosticReport?_filter=date gt 2024 or status eq final&_sort=issued", "DiagnosticReport?_filter=issued gt 2024 or status eq final&_sort=issued")]
    public void A_date_after_a_date_key_and_a_joining_word_is_ambiguous(string text, string first, string second) => Assert.Equal([first, second], Readings(text));

    // Brackets around the date change nothing, also where a noun inside the subject is open, which the date is not about.
    [Theory]
    [InlineData("encounters with a practitioner named Jones sorted by date (after 2020)", "Encounter?practitioner.name=Jones&date=gt2020&_sort=date")]
    [InlineData("encounters with a practitioner named Jones sorted by date (before 2020)", "Encounter?practitioner.name=Jones&date=lt2020&_sort=date")]
    [InlineData("encounters with a practitioner named Jones sorted by date ((after 2020))", "Encounter?practitioner.name=Jones&date=gt2020&_sort=date")]
    [InlineData("encounters with a practitioner named Jones sorted by date and (after 2020)", "Encounter?practitioner.name=Jones&date=gt2020&_sort=date")]
    [InlineData("encounters with a practitioner named Jones sorted by date or (after 2020)", "Encounter?_filter=practitioner.name sw \"Jones\" or date gt 2020&_sort=date")]
    [InlineData("encounters with a practitioner named Jones only period (after 2020)", "Encounter?practitioner.name=Jones&date=gt2020&_elements=period")]
    [InlineData("patients with a GP named Jones only birthDate (after 1980)", "Patient?general-practitioner.name=Jones&birthdate=gt1980&_elements=birthDate")]
    [InlineData("observations for patients sorted by date (after 2020)", "Observation?patient:missing=false&date=gt2020&_sort=date")]
    [InlineData("observations for patients named Smith sorted by date (after 2020)", "Observation?patient.name=Smith&date=gt2020&_sort=date")]
    [InlineData(
        "diagnostic reports for patients named Smith sorted by issued (after 2024)",
        "DiagnosticReport?patient.name=Smith&date=gt2024&_sort=issued", "DiagnosticReport?patient.name=Smith&issued=gt2024&_sort=issued")]
    [InlineData(
        "claims for encounters with a patient named Smith sorted by created (after 2020)",
        "Claim?encounter.patient.name=Smith&encounter.date=gt2020&_sort=created",
        "Claim?encounter.patient.name=Smith&created=gt2020&_sort=created",
        "Claim?encounter:missing=false&patient.name=Smith&created=gt2020&_sort=created")]
    public void Brackets_around_a_date_after_a_date_key_change_nothing(string text, params string[] readings)
    {
        Assert.Equal(readings.Order(StringComparer.Ordinal), OneOrMore(text));
        Assert.Equal(readings.Order(StringComparer.Ordinal), OneOrMore(WithoutBrackets(text)));
    }

    [Fact]
    public void Brackets_around_the_last_days_after_a_date_key_change_nothing()
    {
        const string text = "observations for patients named Smith sorted by date (in the last 7 days)";
        Assert.Equal(Query(WithoutBrackets(text)), Query(text));
    }

    [Theory]
    [InlineData("observations for patients named Smith only issued (after 2020)")]
    [InlineData("observations for patients named Smith only issued and (after 2020)")]
    [InlineData("observations for patients named Smith only issued or (after 2020)")]
    public void Brackets_around_a_date_after_an_element_with_no_parameter_change_nothing(string text) =>
        Assert.Equal(FailedWith(WithoutBrackets(text), "condition-in-list").Text, FailedWith(text, "condition-in-list").Text);

    // What is about the whole search changes the noun too, and cannot be in brackets that are about another one.
    [Theory]
    [InlineData("observations for patients named Smith (sorted by date after 2020)")]
    [InlineData("observations for patients named Smith (only issued and after 2020)")]
    [InlineData("observations for patients named Smith (including the encounter)")]
    [InlineData("observations for patients named Smith with (including their encounters)")]
    [InlineData("observations for patients named Smith (first 10)")]
    [InlineData("observations for patients named Smith (raw \"a=1\")")]
    [InlineData("observations for patients named Smith (using query x)")]
    [InlineData("observations for patients named Smith (in the record of patient 23)")]
    [InlineData("everything (in the record of patient 23)")]
    public void The_whole_search_in_brackets_about_a_noun_is_an_error(string text) => FailedWith(text, "scope-conflict");

    // After the search, a bracket is about any of the open nouns, as a clause is.
    [Theory]
    [InlineData("observations for patients named Smith sorted by date (with gender male)", "Observation?patient.name=Smith&patient.gender=male&_sort=date")]
    [InlineData("observations for patients named Smith sorted by date (with status final)", "Observation?patient.name=Smith&status=final&_sort=date")]
    [InlineData("observations for patients named Smith including the encounter (with gender male)", "Observation?patient.name=Smith&patient.gender=male&_include=Observation:encounter")]
    [InlineData(
        "encounters with a practitioner named Jones sorted by date (after 2020 or with status finished)",
        "Encounter?practitioner.name=Jones&_filter=date gt 2020 or status eq finished&_sort=date")]
    [InlineData("observations for patients named Smith, (matching filter (code eq X))", "Observation?patient.name=Smith&_filter=code eq X")]
    [InlineData("observations for patients named Smith sorted by date (with gender male and after 1980)", "Observation?patient.name=Smith&patient.gender=male&patient.birthdate=gt1980&_sort=date", "Observation?patient.name=Smith&patient.gender=male&patient.death-date=gt1980&_sort=date")]
    public void A_bracket_after_the_whole_search_is_about_an_open_noun(string text, params string[] readings) =>
        Assert.Equal(readings.Order(StringComparer.Ordinal), OneOrMore(text));

    // The key is the main date, a comma ends the list, or a direction ends the key.
    [Theory]
    [InlineData("observations with code X sorted by date or after 2020", "Observation?_filter=code eq X or date gt 2020&_sort=date")]
    [InlineData("diagnostic reports with status final sorted by issued, or after 2024", "DiagnosticReport?_filter=status eq final or date gt 2024&_sort=issued")]
    [InlineData("diagnostic reports with status final sorted by issued descending or after 2024", "DiagnosticReport?_filter=status eq final or date gt 2024&_sort=-issued")]
    [InlineData("observations with code X only issued, or after 2020", "Observation?_filter=code eq X or date gt 2020&_elements=issued")]
    public void A_date_after_a_key_of_the_main_date_or_a_comma_has_one_reading(string text, string query) => Assert.Equal(query, Filtered(text));

    [Theory]
    [InlineData("observations with code X only issued or after 2020", ", or with date after 2020", "Observation?_filter=code eq X or date gt 2020&_elements=issued")]
    [InlineData("observations with code X only issued and after 2020", ", with date after 2020", "Observation?code=X&date=gt2020&_elements=issued")]
    [InlineData("observations only code and issued and after 2020", ", with date after 2020", "Observation?date=gt2020&_elements=code,issued")]
    [InlineData("observations only issued (after 2020)", ", with (date after 2020)", "Observation?date=gt2020&_elements=issued")]
    [InlineData("observations only issued and (after 2020 or with code X)", ", with (date after 2020 or with code X)", "Observation?_filter=date gt 2020 or code eq X&_elements=issued")]
    [InlineData("observations only issued and either after 2020 or with code X", ", with either date after 2020 or with code X", "Observation?_filter=date gt 2020 or code eq X&_elements=issued")]
    public void A_date_after_an_element_with_no_parameter_and_a_joining_word_is_an_error(string text, string ending, string query)
    {
        var message = FailedWith(text, "condition-in-list");
        Assert.Contains("issued cannot be searched by date", message.Text, StringComparison.Ordinal);
        var named = Replace(text, message);
        Assert.EndsWith("issued" + ending, named, StringComparison.Ordinal);
        Assert.Equal(query, Query(named));
    }

    // Nothing before the list is a side of the "or": a word before the subject is one only when the subject is said again.
    [Theory]
    [InlineData("observations only issued or after 2020", "only issued, with date after 2020", "Observation?date=gt2020&_elements=issued")]
    [InlineData("observations only code and issued or after 2020", "only code and issued, with date after 2020", "Observation?date=gt2020&_elements=code,issued")]
    [InlineData("observations first 10 only issued or after 2020", "only issued, with date after 2020", "Observation?date=gt2020&_count=10&_elements=issued")]
    [InlineData("observations in the record of patient 5 only issued or after 2020", "only issued, with date after 2020", "Patient/5/Observation?date=gt2020&_elements=issued")]
    [InlineData("final observations only issued or after 2020", "only issued, with date after 2020", "Observation?status=final&date=gt2020&_elements=issued")]
    [InlineData("observations only issued or (after 2020 or with code X)", "only issued, with (date after 2020", "Observation?_filter=date gt 2020 or code eq X&_elements=issued")]
    [InlineData("observations only issued or either after 2020 or with code X", "only issued, with either date after 2020", "Observation?_filter=date gt 2020 or code eq X&_elements=issued")]
    public void An_unsearched_date_after_or_with_no_condition_before_it_is_joined_with_a_comma(string text, string suggestion, string query)
    {
        var message = FailedWith(text, "condition-in-list");
        Assert.Equal([suggestion], message.Suggestions);
        Assert.DoesNotContain("or with", message.Text, StringComparison.Ordinal);
        Assert.Equal(query, Query(Replace(text, message)));
    }

    // There is a condition before the list, which _filter cannot say. Without the "or" the search would be another one.
    [Theory]
    [InlineData("observations raw \"a=1\" only issued or after 2020")]
    [InlineData("observations in list 42 only issued or after 2020")]
    [InlineData("observations for patients with gender not male only issued or after 2020")]
    public void An_unsearched_date_after_or_with_a_condition_that_a_filter_cannot_say_has_no_suggestion(string text) =>
        Assert.Empty(FailedWith(text, "condition-in-list").Suggestions);

    [Theory]
    [InlineData("conditions with code X only note or after 2024")]
    [InlineData("conditions only note and after 2024")]
    public void A_date_after_an_element_with_no_parameter_on_a_type_with_no_main_date_has_no_suggestion(string text) =>
        Assert.Empty(FailedWith(text, "condition-in-list").Suggestions);

    // R180 and R183 behind a bracket: the type word is a value, with a warning, before "with", a name or a comma.
    [Theory]
    [InlineData("claims for (patients named Smith or practitioner, (gender male))", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male")]
    [InlineData("claims for (patients named Smith or practitioner, ((gender male)))", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male")]
    [InlineData("claims for (patients named Smith or practitioner (with gender male))", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male")]
    [InlineData("claims for (patients named Smith or practitioner (gender male))", "practitioner", "Claim?patient.name=Smith,practitioner&patient.gender=male")]
    [InlineData("observations for (patients with family name Person or Group, (gender male))", "Group", "Observation?patient.family=Person,Group&patient.gender=male")]
    [InlineData(
        "observations for (patients named Smith or Group, (born after 1980 or active))", "Group",
        "Observation?patient.name=Smith,Group&_filter=patient.birthdate gt 1980 or patient.active eq true")]
    [InlineData(
        "observations for (patients named Smith or Group, (active or born after 1980))", "Group",
        "Observation?patient.name=Smith,Group&_filter=patient.active eq true or patient.birthdate gt 1980")]
    [InlineData("patients named Smith or practitioner, and (active or born after 1980)", "practitioner", "Patient?name=Smith,practitioner&_filter=active eq true or birthdate gt 1980")]
    [InlineData("patients named Smith or practitioner, either active or born after 1980", "practitioner", "Patient?name=Smith,practitioner&_filter=active eq true or birthdate gt 1980")]
    [InlineData("observations with category vital-signs or procedure, (with status final)", "procedure", "Observation?category=vital-signs,procedure&status=final")]
    [InlineData("observations with category vital-signs or procedure (with status final)", "procedure", "Observation?category=vital-signs,procedure&status=final")]
    [InlineData("observations with category vital-signs or procedure, (for patients named Smith)", "procedure", "Observation?category=vital-signs,procedure&patient.name=Smith")]
    [InlineData("observations with code X and not procedure (with status final)", "procedure", "Observation?code=X&code:not=procedure&status=final")]
    public void A_type_word_before_a_bracket_is_a_value_with_a_warning(string text, string word, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(result.Messages, m => m.Code == "type-used-as-value");
        Assert.Equal(word, At(text, warning));
        var quoted = Success(Replace(text, warning));
        Assert.Equal(query, quoted.Query!.Readable);
        Assert.DoesNotContain(quoted.Messages, m => m.Code == "type-used-as-value");
    }

    // Before any other word that starts a clause it is a noun, in a bracket as with none.
    [Theory]
    [InlineData("observations with category vital-signs or procedure (for patients named Smith)", "procedure")]
    [InlineData("observations with category vital-signs or procedure ((for patients named Smith))", "procedure")]
    [InlineData("patients named Smith or practitioner (born after 1980)", "practitioner")]
    [InlineData("patients named Smith or practitioner either born after 1980 or active", "practitioner")]
    public void A_type_word_before_a_bracket_and_a_clause_word_is_a_noun(string text, string word)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Equal(word, At(text, message));
        Assert.Equal([$"\"{word}\""], message.Suggestions);
        Assert.Equal(Outcome.Success, Translate(Replace(text, message)).Outcome);
    }

    [Theory]
    [InlineData("groups with type person or practitioner, (with code X)", "Group?type=person,practitioner&code=X")]
    [InlineData("patients (named Smith or practitioner)", "Patient?name=Smith,practitioner")]
    [InlineData("patients (named Smith or practitioner) and active", "Patient?name=Smith,practitioner&active=true")]
    public void A_type_word_that_is_plainly_a_value_next_to_a_bracket_has_no_warning(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == "type-used-as-value");
    }

    // One reading makes the second noun one that the first refers to, which _filter cannot say. A comma ends the first.
    [Theory]
    [InlineData("appointments with a patient named Smith or with a practitioner named Jones", "Appointment?_filter=patient.name sw \"Smith\" or practitioner.name sw \"Jones\"")]
    [InlineData(
        "appointments with status booked or with a patient named Smith or with a practitioner named Jones",
        "Appointment?_filter=status eq booked or patient.name sw \"Smith\" or practitioner.name sw \"Jones\"")]
    [InlineData("encounters (with a patient named Smith or with a practitioner named Jones)", "Encounter?_filter=patient.name sw \"Smith\" or practitioner.name sw \"Jones\"")]

    // In the bracket of a noun, the comma ends the noun in it and not the one of the bracket.
    [InlineData(
        "claims for (encounters with a patient named Smith or with a practitioner named Jones)",
        "Claim?_filter=encounter.patient.name sw \"Smith\" or encounter.practitioner.name sw \"Jones\"")]
    [InlineData("observations for patients named Smith or with identifier not X", "Observation?_filter=patient.name sw \"Smith\" or not (identifier eq X)")]
    public void A_refusal_that_a_comma_solves_suggests_it(string text, string query)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Equal("or", At(text, message));
        Assert.Equal([", or"], message.Suggestions);
        Assert.StartsWith("What is after this \"or\" can be about the patient", message.Text, StringComparison.Ordinal);
        Assert.EndsWith("ends what is said about the patient.", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("general-practitioner", message.Text, StringComparison.Ordinal);
        Assert.Equal(query, Filtered(Replace(text, message)));
    }

    // Here an observation's status is never the patient's: what _filter cannot say is "not male, or final" alone.
    [Fact]
    public void A_refusal_that_a_comma_solves_says_only_what_is_so()
    {
        const string text = "observations for patients named Smith with gender not male or status final";
        var message = FailedWith(text, "or-needs-filter");
        Assert.DoesNotContain("can be about the patient", message.Text, StringComparison.Ordinal);
        Assert.EndsWith("ends what is said about the patient.", message.Text, StringComparison.Ordinal);
        Assert.Equal("Observation?_filter=(patient.name sw \"Smith\" and not (patient.gender eq male)) or status eq final", Filtered(Replace(text, message)));
    }

    // With the comma it would be refused too, or there is nothing that a comma could end.
    [Theory]
    [InlineData("observations for patients named Smith or for practitioners named Jones")]
    [InlineData("observations for patients named Smith, or for practitioners named Jones")]
    [InlineData("appointments with (a patient named Smith or with a practitioner named Jones)")]
    [InlineData("patients with name exactly Smith or born after 1980")]
    public void A_refusal_that_a_comma_does_not_solve_has_no_suggestion(string text) =>
        Assert.Empty(FailedWith(text, "or-needs-filter").Suggestions);

    // Whom a clause is about is the same inside a part of an "or", and so are the warnings (R189 to R192).
    [Theory]
    [InlineData("observations with code X or for patients named Smith whose status is final", "clause-of-outer", "whose status is final")]
    [InlineData("observations with category Z, or with code X or patient with status final", "type-used-as-value", "patient")]
    [InlineData("observations including the encounter with status final or code X", "condition-after-include", "with status final")]
    [InlineData("conditions with clinical status active or for patients named Smith including their encounter", "include-of-subject", "including their encounter")]
    [InlineData("conditions for patients named Smith including their encounter or with clinical status active", "include-of-subject", "including their encounter")]
    public void Warnings_about_whom_a_clause_is_about_are_given_next_to_or(string text, string code, string at)
    {
        var result = Translate(text);
        Assert.NotEqual(Outcome.Failed, result.Outcome);
        CheckRoundTrip(text, result);
        Assert.Equal(at, At(text, Assert.Single(result.Messages, m => m.Code == code)));
    }

    // Design rule 4 with "or": a composite is of conditions outside the filter only, and a warning is never about conditions on
    // the two sides of an "or".
    [Theory]
    [InlineData(
        "observations with component code X and component value over 5 and (status final or code Y) sorted by date",
        "Observation?component-code-value-quantity=X$gt5&_filter=status eq final or code eq Y&_sort=date", 0)]
    [InlineData(
        "observations with (component code X and component value over 5) or with status final, first 10",
        "Observation?_filter=(component-code eq X and component-value-quantity gt 5) or status eq final&_count=10", 1)]
    [InlineData(
        "observations with component code X or component value over 5 sorted by date",
        "Observation?_filter=component-code eq X or component-value-quantity gt 5&_sort=date", 0)]
    [InlineData(
        "observations with component code X or with status final and component value over 5 including the encounter",
        null, 0)]
    [InlineData(
        "patients with an observation with code X and value over 5 and (with gender male or born after 1980) sorted by name",
        "Patient?_has:Observation:patient:code-value-quantity=X$gt5&_filter=gender eq male or birthdate gt 1980&_sort=name", 0)]
    public void Conditions_on_one_record_are_grouped_next_to_or(string text, string? query, int warnings)
    {
        var result = query is null ? Translate(text) : Success(text);
        Assert.Equal(query, result.Query?.Readable);
        Assert.Equal(query is null ? Outcome.Ambiguous : Outcome.Success, result.Outcome);
        Assert.Equal(warnings, result.Messages.Count(m => m.Code == "may-match-different-records"));
    }

    // The suggested query of R147 keeps the options and the includes.
    [Fact]
    public void The_suggested_filter_keeps_the_options()
    {
        const string text = "diagnostic reports with a result with (code X or status final) and value over 5 sorted by date including the encounter";
        var warning = Assert.Single(Success(text).Messages, m => m.Code == "may-match-different-records");
        Assert.EndsWith("&_include=DiagnosticReport:encounter&_sort=date", Assert.Single(warning.Suggestions), StringComparison.Ordinal);
    }

    // What is wrong is that the noun cannot have the condition, not that a value needs quotes.
    [Theory]
    [InlineData("observations with code X or born after 1980", "unknown-parameter", "born")]
    [InlineData("observations with code X or named Smith", "unknown-parameter", "named")]
    [InlineData("patients or practitioners named Smith or born after 1980", "not-shared-by-types", "born")]
    [InlineData("patients named Smith or First", "missing-value", "First")]
    [InlineData("patients named Smith or born", "missing-value", "born")]
    public void A_condition_that_the_noun_cannot_have_says_so(string text, string code, string at) => Assert.Equal(at, At(text, FailedWith(text, code)));

    // The suggestion puts the comma before the "or".
    [Fact]
    public void A_clause_of_an_outer_noun_after_or_has_a_suggestion_that_reads()
    {
        const string text = "encounters with a practitioner named Joe or whose status is finished";
        var result = Success(text);
        var warning = Assert.Single(result.Messages, m => m.Code == "clause-of-outer");
        Assert.Equal("or whose status is finished", At(text, warning));
        var again = Success(Replace(text, warning));
        Assert.Equal(result.Request, again.Request);
        Assert.DoesNotContain(again.Messages, m => m.Code == "clause-of-outer");
    }

    // "deceased before 2020" is the date of the death, which the word alone does not say.
    [Theory]
    [InlineData("patients with gender male and deceased before 2020")]
    [InlineData("patients with gender male or deceased before 2020")]
    public void A_true_or_false_word_with_a_comparison_is_an_error(string text) => Assert.Equal("before", At(text, FailedWith(text, "prefix-not-allowed")));

    // R198: a condition said again after "or" is a condition as any other, so what is near it can be about one side or both.
    [Theory]
    [InlineData(
        "patients with gender male or with gender female and active",
        "Patient?_filter=gender eq male or (gender eq female and active eq true)", "Patient?gender=male,female&active=true")]
    [InlineData(
        "patients with gender male or gender female with address city Boston",
        "Patient?_filter=gender eq male or (gender eq female and address-city sw \"Boston\")", "Patient?gender=male,female&address-city=Boston")]
    [InlineData(
        "patients named Smith or named Jones and born after 1980",
        "Patient?_filter=name sw \"Smith\" or (name sw \"Jones\" and birthdate gt 1980)", "Patient?name=Smith,Jones&birthdate=gt1980")]
    [InlineData(
        "patients named Smith or Brown or named Jones and born after 1980",
        "Patient?_filter=name sw \"Smith\" or name sw \"Brown\" or (name sw \"Jones\" and birthdate gt 1980)", "Patient?name=Smith,Brown,Jones&birthdate=gt1980")]
    [InlineData(
        "patients born after 1980 and named Smith or named Jones",
        "Patient?_filter=(birthdate gt 1980 and name sw \"Smith\") or name sw \"Jones\"", "Patient?birthdate=gt1980&name=Smith,Jones")]
    [InlineData(
        "patients born after 1980 or born before 1950 and active",
        "Patient?_filter=birthdate gt 1980 or (birthdate lt 1950 and active eq true)", "Patient?birthdate=gt1980,lt1950&active=true")]
    [InlineData(
        "patients born after 1980 or born before 1950 and after 1930",
        "Patient?_filter=birthdate gt 1980 or (birthdate lt 1950 and birthdate gt 1930)", "Patient?birthdate=gt1980,lt1950&birthdate=gt1930")]
    [InlineData(
        "patients with language FR, named Smith or named Jones",
        "Patient?_filter=language eq FR or name sw \"Smith\" or name sw \"Jones\"", "Patient?language=FR&name=Smith,Jones")]
    [InlineData(
        "observations for patients named Smith or named Jones and born after 1980",
        "Observation?_filter=patient.name sw \"Smith\" or (patient.name sw \"Jones\" and patient.birthdate gt 1980)", "Observation?patient.name=Smith,Jones&patient.birthdate=gt1980")]
    [InlineData(
        "observations for patient 5 or for patient 6 with status final",
        "Observation?_filter=patient re Patient/5 or (patient re Patient/6 and status eq final)", "Observation?patient=5,6&status=final")]
    [InlineData(
        "patients with gender male or with gender female, first 10, and active",
        "Patient?gender=male,female&active=true&_count=10")]
    public void A_condition_said_again_after_or_can_be_one_side(string text, params string[] readings)
    {
        if (readings.Length == 1)
        {
            Assert.Equal(readings[0], Query(text));
        }
        else
        {
            Assert.Equal(readings.Order(StringComparer.Ordinal), Readings(text));
        }
    }

    // A comma before "or" ends the part before it (R74), as it does for two parameters.
    [Theory]
    [InlineData("patients with gender male, or with gender female with address city Boston", "Patient?_filter=gender eq male or (gender eq female and address-city sw \"Boston\")")]
    [InlineData("patients named Smith, or named Jones and born after 1980", "Patient?_filter=name sw \"Smith\" or (name sw \"Jones\" and birthdate gt 1980)")]
    [InlineData("patients born after 1980 and named Smith, or named Jones", "Patient?_filter=(birthdate gt 1980 and name sw \"Smith\") or name sw \"Jones\"")]
    public void A_comma_before_a_condition_said_again_ends_the_part_before_it(string text, string query) => Assert.Equal(query, Filtered(text));

    // R59: the comma also ends what is said about the linked record, as in ", and named Smith" and ", or born after 1980".
    [Theory]
    [InlineData("patients with an organization named Acme, or named Smith", "Patient?_filter=organization.name sw \"Acme\" or name sw \"Smith\"")]
    [InlineData("patients with an organization named Acme or with language FR, or named Smith", "Patient?_filter=organization.name sw \"Acme\" or language eq FR or name sw \"Smith\"")]
    public void A_condition_said_again_after_a_comma_is_about_the_subject(string text, string query) => Assert.Equal(query, Filtered(text));

    // The same where the subject cannot have the condition: then it is about a noun around the one that the comma ends.
    [Theory]
    [InlineData("observations for patients with an organization named Acme, or named Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("observations for patients with an organization named Acme, or with name Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("observations for patients with an organization named Acme, or whose name is Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("observations for patients whose organization is named Acme, or named Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("observations for patients whose organization's name is Acme, or named Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("observations for patients whose organization's name is Acme, or whose name is Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("observations for patients either with an organization named Acme, or named Smith", "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData("encounters for patients with an organization named Acme, or named Smith", "Encounter?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\"")]
    [InlineData(
        "encounters for active patients with an active organization named Acme, or named Smith",
        "Encounter?patient.active=true&_filter=(patient.organization.active eq true and patient.organization.name sw \"Acme\") or patient.name sw \"Smith\"")]
    [InlineData(
        "observations for patients with an organization named Acme, or named Smith, or named Jones",
        "Observation?_filter=patient.organization.name sw \"Acme\" or patient.name sw \"Smith\" or patient.name sw \"Jones\"")]
    [InlineData(
        "claims for encounters for patients with an organization named Acme, or named Smith",
        "Claim?_filter=encounter.patient.organization.name sw \"Acme\" or encounter.patient.name sw \"Smith\"")]
    [InlineData(
        "claims for encounters for patients with an organization named Acme, or whose name is Smith",
        "Claim?_filter=encounter.patient.organization.name sw \"Acme\" or encounter.patient.name sw \"Smith\"")]
    public void A_comma_before_or_ends_the_innermost_linked_record(string text, string query) => Assert.Equal(query, Filtered(text));

    // With no comma, with only a value, and where no noun around it can have the condition, it is about the innermost noun.
    [Theory]
    [InlineData("observations for (patients with an organization named Acme or named Smith)", "Observation?patient.organization.name=Acme,Smith")]
    [InlineData("observations for (patients with an organization named Acme, or Smith)", "Observation?patient.organization.name=Acme,Smith")]
    [InlineData("observations for patients with an encounter with status finished, or with status planned", "Observation?patient._has:Encounter:patient:status=finished,planned")]
    public void A_condition_that_only_the_innermost_record_can_have_stays_about_it(string text, string query) => Assert.Equal(query, Query(text));

    // With "and" or only a comma, the comma ends every linked record (R59).
    [Theory]
    [InlineData("observations for patients with an organization named Acme, and named Smith")]
    [InlineData("observations for patients with an organization named Acme, named Smith")]
    [InlineData("observations for patients with an organization named Acme, and whose name is Smith")]
    [InlineData("claims for encounters for patients with an organization named Acme, and named Smith")]
    [InlineData("claims for encounters for patients with an organization named Acme, named Smith")]
    public void A_comma_with_no_or_is_about_the_subject_only(string text) =>
        Assert.StartsWith("The comma ends the part about the organization", FailedWith(text, "unknown-parameter").Text, StringComparison.Ordinal);

    // A value after "or" is one more value of the condition, and where nothing is near, a condition said again is too.
    [Theory]
    [InlineData("patients with gender male or female with address city Boston", "Patient?gender=male,female&address-city=Boston")]
    [InlineData("patients with gender male, or female with address city Boston", "Patient?gender=male,female&address-city=Boston")]
    [InlineData("patients named Smith or Jones and born after 1980", "Patient?name=Smith,Jones&birthdate=gt1980")]
    [InlineData("patients born after 1980 or before 1950 and active", "Patient?birthdate=gt1980,lt1950&active=true")]
    [InlineData("patients named Smith or named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith, or named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith or Brown or named Jones or Hall", "Patient?name=Smith,Brown,Jones,Hall")]
    [InlineData("patients named Smith, Brown or named Jones", "Patient?name=Smith,Brown,Jones")]
    [InlineData("patients named Smith or named Jones, and born after 1980", "Patient?name=Smith,Jones&birthdate=gt1980")]
    [InlineData("patients named Smith or named Jones, born after 1980", "Patient?name=Smith,Jones&birthdate=gt1980")]
    [InlineData("patients born after 1980, and named Smith or named Jones", "Patient?birthdate=gt1980&name=Smith,Jones")]
    [InlineData("patients with (gender male or with gender female) and active", "Patient?gender=male,female&active=true")]
    [InlineData("patients born after 1980 with either named Smith or named Jones", "Patient?birthdate=gt1980&name=Smith,Jones")]
    [InlineData("female patients named Smith or named Jones", "Patient?gender=female&name=Smith,Jones")]
    [InlineData("observations for patients named Smith or named Jones", "Observation?patient.name=Smith,Jones")]
    [InlineData("observations for patients named Smith, or named Jones", "Observation?patient.name=Smith,Jones")]
    [InlineData("patients with an organization named Acme or named Smith", "Patient?organization.name=Acme,Smith")]
    [InlineData("patients named Smith or named Jones sorted by name", "Patient?name=Smith,Jones&_sort=name")]
    public void Values_of_one_condition_are_one_list(string text, string query) => Assert.Equal(query, Query(text));

    // One of the readings is what _filter cannot say, so it is an error, as it is for two parameters (R143).
    [Theory]
    [InlineData("patients with an observation named Smith or named Jones")]
    [InlineData("patients with an observation with code X and value over 5 or value under 2")]
    [InlineData("observations with a device for patient 5 or for patient 6")]
    public void A_condition_said_again_that_a_filter_cannot_say_is_an_error(string text) =>
        Assert.Contains("write its name once", FailedWith(text, "or-needs-filter").Text, StringComparison.Ordinal);

    // The type before an id is part of the value.
    [Theory]
    [InlineData("observations for patient 5 or patient 6 with status final", "Observation?patient=5,6&status=final")]
    [InlineData("observations for patient 5 or patient 6 or 7, and with status final", "Observation?patient=5,6,7&status=final")]
    public void A_type_before_an_id_after_or_is_a_value(string text, string query) => Assert.Equal(query, Query(text));

    // What the values of the first condition have is still not shared (R108), and the notes say so.
    [Theory]
    [InlineData("observations with code LOINC 1234-5 or code 5678-9 and status final", "system-not-shared", "5678-9")]
    [InlineData("observations with value over 5 mg or value under 2 and status final", "unit-not-shared", "2")]
    [InlineData("observations with value over 5 or value under 2 mg and status final", "unit-not-shared", "5")]
    public void Nothing_is_shared_with_a_condition_said_again(string text, string code, string at)
    {
        Assert.Equal(2, Readings(text).Count);
        Assert.Equal(at, At(text, Assert.Single(Translate(text).Messages, m => m.Code == code)));
    }

    // R199: a word before the first subject can be about both sides of an "or" with the subject said again.
    [Theory]
    [InlineData(
        "active female patients or male patients",
        "Patient?_filter=(active eq true and gender eq female) or gender eq male", "Patient?active=true&gender=female,male")]
    [InlineData(
        "active female patients named Smith or male patients",
        "Patient?_filter=(active eq true and gender eq female and name sw \"Smith\") or gender eq male",
        "Patient?active=true&_filter=(gender eq female and name sw \"Smith\") or gender eq male")]
    [InlineData(
        "active female patients or patients named Smith",
        "Patient?_filter=(active eq true and gender eq female) or name sw \"Smith\"",
        "Patient?active=true&_filter=gender eq female or name sw \"Smith\"",
        "Patient?gender=female&_filter=active eq true or name sw \"Smith\"")]
    [InlineData(
        "active female patients or male patients or patients named Smith",
        "Patient?_filter=(active eq true and (gender eq female or gender eq male)) or name sw \"Smith\"",
        "Patient?_filter=(active eq true and gender eq female) or gender eq male or name sw \"Smith\"",
        "Patient?active=true&_filter=gender eq female or gender eq male or name sw \"Smith\"")]
    [InlineData(
        "active deceased female patients or male patients",
        "Patient?_filter=(active eq true and deceased eq true and gender eq female) or gender eq male",
        "Patient?active=true&_filter=(deceased eq true and gender eq female) or gender eq male",
        "Patient?deceased=true&_filter=(active eq true and gender eq female) or gender eq male",
        "Patient?active=true&deceased=true&gender=female,male")]

    // The order of the words does not matter.
    [InlineData(
        "female active patients or male patients",
        "Patient?_filter=(gender eq female and active eq true) or gender eq male", "Patient?active=true&gender=female,male")]
    [InlineData(
        "female active patients named Smith or male patients",
        "Patient?_filter=(gender eq female and active eq true and name sw \"Smith\") or gender eq male",
        "Patient?active=true&_filter=(gender eq female and name sw \"Smith\") or gender eq male")]
    [InlineData(
        "active female deceased patients or male patients",
        "Patient?_filter=(active eq true and gender eq female and deceased eq true) or gender eq male",
        "Patient?active=true&_filter=(gender eq female and deceased eq true) or gender eq male",
        "Patient?deceased=true&_filter=(active eq true and gender eq female) or gender eq male",
        "Patient?active=true&deceased=true&gender=female,male")]
    [InlineData(
        "female active patients or male patients or patients named Smith",
        "Patient?_filter=(active eq true and (gender eq female or gender eq male)) or name sw \"Smith\"",
        "Patient?_filter=(gender eq female and active eq true) or gender eq male or name sw \"Smith\"",
        "Patient?active=true&_filter=gender eq female or gender eq male or name sw \"Smith\"")]
    public void A_word_before_the_first_subject_can_be_about_each_side(string text, params string[] readings) =>
        Assert.Equal(readings.Order(StringComparer.Ordinal), Readings(text));

    // Nobody is female and male, so "female" is about its own side only. Neither is a word that the other side has too.
    [Theory]
    [InlineData("female patients named Smith or male patients", "Patient?_filter=(gender eq female and name sw \"Smith\") or gender eq male")]
    [InlineData("female patients named Smith or patients with gender male", "Patient?_filter=(gender eq female and name sw \"Smith\") or gender eq male")]
    [InlineData("active female patients or active male patients", "Patient?_filter=(active eq true and gender eq female) or (active eq true and gender eq male)")]
    [InlineData("female active patients or active male patients", "Patient?_filter=(gender eq female and active eq true) or (active eq true and gender eq male)")]
    [InlineData("female active patients, or male patients", "Patient?_filter=(gender eq female and active eq true) or gender eq male")]
    [InlineData("active female patients, or male patients", "Patient?_filter=(active eq true and gender eq female) or gender eq male")]
    public void A_word_of_a_parameter_that_both_sides_say_is_about_one(string text, string query) => Assert.Equal(query, Filtered(text));

    // A value that is there twice is written once.
    [Theory]
    [InlineData("female patients or female patients", "Patient?gender=female")]
    [InlineData("observations with status final or final observations", "Observation?status=final")]
    [InlineData("patients named Smith or Smith", "Patient?name=Smith")]
    [InlineData("patients named Smith, Jones or Smith", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith or named Jones or named Smith", "Patient?name=Smith,Jones")]
    [InlineData("patients with gender male or female or male", "Patient?gender=male,female")]
    [InlineData("observations with value over 5 mg or over 5 mg or over 5 kg", "Observation?value-quantity=gt5||mg,gt5||kg")]
    public void A_value_that_is_there_twice_is_written_once(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("female patients or female patients or patients named Smith", "Patient?_filter=gender eq female or name sw \"Smith\"")]
    [InlineData("patients named Smith or Smith or with language FR", "Patient?_filter=name sw \"Smith\" or language eq FR")]
    [InlineData("patients with gender not male or with gender not male or named Smith", "Patient?_filter=not (gender eq male) or name sw \"Smith\"")]
    public void A_condition_that_is_there_twice_is_one_test(string text, string query) => Assert.Equal(query, Filtered(text));

    // No value is in a message.
    [Theory]
    [InlineData("patients named Qwerty or with an observation with code Zxcvb")]
    [InlineData("patients born in 1987 or named Qwerty")]
    [InlineData("patients with given name exactly Qwerty or family name Zxcvb")]
    public void A_refused_part_is_named_with_no_value(string text)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.DoesNotContain("Qwerty", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Zxcvb", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("1987", message.Text, StringComparison.Ordinal);
    }
}
