using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.Query;

public class QueryReaderTests
{
    private static readonly FhirDefinitions R4 = FhirDefinitions.For(FhirVersion.R4);

    private static SearchRequest Request(
        FhirVersion version,
        SearchScope scope,
        ValueList<Criterion>? criteria = null,
        ValueList<Include>? includes = null,
        ResultOptions? options = null) =>
        new(version, scope, criteria ?? [], includes ?? [], options ?? new ResultOptions());

    private static ParameterCriterion P(string code, params SearchValue[] values) =>
        new([], code, null, new ValueList<SearchValue>(values));

    private static ParameterCriterion P(string code, Modifier modifier, params SearchValue[] values) =>
        new([], code, modifier, new ValueList<SearchValue>(values));

    private static (SearchRequest? Request, IReadOnlyList<Message> Messages) Read(string query, FhirVersion version = FhirVersion.R4) =>
        QueryReader.Read(query, FhirDefinitions.For(version));

    private static SearchRequest ReadOk(string query, FhirVersion version = FhirVersion.R4)
    {
        var (request, messages) = Read(query, version);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
        Assert.NotNull(request);
        return request;
    }

    private static Criterion Only(string query, FhirVersion version = FhirVersion.R4) => Assert.Single(ReadOk(query, version).Criteria);

    private static SearchValue OnlyValue(string query, FhirVersion version = FhirVersion.R4) =>
        Assert.Single(Assert.IsType<ParameterCriterion>(Only(query, version)).Values);

    private static Message Single(string query, string code, FhirVersion version = FhirVersion.R4) =>
        Assert.Single(Read(query, version).Messages, m => m.Code == code);

    // A fragment is never sent to a server, so it is not part of the search. An encoded # is part of a value.
    [Theory]
    [InlineData("Patient?name=Smith#frag", "Patient?name=Smith", 18)]
    [InlineData("Patient?name=Smith&gender=male#", "Patient?name=Smith&gender=male", 30)]
    [InlineData("http://example.org/fhir/Patient?name=Smith#a#b", "Patient?name=Smith", 42)]
    [InlineData("Patient#top", "Patient", 7)]
    public void A_fragment_is_left_out_with_a_note(string query, string readable, int at)
    {
        var (request, messages) = Read(query);
        Assert.Equal(readable, QueryWriter.Write(request!).Readable);
        var message = Assert.Single(messages);
        Assert.Equal((MessageCodes.FragmentLeftOut, Severity.Note, at, query.Length - at), (message.Code, message.Severity, message.Start, message.Length));
    }

    [Fact]
    public void An_encoded_hash_stays_in_the_value()
    {
        var (request, messages) = Read("Patient?name=Smith%23frag");
        Assert.Empty(messages);
        Assert.Equal(new TextValue("Smith#frag"), Assert.Single(Assert.IsType<ParameterCriterion>(Assert.Single(request!.Criteria)).Values));
    }

    // The Task 3 writer cases, built so that each value has the type of its parameter.
    public static TheoryData<string, FhirVersion> WriterCases()
    {
        var data = new TheoryData<string, FhirVersion>();
        foreach (var name in Cases.Keys)
        {
            foreach (var version in Enum.GetValues<FhirVersion>())
            {
                if (name != "compartment, all types" || version == FhirVersion.R5)
                {
                    data.Add(name, version);
                }
            }
        }

        return data;
    }

