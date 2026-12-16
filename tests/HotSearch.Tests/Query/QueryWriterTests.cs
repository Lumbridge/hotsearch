using HotSearch.Query;

namespace HotSearch.Tests.Query;

public class QueryWriterTests
{
    private static SearchRequest Request(
        SearchScope scope,
        ValueList<Criterion>? criteria = null,
        FhirVersion version = FhirVersion.R4,
        ValueList<Include>? includes = null,
        ResultOptions? options = null) =>
        new(version, scope, criteria ?? [], includes ?? [], options ?? new ResultOptions());

    private static ParameterCriterion P(string code, params SearchValue[] values) =>
        new([], code, null, new ValueList<SearchValue>(values));

    private static string Readable(string type, ValueList<Criterion> criteria, FhirVersion version = FhirVersion.R4) =>
        QueryWriter.Write(Request(new TypeScope(type), criteria, version)).Readable;

    // The brief's table.
    [Fact]
    public void Token_with_system_and_code()
    {
        var query = QueryWriter.Write(Request(new TypeScope("Observation"), [P("code", new TokenValue("http://loinc.org", "1234-5"))]));
        Assert.Equal("Observation?code=http://loinc.org|1234-5", query.Readable);
        Assert.Equal("Observation?code=http%3A%2F%2Floinc.org%7C1234-5", query.Encoded);
        Assert.Equal("Observation/_search", query.PostPath);
        Assert.Equal("code=http%3A%2F%2Floinc.org%7C1234-5", query.PostBody);
    }

    [Fact]
    public void Token_with_no_system()
    {
        Assert.Equal("Observation?code=|1234-5", Readable("Observation", [P("code", new TokenValue("", "1234-5"))]));
    }

    [Fact]
    public void Token_with_any_code()
    {
        Assert.Equal("Observation?code=http://loinc.org|", Readable("Observation", [P("code", new TokenValue("http://loinc.org", null))]));
    }

    [Fact]
    public void Token_with_code_only()
    {
        Assert.Equal("Patient?gender=male", Readable("Patient", [P("gender", new TokenValue(null, "male"))]));
    }

    [Fact]
    public void Quantity_with_prefix_and_unit_only()
    {
        Assert.Equal(
            "Observation?value-quantity=gt5.4||mg",
            Readable("Observation", [P("value-quantity", new QuantityValue(Prefix.Gt, "5.4", null, "mg"))]));
    }

    [Theory]
    [InlineData(null, null, "5.4")]
    [InlineData("http://unitsofmeasure.org", "mg", "5.4|http://unitsofmeasure.org|mg")]
    [InlineData("http://unitsofmeasure.org", null, "5.4|http://unitsofmeasure.org|")]
    public void Quantity_forms(string? system, string? unit, string expected)
    {
        Assert.Equal(
            "Observation?value-quantity=" + expected,
            Readable("Observation", [P("value-quantity", new QuantityValue(null, "5.4", system, unit))]));
    }

    [Fact]
    public void Typed_chain_with_two_steps()
    {
        ParameterCriterion criterion = new(
            [new ChainStep("subject", "Patient"), new ChainStep("general-practitioner", "Practitioner")],
            "name", null, [new TextValue("Jones")]);
        Assert.Equal(
            "Observation?subject:Patient.general-practitioner:Practitioner.name=Jones",
            Readable("Observation", [criterion]));
    }

    [Fact]
    public void Chain_without_a_type()
    {
        ParameterCriterion criterion = new([new ChainStep("subject", null)], "name", null, [new TextValue("Jones")]);
        Assert.Equal("Observation?subject.name=Jones", Readable("Observation", [criterion]));
    }

    [Fact]
    public void Nested_reverse_chain()
    {
        ParameterCriterion criterion = new(
            [new HasStep("Observation", "patient"), new HasStep("AuditEvent", "entity")],
            "agent", null, [new TextValue("MyUserId")]);
        Assert.Equal(
            "Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=MyUserId",
            Readable("Patient", [criterion]));
    }

