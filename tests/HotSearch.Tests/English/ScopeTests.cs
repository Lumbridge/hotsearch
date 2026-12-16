namespace HotSearch.Tests.English;

// Scopes (R85, R88) and adjectives before a noun (R84). The clock is 2026-12-15T09:00Z, in UTC.
public class ScopeTests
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
    [InlineData("everything updated since 2010-10-01", "?_lastUpdated=ge2010-10-01")]
    [InlineData("observations and conditions tagged needs-review", "?_type=Observation,Condition&_tag=needs-review")]
    [InlineData("procedures in the record of patient 23", "Patient/23/Procedure")]
    [InlineData("female patients in list 42", "Patient?gender=female&_list=42")]
    [InlineData("final observations", "Observation?status=final")]
    [InlineData("active patients", "Patient?active=true")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void A_parameter_that_not_every_type_has_is_an_error_that_names_a_type()
    {
        var message = FailedWith("observations and patients with gender male", "not-shared-by-types");
        Assert.Contains("Observation", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_that_the_compartment_cannot_contain_is_an_error() =>
        FailedWith("goals in the record of device 5", "not-in-compartment");

    // Several types and all types (R88).
    [Theory]
    [InlineData("observations or conditions", "?_type=Observation,Condition")]
    [InlineData("observations, conditions and procedures", "?_type=Observation,Condition,Procedure")]
    [InlineData("observations, conditions or procedures with code 1234-5", "?_type=Observation,Condition,Procedure&code=1234-5")]
    [InlineData("patients and practitioners named Smith", "?_type=Patient,Practitioner&name=Smith")]
    [InlineData("find patients and practitioners with gender female", "?_type=Patient,Practitioner&gender=female")]
    [InlineData("everything", "?")]
    [InlineData("all resources tagged needs-review", "?_tag=needs-review")]
    [InlineData("show me everything with id 5", "?_id=5")]
    [InlineData("everything in list 42", "?_list=42")]
    public void Several_types_and_all_types(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("everything with narrative mentioning metastases", "_text", "Binary")]
    [InlineData("everything with gender male", "gender", "Account")]
    [InlineData("patients and observations with code 1234-5", "code", "Patient")]
    [InlineData("observations and patients named Smith", "name", "Observation")]
    [InlineData("conditions and patients born after 1980", "birthdate", "Condition")]
    [InlineData("patients and observations with identifier 5 and gender male", "gender", "Observation")]
    public void Every_type_must_have_the_parameter(string text, string code, string lacking)
    {
        var message = FailedWith(text, "not-shared-by-types");
        Assert.Contains(code, message.Text, StringComparison.Ordinal);
        Assert.Contains(lacking, message.Text, StringComparison.Ordinal);
    }

    // Compartments (R85).
    [Theory]
    [InlineData("observations in the record of encounter 7", "Encounter/7/Observation")]
    [InlineData("final observations in the record of patient 23 with code 1234-5", "Patient/23/Observation?status=final&code=1234-5")]
    [InlineData("procedures in the record of patient \"abc.1\"", "Patient/abc.1/Procedure")]
    [InlineData("procedures in the record of patient Patient/23", "Patient/23/Procedure")]
    [InlineData("procedures with code 1234-5 in the record of patient 23 updated today", "Patient/23/Procedure?code=1234-5&_lastUpdated=2026-12-15")]
    public void Compartments(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Everything_in_a_record_is_every_type_of_the_compartment()
    {
        // R110: [base]/[Compartment]/[id]/* is in every version.
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            Assert.Equal("Patient/23/*", Query("everything in the record of patient 23", For(version)));
            Assert.Equal("Patient/23/*?_lastUpdated=ge2020", Query("everything in the record of patient 23 updated since 2020", For(version)));
            Assert.Equal("Patient/23/*?_tag=x", Query("everything in the record of patient 23 tagged x", For(version)));
        }
    }

    [Fact]
    public void Several_types_in_a_compartment_is_an_error() =>
        FailedWith("observations and conditions in the record of patient 23", "type-with-scope");

    [Fact]
    public void Two_compartments_is_an_error() =>
        FailedWith("observations in the record of patient 23 in the record of encounter 5", "scope-conflict");

    [Fact]
    public void A_compartment_needs_an_id()
    {
        const string Text = "observations in the record of patients named Smith";
        var message = FailedWith(Text, "missing-value");
        Assert.Equal("in the record of patients", At(Text, message));
        Assert.Equal("observations for patients named Smith", Replace(Text, message));
    }

    [Fact]
    public void A_word_used_as_the_id_of_a_compartment_gets_a_warning()
    {
        const string Text = "observations in the record of patient Smith";
        var result = Success(Text);
        Assert.Equal("Patient/Smith/Observation", result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(("word-used-as-id", Severity.Warning), (message.Code, message.Severity));
        Assert.Equal("observations for patients named Smith", Replace(Text, message));
    }

    [Theory]
    [InlineData("observations in the record of observation 5", "not-a-compartment")]
    [InlineData("observations in the record of pateint 5", "not-a-compartment")]
    [InlineData("observations in the record of patient", "missing-value")]
    [InlineData("observations in the record of", "incomplete")]
    [InlineData("observations in the record of patient 5 6", "unknown-word")]
    public void Compartment_errors(string text, string code) => FailedWith(text, code);

    // Adjectives (R84).
    [Theory]
    [InlineData("deceased patients", "Patient?deceased=true")]
    [InlineData("in progress encounters", "Encounter?status=in-progress")]
    [InlineData("in-progress encounters", "Encounter?status=in-progress")]
    [InlineData("active female patients", "Patient?active=true&gender=female")]
    [InlineData("female active patients", "Patient?gender=female&active=true")]
    [InlineData("active and female patients", "Patient?active=true&gender=female")]
    [InlineData("final or amended observations", "Observation?status=final,amended")]
    [InlineData("final, amended or corrected observations", "Observation?status=final,amended,corrected")]
    [InlineData("female or male patients", "Patient?gender=female,male")]
    [InlineData("find female patients", "Patient?gender=female")]
    [InlineData("show me all female patients", "Patient?gender=female")]
    [InlineData("female patient", "Patient?gender=female")]
    [InlineData("female patients born after 1980", "Patient?gender=female&birthdate=gt1980")]
    [InlineData("female patients named Smith or Jones", "Patient?gender=female&name=Smith,Jones")]
    [InlineData("active conditions", "Condition?clinical-status=active")]
    [InlineData("confirmed conditions", "Condition?verification-status=confirmed")]
    [InlineData("entered in error conditions", "Condition?verification-status=entered-in-error")]
    [InlineData("not done procedures", "Procedure?status=not-done")]
    [InlineData("urgent service requests", "ServiceRequest?priority=urgent")]
    [InlineData("cancelled appointments", "Appointment?status=cancelled")]
    [InlineData("severe allergy intolerances", "AllergyIntolerance?severity=severe")]
    [InlineData("food allergy intolerances", "AllergyIntolerance?category=food")]
    [InlineData("medication allergy intolerances", "AllergyIntolerance?category=medication")]
    [InlineData("high criticality allergy intolerances", null)]
    [InlineData("person groups", "Group?type=person")]
    [InlineData("actual groups", "Group?actual=true")]
    [InlineData("document bundles", "Bundle?type=document")]
    [InlineData("free slots", "Slot?status=free")]
    [InlineData("active organizations", "Organization?active=true")]
    [InlineData("experimental structure definitions", "StructureDefinition?experimental=true")]
    [InlineData("finished encounters", "Encounter?status=finished")]
    [InlineData("draft care plans", "CarePlan?status=draft")]
    [InlineData("active medication requests", "MedicationRequest?status=active")]
    [InlineData("routine medication requests", "MedicationRequest?priority=routine")]
    [InlineData("preliminary diagnostic reports", "DiagnosticReport?status=preliminary")]
    [InlineData("retired value sets", "ValueSet?status=retired")]
    [InlineData("booked appointments", "Appointment?status=booked")]
    [InlineData("superseded document references", "DocumentReference?status=superseded")]
    [InlineData("final observations in the record of patient 23", "Patient/23/Observation?status=final")]
    [InlineData("final observations not tagged needs-review", "Observation?status=final&_tag:not=needs-review")]
    public void Adjectives(string english, string? query)
    {
        if (query is null)
        {
            Assert.NotEqual(Outcome.Success, Translate(english).Outcome);
            return;
        }

        Assert.Equal(query, Query(english));
    }

    [Theory]
    [InlineData("deceased patients", FhirVersion.Stu3, "Patient?deceased=true")]
    [InlineData("deceased practitioners", FhirVersion.R5, "Practitioner?deceased=true")]
    [InlineData("over the counter medications", FhirVersion.Stu3, "Medication?over-the-counter=true")]
    public void Adjectives_in_other_versions(string english, FhirVersion version, string query) =>
        Assert.Equal(query, Query(english, For(version)));

    [Fact]
    public void An_adjective_that_fits_several_parameters_is_ambiguous() =>
        Assert.Equal(
            ["SearchParameter?base=Observation", "SearchParameter?target=Observation"],
            Readings("observation search parameters"));

    [Theory]
    [InlineData("other patients", "other patients", "patients with gender other")]
    [InlineData("unknown patients", "unknown patients", "patients with gender unknown")]
    [InlineData("unknown encounters", "unknown encounters", "encounters with status unknown")]
    [InlineData("current lists", "current lists", "lists with status current")]
    [InlineData("home patients", "home patients", "patients with address use home")]
    [InlineData("other active patients", "other active patients", "active patients with gender other")]
    [InlineData("active other patients", "other patients", "patients with gender other")]
    [InlineData("type operation definitions", "type operation definitions", "operation definitions with type true")]
    public void An_everyday_word_that_is_a_code_is_not_an_adjective(string text, string at, string suggestion)
    {
        var message = FailedWith(text, "not-an-adjective");
        Assert.Equal(at, At(text, message));
        Assert.Equal(suggestion, message.Suggestions[0]);
        Assert.Equal(Outcome.Success, Translate(Replace(text, message)).Outcome);
    }

    [Theory]
    [InlineData("0 audit events")]
    [InlineData("C audit events")]
    [InlineData("4.0.1 capability statements")]
    public void Codes_with_no_letter_or_one_character_are_not_adjectives(string text) =>
        Assert.NotEqual(Outcome.Success, Translate(text, For(FhirVersion.R5)).Outcome);

    [Fact]
    public void Not_before_a_noun_is_an_error_that_suggests_the_full_form()
    {
        const string Text = "not final observations";
        var message = FailedWith(Text, "not-an-adjective");
        Assert.Equal(Text, At(Text, message));
        Assert.Equal("observations whose status is not final", message.Suggestions[0]);
        Assert.Equal("Observation?status:not=final", Query(Replace(Text, message)));
    }

    [Fact]
    public void And_between_codes_of_one_parameter_is_unclear()
    {
        const string Text = "final and amended observations";
        var message = FailedWith(Text, "and-or-unclear");
        Assert.Equal(Text, At(Text, message));
        Assert.Equal(["final or amended observations", "observations with status final and status amended"], message.Suggestions);
    }

    [Theory]
    [InlineData("final amended observations", "and-or-unclear")]
    [InlineData("final, amended observations", "and-or-unclear")]
    [InlineData("female or active patients", "or-needs-filter")]
    [InlineData("female or patients", "incomplete")]
    public void Joined_adjectives_that_cannot_be_read(string text, string code) => FailedWith(text, code);

    [Fact]
    public void A_word_that_is_not_a_code_is_an_error_with_a_likely_parameter()
    {
        const string Text = "laboratory observations";
        var message = FailedWith(Text, "unknown-word");
        Assert.Equal(Text, At(Text, message));
        Assert.Equal("observations with category laboratory", message.Suggestions[0]);
    }

    [Theory]
    [InlineData("female observations")]
    [InlineData("big patients")]
    [InlineData("french patients")]
    public void A_word_that_is_not_a_code_of_the_type_is_an_error(string text) => FailedWith(text, "unknown-word");

    [Fact]
    public void An_adjective_before_several_types_is_an_error_that_suggests_the_form_after_the_nouns()
    {
        const string Text = "female patients and practitioners";
        var message = FailedWith(Text, "adjective-on-several-types");
        Assert.Equal(Text, At(Text, message));
        Assert.Equal("patients and practitioners with gender female", message.Suggestions[0]);
        Assert.Equal("?_type=Patient,Practitioner&gender=female", Query(Replace(Text, message)));
    }

    [Fact]
    public void An_adjective_before_a_later_type_is_an_error_with_no_suggestion()
    {
        var message = FailedWith("patients and female practitioners", "adjective-on-several-types");
        Assert.Empty(message.Suggestions);
    }

    // A type twice in the list of types is never read as once: "patients or patients with gender female" is all patients, or
    // the female ones (R185), and the text does not say which was meant.
    [Theory]
    [InlineData("patients and patients", "patients and patients")]
    [InlineData("patients or patients", "patients or patients")]
    [InlineData("patients, patients", "patients, patients")]
    [InlineData("find patients, and patients born after 1980", "patients, and patients")]
    [InlineData("patients or patients with gender female", "patients or patients")]
    [InlineData("patients or patients with gender female born after 1980", "patients or patients")]
    [InlineData("patients or patients born after 1980 or named Smith", "patients or patients")]
    [InlineData("patients, observations and patients", "patients, observations and patients")]
    [InlineData("patients or observations or patients tagged x", "patients or observations or patients")]
    [InlineData("observations, patients, patients and conditions", "observations, patients, patients")]
    [InlineData("people and persons", "people and persons")]
    [InlineData("patients or female patients born after 1980", "patients or female patients")]
    [InlineData("patients and female patients", "patients and female patients")]
    [InlineData("female patients or patients", "female patients or patients")]
    [InlineData("female patients or patients, born after 1980", "female patients or patients")]
    [InlineData("female patients and patients born after 1980", "female patients and patients")]
    [InlineData("female patients and male patients", "female patients and male patients")]
    [InlineData("female patients, patients born after 1980", "female patients, patients")]
    [InlineData("female patients, practitioners and patients", "female patients, practitioners and patients")]
    public void A_type_twice_in_a_list_of_types_is_an_error(string text, string at)
    {
        var message = FailedWith(text, "repeated-type");
        Assert.Equal(at, At(text, message));
        Assert.Contains("twice", message.Text, StringComparison.Ordinal);
        Assert.Contains(text.StartsWith("people", StringComparison.Ordinal) ? "people" : "patients", message.Text, StringComparison.Ordinal);
        Assert.Empty(message.Suggestions);
    }

    // A list that is the whole text, with only commas, can lose nothing when each type is read once; a warning says so.
    [Theory]
    [InlineData("observations, devices, devices", "?_type=Observation,Device", "devices")]
    [InlineData("find observations, devices, observations, patients, devices", "?_type=Observation,Device,Patient", "observations")]
    public void A_type_twice_in_a_list_that_is_the_whole_text_is_read_once(string text, string query, string type)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal("repeated-type", message.Code);
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Equal(type, At(text, message));
        Assert.Equal(text.LastIndexOf(type, StringComparison.Ordinal), message.Start);
    }

    [Theory]
    [InlineData("observations, devices, devices with id 5")]
    [InlineData("observations, devices, devices, first 10")]
    [InlineData("observations, devices and devices")]
    [InlineData("final observations, devices, devices")]
    public void A_type_twice_with_anything_else_is_an_error(string text) => FailedWith(text, "repeated-type");

    [Fact]
    public void The_longest_type_name_wins_over_an_adjective()
    {
        // "related" is not a code, and "related persons" is one type.
        Assert.Equal("RelatedPerson?name=Smith", Query("related persons named Smith"));

        // "medication" is a code of Group.type and a type of its own: only one reading reads the whole text.
        Assert.Equal("Group?type=medication", Query("medication groups"));
        Assert.Equal("MedicationRequest", Query("medication requests"));
    }

    [Fact]
    public void An_adjective_has_the_span_of_its_words()
    {
        var result = Success("final observations with code 1234-5");
        var criterion = result.Request!.Criteria[0];
        Assert.Equal(new ParameterCriterion([], "status", null, [new TokenValue(null, "final")]), criterion);
    }

    // R111: a parameter is shared only when every type searched reads it the same way, whatever the order of the types.
    [Theory]
    [InlineData("devices and immunizations with manufacturer acme", "manufacturer", "Immunization")]
    [InlineData("immunizations and devices with manufacturer acme", "manufacturer", "Immunization")]
    [InlineData("slots and graph definitions with start 2020", "start", "GraphDefinition")]
    [InlineData("graph definitions and slots with start Patient", "start", "GraphDefinition")]
    [InlineData("slots and graph definitions with start after 2020", "start", "GraphDefinition")]
    [InlineData("imaging studies and operation definitions with instance true", "instance", "OperationDefinition")]
    [InlineData("message headers and research studies with focus x", "focus", "MessageHeader")]
    [InlineData("devices and immunizations with manufacturer acme or zenith", "manufacturer", "Immunization")]
    [InlineData("devices and immunizations with manufacturer not acme", "manufacturer", "Immunization")]
    [InlineData("devices and immunizations with any manufacturer", "manufacturer", "Immunization")]
    [InlineData("devices and immunizations without manufacturer", "manufacturer", "Immunization")]
    [InlineData("related persons and document references with relationship x", "relationship", "DocumentReference")]
    public void A_parameter_of_another_kind_on_one_type_is_not_shared(string text, string code, string named)
    {
        var message = FailedWith(text, "not-shared-by-types");
        Assert.Contains(code, message.Text, StringComparison.Ordinal);
        Assert.Contains(named, message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("devices and immunizations with manufacturer acme", "immunizations and devices with manufacturer acme")]
    [InlineData("slots and graph definitions with start 2020", "graph definitions and slots with start 2020")]
    [InlineData("observations and patients with code 1234-5", "patients and observations with code 1234-5")]
    [InlineData("observations and procedures with status foo", "procedures and observations with status foo")]
    public void The_order_of_the_types_does_not_change_the_message(string one, string other)
    {
        var first = Translate(one).Messages.Single();
        var second = Translate(other).Messages.Single();
        Assert.Equal((first.Code, first.Text), (second.Code, second.Text));
        Assert.Equal(first.Suggestions, second.Suggestions);
    }

    [Theory]
    [InlineData("observations and procedures with status final", "?_type=Observation,Procedure&status=final", "Procedure")]
    [InlineData("procedures and observations with status final", "?_type=Procedure,Observation&status=final", "Procedure")]
    [InlineData("procedures and observations with status not final", "?_type=Procedure,Observation&status:not=final", "Procedure")]
    [InlineData("procedures and observations with status final or completed", "?_type=Procedure,Observation&status=final,completed", null)]
    public void A_code_that_one_type_cannot_have_is_a_warning_that_names_it(string text, string query, string? type)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var warnings = result.Messages.Where(m => m.Code == "cannot-match-on-type").ToList();
        if (type is null)
        {
            // Each code is a code of one type.
            Assert.Equal(2, warnings.Count);
            return;
        }

        var message = Assert.Single(warnings);
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Contains(type, message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_of_no_type_is_an_error() =>
        FailedWith("observations and procedures with status foo", "unknown-code");

    [Theory]
    [InlineData("observations and conditions with subject Device/5")]
    [InlineData("conditions and observations with subject Device/5")]
    public void A_reference_type_must_be_a_target_on_every_type(string text)
    {
        var message = FailedWith(text, "not-a-target");
        Assert.Contains("Condition", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_type_that_every_type_can_refer_to_is_read() =>
        Assert.Equal("?_type=Observation,Condition&subject=Patient/5", Query("observations and conditions with subject Patient/5"));

    [Theory]
    [InlineData(FhirVersion.Stu3), InlineData(FhirVersion.R4), InlineData(FhirVersion.R5)]
    public void Extension_and_element_are_not_adjectives(FhirVersion version)
    {
        var translator = For(version);
        foreach (var text in new[] { "extension structure definitions", "element structure definitions" })
        {
            Assert.NotEqual(Outcome.Success, Translate(text, translator).Outcome);
        }
    }
}
