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

    // R170: the warning that conditions can match different elements of one record, such as two components.
    private static List<Message> ElementWarnings(Translation result) => [.. Warnings(result).Where(m => m.Text.Contains("repeats of", StringComparison.Ordinal))];

    private static List<Message> RecordWarnings(Translation result) => [.. Warnings(result).Where(m => !m.Text.Contains("repeats of", StringComparison.Ordinal))];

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
        // R170: the variant parts that are left can also match two variants of one sequence.
        var result = Success("patients with a molecular sequence with chromosome 1 and variant start 100 and variant end 200 and window start 1 and window end 2");
        Assert.Equal(
            "Patient?_has:MolecularSequence:patient:chromosome-window-coordinate=1$1$2&_has:MolecularSequence:patient:variant-start=100&_has:MolecularSequence:patient:variant-end=200",
            result.Query!.Readable);
        Assert.Contains("chromosome-window-coordinate, variant-start and variant-end", Assert.Single(RecordWarnings(result)).Text, StringComparison.Ordinal);
        Assert.Contains("MolecularSequence.variant", Assert.Single(ElementWarnings(result)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_two_composites_that_share_a_part_and_are_both_about_another_element_neither_is_used()
    {
        // R170: with no composite, the variant parts can match two variants, on a record and on the subject.
        var onRecord = Success("patients with a molecular sequence with chromosome 1 and referenceseqid X and variant start 100 and variant end 200");
        Assert.Equal(
            "Patient?_has:MolecularSequence:patient:chromosome=1&_has:MolecularSequence:patient:referenceseqid=X&_has:MolecularSequence:patient:variant-start=100&_has:MolecularSequence:patient:variant-end=200",
            onRecord.Query!.Readable);
        Assert.Single(RecordWarnings(onRecord));
        Assert.Single(ElementWarnings(onRecord));
        var onSubject = Success("molecular sequences with chromosome 1 and referenceseqid X and variant start 100 and variant end 200");
        Assert.Equal("MolecularSequence?chromosome=1&referenceseqid=X&variant-start=100&variant-end=200", onSubject.Query!.Readable);
        Assert.Contains("MolecularSequence.variant", Assert.Single(Warnings(onSubject)).Text, StringComparison.Ordinal);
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

    // R170: a composite about an element that repeats, with its components given more than once.
    [Theory]
    [InlineData(
        "observations with component code 8480-6 and component value over 140 and component code 8462-4 and component value over 90",
        "Observation?component-code-value-quantity=8480-6$gt140&component-code-value-quantity=8462-4$gt90")]
    [InlineData(
        "observations with component code K1 and component value over 1 and component code K2 and component value over 2 and component code K3 and component value over 3",
        "Observation?component-code-value-quantity=K1$gt1&component-code-value-quantity=K2$gt2&component-code-value-quantity=K3$gt3")]
    [InlineData(
        "observations with component value over 140 and component code 8480-6 and component value over 90 and component code 8462-4",
        "Observation?component-code-value-quantity=8480-6$gt140&component-code-value-quantity=8462-4$gt90")]
    [InlineData(
        "observations with component code K1 and component value over 1 and status final and component code K2 and component value over 2",
        "Observation?component-code-value-quantity=K1$gt1&status=final&component-code-value-quantity=K2$gt2")]
    [InlineData(
        "observations with component code K1 and component value over 1 and date after 2020 and component code K2 and component value over 2",
        "Observation?component-code-value-quantity=K1$gt1&date=gt2020&component-code-value-quantity=K2$gt2")]
    [InlineData(
        "observations with component code K1 or K2 and component value 1, 2, 3 or 4 and component code K3 or K4 and component value 5, 6, 7 or 8",
        "Observation?component-code-value-quantity=K1$1,K1$2,K1$3,K1$4,K2$1,K2$2,K2$3,K2$4&component-code-value-quantity=K3$5,K3$6,K3$7,K3$8,K4$5,K4$6,K4$7,K4$8")]
    [InlineData(
        "groups with characteristic K1 and value V1 and characteristic K2 and value V2",
        "Group?characteristic-value=K1$V1&characteristic-value=K2$V2")]
    [InlineData(
        "activity definitions with context type K1 and context V1 and context type K2 and context V2",
        "ActivityDefinition?context-type-value=K1$V1&context-type-value=K2$V2")]
    public void Pairs_in_order_give_a_composite_each(string english, string query) => Assert.Equal(query, Unwarned(english));

    [Fact]
    public void Each_composite_of_a_pair_counts_its_own_16_combinations()
    {
        var sixteen = string.Join(", ", Enumerable.Range(1, 15)) + " or 16";
        var result = Success($"observations with component code K1 and component value {sixteen} and component code K2 and component value {sixteen}");
        Assert.Equal(
            "Observation?component-code-value-quantity=" + string.Join(',', Enumerable.Range(1, 16).Select(i => $"K1${i}"))
            + "&component-code-value-quantity=" + string.Join(',', Enumerable.Range(1, 16).Select(i => $"K2${i}")),
            result.Query!.Readable);
        Assert.Empty(Warnings(result));

        // Seventeen in one pair: no composite for any pair, and the warning.
        var seventeen = string.Join(", ", Enumerable.Range(1, 16)) + " or 17";
        var over = Success($"observations with component code K1 and component value {seventeen} and component code K2 and component value 1");
        Assert.StartsWith("Observation?component-code=K1&component-value-quantity=", over.Query!.Readable, StringComparison.Ordinal);
        Assert.Single(ElementWarnings(over));
    }

    [Theory]
    [InlineData(
        "patients with an observation with component code 8480-6 and component value over 140 and component code 8462-4 and component value over 90",
        "Patient?_has:Observation:patient:component-code-value-quantity=8480-6$gt140&_has:Observation:patient:component-code-value-quantity=8462-4$gt90")]
    [InlineData(
        "patients with a final observation with component code K1 and component value over 1 and component code K2 and component value over 2",
        "Patient?_has:Observation:patient:status=final&_has:Observation:patient:component-code-value-quantity=K1$gt1&_has:Observation:patient:component-code-value-quantity=K2$gt2")]
    [InlineData(
        "patients with an observation with component code K1 and component value over 1 and component code K2 and component value over 2 and component code K3 and component value over 3",
        "Patient?_has:Observation:patient:component-code-value-quantity=K1$gt1&_has:Observation:patient:component-code-value-quantity=K2$gt2&_has:Observation:patient:component-code-value-quantity=K3$gt3")]
    [InlineData(
        "patients with a group via member with characteristic K1 and value V1 and characteristic K2 and value V2",
        "Patient?_has:Group:member:characteristic-value=K1$V1&_has:Group:member:characteristic-value=K2$V2")]
    public void Pairs_on_a_record_give_composites_and_the_record_warning(string english, string query)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Single(RecordWarnings(result));
        Assert.Empty(ElementWarnings(result));
    }

    [Theory]
    [InlineData("observations with component code K1 and component value over 1 and component value over 2", "Observation?component-code=K1&component-value-quantity=gt1&component-value-quantity=gt2")]
    [InlineData("observations with component code K1 and component code K2 and component value over 2", "Observation?component-code=K1&component-code=K2&component-value-quantity=gt2")]
    [InlineData("observations with component value over 1 and component code K1 and component code K2 and component value over 2", "Observation?component-value-quantity=gt1&component-code=K1&component-code=K2&component-value-quantity=gt2")]
    [InlineData("observations with component code K1 and component value over 1 and component code K2", "Observation?component-code=K1&component-value-quantity=gt1&component-code=K2")]
    [InlineData("observations with component code not K1 and component value over 1", "Observation?component-code:not=K1&component-value-quantity=gt1")]
    [InlineData("groups with characteristic K1 and value V1 and value V2", "Group?characteristic=K1&value=V1&value=V2")]
    [InlineData("activity definitions with context type K1 and context V1 and context quantity over 5", "ActivityDefinition?context-type=K1&context=V1&context-quantity=gt5")]
    public void Other_orders_on_the_subject_give_no_composite_and_a_warning(string english, string query)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(Warnings(result));
        Assert.Contains("repeats of", warning.Text, StringComparison.Ordinal);
        Assert.Equal(Severity.Warning, warning.Severity);
    }

    [Fact]
    public void The_element_warning_names_the_element_and_the_parameters_and_no_value()
    {
        const string text = "observations with component code zq-17 and component value over 140 and component value over 90";
        var warning = Assert.Single(Warnings(Success(text)));
        Assert.Contains("Observation.component", warning.Text, StringComparison.Ordinal);
        Assert.Contains("component-code", warning.Text, StringComparison.Ordinal);
        Assert.Contains("component-value-quantity", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("zq-17", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("140", warning.Text, StringComparison.Ordinal);
        Assert.Equal("with component code zq-17 and component value over 140 and component value over 90", At(text, warning));
    }

    [Theory]
    [InlineData("patients with an observation with component code K1 and component value over 1 and component value over 2")]
    [InlineData("patients with an observation with component code K1 and component code K2 and component value over 2")]
    [InlineData("patients with an observation with component value over 1 and component code K1 and component code K2 and component value over 2")]
    [InlineData("patients with an observation with component code K1 and component value over 1 and component code K2")]
    public void Other_orders_on_a_record_give_both_warnings(string text)
    {
        var result = Success(text);
        Assert.DoesNotContain("component-code-value", result.Query!.Readable, StringComparison.Ordinal);
        Assert.Equal("with an observation", At(text, Assert.Single(RecordWarnings(result))));
        Assert.Single(ElementWarnings(result));
    }

    // R170: composites about the record itself stay as they were.
    [Fact]
    public void A_repeated_pair_about_the_record_itself_gives_no_composite()
    {
        Assert.Equal(
            "Observation?code=K1&value-quantity=gt1&code=K2&value-quantity=gt2",
            Unwarned("observations with code K1 and value over 1 and code K2 and value over 2"));
        var (query, _) = Warned("patients with an observation with code K1 and value over 1 and code K2 and value over 2");
        Assert.Equal(
            "Patient?_has:Observation:patient:code=K1&_has:Observation:patient:value-quantity=gt1&_has:Observation:patient:code=K2&_has:Observation:patient:value-quantity=gt2",
            query);
    }

    // R171: a possessive or "whose P is" said again is one record for the warning.
    [Theory]
    [InlineData("patients whose GP's name is Joe and GP's address state is MN", "Patient?general-practitioner.name=Joe&general-practitioner.address-state=MN", "whose GP's")]
    [InlineData("patients whose GP's name is Joe and whose GP's address state is MN", "Patient?general-practitioner.name=Joe&general-practitioner.address-state=MN", "whose GP's")]
    [InlineData("patients whose GP's organization's name is X and GP's organization's address state is Y", "Patient?general-practitioner.organization.name=X&general-practitioner.organization.address-state=Y", "whose GP's organization's")]
    public void A_possessive_said_again_is_one_record(string english, string query, string at)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Equal(at, At(english, Assert.Single(Warnings(result))));
    }

    [Fact]
    public void Whose_P_is_said_again_is_one_record()
    {
        const string text = "patients whose GP is a practitioner named Joe and whose GP is a practitioner with address state MN";
        var result = R4.Translate(text);
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        var bracketed = Success("patients whose GP is (a practitioner named Joe) and whose GP is (a practitioner with address state MN)");
        Assert.Equal(
            "Patient?general-practitioner:Practitioner.name=Joe&general-practitioner:Practitioner.address-state=MN",
            bracketed.Query!.Readable);
        Assert.Single(Warnings(bracketed));
    }

    [Theory]
    [InlineData("patients with an observation via performer whose subject's name is X and subject's birthdate is after 1980")]
    [InlineData("patients with an observation whose performer's name is X and performer's address state is Y")]
    public void A_possessive_said_again_inside_a_record_warns_once(string text)
    {
        var result = Success(text);
        Assert.Single(Warnings(result));
    }

    [Theory]
    [InlineData("patients with a GP named Joe and a GP with address state MN")]
    [InlineData("observations whose performer's name is X, and subject's name is Y")]
    public void Nouns_that_are_not_said_again_stay_apart(string text) => Unwarned(text);

    [Fact]
    public void A_possessive_said_again_makes_no_composite()
    {
        const string text = "diagnostic reports whose result's code is X and result's value is over 5";
        var result = Success(text);
        Assert.Equal("DiagnosticReport?result.code=X&result.value-quantity=gt5", result.Query!.Readable);
        Assert.Equal("whose result's", At(text, Assert.Single(Warnings(result))));
    }

    // R172: an outer and an inner record with the same conditions give one warning, about the inner one.
    [Theory]
    [InlineData("patients with an observation whose encounter's class is Y and encounter's status is finished", "whose encounter's")]
    [InlineData("patients with an encounter with an observation via encounter with code X and status final", "with an observation via encounter")]
    [InlineData("patients with an observation with a condition via focus with code Y and clinical status active", "with a condition via focus")]
    public void The_same_conditions_on_an_outer_and_an_inner_record_warn_once(string text, string at) =>
        Assert.Equal(at, At(text, Assert.Single(Warnings(Success(text)))));

    [Fact]
    public void Different_conditions_on_an_outer_and_an_inner_record_warn_twice()
    {
        const string text = "patients with an observation with code X whose encounter is an encounter with class Y and status finished";
        Assert.Equal(["with an observation", "whose encounter is an encounter"], Warnings(Success(text)).Select(w => At(text, w)));
    }

    // Fix round 1, R178: a typed and an untyped step of one chain are one record for the warning.
    [Theory]
    [InlineData("patients whose GP is a practitioner named Joe and whose GP's address state is MN", "Patient?general-practitioner:Practitioner.name=Joe&general-practitioner.address-state=MN")]
    [InlineData("patients whose GP is a practitioner named Joe and GP's address state is MN", "Patient?general-practitioner:Practitioner.name=Joe&general-practitioner.address-state=MN")]
    [InlineData("patients whose GP's address state is MN and whose GP is a practitioner named Joe", "Patient?general-practitioner.address-state=MN&general-practitioner:Practitioner.name=Joe")]
    [InlineData("patients whose GP is a practitioner named Joe and whose GP's name is Ann", "Patient?general-practitioner:Practitioner.name=Joe&general-practitioner.name=Ann")]
    public void A_typed_and_an_untyped_possessive_are_one_record(string english, string query)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(Warnings(result));
        Assert.StartsWith("whose GP", At(english, warning), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_different_types_of_one_chain_stay_apart()
    {
        Unwarned("patients whose GP is (a practitioner named Joe), and whose GP is (an organization named X)");
    }

    // Fix round 1: conditions about one element, split across a possessive said again.
    [Theory]
    [InlineData("care plans whose subject's characteristic is gender and subject's value is female", "CarePlan?subject.characteristic=gender&subject.value=female", "characteristic")]
    [InlineData("encounters whose subject's characteristic is X1 and subject's value is V", "Encounter?subject.characteristic=X1&subject.value=V", "characteristic")]
    [InlineData("concept maps whose source's context type is K and source's context is V", "ConceptMap?source.context-type=K&source.context=V", "ValueSet.useContext")]
    [InlineData("observations whose subject is a group whose characteristic is X1, and whose subject is a group whose value is V", "Observation?subject:Group.characteristic=X1&subject:Group.value=V", "Group.characteristic")]
    public void Conditions_about_one_element_across_possessives_warn(string english, string query, string element)
    {
        var result = Success(english);
        Assert.Equal(query, result.Query!.Readable);
        var warning = Assert.Single(ElementWarnings(result));
        Assert.Contains("repeats of " + element, warning.Text, StringComparison.Ordinal);
    }

    // Fix round 1: an element whose composite is left out is still known (R170, third point).
    [Theory]
    [InlineData("STU3")]
    [InlineData("R4")]
    [InlineData("R5")]
    public void Relates_to_on_a_document_reference_warns(string version)
    {
        var translator = version switch { "STU3" => Stu3, "R5" => R5, _ => R4 };
        var result = Success("document references with relatesto DocumentReference/5 and relation replaces", translator);
        Assert.Equal("DocumentReference?relatesto=DocumentReference/5&relation=replaces", result.Query!.Readable);
        Assert.Contains("DocumentReference.relatesTo", Assert.Single(ElementWarnings(result)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Relates_to_on_a_record_gives_both_warnings()
    {
        var result = Success("patients with a document reference with relatesto DocumentReference/5 and relation replaces");
        Assert.Equal(
            "Patient?_has:DocumentReference:patient:relatesto=DocumentReference/5&_has:DocumentReference:patient:relation=replaces",
            result.Query!.Readable);
        Assert.Single(RecordWarnings(result));
        Assert.Single(ElementWarnings(result));
    }

    [Fact]
    public void Every_element_of_a_left_out_composite_is_known()
    {
        var table = new CompositeTable(FhirDefinitions.For(FhirVersion.R5));
        Assert.Contains(table.Elements(["Composition"]), e => e.Element == "section");
        Assert.Contains(table.Elements(["DocumentReference"]), e => e.Element == "relatesTo");
    }

    // Fix round 1, R179: one parameter said twice about an element means two elements, as the query does.
    [Fact]
    public void One_parameter_twice_gives_no_element_warning()
    {
        Unwarned("observations with component code X and component code Y");
        var result = Success("patients with an observation with component code X and component code Y");
        Assert.Single(RecordWarnings(result));
        Assert.Empty(ElementWarnings(result));
    }

    [Fact]
    public void The_element_warning_names_two_different_parameters()
    {
        var warning = Assert.Single(Warnings(Success("observations with component code X and component code Y and component value over 5")));
        Assert.Contains("one with component-code and another with component-value-quantity", warning.Text, StringComparison.Ordinal);
    }

    // Fix round 1: several types name the element without a type.
    [Fact]
    public void Several_types_name_the_element_without_a_type()
    {
        var warning = Assert.Single(Warnings(Success("value sets and code systems with context type K and context V and context quantity over 5", R5)));
        Assert.Contains("repeats of useContext", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ValueSet", warning.Text, StringComparison.Ordinal);
    }

    // Fix round 1: a possessive with no type names its link.
    [Fact]
    public void A_possessive_with_no_type_names_its_link()
    {
        var warning = Assert.Single(Warnings(Success("patients whose GP's name is Joe and GP's address state is MN")));
        Assert.Contains("general-practitioner", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("resource", warning.Text, StringComparison.Ordinal);
    }

    // Fix round 1: a record with no noun phrase warns at its conditions.
    [Fact]
    public void A_record_with_no_noun_phrase_warns_at_its_conditions()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var vocabulary = new Vocabulary(definitions, new TranslatorOptions());
        var draft = Draft.ForType("Patient");
        var link = definitions.Find("Observation", "patient")!;
        var observation = new Noun(1, ["Observation"]) { Parent = draft.Noun, Steps = [new HasStep("Observation", "patient")], Link = link, Reverse = true };
        var code = new ParameterCriterion(observation.Steps, "code", null, [new TokenValue(null, "K1")]);
        var status = new ParameterCriterion(observation.Steps, "status", null, [new TokenValue(null, "final")]);
        var grouped = RecordGrouping.Group(
            draft.Add(new ParsedCriterion(code, 5, 4, observation)).Add(new ParsedCriterion(status, 20, 6, observation)), vocabulary, []);
        var warning = Assert.Single(grouped.MessagesInOrder());
        Assert.Equal((5, 21), (warning.Start, warning.Length));
    }

    // Task 13: a criterion from raw is never part of a composite.
    [Fact]
    public void A_criterion_from_raw_is_never_part_of_a_composite()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var vocabulary = new Vocabulary(definitions, new TranslatorOptions());
        var draft = Draft.ForType("Observation");
        var code = new ParameterCriterion([], "component-code", null, [new TokenValue(null, "K1")]);
        var value = new ParameterCriterion([], "component-value-quantity", null, [new QuantityValue(Prefix.Gt, "1", null, null)]);
        var english = draft.Add(new ParsedCriterion(code, 0, 1, draft.Noun)).Add(new ParsedCriterion(value, 2, 1, draft.Noun));
        var raw = draft.Add(new ParsedCriterion(code, 0, 1, draft.Noun) { Raw = true }).Add(new ParsedCriterion(value, 2, 1, draft.Noun));
        Assert.Equal("component-code-value-quantity", ((ParameterCriterion)Assert.Single(RecordGrouping.Group(english, vocabulary, []).CriteriaInOrder()).Criterion).Code);
        Assert.Equal(2, RecordGrouping.Group(raw, vocabulary, []).CriteriaInOrder().Count);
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

    // R182: a possessive with no type names the type when its link can refer to one type only.
    [Fact]
    public void A_possessive_whose_link_has_one_type_names_the_type()
    {
        var (query, warning) = Warned("diagnostic reports whose result's code is K1 and result's status is final");
        Assert.Equal("DiagnosticReport?result.code=K1&result.status=final", query);
        Assert.Contains("of an observation one at a time, so they can match different observations", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("result", warning.Text, StringComparison.Ordinal);
    }

    // R182: one of the conditions has no type and the link can refer to several, so the warning names the link.
    [Theory]
    [InlineData("patients whose GP is an organization named X and whose GP's name is Joe")]
    [InlineData("patients whose GP's name is Joe and whose GP is an organization named X")]
    public void A_record_said_with_and_without_a_type_names_the_link(string text)
    {
        var warning = Assert.Single(Warnings(Success(text)));
        Assert.Contains("of a general-practitioner one at a time", warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("organization", warning.Text, StringComparison.OrdinalIgnoreCase);
    }

    // Where rule 4 meets includes and result options: the conditions on one record stay together around them.
    [Theory]
    [InlineData("patients with an observation with code K1 and value over 5, first 10", "Patient?_has:Observation:patient:code-value-quantity=K1$gt5&_count=10")]
    [InlineData("patients with an observation with code K1 sorted by name and value over 5", "Patient?_has:Observation:patient:code-value-quantity=K1$gt5&_sort=name")]
    [InlineData("patients with an observation with code K1 and value over 5 including the encounter", "Patient?_has:Observation:patient:code-value-quantity=K1$gt5&_revinclude=Encounter:patient")]
    [InlineData("observations sorted by status, with component code K1 and component value over 5", "Observation?component-code-value-quantity=K1$gt5&_sort=status")]
    public void A_composite_next_to_an_option(string text, string query) => Assert.Equal(query, Unwarned(text));

    [Theory]
    [InlineData("patients with an observation with code K1 and status final, first 10", "page-size-not-limit")]
    [InlineData("patients with an observation with code K1 including the encounter with status final", "condition-after-include")]
    [InlineData("patients with an observation with code K1 or procedure with status final", "type-used-as-value")]
    [InlineData("patients with an observation with code K1 and with a specimen whose code is K2", "clause-of-outer")]
    [InlineData("encounters for (patients with a condition with code K1 and clinical status active)", "has-after-chain")]
    public void A_warning_next_to_another_has_its_own_span(string text, string other)
    {
        var result = Success(text);
        var warning = Assert.Single(Warnings(result));
        Assert.StartsWith("with a", At(text, warning), StringComparison.Ordinal);
        var message = Assert.Single(result.Messages, m => m.Code == other);
        Assert.NotEqual((warning.Start, warning.Length), (message.Start, message.Length));
    }

    // Each reading of an option is grouped: a sort key with no direction can be about two dates.
    [Fact]
    public void Every_reading_next_to_an_option_is_grouped()
    {
        var result = R4.Translate("patients with an observation with code K1 newest first and value over 5");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.All(result.Readings, r => Assert.Contains("code-value-quantity=K1$gt5", r.Query.Readable, StringComparison.Ordinal));
    }

    // R127: the reading that ends the list stays an error when it became a composite, since the request is the grouped one.
    [Fact]
    public void A_list_condition_that_became_a_composite_is_still_an_error()
    {
        var result = R4.Translate("observations sorted by status and component code K1 and component value over 5");
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Contains(result.Messages, m => m.Code == "condition-in-list");
    }

    [Fact]
    public void An_ambiguous_result_can_have_a_composite_in_one_reading()
    {
        var result = R4.Translate("observations for patients with an observation with code K1 and value over 5");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        var readings = result.Readings.Select(r => r.Query.Readable).ToList();
        Assert.Contains("Observation?patient._has:Observation:patient:code-value-quantity=K1$gt5", readings);
        Assert.Contains("Observation?patient._has:Observation:patient:code=K1&value-quantity=gt5", readings);
    }

    // R189: a clause that goes to an outer record counts for that record.
    [Fact]
    public void A_clause_of_an_outer_record_counts_for_it()
    {
        const string text = "patients with an encounter with status finished with a practitioner whose class is AMB";
        var result = Success(text);
        Assert.Equal("Patient?_has:Encounter:patient:status=finished&_has:Encounter:patient:practitioner:missing=false&_has:Encounter:patient:class=AMB", result.Query!.Readable);
        var warning = Assert.Single(Warnings(result));
        Assert.Equal("with an encounter", At(text, warning));
        Assert.StartsWith("FHIR checks status, practitioner and class of an encounter", warning.Text, StringComparison.Ordinal);
    }

    // Every reading of these reads back as the same request.
    [Theory]
    [InlineData("encounters for patients with a condition with code K1 and clinical status active")]
    [InlineData("observations for patients with an observation with code K1 and value over 5")]
    [InlineData("observations for patients with an observation with component code K1 and component value over 5")]
    public void A_composite_after_a_chain_reads_back(string text)
    {
        var result = R4.Translate(text);
        Assert.NotEqual(Outcome.Failed, result.Outcome);
        foreach (var reading in result.Readings)
        {
            Assert.Equal(reading.Request, QueryReader.Read(reading.Query.Readable, FhirDefinitions.For(FhirVersion.R4)).Request);
        }
    }
}