    [Fact]
    public void Functional_list_name_keeps_its_first_dollar_sign()
    {
        Assert.Equal(
            "AllergyIntolerance?_list=$current-allergies",
            Readable("AllergyIntolerance", [P("_list", new TextValue("$current-allergies"))]));
    }

    [Fact]
    public void Dollar_sign_in_other_list_values_and_later_positions_is_escaped()
    {
        Assert.Equal(@"Patient?_list=$a\$b,x\$y", Readable("Patient", [P("_list", new TextValue("$a$b"), new TextValue("x$y"))]));
        Assert.Equal(@"Patient?name=\$a", Readable("Patient", [P("name", new TextValue("$a"))]));
    }

    [Fact]
    public void Composite_with_or()
    {
        Assert.Equal(
            "Group?characteristic-value=gender$mixed,owner$Eve",
            Readable("Group", [P(
                "characteristic-value",
                new CompositeValue([new TokenValue(null, "gender"), new TokenValue(null, "mixed")]),
                new CompositeValue([new TokenValue(null, "owner"), new TokenValue(null, "Eve")]))]));
    }

    [Fact]
    public void Composite_parts_are_escaped()
    {
        Assert.Equal(
            @"Group?characteristic-value=a\$b$c\,d",
            Readable("Group", [P("characteristic-value", new CompositeValue([new TextValue("a$b"), new TextValue("c,d")]))]));
    }

    [Theory]
    [InlineData(FhirVersion.R4, "_include:iterate=Patient:general-practitioner")]
    [InlineData(FhirVersion.R5, "_include:iterate=Patient:general-practitioner")]
    [InlineData(FhirVersion.Stu3, "_include:recurse=Patient:general-practitioner")]
    public void Iterate_word_follows_the_version(FhirVersion version, string expected)
    {
        var query = QueryWriter.Write(Request(
            new TypeScope("Patient"), version: version, includes: [new Include(false, true, "Patient", "general-practitioner", null)]));
        Assert.Equal("Patient?" + expected, query.Readable);
    }

    [Fact]
    public void Include_forms()
    {
        var query = QueryWriter.Write(Request(
            new TypeScope("Observation"),
            includes:
            [
                new Include(false, false, "Observation", "subject", "Patient"),
                new Include(true, false, "Provenance", "target", null),
                new Include(false, false, null, "*", null),
            ]));
        Assert.Equal(
            "Observation?_include=Observation:subject:Patient&_revinclude=Provenance:target&_include=*", query.Readable);
    }

    [Fact]
    public void Compartment()
    {
        var query = QueryWriter.Write(Request(
            new CompartmentScope("Patient", "23", "Procedure"),
            [P("date", new OrderedValue(Prefix.Ge, "2010-01-01")), P("date", new OrderedValue(Prefix.Le, "2011-12-31"))]));
        Assert.Equal("Patient/23/Procedure?date=ge2010-01-01&date=le2011-12-31", query.Readable);
        Assert.Equal("Patient/23/Procedure/_search", query.PostPath);
        Assert.Equal("date=ge2010-01-01&date=le2011-12-31", query.PostBody);
    }

    [Fact]
    public void Compartment_with_no_type_and_no_parameters()
    {
        var query = QueryWriter.Write(Request(new CompartmentScope("Patient", "23", null)));
        Assert.Equal("Patient/23/*", query.Readable);
        Assert.Equal("Patient/23/*/_search", query.PostPath);
        Assert.Equal(string.Empty, query.PostBody);
    }

    [Fact]
    public void Near_in_R4_leaves_off_missing_trailing_parts()
    {
        Assert.Equal(
            "Location?near=52.48|-1.89|10|km",
            Readable("Location", [P("near", new NearValue("52.48", "-1.89", "10", "km"))]));
        Assert.Equal("Location?near=52.48|-1.89", Readable("Location", [P("near", new NearValue("52.48", "-1.89", null, null))]));
        Assert.Equal("Location?near=52.48|-1.89|10", Readable("Location", [P("near", new NearValue("52.48", "-1.89", "10", null))]));
        Assert.Equal("Location?near=52.48|-1.89||km", Readable("Location", [P("near", new NearValue("52.48", "-1.89", null, "km"))]));
    }