    private static readonly Dictionary<string, Func<FhirVersion, SearchRequest>> Cases = new()
    {
        ["token, system and code"] = v => Request(v, new TypeScope("Observation"), [P("code", new TokenValue("http://loinc.org", "1234-5"))]),
        ["token, no system"] = v => Request(v, new TypeScope("Observation"), [P("code", new TokenValue("", "1234-5"))]),
        ["token, any code"] = v => Request(v, new TypeScope("Observation"), [P("code", new TokenValue("http://loinc.org", null))]),
        ["token, code only"] = v => Request(v, new TypeScope("Patient"), [P("gender", new TokenValue(null, "male"), new TokenValue(null, "female"))]),
        ["quantity"] = v => Request(v, new TypeScope("Observation"), [P("value-quantity", new QuantityValue(Prefix.Gt, "5.4", null, "mg"))]),
        ["quantity, system and unit"] = v => Request(v, new TypeScope("Observation"), [P("value-quantity", new QuantityValue(null, "5.4", "http://unitsofmeasure.org", "mg"))]),
        ["typed chain, two steps"] = v => Request(v, new TypeScope("Observation"),
            [new ParameterCriterion([new ChainStep("subject", "Patient"), new ChainStep("general-practitioner", "Practitioner")], "name", null, [new TextValue("Jones")])]),
        ["nested reverse chain"] = v => Request(v, new TypeScope("Patient"),
            [new ParameterCriterion([new HasStep("Observation", "patient"), new HasStep("AuditEvent", "entity")], "agent", null, [new ReferenceValue(null, "MyUserId", null)])]),
        ["functional list"] = v => Request(v, new TypeScope("AllergyIntolerance"), [P("_list", new TextValue("$current-allergies"))]),
        ["composite with or"] = v => Request(v, new TypeScope("Group"), [P(
            "characteristic-value",
            new CompositeValue([new TokenValue(null, "gender"), new TokenValue(null, "mixed")]),
            new CompositeValue([new TokenValue(null, "owner"), new TokenValue(null, "Eve")]))]),
        ["iterate"] = v => Request(v, new TypeScope("Patient"), includes: [new Include(false, true, "Patient", "general-practitioner", null)]),
        ["includes"] = v => Request(v, new TypeScope("Observation"), includes:
        [
            new Include(false, false, "Observation", "subject", "Patient"),
            new Include(true, false, "Provenance", "target", null),
            new Include(false, false, "Observation", "*", null),
        ]),
        ["compartment"] = v => Request(v, new CompartmentScope("Patient", "23", "Procedure"),
            [P("date", new OrderedValue(Prefix.Ge, "2010-01-01")), P("date", new OrderedValue(Prefix.Le, "2011-12-31"))]),
        ["compartment, all types"] = v => Request(v, new CompartmentScope("Patient", "23", null)),
        ["near"] = v => Request(v, new TypeScope("Location"), [P("near", new NearValue("52.48", "-1.89", "10", "km"))]),
        ["near, no distance"] = v => Request(v, new TypeScope("Location"), [P("near", new NearValue("52.48", "-1.89", null, null))]),
        ["escaped values"] = v => Request(v, new TypeScope("Patient"),
            [P("name", new TextValue("Smith,John")), P("identifier", new TokenValue("a|b", "c$d")), P("name", new TextValue(@"back\slash"))]),
        ["text with url characters"] = v => Request(v, new TypeScope("Patient"), [P("name", new TextValue("a b&c#d+e%f:g/h=i?j"))]),
        ["references"] = v => Request(v, new TypeScope("Observation"),
        [
            P("subject", new ReferenceValue(null, "23", null), new ReferenceValue("Patient", "23", "2")),
            P("subject", new UrlReferenceValue("http://x/Patient/23", null), new UrlReferenceValue("http://x/Patient/23", "2")),
        ]),
        ["typed identifier and missing"] = v => Request(v, new TypeScope("Patient"),
        [
            v == FhirVersion.Stu3
                ? P("identifier", Modifier.Text, new TextValue("MR"))
                : P("identifier", Modifier.OfType, new TypedIdentifierValue("http://t", "MR", "123")),
            P("birthdate", Modifier.Missing, new BooleanValue(true)),
        ]),
        ["all types"] = v => Request(v, new AllTypesScope(["Patient", "Observation"]), [P("_id", new TokenValue(null, "1"))]),
        ["all types, no types"] = v => Request(v, new AllTypesScope([])),
        ["options"] = v => Request(v, new TypeScope("Patient"), [P("name", new TextValue("a"))], options: new ResultOptions
        {
            Sort = [new SortKey("birthdate", true, null), new SortKey("name", false, null)],
            Count = 20,
            Summary = "true",
            Elements = ["id", "name"],
            Contained = "true",
            ContainedType = "container",
            Format = "json",
            Pretty = true,
            Total = v == FhirVersion.Stu3 ? null : "accurate",
        }),
    };

    private static SearchRequest Expected(string name, FhirVersion version) => Cases[name](version);

    [Theory]
    [MemberData(nameof(WriterCases))]
    public void Writer_cases_read_back_to_an_equal_request(string name, FhirVersion version)
    {
        var expected = Expected(name, version);
        var query = QueryWriter.Write(expected);
        string[] fronts = ["", "GET ", "[base]/", "[base]", "https://example.org/fhir/", "GET https://example.org/r4/fhir/"];
        foreach (var front in fronts)
        {
            foreach (var text in new[] { query.Readable, query.Encoded })
            {
                var (request, messages) = Read(front + text, version);
                Assert.True(
                    !messages.Any(m => m.Severity == Severity.Error),
                    $"{front + text}: {string.Join("; ", messages.Select(m => m.Code + " " + m.Text))}");
                Assert.Equal(expected, request);
            }
        }
    }

    [Fact]
    public void Post_body_reads_back_with_the_post_path()
    {
        var expected = Expected("token, system and code", FhirVersion.R4);
        var query = QueryWriter.Write(expected);
        Assert.Equal(expected, ReadOk(query.PostPath + "?" + query.PostBody));
    }

    [Theory]
    [InlineData("Patient?birthdate=eq1980", "Patient?birthdate=1980")]
    [InlineData("Observation?subject:Patient=23", "Observation?subject=Patient/23")]
    [InlineData("Patient?_count=0", "Patient?_summary=count")]
    [InlineData("Observation?value-quantity=eq5", "Observation?value-quantity=5")]
    public void Equal_spellings_read_to_equal_requests(string first, string second) =>
        Assert.Equal(ReadOk(second), ReadOk(first));

    [Theory]
    [InlineData("Patient?name=smith", "Patient?name=Smith")]
    [InlineData("Patient?birthdate=ge1980", "Patient?birthdate=gt1980")]
    [InlineData("Patient?_count=1", "Patient?_summary=count")]
    [InlineData("Patient?gender=male,female", "Patient?gender=female,male")]
    public void Nothing_else_is_normalised(string first, string second) =>
        Assert.NotEqual(ReadOk(second), ReadOk(first));

    // Unknown names.
    [Fact]
    public void Unknown_parameter_reads_as_raw_with_a_warning_and_its_position()
    {
        var (request, messages) = Read("Patient?nmae=x,y");
        Assert.Equal(new RawCriterion("nmae", "x,y"), Assert.Single(request!.Criteria));
        var message = Assert.Single(messages);
        Assert.Equal((Severity.Warning, MessageCodes.UnknownParameter, 8, 8), (message.Severity, message.Code, message.Start, message.Length));
        Assert.Contains("name", message.Suggestions);
    }

