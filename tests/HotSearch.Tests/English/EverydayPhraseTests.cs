namespace HotSearch.Tests.English;

// Everyday ways to say what the parser could already say in one way (R252 to R258): other names of types and parameters,
// "who are ...", "called", an age with no "aged", "latest" before the type, and verbs with a date or with "by".
public class EverydayPhraseTests
{
    // Today is 15 December 2026.
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    private static Translation Success(string text)
    {
        var result = R4.Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {Describe(result)}");
        return result;
    }

    private static string Query(string text) => Success(text).Query!.Readable;

    private static Message Failed(string text)
    {
        var result = R4.Translate(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {Describe(result)}");
        return Assert.Single(result.Messages);
    }

    private static List<string> Readings(string text)
    {
        var result = R4.Translate(text);
        Assert.True(result.Outcome == Outcome.Ambiguous, $"{text}: {Describe(result)}");
        return [.. result.Readings.Select(r => r.Query.Readable)];
    }

    private static string Describe(Translation result) =>
        $"{result.Outcome} {result.Query?.Readable} {string.Join("; ", result.Readings.Select(r => r.Query.Readable))} "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    // R252: other names of types.
    [Theory]
    [InlineData("prescriptions for patient 23", "MedicationRequest?patient=23")]
    [InlineData("active prescriptions", "MedicationRequest?status=active")]
    [InlineData("patients with a prescription with status active", "Patient?_has:MedicationRequest:patient:status=active")]
    [InlineData("vaccinations for patient 23", "Immunization?patient=23")]
    [InlineData("completed vaccinations", "Immunization?status=completed")]
    [InlineData("immunisations for patient 23", "Immunization?patient=23")]
    [InlineData("immunisation recommendations", "ImmunizationRecommendation")]
    [InlineData("organisations named Leeds", "Organization?name=Leeds")]
    [InlineData("organisation affiliations", "OrganizationAffiliation")]
    [InlineData("patients with an organisation named Leeds", "Patient?organization.name=Leeds")]
    public void Reads_other_names_of_types(string english, string query) => Assert.Equal(query, Query(english));

    // R252: a name that is only near a type is an error that suggests the type.
    [Theory]
    [InlineData("women", "female patients")]
    [InlineData("men aged over 60", "male patients")]
    [InlineData("how many women", "female patients")]
    [InlineData("doctors named Jones", "practitioners")]
    [InlineData("GPs named Jones", "practitioners")]
    [InlineData("diagnoses for patient 23", "conditions")]
    [InlineData("problems for patient 23", "conditions")]
    [InlineData("referrals for patient 23", "service requests")]
    [InlineData("documents for patient 23", "document references")]
    [InlineData("documents created in 2023", "document references")]
    [InlineData("hospitals named Leeds", "organizations")]
    [InlineData("lab results for patient 23", "observations")]
    [InlineData("vital signs for patient 23", "observations")]
    [InlineData("observations with a doctor named Jones", "practitioner")]
    [InlineData("observations for women", "female patients")]
    public void Suggests_the_type_for_a_near_name(string english, string suggestion)
    {
        var message = Failed(english);
        Assert.Equal("unknown-resource", message.Code);
        Assert.Equal(suggestion, message.Suggestions[0]);
        var replaced = string.Concat(english.AsSpan(0, message.Start), suggestion, english.AsSpan(message.Start + message.Length));
        Assert.NotEqual(Outcome.Failed, R4.Translate(replaced).Outcome);
    }

    // R252: other names of parameters.
    [Theory]
    [InlineData("patients with postcode LS1", "Patient?address-postalcode=LS1")]
    [InlineData("patients with postal code LS1", "Patient?address-postalcode=LS1")]
    [InlineData("patients with city Leeds", "Patient?address-city=Leeds")]
    [InlineData("patients with town Leeds", "Patient?address-city=Leeds")]
    [InlineData("patients with country GB", "Patient?address-country=GB")]
    [InlineData("patients with sex female", "Patient?gender=female")]
    [InlineData("patients with phone number 0113", "Patient?phone=0113")]
    [InlineData("patients with telephone number 0113", "Patient?phone=0113")]
    [InlineData("patients with email address bob@example.com", "Patient?email=bob@example.com")]
    [InlineData("patients with forename Eve", "Patient?given=Eve")]
    [InlineData("patients with date of death after 2020", "Patient?death-date=gt2020")]
    [InlineData("patients without a phone number", "Patient?phone:missing=true")]
    [InlineData("patients with any postcode", "Patient?address-postalcode:missing=false")]
    [InlineData("organisations with postcode LS1", "Organization?address-postalcode=LS1")]
    public void Reads_other_names_of_parameters(string english, string query) => Assert.Equal(query, Query(english));

    // R253: words before the type that say nothing.
    [Theory]
    [InlineData("all patients", "Patient")]
    [InlineData("the patients named Smith", "Patient?name=Smith")]
    [InlineData("all the patients", "Patient")]
    [InlineData("give me all patients", "Patient")]
    [InlineData("fetch patients", "Patient")]
    [InlineData("all resources", "?")]
    public void Ignores_words_before_the_type(string english, string query) => Assert.Equal(query, Query(english));

    // R253: "called", "the" and "a" before a name with a value, and "of" after it.
    [Theory]
    [InlineData("patients called Smith", "Patient?name=Smith")]
    [InlineData("patients called \"Le Fay\"", "Patient?name=Le Fay")]
    [InlineData("observations with a practitioner via performer called Jones", "Observation?performer:Practitioner.name=Jones")]
    [InlineData("patients with the surname Smith", "Patient?family=Smith")]
    [InlineData("patients who have the surname Smith", "Patient?family=Smith")]
    [InlineData("patients with a surname of Smith", "Patient?family=Smith")]
    [InlineData("patients with a gender of male", "Patient?gender=male")]
    [InlineData("observations with a value over 10", "Observation?value-quantity=gt10")]
    [InlineData("observations with a value greater than 10 mmol/L", "Observation?value-quantity=gt10||mmol/L")]
    [InlineData("observations with value of 10", "Observation?value-quantity=10")]
    [InlineData("observations with a status of final or amended", "Observation?status=final,amended")]
    [InlineData("patients who has gender male", "Patient?gender=male")]
    [InlineData("observations which have status final", "Observation?status=final")]
    public void Reads_small_words_around_a_name(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("patients with address called", "Patient?address=called")]
    [InlineData("patients with address called and gender male", "Patient?address=called&gender=male")]
    [InlineData("patients named \"called\" born after 1980", "Patient?name=called&birthdate=gt1980")]
    [InlineData("patients with address called born after 1980", "Patient?address=called&birthdate=gt1980")]
    public void Called_can_still_be_a_value(string english, string query) => Assert.Equal(query, Query(english));

    // R254: "who are", "that are" and "which are" before a code or a true-or-false name.
    [Theory]
    [InlineData("patients who are female", "Patient?gender=female")]
    [InlineData("patients who are active", "Patient?active=true")]
    [InlineData("patients who are not active", "Patient?active:not=true")]
    [InlineData("observations that are final", "Observation?status=final")]
    [InlineData("observations that are final or amended", "Observation?status=final,amended")]
    [InlineData("observations which are not final", "Observation?status:not=final")]
    [InlineData("encounters that are in progress", "Encounter?status=in-progress")]
    [InlineData("encounters in progress", "Encounter?status=in-progress")]
    [InlineData("encounters in progress for patient 23", "Encounter?status=in-progress&patient=23")]
    [InlineData("service requests on hold", "ServiceRequest?status=on-hold")]
    [InlineData("patients who are female and active", "Patient?gender=female&active=true")]
    [InlineData("patients who are female and aged over 65", "Patient?gender=female&birthdate=le1960-12-15")]
    [InlineData("conditions for patients who are active", "Condition?patient.active=true")]
    [InlineData("patients with a condition that is active", "Patient?_has:Condition:patient:clinical-status=active")]
    [InlineData("patients who are aged over 65", "Patient?birthdate=le1960-12-15")]
    [InlineData("patients who were born after 1980", "Patient?birthdate=gt1980")]
    [InlineData("patients who are older than 65", "Patient?birthdate=le1960-12-15")]
    [InlineData("patients who are over 65", "Patient?birthdate=le1960-12-15")]
    [InlineData("patients who are called Smith", "Patient?name=Smith")]
    public void Reads_who_are(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("patients who are diabetic", "diabetic")]
    [InlineData("observations that are laboratory", "laboratory")]
    public void A_word_after_who_are_is_not_turned_into_a_code(string english, string word)
    {
        var message = Failed(english);
        Assert.Equal("unknown-word", message.Code);
        Assert.Equal(word, english.Substring(message.Start, message.Length));
    }

    [Fact]
    public void An_everyday_word_after_who_are_suggests_the_full_form()
    {
        var message = Failed("patients who are other");
        Assert.Equal("not-an-adjective", message.Code);
        Assert.Equal(["with gender other"], message.Suggestions);
    }

    // R254: words for true and false.
    [Theory]
    [InlineData("dead patients", "Patient?deceased=true")]
    [InlineData("patients who are dead", "Patient?deceased=true")]
    [InlineData("living patients", "Patient?deceased=false")]
    [InlineData("patients who are alive", "Patient?deceased=false")]
    [InlineData("inactive patients", "Patient?active=false")]
    [InlineData("inactive practitioners", "Practitioner?active=false")]
    [InlineData("inactive conditions", "Condition?clinical-status=inactive")]
    [InlineData("patients who have died", "Patient?deceased=true")]
    [InlineData("patients who died", "Patient?deceased=true")]
    [InlineData("patients who died in 2023", "Patient?death-date=2023")]
    [InlineData("patients who died after 2020 aged over 65", "Patient?death-date=gt2020&birthdate=le1960-12-15")]
    [InlineData("observations for patients who died in 2023", "Observation?patient.death-date=2023")]
    public void Reads_words_for_true_and_false(string english, string query) => Assert.Equal(query, Query(english));

    // R255: an age with no "aged", straight after a type that has a birth date and no amount.
    [Theory]
    [InlineData("patients over 65", "Patient?birthdate=le1960-12-15")]
    [InlineData("female patients under 18", "Patient?gender=female&birthdate=gt2008-12-15")]
    [InlineData("patients between 40 and 50", "Patient?birthdate=le1986-12-15&birthdate=gt1975-12-15")]
    [InlineData("patients over 65 with gender female", "Patient?birthdate=le1960-12-15&gender=female")]
    [InlineData("patients with gender female over 65", "Patient?gender=female&birthdate=le1960-12-15")]
    [InlineData("patients over the age of 65", "Patient?birthdate=le1960-12-15")]
    [InlineData("patients under the age of 18", "Patient?birthdate=gt2008-12-15")]
    [InlineData("patients between the ages of 40 and 50", "Patient?birthdate=le1986-12-15&birthdate=gt1975-12-15")]
    [InlineData("patients aged 40 to 50", "Patient?birthdate=le1986-12-15&birthdate=gt1975-12-15")]
    [InlineData("patients aged 40 to 50 years", "Patient?birthdate=le1986-12-15&birthdate=gt1975-12-15")]
    [InlineData("observations for patients over 65", "Observation?patient.birthdate=le1960-12-15")]
    [InlineData("how many patients over 65", "Patient?birthdate=le1960-12-15&_summary=count")]
    public void Reads_an_age_with_no_aged(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("observations over 65")]
    [InlineData("practitioners over 65")]
    [InlineData("patients over 1980")]
    [InlineData("observations for patients with gender female over 65")]
    public void An_amount_that_may_not_be_an_age_is_an_error(string english) => Failed(english);

    [Fact]
    public void Years_between_are_still_dates() =>
        Assert.Equal(
            ["Patient?birthdate=ge1980&birthdate=le1990", "Patient?death-date=ge1980&death-date=le1990"],
            Readings("patients between 1980 and 1990"));

    // R256: the order before the type.
    [Theory]
    [InlineData("latest observations for patient 23", "Observation?patient=23&_sort=-date")]
    [InlineData("the most recent observations for patient 23", "Observation?patient=23&_sort=-date")]
    [InlineData("newest final observations", "Observation?status=final&_sort=-date")]
    [InlineData("oldest observations", "Observation?_sort=date")]
    [InlineData("latest observation for patient 23", "Observation?patient=23&_sort=-date&_count=1")]
    [InlineData("the latest observation for patient 23", "Observation?patient=23&_sort=-date&_count=1")]
    [InlineData("show me the latest observation for patient 23", "Observation?patient=23&_sort=-date&_count=1")]
    [InlineData("10 most recent observations for patient 23", "Observation?patient=23&_sort=-date&_count=10")]
    [InlineData("the 10 most recent observations", "Observation?_sort=-date&_count=10")]
    [InlineData("latest 5 observations", "Observation?_sort=-date&_count=5")]
    public void Reads_the_order_before_the_type(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void A_number_before_the_order_has_the_note_of_a_page_size() =>
        Assert.Contains(Success("10 most recent observations").Messages, m => m.Code == "page-size-not-limit");

    [Fact]
    public void The_order_before_a_type_with_two_dates_has_both_readings() =>
        Assert.Equal(["Patient?_sort=-birthdate", "Patient?_sort=-death-date"], Readings("latest patients"));

    [Theory]
    [InlineData("latest observations newest first", "repeated-option")]
    [InlineData("latest 0 observations", "bad-option-value")]
    [InlineData("latest practitioners", "unknown-parameter")]
    public void An_order_before_the_type_that_cannot_be_used_is_an_error(string english, string code) =>
        Assert.Equal(code, Failed(english).Code);

    // R257: verbs with a date. Each is the date that FHIR has for it.
    [Theory]
    [InlineData("conditions recorded in 2023", "Condition?recorded-date=2023")]
    [InlineData("conditions that were recorded after 2023", "Condition?recorded-date=gt2023")]
    [InlineData("conditions that started in 2023", "Condition?onset-date=2023")]
    [InlineData("allergies recorded in 2023", "AllergyIntolerance?date=2023")]
    [InlineData("procedures performed in 2022", "Procedure?date=2022")]
    [InlineData("procedures for patient 23 performed in 2022", "Procedure?patient=23&date=2022")]
    [InlineData("observations taken after 2020", "Observation?date=gt2020")]
    [InlineData("immunizations given in 2024", "Immunization?date=2024")]
    [InlineData("vaccinations given today", "Immunization?date=2026-12-15")]
    [InlineData("medication requests issued in the last 7 days up to today", "MedicationRequest?authoredon=ge2026-12-08&authoredon=le2026-12-15")]
    [InlineData("prescriptions written after 2024", "MedicationRequest?authoredon=gt2024")]
    [InlineData("service requests ordered in 2024", "ServiceRequest?authored=2024")]
    [InlineData("diagnostic reports issued in 2024", "DiagnosticReport?issued=2024")]
    [InlineData("tasks created in 2024", "Task?authored-on=2024")]
    [InlineData("specimens collected in 2024", "Specimen?collected=2024")]
    [InlineData("communications sent in 2024", "Communication?sent=2024")]
    [InlineData("patients with a procedure performed in 2022", "Patient?_has:Procedure:patient:date=2022")]
    public void Reads_a_verb_with_a_date(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void Recorded_on_an_observation_says_which_time_it_is()
    {
        const string text = "observations recorded in 2024";
        var result = Success(text);
        Assert.Equal("Observation?date=2024", result.Query!.Readable);
        var note = Assert.Single(result.Messages);
        Assert.Equal((Severity.Note, "verb-date", "recorded"), (note.Severity, note.Code, text.Substring(note.Start, note.Length)));
    }

    [Theory]
    [InlineData("encounters recorded in 2024")]
    [InlineData("encounters that started in 2024")]
    [InlineData("conditions diagnosed in 2023")]
    [InlineData("immunizations recorded in 2024")]
    public void A_verb_with_no_date_in_FHIR_is_an_error(string english) => Failed(english);

    // R258: "by", "of", "belonging to" and "at".
    [Theory]
    [InlineData("observations performed by practitioner 12", "Observation?performer=Practitioner/12")]
    [InlineData("procedures performed by a practitioner named Jones", "Procedure?performer:Practitioner.name=Jones")]
    [InlineData("procedures that were performed by practitioners named Jones", "Procedure?performer:Practitioner.name=Jones")]
    [InlineData("medication requests ordered by practitioner 12", "MedicationRequest?requester=Practitioner/12")]
    [InlineData("prescriptions written by practitioner 12", "MedicationRequest?requester=Practitioner/12")]
    [InlineData("service requests requested by practitioner 12", "ServiceRequest?requester=Practitioner/12")]
    [InlineData("allergies recorded by practitioner 12", "AllergyIntolerance?recorder=Practitioner/12")]
    [InlineData("procedures performed by practitioner 12 for patient 23", "Procedure?performer=Practitioner/12&patient=23")]
    [InlineData("procedures performed by practitioner 12 or 13", "Procedure?performer=Practitioner/12,Practitioner/13")]
    [InlineData("observations of patient 23", "Observation?patient=23")]
    [InlineData("observations belonging to patient 23", "Observation?patient=23")]
    [InlineData("patients of practitioner 12", "Patient?general-practitioner=Practitioner/12")]
    [InlineData("encounters at location 5", "Encounter?location=5")]
    [InlineData("encounters at a location named Leeds", "Encounter?location.name=Leeds")]
    public void Reads_by_of_and_at(string english, string query) => Assert.Equal(query, Query(english));

    [Theory]
    [InlineData("observations performed by patient")]
    [InlineData("conditions recorded by practitioner 12")]
    [InlineData("observations of")]
    [InlineData("observations at patient 23")]
    [InlineData("procedures performed")]
    public void By_of_and_at_with_no_link_are_errors(string english) => Failed(english);

    // The new words are parts of the query too.
    [Theory]
    [InlineData("patients called Smith", "called", WordRole.Name)]
    [InlineData("prescriptions with status active", "prescriptions", WordRole.Type)]
    [InlineData("patients with postcode LS1", "postcode", WordRole.Name)]
    [InlineData("conditions recorded in 2023", "recorded", WordRole.Name)]
    [InlineData("dead patients", "dead", WordRole.Name)]
    public void The_words_have_their_roles(string english, string word, WordRole role) =>
        Assert.Contains(Success(english).Words, w => english.Substring(w.Start, w.Length) == word && w.Role == role);
}