    [Fact]
    public void Near_in_STU3_uses_a_second_parameter_for_the_distance()
    {
        Assert.Equal(
            "Location?near=52.48:-1.89&near-distance=10||km",
            Readable("Location", [P("near", new NearValue("52.48", "-1.89", "10", "km"))], FhirVersion.Stu3));
        Assert.Equal(
            "Location?near=52.48:-1.89",
            Readable("Location", [P("near", new NearValue("52.48", "-1.89", null, null))], FhirVersion.Stu3));
    }

    // Decisions.
    [Fact]
    public void Type_scope_with_no_parameters_has_no_question_mark()
    {
        var query = QueryWriter.Write(Request(new TypeScope("Patient")));
        Assert.Equal("Patient", query.Readable);
        Assert.Equal("Patient", query.Encoded);
        Assert.Equal("Patient/_search", query.PostPath);
    }

    [Fact]
    public void All_types_scope()
    {
        var query = QueryWriter.Write(Request(new AllTypesScope(["Patient", "Observation"]), [P("_id", new TokenValue(null, "1"))]));
        Assert.Equal("?_type=Patient,Observation&_id=1", query.Readable);
        Assert.Equal("?_type=Patient%2CObservation&_id=1", query.Encoded);
        Assert.Equal("_search", query.PostPath);
        Assert.Equal("_type=Patient%2CObservation&_id=1", query.PostBody);
    }

    [Fact]
    public void All_types_scope_with_no_types_and_no_parameters_is_a_question_mark()
    {
        var query = QueryWriter.Write(Request(new AllTypesScope([])));
        Assert.Equal("?", query.Readable);
        Assert.Equal("?", query.Encoded);
        Assert.Equal("_search", query.PostPath);
        Assert.Equal(string.Empty, query.PostBody);
    }

    [Fact]
    public void All_types_scope_with_no_types_but_parameters()
    {
        Assert.Equal("?_id=1", QueryWriter.Write(Request(new AllTypesScope([]), [P("_id", new TokenValue(null, "1"))])).Readable);
    }

    [Fact]
    public void Values_are_escaped_part_by_part()
    {
        Assert.Equal(
            @"Patient?name=Smith\,John",
            Readable("Patient", [P("name", new TextValue("Smith,John"))]));
        Assert.Equal(
            @"Patient?identifier=a\|b|c\$d",
            Readable("Patient", [P("identifier", new TokenValue("a|b", "c$d"))]));
        Assert.Equal(
            @"Observation?subject=Patient/a\,b",
            Readable("Observation", [P("subject", new ReferenceValue("Patient", "a,b", null))]));
        Assert.Equal(
            @"Observation?value-quantity=5|a\,b|c\|d",
            Readable("Observation", [P("value-quantity", new QuantityValue(null, "5", "a,b", "c|d"))]));
        Assert.Equal(
            @"Observation?subject=http://x/a\,b",
            Readable("Observation", [P("subject", new UrlReferenceValue("http://x/a,b", null))]));
    }

    [Fact]
    public void Several_values_are_joined_with_a_comma()
    {
        Assert.Equal("Patient?gender=male,female", Readable("Patient", [P("gender", new TokenValue(null, "male"), new TokenValue(null, "female"))]));
    }

    [Fact]
    public void Reference_forms()
    {
        Assert.Equal("Observation?subject=23", Readable("Observation", [P("subject", new ReferenceValue(null, "23", null))]));
        Assert.Equal("Observation?subject=Patient/23", Readable("Observation", [P("subject", new ReferenceValue("Patient", "23", null))]));
        Assert.Equal(
            "Observation?subject=Patient/23/_history/2",
            Readable("Observation", [P("subject", new ReferenceValue("Patient", "23", "2"))]));
        Assert.Equal("Observation?subject=http://x/Patient/23", Readable("Observation", [P("subject", new UrlReferenceValue("http://x/Patient/23", null))]));
        Assert.Equal("Observation?subject=http://x/Patient/23|2", Readable("Observation", [P("subject", new UrlReferenceValue("http://x/Patient/23", "2"))]));
    }