    [Theory]
    [InlineData("Observation?subject:Pateint.name=x")]
    [InlineData("Observation?subject.nmae=x")]
    [InlineData("Patient?_has:Observaton:patient:code=x")]
    [InlineData("Patient?_has:Observation:patiant:code=x")]
    [InlineData("Patient?_has:Observation:patient:performer.nmae=x")]
    public void Any_unknown_type_or_parameter_in_the_name_makes_the_criterion_raw(string query)
    {
        var (request, messages) = Read(query);
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
        Assert.Equal(Severity.Warning, Assert.Single(messages, m => m.Code == MessageCodes.UnknownParameter).Severity);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
    }

    [Fact]
    public void Underscore_parameter_of_another_version_names_the_first_version_that_has_it()
    {
        var (request, messages) = Read("Patient?_in=x", FhirVersion.R4);
        Assert.Equal(new RawCriterion("_in", "x"), Assert.Single(request!.Criteria));
        var message = Assert.Single(messages);
        Assert.Equal((Severity.Warning, MessageCodes.NotInVersion), (message.Severity, message.Code));
        Assert.Contains("R5", message.Text, StringComparison.Ordinal);

        var stu3 = Single("Patient?_source=x", MessageCodes.NotInVersion, FhirVersion.Stu3);
        Assert.Contains("R4", stu3.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Filter_reads_as_a_filter_with_no_message()
    {
        var (request, messages) = Read("Patient?_filter=name co \"pet\"");
        Assert.Equal(
            new FilterCriterion(new FilterTest([new FilterPathStep("name", null)], FilterOperator.Co, "pet", true)),
            Assert.Single(request!.Criteria));
        Assert.Empty(messages);
    }

    // Path.
    [Fact]
    public void Absolute_url_of_any_depth()
    {
        Assert.Equal(new TypeScope("Patient"), ReadOk("https://a.example/b/c/d/Patient?name=x").Scope);
        Assert.Equal(new TypeScope("Patient"), ReadOk("http://a.example/Patient").Scope);
        Assert.Equal(new CompartmentScope("Patient", "p1", "Observation"), ReadOk("https://a.example/fhir/Patient/p1/Observation").Scope);
        Assert.Equal(new AllTypesScope([]), ReadOk("https://a.example/fhir?_id=1").Scope);
        Assert.Equal(new AllTypesScope([]), ReadOk("https://a.example/fhir/").Scope);
    }

    [Fact]
    public void Trailing_search_is_ignored()
    {
        Assert.Equal(new TypeScope("Patient"), ReadOk("Patient/_search?name=x").Scope);
        Assert.Equal(new CompartmentScope("Patient", "23", "Procedure"), ReadOk("Patient/23/Procedure/_search").Scope);
        Assert.Equal(new AllTypesScope([]), ReadOk("_search?_id=1").Scope);
    }

    [Theory]
    [InlineData("Patient/23")]
    [InlineData("https://a.example/fhir/Patient/23?_format=json")]
    public void A_read_is_not_a_search(string query)
    {
        var (request, messages) = Read(query);
        Assert.Null(request);
        Assert.Equal(Severity.Error, Assert.Single(messages, m => m.Code == MessageCodes.NotASearch).Severity);
    }

    [Fact]
    public void Compartment_with_all_types_is_valid_in_every_version()
    {
        Assert.Equal(new CompartmentScope("Patient", "23", null), ReadOk("Patient/23/*", FhirVersion.R5).Scope);
        Assert.Equal(new CompartmentScope("Patient", "23", null), ReadOk("Patient/23/*", FhirVersion.R4).Scope);
        Assert.Equal(new CompartmentScope("Patient", "23", null), ReadOk("Patient/23/*", FhirVersion.Stu3).Scope);
    }

    [Fact]
    public void Relative_path_that_is_not_a_type_is_an_error_with_suggestions()
    {
        var (request, messages) = Read("Pateint?name=x");
        Assert.Null(request);
        var message = Assert.Single(messages);
        Assert.Equal((Severity.Error, MessageCodes.UnknownResource, 0, 7), (message.Severity, message.Code, message.Start, message.Length));
        Assert.Contains("Patient", message.Suggestions);
        Assert.Contains("Patient", Single("patient", MessageCodes.UnknownResource).Suggestions);
        Assert.Null(Read("Patient/23/Foo").Request);
    }

    [Fact]
    public void Message_positions_count_the_text_as_given()
    {
        var message = Single("GET [base]/Patient?_id=1&nmae=x", MessageCodes.UnknownParameter);
        Assert.Equal((25, 6), (message.Start, message.Length));
    }

    // Decoding.
    [Fact]
    public void Plus_reads_as_a_space_except_before_a_time_zone_at_the_end_of_a_date()
    {
        Assert.Equal(new TextValue("van Dyke"), OnlyValue("Patient?name=van+Dyke"));
        Assert.Equal(new OrderedValue(Prefix.Gt, "2020-01-01T10:00:00+01:00"), OnlyValue("Patient?_lastUpdated=gt2020-01-01T10:00:00+01:00"));
        Assert.Equal(new OrderedValue(null, "2020-01-01T10:00:00+01:00"), OnlyValue("Patient?_lastUpdated=2020-01-01T10:00:00%2B01:00"));
        Assert.Equal(new TextValue("a 01:00"), OnlyValue("Patient?name=a+01:00"));
    }

    [Fact]
    public void Percent_encoded_comma_is_a_separator_and_escaped_comma_is_not()
    {
        Assert.Equal(2, Assert.IsType<ParameterCriterion>(Only("Patient?name=a%2Cb")).Values.Count);
        Assert.Equal(new TextValue("a,b"), OnlyValue(@"Patient?name=a\,b"));
        Assert.Equal(new TextValue("a,b"), OnlyValue("Patient?name=a%5C%2Cb"));
    }

    [Fact]
    public void Names_are_percent_decoded() =>
        Assert.Equal(P("gender", new TokenValue(null, "male")), Only("Patient?gend%65r=male"));

    [Theory]
    [InlineData("Patient?name=%E0%A4%A", "%E0%A4%A", "Patient?name=%25E0%25A4%25A", true, true)]
    [InlineData("Patient?name=%FF", "%FF", "Patient?name=%25FF", true, false)]
    [InlineData("Patient?name=%ff", "%ff", "Patient?name=%25ff", true, false)]
    [InlineData("Patient?name=A%C3%A9%FFb", "A\u00e9%FFb", "Patient?name=A\u00e9%25FFb", true, false)]
    [InlineData("Patient?name=%C3%A9", "\u00e9", "Patient?name=\u00e9", false, false)]
    [InlineData("Patient?name=100%", "100%", "Patient?name=100%25", false, true)]
    [InlineData("Patient?name=%EF%BF%BD", "\ufffd", "Patient?name=\ufffd", false, false)]
    public void Bytes_that_are_not_UTF8_keep_their_percent_text(
        string query, string escapedValue, string escapedBack, bool byteError, bool percentWarning)
    {
        var value = System.Text.RegularExpressions.Regex.Unescape(escapedValue);
        var back = System.Text.RegularExpressions.Regex.Unescape(escapedBack);
        var (request, messages) = Read(query);
        Assert.Equal(new TextValue(value), Assert.Single(Assert.IsType<ParameterCriterion>(Assert.Single(request!.Criteria)).Values));
        Assert.Equal(back, QueryWriter.Write(request).Readable);
        var encoding = messages.Where(m => m.Code == MessageCodes.BadEncoding).Select(m => m.Severity).ToList();
        Assert.Equal(byteError, encoding.Contains(Severity.Error));
        Assert.Equal(percentWarning, encoding.Contains(Severity.Warning));
        Assert.Equal((byteError ? 1 : 0) + (percentWarning ? 1 : 0), encoding.Count);
    }

    [Fact]
    public void Bytes_that_are_not_UTF8_in_a_name_keep_their_percent_text()
    {
        var (request, messages) = Read("Patient?na%FFme=x");
        Assert.Equal(new RawCriterion("na%FFme", "x"), Assert.Single(request!.Criteria));
        Assert.Equal("Patient?na%25FFme=x", QueryWriter.Write(request).Readable);
        Assert.Equal(Severity.Error, Assert.Single(messages, m => m.Code == MessageCodes.BadEncoding).Severity);
    }

    // Values by parameter type.
    [Fact]
    public void Missing_reads_a_boolean()
    {
        Assert.Equal(new BooleanValue(false), OnlyValue("Patient?gender:missing=false"));
        var (request, _) = Read("Patient?gender:missing=maybe");
        Assert.Equal(new RawCriterion("gender:missing", "maybe"), Assert.Single(request!.Criteria));
        Assert.Equal(Severity.Error, Single("Patient?gender:missing=maybe", MessageCodes.BadValue).Severity);
    }

    [Theory]
    [InlineData("Patient?name=a|b", "a|b")]
    [InlineData("ValueSet?url=http://x/y", "http://x/y")]
    [InlineData("Condition?code:text=head|ache", "head|ache")]
    [InlineData("Condition?code:in=http://x/vs", "http://x/vs")]
    [InlineData("Condition?code:not-in=http://x/vs", "http://x/vs")]
    public void String_uri_and_text_modifiers_read_text(string query, string text) =>
        Assert.Equal(new TextValue(text), OnlyValue(query));

    [Fact]
    public void Code_text_and_text_advanced_read_text_in_R5()
    {
        Assert.Equal(new TextValue("head"), OnlyValue("Condition?code:code-text=head", FhirVersion.R5));
        Assert.Equal(new TextValue("head"), OnlyValue("Condition?code:text-advanced=head", FhirVersion.R5));
    }

    [Fact]
    public void Token_forms()
    {
        Assert.Equal(new TokenValue(null, "male"), OnlyValue("Patient?gender=male"));
        Assert.Equal(new TokenValue("s", "c"), OnlyValue("Patient?identifier=s|c"));
        Assert.Equal(new TokenValue("", "c"), OnlyValue("Patient?identifier=|c"));
        Assert.Equal(new TokenValue("s", null), OnlyValue("Patient?identifier=s|"));
        Assert.Equal(new TokenValue(null, "male"), OnlyValue("Patient?gender:not=male"));
        Assert.Equal(new TypedIdentifierValue("http://t", "MR", "1"), OnlyValue("Patient?identifier:of-type=http://t|MR|1"));
        Assert.Equal(Severity.Error, Single("Patient?identifier:of-type=MR|1", MessageCodes.BadValue).Severity);
        Assert.Equal(Severity.Error, Single("Patient?identifier=a|b|c", MessageCodes.BadValue).Severity);
    }

    [Fact]
    public void Identifier_modifier_on_a_reference_reads_a_token() =>
        Assert.Equal(new TokenValue("http://x", "1"), OnlyValue("Observation?subject:identifier=http://x|1"));

    [Theory]
    [InlineData("1980", null, "1980")]
    [InlineData("gt1980-02", Prefix.Gt, "1980-02")]
    [InlineData("lt1980-02-29", Prefix.Lt, "1980-02-29")]
    [InlineData("ge2013-01-14T10:00", Prefix.Ge, "2013-01-14T10:00")]
    [InlineData("le2013-01-14T10:00:30", Prefix.Le, "2013-01-14T10:00:30")]
    [InlineData("sa2013-01-14T10:00:30.123Z", Prefix.Sa, "2013-01-14T10:00:30.123Z")]
    [InlineData("eb2013-01-14T10:00:30-05:00", Prefix.Eb, "2013-01-14T10:00:30-05:00")]
    [InlineData("ap2013-01-14T10:00Z", Prefix.Ap, "2013-01-14T10:00Z")]
    [InlineData("ne1980", Prefix.Ne, "1980")]
    [InlineData("eq1980", null, "1980")]
    public void Date_forms(string text, Prefix? prefix, string literal) =>
        Assert.Equal(new OrderedValue(prefix, literal), OnlyValue("Patient?birthdate=" + text));

    [Theory]
    [InlineData("23 May 2009")]
    [InlineData("1980-02-30")]
    [InlineData("1981-02-29")]
    [InlineData("1980-13")]
    [InlineData("80")]
    [InlineData("1980-1-1")]
    [InlineData("2013-01-14T25:00")]
    [InlineData("2013-01-14T10")]
    [InlineData("2013-01-14T10:00+0100")]
    [InlineData("xx1980")]
    [InlineData("gt")]
    [InlineData("May")]
    public void Bad_dates(string text)
    {
        var (request, messages) = Read("Patient?birthdate=" + text);
        Assert.Equal(Severity.Error, Assert.Single(messages, m => m.Code == MessageCodes.BadDate).Severity);
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
    }

    [Theory]
    [InlineData("0.8", null, "0.8")]
    [InlineData("gt0.8", Prefix.Gt, "0.8")]
    [InlineData("1e2", null, "1e2")]
    [InlineData("5.40e-3", null, "5.40e-3")]
    [InlineData("lt-5", Prefix.Lt, "-5")]
    [InlineData("ap.5", Prefix.Ap, ".5")]
    [InlineData("100", null, "100")]
    public void Number_forms(string text, Prefix? prefix, string literal) =>
        Assert.Equal(new OrderedValue(prefix, literal), OnlyValue("RiskAssessment?probability=" + text));

    [Theory]
    [InlineData("high")]
    [InlineData("1.2.3")]
    [InlineData("1e")]
    [InlineData("zz5")]
    [InlineData("5 mg")]
    public void Bad_numbers(string text) =>
        Assert.Contains(Read("RiskAssessment?probability=" + text).Messages, m => m.Code == MessageCodes.BadNumber);

    [Fact]
    public void Quantity_forms()
    {
        Assert.Equal(new QuantityValue(Prefix.Ap, "5.4", "http://u", "mg"), OnlyValue("Observation?value-quantity=ap5.4|http://u|mg"));
        Assert.Equal(new QuantityValue(null, "5.40e-3", null, null), OnlyValue("Observation?value-quantity=5.40e-3"));
        Assert.Equal(Severity.Error, Single("Observation?value-quantity=5.4|mg", MessageCodes.BadValue).Severity);
        Assert.Equal(Severity.Error, Single("Observation?value-quantity=five", MessageCodes.BadNumber).Severity);
    }

    [Fact]
    public void Reference_forms()
    {
        Assert.Equal(new ReferenceValue(null, "23", null), OnlyValue("Observation?subject=23"));
        Assert.Equal(new ReferenceValue("Patient", "23", null), OnlyValue("Observation?subject=Patient/23"));
        Assert.Equal(new ReferenceValue("Patient", "23", "2"), OnlyValue("Observation?subject=Patient/23/_history/2"));
        Assert.Equal(new UrlReferenceValue("http://x/Patient/23", "2"), OnlyValue("Observation?subject=http://x/Patient/23|2"));
        Assert.Equal(new UrlReferenceValue("https://x/Patient/23", null), OnlyValue("Observation?subject=https://x/Patient/23"));
        Assert.Equal(new UrlReferenceValue("urn:uuid:53fefa32-fcbb-4ff8-8a92-55ee120877b7", null),
            OnlyValue("Observation?subject=urn:uuid:53fefa32-fcbb-4ff8-8a92-55ee120877b7"));
        Assert.Equal(new UrlReferenceValue("a/b/c", null), OnlyValue("Observation?subject=a/b/c"));
        Assert.Equal(new ReferenceValue("Patient", "23", null), OnlyValue("Observation?subject:Patient=23"));
        Assert.Equal(new ReferenceValue("Patient", "23", null), OnlyValue("Observation?subject:Patient=Patient/23"));
        Assert.Equal(Severity.Error, Single("Observation?subject:Patient=Group/23", MessageCodes.BadValue).Severity);
        Assert.Equal(Severity.Error, Single("Patient?gender:Patient=23", MessageCodes.ModifierNotAllowed).Severity);
    }

    [Fact]
    public void Reference_above_and_below_read_references() =>
        Assert.Equal(new ReferenceValue("Location", "1", null), OnlyValue("Encounter?location:below=Location/1"));

    [Fact]
    public void Composite_parts_are_read_by_their_component()
    {
        Assert.Equal(
            new CompositeValue([new TokenValue("http://loinc.org", "8480-6"), new QuantityValue(Prefix.Lt, "60", null, null)]),
            OnlyValue("Observation?component-code-value-quantity=http://loinc.org|8480-6$lt60"));
        Assert.Equal(Severity.Error, Single("Group?characteristic-value=gender", MessageCodes.BadComposite).Severity);
        Assert.Equal(Severity.Error, Single("Group?characteristic-value=a$b$c", MessageCodes.BadComposite).Severity);
    }

    [Fact]
    public void Near_values()
    {
        Assert.Equal(new NearValue("-83.694810", "42.256500", "11.20", "km"), OnlyValue("Location?near=-83.694810|42.256500|11.20|km"));
        Assert.Equal(new NearValue("1", "2", null, "km"), OnlyValue("Location?near=1|2||km"));
        foreach (var bad in new[] { "1", "a|b", "91|0", "0|181", "1|2|far", "1|2|3|km|x" })
        {
            Assert.Equal(Severity.Error, Single("Location?near=" + bad, MessageCodes.BadNear).Severity);
        }
    }

    [Fact]
    public void Stu3_near_and_near_distance_join()
    {
        Assert.Equal(
            P("near", new NearValue("52.48", "-1.89", "10", "km")),
            Only("Location?near=52.48:-1.89&near-distance=10||km", FhirVersion.Stu3));
        Assert.Equal(
            P("near", new NearValue("52.48", "-1.89", "10", null)),
            Only("Location?near-distance=10&near=52.48:-1.89", FhirVersion.Stu3));
        Assert.Equal(Severity.Error, Single("Location?near=52.48|-1.89", MessageCodes.BadNear, FhirVersion.Stu3).Severity);
    }

    [Fact]
    public void List_values_that_start_with_a_dollar_sign_keep_it()
    {
        Assert.Equal(new TextValue("$current-allergies"), OnlyValue("AllergyIntolerance?_list=$current-allergies"));
        Assert.Equal(new TextValue("42"), OnlyValue("AllergyIntolerance?_list=42"));
    }

    [Fact]
    public void Empty_value_is_dropped_with_a_note()
    {
        var (request, messages) = Read("Patient?name=&gender=male");
        Assert.Equal(P("gender", new TokenValue(null, "male")), Assert.Single(request!.Criteria));
        var message = Assert.Single(messages);
        Assert.Equal((Severity.Note, MessageCodes.EmptyValue, 8, 5), (message.Severity, message.Code, message.Start, message.Length));

        Assert.Equal(P("gender", new TokenValue(null, "male"), new TokenValue(null, "female")), Only("Patient?gender=male,,female"));
        Assert.Single(Read("Patient?gender=male,,female").Messages, m => m.Code == MessageCodes.EmptyValue);
        Assert.Empty(ReadOk("Patient?_count=").Criteria);
    }

    // Names.
    [Fact]
    public void Has_with_a_chain_inside()
    {
        Assert.Equal(
            new ParameterCriterion([new HasStep("Observation", "patient"), new ChainStep("performer", null)], "name", null, [new TextValue("x")]),
            Only("Patient?_has:Observation:patient:performer.name=x"));
        Assert.Equal(
            new ParameterCriterion([new HasStep("Observation", "patient")], "code", Modifier.Text, [new TextValue("x")]),
            Only("Patient?_has:Observation:patient:code:text=x"));
    }

    // R149: the model allows a _has at any point of a path.
    [Fact]
    public void Has_after_a_chain()
    {
        Assert.Equal(
            new ParameterCriterion([new ChainStep("patient", null), new HasStep("Group", "member")], "_id", null, [new TokenValue(null, "102")]),
            Assert.Single(Read("Encounter?patient._has:Group:member:_id=102", FhirVersion.R5).Request!.Criteria));
        Assert.Equal(
            new ParameterCriterion(
                [new ChainStep("subject", "Patient"), new HasStep("Encounter", "patient"), new HasStep("Condition", "encounter"), new ChainStep("asserter", "Practitioner")],
                "name",
                Modifier.Exact,
                [new TextValue("x")]),
            Only("Observation?subject:Patient._has:Encounter:patient:_has:Condition:encounter:asserter:Practitioner.name:exact=x"));
    }

    [Theory]
    [InlineData("Observation?patient._has:Encounter:patient:status=planned")]
    [InlineData("Observation?patient._has:Encounter:patient:_id:missing=false")]
    [InlineData("Observation?subject:Patient._has:Encounter:patient:status=planned")]
    [InlineData("Observation?patient.general-practitioner:Practitioner._has:PractitionerRole:practitioner:role=x")]
    [InlineData("Observation?patient._has:Encounter:patient:_has:Observation:encounter:code=x")]
    [InlineData("Patient?_has:Observation:patient:specimen.patient._has:Encounter:patient:location.name=x")]
    [InlineData("Patient?_has:Observation:patient:specimen.patient._has:Observation:patient:specimen.patient._has:Observation:patient:code=x")]
    [InlineData("?_type=Observation,Encounter&patient._has:Encounter:patient:status=planned")]
    [InlineData("Patient/23/Observation?patient._has:Encounter:patient:status=planned")]
    [InlineData("Observation?patient._has:Encounter:patient:status=planned&_filter=status eq final")]
    public void Has_after_a_chain_reads_back_in_every_version(string query)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var (request, messages) = Read(query, version);
            Assert.DoesNotContain(request!.Criteria, c => c is RawCriterion);
            Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
            Assert.Equal(query, QueryWriter.Write(request).Readable);
            Assert.Equal(request, Read(QueryWriter.Write(request).Encoded, version).Request);
        }
    }

