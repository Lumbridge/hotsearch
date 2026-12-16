using System.Text.Json;
using HotSearch.Definitions;
using HotSearch.Query;
using HotSearch.Servers;

namespace HotSearch.Tests.Servers;

public class ServerProfileTests
{
    // A small hand-written statement: Patient with name only.
    private const string PatientNameOnly = """
        {
          "resourceType": "CapabilityStatement",
          "status": "active",
          "kind": "instance",
          "fhirVersion": "4.0.1",
          "format": ["json"],
          "rest": [
            {
              "mode": "server",
              "resource": [
                { "type": "Patient", "searchParam": [ { "name": "name", "type": "string" } ] }
              ]
            }
          ]
        }
        """;

    private static readonly ServerProfile Statement = ServerProfile.FromCapabilityStatement(PatientNameOnly);

    private static SearchRequest Read(string query, FhirVersion version = FhirVersion.R4)
    {
        var (request, messages) = QueryReader.Read(query, FhirDefinitions.For(version));
        Assert.NotNull(request);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
        return request;
    }

    // A request that may have criteria the reader could not read.
    private static SearchRequest ReadAny(string query, FhirVersion version = FhirVersion.R4)
    {
        var (request, _) = QueryReader.Read(query, FhirDefinitions.For(version));
        Assert.NotNull(request);
        return request;
    }

    private static ServerProfile FromRest(string rest) => ServerProfile.FromCapabilityStatement(
        $$"""{ "resourceType": "CapabilityStatement", "rest": [ {{rest}} ] }""");

    private static IReadOnlyList<Message> Google(string query, FhirVersion version = FhirVersion.R4, bool asPost = false) =>
        ServerProfile.GoogleCloudHealthcare(version).Check(Read(query, version), asPost);

    private static Message One(IReadOnlyList<Message> messages, string code, Severity severity)
    {
        var message = Assert.Single(messages);
        Assert.Equal(code, message.Code);
        Assert.Equal(severity, message.Severity);
        return message;
    }

    // The brief's cases.
    [Fact]
    public void Listed_parameter_gives_nothing() => Assert.Empty(Statement.Check(Read("Patient?name=x")));

