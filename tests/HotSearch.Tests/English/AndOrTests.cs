using System.Diagnostics;

namespace HotSearch.Tests.English;

// Lists of values, "and" between values, and conditions that can never match. The clock is 2026-12-15T09:00Z, in UTC.
public class AndOrTests
{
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

    // The brief.
    [Theory]
    [InlineData("patients with language FR or NL", "Patient?language=FR,NL")]
    [InlineData("patients with language FR and language NL", "Patient?language=FR&language=NL")]
    [InlineData("patients with language FR or NL and language EN", "Patient?language=FR,NL&language=EN")]
    public void Translates(string english, string query)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    // R42: or.
    [Theory]
    [InlineData("observations with status final or amended", "Observation?status=final,amended")]
    [InlineData("observations with status final, amended or corrected", "Observation?status=final,amended,corrected")]
    [InlineData("observations with status final, amended, or corrected", "Observation?status=final,amended,corrected")]
    [InlineData("patients whose gender is either male or female", "Patient?gender=male,female")]
    [InlineData("patients with gender either male or female", "Patient?gender=male,female")]
    [InlineData("patients named either Smith or Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith or Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith, Jones or Brown", "Patient?name=Smith,Jones,Brown")]
    [InlineData("patients whose given name is exactly Eve or Adam", "Patient?given:exact=Eve,Adam")]
    [InlineData("patients named exactly Eve or Adam", "Patient?name:exact=Eve,Adam")]
    [InlineData("patients with gender male or gender female", "Patient?gender=male,female")]
    [InlineData("patients with gender male or with gender female", "Patient?gender=male,female")]
    [InlineData("patients whose gender is male or whose gender is female", "Patient?gender=male,female")]
    [InlineData("patients named Smith or named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients with language FR or language NL or EN", "Patient?language=FR,NL,EN")]
    [InlineData("patients born after 1980 or before 1950", "Patient?birthdate=gt1980,lt1950")]
    [InlineData("patients born after 1980 or born before 1950", "Patient?birthdate=gt1980,lt1950")]
    [InlineData("patients born in 1980 or 1981", "Patient?birthdate=1980,1981")]
    [InlineData("patients born in 1980, 1982 or 1984", "Patient?birthdate=1980,1982,1984")]
    [InlineData("patients born in 1980 or after 1990", "Patient?birthdate=1980,gt1990")]
    [InlineData("patients aged over 60 or under 18", "Patient?birthdate=le1965-12-15,gt2008-12-15")]
    [InlineData("observations with value over 10 or under 2", "Observation?value-quantity=gt10,lt2")]
    [InlineData("observations with value 5 or 6", "Observation?value-quantity=5,6")]
    [InlineData("observations after 2020 or before 2010", "Observation?date=gt2020,lt2010")]
    [InlineData("patients named Smith, gender male", "Patient?name=Smith&gender=male")]
    [InlineData("observations with status final or amended and code LOINC 1234-5", "Observation?status=final,amended&code=http://loinc.org|1234-5")]
    [InlineData("immunizations with status completed or not done", "Immunization?status=completed,not-done")]
    [InlineData("observations for patient 23 or patient 24", "Observation?patient=23,24")]
    [InlineData("observations for patient 23 or for patient 24", "Observation?patient=23,24")]
    [InlineData("value sets with url under http://a.org/ or http://b.org/", "ValueSet?url:below=http://a.org/,http://b.org/")]
    [InlineData("conditions with code in value set http://a.org/vs or http://b.org/vs", "Condition?code:in=http://a.org/vs,http://b.org/vs")]
    public void Or_gives_a_list_of_values(string text, string query) => Assert.Equal(query, Query(text));

    // Design rule 5: what one parameter cannot hold is one _filter. FilterPhraseTests has the rest.
    [Theory]
    [InlineData("patients born between 1980 and 1990 or after 2000", "Patient?_filter=(birthdate ge 1980 and birthdate le 1990) or birthdate gt 2000")]
    [InlineData("patients born after 2000 or between 1950 and 1960", "Patient?_filter=birthdate gt 2000 or (birthdate ge 1950 and birthdate le 1960)")]
    [InlineData("patients aged 60 or 70", "Patient?_filter=(birthdate gt 1965-12-15 and birthdate le 1966-12-15) or (birthdate gt 1955-12-15 and birthdate le 1956-12-15)")]
    [InlineData("observations with value over 10 or between 2 and 4", "Observation?_filter=value-quantity gt 10 or (value-quantity ge 2 and value-quantity le 4)")]
    [InlineData("observations after 2020 or in the next 7 days", "Observation?_filter=date gt 2020 or (date ge 2026-12-15 and date le 2026-12-22)")]
    [InlineData("patients with gender male or born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980")]
    [InlineData("patients named Smith or with gender male", "Patient?_filter=name sw \"Smith\" or gender eq male")]
    [InlineData("patients named Smith or Jones or born after 1980", "Patient?_filter=name sw \"Smith\" or name sw \"Jones\" or birthdate gt 1980")]
    [InlineData("patients with given name Eve or family name Smith", "Patient?_filter=given sw \"Eve\" or family sw \"Smith\"")]
    [InlineData("patients with gender male or not female", "Patient?_filter=gender eq male or not (gender eq female)")]
    [InlineData("patients with gender not male or not female", "Patient?_filter=not (gender eq male) or not (gender eq female)")]
    [InlineData("patients without a gender or named Smith", "Patient?_filter=gender pr false or name sw \"Smith\"")]
    [InlineData("patients without a birth date or born before 1900", "Patient?_filter=birthdate pr false or birthdate lt 1900")]
    public void Or_between_ranges_different_parameters_or_modifiers_is_a_filter(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Contains(result.Messages, m => m.Code == "filter-support");
    }

