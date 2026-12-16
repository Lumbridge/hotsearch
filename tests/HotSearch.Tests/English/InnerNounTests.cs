using System.Globalization;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.English;

// Linked resources together with the rest of the language: adjectives before an inner noun, several types and every type
// as the subject, compartments, common parameters, near, raw and named queries, and links that can be of several types.
// The clock is 2026-12-15T09:00Z, in UTC.
public class InnerNounTests
{
    private static readonly SearchTranslator Stu3 = new(FhirVersion.Stu3, new TranslatorOptions { Clock = FixedClock.Default });
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });
    private static readonly SearchTranslator R5 = new(FhirVersion.R5, new TranslatorOptions { Clock = FixedClock.Default });

    private static string Query(string text, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result.Query!.Readable;
    }

    private static List<string> Readings(string text, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Translate(text);
        Assert.True(result.Outcome == Outcome.Ambiguous, $"{text}: {result.Outcome} {Describe(result)}");
        return [.. result.Readings.Select(r => r.Query.Readable).Order(StringComparer.Ordinal)];
    }

    private static Message FailedWith(string text, string code, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Translate(text);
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

    // ---- Adjectives before an inner noun (R84) ----

    [Theory]
    [InlineData("patients with a final observation", "Patient?_has:Observation:patient:status=final")]
    [InlineData("patients with any final observation", "Patient?_has:Observation:patient:status=final")]
    [InlineData("observations for female patients", "Observation?patient.gender=female")]
    [InlineData("observations for active female patients", "Observation?patient.active=true&patient.gender=female")]
    [InlineData("patients with active conditions", "Patient?_has:Condition:patient:clinical-status=active")]
    [InlineData("patients with a final or amended observation", "Patient?_has:Observation:patient:status=final,amended")]
    [InlineData("patients whose GP is an active practitioner", "Patient?general-practitioner:Practitioner.active=true")]
    [InlineData("patients whose GP is an active practitioner named Jones", "Patient?general-practitioner:Practitioner.active=true&general-practitioner:Practitioner.name=Jones")]
    [InlineData("patients referred to by a final observation", "Patient?_has:Observation:patient:status=final")]
    [InlineData("patients with an active condition and a final observation", "Patient?_has:Condition:patient:clinical-status=active&_has:Observation:patient:status=final")]
    [InlineData("patients with an observation and an active condition", "Patient?_has:Observation:patient:_id:missing=false&_has:Condition:patient:clinical-status=active")]
    [InlineData("patients with (a final observation with code 123)", "Patient?_has:Observation:patient:status=final&_has:Observation:patient:code=123")]
    [InlineData("observations for (female patients) with code 123", "Observation?patient.gender=female&code=123")]
    [InlineData("observations for (patients with an active care team)", "Observation?patient._has:CareTeam:patient:status=active")]
    [InlineData("patients with a final observation via performer", "Patient?_has:Observation:performer:status=final")]
    [InlineData("observations with an in progress encounter via encounter", "Observation?encounter.status=in-progress")]
    [InlineData("final observations for female patients", "Observation?status=final&patient.gender=female")]
    public void An_adjective_can_describe_an_inner_noun(string english, string query) => Assert.Equal(query, Query(english));

    // The criteria about the noun say that there is one, so no other criterion does.
    [Fact]
    public void A_noun_with_an_adjective_needs_no_other_criterion()
    {
        var result = R4.Translate("practitioners with a completed task via owner");
        Assert.Equal("Practitioner?_has:Task:owner:status=completed", result.Query?.Readable);
        Assert.Empty(result.Messages);
    }

    // "named" straight after the noun describes it, with or without an adjective. After "and" it can be about either,
    // because something is said about the practitioner already.
    [Fact]
    public void A_clause_after_a_noun_with_an_adjective_is_read_as_after_any_noun()
    {
        Assert.Equal(
            "Patient?general-practitioner:Practitioner.gender=female&general-practitioner:Practitioner.name=Jones",
            Query("patients with a female practitioner named Jones"));
        Assert.Equal(
            [
                "Patient?general-practitioner:Practitioner.gender=female&general-practitioner:Practitioner.name=Jones",
                "Patient?general-practitioner:Practitioner.gender=female&name=Jones",
            ],
            Readings("patients with a female practitioner and named Jones"));
        Assert.Equal(
            "Patient?general-practitioner:Practitioner.gender=female&name=Jones",
            Query("patients with a female practitioner, named Jones"));
    }

    [Theory]
    [InlineData("patients with an other observation", "unknown-word", null)]
    [InlineData("observations for other patients", "not-an-adjective", "observations for patients with gender other")]
    [InlineData("observations for unknown patients", "not-an-adjective", "observations for patients with gender unknown")]
    [InlineData("patients with a not final observation", "not-an-adjective", "patients with an observation whose status is not final")]
    [InlineData("patients with a final and amended observation", "and-or-unclear", "patients with a final or amended observation")]
    [InlineData("patients with a red observation", "unknown-word", "patients with an observation with category red")]
    [InlineData("observations whose subject is a tall patient", "unknown-word", null)]
    [InlineData("patients with an active observation", "unknown-word", "patients with an observation with category active")]
    public void An_adjective_that_cannot_be_read_is_an_error(string text, string code, string? suggested)
    {
        var message = FailedWith(text, code);
        if (suggested is null)
        {
            Assert.Empty(message.Suggestions);
        }
        else
        {
            Assert.Equal(suggested, Replace(text, message));
            Assert.NotEqual(Outcome.Failed, R4.Translate(suggested).Outcome);
        }
    }

    // "patients with final observation" and "for female patient" have no article and no plural.
    [Theory]
    [InlineData("patients with final observation", "final observation", "a final observation")]
    [InlineData("observations for female patient", "female patient", "a female patient")]
    [InlineData("patients referred to by final observation", "final observation", "a final observation")]
    public void One_resource_with_an_adjective_needs_an_article(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "unknown-resource");
        Assert.Equal(at, At(text, message));
        Assert.Equal([suggestion], message.Suggestions);
        Query(Replace(text, message));
    }

    [Fact]
    public void An_id_takes_no_adjective()
    {
        var message = FailedWith("observations for female patient 23", "unknown-resource");
        Assert.Contains("for patient 23", message.Text, StringComparison.Ordinal);
        Assert.Equal("observations for patient 23", Replace("observations for female patient 23", message));
    }

    // "an active GP" can be a practitioner, a role or an organization, and the adjectives of each are its own.
    [Fact]
    public void An_adjective_before_a_parameter_asks_for_the_type()
    {
        const string Text = "patients with an active GP";
        var message = FailedWith(Text, "adjective-on-several-types");
        Assert.Equal("an active GP", At(Text, message));
        Assert.Contains("an active practitioner via GP", message.Suggestions);
        Assert.Equal("Patient?general-practitioner:Practitioner.active=true", Query(Replace(Text, message, message.Suggestions.ToList().IndexOf("an active practitioner via GP"))));
    }

    [Fact]
    public void Absence_of_a_noun_with_an_adjective_is_an_error()
    {
        var message = FailedWith("patients without a final observation", "cannot-search-for-absence");
        Assert.Contains("final observation", message.Text, StringComparison.Ordinal);
    }

    // With no noun to be parallel to, "and a" needs "with", with or without an adjective.
    [Fact]
    public void And_a_noun_with_an_adjective_needs_with()
    {
        const string Text = "patients named Smith and a final observation";
        var message = FailedWith(Text, "unknown-word");
        Assert.Equal("Patient?name=Smith&_has:Observation:patient:status=final", Query(Replace(Text, message)));
    }

    // ---- Several types and every type as the subject (R88, R111) ----

    [Theory]
    [InlineData("observations and conditions for patients named Smith", "?_type=Observation,Condition&patient.name=Smith")]
    [InlineData("conditions and observations for patients named Smith", "?_type=Condition,Observation&patient.name=Smith")]
    [InlineData("observations and conditions for patient 23", "?_type=Observation,Condition&patient=23")]
    [InlineData("observations and conditions for patient 23 or 24", "?_type=Observation,Condition&patient=23,24")]
    [InlineData("observations and conditions for female patients", "?_type=Observation,Condition&patient.gender=female")]
    [InlineData("observations and conditions for patients via subject named Smith", "?_type=Observation,Condition&subject:Patient.name=Smith")]
    [InlineData("observations and conditions whose subject is a patient named Smith", "?_type=Observation,Condition&subject:Patient.name=Smith")]
    [InlineData("observations and procedures with an encounter via encounter", "?_type=Observation,Procedure&encounter:missing=false")]
    [InlineData("everything with a provenance via target", "?_has:Provenance:target:_id:missing=false")]
    [InlineData("everything in the record of patient 23 with a provenance via target", "Patient/23/*?_has:Provenance:target:_id:missing=false")]
    public void A_link_of_several_types_is_one_that_every_type_has(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("{0} and {1} for patients named Smith", "observations", "conditions")]
    [InlineData("{0} and {1} with an encounter", "observations", "procedures")]
    [InlineData("{0} and {1} with an encounter", "observations", "diagnostic reports")]
    [InlineData("{0} and {1} for patient 23", "observations", "practitioners")]
    [InlineData("{0} and {1} for practitioner 5", "observations", "conditions")]
    [InlineData("{0} and {1} with a task", "patients", "practitioners")]
    [InlineData("{0} and {1} for practitioners", "encounters", "procedures")]
    public void The_order_of_the_types_changes_nothing_but_the_types(string text, string first, string second)
    {
        var one = R4.Translate(string.Format(CultureInfo.InvariantCulture, text, first, second));
        var other = R4.Translate(string.Format(CultureInfo.InvariantCulture, text, second, first));
        Assert.Equal(one.Outcome, other.Outcome);
        Assert.Equal(Parameters(one), Parameters(other));
        Assert.Equal(one.Messages.Select(m => (m.Code, m.Text)), other.Messages.Select(m => (m.Code, m.Text)));

        static List<string> Parameters(Translation result) =>
            [.. result.Readings.Select(r => r.Query.Readable[(r.Query.Readable.IndexOf('&', StringComparison.Ordinal) + 1)..]).Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData("observations and practitioners for patient 23", "Practitioner")]
    [InlineData("observations and practitioners for patients named Smith", "Practitioner")]
    [InlineData("observations and organizations for patients", "Organization")]
    [InlineData("everything for patients named Smith", "every type")]
    [InlineData("everything with an observation", "Every type")]
    [InlineData("everything in the record of patient 23 with an encounter", "every type")]
    public void A_link_that_a_type_lacks_is_an_error_that_names_it(string text, string lacking)
    {
        var message = FailedWith(text, "not-shared-by-types");
        Assert.Contains(lacking, message.Text, StringComparison.Ordinal);
    }

    // Every type has the links "entity" and "target" to Provenance, but for a practitioner the link would be "agent".
    [Fact]
    public void Types_that_are_linked_in_different_ways_need_via()
    {
        const string Text = "everything with a provenance";
        var message = FailedWith(Text, "not-shared-by-types");
        Assert.Equal("provenance", At(Text, message));
        Assert.Equal(["provenance via entity", "provenance via target"], message.Suggestions);
        Assert.All(Enumerable.Range(0, 2), i => Query(Replace(Text, message, i)));
    }

    [Fact]
    public void Everything_for_a_patient_suggests_the_record()
    {
        const string Text = "everything for patient 23";
        var message = FailedWith(Text, "not-shared-by-types");
        Assert.Equal("Patient/23/*", Query(Replace(Text, message)));

        // A search is in one record only.
        Assert.Empty(FailedWith("everything in the record of patient 23 for practitioner 5", "not-shared-by-types").Suggestions);
    }

    // The note names only the links that every type has, which "via" can name.
    [Fact]
    public void The_note_of_several_types_names_links_that_they_all_have()
    {
        foreach (var text in new[] { "observations and conditions for patients named Smith", "conditions and procedures for patients named Smith", "observations and procedures for patient 23" })
        {
            foreach (var message in R4.Translate(text).Messages)
            {
                Assert.All(Enumerable.Range(0, message.Suggestions.Count), i => Query(Replace(text, message, i)));
            }
        }
    }

    // ---- Compartments (R85) ----

    [Theory]
    [InlineData("observations in the record of patient 23 with a specimen", "Patient/23/Observation?specimen:missing=false")]
    [InlineData("observations in the record of patient 23 with a specimen with type X", "Patient/23/Observation?specimen.type=X")]
    [InlineData("observations with a specimen, in the record of patient 23", "Patient/23/Observation?specimen:missing=false")]
    [InlineData("observations with (a specimen with type X) in the record of patient 23", "Patient/23/Observation?specimen.type=X")]
    [InlineData("observations with a device in the record of patient 23", "Patient/23/Observation?device:Device._id:missing=false")]
    [InlineData("everything with a provenance via target, in the record of patient 23", "Patient/23/*?_has:Provenance:target:_id:missing=false")]
    [InlineData("everything tagged x, in the record of patient 23, tagged y", "Patient/23/*?_tag=x&_tag=y")]
    public void A_record_is_where_the_whole_search_runs(string english, string query) => Assert.Equal(query, Query(english));

    // "a specimen in the record of patient 23": a specimen can be in it too, and FHIR cannot say that.
    [Theory]
    [InlineData("observations with a specimen in the record of patient 23", "observations with a specimen, in the record of patient 23")]
    [InlineData("observations for patients named Smith in the record of patient 23", "observations for patients named Smith, in the record of patient 23")]
    [InlineData("observations whose subject's name is Smith in the record of patient 23", "observations whose subject's name is Smith, in the record of patient 23")]
    [InlineData("everything with a provenance via target in the record of patient 23", "everything with a provenance via target, in the record of patient 23")]
    public void A_record_after_a_noun_that_can_be_in_it_needs_a_comma(string text, string suggested)
    {
        var message = FailedWith(text, "scope-conflict");
        Assert.Equal(suggested, Replace(text, message));
        Query(suggested);
    }

    [Theory]
    [InlineData("observations with (a specimen in the record of patient 23)")]
    [InlineData("patients with (an observation raw \"foo=bar\")")]
    [InlineData("patients with (an observation using query high-risk)")]
    public void A_clause_about_the_whole_search_cannot_be_in_brackets(string text) =>
        Assert.Contains("brackets", FailedWith(text, "scope-conflict").Text, StringComparison.Ordinal);

    // ---- Clauses about the whole search ----

    // The raw parameter says nothing about the observation, so the query still asks for one.
    [Theory]
    [InlineData("patients with an observation raw \"foo=bar\"", "Patient?_has:Observation:patient:_id:missing=false&foo=bar")]
    [InlineData("patients with an observation, raw \"foo=bar\"", "Patient?_has:Observation:patient:_id:missing=false&foo=bar")]
    [InlineData("patients with an observation using query high-risk", "Patient?_has:Observation:patient:_id:missing=false&_query=high-risk")]
    [InlineData("patients with an observation using query high-risk with a=1 and b=2", "Patient?_has:Observation:patient:_id:missing=false&_query=high-risk&a=1&b=2")]
    [InlineData("patients with an observation raw \"foo=bar\" raw \"a=b\"", "Patient?_has:Observation:patient:_id:missing=false&foo=bar&a=b")]
    [InlineData("observations with a specimen raw \"foo=bar\"", "Observation?specimen:missing=false&foo=bar")]
    [InlineData("patients with an observation with a practitioner raw \"foo=bar\"", "Patient?_has:Observation:patient:performer:Practitioner._id:missing=false&foo=bar")]
    [InlineData("patients with an observation raw \"foo=bar\" with code 123", "Patient?_has:Observation:patient:code=123&foo=bar")]
    public void Raw_and_a_named_query_keep_the_linked_resource(string english, string query) =>
        Assert.Equal(Parts(query), Parts(Query(english)));

    private static List<string> Parts(string query) => [.. query.Split('?', '&').Order(StringComparer.Ordinal)];

    // ---- Clauses about any noun ----

    [Theory]
    [InlineData("patients with (an observation updated since 2024)", "Patient?_has:Observation:patient:_lastUpdated=ge2024")]
    [InlineData("patients with an observation, updated since 2024", "Patient?_has:Observation:patient:_id:missing=false&_lastUpdated=ge2024")]
    [InlineData("patients with an observation and updated since 2024", "Patient?_has:Observation:patient:_id:missing=false&_lastUpdated=ge2024")]
    [InlineData("patients updated since 2024 with an observation", "Patient?_lastUpdated=ge2024&_has:Observation:patient:_id:missing=false")]
    [InlineData("observations for (patients in list 42)", "Observation?patient._list=42")]
    [InlineData("observations for patients, in list 42", "Observation?patient:missing=false&_list=42")]
    [InlineData("observations for (patients tagged x or y)", "Observation?patient._tag=x,y")]
    [InlineData("encounters with a location near 52.48,-1.89", "Encounter?location.near=52.48|-1.89")]
    [InlineData("encounters with a location within 10 km of 52.48,-1.89", "Encounter?location.near=52.48|-1.89|10|km")]
    [InlineData("locations near 52.48,-1.89 with an encounter", "Location?near=52.48|-1.89&_has:Encounter:location:_id:missing=false")]
    public void A_common_clause_is_about_the_noun_that_the_text_gives(string english, string query) => Assert.Equal(query, Query(english));

    // Every type has these parameters, so with no comma or bracket the clause can be about either noun.
    [Theory]
    [InlineData("patients with an observation updated since 2024", "Patient?_has:Observation:patient:_id:missing=false&_lastUpdated=ge2024", "Patient?_has:Observation:patient:_lastUpdated=ge2024")]
    [InlineData("patients with an observation tagged x", "Patient?_has:Observation:patient:_id:missing=false&_tag=x", "Patient?_has:Observation:patient:_tag=x")]
    [InlineData("observations for patients in list 42", "Observation?patient._list=42", "Observation?patient:missing=false&_list=42")]
    [InlineData("observations for patients mentioning asthma", "Observation?patient._content=asthma", "Observation?patient:missing=false&_content=asthma")]
    [InlineData("observations for patients conforming to http://example.org/p", "Observation?patient._profile=http://example.org/p", "Observation?patient:missing=false&_profile=http://example.org/p")]
    [InlineData("observations for patients named Smith updated since 2024", "Observation?patient.name=Smith&_lastUpdated=ge2024", "Observation?patient.name=Smith&patient._lastUpdated=ge2024")]
    [InlineData("observations for female patients updated since 2024", "Observation?patient.gender=female&_lastUpdated=ge2024", "Observation?patient.gender=female&patient._lastUpdated=ge2024")]
    public void A_common_clause_after_an_inner_noun_is_ambiguous(string text, params string[] readings) =>
        Assert.Equal(readings.Order(StringComparer.Ordinal), Readings(text));

    // ---- A chain with no type (R132) ----

    [Theory]
    [InlineData("diagnostic reports whose subject's lot number is X", "diagnostic reports whose subject is a device whose lot number is X")]
    [InlineData("diagnostic reports whose subject's serial number is 5", null)]
    public void A_code_that_the_types_read_differently_asks_for_the_type(string text, string? suggested)
    {
        var message = FailedWith(text, "chain-target-unclear", R5);
        Assert.Equal("subject's", At(text, message));
        if (suggested is not null)
        {
            Assert.Equal(suggested, Replace(text, message));
            Query(suggested, R5);
        }
    }

    // The next link is read differently: a reference on ServiceRequest and a token on Task.
    [Fact]
    public void A_link_that_the_types_read_differently_asks_for_the_type()
    {
        var message = FailedWith("imaging studies whose basedon's performer's name is Jones", "chain-target-unclear");
        Assert.Contains("performer", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("subject.lot-number=X")]
    [InlineData("subject.lot-number:missing=true")]
    public void Read_passes_on_a_code_that_the_types_read_differently(string query)
    {
        var (request, messages) = QueryReader.Read("DiagnosticReport?" + query, FhirDefinitions.For(FhirVersion.R5));
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
        var message = Assert.Single(messages);
        Assert.Equal(("chain-target-unclear", Severity.Warning), (message.Code, message.Severity));
        Assert.Equal("DiagnosticReport?" + query, QueryWriter.Write(request).Readable);
    }

    // A request that the caller made: FHIR allows it, so it is one warning; the translator must not write it.
    [Fact]
    public void The_validator_says_once_that_the_types_read_a_code_differently()
    {
        var request = new SearchRequest(
            FhirVersion.R5,
            new TypeScope("DiagnosticReport"),
            [new ParameterCriterion([new ChainStep("subject", null)], "lot-number", null, [new TextValue("X")])],
            [],
            new ResultOptions());
        var message = Assert.Single(RequestValidator.Validate(request, FhirDefinitions.For(FhirVersion.R5)));
        Assert.Equal(("chain-target-unclear", Severity.Warning), (message.Code, message.Severity));
        Assert.Contains("string on Device", message.Text, StringComparison.Ordinal);
        Assert.Contains("subject:Device", message.Suggestions);
        Assert.Equal(Severity.Error, Assert.Single(RequestValidator.ValidateWithSources(request, FhirDefinitions.For(FhirVersion.R5), strict: true)).Message.Severity);
    }

    // Types that lack the code do not matter, because they cannot match.
    [Fact]
    public void A_code_that_only_some_types_have_is_read()
    {
        Assert.Equal("DiagnosticReport?subject.birthdate=1980", Query("diagnostic reports whose subject's birth date is 1980"));
        Assert.Equal("ImagingStudy?subject.death-date=1980", Query("imaging studies whose subject's death date is 1980", R5));
    }
}