    [Fact]
    public void Unlisted_parameter_is_a_warning()
    {
        var message = One(Statement.Check(Read("Patient?gender=male")), MessageCodes.ServerParameter, Severity.Warning);
        Assert.Contains("gender", message.Text, StringComparison.Ordinal);
        Assert.Contains("Patient", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Unlisted_resource_is_a_warning()
    {
        var message = One(Statement.Check(Read("Observation?code=x")), MessageCodes.ServerResource, Severity.Warning);
        Assert.Contains("Observation", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Modifier_is_not_stated() =>
        One(Statement.Check(Read("Patient?name:exact=x")), MessageCodes.ServerNotStated, Severity.Note);

    [Fact]
    public void Codes_are_the_message_code_constants()
    {
        Assert.Equal("server-resource", MessageCodes.ServerResource);
        Assert.Equal("server-parameter", MessageCodes.ServerParameter);
        Assert.Equal("server-include", MessageCodes.ServerInclude);
        Assert.Equal("server-not-stated", MessageCodes.ServerNotStated);
        Assert.Equal("server-unsupported", MessageCodes.ServerUnsupported);
    }

    // R67: text that is not a capability statement throws, without the text in the message.
    [Theory]
    [InlineData("not json Zyxwv")]
    [InlineData("{ \"resourceType\": \"Zyxwv\" ")]
    [InlineData("[\"Zyxwv\"]")]
    [InlineData("\"Zyxwv\"")]
    [InlineData("{ \"resourceType\": \"Patient\", \"id\": \"Zyxwv\" }")]
    [InlineData("{ \"resourceType\": \"CapabilityStatement\", \"id\": \"Zyxwv\" }")]
    [InlineData("{ \"resourceType\": \"CapabilityStatement\", \"id\": \"Zyxwv\", \"rest\": [] }")]
    [InlineData("{ \"resourceType\": \"CapabilityStatement\", \"id\": \"Zyxwv\", \"rest\": [ { \"mode\": \"client\" } ] }")]
    [InlineData("{ \"resourceType\": \"CapabilityStatement\", \"id\": \"Zyxwv\", \"rest\": [ { \"resource\": [] } ] }")]
    [InlineData("{ \"resourceType\": \"CapabilityStatement\", \"id\": \"Zyxwv\", \"rest\": { \"mode\": \"server\" } }")]
    [InlineData("")]
    public void Not_a_capability_statement_throws(string json)
    {
        var e = Assert.Throws<ArgumentException>(() => ServerProfile.FromCapabilityStatement(json));
        Assert.DoesNotContain("Zyxwv", e.Message, StringComparison.Ordinal);
        Assert.Null(e.InnerException);
    }

    [Fact]
    public void Null_throws()
    {
        Assert.Throws<ArgumentNullException>(() => ServerProfile.FromCapabilityStatement(null!));
        Assert.Throws<ArgumentNullException>(() => Statement.Check(null!));
        Assert.Throws<ArgumentNullException>(() => Statement.With(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServerProfile.GoogleCloudHealthcare((FhirVersion)99));
    }

    [Fact]
    public void Missing_resources_are_not_stated()
    {
        var profile = FromRest("""{ "mode": "server" }""");
        One(profile.Check(Read("Patient?name=x")), MessageCodes.ServerNotStated, Severity.Note);
    }

    [Fact]
    public void Missing_search_parameters_are_not_stated()
    {
        var profile = FromRest("""{ "mode": "server", "resource": [ { "type": "Patient" } ] }""");
        var message = One(profile.Check(Read("Patient?name=x&gender=male")), MessageCodes.ServerNotStated, Severity.Note);
        Assert.Contains("Patient", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrong_kinds_inside_a_statement_are_not_stated()
    {
        var profile = FromRest("""{ "mode": "server", "resource": [ 5, { "type": 7 }, { "type": "Patient", "searchParam": "x" } ] }""");
        One(profile.Check(Read("Patient?name=x")), MessageCodes.ServerNotStated, Severity.Note);
    }

    [Fact]
    public void The_server_entry_is_used_when_there_is_also_a_client_entry()
    {
        var profile = FromRest("""
            { "mode": "client", "resource": [ { "type": "Observation", "searchParam": [ { "name": "code" } ] } ] },
            { "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" } ] } ] }
            """);
        Assert.Empty(profile.Check(Read("Patient?name=x")));
        One(profile.Check(Read("Observation?code=x")), MessageCodes.ServerResource, Severity.Warning);
    }

    // R68: what is checked.
    [Fact]
    public void System_level_parameter_is_listed_for_every_type()
    {
        var profile = FromRest("""
            { "mode": "server", "searchParam": [ { "name": "_id" } ],
              "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" } ] } ] }
            """);
        Assert.Empty(profile.Check(Read("Patient?_id=1&name=x")));
        Assert.Empty(profile.Check(Read("?_id=1")));
        One(profile.Check(Read("?_type=Patient&_lastUpdated=2020")), MessageCodes.ServerParameter, Severity.Warning);
    }

    [Fact]
    public void Each_type_of_a_type_list_is_checked()
    {
        var messages = Statement.Check(Read("?_type=Patient,Observation&_id=1"));
        Assert.Equal(
            [MessageCodes.ServerResource, MessageCodes.ServerParameter],
            messages.Select(m => m.Code));
        Assert.Contains("Observation", messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("_id", messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Compartment_type_is_checked()
    {
        // The statement has no compartment list, so each compartment search also has that note (R134).
        Assert.Equal(
            [MessageCodes.ServerNotStated, MessageCodes.ServerResource],
            Statement.Check(Read("Patient/23/Observation?code=x")).Select(m => m.Code));
        One(Statement.Check(Read("Patient/23/Patient?name=x")), MessageCodes.ServerNotStated, Severity.Note);
    }

    private const string Includes = """
        { "mode": "server", "resource": [
          { "type": "Patient", "searchParam": [ { "name": "name" } ],
            "searchInclude": [ "Patient:organization" ], "searchRevInclude": [ "Encounter:patient" ] },
          { "type": "Observation", "searchParam": [ { "name": "code" } ] },
          { "type": "Encounter", "searchParam": [ { "name": "status" } ], "searchInclude": [ "*" ] } ] }
        """;

    [Theory]
    [InlineData("Patient?_include=Patient:organization")]
    [InlineData("Patient?_revinclude=Encounter:patient")]
    [InlineData("Encounter?_include=Encounter:subject")]
    [InlineData("Encounter?_include=Encounter:*")]
    public void Listed_include_gives_nothing(string query) => Assert.Empty(FromRest(Includes).Check(Read(query)));

    [Theory]
    [InlineData("Patient?_include=Patient:general-practitioner", "general-practitioner")]
    [InlineData("Patient?_include=Patient:*", "*")]
    [InlineData("Patient?_revinclude=Observation:subject", "Observation:subject")]
    public void Unlisted_include_is_a_warning(string query, string named)
    {
        var message = One(FromRest(Includes).Check(Read(query)), MessageCodes.ServerInclude, Severity.Warning);
        Assert.Contains(named, message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Observation?_include=Observation:subject")]
    [InlineData("Observation?_revinclude=Provenance:target")]
    [InlineData("Encounter?_revinclude=Observation:encounter")]
    public void Include_with_no_list_is_not_stated(string query) =>
        One(FromRest(Includes).Check(Read(query)), MessageCodes.ServerNotStated, Severity.Note);

    [Fact]
    public void Include_with_a_target_type_matches_the_list_without_one() =>
        Assert.Empty(FromRest(Includes).Check(Read("Patient?_include=Patient:organization:Organization")));

    [Theory]
    [InlineData("Patient?name:exact=x&name:contains=y")]
    [InlineData("Patient?name=x&_sort=name&_elements=name&_summary=data")]
    [InlineData("Patient?name=x&_include:iterate=Patient:organization&_revinclude:iterate=Encounter:patient")]
    public void Each_kind_is_noted_once(string query)
    {
        var profile = FromRest("""
            { "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" } ],
              "searchInclude": [ "Patient:organization" ], "searchRevInclude": [ "Encounter:patient" ] } ] }
            """);
        One(profile.Check(Read(query)), MessageCodes.ServerNotStated, Severity.Note);
    }

    [Fact]
    public void Each_kind_has_its_own_note()
    {
        var profile = FromRest("""
            { "mode": "server", "resource": [ { "type": "Observation", "searchParam": [
              { "name": "code" }, { "name": "date" }, { "name": "subject" }, { "name": "derived-from" } ] } ] }
            """);
        var messages = profile.Check(Read(
            "Observation?code:text=x&date=gt2020&subject.name=y&_has:Observation:derived-from:code=z&_sort=date"));
        Assert.All(messages, m => Assert.Equal(MessageCodes.ServerNotStated, m.Code));
        Assert.All(messages, m => Assert.Equal(Severity.Note, m.Severity));

        // modifiers, prefixes, chains, _has, result parameters.
        Assert.Equal(5, messages.Count);
        Assert.Equal(5, messages.Select(m => m.Text).Distinct().Count());
    }

    // R149: a _has after a chain. The statement lists patient, and is not used past a chain.
    [Fact]
    public void A_has_after_a_chain_is_checked_by_its_first_parameter()
    {
        var listed = FromRest("""{ "mode": "server", "resource": [ { "type": "Observation", "searchParam": [ { "name": "patient" } ] } ] }""");
        var messages = listed.Check(Read("Observation?patient._has:Encounter:patient:status=planned"));
        Assert.Equal(
            [(MessageCodes.ServerNotStated, Severity.Note), (MessageCodes.ServerNotStated, Severity.Note)], messages.Select(m => (m.Code, m.Severity)));
        Assert.Equal(messages, listed.Check(new SearchRequest(
            FhirVersion.R4, new TypeScope("Observation"), [new RawCriterion("patient._has:Encounter:patient:status", "planned")], [], new ResultOptions())));

        var other = FromRest("""{ "mode": "server", "resource": [ { "type": "Observation", "searchParam": [ { "name": "code" } ] } ] }""");
        var missing = Assert.Single(other.Check(Read("Observation?patient._has:Encounter:patient:status=planned")), m => m.Code == MessageCodes.ServerParameter);
        Assert.Contains("patient", missing.Text, StringComparison.Ordinal);
    }

    // R102: a statement lists composites like any other parameter.
    [Fact]
    public void Unlisted_composite_is_a_warning()
    {
        var profile = FromRest("""{ "mode": "server", "resource": [ { "type": "Observation", "searchParam": [ { "name": "code" } ] } ] }""");
        var message = One(profile.Check(Read("Observation?code-value-quantity=a$5")), MessageCodes.ServerParameter, Severity.Warning);
        Assert.Contains("code-value-quantity", message.Text, StringComparison.Ordinal);
    }

    // A result option that the reader could not read is still not a search parameter.
    [Theory]
    [InlineData("Patient?name=x&_count=Zyxwv")]
    [InlineData("Patient?name=x&_count=1&_count=2")]
    [InlineData("Patient?name=x&_include:bad=Patient:organization")]
    [InlineData("Patient?name=x&_include=Zyxwv")]
    [InlineData("Patient?name=x&_format=json&_format=json")]
    public void Raw_count_format_pretty_and_include_are_not_parameters(string query)
    {
        var request = ReadAny(query);
        Assert.Contains(request.Criteria, c => c is RawCriterion);
        Assert.DoesNotContain(Statement.Check(request), m => m.Code == MessageCodes.ServerParameter);
    }

    [Fact]
    public void Unknown_type_names_are_not_in_messages()
    {
        var messages = Statement.Check(ReadAny("?_type=Patient,Zyxwv&_id=1"));
        Assert.NotEmpty(messages);
        Assert.All(messages, m => Assert.DoesNotContain("Zyxwv", m.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void Raw_parameter_is_checked_like_a_readable_one()
    {
        var request = new SearchRequest(
            FhirVersion.R4, new TypeScope("Patient"), [new RawCriterion("gender", "Zyxwv"), new RawCriterion("name:exact", "Zyxwv")], [], new ResultOptions());
        Assert.Equal(
            [(MessageCodes.ServerParameter, Severity.Warning), (MessageCodes.ServerNotStated, Severity.Note)],
            Statement.Check(request).Select(m => (m.Code, m.Severity)));
    }

    // The tests can derive from it; callers cannot.
    private sealed record OtherCriterion : Criterion
    {
        internal override void IsClosed()
        {
        }
    }

    [Fact]
    public void A_criterion_of_an_unknown_kind_is_not_skipped()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new OtherCriterion()], [], new ResultOptions());
        Assert.Throws<ArgumentException>(() => Statement.Check(request));
        Assert.Throws<ArgumentException>(() => ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(request));
    }

    [Theory]
    [InlineData("")]
    [InlineData(":")]
    [InlineData(".")]
    [InlineData("::")]
    [InlineData("_has")]
    [InlineData("_has:")]
    [InlineData("_has:Observation")]
    [InlineData("_has:::")]
    [InlineData("_has:Zyxwv:patient:code")]
    [InlineData("_has:Location:x:near")]
    [InlineData("a..b")]
    [InlineData(":exact")]
    [InlineData("near:")]
    [InlineData("subject:Location.")]
    [InlineData("subject:.near")]
    [InlineData("_count:x")]
    public void Odd_raw_names_never_throw(string name)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var request = new SearchRequest(version, new TypeScope("Location"), [new RawCriterion(name, "Zyxwv")], [], new ResultOptions());
            var messages = Statement.With(ServerProfile.GoogleCloudHealthcare(version)).Check(request);
            Assert.All(messages, m => Assert.DoesNotContain("Zyxwv", m.Text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Listed_composite_and_result_parameter_give_nothing()
    {
        var profile = FromRest("""
            { "mode": "server", "searchParam": [ { "name": "_sort" } ],
              "resource": [ { "type": "Observation", "searchParam": [ { "name": "code-value-quantity" } ] } ] }
            """);
        Assert.Empty(profile.Check(Read("Observation?code-value-quantity=a$5&_sort=code-value-quantity")));
    }

    [Fact]
    public void Count_format_and_pretty_give_nothing() =>
        Assert.Empty(Statement.Check(Read("Patient?name=x&_count=10&_format=json&_pretty=true")));

    [Fact]
    public void Chain_checks_the_first_parameter_on_the_type_searched()
    {
        var messages = Statement.Check(Read("Patient?general-practitioner:Practitioner.name=x"));
        Assert.Equal(
            [(MessageCodes.ServerParameter, Severity.Warning), (MessageCodes.ServerNotStated, Severity.Note)],
            messages.Select(m => (m.Code, m.Severity)));
        Assert.Contains("general-practitioner", messages[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(messages, m => m.Code == MessageCodes.ServerResource);
    }

    [Fact]
    public void Has_checks_the_parameter_on_the_other_type()
    {
        var profile = FromRest("""
            { "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" } ] },
              { "type": "Observation", "searchParam": [ { "name": "code" } ] } ] }
            """);
        var messages = profile.Check(Read("Patient?_has:Observation:patient:code=x"));
        Assert.Equal(
            [(MessageCodes.ServerParameter, Severity.Warning), (MessageCodes.ServerNotStated, Severity.Note)],
            messages.Select(m => (m.Code, m.Severity)));
        Assert.Contains("patient", messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("Observation", messages[0].Text, StringComparison.Ordinal);

        var other = Statement.Check(Read("Patient?_has:Observation:patient:code=x"));
        Assert.Equal([MessageCodes.ServerResource, MessageCodes.ServerNotStated], other.Select(m => m.Code));
    }

    // R69: messages.
    [Fact]
    public void Messages_are_about_the_whole_request_have_no_value_and_no_suggestions()
    {
        var messages = Statement.Check(Read("Observation?code=Zyxwv&subject.name=Zyxwv"))
            .Concat(Statement.Check(Read("Patient?gender=male&family=Zyxwv&name:exact=Zyxwv&birthdate=gt1999-01-01")))
            .Concat(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(Read("Patient?_content=Zyxwv and Qwvx&_filter=name eq Zyxwv&_query=Zyxwv")))
            .ToList();
        Assert.NotEmpty(messages);
        Assert.All(messages, m =>
        {
            Assert.Equal(0, m.Start);
            Assert.Equal(0, m.Length);
            Assert.Empty(m.Suggestions);
            Assert.DoesNotContain("Zyxwv", m.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Qwvx", m.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Equal_messages_appear_once() =>
        One(Statement.Check(Read("Patient?gender=male&gender=female")), MessageCodes.ServerParameter, Severity.Warning);

    [Fact]
    public void Messages_are_in_the_order_of_the_request()
    {
        var messages = Statement.Check(Read("Patient?gender=male&name:exact=x&birthdate=2000&_revinclude=Encounter:patient"));
        Assert.Equal(4, messages.Count);
        Assert.Contains("gender", messages[0].Text, StringComparison.Ordinal);
        Assert.Equal(MessageCodes.ServerNotStated, messages[1].Code);
        Assert.Contains("birthdate", messages[2].Text, StringComparison.Ordinal);
        Assert.Equal(MessageCodes.ServerNotStated, messages[3].Code);
    }

    // R70: With.
    [Fact]
    public void With_gives_the_messages_of_both_once_each()
    {
        var gender = FromRest("""{ "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "gender" } ] } ] }""");
        var both = Statement.With(gender);

        var name = One(both.Check(Read("Patient?gender=male")), MessageCodes.ServerParameter, Severity.Warning);
        Assert.Contains("gender", name.Text, StringComparison.Ordinal);
        One(both.Check(Read("Patient?name=x")), MessageCodes.ServerParameter, Severity.Warning);
        One(both.Check(Read("Observation?code=x")), MessageCodes.ServerResource, Severity.Warning);
        Assert.Equal(2, both.Check(Read("Patient?name=x&gender=male")).Count);
    }

    [Fact]
    public void With_passes_only_what_both_allow()
    {
        var wide = FromRest("""{ "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" }, { "name": "_filter" } ] } ] }""");
        Assert.Empty(wide.With(Statement).Check(Read("Patient?name=x")));
        One(wide.Check(Read("Patient?_filter=name eq x")), MessageCodes.ServerNotStated, Severity.Note);

        var combined = wide.With(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4));
        Assert.Equal(
            [MessageCodes.ServerNotStated, MessageCodes.ServerUnsupported],
            combined.Check(Read("Patient?_filter=name eq x")).Select(m => m.Code).Order(StringComparer.Ordinal));
        Assert.Empty(combined.Check(Read("Patient?name=x")));
    }

    [Fact]
    public void With_keeps_the_order_of_the_request()
    {
        var google = ServerProfile.GoogleCloudHealthcare(FhirVersion.R4);
        var messages = google.With(Statement).Check(Read("Patient?gender=male&_query=x&_format=xml"));
        Assert.Equal(
            [MessageCodes.ServerParameter, MessageCodes.ServerUnsupported, MessageCodes.ServerParameter, MessageCodes.ServerUnsupported],
            messages.Select(m => m.Code));
    }

    // R71: the Google profile. One case for each item in the design's list, in R4.
    [Theory]
    [InlineData("Patient?_filter=name eq x")]
    [InlineData("Patient?_query=x")]
    [InlineData("Patient?_list=42")]
    [InlineData("Observation?subject:identifier=http://acme.org/mrn|123")]
    [InlineData("Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053")]
    [InlineData("Patient?_contained=true")]
    [InlineData("Patient?_containedType=contained")]
    [InlineData("Patient?_summary=count")]
    [InlineData("Patient?_summary=true")]
    [InlineData("Location?near=-83.694810|42.256500|11.20|km")]
    [InlineData("Patient?_revinclude=Encounter:*")]
    [InlineData("Patient?_format=xml")]
    [InlineData("Patient?_format=application/fhir+xml")]
    [InlineData("CodeSystem?context-type-value=focus$x")]
    [InlineData("?_type=Patient&gender=male")]
    [InlineData("Observation?_sort=subject")]
    [InlineData("ValueSet?_sort=url")]
    public void Google_r4_limits_of_the_design(string query) =>
        One(Google(query), MessageCodes.ServerUnsupported, Severity.Warning);

    [Fact]
    public void Google_rejects_a_form_body() =>
        One(Google("Patient?name=x", asPost: true), MessageCodes.ServerUnsupported, Severity.Warning);

    [Theory]
    [InlineData("Patient?name=x")]
    [InlineData("Patient?_revinclude=Encounter:patient")]
    [InlineData("Observation?code-value-quantity=http://loinc.org|11557-6$6.2")]
    [InlineData("DocumentReference?relationship=DocumentReference/1$replaces")]
    [InlineData("?_type=Patient,Observation&_id=1")]
    [InlineData("Observation?_sort=status,-date,value-quantity,code,_lastUpdated")]
    [InlineData("Patient?_include=Patient:*&_count=1000&_format=json&_summary=data")]
    [InlineData("Patient?_content=cancer -metastases")]
    [InlineData("?_type=Patient&_content=cancer")]
    [InlineData("?_type=Patient&_has:Observation:patient:code=x")]
    [InlineData("Observation?subject:Patient.name=x&_has:Provenance:target:agent=y")]
    [InlineData("Observation?patient._has:Encounter:patient:status=planned")]
    public void Google_r4_allows(string query) => Assert.Empty(Google(query));

    // Limits that the conformance page adds to the design's list.
    [Theory]
    [InlineData("Patient?phonetic=smith")]
    [InlineData("Group?characteristic-value=gender$mixed")]
    [InlineData("Bundle?composition=Composition/1")]
    [InlineData("Bundle?composition.title=x")]
    [InlineData("ActivityDefinition?depends-on=http://example.org/Library/1")]
    [InlineData("Patient?_content=(bone or liver)")]
    [InlineData("Patient?_content=bone AND liver")]
    [InlineData("Patient?_count=1001")]
    [InlineData("?_content=cancer")]
    [InlineData("Observation?subject:Location.near=1|2|3|km")]
    [InlineData("Observation?patient._has:Patient:link:phonetic=smith")]
    public void Google_r4_limits_from_the_pages(string query) =>
        One(Google(query), MessageCodes.ServerUnsupported, Severity.Warning);

    [Fact]
    public void Google_messages_name_the_parameter()
    {
        Assert.Contains("_filter", One(Google("Patient?_filter=name eq x"), MessageCodes.ServerUnsupported, Severity.Warning).Text, StringComparison.Ordinal);
        Assert.Contains("near", One(Google("Location?near=1|2|3|km"), MessageCodes.ServerUnsupported, Severity.Warning).Text, StringComparison.Ordinal);
        Assert.Contains("identifier", One(Google("Observation?subject:identifier=a|1"), MessageCodes.ServerUnsupported, Severity.Warning).Text, StringComparison.Ordinal);
    }

    // _filter: checked by its name, as the raw one was, and never quoted.
    private const string WithFilter = """{ "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" }, { "name": "gender" }, { "name": "_filter" } ] } ] }""";

    [Fact]
    public void Statement_that_lists_filter_gives_one_note_about_what_is_inside()
    {
        var statement = FromRest(WithFilter);
        var note = One(statement.Check(Read("Patient?_filter=name eq Zyxwv and gender eq male&_filter=name co Qwvx")), MessageCodes.ServerNotStated, Severity.Note);
        Assert.Contains("_filter", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Zyxwv", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Qwvx", note.Text, StringComparison.Ordinal);
        Assert.IsType<FilterCriterion>(Read("Patient?_filter=name eq x").Criteria[0]);

        var system = FromRest("""{ "mode": "server", "searchParam": [ { "name": "_filter" } ], "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" } ] } ] }""");
        One(system.Check(Read("Patient?_filter=name eq x")), MessageCodes.ServerNotStated, Severity.Note);
    }

    [Fact]
    public void Statement_that_does_not_list_filter_gives_server_parameter()
    {
        var message = One(Statement.Check(Read("Patient?_filter=name eq Zyxwv")), MessageCodes.ServerParameter, Severity.Warning);
        Assert.Contains("_filter", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Zyxwv", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Filter_next_to_other_parameters()
    {
        var statement = FromRest(WithFilter);
        Assert.Equal(
            [MessageCodes.ServerParameter, MessageCodes.ServerNotStated],
            statement.Check(Read("Patient?birthdate=2000&_filter=name eq Zyxwv&name=x&gender=male")).Select(m => m.Code));

        var google = Google("Patient?name=x&_filter=name eq Zyxwv&_query=Qwvx&gender=male");
        Assert.Equal(2, google.Count);
        Assert.All(google, m => Assert.Equal(MessageCodes.ServerUnsupported, m.Code));
        Assert.Contains("_filter", google[0].Text, StringComparison.Ordinal);
        Assert.All(google, m => Assert.DoesNotContain("Zyxwv", m.Text, StringComparison.Ordinal));

        var both = Statement.With(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4)).Check(Read("Patient?_filter=name eq Zyxwv&name=x"));
        Assert.Equal([MessageCodes.ServerParameter, MessageCodes.ServerUnsupported], both.Select(m => m.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Google_filter_is_checked_by_name()
    {
        var request = new SearchRequest(
            FhirVersion.R4, new TypeScope("Patient"), [new RawCriterion("_filter", "name eq x")], [], new ResultOptions());
        One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
    }

    [Fact]
    public void Google_gives_one_message_for_each_limit()
    {
        var messages = Google("Patient?_query=a&_list=1&_list=2&_format=xml&_summary=count", asPost: true);
        Assert.Equal(5, messages.Count);
        Assert.Equal(5, messages.Select(m => m.Text).Distinct().Count());
    }

    // STU3 and R5 come from their own sections of the conformance page.
    [Theory]
    [InlineData("Patient?_filter=name eq x")]
    [InlineData("Patient?_query=x")]
    [InlineData("Patient?_list=42")]
    [InlineData("Patient?_contained=true")]
    [InlineData("Patient?_summary=count")]
    [InlineData("Location?near=42.256500:-83.694810")]
    [InlineData("Location?near-distance=11.20|http://unitsofmeasure.org|km")]
    [InlineData("Sequence?coordinate=1$lt45$gt10")]
    [InlineData("Patient?_revinclude=Encounter:*")]
    [InlineData("Patient?_format=xml")]
    [InlineData("Observation?_sort=subject")]
    [InlineData("Patient?phonetic=smith")]
    public void Google_stu3_limits(string query) =>
        One(Google(query, FhirVersion.Stu3), MessageCodes.ServerUnsupported, Severity.Warning);

    [Theory]
    [InlineData("?_type=Patient&gender=male")]
    [InlineData("Observation?related=Observation/1$has-member")]
    [InlineData("ActivityDefinition?depends-on=Library/1")]
    [InlineData("Patient?name=x&_revinclude=Encounter:patient")]
    public void Google_stu3_has_no_r4_only_limits(string query) => Assert.Empty(Google(query, FhirVersion.Stu3));

    [Theory]
    [InlineData("Patient?_filter=name eq x")]
    [InlineData("Patient?_language=en")]
    [InlineData("Patient?_in=Group/1")]
    [InlineData("Observation?code:text=headache")]
    [InlineData("Observation?code:code-text=headache")]
    [InlineData("Observation?subject:identifier=a|1")]
    [InlineData("Observation?subject:not-in=http://example.org/vs")]
    [InlineData("ValueSet?url:contains=example")]
    [InlineData("Observation?subject:below=Patient/1")]
    [InlineData("Location?contains=1|2")]
    [InlineData("DocumentReference?relationship=a$b")]
    [InlineData("Observation?value-canonical=http://example.org/a")]
    [InlineData("QuestionnaireResponse?item-subject=true")]
    public void Google_r5_limits(string query) =>
        One(Google(query, FhirVersion.R5), MessageCodes.ServerUnsupported, Severity.Warning);

    [Theory]
    [InlineData("Observation?code:text=headache")]
    [InlineData("Observation?subject:below=Patient/1")]
    public void Google_r4_has_no_r5_only_limits(string query) => Assert.Empty(Google(query));

    [Fact]
    public void Google_profile_is_for_one_version() =>
        Assert.Throws<ArgumentException>(() => ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(Read("Patient?name=x", FhirVersion.R5)));

    [Fact]
    public void Google_data_file_has_its_sources_and_the_date_read()
    {
        using var stream = typeof(ServerProfile).Assembly.GetManifestResourceStream("HotSearch.Servers.Data.google-cloud-healthcare.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var sources = document.RootElement.GetProperty("sources").EnumerateObject().ToList();
        Assert.NotEmpty(sources);
        Assert.All(sources, s =>
        {
            Assert.Matches("^https://(docs\\.)?cloud\\.google\\.com/healthcare-api/docs/", s.Value.GetProperty("url").GetString());
            Assert.Equal("2026-12-15", s.Value.GetProperty("read").GetString());
        });

        var versions = document.RootElement.GetProperty("versions");
        foreach (var version in (string[])["STU3", "R4", "R5"])
        {
            var limits = versions.GetProperty(version).GetProperty("limits").EnumerateArray().ToList();
            Assert.NotEmpty(limits);
            Assert.All(limits, l => Assert.Contains(sources, s => s.Name == l.GetProperty("source").GetString()));
        }
    }

    // Fix round 1. The advanced search page, "Text search": _text and _content take no :contains or :exact, and
    // _content no :missing. Every version (R97).
    [Theory]
    [InlineData("Patient?_text:exact=x")]
    [InlineData("Patient?_text:contains=x")]
    [InlineData("Patient?_content:missing=true")]
    [InlineData("Patient?_content:contains=x")]
    [InlineData("Patient?_content:exact=x")]
    public void Google_text_modifiers(string query)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            // R5 makes _text and _content special, which takes no modifier, so the reader also reports an error.
            var message = One(ServerProfile.GoogleCloudHealthcare(version).Check(ReadAny(query, version)), MessageCodes.ServerUnsupported, Severity.Warning);
            Assert.Contains(query[(query.IndexOf('?', StringComparison.Ordinal) + 1)..query.IndexOf('=', StringComparison.Ordinal)], message.Text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Patient?_text=x&_content=y&name:exact=x&name:contains=y")]
    public void Google_other_text_modifiers_are_allowed(string query)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            Assert.Empty(Google(query, version));
        }
    }

    // R103: in R5, :above and :below on token, uri and reference.
    [Theory]
    [InlineData("Observation?code:above=http://snomed.info/sct|3738000")]
    [InlineData("Observation?code:below=http://snomed.info/sct|235862008")]
    [InlineData("ValueSet?url:below=http://acme.org/fhir/")]
    [InlineData("ValueSet?url:above=http://acme.org/fhir/ValueSet/123")]
    [InlineData("Observation?subject:above=Patient/1")]
    public void Google_r5_above_and_below(string query)
    {
        One(Google(query, FhirVersion.R5), MessageCodes.ServerUnsupported, Severity.Warning);
        Assert.Empty(Google(query));
    }

    // A criterion that the reader could not read is still sent, so it is checked like the readable form.
    [Theory]
    [InlineData("Location?near=Zyxwv", FhirVersion.R4, "near")]
    [InlineData("Group?characteristic-value=Zyxwv", FhirVersion.R4, "characteristic-value")]
    [InlineData("Patient?identifier:of-type=Zyxwv", FhirVersion.R4, "of-type")]
    [InlineData("Location?near-distance=Zyxwv", FhirVersion.Stu3, "near-distance")]
    [InlineData("Observation?subject:Location.near=Zyxwv", FhirVersion.R4, "near")]
    public void Google_raw_criteria(string query, FhirVersion version, string named)
    {
        var request = ReadAny(query, version);
        Assert.IsType<RawCriterion>(Assert.Single(request.Criteria));
        var message = One(ServerProfile.GoogleCloudHealthcare(version).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
        Assert.Contains(named, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Zyxwv", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("near:bogus")]
    [InlineData("near.x")]
    public void Google_raw_names_that_cannot_be_read_are_split(string name)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Location"), [new RawCriterion(name, "Zyxwv")], [], new ResultOptions());
        var message = One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
        Assert.Contains("near", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("_contained")]
    [InlineData("_containedType")]
    public void Google_raw_result_options(string name)
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new RawCriterion(name, "Zyxwv")], [], new ResultOptions());
        One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
    }

    // part-servers2, R128: Google's search methods do not support compartment searches.
    [Theory]
    [InlineData("Patient/23/Observation?code=x")]
    [InlineData("Patient/23/Observation")]
    [InlineData("Patient/23/Observation?code=x&_list=1&_format=xml")]
    public void Google_compartment_search(string query)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var messages = Google(query, version);
            var message = messages[0];
            Assert.Equal(MessageCodes.ServerUnsupported, message.Code);
            Assert.Contains("compartment", message.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("23", message.Text, StringComparison.Ordinal);
            Assert.Single(messages, m => m.Text.Contains("compartment", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("Patient/23/*")]
    [InlineData("Patient/23/*?_content=cancer")]
    public void Google_compartment_search_of_all_types_gives_one_warning(string query) =>
        One(Google(query, FhirVersion.R5), MessageCodes.ServerUnsupported, Severity.Warning);

    [Theory]
    [InlineData("everything in the record of patient 23", FhirVersion.R5)]
    [InlineData("observations in the record of patient 23", FhirVersion.R4)]
    [InlineData("observations in the record of patient 23", FhirVersion.Stu3)]
    public void Google_compartment_search_from_english(string text, FhirVersion version)
    {
        var translation = new SearchTranslator(version, new TranslatorOptions { Clock = FixedClock.Default }).Translate(text);
        Assert.Equal(Outcome.Success, translation.Outcome);
        Assert.IsType<CompartmentScope>(translation.Request!.Scope);
        var message = One(ServerProfile.GoogleCloudHealthcare(version).Check(translation.Request), MessageCodes.ServerUnsupported, Severity.Warning);
        Assert.DoesNotContain("23", message.Text, StringComparison.Ordinal);
    }

    // R129: the version of a statement.
    private static ServerProfile Versioned(string fhirVersion) => ServerProfile.FromCapabilityStatement(
        $$"""
        { "resourceType": "CapabilityStatement", "fhirVersion": "{{fhirVersion}}",
          "rest": [ { "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" } ] } ] } ] }
        """);

    // R129 and R152: every version in HL7's list (https://hl7.org/fhir/package-list.json) is known. The message is
    // compared whole, so that R4 does not pass for R4B.
    [Theory]
    [InlineData("4.0.1", FhirVersion.R5, "4.0 (R4)")]
    [InlineData("4.0.0", FhirVersion.Stu3, "4.0 (R4)")]
    [InlineData("3.0.2", FhirVersion.R4, "3.0 (STU3)")]
    [InlineData("5.0.0", FhirVersion.R4, "5.0 (R5)")]
    [InlineData("4.3.0", FhirVersion.R4, "4.3 (R4B)")]
    [InlineData("4.3.0", FhirVersion.R5, "4.3 (R4B)")]
    [InlineData("4.3.0-snapshot1", FhirVersion.R4, "4.3 (R4B, a draft)")]
    [InlineData("4.1.0", FhirVersion.R4, "4.1 (R4B, a draft)")]
    [InlineData("5.0.0-snapshot1", FhirVersion.R4, "5.0 (R5, a draft)")]
    [InlineData("5.0.0-draft-final", FhirVersion.Stu3, "5.0 (R5, a draft)")]
    [InlineData("4.6.0", FhirVersion.R4, "4.6 (R5, a draft)")]
    [InlineData("4.2.0", FhirVersion.R4, "4.2 (R5, a draft)")]
    [InlineData("3.5.0", FhirVersion.Stu3, "3.5 (R4, a draft)")]
    [InlineData("3.5a.0", FhirVersion.Stu3, "3.5a (R4, a draft)")]
    [InlineData("3.3.0", FhirVersion.R5, "3.3 (R4, a draft)")]
    [InlineData("3.2.0", FhirVersion.Stu3, "3.2 (R4, a draft)")]
    [InlineData("4.0.1-Zyxwv", FhirVersion.R5, "4.0 (R4, a draft)")]
    [InlineData("1.0.2", FhirVersion.R4, "1.0 (DSTU2)")]
    [InlineData("1.0.0", FhirVersion.R4, "1.0 (DSTU2, a draft)")]
    [InlineData("0.5.0", FhirVersion.R4, "0.5 (DSTU2, a draft)")]
    [InlineData("0.4.0", FhirVersion.R4, "0.4 (DSTU2, a draft)")]
    [InlineData("1.8.0", FhirVersion.R4, "1.8 (STU3, a draft)")]
    [InlineData("1.6.0", FhirVersion.R4, "1.6 (STU3, a draft)")]
    [InlineData("1.4.0", FhirVersion.R4, "1.4 (STU3, a draft)")]
    [InlineData("1.2.0", FhirVersion.R4, "1.2 (STU3, a draft)")]
    [InlineData("1.1.0", FhirVersion.R4, "1.1 (STU3, a draft)")]
    [InlineData("6.0.0-ballot1", FhirVersion.R5, "6.0 (R6, a draft)")]
    [InlineData("6.0.0-snapshot1", FhirVersion.R5, "6.0 (R6, a draft)")]
    [InlineData("6.0.0", FhirVersion.R5, "6.0 (R6, a draft)")]
    [InlineData("0.0.82", FhirVersion.R4, "0.0 (DSTU1)")]
    [InlineData("0.11", FhirVersion.R4, "0.11 (DSTU1, a draft)")]
    [InlineData("0.06", FhirVersion.R4, "0.06 (DSTU1, a draft)")]
    [InlineData("0.05", FhirVersion.R4, "0.05 (DSTU1, a draft)")]
    [InlineData("0.01", FhirVersion.R4, "0.01 (a version before DSTU1, a draft)")]
    [InlineData("0.00", FhirVersion.R4, "0.00 (a version before DSTU1, a draft)")]
    public void Statement_for_another_version_warns(string fhirVersion, FhirVersion version, string statement)
    {
        var request = version switch { FhirVersion.Stu3 => "STU3", FhirVersion.R4 => "R4", _ => "R5" };
        var message = One(Versioned(fhirVersion).Check(Read("Patient?name=x", version)), MessageCodes.ServerVersion, Severity.Warning);
        Assert.Equal(
            $"The server's capability statement is for FHIR {statement}, but the request is {request}. What it lists may not match {request}.",
            message.Text);
        Assert.Equal(0, message.Start);
    }

    [Theory]
    [InlineData("4.0.1", FhirVersion.R4)]
    [InlineData("4.0", FhirVersion.R4)]
    [InlineData("3.0.1", FhirVersion.Stu3)]
    [InlineData("5.0.0", FhirVersion.R5)]
    [InlineData("5.0.0-ballot", FhirVersion.R5)]
    [InlineData("4.6.0", FhirVersion.R5)]
    [InlineData("3.3.0", FhirVersion.R4)]
    [InlineData("3.5a.0", FhirVersion.R4)]
    [InlineData("1.8.0", FhirVersion.Stu3)]
    [InlineData("9.9.9", FhirVersion.R4)]
    [InlineData("7.0.0", FhirVersion.R4)]
    [InlineData("3.5b.0", FhirVersion.R4)]
    [InlineData("0.07", FhirVersion.R4)]
    [InlineData("current", FhirVersion.R4)]
    [InlineData("4", FhirVersion.R5)]
    [InlineData("", FhirVersion.R5)]
    [InlineData("R4", FhirVersion.R5)]
    [InlineData("four Zyxwv", FhirVersion.R5)]
    [InlineData(" 4.0.1", FhirVersion.R5)]
    [InlineData("4.0.1.7", FhirVersion.R5)]
    [InlineData("04.0.1", FhirVersion.R5)]
    [InlineData("4.00.1", FhirVersion.R5)]
    public void Statement_of_the_same_or_an_unknown_version_gives_nothing(string fhirVersion, FhirVersion version) =>
        Assert.Empty(Versioned(fhirVersion).Check(Read("Patient?name=x", version)));

    [Theory]
    [InlineData("""{ "resourceType": "CapabilityStatement", "rest": [ { "mode": "server" } ] }""")]
    [InlineData("""{ "resourceType": "CapabilityStatement", "fhirVersion": 4.0, "rest": [ { "mode": "server" } ] }""")]
    [InlineData("""{ "resourceType": "CapabilityStatement", "fhirVersion": null, "rest": [ { "mode": "server" } ] }""")]
    public void Statement_with_no_version_text_gives_no_version_warning(string json) =>
        Assert.DoesNotContain(ServerProfile.FromCapabilityStatement(json).Check(Read("Patient?name=x", FhirVersion.R5)), m => m.Code == MessageCodes.ServerVersion);

    [Fact]
    public void Version_warning_comes_first_once()
    {
        var messages = Versioned("4.0.1").Check(Read("Observation?code=x&value-quantity=gt5", FhirVersion.R5));
        Assert.Equal(MessageCodes.ServerVersion, messages[0].Code);
        Assert.Single(messages, m => m.Code == MessageCodes.ServerVersion);
        Assert.True(messages.Count > 1);
    }

    [Fact]
    public void With_gives_each_statement_its_version_warning()
    {
        var both = Versioned("3.0.2").With(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4)).With(Versioned("4.3.0"));
        var messages = both.Check(Read("Patient?gender=male&_format=xml"));
        Assert.Equal(MessageCodes.ServerVersion, messages[0].Code);
        Assert.Equal(MessageCodes.ServerVersion, messages[1].Code);
        Assert.Contains("STU3", messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("R4B", messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(2, messages.Count(m => m.Code == MessageCodes.ServerVersion));
    }

    [Fact]
    public void Version_code_constant() => Assert.Equal("server-version", MessageCodes.ServerVersion);

    // The regression of round 2: a raw chain on a special parameter.
    [Theory]
    [InlineData("Patient?_query.x=y", "_query")]
    [InlineData("Patient?_filter.x=y", "_filter")]
    [InlineData("Patient?_list.x=y", "_list")]
    public void Google_raw_chain_on_a_special_parameter(string query, string named)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var request = ReadAny(query, version);
            Assert.IsType<RawCriterion>(Assert.Single(request.Criteria));
            var message = One(ServerProfile.GoogleCloudHealthcare(version).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
            Assert.Contains(named, message.Text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("_query.x")]
    [InlineData("_filter:x")]
    [InlineData("_list.x.y")]
    [InlineData("_in.x")]
    public void Google_raw_special_names_with_more_after_them(string name)
    {
        var request = new SearchRequest(FhirVersion.R5, new TypeScope("Patient"), [new RawCriterion(name, "Zyxwv")], [], new ResultOptions());
        One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R5).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
    }

    // Scopes that English now reaches (Task 11).
    [Theory]
    [InlineData("patients and practitioners named Smith", MessageCodes.ServerUnsupported)]
    [InlineData("observations and conditions for patient 23", MessageCodes.ServerUnsupported)]
    [InlineData("patients in list 42", MessageCodes.ServerUnsupported)]
    [InlineData("locations within 10 km of 52.48,-1.89", MessageCodes.ServerUnsupported)]
    [InlineData("patients using query X with a=1", MessageCodes.ServerUnsupported)]
    [InlineData("everything mentioning cancer", MessageCodes.ServerUnsupported)]
    public void Google_english_scopes(string text, string code)
    {
        var translation = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default }).Translate(text);
        Assert.Equal(Outcome.Success, translation.Outcome);
        One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(translation.Request!), code, Severity.Warning);
    }

    [Theory]
    [InlineData("patients from source X")]
    [InlineData("everything tagged X")]
    [InlineData("everything with id 5")]
    [InlineData("patients and practitioners updated since 2020")]
    public void Google_english_scopes_with_common_parameters(string text)
    {
        var translation = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default }).Translate(text);
        Assert.Equal(Outcome.Success, translation.Outcome);
        Assert.Empty(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(translation.Request!));
    }

    [Fact]
    public void Statement_checks_each_type_of_an_english_type_list()
    {
        var profile = FromRest("""
            { "mode": "server", "searchParam": [ { "name": "_tag" } ], "resource": [
              { "type": "Patient", "searchParam": [ { "name": "name" } ] },
              { "type": "Practitioner", "searchParam": [ { "name": "family" } ] } ] }
            """);
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });
        var message = One(profile.Check(translator.Translate("patients and practitioners named Smith").Request!), MessageCodes.ServerParameter, Severity.Warning);
        Assert.Contains("Practitioner", message.Text, StringComparison.Ordinal);
        Assert.Empty(profile.Check(translator.Translate("patients and practitioners tagged X").Request!));
        Assert.Empty(profile.Check(translator.Translate("everything tagged X").Request!));
    }

    // Additions, R134: compartments in a statement, by the official URL of the compartment definition.
    private static ServerProfile WithCompartments(string compartments) => FromRest(
        $$"""
        { "mode": "server", "compartment": {{compartments}}, "resource": [
          { "type": "Patient", "searchParam": [ { "name": "name" } ] },
          { "type": "Observation", "searchParam": [ { "name": "code" } ] } ] }
        """);

    [Theory]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/patient"]""", "Patient/23/Observation?code=x", FhirVersion.R4)]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/patient|4.0.1"]""", "Patient/23/Observation?code=x", FhirVersion.R4)]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/encounter", "http://hl7.org/fhir/CompartmentDefinition/patient"]""", "Patient/23/Observation", FhirVersion.Stu3)]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/patient|5.0.0"]""", "Patient/23/*", FhirVersion.R5)]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/relatedPerson"]""", "RelatedPerson/7/Observation", FhirVersion.R4)]
    public void Listed_compartment_gives_nothing(string compartments, string query, FhirVersion version) =>
        Assert.Empty(WithCompartments(compartments).Check(Read(query, version)));

    [Theory]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/encounter"]""", "Patient/23/Observation?code=x")]
    [InlineData("[]", "Patient/23/Observation?code=x")]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/Patient"]""", "Patient/23/Observation?code=x")]
    [InlineData("""["https://hl7.org/fhir/CompartmentDefinition/patient"]""", "Patient/23/Observation?code=x")]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/patient2"]""", "Patient/23/Observation?code=x")]
    [InlineData("""["http://hl7.org/fhir/CompartmentDefinition/patient"]""", "RelatedPerson/7/Observation?code=x")]
    public void Unlisted_compartment_is_a_warning(string compartments, string query)
    {
        var message = One(WithCompartments(compartments).Check(ReadAny(query)), MessageCodes.ServerCompartment, Severity.Warning);
        Assert.Contains(query[..query.IndexOf('/', StringComparison.Ordinal)], message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("23", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Statement_with_no_compartment_list_is_not_stated()
    {
        var message = One(Statement.Check(Read("Patient/23/Patient?name=x")), MessageCodes.ServerNotStated, Severity.Note);
        Assert.Contains("compartment", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Compartment_code_constant() => Assert.Equal("server-compartment", MessageCodes.ServerCompartment);

    // R135: the search-type page lists the supported result parameters, read as complete.
    [Theory]
    [InlineData("Patient?_total=accurate", FhirVersion.R4, "_total")]
    [InlineData("Patient?_total=accurate", FhirVersion.R5, "_total")]
    [InlineData("Patient?_maxresults=10", FhirVersion.R5, "_maxresults")]
    [InlineData("Patient?_graph=http://example.org/GraphDefinition/1", FhirVersion.R5, "_graph")]
    [InlineData("Patient?_score=true", FhirVersion.R5, "_score")]
    public void Google_unlisted_result_parameters(string query, FhirVersion version, string named)
    {
        var message = One(Google(query, version), MessageCodes.ServerUnsupported, Severity.Warning);
        Assert.Contains(named, message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Google_each_result_parameter_once()
    {
        var messages = Google("Patient?_total=accurate&_maxresults=10&_score=true&_graph=http://example.org/GraphDefinition/1", FhirVersion.R5);
        Assert.Equal(4, messages.Count);
        Assert.All(messages, m => Assert.Equal(MessageCodes.ServerUnsupported, m.Code));
    }

    [Fact]
    public void Google_raw_total_criterion()
    {
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new RawCriterion("_total", "x")], [], new ResultOptions());
        One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(request), MessageCodes.ServerUnsupported, Severity.Warning);
    }

    // _total=x is read as an option with an error; _total twice stays raw. Both are still sent.
    [Theory]
    [InlineData("Patient?_total=x")]
    [InlineData("Patient?_total=accurate&_total=none")]
    public void Google_total_that_cannot_be_read(string query)
    {
        var request = ReadAny(query);
        Assert.Contains("_total", One(ServerProfile.GoogleCloudHealthcare(FhirVersion.R4).Check(request), MessageCodes.ServerUnsupported, Severity.Warning).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Patient?_summary=false", FhirVersion.R4)]
    [InlineData("Patient?_summary=text", FhirVersion.R4)]
    [InlineData("Patient?_summary=data", FhirVersion.R5)]
    [InlineData("Patient?_sort=name&_count=10&_elements=name&_include=Patient:organization&_revinclude=Encounter:patient", FhirVersion.R4)]
    [InlineData("Patient?_format=json&_pretty=true", FhirVersion.R4)]
    [InlineData("Patient?_summary=false", FhirVersion.Stu3)]
    [InlineData("Patient?_sort=_score", FhirVersion.R5)]
    public void Google_listed_result_parameters_give_nothing(string query, FhirVersion version) =>
        Assert.Empty(Google(query, version));

    // R136: the parameters of a named query.
    [Fact]
    public void Named_query_parameters_are_not_stated()
    {
        var profile = FromRest("""{ "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "name" }, { "name": "_query" } ] } ] }""");
        var message = One(profile.Check(ReadAny("Patient?_query=X&a=1&b=2&name=x")), MessageCodes.ServerNotStated, Severity.Note);
        Assert.Contains("named query", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("1", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Named_query_keeps_the_other_checks()
    {
        var messages = Statement.Check(ReadAny("Patient?_query=X&a=1&gender=male"));
        Assert.Equal(
            [(MessageCodes.ServerParameter, Severity.Warning), (MessageCodes.ServerNotStated, Severity.Note), (MessageCodes.ServerParameter, Severity.Warning)],
            messages.Select(m => (m.Code, m.Severity)));
        Assert.Contains("_query", messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("gender", messages[2].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Undefined_parameter_without_a_named_query_is_still_a_warning() =>
        One(Statement.Check(ReadAny("Patient?a=1")), MessageCodes.ServerParameter, Severity.Warning);

    [Fact]
    public void Named_query_parameters_from_english()
    {
        var translation = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default }).Translate("patients using query X with a=1");
        var profile = FromRest("""{ "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "_query" } ] } ] }""");
        One(profile.Check(translation.Request!), MessageCodes.ServerNotStated, Severity.Note);
    }

    // Fix round 1 of the additions.
    [Fact]
    public void Two_statements_of_the_same_release_give_one_version_warning()
    {
        var messages = Versioned("4.0.1").With(Versioned("4.0.0")).Check(Read("Patient?name=x", FhirVersion.R5));
        One(messages, MessageCodes.ServerVersion, Severity.Warning);
    }

    // R153: a name that the version does not define belongs to the named query, also with a chain or a modifier.
    [Theory]
    [InlineData("Patient?_query=X&a.b=1")]
    [InlineData("Patient?_query=X&a:exact=1")]
    [InlineData("Patient?_query=X&a.b:Patient.c=1&a=2")]
    [InlineData("Patient?_query=X&a:Zyxwv=1")]
    public void Named_query_parameters_with_a_chain_or_modifier_are_not_stated(string query)
    {
        var profile = FromRest("""{ "mode": "server", "resource": [ { "type": "Patient", "searchParam": [ { "name": "_query" } ] } ] }""");
        var message = One(profile.Check(ReadAny(query)), MessageCodes.ServerNotStated, Severity.Note);
        Assert.Contains("named query", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Defined_parameter_with_a_chain_keeps_its_checks_with_a_named_query()
    {
        var messages = Statement.Check(ReadAny("Patient?_query=X&general-practitioner.name=1"));
        Assert.Contains(messages, m => m.Code == MessageCodes.ServerParameter && m.Text.Contains("general-practitioner", StringComparison.Ordinal));
    }
}