    [Theory]
    [InlineData("Observation?patient._has:Encountr:patient:status=x", "Encountr")]
    [InlineData("Observation?patient._has:Encounter:patiant:status=x", "patiant")]
    [InlineData("Observation?patient._has:Encounter:patient:statos=x", "statos")]
    [InlineData("Observation?patiant._has:Encounter:patient:status=x", "patiant")]
    public void An_unknown_name_around_a_has_after_a_chain_is_raw_with_a_warning(string query, string name)
    {
        var (request, messages) = Read(query);
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
        Assert.Contains(name, Assert.Single(messages, m => m.Code == MessageCodes.UnknownParameter).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Patient?_has:=x")]
    [InlineData("Patient?_has:Observation=x")]
    [InlineData("Patient?_has:Observation:patient=x")]
    [InlineData("Patient?_has:Observation:patient:=x")]
    [InlineData("Patient?_has=x")]
    [InlineData("Observation?patient._has=x")]
    [InlineData("Observation?patient._has:=x")]
    [InlineData("Observation?patient._has:Encounter=x")]
    [InlineData("Observation?patient._has:Encounter:patient=x")]
    [InlineData("Observation?patient._has:Encounter:patient:=x")]
    [InlineData("Observation?patient.._has:Encounter:patient:status=x")]
    [InlineData("Observation?patient:identifier._has:Encounter:patient:status=x")]
    [InlineData("Observation?code._has:Encounter:patient:status=x")]
    [InlineData("Observation?subject..name=x")]
    [InlineData("Observation?subject.=x")]
    [InlineData("Patient?name:=x")]
    [InlineData("Patient?name:exact:text=x")]
    [InlineData("Patient?:=x")]
    public void Malformed_names_are_raw_with_an_error(string query)
    {
        var (request, messages) = Read(query);
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
        Assert.Contains(messages, m => m.Severity == Severity.Error);
    }

    [Fact]
    public void Unknown_modifier_is_an_error()
    {
        var (request, _) = Read("Patient?name:sounds-like=x");
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
        Assert.Equal(Severity.Error, Single("Patient?name:sounds-like=x", MessageCodes.UnknownModifier).Severity);
    }

    [Fact]
    public void Misspelt_type_modifier_is_raw_with_an_unknown_parameter_warning()
    {
        var (request, messages) = Read("Observation?subject:Pateint=23");
        Assert.Equal(new RawCriterion("subject:Pateint", "23"), Assert.Single(request!.Criteria));
        var message = Assert.Single(messages);
        Assert.Equal((Severity.Warning, MessageCodes.UnknownParameter), (message.Severity, message.Code));
        Assert.Contains("Patient", message.Suggestions);

        var (other, otherMessages) = Read("Observation?subject:foo=23");
        Assert.IsType<RawCriterion>(Assert.Single(other!.Criteria));
        Assert.Equal(Severity.Error, Assert.Single(otherMessages, m => m.Code == MessageCodes.UnknownModifier).Severity);
    }

    [Fact]
    public void Chain_through_a_non_reference_is_an_error() =>
        Assert.Equal(Severity.Error, Single("Patient?name.family=x", MessageCodes.ChainNeedsReference).Severity);

    // Scope and options.
    [Fact]
    public void Type_goes_to_the_scope_and_repeats_join()
    {
        var request = ReadOk("?_id=1&_type=Patient,Observation&_type=Condition");
        Assert.Equal(new AllTypesScope(["Patient", "Observation", "Condition"]), request.Scope);
        Assert.Equal(P("_id", new TokenValue(null, "1")), Assert.Single(request.Criteria));
        Assert.Equal(Severity.Error, Single("Patient?_type=Observation", MessageCodes.TypeWithScope).Severity);
    }

    [Fact]
    public void Result_parameters_go_to_options_and_includes()
    {
        var request = ReadOk("Patient?_sort=name&_include=Patient:organization&_sort=-birthdate&_elements=id&_elements=name&_count=5");
        Assert.Empty(request.Criteria);
        Assert.Equal([new Include(false, false, "Patient", "organization", null)], request.Includes);
        Assert.Equal(new ResultOptions
        {
            Sort = [new SortKey("name", false, null), new SortKey("birthdate", true, null)],
            Elements = ["id", "name"],
            Count = 5,
        }, request.Options);
    }

    [Fact]
    public void Sort_with_a_modifier() =>
        Assert.Equal([new SortKey("name", true, Modifier.Text)], ReadOk("Patient?_sort=-name:text", FhirVersion.R5).Options.Sort);

    [Theory]
    [InlineData("_count=1&_count=2")]
    [InlineData("_summary=true&_summary=false")]
    [InlineData("_total=none&_total=none")]
    [InlineData("_format=json&_format=xml")]
    public void Other_repeated_options_are_an_error(string options)
    {
        var (request, messages) = Read("Patient?" + options);
        Assert.Equal(Severity.Error, Assert.Single(messages, m => m.Code == MessageCodes.RepeatedOption).Severity);
        Assert.Single(request!.Criteria.OfType<RawCriterion>());
    }

    [Theory]
    [InlineData("_count=ten")]
    [InlineData("_pretty=yes")]
    [InlineData("_maxresults=x")]
    public void Option_values_that_cannot_be_read_are_an_error(string option) =>
        Assert.Equal(Severity.Error, Single("Patient?" + option, MessageCodes.BadOptionValue, FhirVersion.R5).Severity);

    [Fact]
    public void Recurse_is_read_in_every_version_with_a_warning_outside_STU3()
    {
        Assert.True(Assert.Single(ReadOk("Patient?_include:recurse=Patient:link", FhirVersion.Stu3).Includes).Iterate);
        Assert.True(Assert.Single(ReadOk("Patient?_include:recurse=Patient:link").Includes).Iterate);
        Assert.Equal(Severity.Warning, Single("Patient?_include:recurse=Patient:link", MessageCodes.NotInVersion).Severity);
    }

    [Theory]
    [InlineData("Patient?_include=organization")]
    [InlineData("Patient?_include=Patient:organization:Organization:x")]
    [InlineData("Patient?_include:deep=Patient:organization")]
    public void Includes_that_cannot_be_read_are_an_error(string query)
    {
        var (request, messages) = Read(query);
        Assert.Contains(messages, m => m.Severity == Severity.Error);
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
    }

    // Bad input.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("GET")]
    [InlineData("GET ")]
    [InlineData("[base]")]
    [InlineData("?")]
    [InlineData("http://")]
    [InlineData("Patient?name=%")]
    [InlineData("Patient?name=%2")]
    [InlineData("Patient?name=%zz")]
    [InlineData("Patient?na%me=x")]
    [InlineData("Patient?name=%E0%A4")]
    [InlineData("Patient?name=%FF")]
    [InlineData("Patient?_has:")]
    [InlineData("Patient?_has:Observation:patient:_has:")]
    [InlineData("Observation?patient._has:")]
    [InlineData("Observation?patient._has:Encounter:patient:subject._has:")]
    [InlineData("Observation?._has:Encounter:patient:status=x")]
    [InlineData("Observation?patient._has:Encounter:patient:status=planned")]
    [InlineData("Patient?a=b=c")]
    [InlineData("Patient?&&")]
    [InlineData("Patient?&&name=x&&")]
    [InlineData(@"Patient?name=\")]
    [InlineData(@"Patient?name=a,\")]
    [InlineData(@"Patient?identifier=\|\")]
    [InlineData(@"\")]
    [InlineData("Patient?=")]
    [InlineData("Patient?=x")]
    [InlineData("Patient/23/*/x/y")]
    [InlineData("Patient/23/Procedure?_type=")]
    [InlineData("Group?characteristic-value=$")]
    [InlineData("Location?near=||||")]
    [InlineData("Observation?subject=Patient/")]
    [InlineData("Observation?subject=/")]
    [InlineData("Observation?subject=http://x|")]
    [InlineData("Patient?_sort=-")]
    [InlineData("Patient?_sort=,")]
    [InlineData("Patient?_sort=name:")]
    [InlineData("Patient?_include=::")]
    [InlineData("Patient?_count=99999999999999999999")]
    [InlineData("Patient?birthdate=gt")]
    [InlineData("Patient?birthdate=0000-01-01")]
    [InlineData("Patient?birthdate=9999-12-31T23:59:59.9999999999+14:00")]
    [InlineData("Observation?subject:Patient.subject:Patient.subject:Patient=x")]
    [InlineData("Patient?_has:Observation:patient:_has:Observation:patient:_has:Observation:patient:code=x")]
    public void Bad_input_never_throws(string query)
    {
        foreach (var version in Enum.GetValues<FhirVersion>())
        {
            var (request, messages) = Read(query, version);
            Assert.True(request is not null || messages.Any(m => m.Severity == Severity.Error));
            if (request is not null)
            {
                _ = QueryWriter.Write(request);
                Assert.Equal(
                    RequestValidator.Validate(request, FhirDefinitions.For(version)).Select(m => m.Code),
                    messages.Where(m => m.Start == 0 && m.Length == 0).Select(m => m.Code));
            }
        }
    }

    [Fact]
    public void Read_adds_the_validator_messages()
    {
        var (_, messages) = Read("Patient?gender=mail");
        var message = Assert.Single(messages);
        Assert.Equal((MessageCodes.UnknownCode, 0, 0), (message.Code, message.Start, message.Length));
    }

    [Fact]
    public void Null_arguments_throw()
    {
        Assert.Throws<ArgumentNullException>(() => QueryReader.Read(null!, R4));
        Assert.Throws<ArgumentNullException>(() => QueryReader.Read("Patient", null!));
    }
}
