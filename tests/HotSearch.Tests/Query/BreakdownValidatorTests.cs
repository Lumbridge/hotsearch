using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Tests.Query;

public class BreakdownValidatorTests
{
    private static readonly FhirDefinitions R4 = FhirDefinitions.For(FhirVersion.R4);

    private static Breakdown ByGender() =>
        new([new Grouping("gender", null, null)], [new Measure(MeasureKind.Count, null)], null);

    private static SearchRequest Request(Breakdown breakdown) =>
        new(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions { Breakdown = breakdown });

    [Fact]
    public void A_breakdown_is_an_error_for_a_fhir_query()
    {
        var messages = RequestValidator.ValidateWithSources(Request(ByGender()), R4, strict: true);

        var message = Assert.Single(messages).Message;
        Assert.Equal(MessageCodes.BreakdownNeedsSql, message.Code);
        Assert.Equal(Severity.Error, message.Severity);
        Assert.Contains("SQL", message.Text);
        Assert.DoesNotContain("gender", message.Text);
        Assert.DoesNotContain("Patient", message.Text);
    }

    [Fact]
    public void A_breakdown_is_not_an_error_for_other_outputs()
    {
        var messages = RequestValidator.ValidateWithSources(Request(ByGender()), R4, strict: true, forQuery: false);

        Assert.Empty(messages);
    }

    [Fact]
    public void Breakdowns_with_equal_lists_are_equal()
    {
        var one = new ResultOptions { Breakdown = ByGender() };
        var two = new ResultOptions { Breakdown = ByGender() };

        Assert.Equal(one, two);
        Assert.Equal(one.GetHashCode(), two.GetHashCode());
    }
}
