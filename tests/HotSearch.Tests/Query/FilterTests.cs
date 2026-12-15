using System.Diagnostics;
using System.Text;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.Query;

public class FilterTests
{
    private static readonly FhirDefinitions R4 = FhirDefinitions.For(FhirVersion.R4);

    private static (SearchRequest? Request, IReadOnlyList<Message> Messages) Read(string query) => QueryReader.Read(query, R4);

    private static FilterExpression ReadFilter(string query)
    {
        var (request, messages) = Read(query);
        Assert.DoesNotContain(messages, m => m.Severity == Severity.Error);
        return Assert.IsType<FilterCriterion>(Assert.Single(request!.Criteria)).Expression;
    }

    private static FilterExpression Parse(string filter)
    {
        var (expression, problem) = FilterReader.Read(filter);
        Assert.Null(problem);
        return expression!;
    }

    private static FilterProblem Problem(string filter)
    {
        var (expression, problem) = FilterReader.Read(filter);
        Assert.Null(expression);
        return problem!;
    }

    private static IReadOnlyList<Message> Check(string query)
    {
        var (request, messages) = Read(query);
        Assert.IsType<FilterCriterion>(Assert.Single(request!.Criteria));
        return messages;
    }

    private static Message One(string query, string code) => Assert.Single(Check(query), m => m.Code == code);

    private static FilterTest T(string path, FilterOperator op, string value, bool quoted = false) =>
        new([.. path.Split('.').Select(c => new FilterPathStep(c, null))], op, value, quoted);

    private static FilterPathStep S(string code, FilterExpression? where = null) => new(code, where);

    // Every example of the R4 _filter page and of the _filter section of the R4 search page.
    public static TheoryData<string, string> PageExamples() => new()
    {
        { "Patient", "name co \"pet\"" },
        { "Patient", "given eq \"peter\" and birthdate ge 2014-10-10" },
        { "Observation", "code eq http://loinc.org|1234-5" },
        { "Observation", "subject.name co \"pet\"" },
        { "Observation", "related[type eq \"has-component\"].target pr true" },
        { "Observation", "related[type eq has-component].target re Observation/4" },
        { "Observation", "related[type eq has-component].target re url" },
        { "Observation", "code eq http://loinc.org|1234-5 and subject.name co \"peter\"" },
    };

    [Theory]
    [MemberData(nameof(PageExamples))]
    public void Page_examples_read_check_and_write_back_unchanged(string type, string filter)
    {
        var query = $"{type}?_filter={filter}";
        var (request, messages) = Read(query);
        Assert.Empty(messages);
        Assert.IsType<FilterCriterion>(Assert.Single(request!.Criteria));
        var written = QueryWriter.Write(request);
        Assert.Equal(query, written.Readable);

        var (again, againMessages) = Read(written.Encoded);
        Assert.Empty(againMessages);
        Assert.Equal(request, again);
    }

    [Fact]
    public void Page_examples_read_as_the_model()
    {
        Assert.Equal(T("name", FilterOperator.Co, "pet", true), ReadFilter("Patient?_filter=name co \"pet\""));
        Assert.Equal(
            new FilterAnd(T("given", FilterOperator.Eq, "peter", true), T("birthdate", FilterOperator.Ge, "2014-10-10")),
            ReadFilter("Patient?_filter=given eq \"peter\" and birthdate ge 2014-10-10"));
        Assert.Equal(T("code", FilterOperator.Eq, "http://loinc.org|1234-5"), ReadFilter("Observation?_filter=code eq http://loinc.org|1234-5"));
        Assert.Equal(T("subject.name", FilterOperator.Co, "pet", true), ReadFilter("Observation?_filter=subject.name co \"pet\""));
        Assert.Equal(
            new FilterTest([S("related", T("type", FilterOperator.Eq, "has-component", true)), S("target")], FilterOperator.Pr, "true", false),
            ReadFilter("Observation?_filter=related[type eq \"has-component\"].target pr true"));
        Assert.Equal(
            new FilterTest([S("related", T("type", FilterOperator.Eq, "has-component")), S("target")], FilterOperator.Re, "Observation/4", false),
            ReadFilter("Observation?_filter=related[type eq has-component].target re Observation/4"));
    }

    // R63.
    [Fact]
    public void Filter_that_cannot_be_read_stays_raw_with_bad_filter()
    {
        var (request, messages) = Read("Patient?_filter=name co");
        Assert.Equal(new RawCriterion("_filter", "name co"), Assert.Single(request!.Criteria));
        var message = Assert.Single(messages);
        Assert.Equal((Severity.Error, "bad-filter"), (message.Severity, message.Code));
        Assert.Contains("character 8", message.Text, StringComparison.Ordinal);
        Assert.Contains("value", message.Text, StringComparison.Ordinal);
        Assert.Equal((8, 15), (message.Start, message.Length));
    }

