using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.Query;

public class RequestValidatorTests
{
    private static readonly FhirDefinitions R4 = FhirDefinitions.For(FhirVersion.R4);

    private static SearchRequest Request(
        SearchScope scope,
        ValueList<Criterion>? criteria = null,
        FhirVersion version = FhirVersion.R4,
        ValueList<Include>? includes = null,
        ResultOptions? options = null) =>
        new(version, scope, criteria ?? [], includes ?? [], options ?? new ResultOptions());

    private static ParameterCriterion P(string code, params SearchValue[] values) =>
        new([], code, null, new ValueList<SearchValue>(values));

    private static ParameterCriterion P(string code, Modifier modifier, params SearchValue[] values) =>
        new([], code, modifier, new ValueList<SearchValue>(values));

    private static IReadOnlyList<Message> Validate(SearchRequest request) =>
        RequestValidator.Validate(request, FhirDefinitions.For(request.Version));

    private static IReadOnlyList<Message> ReadMessages(string query, FhirVersion version = FhirVersion.R4)
    {
        var (_, messages) = QueryReader.Read(query, FhirDefinitions.For(version));
        return messages;
    }

    private static Message One(IReadOnlyList<Message> messages, string code) => Assert.Single(messages, m => m.Code == code);

    // A true-or-false parameter takes true or false, and nothing else, as gender takes its codes.
    [Theory]
    [InlineData("Patient?active=yes", FhirVersion.R4)]
    [InlineData("Patient?active=True", FhirVersion.R4)]
    [InlineData("Patient?active:not=no", FhirVersion.R4)]
    [InlineData("Patient?deceased=maybe", FhirVersion.R4)]
    [InlineData("Observation?patient.active=1", FhirVersion.R4)]
    [InlineData("Practitioner?deceased=yes", FhirVersion.R5)]
    [InlineData("Patient?active=yes", FhirVersion.Stu3)]
    public void A_true_or_false_parameter_takes_only_true_or_false(string query, FhirVersion version)
    {
        var message = One(ReadMessages(query, version), "unknown-code");
        Assert.Equal(Severity.Error, message.Severity);
        Assert.DoesNotContain(query[(query.IndexOf('=', StringComparison.Ordinal) + 1)..], message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Patient?active=true")]
    [InlineData("Patient?active=false,true")]
    [InlineData("Patient?active:not=false")]
    [InlineData("Patient?active:missing=true")]
    [InlineData("Patient?deceased=true")]
    [InlineData("Group?value=true")]
    [InlineData("Group?value=xyz")]
    public void True_and_false_are_values_of_a_true_or_false_parameter(string query) =>
        Assert.DoesNotContain(ReadMessages(query), m => m.Code == "unknown-code");

    // A plain include starts from the records that the search finds. With :iterate it can start from those that are included.
    [Theory]
    [InlineData("Condition?_include=Observation:patient", true)]
    [InlineData("Condition?_include=Observation:*", true)]
    [InlineData("Condition?_include=Condition:patient", false)]
    [InlineData("Condition?_include=Condition:patient&_include:iterate=Patient:organization", false)]
    [InlineData("Condition?_revinclude=Observation:patient", false)]
    [InlineData("Patient/23/*?_include=Observation:patient", false)]
    [InlineData("?_type=Condition,Observation&_include=Observation:patient", false)]
    [InlineData("?_type=Condition&_include=Observation:patient", true)]
    public void An_include_from_a_type_that_is_not_searched_includes_nothing(string query, bool warned)
    {
        var messages = ReadMessages(query);
        Assert.Equal(warned, messages.Any(m => m.Code == "include-of-other-type" && m.Severity == Severity.Warning));
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
    }

    // The brief's table.
    [Theory]
    [InlineData("Patient?nmae=x", Severity.Warning, "unknown-parameter")]
    [InlineData("Patient?gender:not=male,female", Severity.Warning, "not-with-list")]
    [InlineData("Patient?gender=mail", Severity.Error, "unknown-code")]
    [InlineData("Condition?code:exact=x", Severity.Error, "modifier-not-allowed")]
    [InlineData("Patient?telecom=x|y", Severity.Error, "pipe-not-allowed")]
    [InlineData("Patient?birthdate=23 May 2009", Severity.Error, "bad-date")]
    [InlineData("DiagnosticReport?subject.name=peter", Severity.Warning, "chain-target-unclear")]
    [InlineData("Observation?subject:identifier.name=x", Severity.Error, "chain-through-identifier")]
    [InlineData("AllergyIntolerance?clinical-status=active&clinical-status:missing=true", Severity.Warning, "missing-with-value")]
    [InlineData("Patient?_include=Patient:name", Severity.Error, "include-needs-reference")]
    [InlineData("Patient?_summary=text&_include=Patient:organization", Severity.Error, "include-with-summary-text")]
    [InlineData("Patient?_query=a&_query=b", Severity.Error, "one-query-only")]
    [InlineData("?_type=Patient,Observation&gender=male", Severity.Error, "not-shared-by-types")]
    public void Table(string query, Severity severity, string code)
    {
        var messages = ReadMessages(query);
        Assert.Equal(severity, One(messages, code).Severity);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error && m.Code != code);
    }

    [Fact]
    public void Table_suggestions()
    {
        Assert.Contains("name", One(ReadMessages("Patient?nmae=x"), "unknown-parameter").Suggestions);
        Assert.Equal(["male"], One(ReadMessages("Patient?gender=mail"), "unknown-code").Suggestions);
        var unclear = One(ReadMessages("DiagnosticReport?subject.name=peter"), "chain-target-unclear").Suggestions;
        Assert.Equal(["subject:Location", "subject:Patient"], unclear.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Codes_are_the_message_code_constants()
    {
        Assert.Equal("unknown-parameter", MessageCodes.UnknownParameter);
        Assert.Equal("modifier-not-allowed", MessageCodes.ModifierNotAllowed);
        Assert.Equal("prefix-not-allowed", MessageCodes.PrefixNotAllowed);
        Assert.Equal("pipe-not-allowed", MessageCodes.PipeNotAllowed);
        Assert.Equal("chain-target-unclear", MessageCodes.ChainTargetUnclear);
    }

    // No false errors on queries that the R4 search page shows as valid.
    [Theory]
    [InlineData("Patient?given=eve")]
    [InlineData("Patient?given:contains=eve")]
    [InlineData("Patient?family:exact=Son")]
    [InlineData("Patient?_id=23")]
    [InlineData("Observation?_lastUpdated=gt2010-10-01")]
    [InlineData("Observation?_lastUpdated=ge2010-10-01T12:00:00Z")]
    [InlineData("Condition?_tag=http://acme.org/codes|needs-review")]
    [InlineData("DiagnosticReport?_profile=http://hl7.org/fhir/StructureDefinition/lipid")]
    [InlineData("Condition?_text=(bone OR liver) and metastases")]
    [InlineData("Patient?_content=cancer OR metastases")]
    [InlineData("Patient?gender:missing=true")]
    [InlineData("RiskAssessment?probability=gt0.8")]
    [InlineData("Patient?birthdate=ge2010-01-01&birthdate=le2011-12-31")]
    [InlineData("Observation?code=http://loinc.org|1234-5")]
    [InlineData("Observation?code=http://loinc.org|")]
    [InlineData("Observation?code=|1234-5")]
    [InlineData("Patient?identifier=http://acme.org/patient|2345")]
    [InlineData("Patient?gender:not=male")]
    [InlineData("Condition?code:above=http://snomed.info/sct|3738000")]
    [InlineData("Condition?code:below=http://snomed.info/sct|235862008")]
    [InlineData("Condition?code:in=http://snomed.info/sct?fhir_vs=isa/126851005")]
    [InlineData("Condition?code:in=http%3A%2F%2Fsnomed.info%2Fsct%3Ffhir_vs%3Disa%2F126851005")]
    [InlineData("Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053")]
    [InlineData("Condition?code:text=headache")]
    [InlineData("Observation?value-quantity=5.4|http://unitsofmeasure.org|mg")]
    [InlineData("Observation?value-quantity=5.4||mg")]
    [InlineData("Observation?value-quantity=le5.4|http://unitsofmeasure.org|mg")]
    [InlineData("Observation?value-quantity=ap5.4|http://unitsofmeasure.org|mg")]
    [InlineData("Observation?value-quantity=5.40e-3|http://unitsofmeasure.org|g")]
    [InlineData("Observation?subject=Patient/23")]
    [InlineData("Observation?subject:Patient=23")]
    [InlineData("Observation?subject=http://example.org/fhir/Patient/123")]
    [InlineData("Observation?subject:identifier=http://acme.org/fhir/identifier/mrn|123456")]
    [InlineData("ValueSet?url=http://acme.org/fhir/ValueSet/123")]
    [InlineData("ValueSet?url:below=http://acme.org/fhir/")]
    [InlineData("ValueSet?url:above=http://acme.org/fhir/ValueSet/123/_history/5")]
    [InlineData("Observation?code-value-quantity=http://loinc.org|11557-6$6.2")]
    [InlineData("Observation?component-code-value-quantity=http://loinc.org|8480-6$lt60")]
    [InlineData("Group?characteristic-value=gender$mixed")]
    [InlineData("Questionnaire?context-type-value=focus$http://snomed.info/sct|408934002")]
    [InlineData("DiagnosticReport?subject:Patient.name=peter")]
    [InlineData("DiagnosticReport?subject.name=peter")]
    [InlineData("Observation?code=http://loinc.org|1234-5&subject.name=peter")]
    [InlineData("Patient?_has:Observation:patient:code=1234-5")]
    [InlineData("Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=MyUserId")]
    [InlineData("Patient?_list=42")]
    [InlineData("AllergyIntolerance?_list=$current-allergies")]
    [InlineData("Location?near=-83.694810|42.256500|11.20|km")]
    [InlineData("MedicationRequest?_include=MedicationRequest:patient&_include=MedicationRequest:requester")]
    [InlineData("MedicationRequest?_include=MedicationRequest:patient&_include:iterate=Patient:general-practitioner")]
    [InlineData("MedicationRequest?_revinclude=Provenance:target")]
    [InlineData("Observation?_include=Observation:subject:Patient")]
    [InlineData("Observation?_include=Observation:*")]
    [InlineData("Observation?_sort=status,-date,category")]
    [InlineData("Observation?_sort=-_lastUpdated")]
    [InlineData("Patient?_count=10&_summary=true")]
    [InlineData("Patient?_elements=identifier,active,link")]
    [InlineData("Condition?_contained=true&_containedType=contained")]
    [InlineData("Patient?_total=accurate")]
    [InlineData("Patient?name=eve&_summary=count")]
    [InlineData("?_type=Observation,Condition&patient=Patient/123")]
    [InlineData("?_type=Patient&gender=male")]
    [InlineData("?_id=23")]
    [InlineData("Patient/23/Procedure?date=ge2010-01-01&date=le2011-12-31")]
    [InlineData("Patient/23/Observation?code=1234-5")]
    [InlineData("Patient?_query=current-high-risk")]
    [InlineData("Patient?_format=json&_pretty=true")]
    [InlineData("Patient?_filter=name co \"pet\"")]
    [InlineData("Patient?link=Patient/123")]
    [InlineData("Observation?patient.identifier=http://x|1")]
    [InlineData("Patient?telecom=555-1234")]
    [InlineData("Patient?_query=a|b")]
    [InlineData("AllergyIntolerance?clinical-status=active&clinical-status:missing=false")]
    [InlineData("Patient?gender:in=http://x/vs")]
    [InlineData("Patient?gender:text=Male")]
    public void No_errors_on_valid_R4_queries(string query)
    {
        var (request, messages) = QueryReader.Read(query, R4);
        Assert.NotNull(request);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("Patient?name:text=eve")]
    [InlineData("Observation?subject:text=peter")]
    [InlineData("Observation?subject:not-in=http://x/vs")]
    [InlineData("Condition?code:code-text=head")]
    [InlineData("ValueSet?url:contains=acme")]
    [InlineData("Patient?_sort=name:text")]
    [InlineData("Patient/23/*?_lastUpdated=gt2020")]
    [InlineData("Patient?_include=*")]
    [InlineData("Patient?_maxresults=10&_score=true&_graph=g")]
    [InlineData("Patient?_sort=_score")]
    public void No_errors_on_valid_R5_queries(string query)
    {
        var (request, messages) = QueryReader.Read(query, FhirDefinitions.For(FhirVersion.R5));
        Assert.NotNull(request);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("Patient?_include=*")]
    [InlineData("Patient?_maxresults=10")]
    [InlineData("Patient?_graph=g")]
    [InlineData("Patient?_score=true")]
    public void Not_in_version_for_options_and_scopes_is_an_error(string query) =>
        Assert.Equal(Severity.Error, One(ReadMessages(query), "not-in-version").Severity);

    [Fact]
    public void Total_is_not_in_STU3() =>
        Assert.Equal(Severity.Error, One(ReadMessages("Patient?_total=none", FhirVersion.Stu3), "not-in-version").Severity);

    // Validator checks besides the table.
    [Fact]
    public void Urn_with_above_or_below_on_a_uri()
    {
        Assert.Equal(Severity.Error, One(ReadMessages("ValueSet?url:below=urn:oid:1.2.3"), "urn-not-allowed").Severity);
        Assert.Equal(Severity.Error, One(ReadMessages("ValueSet?url:above=URN:oid:1.2.3"), "urn-not-allowed").Severity);
        Assert.DoesNotContain(ReadMessages("ValueSet?url=urn:oid:1.2.3"), m => m.Severity == Severity.Error);
    }

    [Fact]
    public void Bad_ids()
    {
        Assert.Equal(Severity.Error, One(Validate(Request(new CompartmentScope("Patient", "a/b", "Procedure"))), "bad-id").Severity);
        Assert.Single(Validate(Request(new CompartmentScope("Patient", "a b?c", null), version: FhirVersion.R5)), m => m.Code == "bad-id");
        Assert.Single(Validate(Request(new CompartmentScope("Patient", new string('a', 65), "Procedure"))), m => m.Code == "bad-id");
        Assert.Empty(Validate(Request(new CompartmentScope("Patient", "A-z.09" + new string('a', 58), "Procedure"))));
        Assert.Single(ReadMessages("Observation?subject=Patient/a_b"), m => m.Code == "bad-id");
        Assert.Single(ReadMessages("Observation?subject=a|b"), m => m.Code == "bad-id");
    }

    [Fact]
    public void Not_a_target()
    {
        Assert.Equal(Severity.Error, One(ReadMessages("Observation?subject:Practitioner.name=x"), "not-a-target").Severity);
        Assert.Equal(Severity.Warning, One(ReadMessages("Observation?subject=Practitioner/1"), "not-a-target").Severity);
        Assert.Equal(Severity.Warning, One(ReadMessages("Observation?subject:Practitioner=1"), "not-a-target").Severity);
        Assert.Equal(Severity.Error, One(ReadMessages("Observation?_include=Observation:subject:Practitioner"), "not-a-target").Severity);
        Assert.Equal(Severity.Error, One(ReadMessages("Observation?subject=Pateint/1"), "unknown-resource").Severity);
    }

    [Fact]
    public void No_link()
    {
        Assert.Empty(ReadMessages("Patient?_has:Observation:performer:code=x"));
        Assert.Equal(Severity.Error, One(ReadMessages("Practitioner?_has:Observation:patient:code=x"), "no-link").Severity);
        Assert.Equal(Severity.Error, One(ReadMessages("Patient?_has:Observation:code:code=x"), "no-link").Severity);
    }

    [Fact]
    public void Compartments()
    {
        Assert.Equal(Severity.Error, One(ReadMessages("Patient/23/Organization"), "not-in-compartment").Severity);
        Assert.Equal(Severity.Error, One(Validate(Request(new CompartmentScope("Observation", "1", "Patient"))), "not-a-compartment").Severity);
        Assert.Equal(Severity.Error, One(Validate(Request(new CompartmentScope("Patient", "1", "Pateint"))), "unknown-resource").Severity);
    }

    [Fact]
    public void Unknown_resources()
    {
        var message = One(Validate(Request(new TypeScope("Pateint"))), "unknown-resource");
        Assert.Equal((Severity.Error, 0, 0), (message.Severity, message.Start, message.Length));
        Assert.Contains("Patient", message.Suggestions);
        Assert.Single(ReadMessages("?_type=Patient,Obsrvation"), m => m.Code == "unknown-resource");
        Assert.Single(ReadMessages("Patient?_include=Pateint:organization"), m => m.Code == "unknown-resource");
    }

    [Fact]
    public void Unknown_elements()
    {
        Assert.Equal(Severity.Error, One(ReadMessages("Patient?_elements=birthdate"), "unknown-element").Severity);
        Assert.Contains("birthDate", One(ReadMessages("Patient?_elements=birthdate"), "unknown-element").Suggestions);
        Assert.Empty(ReadMessages("Patient?_elements=birthDate,id,meta"));
        Assert.Empty(ReadMessages("?_type=Patient,Observation&_elements=birthDate,code"));
        Assert.Single(ReadMessages("?_type=Patient,Observation&_elements=nonsense"), m => m.Code == "unknown-element");
        Assert.Empty(ReadMessages("?_elements=anything"));
    }

    [Theory]
    [InlineData("_summary=yes")]
    [InlineData("_summary=Count")]
    [InlineData("_total=some")]
    [InlineData("_contained=maybe")]
    [InlineData("_containedType=other")]
    [InlineData("_count=-1")]
    public void Bad_option_values(string option) =>
        Assert.Equal(Severity.Error, One(ReadMessages("Patient?" + option), "bad-option-value").Severity);

    [Fact]
    public void Negative_max_results() =>
        Assert.Single(ReadMessages("Patient?_maxresults=-1", FhirVersion.R5), m => m.Code == "bad-option-value");

    [Theory]
    [InlineData("summary", "true")]
    [InlineData("summary", "text")]
    [InlineData("summary", "data")]
    [InlineData("summary", "count")]
    [InlineData("summary", "false")]
    [InlineData("total", "none")]
    [InlineData("total", "estimate")]
    [InlineData("total", "accurate")]
    [InlineData("contained", "true")]
    [InlineData("contained", "false")]
    [InlineData("contained", "both")]
    [InlineData("containedType", "container")]
    [InlineData("containedType", "contained")]
    [InlineData("count", "0")]
    public void Good_option_values(string option, string value) =>
        Assert.Empty(ReadMessages($"Patient?_{option}={value}"));

    [Fact]
    public void Sort_keys()
    {
        Assert.Single(ReadMessages("Patient?_sort=nmae"), m => m.Code == "unknown-parameter");
        Assert.Empty(ReadMessages("Patient?_sort=_score"));
        Assert.Empty(ReadMessages("Patient?_sort=-_score", FhirVersion.Stu3));
        Assert.Equal(Severity.Error, One(ReadMessages("Patient?_sort=name:text"), "modifier-not-allowed").Severity);
        Assert.Equal(Severity.Error, One(ReadMessages("Patient?_sort=name:exact", FhirVersion.R5), "modifier-not-allowed").Severity);
        Assert.Empty(ReadMessages("?_type=Patient,Observation&_sort=-_lastUpdated"));
        Assert.Single(ReadMessages("?_type=Patient,Observation&_sort=birthdate"), m => m.Code == "not-shared-by-types");
    }

    [Fact]
    public void Pipe_not_allowed_needs_element_types_all_without_a_system()
    {
        Assert.Single(ReadMessages("Patient?telecom=|x"), m => m.Code == "pipe-not-allowed");
        Assert.Single(ReadMessages("Patient?active=a|true"), m => m.Code == "pipe-not-allowed");
        Assert.DoesNotContain(ReadMessages("Patient?_query=a|b"), m => m.Code == "pipe-not-allowed");
        Assert.DoesNotContain(ReadMessages("Patient?identifier=a|b"), m => m.Code == "pipe-not-allowed");
        Assert.DoesNotContain(ReadMessages("Patient?telecom=x"), m => m.Code == "pipe-not-allowed");
    }

    [Fact]
    public void Unknown_code_rules()
    {
        Assert.Single(ReadMessages("Patient?gender:not=mail"), m => m.Code == "unknown-code");
        Assert.Single(ReadMessages("Patient?gender=Male"), m => m.Code == "unknown-code");
        Assert.Single(ReadMessages("Patient?gender=http://hl7.org/fhir/administrative-gender|mail"), m => m.Code == "unknown-code");
        Assert.Empty(ReadMessages("Patient?gender=http://hl7.org/fhir/administrative-gender|male"));
        Assert.Empty(ReadMessages("Patient?gender=http://hl7.org/fhir/administrative-gender|"));
        Assert.Empty(ReadMessages("Patient?gender:in=mail"));
        Assert.Empty(ReadMessages("Patient?gender:above=mail"));
        Assert.Empty(ReadMessages("Condition?code=anything"));
    }

    // The first of the types has other codes than the type that the value is for.
    [Theory]
    [InlineData("Appointment?actor.status=suspended")]
    [InlineData("Communication?recipient.type=prov")]
    [InlineData("Observation?focus.status=final")]
    public void A_code_of_any_type_of_the_chain_is_known(string query) =>
        Assert.DoesNotContain(ReadMessages(query), m => m.Code == "unknown-code");

    [Fact]
    public void A_code_of_no_type_of_the_chain_is_unknown()
    {
        var message = One(ReadMessages("Appointment?actor.status=suspendd"), "unknown-code");
        Assert.Equal(["suspended"], message.Suggestions);
        Assert.Single(ReadMessages("Appointment?actor:Device.status=suspended"), m => m.Code == "unknown-code");
    }

    [Fact]
    public void Chain_target_unclear_rules()
    {
        // Named after one of its targets: Group and Patient both have identifier.
        Assert.Empty(ReadMessages("Observation?patient.identifier=x"));
        var many = One(ReadMessages("Observation?performer.identifier=x"), "chain-target-unclear");
        Assert.Equal(5, many.Suggestions.Count);
        Assert.All(many.Suggestions, s => Assert.StartsWith("performer:", s, StringComparison.Ordinal));
        Assert.Empty(ReadMessages("Observation?subject:Patient.name=x"));
        Assert.Single(ReadMessages("Patient?_has:Observation:patient:performer.name=x"), m => m.Code == "chain-target-unclear");
        Assert.Single(ReadMessages("Observation?subject.identifier=x"), m => m.Code == "chain-target-unclear");
    }

    // R149: only R5 describes a _has after a chain.
    [Theory]
    [InlineData("Observation?patient._has:Encounter:patient:status=planned")]
    [InlineData("Observation?subject:Patient._has:Encounter:patient:_has:Observation:encounter:code=x")]
    [InlineData("Patient?_has:Observation:patient:specimen.patient._has:Encounter:patient:status=planned")]
    [InlineData("Observation?patient._has:Encounter:patient:status=planned&patient._has:Encounter:patient:location.name=x&code=y")]
    public void Has_after_a_chain_is_a_warning_before_R5(string query)
    {
        foreach (var (version, name) in new[] { (FhirVersion.Stu3, "STU3"), (FhirVersion.R4, "R4") })
        {
            var message = Assert.Single(ReadMessages(query, version));
            Assert.Equal((Severity.Warning, "has-after-chain", 0, 0), (message.Severity, message.Code, message.Start, message.Length));
            Assert.Contains(name, message.Text, StringComparison.Ordinal);
        }

        Assert.Empty(ReadMessages(query, FhirVersion.R5));
    }

    [Theory]
    [InlineData("Patient?_has:Observation:patient:specimen.type=x")]
    [InlineData("Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=x&general-practitioner:Practitioner.name=y")]
    public void A_chain_after_a_has_is_no_warning(string query) =>
        Assert.DoesNotContain(ReadMessages(query), m => m.Code == "has-after-chain");

    [Fact]
    public void A_has_after_a_chain_must_refer_to_a_target_of_the_chain()
    {
        Assert.Single(ReadMessages("Observation?subject:Location._has:Encounter:patient:status=planned", FhirVersion.R5), m => m.Code == "no-link");
        Assert.Empty(ReadMessages("Observation?subject._has:Encounter:patient:status=planned", FhirVersion.R5));
        Assert.Single(ReadMessages("Observation?patient._has:Encounter:patient:status=banana", FhirVersion.R5), m => m.Code == "unknown-code");
    }

    [Fact]
    public void Not_shared_by_types()
    {
        Assert.Single(ReadMessages("?gender=male"), m => m.Code == "not-shared-by-types");
        Assert.Empty(ReadMessages("?_id=1&_lastUpdated=gt2020"));
        Assert.DoesNotContain(ReadMessages("?_type=Observation,Condition&subject.name=x"), m => m.Severity == Severity.Error);
        Assert.Single(ReadMessages("?_type=Observation,Patient&subject.name=x"), m => m.Code == "not-shared-by-types");
        Assert.DoesNotContain(ReadMessages("?_type=Patient,Practitioner&_has:Observation:performer:code=x"), m => m.Severity == Severity.Error);
    }

    [Fact]
    public void Prefix_and_literal_checks_on_built_requests()
    {
        Assert.Single(Validate(Request(new TypeScope("Patient"), [P("name", new OrderedValue(Prefix.Gt, "a"))])), m => m.Code == "prefix-not-allowed");
        Assert.Single(Validate(Request(new TypeScope("Patient"), [P("birthdate", new OrderedValue(null, "May"))])), m => m.Code == "bad-date");
        Assert.Single(Validate(Request(new TypeScope("RiskAssessment"), [P("probability", new OrderedValue(null, "x"))])), m => m.Code == "bad-number");
        Assert.Single(Validate(Request(new TypeScope("Observation"), [P("value-quantity", new QuantityValue(null, "x", null, null))])), m => m.Code == "bad-number");
        Assert.Single(Validate(Request(new TypeScope("Location"), [P("near", new NearValue("91", "0", null, null))])), m => m.Code == "bad-near");
        Assert.Single(
            Validate(Request(new TypeScope("Group"), [P("characteristic-value", new CompositeValue([new TokenValue(null, "a")]))])),
            m => m.Code == "bad-composite");
        Assert.Single(
            Validate(Request(new TypeScope("Observation"), [P("component-code-value-quantity",
                new CompositeValue([new TokenValue(null, "a"), new QuantityValue(null, "x", null, null)]))])),
            m => m.Code == "bad-number");
    }

    [Fact]
    public void Of_type_needs_an_identifier_and_R4()
    {
        Assert.Single(ReadMessages("Condition?code:of-type=a|b|c"), m => m.Code == "modifier-not-allowed");
        Assert.Single(ReadMessages("Patient?identifier:of-type=a|b|c", FhirVersion.Stu3), m => m.Code == "modifier-not-allowed");
    }

    [Fact]
    public void Positions_are_zero_and_messages_are_in_a_stable_order()
    {
        var request = Request(new TypeScope("Patient"), [P("gender", new TokenValue(null, "mail")), P("nmae", new TextValue("x"))]);
        var first = Validate(request);
        Assert.Equal(first.Select(m => m.Code), Validate(request).Select(m => m.Code));
        Assert.All(first, m => Assert.Equal((0, 0), (m.Start, m.Length)));
        Assert.Equal(["unknown-code", "unknown-parameter"], first.Select(m => m.Code));
    }

    [Fact]
    public void Raw_criteria_are_not_checked() =>
        Assert.Empty(Validate(Request(new TypeScope("Patient"), [new RawCriterion("nmae", "x")])));

    [Fact]
    public void Definitions_of_another_version_throw() =>
        Assert.Throws<ArgumentException>(() => RequestValidator.Validate(Request(new TypeScope("Patient"), version: FhirVersion.R5), R4));

    [Fact]
    public void Null_arguments_throw()
    {
        Assert.Throws<ArgumentNullException>(() => RequestValidator.Validate(null!, R4));
        Assert.Throws<ArgumentNullException>(() => RequestValidator.Validate(Request(new TypeScope("Patient")), null!));
    }

    [Fact]
    public void Each_message_says_which_criterion_and_part_it_is_about()
    {
        var request = Request(
            new TypeScope("Patient"),
            [
                new RawCriterion("x", "y"),
                P("nmae", new TextValue("Smith")),
                P("gender", new TokenValue(null, "mail")),
                P("gender", Modifier.Not, new TokenValue(null, "male"), new TokenValue(null, "female")),
            ],
            options: new ResultOptions { Count = -1 });
        var sources = RequestValidator.ValidateWithSources(request, R4);
        Assert.Equal(
            [
                ("unknown-parameter", new MessageSource(1, MessagePart.Name)),
                ("unknown-code", new MessageSource(2, MessagePart.Value)),
                ("not-with-list", new MessageSource(3, MessagePart.Whole)),
                ("bad-option-value", MessageSource.Whole),
            ],
            sources.Select(s => (s.Message.Code, s.Source)));
        Assert.Equal(sources.Select(s => (s.Message.Code, s.Message.Text)), Validate(request).Select(m => (m.Code, m.Text)));
        Assert.All(Validate(request), m => Assert.Equal((0, 0), (m.Start, m.Length)));
    }
    // R45: conditions that can never match.
    [Theory]
    [InlineData("Patient?gender=male&gender=female")]
    [InlineData("Patient?gender=male,female&gender=other")]
    [InlineData("Patient?active=true&active=false")]
    [InlineData("Patient?_id=1&_id=2")]
    [InlineData("Patient?organization=Organization/1&organization=Organization/2")]
    [InlineData("Observation?subject=1&subject=2")]
    [InlineData("ValueSet?name:exact=A&name:exact=B")]
    [InlineData("Patient?birthdate=lt1980&birthdate=gt1990")]
    [InlineData("Patient?birthdate=le1961-12-15&birthdate=gt2007-12-15")]
    [InlineData("Patient?birthdate=1980&birthdate=1990")]
    [InlineData("Patient?birthdate=1980&birthdate=gt1985")]
    [InlineData("Patient?death-date=lt1980-01-01&death-date=gt1990-01-01")]
    [InlineData("Encounter?length=gt10|http://unitsofmeasure.org|min&length=lt5|http://unitsofmeasure.org|min")]
    [InlineData("Encounter?length=gt10||min&length=lt5||min")]
    [InlineData("Encounter?length=ge10&length=le5")]

    // A8: through a chain whose every link cannot repeat, the conditions are about one resource.
    [InlineData("Encounter?patient.gender=male&patient.gender=female")]
    [InlineData("Observation?subject:Patient.gender=male&subject:Patient.gender=female")]
    [InlineData("Observation?encounter.patient.birthdate=lt1980&encounter.patient.birthdate=gt1990")]
    [InlineData("Observation?subject.gender=male&subject.gender=female")]
    public void A_condition_that_can_never_match_warns(string query)
    {
        var message = One(ReadMessages(query), "never-matches");
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.DoesNotContain(ReadMessages(query), m => m.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("Patient?gender=male&gender=male")]
    [InlineData("Patient?gender=male,female&gender=female")]
    [InlineData("Patient?gender:not=male&gender=female")]
    [InlineData("Patient?gender:not=male&gender:not=female")]
    [InlineData("Patient?gender=male&gender:missing=false")]
    [InlineData("Patient?language=fr&language=nl")]
    [InlineData("Observation?code=a&code=b")]
    [InlineData("Observation?code=http://loinc.org|1&code=http://snomed.info/sct|1")]
    [InlineData("Observation?code=http://loinc.org|&code=1")]
    [InlineData("Observation?subject=Patient/1&subject=2")]
    [InlineData("Observation?subject=Patient/1&subject=Group/1")]
    [InlineData("Patient?_has:Observation:patient:status=final&_has:Observation:patient:status=amended")]

    // A link that can repeat can lead to two resources, and another chain to another one.
    [InlineData("Patient?general-practitioner:Practitioner.gender=male&general-practitioner:Practitioner.gender=female")]
    [InlineData("Encounter?patient.gender=male&subject:Patient.gender=female")]
    [InlineData("Encounter?patient.gender=male&patient.gender=male")]
    [InlineData("Claim?encounter.patient.birthdate=lt1980&encounter.patient.birthdate=gt1990")]
    [InlineData("ValueSet?name=A&name=B")]
    [InlineData("ValueSet?name:exact=A&name=B")]
    [InlineData("Patient?family:exact=A&family:exact=B")]
    [InlineData("Patient?birthdate=ge1980&birthdate=le1980")]
    [InlineData("Patient?birthdate=gt1980&birthdate=lt1990")]
    [InlineData("Patient?birthdate=gt1980-06-10&birthdate=lt1980-06-15")]
    [InlineData("Patient?birthdate=lt1980-06-01&birthdate=gt1980-06-01")]
    [InlineData("Patient?birthdate=1980&birthdate=1980-06")]
    [InlineData("Patient?birthdate=ge2010-01-01&birthdate=le2011-12-31")]
    [InlineData("Patient?birthdate=gt1980,lt1950&birthdate=gt1990")]
    [InlineData("Patient?birthdate=ne1980&birthdate=1980")]
    [InlineData("Patient?birthdate=sa1990&birthdate=eb1980")]
    [InlineData("Observation?date=lt1980&date=gt1990")]
    [InlineData("Observation?value-quantity=gt10||mg&value-quantity=lt5||g")]
    [InlineData("Observation?value-quantity=gt10||mg&value-quantity=lt5")]
    [InlineData("Observation?value-quantity=gt5&value-quantity=lt10")]
    [InlineData("Observation?value-quantity=ge5&value-quantity=le5")]
    [InlineData("Observation?component-value-quantity=gt10&component-value-quantity=lt5")]
    [InlineData("RiskAssessment?probability=gt0.8&probability=lt0.2")]

    // A Range or SampledData can match both ends (R45: only when it is certain).
    [InlineData("Observation?value-quantity=gt10&value-quantity=lt5")]
    [InlineData("Observation?value-quantity=gt10||mg&value-quantity=lt5||mg")]
    [InlineData("Observation?value-quantity=ge10&value-quantity=le5")]
    [InlineData("Condition?onset-age=gt5||years&onset-age=lt3||years")]
    [InlineData("Condition?onset-age=gt5|http://unitsofmeasure.org|a&onset-age=lt3|http://unitsofmeasure.org|a")]
    public void A_condition_that_can_match_does_not_warn(string query) =>
        Assert.DoesNotContain(ReadMessages(query), m => m.Code == "never-matches");

    [Fact]
    public void Never_matches_through_a_chain_names_the_chain()
    {
        var message = One(ReadMessages("Encounter?patient.gender=male&patient.gender=female"), "never-matches");
        Assert.Contains("patient.gender", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("female", message.Text, StringComparison.Ordinal);
    }

    // A7: a count returns no resources, so an include brings in nothing.
    [Theory]
    [InlineData("Patient?_summary=count&_revinclude=Observation:patient")]
    [InlineData("Observation?_include=Observation:subject&_summary=count")]
    public void An_include_with_a_count_warns(string query) =>
        Assert.Equal(Severity.Warning, One(ReadMessages(query), "include-with-count").Severity);

    [Theory]
    [InlineData("Patient?_summary=count")]
    [InlineData("Patient?_summary=true&_revinclude=Observation:patient")]
    public void A_count_alone_has_no_include_warning(string query) =>
        Assert.DoesNotContain(ReadMessages(query), m => m.Code == "include-with-count");

    [Fact]
    public void Never_matches_is_about_the_second_criterion()
    {
        var request = Request(new TypeScope("Patient"), [P("gender", new TokenValue(null, "male")), P("gender", new TokenValue(null, "female"))]);
        var (message, source) = Assert.Single(RequestValidator.ValidateWithSources(request, R4));
        Assert.Equal("never-matches", message.Code);
        Assert.Equal(new MessageSource(1, MessagePart.Whole), source);
    }

    // R110: a search of all types in a compartment is in every version.
    [Theory]
    [InlineData(FhirVersion.Stu3), InlineData(FhirVersion.R4), InlineData(FhirVersion.R5)]
    public void All_types_in_a_compartment_is_in_every_version(FhirVersion version)
    {
        foreach (var query in new[] { "Patient/23/*", "Patient/23/*?_lastUpdated=gt2020" })
        {
            var (request, messages) = QueryReader.Read(query, FhirDefinitions.For(version));
            Assert.Equal(new CompartmentScope("Patient", "23", null), request!.Scope);
            Assert.Empty(messages);
        }
    }

    // R111: in a query, a difference between the types that FHIR allows is a warning, whatever their order.
    [Theory]
    [InlineData("?_type=Device,Immunization&manufacturer=acme", "?_type=Immunization,Device&manufacturer=acme", "not-shared-by-types")]
    [InlineData("?_type=Slot,GraphDefinition&start=2020", "?_type=GraphDefinition,Slot&start=2020", "not-shared-by-types")]
    [InlineData("?_type=Observation,Procedure&status=final", "?_type=Procedure,Observation&status=final", "cannot-match-on-type")]
    [InlineData("?_type=Observation,Condition&subject=Device/5", "?_type=Condition,Observation&subject=Device/5", "not-a-target")]
    public void A_difference_between_the_types_is_a_warning(string one, string other, string code)
    {
        var first = ReadMessages(one);
        var second = ReadMessages(other);
        Assert.DoesNotContain(first, m => m.Severity == Severity.Error);
        Assert.Equal(Severity.Warning, One(first, code).Severity);
        Assert.Equal(first.Select(m => (m.Code, m.Text)), second.Select(m => (m.Code, m.Text)));
    }

    [Fact]
    public void A_parameter_of_another_kind_is_passed_on_as_it_is()
    {
        var (request, _) = QueryReader.Read("?_type=Slot,GraphDefinition&start=2020", R4);
        Assert.Equal(new RawCriterion("start", "2020"), Assert.Single(request!.Criteria));
    }

    [Fact]
    public void A_built_request_with_a_parameter_of_another_kind_gets_a_warning()
    {
        var request = Request(new AllTypesScope(["Device", "Immunization"]), [P("manufacturer", new TextValue("acme"))]);
        Assert.Equal(Severity.Warning, One(Validate(request), "not-shared-by-types").Severity);
    }
}
