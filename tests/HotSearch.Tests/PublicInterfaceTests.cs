using System.Reflection;

namespace HotSearch.Tests;

// What callers can use. A new public type is a decision, so it is added here by hand.
public class PublicInterfaceTests
{
    private static readonly Assembly Library = typeof(SearchTranslator).Assembly;

    [Fact]
    public void The_public_types_are_these()
    {
        string[] expected =
        [
            "HotSearch.AllTypesScope",
            "HotSearch.BooleanValue",
            "HotSearch.Breakdown",
            "HotSearch.ChainStep",
            "HotSearch.CompartmentScope",
            "HotSearch.CompositeValue",
            "HotSearch.Criterion",
            "HotSearch.DatePart",
            "HotSearch.Definitions.CompositeComponent",
            "HotSearch.Definitions.FhirDefinitions",
            "HotSearch.Definitions.ParameterDefinition",
            "HotSearch.Definitions.ParameterType",
            "HotSearch.Explanation",
            "HotSearch.FhirVersion",
            "HotSearch.FilterAnd",
            "HotSearch.FilterCriterion",
            "HotSearch.FilterExpression",
            "HotSearch.FilterNot",
            "HotSearch.FilterOperator",
            "HotSearch.FilterOr",
            "HotSearch.FilterPathStep",
            "HotSearch.FilterTest",
            "HotSearch.Grouping",
            "HotSearch.HasStep",
            "HotSearch.Include",
            "HotSearch.Interpretation",
            "HotSearch.Measure",
            "HotSearch.MeasureKind",
            "HotSearch.Message",
            "HotSearch.MessageCodes",
            "HotSearch.Modifier",
            "HotSearch.NearValue",
            "HotSearch.OrderedValue",
            "HotSearch.Outcome",
            "HotSearch.ParameterCriterion",
            "HotSearch.PathStep",
            "HotSearch.Prefix",
            "HotSearch.QuantityValue",
            "HotSearch.Query.QueryWriter",
            "HotSearch.RawCriterion",
            "HotSearch.Reading",
            "HotSearch.ReferenceValue",
            "HotSearch.RequestReading",
            "HotSearch.ResultOptions",
            "HotSearch.SearchQuery",
            "HotSearch.SearchRequest",
            "HotSearch.SearchScope",
            "HotSearch.SearchTranslator",
            "HotSearch.SearchValue",
            "HotSearch.Servers.ServerProfile",
            "HotSearch.Severity",
            "HotSearch.SortKey",
            "HotSearch.TextValue",
            "HotSearch.TokenValue",
            "HotSearch.Translation",
            "HotSearch.TranslatorOptions",
            "HotSearch.TypedIdentifierValue",
            "HotSearch.TypeScope",
            "HotSearch.UrlReferenceValue",
            "HotSearch.ValueList",
            "HotSearch.ValueList`1",
            "HotSearch.WordRole",
            "HotSearch.WordSpan",
        ];
        var actual = Library.GetExportedTypes().Select(t => t.FullName!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual);
    }

    // The writers and the checks know every kind of these, so a caller cannot add one. A protected constructor would not be
    // enough: the copy constructor of a record is protected too. An internal abstract member cannot be written outside.
    [Theory]
    [InlineData(typeof(Criterion))]
    [InlineData(typeof(SearchValue))]
    [InlineData(typeof(PathStep))]
    [InlineData(typeof(SearchScope))]
    public void Callers_cannot_derive_from_the_parts_of_a_request(Type type)
    {
        Assert.Contains(type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic), m => m.IsAbstract && m.IsAssembly);
        Assert.DoesNotContain(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), c =>
            (c.IsPublic || c.IsFamily || c.IsFamilyOrAssembly) && !(c.GetParameters() is [var original] && original.ParameterType == type));
    }
}