    [Fact]
    public void Typed_identifier_and_boolean_values()
    {
        ParameterCriterion typed = new([], "identifier", Modifier.OfType, [new TypedIdentifierValue("http://t", "MR", "123")]);
        Assert.Equal("Patient?identifier:of-type=http://t|MR|123", Readable("Patient", [typed]));
        ParameterCriterion missing = new([], "birthdate", Modifier.Missing, [new BooleanValue(true)]);
        Assert.Equal("Patient?birthdate:missing=true", Readable("Patient", [missing]));
        ParameterCriterion notMissing = new([], "birthdate", Modifier.Missing, [new BooleanValue(false)]);
        Assert.Equal("Patient?birthdate:missing=false", Readable("Patient", [notMissing]));
    }

    [Fact]
    public void Modifier_goes_after_the_last_code_in_the_path()
    {
        ParameterCriterion criterion = new([new ChainStep("subject", "Patient")], "name", Modifier.Exact, [new TextValue("Jo")]);
        Assert.Equal("Observation?subject:Patient.name:exact=Jo", Readable("Observation", [criterion]));
    }

    [Theory]
    [InlineData(Modifier.Missing, "missing")]
    [InlineData(Modifier.Exact, "exact")]
    [InlineData(Modifier.Contains, "contains")]
    [InlineData(Modifier.Text, "text")]
    [InlineData(Modifier.Not, "not")]
    [InlineData(Modifier.Above, "above")]
    [InlineData(Modifier.Below, "below")]
    [InlineData(Modifier.In, "in")]
    [InlineData(Modifier.NotIn, "not-in")]
    [InlineData(Modifier.OfType, "of-type")]
    [InlineData(Modifier.Identifier, "identifier")]
    [InlineData(Modifier.CodeText, "code-text")]
    [InlineData(Modifier.TextAdvanced, "text-advanced")]
    public void Modifier_names(Modifier modifier, string name)
    {
        ParameterCriterion criterion = new([], "p", modifier, [new TextValue("v")]);
        Assert.Equal($"Patient?p:{name}=v", Readable("Patient", [criterion]));
    }

    [Theory]
    [InlineData(Prefix.Eq, "eq")]
    [InlineData(Prefix.Ne, "ne")]
    [InlineData(Prefix.Gt, "gt")]
    [InlineData(Prefix.Lt, "lt")]
    [InlineData(Prefix.Ge, "ge")]
    [InlineData(Prefix.Le, "le")]
    [InlineData(Prefix.Sa, "sa")]
    [InlineData(Prefix.Eb, "eb")]
    [InlineData(Prefix.Ap, "ap")]
    public void Prefix_names_and_eq_is_kept(Prefix prefix, string name) =>
        Assert.Equal($"Patient?birthdate={name}1980", Readable("Patient", [P("birthdate", new OrderedValue(prefix, "1980"))]));

    [Fact]
    public void Ordered_value_without_a_prefix()
    {
        Assert.Equal("Patient?birthdate=1980", Readable("Patient", [P("birthdate", new OrderedValue(null, "1980"))]));
    }

    [Fact]
    public void Readable_encodes_only_percent_ampersand_hash_and_plus_in_values()
    {
        var query = QueryWriter.Write(Request(new TypeScope("Patient"), [P("name", new TextValue("a b&c#d+e%f:g/h=i"))]));
        Assert.Equal("Patient?name=a b%26c%23d%2Be%25f:g/h=i", query.Readable);
        Assert.Equal("Patient?name=a%20b%26c%23d%2Be%25f%3Ag%2Fh%3Di", query.Encoded);
    }