    [Fact]
    public void Problem_names_what_was_expected_and_where()
    {
        var problem = Problem("name co \"pet\" xor gender eq male");
        Assert.Equal(14, problem.Position);
        Assert.Contains("character 15", problem.Text, StringComparison.Ordinal);
        Assert.Contains("and", problem.Text, StringComparison.Ordinal);
        Assert.Contains("or", problem.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_filters_are_separate_criteria()
    {
        var (request, messages) = Read("Patient?_filter=name co a&_filter=gender eq male");
        Assert.Empty(messages);
        Assert.Equal(
            [new FilterCriterion(T("name", FilterOperator.Co, "a")), new FilterCriterion(T("gender", FilterOperator.Eq, "male"))],
            request!.Criteria);
        Assert.Equal("Patient?_filter=name co a&_filter=gender eq male", QueryWriter.Write(request).Readable);
    }

    // R64.
    [Theory]
    [InlineData("gender eq male and active eq true or name co x", "(gender eq male and active eq true) or name co x")]
    [InlineData("gender eq male or active eq true and name co x", "(gender eq male or active eq true) and name co x")]
    [InlineData("gender eq male and active eq true and name co x", "gender eq male and active eq true and name co x")]
    [InlineData("gender eq male or active eq true or name co x", "gender eq male or active eq true or name co x")]
    [InlineData("gender eq male and (active eq true or name co x)", "gender eq male and (active eq true or name co x)")]
    [InlineData("gender eq male and (active eq true and name co x)", "gender eq male and (active eq true and name co x)")]
    [InlineData("(gender eq male and active eq true) and name co x", "gender eq male and active eq true and name co x")]
    [InlineData("((name eq a))", "name eq a")]
    [InlineData("not(name eq a)", "not (name eq a)")]
    [InlineData("not (name eq a or name eq b) and gender eq male", "not (name eq a or name eq b) and gender eq male")]
    [InlineData("  name \t co   \"pet\"  ", "name co \"pet\"")]
    [InlineData("( name eq a )and(gender eq male)", "name eq a and gender eq male")]
    [InlineData("name EQ a AND gender Eq male", "name eq a and gender eq male")]
    [InlineData("NOT (name eq a) Or name pr TRUE", "not (name eq a) or name pr TRUE")]
    [InlineData("general-practitioner[name sw \"Joe\"].address-state sw \"MN\"", "general-practitioner[name sw \"Joe\"].address-state sw \"MN\"")]
    [InlineData("general-practitioner[ name sw \"Joe\" and address-city eq x ].address-state sw \"MN\"", "general-practitioner[name sw \"Joe\" and address-city eq x].address-state sw \"MN\"")]
    public void Writes_with_the_same_meaning(string filter, string written)
    {
        var expression = Parse(filter);
        Assert.Equal(written, FilterWriter.Write(expression));
        Assert.Equal(expression, Parse(written));
    }

    [Fact]
    public void And_and_or_have_one_precedence_and_read_left_to_right()
    {
        Assert.Equal(
            new FilterOr(new FilterAnd(T("a", FilterOperator.Eq, "1"), T("b", FilterOperator.Eq, "2")), T("c", FilterOperator.Eq, "3")),
            Parse("a eq 1 and b eq 2 or c eq 3"));
        Assert.Equal(
            new FilterAnd(new FilterOr(T("a", FilterOperator.Eq, "1"), T("b", FilterOperator.Eq, "2")), T("c", FilterOperator.Eq, "3")),
            Parse("a eq 1 or b eq 2 and c eq 3"));
        Assert.Equal(
            new FilterAnd(T("a", FilterOperator.Eq, "1"), new FilterOr(T("b", FilterOperator.Eq, "2"), T("c", FilterOperator.Eq, "3"))),
            Parse("a eq 1 and (b eq 2 or c eq 3)"));
        Assert.Equal(new FilterNot(T("a", FilterOperator.Eq, "1")), Parse("not (a eq 1)"));
    }

    [Fact]
    public void Quoted_is_kept()
    {
        Assert.Equal(T("name", FilterOperator.Eq, "pet"), Parse("name eq pet"));
        Assert.Equal(T("name", FilterOperator.Eq, "pet", true), Parse("name eq \"pet\""));
        Assert.Equal("name eq pet", FilterWriter.Write(T("name", FilterOperator.Eq, "pet")));
        Assert.Equal("name eq \"pet\"", FilterWriter.Write(T("name", FilterOperator.Eq, "pet", true)));
        Assert.NotEqual(Parse("name eq pet"), Parse("name eq \"pet\""));
    }

    [Theory]
    [InlineData("name eq \"a \\\"b\\\" c\\\\d\"", "a \"b\" c\\d", "name eq \"a \\\"b\\\" c\\\\d\"")]
    [InlineData("name eq \"caf\\u00e9\"", "café", "name eq \"café\"")]
    [InlineData("name eq \"a\\nb\\tc\"", "a\nb\tc", "name eq \"a\\nb\\tc\"")]
    [InlineData("name eq \"a\\/b\"", "a/b", "name eq \"a/b\"")]
    [InlineData("name eq \"x) or (y\"", "x) or (y", "name eq \"x) or (y\"")]
    [InlineData("name eq \"]\"", "]", "name eq \"]\"")]
    [InlineData("name eq \"\"", "", "name eq \"\"")]
    [InlineData("name eq \"\\u0001\"", "\u0001", "name eq \"\\u0001\"")]
    public void Strings_use_JSON_quoting(string filter, string value, string written)
    {
        var test = Assert.IsType<FilterTest>(Parse(filter));
        Assert.Equal(value, test.Value);
        Assert.True(test.Quoted);
        Assert.Equal(written, FilterWriter.Write(test));
        Assert.Equal(test, Parse(written));
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("a)")]
    [InlineData("a]")]
    [InlineData("")]
    [InlineData("\"a")]
    [InlineData("a\u00a0b")]
    public void Value_that_cannot_be_a_token_is_written_in_quotes(string value)
    {
        ValueIsWrittenInQuotes(value);
    }

    [Fact]
    public void Half_of_a_surrogate_pair_is_written_as_an_escape()
    {
        // Not in InlineData, which cannot carry half of a pair.
        ValueIsWrittenInQuotes("a\ud800b");
        ValueIsWrittenInQuotes("\udc00");
        Assert.Equal("name eq \"a\\ud800b\"", FilterWriter.Write(T("name", FilterOperator.Eq, "a\ud800b")));
        Assert.Equal("name eq \ud83d\ude00", FilterWriter.Write(T("name", FilterOperator.Eq, "\ud83d\ude00")));
    }

    private static void ValueIsWrittenInQuotes(string value)
    {
        var written = FilterWriter.Write(T("name", FilterOperator.Eq, value));
        Assert.StartsWith("name eq \"", written, StringComparison.Ordinal);
        Assert.Equal(T("name", FilterOperator.Eq, value, true), Parse(written));
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(T("name", FilterOperator.Eq, value))], [], new ResultOptions());
        var query = QueryWriter.Write(request);
        var (again, _) = Read(query.Encoded);
        Assert.Equal(new FilterCriterion(T("name", FilterOperator.Eq, value, true)), Assert.Single(again!.Criteria));
    }

