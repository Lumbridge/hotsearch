using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.Spec;

// Every example of the R4 search page (https://hl7.org/fhir/R4/search.html), section by section, and of the R4 _filter
// page (https://hl7.org/fhir/R4/search_filter.html). docs/r4-coverage.md says which test covers each section.
public class R4SearchPageTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4);
    private static readonly FhirDefinitions Definitions = FhirDefinitions.For(FhirVersion.R4);

    // One row for each example: the section, English that a person would type, and the query. The page form is the query
    // as the page prints it, when that is another way to write the same search (eq dropped, subject:Patient=23 as
    // subject=Patient/23, _count=0 as _summary=count, percent-encoded); else null. A template such as [parameter]=100 is
    // given on a parameter that has the type. An example that the page prints with a mistake is here in corrected form,
    // with a comment; PageMistakes has its original form.
    public static TheoryData<string, string, string, string?> Examples() => new()
    {
        // 3.1.1.2 Introduction: the three contexts of a search, and _format.
        { "3.1.1.2", "patients with name value", "Patient?name=value", null },
        { "3.1.1.2", "procedures in the record of patient 23", "Patient/23/Procedure", null },
        { "3.1.1.2", "everything with id 5", "?_id=5", null },
        { "3.1.1.2", "patients as JSON", "Patient?_format=json", null },

        // 3.1.1.3 Handling Errors: queries that are valid, though a server may find nothing.
        { "3.1.1.3", "observations with subject 101", "Observation?subject=101", null },
        { "3.1.1.3", "observations whose patient's identifier is http://example.com/fhir/identifier/mrn|123456", "Observation?patient.identifier=http://example.com/fhir/identifier/mrn|123456", null },
        { "3.1.1.3", "observations with code loinc|1234-1", "Observation?code=loinc|1234-1", null },

        // The page's Condition onset is not an R4 parameter: onset-date is.
        { "3.1.1.3", "conditions with onset date up to 1995", "Condition?onset-date=le1995", null },

        // 3.1.1.4.1 Parameters for all resources.
        { "3.1.1.4.1", "patients with id 23", "Patient?_id=23", null },
        { "3.1.1.4.1", "observations updated after 2010-10-01", "Observation?_lastUpdated=gt2010-10-01", null },
        { "3.1.1.4.1", "conditions tagged http://acme.org/codes|needs-review", "Condition?_tag=http://acme.org/codes|needs-review", null },
        { "3.1.1.4.1", "diagnostic reports conforming to http://hl7.org/fhir/StructureDefinition/lipid", "DiagnosticReport?_profile=http://hl7.org/fhir/StructureDefinition/lipid", null },
        { "3.1.1.4.1", "diagnostic reports conforming to Profile/lipid", "DiagnosticReport?_profile=Profile/lipid", null },

        // 3.1.1.4.4 Modifiers.
        { "3.1.1.4.4", "patients without a gender", "Patient?gender:missing=true", null },
        { "3.1.1.4.4", "patients with any gender", "Patient?gender:missing=false", null },
        { "3.1.1.4.4", "patients named exactly Bill", "Patient?name:exact=Bill", null },

        // 3.1.1.4.6 number: the templates on RiskAssessment probability, a number parameter.
        { "3.1.1.4.6", "risk assessments with probability 100", "RiskAssessment?probability=100", null },
        { "3.1.1.4.6", "risk assessments with probability 100.00", "RiskAssessment?probability=100.00", null },
        { "3.1.1.4.6", "risk assessments with probability 1e2", "RiskAssessment?probability=1e2", null },
        { "3.1.1.4.6", "risk assessments with probability under 100", "RiskAssessment?probability=lt100", null },
        { "3.1.1.4.6", "risk assessments with probability at most 100", "RiskAssessment?probability=le100", null },
        { "3.1.1.4.6", "risk assessments with probability over 100", "RiskAssessment?probability=gt100", null },
        { "3.1.1.4.6", "risk assessments with probability at least 100", "RiskAssessment?probability=ge100", null },
        { "3.1.1.4.6", "risk assessments with probability not 100", "RiskAssessment?probability=ne100", null },
        { "3.1.1.4.6", "risk assessments with probability over 0.8", "RiskAssessment?probability=gt0.8", null },
        { "3.1.1.4.6", "risk assessments with probability over 8e-1", "RiskAssessment?probability=gt8e-1", null },

        // ImmunizationRecommendation has no dose-number in R4; the number example is on RiskAssessment probability.
        { "3.1.1.4.6", "risk assessments with probability 2", "RiskAssessment?probability=2", null },

        // 3.1.1.4.7 date: the templates on Observation date, and the compartment example.
        { "3.1.1.4.7", "observations with date 2013-01-14", "Observation?date=2013-01-14", "Observation?date=eq2013-01-14" },
        { "3.1.1.4.7", "observations with date not 2013-01-14", "Observation?date=ne2013-01-14", null },
        { "3.1.1.4.7", "observations with date before 2013-01-14T10:00", "Observation?date=lt2013-01-14T10:00", null },
        { "3.1.1.4.7", "observations with date after 2013-01-14T10:00", "Observation?date=gt2013-01-14T10:00", null },
        { "3.1.1.4.7", "observations with date on or after 2013-03-14", "Observation?date=ge2013-03-14", null },
        { "3.1.1.4.7", "observations with date on or before 2013-03-14", "Observation?date=le2013-03-14", null },
        { "3.1.1.4.7", "observations with date starting after 2013-03-14", "Observation?date=sa2013-03-14", null },
        { "3.1.1.4.7", "observations with date ending before 2013-03-14", "Observation?date=eb2013-03-14", null },
        { "3.1.1.4.7", "observations with date about 2013-03-14", "Observation?date=ap2013-03-14", null },
        { "3.1.1.4.7", "procedures in the record of patient 23 with date between 2010-01-01 and 2011-12-31", "Patient/23/Procedure?date=ge2010-01-01&date=le2011-12-31", null },

        // 3.1.1.4.8 string.
        { "3.1.1.4.8", "patients with given name eve", "Patient?given=eve", null },
        { "3.1.1.4.8", "patients whose given name contains eve", "Patient?given:contains=eve", null },
        { "3.1.1.4.8", "patients with given name exactly Eve", "Patient?given:exact=Eve", null },

        // 3.1.1.4.9 uri.
        { "3.1.1.4.9", "value sets with url http://acme.org/fhir/ValueSet/123", "ValueSet?url=http://acme.org/fhir/ValueSet/123", null },
        { "3.1.1.4.9", "value sets with url under http://acme.org/fhir/", "ValueSet?url:below=http://acme.org/fhir/", null },
        { "3.1.1.4.9", "value sets with url above http://acme.org/fhir/ValueSet/123/_history/5", "ValueSet?url:above=http://acme.org/fhir/ValueSet/123/_history/5", null },
        { "3.1.1.4.9", "value sets with url urn:oid:1.2.3.4.5", "ValueSet?url=urn:oid:1.2.3.4.5", null },

        // 3.1.1.4.10 token.
        { "3.1.1.4.10", "patients with identifier http://acme.org/patient|2345", "Patient?identifier=http://acme.org/patient|2345", null },
        { "3.1.1.4.10", "patients with gender male", "Patient?gender=male", null },
        { "3.1.1.4.10", "patients whose gender is not male", "Patient?gender:not=male", null },
        { "3.1.1.4.10", "compositions with section 48765-2", "Composition?section=48765-2", null },
        { "3.1.1.4.10", "compositions whose section is not 48765-2", "Composition?section:not=48765-2", null },
        { "3.1.1.4.10", "active patients", "Patient?active=true", null },
        { "3.1.1.4.10", "conditions with code http://acme.org/conditions/codes|ha125", "Condition?code=http://acme.org/conditions/codes|ha125", null },
        { "3.1.1.4.10", "conditions with code ha125", "Condition?code=ha125", null },

        // The templates [parameter]=|[code] and [parameter]=[system]|.
        { "3.1.1.4.10", "conditions with code ha125 with no system", "Condition?code=|ha125", null },
        { "3.1.1.4.10", "conditions with code http://acme.org/conditions/codes|", "Condition?code=http://acme.org/conditions/codes|", null },
        { "3.1.1.4.10", "conditions with code text headache", "Condition?code:text=headache", null },
        { "3.1.1.4.10", "conditions with code in value set http://snomed.info/sct?fhir_vs=isa/126851005", "Condition?code:in=http://snomed.info/sct?fhir_vs=isa/126851005", "Condition?code:in=http%3A%2F%2Fsnomed.info%2Fsct%3Ffhir_vs%3Disa%2F126851005" },
        { "3.1.1.4.10", "conditions with code under 126851005", "Condition?code:below=126851005", null },
        { "3.1.1.4.10", "conditions with code in value set http://acme.org/fhir/ValueSet/cardiac-conditions", "Condition?code:in=http://acme.org/fhir/ValueSet/cardiac-conditions", null },

        // The page prints :otype; the modifier is :of-type.
        { "3.1.1.4.10", "patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203|MR 446053", "Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053", null },

        // 3.1.1.4.10.1 Searching Mime Types.
        { "3.1.1.4.10.1", "document references with content type text/xml", "DocumentReference?contenttype=text/xml", null },
        { "3.1.1.4.10.1", "document references with content type under text/xml", "DocumentReference?contenttype:below=text/xml", null },

        // 3.1.1.4.11 quantity.
        { "3.1.1.4.11", "observations with value 5.4 UCUM mg", "Observation?value-quantity=5.4|http://unitsofmeasure.org|mg", null },
        { "3.1.1.4.11", "observations with value 5.40e-3 UCUM g", "Observation?value-quantity=5.40e-3|http://unitsofmeasure.org|g", null },
        { "3.1.1.4.11", "observations with value 5.4 mg", "Observation?value-quantity=5.4||mg", null },
        { "3.1.1.4.11", "observations with value 5.4", "Observation?value-quantity=5.4", null },
        { "3.1.1.4.11", "observations with value at most 5.4 UCUM mg", "Observation?value-quantity=le5.4|http://unitsofmeasure.org|mg", null },
        { "3.1.1.4.11", "observations with value about 5.4 UCUM mg", "Observation?value-quantity=ap5.4|http://unitsofmeasure.org|mg", null },

        // 3.1.1.4.12 reference.
        { "3.1.1.4.12", "observations with subject Patient/123", "Observation?subject=Patient/123", null },
        { "3.1.1.4.12", "observations with subject http://example.org/fhir/Patient/123", "Observation?subject=http://example.org/fhir/Patient/123", null },
        { "3.1.1.4.12", "observations with subject Patient/23", "Observation?subject=Patient/23", "Observation?subject:Patient=23" },
        { "3.1.1.4.12", "observations with subject reference identifier http://acme.org/fhir/identifier/mrn|123456", "Observation?subject:identifier=http://acme.org/fhir/identifier/mrn|123456", null },

        // 3.1.1.4.13 References and Versions. The page prints {base] and http:http://; and R4 Observation has no
        // definition parameter, so the example is on PlanDefinition definition, a canonical reference.
        { "3.1.1.4.13", "plan definitions with definition under http://acme.com/some-profile", "PlanDefinition?definition:below=http://acme.com/some-profile", null },
        { "3.1.1.4.13", "plan definitions with definition under http://acme.com/some-profile|1", "PlanDefinition?definition:below=http://acme.com/some-profile|1", null },

        // 3.1.1.4.14 Searching Hierarchies. R4 MedicationAdministration has no encounter parameter: context is the encounter.
        { "3.1.1.4.14", "procedures with location under 42", "Procedure?location:below=42", null },
        { "3.1.1.4.14", "medication administrations with context above 21", "MedicationAdministration?context:above=21", null },

        // 3.1.1.4.15 Chained parameters.
        { "3.1.1.4.15", "diagnostic reports whose subject's name is peter", "DiagnosticReport?subject.name=peter", null },
        { "3.1.1.4.15", "diagnostic reports whose subject is a patient named peter", "DiagnosticReport?subject:Patient.name=peter", null },
        { "3.1.1.4.15", "patients with a GP named Joe and with a GP whose address state is MN", "Patient?general-practitioner.name=Joe&general-practitioner.address-state=MN", null },

        // 3.1.1.4.16 Reverse Chaining. AuditEvent has no user parameter in R4: agent is the user.
        { "3.1.1.4.16", "patients with an observation with code 1234-5", "Patient?_has:Observation:patient:code=1234-5", null },
        { "3.1.1.4.16", "patients with an observation with code 123 or 456", "Patient?_has:Observation:patient:code=123,456", null },
        { "3.1.1.4.16", "patients with an observation with code 123 and an observation with code 456", "Patient?_has:Observation:patient:code=123&_has:Observation:patient:code=456", null },
        { "3.1.1.4.16", "patients with an observation with an audit event via entity with agent MyUserId", "Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=MyUserId", null },

        // 3.1.1.4.17 Composite Search Parameters. English cannot say Group characteristic-value=gender$mixed,owner$Eve:
        // Explain gives it with raw (Cli/CommandLineTests).
        { "3.1.1.4.17", "patients with language FR and language NL", "Patient?language=FR&language=NL", null },
        { "3.1.1.4.17", "patients with language FR or NL", "Patient?language=FR,NL", null },
        { "3.1.1.4.17", "conditions with code text this or \"that\"", "Condition?code:text=this,that", null },
        { "3.1.1.4.17", "patients with language FR or NL and language EN", "Patient?language=FR,NL&language=EN", null },
        { "3.1.1.4.17", "diagnostic reports with a result with code LOINC 2823-3 and value over 5.4 UCUM mmol/L", "DiagnosticReport?result.code-value-quantity=http://loinc.org|2823-3$gt5.4|http://unitsofmeasure.org|mmol/L", null },
        { "3.1.1.4.17", "observations with component code LOINC 8480-6 and component value under 60", "Observation?component-code-value-quantity=http://loinc.org|8480-6$lt60", null },
        { "3.1.1.4.17", "groups with characteristic gender and value mixed", "Group?characteristic-value=gender$mixed", null },
        { "3.1.1.4.17", "questionnaires with context type focus and context SNOMED 408934002", "Questionnaire?context-type-value=focus$http://snomed.info/sct|408934002", null },

        // 3.1.1.4.18 Handling Missing Data.
        { "3.1.1.4.18", "allergies with clinical status http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical|active", "AllergyIntolerance?clinical-status=http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical|active", null },
        { "3.1.1.4.18", "allergies without a clinical status", "AllergyIntolerance?clinical-status:missing=true", null },
        { "3.1.1.4.18", "allergies with clinical status http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical|active and without a clinical status", "AllergyIntolerance?clinical-status=http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical|active&clinical-status:missing=true", null },

        // 3.1.1.4.19 Escaping Search Parameters. The page gives 124%2CValueSet/125 as the other form of 124,125: the
        // ValueSet/ in it is a mistake, so the page form here is 124%2C125. Its last form uses wrong percent codes (%58
        // for ":"), so the page form of the \, example is the right encoding of the same query.
        { "3.1.1.4.19", "observations with code \"a\" or \"b\"", "Observation?code=a,b", null },
        { "3.1.1.4.19", "observations with code \"a,b\"", "Observation?code=a\\,b", null },
        { "3.1.1.4.19", "value sets with url http://acme.org/fhir/ValueSet/123 or http://acme.org/fhir/ValueSet/124 or 125", "ValueSet?url=http://acme.org/fhir/ValueSet/123,http://acme.org/fhir/ValueSet/124,125", "ValueSet?url=http://acme.org/fhir/ValueSet/123,http://acme.org/fhir/ValueSet/124%2C125" },
        { "3.1.1.4.19", "value sets with url http://acme.org/fhir/ValueSet/123 or \"http://acme.org/fhir/ValueSet/124,125\"", "ValueSet?url=http://acme.org/fhir/ValueSet/123,http://acme.org/fhir/ValueSet/124\\,125", "ValueSet?url=http%3A%2F%2Facme.org%2Ffhir%2FValueSet%2F123%2Chttp%3A%2F%2Facme.org%2Ffhir%2FValueSet%2F124%5C%2C125" },

        // 3.1.1.4.20 Text Search Parameters.
        { "3.1.1.4.20", "conditions with narrative mentioning \"(bone OR liver) and metastases\"", "Condition?_text=(bone OR liver) and metastases", null },

        // 3.1.1.4.21 Special Parameters: near on Location (_filter is 3.1.1.4.23). The page has no example of near; this
        // one is made up.
        { "3.1.1.4.21", "locations within 10 km of 52.48,-1.89", "Location?near=52.48|-1.89|10|km", null },

        // 3.1.1.4.22 Searching by list.
        { "3.1.1.4.22", "patients in list 42", "Patient?_list=42", null },
        { "3.1.1.4.22", "patients in list 42 with gender female", "Patient?_list=42&gender=female", null },
        { "3.1.1.4.22", "allergies for patient 42 in the current allergies list", "AllergyIntolerance?patient=42&_list=$current-allergies", null },

        // 3.1.1.4.23 Advanced filtering.
        { "3.1.1.4.23", "observations with code LOINC 1234-5 for a subject named peter", "Observation?code=http://loinc.org|1234-5&subject.name=peter", null },
        { "3.1.1.4.23", "observations matching filter (code eq http://loinc.org|1234-5 and subject.name co \"peter\")", "Observation?_filter=code eq http://loinc.org|1234-5 and subject.name co \"peter\"", null },

        // 3.1.1.4.24 Specifying the type of Resource.
        { "3.1.1.4.24", "observations and conditions", "?_type=Observation,Condition", null },

        // 3.1.1.5.1 Sorting.
        { "3.1.1.5.1", "observations sorted by status, then date descending, then category", "Observation?_sort=status,-date,category", null },
        { "3.1.1.5.1", "patients by relevance", "Patient?_sort=_score", null },

        // 3.1.1.5.2 Total number of matching resources.
        { "3.1.1.5.2", "observations without a total", "Observation?_total=none", null },
        { "3.1.1.5.2", "observations with an estimated total", "Observation?_total=estimate", null },
        { "3.1.1.5.2", "observations with an exact total", "Observation?_total=accurate", null },

        // 3.1.1.5.3 Page Count.
        { "3.1.1.5.3", "observations, 10 per page", "Observation?_count=10", null },
        { "3.1.1.5.3", "how many observations", "Observation?_summary=count", "Observation?_count=0" },
        { "3.1.1.5.3", "observations newest first, 1 per page", "Observation?_sort=-date&_count=1", null },

        // 3.1.1.5.4 Including other resources in result. R4 MedicationRequest has no performer parameter
        // (intended-performer), and R4 Observation no related-target (has-member).
        { "3.1.1.5.4", "medication requests including the patient", "MedicationRequest?_include=MedicationRequest:patient", null },
        { "3.1.1.5.4", "medication requests including their provenances via target", "MedicationRequest?_revinclude=Provenance:target", null },
        { "3.1.1.5.4", "medication dispenses including the prescription, then including its intended performer", "MedicationDispense?_include=MedicationDispense:prescription&_include:iterate=MedicationRequest:intended-performer", null },
        { "3.1.1.5.4", "observations including the has member", "Observation?_include=Observation:has-member", null },
        { "3.1.1.5.4", "observations including the has member repeatedly", "Observation?_include:iterate=Observation:has-member", null },
        { "3.1.1.5.4", "observations including everything they refer to", "Observation?_include=Observation:*", null },

        // 3.1.1.5.5 Contained Resources. English cannot say _contained=false: Explain gives it with raw (Cli/CommandLineTests).
        { "3.1.1.5.5", "medication requests with a medication with ingredient code abc", "MedicationRequest?medication.ingredient-code=abc", null },
        { "3.1.1.5.5", "medications with ingredient code abc", "Medication?ingredient-code=abc", null },
        { "3.1.1.5.5", "medications, only contained resources", "Medication?_contained=true", null },
        { "3.1.1.5.5", "medications including contained resources", "Medication?_contained=both", null },
        { "3.1.1.5.5", "medication requests including contained resources, returning the container", "MedicationRequest?_contained=both&_containedType=container", null },
        { "3.1.1.5.5", "medications including contained resources, returning the contained resources", "Medication?_contained=both&_containedType=contained", null },

        // 3.1.1.5.8 Summary. English cannot say _summary=false: Explain gives it with raw (Cli/CommandLineTests).
        { "3.1.1.5.8", "value sets, summary only", "ValueSet?_summary=true", null },
        { "3.1.1.5.8", "value sets, narrative only", "ValueSet?_summary=text", null },
        { "3.1.1.5.8", "value sets without narrative", "ValueSet?_summary=data", null },
        { "3.1.1.5.8", "how many value sets", "ValueSet?_summary=count", null },

        // 3.1.1.5.9 Elements.
        { "3.1.1.5.9", "patients, only identifier, active and link", "Patient?_elements=identifier,active,link", null },

        // 3.1.1.6 Server Conformance: the query of the self link.
        { "3.1.1.6", "patients named peter", "Patient?name=peter", null },

        // 3.1.1.7 Advanced Search.
        { "3.1.1.7", "patients using query name", "Patient?_query=name", null },

        // 3.1.3.1 of the _filter page: its examples, in English.
        { "filter 3.1.3.1", "patients matching filter (name co \"pet\")", "Patient?_filter=name co \"pet\"", null },
        { "filter 3.1.3.1", "patients matching filter (given eq \"peter\" and birthdate ge 2014-10-10)", "Patient?_filter=given eq \"peter\" and birthdate ge 2014-10-10", null },
        { "filter 3.1.3.1", "observations matching filter (code eq http://loinc.org|1234-5)", "Observation?_filter=code eq http://loinc.org|1234-5", null },
        { "filter 3.1.3.1", "observations matching filter (subject.name co \"pet\")", "Observation?_filter=subject.name co \"pet\"", null },
        { "filter 3.1.3.1", "observations matching filter (related[type eq \"has-component\"].target pr true)", "Observation?_filter=related[type eq \"has-component\"].target pr true", null },
        { "filter 3.1.3.1", "observations matching filter (related[type eq has-component].target re Observation/4)", "Observation?_filter=related[type eq has-component].target re Observation/4", null },
        { "filter 3.1.3.3", "observations matching filter (related[type eq has-component].target re url)", "Observation?_filter=related[type eq has-component].target re url", null },
    };

    [Theory]
    [MemberData(nameof(Examples))]
    public void Page_examples_translate_read_and_write_back(string section, string english, string query, string? pageForm)
    {
        // The query reads with no error, and is written back the same.
        var (read, readMessages) = QueryReader.Read(query, Definitions);
        Assert.True(read is not null, $"{section}: {query} does not read");
        Assert.DoesNotContain(readMessages, m => m.Severity == Severity.Error);
        Assert.Equal(query, QueryWriter.Write(read).Readable);

        // The encoded form, and the form with GET [base]/, read as the same search.
        Assert.Equal(read, QueryReader.Read(QueryWriter.Write(read).Encoded, Definitions).Request);
        Assert.Equal(read, QueryReader.Read("GET [base]/" + query, Definitions).Request);

        // The page's own form of the query is the same search.
        if (pageForm is not null)
        {
            var (page, pageMessages) = QueryReader.Read(pageForm, Definitions);
            Assert.DoesNotContain(pageMessages, m => m.Severity == Severity.Error);
            Assert.Equal(read, page);
        }

        // The English gives the query.
        var translation = R4.Translate(english);
        Assert.True(
            translation.Outcome == Outcome.Success,
            $"{section}: {english}: {translation.Outcome} {string.Join("; ", translation.Messages.Select(m => m.Code + " " + m.Text))}");
        Assert.Equal(query, translation.Query!.Readable);
        Assert.Equal(read, translation.Request);
    }

    // The way back: the query is explained, and its English gives an equal request. No example needs raw.
    [Theory]
    [MemberData(nameof(Examples))]
    public void Page_examples_explain_and_translate_back(string section, string english, string query, string? pageForm)
    {
        _ = (english, pageForm);
        var explained = R4.Explain(query);
        Assert.True(explained.English is not null, $"{section}: {query} has no English");
        var back = R4.Translate(explained.English);
        Assert.True(back.Outcome == Outcome.Success, $"{section}: {query}: {explained.English}: {back.Outcome}");
        Assert.Equal(explained.Request, back.Request);
        Assert.DoesNotContain("raw \"", explained.English, StringComparison.Ordinal);
    }

    // Examples whose query Hotsearch reads and writes back, but that no English gives without raw.
    [Theory]
    [InlineData("3.1.1.4.17", "Group?characteristic-value=gender$mixed,owner$Eve")] // "or" between two pairs gives _filter.
    [InlineData("3.1.1.5.5", "Medication?_contained=false")] // The default: say nothing.
    [InlineData("3.1.1.5.8", "ValueSet?_summary=false")] // The default: say nothing.
    public void Page_examples_with_no_English_read_and_write_back(string section, string query)
    {
        var (read, messages) = QueryReader.Read(query, Definitions);
        Assert.True(read is not null, $"{section}: {query} does not read");
        Assert.Empty(messages);
        Assert.Equal(query, QueryWriter.Write(read).Readable);
    }

    // What the page gives as an error, and what Hotsearch says.
    [Theory]
    [InlineData("3.1.1.3", "Condition?onset-date:text=1995", MessageCodes.ModifierNotAllowed)] // The page: onset:text.
    [InlineData("3.1.1.3", "Condition?onset-date=23%20May%202009", MessageCodes.BadDate)] // The page: onset.
    [InlineData("3.1.1.4.1", "Patient/23", MessageCodes.NotASearch)] // A read, not a search.
    public void Page_errors_are_errors(string section, string query, string code)
    {
        var (_, messages) = QueryReader.Read(query, Definitions);
        Assert.True(
            messages.Any(m => m.Code == code && m.Severity == Severity.Error),
            $"{section}: {query}: {string.Join("; ", messages.Select(m => m.Code))}");
    }

    // The examples that the page prints with a mistake, as printed: each is a warning or an error.
    [Theory]
    [InlineData("3.1.1.3", "Condition?onset=le1995", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.3", "Condition?onset:text=1995", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.3", "Condition?onset=23%20May%202009", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.4.6", "ImmunizationRecommendation?dose-number=2", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.4.10", "Patient?identifier:otype=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053", MessageCodes.UnknownModifier)]
    [InlineData("3.1.1.4.13", "GET {base]/Observation?definition:below=http:http://acme.com/some-profile", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.4.14", "MedicationAdministration?encounter:above=21", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.4.16", "Patient?_has:Observation:patient:_has:AuditEvent:entity:user=MyUserId", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.5.4", "MedicationDispense?_include=MedicationDispense:prescription&_include:iterate=MedicationRequest:performer", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.5.4", "Observation?_include=Observation:related-target", MessageCodes.UnknownParameter)]
    [InlineData("3.1.1.5.4", "Observation?_include:iterate=Observation:related-target", MessageCodes.UnknownParameter)]
    public void Page_mistakes_as_printed_give_a_message(string section, string query, string code)
    {
        var (_, messages) = QueryReader.Read(query, Definitions);
        Assert.True(messages.Any(m => m.Code == code), $"{section}: {query}: {string.Join("; ", messages.Select(m => m.Code))}");
    }

    // The point of an example that a message makes.
    [Theory]
    [InlineData("diagnostic reports whose subject's name is peter", MessageCodes.ChainTargetUnclear)] // 3.1.1.4.15
    [InlineData("patients whose gender is not male", MessageCodes.NotIncludesMissing)] // 3.1.1.4.10
    [InlineData("allergies with clinical status http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical|active and without a clinical status", MessageCodes.MissingWithValue)] // 3.1.1.4.18
    [InlineData("observations matching filter (code eq http://loinc.org|1234-5 and subject.name co \"peter\")", MessageCodes.FilterSupport)] // 3.1.1.4.23
    public void Page_examples_give_their_message(string english, string code) =>
        Assert.Contains(R4.Translate(english).Messages, m => m.Code == code);

    // 3.1.1.4.15: the page's point that two chains can match two practitioners. Said of one GP, Hotsearch warns.
    [Fact]
    public void Two_chains_said_of_one_record_warn()
    {
        var result = R4.Translate("patients whose GP's name is Joe and whose GP's address state is MN");
        Assert.Equal("Patient?general-practitioner.name=Joe&general-practitioner.address-state=MN", result.Query!.Readable);
        Assert.Contains(result.Messages, m => m.Code == MessageCodes.MayMatchDifferentRecords);
    }
}
