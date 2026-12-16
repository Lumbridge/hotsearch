using HotSearch.Definitions;
using HotSearch.English;
using HotSearch.Query;

namespace HotSearch.Tests.English;

// Design rule 4: conditions that the text puts on one record. A composite says it where one fits; else a warning says
// what else the query finds. The clock is 2026-12-15T09:00Z, in UTC.
public class SameRecordTests
{
    private const string Warning = "may-match-different-records";

    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });
    private static readonly SearchTranslator Stu3 = new(FhirVersion.Stu3, new TranslatorOptions { Clock = FixedClock.Default });
    private static readonly SearchTranslator R5 = new(FhirVersion.R5, new TranslatorOptions { Clock = FixedClock.Default });

    private static Translation Success(string text, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Translate(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static string Query(string text, SearchTranslator? translator = null) => Success(text, translator).Query!.Readable;

    private static List<Message> Warnings(Translation result) => [.. result.Messages.Where(m => m.Code == Warning)];

    private static string Describe(Translation result) =>
        result.Query?.Readable + " " + string.Join("; ", result.Readings.Select(r => r.Query.Readable)) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    // The query with its warning about the same record, which must be the only one.
    private static (string Query, Message Warning) Warned(string text, SearchTranslator? translator = null)
    {
        var result = Success(text, translator);
        var warning = Assert.Single(Warnings(result));
        Assert.Equal(Severity.Warning, warning.Severity);
        return (result.Query!.Readable, warning);
    }

    private static string Unwarned(string text, SearchTranslator? translator = null)
    {
        var result = Success(text, translator);
        Assert.True(Warnings(result).Count == 0, $"{text}: {Describe(result)}");
        return result.Query!.Readable;
    }

    // The brief.
    [Theory]
    [InlineData("patients with an observation with code LOINC 59261-8 and value over 48", "Patient?_has:Observation:patient:code-value-quantity=http://loinc.org|59261-8$gt48")]
    [InlineData("patients with an observation with code X and an observation with code Y", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:code=Y")]
    [InlineData("observations for patients named Smith born after 1980", "Observation?patient.name=Smith&patient.birthdate=gt1980")]
    [InlineData("observations with code X and value over 48", "Observation?code=X&value-quantity=gt48")]
    [InlineData("observations with component code LOINC 8480-6 and component value under 60", "Observation?component-code-value-quantity=http://loinc.org|8480-6$lt60")]
    [InlineData("groups with characteristic gender and value mixed", "Group?characteristic-value=gender$mixed")]
    public void Brief_without_a_warning(string english, string query) => Assert.Equal(query, Unwarned(english));

    [Theory]
    [InlineData("patients with an observation with code X and status final", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:status=final")]
    [InlineData("patients whose GP is (a practitioner named Joe with address state MN)", "Patient?general-practitioner:Practitioner.name=Joe&general-practitioner:Practitioner.address-state=MN")]
    public void Brief_with_a_warning(string english, string query) => Assert.Equal(query, Warned(english).Query);

    // Without brackets the state can be the patient's (rule 3), so the shared messages of the readings cannot have it.
    [Fact]
    public void Brief_practitioner_without_brackets_is_ambiguous_and_one_reading_has_both_chains()
    {
        var result = R4.Translate("patients whose GP is a practitioner named Joe with address state MN");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Contains(
            "Patient?general-practitioner:Practitioner.name=Joe&general-practitioner:Practitioner.address-state=MN",
            result.Readings.Select(r => r.Query.Readable));
    }

    // R137: what counts, and where the warning goes.
    [Theory]
    [InlineData("patients with an observation with value over 5 and under 10", "with an observation")]
    [InlineData("patients with an observation with code X and value between 4 and 6", "with an observation")]
    [InlineData("patients with an observation with code X whose encounter is an encounter with class Y", "with an observation")]
    [InlineData("patients with a final observation with code X", "with a final observation")]
    [InlineData("patients with an observation via performer with code X and status final", "with an observation via performer")]
    [InlineData("patients with an observation with code X and with a specimen via specimen", "with an observation")]
    public void Conditions_written_apart_on_one_record_warn(string text, string at) => Assert.Equal(at, At(text, Warned(text).Warning));

    [Theory]
    [InlineData("patients with an observation with code 1 or 2")]
    [InlineData("patients with an observation with code X")]
    [InlineData("observations with code X and status final")]
    [InlineData("patients named Smith born after 1980")]
    [InlineData("observations for patients named Smith born after 1980")]
    [InlineData("patients with an observation with code X, and an observation with status final")]
    public void Nothing_to_keep_together_gives_no_warning(string text) => Unwarned(text);

    [Fact]
    public void Each_record_has_its_own_warning_at_its_noun()
    {
        const string text = "patients with an observation with code X and status final, and a condition with code Y and clinical status active";
        var result = Success(text);
        var warnings = Warnings(result);
        Assert.Equal(["with an observation", "a condition"], warnings.Select(w => At(text, w)));
    }

    [Fact]
    public void An_inner_record_and_the_record_around_it_both_warn()
    {
        // The two conditions on the condition can match two observations, and two conditions that one observation refers to.
        const string text = "patients with an observation with a condition via focus with code Y and clinical status active";
        var result = Success(text);
        Assert.Equal(
            "Patient?_has:Observation:patient:focus:Condition.code=Y&_has:Observation:patient:focus:Condition.clinical-status=active",
            result.Query!.Readable);
        Assert.Equal(["with an observation", "with a condition via focus"], Warnings(result).Select(w => At(text, w)));
    }

    // R138: the text of the warning.
    [Fact]
    public void The_warning_names_the_type_and_the_parameters_and_no_value()
    {
        const string text = "patients with an observation with code zq-17 and status final";
        var warning = Warned(text).Warning;
        Assert.Contains("observation", warning.Text, StringComparison.Ordinal);
        Assert.Contains("code", warning.Text, StringComparison.Ordinal);
        Assert.Contains("status", warning.Text, StringComparison.Ordinal);
        Assert.Contains("patients", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("zq-17", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("final", warning.Text, StringComparison.Ordinal);
        Assert.Empty(warning.Suggestions);
    }

    [Fact]
    public void The_warning_for_a_chain_names_the_type_and_no_value()
    {
        const string text = "patients whose GP is (a practitioner named Qwerty with address state ZZ)";
        var warning = Warned(text).Warning;
        Assert.Contains("practitioner", warning.Text, StringComparison.Ordinal);
        Assert.Contains("name", warning.Text, StringComparison.Ordinal);
        Assert.Contains("address-state", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Qwerty", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ZZ", warning.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_warning_names_a_parameter_of_an_inner_noun_by_its_path()
    {
        var warning = Warned("patients with an observation with code X whose encounter is an encounter with class Y").Warning;
        Assert.Contains("encounter.class", warning.Text, StringComparison.Ordinal);
    }

    // R139: when a composite replaces conditions.
    [Theory]
    [InlineData("patients with an observation with component code LOINC 8480-6 and component value under 60", "Patient?_has:Observation:patient:component-code-value-quantity=http://loinc.org|8480-6$lt60")]
    [InlineData("patients with an observation with combo code X and combo value over 5", "Patient?_has:Observation:patient:combo-code-value-quantity=X$gt5")]
    [InlineData("patients with an observation with value over 48 and code X", "Patient?_has:Observation:patient:code-value-quantity=X$gt48")]
    [InlineData("patients with a group via member with characteristic gender and value mixed", "Patient?_has:Group:member:characteristic-value=gender$mixed")]
    [InlineData("patients with a molecular sequence with chromosome 1 and variant start 100 and variant end 200", "Patient?_has:MolecularSequence:patient:chromosome-variant-coordinate=1$100$200")]
    [InlineData("diagnostic reports whose result is an observation with code X and value over 5", "DiagnosticReport?result.code-value-quantity=X$gt5")]
    public void A_composite_keeps_the_conditions_on_a_record_that_can_repeat(string english, string query) => Assert.Equal(query, Unwarned(english));

    [Theory]
    [InlineData("observations with combo code X and combo value over 5", "Observation?combo-code-value-quantity=X$gt5")]
    [InlineData("molecular sequences with chromosome 1 and variant start 100 and variant end 200", "MolecularSequence?chromosome-variant-coordinate=1$100$200")]
    [InlineData("molecular sequences with chromosome 1 and window start 100 and window end 200", "MolecularSequence?chromosome=1&window-start=100&window-end=200")]
    public void On_the_subject_only_an_element_that_repeats_gives_a_composite(string english, string query) => Assert.Equal(query, Unwarned(english));

    [Theory]
    [InlineData("patients with a molecular sequence with chromosome 1 and variant start 100", "Patient?_has:MolecularSequence:patient:chromosome=1&_has:MolecularSequence:patient:variant-start=100")]
    [InlineData("patients with an observation with code X and value not 48", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:value-quantity=ne48")]
    [InlineData("patients with an observation with code not X and value over 48", "Patient?_has:Observation:patient:code:not=X&_has:Observation:patient:value-quantity=gt48")]
    [InlineData("patients with an observation with code in value set X and value over 48", "Patient?_has:Observation:patient:code:in=X&_has:Observation:patient:value-quantity=gt48")]
    [InlineData("patients with an observation with code X and value over 5 and under 10", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:value-quantity=gt5&_has:Observation:patient:value-quantity=lt10")]
    [InlineData("patients with an observation with code 1, 2, 3, 4 or 5 and value 1, 2, 3 or 4", "Patient?_has:Observation:patient:code=1,2,3,4,5&_has:Observation:patient:value-quantity=1,2,3,4")]
    [InlineData("patients with an observation with code X and value-concept Y and value over 5", "Patient?_has:Observation:patient:code=X&_has:Observation:patient:value-concept=Y&_has:Observation:patient:value-quantity=gt5")]
    [InlineData("patients with a document reference with relatesto DocumentReference/5 and relation replaces", "Patient?_has:DocumentReference:patient:relatesto=DocumentReference/5&_has:DocumentReference:patient:relation=replaces")]
    public void No_composite_says_it_so_the_conditions_stay_with_a_warning(string english, string query) => Assert.Equal(query, Warned(english).Query);

    [Theory]
    [InlineData("patients with an observation with code 1 or 2 and value over 48", "Patient?_has:Observation:patient:code-value-quantity=1$gt48,2$gt48")]
    [InlineData("patients with an observation with code 1, 2, 3 or 4 and value 1, 2, 3 or 4", "Patient?_has:Observation:patient:code-value-quantity=1$1,1$2,1$3,1$4,2$1,2$2,2$3,2$4,3$1,3$2,3$3,3$4,4$1,4$2,4$3,4$4")]
    public void A_list_gives_every_combination_up_to_16(string english, string query) => Assert.Equal(query, Unwarned(english));

    [Theory]
    [InlineData("patients with an observation with code LOINC X and value over 5.4 mg", "Patient?_has:Observation:patient:code-value-quantity=http://loinc.org|X$gt5.4||mg")]
    [InlineData("patients with an observation with code X without a system and value over 5.4 UCUM mg", "Patient?_has:Observation:patient:code-value-quantity=|X$gt5.4|http://unitsofmeasure.org|mg")]
    [InlineData("patients with an observation with code X and value about 5", "Patient?_has:Observation:patient:code-value-quantity=X$ap5")]
    [InlineData("patients with an observation with code X and value date after 2020", "Patient?_has:Observation:patient:code-value-date=X$gt2020")]
    public void The_parts_say_what_they_said(string english, string query) => Assert.Equal(query, Unwarned(english));

    [Fact]
    public void Seventeen_combinations_are_too_many()
    {
        var codes = string.Join(", ", Enumerable.Range(1, 16)) + " or 17";
        Assert.Equal(
            $"Patient?_has:Observation:patient:code={string.Join(',', Enumerable.Range(1, 17))}&_has:Observation:patient:value-quantity=gt5",
            Warned($"patients with an observation with code {codes} and value over 5").Query);
        var sixteen = string.Join(", ", Enumerable.Range(1, 15)) + " or 16";
        Assert.Equal(
            $"Patient?_has:Observation:patient:code-value-quantity={string.Join(',', Enumerable.Range(1, 16).Select(i => $"{i}$gt5"))}",
            Unwarned($"patients with an observation with code {sixteen} and value over 5"));
    }

    // Two composites that share a part: the one about the element itself, else neither.
    [Fact]
    public void Of_two_composites_that_share_a_part_the_one_about_the_element_is_used()
    {
        var (query, warning) = Warned("patients with a molecular sequence with chromosome 1 and variant start 100 and variant end 200 and window start 1 and window end 2");
        Assert.Equal(
            "Patient?_has:MolecularSequence:patient:chromosome-window-coordinate=1$1$2&_has:MolecularSequence:patient:variant-start=100&_has:MolecularSequence:patient:variant-end=200",
            query);
        Assert.Contains("chromosome-window-coordinate, variant-start and variant-end", warning.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_two_composites_that_share_a_part_and_are_both_about_another_element_neither_is_used()
    {
        Assert.Equal(
            "Patient?_has:MolecularSequence:patient:chromosome=1&_has:MolecularSequence:patient:referenceseqid=X&_has:MolecularSequence:patient:variant-start=100&_has:MolecularSequence:patient:variant-end=200",
            Warned("patients with a molecular sequence with chromosome 1 and referenceseqid X and variant start 100 and variant end 200").Query);
        Assert.Equal(
            "MolecularSequence?chromosome=1&referenceseqid=X&variant-start=100&variant-end=200",
            Unwarned("molecular sequences with chromosome 1 and referenceseqid X and variant start 100 and variant end 200"));
    }

    // An official composite whose component reads less than its parameter is left out: R4 value-string also reads the
    // text of a CodeableConcept value.
    [Fact]
    public void A_composite_that_reads_another_element_is_left_out()
    {
        Assert.Equal(
            "Patient?_has:Observation:patient:code=X&_has:Observation:patient:value-string=Y",
            Warned("patients with an observation with code X and value-string Y").Query);
        Assert.Equal(
            "Patient?_has:Observation:patient:code-value-string=X$Y",
            Unwarned("patients with an observation with code X and value-string Y", Stu3));
    }

    // Each reading is grouped before the readings are compared, so a warning that every reading has is kept.
    [Fact]
    public void Every_reading_is_grouped()
    {
        const string text = "encounters with a condition with code X and clinical status active";
        var result = R4.Translate(text);
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal("with a condition", At(text, Assert.Single(Warnings(result))));
    }

    [Fact]
    public void The_warning_names_the_composite_and_the_rest()
    {
        var (query, warning) = Warned("patients with an observation with code X and value over 48 and status final");
        Assert.Equal("Patient?_has:Observation:patient:code-value-quantity=X$gt48&_has:Observation:patient:status=final", query);
        Assert.Contains("code-value-quantity", warning.Text, StringComparison.Ordinal);
        Assert.Contains("status", warning.Text, StringComparison.Ordinal);
    }

    // R140: no warning about elements.
    [Theory]
    [InlineData("patients with address city X and address state Y", "Patient?address-city=X&address-state=Y")]
    [InlineData("patients with given name Eve and family name Smith", "Patient?given=Eve&family=Smith")]
    public void Elements_that_repeat_give_no_warning(string english, string query) => Assert.Equal(query, Unwarned(english));

    // R141: before the validator, and for every type of the noun.
    [Fact]
    public void A_composite_is_one_that_every_type_shares()
    {
        Assert.Equal(
            "?_type=ActivityDefinition,PlanDefinition&context-type-value=X$Y",
            Unwarned("activity definitions and plan definitions with context type X and context Y"));
        var table = new CompositeTable(FhirDefinitions.For(FhirVersion.R4));
        Assert.Contains("code-value-quantity", table.Shared(["Observation"]).Select(c => c.Code));
        Assert.Empty(table.Shared(["Observation", "Group"]));
        Assert.Equal(["context-type-quantity", "context-type-value"], table.Shared(["ActivityDefinition", "PlanDefinition"]).Select(c => c.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_query_that_is_read_keeps_its_form()
    {
        var (request, messages) = QueryReader.Read(
            "Patient?_has:Observation:patient:code=X&_has:Observation:patient:value-quantity=gt48", FhirDefinitions.For(FhirVersion.R4));
        Assert.Empty(messages);
        Assert.Equal(2, request!.Criteria.Count);
    }

    [Theory]
    [InlineData("patients with an observation with code LOINC 59261-8 and value over 48")]
    [InlineData("patients with an observation with code 1 or 2 and value over 48")]
    [InlineData("patients with an observation with code X and value over 48 and status final")]
    [InlineData("observations with component code LOINC 8480-6 and component value under 60")]
    [InlineData("groups with characteristic gender and value mixed")]
    [InlineData("patients with a molecular sequence with chromosome 1 and variant start 100 and variant end 200")]
    [InlineData("patients with an observation with code X without a system and value over 5.4 UCUM mg")]
    public void A_composite_reads_back_as_the_same_request(string text)
    {
        var result = Success(text);
        var (request, messages) = QueryReader.Read(result.Query!.Readable, FhirDefinitions.For(FhirVersion.R4));
        Assert.Empty(messages);
        Assert.Equal(result.Request, request);
    }

    // Other versions.
    [Fact]
    public void Stu3_has_its_own_composites()
    {
        Assert.Equal(
            "Patient?_has:Observation:patient:related=Observation/5$has-member",
            Unwarned("patients with an observation with related target Observation/5 and related type has-member", Stu3));
        Assert.Equal(
            "Patient?_has:Observation:patient:code-value-quantity=X$gt48",
            Unwarned("patients with an observation with code X and value over 48", Stu3));
    }

    [Fact]
    public void R5_has_its_own_composites()
    {
        Assert.Equal(
            "Patient?_has:Observation:patient:code-value-quantity=X$gt48",
            Unwarned("patients with an observation with code X and value over 48", R5));
        Assert.Equal(
            "Group?characteristic-value=gender$mixed",
            Unwarned("groups with characteristic gender and value mixed", R5));
        Assert.Equal("Citation?classification=X$Y", Unwarned("citations with classification type X and classifier Y", R5));
        Assert.Equal("Device?specification=X&version=Y", Unwarned("devices with specification X and version Y", R5));
    }

    [Theory]
    [InlineData("patients with an observation with code X and value over 48 and value over 49 and value over 50 and code Y")]
    [InlineData("patients with an observation with code 1, 2, 3, 4, 5, 6, 7, 8, 9 or 10 and value 1, 2, 3, 4, 5, 6, 7, 8, 9 or 10")]
    [InlineData("patients with a molecular sequence with chromosome 1 and variant start 100 and variant end 200 and window start 1 and window end 2")]
    [InlineData("patients with an observation with combo code X and combo value over 5 and code Y and value over 6 and component code Z and component value over 7")]
    public void No_text_throws(string text)
    {
        foreach (var translator in new[] { R4, Stu3, R5 })
        {
            var result = translator.Translate(text);
            Assert.NotNull(result);
        }
    }
}