    [Theory]
    [InlineData("name eq a(b", "a(b")]
    [InlineData("name eq a\"b", "a\"b")]
    [InlineData("name eq a[b", "a[b")]
    [InlineData("name eq \u00e9t\u00e9", "\u00e9t\u00e9")]
    [InlineData("name eq and", "and")]
    [InlineData("name eq not", "not")]
    [InlineData("code eq a\\|b|c", "a\\|b|c")]
    [InlineData("name eq a,b", "a,b")]
    public void Tokens_keep_every_character_but_space_and_closing_brackets(string filter, string value)
    {
        var test = Assert.IsType<FilterTest>(Parse(filter));
        Assert.Equal((value, false), (test.Value, test.Quoted));
        Assert.Equal(filter, FilterWriter.Write(test));
    }

    [Fact]
    public void Encoded_is_correct_for_a_URL_and_reads_back()
    {
        var filter = "name co \"a&b#c+d%e=f g\" and birthdate ge 2014-10-10T10:00:00+10:00 or code eq x|y,z$w";
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(Parse(filter))], [], new ResultOptions());
        var query = QueryWriter.Write(request);
        Assert.DoesNotContain(' ', query.Encoded);
        Assert.DoesNotContain('"', query.Encoded);
        Assert.DoesNotContain('&', query.Encoded);
        Assert.Equal(request.Criteria, Read(query.Encoded).Request!.Criteria);
        Assert.Equal(request.Criteria, Read(query.Readable).Request!.Criteria);
        Assert.Equal(request.Criteria, Read("Patient?" + query.PostBody).Request!.Criteria);
    }

    [Fact]
    public void Readable_plus_before_a_time_zone_in_a_filter_is_a_plus()
    {
        var expression = ReadFilter("Patient?_filter=birthdate ge 2014-10-10T10:00:00+10:00 and name eq a");
        Assert.Equal(
            new FilterAnd(T("birthdate", FilterOperator.Ge, "2014-10-10T10:00:00+10:00"), T("name", FilterOperator.Eq, "a")),
            expression);
        Assert.Equal(
            T("birthdate", FilterOperator.Ge, "2014-10-10T10:00:00+10:00"),
            Assert.IsType<FilterNot>(ReadFilter("Patient?_filter=not (birthdate ge 2014-10-10T10:00:00+10:00)")).Inner);
        Assert.Equal(T("name", FilterOperator.Eq, "a"), ReadFilter("Patient?_filter=name+eq+a"));
    }

    [Fact]
    public void Built_in_code_writes_and_reads_back()
    {
        FilterExpression expression = new FilterOr(
            new FilterAnd(
                new FilterTest([S("general-practitioner", new FilterTest([S("name")], FilterOperator.Sw, "Joe", true)), S("address-state")], FilterOperator.Sw, "MN", true),
                new FilterNot(T("gender", FilterOperator.Eq, "male"))),
            T("birthdate", FilterOperator.Gt, "1980"));
        var written = FilterWriter.Write(expression);
        Assert.Equal("(general-practitioner[name sw \"Joe\"].address-state sw \"MN\" and not (gender eq male)) or birthdate gt 1980", written);
        Assert.Equal(expression, Parse(written));
        Assert.Equal(written, expression.ToString());
        Assert.Empty(RequestValidator.Validate(
            new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(expression)], [], new ResultOptions()), R4));
    }

    // R65.
    [Theory]
    [InlineData("Patient?_filter=nmae co x", "name")]
    [InlineData("Observation?_filter=subject.nmae co x", "name")]
    [InlineData("Patient?_filter=general-practitioner[nmae eq x].address-state eq y", "name")]
    [InlineData("Patient?_filter=general-practitioner[name eq x].address-stat eq y", "address-state")]
    [InlineData("Patient?_filter=name eq x and (gender eq male or birthdat gt 2000)", "birthdate")]
    [InlineData("Observation?_filter=related[typ eq has-component].target pr true", "type")]
    [InlineData("Observation?_filter=related[type eq has-component].targe pr true", "target")]
    public void Unknown_parameter_is_a_warning_with_a_suggestion(string query, string suggestion)
    {
        var message = One(query, "unknown-parameter");
        Assert.Equal(Severity.Warning, message.Severity);
        Assert.Contains(suggestion, message.Suggestions);
    }

    [Theory]
    [InlineData("Observation?_filter=subject.gender eq male")]
    [InlineData("Observation?_filter=subject.name co \"pet\" and subject.birthdate lt 2000")]
    [InlineData("Patient?_filter=general-practitioner[name sw \"Joe\"].address-state sw \"MN\"")]
    [InlineData("Patient?_filter=_id eq 23 or _lastUpdated gt 2020")]
    [InlineData("?_type=Patient,Practitioner&_filter=name co a")]
    [InlineData("?_filter=_id eq 23")]
    [InlineData("Group?_filter=characteristic eq x")]
    [InlineData("Group?_filter=characteristic[code eq x].value eq y")]
    [InlineData("DocumentReference?_filter=relatesTo[code eq replaces].target re DocumentReference/1")]
    [InlineData("ServiceRequest?_filter=item[code eq x].status eq active")]
    [InlineData("ServiceRequest?_filter=item-event[status eq x].actor re Practitioner/1")]
    [InlineData("Patient?_filter=birthdate po 2000")]
    [InlineData("Patient?_filter=name gt m and name sw a and name ew z and name ne x")]
    [InlineData("Patient?_filter=gender in http://x/vs and gender ni http://y/vs and gender ss male and gender sb male")]
    [InlineData("Patient?_filter=general-practitioner re Practitioner/1 and general-practitioner pr false")]
    [InlineData("Observation?_filter=value-quantity co 5 and value-quantity gt 5.4|http://unitsofmeasure.org|mg")]
    [InlineData("Patient?_filter=gender ap x and gender sa y and gender eb z")]
    [InlineData("Patient?_filter=gender eq MALE and gender eq http://hl7.org/fhir/administrative-gender|male")]
    [InlineData("Patient?_filter=gender eq \"female\"")]
    [InlineData("Patient?_filter=name pr TRUE and gender pr False")]
    [InlineData("RiskAssessment?_filter=probability gt 0.5 and probability co 1e2")]
    [InlineData("Patient?_filter=birthdate ge 2014-10-10T10:00:00Z")]
    [InlineData("Patient?_filter=_text co x and _profile eq http://x and _has eq y")]
    public void Valid_filters_have_no_errors_or_warnings(string query)
    {
        Assert.Empty(Check(query));
    }

    [Theory]
    [InlineData("Patient?_filter=gender co male")]
    [InlineData("Patient?_filter=gender gt male")]
    [InlineData("Patient?_filter=gender re male")]
    [InlineData("Patient?_filter=name re x")]
    [InlineData("Patient?_filter=name in http://x/vs")]
    [InlineData("Patient?_filter=name po 2000")]
    [InlineData("Observation?_filter=subject eq Patient/1")]
    [InlineData("Observation?_filter=subject co Patient/1")]
    [InlineData("Patient?_filter=birthdate sw 2000")]
    [InlineData("Patient?_filter=birthdate ss 2000")]
    [InlineData("RiskAssessment?_filter=probability ew 5")]
    [InlineData("Observation?_filter=value-quantity sw 5")]
    [InlineData("Observation?_filter=value-quantity po 5")]
    [InlineData("Observation?_filter=subject.gender co male")]
    [InlineData("Patient?_filter=general-practitioner[name re x].address-state eq y")]
    [InlineData("DocumentReference?_filter=relatesTo[code co x].target re DocumentReference/1")]
    public void Operator_must_fit_the_parameter_type(string query)
    {
        var message = One(query, "bad-filter-operator");
        Assert.Equal(Severity.Error, message.Severity);
    }

    [Fact]
    public void Operator_message_names_the_operator_the_parameter_and_its_type()
    {
        var message = One("Observation?_filter=subject eq Patient/1", "bad-filter-operator");
        Assert.Contains("eq", message.Text, StringComparison.Ordinal);
        Assert.Contains("subject", message.Text, StringComparison.Ordinal);
        Assert.Contains("reference", message.Text, StringComparison.Ordinal);
        Assert.Contains("re", message.Suggestions);
    }

    [Theory]
    [InlineData("Patient?_filter=gender eq mail", "unknown-code")]
    [InlineData("Patient?_filter=gender ne x|mail", "unknown-code")]
    [InlineData("Observation?_filter=subject.gender eq mail", "unknown-code")]
    [InlineData("DocumentReference?_filter=relatesTo[code eq bogus].target re DocumentReference/1", "unknown-code")]
    [InlineData("Patient?_filter=birthdate ge 2014-13-01", "bad-date")]
    [InlineData("Patient?_filter=birthdate ge ge2014", "bad-date")]
    [InlineData("Patient?_filter=birthdate co \"May 2014\"", "bad-date")]
    [InlineData("RiskAssessment?_filter=probability gt high", "bad-number")]
    [InlineData("Observation?_filter=value-quantity gt ge5", "bad-number")]
    [InlineData("Observation?_filter=value-quantity gt 5|mg", "bad-value")]
    [InlineData("Patient?_filter=gender eq a|b|c", "bad-value")]
    [InlineData("Patient?_filter=name pr yes", "bad-value")]
    [InlineData("Patient?_filter=birthdate pr 2000", "bad-value")]
    [InlineData("Patient?_filter=name.given eq x", "chain-needs-reference")]
    [InlineData("Patient?_filter=name[given eq x].family eq y", "chain-needs-reference")]
    [InlineData("Observation?_filter=related.target pr true", "bad-filter")]
    [InlineData("Observation?_filter=related[type eq x] pr true", "bad-filter")]
    public void Values_and_paths_are_checked(string query, string code)
    {
        var (request, messages) = Read(query);
        Assert.NotNull(request);
        var message = Assert.Single(messages, m => m.Code == code);
        Assert.Equal(Severity.Error, message.Severity);
    }

    [Fact]
    public void Fixed_code_suggests_the_closest_codes()
    {
        Assert.Contains("male", One("Patient?_filter=gender eq mail", "unknown-code").Suggestions);
    }

    [Fact]
    public void Filter_only_parameter_without_filter_and_chain_is_an_error()
    {
        var message = One("Observation?_filter=related.target pr true", "bad-filter");
        Assert.Contains("related", message.Text, StringComparison.Ordinal);
        Assert.IsType<FilterCriterion>(Assert.Single(Read("Observation?_filter=related.target pr true").Request!.Criteria));
    }

    [Fact]
    public void Filter_built_in_code_with_a_bad_path_is_an_error()
    {
        static IReadOnlyList<Message> Validate(FilterExpression expression) => RequestValidator.Validate(
            new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(expression)], [], new ResultOptions()), R4);

        Assert.Single(Validate(new FilterTest([], FilterOperator.Eq, "x", false)), m => m.Code == "bad-filter");
        Assert.Single(Validate(T("na me", FilterOperator.Eq, "x")), m => m.Code == "bad-filter");
        Assert.Single(Validate(T("subject:Patient", FilterOperator.Eq, "x")), m => m.Code == "bad-filter");
        Assert.Single(Validate(new FilterTest([S("name", T("given", FilterOperator.Eq, "x"))], FilterOperator.Eq, "x", false)), m => m.Code == "bad-filter");
    }

    [Fact]
    public void Validator_messages_are_about_the_filter_criterion()
    {
        var request = new SearchRequest(
            FhirVersion.R4,
            new TypeScope("Patient"),
            [new ParameterCriterion([], "name", null, [new TextValue("x")]), new FilterCriterion(T("gender", FilterOperator.Co, "male"))],
            [],
            new ResultOptions());
        var (_, source) = Assert.Single(RequestValidator.ValidateWithSources(request, R4));
        Assert.Equal(1, source.Criterion);
    }

    // Text that is not a filter, or nearly one.
    [Theory]
    [InlineData("", 0)]
    [InlineData("   ", 3)]
    [InlineData("name", 4)]
    [InlineData("name co", 7)]
    [InlineData("name co ", 8)]
    [InlineData("co \"pet\"", 3)]
    [InlineData("name=pet", 4)]
    [InlineData("name co \"pet\" and", 17)]
    [InlineData("name co \"pet\" and ", 18)]
    [InlineData("(name co x", 10)]
    [InlineData("name co x)", 9)]
    [InlineData("name co x]", 9)]
    [InlineData("(name co x]", 10)]
    [InlineData("name[given eq x eq y", 16)]
    [InlineData("name[given eq x] eq z", 16)]
    [InlineData("name[given eq x]", 16)]
    [InlineData("name. eq x", 5)]
    [InlineData(".name eq x", 0)]
    [InlineData("name..given eq x", 5)]
    [InlineData("name[] .given eq x", 5)]
    [InlineData("name eq x y", 10)]
    [InlineData("name zz x", 5)]
    [InlineData("name eqx", 5)]
    [InlineData("name eq\"x\"", 5)]
    [InlineData("name co \"pet\"and gender eq male", 13)]
    [InlineData("name co \"pet", 8)]
    [InlineData("name co \"p\\xet\"", 10)]
    [InlineData("name co \"p\\u12\"", 10)]
    [InlineData("name co \"a\tb\"", 10)]
    [InlineData("not name eq x", 4)]
    [InlineData("not", 3)]
    [InlineData("not (name eq x", 14)]
    [InlineData("name:exact eq x", 4)]
    [InlineData("subject:Patient.name eq x", 7)]
    [InlineData("1name eq x", 0)]
    [InlineData("n\u00e4me eq x", 1)]
    [InlineData("name eq x or", 12)]
    [InlineData("name eq x xor y", 10)]
    [InlineData("name eq x andgender eq y", 10)]
    [InlineData("()", 1)]
    [InlineData("name eq x and ()", 15)]
    [InlineData("name ne x &&", 10)]
    public void Not_a_filter(string filter, int position)
    {
        var problem = Problem(filter);
        Assert.Equal(position, problem.Position);
        Assert.Contains($"character {position + 1}", problem.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("name eq x)", ")")]
    [InlineData("name eq x and", "after and")]
    [InlineData("name eq", "value")]
    [InlineData("name zz x", "operator")]
    [InlineData("not name eq x", "not (")]
    [InlineData("name co \"pet", "closing quote")]
    [InlineData("name[given eq x] eq z", ".")]
    public void Problem_says_what_was_expected(string filter, string expected)
    {
        Assert.Contains(expected, Problem(filter).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not eq x", "not")]
    [InlineData("and eq x", "and")]
    public void Keywords_are_names_or_values_where_they_cannot_be_keywords(string filter, string word)
    {
        var expression = Parse(filter);
        Assert.Contains(word, FilterWriter.Write(expression), StringComparison.Ordinal);
        Assert.Equal(expression, Parse(FilterWriter.Write(expression)));
    }

    [Fact]
    public void Value_with_brackets_inside_a_token_is_not_a_bracket()
    {
        Assert.Equal(new FilterTest([S("name")], FilterOperator.Eq, "not", false), Assert.IsType<FilterAnd>(Parse("name eq not and (x eq y)")).Left);
        Assert.NotNull(Problem("name eq not (x)").Text);
    }

    // R66.
    [Fact]
    public void Hundred_levels_of_brackets_read_and_one_more_is_bad_filter()
    {
        static string Nest(int depth, string open, string close) =>
            string.Concat(Enumerable.Repeat(open, depth)) + "name eq x" + string.Concat(Enumerable.Repeat(close, depth));

        Assert.Equal(T("name", FilterOperator.Eq, "x"), Parse(Nest(100, "(", ")")));
        Assert.Contains("100", Problem(Nest(101, "(", ")")).Text, StringComparison.Ordinal);
        Assert.NotNull(Parse(Nest(100, "not (", ")")));
        Assert.Contains("100", Problem(Nest(101, "not (", ")")).Text, StringComparison.Ordinal);

        var brackets = new StringBuilder();
        for (var i = 0; i < 100; i++)
        {
            brackets.Append("general-practitioner[");
        }

        var deep = brackets + "name eq x" + string.Concat(Enumerable.Repeat("].name eq x", 100));
        Assert.NotNull(Parse(deep));
        Assert.Contains("100", Problem("(" + deep + ")").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Very_deep_brackets_are_bad_filter_and_quick()
    {
        var watch = Stopwatch.StartNew();
        var (request, messages) = Read("Patient?_filter=" + new string('(', 100_000) + "name eq x" + new string(')', 100_000));
        Assert.IsType<RawCriterion>(Assert.Single(request!.Criteria));
        Assert.Single(messages, m => m.Code == "bad-filter");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("and")]
    [InlineData("or")]
    public void Chain_of_5000_tests_reads_checks_compares_and_writes(string op)
    {
        var filter = string.Join($" {op} ", Enumerable.Range(0, 5000).Select(i => i % 2 == 0 ? $"name co \"n{i}\"" : $"gender eq male"));
        var query = "Patient?_filter=" + filter;
        var watch = Stopwatch.StartNew();
        var (request, messages) = Read(query);
        Assert.Empty(messages);
        var expression = Assert.IsType<FilterCriterion>(Assert.Single(request!.Criteria)).Expression;
        var (again, _) = Read(query);
        Assert.Equal(request, again);
        Assert.Equal(request.GetHashCode(), again!.GetHashCode());
        Assert.Equal(query, QueryWriter.Write(request).Readable);
        Assert.Equal(filter, expression.ToString());
        Assert.NotEqual(expression, Parse(filter + $" {op} name eq x"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Fact]
    public void Deep_trees_built_in_code_compare_and_write()
    {
        FilterExpression left = T("name", FilterOperator.Eq, "0");
        FilterExpression right = T("name", FilterOperator.Eq, "0");
        FilterExpression nots = T("name", FilterOperator.Eq, "0");
        for (var i = 1; i < 20_000; i++)
        {
            left = new FilterAnd(left, T("name", FilterOperator.Eq, "x"));
            right = new FilterOr(T("name", FilterOperator.Eq, "x"), right);
            nots = new FilterNot(nots);
        }

        Assert.True(left.Equals(new FilterAnd(((FilterAnd)left).Left, T("name", FilterOperator.Eq, "x"))));
        Assert.Equal(left.GetHashCode(), new FilterAnd(((FilterAnd)left).Left, T("name", FilterOperator.Eq, "x")).GetHashCode());
        Assert.NotEqual(left, right);
        Assert.False(right.Equals(new FilterOr(T("name", FilterOperator.Eq, "y"), ((FilterOr)right).Right)));
        Assert.StartsWith("name eq x or (name eq x or (", FilterWriter.Write(right), StringComparison.Ordinal);
        Assert.StartsWith("not (not (", nots.ToString(), StringComparison.Ordinal);
        Assert.Equal(nots, new FilterNot(((FilterNot)nots).Inner));

        // The reader refuses more than 100 levels, so the right-nested tree is bad-filter, not a different filter.
        Assert.NotNull(Problem(FilterWriter.Write(right)));

        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(right), new FilterCriterion(nots)], [], new ResultOptions());
        Assert.Empty(RequestValidator.Validate(request, R4));
        Assert.NotNull(QueryWriter.Write(request));
    }

    [Fact]
    public void Random_text_never_throws()
    {
        var random = new Random(12345);
        const string Alphabet = "ab ()[]\".\\uen qrotdg0123-_|,$&%+\t\u00e9";
        for (var i = 0; i < 20_000; i++)
        {
            var length = random.Next(0, 30);
            var chars = new char[length];
            for (var j = 0; j < length; j++)
            {
                chars[j] = Alphabet[random.Next(Alphabet.Length)];
            }

            var text = new string(chars);
            var (expression, problem) = FilterReader.Read(text);
            Assert.True(expression is null != problem is null, text);
            if (expression is not null)
            {
                // Whatever reads, writes back to the same model.
                Assert.Equal(expression, Parse(FilterWriter.Write(expression)));
            }
            else
            {
                Assert.InRange(problem!.Position, 0, text.Length);
            }

            _ = QueryReader.Read("Patient?_filter=" + Uri.EscapeDataString(text), R4);
        }
    }

    // Fix round 1, finding 1 (R104): in a _filter, a readable + is a plus only directly after a time, outside a string.
    [Theory]
    [InlineData("Patient?_filter=name+eq+\"Ward+7+10:30+b\"", "name eq \"Ward 7 10:30 b\"")]
    [InlineData("Patient?_filter=name+eq+%22Ward+7+10:30+b%22", "name eq \"Ward 7 10:30 b\"")]
    [InlineData("Patient?_filter=name+eq+%22T10:30+b%22", "name eq \"T10:30 b\"")]
    [InlineData("Patient?_filter=name+eq+\"2014-10-10T10:00:00+10:00\"", "name eq \"2014-10-10T10:00:00 10:00\"")]
    [InlineData("Patient?_filter=name+eq+\"2014-10-10T10:00:00%2B10:00\"", "name eq \"2014-10-10T10:00:00+10:00\"")]
    [InlineData("Patient?_filter=name+eq+\"a\\\"T10:30+b\"+and+birthdate+ge+2014-10-10T10:30+01:00", "name eq \"a\\\"T10:30 b\" and birthdate ge 2014-10-10T10:30+01:00")]
    [InlineData("Patient?_filter=name+eq+%22a%5C%22T10:30+b%22+and+birthdate+ge+2014-10-10T10:30+01:00", "name eq \"a\\\"T10:30 b\" and birthdate ge 2014-10-10T10:30+01:00")]
    [InlineData("Patient?_filter=birthdate+ge+2014-10-10T10:00:00+10:00+and+name+eq+a", "birthdate ge 2014-10-10T10:00:00+10:00 and name eq a")]
    [InlineData("Patient?_filter=birthdate+ge+2014-10-10T10:00:00.123+10:00", "birthdate ge 2014-10-10T10:00:00.123+10:00")]
    [InlineData("Patient?_filter=birthdate ge 2014-10-10T10:00+10:00", "birthdate ge 2014-10-10T10:00+10:00")]
    [InlineData("Patient?_filter=general-practitioner[_lastUpdated+gt+2020-01-01T10:00+01:00].name+eq+x", "general-practitioner[_lastUpdated gt 2020-01-01T10:00+01:00].name eq x")]
    [InlineData("Patient?_filter=not+(birthdate+ge+2014-10-10T10:00+10:00)", "not (birthdate ge 2014-10-10T10:00+10:00)")]
    [InlineData("Patient?_filter=name+eq+a+7+10:30", "name eq a 7 10:30")]
    [InlineData("Patient?_filter=name+eq+a(\"b+and+birthdate+ge+2014-10-10T10:00+01:00", "name eq a(\"b and birthdate ge 2014-10-10T10:00+01:00")]
    [InlineData("Patient?_filter=name+eq+a[\"b+and+birthdate+ge+2014-10-10T10:00+01:00", "name eq a[\"b and birthdate ge 2014-10-10T10:00+01:00")]
    [InlineData("Patient?_filter=name+eq+a+\"b\"+and+birthdate+ge+2014-10-10T10:00+01:00", "name eq a \"b\" and birthdate ge 2014-10-10T10:00+01:00")]
    [InlineData("Patient?_filter=general-practitioner[name+eq+\"x+T10:00+y\"].name+eq+z", "general-practitioner[name eq \"x T10:00 y\"].name eq z")]
    [InlineData("Patient?_filter=(name+eq+\"x+T10:00+y\")+and+birthdate+ge+2014-10-10T10:00+01:00", "name eq \"x T10:00 y\" and birthdate ge 2014-10-10T10:00+01:00")]
    [InlineData("Patient?_filter=not+(name+eq+%22x+T10:00+y%22)", "not (name eq \"x T10:00 y\")")]
    [InlineData("Patient?_filter=name+eq+a\"b+and+birthdate+ge+2014-10-10T10:30+01:00", "name eq a\"b and birthdate ge 2014-10-10T10:30+01:00")]
    [InlineData("Patient?_filter=name+eq+2014+10:00", "name eq 2014 10:00")]
    public void Readable_plus_in_a_filter_is_a_space_except_after_a_time(string query, string filter)
    {
        var (request, _) = Read(query);
        var criterion = Assert.Single(request!.Criteria);
        var text = criterion switch
        {
            FilterCriterion f => FilterWriter.Write(f.Expression),
            RawCriterion r => r.Value,
            _ => throw new InvalidOperationException(),
        };
        Assert.Equal(filter, text);
    }

    // Fix round 1, finding 2 (R64, R66): what is written from a filter that was read reads back.
    [Fact]
    public void Filter_read_at_the_limit_writes_text_that_reads_back()
    {
        static string Nest(int depth, string inner) =>
            string.Concat(Enumerable.Repeat("not (", depth)) + inner + new string(')', depth);

        foreach (var inner in new[]
        {
            "name eq a and name eq b or name eq c",
            "name eq a or name eq b and name eq c or name eq d and name eq e",
            "(name eq a or name eq b) and name eq c",
            "general-practitioner[name eq a and name eq b or name eq c].name eq d",
        })
        {
            foreach (var depth in new[] { 0, 1, 98, 99, 100 })
            {
                var text = Nest(depth, inner);
                var (expression, problem) = FilterReader.Read(text);
                if (problem is not null)
                {
                    continue;
                }

                var written = FilterWriter.Write(expression!);
                Assert.Equal(expression, Parse(written));
            }
        }

        Assert.Equal("(name eq a and name eq b) or name eq c", FilterWriter.Write(Parse("name eq a and name eq b or name eq c")));
    }

    [Fact]
    public void Long_mixed_chain_writes_text_that_reads_back()
    {
        var filter = string.Join(" ", Enumerable.Range(0, 5000).Select(i => (i == 0 ? string.Empty : i % 2 == 0 ? "and " : "or ") + $"name eq n{i}"));
        var expression = Parse(filter);
        Assert.Equal(expression, Parse(FilterWriter.Write(expression)));
        Assert.Equal(expression, Parse(FilterWriter.Write(new FilterNot(expression)) is var w ? w[5..^1] : w));
    }

    // Fix round 1, finding 3 (R66): deep filters in square brackets built in code.
    [Fact]
    public void Deep_filters_in_square_brackets_built_in_code_compare_hash_print_write_and_check()
    {
        static FilterExpression Build(int depth, string last)
        {
            FilterExpression expression = T("name", FilterOperator.Eq, last);
            for (var i = 0; i < depth; i++)
            {
                expression = new FilterTest([S("link", expression), S("name")], FilterOperator.Eq, "x", false);
            }

            return expression;
        }

        var a = Build(20_000, "a");
        var b = Build(20_000, "a");
        var c = Build(20_000, "c");
        Assert.True(a.Equals(b));
        Assert.False(a.Equals(c));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.True(((FilterTest)a).Path[0].Equals(((FilterTest)b).Path[0]));
        Assert.Equal(((FilterTest)a).Path[0].GetHashCode(), ((FilterTest)b).Path[0].GetHashCode());
        Assert.StartsWith("link[link[", a.ToString(), StringComparison.Ordinal);
        Assert.Contains("link[", ((FilterTest)a).Path[0].ToString(), StringComparison.Ordinal);
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(a)], [], new ResultOptions());
        Assert.Empty(RequestValidator.Validate(request, R4));
        Assert.NotNull(QueryWriter.Write(request));
        Assert.Equal(request, new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(b)], [], new ResultOptions()));
    }

    // Fix round 1: each filter-only name has a correct example, and the message gives it.
    [Theory]
    [InlineData("Observation", "related", "related[type eq has-component].target")]
    [InlineData("Group", "characteristic", "characteristic[code eq x].value")]
    [InlineData("DocumentReference", "relatesTo", "relatesTo[code eq replaces].target")]
    [InlineData("ServiceRequest", "event", "event[status eq x].date")]
    [InlineData("ServiceRequest", "item", "item[code eq x].status")]
    [InlineData("ServiceRequest", "item-event", "item-event[status eq x].date")]
    public void Filter_only_names_have_a_correct_example(string type, string name, string example)
    {
        Assert.Empty(Check($"{type}?_filter={example} pr true"));
        var message = One($"{type}?_filter={name}.{example[(example.IndexOf(']', StringComparison.Ordinal) + 2)..]} pr true", "bad-filter");
        Assert.Contains(example, message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_name_in_a_filter_says_the_filter_is_passed_on()
    {
        var message = One("Patient?_filter=nmae co x", "unknown-parameter");
        Assert.StartsWith("In _filter, nmae is not a search parameter of Patient", message.Text, StringComparison.Ordinal);
        Assert.EndsWith("The filter is passed on as it is.", message.Text, StringComparison.Ordinal);
        Assert.EndsWith("The filter is passed on as it is.", One("Patient?_filter=_in eq x", "not-in-version").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reader_and_writer_reject_null()
    {
        Assert.Throws<ArgumentNullException>(() => FilterReader.Read(null!));
        Assert.Throws<ArgumentNullException>(() => FilterWriter.Write(null!));
    }
}