    [Theory]
    [InlineData("patients with gender male or birthdate 1980")]
    [InlineData("patients with given name Eve or given name exactly Adam")]
    public void Or_with_a_part_that_a_filter_cannot_say_is_an_error(string text) =>
        Assert.Equal("or", At(text, FailedWith(text, "or-needs-filter")));

    // After a value, the date can be the value too.
    [Fact]
    public void A_date_after_a_value_and_or_has_two_readings()
    {
        var result = Translate("observations with value over 5 or after 2020");
        Assert.Equal(
            ["Observation?_filter=value-quantity gt 5 or value-date gt 2020", "Observation?_filter=value-quantity gt 5 or date gt 2020"],
            result.Readings.Select(r => r.Query.Readable));
    }

    [Theory]
    [InlineData("patients born after 1980 or 1950", "1950", "after 1950")]
    [InlineData("observations with value over 5 or 6 mg", "6", "over 6")]
    public void A_value_with_no_comparison_after_one_with_a_comparison_is_unclear(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "bad-value");
        Assert.Equal(at, At(text, message));
        Assert.Equal([suggestion], message.Suggestions);
    }

    [Theory]
    [InlineData("patients born after 1980 and before 1990 or after 2000")]
    [InlineData("patients born after 2000 or before 1950 and after 1940")]
    [InlineData("patients aged over 18 and under 65 or over 80")]
    public void And_then_or_on_one_parameter_is_unclear(string text) => FailedWith(text, "and-or-unclear");

    [Theory]
    [InlineData("patients with language FR, NL")]
    [InlineData("patients named Smith, Jones")]
    public void A_list_with_commas_needs_or(string text) => FailedWith(text, "and-or-unclear");

    [Fact]
    public void Either_needs_or() => Assert.Equal(Outcome.Failed, Translate("patients with gender either male").Outcome);

    // R43: shared parts.
    [Theory]
    [InlineData("observations with code LOINC 1234-5 or 5678-9", "Observation?code=http://loinc.org|1234-5,http://loinc.org|5678-9", "system-shared", "5678-9")]
    [InlineData("observations with value 5 or 6 mg", "Observation?value-quantity=5||mg,6||mg", "unit-shared", "5")]
    [InlineData("observations with value 5 mg or 6", "Observation?value-quantity=5||mg,6||mg", "unit-shared", "6")]
    [InlineData("observations with value over 5 mg or under 2", "Observation?value-quantity=gt5||mg,lt2||mg", "unit-shared", "2")]
    [InlineData("observations with value over 5 or under 2 mg", "Observation?value-quantity=gt5||mg,lt2||mg", "unit-shared", "5")]
    [InlineData("observations for patient 23 or 24", "Observation?patient=23,24", "type-shared", "24")]
    [InlineData("observations with subject Group/5 or 6", "Observation?subject=Group/5,Group/6", "type-shared", "6")]
    public void A_part_named_once_covers_the_list(string text, string query, string code, string at)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code != "other-links");
        Assert.Equal((code, Severity.Note), (message.Code, message.Severity));
        Assert.Equal(at, At(text, message));
    }

    [Theory]
    [InlineData("observations with code LOINC 1234-5 or SNOMED 123", "Observation?code=http://loinc.org|1234-5,http://snomed.info/sct|123")]
    [InlineData("observations with code 1234-5 or LOINC 5678-9", "Observation?code=1234-5,http://loinc.org|5678-9")]
    [InlineData("observations with value 5 mg or 6 g", "Observation?value-quantity=5||mg,6||g")]
    [InlineData("observations with subject Group/5 or Patient/6", "Observation?subject=Group/5,Patient/6")]
    [InlineData("patients with NHS number 9434765919 or 9434765920", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9434765919,https://fhir.nhs.uk/Id/nhs-number|9434765920")]
    public void Parts_named_for_each_value_are_not_shared(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Without_a_system_at_the_end_of_a_list_has_both_readings() =>
        Assert.Equal(
            ["Observation?code=1234-5,|5678-9", "Observation?code=|1234-5,|5678-9"],
            Readings("observations with code 1234-5 or 5678-9 without a system"));

    [Fact]
    public void Not_with_a_shared_system_gives_a_criterion_for_each_code()
    {
        var result = Success("conditions with code not SNOMED 123 or 456");
        Assert.Equal("Condition?code:not=http://snomed.info/sct|123&code:not=http://snomed.info/sct|456", result.Query!.Readable);
        Assert.Equal(["system-shared", "not-includes-missing"], result.Messages.Select(m => m.Code).Order(StringComparer.Ordinal).Reverse());
    }

    // R44: and.
    [Theory]
    [InlineData("patients with language FR and NL", "language FR and NL", "language FR or NL", "language FR and language NL")]
    [InlineData("patients with gender male and female", "gender male and female", "gender male or female", "gender male and gender female")]
    [InlineData("patients named Smith and Jones", "named Smith and Jones", "named Smith or Jones", "named Smith and named Jones")]
    [InlineData("patients whose gender is male and female", "gender is male and female", "gender is male or female", "gender is male and gender is female")]
    public void A_bare_value_after_and_is_unclear(string text, string at, string either, string both)
    {
        var message = FailedWith(text, "and-or-unclear");
        Assert.Equal(at, At(text, message));
        Assert.Equal([either, both], message.Suggestions);
        Success(Replace(text, message, 0));
        Success(Replace(text, message, 1));
    }

    [Theory]
    [InlineData("observations with code 1234-5 and status final", "Observation?code=1234-5&status=final")]
    [InlineData("patients with gender male and named Smith", "Patient?gender=male&name=Smith")]
    [InlineData("patients with language FR and not NL", "Patient?language=FR&language:not=NL")]
    public void And_before_a_clause_is_and(string text, string query) => Assert.Equal(query, Query(text));

    // R45: conditions that can never match.
    [Theory]
    [InlineData("patients with gender male and gender female", "Patient?gender=male&gender=female")]
    [InlineData("patients born before 1980 and after 1990", "Patient?birthdate=lt1980&birthdate=gt1990")]
    [InlineData("patients aged between 65 and 18", "Patient?birthdate=le1961-12-15&birthdate=gt2007-12-15")]
    [InlineData("patients with active true and active false", "Patient?active=true&active=false")]

    // A8: an encounter has one patient.
    [InlineData("encounters for patients with gender male and gender female", "Encounter?patient.gender=male&patient.gender=female")]
    public void A_condition_that_can_never_match_warns(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("never-matches", Severity.Warning), (message.Code, message.Severity));
    }

    [Theory]
    [InlineData("patients born after 1980 and before 1990")]
    [InlineData("patients aged between 18 and 65")]
    [InlineData("patients with gender male and gender male")]
    [InlineData("observations with code 1234-5 and code 5678-9")]
    [InlineData("observations after 2020 and before 2010")]
    public void A_condition_that_can_match_does_not_warn(string text) =>
        Assert.DoesNotContain(Success(text).Messages, m => m.Code == "never-matches");

    // Found by trying phrases.
    [Theory]
    [InlineData("patients born neither in 1980 nor in 1990", "Patient?birthdate=ne1980&birthdate=ne1990")]
    [InlineData("conditions with code text diabetes or text asthma", "Condition?code:text=diabetes,asthma")]
    [InlineData("value sets with url under http://a.org/ or under http://b.org/", "ValueSet?url:below=http://a.org/,http://b.org/")]
    [InlineData("patients with given name Eve or Adam and family name Smith or Jones", "Patient?given=Eve,Adam&family=Smith,Jones")]
    [InlineData("observations with value 5 or 6 and after 2020", "Observation?value-quantity=5,6&date=gt2020")]
    [InlineData("patients with language FR and not NL", "Patient?language=FR&language:not=NL")]
    [InlineData("patients named \"Smith or Jones\"", "Patient?name=Smith or Jones")]
    [InlineData("patients named Smith, or Jones", "Patient?name=Smith,Jones")]
    public void Phrases_that_were_tried(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    [Theory]
    [InlineData("observations with code LOINC 1234-5 and not 5678-9", "Observation?code=http://loinc.org|1234-5&code:not=http://loinc.org|5678-9")]
    [InlineData("observations with code not LOINC 1234-5 and not 5678-9", "Observation?code:not=http://loinc.org|1234-5&code:not=http://loinc.org|5678-9")]
    public void And_not_shares_the_system(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Contains(result.Messages, m => m.Code == "system-shared");
    }

    [Theory]
    [InlineData("value sets with url under http://acme.org/ or above http://acme.org/a/b", "or-needs-filter")]
    [InlineData("observations for patient 23, 24, 25", "and-or-unclear")]
    [InlineData("patients named Smith or Jones and Brown", "and-or-unclear")]
    [InlineData("patients with gender neither male", "and-or-unclear")]
    [InlineData("patients with gender male nor female", "unknown-word")]
    [InlineData("patients named Smith or Text", "missing-value")]
    public void Phrases_that_were_tried_and_fail(string text, string code) => FailedWith(text, code);

    // R150: an unquoted word that starts a noun phrase is never the next value of a list. The subject can be said again
    // before a condition (R185).
    [Theory]
    [InlineData("patients named Smith or patients named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith or Jones or patients named Brown", "Patient?name=Smith,Jones,Brown")]
    [InlineData("patients named Smith, Jones or patients named Brown", "Patient?name=Smith,Jones,Brown")]
    [InlineData("patients named Smith, or patients named Brown", "Patient?name=Smith,Brown")]
    [InlineData("patients named either Smith or patients named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith or a patient named Jones", "Patient?name=Smith,Jones")]
    [InlineData("patients named Smith or female patients named Jones", "Patient?_filter=name sw \"Smith\" or (gender eq female and name sw \"Jones\")")]
    [InlineData("patients named Smith or an active patient named Jones", "Patient?_filter=name sw \"Smith\" or (active eq true and name sw \"Jones\")")]
    [InlineData("patients with name exactly Smith or patients with name exactly Jones", "Patient?name:exact=Smith,Jones")]
    [InlineData("patients with gender male or female patients named Jones", "Patient?_filter=gender eq male or (gender eq female and name sw \"Jones\")")]
    [InlineData("patients with gender not male or patients named Jones", "Patient?_filter=not (gender eq male) or name sw \"Jones\"")]
    [InlineData("observations with code X or observations with code Y", "Observation?code=X,Y")]
    [InlineData("observations with value over 5 or observations with code X", "Observation?_filter=value-quantity gt 5 or code eq X")]
    [InlineData("observations after 2020 or observations with code X", "Observation?_filter=date gt 2020 or code eq X")]
    [InlineData("observations with code under X or observations with code Y", "Observation?_filter=code ss X or code eq Y")]
    [InlineData("patients tagged x or patients named Jones", "Patient?_filter=_tag eq x or name sw \"Jones\"")]
    public void The_subject_after_or_is_not_a_value(string text, string query) => Assert.Equal(query, Success(text).Query!.Readable);

    [Theory]
    [InlineData("patients named Smith or patients")]
    [InlineData("patients with gender male or not patients named Jones")]
    [InlineData("patients with gender neither male nor patients named Jones")]
    [InlineData("patients with GP 5 or patients named Jones")]
    [InlineData("observations with code text diabetes or observations with code X")]
    [InlineData("observations with code LOINC 1234-5 or diagnostic reports with code X")]
    [InlineData("observations with subject Patient/5 or patients named Jones")]
    public void A_noun_after_or_is_not_a_value(string text)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.EndsWith("or", At(text, message), StringComparison.Ordinal);
    }

    // R180: so is one resource with no article, before every word that starts a clause. In quotes it is a value.
    [Theory]
    [InlineData("for practitioner 5")]
    [InlineData("without a GP")]
    [InlineData("having gender male")]
    [InlineData("who have gender male")]
    [InlineData("that have gender male")]
    [InlineData("whose gender is male")]
    [InlineData("named Jones")]
    [InlineData("born after 1980")]
    [InlineData("aged 60")]
    [InlineData("older than 60")]
    [InlineData("younger than 60")]
    [InlineData("referred to by an observation")]
    [InlineData("updated since 2024")]
    [InlineData("tagged vip")]
    [InlineData("conforming to http://example.org/p")]
    [InlineData("mentioning asthma")]
    [InlineData("in list 4")]
    [InlineData("in the record of practitioner 5")]
    [InlineData("from source http://example.org/s")]
    [InlineData("using query q")]
    [InlineData("raw \"a=b\"")]
    [InlineData("after 2020")]
    [InlineData("before 2020")]
    [InlineData("since 2020")]
    [InlineData("from 2020")]
    [InlineData("up to 2020")]
    [InlineData("until 2020")]
    [InlineData("on 2020-01-01")]
    [InlineData("in 2020")]
    [InlineData("about 2020")]
    [InlineData("around 2020")]
    [InlineData("approximately 2020")]
    [InlineData("between 2019 and 2020")]
    [InlineData("starting after 2020")]
    [InlineData("ending before 2020")]
    [InlineData("today")]
    [InlineData("with id 5")]
    public void A_type_word_before_a_clause_is_not_a_value(string clause)
    {
        var text = $"patients named Smith or patient {clause}";
        var message = FailedWith(text, "or-needs-filter");
        Assert.Equal("patient", At(text, message));
        Assert.Equal(["\"patient\""], message.Suggestions);
        var quoted = Translate(Replace(text, message));
        Assert.NotEmpty(quoted.Readings);
        Assert.All(quoted.Readings, r => Assert.Contains("name=Smith,patient", r.Query.Readable, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("practitioners named Jones or practitioner for patient 5", "practitioner", "Practitioner?name=Jones,practitioner&_has:Patient:general-practitioner:_id=5")]
    [InlineData("patients named Smith or practitioner born after 1980", "practitioner", "Patient?name=Smith,practitioner&birthdate=gt1980")]
    [InlineData("patients with family name Smith or patient for organization 7", "patient", "Patient?family=Smith,patient&organization=7")]
    [InlineData("patients named Smith, Jones or patient tagged vip", "patient", "Patient?name=Smith,Jones,patient&_tag=vip")]
    [InlineData("locations named Ward or location near 52.48,-1.89", "location", "Location?name=Ward,location&near=52.48|-1.89")]
    [InlineData("observations with category imaging or procedure for patient 5", "procedure", "Observation?category=imaging,procedure&patient=5")]
    [InlineData("observations with code LOINC 1234-5 or procedure today", "procedure", "Observation?code=http://loinc.org|1234-5,http://loinc.org|procedure&date=2026-12-15")]
    [InlineData("observations with code text asthma or diagnostic report for patient 5", "diagnostic report", "Observation?code:text=asthma,diagnostic report&patient=5")]
    [InlineData("observations with code neither X nor procedure for patient 5", "procedure", "Observation?code:not=X&code:not=procedure&patient=5")]
    [InlineData("patients tagged x or patient for practitioner 5", "patient", "Patient?_tag=x,patient&general-practitioner=Practitioner/5")]
    [InlineData("patients conforming to http://example.org/p or patient for practitioner 5", "patient", "Patient?_profile=http://example.org/p,patient&general-practitioner=Practitioner/5")]
    [InlineData("patients with an observation with code X or observation with code Y", "observation", "Patient?_has:Observation:patient:code=X,observation&_has:Observation:patient:code=Y")]
    public void A_type_word_before_a_clause_can_be_quoted_as_a_value(string text, string word, string query)
    {
        var message = FailedWith(text, "or-needs-filter");
        Assert.Equal(word, At(text, message));
        Assert.Equal(query, Query(Replace(text, message)));
    }

    [Fact]
    public void A_type_word_before_a_clause_is_not_a_value_about_a_linked_resource() =>
        FailedWith("observations for patients named Smith or patient for practitioner 5", "or-needs-filter");

    // Where no one would give the word as a value, or quotes are not enough, there is no suggestion.
    [Theory]
    [InlineData("patients with GP 5 or encounter for organization 6")]
    [InlineData("observations for patient 5 or patient for practitioner 6")]
    [InlineData("observations with value 5 or observation for patient 5")]
    [InlineData("observations with value over 5 or observation for patient 5")]
    [InlineData("observations after 2020 or observation for patient 5")]
    [InlineData("patients with gender male or patient for practitioner 5")]
    [InlineData("patients named Smith or (patient for practitioner 5)")]
    [InlineData("observations with code X or not procedure for patient 5")]
    public void A_type_word_that_quotes_do_not_help_has_no_suggestion(string text) =>
        Assert.Empty(FailedWith(text, "or-needs-filter").Suggestions);

    [Theory]
    [InlineData("observations with code X and not observation for patient 5", "observation", "Observation?code=X&code:not=observation&patient=5")]
    [InlineData("observations with code not X and not procedure updated since 2024", "procedure", "Observation?code:not=X&code:not=procedure&_lastUpdated=ge2024")]
    public void A_type_word_before_a_clause_after_and_not_is_not_a_value(string text, string word, string query)
    {
        var message = FailedWith(text, "unknown-word");
        Assert.Equal(word, At(text, message));
        Assert.Equal(query, Query(Replace(text, message)));
    }

    // "not" cannot be used on these parameters, or the word is not one of their codes.
    [Theory]
    [InlineData("patients named Smith and not patient for practitioner 5")]
    [InlineData("patients with gender male and not patient for practitioner 5")]
    [InlineData("patients with GP 5 and not patient for organization 6")]
    [InlineData("patients with gender male and not patients")]
    public void A_type_word_after_and_not_that_quotes_do_not_help_has_no_suggestion(string text) =>
        Assert.Empty(FailedWith(text, "unknown-word").Suggestions);

    // Before "with" the clause can be about the subject, so the word stays a value, and a warning says so.
    [Theory]
    [InlineData("patients named Smith or practitioner with id 5", "practitioner", "Patient?name=Smith,practitioner&_id=5")]
    [InlineData("patients named Smith, Jones or practitioner with id 5", "practitioner", "Patient?name=Smith,Jones,practitioner&_id=5")]
    [InlineData("questionnaires with title Consent or Contract with status active", "Contract", "Questionnaire?title=Consent,Contract&status=active")]
    [InlineData("observations with category imaging or procedure with status final", "procedure", "Observation?category=imaging,procedure&status=final")]
    [InlineData("observations with code text asthma or condition with status final", "condition", "Observation?code:text=asthma,condition&status=final")]
    [InlineData("observations with code X and not procedure with status final", "procedure", "Observation?code=X&code:not=procedure&status=final")]
    [InlineData("observations with code neither X nor procedure with status final", "procedure", "Observation?code:not=X&code:not=procedure&status=final")]
    [InlineData("patients with GP 5 or encounter with id 6", "encounter", "Patient?general-practitioner=5,encounter&_id=6")]
    public void A_type_word_before_with_is_a_value_with_a_warning(string text, string word, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages, m => m.Code == "type-used-as-value");
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(word, At(text, message));
        Assert.Equal([$"\"{word}\""], message.Suggestions);
        var quoted = Success(Replace(text, message));
        Assert.Equal(query, quoted.Query!.Readable);
        Assert.DoesNotContain(quoted.Messages, m => m.Code == "type-used-as-value");
    }

    [Theory]
    [InlineData("patients named Smith or Person", "Patient?name=Smith,Person")]
    [InlineData("patients named Smith or \"practitioner\" with id 5", "Patient?name=Smith,practitioner&_id=5")]
    [InlineData("patients named Smith or \"patient\" for practitioner 5", "Patient?name=Smith,patient&general-practitioner=Practitioner/5")]

    // A fixed code of the parameter.
    [InlineData("groups with type person or practitioner with code X", "Group?type=person,practitioner&code=X")]
    [InlineData("groups with type person or practitioner for patient 5", "Group?type=person,practitioner&member=Patient/5")]
    [InlineData("groups with type person or practitioner updated since 2024", "Group?type=person,practitioner&_lastUpdated=ge2024")]
    [InlineData("groups with type person and not practitioner for patient 5", "Group?type=person&type:not=practitioner&member=Patient/5")]

    // Straight after a modifier or a code system.
    [InlineData("patients with name exactly Smith or exactly practitioner with id 5", "Patient?name:exact=Smith,practitioner&_id=5")]
    [InlineData("observations with code SNOMED 5 or SNOMED procedure for patient 5", "Observation?code=http://snomed.info/sct|5,http://snomed.info/sct|procedure&patient=5")]
    [InlineData("observations with code SNOMED 5 or SNOMED procedure with status final", "Observation?code=http://snomed.info/sct|5,http://snomed.info/sct|procedure&status=final")]

    // "nor" goes on with the list, and "without a system" is about the code.
    [InlineData("observations with code neither X nor procedure nor Y", "Observation?code:not=X&code:not=procedure&code:not=Y")]
    [InlineData("observations with code LOINC 1234-5 or procedure without a system", "Observation?code=http://loinc.org|1234-5,|procedure")]
    [InlineData("observations with code LOINC 1234-5 or procedure with no system", "Observation?code=http://loinc.org|1234-5,|procedure")]
    public void A_type_word_that_is_plainly_a_value_has_no_warning(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == "type-used-as-value");
    }

    [Theory]
    [InlineData("patients named Smith, practitioner with id 5 or Jones")]
    [InlineData("patients named Smith, patient for practitioner 5")]
    [InlineData("patients named Smith, patient for practitioner 5 or Jones")]
    [InlineData("patients named Smith and patient for practitioner 5")]
    [InlineData("observations with code X, observation for patient 5")]
    [InlineData("observations with code X and observation for patient 5")]
    [InlineData("observations with value 5, observation for patient 5")]
    [InlineData("observations with subject Patient/5, patient for practitioner 6")]
    [InlineData("patients named Smith, patients named Jones")]
    [InlineData("patients named Smith, patients or Jones")]
    [InlineData("patients named Smith and patients named Jones")]
    [InlineData("patients named Smith, and patients named Jones")]
    [InlineData("patients named Smith and female patients named Jones")]
    [InlineData("patients with gender male, female patients")]
    [InlineData("observations with code X and not observations with code Y")]
    [InlineData("observations with code not X and not observations with code Y")]
    [InlineData("observations with code X and not a final observation")]
    public void A_noun_after_a_comma_or_and_is_not_a_value(string text) => Assert.Equal(Outcome.Failed, Translate(text).Outcome);

    [Fact]
    public void A_noun_after_and_not_can_be_quoted_as_a_value()
    {
        const string text = "observations with code X and not observations";
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("observations", At(text, message));
        Assert.Equal("Observation?code=X&code:not=observations", Query(Replace(text, message)));
    }

    [Theory]
    [InlineData("patients named Smith or \"patients\"", "Patient?name=Smith,patients")]
    [InlineData("patients named Smith, \"Groups\" or Jones", "Patient?name=Smith,Groups,Jones")]
    [InlineData("observations with code text diabetes or \"observations\"", "Observation?code:text=diabetes,observations")]
    [InlineData("patients named Smith or \"female patients\"", "Patient?name=Smith,female patients")]

    // Not the start of a noun phrase: one resource, with no article.
    [InlineData("patients named Smith or Person", "Patient?name=Smith,Person")]
    [InlineData("questionnaires with title Consent or Contract with status active", "Questionnaire?title=Consent,Contract&status=active")]
    [InlineData("patients with gender male or female", "Patient?gender=male,female")]

    // A fixed code of the parameter.
    [InlineData("capability statements with resource Patient or Media", "CapabilityStatement?resource=Patient,Media")]
    [InlineData("groups with type person or practitioner with code X", "Group?type=person,practitioner&code=X")]
    public void A_type_name_that_is_a_value(string text, string query) => Assert.Equal(query, Query(text));

    // R99: a system written in a value is that value's own.
    [Theory]
    [InlineData(
        "observations with code LOINC 1234-5 or http://snomed.info/sct|1 or 2",
        "Observation?code=http://loinc.org|1234-5,http://snomed.info/sct|1,2", "2")]
    [InlineData("observations with code LOINC 1234-5 or http://acme.org|9 or 10", "Observation?code=http://loinc.org|1234-5,http://acme.org|9,10", "10")]
    [InlineData("observations with code http://loinc.org|1234-5 or 5678-9", "Observation?code=http://loinc.org|1234-5,5678-9", "5678-9")]
    [InlineData("observations with code http://loinc.org|1 or 2 or 3", "Observation?code=http://loinc.org|1,2,3", "2 or 3")]
    [InlineData("observations with code LOINC 1, http://snomed.info/sct|2 or 3", "Observation?code=http://loinc.org|1,http://snomed.info/sct|2,3", "3")]
    [InlineData("observations with code LOINC 1 or code http://a.org|2 or 3", "Observation?code=http://loinc.org|1,http://a.org|2,3", "3")]
    [InlineData("observations with code http://loinc.org|1 or 2, 3 or 4", "Observation?code=http://loinc.org|1,2,3,4", "2, 3 or 4")]
    public void A_system_written_in_a_value_is_not_shared(string text, string query, string at)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("system-not-shared", Severity.Note), (message.Code, message.Severity));
        Assert.Equal(at, At(text, message));
    }

    [Theory]
    [InlineData("conditions with code neither http://loinc.org|1 nor 2", "Condition?code:not=http://loinc.org|1&code:not=2")]
    [InlineData("observations with code http://loinc.org|1 and not 2", "Observation?code=http://loinc.org|1&code:not=2")]
    [InlineData("observations with code not http://loinc.org|1 and not 2", "Observation?code:not=http://loinc.org|1&code:not=2")]
    public void A_system_written_in_a_value_is_not_shared_after_nor_or_and_not(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Equal("2", At(text, Assert.Single(result.Messages, m => m.Code == "system-not-shared")));
        Assert.DoesNotContain(result.Messages, m => m.Code == "system-shared");
    }

    [Fact]
    public void A_system_named_after_a_written_one_is_shared_again()
    {
        const string text = "observations with code LOINC 1 or http://a.org|2 or SNOMED 3 or 4";
        var result = Success(text);
        Assert.Equal("Observation?code=http://loinc.org|1,http://a.org|2,http://snomed.info/sct|3,http://snomed.info/sct|4", result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("system-shared", "4"), (message.Code, At(text, message)));
    }

    // R100: a number between two different units takes the one before or the one after, all together.
    [Theory]
    [InlineData("observations with value 5 mg or 6 or 7 g", "Observation?value-quantity=5||mg,6||g,7||g", "Observation?value-quantity=5||mg,6||mg,7||g")]
    [InlineData("observations with value 5 mg or 6 or 7 or 8 g", "Observation?value-quantity=5||mg,6||g,7||g,8||g", "Observation?value-quantity=5||mg,6||mg,7||mg,8||g")]
    [InlineData("observations with value 5 mg, 6 or 7 g", "Observation?value-quantity=5||mg,6||g,7||g", "Observation?value-quantity=5||mg,6||mg,7||g")]
    [InlineData("observations with value 5 mg or 6 or 7 g or 8", "Observation?value-quantity=5||mg,6||g,7||g,8||g", "Observation?value-quantity=5||mg,6||mg,7||g,8||g")]
    [InlineData(
        "observations with value over 5 mg or over 6 g or under 2 or under 3 kg",
        "Observation?value-quantity=gt5||mg,gt6||g,lt2||g,lt3||kg",
        "Observation?value-quantity=gt5||mg,gt6||g,lt2||kg,lt3||kg")]
    [InlineData(
        "observations with value neither 5 mg nor 6 nor 7 g",
        "Observation?value-quantity=ne5||mg&value-quantity=ne6||g&value-quantity=ne7||g",
        "Observation?value-quantity=ne5||mg&value-quantity=ne6||mg&value-quantity=ne7||g")]
    public void A_number_between_two_units_has_two_readings(string text, string first, string second) =>
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), Readings(text));

    [Theory]
    [InlineData("observations with value 5 mg or 6 or 7 mg", "Observation?value-quantity=5||mg,6||mg,7||mg")]
    [InlineData("observations with value 5 or 6 mg or 7", "Observation?value-quantity=5||mg,6||mg,7||mg")]
    public void A_number_between_the_same_units_has_one_reading(string text, string query) => Assert.Equal(query, Query(text));

    // R101: "without a system" covers the whole list or only its own code.
    [Theory]
    [InlineData(
        "observations with code 1 without a system or 2 or 3 or 4 or 5 or 6 or 7",
        "Observation?code=|1,2,3,4,5,6,7", "Observation?code=|1,|2,|3,|4,|5,|6,|7")]
    [InlineData("observations with code 1 or 2 without a system or 3", "Observation?code=1,|2,3", "Observation?code=|1,|2,|3")]
    [InlineData("observations with code 1 or 2 without a system or 3 or 4 without a system", "Observation?code=1,|2,3,|4", "Observation?code=|1,|2,|3,|4")]
    public void Without_a_system_has_two_readings_for_the_list(string text, string first, string second) =>
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), Readings(text));

    [Theory]
    [InlineData("observations with code 1 without a system or 2 without a system", "Observation?code=|1,|2")]
    [InlineData("observations with code 1 without a system or LOINC 2 or 3", "Observation?code=|1,http://loinc.org|2,http://loinc.org|3")]
    public void Without_a_system_with_nothing_to_share_has_one_reading(string text, string query) => Assert.Equal(query, Query(text));

    // R108: a name said again starts a new group, which shares nothing with the values before it.
    [Theory]
    [InlineData("observations with code 1 without a system or code 2 or 3", "Observation?code=|1,2,3")]
    [InlineData("observations with code 1 without a system or code 2 or 3 or 4", "Observation?code=|1,2,3,4")]
    [InlineData("observations with code LOINC 1 or code LOINC 2 or 3", "Observation?code=http://loinc.org|1,http://loinc.org|2,http://loinc.org|3")]
    public void A_name_said_again_shares_no_system_without_a_system(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Without_a_system_is_shared_only_inside_its_group() =>
        Assert.Equal(
            ["Observation?code=|1,2,3,4", "Observation?code=|1,|2,3,4"],
            Readings("observations with code 1 without a system or 2 or code 3 or 4"));

    [Theory]
    [InlineData("observations with code LOINC 1 or code 2 or 3", "Observation?code=http://loinc.org|1,2,3", "system-not-shared", "2 or 3")]
    [InlineData("observations with code LOINC 1 or |2 or 3", "Observation?code=http://loinc.org|1,|2,3", "system-not-shared", "3")]
    [InlineData("observations with value 5 mg or value 6 or 7", "Observation?value-quantity=5||mg,6,7", "unit-not-shared", "6 or 7")]
    [InlineData("observations with value 5 or value 6 mg", "Observation?value-quantity=5,6||mg", "unit-not-shared", "5")]
    [InlineData("observations with subject Group/5 or subject 6", "Observation?subject=Group/5,6", "type-not-shared", "6")]
    public void A_part_is_not_shared_across_a_name_said_again(string text, string query, string code, string at)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal((code, Severity.Note), (message.Code, message.Severity));
        Assert.Equal(at, At(text, message));
    }

    [Theory]
    [InlineData("observations with value 5 mg or value 6 or 7 g", "Observation?value-quantity=5||mg,6||g,7||g")]
    [InlineData("observations with subject Group/5 or subject Patient/6 or 7", "Observation?subject=Group/5,Patient/6,Patient/7")]
    public void Sharing_works_inside_the_new_group(string text, string query) => Assert.Equal(query, Query(text));

    // R45: a quantity that can be a range is not said never to match.
    [Fact]
    public void A_quantity_that_can_be_a_range_does_not_warn() =>
        Assert.DoesNotContain(Success("conditions with onset age over 5 years and onset age under 3 years").Messages, m => m.Code == "never-matches");

    [Fact]
    public void A_duration_that_can_never_match_warns() =>
        Assert.Contains(Success("encounters with length over 10 min and length under 5 min").Messages, m => m.Code == "never-matches");

    // A long list is quick and does not throw.
    [Fact]
    public void A_list_of_2000_values_is_quick()
    {
        var values = Enumerable.Range(0, 2_000).Select(i => $"c{i}").ToList();
        var text = "patients with language " + string.Join(" or ", values);
        var watch = Stopwatch.StartNew();
        var result = Translate(text);
        watch.Stop();
        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Equal("Patient?language=" + string.Join(',', values), result.Query!.Readable);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }

    [Theory]
    [InlineData("patients whose gender is not {0}")]
    [InlineData("patients named {1}")]
    [InlineData("observations with value {2} mg")]
    [InlineData("patients born in {3}")]
    public void Other_lists_of_2000_values_do_not_throw_and_are_quick(string form)
    {
        var codes = string.Join(" or ", Enumerable.Repeat("male", 2_000));
        var names = string.Join(", ", Enumerable.Range(0, 1_999).Select(i => $"N{i}")) + " or N1999";
        var numbers = string.Join(" or ", Enumerable.Range(0, 2_000));
        var years = string.Join(" or ", Enumerable.Range(0, 2_000).Select(i => 1000 + i));
        var text = string.Format(System.Globalization.CultureInfo.InvariantCulture, form, codes, names, numbers, years);
        var watch = Stopwatch.StartNew();
        var result = Translate(text);
        watch.Stop();
        Assert.NotEqual(Outcome.Ambiguous, result.Outcome);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }
}