    [Fact]
    public void Names_are_encoded_for_percent_ampersand_hash_plus_equals_and_whitespace_only()
    {
        var query = QueryWriter.Write(Request(new TypeScope("Patient"), [new RawCriterion("a b=c&d#e+f%g:h.i", "v")]));
        Assert.Equal("Patient?a%20b%3Dc%26d%23e%2Bf%25g:h.i=v", query.Readable);
        Assert.Equal("Patient?a%20b%3Dc%26d%23e%2Bf%25g:h.i=v", query.Encoded);
    }

    [Fact]
    public void Raw_criterion_value_is_not_escaped_by_the_writer()
    {
        var query = QueryWriter.Write(Request(new TypeScope("Patient"), [new RawCriterion("x", "a,b|c")]));
        Assert.Equal("Patient?x=a,b|c", query.Readable);
        Assert.Equal("Patient?x=a%2Cb%7Cc", query.Encoded);
    }

    [Fact]
    public void Criteria_then_includes_then_options_in_order()
    {
        var query = QueryWriter.Write(Request(
            new TypeScope("Patient"),
            [P("name", new TextValue("a")), P("gender", new TokenValue(null, "male"))],
            includes: [new Include(false, false, "Patient", "organization", null)],
            options: new ResultOptions { Count = 5 }));
        Assert.Equal("Patient?name=a&gender=male&_include=Patient:organization&_count=5", query.Readable);
    }

    [Fact]
    public void Result_options_are_written_in_order_and_only_when_set()
    {
        var options = new ResultOptions
        {
            Pretty = true,
            Format = "json",
            Score = false,
            Graph = "g1",
            MaxResults = 10,
            ContainedType = "container",
            Contained = "true",
            Total = "accurate",
            Elements = ["id", "name"],
            Summary = "count",
            Count = 20,
            Sort = [new SortKey("birthdate", true, null), new SortKey("name", false, Modifier.Exact)],
        };
        var query = QueryWriter.Write(Request(new TypeScope("Patient"), options: options, version: FhirVersion.R5));
        Assert.Equal(
            "Patient?_sort=-birthdate,name:exact&_count=20&_summary=count&_elements=id,name&_total=accurate"
            + "&_contained=true&_containedType=container&_maxresults=10&_graph=g1&_score=false&_format=json&_pretty=true",
            query.Readable);
    }

    [Fact]
    public void Unset_options_write_nothing()
    {
        Assert.Equal("Patient", QueryWriter.Write(Request(new TypeScope("Patient"), options: new ResultOptions())).Readable);
    }

    [Fact]
    public void Descending_sort_without_modifier()
    {
        var query = QueryWriter.Write(Request(new TypeScope("Patient"), options: new ResultOptions { Sort = [new SortKey("_lastUpdated", true, null)] }));
        Assert.Equal("Patient?_sort=-_lastUpdated", query.Readable);
    }

    [Fact]
    public void Null_request_throws() => Assert.Throws<ArgumentNullException>(() => QueryWriter.Write(null!));

    [Fact]
    public void Unknown_version_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => QueryWriter.Write(Request(new TypeScope("Patient"), version: (FhirVersion)99)));

    // Only the tests can make a kind that the writer does not know. Its message does not repeat what it was given.
    private sealed record OtherCriterion(string Secret) : Criterion
    {
        internal override void IsClosed()
        {
        }
    }

    private sealed record OtherValue(string Secret) : SearchValue
    {
        internal override void IsClosed()
        {
        }
    }

    [Fact]
    public void An_unknown_kind_throws_without_its_value()
    {
        var criterion = Assert.Throws<ArgumentOutOfRangeException>(() => Readable("Patient", [new OtherCriterion("Secret1")]));
        Assert.DoesNotContain("Secret1", criterion.Message, StringComparison.Ordinal);
        var value = Assert.Throws<ArgumentOutOfRangeException>(() => Readable("Patient", [P("name", new OtherValue("Secret2"))]));
        Assert.DoesNotContain("Secret2", value.Message, StringComparison.Ordinal);
    }
}
