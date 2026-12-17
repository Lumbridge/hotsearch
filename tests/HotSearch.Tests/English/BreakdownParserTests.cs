using HotSearch.Definitions;

namespace HotSearch.Tests.English;

// Breakdowns in English: "how many" with "by" and the groups after it (R233). They are read through Interpret, as a
// FHIR query cannot give them. The clock is 2026-12-15T09:00Z, in UTC.
public class BreakdownParserTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    private static Interpretation Success(string text, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Interpret(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static Message FailedWith(string text, string code)
    {
        var result = R4.Interpret(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.True(code == message.Code, $"{text}: {message.Code} {message.Text}");
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    private static string Describe(Interpretation result) =>
        string.Join("; ", result.Readings.Select(r => r.Request.ToString())) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string Replace(string text, Message message) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[0], text.AsSpan(message.Start + message.Length));

    private static List<string> Groups(SearchRequest request) =>
        [.. Assert.IsType<Breakdown>(request.Options.Breakdown).Groups.Select(g => g.Code)];

    [Fact]
    public void How_many_by_one_group()
    {
        var request = Success("how many patients by gender").Request!;

        Assert.Equal(new Breakdown([new("gender", null, null)], [new(MeasureKind.Count, null)], null), request.Options.Breakdown);
        Assert.Null(request.Options.Summary);
        Assert.Empty(request.Criteria);
        Assert.Equal(new TypeScope("Patient"), request.Scope);
    }

    // The English of a reading never leaves the breakdown out. With no words for one, a reading has none.
    [Theory]
    [InlineData("how many patients by gender")]
    [InlineData("how many patients with name Smith by gender")]
    public void English_never_leaves_the_breakdown_out(string text)
    {
        var reading = Assert.Single(Success(text).Readings);

        Assert.True(reading.English.Length == 0 || R4.Interpret(reading.English).Request == reading.Request, reading.English);
    }

    [Fact]
    public void Groups_follow_the_conditions()
    {
        var request = Success("how many conditions with clinical status active by code").Request!;

        var criterion = Assert.IsType<ParameterCriterion>(Assert.Single(request.Criteria));
        Assert.Equal("clinical-status", criterion.Code);
        Assert.Equal(["code"], Groups(request));
    }

    [Theory]
    [InlineData("how many patients by gender and address city")]
    [InlineData("how many patients by gender, address city")]
    public void Two_groups(string text) => Assert.Equal(["gender", "address-city"], Groups(Success(text).Request!));

    [Fact]
    public void A_group_is_on_the_subject()
    {
        var request = Success("how many patients with a condition with code SNOMED 44054006 by gender").Request!;

        var criterion = Assert.IsType<ParameterCriterion>(Assert.Single(request.Criteria));
        Assert.Equal("Condition", Assert.IsType<HasStep>(Assert.Single(criterion.Steps)).SourceType);
        Assert.Equal("code", criterion.Code);
        Assert.Equal(new TypeScope("Patient"), request.Scope);
        Assert.Equal(["gender"], Groups(request));
    }

    [Fact]
    public void A_group_from_extra_parameters()
    {
        var extra = new ParameterDefinition("Patient", "ethnic-category", ParameterType.Token, "A test parameter.", null, false, false, ["CodeableConcept"], [], [], []);
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, ExtraParameters = [extra] });

        Assert.Equal(["ethnic-category"], Groups(Success("how many patients by ethnic category", translator).Request!));
    }

    [Fact]
    public void By_without_a_measure_is_an_error()
    {
        const string text = "patients by gender";
        var message = FailedWith(text, MessageCodes.BreakdownNeedsMeasure);

        Assert.Equal("how many patients by gender", Assert.Single(message.Suggestions));
        Assert.Equal("how many patients by gender", Replace(text, message));
        Assert.DoesNotContain("gender", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sorted_by_stays_a_sort()
    {
        var request = Success("patients sorted by gender").Request!;

        Assert.Equal([new SortKey("gender", false, null)], request.Options.Sort);
        Assert.Null(request.Options.Breakdown);
    }

    [Fact]
    public void By_in_a_quoted_value_stays_a_value()
    {
        var request = Success("practitioners named \"Stand by\"").Request!;

        var criterion = Assert.IsType<ParameterCriterion>(Assert.Single(request.Criteria));
        Assert.Equal("name", criterion.Code);
        Assert.Null(request.Options.Breakdown);
    }

    [Theory]
    [InlineData("how many observations by value quantity")]
    [InlineData("how many observations by component value quantity")]
    [InlineData("how many risk assessments by probability")]
    public void A_number_or_quantity_cannot_be_a_group(string text)
    {
        var message = FailedWith(text, MessageCodes.CannotGroup);

        Assert.Contains("A number or quantity is measured with average, smallest or largest", message.Text, StringComparison.Ordinal);
    }

    // A composite has several values. A special parameter has none of its own. Nor has a name that stands for several.
    [Theory]
    [InlineData("how many observations by code value quantity")]
    [InlineData("how many patients by _has")]
    [InlineData("how many observations by value")]
    public void A_composite_or_special_parameter_cannot_be_a_group(string text) => FailedWith(text, MessageCodes.CannotGroup);

    [Fact]
    public void An_identifier_system_is_not_a_group()
    {
        var message = FailedWith("how many patients by NHS number", MessageCodes.CannotGroup);

        Assert.Contains("identifiers", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_group_named_twice_is_an_error() => FailedWith("how many patients by gender and gender", MessageCodes.CannotGroup);

    [Theory]
    [InlineData("how many patients by gender newest first", "sort order")]
    [InlineData("how many patients by gender, first 10", "page size")]
    [InlineData("how many patients by gender, count only", "summary")]
    [InlineData("how many patients and practitioners by gender", "one resource type")]
    [InlineData("how many observations by code including the patient", "include")]
    public void Options_not_with_a_breakdown(string text, string option)
    {
        var message = FailedWith(text, MessageCodes.NotWithBreakdown);

        Assert.Contains(option, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("10", message.Text, StringComparison.Ordinal);
        if (text.EndsWith("first 10", StringComparison.Ordinal))
        {
            Assert.Equal(["top 10"], message.Suggestions);
            Assert.Equal("first 10", text.Substring(message.Start, message.Length));
        }
    }

    [Fact]
    public void Translate_refuses_a_breakdown()
    {
        var count = R4.Translate("how many patients by gender");
        Assert.Equal(Outcome.Failed, count.Outcome);
        Assert.Equal(MessageCodes.BreakdownNeedsSql, Assert.Single(count.Messages).Code);

        var noMeasure = R4.Translate("patients by gender");
        Assert.Equal(Outcome.Failed, noMeasure.Outcome);
        var message = Assert.Single(noMeasure.Messages);
        Assert.Equal(MessageCodes.BreakdownNeedsMeasure, message.Code);
        Assert.Equal(["how many patients by gender"], message.Suggestions);
    }
}
