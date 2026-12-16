namespace HotSearch.Tests.English;

// Common parameters (R86, R87, R89), named queries (R90), near (R91) and raw (R92). The clock is 2026-12-15T09:00Z, in
// UTC.
public class CommonParameterTests
{
    private static readonly SearchTranslator R4 = For(FhirVersion.R4);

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

    private static List<string> Readings(string text, SearchTranslator? translator = null)
    {
        var result = Translate(text, translator);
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
    [InlineData("patients with id 23", "Patient?_id=23")]
    [InlineData("conditions with security label X", "Condition?_security=X")]
    [InlineData("conditions conforming to X", "Condition?_profile=X")]
    [InlineData("conditions from source X", "Condition?_source=X")]
    [InlineData("conditions mentioning metastases", "Condition?_content=metastases")]
    [InlineData("conditions with narrative mentioning metastases", "Condition?_text=metastases")]
    [InlineData("allergy intolerances for patient 42 in the current allergies list", "AllergyIntolerance?patient=42&_list=$current-allergies")]
    [InlineData("patients using query name with a=1", "Patient?_query=name&a=1")]
    [InlineData("locations within 10 km of 52.48,-1.89", "Location?near=52.48|-1.89|10|km")]
    [InlineData("patients raw \"-custom=5\"", "Patient?-custom=5")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Raw_has_a_note()
    {
        var message = Assert.Single(Success("patients raw \"-custom=5\"").Messages);
        Assert.Equal(("passed-through", Severity.Note), (message.Code, message.Severity));
    }

    [Theory]
    [InlineData("$current-allergies"), InlineData("$current-drug-allergies"), InlineData("$current-medications"), InlineData("$current-problems")]
    public void A_functional_list_name_is_not_escaped(string list)
    {
        var name = list[1..].Replace('-', ' ');
        Assert.Equal($"AllergyIntolerance?_list={list}", Query($"allergy intolerances in the {name} list"));
    }

    // Common parameters against the type's own (R86).
    [Fact]
    public void Security_label_on_a_type_with_its_own_has_both_readings()
    {
        Assert.Equal(["DocumentReference?_security=X", "DocumentReference?security-label=X"], Readings("document references with security label X"));
        Assert.Equal(["Consent?_security=X", "Consent?security-label=X"], Readings("consents with security label X"));
    }

    [Fact]
    public void Source_on_a_type_with_its_own_has_both_readings()
    {
        Assert.Equal(
            ["MessageHeader?_source=http://acme.org/x", "MessageHeader?source=http://acme.org/x"],
            Readings("message headers from source http://acme.org/x"));
        Assert.Equal(["DocumentManifest?_source=http://a.org", "DocumentManifest?source=http://a.org"], Readings("document manifests from source http://a.org"));
    }

    [Theory]
    [InlineData("conditions tagged with needs-review", "Condition?_tag=needs-review")]
    [InlineData("conditions with tag needs-review", "Condition?_tag=needs-review")]
    [InlineData("conditions with profile http://acme.org/p", "Condition?_profile=http://acme.org/p")]
    [InlineData("conditions conforming to profile http://acme.org/p", "Condition?_profile=http://acme.org/p")]
    [InlineData("conditions with _tag needs-review", "Condition?_tag=needs-review")]
    [InlineData("conditions tagged http://acme.org/tags|needs-review", "Condition?_tag=http://acme.org/tags|needs-review")]
    [InlineData("conditions with security label http://terminology.hl7.org/CodeSystem/v3-Confidentiality|R", "Condition?_security=http://terminology.hl7.org/CodeSystem/v3-Confidentiality|R")]
    public void Common_parameter_phrases(string english, string query) => Assert.Equal(query, Query(english));

    // Lists and "not" through the code of Task 7 (R87).
    [Theory]
    [InlineData("conditions tagged x or y", "Condition?_tag=x,y")]
    [InlineData("conditions tagged x, y or z", "Condition?_tag=x,y,z")]
    [InlineData("conditions tagged x and tagged y", "Condition?_tag=x&_tag=y")]
    [InlineData("conditions tagged x and with security label R", "Condition?_tag=x&_security=R")]
    [InlineData("conditions conforming to http://a.org/p or http://a.org/q", "Condition?_profile=http://a.org/p,http://a.org/q")]
    [InlineData("conditions tagged text urgent", "Condition?_tag:text=urgent")]
    [InlineData("conditions mentioning \"heart attack\"", "Condition?_content=heart attack")]
    [InlineData("conditions mentioning heart or lung", "Condition?_content=heart,lung")]
    public void Lists_and_modifiers(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("conditions not tagged needs-review", "Condition?_tag:not=needs-review")]
    [InlineData("conditions tagged not needs-review", "Condition?_tag:not=needs-review")]
    [InlineData("conditions not tagged x or y", "Condition?_tag:not=x&_tag:not=y")]
    public void Not_on_a_token(string english, string query)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Equal("not-includes-missing", Assert.Single(result.Messages).Code);
    }

    [Theory]
    [InlineData("conditions not mentioning heart", "modifier-not-allowed")]
    [InlineData("conditions not conforming to http://a.org/p", "modifier-not-allowed")]
    [InlineData("conditions not from source http://a.org", "modifier-not-allowed")]
    [InlineData("conditions tagged x and y", "and-or-unclear")]
    [InlineData("conditions not tagged text x", "modifier-not-allowed")]
    public void Not_and_lists_that_cannot_be_said(string text, string code) => Assert.Equal(code, Translate(text).Messages.Single().Code);

    // Updated (R87).
    [Theory]
    [InlineData("patients updated today", "Patient?_lastUpdated=2026-12-15")]
    [InlineData("patients updated yesterday", "Patient?_lastUpdated=2026-12-14")]
    [InlineData("patients updated after 2020", "Patient?_lastUpdated=gt2020")]
    [InlineData("patients updated before 1 March 2020", "Patient?_lastUpdated=lt2020-03-01")]
    [InlineData("patients updated on or after 2020-01-01", "Patient?_lastUpdated=ge2020-01-01")]
    [InlineData("patients updated in 2020", "Patient?_lastUpdated=2020")]
    [InlineData("patients updated 2020-05-01", "Patient?_lastUpdated=2020-05-01")]
    [InlineData("patients updated between 2020 and 2021", "Patient?_lastUpdated=ge2020&_lastUpdated=le2021")]
    [InlineData("patients updated since 2020 and before 2021", "Patient?_lastUpdated=ge2020&_lastUpdated=lt2021")]
    [InlineData("patients last updated since 2020", "Patient?_lastUpdated=ge2020")]
    [InlineData("patients updated today or yesterday", "Patient?_lastUpdated=2026-12-15,2026-12-14")]
    [InlineData("observations updated since 2020 with code 1234-5", "Observation?_lastUpdated=ge2020&code=1234-5")]
    public void Updated(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Updated_in_the_last_days_has_the_note_of_a_period()
    {
        var result = Success("patients updated in the last 7 days");
        Assert.Equal("Patient?_lastUpdated=ge2026-12-08", result.Query!.Readable);
        Assert.Equal("includes-later-dates", Assert.Single(result.Messages).Code);
    }

    [Theory]
    [InlineData("patients not updated since 2020", "not updated since 2020", "updated before 2020")]
    [InlineData("patients not updated after 2020", "not updated after 2020", "updated on or before 2020")]
    [InlineData("patients updated not since 2020", "not since 2020", "before 2020")]
    public void Not_updated_is_an_error_that_suggests_the_opposite(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "bad-value");
        Assert.Equal(at, At(text, message));
        Assert.Equal(suggestion, message.Suggestions[0]);
        Assert.Equal(Outcome.Success, Translate(Replace(text, message)).Outcome);
    }

    [Theory]
    [InlineData("patients not updated today")]
    [InlineData("patients updated not on 2020-01-01")]
    [InlineData("patients updated since 2020 and not 2021-05-01")]
    [InlineData("patients updated in 2020 or not in 2021")]
    [InlineData("patients updated neither today nor yesterday")]
    public void Updated_is_never_ne(string text) => FailedWith(text, "bad-value");

    // Lists (R89).
    [Theory]
    [InlineData("conditions in list 42", "Condition?_list=42")]
    [InlineData("conditions in list 42 and in list 43", "Condition?_list=42&_list=43")]
    [InlineData("conditions in my current problems list", "Condition?_list=$current-problems")]
    [InlineData("conditions in current problems list", "Condition?_list=$current-problems")]
    [InlineData("conditions in the current problem list", "Condition?_list=$current-problems")]
    [InlineData("medication statements in my current medications list", "MedicationStatement?_list=$current-medications")]
    [InlineData("allergy intolerances in the current drug allergies list", "AllergyIntolerance?_list=$current-drug-allergies")]
    [InlineData("conditions in list \"a.b-1\"", "Condition?_list=a.b-1")]
    public void Lists(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Another_current_list_is_an_error_that_names_the_four()
    {
        var message = FailedWith("conditions in the current vaccines list", "bad-value");
        foreach (var name in new[] { "current allergies", "current drug allergies", "current medications", "current problems" })
        {
            Assert.Contains(name, message.Text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("conditions not in list 42", "modifier-not-allowed")]
    [InlineData("conditions not in the current problems list", "modifier-not-allowed")]
    [InlineData("conditions in list", "missing-value")]
    [InlineData("conditions in list a/b", "bad-id")]
    [InlineData("conditions in list 42 or 43", "unknown-word")]
    public void List_errors(string text, string code) => FailedWith(text, code);

    [Fact]
    public void A_word_used_as_a_list_id_gets_a_warning()
    {
        var result = Success("conditions in list problems");
        Assert.Equal("Condition?_list=problems", result.Query!.Readable);
        Assert.Equal("word-used-as-id", Assert.Single(result.Messages).Code);
    }

    // Named queries (R90).
    [Theory]
    [InlineData("patients using query name with a=1, b=2 and c=3", "Patient?_query=name&a=1&b=2&c=3")]
    [InlineData("patients using query name with a=1 and b=2", "Patient?_query=name&a=1&b=2")]
    [InlineData("patients using query name", "Patient?_query=name")]
    [InlineData("patients using the named query current-high-risk", "Patient?_query=current-high-risk")]
    [InlineData("patients using query name with a=1 and gender male", "Patient?_query=name&a=1&gender=male")]
    [InlineData("patients using query name with gender male", "Patient?_query=name&gender=male")]
    [InlineData("patients using query name with a=1 named Smith", "Patient?_query=name&a=1&name=Smith")]
    [InlineData("patients using query name with \"a=x y\"", "Patient?_query=name&a=x y")]
    public void Named_queries(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Each_pair_of_a_named_query_has_a_note()
    {
        var result = Success("patients using query name with a=1 and b=2");
        Assert.Equal(["passed-through", "passed-through"], result.Messages.Select(m => m.Code));
        Assert.Equal(["a=1", "b=2"], result.Messages.Select(m => At("patients using query name with a=1 and b=2", m)));
        Assert.Equal([new RawCriterion("a", "1"), new RawCriterion("b", "2")], result.Request!.Criteria.Skip(1));
    }

    [Theory]
    [InlineData("patients using query name with =1", "bad-raw")]
    [InlineData("patients using query name with a=1&b=2", "bad-raw")]
    [InlineData("patients using query", "missing-value")]
    [InlineData("patients using query x and using query y", "one-query-only")]
    public void Named_query_errors(string text, string code) => FailedWith(text, code);

    // Near (R91).
    [Theory]
    [InlineData("locations within 10km of 52.48,-1.89", "Location?near=52.48|-1.89|10|km")]
    [InlineData("locations within 10 km of 52.48, -1.89", "Location?near=52.48|-1.89|10|km")]
    [InlineData("locations within 500 m of 52.48,-1.89", "Location?near=52.48|-1.89|500|m")]
    [InlineData("locations within 2.5 km of -33.9,151.2", "Location?near=-33.9|151.2|2.5|km")]
    [InlineData("active locations within 10 km of 52.48,-1.89", "Location?status=active&near=52.48|-1.89|10|km")]
    public void Near(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Miles_are_written_as_the_ucum_code_with_a_note()
    {
        var result = Success("locations within 5 miles of 52.48,-1.89");
        Assert.Equal("Location?near=52.48|-1.89|5|[mi_i]", result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("near-distance", Severity.Note), (message.Code, message.Severity));
        Assert.Equal("miles", At("locations within 5 miles of 52.48,-1.89", message));
    }

    [Fact]
    public void Near_with_no_distance_leaves_it_to_the_server()
    {
        var result = Success("locations near 52.48,-1.89");
        Assert.Equal("Location?near=52.48|-1.89", result.Query!.Readable);
        Assert.Equal("near-distance", Assert.Single(result.Messages).Code);
    }

    [Fact]
    public void Near_in_stu3_has_a_distance_parameter() =>
        Assert.Equal("Location?near=52.48:-1.89&near-distance=10||km", Query("locations within 10 km of 52.48,-1.89", For(FhirVersion.Stu3)));

    [Theory]
    [InlineData("locations within 10 km of 95,10", "latitude")]
    [InlineData("locations within 10 km of 10,190", "longitude")]
    [InlineData("locations near 152.48,-1.89", "latitude")]
    public void A_position_out_of_range_says_which_comes_first(string text, string word)
    {
        var message = FailedWith(text, "bad-value");
        Assert.Contains(word, message.Text, StringComparison.Ordinal);
        Assert.Contains("latitude, then longitude", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("observations within 10 km of 52.48,-1.89", "unknown-parameter")]
    [InlineData("locations within 10 furlongs of 52.48,-1.89", "bad-value")]
    [InlineData("locations within 10 of 52.48,-1.89", "bad-value")]
    [InlineData("locations within ten km of 52.48,-1.89", "bad-value")]
    [InlineData("locations within 10 km 52.48,-1.89", "unknown-word")]
    [InlineData("locations near Birmingham", "bad-value")]
    [InlineData("locations near", "missing-value")]
    public void Near_errors(string text, string code) => FailedWith(text, code);

    // Raw (R92).
    [Theory]
    [InlineData("patients raw \"a b=1\"", "Patient?a%20b=1")]
    [InlineData("patients raw \"a#b=1\"", "Patient?a%23b=1")]
    [InlineData("patients raw \"a=x#y\"", "Patient?a=x%23y")]
    [InlineData("patients raw \"a=b=c\"", "Patient?a=b=c")]
    [InlineData("patients raw \"a=%20\"", "Patient?a=%2520")]
    [InlineData("patients named Smith raw \"x=1\" raw \"y=2\"", "Patient?name=Smith&x=1&y=2")]
    [InlineData("everything raw \"x=1\"", "?x=1")]
    public void Raw(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Raw_is_not_escaped_or_read()
    {
        var result = Success("patients raw \"a=1,2|3$4\"");
        Assert.Equal(new RawCriterion("a", "1,2|3$4"), Assert.Single(result.Request!.Criteria));
        Assert.Equal("Patient?a=1,2|3$4", result.Query!.Readable);
    }

    [Fact]
    public void Raw_with_an_ampersand_suggests_one_raw_for_each()
    {
        const string Text = "patients raw \"a=1&b=2\"";
        var message = FailedWith(Text, "bad-raw");
        Assert.Equal("Patient?a=1&b=2", Query(Replace(Text, message)));
    }

    [Theory]
    [InlineData("patients raw \"abc\"", "bad-raw")]
    [InlineData("patients raw \"=5\"", "bad-raw")]
    [InlineData("patients raw \"\"", "bad-raw")]
    [InlineData("patients raw a=1", "bad-raw")]
    [InlineData("patients raw", "missing-value")]
    [InlineData("patients raw \"a=\"", "bad-raw")]
    [InlineData("patients raw \"a=1 \"", "bad-raw")]
    [InlineData("patients raw \"a= 1\"", "bad-raw")]
    [InlineData("patients using query name with a=", "bad-raw")]
    [InlineData("patients using query name with \"a=1 \"", "bad-raw")]
    public void Bad_raw(string text, string code) => FailedWith(text, code);

    [Fact]
    public void Raw_unquoted_suggests_quotes()
    {
        const string Text = "patients raw a=1";
        var message = FailedWith(Text, "bad-raw");
        Assert.Equal("Patient?a=1", Query(Replace(Text, message)));
    }

    // New clause words are still names (R31).
    [Theory]
    [InlineData("patients named Near", "Patient?name=Near")]
    [InlineData("patients named Updated", "Patient?name=Updated")]
    [InlineData("patients named Raw", "Patient?name=Raw")]
    [InlineData("patients named Tagged", "Patient?name=Tagged")]
    [InlineData("patients named Within", "Patient?name=Within")]
    [InlineData("patients named Using", "Patient?name=Using")]
    [InlineData("patients named Mentioning", "Patient?name=Mentioning")]
    [InlineData("patients named Smith updated today", "Patient?name=Smith&_lastUpdated=2026-12-15")]
    [InlineData("observations with value over 5 mg updated today", "Observation?value-quantity=gt5||mg&_lastUpdated=2026-12-15")]
    public void Clause_words_are_still_values(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("observations for patient updated")]
    [InlineData("observations for patient near")]
    public void Clause_words_are_not_ids(string text) => Assert.Equal("missing-value", Translate(text).Messages.Single().Code);

    // No text throws.
    [Theory]
    [InlineData("everything in the record of")]
    [InlineData("in the record of patient 23")]
    [InlineData("patients raw")]
    [InlineData("patients raw \"")]
    [InlineData("patients using query \"\" with")]
    [InlineData("locations within")]
    [InlineData("locations within 10")]
    [InlineData("locations within 10 km")]
    [InlineData("locations within 10 km of")]
    [InlineData("locations within 10 km of ,")]
    [InlineData("locations within 10 km of 1,")]
    [InlineData("locations within 10 km of ,1")]
    [InlineData("locations within 1e400 km of 1,1")]
    [InlineData("locations near 1e400,1")]
    [InlineData("locations near NaN,1")]
    [InlineData("not")]
    [InlineData("patients not")]
    [InlineData("patients not updated")]
    [InlineData("patients updated")]
    [InlineData("patients updated not")]
    [InlineData("patients tagged")]
    [InlineData("patients in the current")]
    [InlineData("patients in the current list")]
    [InlineData("patients in my")]
    [InlineData("final")]
    [InlineData("final or")]
    [InlineData("not final")]
    [InlineData("final and , patients")]
    [InlineData("and patients")]
    [InlineData("everything and patients")]
    [InlineData("patients and")]
    [InlineData("patients ,")]
    [InlineData("female patients and")]
    [InlineData("(female) patients")]
    [InlineData("\"female\" patients")]
    public void Odd_text_does_not_throw(string text)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var result = Translate(text, For(version));
            Assert.NotNull(result);
        }
    }

    // R210: raw is never in a _filter, with a link or without, and it is not one of the values of another condition.
    [Theory]
    [InlineData("patients raw \"organization.name=Acme\" or born after 1980")]
    [InlineData("observations raw \"encounter.status=finished\" or with status final")]
    [InlineData("observations raw \"patient._id=5\" or with status final")]
    [InlineData("encounters raw \"patient.identifier=X\" or raw \"identifier=Y\"")]
    [InlineData("observations with code 1 or raw \"_has:Observation:has-member:code=1\"")]
    [InlineData("patients raw \"general-practitioner.name=Jones\" or born after 1980")]
    [InlineData("patients raw \"name=Smith\" or born after 1980")]
    [InlineData("patients named Smith or raw \"name=Jones\"")]
    [InlineData("patients raw \"gender=male\" or raw \"gender=female\"")]
    [InlineData("patients raw \"organization.name=Acme\" or raw \"organization.name=Bupa\"")]
    [InlineData("patients raw \"organization.name=Acme\" or raw \"organization.name=Acme\"")]
    [InlineData("patients either raw \"organization.name=Acme\" or born after 1980")]
    [InlineData("patients with an organization named Acme or raw \"partof.name=Acme\"")]
    public void Raw_beside_or_needs_a_filter_that_cannot_say_it(string text)
    {
        var message = FailedWith(text, MessageCodes.OrNeedsFilter);
        Assert.Contains("a raw parameter", message.Text, StringComparison.Ordinal);
    }

    // Raw beside a filter, and not in it.
    [Theory]
    [InlineData("patients raw \"organization.name=Acme\" and (named Smith or born after 1980)", "Patient?organization.name=Acme&_filter=name sw \"Smith\" or birthdate gt 1980")]
    [InlineData("patients with gender male or female and raw \"link:Patient.gender=male\"", "Patient?gender=male,female&link:Patient.gender=male")]

    // Raw takes nothing from a composite that the rest of the text makes (design rule 4).
    [InlineData("observations with component code X and component value over 5 and raw \"component-code=Y\"", "Observation?component-code-value-quantity=X$gt5&component-code=Y")]
    [InlineData("observations with component code X and raw \"component-code=Y\" and component value over 5", "Observation?component-code-value-quantity=X$gt5&component-code=Y")]
    public void Raw_changes_no_other_condition(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == MessageCodes.MayMatchDifferentRecords);
    }

    // The note is about the gender of the patient: raw on the gender of a linked patient does not answer it.
    [Theory]
    [InlineData("patients with gender not male and raw \"link:Patient.gender:missing=false\"", true)]
    [InlineData("patients with gender not male and raw \"gender:missing=false\"", false)]
    public void Raw_on_a_linked_record_does_not_answer_a_note(string text, bool noted) =>
        Assert.Equal(noted, Success(text).Messages.Any(m => m.Code == MessageCodes.NotIncludesMissing));

    // R112: raw cannot set what the model holds itself.
    [Theory]
    [InlineData("observations and conditions raw \"_type=Patient\"", FhirVersion.R4)]
    [InlineData("everything raw \"_type=Patient\"", FhirVersion.R4)]
    [InlineData("everything in the record of patient 23 raw \"_type=Observation\"", FhirVersion.R5)]
    [InlineData("patients raw \"_query=x\"", FhirVersion.R4)]
    [InlineData("patients raw \"_filter=name eq x\"", FhirVersion.R4)]
    [InlineData("patients raw \"_count=5\"", FhirVersion.R4)]
    [InlineData("patients raw \"_sort=name\"", FhirVersion.R4)]
    [InlineData("patients raw \"_sort:desc=name\"", FhirVersion.R4)]
    [InlineData("patients raw \"_include=Patient:organization\"", FhirVersion.R4)]
    [InlineData("patients raw \"_revinclude=Observation:subject\"", FhirVersion.R4)]
    [InlineData("patients raw \"_summary=count\"", FhirVersion.R4)]
    [InlineData("patients raw \"_elements=name\"", FhirVersion.R4)]
    [InlineData("patients raw \"_total=accurate\"", FhirVersion.R4)]
    [InlineData("patients raw \"_contained=true\"", FhirVersion.R4)]
    [InlineData("patients raw \"_format=json\"", FhirVersion.R4)]
    [InlineData("patients raw \"_maxresults=5\"", FhirVersion.R5)]
    [InlineData("patients using query q with _count=5", FhirVersion.R4)]
    [InlineData("patients using query q with _type=Observation", FhirVersion.R4)]
    [InlineData("patients using query q with a=1 and _query=y", FhirVersion.R4)]
    public void Raw_cannot_set_what_the_model_holds(string text, FhirVersion version) => FailedWith(text, "bad-raw", For(version));

    [Fact]
    public void Raw_query_suggests_the_english()
    {
        const string Text = "patients raw \"_query=current-high-risk\"";
        var message = FailedWith(Text, "bad-raw");
        Assert.Equal("Patient?_query=current-high-risk", Query(Replace(Text, message)));
    }

    [Theory]
    [InlineData("locations within 10 km of +52.48,+1.89", "Location?near=52.48|1.89|10|km")]
    [InlineData("locations near +52.48,-1.89", "Location?near=52.48|-1.89")]
    public void A_plus_sign_is_left_out(string english, string query) => Assert.Equal(query, Query(english));
}
